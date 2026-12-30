using System;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.AI;

public sealed class ManualAgentLoop
{
    private const int MaxRounds = 8;

    private readonly IChatClient _chatClient;
    private readonly ChatOptions _options;
    private readonly Dictionary<string, AIFunction> _functions;

    /// <summary>Der komplette Verlauf – das ist unsere "Session".</summary>
    public List<ChatMessage> History { get; }

    /// <summary>Optional: Einblick in jede Runde.</summary>
    public Action<string>? Trace { get; set; }

    /// <summary>Fragt den Nutzer, ob ein freigabepflichtiger Tool-Call ausgeführt werden darf.</summary>
    public Func<FunctionCallContent, Task<bool>>? ApproveAsync { get; set; }

    /// <summary>Neue Unterhaltung: alles außer der System-Nachricht verwerfen.</summary>
    public void Reset() => History.RemoveRange(1, History.Count - 1);

    /// <summary>Der Verlauf als JSON, ohne System-Nachricht: Die Instruktionen gehören zum Agenten, nicht zur Session.</summary>
    public string SaveHistory() =>
        JsonSerializer.Serialize(
            History.Where(m => m.Role != ChatRole.System).ToList(), AIJsonUtilities.DefaultOptions);

    /// <summary>Ersetzt den Verlauf durch einen gespeicherten. Die aktuelle System-Nachricht bleibt stehen.</summary>
    public void LoadHistory(string json)
    {
        // Erst lesen, dann verwerfen: Bei kaputtem JSON bleibt der bisherige Verlauf erhalten.
        List<ChatMessage> messages =
            JsonSerializer.Deserialize<List<ChatMessage>>(json, AIJsonUtilities.DefaultOptions) ?? [];

        Reset();
        History.AddRange(messages);
    }

    public ManualAgentLoop(IChatClient chatClient, string instructions, IList<AITool> tools)
    {
        _chatClient = chatClient;
        _options = new ChatOptions { Tools = tools };
        _functions = tools.OfType<AIFunction>().ToDictionary(f => f.Name);
        History = [new ChatMessage(ChatRole.System, instructions)];
    }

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

        // Freigabe: Ohne ausdrückliches Ja wird NICHT ausgeführt (sicherer Default)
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

    private static string FormatArgs(FunctionCallContent call) =>
        call.Arguments is null
            ? ""
            : string.Join(", ", call.Arguments.Select(kv => $"{kv.Key}={kv.Value}"));
}
