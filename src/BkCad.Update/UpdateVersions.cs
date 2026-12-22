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
    /// <summary>The next 03:00 local time strictly after <paramref name="now"/>.</summary>
    public static DateTime NextDaily(DateTime now) => NextDailyAt(now, 3);

    /// <summary>The next occurrence of <paramref name="hour"/>:00 local time strictly after <paramref name="now"/>.</summary>
    public static DateTime NextDailyAt(DateTime now, int hour)
    {
        var due = now.Date.AddHours(hour);
        return now < due ? due : due.AddDays(1);
    }
}
