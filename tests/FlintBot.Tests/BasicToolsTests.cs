using System;
using FlintBot.Core.Infrastructure.Tools;
using FlintBot.Tests.Helpers;

namespace FlintBot.Tests;

public class BasicToolsTests
{


    [Fact]
    public void GetCurrentTime_liefert_Zeit_des_TimeProviders()
    {
        var time = new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero));

        var tools = new BasicTools(time, new Random(1));

        Assert.Equal("2026-12-24T19:30:00+01:00 (Thursday)", tools.GetCurrentTime());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(5000)]
    public void RollDice_mit_ungueltiger_Seitenzahl_liefert_Fehlertext_statt_Exception(int sides)
    {
        var time = new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero));

        var tools = new BasicTools(time, new Random(1));

        string result = tools.RollDice(sides);

        Assert.StartsWith("Fehler:", result);
        Assert.Contains(sides.ToString(), result);
    }

    [Fact]
    public void RollDice_bleibt_im_Bereich()
    {
        var time = new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero));

        var tools = new BasicTools(time, new Random(1));

        for (int i = 0; i < 200; i++)
            Assert.InRange(int.Parse(tools.RollDice(6)), 1, 6);
    }
}
