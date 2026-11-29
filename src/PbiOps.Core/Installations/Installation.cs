namespace PbiOps.Core.Installations;

/// <summary>
/// The one running PBI-Ops control plane. Exactly one row exists.
/// </summary>
public sealed class Installation
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Set once, when the owner account is created. Claiming it is how setup
    /// makes sure a fresh installation gets exactly one first owner.
    /// </summary>
    public DateTimeOffset? OwnerClaimedAt { get; private set; }

    /// <summary>Null until the setup flow has been finished.</summary>
    public DateTimeOffset? SetupCompletedAt { get; private set; }

    public bool IsSetupCompleted => SetupCompletedAt is not null;

    private Installation() { }

    public static Installation Create(DateTimeOffset now) => new() { CreatedAt = now };

    public void CompleteSetup(DateTimeOffset now) => SetupCompletedAt ??= now;

    /// <summary>Which plans need a second person before they are applied.</summary>
    public PbiOps.Core.Changes.ApprovalRule Approval { get; private set; }

    public void RequireApproval(PbiOps.Core.Changes.ApprovalRule rule) => Approval = rule;
}
