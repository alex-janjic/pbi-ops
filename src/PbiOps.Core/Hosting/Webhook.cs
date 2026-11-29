using System.Security.Cryptography;
using System.Text;

namespace PbiOps.Core.Hosting;

/// <summary>What PBI-Ops tells other systems about, as it happens.</summary>
public static class WebhookEvents
{
    /// <summary>Sent on request, to check that an address receives.</summary>
    public const string Ping = "ping";

    public const string ImportFinished = "import.finished";
    public const string PlanFinished = "plan.finished";
    public const string FindingOpened = "finding.opened";
    public const string FindingResolved = "finding.resolved";
    public const string CustomerAdded = "customer.added";
    public const string CustomerRemoved = "customer.removed";

    /// <summary>The events an address can ask for. A ping is sent to any address, whatever it asked for.</summary>
    public static readonly IReadOnlyList<string> All =
        [ImportFinished, PlanFinished, FindingOpened, FindingResolved, CustomerAdded, CustomerRemoved];
}

/// <summary>An address another system gave PBI-Ops to be told about events at.</summary>
public sealed class Webhook
{
    public const int MaximumUrlLength = 2000;

    public Guid Id { get; private set; }

    /// <summary>The tenant it belongs to. Set when it is saved, from the tenant being worked in.</summary>
    public Guid ConnectionId { get; private set; }

    public string Url { get; private set; } = "";

    /// <summary>The secret each delivery is signed with, encrypted by the server before it is stored.</summary>
    public string ProtectedSecret { get; private set; } = "";

    /// <summary>The events it asked for.</summary>
    public List<string> Events { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    public string CreatedBy { get; private set; } = "";

    private Webhook() { }

    public static Webhook Create(string url, string protectedSecret, IEnumerable<string> events, string createdBy, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Url = url,
        ProtectedSecret = protectedSecret,
        Events = [.. events.Distinct().Order(StringComparer.Ordinal)],
        CreatedAt = now,
        CreatedBy = createdBy,
    };

    public bool Wants(string @event) => @event == WebhookEvents.Ping || Events.Contains(@event);

    /// <summary>A new signing secret. Shown to the owner once, when the webhook is created.</summary>
    public static string NewSecret() => "whsec_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// The signature of a delivery: HMAC-SHA256 over the time it was sent and its body, so a receiver can
    /// tell it came from PBI-Ops, was not altered, and is not an old delivery sent again.
    /// </summary>
    public static string Sign(string secret, long unixSeconds, string body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{unixSeconds}.{body}")));
}

/// <summary>One event on its way to one address, with how the attempts went.</summary>
public sealed class WebhookDelivery
{
    /// <summary>How long to wait before each further attempt. After the last one the delivery is given up.</summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(12)];

    public Guid Id { get; private set; }

    public Guid WebhookId { get; private set; }

    public string Event { get; private set; } = "";

    /// <summary>The body exactly as it is sent, so every attempt carries the same bytes and the same signature basis.</summary>
    public string Payload { get; private set; } = "";

    public DateTimeOffset CreatedAt { get; private set; }

    public int Attempts { get; private set; }

    /// <summary>When it is next tried. Null once it was delivered or given up.</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>The HTTP status of the last attempt, when the address answered at all.</summary>
    public int? LastStatus { get; private set; }

    /// <summary>Why the last attempt failed, in a few words.</summary>
    public string? LastError { get; private set; }

    private WebhookDelivery() { }

    public static WebhookDelivery Create(Guid webhookId, Guid id, string @event, string payload, DateTimeOffset now) => new()
    {
        Id = id,
        WebhookId = webhookId,
        Event = @event,
        Payload = payload,
        CreatedAt = now,
        NextAttemptAt = now,
    };

    public bool GivenUp => DeliveredAt is null && NextAttemptAt is null;

    public void Delivered(int status, DateTimeOffset now)
    {
        Attempts++;
        LastStatus = status;
        LastError = null;
        DeliveredAt = now;
        NextAttemptAt = null;
    }

    public void Failed(int? status, string error, DateTimeOffset now)
    {
        Attempts++;
        LastStatus = status;
        LastError = error.Length <= 300 ? error : error[..300];
        NextAttemptAt = Attempts <= Backoff.Count ? now + Backoff[Attempts - 1] : null;
    }
}

/// <summary>
/// A customer the product that shows the reports says should exist. PBI-Ops
/// compares the list with what it finds in Power BI and says where they differ.
/// </summary>
public sealed class ExpectedCustomer
{
    public const int MaximumNameLength = 100;

    public Guid ConnectionId { get; private set; }

    /// <summary>The name in lower case: how it is matched against the customers found in Power BI.</summary>
    public string Key { get; private set; } = "";

    public string Name { get; private set; } = "";

    /// <summary>The host product's own ID for the customer, kept for its convenience.</summary>
    public string? ExternalId { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private ExpectedCustomer() { }

    public static ExpectedCustomer Create(Guid connectionId, string name, string? externalId, DateTimeOffset now) => new()
    {
        ConnectionId = connectionId,
        Key = name.Trim().ToLowerInvariant(),
        Name = name.Trim(),
        ExternalId = string.IsNullOrWhiteSpace(externalId) ? null : externalId.Trim(),
        UpdatedAt = now,
    };
}

/// <summary>A finding as it was open after the last import, kept so the next import can say what opened and what was resolved.</summary>
public sealed class KnownFinding
{
    public Guid ConnectionId { get; private set; }

    public string Key { get; private set; } = "";

    public string Rule { get; private set; } = "";

    public string SubjectName { get; private set; } = "";

    public string? Customer { get; private set; }

    public string Text { get; private set; } = "";

    private KnownFinding() { }

    public static KnownFinding Create(Guid connectionId, string key, string rule, string subjectName, string? customer, string text) =>
        new() { ConnectionId = connectionId, Key = key, Rule = rule, SubjectName = subjectName, Customer = customer, Text = text.Length <= 1000 ? text : text[..1000] };
}
