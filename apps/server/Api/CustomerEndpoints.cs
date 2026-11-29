using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Customers;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Text">The literal start of a workspace name, with its trailing separator, for example "ACME-PROD-".</param>
/// <param name="Environment">What that start says about the environment, for example "PROD".</param>
public sealed record NamingPrefixDto(string? Text, string? Environment);

/// <param name="Prefixes">Starts of workspace names. Empty means every name is taken whole.</param>
public sealed record NamingRuleDto(IReadOnlyList<NamingPrefixDto>? Prefixes);

public sealed record CustomerSampleResponse(string Name, IReadOnlyList<string> Workspaces);

/// <param name="Unmatched">Workspaces whose names do not follow the rule.</param>
/// <param name="UnmatchedNames">The first few of those.</param>
/// <param name="Sample">The first few customers, to check the rule reads names the way you expect.</param>
public sealed record NamingPreviewResponse(
    int Workspaces,
    int Customers,
    int Unmatched,
    IReadOnlyList<string> UnmatchedNames,
    IReadOnlyList<CustomerSampleResponse> Sample);

/// <param name="Confirmed">The rule in force, or null when none has been confirmed.</param>
/// <param name="Proposed">The rule PBI-Ops works out from the imported workspace names.</param>
/// <param name="Preview">What the confirmed rule, or else the proposed one, does to the imported workspaces.</param>
public sealed record NamingRuleStateResponse(NamingRuleDto? Confirmed, NamingRuleDto Proposed, NamingPreviewResponse Preview);

public static class CustomerEndpoints
{
    public static IEndpointRouteBuilder MapCustomerEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/customers").WithTags("Customers").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/rule", GetRule)
            .WithName("GetNamingRule")
            .WithSummary("The naming rule in force, the one PBI-Ops proposes, and what it does to the imported workspaces.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/preview", Preview)
            .WithName("PreviewNamingRule")
            .WithSummary("Shows what a naming rule would do. Nothing is stored.")
            .WithMetadata(new Auth.OpenToViewersAttribute())
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/rule", Confirm)
            .WithName("ConfirmNamingRule")
            .WithSummary("Confirms a naming rule and assigns every workspace to its customer.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<Results<Ok<NamingRuleStateResponse>, ProblemHttpResult>> GetRule(FleetDbContext db, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        var names = await Names(db, connection.Id, cancellationToken);
        var proposed = NamingRuleInference.Infer(names);
        return TypedResults.Ok(new NamingRuleStateResponse(
            connection.NamingRule is null ? null : ToDto(connection.NamingRule),
            ToDto(proposed),
            BuildPreview(connection.NamingRule ?? proposed, names)));
    }

    private static async Task<Results<Ok<NamingPreviewResponse>, ValidationProblem, ProblemHttpResult>> Preview(
        NamingRuleDto request, FleetDbContext db, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();
        if (Validate(request) is { } problem) return problem;

        return TypedResults.Ok(BuildPreview(ToRule(request), await Names(db, connection.Id, cancellationToken)));
    }

    private static async Task<Results<Ok<NamingPreviewResponse>, ValidationProblem, ProblemHttpResult>> Confirm(
        NamingRuleDto request, FleetDbContext db, CustomerAssigner assigner, FleetEvents events, ILogger<NamingRuleDto> logger, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();
        if (Validate(request) is { } problem) return problem;

        var rule = ToRule(request);
        connection.ConfirmNamingRule(rule);
        await db.SaveChangesAsync(cancellationToken);
        var result = await assigner.ApplyAsync(connection.Id, rule, cancellationToken);
        // Which findings belong to which customer has just been redrawn by this ruling; that is not news from the fleet.
        await events.RememberFindingsAsync(connection.Id, cancellationToken);

        logger.LogInformation("Naming rule confirmed: {Customers} customers, {Unmatched} workspaces not matched.", result.Customers, result.Unmatched);
        return TypedResults.Ok(BuildPreview(rule, await Names(db, connection.Id, cancellationToken)));
    }

    private static Task<List<string>> Names(FleetDbContext db, Guid connectionId, CancellationToken cancellationToken) =>
        db.Workspaces.Where(x => x.ConnectionId == connectionId && x.RemovedAt == null).OrderBy(x => x.Name).Select(x => x.Name).ToListAsync(cancellationToken);

    private static NamingPreviewResponse BuildPreview(NamingRule rule, List<string> names)
    {
        var read = names.Select(name => (Name: name, Match: rule.Match(name))).ToList();
        var customers = read.Where(x => x.Match is not null)
            .GroupBy(x => x.Match!.Key)
            .Select(g => (
                Name: g.First().Match!.DisplayName,
                Workspaces: g.Select(x => x.Name).ToList()))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var unmatched = read.Where(x => x.Match is null).Select(x => x.Name).ToList();

        return new NamingPreviewResponse(
            names.Count,
            customers.Count,
            unmatched.Count,
            [.. unmatched.Take(20)],
            [.. customers.Take(8).Select(x => new CustomerSampleResponse(x.Name, x.Workspaces))]);
    }

    private static ValidationProblem? Validate(NamingRuleDto request)
    {
        var errors = new Dictionary<string, string[]>();
        var prefixes = request.Prefixes ?? [];

        if (prefixes.Count > 20) errors["prefixes"] = ["Use at most 20 starts."];
        else if (prefixes.Any(x => string.IsNullOrWhiteSpace(x.Text) || x.Text.Length > 200 || x.Environment is { Length: > 100 }))
        {
            errors["prefixes"] = ["Every start needs some text, at most 200 characters."];
        }

        return errors.Count == 0 ? null : TypedResults.ValidationProblem(errors);
    }

    private static NamingRule ToRule(NamingRuleDto dto) => new(
        (dto.Prefixes ?? []).Select(x => new NamingPrefix(x.Text!, x.Environment)));

    private static NamingRuleDto ToDto(NamingRule rule) => new(
        [.. rule.Prefixes.OrderBy(x => x.Text, StringComparer.OrdinalIgnoreCase).Select(x => new NamingPrefixDto(x.Text, x.Environment))]);

    private static ProblemHttpResult NotConnected() => TypedResults.Problem(
        title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);
}
