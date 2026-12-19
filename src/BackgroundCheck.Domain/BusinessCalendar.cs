namespace BackgroundCheck.Domain;

/// <summary>Counts business days (Monday to Friday, minus configured holidays).</summary>
public sealed class BusinessCalendar
{
    private readonly HashSet<DateOnly> _holidays;

    public BusinessCalendar(IEnumerable<DateOnly>? holidays = null)
    {
        _holidays = new HashSet<DateOnly>(holidays ?? Array.Empty<DateOnly>());
    }

    public bool IsBusinessDay(DateOnly date) =>
        date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !_holidays.Contains(date);

    /// <summary>
    /// The date reached after counting <paramref name="businessDays"/> full business days
    /// after <paramref name="start"/>. The start day itself is not counted.
    /// </summary>
    public DateOnly AddBusinessDays(DateOnly start, int businessDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(businessDays);

        var date = start;
        var counted = 0;
        while (counted < businessDays)
        {
            date = date.AddDays(1);
            if (IsBusinessDay(date))
            {
                counted++;
            }
        }

        return date;
    }
}
