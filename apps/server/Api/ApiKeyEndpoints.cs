using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Hosting;
using PbiOps.Data;
using PbiOps.Server.Auth;

namespace PbiOps.Server.Api;

/// <param name="Prefix">The start of the key, to recognise it by.</param>
/// <param name="LastUsedAt">When it was last used, to the minute. Null when it never was.</param>
public sealed record ApiKeyResponse(Guid Id, string Name, string Prefix, ApiKeyScope Scope, DateTimeOffset CreatedAt, string CreatedBy, DateTimeOffset? LastUsedAt);

/// <param name="Secret">The key itself. This is the only time it is ever shown: PBI-Ops keeps a hash of it and cannot show it again.</param>
public sealed record CreatedApiKeyResponse(ApiKeyResponse Key, string Secret);

/// <param name="Name">What the key is for.</param>
/// <param name="Scope">Read, or Manage to also start imports and say which customers are expected.</param>
public sealed record CreateApiKeyRequest(string? Name, ApiKeyScope? Scope);

public static class ApiKeyEndpoints
{
    public static IEndpointRouteBuilder MapApiKeyEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/keys").WithTags("API keys").RequireAuthorization(AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/", async Task<Ok<List<ApiKeyResponse>>> (FleetDbContext db, CancellationToken cancellationToken) =>
                TypedResults.Ok((await db.ApiKeys.AsNoTracking().OrderByDescending(x => x.CreatedAt).ToListAsync(cancellationToken)).Select(ToResponse).ToList()))
            .WithName("GetApiKeys")
            .WithSummary("The keys other systems call PBI-Ops with. The keys themselves are not stored and cannot be listed.");

        group.MapPost("/", Create)
            .WithName("CreateApiKey")
            .WithSummary("Creates a key for another system to call PBI-Ops with. The key is shown once.");

        group.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, FleetDbContext db, CancellationToken cancellationToken) =>
            {
                await db.ApiKeys.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("RevokeApiKey")
            .WithSummary("Revokes a key. Whatever uses it is refused from its next request.");

        return routes;
    }

    private static async Task<Results<Created<CreatedApiKeyResponse>, ValidationProblem>> Create(
        CreateApiKeyRequest request, ClaimsPrincipal user, FleetDbContext db, TenantContext tenant, TimeProvider time, ILogger<ApiKeyResponse> logger, CancellationToken cancellationToken)
    {
        // It belongs to a tenant, so there has to be one.
        if (tenant.ConnectionId is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["tenant"] = ["Connect Power BI first: keys belong to the tenant they are made in."] });
        }

        var errors = new Dictionary<string, string[]>();
        var name = (request.Name ?? "").Trim();
        if (name.Length is 0 or > ApiKey.MaximumNameLength) errors["name"] = [$"Say what the key is for, in at most {ApiKey.MaximumNameLength} characters."];
        if (request.Scope is null || !Enum.IsDefined(request.Scope.Value)) errors["scope"] = ["Choose what the key may do."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var (key, secret) = ApiKey.Create(name, request.Scope!.Value, user.FindFirstValue(ClaimTypes.Email) ?? "unknown", time.GetUtcNow());
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("API key {Prefix}… ({Name}, {Scope}) was created.", key.Prefix, key.Name, key.Scope);
        return TypedResults.Created($"/api/keys/{key.Id}", new CreatedApiKeyResponse(ToResponse(key), secret));
    }

    private static ApiKeyResponse ToResponse(ApiKey key) => new(key.Id, key.Name, key.Prefix, key.Scope, key.CreatedAt, key.CreatedBy, key.LastUsedAt);
}
