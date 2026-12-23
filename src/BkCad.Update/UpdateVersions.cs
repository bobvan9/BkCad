namespace BkCad.Update;

public static class UpdateVersions
{
    public static Version Normalize(Version? v) =>
        v == null
            ? new Version(0, 0, 0, 0)
            : new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    public static Version NormalizeVersion(string? text)
    {
        var zero = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return zero;
        var t = text.Trim();
        if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase)) t = t[1..];
        var end = 0;
        while (end < t.Length && (char.IsDigit(t[end]) || t[end] == '.')) end++;
        if (end == 0 || !Version.TryParse(t[..end], out var v)) return zero;
        return Normalize(v);
    }

    public static bool IsNewer(string candidate, string current) =>
        NormalizeVersion(candidate).CompareTo(NormalizeVersion(current)) > 0;

    public static bool SameVersion(string a, string b) =>
        NormalizeVersion(a).CompareTo(NormalizeVersion(b)) == 0;
}

public static class UpdateSchedule
{
    public const int DailyWindowStartHour = 2;
    public const int DailyWindowEndHour = 5;

    /// <summary>
    /// A random local time inside the daily 02:00–05:00 update window, strictly
    /// after <paramref name="now"/>. Inside the window the time is drawn from
    /// the remainder of today's window; after the window it moves to the next
    /// day's window. Each PC picks its own time so updates are staggered.
    /// </summary>
    public static DateTime NextDaily(DateTime now) => NextDaily(now, Random.Shared);

    /// <summary>Deterministic overload used by tests.</summary>
    public static DateTime NextDaily(DateTime now, Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var start = now.Date.AddHours(DailyWindowStartHour);
        var end = now.Date.AddHours(DailyWindowEndHour);
        if (now < start)
            return RandomBetween(start, end, random);
        if (now < end)
        {
            var next = RandomBetween(now, end, random);
            if (next > now) return next;
        }
        return RandomBetween(start.AddDays(1), end.AddDays(1), random);
    }

    private static DateTime RandomBetween(DateTime start, DateTime end, Random random)
    {
        long seconds = (long)(end - start).TotalSeconds;
        if (seconds <= 1) return start;
        return start.AddSeconds(random.Next(1, (int)Math.Min(seconds, int.MaxValue)));
    }

    /// <summary>The next occurrence of <paramref name="hour"/>:00 local time strictly after <paramref name="now"/>.</summary>
    public static DateTime NextDailyAt(DateTime now, int hour)
    {
        var due = now.Date.AddHours(hour);
        return now < due ? due : due.AddDays(1);
    }
}
