using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Clock;
using FlintBot.Core.Infrastructure.Configurations;
using FlintBot.Core.Infrastructure.Persistence;
using FlintBot.Core.Infrastructure.Sessions;
using FlintBot.Core.Infrastructure.Tools;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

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

// Unterhaltungen liegen in SQLite. Die CLI hat genau einen Nutzer: den angemeldeten.
var store = new SqliteSessionStore(Path.Combine(dataDirectory, "flintbot.db"), new DateTimeProvider());
var conversations = new ConversationManager(agent, store);
var scope = new SessionScope("cli", Environment.UserName);
Conversation conversation = handMode
    ? await conversations.StartNewAsync(scope)      // der Hand-Loop hat seinen eigenen Verlauf
    : await ResumeOrStartNewAsync(conversations, scope);

// Variante B: unser handgebauter Loop direkt auf dem IChatClient
var loop = new ManualAgentLoop(chatClient, FlintBotAgentFactory.Instructions, tools)
{
    Trace = line => Console.WriteLine($"  · {line}"),
    ApproveAsync = call => Task.FromResult(AskApproval(call, config))
};

// Eigener Scope: Der Hand-Modus speichert ein anderes JSON-Format als der Framework-Agent.
var handScope = new SessionScope("cli-hand", Environment.UserName);
long? handId = handMode ? ResumeHandHistory(store, handScope, loop) : null;   // null = noch nicht gespeichert

Console.WriteLine(handMode
    ? "FlintBot (Loop von Hand) ist bereit. /tools, /verlauf, /neu, /exit"
    : "FlintBot ist bereit. /tools, /verlauf, /neu, /sitzungen, /weiter <Nr>, /vergiss <Nr>, /exit");

if (!handMode && conversation.Id is not null)
    Console.WriteLine($"(Fortsetzung von #{conversation.Id}: {conversation.Title})");

await ResumePendingApprovalsAsync(agent, conversations, conversation, config);


while (true)
{
    Console.Write("\nDu> ");
    string? input = Console.ReadLine()?.Trim();

    if (input is null or "/exit") break;
    if (input.Length == 0) continue;

    if (input == "/neu")
    {
        if (handMode)
        {
            loop.Reset();
            handId = null;      // sonst überschreibt die neue Unterhaltung die alte
        }
        else conversation = await conversations.StartNewAsync(scope);
        Console.WriteLine("(neue Unterhaltung)");
        continue;
    }

    if (input == "/tools")
    {
        foreach (ToolEntry e in registry.Entries)
            Console.WriteLine($"{e.Function.Name,-18} {e.Risk,-12} {e.Function.Description}");
        continue;
    }

    if (input == "/verlauf")
    {
        var history = handMode ? loop.History : GetHistory(conversation.Session);
        foreach (ChatMessage m in history)
            Console.WriteLine($"[{m.Role}] {string.Join(" | ", m.Contents.Select(Describe))}");
        continue;
    }

    if (input == "/sitzungen" && !handMode)
    {
        foreach (SessionInfo s in conversations.List(scope))
            Console.WriteLine($"{(s.Id == conversation.Id ? "*" : " ")} #{s.Id,-4} {s.UpdatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}  {s.Title}");
        continue;
    }

    try
    {
        if (input.StartsWith("/weiter") && !handMode)
        {
            Conversation? opened = long.TryParse(input["/weiter".Length..].Trim(' ', '#'), out long id)
                ? await conversations.OpenAsync(scope, id)
                : null;

            if (opened is null)
            {
                Console.WriteLine("Diese Unterhaltung gibt es nicht. /sitzungen zeigt alle.");
                continue;
            }

            conversation = opened;
            Console.WriteLine($"(Fortsetzung von #{conversation.Id}: {conversation.Title})");

            await ResumePendingApprovalsAsync(agent, conversations, conversation, config);

            continue;
        }

        if (input.StartsWith("/vergiss") && !handMode)
        {
            var id = long.TryParse(input["/vergiss".Length..].Trim(' ', '#'), out long parsedId) ? parsedId : (long?)null;

            if (id is null)
            {
                Console.WriteLine("Bitte gib eine gültige Sitzungsnummer an. Beispiel: /vergiss 42");
                continue;
            }

            if (!conversations.Delete(scope, id.Value))
            {
                Console.WriteLine("Diese Unterhaltung gibt es nicht. /sitzungen zeigt alle.");
                continue;
            }

            Console.WriteLine($"Unterhaltung #{id} wurde gelöscht.");

            // Die offene Unterhaltung hat keine Zeile mehr in der Datenbank: mit einer leeren weitermachen.
            if (id == conversation.Id)
            {
                conversation = await conversations.StartNewAsync(scope);
                Console.WriteLine("(neue Unterhaltung)");
            }
            continue;
        }

        if (handMode)
        {
            string answer = await loop.RunAsync(input);
            Console.WriteLine($"FlintBot> {answer}");
            handId = SaveHandHistory(store, handScope, loop, handId, title: Shorten(input));
        }
        else
        {
            await RunAgentAsync(agent, conversations, conversation, new ChatMessage(ChatRole.User, input), config);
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
static async Task RunAgentAsync(AIAgent agent,
                                ConversationManager conversations,
                                Conversation conversation,
                                ChatMessage msg,
                                IConfiguration configuration)
{
    List<ChatMessage> next = [msg];

    while (true)
    {
        var requests = new List<ToolApprovalRequestContent>();

        Console.Write("FlintBot> ");
        await foreach (AgentResponseUpdate update in agent.RunStreamingAsync(next, conversation.Session))
        {
            Console.Write(update.Text);
            requests.AddRange(update.Contents.OfType<ToolApprovalRequestContent>());
        }
        Console.WriteLine();

        // Nach JEDEM Lauf speichern, auch wenn er mit einer Freigabe-Anfrage endet.
        await conversations.SaveAsync(conversation);

        if (requests.Count == 0)
            return;

        next = [AskApprovals(requests, configuration)];
    }
}

// Eine nicht lesbare Session darf den Start nicht verhindern. Sie bleibt in der Datenbank liegen.
static async Task<Conversation> ResumeOrStartNewAsync(ConversationManager conversations, SessionScope scope)
{
    try
    {
        return await conversations.ResumeLatestAsync(scope);
    }
    catch (Exception ex) when (ex is JsonException or ArgumentException)
    {
        Console.WriteLine($"[Warnung] Letzte Unterhaltung ist nicht lesbar, ich beginne eine neue. ({ex.Message})");
        return await conversations.StartNewAsync(scope);
    }
}

// Wartet in der Unterhaltung noch eine Freigabe, wird die Frage erneut gestellt.
static async Task ResumePendingApprovalsAsync(AIAgent agent,
                                              ConversationManager conversations,
                                              Conversation conversation,
                                              IConfiguration configuration)
{
    IReadOnlyList<ToolApprovalRequestContent> pending = conversation.PendingApprovals;
    if (pending.Count == 0) return;

    try
    {
        await RunAgentAsync(agent, conversations, conversation, AskApprovals(pending, configuration), configuration);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"\n[Fehler] {ex.Message}");
    }
}

// Setzt im Hand-Modus den letzten Verlauf fort. Liefert dessen Id oder null, wenn es keinen (lesbaren) gibt.
static long? ResumeHandHistory(SqliteSessionStore store, SessionScope scope, ManualAgentLoop loop)
{
    if (store.FindLatest(scope) is not { } stored)
        return null;

    try
    {
        loop.LoadHistory(stored.StateJson);
        Console.WriteLine($"(Fortsetzung von #{stored.Id}: {stored.Title})");
        return stored.Id;
    }
    catch (JsonException ex)
    {
        Console.WriteLine($"[Warnung] Letzte Unterhaltung ist nicht lesbar, ich beginne eine neue. ({ex.Message})");
        return null;
    }
}

// Beim ersten Mal anlegen, danach aktualisieren.
static long SaveHandHistory(SqliteSessionStore store, SessionScope scope, ManualAgentLoop loop, long? id, string title)
{
    string json = loop.SaveHistory();

    if (id is not { } existing)
        return store.Insert(scope, title, json);

    if (!store.Update(scope, existing, json))
        throw new InvalidOperationException($"Unterhaltung #{existing} gibt es nicht mehr.");

    return existing;
}

static List<ChatMessage> GetHistory(AgentSession session) =>
    session.TryGetInMemoryChatHistory(out List<ChatMessage>? messages) ? messages : [];

static ChatMessage AskApprovals(IReadOnlyList<ToolApprovalRequestContent> requests, IConfiguration configuration)
{
    List<AIContent> responses = requests
        .Select(r => (AIContent)r.CreateResponse(r.ToolCall is FunctionCallContent call && AskApproval(call, configuration)))
        .ToList();

    return new ChatMessage(ChatRole.User, responses);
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

    if (call.Name == "delete_note" && call.Arguments?.ContainsKey("id") == true)
    {
        //id extrahieren -> id=##
        string id = call.Arguments["id"]?.ToString() ?? "";
        if (!string.IsNullOrEmpty(id))
        {
            var note = noteTools.GetNote(int.Parse(id));
            msg = $"\n  ⚠ FlintBot möchte Notiz ({note}) löschen. Erlauben? [j/N] ";
        }
    }

    Console.Write(msg);
    return Console.ReadLine()?.Trim().ToLowerInvariant() is "j" or "ja";
}

static string Describe(AIContent c) => c switch
{
    TextContent t => Shorten(t.Text),
    FunctionCallContent f => $"CALL {f.Name} (id {f.CallId})",
    ToolApprovalRequestContent => "FREIGABE angefragt",
    ToolApprovalResponseContent a => $"FREIGABE {(a.Approved ? "ja" : "nein")}",
    FunctionResultContent r => $"RESULT {r.Result} (id {r.CallId})",
    _ => c.GetType().Name
};

static string Shorten(string s) =>
    s.Length <= 80 ? s.ReplaceLineEndings(" ") : s[..77].ReplaceLineEndings(" ") + "...";