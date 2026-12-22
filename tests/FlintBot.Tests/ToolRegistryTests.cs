using System;
using System.ComponentModel;
using FlintBot.Core.Infrastructure.Tools;
using FlintBot.Tests.Helpers;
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
        ToolRegistry registry = FlintBotTools.CreateRegistry(new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero)), Path.GetTempPath());

        Assert.Equal(ToolRisk.Destructive, registry.Entries.Single(e => e.Function.Name == "delete_note").Risk);
    }
}