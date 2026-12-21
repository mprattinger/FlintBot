using System;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.AI;

public static class FlintBotAgentFactory
{
    public const string Instructions = """
        Du bist FlintBot, ein persönlicher Assistent.
        Antworte auf Deutsch, knapp und präzise.
        Wenn du etwas nicht weißt, sag das ehrlich, statt zu raten.
        """;

    public static AIAgent Create(IChatClient chatClient, IList<AITool>? tools = null) =>
        new ChatClientAgent(chatClient, instructions: Instructions, name: "FlintBot", tools: tools);
}