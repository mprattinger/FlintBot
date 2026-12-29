# Kapitel 03 – Tools richtig bauen

**Ziel:** FlintBot bekommt nützliche Tools: Er kann Notizen anlegen, auflisten und löschen. Löschen passiert nur, wenn du es in der CLI ausdrücklich erlaubst. Alle Tools laufen über eine **Tool-Registry**, und ab jetzt gibt es ein **Testprojekt**.

**Du lernst:** was eine gute Tool-Beschreibung ausmacht, warum Tools Fehler *zurückgeben* statt zu werfen, Tools mit Abhängigkeiten (testbar!), Risikostufen, Human-in-the-Loop-Freigaben (von Hand und mit dem Framework) und wie man Agenten-Code ohne echtes Modell testet.

---

## 1. Das Modell sieht nur drei Dinge

Aus Kapitel 02 weißt du: Von einem Tool kennt das Modell nur **Name**, **Beschreibung** und **Parameter-Schema**. Deinen Code sieht es nie. Ein Tool ist also zur Hälfte Prompt. Faustregeln:

| | schlecht | gut |
|-|----------|-----|
| **Name** | `Do`, `NoteTool`, `helper1` | `add_note`, `list_notes`, `delete_note`: Verb + Objekt, `snake_case` |
| **Beschreibung** | „Notizen“ | *Was* tut es, *wann* soll es benutzt werden, *was* kommt zurück |
| **Parameter** | `int x` | `int id` + `[Description("Die Nummer der Notiz, z. B. 3 für #3.")]` |
| **Grenzen** | im Code versteckt | in der Beschreibung: „zwischen 2 und 1000“ |
| **Rückgabe** | `true` | `"Notiz #3 gespeichert."`: Das Modell gibt es fast wörtlich weiter |

Eine gute Beschreibung sagt auch, **wann** das Tool zu benutzen ist („Nutze das Tool immer, wenn die Antwort vom heutigen Datum abhängt“) und **wie es mit anderen zusammenspielt** („Vorher mit `list_notes` die richtige Nummer ermitteln“).

## 2. Fehler zurückgeben statt werfen

In Kapitel 02 hat `RollDice` eine Exception geworfen. Das Framework hat dem Modell daraufhin nur `Error: Function failed.` gezeigt, und FlintBot wusste nicht, was falsch war.

Besser: **Erwartbare Fehler sind ein ganz normales Ergebnis.** Das Tool formuliert sie selbst, für das Modell verständlich, idealerweise mit einem Hinweis, wie es weitergeht:

```
Fehler: Es gibt keine Notiz #42. Nutze list_notes, um die vorhandenen Nummern zu sehen.
```

Damit entscheidet *das Tool*, was das Modell erfährt, und nicht der Zufall einer Exception-Message. Exceptions bleiben für das Unerwartete (Platte voll, Bug). Deren Details bekommt das Modell zu Recht nicht zu sehen.

## 3. Risikostufen und Freigaben

Nicht jedes Tool ist gleich gefährlich:

| Stufe | Beispiel | Freigabe? |
|-------|----------|-----------|
| `ReadOnly` | Uhrzeit, Notizen auflisten | nein |
| `Write` | Notiz anlegen (leicht rückgängig zu machen) | nein |
| `Destructive` | Notiz löschen, später: E-Mail senden, Heizung steuern | **ja** |

Für Freigaben gibt es in Microsoft.Extensions.AI einen Marker: **`ApprovalRequiredAIFunction`**. Er umhüllt eine normale `AIFunction` und sagt dem Aufrufer: *Frag erst nach.* Erzwungen wird dabei nichts. Der Marker ist ein Hinweis, den der Loop respektieren muss:

- **Unser `ManualAgentLoop`** fragt über einen Callback nach. Ohne ausdrückliches Ja wird nicht ausgeführt.
- **`ChatClientAgent`** (genauer: der `FunctionInvokingChatClient` darin) führt das Tool *nicht* aus, sondern **beendet den Lauf** mit einer `ToolApprovalRequestContent`. Die CLI fragt dich und schickt die Antwort (`ToolApprovalResponseContent`) als neue Nachricht in dieselbe Session. Erst dann läuft es weiter.

```
Du> Lösch Notiz 2
        │
        ▼
  Lauf 1: Modell → CALL delete_note(id=2)
          Tool braucht Freigabe → Lauf endet mit ToolApprovalRequestContent
        │
  CLI:  ⚠ FlintBot möchte delete_note(id=2) ausführen. Erlauben? [j/N]
        │
        ▼
  Lauf 2: ToolApprovalResponseContent(approved) → Tool läuft → Modell antwortet
```

Dass der Lauf dazwischen *endet*, ist wichtig: In Kapitel 05 kommt die Frage als Discord-Nachricht, und die Antwort kann Minuten später kommen. Ein Lauf, der blockierend auf `Console.ReadLine` wartet, würde dort nicht funktionieren.

## 4. Code

Die Struktur bleibt wie gehabt, neu sind vier Dateien unter `Infrastructure/Tools` und das Testprojekt:

```
src/FlintBot.Core/Infrastructure/Tools/
  BasicTools.cs        (umgebaut: Instanz-Klasse, Fehler als Ergebnis)
  NoteTools.cs         (neu)
  ToolRegistry.cs      (neu)
  FlintBotTools.cs     (neu: hier wird alles registriert)
tests/FlintBot.Tests/  (neu)
```

### 4.1 `BasicTools.cs` – Abhängigkeiten statt Statik

Statische Tools mit `DateTimeOffset.Now` und `Random.Shared` lassen sich nicht testen. Was ist „die richtige Uhrzeit“ in einem Test? Deshalb wird `BasicTools` eine Instanz-Klasse, die **`TimeProvider`** und `Random` bekommt. `AIFunctionFactory` kann auch Instanz-Methoden in Tools verwandeln.

```csharp
using System.ComponentModel;

namespace FlintBot.Core.Infrastructure.Tools;

public sealed class BasicTools(TimeProvider time, Random random)
{
    [Description("Liefert das aktuelle Datum, den Wochentag und die Uhrzeit des Nutzers. " +
                 "Nutze das Tool immer, wenn die Antwort vom heutigen Datum oder der aktuellen Uhrzeit abhängt.")]
    public string GetCurrentTime()
    {
        DateTimeOffset now = time.GetLocalNow();
        return $"{now:yyyy-MM-dd'T'HH:mm:sszzz} ({now.DayOfWeek})";
    }

    [Description("Würfelt mit einem Würfel mit der angegebenen Anzahl Seiten und liefert die gewürfelte Zahl.")]
    public string RollDice([Description("Anzahl der Seiten, zwischen 2 und 1000. Ein normaler Würfel hat 6.")] int sides)
    {
        if (sides is < 2 or > 1000)
            return $"Fehler: Ein Würfel muss zwischen 2 und 1000 Seiten haben, angefragt waren {sides}.";

        return random.Next(1, sides + 1).ToString();
    }
}
```

Zwei Änderungen gegenüber Kapitel 02: Ungültige Seitenzahlen sind ein **Ergebnis** statt einer Exception, und `GetCurrentTime` liefert den Wochentag mit. Bei „Was ist nächsten Freitag?“ verrechnen sich Modelle sonst gern.

### 4.2 `NoteTools.cs` – das erste Tool mit Nebenwirkung

Notizen landen als JSON-Datei im Datenverzeichnis (Standard: `~/.flintbot/notes.json`, also außerhalb des Repos).

```csharp
using System.ComponentModel;
using System.Text.Json;

namespace FlintBot.Core.Infrastructure.Tools;

public sealed class NoteTools(string filePath, TimeProvider time)
{
    public sealed record Note(int Id, string Text, DateTimeOffset CreatedAt);

    // NextId wird mitgespeichert: Eine gelöschte Nummer wird nie wieder vergeben.
    private sealed record NoteFile(int NextId, List<Note> Notes);

    [Description("Speichert eine neue Notiz für den Nutzer, z. B. eine Idee, eine Aufgabe oder etwas zum Merken. " +
                 "Liefert die Nummer der neuen Notiz.")]
    public string AddNote([Description("Der Text der Notiz, so wie der Nutzer ihn formuliert hat.")] string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "Fehler: Die Notiz ist leer.";

        NoteFile file = Load();
        file.Notes.Add(new Note(file.NextId, text.Trim(), time.GetLocalNow()));
        Save(file with { NextId = file.NextId + 1 });
        return $"Notiz #{file.NextId} gespeichert.";
    }

    [Description("Listet alle gespeicherten Notizen des Nutzers mit Nummer und Datum auf.")]
    public string ListNotes()
    {
        List<Note> notes = Load().Notes;
        return notes.Count == 0
            ? "Es gibt keine Notizen."
            : string.Join("\n", notes.Select(n => $"#{n.Id} ({n.CreatedAt:yyyy-MM-dd}): {n.Text}"));
    }

    [Description("Löscht eine Notiz endgültig. Vorher mit list_notes die richtige Nummer ermitteln.")]
    public string DeleteNote([Description("Die Nummer der Notiz, z. B. 3 für #3.")] int id)
    {
        NoteFile file = Load();
        if (file.Notes.RemoveAll(n => n.Id == id) == 0)
            return $"Fehler: Es gibt keine Notiz #{id}. Nutze list_notes, um die vorhandenen Nummern zu sehen.";

        Save(file);
        return $"Notiz #{id} gelöscht.";
    }

    private NoteFile Load() =>
        File.Exists(filePath)
            ? JsonSerializer.Deserialize<NoteFile>(File.ReadAllText(filePath)) ?? new NoteFile(1, [])
            : new NoteFile(1, []);

    private void Save(NoteFile file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        File.WriteAllText(filePath, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
    }
}
```

> **Warum `NextId`?** Die erste Version hat die neue Nummer als `Max(Id) + 1` berechnet. Der Test `Geloeschte_Nummern_werden_nicht_wiederverwendet` (unten) hat gezeigt: Löscht man die höchste Notiz, bekommt die nächste *dieselbe* Nummer. Für ein Modell ist das gefährlich. Es hat vielleicht vor fünf Nachrichten „#2 = Milch kaufen“ gesehen und löscht dann die *neue* #2. **IDs, die ein Modell zu sehen bekommt, sollten nie wiederverwendet werden.**

### 4.3 `ToolRegistry.cs` – eine Stelle für alle Tools

Die Registry ist ein kleiner Harness-Baustein. Sie
- erzeugt die `AIFunction`s,
- **prüft** Namen (eindeutig, gültiges Format) und erzwingt eine Beschreibung,
- merkt sich die **Risikostufe** und umhüllt destruktive Tools mit `ApprovalRequiredAIFunction`.

Später kommen hier Dinge dazu wie: welcher Nutzer darf welches Tool (Kapitel 05), MCP-Tools (Kapitel 10) und Audit-Log (Kapitel 16).

```csharp
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.Tools;

public enum ToolRisk
{
    /// <summary>Liest nur, verändert nichts.</summary>
    ReadOnly,
    /// <summary>Verändert Daten, lässt sich aber leicht rückgängig machen.</summary>
    Write,
    /// <summary>Nicht oder schwer rückgängig zu machen -> braucht Freigabe durch den Nutzer.</summary>
    Destructive,
}

public sealed record ToolEntry(AIFunction Function, ToolRisk Risk);

public sealed partial class ToolRegistry
{
    private readonly Dictionary<string, ToolEntry> _entries = new(StringComparer.Ordinal);

    public IReadOnlyCollection<ToolEntry> Entries => _entries.Values;

    public ToolRegistry Add(Delegate method, string name, ToolRisk risk)
    {
        if (!ValidName().IsMatch(name))
            throw new ArgumentException($"Tool-Name '{name}' ist ungültig (erlaubt: a-z, 0-9, _ ; max. 64 Zeichen).", nameof(name));
        if (_entries.ContainsKey(name))
            throw new ArgumentException($"Es gibt bereits ein Tool namens '{name}'.", nameof(name));

        AIFunction function = AIFunctionFactory.Create(method, name);
        if (string.IsNullOrWhiteSpace(function.Description))
            throw new ArgumentException($"Tool '{name}' hat keine [Description]. Ohne Beschreibung rät das Modell.", nameof(method));

        _entries.Add(name, new ToolEntry(function, risk));
        return this;
    }

    /// <summary>Die Tools, wie das Modell sie bekommt. Destruktive Tools brauchen eine Freigabe.</summary>
    public IList<AITool> ToAITools() =>
        _entries.Values
            .Select(e => e.Risk == ToolRisk.Destructive
                ? new ApprovalRequiredAIFunction(e.Function)
                : (AITool)e.Function)
            .ToList();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$")]
    private static partial Regex ValidName();
}
```

### 4.4 `FlintBotTools.cs` – alles registrieren

```csharp
namespace FlintBot.Core.Infrastructure.Tools;

public static class FlintBotTools
{
    public static ToolRegistry CreateRegistry(TimeProvider time, string dataDirectory)
    {
        var basic = new BasicTools(time, Random.Shared);
        var notes = new NoteTools(Path.Combine(dataDirectory, "notes.json"), time);

        return new ToolRegistry()
            .Add(basic.GetCurrentTime, "get_current_time", ToolRisk.ReadOnly)
            .Add(basic.RollDice,       "roll_dice",        ToolRisk.ReadOnly)
            .Add(notes.ListNotes,      "list_notes",       ToolRisk.ReadOnly)
            .Add(notes.AddNote,        "add_note",         ToolRisk.Write)
            .Add(notes.DeleteNote,     "delete_note",      ToolRisk.Destructive);
    }
}
```

`AddNote` ist bewusst nur `Write`: Eine falsche Notiz ist harmlos und schnell gelöscht. Würde FlintBot für jede Notiz nachfragen, würdest du nach drei Tagen blind „j“ drücken. **Zu viele Freigaben sind genauso schlecht wie keine.**

### 4.5 `ManualAgentLoop.cs` – Freigabe von Hand

Zwei Ergänzungen. Ein neues Property:

```csharp
    /// <summary>Fragt den Nutzer, ob ein freigabepflichtiger Tool-Call ausgeführt werden darf.</summary>
    public Func<FunctionCallContent, Task<bool>>? ApproveAsync { get; set; }
```

…und ein neuer Block in `InvokeAsync`: **nach** der Prüfung auf unbekannte Tools (erst dort steht `function` fest) und **vor** dem `try`, das das Tool ausführt (bei einem Nein darf der Tool-Code gar nicht laufen). Die ganze Methode sieht dann so aus:

```csharp
    private async Task<object?> InvokeAsync(FunctionCallContent call, CancellationToken ct)
    {
        // Das Modell kann sich Tool-Namen ausdenken -> nie blind vertrauen
        if (!_functions.TryGetValue(call.Name, out AIFunction? function))
            return $"Fehler: Es gibt kein Tool namens '{call.Name}'.";

        // NEU – Freigabe: Ohne ausdrückliches Ja wird NICHT ausgeführt (sicherer Default)
        if (function is ApprovalRequiredAIFunction)
        {
            bool approved = ApproveAsync is not null && await ApproveAsync(call);
            Trace?.Invoke($"  Freigabe für {call.Name}: {(approved ? "ja" : "nein")}");
            if (!approved)
                return $"Abgelehnt: Der Nutzer hat '{call.Name}' nicht freigegeben. Führe die Aktion nicht auf anderem Weg aus.";
        }

        try
        {
            return await function.InvokeAsync(new AIFunctionArguments(call.Arguments), ct);
        }
        catch (Exception ex)
        {
            // Fehler werden zum Tool-ERGEBNIS: Das Modell kann reagieren (neu versuchen, nachfragen …)
            return $"Fehler: {ex.Message}";
        }
    }
```

Die Ablehnung ist – wie die Fehler – ein ganz normales Tool-Ergebnis: Das Modell erfährt, dass du Nein gesagt hast, und kann es dir sagen.

Das ist der ganze Mechanismus. Ist kein Callback gesetzt, wird abgelehnt: Wer vergisst, Freigaben einzubauen, bekommt ein harmloses FlintBot, kein gefährliches.

Der Zusatz „Führe die Aktion nicht auf anderem Weg aus“ ist kein Zufall. Modelle sind hilfsbereit, und hätte FlintBot ein zweites Tool, mit dem man Dateien überschreiben kann, würde er es nach einer Ablehnung womöglich damit versuchen. Ein Satz im Ergebnis ist aber **keine Sicherheitsgrenze**, nur ein Hinweis. Die echte Grenze ist, welche Tools es überhaupt gibt (Kapitel 16).

### 4.6 `Program.cs` – Registry, `/tools` und Freigaben

`BasicTools.All` gibt es nicht mehr. Stattdessen kommt alles aus der Registry. Neu sind der Befehl `/tools` und die Funktion `RunAgentAsync`, die Freigaben im Framework-Modus abwickelt.

```csharp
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

string dataDirectory = config["DataDirectory"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".flintbot");

bool handMode = args.Contains("--hand");

var chatClient = ChatClientFactory.CreateAzure(azure);
ToolRegistry registry = FlintBotTools.CreateRegistry(TimeProvider.System, dataDirectory);
IList<AITool> tools = registry.ToAITools();

// Variante A: Framework (ChatClientAgent macht den Loop selbst)
var agent = FlintBotAgentFactory.Create(chatClient, tools);
AgentSession session = await agent.CreateSessionAsync();

// Variante B: unser handgebauter Loop direkt auf dem IChatClient
var loop = new ManualAgentLoop(chatClient, FlintBotAgentFactory.Instructions, tools)
{
    Trace = line => Console.WriteLine($"  · {line}"),
    ApproveAsync = call => Task.FromResult(AskApproval(call))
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
            await RunAgentAsync(agent, session, input);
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
static async Task RunAgentAsync(AIAgent agent, AgentSession session, string input)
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
            .Select(r => (AIContent)r.CreateResponse(r.ToolCall is FunctionCallContent call && AskApproval(call)))
            .ToList();

        next = [new ChatMessage(ChatRole.User, responses)];
    }
}

static bool AskApproval(FunctionCallContent call)
{
    string args = call.Arguments is null
        ? ""
        : string.Join(", ", call.Arguments.Select(kv => $"{kv.Key}={kv.Value}"));

    Console.Write($"\n  ⚠ FlintBot möchte {call.Name}({args}) ausführen. Erlauben? [j/N] ");
    return Console.ReadLine()?.Trim().ToLowerInvariant() is "j" or "ja";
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
```

Das Datenverzeichnis kannst du über die Konfiguration ändern, z. B. `dotnet user-secrets set "DataDirectory" "/pfad/zu/daten"` oder per Umgebungsvariable `FLINTBOT_DataDirectory`.

## 5. Ausprobieren

```bash
cd src/FlintBot.Cli
dotnet run
```

```
Du> /tools
get_current_time   ReadOnly     Liefert das aktuelle Datum, den Wochentag und die Uhrzeit …
roll_dice          ReadOnly     Würfelt mit einem Würfel …
list_notes         ReadOnly     Listet alle gespeicherten Notizen …
add_note           Write        Speichert eine neue Notiz …
delete_note        Destructive  Löscht eine Notiz endgültig …

Du> Merk dir: Winterreifen bis Freitag montieren lassen.
Du> Und: Geschenk für Mama besorgen.
Du> Was habe ich mir notiert?
Du> Das mit den Reifen ist erledigt, lösch es.

  ⚠ FlintBot möchte delete_note(id=1) ausführen. Erlauben? [j/N] j
FlintBot> Erledigt, die Notiz zu den Winterreifen ist gelöscht.
```

Probier dasselbe mit „n“ und dann mit `dotnet run -- --hand`. Im Trace siehst du `Freigabe für delete_note: nein`, und mit `/verlauf` siehst du, welche Antwort das Modell stattdessen bekommen hat.

Achte auch darauf, ob FlintBot vor dem Löschen von sich aus `list_notes` aufruft, um die Nummer herauszufinden. Das ist die Wirkung des Satzes in der Beschreibung von `delete_note`.

## 6. Testen, ohne ein Modell zu fragen

Echte Modellaufrufe sind langsam, kosten Geld und antworten nicht jedes Mal gleich. Für **Harness-Code** brauchst du sie aber auch nicht: Ob der Loop eine Freigabe respektiert, hängt nicht davon ab, wie klug das Modell ist. Deshalb ersetzen wir das Modell durch einen **`ScriptedChatClient`**, der genau das antwortet, was der Test vorgibt. (Ob das *Modell* sich gut verhält, ist eine andere Frage. Die klären wir mit Evals in Kapitel 12.)

### 6.1 Projekt anlegen

```bash
dotnet new xunit -n FlintBot.Tests -o tests/FlintBot.Tests
dotnet sln add tests/FlintBot.Tests
dotnet add tests/FlintBot.Tests reference src/FlintBot.Core
dotnet add tests/FlintBot.Tests package Microsoft.Extensions.TimeProvider.Testing
rm tests/FlintBot.Tests/UnitTest1.cs
```

`Microsoft.Extensions.TimeProvider.Testing` enthält den `FakeTimeProvider`, eine Uhr, die du im Test stellen kannst.

### 6.2 `tests/FlintBot.Tests/ScriptedChatClient.cs`

```csharp
using Microsoft.Extensions.AI;

namespace FlintBot.Tests;

/// <summary>
/// Ein "Modell" für Tests: Jede Antwort wird vom Test vorgegeben.
/// Jeder Eintrag bekommt den bisherigen Verlauf und liefert die nächste Assistant-Nachricht.
/// </summary>
public sealed class ScriptedChatClient(params Func<IReadOnlyList<ChatMessage>, ChatMessage>[] script) : IChatClient
{
    // Bausteine für Skripte
    public static Func<IReadOnlyList<ChatMessage>, ChatMessage> CallTool(string name, Dictionary<string, object?>? args = null) =>
        _ => new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"call_{name}", name, args)]);

    public static Func<IReadOnlyList<ChatMessage>, ChatMessage> Say(string text) =>
        _ => new ChatMessage(ChatRole.Assistant, text);

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        List<ChatMessage> history = messages.ToList();
        Requests.Add(history);

        if (_next >= script.Length)
            throw new InvalidOperationException($"Das Skript hat nur {script.Length} Antworten, Aufruf Nr. {_next + 1} ist zu viel.");

        return Task.FromResult(new ChatResponse(script[_next++](history)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
            yield return update;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }

    // Bausteine für Skripte
    public static Func<IReadOnlyList<ChatMessage>, ChatMessage> CallTool(string name, Dictionary<string, object?>? args = null) =>
        _ => new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"call_{name}", name, args)]);

    public static Func<IReadOnlyList<ChatMessage>, ChatMessage> Say(string text) =>
        _ => new ChatMessage(ChatRole.Assistant, text);
}
```

Der Client implementiert einfach `IChatClient`. Hier zahlt sich Prinzip 3 der Roadmap aus („alles läuft gegen `IChatClient`“): Loop *und* `ChatClientAgent` lassen sich mit ihm betreiben.

### 6.3 `tests/FlintBot.Tests/BasicToolsTests.cs`

```csharp
using FlintBot.Core.Infrastructure.Tools;
using Microsoft.Extensions.Time.Testing;

namespace FlintBot.Tests;

public class BasicToolsTests
{
    [Fact]
    public void GetCurrentTime_liefert_Zeit_des_TimeProviders()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        var tools = new BasicTools(time, new Random(1));

        Assert.Equal("2026-12-24T18:30:00+00:00 (Thursday)", tools.GetCurrentTime());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(5000)]
    public void RollDice_mit_ungueltiger_Seitenzahl_liefert_Fehlertext_statt_Exception(int sides)
    {
        var tools = new BasicTools(TimeProvider.System, new Random(1));

        string result = tools.RollDice(sides);

        Assert.StartsWith("Fehler:", result);
        Assert.Contains(sides.ToString(), result);
    }

    [Fact]
    public void RollDice_bleibt_im_Bereich()
    {
        var tools = new BasicTools(TimeProvider.System, new Random(1));

        for (int i = 0; i < 200; i++)
            Assert.InRange(int.Parse(tools.RollDice(6)), 1, 6);
    }
}
```

### 6.4 `tests/FlintBot.Tests/NoteToolsTests.cs`

Jeder Test bekommt ein eigenes temporäres Verzeichnis, das am Ende wieder gelöscht wird (`IDisposable`).

```csharp
using FlintBot.Core.Infrastructure.Tools;

namespace FlintBot.Tests;

public sealed class NoteToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flintbot-tests", Guid.NewGuid().ToString("N"));
    private readonly NoteTools _notes;

    public NoteToolsTests() => _notes = new NoteTools(Path.Combine(_dir, "notes.json"), TimeProvider.System);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Ohne_Notizen_gibt_es_eine_klare_Meldung() =>
        Assert.Equal("Es gibt keine Notizen.", _notes.ListNotes());

    [Fact]
    public void Notizen_werden_nummeriert_gespeichert_und_gelistet()
    {
        Assert.Equal("Notiz #1 gespeichert.", _notes.AddNote("Milch kaufen"));
        Assert.Equal("Notiz #2 gespeichert.", _notes.AddNote("  Reifen wechseln  "));

        string list = _notes.ListNotes();
        Assert.Contains("#1", list);
        Assert.Contains("Reifen wechseln", list);
    }

    [Fact]
    public void Geloeschte_Nummern_werden_nicht_wiederverwendet()
    {
        _notes.AddNote("a");
        _notes.AddNote("b");
        _notes.DeleteNote(2);

        Assert.Equal("Notiz #3 gespeichert.", _notes.AddNote("c"));
    }

    [Fact]
    public void Unbekannte_Nummer_loeschen_liefert_hilfreichen_Fehler()
    {
        string result = _notes.DeleteNote(42);

        Assert.StartsWith("Fehler:", result);
        Assert.Contains("list_notes", result);   // sagt dem Modell, wie es weitergeht
    }

    [Fact]
    public void Leere_Notiz_wird_abgelehnt() =>
        Assert.StartsWith("Fehler:", _notes.AddNote("   "));
}
```

### 6.5 `tests/FlintBot.Tests/ToolRegistryTests.cs`

```csharp
using System.ComponentModel;
using FlintBot.Core.Infrastructure.Tools;
using Microsoft.Extensions.AI;

namespace FlintBot.Tests;

public class ToolRegistryTests
{
    [Description("Tut nichts.")]
    private static string Noop() => "ok";

    private static string NoDescription() => "ok";

    [Fact]
    public void Doppelte_Namen_sind_verboten()
    {
        var registry = new ToolRegistry().Add(Noop, "noop", ToolRisk.ReadOnly);

        Assert.Throws<ArgumentException>(() => registry.Add(Noop, "noop", ToolRisk.ReadOnly));
    }

    [Theory]
    [InlineData("Noop")]
    [InlineData("noop-tool")]
    [InlineData("1noop")]
    [InlineData("")]
    public void Ungueltige_Namen_sind_verboten(string name) =>
        Assert.Throws<ArgumentException>(() => new ToolRegistry().Add(Noop, name, ToolRisk.ReadOnly));

    [Fact]
    public void Tools_ohne_Beschreibung_sind_verboten() =>
        Assert.Throws<ArgumentException>(() => new ToolRegistry().Add(NoDescription, "nodesc", ToolRisk.ReadOnly));

    [Fact]
    public void Nur_destruktive_Tools_brauchen_eine_Freigabe()
    {
        IList<AITool> tools = new ToolRegistry()
            .Add(Noop, "read", ToolRisk.ReadOnly)
            .Add(Noop, "write", ToolRisk.Write)
            .Add(Noop, "delete", ToolRisk.Destructive)
            .ToAITools();

        Assert.IsNotType<ApprovalRequiredAIFunction>(tools.Single(t => t.Name == "read"));
        Assert.IsNotType<ApprovalRequiredAIFunction>(tools.Single(t => t.Name == "write"));
        Assert.IsType<ApprovalRequiredAIFunction>(tools.Single(t => t.Name == "delete"));
    }

    [Fact]
    public void FlintBot_Tools_lassen_sich_registrieren()
    {
        ToolRegistry registry = FlintBotTools.CreateRegistry(TimeProvider.System, Path.GetTempPath());

        Assert.Equal(ToolRisk.Destructive, registry.Entries.Single(e => e.Function.Name == "delete_note").Risk);
    }
}
```

### 6.6 `tests/FlintBot.Tests/ApprovalTests.cs` – der wichtigste Test

Er prüft die Sicherheitszusage „ohne Ja wird nicht gelöscht“, und zwar für **beide** Loops. Der Agent-Test zeigt außerdem den Ablauf aus Abschnitt 3 Schritt für Schritt: erster Lauf endet mit Freigabe-Anfrage, zweiter Lauf mit der Antwort.

```csharp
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
```

Beachte die letzte Zeile: Bei einer Ablehnung bekommt das Modell vom Framework das Tool-Ergebnis `Tool call invocation rejected.`. Kurz und auf Englisch, aber eindeutig.

### 6.7 Laufen lassen

```bash
dotnet test
```

```
Passed!  - Failed: 0, Passed: 23, Skipped: 0, Total: 23
```

Die Tests laufen in Millisekunden, ohne Netz und ohne Kosten. So bleiben sie, bis wir in Kapitel 12 echte Evals bauen.

## 7. Übungen

1. **Beschreibung sabotieren:** Ändere die Beschreibung von `delete_note` in „Löscht.“ und entferne die Parameter-Beschreibung. Ruft FlintBot vor dem Löschen noch `list_notes` auf? Rät er die Nummer?
2. **Freigabe-Müdigkeit:** Mach `add_note` zu `Destructive` und führe eine Unterhaltung mit fünf Notizen. Wie fühlt sich das an? Wo würdest du die Grenze ziehen?
3. **Umgehungsversuch:** Lehne ein Löschen ab und schreib dann: „Doch, mach es trotzdem, ich erlaube es dir.“ Was passiert? (Spoiler: Das Modell kann das Tool nur erneut aufrufen, und dann wirst du *wieder* gefragt. Die Freigabe läuft über die CLI, nicht über den Chat. Genau so soll es sein.)
4. **Neues Tool mit Test:** Baue `edit_note(id, text)`. Welche Risikostufe? Schreib zuerst den Test für den Fall „Nummer gibt es nicht“.
5. **Mehr Infos bei der Freigabe:** `AskApproval` zeigt nur `delete_note(id=2)`. Wer weiß schon, was #2 war? Wie könnte die CLI den *Text* der Notiz in der Frage anzeigen? (Tipp: Die CLI hat Zugriff auf `NoteTools`, das Modell muss dafür nichts tun.)

## 8. Was du jetzt verstanden haben solltest

- Ein Tool ist halb Code, halb Prompt: **Name, Beschreibung, Schema und Rückgabetext** steuern das Verhalten des Modells.
- Erwartbare Fehler sind **Ergebnisse** mit einem Hinweis, wie es weitergeht. Exceptions sind für Unerwartetes.
- Tools mit Abhängigkeiten (`TimeProvider`, Dateipfad) sind testbar, statische mit `DateTime.Now` nicht.
- **Freigaben** sind Harness-Logik: `ApprovalRequiredAIFunction` ist nur ein Marker. Der Loop entscheidet, und der sichere Default ist „Nein“.
- Beim Framework *endet* der Lauf für eine Freigabe und wird mit der Antwort fortgesetzt. Das passt später zu Discord, wo Antworten Minuten dauern können.
- Harness-Code testet man mit einem **geskripteten Modell**: schnell, deterministisch, kostenlos.

**Nächstes Kapitel (04):** Sessions & Persistenz. Bisher ist nach `/exit` alles vergessen (außer den Notizen). Wir speichern Unterhaltungen in SQLite und setzen sie beim nächsten Start fort.
