using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Configurations;
using FlintBot.Core.Infrastructure.Tools;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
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

bool handMode = args.Contains("--hand");

var chatClient = ChatClientFactory.CreateAzure(azure);

// Variante A: Framework (ChatClientAgent macht den Loop selbst)
var agent = FlintBotAgentFactory.Create(chatClient, BasicTools.All);
AgentSession session = await agent.CreateSessionAsync();

// Variante B: unser handgebauter Loop direkt auf dem IChatClient
var loop = new ManualAgentLoop(chatClient, FlintBotAgentFactory.Instructions, BasicTools.All)
{
    Trace = line => Console.WriteLine($"  · {line}")
};

Console.WriteLine(handMode
    ? "FlintBot (Loop von Hand) ist bereit. /verlauf, /neu, /exit"
    : "FlintBot ist bereit. /neu = neue Unterhaltung, /exit = beenden.");

while (true)
{
    Console.Write("\nDu> ");
    string? input = Console.ReadLine()?.Trim();

    if (input is null or "/exit") break;
    if (input.Length == 0) continue;

    if (input == "/neu")
    {
        if (handMode) loop.Reset();
        else session = await agent.CreateSessionAsync();
        Console.WriteLine("(neue Unterhaltung)");
        continue;
    }

    if (input == "/verlauf" && handMode)
    {
        foreach (ChatMessage m in loop.History)
            Console.WriteLine($"[{m.Role}] {string.Join(" | ", m.Contents.Select(Describe))}");
        continue;
    }

    try
    {
        if (handMode)
        {
            string answer = await loop.RunAsync(input);
            Console.WriteLine($"FlintBot> {answer}");
        }
        else
        {
            Console.Write("FlintBot> ");
            await foreach (var update in agent.RunStreamingAsync(input, session))
                Console.Write(update);
            Console.WriteLine();
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"\n[Fehler] {ex.Message}");
    }
}

static string Describe(AIContent c) => c switch
{
    TextContent t           => Shorten(t.Text),
    FunctionCallContent f   => $"CALL {f.Name} (id {f.CallId})",
    FunctionResultContent r => $"RESULT {r.Result} (id {r.CallId})",
    _                       => c.GetType().Name
};

static string Shorten(string s) =>
    s.Length <= 80 ? s.ReplaceLineEndings(" ") : s[..77].ReplaceLineEndings(" ") + "...";