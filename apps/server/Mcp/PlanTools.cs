using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PbiOps.Core.Changes;
using PbiOps.Data;
using PbiOps.Data.Changes;
using PbiOps.Server.Alerts;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Server.Changes;
using static PbiOps.Server.Mcp.McpServices;

namespace PbiOps.Server.Mcp;

/// <param name="Applied">True when the plan was started.</param>
/// <param name="NotApplied">Why it was not started. The plan is kept as it was, and can be applied later.</param>
/// <param name="Plan">The plan as it is now.</param>
public sealed record McpApplyResponse(bool Applied, string? NotApplied, PlanResponse Plan);

/// <summary>
/// What an AI can do with a key that may manage. Writing a plan changes nothing. Applying one is the person's
/// decision: the tool asks them through the client, and takes no confirmation from whoever called it.
/// </summary>
[McpServerToolType]
[Authorize(Policy = ApiKeyAuthentication.HostManage)]
internal sealed class PlanTools
{
    private const string Confirm = "confirm";
    private const string Environment = "environment";

    [McpServerTool(Name = "start_import", Title = "Start an import", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Reads the fleet from Power BI again. It only reads; nothing in Power BI is changed. Follow it with get_latest_import.")]
    public static async Task<SyncRunResponse> StartImport(FleetDbContext db, SyncService imports, CancellationToken cancellationToken) =>
        Value<SyncRunResponse>(await HostApiEndpoints.StartImport(db, imports, cancellationToken));

    [McpServerTool(Name = "set_customer_packs", Title = "Set a customer's packs", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Says which packs a customer has, by pack name. The list replaces what the customer had. Nothing in Power BI is changed: a plan publishes what the packs add.")]
    public static async Task<HostCustomerPacksResponse> SetCustomerPacks(
        [Description("The customer's name, in any spelling. It need not be in Power BI yet.")] string customer,
        [Description("Every pack the customer has, by name. An empty list takes every pack away.")] IReadOnlyList<string> packs,
        FleetDbContext db, TimeProvider time, CancellationToken cancellationToken) =>
        Value<HostCustomerPacksResponse>(await HostApiEndpoints.SetCustomerPacks(customer, new SetCustomerPacksRequest(packs), db, time, cancellationToken));

    [McpServerTool(Name = "write_plan", Title = "Write a plan", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Writes a plan down, step by step. Nothing is changed: the plan is the preview, and it waits until a person applies it. "
        + "Kinds: Onboard a new customer, Offboard one, Rollout a release, Rebind reports and models to their connections, Repair findings, Rollback a rollout.")]
    public static async Task<PlanResponse> WritePlan(
        [Description("What the plan is for.")] PlanKind kind,
        McpServer server, RequestContext<CallToolRequestParams> context, ClaimsPrincipal user, FleetDbContext db, PlanFactsReader reader,
        IFleetWriterFactory writers, ReleaseReviewService reviews, FleetAlerts alerts, TimeProvider time, ILoggerFactory loggers, CancellationToken cancellationToken,
        [Description("By name or ID. For Offboard: the customer to remove. For Rollout, Repair and Rebind: one customer, or leave out for the whole fleet.")] string? customer = null,
        [Description("For Onboard: the new customer. Only name is always needed; get_plan_options says what the rest default to.")] OnboardPlanRequest? onboard = null,
        [Description("For Rollout: releaseId, and optionally target (CustomersWithIt, EveryCustomer, CustomersThatShouldHaveIt), firstWave, waveSize, pauseAfterFirstWave and environment.")] RolloutPlanRequest? rollout = null,
        [Description("For Repair: the finding rules to act on. Leave out for every kind that can be repaired.")] RepairPlanRequest? repair = null,
        [Description("For Rebind: whether paginated reports are pointed at their connection too.")] RebindPlanRequest? rebind = null,
        [Description("For Rollback: planId of the rollout to take back, and optionally fallbackReleaseId and removeAdded.")] RollbackPlanRequest? rollback = null)
    {
        Guid? customerId = null;
        if (!string.IsNullOrWhiteSpace(customer))
        {
            if (await HostApiEndpoints.Find(db, customer.Trim(), cancellationToken) is not { } found) throw new McpException("No such customer.");
            customerId = found.Id;
        }

        // A release goes to one environment at a time. Where there are several and none was named, the person chooses.
        if (kind == PlanKind.Rollout && string.IsNullOrWhiteSpace(rollout?.Environment))
        {
            if (Answer(context, Environment) is { } answer)
            {
                var chosen = answer.IsAccepted && answer.Content?.TryGetValue(Environment, out var value) is true && value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : null;
                if (chosen is null) throw new McpException("No environment was chosen, so no plan was written.");
                rollout = (rollout ?? new RolloutPlanRequest(null, null, null, null, null)) with { Environment = chosen };
            }
            else if (CanAsk(server) && await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken) is { } connection
                && await reader.ReadAsync(connection, cancellationToken) is { SeveralEnvironments: true } facts)
            {
                throw Ask(Environment, "Which environment does this release go to? A release goes to one environment at a time.", new()
                {
                    Properties = { [Environment] = new ElicitRequestParams.UntitledSingleSelectEnumSchema { Title = "Environment", Enum = [.. facts.Environments] } },
                    Required = [Environment],
                });
            }
        }

        var written = await PlanEndpoints.WriteAsync(
            new CreatePlanRequest(kind, onboard, customerId, rollout, repair, rebind, rollback),
            user.FindFirstValue(ClaimTypes.Email) ?? "unknown", db, reader, writers, reviews, alerts, time, loggers.CreateLogger<PlanTools>(), cancellationToken);
        if (written.Invalid is { } invalid) return Value<PlanResponse>(invalid);
        if (written.Problem is { } problem) return Value<PlanResponse>(problem);
        return written.Plan!;
    }

    [McpServerTool(Name = "apply_plan", Title = "Apply a plan", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true, UseStructuredContent = true)]
    [Description("Starts carrying out a plan that has been written. This changes Power BI. The person is asked to confirm in their client; "
        + "the confirmation cannot be given as an argument. Read the plan to them first with get_plan, then follow its progress with get_plan.")]
    public static async Task<McpApplyResponse> ApplyPlan(
        [Description("The plan's ID.")] Guid planId,
        McpServer server, RequestContext<CallToolRequestParams> context, FleetDbContext db, IFleetWriterFactory writers, PlanStarter starter,
        AlertOptions links, CancellationToken cancellationToken)
    {
        var plan = Value<PlanResponse>(await PlanEndpoints.GetPlan(planId, db, writers, cancellationToken));
        var page = links.LinkTo($"/changes/{planId}") is { } link ? $" on its page in PBI-Ops: {link}" : " on its page in PBI-Ops";

        // What would refuse the plan anyway is said before the person is asked anything.
        var refused = plan switch
        {
            { Locked: true } => Sentence("Applying changes is locked.", plan.LockReason),
            { Refusal: { } refusal } => Sentence("This plan stays locked.", refusal),
            { Approval: { Waiting: true } approval } => $"This plan waits for a second person. {approval.Why} Someone else on the team approves it{page}",
            { CanApply: false } => $"This plan cannot be started. It is {plan.Plan.Status.ToString().ToLowerInvariant()}.",
            { CredentialsFor: { Count: > 0 } names } =>
                $"This plan creates {(names.Count == 1 ? "a connection that needs" : $"{names.Count} connections that need")} a username and password: {string.Join(", ", names)}. "
                + $"A password is never sent through an AI client. Apply the plan{page}",
            _ => null,
        };
        if (refused is not null) return new McpApplyResponse(false, refused, plan);

        if (Answer(context, Confirm) is not { } answer)
        {
            if (!CanAsk(server))
            {
                return new McpApplyResponse(
                    false, $"This client cannot ask you to confirm, and a plan is applied only by a person who has read it. Apply it{page}", plan);
            }

            var customers = plan.Steps.Select(x => x.CustomerName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var message = $"Apply \"{plan.Plan.Title}\"? It has {Count(plan.Plan.Steps, "step")}"
                + (customers > 0 ? $" for {Count(customers, "customer")}" : "")
                + (plan.Destructive > 0 ? $", and {plan.Destructive} of them remove something" : "")
                + (plan.Real ? ". This changes Power BI." : ". This changes the demo fleet only.");

            // In a real estate the word to go is not enough: what the plan changes is typed by whoever applies it.
            throw plan.ConfirmationText is { } text
                ? Ask(Confirm, $"{message} Type \"{text}\" to go on.", new()
                {
                    Properties = { [Confirm] = new ElicitRequestParams.StringSchema { Title = "What this plan changes", Description = $"Type: {text}" } },
                    Required = [Confirm],
                })
                : Ask(Confirm, message, new()
                {
                    Properties = { [Confirm] = new ElicitRequestParams.BooleanSchema { Title = "Apply this plan", Default = false } },
                    Required = [Confirm],
                });
        }

        if (!answer.IsAccepted || answer.Content?.TryGetValue(Confirm, out var given) is not true || given.ValueKind == JsonValueKind.False)
        {
            return new McpApplyResponse(false, "You did not confirm, so nothing was changed. The plan is kept as it was.", plan);
        }

        // The typed text is compared where every plan is started, so a wrong answer is refused like anywhere else.
        var started = await starter.StartAsync(
            planId, new ApplyPlanRequest(null, given.ValueKind == JsonValueKind.String ? given.GetString() : null), start: true, cancellationToken);
        return started.Started
            ? new McpApplyResponse(true, null, await PlanEndpoints.ToResponse(db, started.Plan!, started.Connection!, writers, cancellationToken))
            : new McpApplyResponse(false, Sentence(started.Title, started.Detail), plan);
    }

    private static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";

    /// <summary>True when the person at the client can be asked something while a tool runs.</summary>
    private static bool CanAsk(McpServer server) =>
        server.IsMrtrSupported && server.ClientCapabilities?.Elicitation is { } elicitation && (elicitation.Form is not null || elicitation.Url is null);

    /// <summary>The person's answer to a question this tool asked, when this call carries one.</summary>
    private static ElicitResult? Answer(RequestContext<CallToolRequestParams> context, string question) =>
        context.Params?.InputResponses?.TryGetValue(question, out var response) is true ? response.Deserialize(InputResponse.ElicitResultJsonTypeInfo) : null;

    /// <summary>Asks the person a question. The client shows it and calls the tool again with the answer.</summary>
    private static InputRequiredException Ask(string question, string message, ElicitRequestParams.RequestSchema schema) => new(
        new Dictionary<string, InputRequest>
        {
            [question] = InputRequest.ForElicitation(new ElicitRequestParams { Message = message, RequestedSchema = schema }),
        },
        requestState: question);
}
