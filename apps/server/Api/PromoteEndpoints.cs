using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Core.Fleet;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Exists">True when the catalog has an item of that name and kind already: promoting makes this report its next release.</param>
/// <param name="IsStandard">True when that item is standard already.</param>
/// <param name="Customers">How many customers have the item in their workspace.</param>
/// <param name="Releases">How many releases of it were uploaded.</param>
public sealed record PromotionItemResponse(string Name, CatalogKind Kind, bool Exists, bool IsStandard, int Customers, int Releases);

/// <summary>What promoting one customer's report to standard would do.</summary>
/// <param name="CanFetch">
/// True when PBI-Ops can fetch the file from Power BI itself: a paginated report's definition holds no data. A Power
/// BI report's file can carry the customer's data, so it is never fetched and has to be uploaded.
/// </param>
public sealed record PromotionResponse(
    Guid ReportId, string Report, ReportKind Kind, CustomerRefResponse Customer, string Workspace, string? Environment,
    DateTimeOffset? ModifiedAt, bool CanFetch, PromotionItemResponse Item);

/// <summary>
/// Makes a report one customer built for itself into a standard item: its file becomes a release of the catalog item, and
/// the item is ruled standard. Nothing is published; a rollout does that, as for any release.
/// </summary>
public static class PromoteEndpoints
{
    public static IEndpointRouteBuilder MapPromoteEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/catalog/promote").WithTags("Catalog").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/{reportId:guid}", GetPromotion)
            .WithName("GetPromotion")
            .WithSummary("What promoting a customer's report to standard would do: the item it becomes, and whether its file can be fetched.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{reportId:guid}", Promote)
            .WithName("PromoteReport")
            .WithSummary("Makes a customer's report a release of a standard catalog item. Nothing is published.")
            .WithDescription("With an empty body, a paginated report's definition is fetched from Power BI. Otherwise the body is the file, a .rdl or a .pbix, and fileName names it. The item is the report's name unless name says otherwise.")
            .Accepts<IFormFile>("application/octet-stream")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        return routes;
    }

    private sealed record Found(Core.Estate.Report Report, Core.Estate.Workspace Workspace, Core.Customers.Customer Customer);

    private static async Task<Found?> FindAsync(FleetDbContext db, Guid reportId, CancellationToken cancellationToken)
    {
        var report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reportId && x.RemovedAt == null, cancellationToken);
        if (report is null) return null;
        var workspace = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(x => x.Id == report.WorkspaceId && x.RemovedAt == null, cancellationToken);
        if (workspace?.CustomerId is not { } customerId) return null;
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == customerId, cancellationToken);
        return customer is null ? null : new Found(report, workspace, customer);
    }

    private static CatalogKind KindOf(ReportKind kind) => kind == ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport;

    private static ProblemHttpResult NoSuchReport() => TypedResults.Problem(
        title: "No such report.", detail: "Only a report in one of a customer's workspaces can be promoted.", statusCode: StatusCodes.Status404NotFound);

    private static async Task<Results<Ok<PromotionResponse>, ProblemHttpResult>> GetPromotion(
        Guid reportId, string? name, FleetDbContext db, CatalogReader catalog, CancellationToken cancellationToken)
    {
        if (await FindAsync(db, reportId, cancellationToken) is not { } found) return NoSuchReport();

        var key = new CatalogKey(string.IsNullOrWhiteSpace(name) ? found.Report.Name : name.Trim(), KindOf(found.Report.Kind));
        var snapshot = await catalog.ReadAsync(cancellationToken);
        var entry = snapshot.Catalog.Entries.FirstOrDefault(x => x.Key == key);
        var releases = await db.Releases.CountAsync(x => x.Name == key.Name && x.Kind == key.Kind, cancellationToken);

        return TypedResults.Ok(new PromotionResponse(
            found.Report.Id, found.Report.Name, found.Report.Kind, new CustomerRefResponse(found.Customer.Id, found.Customer.DisplayName),
            found.Workspace.Name, found.Workspace.Environment, found.Report.ModifiedAt,
            found.Report.Kind == ReportKind.Paginated,
            new PromotionItemResponse(key.Name, key.Kind, entry is not null || releases > 0, entry?.IsStandard ?? false, entry?.Customers ?? 0, releases)));
    }

    private static async Task<Results<Created<ReleaseResponse>, ValidationProblem, ProblemHttpResult>> Promote(
        Guid reportId,
        string? name,
        string? version,
        string? fileName,
        HttpRequest http,
        ClaimsPrincipal user,
        FleetDbContext db,
        IFleetReaderFactory readers,
        IConfiguration configuration,
        TimeProvider time,
        ILogger<PromotionResponse> logger,
        CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);
        if (await FindAsync(db, reportId, cancellationToken) is not { } found) return NoSuchReport();

        var report = found.Report;
        name = string.IsNullOrWhiteSpace(name) ? report.Name : name.Trim();
        version = (version ?? "").Trim();
        var errors = new Dictionary<string, string[]>();
        if (name.Length > Core.Changes.Release.MaximumNameLength) errors["name"] = [$"Use at most {Core.Changes.Release.MaximumNameLength} characters."];
        if (version.Length > Core.Changes.Release.MaximumVersionLength) errors["version"] = [$"Use at most {Core.Changes.Release.MaximumVersionLength} characters."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        // The file comes with the request, or, for a paginated report, from Power BI.
        var limit = ReleaseEndpoints.MaximumBytes(configuration);
        if (http.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature) feature.MaxRequestBodySize = limit + 1;
        if (http.ContentLength > limit) return ReleaseEndpoints.TooLarge(limit);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await http.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit) return ReleaseEndpoints.TooLarge(limit);
            buffer.Write(chunk, 0, read);
        }

        byte[] content;
        string file;
        if (buffer.Length > 0)
        {
            content = buffer.ToArray();
            file = Path.GetFileName((fileName ?? "").Trim());
            if (file.Length is 0 or > Core.Changes.Release.MaximumFileNameLength)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["fileName"] = ["Say what the file is called."] });
            }
        }
        else if (report.Kind == ReportKind.Paginated)
        {
            try
            {
                using var reader = readers.Create(connection, [report.WorkspaceId]);
                content = await reader.GetReportDefinitionAsync(report.WorkspaceId, report.Id, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "The definition of report {ReportId} could not be fetched from Power BI.", report.Id);
                return TypedResults.Problem(
                    title: "The report's file could not be fetched from Power BI.",
                    detail: exception switch
                    {
                        ReportFileUnavailableException unavailable => unavailable.Message,
                        PowerBi.Http.RateBudgetExceededException => "PBI-Ops's hourly budget for fetching report files is used up. Try again later, or upload the file instead.",
                        PowerBi.Http.RequestRefusedException refused => $"PBI-Ops refused to send the request: {refused.Reason}",
                        _ => "Power BI could not be reached. Try again, or upload the file instead.",
                    },
                    statusCode: StatusCodes.Status502BadGateway);
            }

            file = $"{report.Name}.rdl";
        }
        else
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = ["A Power BI report's file is not fetched, because it can carry this customer's data. Upload a copy of the .pbix without it."],
            });
        }

        // A release of a paginated report is a paginated report, whatever the file is called.
        var inspection = Core.Changes.ReleaseFile.Inspect(file, content);
        if (inspection.Kind is { } kind && kind != KindOf(report.Kind))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = [report.Kind == ReportKind.Paginated ? "This report is paginated: upload its .rdl file." : "This is a Power BI report: upload its .pbix file."],
            });
        }

        var stored = await ReleaseEndpoints.StoreAsync(
            connection.Id, name, version, file, content, user.FindFirstValue(ClaimTypes.Email) ?? "unknown",
            $"{found.Customer.DisplayName}: {report.Name}", id => $"/api/releases/{id}", db, time, logger, cancellationToken);
        if (stored.Result is not Created<ReleaseResponse> created) return stored;

        // A promoted report is standard: every customer is expected to have it, and a rollout to those that lack it reaches them all.
        var key = new CatalogKey(name, KindOf(report.Kind));
        var decision = await db.CatalogDecisions.SingleOrDefaultAsync(x => x.ConnectionId == connection.Id && x.Name == key.Name && x.Kind == key.Kind, cancellationToken);
        if (decision is null) db.CatalogDecisions.Add(CatalogDecision.Create(connection.Id, key, true, time.GetUtcNow()));
        else decision.Decide(true, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Promoted {Report} of {Customer} to the standard item {Name}, release {Version}. Nothing was published.",
            report.Name, found.Customer.DisplayName, name, created.Value!.Version);
        return created;
    }
}
