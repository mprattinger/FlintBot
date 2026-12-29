using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Clock;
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

string dataDirectory = config["DataDirectory"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".flintbot");

bool handMode = args.Contains("--hand");

var chatClient = ChatClientFactory.CreateAzure(azure);

ToolRegistry registry = FlintBotTools.CreateRegistry(new DateTimeProvider(), dataDirectory);

var tools = registry.ToAITools();

// Variante A: Framework (ChatClientAgent macht den Loop selbst)
var agent = FlintBotAgentFactory.Create(chatClient, tools);
AgentSession session = await agent.CreateSessionAsync();

// Variante B: unser handgebauter Loop direkt auf dem IChatClient
var loop = new ManualAgentLoop(chatClient, FlintBotAgentFactory.Instructions, tools)
{
    Trace = line => Console.WriteLine($"  · {line}"),
    ApproveAsync = call => Task.FromResult(AskApproval(call, config))
};

Console.WriteLine(handMode
    ? "FlintBot (Loop von Hand) ist bereit. /tools, /verlauf, /neu, /exit"
    : "FlintBot ist bereit. /tools, /neu, /exit");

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

    if (input == "/tools")
    {
        foreach (ToolEntry e in registry.Entries)
            Console.WriteLine($"{e.Function.Name,-18} {e.Risk,-12} {e.Function.Description}");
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
            await RunAgentAsync(agent, session, input, config);
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"\n[Fehler] {ex.Message}");
    }
}

// Ein Durchlauf mit dem Framework-Agent, inklusive Freigaben.
// Braucht ein Tool eine Freigabe, endet der Lauf mit ToolApprovalRequestContent statt mit Text.
// Wir fragen den Nutzer und schicken die Antworten als neue Nachricht in dieselbe Session.
static async Task RunAgentAsync(AIAgent agent, AgentSession session, string input, IConfiguration configuration)
{
    List<ChatMessage> next = [new ChatMessage(ChatRole.User, input)];

    while (true)
    {
        var requests = new List<ToolApprovalRequestContent>();

        Console.Write("FlintBot> ");
        await foreach (AgentResponseUpdate update in agent.RunStreamingAsync(next, session))
        {
            Console.Write(update.Text);
            requests.AddRange(update.Contents.OfType<ToolApprovalRequestContent>());
        }
        Console.WriteLine();

        if (requests.Count == 0)
            return;

        List<AIContent> responses = requests
            .Select(r => (AIContent)r.CreateResponse(r.ToolCall is FunctionCallContent call && AskApproval(call, configuration)))
            .ToList();

        next = [new ChatMessage(ChatRole.User, responses)];
    }
}

static bool AskApproval(FunctionCallContent call, IConfiguration configuration)
{
    string args = call.Arguments is null
        ? ""
        : string.Join(", ", call.Arguments.Select(kv => $"{kv.Key}={kv.Value}"));

    var msg = $"\n  ⚠ FlintBot möchte {call.Name}({args}) ausführen. Erlauben? [j/N] ";

    string dataDirectory = configuration["DataDirectory"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".flintbot");
    var noteTools = new NoteTools(Path.Combine(dataDirectory, "notes.json"), new DateTimeProvider());

    if (args.Contains("id"))
    {
        //id extrahieren -> id=##
        string id = args.Split(',').FirstOrDefault(a => a.Trim().StartsWith("id="))?.Split('=')[1] ?? "";
        if (!string.IsNullOrEmpty(id))
        {
            var note = noteTools.GetNote(int.Parse(id));
            msg = $"\n  ⚠ FlintBot möchte Notiz #{id} ({note}) löschen. Erlauben? [j/N] ";
        }
    }

    Console.Write(msg);
    return Console.ReadLine()?.Trim().ToLowerInvariant() is "j" or "ja";
}

static string Describe(AIContent c) => c switch
{
    TextContent t => Shorten(t.Text),
    FunctionCallContent f => $"CALL {f.Name} (id {f.CallId})",
    FunctionResultContent r => $"RESULT {r.Result} (id {r.CallId})",
    _ => c.GetType().Name
};

static string Shorten(string s) =>
    s.Length <= 80 ? s.ReplaceLineEndings(" ") : s[..77].ReplaceLineEndings(" ") + "...";