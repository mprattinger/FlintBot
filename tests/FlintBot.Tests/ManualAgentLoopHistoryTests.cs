using System.ComponentModel;
using System.Text.Json;
using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Tools;
using Microsoft.Extensions.AI;

namespace FlintBot.Tests;

public sealed class ManualAgentLoopHistoryTests
{
    [Description("Würfelt.")]
    private static string Roll() => "Eine 6.";

    private static IList<AITool> Tools() =>
        new ToolRegistry().Add(Roll, "roll", ToolRisk.ReadOnly).ToAITools();

    private static async Task<string> RunAndSaveAsync()
    {
        var model = new ScriptedChatClient(ScriptedChatClient.CallTool("roll"), ScriptedChatClient.Say("Du hast eine 6."));
        var loop = new ManualAgentLoop(model, "alt", Tools());
        await loop.RunAsync("Würfle");
        return loop.SaveHistory();
    }

    [Fact]
    public async Task Geladener_Verlauf_laeuft_mit_den_aktuellen_Instruktionen_weiter()
    {
        string json = await RunAndSaveAsync();

        var model = new ScriptedChatClient(ScriptedChatClient.Say("Eine 6."));
        var loop = new ManualAgentLoop(model, "neu", Tools());
        loop.LoadHistory(json);
        await loop.RunAsync("Was habe ich gewürfelt?");

        List<ChatMessage> request = model.Requests.Single();
        Assert.Equal("neu", Assert.Single(request, m => m.Role == ChatRole.System).Text);
        Assert.Equal(
            [ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant, ChatRole.User],
            request.Select(m => m.Role));
    }

    [Fact]
    public async Task Tool_Aufruf_und_Ergebnis_ueberleben_das_Speichern()
    {
        var loop = new ManualAgentLoop(new ScriptedChatClient(), "neu", Tools());
        loop.LoadHistory(await RunAndSaveAsync());

        List<AIContent> contents = loop.History.SelectMany(m => m.Contents).ToList();
        FunctionCallContent call = Assert.Single(contents.OfType<FunctionCallContent>());
        FunctionResultContent result = Assert.Single(contents.OfType<FunctionResultContent>());
        Assert.Equal("roll", call.Name);
        Assert.Equal(call.CallId, result.CallId);
        Assert.Equal("Eine 6.", result.Result?.ToString());
    }

    [Fact]
    public async Task Laden_ersetzt_den_bisherigen_Verlauf()
    {
        string json = await RunAndSaveAsync();
        var loop = new ManualAgentLoop(new ScriptedChatClient(), "neu", Tools());

        loop.LoadHistory(json);
        loop.LoadHistory(json);

        Assert.Equal(json, loop.SaveHistory());
    }

    [Fact]
    public async Task Kaputtes_Json_laesst_den_Verlauf_unveraendert()
    {
        string json = await RunAndSaveAsync();
        var loop = new ManualAgentLoop(new ScriptedChatClient(), "neu", Tools());
        loop.LoadHistory(json);

        Assert.ThrowsAny<JsonException>(() => loop.LoadHistory("{kaputt"));

        Assert.Equal(json, loop.SaveHistory());
    }
}
