using System;
using FlintBot.Core.Comon.Interfaces;

namespace FlintBot.Tests.Helpers;

public class FakeDateTimeProvider(DateTimeOffset utcNow) : IDateTimeProvider
{
    public DateTime UtcDateTimeNow => utcNow.UtcDateTime;

    public DateOnly UtcDateOnly => DateOnly.FromDateTime(utcNow.UtcDateTime);

    public TimeOnly UtcTimeOnly => TimeOnly.FromDateTime(utcNow.UtcDateTime);
}
