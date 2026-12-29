using System;
using System.ComponentModel;
using FlintBot.Core.Comon.Interfaces;
using Microsoft.Extensions.AI;

namespace FlintBot.Core.Infrastructure.Tools;

public sealed class BasicTools(IDateTimeProvider dateTimeProvider, Random random)
{
    [Description("Liefert das aktuelle Datum, den Wochentag und die Uhrzeit des Nutzers. " +
                 "Nutze das Tool immer, wenn die Antwort vom heutigen Datum oder der aktuellen Uhrzeit abhängt.")]
    public string GetCurrentTime()
    {
        var now = dateTimeProvider.UtcDateTimeNow.ToLocalTime();
        return $"{now:yyyy-MM-dd'T'HH:mm:sszzz} ({now.DayOfWeek})";
    }

    [Description("Würfelt mit einem Würfel mit der angegebenen Anzahl Seiten und liefert die gewürfelte Zahl.")]
    public string RollDice([Description("Anzahl der Seiten, zwischen 2 und 1000. Ein normaler Würfel hat 6.")] int sides)
    {
        if (sides is < 2 or > 1000)
            return $"Fehler: Ein Würfel muss zwischen 2 und 1000 Seiten haben, angefragt waren {sides}.";

        return random.Next(1, sides + 1).ToString();
    }
}
