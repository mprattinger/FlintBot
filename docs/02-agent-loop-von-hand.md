# Kapitel 02 – Unter der Haube: der Agent-Loop von Hand

**Ziel:** FlintBot bekommt seine ersten zwei Tools (Uhrzeit, Würfel). Den Loop, der Tool-Calls ausführt, bauen wir zuerst **selbst**, direkt auf `IChatClient`. Danach geben wir dieselben Tools dem `ChatClientAgent` und vergleichen.

**Du lernst:** Nachrichtenliste und Rollen, `FunctionCallContent` / `FunctionResultContent`, wie ein Tool-Call technisch abläuft, warum ein Agent eine *Schleife* ist und was `FunctionInvokingChatClient` dir abnimmt.

---

## 1. Was ist ein Agent wirklich?

In Kapitel 01 war der Ablauf: Verlauf rein, Antwort raus. Mit Tools kommt eine zweite Möglichkeit dazu. Das Modell kann statt einer Antwort sagen: *„Ruf bitte für mich die Funktion X mit diesen Argumenten auf.“*

Das Modell führt **nichts** selbst aus. Es schreibt nur eine strukturierte Bitte. Ausführen, das Ergebnis zurück in den Verlauf legen und das Modell erneut fragen: Das ist Aufgabe des Harness.

```
           ┌────────────────────────────────────────────┐
           ▼                                            │
  Verlauf ──► Modell ──► Antwort enthält Tool-Calls? ──ja──► Tools ausführen,
                                │                           Ergebnisse an den
                                nein                        Verlauf anhängen
                                ▼
                          fertige Antwort
```

Das ist der ganze „Agent-Loop“. Alles Weitere (Approvals, Middleware, Kompaktierung …) hängt sich an Stellen dieser Schleife.

## 2. Die Rollen im Verlauf

Ein Verlauf ist eine `List<ChatMessage>`. Jede Nachricht hat eine **Rolle** und eine Liste von **Contents**:

| Rolle | Wer schreibt? | Typische Contents |
|-------|---------------|-------------------|
| `system` | wir (Harness) | `TextContent`: die Instruktionen |
| `user` | der Mensch | `TextContent` (später auch Bilder, Dateien) |
| `assistant` | das Modell | `TextContent` **oder** `FunctionCallContent` (Name, Argumente, `CallId`) |
| `tool` | wir (Harness) | `FunctionResultContent` (Ergebnis + dieselbe `CallId`) |

Eine Runde mit Tool sieht im Verlauf so aus:

```
[system]    Du bist FlintBot …
[user]      Wie spät ist es, und würfle mal einen W20.
[assistant] CALL get_current_time (id call_A) | CALL roll_dice {sides: 20} (id call_B)
[tool]      RESULT 2026-12-21T20:21:33+01:00 (id call_A) | RESULT 14 (id call_B)
[assistant] Es ist 20:21 Uhr. Dein W20 zeigt eine 14.
```

Wichtig:
- Die **`CallId`** verbindet Call und Ergebnis. Fehlt zu einem Call das Ergebnis, lehnt die API den nächsten Request ab.
- Das Modell kann **mehrere Calls auf einmal** schicken (parallele Tool-Calls). Alle Ergebnisse gehören in die Tool-Antwort.
- Auch die Tool-Nachrichten bleiben im Verlauf und werden bei jedem weiteren Aufruf mitgeschickt. Tool-Ergebnisse kosten also bei jeder weiteren Runde wieder Tokens.

## 3. Woher kennt das Modell die Tools?

Bei jedem Request schicken wir in den `ChatOptions.Tools` eine Liste von Tool-Definitionen mit: **Name**, **Beschreibung** und ein **JSON-Schema** der Parameter. Das Modell sieht von deinem Code *nur* diese drei Dinge.

`AIFunctionFactory.Create(...)` erzeugt diese Definition per Reflection aus einer normalen C#-Methode. Die `[Description]`-Attribute werden zu den Beschreibungen im Schema. **Beschreibungen sind Prompt-Text.** Sie entscheiden, ob und wie das Modell ein Tool benutzt. Mehr dazu in Kapitel 03.

## 4. Code

### 4.1 `src/FlintBot.Core/Tools/BasicTools.cs` (neu)

```csharp
using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Tools;

public static class BasicTools
{
    [Description("Liefert das aktuelle Datum und die aktuelle Uhrzeit (lokale Zeit) im ISO-8601-Format.")]
    public static string GetCurrentTime() => DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");

    [Description("Würfelt mit einem Würfel mit der angegebenen Anzahl Seiten und liefert die gewürfelte Zahl.")]
    public static int RollDice([Description("Anzahl der Seiten des Würfels, mindestens 2.")] int sides)
    {
        if (sides < 2)
            throw new ArgumentOutOfRangeException(nameof(sides), "Ein Würfel braucht mindestens 2 Seiten.");

        return Random.Shared.Next(1, sides + 1);
    }

    public static IList<AITool> All { get; } =
    [
        AIFunctionFactory.Create(GetCurrentTime, "get_current_time"),
        AIFunctionFactory.Create(RollDice, "roll_dice"),
    ];
}
```

Warum gerade diese zwei?
- **Uhrzeit:** Das Modell kann sie prinzipiell *nicht* wissen. Ohne Tool rät es oder sagt „weiß ich nicht“. Das ist der klassische Grund für Tools: Zugriff auf die Welt.
- **Würfel:** hat einen **Parameter** (Schema!) und einen **Fehlerfall**. Damit sehen wir, was mit Exceptions passiert.

### 4.2 `src/FlintBot.Core/Infrastructure/AI/ManualAgentLoop.cs` (neu)

Der Kern des Kapitels: ein Agent ohne Agent Framework, nur `IChatClient`.

```csharp
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.AI;

public sealed class ManualAgentLoop
{
    private const int MaxRounds = 8;

    private readonly IChatClient _chatClient;
    private readonly ChatOptions _options;
    private readonly Dictionary<string, AIFunction> _functions;

    public ManualAgentLoop(IChatClient chatClient, string instructions, IList<AITool> tools)
    {
        _chatClient = chatClient;
        _options = new ChatOptions { Tools = tools };
        _functions = tools.OfType<AIFunction>().ToDictionary(f => f.Name);
        History = [new ChatMessage(ChatRole.System, instructions)];
    }

    /// <summary>Der komplette Verlauf – das ist unsere "Session".</summary>
    public List<ChatMessage> History { get; }

    /// <summary>Optional: Einblick in jede Runde.</summary>
    public Action<string>? Trace { get; set; }

    /// <summary>Neue Unterhaltung: alles außer der System-Nachricht verwerfen.</summary>
    public void Reset() => History.RemoveRange(1, History.Count - 1);

    public async Task<string> RunAsync(string userInput, CancellationToken ct = default)
    {
        History.Add(new ChatMessage(ChatRole.User, userInput));

        for (int round = 1; round <= MaxRounds; round++)
        {
            // 1) Kompletten Verlauf + Tool-Definitionen ans Modell
            ChatResponse response = await _chatClient.GetResponseAsync(History, _options, ct);

            // 2) Antwort des Modells (Text oder Tool-Calls) in den Verlauf
            History.AddMessages(response);

            Trace?.Invoke($"Runde {round}: {History.Count} Nachrichten im Verlauf, " +
                          $"Tokens rein/raus: {response.Usage?.InputTokenCount}/{response.Usage?.OutputTokenCount}");

            // 3) Will das Modell Tools aufrufen?
            List<FunctionCallContent> calls = response.Messages
                .SelectMany(m => m.Contents)
                .OfType<FunctionCallContent>()
                .ToList();

            if (calls.Count == 0)
                return response.Text;            // nein -> fertig

            // 4) Ja -> alle Calls ausführen, Ergebnisse als EINE Tool-Nachricht anhängen
            var results = new List<AIContent>();
            foreach (FunctionCallContent call in calls)
            {
                Trace?.Invoke($"  Tool-Call: {call.Name}({FormatArgs(call)})");
                object? result = await InvokeAsync(call, ct);
                Trace?.Invoke($"  Ergebnis:  {result}");
                results.Add(new FunctionResultContent(call.CallId, result));
            }

            History.Add(new ChatMessage(ChatRole.Tool, results));
            // ... und zurück zu 1)
        }

        return $"[Abbruch] Nach {MaxRounds} Runden immer noch Tool-Calls – Schleife gestoppt.";
    }

    private async Task<object?> InvokeAsync(FunctionCallContent call, CancellationToken ct)
    {
        // Das Modell kann sich Tool-Namen ausdenken -> nie blind vertrauen
        if (!_functions.TryGetValue(call.Name, out AIFunction? function))
            return $"Fehler: Es gibt kein Tool namens '{call.Name}'.";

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

    private static string FormatArgs(FunctionCallContent call) =>
        call.Arguments is null
            ? ""
            : string.Join(", ", call.Arguments.Select(kv => $"{kv.Key}={kv.Value}"));
}
```

Drei Harness-Entscheidungen stecken schon in diesen ~80 Zeilen:

1. **`MaxRounds`:** Ohne Obergrenze kann ein Modell endlos Tools aufrufen, und jede Runde kostet Geld. Jeder ernsthafte Harness hat so eine Bremse.
2. **Unbekannte Tools:** Das Modell kann halluzinieren. Wir antworten mit einem Fehler statt abzustürzen.
3. **Exceptions → Tool-Ergebnis:** Der Lauf bricht nicht ab. Das Modell erfährt, *was* schiefging, und kann sich korrigieren. Wie viel Detail man dem Modell zeigt, ist eine Sicherheitsfrage (Kapitel 16): Stacktraces oder interne Pfade gehören nicht hinein.

### 4.3 `FlintBotAgentFactory.cs` – Tools durchreichen

```csharp
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.AI;

public static class FlintBotAgentFactory
{
    public const string Instructions = """
        Du bist FlintBot, ein persönlicher Assistent.
        Antworte auf Deutsch, knapp und präzise.
        Wenn du etwas nicht weißt, sag das ehrlich, statt zu raten.
        Nutze deine Tools, wenn du aktuelle Informationen brauchst, statt zu raten.
        """;

    public static AIAgent Create(IChatClient chatClient, IList<AITool>? tools = null) =>
        new ChatClientAgent(chatClient, instructions: Instructions, name: "FlintBot", tools: tools);
}
```

### 4.4 `src/FlintBot.Cli/Program.cs` – zwei Modi

Mit `--hand` läuft unser eigener Loop (inklusive Trace und `/verlauf`), ohne läuft wie bisher der `ChatClientAgent`, jetzt mit Tools.

```csharp
using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Configurations;
using FlintBot.Core.Tools;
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

IChatClient chatClient = ChatClientFactory.CreateAzure(azure);

// Variante A: Framework (ChatClientAgent macht den Loop selbst)
AIAgent agent = FlintBotAgentFactory.Create(chatClient, BasicTools.All);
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
```

> Unser Loop ist bewusst **nicht gestreamt**. Beim Streaming kommen Tool-Calls in Bruchstücken (Name, dann Argument-JSON Stück für Stück) und müssen erst zusammengesetzt werden. Das ist lösbar (`GetStreamingResponseAsync(...)` + `ToChatResponseAsync()`), lenkt hier aber vom Kern ab.

### 4.5 `ChatClientFactory.cs` – Reasoning abschalten

Ohne diese Änderung antwortet Foundry beim ersten Request mit Tools so:

```
HTTP 400 (invalid_request_error)
Parameter: reasoning_effort
Function tools with reasoning_effort are not supported for gpt-6-luna in /v1/chat/completions.
To use function tools, use /v1/responses or set reasoning_effort to 'none'.
```

Wir schicken zwar gar kein `reasoning_effort` mit. Luna ist aber ein Reasoning-Modell und nimmt dann serverseitig einen Default an. Über die Chat-Completions-API sind Tools nur **ohne** Reasoning erlaubt. Also schalten wir es explizit ab, und zwar in der Factory, weil das eine Eigenheit *dieses Modells* ist. Loop und Agent darüber müssen davon nichts wissen:

```csharp
// OpenAI-SDK-ChatClient -> neutrale IChatClient-Abstraktion
return client.GetChatClient(options.Deployment).AsIChatClient()
    .AsBuilder()
    // GPT-6 Luna denkt per Default nach (Reasoning). Über /chat/completions sind Tools
    // aber nur ohne Reasoning erlaubt -> explizit abschalten, sofern der Aufrufer nichts setzt.
    .ConfigureOptions(o => o.Reasoning ??= new ReasoningOptions { Effort = ReasoningEffort.None })
    .Build();
```

`AsBuilder()…Build()` ist die **Pipeline** von Microsoft.Extensions.AI: Um einen `IChatClient` legen sich weitere `IChatClient`s, die jeden Request verändern oder beobachten können. Hier setzt `ConfigureOptions` die Option bei jedem Aufruf, auch beim `ChatClientAgent`. Dasselbe Muster nutzen wir in Kapitel 06 für Logging, Kosten und Guardrails.

> **Der Preis:** Ohne Reasoning „denkt“ Luna vor dem Antworten nicht nach. Für Uhrzeit und Würfel ist das egal, bei mehrstufigen Aufgaben merkt man es. Die Alternative ist die **Responses-API** (`/v1/responses`), die Reasoning *und* Tools kann. Sie speichert den Verlauf aber standardmäßig serverseitig, und das widerspricht unserem Prinzip „Wir besitzen den Verlauf“. Wir schauen sie uns beim Modell-Router (Kapitel 11) genauer an.

## 5. Ausprobieren

```bash
cd src/FlintBot.Cli
dotnet run -- --hand
```

```
Du> Wie spät ist es?
  · Runde 1: 3 Nachrichten im Verlauf, Tokens rein/raus: 182/15
  ·   Tool-Call: get_current_time()
  ·   Ergebnis:  2026-12-21T20:21:33+01:00
  · Runde 2: 5 Nachrichten im Verlauf, Tokens rein/raus: 225/14
FlintBot> Es ist 20:21 Uhr.

Du> Würfle einen W20 und einen W6.
Du> Würfle einen Würfel mit einer Seite.
Du> /verlauf
```

Achte auf:
- **Zwei Modell-Aufrufe für eine Frage.** Ein Tool-Call kostet immer eine zusätzliche Runde.
- **Tokens rein** wachsen von Runde zu Runde, weil jedes Mal der ganze Verlauf mitgeht (siehe Übung 3 aus Kapitel 01).
- Bei „W20 und W6“ kommen vermutlich **zwei Calls in einer Runde**.
- Beim Würfel mit einer Seite sieht das Modell die Fehlermeldung und erklärt sie dir, oder es versucht es mit einem gültigen Wert erneut.

Dann zum Vergleich ohne `--hand`:

```bash
dotnet run
```

Dieselben Fragen funktionieren, aber ohne Trace: Der `ChatClientAgent` hat den Loop intern erledigt.

## 6. Was `ChatClientAgent` dir abnimmt

Wenn ein `ChatClientAgent` Tools bekommt, schaltet er automatisch einen **`FunctionInvokingChatClient`** (aus Microsoft.Extensions.AI) vor deinen `IChatClient`. Das ist genau unsere Schleife, nur produktionsreif:

| Unser `ManualAgentLoop` | `FunctionInvokingChatClient` |
|-------------------------|------------------------------|
| `MaxRounds = 8` | `MaximumIterationsPerRequest` |
| Calls nacheinander | `AllowConcurrentInvocation` für parallele Ausführung |
| Exception → `"Fehler: …"` | Exception → `"Error: Function failed."`, Details nur mit `IncludeDetailedErrors = true` |
| Unbekanntes Tool → Fehlertext | Unbekanntes Tool → `Error: Requested function "…" not found.` |
| kein Streaming | Streaming inklusive Tool-Calls |
| System-Nachricht steht im Verlauf | Instruktionen werden bei jedem Lauf vorangestellt, die Session speichert nur User/Assistant/Tool |
| — | Hooks für **Approvals** und Function-Middleware (Kapitel 03 und 06) |

Der Unterschied bei Fehlern ist bewusst: Standardmäßig verrät das Framework dem Modell **nicht**, was die Exception sagte. Sicher ist das, aber das Modell kann sich dann nicht selbst korrigieren. Probier im Normalmodus den Würfel mit einer Seite. FlintBot weiß nur, *dass* es schiefging, nicht *warum*. Wie man das gezielt löst (sprechende Fehler als Rückgabewert statt Exceptions), behandeln wir in Kapitel 03.

## 7. Übungen

1. **Tool ohne Beschreibung:** Entferne das `[Description]` von `RollDice` und vom Parameter. Ruft das Modell das Tool trotzdem richtig auf? Was passiert, wenn du die Methode in `Foo` umbenennst?
2. **Endlosschleife provozieren:** Setz `MaxRounds` auf 2 und frag: „Würfle so lange einen W6, bis eine 6 kommt.“ Was passiert, und wie würdest du dem Nutzer den Abbruch erklären?
3. **CallId kaputt machen:** Gib in `FunctionResultContent` absichtlich eine falsche `CallId` zurück. Welche Fehlermeldung kommt von der API? (Das zeigt: Der Verlauf hat feste Strukturregeln.)
4. **Detail-Fehler einschalten:** Baue in `FlintBotAgentFactory` den Client selbst zusammen:
   ```csharp
   var withTools = chatClient.AsBuilder()
       .UseFunctionInvocation(configure: f => f.IncludeDetailedErrors = true)
       .Build();
   ```
   und gib `withTools` an den `ChatClientAgent`. Antwortet FlintBot beim Ein-Seiten-Würfel jetzt anders?
5. **Eigenes Tool:** Füge ein drittes Tool hinzu, z. B. `get_weekday(date)` oder einen Taschenrechner. Achte darauf, was das Modell lieber selbst „im Kopf“ rechnet und wann es das Tool nimmt.

## 8. Was du jetzt verstanden haben solltest

- Ein Agent ist eine **Schleife**: Modell fragen → Tool-Calls ausführen → Ergebnisse anhängen → erneut fragen, bis eine Textantwort kommt.
- Das Modell **führt nie Code aus**. Es schreibt strukturierte Bitten, und der Harness entscheidet, ob und wie sie ausgeführt werden. Genau hier setzen später Approvals und Sicherheit an.
- Tool-Definitionen (Name, Beschreibung, Schema) sind Prompt. Tool-Ergebnisse sind Verlauf und kosten bei jeder weiteren Runde Tokens.
- `ChatClientAgent` + `FunctionInvokingChatClient` machen dasselbe wie unser Loop, aber mit Streaming, Parallelität, sicheren Fehler-Defaults und Erweiterungspunkten.

**Nächstes Kapitel (03):** Tools richtig bauen: gute Beschreibungen, Fehler als Ergebnis, eine Tool-Registry und die erste Human-in-the-Loop-Freigabe.
