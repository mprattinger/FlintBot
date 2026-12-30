# Kapitel 05 – Der erste Kanal: Discord

**Ziel:** Du schreibst FlintBot auf Discord eine Direktnachricht, und er antwortet. Er läuft dafür als eigener Dienst, zuerst auf deinem Rechner, dann per Docker auf dem Server. Die CLI bleibt daneben erhalten.

**Du lernst:** wie man Kanäle vom Agenten trennt, wie ein Worker-Service aufgebaut ist, warum eine Allowlist vor allem anderen kommt, was passiert, wenn zwei Nachrichten gleichzeitig eintreffen, und wie Freigaben ohne Konsole funktionieren.

---

## 1. Was sich gegenüber der CLI ändert

| | CLI | Discord |
|-|-----|---------|
| **Wer schreibt?** | nur du | jeder, der den Bot findet |
| **Wann?** | immer eine Eingabe nach der anderen | jederzeit, auch mehrere gleichzeitig |
| **Antwort** | Wort für Wort (Streaming) | ganze Nachrichten, höchstens 2000 Zeichen |
| **Freigabe** | `Console.ReadLine()` wartet | die Antwort kommt als neue Nachricht, vielleicht erst morgen |
| **Laufzeit** | bis `/exit` | durchgehend |

Der Agent merkt davon nichts. Alles in dieser Tabelle ist Harness.

```
 Discord ──► DiscordChannel ──► MessageHandler ──► AIAgent
             (IChannel)         1. Allowlist
                                2. Sperre pro Unterhaltung
                                3. Session laden
                                4. Agent laufen lassen
                                5. speichern
 Discord ◄── IReplyTarget ◄──── 6. antworten
```

Links steht, was nur Discord betrifft. Der `MessageHandler` gilt für jeden Kanal. Kommt in Kapitel 15 das Web dazu, sind Allowlist, Sperre und Freigaben schon da.

> **Warum wird die CLI kein `IChannel`?** Sie streamt und fragt Freigaben mitten im Lauf ab. Beides müssten wir ihr wegnehmen, nur damit sie in die Schnittstelle passt. Sie bleibt unser Entwicklungswerkzeug und teilt sich mit dem Host den ganzen Kern.

## 2. Entscheidung: Discord.Net oder NetCord?

Diese Frage war in der Roadmap offen. Stand Dezember 2026:

| | Discord.Net | NetCord |
|-|-------------|---------|
| Version | 3.20.2, stabil | 1.0.0-beta.32 |
| Verbreitung | groß, viele Beispiele | kleiner, wächst |
| Stil | älter, Events | moderner, gute Host-Integration |

Wir nehmen **Discord.Net**, weil es stabil ist und du zu fast jedem Problem eine Antwort findest. Die Wahl ist nicht endgültig: Nur das Projekt `FlintBot.Channels.Discord` kennt die Bibliothek.

## 3. Den Bot bei Discord anlegen

1. Im [Developer Portal](https://discord.com/developers/applications) **New Application** wählen und „FlintBot“ nennen.
2. Unter **Installation** den *Install Link* auf **None** stellen, danach unter **Bot** den Schalter **Public Bot** ausschalten. So kann nur du den Bot einladen.
3. Unter **Bot** auf **Reset Token** klicken und das Token kopieren. Es wird nur einmal angezeigt.
4. Die **Privileged Gateway Intents** bleiben **alle aus**. Den Text von Direktnachrichten bekommt ein Bot auch ohne *Message Content Intent*.
5. Unter **OAuth2 → URL Generator** den Scope `bot` anhaken, Berechtigungen leer lassen, die URL öffnen und den Bot auf einen eigenen Server einladen (notfalls einen leeren anlegen). Direktnachrichten klappen erst, wenn ihr einen gemeinsamen Server habt.

Das Token kommt in die User Secrets, **nie ins Repo**. Wer es hat, *ist* dein Bot. Ist es doch einmal irgendwo gelandet, sofort wieder **Reset Token**.

## 4. Code

```
src/FlintBot.Core/Infrastructure/Channels/
  IChannel.cs               (neu: die Schnittstellen)
  UserAllowlist.cs          (neu)
  MessageSplitter.cs        (neu)
  MessageHandler.cs         (neu: das Herzstück)
src/FlintBot.Core/Infrastructure/Tools/
  NoteTools.cs              (Sperre ergänzt)
src/FlintBot.Channels.Discord/   (neues Projekt)
  DiscordOptions.cs
  DiscordReplyTarget.cs
  DiscordChannel.cs
src/FlintBot.Host/               (neues Projekt)
  ChannelWorker.cs
  Program.cs
Dockerfile, .dockerignore, compose.yaml
```

### 4.1 Projekte anlegen

```bash
dotnet new classlib -o src/FlintBot.Channels.Discord -f net11.0
dotnet new worker -o src/FlintBot.Host -f net11.0

dotnet add src/FlintBot.Channels.Discord package Discord.Net.WebSocket
dotnet add src/FlintBot.Channels.Discord reference src/FlintBot.Core
dotnet add src/FlintBot.Host reference src/FlintBot.Core src/FlintBot.Channels.Discord

dotnet sln add --include-references false src/FlintBot.Channels.Discord src/FlintBot.Host
```

`Class1.cs` und `Worker.cs` aus den Vorlagen kannst du löschen. Ohne `--include-references false` will `dotnet sln add` auch das referenzierte `FlintBot.Core` noch einmal aufnehmen und bricht ab.

Trage in `FlintBot.Host.csproj` **dieselbe `UserSecretsId` wie in der CLI** ein. Dann gelten deine Azure-Zugangsdaten sofort auch für den Host:

```xml
<Project Sdk="Microsoft.NET.Sdk.Worker">

  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <!-- dieselbe Id wie in FlintBot.Cli: Beide Programme teilen sich die User Secrets -->
    <UserSecretsId>c27aee0b-446a-4b3c-aadc-677f2ef22889</UserSecretsId>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.Hosting" Version="11.0.1" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\FlintBot.Channels.Discord\FlintBot.Channels.Discord.csproj" />
    <ProjectReference Include="..\FlintBot.Core\FlintBot.Core.csproj" />
  </ItemGroup>

</Project>
```

### 4.2 `IChannel.cs`

```csharp
using FlintBot.Core.Infrastructure.Persistence;

namespace FlintBot.Core.Infrastructure.Channels;

/// <summary>Eine eingehende Nachricht. Wer schreibt, steht im Scope, wohin die Antwort geht, in Reply.</summary>
public sealed record IncomingMessage(SessionScope Scope, string Text, IReplyTarget Reply);

/// <summary>Der Rückweg zum Nutzer. Limits und Formatierung sind Sache des Kanals.</summary>
public interface IReplyTarget
{
    Task SendAsync(string text, CancellationToken ct = default);

    /// <summary>Zeigt "tippt gerade" an, bis das Ergebnis verworfen (Dispose) wird.</summary>
    IDisposable ShowTyping();
}

/// <summary>Ein Kanal nimmt Nachrichten an und reicht sie weiter. Mehr weiß er nicht.</summary>
public interface IChannel
{
    /// <summary>Läuft, bis ct abgebrochen wird. onMessage wirft nicht.</summary>
    Task RunAsync(Func<IncomingMessage, CancellationToken, Task> onMessage, CancellationToken ct);
}
```

Der `SessionScope` aus Kapitel 04 zahlt sich aus: Er sagt bereits, wer über welchen Kanal schreibt. Und `IReplyTarget` hängt an der *Nachricht*, nicht am Kanal. Deshalb kann eine Antwort nicht beim Falschen landen.

### 4.3 `UserAllowlist.cs`

```csharp
using FlintBot.Core.Infrastructure.Persistence;

namespace FlintBot.Core.Infrastructure.Channels;

/// <summary>Wer darf mit FlintBot reden? Einträge haben die Form "kanal:nutzer-id". Leer heißt: niemand.</summary>
public sealed class UserAllowlist(IEnumerable<string> entries)
{
    private readonly HashSet<string> _entries = entries.Select(e => e.Trim()).ToHashSet(StringComparer.Ordinal);

    public int Count => _entries.Count;

    public bool IsAllowed(SessionScope scope) => _entries.Contains($"{scope.Channel}:{scope.UserId}");
}
```

**Leer heißt niemand**, nicht jeder. Vergisst du die Einstellung, schweigt FlintBot. Das ist lästig, aber ungefährlich. Der Kanal gehört zum Eintrag, weil die Nutzer-Nummer 1 im Web jemand anderes ist als auf Discord.

### 4.4 `MessageSplitter.cs`

```csharp
namespace FlintBot.Core.Infrastructure.Channels;

public static class MessageSplitter
{
    /// <summary>Teilt Text in Stücke mit höchstens maxLength Zeichen, möglichst am Zeilenende, sonst am Leerzeichen.</summary>
    public static IReadOnlyList<string> Split(string text, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 2);

        var parts = new List<string>();
        string rest = text.Trim();

        while (rest.Length > maxLength)
        {
            int cut = FindCut(rest, maxLength);
            parts.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
            parts.Add(rest);
        return parts;
    }

    private static int FindCut(string text, int maxLength)
    {
        // Ein Umbruch ganz am Anfang ergäbe ein winziges Stück: erst ab der Hälfte suchen.
        int half = maxLength / 2;

        int newline = text.LastIndexOf('\n', maxLength);
        if (newline >= half) return newline;

        int space = text.LastIndexOf(' ', maxLength);
        if (space >= half) return space;

        // Notfalls hart trennen, aber nie mitten in einem Emoji (zwei char = Surrogatpaar).
        return char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength;
    }
}
```

Discord lehnt Nachrichten über 2000 Zeichen ab, und ein Modell schreibt gern mehr. Die Klasse liegt im Core, weil auch andere Messenger Limits haben.

### 4.5 `MessageHandler.cs`

```csharp
using System.Collections.Concurrent;
using System.Text.Json;
using FlintBot.Core.Infrastructure.Persistence;
using FlintBot.Core.Infrastructure.Sessions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace FlintBot.Core.Infrastructure.Channels;

/// <summary>Verarbeitet Nachrichten aus allen Kanälen: prüfen, Session laden, Agent laufen lassen, speichern, antworten.</summary>
public sealed class MessageHandler(
    AIAgent agent,
    ConversationManager conversations,
    UserAllowlist allowlist,
    ILogger<MessageHandler> logger)
{
    private readonly ConcurrentDictionary<SessionScope, SemaphoreSlim> _locks = new();

    // Nach "/neu" gibt es noch keine Zeile in der Datenbank. Bis zum ersten Speichern merken wir uns das hier.
    private readonly ConcurrentDictionary<SessionScope, bool> _startNew = new();

    public async Task HandleAsync(IncomingMessage message, CancellationToken ct = default)
    {
        // Erste Zeile, vor allem anderen: Fremde kosten keine Tokens und bekommen keine Antwort.
        if (!allowlist.IsAllowed(message.Scope))
        {
            logger.LogWarning("Abgewiesen: {Channel}:{UserId}", message.Scope.Channel, message.Scope.UserId);
            return;
        }

        // Pro Unterhaltung nur ein Lauf gleichzeitig. Verschiedene Nutzer warten nicht aufeinander.
        SemaphoreSlim gate = _locks.GetOrAdd(message.Scope, _ => new SemaphoreSlim(1, 1));
        try
        {
            await gate.WaitAsync(ct);
            try
            {
                await ProcessAsync(message, ct);
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // FlintBot wird beendet.
        }
        catch (Exception ex)
        {
            // Details gehören ins Log, nicht in den Chat.
            logger.LogError(ex, "Fehler bei einer Nachricht von {Channel}:{UserId}", message.Scope.Channel, message.Scope.UserId);
            await TrySendErrorAsync(message.Reply, ct);
        }
    }

    private async Task ProcessAsync(IncomingMessage message, CancellationToken ct)
    {
        string text = message.Text.Trim();
        if (text.Length == 0)
        {
            await message.Reply.SendAsync("Ich kann bisher nur Text lesen.", ct);
            return;
        }

        if (text.ToLowerInvariant() is "/neu" or "!neu")
        {
            _startNew[message.Scope] = true;
            await message.Reply.SendAsync("Neue Unterhaltung. Worum geht es?", ct);
            return;
        }

        string answer;
        using (message.Reply.ShowTyping())
        {
            Conversation conversation = await LoadAsync(message.Scope, ct);
            ChatMessage next = CreateNextMessage(conversation.PendingApprovals, text);

            AgentResponse response = await agent.RunAsync(next, conversation.Session, cancellationToken: ct);

            // Erst speichern, dann antworten: Auf eine Freigabe-Frage kann sofort ein "ja" kommen.
            await conversations.SaveAsync(conversation, ct);
            _startNew.TryRemove(message.Scope, out _);

            answer = CreateAnswer(response.Text, conversation.PendingApprovals);
        }

        await message.Reply.SendAsync(answer, ct);
    }

    private async Task<Conversation> LoadAsync(SessionScope scope, CancellationToken ct)
    {
        if (_startNew.ContainsKey(scope))
            return await conversations.StartNewAsync(scope, ct);

        try
        {
            return await conversations.ResumeLatestAsync(scope, ct);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            logger.LogWarning(ex, "Letzte Unterhaltung ist nicht lesbar, ich beginne eine neue.");
            return await conversations.StartNewAsync(scope, ct);
        }
    }

    // Wartet eine Freigabe, sind "ja" und "nein" die Antwort darauf.
    // Alles andere ist eine normale Nachricht: Das Framework wertet die offene Anfrage dann als Nein (Kapitel 04).
    private static ChatMessage CreateNextMessage(IReadOnlyList<ToolApprovalRequestContent> pending, string text)
    {
        bool? approved = text.ToLowerInvariant().TrimEnd('.', '!') switch
        {
            "ja" or "j" => true,
            "nein" or "n" => false,
            _ => null
        };

        return pending.Count > 0 && approved is { } decision
            ? new ChatMessage(ChatRole.User, pending.Select(r => (AIContent)r.CreateResponse(decision)).ToList())
            : new ChatMessage(ChatRole.User, text);
    }

    private static string CreateAnswer(string text, IReadOnlyList<ToolApprovalRequestContent> pending)
    {
        if (pending.Count == 0)
            return string.IsNullOrWhiteSpace(text) ? "(keine Antwort)" : text;

        IEnumerable<string> calls = pending.Select(r => $"- {Describe(r.ToolCall as FunctionCallContent)}");
        return $"{text}\n\n⚠ Ich möchte ausführen:\n{string.Join("\n", calls)}\nErlauben? Antworte mit **ja** oder **nein**.".Trim();
    }

    private static string Describe(FunctionCallContent? call) => call is null
        ? "(unbekannter Aufruf)"
        : $"{call.Name}({string.Join(", ", call.Arguments?.Select(kv => $"{kv.Key}={kv.Value}") ?? [])})";

    private async Task TrySendErrorAsync(IReplyTarget reply, CancellationToken ct)
    {
        try
        {
            await reply.SendAsync("Da ist etwas schiefgegangen. Versuch es bitte noch einmal.", ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Auch die Fehlermeldung ließ sich nicht senden.");
        }
    }
}
```

Worauf es ankommt:

- **Die Allowlist ist die erste Zeile.** Fremde kosten keine Tokens und bekommen keine Antwort, auch kein „Zugriff verweigert“. Im Log steht ihre ID. So findest du gleich deine eigene.
- **Die Sperre pro Scope.** Schreibst du schnell zwei Nachrichten, laden ohne Sperre beide denselben alten Verlauf, und wer zuletzt speichert, überschreibt den anderen. Mit Sperre kennt der zweite Lauf den ersten. Andere Nutzer haben eine eigene Sperre und warten nicht mit.
- **Die Session kommt jedes Mal aus der Datenbank.** Der Handler hält keine Unterhaltungen im Speicher, also ist ein Neustart kein Sonderfall. Einzige Ausnahme: Ein `/neu`, auf das noch keine Nachricht folgte, geht dabei verloren.
- **Freigaben sind einfach die nächste Nachricht.** Wir warten nirgends auf das „ja“. Der Lauf endet, die Anfrage steht in der Session, und die nächste Nachricht findet sie über `PendingApprovals` aus deiner Übung 3. Genau dafür haben wir offene Freigaben in Kapitel 04 speicherbar gemacht.
- **Nur ein klares „ja“ zählt.** „Ja, aber erst morgen“ ist keine Freigabe, sondern eine normale Nachricht, und die offene Anfrage verfällt als Nein.
- **Fehlerdetails gehen ins Log.** In der CLI durfte `ex.Message` auf den Bildschirm. In einem Chat können darin Endpunkte oder Pfade stehen, die niemanden etwas angehen.

Mit `/neu` öffnet Discord beim Tippen seine Befehlsauswahl. Falls dich das stört, geht auch `!neu`. Echte Slash-Commands folgen in Kapitel 14.

### 4.6 `NoteTools.cs`: eine Sperre

Bisher konnte immer nur ein Tool gleichzeitig laufen. Jetzt können zwei Nutzer im selben Moment eine Notiz anlegen. Beide lesen die Datei, beide schreiben, und eine Notiz fehlt oder der Zugriff schlägt fehl. Lesen, Ändern und Schreiben müssen also am Stück passieren:

```csharp
// Lesen, ändern, schreiben muss am Stück passieren: Ab jetzt laufen mehrere Nutzer parallel.
private readonly Lock _gate = new();

public string AddNote(string text)
{
    using Lock.Scope _ = _gate.EnterScope();
    // ... Rest unverändert
}
```

Dieselbe `using`-Zeile kommt an den Anfang **aller fünf** öffentlichen Methoden (`AddNote`, `ListNotes`, `EditNote`, `DeleteNote`, `GetNote`). Attribute und Parameter bleiben, wie sie sind.

> **Zwei Grenzen, die du kennen solltest:**
> - Die Sperre wirkt nur innerhalb eines Prozesses. Lass CLI und Host nicht gleichzeitig Notizen im selben Datenverzeichnis ändern. Die Sessions in SQLite sind davon nicht betroffen.
> - Unterhaltungen sind pro Nutzer getrennt, **Notizen nicht**. Jeder auf der Allowlist sieht und ändert dieselben Notizen. Trag also vorerst nur dich selbst ein (Übung 3).

### 4.7 Das Discord-Projekt

`DiscordOptions.cs`:

```csharp
namespace FlintBot.Channels.Discord;

public sealed class DiscordOptions
{
    public const string Section = "Discord";

    public string Token { get; set; } = "";
}
```

`DiscordReplyTarget.cs`:

```csharp
using Discord;
using FlintBot.Core.Infrastructure.Channels;

namespace FlintBot.Channels.Discord;

public sealed class DiscordReplyTarget(IMessageChannel channel) : IReplyTarget
{
    public async Task SendAsync(string text, CancellationToken ct = default)
    {
        foreach (string part in MessageSplitter.Split(text, DiscordConfig.MaxMessageSize))
        {
            // AllowedMentions.None: Schreibt das Modell "@everyone", bleibt das bloßer Text.
            await channel.SendMessageAsync(
                part, allowedMentions: AllowedMentions.None, options: new RequestOptions { CancelToken = ct });
        }
    }

    public IDisposable ShowTyping() => channel.EnterTypingState();
}
```

`EnterTypingState` erneuert „FlintBot tippt …“ von selbst, bis das Ergebnis verworfen wird. Streaming ersetzen wir damit bewusst: Eine Discord-Nachricht für jedes Wort zu bearbeiten, würde schnell am Rate-Limit scheitern.

`DiscordChannel.cs`:

```csharp
using Discord;
using Discord.WebSocket;
using FlintBot.Core.Infrastructure.Channels;
using FlintBot.Core.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using IChannel = FlintBot.Core.Infrastructure.Channels.IChannel;   // Discord.Net hat auch ein IChannel

namespace FlintBot.Channels.Discord;

/// <summary>Übersetzt zwischen Discord und FlintBot. Reagiert nur auf Direktnachrichten.</summary>
public sealed class DiscordChannel(DiscordOptions options, ILogger<DiscordChannel> logger) : IChannel
{
    public async Task RunAsync(Func<IncomingMessage, CancellationToken, Task> onMessage, CancellationToken ct)
    {
        await using var client = new DiscordSocketClient(new DiscordSocketConfig
        {
            // Nur abonnieren, was wir brauchen. Nachrichten aus Servern kommen so gar nicht erst an.
            GatewayIntents = GatewayIntents.Guilds | GatewayIntents.DirectMessages
        });

        client.Log += entry =>
        {
            logger.Log(ToLogLevel(entry.Severity), entry.Exception, "{Source}: {Message}", entry.Source, entry.Message);
            return Task.CompletedTask;
        };

        client.MessageReceived += message =>
        {
            // Bots ignorieren, auch uns selbst: Sonst antwortet FlintBot auf seine eigenen Antworten.
            if (message is SocketUserMessage { Author.IsBot: false, Channel: IDMChannel } dm)
            {
                var scope = new SessionScope("discord", dm.Author.Id.ToString());

                // Bewusst ohne await: Dieser Handler blockiert sonst die Verbindung zu Discord.
                _ = onMessage(new IncomingMessage(scope, dm.Content, new DiscordReplyTarget(dm.Channel)), ct);
            }
            return Task.CompletedTask;
        };

        await client.LoginAsync(TokenType.Bot, options.Token);
        await client.StartAsync();

        try
        {
            await Task.Delay(Timeout.Infinite, ct);   // Um Verbindungsabbrüche kümmert sich Discord.Net selbst.
        }
        finally
        {
            await client.StopAsync();
        }
    }

    private static LogLevel ToLogLevel(LogSeverity severity) => severity switch
    {
        LogSeverity.Critical => LogLevel.Critical,
        LogSeverity.Error => LogLevel.Error,
        LogSeverity.Warning => LogLevel.Warning,
        LogSeverity.Info => LogLevel.Information,
        LogSeverity.Verbose => LogLevel.Debug,
        _ => LogLevel.Trace
    };
}
```

- **Der Bot verbindet sich nach außen.** Deshalb brauchst du weder eine öffentliche Adresse noch eine Port-Freigabe.
- **Intents** legen fest, welche Ereignisse Discord schickt. `GuildMessages` fehlt absichtlich: Private Antworten sollen nicht versehentlich in einem Server-Kanal landen.
- **`_ = onMessage(...)` ohne `await`:** Discord.Net ruft Handler nacheinander auf. Würden wir hier auf das Modell warten, stünde die ganze Verbindung still. „Fire and forget“ ist sonst gefährlich, weil Exceptions verschwinden. Hier ist es in Ordnung, weil `HandleAsync` alle selbst fängt. Das ist mit „onMessage wirft nicht“ in `IChannel` gemeint.
- **Die `using`-Zeile mit `=`** ist nötig, weil auch Discord.Net ein `IChannel` hat. Ohne sie meldet der Compiler `CS0104`.

### 4.8 Der Host

`ChannelWorker.cs`:

```csharp
using FlintBot.Core.Infrastructure.Channels;

namespace FlintBot.Host;

/// <summary>Startet alle Kanäle und hält sie am Laufen, bis der Host beendet wird.</summary>
public sealed class ChannelWorker(IEnumerable<IChannel> channels, MessageHandler handler) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(channels.Select(c => c.RunAsync(handler.HandleAsync, stoppingToken)));
}
```

`Program.cs`:

```csharp
using FlintBot.Channels.Discord;
using FlintBot.Core.Comon.Interfaces;
using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Channels;
using FlintBot.Core.Infrastructure.Clock;
using FlintBot.Core.Infrastructure.Configurations;
using FlintBot.Core.Infrastructure.Persistence;
using FlintBot.Core.Infrastructure.Sessions;
using FlintBot.Core.Infrastructure.Tools;
using FlintBot.Host;
using Microsoft.Agents.AI;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Configuration
    .AddUserSecrets<Program>(optional: true)        // auf dem Server gibt es keine
    .AddEnvironmentVariables(prefix: "FLINTBOT_");

IConfiguration config = builder.Configuration;

AzureOpenAIOptions azure = config.GetSection(AzureOpenAIOptions.Section).Get<AzureOpenAIOptions>()
    ?? throw new InvalidOperationException($"'{AzureOpenAIOptions.Section}' fehlt in der Konfiguration.");

DiscordOptions discord = config.GetSection(DiscordOptions.Section).Get<DiscordOptions>() ?? new();
if (string.IsNullOrWhiteSpace(discord.Token))
    throw new InvalidOperationException($"'{DiscordOptions.Section}:Token' fehlt in der Konfiguration.");

string dataDirectory = config["DataDirectory"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".flintbot");

builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
builder.Services.AddSingleton<AIAgent>(sp => FlintBotAgentFactory.Create(
    ChatClientFactory.CreateAzure(azure),
    FlintBotTools.CreateRegistry(sp.GetRequiredService<IDateTimeProvider>(), dataDirectory).ToAITools()));
builder.Services.AddSingleton(sp => new SqliteSessionStore(
    Path.Combine(dataDirectory, "flintbot.db"), sp.GetRequiredService<IDateTimeProvider>()));
builder.Services.AddSingleton<ConversationManager>();
builder.Services.AddSingleton(new UserAllowlist(config.GetSection("AllowedUsers").Get<string[]>() ?? []));
builder.Services.AddSingleton<MessageHandler>();

// Ein weiterer Kanal ist später eine weitere Zeile hier.
builder.Services.AddSingleton(discord);
builder.Services.AddSingleton<IChannel, DiscordChannel>();

builder.Services.AddHostedService<ChannelWorker>();

IHost host = builder.Build();

if (host.Services.GetRequiredService<UserAllowlist>().Count == 0)
    host.Services.GetRequiredService<ILogger<Program>>().LogWarning("'AllowedUsers' ist leer: FlintBot antwortet niemandem.");

await host.RunAsync();
```

In der CLI haben wir alle Objekte selbst verdrahtet. Hier übernimmt das der **DI-Container**. Der Host liefert außerdem Logging und sauberes Beenden: Bei `Strg+C` oder `docker stop` wird der `CancellationToken` ausgelöst, der bis in den Agent-Lauf durchgereicht ist.

## 5. Ausprobieren

```bash
dotnet user-secrets set "Discord:Token" "<dein Token>" --project src/FlintBot.Host
dotnet run --project src/FlintBot.Host
```

Beim Start warnt FlintBot, dass die Allowlist leer ist. Schreib ihm trotzdem eine Direktnachricht. Er schweigt, aber im Log steht:

```
warn: FlintBot.Core.Infrastructure.Channels.MessageHandler[0]
      Abgewiesen: discord:123456789012345678
```

Das bist du. Trag dich ein und starte neu:

```bash
dotnet user-secrets set "AllowedUsers:0" "discord:123456789012345678" --project src/FlintBot.Host
```

Probier dann der Reihe nach:

1. „Ich heiße Flo.“, den Host neu starten, „Wie heiße ich?“
2. `/neu`, dann „Wie heiße ich?“
3. „Merk dir: Milch kaufen“, dann „Lösch die Notiz wieder“. Antworte einmal mit **nein** und einmal mit **ja**.
4. „Erkläre mir ausführlich in 1000 Wörtern, wie ein Kühlschrank funktioniert.“ Die Antwort kommt in mehreren Nachrichten.
5. Starte parallel die CLI: `/sitzungen` zeigt deine Discord-Unterhaltung **nicht**. Anderer Kanal, anderer Scope.

**Wenn es nicht klappt:**

| Symptom | Ursache |
|---------|---------|
| Im Log wiederholt sich `401: Unauthorized` | Das Token ist falsch oder wurde zurückgesetzt. Discord.Net versucht es endlos weiter, der Host beendet sich **nicht**. |
| Du kannst dem Bot nicht schreiben | Kein gemeinsamer Server, oder Direktnachrichten sind dort in deinen Privatsphäre-Einstellungen aus. |
| Jede Antwort kommt doppelt | FlintBot läuft zweimal mit demselben Token, etwa lokal und auf dem Server. |
| Auf Server-Kanäle reagiert er nicht | Das ist Absicht (Übung 4). |

## 6. Auf den Server mit Docker

`Dockerfile` im Hauptverzeichnis:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /repo
COPY src/ src/
RUN dotnet publish src/FlintBot.Host -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:11.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir /data && chown $APP_UID /data
ENV FLINTBOT_DataDirectory=/data
USER $APP_UID
ENTRYPOINT ["dotnet", "FlintBot.Host.dll"]
```

Das erste Image baut, das zweite enthält nur Laufzeit und Programm. FlintBot läuft als Nutzer ohne Root-Rechte. `/data` muss ihm gehören, sonst kann er die Datenbank nicht anlegen.

`.dockerignore`:

```
**/bin/
**/obj/
.git/
.env
```

`compose.yaml`:

```yaml
services:
  flintbot:
    build: .
    restart: unless-stopped
    environment:
      TZ: Europe/Berlin
      FLINTBOT_Models__Azure__Endpoint: ${AZURE_ENDPOINT:?fehlt in .env}
      FLINTBOT_Models__Azure__Deployment: ${AZURE_DEPLOYMENT:?fehlt in .env}
      FLINTBOT_Models__Azure__ApiKey: ${AZURE_API_KEY:?fehlt in .env}
      FLINTBOT_Discord__Token: ${DISCORD_TOKEN:?fehlt in .env}
      FLINTBOT_AllowedUsers__0: ${ALLOWED_USER:?fehlt in .env}
    volumes:
      - flintbot-data:/data

volumes:
  flintbot-data:
```

- **`TZ` nicht vergessen.** Container laufen in UTC. Ohne die Zeile geht `get_current_time` um ein bis zwei Stunden falsch. Passe sie an deine Zeitzone an.
- **Das Volume** überlebt neue Images. `docker compose down` lässt es stehen, `docker compose down -v` **löscht alle Unterhaltungen und Notizen**.
- **Kein `ports:`**, denn niemand muss FlintBot von außen erreichen.

Auf dem Server kommt daneben eine `.env`. Sie steht bereits in `.gitignore`:

```
AZURE_ENDPOINT=https://<deine-ressource>.openai.azure.com/
AZURE_DEPLOYMENT=luna
AZURE_API_KEY=<key>
DISCORD_TOKEN=<token>
ALLOWED_USER=discord:123456789012345678
```

```bash
chmod 600 .env
docker compose up -d --build
docker compose logs -f
```

Beende vorher den lokalen Host, sonst antworten beide. Für die weitere Entwicklung lohnt sich eine zweite Discord-Application „FlintBot Dev“ mit eigenem Token.

Der Server beginnt mit leeren Daten, denn deine lokalen Sessions und Notizen bleiben auf deinem Rechner.

## 7. Tests

Discord selbst testen wir nicht. Dafür ist `DiscordChannel` so dünn. Alles Interessante steckt im `MessageHandler`, und der kennt nur Schnittstellen.

### 7.1 `tests/FlintBot.Tests/MessageSplitterTests.cs`

```csharp
using FlintBot.Core.Infrastructure.Channels;

namespace FlintBot.Tests;

public sealed class MessageSplitterTests
{
    [Fact]
    public void Kurzer_Text_bleibt_ganz() =>
        Assert.Equal(["Hallo"], MessageSplitter.Split("Hallo", 2000));

    [Fact]
    public void Genau_das_Limit_bleibt_ganz() =>
        Assert.Single(MessageSplitter.Split(new string('a', 2000), 2000));

    [Fact]
    public void Leerer_Text_ergibt_keine_Nachricht() =>
        Assert.Empty(MessageSplitter.Split("  \n ", 2000));

    [Fact]
    public void Trennt_lieber_am_Zeilenende_als_am_Leerzeichen() =>
        Assert.Equal(["eins zwei", "drei vier"], MessageSplitter.Split("eins zwei\ndrei vier", 14));

    [Fact]
    public void Trennt_sonst_am_Leerzeichen() =>
        Assert.Equal(["eins zwei", "drei"], MessageSplitter.Split("eins zwei drei", 11));

    [Fact]
    public void Trennt_ein_Emoji_nie_in_der_Mitte() =>
        Assert.Equal(["aaa", "🎄b"], MessageSplitter.Split("aaa🎄b", 4));

    [Fact]
    public void Kein_Stueck_ist_zu_lang_und_kein_Wort_geht_verloren()
    {
        string text = string.Join(" ", Enumerable.Range(1, 2000).Select(i => $"wort{i}"));

        IReadOnlyList<string> parts = MessageSplitter.Split(text, 2000);

        Assert.All(parts, p => Assert.InRange(p.Length, 1, 2000));
        Assert.Equal(text, string.Join(" ", parts));
    }
}
```

### 7.2 `tests/FlintBot.Tests/MessageHandlerTests.cs`

`FakeReplyTarget` spielt den Chat. `GatedChatClient` ist ein Modell, das erst auf Kommando antwortet. Nur so lässt sich „gleichzeitig“ zuverlässig testen, ohne `Task.Delay` und Hoffnung.

```csharp
using System.ComponentModel;
using FlintBot.Core.Infrastructure.AI;
using FlintBot.Core.Infrastructure.Channels;
using FlintBot.Core.Infrastructure.Persistence;
using FlintBot.Core.Infrastructure.Sessions;
using FlintBot.Core.Infrastructure.Tools;
using FlintBot.Tests.Helpers;
using Microsoft.Agents.AI;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlintBot.Tests;

public sealed class MessageHandlerTests : IDisposable
{
    private static readonly SessionScope Flo = new("discord", "1");
    private static readonly SessionScope Anna = new("discord", "2");
    private static readonly SessionScope Stranger = new("discord", "999");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flintbot-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeReplyTarget _reply = new();
    private int _deleteCalls;

    [Description("Löscht alles.")]
    private string DeleteAll()
    {
        _deleteCalls++;
        return "Alles gelöscht.";
    }

    private MessageHandler CreateHandler(IChatClient model)
    {
        IList<AITool> tools = new ToolRegistry().Add(DeleteAll, "delete_all", ToolRisk.Destructive).ToAITools();
        AIAgent agent = FlintBotAgentFactory.Create(model, tools);
        var time = new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 30, 18, 0, 0, TimeSpan.Zero));
        var store = new SqliteSessionStore(Path.Combine(_dir, "flintbot.db"), time);
        return new MessageHandler(agent, new ConversationManager(agent, store),
            new UserAllowlist(["discord:1", "discord:2"]), NullLogger<MessageHandler>.Instance);
    }

    private Task SendAsync(MessageHandler handler, SessionScope scope, string text) =>
        handler.HandleAsync(new IncomingMessage(scope, text, _reply));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Fremde_erreichen_weder_das_Modell_noch_bekommen_sie_eine_Antwort()
    {
        var model = new ScriptedChatClient();

        await SendAsync(CreateHandler(model), Stranger, "Hallo?");

        Assert.Empty(model.Requests);
        Assert.Empty(_reply.Sent);
    }

    [Fact]
    public void Leere_Allowlist_laesst_niemanden_durch_und_der_Kanal_zaehlt_mit()
    {
        Assert.False(new UserAllowlist([]).IsAllowed(Flo));
        Assert.False(new UserAllowlist(["web:1"]).IsAllowed(Flo));
        Assert.True(new UserAllowlist([" discord:1 "]).IsAllowed(Flo));
    }

    [Fact]
    public async Task Jeder_Nutzer_hat_seine_eigene_Unterhaltung()
    {
        var model = new ScriptedChatClient(
            ScriptedChatClient.Say("Hallo Flo!"), ScriptedChatClient.Say("Weiß ich nicht."), ScriptedChatClient.Say("Flo."));
        MessageHandler handler = CreateHandler(model);

        await SendAsync(handler, Flo, "Ich heiße Flo.");
        await SendAsync(handler, Anna, "Wie heiße ich?");
        await SendAsync(handler, Flo, "Wie heiße ich?");

        Assert.Equal(["Wie heiße ich?"], UserAndAssistantTexts(model.Requests[1]));
        Assert.Equal(["Ich heiße Flo.", "Hallo Flo!", "Wie heiße ich?"], UserAndAssistantTexts(model.Requests[2]));
    }

    [Fact]
    public async Task Neu_beginnt_eine_leere_Unterhaltung_die_danach_weitergeht()
    {
        var model = new ScriptedChatClient(
            ScriptedChatClient.Say("eins"), ScriptedChatClient.Say("zwei"), ScriptedChatClient.Say("drei"));
        MessageHandler handler = CreateHandler(model);

        await SendAsync(handler, Flo, "A");
        await SendAsync(handler, Flo, "/neu");
        await SendAsync(handler, Flo, "B");
        await SendAsync(handler, Flo, "C");

        Assert.Equal(["B"], UserAndAssistantTexts(model.Requests[1]));
        Assert.Equal(["B", "zwei", "C"], UserAndAssistantTexts(model.Requests[2]));
    }

    [Theory]
    [InlineData("Ja!", 1)]
    [InlineData("nein", 0)]
    [InlineData("Wie wird das Wetter?", 0)]
    public async Task Nur_ein_klares_Ja_fuehrt_das_Tool_aus(string reply, int expectedCalls)
    {
        MessageHandler handler = CreateHandler(new ScriptedChatClient(
            ScriptedChatClient.CallTool("delete_all"), ScriptedChatClient.Say("fertig")));

        await SendAsync(handler, Flo, "Lösch alles");
        Assert.Contains("delete_all", Assert.Single(_reply.Sent));
        Assert.Equal(0, _deleteCalls);

        await SendAsync(handler, Flo, reply);

        Assert.Equal(expectedCalls, _deleteCalls);
        Assert.Equal("fertig", _reply.Sent.Last());
    }

    [Fact]
    public async Task Ein_anderer_Nutzer_kann_die_Freigabe_nicht_erteilen()
    {
        MessageHandler handler = CreateHandler(new ScriptedChatClient(
            ScriptedChatClient.CallTool("delete_all"), ScriptedChatClient.Say("Ja was?")));

        await SendAsync(handler, Flo, "Lösch alles");
        await SendAsync(handler, Anna, "ja");

        Assert.Equal(0, _deleteCalls);
    }

    [Fact]
    public async Task Fehlerdetails_landen_nicht_im_Chat_und_danach_geht_es_weiter()
    {
        MessageHandler handler = CreateHandler(new ScriptedChatClient(
            _ => throw new InvalidOperationException("geheimer-endpunkt"), ScriptedChatClient.Say("wieder da")));

        await SendAsync(handler, Flo, "Hallo");
        await SendAsync(handler, Flo, "Hallo?");

        Assert.DoesNotContain("geheimer-endpunkt", _reply.Sent[0]);
        Assert.Equal("wieder da", _reply.Sent[1]);
        Assert.Equal(0, _reply.OpenTypingIndicators);
    }

    [Fact]
    public async Task Zwei_schnelle_Nachrichten_laufen_nacheinander()
    {
        var model = new GatedChatClient();
        MessageHandler handler = CreateHandler(model);

        Task first = SendAsync(handler, Flo, "eins");
        Task second = SendAsync(handler, Flo, "zwei");
        Assert.Single(model.Requests);          // die zweite wartet, solange die erste läuft

        model.Open();
        await Task.WhenAll(first, second);

        // Ohne Sperre würde die zweite Nachricht die erste nicht kennen und sie beim Speichern überschreiben.
        Assert.Equal(["eins", "ok", "zwei"], UserAndAssistantTexts(model.Requests[1]));
    }

    private static IEnumerable<string> UserAndAssistantTexts(IEnumerable<ChatMessage> messages) =>
        messages.Where(m => m.Role != ChatRole.System).Select(m => m.Text);

    private sealed class FakeReplyTarget : IReplyTarget
    {
        public List<string> Sent { get; } = [];
        public int OpenTypingIndicators { get; private set; }

        public Task SendAsync(string text, CancellationToken ct = default)
        {
            Sent.Add(text);
            return Task.CompletedTask;
        }

        public IDisposable ShowTyping()
        {
            OpenTypingIndicators++;
            return new Typing(this);
        }

        private sealed class Typing(FakeReplyTarget owner) : IDisposable
        {
            public void Dispose() => owner.OpenTypingIndicators--;
        }
    }

    /// <summary>Ein "Modell", das erst antwortet, wenn der Test es erlaubt.</summary>
    private sealed class GatedChatClient : IChatClient
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<List<ChatMessage>> Requests { get; } = [];

        public void Open() => _gate.SetResult();

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(messages.ToList());
            await _gate.Task.WaitAsync(cancellationToken);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
```

### 7.3 Ergänzung in `NoteToolsTests.cs`

```csharp
[Fact]
public void Parallele_Notizen_gehen_nicht_verloren()
{
    Parallel.For(0, 50, i => _notes.AddNote($"Notiz {i}"));

    Assert.Equal(50, _notes.ListNotes().Split('\n').Length);
}
```

### 7.4 Laufen lassen

```bash
dotnet test
```

```
Passed!  - Failed: 0, Passed: 65, Skipped: 0, Total: 65
```

## 8. Übungen

1. **Sperre sabotieren:** Ersetze `new SemaphoreSlim(1, 1)` durch `new SemaphoreSlim(9, 9)`. Welcher Test wird rot? Hättest du den Fehler beim Ausprobieren bemerkt?
2. **Bessere Freigabe-Frage:** `delete_note(id=3)` sagt dir nicht, *was* gelöscht wird. In der CLI zeigst du den Notiztext schon an. Wie bekommt der `MessageHandler` diese Information, ohne `NoteTools` zu kennen?
3. **Notizen pro Nutzer:** Derzeit teilen sich alle dieselben Notizen. Wie erfährt ein Tool, für wen es gerade läuft? Warum darf die Nutzer-ID auf keinen Fall ein Tool-Parameter sein, den das Modell ausfüllt?
4. **Erwähnungen auf Servern:** Lass FlintBot auch auf `@FlintBot` in Server-Kanälen reagieren. Was gehört dann in `ThreadId`, damit private Unterhaltungen privat bleiben? Wer liest dort mit?
5. **Freigaben mit Verfallsdatum:** Ein „ja“ nach drei Tagen führt die alte Anfrage noch aus. Lass offene Freigaben nach zehn Minuten verfallen. Schreib zuerst den Test.
6. **Code-Blöcke:** Teilt der `MessageSplitter` mitten in einem Block mit drei Backticks, zerfällt die Formatierung. Schließe den Block am Ende des Stücks und öffne ihn im nächsten wieder. Achtung: Auch die Zusatzzeichen zählen zum Limit.

## 9. Was du jetzt verstanden haben solltest

- Ein **Kanal** übersetzt nur. Prüfung, Sessions und Freigaben liegen im `MessageHandler` und gelten für alle Kanäle.
- Die **Allowlist** kommt zuerst, und leer heißt niemand.
- Sobald Nachrichten gleichzeitig eintreffen, braucht jeder gemeinsame Zustand eine **Sperre**: der Verlauf ebenso wie die Notizdatei.
- Eine Freigabe muss kein wartendes Programm sein. Sie ist **gespeicherter Zustand** plus nächste Nachricht.
- Ein Dienst braucht mehr als die CLI: Logs statt Konsole, sauberes Beenden, Secrets von außen und Daten in einem Volume.

**Nächstes Kapitel (06):** Middleware. FlintBot läuft jetzt dauerhaft, und du siehst nicht, was er kostet. Wir hängen uns zwischen Agent und Modell und bauen Logging, Token- und Kostenzählung, Guardrails und Retry ein.
