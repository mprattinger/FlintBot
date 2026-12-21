using System;
using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.Tools;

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
