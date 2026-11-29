using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Connections;
using PbiOps.Data;
using PbiOps.Server.Auth;

namespace PbiOps.Server.Api;

/// <summary>One tenant: a connection to Power BI, with everything imported through it and decided about it.</summary>
/// <param name="Account">Whose rights a real connection uses, as on the System screen.</param>
/// <param name="Capacities">How many capacities are in scope.</param>
/// <param name="Customers">How many customers it has.</param>
/// <param name="Current">True for the tenant this session works in.</param>
public sealed record TenantResponse(Guid Id, string Name, ConnectionKind Kind, string? Account, int Capacities, int Customers, bool Current);

/// <param name="Name">The new name, from 1 to 200 characters.</param>
public sealed record RenameTenantRequest(string? Name);

/// <summary>
/// Tenants, and which one a session works in. The team is the same for every tenant; everything else belongs to one.
/// </summary>
public static class TenantEndpoints
{
    /// <summary>The cookie that says which tenant a browser works in.</summary>
    public const string CookieName = "pbiops-tenant";

    public static IEndpointRouteBuilder MapTenantEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/tenants").WithTags("Tenants").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetTenants)
            .WithName("GetTenants")
            .WithSummary("Every tenant of this installation, and which one this session works in.");

        group.MapPost("/{id:guid}/select", Select)
            .WithName("SelectTenant")
            .WithSummary("Works in this tenant from now on, in this browser.")
            .WithMetadata(new OpenToViewersAttribute())
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}", Rename)
            .WithName("RenameTenant")
            .WithSummary("Renames a tenant as people see it.")
            .RequireAuthorization(AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<Ok<List<TenantResponse>>> GetTenants(FleetDbContext db, TenantContext tenant, CancellationToken cancellationToken)
    {
        var connections = await db.Connections.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var customers = await db.Customers.IgnoreQueryFilters().GroupBy(x => x.ConnectionId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        return TypedResults.Ok(connections
            .Select(x => new TenantResponse(x.Id, x.DisplayName, x.Kind, x.Account, x.Scope.Count, customers.GetValueOrDefault(x.Id), x.Id == tenant.ConnectionId))
            .ToList());
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Select(Guid id, HttpContext http, FleetDbContext db, CancellationToken cancellationToken)
    {
        if (!await db.Connections.IgnoreQueryFilters().AnyAsync(x => x.Id == id, cancellationToken)) return NoSuchTenant();
        Remember(http, id);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<TenantResponse>, ValidationProblem, ProblemHttpResult>> Rename(
        Guid id, RenameTenantRequest request, FleetDbContext db, TenantContext tenant, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is 0 or > 200) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Give the tenant a name of up to 200 characters."] });

        var connection = await db.Connections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (connection is null) return NoSuchTenant();
        connection.Rename(name);
        await db.SaveChangesAsync(cancellationToken);
        var customers = await db.Customers.IgnoreQueryFilters().CountAsync(x => x.ConnectionId == id, cancellationToken);
        return TypedResults.Ok(new TenantResponse(connection.Id, connection.DisplayName, connection.Kind, connection.Account, connection.Scope.Count, customers, id == tenant.ConnectionId));
    }

    private static ProblemHttpResult NoSuchTenant() => TypedResults.Problem(title: "No such tenant.", statusCode: StatusCodes.Status404NotFound);

    /// <summary>Remembers the tenant a browser works in. It says nothing about rights: the team is the same in every tenant.</summary>
    internal static void Remember(HttpContext http, Guid id) =>
        http.Response.Cookies.Append(CookieName, id.ToString(), new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            MaxAge = TimeSpan.FromDays(365),
        });

    internal static void Forget(HttpContext http) => http.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });

    /// <summary>
    /// Chooses the tenant each request works in. An API key's tenant is the key's own, and nothing in the request can change
    /// it. A browser works in the tenant it chose, while that tenant exists. Otherwise the first tenant, so an installation
    /// with one tenant works as before.
    /// </summary>
    public static IApplicationBuilder UseTenant(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var tenant = context.RequestServices.GetRequiredService<TenantContext>();
        var db = context.RequestServices.GetRequiredService<FleetDbContext>();
        Guid? chosen = null;

        if (context.Request.Path.StartsWithSegments("/api/v1"))
        {
            var key = await context.AuthenticateAsync(ApiKeyAuthentication.SchemeName);
            if (key.Succeeded && Guid.TryParse(key.Principal.FindFirstValue(ApiKeyAuthentication.TenantClaim), out var keyTenant)) chosen = keyTenant;
        }
        else if (Guid.TryParse(context.Request.Cookies[CookieName], out var picked)
            && await db.Connections.IgnoreQueryFilters().AnyAsync(x => x.Id == picked, context.RequestAborted))
        {
            chosen = picked;
        }

        chosen ??= await db.Connections.IgnoreQueryFilters().OrderBy(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(context.RequestAborted);
        tenant.Use(chosen);
        await next();
    });
}
