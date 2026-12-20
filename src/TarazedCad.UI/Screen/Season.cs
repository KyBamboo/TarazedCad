using System.Globalization;

namespace TarazedCad.UI.Screen;

/// <summary>
/// The time of year the program dresses up for Christmas: from the first of December to the sixth of January (both
/// days in), by the computer's own date. In that time the browser version's Welcome dialog has pine branches with
/// bulbs along its top, and the view cube shows Santa's sleigh to anyone who never chose a shape for it.
/// </summary>
/// <remarks>
/// This is the one place the dates are kept. To have the dressing all year round, set <see cref="AllYear"/> to true.
/// For trying it out (pictures, a test, the proofs) the day can be given: the environment variable TARAZEDCAD_DATE
/// as year-month-day ("2026-07-01" is out of season, "2026-12-20" in it), or <see cref="TodayOverride"/> from code.
/// </remarks>
public static class Season
{
    /// <summary>True: dressed up every day of the year. False: only from <see cref="From"/> to <see cref="To"/>.</summary>
    public static readonly bool AllYear = false;

    /// <summary>The first day of the season (month, day).</summary>
    public static readonly (int Month, int Day) From = (12, 1);
    /// <summary>The last day of the season (month, day); before <see cref="From"/> in the year, so it runs over New Year.</summary>
    public static readonly (int Month, int Day) To = (1, 6);

    /// <summary>The environment variable that gives the day to go by, as year-month-day.</summary>
    public const string DateVariable = "TARAZEDCAD_DATE";

    /// <summary>The day to go by instead of today's (tests set it); null = the environment variable, else today.</summary>
    public static DateTime? TodayOverride { get; set; }

    /// <summary>The day the program goes by: the override, else the environment variable, else the computer's date.</summary>
    public static DateTime Today
    {
        get
        {
            if (TodayOverride is { } set) return set.Date;
            var given = Environment.GetEnvironmentVariable(DateVariable);
            if (!string.IsNullOrWhiteSpace(given) &&
                DateTime.TryParseExact(given.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return day;
            return DateTime.Now.Date;
        }
    }

    /// <summary>Whether <paramref name="day"/> is in the Christmas season.</summary>
    public static bool IsChristmas(DateTime day)
    {
        if (AllYear) return true;
        // Each day as month and day only, compared in that order.
        static int Key(int month, int dayOfMonth) => month * 100 + dayOfMonth;
        int d = Key(day.Month, day.Day), from = Key(From.Month, From.Day), to = Key(To.Month, To.Day);
        // A season within one year (from before to) is the days between; one over New Year is the days after its
        // start or before its end.
        return from <= to ? d >= from && d <= to : d >= from || d <= to;
    }

    /// <summary>The season in words, from the dates above: "1 December to 6 January"; "all year" when it is.</summary>
    public static string Span => AllYear ? "all year"
        : $"{From.Day} {CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(From.Month)} to {To.Day} {CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(To.Month)}";

    /// <summary>Whether today (<see cref="Today"/>) is in the Christmas season.</summary>
    public static bool IsChristmas() => IsChristmas(Today);
}
