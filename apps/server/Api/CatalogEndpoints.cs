using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Customers">How many customers have it.</param>
/// <param name="Missing">How many populated customers lack it. For an item that is in a pack and not standard: how many of the customers given the pack lack it.</param>
/// <param name="IsStandard">Whether every customer is expected to have it.</param>
/// <param name="Decided">True when an operator ruled on it; false when it was inferred from coverage.</param>
/// <param name="DistinctDays">On how many different days the copies were last changed.</param>
/// <param name="CommonDay">The day most copies were last changed.</param>
/// <param name="UploadedOnly">True when no customer has it yet: it is in the catalog because a release of it was uploaded. It is standard only when ruled so.</param>
/// <param name="Packs">The packs it is in, by name. An item in a pack is expected of the customers given that pack.</param>
public sealed record CatalogItemResponse(
    string Name,
    CatalogKind Kind,
    int Customers,
    int Missing,
    double Coverage,
    bool IsStandard,
    bool Decided,
    int DistinctDays,
    DateOnly? CommonDay,
    int CommonDayCustomers,
    bool UploadedOnly,
    IReadOnlyList<string>? Packs = null);

/// <param name="PopulatedCustomers">Customers with at least one item. Coverage is measured against these.</param>
public sealed record CatalogResponse(int PopulatedCustomers, int Customers, int StandardItems, IReadOnlyList<CatalogItemResponse> Items);

/// <param name="Environment">Where it applies, when customers live in more than one environment. Null otherwise.</param>
public sealed record CatalogCustomerResponse(Guid Id, string Name, string? Environment = null);

public sealed record CatalogDayResponse(DateOnly Day, int Customers);

/// <param name="MissingFrom">Customers that lack the item, including ones that have nothing at all.</param>
/// <param name="Days">When the copies were last changed, most common day first.</param>
public sealed record CatalogItemDetailResponse(
    CatalogItemResponse Item, IReadOnlyList<CatalogCustomerResponse> MissingFrom, IReadOnlyList<CatalogDayResponse> Days);

/// <param name="IsStandard">True or false to rule on the item; null to go back to what coverage suggests.</param>
public sealed record CatalogDecisionRequest(string? Name, CatalogKind? Kind, bool? IsStandard);

public static class CatalogEndpoints
{
    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/catalog").WithTags("Catalog").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetCatalog)
            .WithName("GetCatalog")
            .WithSummary("The standard reports and models, worked out from what customers have, with how many customers have each.")
            .WithDescription("A report no customer has yet is listed too, once a release of it is uploaded. It is standard only when ruled so.");

        group.MapGet("/item", GetItem)
            .WithName("GetCatalogItem")
            .WithSummary("One item: which customers lack it, and how its copies are spread over time.")
            .WithDescription("Answers for an item customers have, and for a report no customer has yet that a release was uploaded for.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/decision", Decide)
            .WithName("DecideCatalogItem")
            .WithSummary("Rules that an item is, or is not, part of the standard set. Null goes back to what coverage suggests.")
            .WithDescription("A report no customer has yet can be ruled standard once a release of it is uploaded: every new customer is then given it.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<Ok<CatalogResponse>> GetCatalog(CatalogReader reader, CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAsync(cancellationToken);
        var populated = snapshot.Catalog.PopulatedCustomers;

        return TypedResults.Ok(new CatalogResponse(
            populated,
            snapshot.Customers.Count,
            snapshot.Catalog.Entries.Count(x => x.IsStandard),
            [.. snapshot.Catalog.Entries.Select(x => ToResponse(x, snapshot))]));
    }

    private static async Task<Results<Ok<CatalogItemDetailResponse>, ProblemHttpResult>> GetItem(
        string name, CatalogKind kind, CatalogReader reader, CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAsync(cancellationToken);
        var key = new CatalogKey(name, kind);
        var entry = snapshot.Catalog.Entries.SingleOrDefault(x => x.Key == key);
        if (entry is null) return TypedResults.Problem(title: "No such item.", statusCode: StatusCodes.Status404NotFound);

        var here = snapshot.Items.Where(x => x.Key == key).Select(x => new Seat(x.CustomerId, x.Environment)).ToHashSet();
        var days = snapshot.Items.Where(x => x.Key == key && x.ChangedOn is not null)
            .GroupBy(x => x.ChangedOn!.Value)
            .Select(g => new CatalogDayResponse(g.Key, g.Select(x => x.CustomerId).Distinct().Count()))
            .OrderByDescending(x => x.Customers).ThenByDescending(x => x.Day).ToList();

        return TypedResults.Ok(new CatalogItemDetailResponse(
            ToResponse(entry, snapshot),
            // An item in a pack is missing only from customers that were given the pack. A customer in several
            // environments is listed for each one it lacks the item in.
            [.. snapshot.Seats.Where(x => !here.Contains(x) && (snapshot.Expected.OnlyFor(key)?.Contains(x.CustomerId) ?? true))
                .Select(x => new CatalogCustomerResponse(x.CustomerId, snapshot.Customers[x.CustomerId], snapshot.SeveralEnvironments ? x.Environment : null))
                .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Environment, StringComparer.OrdinalIgnoreCase)],
            days));
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> Decide(
        CatalogDecisionRequest request, FleetDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 400 || request.Kind is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Say which item, by name and kind."] });
        }

        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

        var kind = request.Kind.Value;
        var existing = await db.CatalogDecisions.SingleOrDefaultAsync(
            x => x.ConnectionId == connection.Id && x.Name == request.Name && x.Kind == kind, cancellationToken);

        if (request.IsStandard is not { } isStandard)
        {
            if (existing is not null) db.CatalogDecisions.Remove(existing);
        }
        else if (existing is not null)
        {
            existing.Decide(isStandard, time.GetUtcNow());
        }
        else
        {
            db.CatalogDecisions.Add(CatalogDecision.Create(connection.Id, new CatalogKey(request.Name, kind), isStandard, time.GetUtcNow()));
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>An entry no customer has is in the catalog through an uploaded release alone.</summary>
    private static CatalogItemResponse ToResponse(CatalogEntry entry, CatalogSnapshot snapshot)
    {
        // Counted by place: a customer in two environments that lacks it in one is missing it once. A place that
        // holds nothing at all has not been set up, and is not counted against a standard item.
        var given = snapshot.Expected.OnlyFor(entry.Key);
        var missing = snapshot.Seats.Count(seat =>
            (given is null ? snapshot.Populated.Contains(seat) : given.Contains(seat.CustomerId))
            && !snapshot.Has(seat, entry.Key));

        return new(
            entry.Key.Name, entry.Key.Kind, entry.Customers, missing, entry.Coverage,
            entry.IsStandard, entry.Decided, entry.DistinctDays, entry.CommonDay, entry.CommonDayCustomers, UploadedOnly: entry.Customers == 0,
            [.. snapshot.Expected.Packs.Where(x => x.Items.Contains(entry.Key)).Select(x => x.Name)]);
    }
}
