using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Hosting;
using PbiOps.Data;
using PbiOps.Server.Auth;
using PbiOps.Server.Webhooks;

namespace PbiOps.Server.Api;

/// <param name="Events">The events it asked for.</param>
/// <param name="Waiting">Deliveries still to be sent or tried again.</param>
/// <param name="GivenUp">Deliveries that failed every attempt.</param>
/// <param name="LastDeliveredAt">When a delivery last got through.</param>
/// <param name="LastError">Why the most recent attempt failed. Null when it did not.</param>
public sealed record WebhookResponse(
    Guid Id, string Url, IReadOnlyList<string> Events, DateTimeOffset CreatedAt, string CreatedBy,
    int Waiting, int GivenUp, DateTimeOffset? LastDeliveredAt, string? LastError);

/// <param name="Secret">What every delivery is signed with. This is the only time it is shown.</param>
public sealed record CreatedWebhookResponse(WebhookResponse Webhook, string Secret);

/// <param name="Events">Every event an address can ask for.</param>
public sealed record WebhookListResponse(IReadOnlyList<string> Events, IReadOnlyList<WebhookResponse> Webhooks);

/// <param name="Url">Where to deliver. Must be https.</param>
/// <param name="Events">Which events to deliver. Leave empty for all of them.</param>
public sealed record CreateWebhookRequest(string? Url, IReadOnlyList<string>? Events);

/// <param name="State">"delivered", "waiting" or "given-up".</param>
/// <param name="Status">The HTTP status of the last attempt, when the address answered.</param>
public sealed record WebhookDeliveryResponse(
    Guid Id, string Event, DateTimeOffset CreatedAt, string State, int Attempts, int? Status, string? Error, DateTimeOffset? DeliveredAt, DateTimeOffset? NextAttemptAt);

/// <param name="ExternalId">The host product's own ID for the customer.</param>
/// <param name="Packs">The packs the customer has, by pack name. It replaces what the customer had. Leave it out to leave the customer's packs as they are.</param>
public sealed record ExpectedCustomerDto(string? Name, string? ExternalId, IReadOnlyList<string>? Packs = null);

/// <param name="Customers">The whole list. It replaces the one there was. Empty turns the comparison off.</param>
public sealed record SetExpectedCustomersRequest(IReadOnlyList<ExpectedCustomerDto>? Customers);

/// <param name="Found">True when Power BI has a customer of that name.</param>
/// <param name="Packs">The packs the customer has, by name.</param>
public sealed record ExpectedCustomerResponse(string Name, string? ExternalId, bool Found, IReadOnlyList<string>? Packs = null);

/// <param name="Missing">Expected, and not found in Power BI.</param>
/// <param name="NotExpected">Found in Power BI, and not on the list.</param>
public sealed record ExpectedCustomersResponse(int Missing, int NotExpected, DateTimeOffset? UpdatedAt, IReadOnlyList<ExpectedCustomerResponse> Customers);

public static class WebhookEndpoints
{
    public const int MaximumExpected = 20_000;

    private const string PacksInTheList =
        "A customer on the list can carry the packs it has, by pack name. Its packs are then set to exactly those, whether or not it is in Power BI yet. "
        + "A customer listed without packs keeps the packs it has, and so does one that is no longer listed. "
        + "A name that is no pack refuses the whole request, and nothing is changed.";

    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/webhooks").WithTags("Webhooks").RequireAuthorization(AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/", GetWebhooks).WithName("GetWebhooks")
            .WithSummary("The addresses PBI-Ops tells about events, and how the deliveries are going.");

        group.MapPost("/", Create).WithName("CreateWebhook")
            .WithSummary("Adds an address to tell about events. The secret its deliveries are signed with is shown once.");

        group.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, FleetDbContext db, CancellationToken cancellationToken) =>
            {
                await db.Webhooks.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteWebhook").WithSummary("Stops telling an address about events and forgets its deliveries.");

        group.MapPost("/{id:guid}/test", Test).WithName("TestWebhook")
            .WithSummary("Sends a ping to an address, to check that it receives and verifies deliveries.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/deliveries", GetDeliveries).WithName("GetWebhookDeliveries")
            .WithSummary("The newest deliveries to an address, with how each went.");

        var expected = routes.MapGroup("/api/expected-customers").WithTags("Expected customers").ProducesProblem(StatusCodes.Status401Unauthorized);
        expected.MapGet("/", GetExpected).WithName("GetExpectedCustomers")
            .WithSummary("The customers that are expected to exist, each with whether Power BI has it.");
        expected.MapPut("/", SetExpected).WithName("SetExpectedCustomers")
            .WithSummary("Replaces the list of customers that are expected to exist. Nothing in Power BI is changed; the findings say where the two differ.")
            .WithDescription(PacksInTheList)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // The same list, for the product that knows who its customers are to keep up to date itself.
        var host = routes.MapGroup("/api/v1/expected-customers").WithTags("Host API").ProducesProblem(StatusCodes.Status401Unauthorized);
        host.MapGet("/", GetExpected).WithName("HostGetExpectedCustomers").RequireAuthorization(ApiKeyAuthentication.HostApi)
            .WithSummary("The customers that are expected to exist, each with whether Power BI has it.");
        host.MapPut("/", SetExpected).WithName("HostSetExpectedCustomers").RequireAuthorization(ApiKeyAuthentication.HostManage)
            .WithSummary("Replaces the list of customers that are expected to exist. Needs a key that may manage.")
            .WithDescription(PacksInTheList)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<Ok<WebhookListResponse>> GetWebhooks(FleetDbContext db, CancellationToken cancellationToken)
    {
        var webhooks = await db.Webhooks.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        return TypedResults.Ok(new WebhookListResponse(WebhookEvents.All, [.. await Task.WhenAll(webhooks.Select(x => ToResponse(db, x, cancellationToken)))]));
    }

    private static async Task<Results<Created<CreatedWebhookResponse>, ValidationProblem>> Create(
        CreateWebhookRequest request, ClaimsPrincipal user, FleetDbContext db, TenantContext tenant, WebhookOptions options, ConnectionSecrets secrets, TimeProvider time,
        CancellationToken cancellationToken)
    {
        // It belongs to a tenant, so there has to be one.
        if (tenant.ConnectionId is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["tenant"] = ["Connect Power BI first: webhooks belong to the tenant they are made in."] });
        }

        var errors = new Dictionary<string, string[]>();
        if (WebhookTargets.Validate(request.Url, options) is { } problem) errors["url"] = [problem];

        var events = request.Events is { Count: > 0 } asked ? asked.Distinct().ToList() : [.. WebhookEvents.All];
        if (events.Any(x => !WebhookEvents.All.Contains(x))) errors["events"] = [$"Choose from: {string.Join(", ", WebhookEvents.All)}."];
        if (await db.Webhooks.CountAsync(cancellationToken) >= 20) errors["url"] = ["There are 20 webhooks already. Remove one first."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var secret = Webhook.NewSecret();
        var webhook = Webhook.Create(request.Url!.Trim(), secrets.Protect(secret), events, user.FindFirstValue(ClaimTypes.Email) ?? "unknown", time.GetUtcNow());
        db.Webhooks.Add(webhook);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/api/webhooks/{webhook.Id}", new CreatedWebhookResponse(await ToResponse(db, webhook, cancellationToken), secret));
    }

    private static async Task<Results<Accepted, ProblemHttpResult>> Test(Guid id, ClaimsPrincipal user, FleetDbContext db, FleetEvents events, CancellationToken cancellationToken)
    {
        if (!await db.Webhooks.AnyAsync(x => x.Id == id, cancellationToken)) return TypedResults.Problem(title: "No such webhook.", statusCode: StatusCodes.Status404NotFound);
        await events.RaiseAsync(WebhookEvents.Ping, new { message = "A test delivery from PBI-Ops.", askedBy = user.FindFirstValue(ClaimTypes.Email) }, cancellationToken, onlyWebhookId: id);
        return TypedResults.Accepted($"/api/webhooks/{id}/deliveries");
    }

    private static async Task<Ok<List<WebhookDeliveryResponse>>> GetDeliveries(Guid id, FleetDbContext db, CancellationToken cancellationToken)
    {
        var deliveries = await db.WebhookDeliveries.AsNoTracking().Where(x => x.WebhookId == id)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(50).ToListAsync(cancellationToken);
        return TypedResults.Ok(deliveries.Select(x => new WebhookDeliveryResponse(
            x.Id, x.Event, x.CreatedAt, x.DeliveredAt is not null ? "delivered" : x.GivenUp ? "given-up" : "waiting",
            x.Attempts, x.LastStatus, x.LastError, x.DeliveredAt, x.NextAttemptAt)).ToList());
    }

    private static async Task<WebhookResponse> ToResponse(FleetDbContext db, Webhook webhook, CancellationToken cancellationToken)
    {
        var deliveries = db.WebhookDeliveries.AsNoTracking().Where(x => x.WebhookId == webhook.Id);
        var last = await deliveries.Where(x => x.Attempts > 0).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(cancellationToken);
        return new WebhookResponse(
            webhook.Id, webhook.Url, webhook.Events, webhook.CreatedAt, webhook.CreatedBy,
            await deliveries.CountAsync(x => x.NextAttemptAt != null, cancellationToken),
            await deliveries.CountAsync(x => x.NextAttemptAt == null && x.DeliveredAt == null, cancellationToken),
            await deliveries.MaxAsync(x => x.DeliveredAt, cancellationToken),
            last is { DeliveredAt: null } ? last.LastError : null);
    }

    /* -------------------------- Expected customers -------------------------- */

    private static async Task<Ok<ExpectedCustomersResponse>> GetExpected(FleetDbContext db, CancellationToken cancellationToken)
    {
        var expected = await db.ExpectedCustomers.AsNoTracking().OrderBy(x => x.Key).ToListAsync(cancellationToken);
        var found = (await db.Customers.AsNoTracking().Select(x => x.Key).ToListAsync(cancellationToken)).ToHashSet();
        var wanted = expected.Select(x => x.Key).ToHashSet();
        var packs = await PackGiving.NamesByCustomerAsync(db, cancellationToken);

        return TypedResults.Ok(new ExpectedCustomersResponse(
            expected.Count(x => !found.Contains(x.Key)),
            expected.Count == 0 ? 0 : found.Count(x => !wanted.Contains(x)),
            expected.Count == 0 ? null : expected.Max(x => x.UpdatedAt),
            [.. expected.Select(x => new ExpectedCustomerResponse(x.Name, x.ExternalId, found.Contains(x.Key), [.. packs[x.Key]]))]));
    }

    private static async Task<Results<Ok<ExpectedCustomersResponse>, ValidationProblem, ProblemHttpResult>> SetExpected(
        SetExpectedCustomersRequest request, FleetDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

        var customers = request.Customers ?? [];
        string? problem = null;
        if (customers.Count > MaximumExpected) problem = $"List at most {MaximumExpected:N0} customers.";
        else if (customers.Any(x => string.IsNullOrWhiteSpace(x.Name))) problem = "Every customer needs a name.";
        else if (customers.FirstOrDefault(x => x.Name!.Trim().Length > ExpectedCustomer.MaximumNameLength) is { } long_)
        {
            problem = $"A customer name can have at most {ExpectedCustomer.MaximumNameLength} characters. \"{long_.Name!.Trim()[..40]}…\" is longer.";
        }
        else if (customers.Any(x => x.ExternalId is { Length: > 200 })) problem = "An external ID can have at most 200 characters.";
        if (problem is not null) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["customers"] = [problem] });

        // Two spellings of one name are one customer; the first one given is kept.
        var listed = customers.DistinctBy(x => x.Name!.Trim().ToLowerInvariant()).ToList();

        // Packs are checked before anything is written: one name that is no pack refuses the whole list.
        var all = await db.Packs.AsNoTracking().Where(x => x.ConnectionId == connection.Id).ToListAsync(cancellationToken);
        var (_, unknown) = PackGiving.Resolve(all, listed.SelectMany(x => x.Packs ?? []));
        if (unknown.Count > 0) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["packs"] = [PackGiving.Refusal(unknown)] });

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.ExpectedCustomers.Where(x => x.ConnectionId == connection.Id).ExecuteDeleteAsync(cancellationToken);
        db.ExpectedCustomers.AddRange(listed.Select(x => ExpectedCustomer.Create(connection.Id, x.Name!, x.ExternalId, now)));
        // Only a customer that says its packs has them set. One that does not keeps what it has.
        await PackGiving.SetAsync(
            db, all,
            listed.Where(x => x.Packs is not null).ToDictionary(
                x => x.Name!.Trim().ToLowerInvariant(),
                x => (IReadOnlyCollection<Guid>)[.. PackGiving.Resolve(all, x.Packs!).Packs.Select(p => p.Id)]),
            now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await GetExpected(db, cancellationToken);
    }
}
