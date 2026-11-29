using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Alerts;
using PbiOps.Core.Operators;
using PbiOps.Data;
using PbiOps.Server.Alerts;

namespace PbiOps.Server.Api;

public sealed record AlertTopicResponse(string Key, string Name, string Description);

/// <param name="Where">For Teams, the host the workflow lives on; the full address is never shown again. For email, the addresses.</param>
/// <param name="Waiting">Messages still to be sent or tried again.</param>
/// <param name="GivenUp">Messages that failed every attempt.</param>
/// <param name="LastSentAt">When a message last got through.</param>
/// <param name="LastError">Why the most recent attempt failed. Null when it did not.</param>
public sealed record AlertResponse(
    Guid Id, string Name, AlertChannel Channel, string Where, IReadOnlyList<string> Recipients, IReadOnlyList<string> Topics,
    DateTimeOffset CreatedAt, string CreatedBy, int Waiting, int GivenUp, DateTimeOffset? LastSentAt, string? LastError);

/// <param name="EmailReady">False when no mail server is configured, so an email alert would send nothing.</param>
/// <param name="LinksReady">False when the server does not know its own address, so messages carry no link.</param>
public sealed record AlertListResponse(IReadOnlyList<AlertTopicResponse> Topics, bool EmailReady, bool LinksReady, IReadOnlyList<AlertResponse> Alerts);

/// <param name="Address">For Teams: the address of the channel's workflow. On a change, leave it out to keep the one there is.</param>
/// <param name="Recipients">For email: up to 20 addresses.</param>
/// <param name="Topics">What to be told about. At least one.</param>
public sealed record SaveAlertRequest(string? Name, AlertChannel? Channel, string? Address, IReadOnlyList<string>? Recipients, IReadOnlyList<string>? Topics);

/// <param name="State">"sent", "waiting" or "given-up".</param>
public sealed record AlertDeliveryResponse(
    Guid Id, string Topic, string Title, IReadOnlyList<string> Lines, DateTimeOffset CreatedAt, string State, int Attempts, string? Error, DateTimeOffset? SentAt, DateTimeOffset? NextAttemptAt);

public static class AlertEndpoints
{
    public const int MaximumAlerts = 20;

    public static IEndpointRouteBuilder MapAlertEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/alerts").WithTags("Alerts").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetAlerts).WithName("GetAlerts")
            .WithSummary("Where PBI-Ops says that something went wrong, what each place hears about, and how the messages are going.");

        group.MapPost("/", Create).WithName("CreateAlert")
            .WithSummary("Adds a Teams channel or a few email addresses to tell when something goes wrong.");

        group.MapPut("/{id:guid}", Update).WithName("UpdateAlert")
            .WithSummary("Changes an alert's name, what it hears about, or where it goes.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, FleetDbContext db, CancellationToken cancellationToken) =>
            {
                await db.Alerts.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteAlert").WithSummary("Stops an alert and forgets its messages.");

        group.MapPost("/{id:guid}/test", Test).WithName("TestAlert")
            .WithSummary("Sends a test message, to check that it arrives.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/deliveries", GetDeliveries).WithName("GetAlertDeliveries")
            .WithSummary("The newest messages of an alert, with how each went.");

        return routes;
    }

    private static async Task<Ok<AlertListResponse>> GetAlerts(FleetDbContext db, IEmailSender email, AlertOptions options, CancellationToken cancellationToken)
    {
        var alerts = await db.Alerts.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var responses = new List<AlertResponse>();
        foreach (var alert in alerts) responses.Add(await ToResponse(db, alert, cancellationToken));
        return TypedResults.Ok(new AlertListResponse(
            [.. AlertTopics.All.Select(x => new AlertTopicResponse(x.Key, x.Name, x.Description))],
            email.Configured,
            options.PublicUrl is not null,
            responses));
    }

    private static async Task<Results<Created<AlertResponse>, ValidationProblem>> Create(
        SaveAlertRequest request, ClaimsPrincipal user, FleetDbContext db, TenantContext tenant, ConnectionSecrets secrets, TimeProvider time, CancellationToken cancellationToken)
    {
        // It belongs to a tenant, so there has to be one.
        if (tenant.ConnectionId is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["tenant"] = ["Connect Power BI first: alerts belong to the tenant they are made in."] });
        }

        var errors = Validate(request, existing: null);
        if (await db.Alerts.CountAsync(cancellationToken) >= MaximumAlerts) errors["name"] = [$"There are {MaximumAlerts} alerts already. Remove one first."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var who = user.FindFirstValue(ClaimTypes.Email) ?? "unknown";
        var alert = request.Channel == AlertChannel.Teams
            ? Alert.ForTeams(request.Name!, secrets.Protect(request.Address!.Trim()), TeamsAddresses.Hint(request.Address), Topics(request), who, time.GetUtcNow())
            : Alert.ForEmail(request.Name!, Recipients(request), Topics(request), who, time.GetUtcNow());
        db.Alerts.Add(alert);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/api/alerts/{alert.Id}", await ToResponse(db, alert, cancellationToken));
    }

    private static async Task<Results<Ok<AlertResponse>, ValidationProblem, ProblemHttpResult>> Update(
        Guid id, SaveAlertRequest request, FleetDbContext db, ConnectionSecrets secrets, CancellationToken cancellationToken)
    {
        if (await db.Alerts.SingleOrDefaultAsync(x => x.Id == id, cancellationToken) is not { } alert) return NoSuchAlert();
        var errors = Validate(request, alert);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        alert.Change(request.Name!, Topics(request));
        if (alert.Channel == AlertChannel.Email) alert.SendTo(Recipients(request));
        else if (!string.IsNullOrWhiteSpace(request.Address)) alert.SendTo(secrets.Protect(request.Address.Trim()), TeamsAddresses.Hint(request.Address));
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(await ToResponse(db, alert, cancellationToken));
    }

    private static async Task<Results<Accepted, ProblemHttpResult>> Test(Guid id, ClaimsPrincipal user, FleetDbContext db, FleetAlerts alerts, CancellationToken cancellationToken)
    {
        if (await db.Alerts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken) is not { } alert) return NoSuchAlert();
        await alerts.QueueAsync(AlertMessages.Test(alert.Name, user.FindFirstValue(ClaimTypes.Email) ?? "Someone"), cancellationToken, onlyAlertId: id);
        return TypedResults.Accepted($"/api/alerts/{id}/deliveries");
    }

    private static async Task<Ok<List<AlertDeliveryResponse>>> GetDeliveries(Guid id, FleetDbContext db, CancellationToken cancellationToken)
    {
        var deliveries = await db.AlertDeliveries.AsNoTracking().Where(x => x.AlertId == id)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(30).ToListAsync(cancellationToken);
        return TypedResults.Ok(deliveries.Select(x => new AlertDeliveryResponse(
            x.Id, x.Topic, x.Title, x.Lines, x.CreatedAt, x.DeliveredAt is not null ? "sent" : x.GivenUp ? "given-up" : "waiting",
            x.Attempts, x.LastError, x.DeliveredAt, x.NextAttemptAt)).ToList());
    }

    private static Dictionary<string, string[]> Validate(SaveAlertRequest request, Alert? existing)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0) errors["name"] = ["Give the alert a name, such as the channel it posts to."];
        else if (name.Length > Alert.MaximumNameLength) errors["name"] = [$"Keep the name to {Alert.MaximumNameLength} characters."];

        var topics = Topics(request);
        if (topics.Count == 0) errors["topics"] = ["Choose at least one thing to be told about."];
        else if (topics.FirstOrDefault(x => !AlertTopics.IsKnown(x)) is { } unknown) errors["topics"] = [$"\"{unknown}\" is not something an alert can be told about."];

        var channel = existing?.Channel ?? request.Channel;
        if (channel is null)
        {
            errors["channel"] = ["Say whether it goes to Teams or by email."];
        }
        else if (existing is not null && request.Channel is { } asked && asked != existing.Channel)
        {
            errors["channel"] = ["An alert keeps where it goes. Add a new one for the other."];
        }
        else if (channel == AlertChannel.Teams)
        {
            // On a change the address may be left out, to keep the one there is.
            if (existing is null || !string.IsNullOrWhiteSpace(request.Address))
            {
                if (TeamsAddresses.Validate(request.Address) is { } problem) errors["address"] = [problem];
            }
        }
        else
        {
            var recipients = Recipients(request);
            if (recipients.Count == 0) errors["recipients"] = ["Say who it is sent to."];
            else if (recipients.Count > Alert.MaximumRecipients) errors["recipients"] = [$"Send it to at most {Alert.MaximumRecipients} addresses. Use a distribution list for more."];
            else if (recipients.FirstOrDefault(x => !Operator.IsPlausibleEmail(x)) is { } bad) errors["recipients"] = [$"\"{(bad.Length <= 60 ? bad : bad[..60])}\" is not an email address."];
        }

        return errors;
    }

    private static List<string> Topics(SaveAlertRequest request) =>
        [.. (request.Topics ?? []).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct()];

    private static List<string> Recipients(SaveAlertRequest request) =>
        [.. (request.Recipients ?? []).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static ProblemHttpResult NoSuchAlert() => TypedResults.Problem(title: "No such alert.", statusCode: StatusCodes.Status404NotFound);

    private static async Task<AlertResponse> ToResponse(FleetDbContext db, Alert alert, CancellationToken cancellationToken)
    {
        var deliveries = db.AlertDeliveries.AsNoTracking().Where(x => x.AlertId == alert.Id);
        var last = await deliveries.Where(x => x.Attempts > 0).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(cancellationToken);
        return new AlertResponse(
            alert.Id, alert.Name, alert.Channel,
            alert.Channel == AlertChannel.Teams ? alert.AddressHint ?? "Teams" : string.Join(", ", alert.Recipients),
            alert.Recipients, alert.Topics, alert.CreatedAt, alert.CreatedBy,
            await deliveries.CountAsync(x => x.NextAttemptAt != null, cancellationToken),
            await deliveries.CountAsync(x => x.NextAttemptAt == null && x.DeliveredAt == null, cancellationToken),
            await deliveries.MaxAsync(x => x.DeliveredAt, cancellationToken),
            last is { DeliveredAt: null } ? last.LastError : null);
    }
}
