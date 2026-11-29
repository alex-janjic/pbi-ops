namespace PbiOps.Core.Fleet;

/// <summary>
/// The only way PBI-Ops learns about a Power BI estate. It can read and
/// nothing else: there is no method here that changes anything, by design.
/// One implementation talks to Microsoft, one simulates a fleet.
/// </summary>
public interface IFleetReader : IDisposable
{
    /// <summary>Checks, one capability at a time, what this connection can read. Never throws for a failed check.</summary>
    Task<IReadOnlyList<CapabilityResult>> CheckAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<CapacityInfo>> GetCapacitiesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Every workspace on the given capacities, with its reports and semantic models, and its access where the source still says it here.
    /// Workspaces on other capacities are never returned, no capacities means no workspaces, and a
    /// capacity the connection is not scoped for is skipped.
    /// </summary>
    IAsyncEnumerable<WorkspaceInfo> GetWorkspacesAsync(
        IReadOnlyCollection<Guid> capacityIds, CancellationToken cancellationToken);

    /// <summary>Every gateway the connection can see. The list is not limited to the scope; the caller keeps only what the scope uses.</summary>
    Task<IReadOnlyList<GatewayInfo>> GetGatewaysAsync(CancellationToken cancellationToken);

    /// <summary>Every connection the connection can see. Not limited to the scope, as above.</summary>
    Task<IReadOnlyList<DataConnectionInfo>> GetConnectionsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Scans these workspaces: which data sources their semantic models use, and who has access to each.
    /// Only what belongs to the given workspaces is returned.
    /// </summary>
    Task<EstateScan> ScanAsync(IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken);

    /// <summary>The last refresh of the models on the given capacities. Models that never refresh are simply absent.</summary>
    Task<IReadOnlyList<RefreshInfo>> GetRefreshStatesAsync(
        IReadOnlyCollection<Guid> capacityIds, CancellationToken cancellationToken);

    /// <summary>
    /// How often each report in the given workspaces was opened on one day (UTC), from Power BI's activity log.
    /// Reports nobody opened are absent. Only counts come back: who opened a report never leaves the reader.
    /// </summary>
    Task<IReadOnlyList<Usage.ReportViews>> GetReportViewsAsync(
        DateOnly day, IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken);

    /// <summary>
    /// The email subscriptions one person owns, read by their ID in Microsoft Entra. Power BI keeps no list of every
    /// subscription, so they are read person by person. All of the person's subscriptions come back, also on reports
    /// outside the scope; the caller keeps only those on reports it imported.
    /// </summary>
    Task<IReadOnlyList<SubscriptionInfo>> GetSubscriptionsAsync(Guid personId, CancellationToken cancellationToken);

    /// <summary>
    /// The definition (.rdl) of a paginated report in a workspace in scope, to promote it to standard. A definition holds
    /// no data. Anything that is not a report definition is refused and never handed back.
    /// </summary>
    /// <exception cref="ReportFileUnavailableException">The report is not there, or its definition cannot be had.</exception>
    Task<byte[]> GetReportDefinitionAsync(Guid workspaceId, Guid reportId, CancellationToken cancellationToken);
}

/// <summary>A report's file could not be had from the source, with why in a sentence.</summary>
public sealed class ReportFileUnavailableException(string reason) : Exception(reason);

public static class FleetReaderExtensions
{
    /// <summary>Which data sources the semantic models in these workspaces use, for a caller that wants nothing else from the scan.</summary>
    public static async Task<IReadOnlyList<ModelDatasourceInfo>> GetModelDatasourcesAsync(
        this IFleetReader reader, IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken) =>
        (await reader.ScanAsync(workspaceIds, cancellationToken)).Datasources;
}

/// <summary>Builds the reader for a connection.</summary>
public interface IFleetReaderFactory
{
    /// <param name="workspaceIds">Workspaces already imported, which the reader may ask about by ID.</param>
    IFleetReader Create(Connections.Connection connection, IReadOnlyCollection<Guid>? workspaceIds = null);
}
