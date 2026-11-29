using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.Data;
using PbiOps.PowerBi;
using PbiOps.Server.Changes;

namespace PbiOps.Server.Api;

/// <param name="Key">Which capability: "sign-in", "capacities" or "inventory".</param>
/// <param name="Detail">What the source answered, when there is something to say.</param>
public sealed record CapabilityResponse(string Key, CapabilityStatus Status, string? Detail);

public sealed record ScopedCapacityResponse(Guid Id, string Name, string Sku, string Region);

/// <param name="Mode">What the owner chose that PBI-Ops may do through this connection.</param>
/// <param name="EffectiveMode">What it may do in fact: the same, unless the server was started with a narrower Writes__Mode. The demo fleet can always be changed.</param>
/// <param name="ServerLimit">Why the effective mode is narrower than the chosen one, when it is.</param>
/// <param name="IsReady">True when every capability was checked and works.</param>
/// <param name="CheckedAt">When the capabilities were last checked.</param>
/// <param name="Account">The signed-in account whose rights a real connection uses.</param>
/// <param name="Scope">The capacities PBI-Ops may read. Empty until the operator chooses.</param>
public sealed record ConnectionResponse(
    Guid Id,
    ConnectionKind Kind,
    string DisplayName,
    string? Account,
    ConnectionMode Mode,
    bool IsReady,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CheckedAt,
    IReadOnlyList<CapabilityResponse> Capabilities,
    IReadOnlyList<ScopedCapacityResponse> Scope,
    ConnectionMode EffectiveMode = ConnectionMode.ReadOnly,
    string? ServerLimit = null,
    bool ReadsUsage = true);

/// <param name="Connection">The installation's connection, or null when nothing is connected.</param>
public sealed record ConnectionStateResponse(ConnectionResponse? Connection);

/// <param name="ClientSecret">Stored encrypted. It is never returned by the API.</param>
public sealed record ServicePrincipalRequest(string? TenantId, string? ClientId, string? ClientSecret);

/// <param name="Kind">Required. What to connect to.</param>
/// <param name="ServicePrincipal">For ServicePrincipal: the application to sign in as. Leave out to use the one in the server's configuration.</param>
/// <param name="Mode">What PBI-Ops may do through the connection. Leave out for ReadWrite: changes can then be applied, each by a plan. Not used when changing how to sign in.</param>
/// <param name="AddTenant">True to connect a further tenant beside the ones there are. Without it, connecting is refused once one exists.</param>
public sealed record CreateConnectionRequest(ConnectionKind? Kind, ServicePrincipalRequest? ServicePrincipal = null, ConnectionMode? Mode = null, bool? AddTenant = null);

/// <param name="Mode">Required. ReadOnly, ManagedOnly or ReadWrite.</param>
public sealed record SetModeRequest(ConnectionMode? Mode);

/// <param name="Read">True to read how often reports are opened from Power BI's activity log with each import.</param>
public sealed record SetUsageRequest(bool? Read);

/// <param name="Configured">True when the server's configuration names a service principal, so nothing needs to be typed or stored.</param>
/// <param name="ClientId">Its application (client) ID, to recognise it by.</param>
public sealed record ServicePrincipalMethodResponse(bool Configured, Guid? ClientId, Guid? TenantId);

/// <param name="Enabled">True when the server was told it runs with a managed or workload identity.</param>
public sealed record ManagedIdentityMethodResponse(bool Enabled, Guid? ClientId);

/// <summary>The ways this server could connect to a real tenant other than the Azure CLI.</summary>
public sealed record ConnectionMethodsResponse(ServicePrincipalMethodResponse ServicePrincipal, ManagedIdentityMethodResponse ManagedIdentity);

/// <param name="WorkspaceCount">How many workspaces sit on the capacity, when the source can say.</param>
/// <param name="InScope">True when the operator chose this capacity.</param>
public sealed record CapacityResponse(Guid Id, string Name, string Sku, string Region, string State, int? WorkspaceCount, bool InScope);

/// <param name="CapacityIds">Exactly the capacities PBI-Ops may read from now on. An empty list puts nothing in scope.</param>
public sealed record SetScopeRequest(IReadOnlyList<Guid>? CapacityIds);

/// <param name="Chosen">True when the owner put this gateway in scope by hand.</param>
/// <param name="InUse">True when a semantic model in scope reads through it, which puts it in scope without being chosen.</param>
/// <param name="CanCreate">False for a kind of gateway Power BI lets nobody create connections on from outside, such as a virtual network gateway.</param>
public sealed record GatewayChoiceResponse(Guid Id, string Name, string Type, bool Chosen, bool InUse, bool CanCreate);

/// <param name="GatewayIds">Exactly the gateways to put in scope by hand from now on. An empty list leaves only the ones in use.</param>
public sealed record SetGatewaysRequest(IReadOnlyList<Guid>? GatewayIds);

/// <param name="Available">True when the machine running the server has a usable Azure CLI sign-in.</param>
/// <param name="Account">Who is signed in there.</param>
/// <param name="Detail">Why it is not available.</param>
public sealed record AzureCliResponse(bool Available, string? Account, string? Detail);

public static class ConnectionEndpoints
{
    public static IEndpointRouteBuilder MapConnectionEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/connection")
            .WithTags("Connection")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetConnection)
            .WithName("GetConnection")
            .WithSummary("How this installation is connected to Power BI, if it is.");

        group.MapPost("/", CreateConnection)
            .WithName("CreateConnection")
            .WithSummary("Connects the installation and checks what the connection can read. Changes can be applied through it unless mode says otherwise.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/check", CheckConnection)
            .WithName("CheckConnection")
            .WithSummary("Checks again what the connection can read.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/", (Delegate)DeleteConnection)
            .WithName("DeleteConnection")
            .WithSummary("Disconnects the installation. Nothing in Power BI is touched.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly);

        group.MapPut("/mode", SetMode)
            .WithName("SetConnectionMode")
            .WithSummary("Chooses what PBI-Ops may do through the connection: only read, change only workspaces it created, or change what is in scope.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/usage", SetUsage)
            .WithName("SetConnectionUsage")
            .WithSummary("Chooses whether each import reads Power BI's activity log for how often reports are opened. Only counts are kept.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/sign-in", ChangeSignIn)
            .WithName("ChangeConnectionSignIn")
            .WithSummary("Signs in to the same tenant another way from now on, for example as a service principal, or with a new secret. Everything imported is kept.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapGet("/azure-cli", GetAzureCli)
            .WithName("GetAzureCliSignIn")
            .WithSummary("Whether the machine running the server has an Azure CLI sign-in that can be used to connect.");

        group.MapGet("/methods", GetMethods)
            .WithName("GetConnectionMethods")
            .WithSummary("Which ways of connecting without a person's sign-in this server was set up for. Asking contacts nobody.");

        group.MapPut("/scope", SetScope)
            .WithName("SetConnectionScope")
            .WithSummary("Chooses which capacities PBI-Ops may read. Capacities that are not chosen are never read or stored.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapGet("/gateways", GetGateways)
            .WithName("GetGateways")
            .WithSummary("The gateways the connection can see, read live, and which of them are in scope.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapPut("/gateways", SetGateways)
            .WithName("SetConnectionGateways")
            .WithSummary("Puts gateways in scope by hand, so connections can be created on a gateway that nothing uses yet. The connections on them are read with the next import.")
            .RequireAuthorization(Auth.AuthServices.OwnerOnly)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapGet("/capacities", GetCapacities)
            .WithName("GetCapacities")
            .WithSummary("The capacities the connection can see, read live.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        return routes;
    }

    private static async Task<Ok<ConnectionStateResponse>> GetConnection(FleetDbContext db, RealWrites writes, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(new ConnectionStateResponse(connection is null ? null : ToResponse(connection, writes)));
    }

    private static async Task<Ok<AzureCliResponse>> GetAzureCli(AzureCliSignIn azureCli, CancellationToken cancellationToken)
    {
        var status = await azureCli.DetectAsync(cancellationToken);
        return TypedResults.Ok(new AzureCliResponse(status.Available, status.Account, status.Detail));
    }

    private static Ok<ConnectionMethodsResponse> GetMethods(IdentityOptions identities) => TypedResults.Ok(new ConnectionMethodsResponse(
        new ServicePrincipalMethodResponse(identities.ServicePrincipal is not null, identities.ServicePrincipal?.ClientId, identities.ServicePrincipal?.TenantId),
        new ManagedIdentityMethodResponse(identities.ManagedIdentity, identities.ManagedIdentityClientId)));

    /// <summary>A connection as the request describes it, not yet checked or stored. Or why there is none.</summary>
    private static async Task<(Connection? Connection, ValidationProblem? Invalid, ProblemHttpResult? Refused)> BuildAsync(
        CreateConnectionRequest request, AzureCliSignIn azureCli, IdentityOptions identities, ConnectionSecrets secrets, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        Connection? connection;
        switch (request.Kind)
        {
            case ConnectionKind.Simulator:
                connection = Connection.CreateSimulator(now);
                break;

            case ConnectionKind.AzureCli:
                var signIn = await azureCli.DetectAsync(cancellationToken);
                if (!signIn.Available)
                {
                    return (null, null, TypedResults.Problem(
                        title: "No Azure CLI sign-in is available.", detail: signIn.Detail, statusCode: StatusCodes.Status400BadRequest));
                }

                connection = Connection.CreateAzureCli(signIn.TenantId, signIn.Account, now);
                break;

            case ConnectionKind.ServicePrincipal when request.ServicePrincipal is { } typed:
                var errors = new Dictionary<string, string[]>();
                if (!Guid.TryParse(typed.TenantId?.Trim(), out var tenantId)) errors["tenantId"] = ["Enter the directory (tenant) ID, a value like 11111111-2222-3333-4444-555555555555."];
                if (!Guid.TryParse(typed.ClientId?.Trim(), out var clientId)) errors["clientId"] = ["Enter the application (client) ID, a value like 11111111-2222-3333-4444-555555555555."];
                if (typed.ClientSecret is not { Length: > 0 and <= 1000 } secret) errors["clientSecret"] = ["Enter the client secret's value."];
                else if (Guid.TryParse(secret.Trim(), out _)) errors["clientSecret"] = ["That looks like the secret's ID. Enter its value, which is shown once when the secret is created."];
                if (errors.Count > 0) return (null, TypedResults.ValidationProblem(errors), null);

                connection = Connection.CreateServicePrincipal(tenantId, clientId, secrets.Protect(typed.ClientSecret!.Trim()), now);
                break;

            case ConnectionKind.ServicePrincipal:
                if (identities.ServicePrincipal is not { } configured)
                {
                    return (null, null, TypedResults.Problem(
                        title: "No service principal is configured on the server.",
                        detail: "Enter its tenant ID, client ID and secret, or set PowerBi__ServicePrincipal__TenantId, __ClientId and __ClientSecret on the server.",
                        statusCode: StatusCodes.Status400BadRequest));
                }

                // The secret stays in the server's configuration; only which principal it is gets written down.
                connection = Connection.CreateServicePrincipal(configured.TenantId, configured.ClientId, null, now);
                break;

            case ConnectionKind.ManagedIdentity:
                if (!identities.ManagedIdentity)
                {
                    return (null, null, TypedResults.Problem(
                        title: "Managed identity is not turned on for this server.",
                        detail: "Set PowerBi__ManagedIdentity__Enabled=true where the server runs with a managed or workload identity.",
                        statusCode: StatusCodes.Status400BadRequest));
                }

                connection = Connection.CreateManagedIdentity(identities.ManagedIdentityClientId, now);
                break;

            default:
                return (null, null, TypedResults.Problem(
                    title: "That kind of connection is not supported.", statusCode: StatusCodes.Status400BadRequest));
        }

        return (connection, null, null);
    }

    private static async Task<Results<Ok<ConnectionResponse>, ValidationProblem, ProblemHttpResult>> CreateConnection(
        CreateConnectionRequest request,
        HttpContext http,
        FleetDbContext db,
        IFleetReaderFactory readers,
        AzureCliSignIn azureCli,
        IdentityOptions identities,
        ConnectionSecrets secrets,
        RealWrites writes,
        TimeProvider time,
        ILogger<ConnectionResponse> logger,
        CancellationToken cancellationToken)
    {
        // A further tenant is added on purpose. Without saying so, a second connection is a mistake, as it always was.
        var existing = await db.Connections.IgnoreQueryFilters().AsNoTracking().ToListAsync(cancellationToken);
        if (existing.Count > 0 && request.AddTenant != true)
        {
            return TypedResults.Problem(
                title: "This installation is already connected.",
                detail: "Disconnect first to connect something else, or add it as a further tenant.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var (connection, invalid, refused) = await BuildAsync(request, azureCli, identities, secrets, time, cancellationToken);
        if (invalid is not null) return invalid;
        if (connection is null) return refused!;
        if (request.Mode is { } mode) connection.SetMode(mode);

        // A workspace belongs to one tenant. The same estate twice would be read twice and fight over every workspace in it.
        if (connection.Kind == ConnectionKind.Simulator && existing.Any(x => x.Kind == ConnectionKind.Simulator))
        {
            return TypedResults.Problem(
                title: "The demo fleet is connected already.",
                detail: $"It is the tenant \"{existing.First(x => x.Kind == ConnectionKind.Simulator).DisplayName}\".",
                statusCode: StatusCodes.Status409Conflict);
        }

        if (connection.TenantId is { } microsoftTenant && existing.FirstOrDefault(x => x.TenantId == microsoftTenant) is { } same)
        {
            return TypedResults.Problem(
                title: "This Microsoft tenant is connected already.",
                detail: $"It is the tenant \"{same.DisplayName}\". Put more capacities in its scope instead: a workspace can belong to one tenant only.",
                statusCode: StatusCodes.Status409Conflict);
        }

        using (var reader = readers.Create(connection))
        {
            connection.RecordCheck(await reader.CheckAsync(cancellationToken), time.GetUtcNow());
        }

        // An identity that cannot even sign in is a typing mistake or a missing assignment. Say so now, and store nothing.
        if (connection.Kind is ConnectionKind.ServicePrincipal or ConnectionKind.ManagedIdentity
            && connection.Capabilities.FirstOrDefault(x => x.Key == Capability.SignIn) is { Status: not CapabilityStatus.Ok } signInCheck)
        {
            return TypedResults.Problem(
                title: connection.Kind == ConnectionKind.ServicePrincipal ? "The service principal could not sign in." : "The managed identity could not sign in.",
                detail: signInCheck.Detail,
                statusCode: StatusCodes.Status400BadRequest);
        }

        // Two people connecting at the same moment must not both make the first tenant: who is first is decided under a lock.
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await db.Database.ExecuteSqlRawAsync("select pg_advisory_xact_lock(7311001)", cancellationToken);
            var now = await db.Connections.IgnoreQueryFilters().CountAsync(cancellationToken);
            if (now > 0 && request.AddTenant != true)
            {
                return TypedResults.Problem(
                    title: "This installation is already connected.",
                    detail: "Disconnect first to connect something else, or add it as a further tenant.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            // Tenants are told apart by name. A further real tenant gets a number until someone names it.
            if (now > 0 && connection.Kind != ConnectionKind.Simulator) connection.Rename($"{connection.DisplayName} {now + 1}");
            db.Connections.Add(connection);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // The browser works in the tenant it just connected.
        TenantEndpoints.Remember(http, connection.Id);

        logger.LogInformation("Connected: {Kind} ({DisplayName}), {Mode}.", connection.Kind, connection.DisplayName, connection.Mode);
        return TypedResults.Ok(ToResponse(connection, writes));
    }

    private static async Task<Results<Ok<ConnectionResponse>, ValidationProblem, ProblemHttpResult>> SetMode(
        SetModeRequest request, FleetDbContext db, RealWrites writes, ILogger<ConnectionResponse> logger, CancellationToken cancellationToken)
    {
        if (request.Mode is not { } mode)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["mode"] = ["Say what PBI-Ops may do: ReadOnly, ManagedOnly or ReadWrite."] });
        }

        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();
        if (connection.Kind == ConnectionKind.Simulator)
        {
            return TypedResults.Problem(
                title: "The demo fleet can always be changed.", detail: "It lives on this machine, so there is nothing to protect.", statusCode: StatusCodes.Status409Conflict);
        }

        var before = connection.Mode;
        connection.SetMode(mode);
        await db.SaveChangesAsync(cancellationToken);

        if (before != mode) logger.LogWarning("What PBI-Ops may do through the connection was changed from {Before} to {Mode}.", before, mode);
        return TypedResults.Ok(ToResponse(connection, writes));
    }

    private static async Task<Results<Ok<ConnectionResponse>, ValidationProblem, ProblemHttpResult>> SetUsage(
        SetUsageRequest request, FleetDbContext db, RealWrites writes, ILogger<ConnectionResponse> logger, CancellationToken cancellationToken)
    {
        if (request.Read is not { } read)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["read"] = ["Say true to read how often reports are opened, or false not to."] });
        }

        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        if (connection.ReadsUsage != read) logger.LogInformation("Reading the activity log was switched {State}.", read ? "on" : "off");
        connection.ReadUsage(read);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(ToResponse(connection, writes));
    }

    private static async Task<Results<Ok<ConnectionResponse>, ValidationProblem, ProblemHttpResult>> ChangeSignIn(
        CreateConnectionRequest request,
        FleetDbContext db,
        IFleetReaderFactory readers,
        AzureCliSignIn azureCli,
        IdentityOptions identities,
        ConnectionSecrets secrets,
        RealWrites writes,
        TimeProvider time,
        ILogger<ConnectionResponse> logger,
        CancellationToken cancellationToken)
    {
        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();
        if (connection.Kind == ConnectionKind.Simulator || request.Kind == ConnectionKind.Simulator)
        {
            return TypedResults.Problem(
                title: "The demo fleet and a real tenant are different estates.",
                detail: "Disconnect to connect the other.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var (signIn, invalid, refused) = await BuildAsync(request, azureCli, identities, secrets, time, cancellationToken);
        if (invalid is not null) return invalid;
        if (signIn is null) return refused!;

        // What was imported belongs to one tenant. Another tenant is another installation's worth of data, not a change of sign-in.
        if (connection.TenantId is { } tenant && signIn.TenantId is { } other && tenant != other)
        {
            return TypedResults.Problem(
                title: "That identity belongs to another tenant.",
                detail: "Everything imported here belongs to the tenant this installation is connected to. Disconnect to connect another tenant.",
                statusCode: StatusCodes.Status409Conflict);
        }

        IReadOnlyList<CapabilityResult> checks;
        using (var reader = readers.Create(signIn))
        {
            checks = await reader.CheckAsync(cancellationToken);
        }

        if (checks.FirstOrDefault(x => x.Key == Capability.SignIn) is { Status: not CapabilityStatus.Ok } signInCheck)
        {
            return TypedResults.Problem(
                title: "That identity could not sign in.", detail: signInCheck.Detail, statusCode: StatusCodes.Status400BadRequest);
        }

        // It must see everything this installation reads. That also shows it is the same tenant where the identity does not say.
        if (connection.Scope.Count > 0)
        {
            var visible = await ReadCapacities(signIn, readers, logger, cancellationToken);
            if (visible is null) return CapacitiesUnreadable();

            var unseen = connection.Scope.Where(x => visible.All(v => v.Id != x.CapacityId)).Select(x => x.Name).Order().ToList();
            if (unseen.Count > 0)
            {
                return TypedResults.Problem(
                    title: "That identity cannot see every capacity in scope.",
                    detail: $"It cannot see {string.Join(", ", unseen)}. Give it access there, or take {(unseen.Count == 1 ? "that capacity" : "those capacities")} out of scope first.",
                    statusCode: StatusCodes.Status409Conflict);
            }
        }

        var before = (connection.Kind, connection.Account);
        connection.SignInAs(signIn);
        connection.RecordCheck(checks, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        logger.LogWarning(
            "PBI-Ops now signs in as {Kind} ({Account}). It was {KindBefore} ({AccountBefore}).", connection.Kind, connection.Account, before.Kind, before.Account);
        return TypedResults.Ok(ToResponse(connection, writes));
    }

    private static async Task<Results<Ok<ConnectionResponse>, ProblemHttpResult>> CheckConnection(
        FleetDbContext db, IFleetReaderFactory readers, RealWrites writes, TimeProvider time, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        using (var reader = readers.Create(connection))
        {
            connection.RecordCheck(await reader.CheckAsync(cancellationToken), time.GetUtcNow());
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(ToResponse(connection, writes));
    }

    private static async Task<NoContent> DeleteConnection(
        HttpContext http, FleetDbContext db, ILogger<ConnectionResponse> logger, CancellationToken cancellationToken)
    {
        // Only the tenant being worked in is disconnected, with everything that belongs to it. The others stay.
        var removed = await db.Connections.ExecuteDeleteAsync(cancellationToken);
        TenantEndpoints.Forget(http);
        if (removed > 0) logger.LogInformation("Disconnected. Nothing in Power BI was touched.");
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<IReadOnlyList<CapacityResponse>>, ProblemHttpResult>> GetCapacities(
        FleetDbContext db, IFleetReaderFactory readers, ILogger<CapacityResponse> logger, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        var capacities = await ReadCapacities(connection, readers, logger, cancellationToken);
        if (capacities is null) return CapacitiesUnreadable();

        var chosen = connection.Scope.Select(x => x.CapacityId).ToHashSet();
        IReadOnlyList<CapacityResponse> response =
            [.. capacities.Select(x => new CapacityResponse(x.Id, x.Name, x.Sku, x.Region, x.State, x.WorkspaceCount, chosen.Contains(x.Id)))];
        return TypedResults.Ok(response);
    }

    private static async Task<Results<Ok<ConnectionResponse>, ValidationProblem, ProblemHttpResult>> SetScope(
        SetScopeRequest request,
        FleetDbContext db,
        IFleetReaderFactory readers,
        RealWrites writes,
        ILogger<CapacityResponse> logger,
        CancellationToken cancellationToken)
    {
        if (request.CapacityIds is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["capacityIds"] = ["Say which capacities to read."] });
        }

        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        // The scope is checked against what the connection can see right now, so a capacity that
        // was never visible, or a made-up ID, can never end up in scope.
        var visible = await ReadCapacities(connection, readers, logger, cancellationToken);
        if (visible is null) return CapacitiesUnreadable();

        var wanted = request.CapacityIds.Distinct().ToList();
        var unknown = wanted.Where(id => visible.All(x => x.Id != id)).ToList();
        if (unknown.Count > 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["capacityIds"] = [$"This connection cannot see {(unknown.Count == 1 ? "one of those capacities" : $"{unknown.Count} of those capacities")}."],
            });
        }

        connection.SetScope([.. visible.Where(x => wanted.Contains(x.Id))]);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Scope set to {Count} capacities: {Names}.", connection.Scope.Count, connection.Scope.Select(x => x.Name));
        return TypedResults.Ok(ToResponse(connection, writes));
    }

    private static async Task<Results<Ok<IReadOnlyList<GatewayChoiceResponse>>, ProblemHttpResult>> GetGateways(
        FleetDbContext db, IFleetReaderFactory readers, ILogger<GatewayChoiceResponse> logger, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        var visible = await ReadGateways(connection, readers, logger, cancellationToken);
        return visible is null ? GatewaysUnreadable() : TypedResults.Ok(await ToChoices(db, connection, visible, cancellationToken));
    }

    private static async Task<Results<Ok<IReadOnlyList<GatewayChoiceResponse>>, ValidationProblem, ProblemHttpResult>> SetGateways(
        SetGatewaysRequest request, FleetDbContext db, IFleetReaderFactory readers, ILogger<GatewayChoiceResponse> logger, CancellationToken cancellationToken)
    {
        if (request.GatewayIds is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["gatewayIds"] = ["Say which gateways to put in scope."] });
        }

        var connection = await db.Connections.SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        // Checked against what the connection can see right now, so a made-up ID can never end up in scope.
        var visible = await ReadGateways(connection, readers, logger, cancellationToken);
        if (visible is null) return GatewaysUnreadable();

        var wanted = request.GatewayIds.Distinct().ToList();
        var chosen = visible.Where(x => wanted.Contains(x.Id)).DistinctBy(x => x.Id).ToList();
        if (chosen.Count != wanted.Count)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["gatewayIds"] = ["This connection cannot see one of those gateways."] });
        }

        if (chosen.FirstOrDefault(x => !CanCreateOn(x)) is { } other)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["gatewayIds"] = [$"{other.Name} is a {other.Type} gateway. Power BI lets connections be created from outside on on-premises gateways only."],
            });
        }

        connection.SetGateways(chosen);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Gateways put in scope by hand: {Names}.", chosen.Select(x => x.Name));
        return TypedResults.Ok(await ToChoices(db, connection, visible, cancellationToken));
    }

    /// <summary>Power BI creates connections from outside on on-premises gateways only: not on a personal or a virtual network one.</summary>
    private static bool CanCreateOn(GatewayInfo gateway) =>
        !gateway.Type.Contains("Personal", StringComparison.OrdinalIgnoreCase) && !gateway.Type.Contains("Virtual", StringComparison.OrdinalIgnoreCase);

    private static async Task<IReadOnlyList<GatewayChoiceResponse>> ToChoices(
        FleetDbContext db, Connection connection, IReadOnlyList<GatewayInfo> visible, CancellationToken cancellationToken)
    {
        // In use: a semantic model in a workspace of this connection reads through it, as the import works it out.
        var used = (await db.ModelDatasources.AsNoTracking()
            .Where(x => x.GatewayId != null && db.SemanticModels.Any(m => m.Id == x.SemanticModelId && m.RemovedAt == null
                && db.Workspaces.Any(w => w.Id == m.WorkspaceId && w.ConnectionId == connection.Id && w.RemovedAt == null)))
            .Select(x => x.GatewayId!.Value).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var chosen = connection.Gateways.Select(x => x.GatewayId).ToHashSet();

        return [.. visible.DistinctBy(x => x.Id).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new GatewayChoiceResponse(x.Id, x.Name, x.Type, chosen.Contains(x.Id), used.Contains(x.Id), CanCreateOn(x)))];
    }

    /// <summary>Reads the gateways live. Null when the source could not be read; the reason is logged, not returned.</summary>
    private static async Task<IReadOnlyList<GatewayInfo>?> ReadGateways(
        Connection connection, IFleetReaderFactory readers, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = readers.Create(connection);
            return await reader.GetGatewaysAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not read the gateways through the connection.");
            return null;
        }
    }

    private static ProblemHttpResult GatewaysUnreadable() => TypedResults.Problem(
        title: "Could not read the gateways.",
        detail: "The connection did not answer, or its identity may not list gateways. Check the connection, then try again.",
        statusCode: StatusCodes.Status502BadGateway);

    /// <summary>Reads the capacities live. Null when the source could not be read; the reason is logged, not returned.</summary>
    private static async Task<IReadOnlyList<CapacityInfo>?> ReadCapacities(
        Connection connection, IFleetReaderFactory readers, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = readers.Create(connection);
            return await reader.GetCapacitiesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not read the capacities through the connection.");
            return null;
        }
    }

    private static ProblemHttpResult CapacitiesUnreadable() => TypedResults.Problem(
        title: "Could not read the capacities.",
        detail: "The connection did not answer. Check the connection, then try again.",
        statusCode: StatusCodes.Status502BadGateway);

    private static ProblemHttpResult NotConnected() => TypedResults.Problem(
        title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

    private static ConnectionResponse ToResponse(Connection connection, RealWrites writes)
    {
        var effective = connection.Kind == ConnectionKind.Simulator ? ConnectionMode.ReadWrite : writes.ModeFor(connection);
        var limit = connection.Kind == ConnectionKind.Simulator || effective == connection.Mode
            ? null
            : $"This server was started with Writes__Mode={writes.Ceiling}, which holds every connection to that.";
        return ToResponse(connection, effective, limit);
    }

    private static ConnectionResponse ToResponse(Connection connection, ConnectionMode effective, string? serverLimit) => new(
        connection.Id,
        connection.Kind,
        connection.DisplayName,
        connection.Account,
        connection.Mode,
        connection.IsReady,
        connection.CreatedAt,
        connection.CheckedAt,
        [.. connection.Capabilities.Select(x => new CapabilityResponse(x.Key, x.Status, x.Detail))],
        [.. connection.Scope.OrderBy(x => x.Name).Select(x => new ScopedCapacityResponse(x.CapacityId, x.Name, x.Sku, x.Region))],
        effective,
        serverLimit,
        connection.ReadsUsage);
}
