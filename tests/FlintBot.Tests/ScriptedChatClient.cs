using System;
using Microsoft.Extensions.AI;

namespace FlintBot.Tests;

/// <summary>
/// Ein "Modell" für Tests: Jede Antwort wird vom Test vorgegeben.
/// Jeder Eintrag bekommt den bisherigen Verlauf und liefert die nächste Assistant-Nachricht.
/// </summary>
public sealed class ScriptedChatClient(params Func<IReadOnlyList<ChatMessage>, ChatMessage>[] script) : IChatClient
{
    private int _next;

    public List<List<ChatMessage>> Requests { get; } = [];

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
