using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Access;
using PbiOps.Core.Fleet;
using PbiOps.Data;

namespace PbiOps.Server.Api;

public sealed record CustomerRefResponse(Guid Id, string Name);

public sealed record FleetGatewayResponse(Guid Id, string Name, string Type, int Connections);

/// <param name="Customer">The customer it belongs to, when PBI-Ops could tell.</param>
/// <param name="MatchedBy">"lineage" when a semantic model uses it, "name" when only its name points at a customer, null when neither.</param>
/// <param name="UsedByModels">Semantic models that read through it.</param>
public sealed record FleetConnectionResponse(
    Guid Id, string Name, string Type, string? Path, string? CredentialType, string? Gateway,
    CustomerRefResponse? Customer, string? MatchedBy, int UsedByModels);

/// <param name="Unassigned">Connections that belong to no customer PBI-Ops could identify.</param>
/// <param name="UnseenDataSources">Data sources that models read from but that are not among the connections this sign-in can see.</param>
/// <param name="ModelsOnUnseenDataSources">Semantic models reading from those.</param>
/// <param name="CustomersWithoutConnection">Customers with semantic models and no connection found for them.</param>
public sealed record FleetConnectionsResponse(
    IReadOnlyList<FleetGatewayResponse> Gateways,
    IReadOnlyList<FleetConnectionResponse> Connections,
    int Unassigned,
    int UnseenDataSources,
    int ModelsOnUnseenDataSources,
    IReadOnlyList<CustomerRefResponse> CustomersWithoutConnection);

/// <param name="Issue">"failed" or "schedule-off".</param>
public sealed record RefreshIssueResponse(
    Guid ModelId, string Model, string Issue, CustomerRefResponse? Customer, string Workspace,
    string? LastStatus, DateTimeOffset? LastRefreshAt, string PortalUrl);

/// <param name="Completed">Models whose last refresh completed.</param>
/// <param name="Failed">Models whose last refresh failed.</param>
/// <param name="Other">Models whose last refresh ended some other way, for example cancelled.</param>
/// <param name="NoRecord">Models with no refresh on record. Power BI keeps a record only for models that have refreshed or have a schedule, so nothing is expected of these.</param>
/// <param name="ScheduleOff">Models with a refresh schedule that is switched off.</param>
/// <param name="RefreshWasRead">False when the last import could not read refresh state, so none of this can be trusted.</param>
public sealed record FleetRefreshResponse(
    int Models, int Completed, int Failed, int Other, int NoRecord, int ScheduleOff, bool RefreshWasRead,
    IReadOnlyList<RefreshIssueResponse> Issues, FleetFreshnessResponse? Freshness = null);

/// <param name="Kept">How often its data was within the promise when an import looked, in the last 30 days, from 0 to 1. Null when never looked at.</param>
public sealed record CustomerFreshnessResponse(CustomerRefResponse Customer, FreshnessResponse Freshness, double? Kept);

/// <param name="PromiseHours">How old a customer's data may be.</param>
/// <param name="Kept">Across the fleet, how often a customer's data was within the promise when an import looked, in the last 30 days, from 0 to 1.</param>
/// <param name="Looks">How many such looks that is counted from.</param>
/// <param name="Customers">Every customer whose data refreshes: older than promised first, then not known, then the rest, oldest first.</param>
public sealed record FleetFreshnessResponse(
    int PromiseHours, int Fresh, int Stale, int Unknown, int NotApplicable, double? Kept, int Looks, IReadOnlyList<CustomerFreshnessResponse> Customers,
    IReadOnlyList<ModelPromiseResponse>? Models = null);

/// <summary>A model name that refreshes in the fleet, and the promise it is held to.</summary>
/// <param name="Customers">How many customers have it with a refresh record.</param>
/// <param name="MedianAgeHours">How old its data typically is now.</param>
/// <param name="Hours">Its own promise, in hours. Null when it is held to the fleet's, or not counted.</param>
/// <param name="Counted">False when it is left out of freshness.</param>
public sealed record ModelPromiseResponse(string Name, int Customers, double? MedianAgeHours, int? Hours, bool Counted);

/// <param name="Name">The model, by its name.</param>
/// <param name="Hours">Its own promise, from 1 to 720 hours. Leave it out to hold it to the fleet's promise again.</param>
/// <param name="Counted">False to leave the model out of freshness altogether.</param>
public sealed record SetModelPromiseRequest(string? Name, int? Hours, bool? Counted);

/// <param name="Hours">How old, in hours, a customer's data may be: from 1 to 720.</param>
public sealed record SetFreshnessRequest(int? Hours);

public sealed record GrantResponse(string DisplayName, PrincipalKind Kind, string Role);

public sealed record UsualGrantResponse(string DisplayName, PrincipalKind Kind, string Role, int Workspaces);

public sealed record AccessExceptionResponse(
    Guid WorkspaceId, string Workspace, CustomerRefResponse? Customer, IReadOnlyList<GrantResponse> Extra, IReadOnlyList<GrantResponse> Missing);

/// <param name="Usual">The access most workspaces share.</param>
/// <param name="Exceptions">Workspaces whose access differs from that.</param>
public sealed record FleetAccessResponse(int Workspaces, IReadOnlyList<UsualGrantResponse> Usual, IReadOnlyList<AccessExceptionResponse> Exceptions);

/// <param name="NamePattern">What follows the workspace name in the connection's name.</param>
/// <param name="Customers">How many customers have a connection like this.</param>
/// <param name="ModelsUse">How many semantic models read through connections like this.</param>
public sealed record BindingOptionResponse(string NamePattern, string Type, int Customers, int ModelsUse);

/// <param name="Pattern">The kind of connection used, by the ending of its name. Null when it could not be told.</param>
/// <param name="Decided">True when an operator ruled on it; false when PBI-Ops worked it out.</param>
public sealed record BindingChoiceResponse(string? Pattern, bool Decided);

/// <param name="Options">The ways customers' connections are usually made.</param>
/// <param name="Models">Which of them semantic models read through.</param>
/// <param name="Paginated">Which of them paginated reports read through.</param>
public sealed record BindingResponse(IReadOnlyList<BindingOptionResponse> Options, BindingChoiceResponse Models, BindingChoiceResponse Paginated);

/// <param name="ModelPattern">The connection semantic models read through, or null to have it worked out.</param>
/// <param name="PaginatedPattern">The connection paginated reports read through, or null to have it worked out.</param>
public sealed record SetBindingRequest(string? ModelPattern, string? PaginatedPattern);

/// <param name="NamePattern">What follows the workspace's name in the connection's name.</param>
/// <param name="Gateway">The gateway's name. Null when the gateway is not in scope, so no connection can be made from this.</param>
/// <param name="PathTemplate">Where it points, with {customer}, {customer:lower} or {customer:upper} where the customer's name goes.</param>
/// <param name="Customers">How many customers have a connection like this.</param>
/// <param name="Declared">True when it was written down here; false when it was learned from the fleet.</param>
public sealed record TemplateResponse(
    string NamePattern, string Type, Guid? GatewayId, string? Gateway, string? PathTemplate, string? PrivacyLevel, string? CredentialType,
    int Customers, int ModelsUse, bool Declared);

/// <param name="Chosen">True when the owner put it in scope by hand; false when a semantic model in scope reads through it.</param>
public sealed record TemplateGatewayResponse(Guid Id, string Name, string Type, bool Chosen);

/// <param name="Templates">How connections are made for a customer: what was written down here, and what the fleet shows.</param>
/// <param name="Gateways">The gateways in scope, which a template can name.</param>
/// <param name="Types">The kinds of connection PBI-Ops can create.</param>
/// <param name="ExampleWorkspace">A workspace's name for a customer called Contoso, to show what a connection would be called.</param>
public sealed record ConnectionTemplatesResponse(
    IReadOnlyList<TemplateResponse> Templates, IReadOnlyList<TemplateGatewayResponse> Gateways,
    IReadOnlyList<string> Types, IReadOnlyList<string> PrivacyLevels, string ExampleWorkspace);

/// <param name="NamePattern">Required. What follows the workspace's name, for example "-Warehouse". Saving one that exists replaces it.</param>
/// <param name="Type">Required. One of the types the server lists.</param>
/// <param name="GatewayId">Required. A gateway in scope.</param>
/// <param name="PathTemplate">Required. "server;database", or a connection string for ODBC.</param>
/// <param name="PrivacyLevel">None when left out.</param>
public sealed record SetTemplateRequest(string? NamePattern, string? Type, Guid? GatewayId, string? PathTemplate, string? PrivacyLevel = null);

/// <param name="Customers">How many customers have a workspace in it.</param>
public sealed record EnvironmentResponse(string Name, int Customers);

/// <summary>The environments customers live in, in the order a release moves through them, first to last.</summary>
/// <param name="Stated">True when an operator stated the order; false while it is read off the names.</param>
public sealed record EnvironmentsResponse(IReadOnlyList<EnvironmentResponse> Environments, bool Stated);

/// <param name="Order">The environments, first to last. Leave out or send an empty list to read the order off their names again.</param>
public sealed record SetEnvironmentOrderRequest(IReadOnlyList<string>? Order);

public static class FleetWideEndpoints
{
    public static IEndpointRouteBuilder MapFleetWideEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/fleet").WithTags("Fleet").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/connections", GetConnections).WithName("GetFleetConnections")
            .WithSummary("Every gateway and connection in scope, which customer each belongs to, and what could not be matched.");
        group.MapGet("/binding", GetBinding).WithName("GetBinding")
            .WithSummary("Which kind of connection semantic models and paginated reports read through, and whether that was worked out or ruled.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPut("/binding", SetBinding).WithName("SetBinding")
            .WithSummary("Rules which kind of connection items read through. Plans written afterwards follow it. Nothing in Power BI is changed.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapGet("/environments", GetEnvironments).WithName("GetEnvironments")
            .WithSummary("The environments customers live in, as the naming rule names them, in the order a release moves through them.")
            .WithDescription("With one environment, or none named, there is no order and a rollout goes to every customer's workspace.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPut("/environments", SetEnvironments).WithName("SetEnvironmentOrder")
            .WithSummary("States the order of the environments, first to last. Rollouts and promotion follow it. Nothing in Power BI is changed.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapGet("/connection-templates", GetTemplates).WithName("GetConnectionTemplates")
            .WithSummary("How connections are made for a customer: what was written down, and what the fleet shows.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPut("/connection-templates", SetTemplate).WithName("SetConnectionTemplate")
            .WithSummary("Writes down how one kind of connection is made for every customer. Plans written afterwards follow it. Nothing in Power BI is changed.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapDelete("/connection-templates", DeleteTemplate).WithName("DeleteConnectionTemplate")
            .WithSummary("Removes a way of making connections that was written down. Connections made from it stay.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPut("/freshness", SetFreshness).WithName("SetFreshnessPromise")
            .WithSummary("Sets how old a customer's data may be. Freshness and whether the promise was kept are measured against it.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly);
        group.MapPut("/freshness/models", SetModelPromise).WithName("SetModelPromise")
            .WithSummary("Gives a semantic model, by name, its own freshness promise, leaves it out, or holds it to the fleet's promise again.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly);
        group.MapGet("/refresh", GetRefresh).WithName("GetFleetRefresh")
            .WithSummary("Refresh state across the fleet, and the semantic models that need a look.");
        group.MapGet("/access", GetAccess).WithName("GetFleetAccess")
            .WithSummary("The access most workspaces share, and the workspaces that differ from it.");

        return routes;
    }

    private static async Task<Ok<FleetConnectionsResponse>> GetConnections(FleetDbContext db, ConnectionUsageReader reader, CancellationToken cancellationToken)
    {
        var customers = await db.Customers.AsNoTracking().ToDictionaryAsync(x => x.Id, x => new CustomerRefResponse(x.Id, x.DisplayName), cancellationToken);
        var gateways = await db.Gateways.AsNoTracking().Where(x => x.RemovedAt == null).OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var gatewayNames = gateways.ToDictionary(x => x.Id, x => x.Name);
        var usage = await reader.ReadAsync(cancellationToken);

        // A connection several customers share is listed under the first; none of them counts as being without one.
        var rows = usage.Connections.Select(x => new FleetConnectionResponse(
            x.Connection.Id, x.Connection.Name, x.Connection.Type, x.Connection.Path, x.Connection.CredentialType,
            x.Connection.GatewayId is { } gatewayId ? gatewayNames.GetValueOrDefault(gatewayId) : null,
            x.CustomerIds.Count > 0 ? customers.GetValueOrDefault(x.CustomerIds[0]) : null, x.MatchedBy, x.UsedByModels)).ToList();

        var served = usage.Connections.SelectMany(x => x.CustomerIds).ToHashSet();

        return TypedResults.Ok(new FleetConnectionsResponse(
            [.. gateways.Select(x => new FleetGatewayResponse(x.Id, x.Name, x.Type, usage.Connections.Count(c => c.Connection.GatewayId == x.Id)))],
            rows,
            rows.Count(x => x.Customer is null),
            usage.Unseen.Count,
            usage.Unseen.Sum(x => x.Models),
            [.. usage.CustomersWithModelData.Where(x => !served.Contains(x)).Select(x => customers.GetValueOrDefault(x)).Where(x => x is not null).Select(x => x!)
                .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)]));
    }

    private static async Task<Results<Ok<BindingResponse>, ProblemHttpResult>> GetBinding(
        FleetDbContext db, Data.Changes.PlanFactsReader reader, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);
        return TypedResults.Ok(ToBinding(await reader.ReadAsync(connection, cancellationToken)));
    }

    private static async Task<Results<Ok<BindingResponse>, ValidationProblem, ProblemHttpResult>> SetBinding(
        SetBindingRequest request, FleetDbContext db, Data.Changes.PlanFactsReader reader, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

        // Only a way of making connections that the fleet actually has can be chosen.
        var facts = await reader.ReadAsync(connection, cancellationToken);
        var known = Core.Changes.ConnectionTemplates.For(facts).Select(x => x.NamePattern).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var errors = new Dictionary<string, string[]>();
        if (!string.IsNullOrWhiteSpace(request.ModelPattern) && !known.Contains(request.ModelPattern.Trim())) errors["modelPattern"] = ["Choose one of the kinds of connection listed."];
        if (!string.IsNullOrWhiteSpace(request.PaginatedPattern) && !known.Contains(request.PaginatedPattern.Trim())) errors["paginatedPattern"] = ["Choose one of the kinds of connection listed."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        connection.SetBindingRule(new Core.Connections.BindingRule(request.ModelPattern, request.PaginatedPattern));
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(ToBinding(facts with { Binding = connection.BindingRule }));
    }

    private static async Task<Results<Ok<EnvironmentsResponse>, ProblemHttpResult>> GetEnvironments(FleetDbContext db, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);
        return TypedResults.Ok(await EnvironmentsAsync(db, connection, cancellationToken));
    }

    private static async Task<Results<Ok<EnvironmentsResponse>, ValidationProblem, ProblemHttpResult>> SetEnvironments(
        SetEnvironmentOrderRequest request, FleetDbContext db, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

        var order = (request.Order ?? []).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();
        var known = (await EnvironmentsAsync(db, connection, cancellationToken)).Environments.Select(x => x.Name).ToList();
        var errors = new Dictionary<string, string[]>();
        if (order.Count > Core.Customers.EnvironmentOrder.MaximumEnvironments) errors["order"] = ["That is more environments than there can be."];
        else if (order.FirstOrDefault(x => !known.Contains(x, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            errors["order"] = [known.Count == 0
                ? "The naming rule names no environment, so there is no order to state."
                : $"There is no environment called {unknown}. The naming rule names {string.Join(", ", known)}."];
        }
        else if (order.Distinct(StringComparer.OrdinalIgnoreCase).Count() != order.Count) errors["order"] = ["Name each environment once."];

        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        connection.SetEnvironmentOrder(order);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(await EnvironmentsAsync(db, connection, cancellationToken));
    }

    /// <summary>The environments customers have a workspace in, in order, with how many customers each holds.</summary>
    private static async Task<EnvironmentsResponse> EnvironmentsAsync(FleetDbContext db, Core.Connections.Connection connection, CancellationToken cancellationToken)
    {
        var mains = await db.Workspaces.AsNoTracking()
            .Where(x => x.ConnectionId == connection.Id && x.RemovedAt == null && x.CustomerId != null && x.Environment != null)
            .Select(x => new { x.Environment, x.CustomerId }).ToListAsync(cancellationToken);

        return new EnvironmentsResponse(
            [.. Core.Customers.EnvironmentOrder.Sort(mains.Select(x => x.Environment), connection.EnvironmentOrder).Select(name => new EnvironmentResponse(
                name, mains.Where(x => string.Equals(x.Environment, name, StringComparison.OrdinalIgnoreCase)).Select(x => x.CustomerId).Distinct().Count()))],
            connection.EnvironmentOrder.Count > 0);
    }

    private static BindingResponse ToBinding(Core.Changes.PlanningFacts facts)
    {
        var templates = Core.Changes.ConnectionTemplates.For(facts);
        var choice = Core.Changes.BindingChoice.Resolve(templates, facts.Binding);
        return new BindingResponse(
            [.. templates.Select(x => new BindingOptionResponse(x.NamePattern, x.Type, x.Customers, x.ModelsUse))],
            new BindingChoiceResponse(choice.Models?.NamePattern, choice.ModelsDecided),
            new BindingChoiceResponse(choice.Paginated?.NamePattern, choice.PaginatedDecided));
    }

    private static async Task<Results<Ok<ConnectionTemplatesResponse>, ProblemHttpResult>> GetTemplates(
        FleetDbContext db, Data.Changes.PlanFactsReader reader, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);
        return TypedResults.Ok(ToTemplates(connection, await reader.ReadAsync(connection, cancellationToken)));
    }

    private static async Task<Results<Ok<ConnectionTemplatesResponse>, ValidationProblem, ProblemHttpResult>> SetTemplate(
        SetTemplateRequest request, FleetDbContext db, Data.Changes.PlanFactsReader reader, ILogger<ConnectionTemplatesResponse> logger, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);
        var facts = await reader.ReadAsync(connection, cancellationToken);

        var errors = new Dictionary<string, string[]>();
        var pattern = (request.NamePattern ?? "").Trim();
        if (pattern.Length == 0) errors["namePattern"] = ["Say what follows the workspace's name in the connection's name, for example -Warehouse."];
        else if (pattern.Length > Core.Connections.DeclaredTemplate.MaximumPatternLength) errors["namePattern"] = [$"Use at most {Core.Connections.DeclaredTemplate.MaximumPatternLength} characters."];

        var type = Core.Connections.DeclaredTemplate.Types.FirstOrDefault(x => string.Equals(x, request.Type?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (type is null) errors["type"] = [$"Choose one of {string.Join(", ", Core.Connections.DeclaredTemplate.Types)}. PBI-Ops cannot create other kinds of connection."];

        // Only a gateway in scope: nothing may be created anywhere else.
        if (request.GatewayId is not { } gatewayId || facts.Gateways.All(x => x.Id != gatewayId)) errors["gatewayId"] = ["Choose one of the gateways in scope."];

        var privacy = string.IsNullOrWhiteSpace(request.PrivacyLevel)
            ? Core.Connections.DeclaredTemplate.PrivacyLevels[0]
            : Core.Connections.DeclaredTemplate.PrivacyLevels.FirstOrDefault(x => string.Equals(x, request.PrivacyLevel.Trim(), StringComparison.OrdinalIgnoreCase));
        if (privacy is null) errors["privacyLevel"] = [$"Choose one of {string.Join(", ", Core.Connections.DeclaredTemplate.PrivacyLevels)}."];

        if (Core.Connections.DeclaredTemplate.PathProblem(type ?? "", request.PathTemplate) is { } problem) errors["pathTemplate"] = [problem];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        connection.SetTemplate(new Core.Connections.DeclaredTemplate(pattern, type!, request.GatewayId!.Value, request.PathTemplate!.Trim(), privacy!));
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("How {Pattern} connections are made was written down: {Type} on gateway {Gateway}.", pattern, type, facts.GatewayName(request.GatewayId));
        return TypedResults.Ok(ToTemplates(connection, await reader.ReadAsync(connection, cancellationToken)));
    }

    private static async Task<Results<Ok<ConnectionTemplatesResponse>, ProblemHttpResult>> DeleteTemplate(
        string? namePattern, FleetDbContext db, Data.Changes.PlanFactsReader reader, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);
        if (string.IsNullOrWhiteSpace(namePattern) || !connection.RemoveTemplate(namePattern.Trim()))
        {
            return TypedResults.Problem(title: "Nothing of that name was written down.", statusCode: StatusCodes.Status404NotFound);
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(ToTemplates(connection, await reader.ReadAsync(connection, cancellationToken)));
    }

    private static ConnectionTemplatesResponse ToTemplates(Core.Connections.Connection connection, Core.Changes.PlanningFacts facts)
    {
        var names = facts.Gateways.ToDictionary(x => x.Id, x => x.Name);
        var chosen = connection.Gateways.Select(x => x.GatewayId).ToHashSet();
        var usable = Core.Changes.ConnectionTemplates.For(facts);

        // A template whose gateway has left the scope is still shown, so it can be pointed at another or removed.
        var stranded = connection.Templates.Where(x => !names.ContainsKey(x.GatewayId))
            .Select(x => new TemplateResponse(x.NamePattern, x.Type, x.GatewayId, null, x.PathTemplate, x.PrivacyLevel, "Basic", 0, 0, true));

        return new ConnectionTemplatesResponse(
            [.. usable.Select(x => new TemplateResponse(
                x.NamePattern, x.Type, x.GatewayId, x.GatewayId is { } id ? names.GetValueOrDefault(id) : null, x.PathTemplate, x.PrivacyLevel, x.CredentialType,
                x.Customers, x.ModelsUse, x.Declared)).Concat(stranded)],
            [.. facts.Gateways.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(x => new TemplateGatewayResponse(
                x.Id, x.Name, connection.Gateways.FirstOrDefault(g => g.GatewayId == x.Id)?.Type ?? "", chosen.Contains(x.Id)))],
            Core.Connections.DeclaredTemplate.Types,
            Core.Connections.DeclaredTemplate.PrivacyLevels,
            (facts.NamingRule?.Prefixes.Select(x => x.Text).FirstOrDefault() ?? "") + "Contoso");
    }

    private static async Task<Results<Ok<FleetFreshnessResponse>, ValidationProblem>> SetFreshness(
        SetFreshnessRequest request, FleetDbContext db, FreshnessReader freshness, ILogger<FleetFreshnessResponse> logger, CancellationToken cancellationToken)
    {
        if (request.Hours is not { } hours || Core.Freshness.FreshnessPromise.Problem(hours) is { } problem)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["hours"] = [Core.Freshness.FreshnessPromise.Problem(request.Hours ?? 0)!],
            });
        }

        var connection = await db.Connections.SingleAsync(cancellationToken);
        if (connection.FreshnessHours != hours) logger.LogInformation("The freshness promise was changed from {Before} to {Hours} hours.", connection.FreshnessHours, hours);
        connection.PromiseFreshness(hours);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(await FreshnessOf(db, freshness, cancellationToken));
    }

    private static async Task<Results<Ok<FleetFreshnessResponse>, ValidationProblem>> SetModelPromise(
        SetModelPromiseRequest request, FleetDbContext db, FreshnessReader freshness, ILogger<FleetFreshnessResponse> logger, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is 0 or > Core.Freshness.ModelPromise.MaximumNameLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Say which semantic model, by its name."] });
        }

        var counted = request.Counted ?? true;
        if (counted && request.Hours is { } hours && Core.Freshness.FreshnessPromise.Problem(hours) is { } problem)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["hours"] = [problem] });
        }

        await freshness.SetModelPromiseAsync(name, counted ? request.Hours : null, counted, cancellationToken);
        logger.LogInformation("The freshness promise of the model {Name} was set to {Promise}.",
            name, !counted ? "not counted" : request.Hours is { } own ? $"{own} hours" : "the fleet's");
        return TypedResults.Ok(await FreshnessOf(db, freshness, cancellationToken));
    }

    private static async Task<FleetFreshnessResponse> FreshnessOf(FleetDbContext db, FreshnessReader freshness, CancellationToken cancellationToken)
    {
        var fleet = await freshness.FleetAsync(cancellationToken);
        var names = await db.Customers.AsNoTracking().ToDictionaryAsync(x => x.Id, x => new CustomerRefResponse(x.Id, x.DisplayName), cancellationToken);
        int Count(Core.Freshness.FreshnessStatus status) => fleet.Customers.Count(x => x.Status == status);
        static int Rank(Core.Freshness.FreshnessStatus status) => status switch
        {
            Core.Freshness.FreshnessStatus.Stale => 0,
            Core.Freshness.FreshnessStatus.Unknown => 1,
            _ => 2,
        };

        return new FleetFreshnessResponse(
            fleet.PromiseHours,
            Count(Core.Freshness.FreshnessStatus.Fresh), Count(Core.Freshness.FreshnessStatus.Stale),
            Count(Core.Freshness.FreshnessStatus.Unknown), Count(Core.Freshness.FreshnessStatus.NotApplicable),
            fleet.Record.Share is { } share ? Math.Round(share, 4) : null, fleet.Record.Looks,
            [.. fleet.Customers.Where(x => x.Status != Core.Freshness.FreshnessStatus.NotApplicable && names.ContainsKey(x.CustomerId))
                .OrderBy(x => Rank(x.Status)).ThenByDescending(x => x.AgeHours ?? double.MaxValue).ThenBy(x => names[x.CustomerId].Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => new CustomerFreshnessResponse(
                    names[x.CustomerId], FreshnessResponse.From(x),
                    fleet.ByCustomer.GetValueOrDefault(x.CustomerId)?.Share is { } kept ? Math.Round(kept, 4) : null))],
            [.. fleet.Models.Select(x => new ModelPromiseResponse(x.Name, x.Customers, x.MedianAgeHours, x.Hours, x.Counted))]);
    }

    private static async Task<Ok<FleetRefreshResponse>> GetRefresh(FleetDbContext db, FreshnessReader freshness, CancellationToken cancellationToken)
    {
        var customers = await db.Customers.AsNoTracking().ToDictionaryAsync(x => x.Id, x => new CustomerRefResponse(x.Id, x.DisplayName), cancellationToken);
        var workspaces = await db.Workspaces.AsNoTracking().Where(x => x.RemovedAt == null).ToDictionaryAsync(x => x.Id, cancellationToken);
        var models = await db.SemanticModels.AsNoTracking().Where(x => x.RemovedAt == null).ToListAsync(cancellationToken);
        models = [.. models.Where(x => workspaces.ContainsKey(x.WorkspaceId))];

        var last = await db.SyncRuns.AsNoTracking()
            .Where(x => x.Status == Core.Estate.SyncStatus.Succeeded || x.Status == Core.Estate.SyncStatus.PartlySucceeded)
            .OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(cancellationToken);
        var wasRead = last?.Steps.Any(x => x.Name == Core.Estate.SyncSteps.Refresh && x.Status == Core.Estate.StepStatus.Succeeded) ?? false;

        static bool Is(string? status, string value) => string.Equals(status, value, StringComparison.OrdinalIgnoreCase);

        // Whether a model refreshes is read from its refresh record. Power BI's "refreshable" flag is not
        // used: on real tenants it does not agree with the records.
        var issues = models
            .Select(x => (Model: x, Issue: Is(x.LastRefreshStatus, "Failed") ? "failed" : x.RefreshScheduleEnabled == false ? "schedule-off" : null))
            .Where(x => x.Issue is not null)
            .OrderBy(x => x.Issue == "failed" ? 0 : 1).ThenBy(x => x.Model.Name)
            .Take(500)
            .Select(x =>
            {
                var workspace = workspaces[x.Model.WorkspaceId];
                return new RefreshIssueResponse(
                    x.Model.Id, x.Model.Name, x.Issue!, workspace.CustomerId is { } id ? customers.GetValueOrDefault(id) : null, workspace.Name,
                    x.Model.LastRefreshStatus, x.Model.LastRefreshEndedAt ?? x.Model.LastRefreshStartedAt,
                    $"https://app.powerbi.com/groups/{workspace.Id}/datasets/{x.Model.Id}/details");
            }).ToList();

        var completed = models.Count(x => Is(x.LastRefreshStatus, "Completed"));
        var failed = models.Count(x => Is(x.LastRefreshStatus, "Failed"));
        var noRecord = models.Count(x => x.LastRefreshStatus is null);

        return TypedResults.Ok(new FleetRefreshResponse(
            models.Count, completed, failed, models.Count - completed - failed - noRecord, noRecord,
            models.Count(x => x.RefreshScheduleEnabled == false), wasRead, issues, await FreshnessOf(db, freshness, cancellationToken)));
    }

    private static async Task<Ok<FleetAccessResponse>> GetAccess(FleetDbContext db, CancellationToken cancellationToken)
    {
        var customers = await db.Customers.AsNoTracking().ToDictionaryAsync(x => x.Id, x => new CustomerRefResponse(x.Id, x.DisplayName), cancellationToken);
        var workspaces = await db.Workspaces.AsNoTracking().Where(x => x.RemovedAt == null).ToDictionaryAsync(x => x.Id, cancellationToken);
        var access = await db.WorkspaceAccess.AsNoTracking().ToListAsync(cancellationToken);

        var grants = workspaces.Keys.ToDictionary(
            id => id,
            id => (IReadOnlyList<Grant>)[.. access.Where(x => x.WorkspaceId == id).Select(x => new Grant(x.PrincipalId, x.DisplayName, x.Kind, x.Role))]);
        var baseline = AccessBaseline.Find(grants);

        static GrantResponse To(Grant grant) => new(grant.DisplayName, grant.Kind, grant.Role);

        return TypedResults.Ok(new FleetAccessResponse(
            workspaces.Count,
            [.. baseline.Usual.Select(x => new UsualGrantResponse(x.Grant.DisplayName, x.Grant.Kind, x.Grant.Role, x.Workspaces))],
            [.. baseline.Exceptions
                .Select(x => (Exception: x, Workspace: workspaces[x.WorkspaceId]))
                .OrderBy(x => x.Workspace.Name)
                .Select(x => new AccessExceptionResponse(
                    x.Workspace.Id, x.Workspace.Name, x.Workspace.CustomerId is { } id ? customers.GetValueOrDefault(id) : null,
                    [.. x.Exception.Extra.Select(To)], [.. x.Exception.Missing.Select(To)]))]));
    }
}
