using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Persistence;
using FlintBot.Core.Infrastructure.Sessions;
using FlintBot.Core.Infrastructure.Tools;
using FlintBot.Tests.Helpers;
using Microsoft.Agents.AI;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using System.ComponentModel;

namespace FlintBot.Tests;

public sealed class ConversationManagerTests : IDisposable
{
    private static readonly SessionScope Scope = new("test", "flo");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flintbot-tests", Guid.NewGuid().ToString("N"));
    private int _deleteCalls;

    [Description("Löscht alles.")]
    private string DeleteAll()
    {
        _deleteCalls++;
        return "Alles gelöscht.";
    }

    // Jeder Aufruf simuliert einen Programmstart: neuer Agent, neuer Store, dieselbe Datei.
    private (AIAgent Agent, ConversationManager Conversations) StartApp(IChatClient model)
    {
        IList<AITool> tools = new ToolRegistry().Add(DeleteAll, "delete_all", ToolRisk.Destructive).ToAITools();
        AIAgent agent = FlintBotAgentFactory.Create(model, tools);
        var time = new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero));
        return (agent, new ConversationManager(agent, new SqliteSessionStore(Path.Combine(_dir, "flintbot.db"), time)));
    }


    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Nach_Neustart_sieht_das_Modell_den_alten_Verlauf()
    {
        var (agent1, conversations1) = StartApp(new ScriptedChatClient(ScriptedChatClient.Say("Hallo Flo!")));
        Conversation before = await conversations1.ResumeLatestAsync(Scope);
        await agent1.RunAsync("Ich heiße Flo.", before.Session);
        await conversations1.SaveAsync(before);

        var model = new ScriptedChatClient(ScriptedChatClient.Say("Du heißt Flo."));
        var (agent2, conversations2) = StartApp(model);
        Conversation after = await conversations2.ResumeLatestAsync(Scope);
        await agent2.RunAsync("Wie heiße ich?", after.Session);

        Assert.Equal(before.Id, after.Id);
        Assert.Equal(
            ["Ich heiße Flo.", "Hallo Flo!", "Wie heiße ich?"],
            model.Requests.Single().Where(m => m.Role != ChatRole.System).Select(m => m.Text));
    }

    [Fact]
    public async Task Mehrfaches_Speichern_erzeugt_nur_eine_Unterhaltung_mit_stabilem_Titel()
    {
        var (agent, conversations) = StartApp(new ScriptedChatClient(
            ScriptedChatClient.Say("eins"), ScriptedChatClient.Say("zwei")));
        Conversation conversation = await conversations.StartNewAsync(Scope);

        await agent.RunAsync("Erste Frage", conversation.Session);
        await conversations.SaveAsync(conversation);
        await agent.RunAsync("Zweite Frage", conversation.Session);
        await conversations.SaveAsync(conversation);

        Assert.Equal("Erste Frage", Assert.Single(conversations.List(Scope)).Title);
    }

    [Fact]
    public async Task Neue_Unterhaltung_ohne_Nachricht_wird_nicht_gespeichert()
    {
        var (_, conversations) = StartApp(new ScriptedChatClient());

        await conversations.StartNewAsync(Scope);

        Assert.Empty(conversations.List(Scope));
    }

    [Fact]
    public async Task Fremde_Unterhaltung_laesst_sich_nicht_oeffnen()
    {
        var (agent, conversations) = StartApp(new ScriptedChatClient(ScriptedChatClient.Say("ok")));
        Conversation mine = await conversations.StartNewAsync(Scope);
        await agent.RunAsync("Geheim", mine.Session);
        await conversations.SaveAsync(mine);

        Assert.Null(await conversations.OpenAsync(Scope with { UserId = "jemand-anderes" }, mine.Id!.Value));
    }

    [Fact]
    public async Task Ben_darf_Annas_Unterhaltung_nicht_loeschen()
    {
        SessionScope anna = Scope with { UserId = "anna" };
        SessionScope ben = Scope with { UserId = "ben" };
        var (agent, conversations) = StartApp(new ScriptedChatClient(ScriptedChatClient.Say("ok")));
        Conversation annas = await StartAndSaveAsync(agent, conversations, anna);

        Assert.False(conversations.Delete(ben, annas.Id!.Value));

        Assert.NotNull(await conversations.OpenAsync(anna, annas.Id.Value));
    }

    [Fact]
    public async Task Geloeschte_Unterhaltung_ist_weg_die_anderen_bleiben()
    {
        var (agent, conversations) = StartApp(new ScriptedChatClient(
            ScriptedChatClient.Say("eins"), ScriptedChatClient.Say("zwei")));
        Conversation first = await StartAndSaveAsync(agent, conversations, Scope);
        Conversation second = await StartAndSaveAsync(agent, conversations, Scope);

        Assert.True(conversations.Delete(Scope, second.Id!.Value));

        Assert.Null(await conversations.OpenAsync(Scope, second.Id.Value));
        Assert.Equal(first.Id, (await conversations.ResumeLatestAsync(Scope)).Id);
        Assert.False(conversations.Delete(Scope, second.Id.Value));
    }

    [Fact]
    public async Task Geloeschte_offene_Unterhaltung_wird_durch_Speichern_nicht_wiederbelebt()
    {
        var (agent, conversations) = StartApp(new ScriptedChatClient(ScriptedChatClient.Say("ok")));
        Conversation open = await StartAndSaveAsync(agent, conversations, Scope);

        conversations.Delete(Scope, open.Id!.Value);

        await Assert.ThrowsAsync<InvalidOperationException>(() => conversations.SaveAsync(open));
        Assert.Empty(conversations.List(Scope));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Offene_Freigabe_ueberlebt_einen_Neustart(bool approve, int expectedCalls)
    {
        await RequestDeleteAndSaveAsync();

        var (agent, conversations) = StartApp(new ScriptedChatClient(ScriptedChatClient.Say("fertig")));
        Conversation resumed = await conversations.ResumeLatestAsync(Scope);
        Assert.True(resumed.Session.TryGetInMemoryChatHistory(out List<ChatMessage>? history));
        ToolApprovalRequestContent request = history
            .SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Single();

        await agent.RunAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(approve)]), resumed.Session);

        Assert.Equal(expectedCalls, _deleteCalls);
    }

    [Fact]
    public async Task Offene_Freigabe_wird_nach_Neustart_erkannt_und_ist_nach_der_Antwort_weg()
    {
        await RequestDeleteAndSaveAsync();

        var (agent, conversations) = StartApp(new ScriptedChatClient(ScriptedChatClient.Say("fertig")));
        Conversation resumed = await conversations.ResumeLatestAsync(Scope);

        ToolApprovalRequestContent request = Assert.Single(resumed.PendingApprovals);

        await agent.RunAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(false)]), resumed.Session);

        Assert.Empty(resumed.PendingApprovals);
    }

    [Fact]
    public async Task Ignorierte_Freigabe_gilt_als_Nein()
    {
        await RequestDeleteAndSaveAsync();

        var model = new ScriptedChatClient(ScriptedChatClient.Say("ok"));
        var (agent, conversations) = StartApp(model);
        Conversation resumed = await conversations.ResumeLatestAsync(Scope);
        await agent.RunAsync("Wie wird das Wetter?", resumed.Session);

        Assert.Equal(0, _deleteCalls);
        FunctionResultContent result = model.Requests.Single()
            .SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        Assert.StartsWith("Tool call invocation rejected.", result.Result?.ToString());
    }

    private static async Task<Conversation> StartAndSaveAsync(
        AIAgent agent, ConversationManager conversations, SessionScope scope)
    {
        Conversation conversation = await conversations.StartNewAsync(scope);
        await agent.RunAsync("Hallo", conversation.Session);
        await conversations.SaveAsync(conversation);
        return conversation;
    }

    private async Task RequestDeleteAndSaveAsync()
    {
        var (agent, conversations) = StartApp(new ScriptedChatClient(ScriptedChatClient.CallTool("delete_all")));
        Conversation conversation = await conversations.StartNewAsync(Scope);
        await agent.RunAsync("Lösch alles", conversation.Session);
        await conversations.SaveAsync(conversation);
        Assert.Equal(0, _deleteCalls);
    }
}
