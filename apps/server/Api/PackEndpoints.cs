using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Data;

namespace PbiOps.Server.Api;

public sealed record PackItemDto(string? Name, CatalogKind? Kind);

/// <param name="Customers">How many customers have the item, whether or not they were given the pack.</param>
/// <param name="HasRelease">True when a release of it is uploaded, so a plan can publish it. Always false for a semantic model, which comes with its report.</param>
public sealed record PackItemResponse(string Name, CatalogKind Kind, int Customers, bool HasRelease);

/// <param name="Items">How many reports and models are in it.</param>
/// <param name="Customers">How many customers were given it.</param>
/// <param name="WithGaps">How many of those lack at least one of its items.</param>
/// <param name="NotGiven">How many customers have something from it without having been given it.</param>
public sealed record PackResponse(Guid Id, string Name, int Items, int Customers, int WithGaps, int NotGiven);

/// <summary>What looks like a pack in what customers already have. Nothing is made of it until it is named.</summary>
/// <param name="Items">Reports and models, in no pack and not standard, that mostly the same customers have.</param>
/// <param name="Customers">The customers that have at least half of them.</param>
public sealed record PackSuggestionResponse(IReadOnlyList<PackItemResponse> Items, IReadOnlyList<CatalogCustomerResponse> Customers);

public sealed record PacksResponse(IReadOnlyList<PackResponse> Packs, IReadOnlyList<PackSuggestionResponse> Suggestions);

/// <param name="Given">True when the customer was given the pack.</param>
/// <param name="Has">How many of the pack's items it has.</param>
public sealed record PackCustomerResponse(Guid Id, string Name, bool Given, int Has);

/// <summary>An item that could be added to the pack.</summary>
/// <param name="IsStandard">True when every customer is expected to have it. Adding it to a pack stops that, unless it was ruled standard.</param>
/// <param name="Decided">True when an operator ruled on whether it is standard.</param>
/// <param name="OtherPacks">Other packs it is in already.</param>
public sealed record PackCandidateResponse(string Name, CatalogKind Kind, int Customers, bool IsStandard, bool Decided, IReadOnlyList<string> OtherPacks);

/// <param name="Customers">Every customer, with whether it was given the pack and how much of it it has.</param>
/// <param name="Candidates">Catalog items that are not in the pack.</param>
public sealed record PackDetailResponse(
    Guid Id, string Name, IReadOnlyList<PackItemResponse> Items, IReadOnlyList<PackCustomerResponse> Customers,
    IReadOnlyList<PackCandidateResponse> Candidates);

/// <param name="Name">What the pack is called. Required when creating one.</param>
/// <param name="Items">What is in it. Leave out to keep what is there.</param>
/// <param name="CustomerIds">The customers given it. Leave out to keep who has it.</param>
public sealed record SavePackRequest(string? Name, IReadOnlyList<PackItemDto>? Items = null, IReadOnlyList<Guid>? CustomerIds = null);

public static class PackEndpoints
{
    public static IEndpointRouteBuilder MapPackEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/packs").WithTags("Packs").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetPacks)
            .WithName("GetPacks")
            .WithSummary("The packs: sets of reports and models that only the customers given them should have.")
            .WithDescription("Also lists what looks like a pack in what customers already have: items the same customers hold.");

        group.MapPost("/", CreatePack)
            .WithName("CreatePack")
            .WithSummary("Makes a pack. Nothing in Power BI changes.")
            .WithDescription("An item in a pack is no longer taken as standard because most customers have it; a ruling that it is standard still counts.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}", GetPack)
            .WithName("GetPack")
            .WithSummary("One pack: what is in it, which customers were given it, and how much of it each customer has.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}", SavePack)
            .WithName("SavePack")
            .WithSummary("Renames a pack, changes what is in it, or says which customers have it. Nothing in Power BI changes.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", DeletePack)
            .WithName("DeletePack")
            .WithSummary("Removes a pack. Its reports stay where they are, in the catalog and with customers.");

        group.MapPut("/{id:guid}/customers/{customerId:guid}", Give)
            .WithName("GivePack")
            .WithSummary("Gives a customer a pack: from then on it is expected to have what is in it.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}/customers/{customerId:guid}", Take)
            .WithName("TakePack")
            .WithSummary("Takes a pack from a customer. Its reports stay where they are.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<Ok<PacksResponse>> GetPacks(FleetDbContext db, CatalogReader reader, CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAsync(cancellationToken);
        var released = await ReleasedAsync(db, cancellationToken);
        var holders = snapshot.Items.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Select(x => x.CustomerId).ToHashSet());
        PackItemResponse Item(CatalogKey key) => new(key.Name, key.Kind, holders.GetValueOrDefault(key)?.Count ?? 0, released.Contains(key));

        return TypedResults.Ok(new PacksResponse(
            [.. snapshot.Expected.Packs.Select(pack => new PackResponse(
                pack.Id, pack.Name, pack.Items.Count, pack.CustomerIds.Count,
                pack.CustomerIds.Count(id => pack.Items.Any(item => !(holders.GetValueOrDefault(item)?.Contains(id) ?? false))),
                snapshot.Ungiven.Count(x => x.Value.Any(item => item.Packs.Contains(pack.Name)))))],
            [.. PackSuggestions.Find(snapshot.Catalog, snapshot.Items, snapshot.Expected.Packs).Select(x => new PackSuggestionResponse(
                [.. x.Items.Select(Item)],
                [.. x.CustomerIds.Select(id => new CatalogCustomerResponse(id, snapshot.Customers[id])).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)]))]));
    }

    private static async Task<Results<Ok<PackDetailResponse>, ProblemHttpResult>> GetPack(
        Guid id, FleetDbContext db, CatalogReader reader, CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAsync(cancellationToken);
        var pack = snapshot.Expected.Packs.SingleOrDefault(x => x.Id == id);
        if (pack is null) return NoSuchPack();

        var released = await ReleasedAsync(db, cancellationToken);
        var holders = snapshot.Items.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Select(x => x.CustomerId).ToHashSet());
        var mine = pack.Items.ToHashSet();
        var others = snapshot.Expected.Packs.Where(x => x.Id != id).ToList();

        return TypedResults.Ok(new PackDetailResponse(
            pack.Id, pack.Name,
            [.. pack.Items.Select(key => new PackItemResponse(key.Name, key.Kind, holders.GetValueOrDefault(key)?.Count ?? 0, released.Contains(key)))],
            [.. snapshot.Customers.OrderBy(x => x.Value, StringComparer.OrdinalIgnoreCase).Select(x => new PackCustomerResponse(
                x.Key, x.Value, pack.CustomerIds.Contains(x.Key), pack.Items.Count(item => holders.GetValueOrDefault(item)?.Contains(x.Key) ?? false)))],
            [.. snapshot.Catalog.Entries.Where(x => !mine.Contains(x.Key)).Select(x => new PackCandidateResponse(
                x.Key.Name, x.Key.Kind, x.Customers, x.IsStandard, x.Decided,
                [.. others.Where(p => p.Items.Contains(x.Key)).Select(p => p.Name)]))]));
    }

    private static async Task<Results<Created<PackResponse>, ValidationProblem, ProblemHttpResult>> CreatePack(
        SavePackRequest request, FleetDbContext db, CatalogReader reader, TimeProvider time, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

        var snapshot = await reader.ReadAsync(cancellationToken);
        var errors = new Dictionary<string, string[]>();
        var name = await NameAsync(db, connection.Id, null, request.Name, required: true, errors, cancellationToken);
        var items = Items(request.Items ?? [], snapshot, errors);
        var customers = await CustomerKeysAsync(db, request.CustomerIds ?? [], errors, cancellationToken);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var pack = Pack.Create(connection.Id, name!, items, time.GetUtcNow());
        db.Packs.Add(pack);
        db.PackAssignments.AddRange(customers.Select(key => PackAssignment.Create(pack.Id, key, time.GetUtcNow())));
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Created($"/api/packs/{pack.Id}", new PackResponse(pack.Id, pack.Name, pack.Items.Count, customers.Count, 0, 0));
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> SavePack(
        Guid id, SavePackRequest request, FleetDbContext db, CatalogReader reader, TimeProvider time, CancellationToken cancellationToken)
    {
        var pack = await db.Packs.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (pack is null) return NoSuchPack();

        var errors = new Dictionary<string, string[]>();
        var name = await NameAsync(db, pack.ConnectionId, pack.Id, request.Name, required: false, errors, cancellationToken);
        var items = request.Items is null ? null : Items(request.Items, await reader.ReadAsync(cancellationToken), errors, already: [.. pack.Items]);
        var customers = request.CustomerIds is null ? null : await CustomerKeysAsync(db, request.CustomerIds, errors, cancellationToken);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        if (name is not null) pack.Rename(name);
        if (items is not null) pack.SetItems(items);
        if (customers is not null)
        {
            var given = await db.PackAssignments.Where(x => x.PackId == id).ToListAsync(cancellationToken);
            db.PackAssignments.RemoveRange(given.Where(x => !customers.Contains(x.CustomerKey)));
            db.PackAssignments.AddRange(customers.Where(key => given.All(x => x.CustomerKey != key)).Select(key => PackAssignment.Create(id, key, time.GetUtcNow())));
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeletePack(Guid id, FleetDbContext db, CancellationToken cancellationToken)
    {
        if (await db.Packs.SingleOrDefaultAsync(x => x.Id == id, cancellationToken) is { } pack)
        {
            db.Packs.Remove(pack);
            await db.SaveChangesAsync(cancellationToken);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Give(
        Guid id, Guid customerId, FleetDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await db.Packs.AnyAsync(x => x.Id == id, cancellationToken)) return NoSuchPack();
        var key = await db.Customers.Where(x => x.Id == customerId).Select(x => x.Key).SingleOrDefaultAsync(cancellationToken);
        if (key is null) return TypedResults.Problem(title: "No such customer.", statusCode: StatusCodes.Status404NotFound);

        if (!await db.PackAssignments.AnyAsync(x => x.PackId == id && x.CustomerKey == key, cancellationToken))
        {
            db.PackAssignments.Add(PackAssignment.Create(id, key, time.GetUtcNow()));
            await db.SaveChangesAsync(cancellationToken);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Take(Guid id, Guid customerId, FleetDbContext db, CancellationToken cancellationToken)
    {
        if (!await db.Packs.AnyAsync(x => x.Id == id, cancellationToken)) return NoSuchPack();
        var key = await db.Customers.Where(x => x.Id == customerId).Select(x => x.Key).SingleOrDefaultAsync(cancellationToken);
        if (key is null) return TypedResults.Problem(title: "No such customer.", statusCode: StatusCodes.Status404NotFound);

        if (await db.PackAssignments.SingleOrDefaultAsync(x => x.PackId == id && x.CustomerKey == key, cancellationToken) is { } given)
        {
            db.PackAssignments.Remove(given);
            await db.SaveChangesAsync(cancellationToken);
        }

        return TypedResults.NoContent();
    }

    private static ProblemHttpResult NoSuchPack() => TypedResults.Problem(title: "No such pack.", statusCode: StatusCodes.Status404NotFound);

    /// <summary>Reports a release was uploaded for. A plan can publish those; the others it has to leave out.</summary>
    private static async Task<HashSet<CatalogKey>> ReleasedAsync(FleetDbContext db, CancellationToken cancellationToken) =>
        [.. (await db.Releases.AsNoTracking().Select(x => new { x.Name, x.Kind }).Distinct().ToListAsync(cancellationToken)).Select(x => new CatalogKey(x.Name, x.Kind))];

    /// <summary>The name as it will be stored. Null when none was sent and none is required.</summary>
    private static async Task<string?> NameAsync(
        FleetDbContext db, Guid connectionId, Guid? packId, string? sent, bool required, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (sent is null && !required) return null;

        var name = (sent ?? "").Trim();
        if (name.Length == 0) errors["name"] = ["Give the pack a name."];
        else if (name.Length > Pack.MaximumNameLength) errors["name"] = [$"Use at most {Pack.MaximumNameLength} characters."];
        else if ((await db.Packs.AsNoTracking().Where(x => x.ConnectionId == connectionId && x.Id != packId).Select(x => x.Name).ToListAsync(cancellationToken))
            .Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            errors["name"] = ["A pack of that name exists already."];
        }

        return name;
    }

    /// <summary>
    /// What goes in the pack. Only what the catalog knows can be added: a report or model a customer has, or one a
    /// release was uploaded for. What is in the pack already may stay, also when no customer has it any more.
    /// </summary>
    private static List<PackItem> Items(
        IReadOnlyList<PackItemDto> sent, CatalogSnapshot snapshot, Dictionary<string, string[]> errors, IReadOnlyList<PackItem>? already = null)
    {
        if (sent.Count > Pack.MaximumItems)
        {
            errors["items"] = [$"A pack holds at most {Pack.MaximumItems} items."];
            return [];
        }

        if (sent.Any(x => string.IsNullOrWhiteSpace(x.Name) || x.Kind is null || !Enum.IsDefined(x.Kind.Value)))
        {
            errors["items"] = ["Say each item by its name and kind."];
            return [];
        }

        var items = sent.Select(x => new PackItem(x.Name!, x.Kind!.Value)).Distinct().ToList();
        var known = snapshot.Catalog.Entries.Select(x => x.Key).Concat((already ?? []).Select(x => x.Key)).ToHashSet();
        if (items.Where(x => !known.Contains(x.Key)).Select(x => x.Name).ToList() is { Count: > 0 } unknown)
        {
            errors["items"] = [$"Not in the catalog: {string.Join(", ", unknown.Take(3))}{(unknown.Count > 3 ? $" and {unknown.Count - 3} more" : "")}."];
        }

        return items;
    }

    private static async Task<List<string>> CustomerKeysAsync(
        FleetDbContext db, IReadOnlyList<Guid> ids, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];

        var wanted = ids.Distinct().ToList();
        var keys = await db.Customers.AsNoTracking().Where(x => wanted.Contains(x.Id)).Select(x => x.Key).ToListAsync(cancellationToken);
        if (keys.Count != wanted.Count) errors["customerIds"] = ["Choose only customers that exist."];
        return keys;
    }
}
