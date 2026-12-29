using System;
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
