# Kapitel 04 – Sessions & Persistenz

**Ziel:** FlintBot vergisst nach `/exit` nichts mehr. Unterhaltungen landen in SQLite, beim nächsten Start geht es dort weiter, wo du aufgehört hast. Mit `/sitzungen` und `/weiter` wechselst du zwischen Unterhaltungen.

**Du lernst:** was in einer `AgentSession` wirklich steckt, wie man sie serialisiert, warum jede Session einen Besitzer braucht, wann man speichert und was mit einer offenen Freigabe passiert, wenn das Programm mittendrin endet.

---

## 1. Was ist eine Session?

Das Modell selbst hat kein Gedächtnis. Aus Kapitel 02 weißt du: Bei jedem Aufruf geht der ganze Verlauf mit. „Eine Unterhaltung fortsetzen“ heißt also nur: **denselben Verlauf wieder mitschicken.** Wer den Verlauf speichert, hat die Unterhaltung gespeichert.

Beim `ChatClientAgent` steckt der Verlauf in der `AgentSession`. Der Agent kann sie in JSON verwandeln und zurück:

```csharp
JsonElement state = await agent.SerializeSessionAsync(session);
AgentSession restored = await agent.DeserializeSessionAsync(state);
```

Nach „Ich heiße Flo“ sieht das JSON so aus (gekürzt):

```json
{
  "stateBag": {
    "InMemoryChatHistoryProvider": {
      "messages": [
        { "role": "user",
          "contents": [ { "$type": "text", "text": "Ich heiße Flo" } ] },
        { "role": "assistant", "authorName": "FlintBot",
          "contents": [ { "$type": "text", "text": "Hallo Flo!" } ] }
      ]
    }
  }
}
```

Das ist im Kern die `List<ChatMessage>` aus unserem `ManualAgentLoop`. Drei Dinge fallen auf:

- **Die Instruktionen fehlen.** Sie gehören zum Agenten, nicht zur Session, und werden bei jedem Lauf frisch vorangestellt. Verbesserst du den System-Prompt, gilt er sofort auch für alte Unterhaltungen.
- **Die Tools fehlen auch.** Alte Tool-Calls bleiben im Verlauf, selbst wenn es das Tool nicht mehr gibt.
- **`$type`** sagt, welche Content-Klasse gemeint ist (`text`, `functionCall`, `toolApprovalRequest` …). So wird aus JSON wieder der richtige C#-Typ.

Für uns ist das JSON eine **Blackbox**: speichern, laden, nicht hineingreifen. Sein Format gehört dem Framework und kann sich mit einem Update ändern.

## 2. Wem gehört eine Session?

In der CLI gibt es nur dich. In Kapitel 05 kommt Discord dazu, und dann schreiben womöglich mehrere Leute aus mehreren Threads. Verwechselt FlintBot die Sessions, liest jemand anderes deine Unterhaltung mit. Deshalb hat jede Session von Anfang an einen **Scope**:

| Feld | CLI | Discord (Kapitel 05) |
|------|-----|----------------------|
| `Channel` | `cli` | `discord` |
| `UserId` | dein Windows-Benutzername | Discord-Nutzer-ID |
| `ThreadId` | leer | Thread-ID, falls vorhanden |

Die Regel dazu: **Jede Abfrage filtert nach dem Scope**, auch die nach einer konkreten Nummer. `SELECT … WHERE id = 7` allein würde reichen, damit `/weiter 7` eine fremde Unterhaltung öffnet. Diese Lücke ist so verbreitet, dass sie einen Namen hat: *IDOR* (Insecure Direct Object Reference).

## 3. Wann speichern?

**Nach jedem Lauf**, nicht erst bei `/exit`. Sonst kostet ein Absturz oder ein geschlossenes Fenster die ganze Unterhaltung.

„Nach jedem Lauf“ schließt Läufe ein, die mit einer **Freigabe-Anfrage** enden. Die offene Anfrage steht mit in der Session. Damit kann FlintBot neu starten, während er auf dein „j“ wartet:

```
  Lauf 1: CALL delete_note → Freigabe nötig → Lauf endet → SPEICHERN
        │
        ✂  Programm endet, Server startet neu, Stunden vergehen …
        │
  Laden → Freigabe-Antwort → Lauf 2: Tool läuft (oder eben nicht)
```

Und wenn du nach dem Neustart gar nicht auf die Anfrage eingehst, sondern etwas anderes schreibst? Dann wertet das Framework das als **Nein** und trägt für das Tool ein Ergebnis ein, das mit `Tool call invocation rejected.` beginnt. Der Verlauf bleibt gültig (zu jedem Call ein Ergebnis, siehe Kapitel 02), und gelöscht wird nichts. Beides sichern wir unten mit Tests ab.

Schlägt ein Lauf mit einer Exception fehl (Netz weg, Rate-Limit), nimmt der Agent die Nachrichten dieses Laufs nicht in den Verlauf auf. Es gibt also auch nichts zu speichern: Frag einfach noch einmal.

## 4. Code

```
src/FlintBot.Core/Infrastructure/Sessions/
  SqliteSessionStore.cs     (neu: nur SQL, kennt keinen Agenten)
  Conversation.cs           (neu: laufende Unterhaltung)
  ConversationManager.cs    (neu: verbindet Agent und Store)
src/FlintBot.Cli/
  Program.cs                (umgebaut)
  Properties/launchSettings.json
```

Die Trennung ist Absicht: Der Store kennt nur Text und lässt sich ohne Agent testen. Der Manager kennt den Agenten, aber kein SQL. Die CLI kennt nur den Manager, und genau den benutzt in Kapitel 05 auch Discord.

### 4.1 Paket

```bash
dotnet add src/FlintBot.Core package Microsoft.Data.Sqlite
```

SQLite ist eine Datenbank in einer einzigen Datei, ohne Server. Warum nicht wieder JSON-Dateien wie bei den Notizen? Wir brauchen „die letzte Session von Nutzer X“, und bald schreiben mehrere Kanäle gleichzeitig. Beides kann eine Datenbank besser. Entity Framework wäre für eine einzige Tabelle zu viel.

### 4.2 `SqliteSessionStore.cs`

```csharp
using System.Globalization;
using FlintBot.Core.Comon.Interfaces;
using Microsoft.Data.Sqlite;

namespace FlintBot.Core.Infrastructure.Sessions;

/// <summary>Wem gehört eine Unterhaltung? ThreadId bleibt leer, wenn der Kanal keine Threads kennt.</summary>
public sealed record SessionScope(string Channel, string UserId, string ThreadId = "");

/// <summary>Eine Zeile für die Übersicht, ohne den (großen) Session-Zustand.</summary>
public sealed record SessionInfo(long Id, string Title, DateTime UpdatedAtUtc);

/// <summary>Eine gespeicherte Session mit ihrem Zustand als JSON.</summary>
public sealed record StoredSession(long Id, string Title, string StateJson);

/// <summary>Speichert Sessions in SQLite. Kennt weder Agent noch Modell, nur Text.</summary>
public sealed class SqliteSessionStore
{
    private readonly string _connectionString;
    private readonly IDateTimeProvider _time;

    public SqliteSessionStore(string filePath, IDateTimeProvider time)
    {
        _time = time;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath }.ToString();

        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS sessions (
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                channel     TEXT NOT NULL,
                user_id     TEXT NOT NULL,
                thread_id   TEXT NOT NULL,
                title       TEXT NOT NULL,
                state       TEXT NOT NULL,
                created_at  TEXT NOT NULL,
                updated_at  TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_sessions_scope
                ON sessions (channel, user_id, thread_id, updated_at);
            """;
        command.ExecuteNonQuery();
    }

    public long Insert(SessionScope scope, string title, string stateJson)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            INSERT INTO sessions (channel, user_id, thread_id, title, state, created_at, updated_at)
            VALUES ($channel, $user, $thread, $title, $state, $now, $now)
            RETURNING id;
            """);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$state", stateJson);
        command.Parameters.AddWithValue("$now", Now());
        return (long)command.ExecuteScalar()!;
    }

    /// <returns>false, wenn es die Session in diesem Scope nicht gibt.</returns>
    public bool Update(SessionScope scope, long id, string stateJson)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            UPDATE sessions SET state = $state, updated_at = $now
            WHERE id = $id AND channel = $channel AND user_id = $user AND thread_id = $thread;
            """);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$state", stateJson);
        command.Parameters.AddWithValue("$now", Now());
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Lädt eine bestimmte Session, aber nur, wenn sie zum Scope gehört.</summary>
    public StoredSession? Find(SessionScope scope, long id)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            SELECT id, title, state FROM sessions
            WHERE id = $id AND channel = $channel AND user_id = $user AND thread_id = $thread;
            """);
        command.Parameters.AddWithValue("$id", id);
        return ReadSession(command);
    }

    /// <summary>Lädt die zuletzt benutzte Session des Scopes.</summary>
    public StoredSession? FindLatest(SessionScope scope)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            SELECT id, title, state FROM sessions
            WHERE channel = $channel AND user_id = $user AND thread_id = $thread
            ORDER BY updated_at DESC, id DESC LIMIT 1;
            """);
        return ReadSession(command);
    }

    public IReadOnlyList<SessionInfo> List(SessionScope scope, int limit = 10)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = ScopedCommand(connection, scope, """
            SELECT id, title, updated_at FROM sessions
            WHERE channel = $channel AND user_id = $user AND thread_id = $thread
            ORDER BY updated_at DESC, id DESC LIMIT $limit;
            """);
        command.Parameters.AddWithValue("$limit", limit);

        var result = new List<SessionInfo>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            DateTime updatedAt = DateTime.Parse(
                reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            result.Add(new SessionInfo(reader.GetInt64(0), reader.GetString(1), updatedAt));
        }
        return result;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand ScopedCommand(SqliteConnection connection, SessionScope scope, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$channel", scope.Channel);
        command.Parameters.AddWithValue("$user", scope.UserId);
        command.Parameters.AddWithValue("$thread", scope.ThreadId);
        return command;
    }

    private static StoredSession? ReadSession(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read()
            ? new StoredSession(reader.GetInt64(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    // "O" = ISO 8601 mit fester Länge: In UTC ist die Textsortierung gleich der Zeitsortierung.
    private string Now() => _time.UtcDateTimeNow.ToString("O", CultureInfo.InvariantCulture);
}
```

Worauf es ankommt:

- **Parameter statt String-Verkettung.** `$user` wird nie Teil des SQL-Texts. Das schützt vor SQL-Injection.
- **`AUTOINCREMENT`** vergibt gelöschte Nummern nicht neu. Dasselbe Prinzip wie `NextId` bei den Notizen.
- **`Update` prüft den Scope mit** und meldet über `false`, wenn nichts getroffen wurde.
- **Eine Verbindung pro Aufruf.** Das ist billig, weil `Microsoft.Data.Sqlite` Verbindungen in einem Pool behält.
- **Synchron.** SQLite kennt kein asynchrones I/O. Die `…Async`-Methoden dieser Bibliothek laufen in Wahrheit synchron, also täuschen wir nichts vor.

### 4.3 `Conversation.cs`

```csharp
using Microsoft.Agents.AI;

namespace FlintBot.Core.Infrastructure.Sessions;

/// <summary>Eine laufende Unterhaltung: Session des Frameworks plus unsere Verwaltungsdaten.</summary>
public sealed class Conversation(SessionScope scope, AgentSession session, long? id = null, string? title = null)
{
    public SessionScope Scope { get; } = scope;
    public AgentSession Session { get; } = session;

    /// <summary>null, solange noch nichts gespeichert wurde.</summary>
    public long? Id { get; internal set; } = id;

    public string? Title { get; internal set; } = title;
}
```

### 4.4 `ConversationManager.cs`

```csharp
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.Sessions;

/// <summary>Verbindet Agent und Store: Session &lt;-&gt; JSON &lt;-&gt; SQLite.</summary>
public sealed class ConversationManager(AIAgent agent, SqliteSessionStore store)
{
    private const int MaxTitleLength = 50;

    /// <summary>Beginnt eine neue Unterhaltung. In der Datenbank steht sie erst nach dem ersten SaveAsync.</summary>
    public async Task<Conversation> StartNewAsync(SessionScope scope, CancellationToken ct = default) =>
        new(scope, await agent.CreateSessionAsync(ct));

    /// <summary>Setzt die zuletzt benutzte Unterhaltung fort oder beginnt eine neue.</summary>
    public async Task<Conversation> ResumeLatestAsync(SessionScope scope, CancellationToken ct = default) =>
        store.FindLatest(scope) is { } stored
            ? await RestoreAsync(scope, stored, ct)
            : await StartNewAsync(scope, ct);

    /// <summary>Öffnet eine bestimmte Unterhaltung. null, wenn es sie in diesem Scope nicht gibt.</summary>
    public async Task<Conversation?> OpenAsync(SessionScope scope, long id, CancellationToken ct = default) =>
        store.Find(scope, id) is { } stored
            ? await RestoreAsync(scope, stored, ct)
            : null;

    public IReadOnlyList<SessionInfo> List(SessionScope scope) => store.List(scope);

    public async Task SaveAsync(Conversation conversation, CancellationToken ct = default)
    {
        JsonElement state = await agent.SerializeSessionAsync(conversation.Session, cancellationToken: ct);
        string json = state.GetRawText();

        if (conversation.Id is not { } id)
        {
            conversation.Title = CreateTitle(conversation.Session);
            conversation.Id = store.Insert(conversation.Scope, conversation.Title, json);
        }
        else if (!store.Update(conversation.Scope, id, json))
        {
            throw new InvalidOperationException($"Unterhaltung #{id} gibt es nicht mehr.");
        }
    }

    private async Task<Conversation> RestoreAsync(SessionScope scope, StoredSession stored, CancellationToken ct)
    {
        JsonElement state = JsonElement.Parse(stored.StateJson);
        AgentSession session = await agent.DeserializeSessionAsync(state, cancellationToken: ct);
        return new Conversation(scope, session, stored.Id, stored.Title);
    }

    // Titel = Anfang der ersten Nutzernachricht. Kostet nichts und reicht zum Wiedererkennen.
    private static string CreateTitle(AgentSession session)
    {
        string text = session.TryGetInMemoryChatHistory(out List<ChatMessage>? messages)
            ? messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Text.ReplaceLineEndings(" ").Trim() ?? ""
            : "";

        if (text.Length == 0) return "(ohne Titel)";
        return text.Length <= MaxTitleLength ? text : text[..(MaxTitleLength - 3)] + "...";
    }
}
```

`StartNewAsync` schreibt noch nichts in die Datenbank. Sonst würde jedes `/neu` ohne Nachricht eine leere Zeile hinterlassen. Die Kehrseite: Nach `/neu` und sofortigem `/exit` setzt der nächste Start die *vorige* Unterhaltung fort.

> **Gibt es das nicht schon im Framework?** Doch: `AgentSessionStore` ist eine abstrakte Basisklasse mit `SaveSessionAsync`, `GetSessionAsync` und `DeleteSessionAsync`, und ihr `AgentSessionStoreKey` kennt mit den `Partitions` dieselbe Idee wie unser Scope. Sie findet eine Session aber nur über einen bekannten Schlüssel. „Die letzte“ oder „alle von mir“ gibt es dort nicht, und genau das brauchen wir. Deshalb bauen wir selbst (siehe Übung 5).

### 4.5 `Program.cs`

`AskApproval` und `Shorten` bleiben, wie sie sind. Der Rest sieht so aus:

```csharp
using System.Text.Json;
using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Clock;
using FlintBot.Core.Infrastructure.Configurations;
using FlintBot.Core.Infrastructure.Sessions;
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

Console.WriteLine(handMode
    ? "FlintBot (Loop von Hand) ist bereit. /tools, /verlauf, /neu, /exit"
    : "FlintBot ist bereit. /tools, /verlauf, /neu, /sitzungen, /weiter <Nr>, /exit");

if (!handMode && conversation.Id is not null)
    Console.WriteLine($"(Fortsetzung von #{conversation.Id}: {conversation.Title})");

while (true)
{
    Console.Write("\nDu> ");
    string? input = Console.ReadLine()?.Trim();

    if (input is null or "/exit") break;
    if (input.Length == 0) continue;

    if (input == "/neu")
    {
        if (handMode) loop.Reset();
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
        List<ChatMessage> history = handMode ? loop.History : GetHistory(conversation.Session);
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
            continue;
        }

        if (handMode)
        {
            string answer = await loop.RunAsync(input);
            Console.WriteLine($"FlintBot> {answer}");
        }
        else
        {
            await RunAgentAsync(agent, conversations, conversation, input, config);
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
static async Task RunAgentAsync(
    AIAgent agent, ConversationManager conversations, Conversation conversation, string input, IConfiguration configuration)
{
    List<ChatMessage> next = [new ChatMessage(ChatRole.User, input)];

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

        List<AIContent> responses = requests
            .Select(r => (AIContent)r.CreateResponse(r.ToolCall is FunctionCallContent call && AskApproval(call, configuration)))
            .ToList();

        next = [new ChatMessage(ChatRole.User, responses)];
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

static List<ChatMessage> GetHistory(AgentSession session) =>
    session.TryGetInMemoryChatHistory(out List<ChatMessage>? messages) ? messages : [];

// AskApproval: unverändert

static string Describe(AIContent c) => c switch
{
    TextContent t => Shorten(t.Text),
    FunctionCallContent f => $"CALL {f.Name} (id {f.CallId})",
    ToolApprovalRequestContent => "FREIGABE angefragt",
    ToolApprovalResponseContent a => $"FREIGABE {(a.Approved ? "ja" : "nein")}",
    FunctionResultContent r => $"RESULT {r.Result} (id {r.CallId})",
    _ => c.GetType().Name
};

// Shorten: unverändert
```

Neu sind:
- `session` ist durch `conversation` ersetzt, und `RunAgentAsync` speichert nach jedem Lauf, **bevor** es nach der Freigabe fragt.
- `/verlauf` funktioniert jetzt in beiden Modi, dazu kommen `/sitzungen` und `/weiter <Nr>`.
- `ResumeOrStartNewAsync` fängt unlesbare Sessions ab. Ohne das würde eine einzige kaputte Zeile jeden Start verhindern.
- Der Hand-Modus bleibt ohne Persistenz (Übung 4).

### 4.6 `launchSettings.json`

Bisher startet dein `dotnet run` immer mit `--hand`, weil das so im Startprofil steht. Persistenz gibt es aber nur im Framework-Modus. Deshalb zwei Profile, das erste ist der Standard:

```json
{
  "profiles": {
    "FlintBot.Cli": {
      "commandName": "Project"
    },
    "FlintBot.Cli (Loop von Hand)": {
      "commandName": "Project",
      "commandLineArgs": "--hand"
    }
  }
}
```

`dotnet run -- --hand` funktioniert weiterhin.

## 5. Ausprobieren

```bash
cd src/FlintBot.Cli
dotnet run
```

```
Du> Ich heiße Flo und plane eine Reise nach Norwegen.
Du> /exit
```

Noch einmal `dotnet run`:

```
FlintBot ist bereit. /tools, /verlauf, /neu, /sitzungen, /weiter <Nr>, /exit
(Fortsetzung von #1: Ich heiße Flo und plane eine Reise nach Norwegen.)

Du> Wohin wollte ich reisen?
Du> /neu
Du> Wohin wollte ich reisen?
Du> /sitzungen
* #2    29.12.2026 20:15  Wohin wollte ich reisen?
  #1    29.12.2026 20:14  Ich heiße Flo und plane eine Reise nach Norwegen.
Du> /weiter 1
```

In der neuen Unterhaltung weiß FlintBot nichts von Norwegen. Sessions sind voneinander getrennt. Wissen, das *über* Unterhaltungen hinweg bleibt, ist das Langzeit-Gedächtnis aus Kapitel 09.

**Der Absturz-Test:** Leg eine Notiz an, lass sie löschen und drück bei der Freigabe-Frage `Strg+C`. Starte neu und schau mit `/verlauf` nach: Die Anfrage ist noch da. Schreib irgendetwas anderes. Die Notiz existiert weiterhin.

**In die Datenbank schauen:** Öffne `~/.flintbot/flintbot.db` mit dem *DB Browser for SQLite* oder einer SQLite-Erweiterung für VS Code.

> **Alles steht dort im Klartext**, auch Tool-Ergebnisse. Die Datei liegt bewusst außerhalb des Repos. Umgekehrt gilt: Wer sie verändern kann, kann FlintBot eine gefälschte Vergangenheit unterschieben. Geladene Sessions sind also nur so vertrauenswürdig wie der Ort, an dem sie liegen (Kapitel 16).

## 6. Tests

### 6.1 `tests/FlintBot.Tests/SqliteSessionStoreTests.cs`

Wir testen gegen eine echte SQLite-Datei. Das ist schnell genug und prüft das SQL wirklich.

```csharp
using FlintBot.Core.Infrastructure.Sessions;
using FlintBot.Tests.Helpers;
using Microsoft.Data.Sqlite;

namespace FlintBot.Tests;

public sealed class SqliteSessionStoreTests : IDisposable
{
    private static readonly SessionScope Anna = new("discord", "anna");
    private static readonly SessionScope Ben = new("discord", "ben");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flintbot-tests", Guid.NewGuid().ToString("N"));

    // Der Store "zu einer bestimmten Minute": Alle Instanzen benutzen dieselbe Datei.
    private SqliteSessionStore StoreAt(int minute) =>
        new(Path.Combine(_dir, "flintbot.db"),
            new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, minute, 0, TimeSpan.Zero)));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();   // sonst hält der Verbindungspool die Datei unter Windows offen
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Leerer_Store_hat_keine_letzte_Session() =>
        Assert.Null(StoreAt(0).FindLatest(Anna));

    [Fact]
    public void Gespeicherter_Zustand_kommt_unveraendert_zurueck()
    {
        long id = StoreAt(0).Insert(Anna, "Titel", """{"text":"Grüße 🎄 'x'"}""");

        Assert.Equal(new StoredSession(id, "Titel", """{"text":"Grüße 🎄 'x'"}"""), StoreAt(1).Find(Anna, id));
    }

    [Fact]
    public void Letzte_Session_ist_die_zuletzt_benutzte_nicht_die_neueste()
    {
        long first = StoreAt(0).Insert(Anna, "erste", "{}");
        StoreAt(1).Insert(Anna, "zweite", "{}");
        StoreAt(2).Update(Anna, first, "{}");

        Assert.Equal(first, StoreAt(3).FindLatest(Anna)!.Id);
        Assert.Equal(["erste", "zweite"], StoreAt(3).List(Anna).Select(s => s.Title));
    }

    [Fact]
    public void Fremde_Sessions_sind_unsichtbar_und_unveraenderbar()
    {
        SqliteSessionStore store = StoreAt(0);
        long id = store.Insert(Anna, "geheim", """{"von":"anna"}""");

        Assert.Null(store.Find(Ben, id));
        Assert.Null(store.FindLatest(Ben));
        Assert.Empty(store.List(Ben));
        Assert.False(store.Update(Ben, id, "{}"));
        Assert.Equal("""{"von":"anna"}""", store.Find(Anna, id)!.StateJson);
    }

    [Fact]
    public void Threads_desselben_Nutzers_sind_getrennt()
    {
        SqliteSessionStore store = StoreAt(0);
        store.Insert(Anna with { ThreadId = "t1" }, "Thread 1", "{}");

        Assert.Null(store.FindLatest(Anna with { ThreadId = "t2" }));
    }
}
```

### 6.2 `tests/FlintBot.Tests/ConversationManagerTests.cs`

`StartApp` simuliert einen Programmstart: neuer Agent, neuer Store, dieselbe Datei. Der `ScriptedChatClient` aus Kapitel 03 zeigt uns, was das Modell nach dem „Neustart“ tatsächlich zu sehen bekommt.

```csharp
using System.ComponentModel;
using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Sessions;
using FlintBot.Core.Infrastructure.Tools;
using FlintBot.Tests.Helpers;
using Microsoft.Agents.AI;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;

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

    private async Task RequestDeleteAndSaveAsync()
    {
        var (agent, conversations) = StartApp(new ScriptedChatClient(ScriptedChatClient.CallTool("delete_all")));
        Conversation conversation = await conversations.StartNewAsync(Scope);
        await agent.RunAsync("Lösch alles", conversation.Session);
        await conversations.SaveAsync(conversation);
        Assert.Equal(0, _deleteCalls);
    }
}
```

### 6.3 Laufen lassen

```bash
dotnet test
```

```
Passed!  - Failed: 0, Passed: 37, Skipped: 0, Total: 37
```

## 7. Übungen

1. **Unterhaltung löschen:** Baue `/vergiss <Nr>`. Schreib zuerst den Test: Ben darf Annas Unterhaltung nicht löschen. Was soll passieren, wenn du die gerade offene löschst?
2. **Scope sabotieren:** Entferne in `Find` die Bedingung `AND user_id = $user`. Welche Tests werden rot? Wäre dir der Fehler in der CLI je aufgefallen?
3. **Offene Freigabe wieder aufgreifen:** Nach dem Absturz-Test wartet die Anfrage stumm in der Session. Lass die CLI beim Start erkennen, dass die *letzte* Nachricht eine `ToolApprovalRequestContent` enthält, und die Frage erneut stellen.
4. **Hand-Modus speichern:** `ManualAgentLoop.History` ist eine `List<ChatMessage>`. Serialisiere sie mit `JsonSerializer` und `AIJsonUtilities.DefaultOptions`. Was machst du mit der System-Nachricht, die hier *im* Verlauf steht?
5. **Framework-Variante:** Leite eine Klasse von `AgentSessionStore` ab, die in dieselbe Datenbank schreibt. Was gewinnst du, was fehlt dir?
6. **Kosten beobachten:** Führe eine Unterhaltung über mehrere Tage fort. Wie groß wird `state`? Der ganze Verlauf geht bei jeder Frage mit. Wie würdest du das begrenzen? (Auflösung in Kapitel 08.)

## 8. Was du jetzt verstanden haben solltest

- Eine Session ist im Kern der **Nachrichtenverlauf**. Fortsetzen heißt: denselben Verlauf wieder mitschicken.
- Instruktionen und Tools gehören zum **Agenten**, nicht zur Session.
- Jede Session hat einen **Besitzer** (Kanal, Nutzer, Thread), und jede Abfrage prüft ihn.
- Gespeichert wird **nach jedem Lauf**. Auch offene Freigaben überleben so einen Neustart, und wer nicht antwortet, hat Nein gesagt.
- Store (SQL), Manager (Agent) und CLI (Anzeige) sind getrennt. Der nächste Kanal braucht nur den Manager.

**Nächstes Kapitel (05):** Der erste echte Kanal: Discord. FlintBot zieht in einen Worker-Service um, bekommt eine Kanal-Abstraktion und eine Nutzer-Allowlist, und jeder Discord-Nutzer bekommt seine eigene Session.
