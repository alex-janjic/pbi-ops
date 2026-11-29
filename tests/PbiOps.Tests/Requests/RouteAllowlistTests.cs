using System.Text;
using PbiOps.Core.Requests;
using PbiOps.PowerBi.Http;

namespace PbiOps.Tests.Requests;

/// <summary>
/// The allow-list is the boundary between PBI-Ops and a real tenant. These
/// tables are its specification: what may be sent, and a long list of what
/// may not, including every write the previous tool performed.
/// </summary>
public sealed class RouteAllowlistTests
{
    internal const string InScope = "11111111-1111-1111-1111-111111111111";
    internal const string OutOfScope = "99999999-9999-9999-9999-999999999999";
    internal const string WorkspaceA = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    internal const string WorkspaceB = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
    internal const string Other = "cccccccc-cccc-cccc-cccc-cccccccccccc";
    private const string NoCapacity = "00000000-0000-0000-0000-000000000000";
    private const string Pbi = "https://api.powerbi.com/v1.0/myorg";
    private const string Fabric = "https://api.fabric.microsoft.com/v1";

    internal static readonly ReadScope Scope = new([Guid.Parse(InScope)], [Guid.Parse(WorkspaceA), Guid.Parse(WorkspaceB)]);

    private static RouteDecision Evaluate(string method, string url, string? body = null) =>
        RouteAllowlist.Evaluate(new HttpMethod(method), new Uri(url), body is null ? default : Encoding.UTF8.GetBytes(body), Scope);

    private static string ScanBody(params string[] ids) => $$"""{"workspaces":[{{string.Join(',', ids.Select(i => $"\"{i}\""))}}]}""";

    /* -------------------------------- Allowed -------------------------------- */

    [Theory]
    [InlineData("GET", Pbi + "/capacities", "capacities")]
    [InlineData("GET", Pbi + "/admin/groups?$top=5000&$filter=capacityId eq '" + InScope + "'", "admin/groups")]
    [InlineData("GET", Pbi + "/admin/groups?$top=100&$skip=100&$filter=capacityId eq '" + InScope + "' and state eq 'Active'&$expand=reports,datasets,users", "admin/groups")]
    [InlineData("GET", Pbi + "/admin/groups?%24top=500&%24filter=capacityId%20eq%20%27" + InScope + "%27&%24expand=reports", "admin/groups")]
    [InlineData("GET", Pbi + "/admin/groups?$top=1&$filter=capacityId eq '" + NoCapacity + "'", RouteAllowlist.GroupsProbe)]
    [InlineData("GET", Pbi + "/admin/capacities/" + InScope + "/refreshables", "admin/capacities/{id}/refreshables")]
    [InlineData("GET", Pbi + "/admin/capacities/" + InScope + "/refreshables?$top=500&$expand=capacity,group", "admin/capacities/{id}/refreshables")]
    [InlineData("GET", Pbi + "/admin/workspaces/scanStatus/" + Other, "admin/workspaces/scanStatus/{id}")]
    [InlineData("GET", Pbi + "/admin/workspaces/scanResult/" + Other, "admin/workspaces/scanResult/{id}")]
    [InlineData("GET", Fabric + "/gateways", "fabric/gateways")]
    [InlineData("GET", Fabric + "/connections?continuationToken=abc123", "fabric/connections")]
    [InlineData("GET", "https://API.PowerBI.com/v1.0/MyOrg/Capacities", "capacities")]
    public void A_listed_read_is_allowed_and_named(string method, string url, string route)
    {
        var decision = Evaluate(method, url);

        decision.Reason.ShouldBeNull();
        decision.Allowed.ShouldBeTrue();
        decision.Route.ShouldBe(route);
    }

    private const string Day = "startDateTime='2026-11-23T00:00:00.000Z'&endDateTime='2026-11-23T23:59:59.999Z'";
    private const string Views = "&$filter=Activity eq 'viewreport'";

    [Theory]
    [InlineData(Pbi + "/admin/activityevents?" + Day + Views)]
    [InlineData(Pbi + "/admin/activityevents?startDateTime=%272026-11-23T08%3A00%3A00Z%27&endDateTime=%272026-11-23T09%3A00%3A00Z%27&%24filter=Activity%20eq%20%27viewreport%27")]
    [InlineData(Pbi + "/admin/activityevents?continuationToken='%2BRID%3A~abc%3D%3D'")]
    [InlineData(Pbi + "/admin/activityevents?continuationToken=%2BRID%3A~abc%3D%3D")]
    public void The_activity_log_is_allowed_one_day_of_opened_reports_at_a_time(string url)
    {
        var decision = Evaluate("GET", url);

        decision.Reason.ShouldBeNull();
        decision.Route.ShouldBe(RouteAllowlist.ActivityEvents);
    }

    [Theory]
    // No filter: every activity in the tenant, from edits to exports
    [InlineData("?" + Day)]
    [InlineData("?startDateTime='2026-01-01T00:00:00'&endDateTime='2026-01-01T23:59:59'")]
    // Another filter, or more than the one
    [InlineData("?" + Day + "&$filter=Activity eq 'exportreport'")]
    [InlineData("?" + Day + "&$filter=Activity eq 'viewreport' and UserId eq 'someone@example.com'")]
    [InlineData("?" + Day + "&$filter=UserId eq 'someone@example.com'")]
    // More than a day, a day the wrong way round, a time that is not UTC or not quoted
    [InlineData("?startDateTime='2026-11-22T00:00:00.000Z'&endDateTime='2026-11-23T23:59:59.999Z'" + Views)]
    [InlineData("?startDateTime='2026-11-23T12:00:00.000Z'&endDateTime='2026-11-23T11:00:00.000Z'" + Views)]
    [InlineData("?startDateTime='2026-11-23T00:00:00.000+01:00'&endDateTime='2026-11-23T23:59:59.999Z'" + Views)]
    [InlineData("?startDateTime=2026-11-23T00:00:00.000Z&endDateTime=2026-11-23T23:59:59.999Z" + Views)]
    [InlineData("?endDateTime='2026-11-23T23:59:59.999Z'" + Views)]
    // Something riding along with a continuation, or an empty one
    [InlineData("?continuationToken=abc&" + Day + Views)]
    [InlineData("?continuationToken=abc&$filter=Activity eq 'viewreport'")]
    [InlineData("?continuationToken=")]
    [InlineData("?continuationToken=''")]
    [InlineData("?" + Day + Views + "&$top=100")]
    public void The_activity_log_is_refused_for_anything_more(string query)
    {
        var decision = Evaluate("GET", Pbi + "/admin/activityevents" + query);

        decision.Allowed.ShouldBeFalse();
        decision.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void A_reports_file_is_allowed_only_from_a_workspace_in_scope_and_only_as_it_is()
    {
        Evaluate("GET", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/Export").Route.ShouldBe(RouteAllowlist.ReportDefinition);

        // Out of scope, with its model and data asked for, or anything but a read: refused.
        Evaluate("GET", Pbi + "/groups/" + OutOfScope + "/reports/" + Other + "/Export").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/Export?downloadType=IncludeModel").Allowed.ShouldBeFalse();
        Evaluate("POST", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/Export", "{}").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/ExportTo").Allowed.ShouldBeFalse();
    }

    [Fact]
    public void A_persons_subscriptions_are_read_by_their_id_and_nothing_else()
    {
        Evaluate("GET", Pbi + "/admin/users/" + Other + "/subscriptions").Route.ShouldBe(RouteAllowlist.UserSubscriptions);
        Evaluate("GET", Pbi + "/admin/users/" + Other + "/subscriptions?continuationToken=abc%3D%3D").Route.ShouldBe(RouteAllowlist.UserSubscriptions);

        // An email address never travels in the address; only reading is allowed, and only the next page may be asked for.
        Evaluate("GET", Pbi + "/admin/users/someone@example.com/subscriptions").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/admin/users/" + NoCapacity + "/subscriptions").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/admin/users/" + Other + "/subscriptions?$top=100").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/admin/users/" + Other + "/subscriptions?continuationToken=").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/admin/users/" + Other + "/subscriptions?continuationToken=a&$skip=1").Allowed.ShouldBeFalse();
        Evaluate("POST", Pbi + "/admin/users/" + Other + "/subscriptions", "{}").Allowed.ShouldBeFalse();
        Evaluate("DELETE", Pbi + "/admin/users/" + Other + "/subscriptions").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/admin/reports/" + Other + "/subscriptions").Allowed.ShouldBeFalse();
        Evaluate("GET", Pbi + "/admin/users/" + Other + "/subscriptions/" + Other).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void The_activity_log_cannot_be_written_to() =>
        Evaluate("POST", Pbi + "/admin/activityevents?" + Day + Views, "{}").Allowed.ShouldBeFalse();

    [Theory]
    [InlineData("")]
    [InlineData("?lineage=true&datasourceDetails=true")]
    [InlineData("?lineage=true&datasourceDetails=true&getArtifactUsers=true&datasetSchema=false&datasetExpressions=false")]
    public void The_scanner_is_allowed_for_workspaces_in_scope(string query)
    {
        var decision = Evaluate("POST", Pbi + "/admin/workspaces/getInfo" + query, ScanBody(WorkspaceA, WorkspaceB));

        decision.Reason.ShouldBeNull();
        decision.Route.ShouldBe("admin/workspaces/getInfo");
    }

    /* ------------------------- Refused: every known write ------------------------- */

    public static TheoryData<string, string> KnownWrites => new()
    {
        // Workspaces
        { "POST", Pbi + "/groups" },
        { "POST", Pbi + "/groups?workspaceV2=true" },
        { "DELETE", Pbi + "/groups/" + WorkspaceA },
        { "PATCH", Pbi + "/groups/" + WorkspaceA },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/AssignToCapacity" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/users" },
        { "PUT", Pbi + "/groups/" + WorkspaceA + "/users" },
        { "DELETE", Pbi + "/groups/" + WorkspaceA + "/users/someone@example.com" },
        { "PATCH", Pbi + "/admin/groups/" + WorkspaceA },
        { "POST", Pbi + "/admin/groups/" + WorkspaceA + "/users" },
        { "POST", Pbi + "/admin/groups/" + WorkspaceA + "/restore" },
        { "POST", Pbi + "/admin/capacities/AssignWorkspaces" },
        { "POST", Pbi + "/admin/capacities/UnassignWorkspaces" },
        // Reports and imports
        { "POST", Pbi + "/groups/" + WorkspaceA + "/imports?datasetDisplayName=report.pbix&nameConflict=Overwrite" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/imports/createTemporaryUploadLocation" },
        { "DELETE", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/Clone" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/Rebind" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/UpdateReportContent" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/Default.UpdateDatasources" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/GenerateToken" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/ExportTo" },
        { "POST", Pbi + "/GenerateToken" },
        // Semantic models
        { "DELETE", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/Default.UpdateDatasources" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/Default.UpdateParameters" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/Default.BindToGateway" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/Default.TakeOver" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/Default.SetAllConnections" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/refreshes" },
        { "DELETE", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/refreshes/" + Other },
        { "PATCH", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/refreshSchedule" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/executeQueries" },
        { "POST", Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/users" },
        // Gateways and connections
        { "POST", Pbi + "/gateways/" + Other + "/datasources" },
        { "PATCH", Pbi + "/gateways/" + Other + "/datasources/" + Other },
        { "DELETE", Pbi + "/gateways/" + Other + "/datasources/" + Other },
        { "POST", Pbi + "/gateways/" + Other + "/datasources/" + Other + "/users" },
        { "DELETE", Pbi + "/gateways/" + Other + "/datasources/" + Other + "/users/someone@example.com" },
        { "POST", Fabric + "/connections" },
        { "PATCH", Fabric + "/connections/" + Other },
        { "DELETE", Fabric + "/connections/" + Other },
        { "POST", Fabric + "/connections/" + Other + "/roleAssignments" },
        { "DELETE", Fabric + "/gateways/" + Other },
        // Fabric items and tenant settings
        { "POST", Fabric + "/workspaces" },
        { "DELETE", Fabric + "/workspaces/" + WorkspaceA },
        { "POST", Fabric + "/workspaces/" + WorkspaceA + "/assignToCapacity" },
        { "POST", Fabric + "/workspaces/" + WorkspaceA + "/items" },
        { "POST", Fabric + "/workspaces/" + WorkspaceA + "/items/" + Other + "/updateDefinition" },
        { "POST", Fabric + "/workspaces/" + WorkspaceA + "/items/" + Other + "/getDefinition" },
        { "POST", Fabric + "/admin/tenantsettings/SomeSetting/update" },
        // The allowed paths, with a verb that would change something
        { "POST", Pbi + "/capacities" },
        { "DELETE", Pbi + "/capacities" },
        { "PUT", Pbi + "/admin/groups?$top=1&$filter=capacityId eq '" + InScope + "'" },
        { "DELETE", Pbi + "/admin/groups?$top=1&$filter=capacityId eq '" + InScope + "'" },
        { "PATCH", Pbi + "/admin/capacities/" + InScope + "/refreshables" },
        { "DELETE", Pbi + "/admin/workspaces/scanResult/" + Other },
        { "POST", Fabric + "/gateways" },
        { "PUT", Pbi + "/admin/workspaces/getInfo" },
    };

    [Theory]
    [MemberData(nameof(KnownWrites))]
    public void Every_known_write_is_refused(string method, string url)
    {
        var decision = Evaluate(method, url, method is "POST" or "PUT" or "PATCH" ? ScanBody(WorkspaceA) : null);

        decision.Allowed.ShouldBeFalse();
        decision.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    /* ---------------------- Refused: reads that are not listed ---------------------- */

    [Theory]
    // Downloads that load the capacity or copy content out of the tenant
    [InlineData(Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/Export?downloadType=IncludeModel")]
    [InlineData(Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "/exports/abc/file")]
    [InlineData(Pbi + "/admin/dataflows/" + Other + "/export")]
    // Personal data PBI-Ops has no use for
    [InlineData(Pbi + "/admin/users/someone@example.com/artifactAccess")]
    // Reads that simply are not on the list
    [InlineData(Pbi + "/groups")]
    [InlineData(Pbi + "/groups/" + WorkspaceA + "/reports")]
    [InlineData(Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/refreshes")]
    [InlineData(Pbi + "/groups/" + WorkspaceA + "/datasets/" + Other + "/datasources")]
    [InlineData(Pbi + "/gateways")]
    [InlineData(Pbi + "/gateways/" + Other + "/datasources")]
    [InlineData(Pbi + "/admin/capacities")]
    [InlineData(Pbi + "/admin/groups/" + WorkspaceA + "/users")]
    [InlineData(Pbi + "/admin/datasets")]
    [InlineData(Pbi + "/admin/tenantKeys")]
    [InlineData(Fabric + "/workspaces")]
    [InlineData(Fabric + "/admin/tenantsettings")]
    [InlineData("https://api.powerbi.com/")]
    [InlineData("https://api.powerbi.com/v1.0/myorg")]
    [InlineData("https://api.powerbi.com/v2.0/myorg/capacities")]
    [InlineData("https://api.powerbi.com/v1.0/otherorg/capacities")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/capacities/extra")]
    public void A_read_that_is_not_listed_is_refused(string url) =>
        Evaluate("GET", url).Allowed.ShouldBeFalse();

    /* ------------------------ Refused: scope and parameters ------------------------ */

    [Theory]
    // Inventory must name one capacity, in scope
    [InlineData(Pbi + "/admin/groups")]
    [InlineData(Pbi + "/admin/groups?$top=5000")]
    [InlineData(Pbi + "/admin/groups?$filter=capacityId eq '" + InScope + "'")]
    [InlineData(Pbi + "/admin/groups?$top=5000&$filter=capacityId eq '" + OutOfScope + "'")]
    [InlineData(Pbi + "/admin/groups?$top=1&$filter=capacityId eq '" + OutOfScope + "'")]
    [InlineData(Pbi + "/admin/groups?$top=2&$filter=capacityId eq '" + NoCapacity + "'")]
    [InlineData(Pbi + "/admin/groups?$top=1&$filter=capacityId eq '" + NoCapacity + "'&$expand=reports")]
    [InlineData(Pbi + "/admin/groups?$top=1&$skip=1&$filter=capacityId eq '" + NoCapacity + "'")]
    [InlineData(Pbi + "/admin/groups?$top=1&$filter=capacityId eq '" + OutOfScope + "'&$expand=reports")]
    [InlineData(Pbi + "/admin/groups?$top=1&$skip=5&$filter=capacityId eq '" + OutOfScope + "'")]
    // The filter is a fixed shape, not free text
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=capacityId eq '" + InScope + "' or capacityId eq '" + OutOfScope + "'")]
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=capacityId ne '" + InScope + "'")]
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=name eq 'x'")]
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=capacityId eq '" + InScope + "' and state eq 'Deleted'")]
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=capacityId eq '" + InScope + "'&$filter=name eq 'x'")]
    // Only the listed expansions and parameters
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=capacityId eq '" + InScope + "'&$expand=dataflows")]
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=capacityId eq '" + InScope + "'&$expand=reports,reports")]
    [InlineData(Pbi + "/admin/groups?$top=10&$filter=capacityId eq '" + InScope + "'&$select=id")]
    [InlineData(Pbi + "/admin/groups?$top=0&$filter=capacityId eq '" + InScope + "'")]
    [InlineData(Pbi + "/admin/groups?$top=5001&$filter=capacityId eq '" + InScope + "'")]
    [InlineData(Pbi + "/admin/groups?$top=10&$skip=-1&$filter=capacityId eq '" + InScope + "'")]
    [InlineData(Pbi + "/capacities?$expand=tenantKey")]
    // Refresh data only for a capacity in scope
    [InlineData(Pbi + "/admin/capacities/" + OutOfScope + "/refreshables")]
    [InlineData(Pbi + "/admin/capacities/" + InScope + "/refreshables?$expand=dataset")]
    [InlineData(Pbi + "/admin/capacities/not-a-guid/refreshables")]
    [InlineData(Fabric + "/connections?includeCredentials=true")]
    public void A_listed_read_outside_its_rules_is_refused(string url) =>
        Evaluate("GET", url).Allowed.ShouldBeFalse();

    /* --------------------------- Refused: scanner abuse --------------------------- */

    [Theory]
    [InlineData("", "{\"workspaces\":[\"" + Other + "\"]}")]
    [InlineData("", "{\"workspaces\":[\"" + WorkspaceA + "\",\"" + Other + "\"]}")]
    [InlineData("", "{\"workspaces\":[\"" + WorkspaceA + "\",\"" + WorkspaceA + "\"]}")]
    [InlineData("", "{\"workspaces\":[]}")]
    [InlineData("", "{\"workspaces\":\"" + WorkspaceA + "\"}")]
    [InlineData("", "{\"workspaces\":[42]}")]
    [InlineData("", "{\"workspaces\":[\"" + WorkspaceA + "\"],\"extra\":true}")]
    [InlineData("", "[\"" + WorkspaceA + "\"]")]
    [InlineData("", "not json")]
    [InlineData("", null)]
    [InlineData("?datasetSchema=true", "{\"workspaces\":[\"" + WorkspaceA + "\"]}")]
    [InlineData("?datasetExpressions=true", "{\"workspaces\":[\"" + WorkspaceA + "\"]}")]
    [InlineData("?lineage=yes", "{\"workspaces\":[\"" + WorkspaceA + "\"]}")]
    [InlineData("?somethingElse=true", "{\"workspaces\":[\"" + WorkspaceA + "\"]}")]
    public void A_scan_outside_its_rules_is_refused(string query, string? body) =>
        Evaluate("POST", Pbi + "/admin/workspaces/getInfo" + query, body).Allowed.ShouldBeFalse();

    [Fact]
    public void A_scan_of_more_than_a_hundred_workspaces_is_refused()
    {
        var ids = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToList();
        var scope = new ReadScope([], ids);
        var body = Encoding.UTF8.GetBytes(ScanBody([.. ids.Select(x => x.ToString())]));
        var uri = new Uri(Pbi + "/admin/workspaces/getInfo");

        RouteAllowlist.Evaluate(HttpMethod.Post, uri, body, scope).Allowed.ShouldBeFalse();
        RouteAllowlist.Evaluate(HttpMethod.Post, uri, Encoding.UTF8.GetBytes(ScanBody([.. ids.Take(100).Select(x => x.ToString())])), scope)
            .Allowed.ShouldBeTrue();
    }

    [Fact]
    public void A_get_with_a_body_is_refused() =>
        Evaluate("GET", Pbi + "/capacities", "{}").Allowed.ShouldBeFalse();

    /* ------------------------- Refused: addresses that lie ------------------------- */

    [Theory]
    [InlineData("http://api.powerbi.com/v1.0/myorg/capacities")]
    [InlineData("https://api.powerbi.com:8443/v1.0/myorg/capacities")]
    [InlineData("https://user:secret@api.powerbi.com/v1.0/myorg/capacities")]
    [InlineData("https://api.powerbi.com.evil.test/v1.0/myorg/capacities")]
    [InlineData("https://evil.test/api.powerbi.com/v1.0/myorg/capacities")]
    [InlineData("https://xapi.powerbi.com/v1.0/myorg/capacities")]
    [InlineData("https://wabi-west-europe-redirect.analysis.windows.net/v1.0/myorg/capacities")]
    [InlineData("https://api.fabric.microsoft.com/v1.0/myorg/capacities")]
    [InlineData("https://api.powerbi.com/v1/gateways")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/capacities#fragment")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/admin/../capacities")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/groups/..%2Fcapacities")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/%63apacities")]
    [InlineData("https://api.powerbi.com/v1.0/myorg//capacities")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/capacities/")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/capacities?a=1&a=2")]
    public void An_address_that_only_looks_right_is_refused(string url) =>
        Evaluate("GET", url).Allowed.ShouldBeFalse(url);

    [Fact]
    public void A_relative_address_is_refused() =>
        RouteAllowlist.Evaluate(HttpMethod.Get, new Uri("/v1.0/myorg/capacities", UriKind.Relative), default, Scope)
            .Allowed.ShouldBeFalse();

    [Fact]
    public void Nothing_in_scope_still_allows_listing_capacities_and_nothing_scoped()
    {
        RouteAllowlist.Evaluate(HttpMethod.Get, new Uri(Pbi + "/capacities"), default, ReadScope.None).Allowed.ShouldBeTrue();
        RouteAllowlist.Evaluate(HttpMethod.Get, new Uri(Pbi + "/admin/capacities/" + InScope + "/refreshables"), default, ReadScope.None)
            .Allowed.ShouldBeFalse();
    }

    /* ------------------------------ The allow-list itself ------------------------------ */

    [Fact]
    public void The_allow_list_is_exactly_these_routes()
    {
        // Changing this list changes what the product can do to a real tenant. Update it on purpose.
        RouteAllowlist.RouteNames.Order().ShouldBe(new[]
        {
            "admin/activityevents",
            "admin/capacities/{id}/refreshables",
            "admin/groups",
            "admin/groups (probe)",
            "admin/users/{id}/subscriptions",
            "admin/workspaces/getInfo",
            "admin/workspaces/scanResult/{id}",
            "admin/workspaces/scanStatus/{id}",
            "capacities",
            "fabric/connections",
            "fabric/gateways",
            "groups/{id}/reports/{id}/Export",
        }.Order());
    }

    [Theory]
    [InlineData(Pbi + "/groups/" + WorkspaceA + "/reports/" + Other + "?secret=1", "v1.0/myorg/groups/{id}/reports/{id}")]
    [InlineData(Pbi + "/gateways/" + Other + "/datasources/12345", "v1.0/myorg/gateways/{id}/datasources/{id}")]
    public void A_refused_address_is_stored_without_ids_or_query(string url, string expected) =>
        RouteAllowlist.MaskPath(new Uri(url)).ShouldBe(expected);
}
