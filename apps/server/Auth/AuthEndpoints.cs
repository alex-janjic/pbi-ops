using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Operators;
using PbiOps.Data;

namespace PbiOps.Server.Auth;

/// <param name="Id">Operator ID.</param>
/// <param name="Email">Sign-in email, lower-cased.</param>
/// <param name="Role">"Owner", "Operator" or "Viewer".</param>
public sealed record OperatorResponse(Guid Id, string Email, string Role);

/// <param name="Enabled">True when the organisation's single sign-on is set up.</param>
/// <param name="Name">What the sign-in button calls it.</param>
public sealed record SsoResponse(bool Enabled, string Name);

/// <param name="SetupRequired">True while no owner account exists. The admin UI then opens setup.</param>
/// <param name="Operator">The signed-in operator, or null.</param>
/// <param name="Sso">Whether single sign-on is offered.</param>
public sealed record SessionResponse(bool SetupRequired, OperatorResponse? Operator, SsoResponse? Sso = null);

/// <param name="CurrentPassword">The password in use now. Not needed by someone who has none and signs in through single sign-on.</param>
/// <param name="NewPassword">At least 12 characters.</param>
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <param name="SetupCode">The one-time code printed in the server log at start.</param>
/// <param name="Email">Email the owner signs in with.</param>
/// <param name="Password">At least 12 characters.</param>
public sealed record CreateOwnerRequest(string? SetupCode, string? Email, string? Password);

public sealed record SignInRequest(string? Email, string? Password);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api").WithTags("Session");

        group.MapGet("/session", GetSession)
            .WithName("GetSession")
            .WithSummary("Who is signed in, and whether this installation still needs its owner account.")
            .AllowAnonymous();

        group.MapPost("/session", SignIn)
            .WithName("SignIn")
            .WithSummary("Signs an operator in and starts a session.")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous()
            .RequireRateLimiting(AuthServices.CredentialsRateLimit);

        group.MapDelete("/session", (Delegate)SignOut)
            .WithName("SignOut")
            .WithSummary("Ends the current session.")
            .WithMetadata(new OpenToViewersAttribute())
            .AllowAnonymous();

        group.MapGet("/session/sso", StartSso)
            .WithName("StartSingleSignOn")
            .WithSummary("Sends the browser to the organisation's sign-in. 404 when single sign-on is not set up.")
            .Produces(StatusCodes.Status302Found)
            .Produces(StatusCodes.Status404NotFound)
            .AllowAnonymous();

        group.MapPut("/session/password", ChangePassword)
            .WithName("ChangePassword")
            .WithSummary("Changes the signed-in operator's own password.")
            .WithMetadata(new OpenToViewersAttribute())
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(AuthServices.CredentialsRateLimit);

        group.MapPost("/setup/owner", CreateOwner)
            .WithName("CreateOwner")
            .WithSummary("Creates the first owner account. Works once, and needs the setup code from the server log.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous()
            .RequireRateLimiting(AuthServices.CredentialsRateLimit);

        return routes;
    }

    private static IResult StartSso(SsoOptions sso) => sso.Enabled
        ? Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectDefaults.AuthenticationScheme])
        : Results.NotFound();

    private static async Task<Results<NoContent, ValidationProblem, UnauthorizedHttpResult>> ChangePassword(
        ChangePasswordRequest request, ClaimsPrincipal user, FleetDbContext db, IPasswordHasher<Operator> hasher, CancellationToken cancellationToken)
    {
        var op = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? await db.Operators.SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
            : null;
        if (op is null) return TypedResults.Unauthorized();

        var errors = new Dictionary<string, string[]>();
        if (op.HasPassword && ((request.CurrentPassword ?? "").Length > Operator.MaximumPasswordLength
            || hasher.VerifyHashedPassword(op, op.PasswordHash, request.CurrentPassword ?? "") == PasswordVerificationResult.Failed))
        {
            errors["currentPassword"] = ["That is not your current password."];
        }

        if (request.NewPassword is not { Length: >= Operator.MinimumPasswordLength }) errors["newPassword"] = [$"Use at least {Operator.MinimumPasswordLength} characters."];
        else if (request.NewPassword.Length > Operator.MaximumPasswordLength) errors["newPassword"] = [$"Use at most {Operator.MaximumPasswordLength} characters."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        op.SetPasswordHash(hasher.HashPassword(op, request.NewPassword!));
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<SessionResponse>> GetSession(
        ClaimsPrincipal user, FleetDbContext db, SsoOptions sso, CancellationToken cancellationToken)
    {
        var ownerClaimed = await db.Installations
            .Select(x => x.OwnerClaimedAt != null)
            .SingleAsync(cancellationToken);

        Operator? current = null;
        if (Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            current = await db.Operators.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        }

        return TypedResults.Ok(new SessionResponse(!ownerClaimed, current is null ? null : ToResponse(current), new SsoResponse(sso.Enabled, sso.Name)));
    }

    private static async Task<Results<Ok<SessionResponse>, ValidationProblem, ProblemHttpResult>> CreateOwner(
        CreateOwnerRequest request,
        HttpContext http,
        FleetDbContext db,
        SetupCode setupCode,
        IPasswordHasher<Operator> hasher,
        TimeProvider time,
        ILogger<SetupCode> logger,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();

        if (!setupCode.Matches(request.SetupCode))
        {
            errors["setupCode"] = ["That code does not match. Copy it again from the server log."];
        }

        if (!Operator.IsPlausibleEmail(request.Email))
        {
            errors["email"] = ["Enter an email address, like name@company.com."];
        }

        if (request.Password is not { Length: >= Operator.MinimumPasswordLength })
        {
            errors["password"] = [$"Use at least {Operator.MinimumPasswordLength} characters."];
        }
        else if (request.Password.Length > Operator.MaximumPasswordLength)
        {
            errors["password"] = [$"Use at most {Operator.MaximumPasswordLength} characters."];
        }

        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var now = time.GetUtcNow();
        var owner = Operator.Create(request.Email!, OperatorRole.Owner, now);
        owner.SetPasswordHash(hasher.HashPassword(owner, request.Password!));
        owner.RecordSignIn(now);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // One statement decides the winner when two people submit at the same moment.
        var claimed = await db.Installations
            .Where(x => x.OwnerClaimedAt == null)
            .ExecuteUpdateAsync(x => x.SetProperty(i => i.OwnerClaimedAt, now), cancellationToken);

        if (claimed == 0)
        {
            return TypedResults.Problem(
                title: "This installation already has an owner.",
                detail: "Sign in with the owner account instead.",
                statusCode: StatusCodes.Status409Conflict);
        }

        db.Operators.Add(owner);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Owner account created for {Email}. The setup code no longer works.", owner.Email);

        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, owner.ToPrincipal());
        return TypedResults.Ok(new SessionResponse(false, ToResponse(owner)));
    }

    private static async Task<Results<Ok<SessionResponse>, UnauthorizedHttpResult>> SignIn(
        SignInRequest request,
        HttpContext http,
        FleetDbContext db,
        IPasswordHasher<Operator> hasher,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var email = Operator.NormalizeEmail(request.Email ?? "");
        var password = request.Password ?? "";
        // The audit log says whose sign-in this was, also when it fails and there is no session to ask.
        http.Items[AuthServices.AuditActor] = email.Length <= Operator.MaximumEmailLength ? email : "";

        var op = await db.Operators.SingleOrDefaultAsync(x => x.Email == email, cancellationToken);

        // Hash even when the email is unknown, so the answer takes the same time either way.
        var hash = op is { HasPassword: true } ? op.PasswordHash : UnknownOperatorHash.Value;
        var verified = password.Length <= Operator.MaximumPasswordLength
            ? hasher.VerifyHashedPassword(op!, hash, password)
            : PasswordVerificationResult.Failed;

        // Someone without a password signs in through single sign-on only; no password opens their account.
        if (op is null || !op.HasPassword || verified == PasswordVerificationResult.Failed)
        {
            return TypedResults.Unauthorized();
        }

        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
        {
            op.SetPasswordHash(hasher.HashPassword(op, password));
        }

        op.RecordSignIn(time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, op.ToPrincipal());
        return TypedResults.Ok(new SessionResponse(false, ToResponse(op)));
    }

    private static async Task<NoContent> SignOut(HttpContext http)
    {
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return TypedResults.NoContent();
    }

    private static OperatorResponse ToResponse(Operator op) => new(op.Id, op.Email, op.Role.ToString());

    /// <summary>A real hash of a random password nobody knows, used only to spend the same time.</summary>
    private static readonly Lazy<string> UnknownOperatorHash = new(() =>
        new PasswordHasher<Operator>().HashPassword(null!, Guid.NewGuid().ToString("N")));
}
