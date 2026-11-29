using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PbiOps.Core.Changes;
using PbiOps.Core.Operators;
using PbiOps.Data;
using PbiOps.Server.Auth;

namespace PbiOps.Server.Api;

/// <param name="HasPassword">False for someone who signs in through single sign-on only.</param>
/// <param name="IsYou">True for the operator who is asking.</param>
public sealed record TeamMemberResponse(
    Guid Id, string Email, OperatorRole Role, bool HasPassword, DateTimeOffset CreatedAt, DateTimeOffset? LastSignedInAt, bool IsYou);

/// <param name="SsoEnabled">True when single sign-on is set up, so someone can be added without a password.</param>
/// <param name="SsoAddsNewcomersAs">The role someone gets who signs in through single sign-on without having been added. Null when only added people get in.</param>
/// <param name="Approval">Which plans need a second person before they are applied.</param>
/// <param name="Approvers">How many people could be that second person: operators and owners.</param>
public sealed record TeamResponse(
    bool SsoEnabled, string SsoName, OperatorRole? SsoAddsNewcomersAs, IReadOnlyList<TeamMemberResponse> Members,
    ApprovalRule Approval = ApprovalRule.Off, int Approvers = 0);

public sealed record SetApprovalRequest(ApprovalRule? Approval);

/// <param name="Password">A first password, at least 12 characters, which the person should change. Leave out for someone who will only use single sign-on.</param>
public sealed record AddOperatorRequest(string? Email, OperatorRole? Role, string? Password);

public sealed record ChangeRoleRequest(OperatorRole? Role);

/// <param name="At">When it was asked.</param>
/// <param name="Actor">Who asked: an operator's email, or the address tried at a sign-in.</param>
/// <param name="Action">What was asked, by the API operation's name.</param>
/// <param name="Summary">What was asked, in a sentence.</param>
/// <param name="Status">The HTTP status it was answered with.</param>
/// <param name="Succeeded">True when it was answered with success.</param>
public sealed record AuditEventResponse(Guid Id, DateTimeOffset At, string Actor, string Action, string Summary, string Method, string Path, int Status, bool Succeeded);

/// <param name="Total">How many lines match, of which the newest are returned.</param>
public sealed record AuditResponse(int Total, IReadOnlyList<string> Actors, IReadOnlyList<AuditEventResponse> Events);

public static class OperatorEndpoints
{
    public static IEndpointRouteBuilder MapOperatorEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/operators").WithTags("Team").RequireAuthorization(AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/", GetTeam)
            .WithName("GetTeam")
            .WithSummary("Everyone who may sign in, and with which role. Owners only.");

        group.MapPost("/", Add)
            .WithName("AddOperator")
            .WithSummary("Lets another person sign in, with a role.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireRateLimiting(AuthServices.CredentialsRateLimit);

        group.MapPut("/{id:guid}/role", ChangeRole)
            .WithName("ChangeOperatorRole")
            .WithSummary("Changes a person's role. It takes effect on their next request.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/approval", SetApproval)
            .WithName("SetApprovalRule")
            .WithSummary("Chooses which plans need a second person before they are applied: none, those that remove something, or every plan.");

        group.MapDelete("/{id:guid}", Remove)
            .WithName("RemoveOperator")
            .WithSummary("Stops a person from signing in. A session they have open ends at their next request.")
            .ProducesProblem(StatusCodes.Status409Conflict);

        return routes;
    }

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/audit", GetAudit)
            .WithTags("Audit")
            .WithName("GetAudit")
            .WithSummary("Who asked PBI-Ops to do what, newest first. Reads are not recorded; everything else is.")
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return routes;
    }

    private static async Task<Ok<TeamResponse>> GetTeam(ClaimsPrincipal user, FleetDbContext db, SsoOptions sso, CancellationToken cancellationToken)
    {
        var me = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var members = await db.Operators.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var approval = await db.Installations.AsNoTracking().Select(x => x.Approval).SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(new TeamResponse(
            sso.Enabled, sso.Name, sso.Enabled ? sso.AutoProvision : null, [.. members.Select(x => ToResponse(x, me))],
            approval, members.Count(x => x.Role != OperatorRole.Viewer)));
    }

    private static async Task<Results<NoContent, ValidationProblem>> SetApproval(
        SetApprovalRequest request, FleetDbContext db, ILogger<TeamResponse> logger, CancellationToken cancellationToken)
    {
        if (request.Approval is not { } rule || !Enum.IsDefined(rule))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["approval"] = ["Choose which plans need a second person."] });
        }

        var installation = await db.Installations.SingleAsync(cancellationToken);
        installation.RequireApproval(rule);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Plans that need a second person: {Rule}.", rule);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Created<TeamMemberResponse>, ValidationProblem, ProblemHttpResult>> Add(
        AddOperatorRequest request, ClaimsPrincipal user, FleetDbContext db, IPasswordHasher<Operator> hasher, SsoOptions sso, TimeProvider time,
        ILogger<TeamResponse> logger, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Operator.IsPlausibleEmail(request.Email)) errors["email"] = ["Enter an email address, like name@company.com."];
        if (request.Role is null || !Enum.IsDefined(request.Role.Value)) errors["role"] = ["Choose a role."];

        var password = string.IsNullOrEmpty(request.Password) ? null : request.Password;
        if (password is null && !sso.Enabled) errors["password"] = ["Give a first password. Without single sign-on there is no other way in."];
        else if (password is { Length: < Operator.MinimumPasswordLength }) errors["password"] = [$"Use at least {Operator.MinimumPasswordLength} characters."];
        else if (password is { Length: > Operator.MaximumPasswordLength }) errors["password"] = [$"Use at most {Operator.MaximumPasswordLength} characters."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var op = Operator.Create(request.Email!, request.Role!.Value, time.GetUtcNow());
        if (password is not null) op.SetPasswordHash(hasher.HashPassword(op, password));
        db.Operators.Add(op);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Problem(title: "Someone with that email address can sign in already.", statusCode: StatusCodes.Status409Conflict);
        }

        logger.LogInformation("{Email} was added as {Role}.", op.Email, op.Role);
        return TypedResults.Created($"/api/operators/{op.Id}", ToResponse(op, user.FindFirstValue(ClaimTypes.NameIdentifier)));
    }

    private static async Task<Results<Ok<TeamMemberResponse>, ValidationProblem, ProblemHttpResult>> ChangeRole(
        Guid id, ChangeRoleRequest request, ClaimsPrincipal user, FleetDbContext db, CancellationToken cancellationToken)
    {
        if (request.Role is not { } role || !Enum.IsDefined(role))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Choose a role."] });
        }

        // Serialised, so two owners demoting each other at the same moment cannot leave none.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        var op = await db.Operators.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (op is null) return TypedResults.Problem(title: "No such person.", statusCode: StatusCodes.Status404NotFound);

        if (op.Role == OperatorRole.Owner && role != OperatorRole.Owner && await db.Operators.CountAsync(x => x.Role == OperatorRole.Owner, cancellationToken) == 1)
        {
            return TypedResults.Problem(
                title: "This is the only owner.", detail: "Make someone else an owner first, so the installation is never left without one.",
                statusCode: StatusCodes.Status409Conflict);
        }

        op.ChangeRole(role);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(ToResponse(op, user.FindFirstValue(ClaimTypes.NameIdentifier)));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Remove(Guid id, ClaimsPrincipal user, FleetDbContext db, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue(ClaimTypes.NameIdentifier) == id.ToString())
        {
            return TypedResults.Problem(
                title: "You cannot remove yourself.", detail: "Another owner can remove you.", statusCode: StatusCodes.Status409Conflict);
        }

        // Removing someone else can never remove the last owner: the one asking is an owner and stays.
        await db.Operators.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<AuditResponse>> GetAudit(string? actor, bool? failed, FleetDbContext db, CancellationToken cancellationToken)
    {
        var query = db.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(actor)) query = query.Where(x => x.Actor == actor);
        if (failed == true) query = query.Where(x => x.Status >= 400);

        var events = await query.OrderByDescending(x => x.At).ThenByDescending(x => x.Id).Take(500).ToListAsync(cancellationToken);
        return TypedResults.Ok(new AuditResponse(
            await query.CountAsync(cancellationToken),
            await db.AuditEvents.Select(x => x.Actor).Distinct().OrderBy(x => x).Take(200).ToListAsync(cancellationToken),
            [.. events.Select(x => new AuditEventResponse(x.Id, x.At, x.Actor, x.Action, x.Summary, x.Method, x.Path, x.Status, x.Status < 400))]));
    }

    private static TeamMemberResponse ToResponse(Operator op, string? me) =>
        new(op.Id, op.Email, op.Role, op.HasPassword, op.CreatedAt, op.LastSignedInAt, op.Id.ToString() == me);
}
