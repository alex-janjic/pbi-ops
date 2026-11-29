namespace PbiOps.Core.Freshness;

/// <summary>How old a customer's data may be, as an owner promised it.</summary>
public static class FreshnessPromise
{
    public const int DefaultHours = 24;
    public const int MinimumHours = 1;

    /// <summary>Thirty days. Data older than that is not fresh by any promise worth making.</summary>
    public const int MaximumHours = 720;

    /// <summary>How far back whether the promise was kept is counted.</summary>
    public const int RecordDays = 30;

    /// <summary>How long the record of each import is kept.</summary>
    public const int KeepDays = 90;

    public static string? Problem(int hours) => hours is < MinimumHours or > MaximumHours
        ? $"Give a number of hours from {MinimumHours} to {MaximumHours}."
        : null;
}

public enum FreshnessStatus
{
    /// <summary>Its data is no older than promised.</summary>
    Fresh,

    /// <summary>Its data is older than promised.</summary>
    Stale,

    /// <summary>At least one of its models has a refresh on record, and no success of it has been seen yet.</summary>
    Unknown,

    /// <summary>None of its models refreshes: they read live, so there is no age to keep.</summary>
    NotApplicable,
}

/// <summary>One semantic model, as freshness looks at it.</summary>
/// <param name="HasRecord">True when Power BI keeps a refresh record for it, so it is meant to refresh.</param>
/// <param name="LastSucceededAt">The last successful refresh PBI-Ops has seen. Null when none has been seen.</param>
/// <param name="PromiseHours">How old its data may be: its own promise, or the fleet's. Null when it is not counted at all.</param>
public sealed record ModelRefresh(Guid ModelId, string Name, bool HasRecord, DateTimeOffset? LastSucceededAt, int? PromiseHours);

/// <param name="DataAsOf">The last successful refresh of its oldest counted model: all of its data is at least this recent.</param>
/// <param name="AgeHours">How old the data of <paramref name="Oldest"/> is now, in hours.</param>
/// <param name="Oldest">
/// The model furthest behind its promise: the one that makes the customer late, or, when it is on time, the one closest to
/// being late. When the age is not known, the model never seen to refresh successfully.
/// </param>
/// <param name="PromiseHours">The promise <paramref name="Oldest"/> is measured against.</param>
/// <param name="Models">How many of its models refresh and are counted.</param>
public sealed record CustomerFreshness(
    Guid CustomerId, FreshnessStatus Status, DateTimeOffset? DataAsOf, double? AgeHours, string? Oldest, int Models, int? PromiseHours = null);

public static class FreshnessRules
{
    /// <summary>
    /// A customer is on time when every one of its counted models is no older than that model's promise. The model that says
    /// the most is the one furthest behind its own promise, so a monthly model twenty days old does not hide a daily one that
    /// stopped. A model whose success has never been seen makes the age unknown, unless another is already late.
    /// </summary>
    public static CustomerFreshness Of(Guid customerId, IEnumerable<ModelRefresh> models, DateTimeOffset now)
    {
        var refreshing = models.Where(x => x.HasRecord && x.PromiseHours is > 0).ToList();
        if (refreshing.Count == 0) return new CustomerFreshness(customerId, FreshnessStatus.NotApplicable, null, null, null, 0);

        double Age(ModelRefresh x) => Math.Max(0, (now - x.LastSucceededAt!.Value).TotalHours);
        var known = refreshing.Where(x => x.LastSucceededAt is not null).ToList();
        var furthest = known.MaxBy(x => Age(x) / x.PromiseHours!.Value);
        var never = refreshing.Where(x => x.LastSucceededAt is null).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

        var late = furthest is not null && Age(furthest) > furthest.PromiseHours!.Value;
        var status = late ? FreshnessStatus.Stale : never is not null ? FreshnessStatus.Unknown : FreshnessStatus.Fresh;
        var named = status == FreshnessStatus.Unknown ? never! : furthest!;
        return new CustomerFreshness(
            customerId, status, known.Count == 0 ? null : known.Min(x => x.LastSucceededAt),
            named.LastSucceededAt is null ? null : Age(named), named.Name, refreshing.Count, named.PromiseHours);
    }

    /// <summary>Hours as a person says them: "40 minutes", "5 hours", "3 days".</summary>
    public static string Age(double hours) => hours switch
    {
        < 1 => "less than an hour",
        < 1.5 => "1 hour",
        < 48 => $"{Math.Round(hours):0} hours",
        _ => $"{Math.Round(hours / 24):0} days",
    };
}

/// <summary>
/// How old one model of one customer was when an import looked. Together these say how often the promise was kept, whatever
/// the promises are set to: ages are kept, not whether they were within the promise of the day.
/// </summary>
public sealed class FreshnessSample
{
    public long Id { get; private set; }

    public Guid RunId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public Guid CustomerId { get; private set; }

    /// <summary>The model's name. Null on notes made before models had promises of their own, which hold the customer's oldest model.</summary>
    public string? ModelName { get; private set; }

    /// <summary>How old its data was, in minutes. Null when no successful refresh had been seen.</summary>
    public int? AgeMinutes { get; private set; }

    private FreshnessSample() { }

    public static FreshnessSample Create(Guid runId, DateTimeOffset at, Guid customerId, string modelName, DateTimeOffset? lastSucceededAt) =>
        new()
        {
            RunId = runId,
            At = at,
            CustomerId = customerId,
            ModelName = modelName.Length > ModelPromise.MaximumNameLength ? modelName[..ModelPromise.MaximumNameLength] : modelName,
            AgeMinutes = lastSucceededAt is { } done ? (int)Math.Round(Math.Max(0, (at - done).TotalMinutes)) : null,
        };
}

/// <summary>
/// A semantic model's own promise, by its name, for every customer that has it: a monthly model is held to a month, and a
/// model whose data never changes is not counted. A model with no promise of its own is held to the fleet's.
/// </summary>
public sealed class ModelPromise
{
    public const int MaximumNameLength = 400;

    /// <summary>The tenant it belongs to. Set when it is saved, from the tenant being worked in.</summary>
    public Guid ConnectionId { get; private set; }

    public string Name { get; private set; } = "";

    /// <summary>How old its data may be, in hours. Null when it is not counted at all.</summary>
    public int? Hours { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private ModelPromise() { }

    public static ModelPromise Create(string name, int? hours, DateTimeOffset now) => new() { Name = name, Hours = hours, UpdatedAt = now };

    public void Change(int? hours, DateTimeOffset now)
    {
        Hours = hours;
        UpdatedAt = now;
    }
}
