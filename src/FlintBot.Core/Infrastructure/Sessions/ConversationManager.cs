using FlintBot.Core.Infrastructure.Persistence;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace FlintBot.Core.Infrastructure.Sessions;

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

    /// <summary>Löscht eine Unterhaltung. false, wenn es sie in diesem Scope nicht gibt.</summary>
    public bool Delete(SessionScope scope, long id) => store.Delete(scope, id);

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
