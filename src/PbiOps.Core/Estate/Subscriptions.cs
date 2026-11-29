using PbiOps.Core.Fleet;

namespace PbiOps.Core.Estate;

/*
 * Email subscriptions people set up in Power BI on reports in scope. PBI-Ops reads them and never creates,
 * changes or sends one. Power BI lists subscriptions only per person, so the import asks for the people who
 * have access to a workspace in scope, and for anyone already known to own a subscription.
 */

/// <summary>A subscription on an imported report, as its owner's last reading left it. One that is gone is deleted.</summary>
public sealed class Subscription
{
    public const int MaximumTitleLength = 400;

    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    /// <summary>The owner's ID in Microsoft Entra. Power BI sends the subscription as this person.</summary>
    public Guid OwnerId { get; private set; }

    public Guid ReportId { get; private set; }

    public Guid WorkspaceId { get; private set; }

    public string Title { get; private set; } = "";

    public bool Enabled { get; private set; }

    public string? Frequency { get; private set; }

    public string? AttachmentFormat { get; private set; }

    public DateTimeOffset? StartsAt { get; private set; }

    public DateTimeOffset? EndsAt { get; private set; }

    /// <summary>When its owner's subscriptions were last read and it was among them.</summary>
    public DateTimeOffset ReadAt { get; private set; }

    private Subscription() { }

    public static Subscription Create(Guid connectionId, Guid workspaceId, SubscriptionInfo info, DateTimeOffset now) =>
        new Subscription { Id = info.Id, ConnectionId = connectionId }.Seen(workspaceId, info, now);

    public Subscription Seen(Guid workspaceId, SubscriptionInfo info, DateTimeOffset now)
    {
        OwnerId = info.OwnerId;
        ReportId = info.ArtifactId;
        WorkspaceId = workspaceId;
        Title = info.Title.Length <= MaximumTitleLength ? info.Title : info.Title[..MaximumTitleLength];
        Enabled = info.Enabled;
        Frequency = string.IsNullOrWhiteSpace(info.Frequency) ? null : info.Frequency;
        AttachmentFormat = string.IsNullOrWhiteSpace(info.AttachmentFormat) ? null : info.AttachmentFormat;
        StartsAt = info.StartsAt;
        EndsAt = info.EndsAt;
        ReadAt = now;
        return this;
    }
}

/// <summary>
/// A person whose subscriptions are read: someone with access to a workspace in scope, or someone who owns a
/// subscription that was read before. Kept so the people asked least recently are asked first, and so an owner
/// who lost access is still named.
/// </summary>
public sealed class SubscriptionOwner
{
    public Guid ConnectionId { get; private set; }

    /// <summary>The person's ID in Microsoft Entra.</summary>
    public Guid PersonId { get; private set; }

    /// <summary>Their name as workspace access last listed it.</summary>
    public string DisplayName { get; private set; } = "";

    /// <summary>When their subscriptions were last read. Null until they have been.</summary>
    public DateTimeOffset? ReadAt { get; private set; }

    private SubscriptionOwner() { }

    public static SubscriptionOwner Create(Guid connectionId, Guid personId, string displayName) =>
        new() { ConnectionId = connectionId, PersonId = personId, DisplayName = displayName };

    public void Named(string displayName)
    {
        if (!string.IsNullOrWhiteSpace(displayName)) DisplayName = displayName;
    }

    public void Read(DateTimeOffset now) => ReadAt = now;
}

/// <summary>Where a subscription stands, worked out from what Power BI said and today's date.</summary>
public enum SubscriptionState
{
    /// <summary>Switched on, with no end in the next two weeks, and its owner still listed with access.</summary>
    Sending,

    /// <summary>Switched off in Power BI.</summary>
    Off,

    /// <summary>Its end date has passed, so Power BI sends it no more.</summary>
    Ended,

    /// <summary>It ends within <see cref="SubscriptionRules.EndingSoonDays"/> days.</summary>
    Ending,

    /// <summary>Its owner is no longer listed with access to the workspace of the report it sends.</summary>
    OwnerWithoutAccess,
}

public static class SubscriptionRules
{
    /// <summary>A subscription that ends within this many days is said to end soon.</summary>
    public const int EndingSoonDays = 14;

    /// <summary>
    /// The one state that matters most. Off and ended come first: neither sends anything, whoever owns it.
    /// An owner without access matters more than an end date that is still to come.
    /// </summary>
    public static SubscriptionState StateOf(bool enabled, DateTimeOffset? endsAt, bool ownerHasAccess, DateTimeOffset now)
    {
        if (!enabled) return SubscriptionState.Off;
        if (endsAt is { } end && end <= now) return SubscriptionState.Ended;
        if (!ownerHasAccess) return SubscriptionState.OwnerWithoutAccess;
        if (endsAt is { } soon && soon <= now.AddDays(EndingSoonDays)) return SubscriptionState.Ending;
        return SubscriptionState.Sending;
    }
}
