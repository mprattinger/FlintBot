using FlintBot.Core.Infrastructure.Persistence;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.Sessions;

/// <summary>Eine laufende Unterhaltung: Session des Frameworks plus unsere Verwaltungsdaten.</summary>
public sealed class Conversation(SessionScope scope, AgentSession session, long? id = null, string? title = null)
{
    public SessionScope Scope { get; } = scope;
    public AgentSession Session { get; } = session;

    /// <summary>null, solange noch nichts gespeichert wurde.</summary>
    public long? Id { get; internal set; } = id;

    public string? Title { get; internal set; } = title;

    /// <summary>Freigaben, auf die noch niemand geantwortet hat. Leer, wenn nichts offen ist.</summary>
    public IReadOnlyList<ToolApprovalRequestContent> PendingApprovals =>
        Session.TryGetInMemoryChatHistory(out List<ChatMessage>? messages)
            ? messages.LastOrDefault()?.Contents.OfType<ToolApprovalRequestContent>().ToList() ?? []
            : [];
}