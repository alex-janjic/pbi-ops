namespace PbiOps.Core.Changes;

public enum PlanKind
{
    /// <summary>Set up a new customer: workspaces, access, connections and the standard items.</summary>
    Onboard,

    /// <summary>Remove a customer: its workspaces and the connections only it uses.</summary>
    Offboard,

    /// <summary>Publish a release of a standard item to customers, a wave at a time.</summary>
    Rollout,

    /// <summary>Point semantic models at their customer's connection.</summary>
    Rebind,

    /// <summary>Act on findings: refresh, switch schedules on, add what is missing.</summary>
    Repair,

    /// <summary>Take a rollout back: publish again what each customer had before it.</summary>
    Rollback,
}

public enum PlanStatus
{
    /// <summary>Written down and previewable. Nothing has been done.</summary>
    Draft,

    Running,

    /// <summary>Stopped between waves, or after a failure in a wave. An operator decides whether it goes on.</summary>
    Paused,

    Succeeded,

    /// <summary>A step failed and the plan stopped. Steps already done stay done.</summary>
    Failed,

    /// <summary>Stopped by an operator. Steps already done stay done.</summary>
    Cancelled,
}

public enum ChangeStepStatus
{
    Pending,
    Running,
    Done,
    Failed,

    /// <summary>Not attempted, because an earlier step for the same customer failed or the plan was cancelled.</summary>
    Skipped,
}

/// <summary>One step of a plan: a single operation, who it is for and how it went.</summary>
public sealed class ChangeStep
{
    public const int MaximumErrorLength = 1000;

    public Guid PlanId { get; private set; }

    /// <summary>Its place in the plan, from 1. Steps run in this order.</summary>
    public int Ordinal { get; private set; }

    /// <summary>The wave it belongs to, from 1. A plan that is not a rollout has one wave.</summary>
    public int Wave { get; private set; }

    public Guid? CustomerId { get; private set; }

    /// <summary>The customer's name when the plan was written, kept so the plan still reads after the customer is gone.</summary>
    public string? CustomerName { get; private set; }

    public FleetOperation Operation { get; private set; } = null!;

    /// <summary>The operation in a sentence, as written when the plan was made.</summary>
    public string Summary { get; private set; } = "";

    public ChangeStepStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public string? Error { get; private set; }

    /// <summary>The ID of what the step created, for later steps that refer to it.</summary>
    public Guid? ResultId { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    private ChangeStep() { }

    internal static ChangeStep Create(Guid planId, int ordinal, StepDraft draft) => new()
    {
        PlanId = planId,
        Ordinal = ordinal,
        Wave = draft.Wave,
        CustomerId = draft.CustomerId,
        CustomerName = draft.CustomerName,
        Operation = draft.Operation,
        Summary = draft.Operation.Describe(),
    };

    public void Begin(DateTimeOffset now)
    {
        Status = ChangeStepStatus.Running;
        Attempts++;
        Error = null;
        StartedAt = now;
        FinishedAt = null;
    }

    public void Complete(Guid? resultId, DateTimeOffset now)
    {
        Status = ChangeStepStatus.Done;
        ResultId = resultId ?? ResultId;
        FinishedAt = now;
    }

    public void Fail(string error, DateTimeOffset now)
    {
        Status = ChangeStepStatus.Failed;
        Error = error.Length <= MaximumErrorLength ? error : error[..MaximumErrorLength];
        FinishedAt = now;
    }

    public void Skip(string why)
    {
        Status = ChangeStepStatus.Skipped;
        Error = why;
    }

    /// <summary>Puts a failed or skipped step back in line, to be tried again.</summary>
    public void Requeue()
    {
        Status = ChangeStepStatus.Pending;
        Error = null;
    }
}

/// <summary>A step as a planner writes it, before the plan has an ID.</summary>
public sealed record StepDraft(FleetOperation Operation, Guid? CustomerId = null, string? CustomerName = null, int Wave = 1);

/// <summary>Packs a plan gives to the customer it sets up, recorded when the plan is applied.</summary>
/// <param name="CustomerKey">The customer's name in lower case. The customer itself only exists once the next import has seen its workspace.</param>
public sealed record PackGift(string CustomerKey, IReadOnlyList<Guid> PackIds);

/// <summary>What a planner hands back: the steps, and what the operator should know before applying them.</summary>
/// <param name="Notes">Things left out or assumed, each a sentence.</param>
/// <param name="Gives">Packs the customer is recorded as having once the plan is applied. Null for none.</param>
public sealed record PlanDraft(string Title, IReadOnlyList<StepDraft> Steps, IReadOnlyList<string> Notes, PackGift? Gives = null);

/// <summary>Either a plan, or why one could not be written, by field.</summary>
public sealed record PlanningResult(PlanDraft? Draft, IReadOnlyDictionary<string, string[]> Errors)
{
    public static PlanningResult Of(PlanDraft draft) => new(draft, new Dictionary<string, string[]>());

    public static PlanningResult Invalid(string field, string message) => new(null, new Dictionary<string, string[]> { [field] = [message] });

    public static PlanningResult Invalid(IReadOnlyDictionary<string, string[]> errors) => new(null, errors);
}

/// <summary>
/// A set of changes to a Power BI estate, written down in full before any of
/// them is made. The plan is the preview: what it lists is exactly what
/// applying it does, in that order.
/// </summary>
public sealed class ChangePlan
{
    public const int MaximumTitleLength = 300;

    private readonly List<ChangeStep> _steps = [];

    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    public PlanKind Kind { get; private set; }

    public string Title { get; private set; } = "";

    public PlanStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Who wrote the plan.</summary>
    public string CreatedBy { get; private set; } = "";

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Things left out or assumed when the plan was written.</summary>
    public List<string> Notes { get; private set; } = [];

    /// <summary>Why it is paused or failed, in a sentence.</summary>
    public string? Detail { get; private set; }

    /// <summary>True when a rollout waits for an operator after its first wave before going on.</summary>
    public bool PauseAfterFirstWave { get; private set; }

    /// <summary>
    /// Held by the server that is running the plan, and renewed while it works. A plan whose lease has
    /// run out was interrupted, for example by a restart, and is picked up again.
    /// </summary>
    public DateTimeOffset? LeaseUntil { get; private set; }

    /// <summary>Set when an operator cancels a plan that is running. The runner stops before its next step.</summary>
    public bool CancelRequested { get; private set; }

    /// <summary>The customer an onboarding gives packs to, by its key. Null when the plan gives none.</summary>
    public string? GivesTo { get; private set; }

    /// <summary>The packs that customer is recorded as having when the plan is applied.</summary>
    public List<Guid> GivesPacks { get; private set; } = [];

    /// <summary>Who approved the plan as the second person. Null when nobody did.</summary>
    public string? ApprovedBy { get; private set; }

    public DateTimeOffset? ApprovedAt { get; private set; }

    public IReadOnlyList<ChangeStep> Steps => _steps;

    private ChangePlan() { }

    /// <summary>Records the second person. Whether they may be it is decided by <see cref="Approvals.WhyNot"/>.</summary>
    public void Approve(string who, DateTimeOffset now)
    {
        if (Status != PlanStatus.Draft) throw new InvalidOperationException("Only a plan that has not been started can be approved.");
        ApprovedBy = who;
        ApprovedAt = now;
    }

    public static ChangePlan Create(
        Guid connectionId, PlanKind kind, PlanDraft draft, string createdBy, DateTimeOffset now, bool pauseAfterFirstWave = false)
    {
        var plan = new ChangePlan
        {
            Id = Guid.CreateVersion7(now),
            ConnectionId = connectionId,
            Kind = kind,
            Title = draft.Title.Length <= MaximumTitleLength ? draft.Title : draft.Title[..MaximumTitleLength],
            Status = PlanStatus.Draft,
            CreatedAt = now,
            CreatedBy = createdBy,
            Notes = [.. draft.Notes],
            PauseAfterFirstWave = pauseAfterFirstWave,
            GivesTo = draft.Gives is { PackIds.Count: > 0 } gift ? gift.CustomerKey : null,
            GivesPacks = [.. draft.Gives?.PackIds ?? []],
        };

        plan._steps.AddRange(draft.Steps.Select((step, index) => ChangeStep.Create(plan.Id, index + 1, step)));
        return plan;
    }

    public bool CanStart => Status == PlanStatus.Draft && _steps.Count > 0;

    public bool CanContinue => Status is PlanStatus.Paused or PlanStatus.Failed;

    public bool CanCancel => Status is PlanStatus.Running or PlanStatus.Paused or PlanStatus.Failed;

    /// <summary>A plan that has not changed anything can be thrown away; one that has is kept as the record of what was done.</summary>
    public bool CanDelete => Status == PlanStatus.Draft;

    public void Start(DateTimeOffset now)
    {
        if (!CanStart) throw new InvalidOperationException($"A {Status} plan cannot be started.");
        Status = PlanStatus.Running;
        StartedAt = now;
        Detail = null;
    }

    /// <summary>Goes on after a pause or a failure. Failed and skipped steps are tried again.</summary>
    public void Continue()
    {
        if (!CanContinue) throw new InvalidOperationException($"A {Status} plan cannot be continued.");
        foreach (var step in _steps.Where(x => x.Status is ChangeStepStatus.Failed or ChangeStepStatus.Skipped)) step.Requeue();
        Status = PlanStatus.Running;
        FinishedAt = null;
        Detail = null;
        // An operator who continues past the first wave has seen it; the rest runs through.
        PauseAfterFirstWave = false;
    }

    public void Pause(string why)
    {
        Status = PlanStatus.Paused;
        Detail = why;
        LeaseUntil = null;
    }

    public void Succeed(DateTimeOffset now)
    {
        Status = PlanStatus.Succeeded;
        FinishedAt = now;
        Detail = null;
        LeaseUntil = null;
    }

    public void Fail(string why, DateTimeOffset now)
    {
        Status = PlanStatus.Failed;
        FinishedAt = now;
        Detail = why;
        LeaseUntil = null;
    }

    public void Cancel(DateTimeOffset now)
    {
        if (!CanCancel) throw new InvalidOperationException($"A {Status} plan cannot be cancelled.");
        foreach (var step in _steps.Where(x => x.Status is ChangeStepStatus.Pending or ChangeStepStatus.Running))
        {
            step.Skip("The plan was cancelled before this step ran.");
        }

        Status = PlanStatus.Cancelled;
        FinishedAt = now;
        Detail = null;
        LeaseUntil = null;
        CancelRequested = false;
    }

    /// <summary>Asks the runner to stop. A plan that is not running is cancelled with <see cref="Cancel"/> instead.</summary>
    public void RequestCancel() => CancelRequested = true;

    public void Lease(DateTimeOffset until) => LeaseUntil = until;
}
