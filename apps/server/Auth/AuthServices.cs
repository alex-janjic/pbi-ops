using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Operators;
using PbiOps.Data;

namespace PbiOps.Server.Auth;

/// <summary>How the organisation's single sign-on is set up, if it is.</summary>
/// <param name="Enabled">True when an OpenID Connect provider is configured.</param>
/// <param name="Name">What the sign-in button calls it.</param>
/// <param name="AutoProvision">The role given to someone who signs in and is not an operator yet. Null to let in only people an owner added.</param>
public sealed record SsoOptions(bool Enabled, string Name, OperatorRole? AutoProvision);

/// <summary>Marks an endpoint that changes nothing, or only the caller's own session, so a viewer may use it though it is not a GET.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class OpenToViewersAttribute : Attribute;

public static class AuthServices
{
    /// <summary>Rate-limit policy for endpoints that take a password or the setup code.</summary>
    public const string CredentialsRateLimit = "credentials";

    /// <summary>Only an owner: who may sign in, what PBI-Ops is connected to, and the keys other systems use.</summary>
    public const string OwnerOnly = "owner";

    public static IServiceCollection AddFleetAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<SetupCode>();
        services.AddSingleton<IPasswordHasher<Operator>, PasswordHasher<Operator>>();
        services.AddScoped<SsoSignIn>();

        // The keys that sign the session cookie live in the database, so sessions survive a restart
        // and the product stays two containers with nothing else to mount.
        services.AddDataProtection()
            .SetApplicationName("PBI-Ops")
            .PersistKeysToDbContext<FleetDbContext>();

        var authentication = services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "pbiops_session";
                options.Cookie.HttpOnly = true;
                // Strict: the cookie is never sent on a request that another site started,
                // which is what protects the state-changing endpoints from cross-site requests.
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(12);
                options.SlidingExpiration = true;

                // This is an API: answer with a status code, never a redirect to a login page.
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };

                // A session is only as good as the operator behind it. Someone removed, or whose role
                // changed, must not keep the old rights until the cookie runs out.
                options.Events.OnValidatePrincipal = async context =>
                {
                    var db = context.HttpContext.RequestServices.GetRequiredService<FleetDbContext>();
                    var current = Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
                        ? await db.Operators.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, context.HttpContext.RequestAborted)
                        : null;

                    if (current is null)
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    }
                    else if (context.Principal!.FindFirstValue(ClaimTypes.Role) != current.Role.ToString())
                    {
                        context.ReplacePrincipal(current.ToPrincipal());
                        context.ShouldRenew = true;
                    }
                };
            });

        authentication.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthentication>(ApiKeyAuthentication.SchemeName, null);

        var sso = ReadSso(configuration);
        services.AddSingleton(sso);
        if (sso.Enabled)
        {
            authentication.AddOpenIdConnect(options =>
            {
                var oidc = configuration.GetSection("Auth:Oidc");
                options.Authority = oidc["Authority"];
                options.ClientId = oidc["ClientId"];
                options.ClientSecret = oidc["ClientSecret"];
                options.ResponseType = "code";
                options.UsePkce = true;
                options.CallbackPath = "/api/session/sso/callback";
                options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                // Nothing of the provider's is kept: PBI-Ops only needs to know who it was.
                options.SaveTokens = false;
                options.GetClaimsFromUserInfoEndpoint = true;
                options.MapInboundClaims = false;
                options.Scope.Add("email");

                options.Events.OnTicketReceived = async context =>
                {
                    var signIn = context.HttpContext.RequestServices.GetRequiredService<SsoSignIn>();
                    var op = context.Principal is null ? null : await signIn.ResolveAsync(context.Principal, context.HttpContext.RequestAborted);
                    if (op is null)
                    {
                        // Signed in at the provider, and not someone who may use this installation.
                        context.Response.Redirect("/sign-in?sso=refused");
                        context.HandleResponse();
                        return;
                    }

                    context.Principal = op.ToPrincipal();
                };
                options.Events.OnRemoteFailure = context =>
                {
                    context.Response.Redirect("/sign-in?sso=failed");
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
            });
        }

        // Everything needs a signed-in operator unless an endpoint says otherwise.
        ApiKeyAuthentication.AddPolicies(services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(OwnerOnly, policy => policy.RequireAuthenticatedUser().RequireRole(nameof(OperatorRole.Owner))));

        var attemptsPerMinute = configuration.GetValue("Auth:AttemptsPerMinute", 10);
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(CredentialsRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = attemptsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                }));
        });

        return services;
    }

    private static SsoOptions ReadSso(IConfiguration configuration)
    {
        var oidc = configuration.GetSection("Auth:Oidc");
        var enabled = !string.IsNullOrWhiteSpace(oidc["Authority"]) && !string.IsNullOrWhiteSpace(oidc["ClientId"]);
        // Nobody becomes an owner by signing in: that role is only ever given by an owner.
        var provision = Enum.TryParse<OperatorRole>(oidc["AutoProvision"], ignoreCase: true, out var role) && role != OperatorRole.Owner ? role : (OperatorRole?)null;
        return new SsoOptions(enabled, string.IsNullOrWhiteSpace(oidc["DisplayName"]) ? "single sign-on" : oidc["DisplayName"]!.Trim(), provision);
    }

    public static ClaimsPrincipal ToPrincipal(this Operator op) =>
        new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, op.Id.ToString()),
                new Claim(ClaimTypes.Email, op.Email),
                new Claim(ClaimTypes.Role, op.Role.ToString()),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme));

    /// <summary>
    /// A viewer reads and changes nothing. That is decided here, once, for every endpoint: anything
    /// that is not a read is refused unless the endpoint is marked as open to viewers. A new endpoint
    /// that changes something is therefore closed to viewers without anyone having to remember it.
    /// </summary>
    public static IApplicationBuilder UseViewerGate(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var method = context.Request.Method;
        if (context.User.IsInRole(nameof(OperatorRole.Viewer))
            && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
            && context.Request.Path.StartsWithSegments("/api")
            && context.GetEndpoint()?.Metadata.GetMetadata<OpenToViewersAttribute>() is null)
        {
            await Results.Problem(
                title: "Your role cannot change anything.",
                detail: "You are signed in as a viewer, who can read everything and change nothing. An owner can give you another role.",
                statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
            return;
        }

        await next();
    });

    /// <summary>
    /// Writes the audit log: every request that is not a read, who made it and how it was answered.
    /// It records the operation and the path, never a body, so no password, secret or file gets in.
    /// </summary>
    public static IApplicationBuilder UseAuditLog(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        await next();

        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return;
        if (!context.Request.Path.StartsWithSegments("/api")) return;
        if (context.GetEndpoint() is not { } endpoint || endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName is not { } action) return;

        var actor = context.Items.TryGetValue(AuditActor, out var named) && named is string name && name.Length > 0
            ? name
            : context.User.FindFirstValue(ClaimTypes.Email) ?? "anonymous";

        try
        {
            // Its own unit of work: the line is kept whatever the request did with its own.
            await using var scope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            db.AuditEvents.Add(AuditEvent.Create(
                context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(), actor, action,
                endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary ?? "", method, context.Request.Path.Value ?? "", context.Response.StatusCode));
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            // A request is not failed after the fact because its audit line could not be written; it is logged loudly instead.
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("PbiOps.Audit")
                .LogError(exception, "Could not write the audit line for {Action} by {Actor}.", action, actor);
        }
    });

    /// <summary>Where an endpoint says who was acting when the session does not, as at sign-in.</summary>
    public const string AuditActor = "pbiops.audit.actor";
}

/// <summary>Decides who a person signed in at the organisation's provider is in PBI-Ops, if anyone.</summary>
public sealed class SsoSignIn(FleetDbContext db, SsoOptions options, TimeProvider time, ILogger<SsoSignIn> logger)
{
    /// <summary>The operator, or null when this person may not use the installation.</summary>
    public async Task<Operator?> ResolveAsync(ClaimsPrincipal external, CancellationToken cancellationToken)
    {
        // An address the provider says it has not verified proves nothing about who this is.
        if (string.Equals(external.FindFirstValue("email_verified"), "false", StringComparison.OrdinalIgnoreCase)) return Refuse("an unverified email address");

        var email = new[] { "email", "preferred_username", "upn", ClaimTypes.Email, ClaimTypes.Upn }
            .Select(external.FindFirstValue).FirstOrDefault(Operator.IsPlausibleEmail);
        if (email is null) return Refuse("no email address in the sign-in");

        // An installation gets its first owner through setup and its code, never through whoever signs in first.
        if (!await db.Installations.AnyAsync(x => x.OwnerClaimedAt != null, cancellationToken)) return Refuse("an installation without an owner");

        var normalized = Operator.NormalizeEmail(email);
        var op = await db.Operators.SingleOrDefaultAsync(x => x.Email == normalized, cancellationToken);
        var now = time.GetUtcNow();

        if (op is null)
        {
            if (options.AutoProvision is not { } role) return Refuse("someone who is not an operator here");
            op = Operator.Create(normalized, role, now);
            db.Operators.Add(op);
            logger.LogInformation("{Email} signed in through single sign-on for the first time and was added as {Role}.", normalized, role);
        }

        op.RecordSignIn(now);
        await db.SaveChangesAsync(cancellationToken);
        return op;

        Operator? Refuse(string why)
        {
            logger.LogWarning("A single sign-on was refused: {Why}.", why);
            return null;
        }
    }
}
