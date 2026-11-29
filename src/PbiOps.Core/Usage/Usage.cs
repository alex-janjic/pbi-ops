namespace PbiOps.Core.Usage;

/// <summary>
/// How often one report was opened on one day, as Power BI's activity log says it. Who opened it is
/// not part of this: the reader counts people and hands back the count, never a name or an ID.
/// </summary>
/// <param name="Viewers">How many different people opened it that day.</param>
public sealed record ReportViews(Guid ReportId, Guid WorkspaceId, int Views, int Viewers);

/// <summary>What PBI-Ops itself did with a report for the host product.</summary>
public enum UsageKind
{
    /// <summary>An embed token was issued, which happens when someone opens the report in the host product.</summary>
    Embed,

    /// <summary>An export to a file was started.</summary>
    Export,
}

/// <summary>
/// How one report was used on one day. Views come from Power BI's activity log; embeds and exports
/// are counted by PBI-Ops as it does them. Counts only: nobody who opened a report is stored.
/// </summary>
public sealed class ReportUsage
{
    public Guid ReportId { get; private set; }

    /// <summary>The day in UTC.</summary>
    public DateOnly Day { get; private set; }

    public Guid WorkspaceId { get; private set; }

    /// <summary>How often it was opened in Power BI.</summary>
    public int Views { get; private set; }

    /// <summary>How many different people opened it in Power BI that day.</summary>
    public int Viewers { get; private set; }

    public int Embeds { get; private set; }

    public int Exports { get; private set; }

    private ReportUsage() { }

    public static ReportUsage Create(Guid reportId, Guid workspaceId, DateOnly day) =>
        new() { ReportId = reportId, WorkspaceId = workspaceId, Day = day };

    /// <summary>What the activity log says for the day. It replaces what it said before; PBI-Ops's own counts stay.</summary>
    public void RecordViews(int views, int viewers)
    {
        Views = Math.Max(0, views);
        Viewers = Math.Clamp(viewers, 0, Views);
    }
}

/// <summary>A day of Power BI's activity log that has been read to its end. A day not listed has not been read.</summary>
public sealed class UsageDay
{
    public Guid ConnectionId { get; private set; }

    public DateOnly Day { get; private set; }

    public DateTimeOffset ReadAt { get; private set; }

    /// <summary>Views of reports in scope that day.</summary>
    public int Views { get; private set; }

    private UsageDay() { }

    public static UsageDay Create(Guid connectionId, DateOnly day, DateTimeOffset readAt, int views) =>
        new() { ConnectionId = connectionId, Day = day, ReadAt = readAt, Views = views };
}

/// <summary>Which days of usage are looked at, and which days of the activity log can be read.</summary>
public static class UsagePeriod
{
    /// <summary>The period usage is shown for: the last four weeks, today included.</summary>
    public const int Days = 28;

    /// <summary>
    /// Microsoft keeps the activity log for 28 days. The oldest day is left alone, because by the time it
    /// is asked for it may have just gone; this many days back from today can be read.
    /// </summary>
    public const int ReadableDays = 27;

    /// <summary>Microsoft says events can take up to an hour to appear. A day is read once this long has passed after it.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromHours(2);

    /// <summary>
    /// How many days of the period must have been read before PBI-Ops says that nothing was opened.
    /// Today cannot be read yet, and shortly after midnight neither can yesterday.
    /// </summary>
    public const int DaysForFindings = Days - 2;

    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime);

    /// <summary>The first day of the period that ends today.</summary>
    public static DateOnly Start(DateTimeOffset now) => Today(now).AddDays(-(Days - 1));

    /// <summary>The latest day whose activity log is complete.</summary>
    public static DateOnly LastComplete(DateTimeOffset now) => DateOnly.FromDateTime((now - Delay).UtcDateTime).AddDays(-1);

    /// <summary>The days of the activity log that can be read and have not been, oldest first: the oldest are gone soonest.</summary>
    public static IReadOnlyList<DateOnly> ToRead(DateTimeOffset now, IReadOnlySet<DateOnly> read)
    {
        var first = Today(now).AddDays(-ReadableDays);
        var last = LastComplete(now);
        var days = new List<DateOnly>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (!read.Contains(day)) days.Add(day);
        }

        return days;
    }
}
