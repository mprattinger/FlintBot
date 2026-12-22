using System;
using System.ComponentModel;
using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Tools;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FlintBot.Tests;

public class ApprovalTests
{
    private int _deleteCalls;

    [Description("Löscht alles.")]
    private string DeleteAll()
    {
        _deleteCalls++;
        return "Alles gelöscht.";
    }

    private IList<AITool> Tools() =>
        new ToolRegistry().Add(DeleteAll, "delete_all", ToolRisk.Destructive).ToAITools();

    private static string LastToolResult(IReadOnlyList<ChatMessage> history) =>
        history.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString() ?? "";

    // --- unser eigener Loop ---

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task ManualLoop_fuehrt_nur_nach_Freigabe_aus(bool approve, int expectedCalls)
    {
        var model = new ScriptedChatClient(
            ScriptedChatClient.CallTool("delete_all"),
            history => new ChatMessage(ChatRole.Assistant, LastToolResult(history)));

        var loop = new ManualAgentLoop(model, "sys", Tools()) { ApproveAsync = _ => Task.FromResult(approve) };

        string answer = await loop.RunAsync("Lösch alles");

        Assert.Equal(expectedCalls, _deleteCalls);
        Assert.StartsWith(approve ? "Alles gelöscht" : "Abgelehnt", answer);
    }

    [Fact]
    public async Task ManualLoop_ohne_Freigabe_Callback_lehnt_ab()
    {
        var model = new ScriptedChatClient(
            ScriptedChatClient.CallTool("delete_all"),
            ScriptedChatClient.Say("ok"));

        await new ManualAgentLoop(model, "sys", Tools()).RunAsync("Lösch alles");

        Assert.Equal(0, _deleteCalls);
    }

    // --- Framework: ChatClientAgent ---

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Agent_pausiert_fuer_Freigabe_und_setzt_dann_fort(bool approve, int expectedCalls)
    {
        var model = new ScriptedChatClient(
            ScriptedChatClient.CallTool("delete_all"),
            history => new ChatMessage(ChatRole.Assistant, LastToolResult(history)));

        AIAgent agent = FlintBotAgentFactory.Create(model, Tools());
        AgentSession session = await agent.CreateSessionAsync();

        // 1. Lauf: endet mit einer Freigabe-Anfrage, Tool wurde noch NICHT ausgeführt
        AgentResponse first = await agent.RunAsync("Lösch alles", session);
        ToolApprovalRequestContent request = first.Messages
            .SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Single();
        Assert.Equal(0, _deleteCalls);
        Assert.Equal("delete_all", ((FunctionCallContent)request.ToolCall).Name);

        // 2. Lauf: Antwort des Nutzers in dieselbe Session
        AgentResponse second = await agent.RunAsync(
            new ChatMessage(ChatRole.User, [request.CreateResponse(approve)]), session);

        Assert.Equal(expectedCalls, _deleteCalls);
        Assert.Equal(2, model.Requests.Count);
        if (approve) Assert.Equal("Alles gelöscht.", second.Text);
        else Assert.Equal("Tool call invocation rejected.", second.Text);  // das sieht das Modell
    }
}