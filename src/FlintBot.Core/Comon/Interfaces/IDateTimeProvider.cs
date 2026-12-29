using System;

namespace FlintBot.Core.Comon.Interfaces;

public interface IDateTimeProvider
{
    DateTime UtcDateTimeNow { get; }

    DateOnly UtcDateOnly { get; }

    TimeOnly UtcTimeOnly { get; }
}
