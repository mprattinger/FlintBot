using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Configurations;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;

IConfiguration config = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
    .AddUserSecrets<Program>()
    .AddEnvironmentVariables(prefix: "FLINTBOT_")
    .Build();

var azure = config
    .GetSection(AzureOpenAIOptions.Section)
    .Get<AzureOpenAIOptions>()
        ?? throw new InvalidOperationException($"'{AzureOpenAIOptions.Section}' konnte nicht geladen werden.");

var chatClient = ChatClientFactory.CreateAzure(azure);
var agent = FlintBotAgentFactory.Create(chatClient);

AgentSession session = await agent.CreateSessionAsync();

Console.WriteLine("FlintBot ist bereit. /neu = neue Unterhaltung, /exit = beenden.");

while (true)
{
    Console.Write("\nDu> ");
    string? input = Console.ReadLine()?.Trim();

    if (input is null or "/exit") break;
    if (input.Length == 0) continue;

    if (input == "/neu")
    {
        session = await agent.CreateSessionAsync();
        Console.WriteLine("(neue Unterhaltung)");
        continue;
    }

    Console.Write("FlintBot> ");
    try
    {
        await foreach (var update in agent.RunStreamingAsync(input, session))
            Console.Write(update);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"\n[Fehler] {ex.Message}");
    }
    Console.WriteLine();
}