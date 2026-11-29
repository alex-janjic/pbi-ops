using PbiOps.Core.Findings;
using PbiOps.Core.Hosting;

namespace PbiOps.Core.Alerts;

/// <summary>Where an alert goes.</summary>
public enum AlertChannel
{
    /// <summary>A Teams channel, through the address of a workflow that posts to it.</summary>
    Teams,

    /// <summary>People, by email, through the server's mail server.</summary>
    Email,
}

/// <param name="Key">What the alert asks for, as stored and sent.</param>
/// <param name="Name">What it is called on screen.</param>
/// <param name="Description">When a message is sent, in a sentence.</param>
public sealed record AlertTopic(string Key, string Name, string Description);

/// <summary>What an alert can be told about. Each is something that went wrong, said once, when it is new.</summary>
public static class AlertTopics
{
    public const string RefreshFailed = "refresh-failed";
    public const string Drift = "drift";
    public const string ImportFailed = "import-failed";
    public const string PlanFailed = "plan-failed";
    public const string ApprovalWanted = "approval-wanted";
    public const string DataStale = "data-stale";

    /// <summary>Someone pressed "Send a test". Every alert gets it, whatever it asked for.</summary>
    public const string Test = "test";

    public static readonly IReadOnlyList<AlertTopic> All =
    [
        new(RefreshFailed, "Failed refreshes", "A semantic model's refresh failed, found by an import."),
        new(DataStale, "Data older than promised", "A customer's data became older than the freshness promised, found by an import."),
        new(Drift, "Customers that drift", "A customer lost something it should have: an expected item, its connection, its refresh schedule or its usual access."),
        new(ImportFailed, "Failed imports", "An import, or part of one, failed, so the picture of the fleet is out of date."),
        new(PlanFailed, "Failed plans", "A plan stopped on a failed step."),
        new(ApprovalWanted, "Plans waiting for a second person", "A plan was written that someone other than its writer has to approve before it is applied."),
    ];

    public static bool IsKnown(string key) => All.Any(x => x.Key == key);

    /// <summary>The findings that mean a customer no longer has what it should.</summary>
    public static readonly IReadOnlySet<string> DriftRules = new HashSet<string>
    {
        FindingRules.MissingStandard,
        FindingRules.NoConnection,
        FindingRules.ScheduleOff,
        FindingRules.AccessDiffers,
        FindingRules.NoReports,
        FindingRules.ExpectedMissing,
    };

    /// <summary>The topic a newly opened finding belongs to. Null when no alert is sent for it.</summary>
    public static string? ForRule(string rule) => rule switch
    {
        FindingRules.RefreshFailed => RefreshFailed,
        FindingRules.ImportStepFailed => ImportFailed,
        FindingRules.DataStale => DataStale,
        _ when DriftRules.Contains(rule) => Drift,
        _ => null,
    };
}

/// <summary>
/// A place told when something goes wrong in the fleet: a Teams channel or a
/// few people by email, and what it wants to hear about.
/// </summary>
public sealed class Alert
{
    public const int MaximumNameLength = 100;
    public const int MaximumAddressLength = 2000;
    public const int MaximumRecipients = 20;

    public Guid Id { get; private set; }

    /// <summary>The tenant it belongs to. Set when it is saved, from the tenant being worked in.</summary>
    public Guid ConnectionId { get; private set; }

    public string Name { get; private set; } = "";

    public AlertChannel Channel { get; private set; }

    /// <summary>
    /// The Teams workflow's address, encrypted by the server before it is stored. Anyone who has the
    /// address can post to the channel, so it is kept like a secret and never shown again.
    /// </summary>
    public string? ProtectedAddress { get; private set; }

    /// <summary>Where a Teams alert goes, without the part that lets anyone post: the host name.</summary>
    public string? AddressHint { get; private set; }

    /// <summary>The email addresses an email alert goes to.</summary>
    public List<string> Recipients { get; private set; } = [];

    public List<string> Topics { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    public string CreatedBy { get; private set; } = "";

    private Alert() { }

    public static Alert ForTeams(string name, string protectedAddress, string addressHint, IEnumerable<string> topics, string createdBy, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Name = name.Trim(),
        Channel = AlertChannel.Teams,
        ProtectedAddress = protectedAddress,
        AddressHint = addressHint,
        Topics = Sorted(topics),
        CreatedAt = now,
        CreatedBy = createdBy,
    };

    public static Alert ForEmail(string name, IEnumerable<string> recipients, IEnumerable<string> topics, string createdBy, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Name = name.Trim(),
        Channel = AlertChannel.Email,
        Recipients = [.. recipients],
        Topics = Sorted(topics),
        CreatedAt = now,
        CreatedBy = createdBy,
    };

    public void Change(string name, IEnumerable<string> topics)
    {
        Name = name.Trim();
        Topics = Sorted(topics);
    }

    public void SendTo(string protectedAddress, string addressHint)
    {
        ProtectedAddress = protectedAddress;
        AddressHint = addressHint;
    }

    public void SendTo(IEnumerable<string> recipients) => Recipients = [.. recipients];

    public bool Wants(string topic) => topic == AlertTopics.Test || Topics.Contains(topic);

    private static List<string> Sorted(IEnumerable<string> topics) => [.. topics.Distinct().Order(StringComparer.Ordinal)];
}

/// <summary>What an alert says: a title, a few lines, and where to look.</summary>
/// <param name="Link">The page in PBI-Ops that shows more, as a path such as /refresh. Made a full address when the server knows its own.</param>
public sealed record AlertMessage(string Topic, string Title, IReadOnlyList<string> Lines, string? Link);

/// <summary>One message on its way to one alert, with how the attempts went.</summary>
public sealed class AlertDelivery
{
    public const int MaximumTitleLength = 300;
    public const int MaximumLineLength = 500;

    public Guid Id { get; private set; }

    public Guid AlertId { get; private set; }

    public string Topic { get; private set; } = "";

    public string Title { get; private set; } = "";

    public List<string> Lines { get; private set; } = [];

    public string? Link { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public int Attempts { get; private set; }

    /// <summary>When it is next tried. Null once it was delivered or given up.</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>Why the last attempt failed, in a sentence.</summary>
    public string? LastError { get; private set; }

    private AlertDelivery() { }

    public static AlertDelivery Create(Guid alertId, AlertMessage message, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        AlertId = alertId,
        Topic = message.Topic,
        Title = Cut(message.Title, MaximumTitleLength),
        Lines = [.. message.Lines.Select(x => Cut(x, MaximumLineLength))],
        Link = message.Link,
        CreatedAt = now,
        NextAttemptAt = now,
    };

    public bool GivenUp => DeliveredAt is null && NextAttemptAt is null;

    public void Delivered(DateTimeOffset now)
    {
        Attempts++;
        LastError = null;
        DeliveredAt = now;
        NextAttemptAt = null;
    }

    /// <summary>Tried again later, on the same steps as a webhook delivery, and then given up.</summary>
    public void Failed(string error, DateTimeOffset now)
    {
        Attempts++;
        LastError = Cut(error, 300);
        NextAttemptAt = Attempts <= WebhookDelivery.Backoff.Count ? now + WebhookDelivery.Backoff[Attempts - 1] : null;
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
