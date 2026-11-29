using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Data;
using PbiOps.Server.Changes;

namespace PbiOps.Server.Api;

/// <param name="Name">The catalog item it is a version of.</param>
/// <param name="Version">What the operator calls this version.</param>
/// <param name="Size">The file's size in bytes.</param>
/// <param name="Sha256">The file's SHA-256, in hex.</param>
/// <param name="Latest">True for the newest release of its item, which is the one plans publish.</param>
/// <param name="PromotedFrom">The customer's own report it was made from, when it was promoted to standard.</param>
public sealed record ReleaseResponse(
    Guid Id, string Name, CatalogKind Kind, string Version, string FileName, long Size, string Sha256,
    DateTimeOffset UploadedAt, string UploadedBy, bool Latest, string? PromotedFrom = null);

/// <param name="MaximumBytes">The largest file the server accepts.</param>
public sealed record ReleaseListResponse(long MaximumBytes, IReadOnlyList<ReleaseResponse> Releases);

/// <param name="NeedsValue">True when the report cannot run unless a value is given.</param>
/// <param name="Choices">How many fixed choices the definition lists. None when any value goes.</param>
public sealed record ReleaseParameterResponse(
    string Name, string DataType, bool MultiValue, bool Hidden, bool NeedsValue, IReadOnlyList<string> DefaultValues, int Choices);

/// <param name="Provider">The kind of source, as the file names it. Null for a shared data source. Where it points is not given out.</param>
public sealed record ReleaseDataSourceResponse(string Name, string? Provider);

/// <param name="DataSource">The data source its query runs against.</param>
/// <param name="Fields">How many fields it returns.</param>
public sealed record ReleaseDatasetResponse(string Name, string? DataSource, int Fields);

/// <summary>What the file says about itself. Read from the upload; Power BI is not asked.</summary>
/// <param name="Readable">False when the file could not be read; the lists are then empty.</param>
/// <param name="Unreadable">Why it could not be read.</param>
/// <param name="Pages">For a Power BI report: its pages.</param>
/// <param name="CarriesModel">For a Power BI report: whether the file holds its semantic model. Null when that cannot be told.</param>
public sealed record ReleaseContentsResponse(
    bool Readable, string? Unreadable, IReadOnlyList<ReleaseParameterResponse> Parameters, IReadOnlyList<ReleaseDataSourceResponse> DataSources,
    IReadOnlyList<ReleaseDatasetResponse> Datasets, IReadOnlyList<string> Subreports, IReadOnlyList<string> Pages, bool? CarriesModel);

/// <param name="Area">"parameter", "data source", "dataset", "subreport", "page" or "model".</param>
/// <param name="Text">The change in a sentence.</param>
/// <param name="NeedsFollowing">True when something outside the report has to change with it.</param>
public sealed record ReleaseChangeResponse(string Area, ReleaseChangeKind Kind, string Name, string Text, bool NeedsFollowing);

/// <param name="Code">Which check it is.</param>
/// <param name="Status">Ok, Warning or Problem. None of them blocks a rollout.</param>
/// <param name="Title">What was looked at.</param>
/// <param name="Text">What was found.</param>
public sealed record ReleaseCheckResponse(string Code, CheckStatus Status, string Title, string Text);

/// <param name="Since">The release it is compared with: the one asked for, or the one uploaded just before. Null when there is none.</param>
/// <param name="SameFile">True when both are the same file.</param>
/// <param name="Changes">What differs between the two, as far as the files show it. Empty when either could not be read.</param>
/// <param name="Checks">What was looked at before a rollout, against the last import.</param>
/// <param name="CustomersOnIt">How many customers a plan last gave this release. A report published by hand is not counted.</param>
/// <param name="Others">The other releases of the same report, newest first, to compare with.</param>
/// <param name="Environments">Where the release is, environment by environment, in the order a release moves through them. Empty when the naming rule names no environment.</param>
/// <param name="PromoteTo">The environment that comes after the last one a plan published it in: where it goes next. Null when there is none, or it has gone nowhere yet.</param>
public sealed record ReleaseDetailResponse(
    ReleaseResponse Release, ReleaseContentsResponse Contents, ReleaseResponse? Since, bool SameFile,
    IReadOnlyList<ReleaseChangeResponse> Changes, IReadOnlyList<ReleaseCheckResponse> Checks, int CustomersOnIt, IReadOnlyList<ReleaseResponse> Others,
    IReadOnlyList<ReleaseEnvironmentResponse>? Environments = null, string? PromoteTo = null);

/// <param name="Customers">How many customers have a workspace in this environment.</param>
/// <param name="Have">How many of them have the report, in whatever version.</param>
/// <param name="OnIt">How many of them a plan last gave this release.</param>
public sealed record ReleaseEnvironmentResponse(string Name, int Customers, int Have, int OnIt);

public static class ReleaseEndpoints
{
    public const long DefaultMaximumBytes = 100 * 1024 * 1024;

    public static IEndpointRouteBuilder MapReleaseEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/releases").WithTags("Releases").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetReleases)
            .WithName("GetReleases")
            .WithSummary("The uploaded releases, newest first. With a name and kind, only that item's.");

        group.MapPost("/", Upload)
            .WithName("UploadRelease")
            .WithSummary("Uploads a report file as a new release of a catalog item. Nothing is published: a release only goes out through a plan.")
            .WithDescription("The request body is the file itself, a .rdl or a .pbix. The item, the version and the file name are given in the query string.")
            .Accepts<IFormFile>("application/octet-stream")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        group.MapGet("/{id:guid}", GetRelease)
            .WithName("GetRelease")
            .WithSummary("One release: what its file holds, what changed since an earlier one, and what was checked before a rollout.")
            .WithDescription("Everything is read from the uploaded file and the last import. Power BI is not asked and nothing is rendered, so a check that passes says the pieces fit, not that the report shows the right numbers. With an environment named, the checks look at the customers there and at whether the release has been in the environment before it.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/file", Download)
            .WithName("DownloadRelease")
            .WithSummary("The file of a release, as it was uploaded.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", Delete)
            .WithName("DeleteRelease")
            .WithSummary("Deletes a release. Refused while a plan that has not finished would publish it.")
            .ProducesProblem(StatusCodes.Status409Conflict);

        return routes;
    }

    internal static long MaximumBytes(IConfiguration configuration) =>
        Math.Clamp(configuration.GetValue("Releases:MaximumBytes", DefaultMaximumBytes), 1024, 1024L * 1024 * 1024);

    internal static async Task<Ok<ReleaseListResponse>> GetReleases(
        string? name, CatalogKind? kind, FleetDbContext db, IConfiguration configuration, CancellationToken cancellationToken)
    {
        var all = await db.Releases.AsNoTracking().OrderByDescending(x => x.UploadedAt).ThenByDescending(x => x.Id).ToListAsync(cancellationToken);
        var latest = all.GroupBy(x => (x.Name, x.Kind)).Select(g => g.First().Id).ToHashSet();

        return TypedResults.Ok(new ReleaseListResponse(
            MaximumBytes(configuration),
            [.. all.Where(x => (name is null || x.Name == name) && (kind is null || x.Kind == kind)).Select(x => ToResponse(x, latest.Contains(x.Id)))]));
    }

    private static Task<Results<Created<ReleaseResponse>, ValidationProblem, ProblemHttpResult>> Upload(
        string? name, string? version, string? fileName, HttpRequest http, ClaimsPrincipal user, FleetDbContext db,
        IConfiguration configuration, TimeProvider time, ILogger<ReleaseResponse> logger, CancellationToken cancellationToken) =>
        UploadAsync(
            name, version, fileName, http, user.FindFirstValue(ClaimTypes.Email) ?? "unknown", id => $"/api/releases/{id}/file",
            db, configuration, time, logger, cancellationToken);

    /// <summary>
    /// Takes a report file as a new release of a catalog item, whoever sends it: a person on the Catalog screen, or a
    /// pipeline through the host API. The request body is the file. Nothing is published.
    /// </summary>
    /// <param name="uploadedBy">Who the release is recorded as uploaded by: a person's email address, or "key: name" for an API key.</param>
    /// <param name="location">Where the new release can be found, for the answer's Location header.</param>
    internal static async Task<Results<Created<ReleaseResponse>, ValidationProblem, ProblemHttpResult>> UploadAsync(
        string? name, string? version, string? fileName, HttpRequest http, string uploadedBy, Func<Guid, string> location, FleetDbContext db,
        IConfiguration configuration, TimeProvider time, ILogger logger, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

        var errors = new Dictionary<string, string[]>();
        fileName = Path.GetFileName((fileName ?? "").Trim());
        if (fileName.Length is 0 or > Release.MaximumFileNameLength) errors["fileName"] = ["Say what the file is called."];

        name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(fileName) : name.Trim();
        if (name.Length is 0 or > Release.MaximumNameLength) errors["name"] = ["Say which catalog item this is a release of."];

        version = (version ?? "").Trim();
        if (version.Length > Release.MaximumVersionLength) errors["version"] = [$"Use at most {Release.MaximumVersionLength} characters."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        // The limit is enforced while reading, whatever the request says its length is.
        var limit = MaximumBytes(configuration);
        if (http.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature) feature.MaxRequestBodySize = limit + 1;
        if (http.ContentLength > limit) return TooLarge(limit);

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await http.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit) return TooLarge(limit);
            buffer.Write(chunk, 0, read);
        }

        return await StoreAsync(connection.Id, name, version, fileName, buffer.ToArray(), uploadedBy, null, location, db, time, logger, cancellationToken);
    }

    /// <summary>Keeps a report file as a new release, once it is in hand. Nothing is published.</summary>
    /// <param name="promotedFrom">The customer's report it was made from, when it was promoted to standard.</param>
    internal static async Task<Results<Created<ReleaseResponse>, ValidationProblem, ProblemHttpResult>> StoreAsync(
        Guid connectionId, string name, string version, string fileName, byte[] content, string uploadedBy, string? promotedFrom,
        Func<Guid, string> location, FleetDbContext db, TimeProvider time, ILogger logger, CancellationToken cancellationToken)
    {
        var inspection = ReleaseFile.Inspect(fileName, content);
        if (inspection.Kind is not { } kind)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [inspection.Problem!] });
        }

        var key = new CatalogKey(name, kind);
        if (version.Length == 0)
        {
            // No version given: the next whole number that is free for this item.
            var taken = await db.Releases.Where(x => x.ConnectionId == connectionId && x.Name == name && x.Kind == kind)
                .Select(x => x.Version).ToListAsync(cancellationToken);
            version = Enumerable.Range(1, taken.Count + 1).Select(x => x.ToString()).First(x => !taken.Contains(x));
        }

        var release = Release.Create(
            connectionId, key, version, fileName, content.LongLength, Convert.ToHexStringLower(SHA256.HashData(content)),
            uploadedBy, time.GetUtcNow(), promotedFrom);
        db.Releases.Add(release);
        db.ReleaseContents.Add(ReleaseContent.Create(release.Id, content));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Problem(
                title: $"Version {version} of this item exists already.", detail: "Give this file another version.", statusCode: StatusCodes.Status409Conflict);
        }

        logger.LogInformation("Release uploaded: {Name} {Version} ({Size} bytes). Nothing was published.", release.Name, release.Version, release.Size);
        return TypedResults.Created(location(release.Id), ToResponse(release, latest: true));
    }

    internal static async Task<Results<Ok<ReleaseDetailResponse>, ProblemHttpResult>> GetRelease(
        Guid id, Guid? since, string? environment, FleetDbContext db, ReleaseReviewService reviews, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null || await reviews.ReadAsync(connection, id, since, cancellationToken, environment) is not { } review)
        {
            return TypedResults.Problem(title: "No such release.", statusCode: StatusCodes.Status404NotFound);
        }

        var latest = review.Siblings.FirstOrDefault()?.Id;
        var contents = review.Contents;
        return TypedResults.Ok(new ReleaseDetailResponse(
            ToResponse(review.Release, review.Release.Id == latest),
            new ReleaseContentsResponse(
                contents.Readable, contents.Unreadable,
                [.. contents.Parameters.Select(x => new ReleaseParameterResponse(
                    x.Parameter.Name, x.Parameter.DataType, x.Parameter.MultiValue, x.Parameter.Hidden, x.NeedsValue, x.Parameter.DefaultValues, x.Parameter.AllowedValues.Count))],
                [.. contents.DataSources.Select(x => new ReleaseDataSourceResponse(x.Name, x.Provider))],
                [.. contents.Datasets.Select(x => new ReleaseDatasetResponse(x.Name, x.DataSource, x.Fields.Count))],
                contents.Subreports, contents.Pages, contents.CarriesModel),
            review.Since is null ? null : ToResponse(review.Since, review.Since.Id == latest),
            review.Since is not null && string.Equals(review.Since.Sha256, review.Release.Sha256, StringComparison.OrdinalIgnoreCase),
            [.. review.Changes.Select(x => new ReleaseChangeResponse(x.Area, x.Kind, x.Name, x.Text, x.NeedsFollowing))],
            [.. review.Checks.Select(x => new ReleaseCheckResponse(x.Code, x.Status, x.Title, x.Text))],
            review.CustomersOnIt,
            [.. review.Siblings.Where(x => x.Id != review.Release.Id).Select(x => ToResponse(x, x.Id == latest))],
            [.. review.Environments.Select(x => new ReleaseEnvironmentResponse(x.Name, x.Customers, x.Have, x.OnIt))],
            review.PromoteTo));
    }

    internal static ProblemHttpResult TooLarge(long limit) => TypedResults.Problem(
        title: "The file is too large.",
        detail: $"The largest file this server accepts is {limit / (1024 * 1024):N0} MB. An administrator can raise it with Releases__MaximumBytes.",
        statusCode: StatusCodes.Status413PayloadTooLarge);

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> Download(Guid id, IReleaseStore store, CancellationToken cancellationToken)
    {
        if (await store.ReadAsync(id, cancellationToken) is not var (release, content))
        {
            return TypedResults.Problem(title: "No such release.", statusCode: StatusCodes.Status404NotFound);
        }

        return TypedResults.File(content, "application/octet-stream", release.FileName);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Delete(Guid id, FleetDbContext db, CancellationToken cancellationToken)
    {
        var release = await db.Releases.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (release is null) return TypedResults.NoContent();

        // A plan that could still run would find its file gone. Plans that are over only mention it.
        var open = await db.ChangePlans.AsNoTracking().Include(x => x.Steps)
            .Where(x => x.Status != PlanStatus.Succeeded && x.Status != PlanStatus.Cancelled).ToListAsync(cancellationToken);
        var using_ = open.Where(x => x.Steps.Any(s => s.Operation is PublishItem publish && publish.ReleaseId == id)).Select(x => x.Title).ToList();
        if (using_.Count > 0)
        {
            return TypedResults.Problem(
                title: "A plan would publish this release.",
                detail: $"Throw away or finish {(using_.Count == 1 ? "this plan" : "these plans")} first: {string.Join("; ", using_.Take(3))}.",
                statusCode: StatusCodes.Status409Conflict);
        }

        db.Releases.Remove(release);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static ReleaseResponse ToResponse(Release release, bool latest) => new(
        release.Id, release.Name, release.Kind, release.Version, release.FileName, release.Size, release.Sha256,
        release.UploadedAt, release.UploadedBy, latest, release.PromotedFrom);
}
