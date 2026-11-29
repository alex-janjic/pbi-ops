using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PbiOps.Core.Operators;
using PbiOps.Data;
using PbiOps.Server.Auth;

namespace PbiOps.Server.Mcp;

/// <summary>
/// The MCP server: the way in for somebody's own AI. It is signed in to with an API key, like the host API it sits
/// under, and it holds no rule of its own: every tool calls what the host API and the Changes screen call.
/// </summary>
internal static class McpServices
{
    public const string Path = "/api/v1/mcp";

    private static readonly string Version =
        typeof(McpServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>Enums travel as their names, as they do in the API.</summary>
    internal static readonly JsonSerializerOptions Json = new(McpJsonUtilities.DefaultOptions)
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    /// <summary>On unless whoever runs the server turned it off: Mcp__Enabled=false.</summary>
    public static bool Enabled(IConfiguration configuration) => configuration.GetValue("Mcp:Enabled", true);

    public static IServiceCollection AddFleetMcp(this IServiceCollection services)
    {
        services.AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation { Name = "pbi-ops", Title = "PBI-Ops", Version = Version };
                options.ServerInstructions =
                    "PBI-Ops operates a fleet of Power BI workspaces, one set per customer. Everything is read from the last import; "
                    + "start_import reads Power BI again. A change to Power BI is always a plan: write_plan writes one down and changes nothing, "
                    + "and get_plan shows its steps and notes. Read those to the person before calling apply_plan, which asks them to confirm "
                    + "and cannot be confirmed on their behalf. Customers are named by their name or their ID.";
            })
            // A client of the newest protocol is served without a session; an older one gets a session, so it can be asked too.
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients)
            .AddAuthorizationFilters()
            .WithRequestFilters(filters => filters.AddCallToolFilter(Call))
            .WithTools<FleetTools>(Json)
            .WithTools<PlanTools>(Json);
        return services;
    }

    public static void MapFleetMcp(this WebApplication app) =>
        app.MapMcp(Path).RequireAuthorization(ApiKeyAuthentication.HostApi).ExcludeFromDescription();

    /// <summary>
    /// Around every tool call: the work is for the key's tenant and no other, and a call that can change something
    /// is written to the audit log, as a request to the API is.
    /// </summary>
    private static McpRequestHandler<CallToolRequestParams, CallToolResult> Call(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancellationToken) =>
        {
            if (context.Services is not { } services || !Guid.TryParse(context.User?.FindFirstValue(ApiKeyAuthentication.TenantClaim), out var tenant))
            {
                throw new McpException("Sign in with an API key.");
            }

            services.GetRequiredService<TenantContext>().Use(tenant);

            var tool = context.MatchedPrimitive as McpServerTool;
            var changes = tool is not null && tool.ProtocolTool.Annotations?.ReadOnlyHint != true;
            CallToolResult result;
            try
            {
                result = await next(context, cancellationToken);
            }
            catch (InputRequiredException)
            {
                // A question to the person is not yet an action; the call that carries the answer is.
                throw;
            }
            catch (McpException refused) when (refused is not McpProtocolException)
            {
                // A tool's own no, in its own words: an answer to the caller, not a fault of the server.
                result = new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = refused.Message }] };
            }
            catch (Exception) when (changes)
            {
                await AuditAsync(services, context.User!, tool!, StatusCodes.Status400BadRequest);
                throw;
            }

            if (changes) await AuditAsync(services, context.User!, tool!, result.IsError == true ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK);
            return result;
        };

    private static async Task AuditAsync(IServiceProvider services, ClaimsPrincipal user, McpServerTool tool, int status)
    {
        var action = "Mcp" + string.Concat(tool.ProtocolTool.Name.Split('_').Select(x => char.ToUpperInvariant(x[0]) + x[1..]));
        var actor = user.FindFirstValue(ClaimTypes.Email) ?? "anonymous";
        try
        {
            // Its own unit of work: the line is kept whatever the call did with its own.
            await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            db.AuditEvents.Add(AuditEvent.Create(
                services.GetRequiredService<TimeProvider>().GetUtcNow(), actor, action, tool.ProtocolTool.Description ?? "", "MCP", Path, status));
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger("PbiOps.Audit")
                .LogError(exception, "Could not write the audit line for {Action} by {Actor}.", action, actor);
        }
    }

    /// <summary>
    /// What an API handler answered, as a tool's answer: the value, or the handler's own sentence as the tool's error.
    /// </summary>
    public static T Value<T>(IResult result)
    {
        while (result is INestedHttpResult nested) result = nested.Result;
        return result switch
        {
            IValueHttpResult<T> { Value: { } value } => value,
            ValidationProblem invalid => throw new McpException(
                string.Join(" ", invalid.ProblemDetails.Errors.SelectMany(x => x.Value.Select(message => $"{x.Key}: {message}")))),
            ProblemHttpResult problem => throw new McpException(Sentence(problem.ProblemDetails.Title, problem.ProblemDetails.Detail)),
            _ => throw new McpException("PBI-Ops could not answer."),
        };
    }

    public static string Sentence(string? title, string? detail) => detail is null ? title ?? "" : $"{title} {detail}";
}
