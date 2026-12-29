using System;
using FlintBot.Core.Comon.Interfaces;

namespace FlintBot.Core.Infrastructure.Clock;

public class DateTimeProvider: IDateTimeProvider
{
    public DateTime UtcDateTimeNow => DateTime.UtcNow;

    public DateOnly UtcDateOnly => DateOnly.FromDateTime(DateTime.UtcNow);

    public TimeOnly UtcTimeOnly => TimeOnly.FromDateTime(DateTime.UtcNow);
}
