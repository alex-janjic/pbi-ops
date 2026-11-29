namespace PbiOps.Core.Estate;

public enum SyncStatus
{
    Running,
    Succeeded,

    /// <summary>The inventory was imported, but at least one later step failed. The steps say which.</summary>
    PartlySucceeded,
    Failed,
}

public enum StepStatus
{
    Succeeded,
    Failed,

    /// <summary>Not attempted, because a step it depends on failed.</summary>
    Skipped,
}

/// <summary>What one part of an import did, so a part that failed never looks like "there was nothing".</summary>
public sealed class SyncStep
{
    public SyncStep(string name, StepStatus status, int count, string? detail)
    {
        Name = name;
        Status = status;
        Count = count;
        Detail = detail;
    }

    public string Name { get; private set; }

    public StepStatus Status { get; private set; }

    /// <summary>How many items the step stored.</summary>
    public int Count { get; private set; }

    /// <summary>Why it failed or was skipped.</summary>
    public string? Detail { get; private set; }
}

public static class SyncSteps
{
    public const string Inventory = "inventory";
    public const string Lineage = "lineage";
    public const string Access = "access";
    public const string Connections = "connections";
    public const string Refresh = "refresh";
    public const string Usage = "usage";
    public const string Subscriptions = "subscriptions";
}

/// <summary>One import. It records what was read, so a run that stopped half-way says so instead of looking empty.</summary>
public sealed class SyncRun
{
    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    public SyncStatus Status { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Read so far in this run. They grow while it runs.</summary>
    public int Workspaces { get; private set; }

    public int Reports { get; private set; }

    public int SemanticModels { get; private set; }

    /// <summary>Items that were there before and were not found by this run.</summary>
    public int Removed { get; private set; }

    /// <summary>Why it failed, in a sentence. The full error is in the server log.</summary>
    public string? Error { get; private set; }

    private readonly List<SyncStep> _steps = [];

    public IReadOnlyList<SyncStep> Steps => _steps;

    public void Record(SyncStep step) => _steps.Add(step);

    private SyncRun() { }

    public static SyncRun Start(Guid connectionId, DateTimeOffset now) =>
        new() { Id = Guid.CreateVersion7(now), ConnectionId = connectionId, Status = SyncStatus.Running, StartedAt = now };

    public void Progress(int workspaces, int reports, int semanticModels)
    {
        Workspaces += workspaces;
        Reports += reports;
        SemanticModels += semanticModels;
    }

    public void Succeed(int removed, DateTimeOffset now)
    {
        Removed = removed;
        Status = _steps.All(x => x.Status == StepStatus.Succeeded) ? SyncStatus.Succeeded : SyncStatus.PartlySucceeded;
        FinishedAt = now;
    }

    public void Fail(string error, DateTimeOffset now)
    {
        Error = error.Length <= 500 ? error : error[..500];
        Status = SyncStatus.Failed;
        FinishedAt = now;
    }
}
