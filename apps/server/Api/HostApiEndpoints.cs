using System.Reflection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Fleet;
using PbiOps.Core.Hosting;
using PbiOps.Data;
using PbiOps.Server.Auth;

namespace PbiOps.Server.Api;

/* The host API: what the product that shows the reports, a pipeline or the command line calls. Signed in with an API key. */

/// <param name="Connected">True when Power BI, or the demo fleet, is connected.</param>
/// <param name="ActionsLocked">True when embed tokens and exports cannot be asked for on this connection.</param>
/// <param name="LastImportAt">When the fleet was last read to the end.</param>
public sealed record HostStatusResponse(string Version, bool Connected, bool ActionsLocked, DateTimeOffset? LastImportAt, int Customers);

public sealed record HostWorkspaceResponse(Guid Id, string Name);

/// <param name="Key">The customer's name in lower case. Stable, and what the other host API routes take.</param>
/// <param name="Packs">The packs the customer was given, by name.</param>
/// <param name="Freshness">Whether its data is as fresh as promised: Fresh, Stale, Unknown, or NotApplicable when it has no data that refreshes.</param>
/// <param name="DataAsOf">The last successful refresh of its stalest semantic model, to show as "data as of".</param>
public sealed record HostCustomerResponse(
    Guid Id, string Key, string Name, HealthStatus Health, IReadOnlyList<HostWorkspaceResponse> Workspaces, IReadOnlyList<string>? Packs = null,
    Core.Freshness.FreshnessStatus? Freshness = null, DateTimeOffset? DataAsOf = null);

public sealed record HostPackItemResponse(string Name, CatalogKind Kind);

/// <param name="Items">The reports and models a customer given the pack should have.</param>
/// <param name="Customers">How many customers were given it, counting those that are not in Power BI yet.</param>
public sealed record HostPackResponse(string Name, IReadOnlyList<HostPackItemResponse> Items, int Customers);

/// <param name="Packs">Every pack the customer has, by name. It replaces what the customer had; an empty list takes every pack away.</param>
public sealed record SetCustomerPacksRequest(IReadOnlyList<string>? Packs);

/// <param name="Customer">The customer's key: its name in lower case.</param>
/// <param name="Exists">False when Power BI has no customer of that name yet. Its packs are kept for when it is onboarded.</param>
public sealed record HostCustomerPacksResponse(string Customer, bool Exists, IReadOnlyList<string> Packs);

/// <param name="SemanticModelId">The model an interactive report is built on. Null for a paginated report.</param>
/// <param name="EmbedUrl">The address to embed it from, together with an embed token.</param>
public sealed record HostReportResponse(
    Guid Id, string Name, ReportKind Kind, Guid WorkspaceId, Guid? SemanticModelId, string EmbedUrl, DateTimeOffset? ModifiedAt);

public sealed record HostCustomerDetailResponse(HostCustomerResponse Customer, IReadOnlyList<HostReportResponse> Reports);

/// <param name="Username">Who the report is shown to, for row-level security.</param>
/// <param name="Roles">The row-level security roles to apply.</param>
/// <param name="LifetimeMinutes">How long the token should live. Power BI may shorten it.</param>
public sealed record EmbedTokenRequest(string? Username, IReadOnlyList<string>? Roles, int? LifetimeMinutes);

public sealed record EmbedTokenResponse(string Token, Guid TokenId, DateTimeOffset ExpiresAt, Guid ReportId, string EmbedUrl);

public sealed record ExportParameterRequest(string? Name, string? Value);

/// <param name="Format">PDF for any report. For a paginated report also XLSX, DOCX, CSV, XML, MHTML or IMAGE; for an interactive one also PPTX or PNG.</param>
/// <param name="Parameters">Report parameters, for a paginated report. Repeat a name to give it several values.</param>
public sealed record StartExportRequest(string? Format, IReadOnlyList<ExportParameterRequest>? Parameters);

/// <param name="FileExtension">The extension of the finished file, once it is known.</param>
public sealed record ExportResponse(string Id, ExportStatus Status, int PercentComplete, string? FileExtension);

/// <param name="Release">The version of the report definition the parameters were read from.</param>
public sealed record ReportParametersResponse(string Release, IReadOnlyList<ReportParameter> Parameters);

/// <param name="Customer">The customer's key, when the finding concerns exactly one.</param>
public sealed record HostFindingResponse(string Rule, string Title, FindingSeverity Severity, string? Customer, string SubjectType, string SubjectName, string Text);

public static class HostApiEndpoints
{
    private static readonly string Version =
        typeof(HostApiEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private static readonly string[] PaginatedOnly = ["XLSX", "DOCX", "CSV", "XML", "MHTML", "IMAGE"];
    private static readonly string[] InteractiveOnly = ["PPTX", "PNG"];

    public static IEndpointRouteBuilder MapHostApiEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1").WithTags("Host API").RequireAuthorization(ApiKeyAuthentication.HostApi)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapGet("/status", GetStatus).WithName("HostGetStatus")
            .WithSummary("Whether PBI-Ops is connected and how fresh what it knows is.");

        api.MapGet("/customers", GetCustomers).WithName("HostGetCustomers")
            .WithSummary("Every customer with its health and workspaces.");

        api.MapGet("/customers/{customer}", GetCustomer).WithName("HostGetCustomer")
            .WithSummary("One customer with its reports and their IDs. This is how the product showing the reports finds them.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/customers/{customer}/reports", GetReports).WithName("HostGetReports")
            .WithSummary("A customer's reports, optionally only those of one name.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/customers/{customer}/reports/{reportId:guid}/embed-token", CreateEmbedToken).WithName("HostCreateEmbedToken")
            .WithSummary("A token to show one report of one customer in a browser. Send {} when there is no row-level security to apply. Refused with 423 on a read-only connection.")
            .WithDescription("502 when Power BI refuses, with its reason. Power BI issues a token for a paginated report only to a service principal, not to a person. 503 when Power BI cannot answer right now.")
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status502BadGateway).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapPost("/customers/{customer}/reports/{reportId:guid}/exports", StartExport).WithName("HostStartExport")
            .WithSummary("Starts exporting a report to a file. Send {} for a PDF without parameters. Refused with 423 on a read-only connection.")
            .WithDescription("502 when Power BI refuses, with its reason. 503 when Power BI cannot answer right now.")
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status502BadGateway).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/customers/{customer}/reports/{reportId:guid}/exports/{exportId}", GetExport).WithName("HostGetExport")
            .WithSummary("How far an export has got.")
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status502BadGateway).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/customers/{customer}/reports/{reportId:guid}/exports/{exportId}/file", GetExportFile).WithName("HostGetExportFile")
            .WithSummary("The file of a finished export.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status502BadGateway).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/customers/{customer}/reports/{reportId:guid}/parameters", GetParameters).WithName("HostGetReportParameters")
            .WithSummary("The parameters of a paginated report, read from its newest uploaded release. Power BI is not asked.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/packs", GetPacks).WithName("HostGetPacks")
            .WithSummary("The packs: sets of reports and models that only the customers given them should have.");

        api.MapGet("/customers/{customer}/packs", GetCustomerPacks).WithName("HostGetCustomerPacks")
            .WithSummary("The packs a customer has. Answers for a name Power BI has no customer of yet, too.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("/customers/{customer}/packs", SetCustomerPacks).WithName("HostSetCustomerPacks")
            .WithSummary("Says which packs a customer has, by pack name. Needs a key that may manage. Nothing in Power BI is changed.")
            .WithDescription(
                "The list replaces what the customer had. A name that is no pack refuses the whole request, and nothing is changed. "
                + "The customer is named by its name, in any spelling, and need not be in Power BI yet: what is said here is kept, "
                + "and an onboarding of that customer then publishes the packs' reports.")
            .RequireAuthorization(ApiKeyAuthentication.HostManage)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/findings", GetFindings).WithName("HostGetFindings")
            .WithSummary("The open findings, optionally for one customer.");

        api.MapGet("/imports/latest", async Task<Ok<LatestSyncResponse>> (FleetDbContext db, CancellationToken cancellationToken) =>
            {
                var run = await db.SyncRuns.AsNoTracking().OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(cancellationToken);
                return TypedResults.Ok(new LatestSyncResponse(run is null ? null : SyncEndpoints.ToResponse(run)));
            })
            .WithName("HostGetLatestImport").WithSummary("The most recent import and how far it has got.");

        api.MapPost("/imports", StartImport).WithName("HostStartImport")
            .WithSummary("Reads the fleet again. Needs a key that may manage.")
            .RequireAuthorization(ApiKeyAuthentication.HostManage)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);

        api.MapHostPublishing();

        return routes;
    }

    internal static async Task<Ok<HostStatusResponse>> GetStatus(FleetDbContext db, IHostActionsFactory actions, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(new HostStatusResponse(
            Version,
            connection is not null,
            connection is null || actions.LockFor(connection).Locked,
            await db.SyncRuns.Where(x => x.Status != SyncStatus.Running && x.Status != SyncStatus.Failed).MaxAsync(x => x.FinishedAt, cancellationToken),
            await db.Customers.CountAsync(cancellationToken)));
    }

    internal static async Task<Ok<List<HostCustomerResponse>>> GetCustomers(FleetDbContext db, FindingsReader findings, FreshnessReader freshness, CancellationToken cancellationToken)
    {
        var snapshot = await findings.ReadAsync(cancellationToken);
        var workspaces = (await db.Workspaces.AsNoTracking().Where(x => x.RemovedAt == null && x.CustomerId != null).ToListAsync(cancellationToken))
            .ToLookup(x => x.CustomerId!.Value);
        var customers = await db.Customers.AsNoTracking().OrderBy(x => x.Key).ToListAsync(cancellationToken);
        var packs = await PackGiving.NamesByCustomerAsync(db, cancellationToken);
        var fresh = await FleetEndpoints.FreshnessAsync(freshness, cancellationToken);
        return TypedResults.Ok(customers.Select(x => ToCustomer(x, workspaces[x.Id], snapshot.HealthOf(x.Id).Status, packs[x.Key], fresh.GetValueOrDefault(x.Id))).ToList());
    }

    internal static async Task<Results<Ok<HostCustomerDetailResponse>, ProblemHttpResult>> GetCustomer(
        string customer, FleetDbContext db, FindingsReader findings, FreshnessReader freshness, CancellationToken cancellationToken)
    {
        if (await Find(db, customer, cancellationToken) is not { } found) return NoSuchCustomer();
        var workspaces = await Workspaces(db, found.Id, cancellationToken);
        var fresh = (await FleetEndpoints.FreshnessAsync(freshness, cancellationToken)).GetValueOrDefault(found.Id);
        var health = (await findings.ReadAsync(cancellationToken)).HealthOf(found.Id).Status;
        var packs = (await PackGiving.NamesByCustomerAsync(db, cancellationToken))[found.Key];
        return TypedResults.Ok(new HostCustomerDetailResponse(ToCustomer(found, workspaces, health, packs, fresh), await Reports(db, workspaces, null, cancellationToken)));
    }

    /* --------------------------------- Packs --------------------------------- */

    internal static async Task<Ok<List<HostPackResponse>>> GetPacks(FleetDbContext db, CancellationToken cancellationToken)
    {
        var packs = await db.Packs.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var given = await db.PackAssignments.AsNoTracking().GroupBy(x => x.PackId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        return TypedResults.Ok(packs.Select(x => new HostPackResponse(
            x.Name, [.. x.Items.Select(i => new HostPackItemResponse(i.Name, i.Kind))], given.GetValueOrDefault(x.Id))).ToList());
    }

    /// <summary>
    /// Who is meant: a customer there is, by its ID or its name, or a name no customer has yet. An ID that is no
    /// customer's, and something that cannot be a name, mean nobody.
    /// </summary>
    private static async Task<(string Key, bool Exists)?> Named(FleetDbContext db, string customer, CancellationToken cancellationToken)
    {
        if (await Find(db, customer, cancellationToken) is { } found) return (found.Key, true);
        var name = customer.Trim();
        return Guid.TryParse(name, out _) || name.Length is 0 or > OnboardingPlanner.MaximumNameLength ? null : (name.ToLowerInvariant(), false);
    }

    private static async Task<Results<Ok<HostCustomerPacksResponse>, ProblemHttpResult>> GetCustomerPacks(
        string customer, FleetDbContext db, CancellationToken cancellationToken)
    {
        if (await Named(db, customer, cancellationToken) is not var (key, exists)) return NoSuchCustomer();
        return TypedResults.Ok(new HostCustomerPacksResponse(key, exists, [.. (await PackGiving.NamesByCustomerAsync(db, cancellationToken))[key]]));
    }

    internal static async Task<Results<Ok<HostCustomerPacksResponse>, ValidationProblem, ProblemHttpResult>> SetCustomerPacks(
        string customer, SetCustomerPacksRequest request, FleetDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (await Named(db, customer, cancellationToken) is not var (key, exists)) return NoSuchCustomer();
        if (request.Packs is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["packs"] = ["List the packs the customer has. An empty list takes every pack away."] });
        }

        var all = await db.Packs.AsNoTracking().ToListAsync(cancellationToken);
        var (packs, unknown) = PackGiving.Resolve(all, request.Packs);
        if (unknown.Count > 0) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["packs"] = [PackGiving.Refusal(unknown)] });

        await PackGiving.SetAsync(
            db, all, new Dictionary<string, IReadOnlyCollection<Guid>> { [key] = [.. packs.Select(x => x.Id)] }, time.GetUtcNow(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new HostCustomerPacksResponse(key, exists, [.. packs.Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase)]));
    }

    private static async Task<Results<Ok<List<HostReportResponse>>, ProblemHttpResult>> GetReports(
        string customer, string? name, FleetDbContext db, CancellationToken cancellationToken)
    {
        if (await Find(db, customer, cancellationToken) is not { } found) return NoSuchCustomer();
        return TypedResults.Ok(await Reports(db, await Workspaces(db, found.Id, cancellationToken), name, cancellationToken));
    }

    private static async Task<Results<Ok<EmbedTokenResponse>, ValidationProblem, ProblemHttpResult>> CreateEmbedToken(
        string customer, Guid reportId, EmbedTokenRequest? request, FleetDbContext db, IHostActionsFactory factory, UsageRecorder usage, HttpContext http, CancellationToken cancellationToken)
    {
        // The report must be this customer's: a key cannot be used to reach one customer's report by naming another.
        if (await FindReport(db, customer, reportId, cancellationToken) is not var (report, workspace)) return NoSuchReport();
        if (request?.LifetimeMinutes is < 1 or > 1440)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["lifetimeMinutes"] = ["Use a number of minutes from 1 to 1440."] });
        }

        var connection = await db.Connections.AsNoTracking().SingleAsync(cancellationToken);
        using var actions = await factory.TryCreateAsync(connection, workspace.Id, cancellationToken);
        if (actions is null) return Locked(await factory.LockForAsync(connection, workspace.Id, cancellationToken));

        try
        {
            var grant = await actions.CreateEmbedTokenAsync(
                new EmbedRequest(workspace.Id, report.Id, report.Kind, report.SemanticModelId, request?.Username, request?.Roles ?? [], request?.LifetimeMinutes), cancellationToken);
            await usage.CountAsync(report.Id, workspace.Id, Core.Usage.UsageKind.Embed, CancellationToken.None);
            return TypedResults.Ok(new EmbedTokenResponse(grant.Token, grant.TokenId, grant.ExpiresAt, report.Id, EmbedUrl(report, workspace.Id)));
        }
        catch (Exception exception) when (exception is ChangeFailedException or TransientChangeException)
        {
            // Power BI's answer says that it refused, not why. This one reason is known, and it is the usual one.
            var why = exception is ChangeFailedException { Status: 400 } && report.Kind == ReportKind.Paginated && connection.Kind == ConnectionKind.AzureCli
                ? PaginatedNeedsServicePrincipal
                : null;
            return NotDone(exception, http, why);
        }
    }

    private static async Task<Results<Accepted<ExportResponse>, ValidationProblem, ProblemHttpResult>> StartExport(
        string customer, Guid reportId, StartExportRequest? request, FleetDbContext db, IHostActionsFactory factory, UsageRecorder usage, HttpContext http, CancellationToken cancellationToken)
    {
        if (await FindReport(db, customer, reportId, cancellationToken) is not var (report, workspace)) return NoSuchReport();

        var format = (request?.Format ?? "PDF").Trim().ToUpperInvariant();
        var allowed = report.Kind == ReportKind.Paginated ? PaginatedOnly : InteractiveOnly;
        if (format != "PDF" && !allowed.Contains(format))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["format"] = [$"A {(report.Kind == ReportKind.Paginated ? "paginated" : "Power BI")} report can be exported as PDF, {string.Join(", ", allowed)}."],
            });
        }

        var parameters = (request?.Parameters ?? []).ToList();
        if (parameters.Count > 200 || parameters.Any(x => string.IsNullOrWhiteSpace(x.Name) || x.Value is null))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["parameters"] = ["Every parameter needs a name and a value, and there can be at most 200."] });
        }

        var connection = await db.Connections.AsNoTracking().SingleAsync(cancellationToken);
        using var actions = await factory.TryCreateAsync(connection, workspace.Id, cancellationToken);
        if (actions is null) return Locked(await factory.LockForAsync(connection, workspace.Id, cancellationToken));

        try
        {
            var started = await actions.StartExportAsync(
                new ExportRequest(workspace.Id, report.Id, report.Kind, format, [.. parameters.Select(x => KeyValuePair.Create(x.Name!.Trim(), x.Value!))]), cancellationToken);
            await usage.CountAsync(report.Id, workspace.Id, Core.Usage.UsageKind.Export, CancellationToken.None);
            return TypedResults.Accepted(
                $"/api/v1/customers/{Uri.EscapeDataString(customer)}/reports/{reportId}/exports/{Uri.EscapeDataString(started.Id)}", ToResponse(started));
        }
        catch (Exception exception) when (exception is ChangeFailedException or TransientChangeException)
        {
            return NotDone(exception, http);
        }
    }

    private static async Task<Results<Ok<ExportResponse>, ProblemHttpResult>> GetExport(
        string customer, Guid reportId, string exportId, FleetDbContext db, IHostActionsFactory factory, HttpContext http, CancellationToken cancellationToken)
    {
        if (await FindReport(db, customer, reportId, cancellationToken) is not var (report, workspace)) return NoSuchReport();
        var connection = await db.Connections.AsNoTracking().SingleAsync(cancellationToken);
        using var actions = await factory.TryCreateAsync(connection, workspace.Id, cancellationToken);
        if (actions is null) return Locked(await factory.LockForAsync(connection, workspace.Id, cancellationToken));

        try
        {
            return await actions.GetExportAsync(workspace.Id, report.Id, AsGiven(exportId), cancellationToken) is { } state
                ? TypedResults.Ok(ToResponse(state))
                : TypedResults.Problem(title: "No such export.", statusCode: StatusCodes.Status404NotFound);
        }
        catch (Exception exception) when (exception is ChangeFailedException or TransientChangeException)
        {
            return NotDone(exception, http);
        }
    }

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> GetExportFile(
        string customer, Guid reportId, string exportId, FleetDbContext db, IHostActionsFactory factory, HttpContext http, CancellationToken cancellationToken)
    {
        if (await FindReport(db, customer, reportId, cancellationToken) is not var (report, workspace)) return NoSuchReport();
        var connection = await db.Connections.AsNoTracking().SingleAsync(cancellationToken);
        using var actions = await factory.TryCreateAsync(connection, workspace.Id, cancellationToken);
        if (actions is null) return Locked(await factory.LockForAsync(connection, workspace.Id, cancellationToken));

        try
        {
            exportId = AsGiven(exportId);
            var state = await actions.GetExportAsync(workspace.Id, report.Id, exportId, cancellationToken);
            var file = state is { Status: ExportStatus.Succeeded } ? await actions.ReadExportAsync(workspace.Id, report.Id, exportId, cancellationToken) : null;
            return file is null
                ? TypedResults.Problem(
                    title: state is null ? "No such export." : "The export has not finished.",
                    detail: state is null ? null : "Ask how far it has got, and fetch the file once it has succeeded.",
                    statusCode: StatusCodes.Status404NotFound)
                : TypedResults.File(file, "application/octet-stream", report.Name + state!.FileExtension);
        }
        catch (Exception exception) when (exception is ChangeFailedException or TransientChangeException)
        {
            return NotDone(exception, http);
        }
    }

    private static async Task<Results<Ok<ReportParametersResponse>, ProblemHttpResult>> GetParameters(
        string customer, Guid reportId, FleetDbContext db, IReleaseStore releases, CancellationToken cancellationToken)
    {
        if (await FindReport(db, customer, reportId, cancellationToken) is not var (report, _)) return NoSuchReport();
        if (report.Kind != ReportKind.Paginated)
        {
            return TypedResults.Problem(title: "Only a paginated report has parameters.", statusCode: StatusCodes.Status404NotFound);
        }

        var newest = await db.Releases.AsNoTracking().Where(x => x.Name == report.Name && x.Kind == CatalogKind.PaginatedReport)
            .OrderByDescending(x => x.UploadedAt).ThenByDescending(x => x.Id).Select(x => x.Id).FirstOrDefaultAsync(cancellationToken);
        if (await releases.ReadAsync(newest, cancellationToken) is not var (release, content))
        {
            return TypedResults.Problem(
                title: "The parameters of this report are not known.",
                detail: "They are read from the report's definition. Upload a release of the report in the catalog.",
                statusCode: StatusCodes.Status404NotFound);
        }

        return TypedResults.Ok(new ReportParametersResponse(release.Version, ReportParameters.Read(content)));
    }

    internal static async Task<Results<Ok<List<HostFindingResponse>>, ProblemHttpResult>> GetFindings(
        string? customer, FleetDbContext db, FindingsReader findings, CancellationToken cancellationToken)
    {
        Guid? only = null;
        if (customer is not null)
        {
            if (await Find(db, customer, cancellationToken) is not { } found) return NoSuchCustomer();
            only = found.Id;
        }

        var keys = await db.Customers.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Key, cancellationToken);
        var snapshot = await findings.ReadAsync(cancellationToken);
        return TypedResults.Ok(snapshot.Open.Where(x => only is null || x.CustomerId == only)
            .OrderBy(x => x.Severity).ThenBy(x => x.Rule, StringComparer.Ordinal)
            .Select(x => new HostFindingResponse(
                x.Rule, FindingRules.Titles[x.Rule], x.Severity, x.CustomerId is { } id ? keys.GetValueOrDefault(id) : null, x.SubjectType, x.SubjectName, x.Text))
            .ToList());
    }

    internal static async Task<Results<Accepted<SyncRunResponse>, ProblemHttpResult>> StartImport(
        FleetDbContext db, SyncService imports, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status400BadRequest);
        if (connection.Scope.Count == 0) return TypedResults.Problem(title: "Nothing is in scope.", statusCode: StatusCodes.Status400BadRequest);

        if (await imports.TryStartAsync(connection.Id, cancellationToken) is not { } runId)
        {
            return TypedResults.Problem(title: "An import is already running.", statusCode: StatusCodes.Status409Conflict);
        }

        var run = await db.SyncRuns.AsNoTracking().SingleAsync(x => x.Id == runId, cancellationToken);
        return TypedResults.Accepted("/api/v1/imports/latest", SyncEndpoints.ToResponse(run));
    }

    /* ------------------------------- Lookups ------------------------------- */

    /// <summary>A customer by its key, which is its name in any spelling, or by its ID.</summary>
    internal static async Task<Customer?> Find(FleetDbContext db, string customer, CancellationToken cancellationToken)
    {
        var key = customer.Trim().ToLowerInvariant();
        return Guid.TryParse(customer, out var id)
            ? await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
            : await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, cancellationToken);
    }

    private static Task<List<Workspace>> Workspaces(FleetDbContext db, Guid customerId, CancellationToken cancellationToken) =>
        db.Workspaces.AsNoTracking().Where(x => x.CustomerId == customerId && x.RemovedAt == null).OrderBy(x => x.Name).ToListAsync(cancellationToken);

    private static async Task<List<HostReportResponse>> Reports(FleetDbContext db, List<Workspace> workspaces, string? name, CancellationToken cancellationToken)
    {
        var ids = workspaces.Select(x => x.Id).ToList();
        var byId = workspaces.ToDictionary(x => x.Id);
        var reports = await db.Reports.AsNoTracking()
            .Where(x => ids.Contains(x.WorkspaceId) && x.RemovedAt == null && (name == null || x.Name == name))
            .OrderBy(x => x.Name).ThenBy(x => x.Kind).ToListAsync(cancellationToken);
        return [.. reports.Select(x => new HostReportResponse(
            x.Id, x.Name, x.Kind, x.WorkspaceId, x.SemanticModelId, EmbedUrl(x, x.WorkspaceId), x.ModifiedAt))];
    }

    private static async Task<(Report Report, Workspace Workspace)?> FindReport(FleetDbContext db, string customer, Guid reportId, CancellationToken cancellationToken)
    {
        if (await Find(db, customer, cancellationToken) is not { } found) return null;
        var report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reportId && x.RemovedAt == null, cancellationToken);
        if (report is null) return null;
        var workspace = await db.Workspaces.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == report.WorkspaceId && x.CustomerId == found.Id && x.RemovedAt == null, cancellationToken);
        return workspace is null ? null : (report, workspace);
    }

    private static string EmbedUrl(Report report, Guid workspaceId) => report.Kind == ReportKind.Paginated
        ? $"https://app.powerbi.com/rdlEmbed?reportId={report.Id}&groupId={workspaceId}"
        : $"https://app.powerbi.com/reportEmbed?reportId={report.Id}&groupId={workspaceId}";

    private static HostCustomerResponse ToCustomer(
        Customer customer, IEnumerable<Workspace> workspaces, HealthStatus health, IEnumerable<string> packs, Core.Freshness.CustomerFreshness? freshness) => new(
        customer.Id, customer.Key, customer.DisplayName, health,
        [.. workspaces.OrderBy(x => x.Name).Select(x => new HostWorkspaceResponse(x.Id, x.Name))],
        [.. packs],
        freshness?.Status, freshness?.DataAsOf);

    private static ExportResponse ToResponse(ExportState state) => new(state.Id, state.Status, state.PercentComplete, state.FileExtension);

    private static ProblemHttpResult Locked(ChangeLock gate) => TypedResults.Problem(
        title: "Embed tokens and exports are locked.", detail: gate.Reason, statusCode: StatusCodes.Status423Locked);

    /// <summary>
    /// An export's ID as Power BI gave it. Power BI's IDs are not address-safe: they can hold a slash, and an encoded
    /// slash is the one thing routing leaves encoded in a path segment.
    /// </summary>
    private static string AsGiven(string exportId) => exportId.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Power BI's rule, which its answer does not spell out: it gives a token for a paginated report to a service principal only.
    /// An Azure CLI sign-in can be either, so the request is sent and this is said only once Power BI has refused it.
    /// </summary>
    internal const string PaginatedNeedsServicePrincipal =
        "Power BI issues embed tokens for paginated reports only to a service principal, and this connection signs in with the Azure CLI, which is usually a person.";

    /// <summary>
    /// Power BI, or PBI-Ops's own guard, did not do what was asked. The caller gets the sentence that says so,
    /// not a server error: 502 when it was refused, 503 when it could not be answered right now.
    /// </summary>
    private static ProblemHttpResult NotDone(Exception exception, HttpContext http, string? why = null)
    {
        if (exception is not TransientChangeException transient)
        {
            return TypedResults.Problem(title: exception.Message, detail: why, statusCode: StatusCodes.Status502BadGateway);
        }

        // Only a wait Power BI itself asked for is passed on.
        if (transient.RetryAfter is { } wait)
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return TypedResults.Problem(title: exception.Message, detail: "Try again in a little while.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static ProblemHttpResult NoSuchCustomer() => TypedResults.Problem(title: "No such customer.", statusCode: StatusCodes.Status404NotFound);

    private static ProblemHttpResult NoSuchReport() => TypedResults.Problem(
        title: "This customer has no such report.", statusCode: StatusCodes.Status404NotFound);
}
