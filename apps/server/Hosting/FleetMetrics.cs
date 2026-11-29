using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Changes;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Freshness;
using PbiOps.Core.Requests;
using PbiOps.Data;
using PbiOps.PowerBi.Http;
using Prometheus;

namespace PbiOps.Server.Hosting;

/// <param name="Enabled">Serve <c>/metrics</c>. Off unless asked for.</param>
/// <param name="Token">When set, a scrape must send it as a bearer token.</param>
public sealed record MetricsOptions(bool Enabled, string? Token)
{
    public static MetricsOptions Read(IConfiguration configuration) =>
        new(configuration.GetValue("Metrics:Enabled", false), configuration["Metrics:Token"] is { Length: > 0 } token ? token : null);
}

/// <summary>
/// The state of the fleet and of the server as Prometheus metrics: counts only, never a name. Everything is read from the
/// database when scraped, at most every half minute, so it is the same whichever replica answers and survives a restart.
/// </summary>
public sealed class FleetMetrics
{
    /// <summary>How long a reading is served before the database is asked again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    private static readonly string Version = typeof(FleetMetrics).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<FleetMetrics> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;

    private readonly Gauge _info;
    private readonly Gauge _estate;
    private readonly Gauge _customersByHealth;
    private readonly Gauge _findings;
    private readonly Gauge _freshness;
    private readonly Gauge _freshnessKept;
    private readonly Gauge _lastImport;
    private readonly Gauge _lastImportDuration;
    private readonly Gauge _lastImportStatus;
    private readonly Gauge _lastImportStepsFailed;
    private readonly Gauge _plans;
    private readonly Gauge _requests;
    private readonly Gauge _budget;
    private readonly Gauge _deliveries;
    private readonly Gauge _usageDays;
    private readonly Gauge _subscriptions;
    private readonly Gauge _scrapeFailures;
    private readonly Gauge _tenants;

    public FleetMetrics(IServiceScopeFactory scopes, TimeProvider time, ILogger<FleetMetrics> logger)
    {
        _scopes = scopes;
        _time = time;
        _logger = logger;
        Registry = Metrics.NewCustomRegistry();
        var factory = Metrics.WithCustomRegistry(Registry);

        _info = factory.CreateGauge("pbiops_info", "Always 1. The version is a label.", "version");
        _estate = factory.CreateGauge("pbiops_estate_items", "What the last import holds, by kind: customers, workspaces, reports, semantic_models.", "kind");
        _customersByHealth = factory.CreateGauge("pbiops_customers_by_health", "Customers by health, from their open findings.", "health");
        _findings = factory.CreateGauge("pbiops_findings_open", "Open findings, by severity. Dismissed ones are not counted.", "severity");
        _freshness = factory.CreateGauge("pbiops_customers_by_freshness", "Customers by whether their data is as fresh as promised.", "status");
        _freshnessKept = factory.CreateGauge("pbiops_freshness_kept_ratio", "How often a customer's data was within its promise when an import looked, in the last 30 days, from 0 to 1.");
        _lastImport = factory.CreateGauge("pbiops_last_import_timestamp_seconds", "When the last import that finished, finished, in Unix seconds.");
        _lastImportDuration = factory.CreateGauge("pbiops_last_import_duration_seconds", "How long the last finished import took.");
        _lastImportStatus = factory.CreateGauge("pbiops_last_import_status", "1 for how the last finished import ended, 0 for the other outcomes.", "status");
        _lastImportStepsFailed = factory.CreateGauge("pbiops_last_import_steps_failed", "Parts of the last finished import that failed or were skipped.");
        _plans = factory.CreateGauge("pbiops_plans", "Change plans, by status.", "status");
        _requests = factory.CreateGauge("pbiops_microsoft_requests_last_hour", "Requests to Microsoft in the last hour, by route and outcome, from the API receipt.", "route", "outcome");
        _budget = factory.CreateGauge("pbiops_microsoft_budget_per_hour", "PBI-Ops's own hourly limit for each route to Microsoft.", "route");
        _deliveries = factory.CreateGauge("pbiops_deliveries", "Webhook and alert deliveries that are waiting to be sent, or were given up.", "kind", "state");
        _usageDays = factory.CreateGauge("pbiops_usage_days_read", "Days of the last four weeks whose activity log has been read, for the tenant furthest behind.");
        _subscriptions = factory.CreateGauge("pbiops_subscriptions", "Power BI subscriptions on the fleet's reports, by where they stand.", "state");
        _tenants = factory.CreateGauge("pbiops_tenants", "Tenants: connections to Power BI, each with its own estate. Every other count is of all of them together.");
        _scrapeFailures = factory.CreateGauge("pbiops_metrics_read_failed", "1 when the last attempt to read these metrics from the database failed; the values are then the earlier ones.");

        _info.WithLabels(Version).Set(1);
        foreach (var route in RouteAllowlist.RouteNames) _budget.WithLabels(route).Set(RateBudget.PerHour.GetValueOrDefault(route, RateBudget.DefaultPerHour));
    }

    public CollectorRegistry Registry { get; }

    /// <summary>Reads the values from the database, unless they were read in the last half minute.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (_time.GetUtcNow() - _readAt < Fresh) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_time.GetUtcNow() - _readAt < Fresh) return;
            await ReadAsync(cancellationToken);
            _scrapeFailures.Set(0);
            _readAt = _time.GetUtcNow();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Reading the metrics from the database failed. The earlier values are served.");
            _scrapeFailures.Set(1);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var now = _time.GetUtcNow();

        // With no tenant chosen, counts are of every tenant together.
        _estate.WithLabels("customers").Set(await db.Customers.CountAsync(cancellationToken));
        _estate.WithLabels("workspaces").Set(await db.Workspaces.CountAsync(x => x.RemovedAt == null, cancellationToken));
        _estate.WithLabels("reports").Set(await db.Reports.CountAsync(x => x.RemovedAt == null, cancellationToken));
        _estate.WithLabels("semantic_models").Set(await db.SemanticModels.CountAsync(x => x.RemovedAt == null, cancellationToken));

        // Findings, health and freshness are worked out within one tenant at a time, and added up.
        var tenants = await db.Connections.AsNoTracking().Select(x => x.Id).ToListAsync(cancellationToken);
        _tenants.Set(tenants.Count);
        var bySeverity = new Dictionary<FindingSeverity, int>();
        var byHealth = new Dictionary<HealthStatus, int>();
        var byFreshness = new Dictionary<FreshnessStatus, int>();
        int looks = 0, kept = 0;
        int? usageDays = null;
        var subscriptions = new Dictionary<SubscriptionState, int>();
        foreach (var tenantId in tenants)
        {
            await using var tenantScope = _scopes.CreateAsyncScope();
            var inTenant = tenantScope.ServiceProvider;
            inTenant.GetRequiredService<TenantContext>().Use(tenantId);
            var tenantDb = inTenant.GetRequiredService<FleetDbContext>();

            var findings = await inTenant.GetRequiredService<FindingsReader>().ReadAsync(cancellationToken);
            foreach (var finding in findings.Open) bySeverity[finding.Severity] = bySeverity.GetValueOrDefault(finding.Severity) + 1;
            foreach (var customerId in await tenantDb.Customers.AsNoTracking().Select(x => x.Id).ToListAsync(cancellationToken))
            {
                var status = findings.HealthOf(customerId).Status;
                byHealth[status] = byHealth.GetValueOrDefault(status) + 1;
            }

            var freshness = await inTenant.GetRequiredService<FreshnessReader>().FleetAsync(cancellationToken);
            foreach (var customer in freshness.Customers) byFreshness[customer.Status] = byFreshness.GetValueOrDefault(customer.Status) + 1;
            looks += freshness.Record.Looks;
            kept += freshness.Record.Kept;

            // The tenant furthest behind in reading the activity log is the one to show.
            var read = (await inTenant.GetRequiredService<UsageReader>().ReadingAsync(cancellationToken)).DaysRead;
            usageDays = usageDays is { } fewest ? Math.Min(fewest, read) : read;

            foreach (var subscription in await inTenant.GetRequiredService<SubscriptionReader>().ReadAsync(cancellationToken))
            {
                subscriptions[subscription.State] = subscriptions.GetValueOrDefault(subscription.State) + 1;
            }
        }

        foreach (var severity in Enum.GetValues<FindingSeverity>()) _findings.WithLabels(Label(severity)).Set(bySeverity.GetValueOrDefault(severity));
        foreach (var status in Enum.GetValues<HealthStatus>()) _customersByHealth.WithLabels(Label(status)).Set(byHealth.GetValueOrDefault(status));
        foreach (var status in Enum.GetValues<FreshnessStatus>()) _freshness.WithLabels(Label(status)).Set(byFreshness.GetValueOrDefault(status));
        _freshnessKept.Set(looks == 0 ? double.NaN : (double)kept / looks);
        _usageDays.Set(usageDays ?? 0);
        foreach (var state in Enum.GetValues<SubscriptionState>()) _subscriptions.WithLabels(Label(state)).Set(subscriptions.GetValueOrDefault(state));

        var last = await db.SyncRuns.AsNoTracking().Where(x => x.Status != SyncStatus.Running && x.FinishedAt != null)
            .OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(cancellationToken);
        _lastImport.Set(last?.FinishedAt?.ToUnixTimeSeconds() ?? 0);
        _lastImportDuration.Set(last is { FinishedAt: { } finished } ? (finished - last.StartedAt).TotalSeconds : 0);
        foreach (var status in Enum.GetValues<SyncStatus>().Where(x => x != SyncStatus.Running))
        {
            _lastImportStatus.WithLabels(Label(status)).Set(last?.Status == status ? 1 : 0);
        }

        _lastImportStepsFailed.Set(last?.Steps.Count(x => x.Status != StepStatus.Succeeded) ?? 0);

        var plans = await db.ChangePlans.AsNoTracking().GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        foreach (var status in Enum.GetValues<PlanStatus>()) _plans.WithLabels(Label(status)).Set(plans.GetValueOrDefault(status));

        var hourAgo = now.AddHours(-1);
        var requests = await db.MicrosoftRequests.AsNoTracking().Where(x => x.At >= hourAgo)
            .GroupBy(x => new { x.Route, x.Outcome }).Select(g => new { g.Key.Route, g.Key.Outcome, Count = g.Count() })
            .ToListAsync(cancellationToken);
        foreach (var route in RouteAllowlist.RouteNames)
        {
            foreach (var outcome in Enum.GetValues<RequestOutcome>())
            {
                _requests.WithLabels(route, Label(outcome)).Set(requests.Where(x => x.Route == route && x.Outcome == outcome).Sum(x => x.Count));
            }
        }

        _deliveries.WithLabels("webhook", "waiting").Set(await db.WebhookDeliveries.CountAsync(x => x.DeliveredAt == null && x.NextAttemptAt != null, cancellationToken));
        _deliveries.WithLabels("webhook", "given_up").Set(await db.WebhookDeliveries.CountAsync(x => x.DeliveredAt == null && x.NextAttemptAt == null, cancellationToken));
        _deliveries.WithLabels("alert", "waiting").Set(await db.AlertDeliveries.CountAsync(x => x.DeliveredAt == null && x.NextAttemptAt != null, cancellationToken));
        _deliveries.WithLabels("alert", "given_up").Set(await db.AlertDeliveries.CountAsync(x => x.DeliveredAt == null && x.NextAttemptAt == null, cancellationToken));
    }

    /// <summary>A label value the way Prometheus users write them: lower case, words joined by underscores.</summary>
    private static string Label<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) builder.Append('_');
            builder.Append(char.ToLowerInvariant(name[i]));
        }

        return builder.ToString();
    }

    /// <summary>Compares a sent token with the configured one in constant time.</summary>
    public static bool TokenMatches(string? sent, string expected) =>
        sent is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(expected));
}

public static class MetricsEndpoints
{
    public static IEndpointRouteBuilder MapMetricsEndpoint(this IEndpointRouteBuilder routes, MetricsOptions options)
    {
        if (!options.Enabled) return routes;

        routes.MapGet("/metrics", async (HttpContext http, FleetMetrics metrics, CancellationToken cancellationToken) =>
            {
                if (options.Token is { } token)
                {
                    var header = http.Request.Headers.Authorization.ToString();
                    if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || !FleetMetrics.TokenMatches(header["Bearer ".Length..], token))
                    {
                        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        http.Response.Headers.WWWAuthenticate = "Bearer";
                        return;
                    }
                }

                await metrics.RefreshAsync(cancellationToken);
                http.Response.ContentType = "text/plain; version=0.0.4; charset=utf-8";
                http.Response.Headers.CacheControl = "no-store";
                await metrics.Registry.CollectAndExportAsTextAsync(http.Response.Body, cancellationToken);
            })
            .AllowAnonymous()
            .ExcludeFromDescription();
        return routes;
    }
}
