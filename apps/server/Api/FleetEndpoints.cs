using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Data;

namespace PbiOps.Server.Api;

public sealed record HealthReasonResponse(string Code, string Text);

/// <summary>How fresh a customer's data is, now.</summary>
/// <param name="DataAsOf">The last successful refresh of its stalest semantic model.</param>
/// <param name="AgeHours">How old that is, in hours.</param>
/// <param name="Oldest">The model furthest behind its promise, or the one never seen to refresh successfully.</param>
/// <param name="AgeHours">How old the data of that model is, in hours.</param>
/// <param name="PromiseHours">The promise that model is held to: its own, or the fleet's.</param>
public sealed record FreshnessResponse(
    Core.Freshness.FreshnessStatus Status, DateTimeOffset? DataAsOf, double? AgeHours, string? Oldest, int? PromiseHours = null)
{
    public static FreshnessResponse From(Core.Freshness.CustomerFreshness freshness) =>
        new(freshness.Status, freshness.DataAsOf, freshness.AgeHours is { } age ? Math.Round(age, 1) : null, freshness.Oldest, freshness.PromiseHours);
}

/// <param name="Reasons">Why the status is what it is. Empty when healthy.</param>
/// <param name="FailedRefreshes">Semantic models whose last refresh failed.</param>
public sealed record CustomerSummaryResponse(
    Guid Id,
    string Name,
    IReadOnlyList<string> Environments,
    HealthStatus Status,
    IReadOnlyList<HealthReasonResponse> Reasons,
    int Workspaces,
    int Reports,
    int SemanticModels,
    int FailedRefreshes,
    DateTimeOffset? LastRefreshAt,
    FreshnessResponse? Freshness = null);

/// <param name="PortalUrl">Where to open it in Power BI.</param>
public sealed record CustomerWorkspaceResponse(Guid Id, string Name, string? Environment, int Reports, int SemanticModels, string PortalUrl);

/// <param name="Expected">True when it is a standard item or part of a pack. False for a report the customer has that no rule or pack names.</param>
public sealed record CustomerReportResponse(Guid Id, string Name, ReportKind Kind, Guid WorkspaceId, DateTimeOffset? ModifiedAt, string PortalUrl, bool Expected);

/// <param name="LastRefreshStatus">As Power BI reports it. Null when there is no refresh on record.</param>
/// <param name="DataSource">Where the model reads from, when lineage was read.</param>
public sealed record CustomerModelResponse(
    Guid Id,
    string Name,
    Guid WorkspaceId,
    string? LastRefreshStatus,
    DateTimeOffset? LastRefreshAt,
    bool? RefreshScheduleEnabled,
    string? DataSource,
    string PortalUrl);

/// <param name="MatchedBy">"lineage" when a semantic model uses it, "name" when only its name points at this customer.</param>
public sealed record CustomerConnectionResponse(Guid Id, string Name, string Type, string? Path, string? CredentialType, string MatchedBy);

public sealed record CustomerAccessResponse(string DisplayName, PrincipalKind Kind, string Role, string Workspace);

/// <param name="Pack">The pack that makes it expected of this customer. Null for a standard item.</param>
/// <param name="Environment">The environment it is missing in, when the customer is in more than one. Null otherwise.</param>
public sealed record MissingItemResponse(string Name, CatalogKind Kind, string? Pack = null, string? Environment = null);

/// <param name="Given">True when this customer was given the pack.</param>
/// <param name="Items">How many reports and models are in the pack.</param>
/// <param name="Has">How many of them this customer has.</param>
public sealed record CustomerPackResponse(Guid Id, string Name, bool Given, int Items, int Has);

/// <param name="Packs">The packs that hold it, none of which this customer was given.</param>
public sealed record UngivenItemResponse(string Name, CatalogKind Kind, IReadOnlyList<string> Packs);

/// <param name="MissingStandard">Reports and models this customer should have and lacks: standard ones, and those of its packs.</param>
/// <param name="Packs">Every pack, with whether this customer was given it.</param>
/// <param name="Ungiven">What it has from a pack it was not given.</param>
public sealed record CustomerDetailResponse(
    CustomerSummaryResponse Customer,
    IReadOnlyList<MissingItemResponse> MissingStandard,
    IReadOnlyList<CustomerWorkspaceResponse> Workspaces,
    IReadOnlyList<CustomerReportResponse> Reports,
    IReadOnlyList<CustomerModelResponse> SemanticModels,
    IReadOnlyList<CustomerConnectionResponse> Connections,
    IReadOnlyList<CustomerAccessResponse> Access,
    IReadOnlyList<CustomerPackResponse>? Packs = null,
    IReadOnlyList<UngivenItemResponse>? Ungiven = null);

public static class FleetEndpoints
{
    private const string Portal = "https://app.powerbi.com";

    public static IEndpointRouteBuilder MapFleetEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/customers").WithTags("Customers").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetCustomers)
            .WithName("GetCustomers")
            .WithSummary("Every customer with its health and totals, for the fleet screen.");

        group.MapGet("/{id:guid}", GetCustomer)
            .WithName("GetCustomer")
            .WithSummary("One customer: workspaces, reports, semantic models, connections and access.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<Ok<List<CustomerSummaryResponse>>> GetCustomers(
        FleetDbContext db, FindingsReader findings, FreshnessReader freshness, CancellationToken cancellationToken)
    {
        var customers = await db.Customers.AsNoTracking().OrderBy(x => x.DisplayName).ToListAsync(cancellationToken);
        var facts = await LoadFactsAsync(db, null, cancellationToken);
        var snapshot = await findings.ReadAsync(cancellationToken);
        var fresh = await FreshnessAsync(freshness, cancellationToken);
        return TypedResults.Ok(customers.Select(x => Summarize(x, facts, snapshot, fresh)).ToList());
    }

    /// <summary>Every customer's freshness, by customer.</summary>
    internal static async Task<Dictionary<Guid, Core.Freshness.CustomerFreshness>> FreshnessAsync(FreshnessReader freshness, CancellationToken cancellationToken) =>
        (await freshness.NowAsync(await freshness.PromiseHoursAsync(cancellationToken), cancellationToken)).ToDictionary(x => x.CustomerId);

    private static async Task<Results<Ok<CustomerDetailResponse>, ProblemHttpResult>> GetCustomer(
        Guid id, FleetDbContext db, FindingsReader findings, ConnectionUsageReader usage, CatalogReader catalog, FreshnessReader freshness, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (customer is null) return TypedResults.Problem(title: "No such customer.", statusCode: StatusCodes.Status404NotFound);

        var snapshot = await findings.ReadAsync(cancellationToken);
        var missing = snapshot.Facts.MissingStandard.GetValueOrDefault(id) ?? [];
        var standard = await catalog.ReadAsync(cancellationToken);
        var has = standard.Items.Where(x => x.CustomerId == id).Select(x => x.Key).ToHashSet();

        var ruled = standard.Catalog.Standard.ToHashSet();
        bool Expected(CatalogKey key) => ruled.Contains(key) || standard.Expected.OnlyFor(key) is not null;

        var facts = await LoadFactsAsync(db, id, cancellationToken);
        var workspaces = facts.Workspaces;
        var workspaceIds = workspaces.Select(x => x.Id).ToList();
        var names = workspaces.ToDictionary(x => x.Id, x => x.Name);

        var reports = await db.Reports.AsNoTracking()
            .Where(x => workspaceIds.Contains(x.WorkspaceId) && x.RemovedAt == null).OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var models = await db.SemanticModels.AsNoTracking()
            .Where(x => workspaceIds.Contains(x.WorkspaceId) && x.RemovedAt == null).OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var modelIds = models.Select(x => x.Id).ToList();
        var datasources = await db.ModelDatasources.AsNoTracking().Where(x => modelIds.Contains(x.SemanticModelId)).ToListAsync(cancellationToken);
        var access = await db.WorkspaceAccess.AsNoTracking().Where(x => workspaceIds.Contains(x.WorkspaceId)).ToListAsync(cancellationToken);

        // Matched the same way as on the Connections screen: by the models that use it, or failing that by its name.
        var connections = (await usage.ReadAsync(cancellationToken)).Connections
            .Where(x => x.CustomerIds.Contains(id))
            .Select(x => new CustomerConnectionResponse(
                x.Connection.Id, x.Connection.Name, x.Connection.Type, x.Connection.Path, x.Connection.CredentialType, x.MatchedBy!))
            .ToList();

        return TypedResults.Ok(new CustomerDetailResponse(
            Summarize(customer, facts, snapshot, await FreshnessAsync(freshness, cancellationToken)),
            // A customer in several environments is told where each item is missing.
            standard.SeveralEnvironments
                ? [.. (standard.MissingIn.GetValueOrDefault(id) ?? []).OrderBy(x => x.Key.Kind).ThenBy(x => x.Key.Name).ThenBy(x => x.Environment)
                    .Select(x => new MissingItemResponse(x.Key.Name, x.Key.Kind, standard.Expected.PackOf(id, x.Key), x.Environment))]
                : [.. missing.OrderBy(x => x.Kind).ThenBy(x => x.Name).Select(x => new MissingItemResponse(x.Name, x.Kind, standard.Expected.PackOf(id, x)))],
            [.. workspaces.OrderBy(x => x.Name).Select(x => new CustomerWorkspaceResponse(
                x.Id, x.Name, x.Environment,
                reports.Count(r => r.WorkspaceId == x.Id), models.Count(m => m.WorkspaceId == x.Id), $"{Portal}/groups/{x.Id}"))],
            [.. reports.Select(x => new CustomerReportResponse(
                x.Id, x.Name, x.Kind, x.WorkspaceId, x.ModifiedAt,
                $"{Portal}/groups/{x.WorkspaceId}/{(x.Kind == ReportKind.Paginated ? "rdlreports" : "reports")}/{x.Id}",
                Expected(new CatalogKey(x.Name, x.Kind == ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport))))],
            [.. models.Select(x => new CustomerModelResponse(
                x.Id, x.Name, x.WorkspaceId, x.LastRefreshStatus, x.LastRefreshEndedAt ?? x.LastRefreshStartedAt,
                x.RefreshScheduleEnabled,
                datasources.FirstOrDefault(d => d.SemanticModelId == x.Id) is { } source
                    ? string.Join(" · ", new[] { source.Type, source.Server, source.Database }.Where(s => !string.IsNullOrEmpty(s)))
                    : null,
                $"{Portal}/groups/{x.WorkspaceId}/datasets/{x.Id}/details"))],
            connections,
            [.. access.OrderBy(x => x.DisplayName).Select(x => new CustomerAccessResponse(x.DisplayName, x.Kind, x.Role, names[x.WorkspaceId]))],
            [.. standard.Expected.Packs.Select(x => new CustomerPackResponse(x.Id, x.Name, x.CustomerIds.Contains(id), x.Items.Count, x.Items.Count(has.Contains)))],
            [.. (standard.Ungiven.GetValueOrDefault(id) ?? []).Select(x => new UngivenItemResponse(x.Key.Name, x.Key.Kind, x.Packs))]));
    }

    private sealed record Facts(List<Workspace> Workspaces, Dictionary<Guid, int> ReportsByWorkspace, ILookup<Guid, SemanticModel> ModelsByWorkspace);

    private static async Task<Facts> LoadFactsAsync(FleetDbContext db, Guid? customerId, CancellationToken cancellationToken)
    {
        var workspaces = await db.Workspaces.AsNoTracking()
            .Where(x => x.RemovedAt == null && x.CustomerId != null && (customerId == null || x.CustomerId == customerId))
            .ToListAsync(cancellationToken);
        var ids = workspaces.Select(x => x.Id).ToList();

        var reports = await db.Reports.Where(x => x.RemovedAt == null && ids.Contains(x.WorkspaceId))
            .GroupBy(x => x.WorkspaceId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        var models = await db.SemanticModels.AsNoTracking().Where(x => x.RemovedAt == null && ids.Contains(x.WorkspaceId)).ToListAsync(cancellationToken);

        return new Facts(workspaces, reports, models.ToLookup(x => x.WorkspaceId));
    }

    private static CustomerSummaryResponse Summarize(
        Customer customer, Facts facts, FindingsSnapshot findings, IReadOnlyDictionary<Guid, Core.Freshness.CustomerFreshness> freshness)
    {
        var workspaces = facts.Workspaces.Where(x => x.CustomerId == customer.Id).ToList();
        var models = workspaces.SelectMany(x => facts.ModelsByWorkspace[x.Id]).ToList();

        // Health is the roll-up of the customer's open findings and nothing else.
        var health = findings.HealthOf(customer.Id);

        return new CustomerSummaryResponse(
            customer.Id,
            customer.DisplayName,
            [.. workspaces.Select(x => x.Environment).Where(x => x is not null).Select(x => x!).Distinct().Order()],
            health.Status,
            [.. health.Reasons.Select(x => new HealthReasonResponse(x.Code, x.Text))],
            workspaces.Count,
            workspaces.Sum(x => facts.ReportsByWorkspace.GetValueOrDefault(x.Id)),
            models.Count,
            models.Count(x => string.Equals(x.LastRefreshStatus, "Failed", StringComparison.OrdinalIgnoreCase)),
            models.Max(x => x.LastRefreshEndedAt ?? x.LastRefreshStartedAt),
            freshness.TryGetValue(customer.Id, out var fresh) ? FreshnessResponse.From(fresh) : null);
    }
}
