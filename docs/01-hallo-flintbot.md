# Kapitel 01 – Hallo FlintBot

**Ziel:** Eine Konsolen-REPL, in der du mit FlintBot (GPT‑6 Luna in Azure Foundry) chattest – mit Streaming und einem Gedächtnis innerhalb der Unterhaltung.

**Du lernst:** die Schichten eines Agenten, Konfiguration & Secrets, `IChatClient`, `ChatClientAgent`, `AgentSession`.

---

## 1. Die Schichten – was baust du eigentlich?

```
Deine REPL (Harness)          ← liest Eingaben, verwaltet Sessions, gibt aus
   └─ AIAgent / ChatClientAgent  ← Instruktionen, Session, (später) Tools, Middleware
        └─ IChatClient            ← neutrale Abstraktion (Microsoft.Extensions.AI)
             └─ OpenAI ChatClient  ← SDK, spricht HTTP
                  └─ Foundry-Deployment "luna"
```

Wichtigste Erkenntnis vorab: **Das Modell ist zustandslos.** Bei jedem Aufruf wird der *komplette* bisherige Verlauf erneut geschickt. Das „Gedächtnis“ einer Unterhaltung ist schlicht eine Liste von Nachrichten, die *wir* (bzw. die Session) mitführen. Genau dieser Teil ist der Kern des Harness – und deshalb nutzen wir die Chat-Completions-API und nicht serverseitig gespeicherte Threads.

## 2. Modell in Foundry bereitstellen

1. Im Foundry-Portal ein Projekt öffnen/anlegen.
2. Modellkatalog → **gpt-6-luna** (oder die Luna-Version, die du nimmst) → *Bereitstellen*, Typ *Global Standard*.
3. **Deployment-Name** merken – Vorschlag: `luna`. Im Code verwenden wir immer den Deployment-Namen, nicht den Modellnamen.
4. Endpoint notieren: die Basis-URL der Ressource, z. B. `https://<ressource>.openai.azure.com/` (ohne `/openai/deployments/...`-Pfad).

**Authentifizierung – zwei Wege:**
- **API-Key** (einfachster Start): Key aus den Deployment-Details.
- **Entra ID** (empfohlen, später Standard): `az login`, und deinem Benutzer die Rolle *Cognitive Services OpenAI User* auf der Ressource geben. Dann braucht der Code keinen Key.

Der Code unten unterstützt beides: Ist ein ApiKey konfiguriert, wird er genutzt, sonst Entra ID.

## 3. Solution anlegen

Voraussetzung: .NET 10 SDK. Im Repo-Ordner (Git ist bereits initialisiert):

```bash
dotnet new gitignore
dotnet new sln -n FlintBot

dotnet new classlib -n FlintBot.Core -o src/FlintBot.Core
dotnet new console  -n FlintBot.Cli  -o src/FlintBot.Cli
dotnet sln add src/FlintBot.Core src/FlintBot.Cli
dotnet add src/FlintBot.Cli reference src/FlintBot.Core

# Core: Agent Framework + Azure OpenAI
dotnet add src/FlintBot.Core package Microsoft.Agents.AI
dotnet add src/FlintBot.Core package Microsoft.Agents.AI.OpenAI --prerelease
dotnet add src/FlintBot.Core package Azure.AI.OpenAI --prerelease
dotnet add src/FlintBot.Core package Azure.Identity

# Cli: Konfiguration
dotnet add src/FlintBot.Cli package Microsoft.Extensions.Configuration.Json
dotnet add src/FlintBot.Cli package Microsoft.Extensions.Configuration.UserSecrets
dotnet add src/FlintBot.Cli package Microsoft.Extensions.Configuration.EnvironmentVariables
dotnet add src/FlintBot.Cli package Microsoft.Extensions.Configuration.Binder
```

> `--prerelease` nur nutzen, wenn es noch keine stabile Version des Pakets gibt.
> Falls `AsIChatClient()` später nicht gefunden wird: `dotnet add src/FlintBot.Core package Microsoft.Extensions.AI.OpenAI`.

Die automatisch erzeugte `Class1.cs` in Core löschen.

## 4. Code

### `src/FlintBot.Core/AzureOpenAIOptions.cs`

```csharp
namespace FlintBot.Core;

public sealed class AzureOpenAIOptions
{
    public const string Section = "Models:Azure";

    public string Endpoint { get; set; } = "";
    public string Deployment { get; set; } = "";
    public string? ApiKey { get; set; }
}
```

### `src/FlintBot.Core/ChatClientFactory.cs`

Hier entsteht die Stelle, an der später auch Qwen (llama.cpp) eingehängt wird – alles darüber kennt nur `IChatClient`.

```csharp
using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

namespace FlintBot.Core;

public static class ChatClientFactory
{
    public static IChatClient CreateAzure(AzureOpenAIOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Endpoint) || string.IsNullOrWhiteSpace(options.Deployment))
            throw new InvalidOperationException(
                $"'{AzureOpenAIOptions.Section}:Endpoint' und ':Deployment' müssen gesetzt sein.");

        var endpoint = new Uri(options.Endpoint);

        AzureOpenAIClient client = string.IsNullOrWhiteSpace(options.ApiKey)
            ? new AzureOpenAIClient(endpoint, new DefaultAzureCredential())
            : new AzureOpenAIClient(endpoint, new AzureKeyCredential(options.ApiKey));

        // OpenAI-SDK-ChatClient -> neutrale IChatClient-Abstraktion
        return client.GetChatClient(options.Deployment).AsIChatClient();
    }
}
```

### `src/FlintBot.Core/FlintBotAgentFactory.cs`

```csharp
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FlintBot.Core;

public static class FlintBotAgentFactory
{
    public const string Instructions = """
        Du bist FlintBot, ein persönlicher Assistent.
        Antworte auf Deutsch, knapp und präzise.
        Wenn du etwas nicht weißt, sag das ehrlich, statt zu raten.
        """;

    public static AIAgent Create(IChatClient chatClient) =>
        new ChatClientAgent(chatClient, instructions: Instructions, name: "FlintBot");
}
```

### `src/FlintBot.Cli/Program.cs`

```csharp
using FlintBot.Core;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

// 1) Konfiguration: appsettings.json < User Secrets < Umgebungsvariablen (FLINTBOT_...)
IConfiguration config = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: true)
    .AddUserSecrets<Program>()
    .AddEnvironmentVariables(prefix: "FLINTBOT_")
    .Build();

var azure = config.GetSection(AzureOpenAIOptions.Section).Get<AzureOpenAIOptions>()
            ?? throw new InvalidOperationException($"Abschnitt '{AzureOpenAIOptions.Section}' fehlt.");

// 2) Modell -> Agent
IChatClient chatClient = ChatClientFactory.CreateAzure(azure);
AIAgent agent = FlintBotAgentFactory.Create(chatClient);

// 3) Session = Verlauf dieser Unterhaltung
AgentSession session = await agent.CreateSessionAsync();

Console.WriteLine("FlintBot ist bereit. /neu = neue Unterhaltung, /exit = beenden.");

// 4) Die REPL – dein erster, winziger Harness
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
```

## 5. Secrets setzen & starten

```bash
cd src/FlintBot.Cli
dotnet user-secrets init
dotnet user-secrets set "Models:Azure:Endpoint"   "https://<ressource>.openai.azure.com/"
dotnet user-secrets set "Models:Azure:Deployment" "luna"
dotnet user-secrets set "Models:Azure:ApiKey"     "<key>"   # weglassen für Entra ID
dotnet run
```

User Secrets liegen außerhalb des Repos – der Key landet so nie in Git.

Test:
```
Du> Ich heiße Michael und baue gerade einen Agenten.
Du> Wie heiße ich und was mache ich?
Du> /neu
Du> Wie heiße ich?
```
Nach `/neu` sollte FlintBot es nicht mehr wissen – die Session (der Verlauf) wurde ersetzt.

## 6. Übungen

1. **Zustandslosigkeit sehen:** Ruf `agent.RunStreamingAsync(input)` *ohne* `session` auf. Was passiert ab der zweiten Frage – und warum?
2. **Persönlichkeit:** Ändere die `Instructions` (z. B. Ton, Antwortlänge, „nenne mich beim Vornamen“). Wie stark verändert sich das Verhalten?
3. **Kosten-Gefühl:** Führe eine lange Unterhaltung. Überlege: Wenn jeder Aufruf den ganzen Verlauf schickt – wie wachsen Tokens und Kosten mit der Länge? (Messen wir in Kapitel 06.)
4. **Fehlerfälle:** Falscher Deployment-Name, falscher Key. Wie sehen die Fehler aus? Ein guter Harness übersetzt sie später in verständliche Meldungen.

## 7. Was du jetzt verstanden haben solltest

- Ein Agent = Modell + Instruktionen + Verlauf (+ später Tools) in einer Schleife.
- `IChatClient` entkoppelt FlintBot vom Anbieter – Foundry heute, Qwen morgen.
- Die Session ist der Verlauf; das Modell selbst merkt sich nichts.

**Nächstes Kapitel (02):** Wir bauen den Agent-Loop einmal komplett von Hand – mit einem Tool – und sehen, was `ChatClientAgent` uns abnimmt.
