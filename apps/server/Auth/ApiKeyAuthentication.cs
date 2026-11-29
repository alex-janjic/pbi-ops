using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PbiOps.Core.Hosting;
using PbiOps.Data;

namespace PbiOps.Server.Auth;

/// <summary>
/// Signs a request in by its API key: "Authorization: Bearer pbiops_...". A key
/// opens the host API under /api/v1 and nothing else; the admin API takes an
/// operator's session only.
/// </summary>
public sealed class ApiKeyAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, FleetDbContext db, TimeProvider time)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    /// <summary>Any valid key.</summary>
    public const string HostApi = "host-api";

    /// <summary>A key that may also start imports and say which customers are expected.</summary>
    public const string HostManage = "host-manage";

    public const string ScopeClaim = "pbiops:scope";

    /// <summary>The tenant a key belongs to. A key works in that tenant and no other.</summary>
    public const string TenantClaim = "pbiops:tenant";

    /// <summary>How often a key's "last used" is written down. Once a minute says enough and saves a write per request.</summary>
    private static readonly TimeSpan UsedEvery = TimeSpan.FromMinutes(1);

    public static void AddPolicies(AuthorizationBuilder authorization) => authorization
        .AddPolicy(HostApi, policy => policy.AddAuthenticationSchemes(SchemeName).RequireAuthenticatedUser())
        .AddPolicy(HostManage, policy => policy.AddAuthenticationSchemes(SchemeName).RequireAuthenticatedUser().RequireClaim(ScopeClaim, nameof(ApiKeyScope.Manage)));

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

        var secret = header["Bearer ".Length..].Trim();
        // Anything that is not shaped like a key is not looked up at all.
        if (!secret.StartsWith(ApiKey.Marker, StringComparison.Ordinal) || secret.Length is < 40 or > 200) return AuthenticateResult.Fail("Not an API key.");

        var hash = ApiKey.HashOf(secret);
        var key = await db.ApiKeys.SingleOrDefaultAsync(x => x.Hash == hash, Context.RequestAborted);
        if (key is null) return AuthenticateResult.Fail("Unknown API key.");

        var now = time.GetUtcNow();
        if (key.LastUsedAt is null || now - key.LastUsedAt > UsedEvery)
        {
            key.Used(now);
            await db.SaveChangesAsync(Context.RequestAborted);
        }

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, key.Id.ToString()),
            // The audit log names a key by what its owner called it.
            new Claim(ClaimTypes.Email, $"key: {key.Name}"),
            new Claim(ClaimTypes.Role, "ApiKey"),
            new Claim(ScopeClaim, key.Scope.ToString()),
            new Claim(TenantClaim, key.ConnectionId.ToString()),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}
