using System.ComponentModel;
using ModelContextProtocol.Server;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Hosting;
using PbiOps.Data;
using PbiOps.Data.Changes;
using PbiOps.Server.Api;
using PbiOps.Server.Changes;
using static PbiOps.Server.Mcp.McpServices;

namespace PbiOps.Server.Mcp;

/// <summary>What an AI can read. Any key may call these, and none of them asks anything of Power BI or changes it.</summary>
[McpServerToolType]
internal sealed class FleetTools
{
    [McpServerTool(Name = "get_status", Title = "Status", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Whether PBI-Ops is connected, when the fleet was last imported and how many customers it has.")]
    public static async Task<HostStatusResponse> GetStatus(FleetDbContext db, IHostActionsFactory actions, CancellationToken cancellationToken) =>
        Value<HostStatusResponse>(await HostApiEndpoints.GetStatus(db, actions, cancellationToken));

    [McpServerTool(Name = "list_customers", Title = "Customers", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Every customer with its health, workspaces, packs and how fresh its data is.")]
    public static async Task<List<HostCustomerResponse>> ListCustomers(
        FleetDbContext db, FindingsReader findings, FreshnessReader freshness, CancellationToken cancellationToken) =>
        Value<List<HostCustomerResponse>>(await HostApiEndpoints.GetCustomers(db, findings, freshness, cancellationToken));

    [McpServerTool(Name = "get_customer", Title = "Customer", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("One customer with its workspaces and reports.")]
    public static async Task<HostCustomerDetailResponse> GetCustomer(
        [Description("The customer's name, in any spelling, or its ID.")] string customer,
        FleetDbContext db, FindingsReader findings, FreshnessReader freshness, CancellationToken cancellationToken) =>
        Value<HostCustomerDetailResponse>(await HostApiEndpoints.GetCustomer(customer, db, findings, freshness, cancellationToken));

    [McpServerTool(Name = "list_findings", Title = "Findings", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("What is wrong in the fleet right now: the open findings, worst first, optionally for one customer.")]
    public static async Task<List<HostFindingResponse>> ListFindings(
        FleetDbContext db, FindingsReader findings, CancellationToken cancellationToken,
        [Description("One customer, by name or ID. Leave out for the whole fleet.")] string? customer = null) =>
        Value<List<HostFindingResponse>>(await HostApiEndpoints.GetFindings(customer, db, findings, cancellationToken));

    [McpServerTool(Name = "list_packs", Title = "Packs", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("The packs: sets of reports and models that only the customers given them should have.")]
    public static async Task<List<HostPackResponse>> ListPacks(FleetDbContext db, CancellationToken cancellationToken) =>
        Value<List<HostPackResponse>>(await HostApiEndpoints.GetPacks(db, cancellationToken));

    [McpServerTool(Name = "get_latest_import", Title = "Latest import", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("The most recent import of the fleet from Power BI and how far it has got.")]
    public static async Task<LatestSyncResponse> GetLatestImport(FleetDbContext db, CancellationToken cancellationToken) =>
        Value<LatestSyncResponse>(await SyncEndpoints.GetLatest(db, cancellationToken));

    [McpServerTool(Name = "list_releases", Title = "Releases", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("The uploaded releases of reports and models, newest first. A release is what a rollout publishes.")]
    public static async Task<ReleaseListResponse> ListReleases(
        FleetDbContext db, IConfiguration configuration, CancellationToken cancellationToken,
        [Description("Only the releases of the catalog item of this name.")] string? name = null,
        [Description("Only releases of this kind.")] CatalogKind? kind = null) =>
        Value<ReleaseListResponse>(await ReleaseEndpoints.GetReleases(name, kind, db, configuration, cancellationToken));

    [McpServerTool(Name = "get_release", Title = "Release", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("One release: what its file holds, what changed since the one before, and what was checked before a rollout.")]
    public static async Task<ReleaseDetailResponse> GetRelease(
        [Description("The release's ID.")] Guid releaseId,
        FleetDbContext db, ReleaseReviewService reviews, CancellationToken cancellationToken,
        [Description("The environment the checks are made for, by name, where customers live in more than one.")] string? environment = null) =>
        Value<ReleaseDetailResponse>(await ReleaseEndpoints.GetRelease(releaseId, null, environment, db, reviews, cancellationToken));

    [McpServerTool(Name = "list_plans", Title = "Plans", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Every plan, newest first, and whether this connection's estate can be changed at all.")]
    public static async Task<PlanListResponse> ListPlans(FleetDbContext db, IFleetWriterFactory writers, CancellationToken cancellationToken) =>
        Value<PlanListResponse>(await PlanEndpoints.GetPlans(db, writers, cancellationToken));

    [McpServerTool(Name = "get_plan", Title = "Plan", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("A plan with every step, its notes and how far it has got. This is what to read to a person before the plan is applied.")]
    public static async Task<PlanResponse> GetPlan(
        [Description("The plan's ID.")] Guid planId, FleetDbContext db, IFleetWriterFactory writers, CancellationToken cancellationToken) =>
        Value<PlanResponse>(await PlanEndpoints.GetPlan(planId, db, writers, cancellationToken));

    [McpServerTool(Name = "get_plan_options", Title = "Plan options", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("What a new customer would be given, worked out from how the fleet is set up: name prefixes, capacities, connections, access and packs. Read it before writing an onboarding plan.")]
    public static async Task<PlanOptionsResponse> GetPlanOptions(
        FleetDbContext db, PlanFactsReader reader, IFleetWriterFactory writers, CancellationToken cancellationToken) =>
        Value<PlanOptionsResponse>(await PlanEndpoints.GetOptions(db, reader, writers, cancellationToken));
}
