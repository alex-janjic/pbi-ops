using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Cli;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Cli;

/// <summary>The command line, run against a real server with the demo fleet in it.</summary>
[Collection(PostgresCollection.Name)]
public sealed class FleetCliTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed record Ran(int Code, string Out, string Error);

    /// <summary>Runs one command the way a shell would, with the server's own handler standing in for the network.</summary>
    private static async Task<Ran> Run(
        FleetServerFactory? factory, string? key, string[] args, string? directory = null, string input = "", string? url = "http://localhost/")
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var environment = new Dictionary<string, string?> { ["PBIOPS_URL"] = url, ["PBIOPS_API_KEY"] = key };
        var host = new CliHost(
            output, error, new StringReader(input), name => environment.GetValueOrDefault(name),
            () => factory?.Server.CreateHandler() ?? throw new InvalidOperationException("This command must not reach the network."),
            directory ?? Path.GetTempPath(), (_, cancel) => Task.Delay(20, cancel));
        return new Ran(await FleetCli.RunAsync(args, host, Cancel), output.ToString(), error.ToString());
    }

    /// <summary>A server with the demo UAT fleet imported and customers confirmed, and a key for it.</summary>
    private static async Task<string> DemoFleetKey(FleetServerFactory factory, string scope = "Read")
    {
        using var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await owner.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await owner.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await owner.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await owner.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running }) break;
            await Task.Delay(100, Cancel);
        }

        await owner.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        var created = await owner.PostAsJsonAsync("/api/keys", new { name = "The command line", scope }, Cancel);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel))!.Secret;
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Fact]
    public async Task It_says_what_is_missing_before_it_sends_anything()
    {
        var noAddress = await Run(null, "pbiops_x", ["status"], url: null);
        (noAddress.Code, noAddress.Out).ShouldBe((FleetCli.Usage, ""));
        noAddress.Error.ShouldContain("PBIOPS_URL");

        var noKey = await Run(null, null, ["status"]);
        noKey.Code.ShouldBe(FleetCli.Usage);
        noKey.Error.ShouldContain("PBIOPS_API_KEY");

        (await Run(null, "pbiops_x", ["status"], url: "fleet.example.com")).Error.ShouldContain("is not an address");

        // A key must not travel in the clear to another machine.
        var plain = await Run(null, "pbiops_x", ["status", "--url", "http://fleet.example.com"]);
        plain.Code.ShouldBe(FleetCli.Usage);
        plain.Error.ShouldContain("unprotected");
    }

    [Fact]
    public async Task A_command_that_cannot_be_run_as_written_is_refused_with_how_to_write_it()
    {
        foreach (var (args, says) in new (string[], string)[]
        {
            (["frobnicate"], "There is no command \"frobnicate\"."),
            (["status", "--loud"], "There is no option --loud."),
            (["status", "--format", "PDF"], "--format does not go with this command."),
            (["customer"], "Write it as: pbi-ops customer <customer>"),
            (["export", "alder"], "Write it as: pbi-ops export <customer> <report>"),
            (["import", "--timeout", "soon"], "Give --timeout as a number of seconds."),
            (["status", "--url"], "--url needs a value."),
            (["status", "--json=yes"], "--json takes no value."),
            (["expected", "replace", "x"], "Write \"pbi-ops expected\" or \"pbi-ops expected set <file>\"."),
        })
        {
            var ran = await Run(null, "pbiops_x", args);
            ran.Code.ShouldBe(FleetCli.Usage, string.Join(' ', args));
            ran.Error.ShouldContain(says);
            ran.Out.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Help_and_the_version_need_no_server()
    {
        var help = await Run(null, null, ["--help"], url: null);
        help.Code.ShouldBe(FleetCli.Done);
        foreach (var command in new[] { "status", "customers", "customer <customer>", "reports", "parameters", "findings", "import", "export", "embed-token", "expected set" })
        {
            help.Out.ShouldContain(command);
        }

        (await Run(null, null, [], url: null)).Out.ShouldBe(help.Out);
        (await Run(null, null, ["help"], url: null)).Out.ShouldBe(help.Out);

        var version = await Run(null, null, ["--version"], url: null);
        (version.Code, Version.TryParse(version.Out.Trim(), out _)).ShouldBe((FleetCli.Done, true));
    }

    [Fact]
    public async Task It_reads_the_fleet_as_text_for_a_person_and_as_json_for_a_script()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var key = await DemoFleetKey(factory);

        var status = await Run(factory, key, ["status"]);
        status.Code.ShouldBe(FleetCli.Done, status.Error);
        status.Out.ShouldContain("Power BI:                 connected");
        status.Out.ShouldContain("Embed tokens and exports: available");
        status.Out.ShouldContain("Customers:                60");

        var customers = await Run(factory, key, ["customers"]);
        var lines = Lines(customers.Out);
        lines[0].ShouldStartWith("CUSTOMER");
        lines.Length.ShouldBe(62);
        lines.ShouldContain(x => x.StartsWith("AlderBuilders") && x.Contains("UAT_AlderBuilders"));
        lines[^1].ShouldBe("60 customers.");

        // With --json it is the server's own answer, so a script reads the same fields the API documents.
        var json = await Run(factory, key, ["customers", "--json"]);
        using var document = JsonDocument.Parse(json.Out);
        document.RootElement.GetArrayLength().ShouldBe(60);
        document.RootElement[0].GetProperty("key").GetString().ShouldBe("alderbuilders");

        var customer = await Run(factory, key, ["customer", "ALDERBUILDERS"]);
        customer.Out.ShouldStartWith("AlderBuilders (");
        customer.Out.ShouldContain("Workspace: UAT_AlderBuilders");
        customer.Out.ShouldContain("REPORT");

        var reports = await Run(factory, key, ["reports", "alderbuilders"]);
        var report = Lines(reports.Out)[1].Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Guid.TryParse(report[^1], out _).ShouldBeTrue();
        var named = await Run(factory, key, ["reports", "alderbuilders", "--name", report[0]]);
        Lines(named.Out).Skip(1).ShouldAllBe(x => x.StartsWith(report[0]));
        (await Run(factory, key, ["reports", "alderbuilders", "--name", "No such report"])).Out.Trim().ShouldBe("No reports.");
    }

    [Fact]
    public async Task What_the_server_refuses_is_said_plainly_and_ends_with_1()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var key = await DemoFleetKey(factory);

        var wrongKey = await Run(factory, "pbiops_" + new string('0', 64), ["status"]);
        (wrongKey.Code, wrongKey.Out).ShouldBe((FleetCli.Failed, ""));
        wrongKey.Error.ShouldContain("did not accept the API key");

        var unknown = await Run(factory, key, ["customer", "nobody-by-this-name"]);
        (unknown.Code, unknown.Out).ShouldBe((FleetCli.Failed, ""));
        unknown.Error.Trim().ShouldNotBeEmpty();
        unknown.Error.ShouldNotContain("{");

        // A key that may only read cannot start an import or replace the expected customers.
        var import = await Run(factory, key, ["import"]);
        import.Code.ShouldBe(FleetCli.Failed);
        import.Error.ShouldContain("may only read");
        (await Run(factory, key, ["expected", "set", "-"], input: "Someone")).Error.ShouldContain("may only read");

        var noReport = await Run(factory, key, ["export", "alderbuilders", "No such report"]);
        noReport.Code.ShouldBe(FleetCli.Failed);
        noReport.Error.ShouldContain("has no report named \"No such report\"");

        var reports = (await Run(factory, key, ["reports", "alderbuilders", "--json"])).Out;
        using var document = JsonDocument.Parse(reports);
        var interactive = document.RootElement.EnumerateArray().First(x => x.GetProperty("kind").GetString() == "PowerBi").GetProperty("id").GetString()!;
        var format = await Run(factory, key, ["export", "alderbuilders", interactive, "--format", "XLSX"]);
        format.Code.ShouldBe(FleetCli.Failed);
        format.Error.ShouldContain("can be exported as PDF, PPTX, PNG");
    }

    [Fact]
    public async Task Findings_can_fail_a_pipeline_and_an_import_can_be_waited_for()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var key = await DemoFleetKey(factory, "Manage");

        var findings = await Run(factory, key, ["findings"]);
        findings.Code.ShouldBe(FleetCli.Done);
        Lines(findings.Out)[0].ShouldStartWith("SEVERITY");
        Lines(findings.Out)[^1].ShouldEndWith("open.");
        (await Run(factory, key, ["findings", "--fail-if-any"])).Code.ShouldBe(FleetCli.Failed);

        var one = await Run(factory, key, ["findings", "--customer", "alderbuilders", "--json"]);
        using (var document = JsonDocument.Parse(one.Out))
        {
            document.RootElement.EnumerateArray().ShouldAllBe(x => x.GetProperty("customer").GetString() == "alderbuilders");
        }

        var started = await Run(factory, key, ["import", "--wait"]);
        started.Code.ShouldBe(FleetCli.Done, started.Error);
        started.Out.ShouldContain("The import finished");
        started.Out.ShouldContain("60 workspaces");
    }

    [Fact]
    public async Task A_report_is_exported_to_a_file_and_a_token_comes_alone_on_the_output()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var key = await DemoFleetKey(factory);
        var folder = Directory.CreateTempSubdirectory("pbiops-cli-").FullName;
        try
        {
            using var document = JsonDocument.Parse((await Run(factory, key, ["reports", "alderbuilders", "--json"])).Out);
            var reports = document.RootElement.EnumerateArray().Select(x => (Id: x.GetProperty("id").GetString()!, Name: x.GetProperty("name").GetString()!, Kind: x.GetProperty("kind").GetString()!)).ToList();
            var paginated = reports.First(x => x.Kind == "Paginated" && reports.Count(y => y.Name == x.Name) == 1);

            // Named by its name, with a parameter, into a file of a chosen name.
            var named = await Run(factory, key, ["export", "alderbuilders", paginated.Name, "--format", "xlsx", "--param", "Month=2026-01-01", "--out", "statement.xlsx"], folder);
            named.Code.ShouldBe(FleetCli.Done, named.Error);
            var file = Path.Combine(folder, "statement.xlsx");
            named.Out.ShouldContain($"Wrote {file}");
            new FileInfo(file).Length.ShouldBeGreaterThan(0);

            // Named by its ID, the file takes the report's name and the extension Power BI gave it.
            var byId = await Run(factory, key, ["export", "alderbuilders", paginated.Id], folder);
            byId.Code.ShouldBe(FleetCli.Done, byId.Error);
            File.Exists(Path.Combine(folder, paginated.Name + ".pdf")).ShouldBeTrue(byId.Out);

            (await Run(factory, key, ["export", "alderbuilders", paginated.Id, "--param", "Month"], folder)).Error.ShouldContain("Write a parameter as name=value");

            var token = await Run(factory, key, ["embed-token", "alderbuilders", paginated.Id, "--username", "someone@customer.example", "--role", "Sales", "--lifetime", "30"]);
            token.Code.ShouldBe(FleetCli.Done, token.Error);
            Lines(token.Out).Length.ShouldBe(1);
            token.Error.ShouldContain("Valid until");
            token.Error.ShouldContain("Embed from https://app.powerbi.com/");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_pipeline_uploads_a_release_rolls_it_out_and_waits_for_it()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var key = await DemoFleetKey(factory, "Manage");
        var folder = Directory.CreateTempSubdirectory("pbiops-cli-").FullName;
        try
        {
            using var document = JsonDocument.Parse((await Run(factory, key, ["reports", "alderbuilders", "--json"])).Out);
            var name = document.RootElement.EnumerateArray().First(x => x.GetProperty("kind").GetString() == "Paginated").GetProperty("name").GetString()!;
            await File.WriteAllTextAsync(Path.Combine(folder, $"{name}.rdl"), "<?xml version=\"1.0\"?><Report><Body /></Report>", Cancel);

            // The release's ID comes alone on the output, so the next command can take it.
            var upload = await Run(factory, key, ["release", "upload", $"{name}.rdl", "--label", "3.1"], folder);
            upload.Code.ShouldBe(FleetCli.Done, upload.Error);
            var releaseId = Guid.Parse(upload.Out.Trim());
            upload.Error.ShouldContain($"Uploaded {name} 3.1");
            upload.Error.ShouldContain("Nothing was published.");

            var shown = await Run(factory, key, ["release", releaseId.ToString()]);
            shown.Code.ShouldBe(FleetCli.Done, shown.Error);
            shown.Out.ShouldStartWith($"{name} 3.1 (latest), {name}.rdl, uploaded ");
            shown.Out.ShouldContain("CHECK");
            (await Run(factory, key, ["releases", "--item", name])).Out.ShouldContain("3.1 (latest)");

            // Written, not started: the plan's ID comes alone on the output, and it waits to be applied.
            var written = await Run(factory, key, ["rollout", releaseId.ToString()]);
            written.Code.ShouldBe(FleetCli.Done, written.Error);
            var planId = Guid.Parse(written.Out.Trim());
            written.Error.ShouldContain("It is written and waits to be applied.");
            (await Run(factory, key, ["plan", planId.ToString()])).Out.ShouldContain("written, not started");

            var applied = await Run(factory, key, ["apply", planId.ToString(), "--wait"]);
            applied.Code.ShouldBe(FleetCli.Done, applied.Error);
            applied.Out.ShouldContain(": done.");
            applied.Out.ShouldContain("0 failed, 0 skipped, 0 to go.");

            var again = await Run(factory, key, ["apply", planId.ToString()]);
            (again.Code, again.Error.Trim()).ShouldBe((FleetCli.Failed, "This plan cannot be started. It is succeeded."));

            // Written and started in one go. Paused after the first wave is where a pipeline stops: a person goes on.
            var rolled = await Run(factory, key, ["rollout", releaseId.ToString(), "--target", "everyone", "--first-wave", "1", "--pause-after-first-wave", "--apply", "--wait"]);
            rolled.Code.ShouldBe(FleetCli.Done, rolled.Error);
            rolled.Out.ShouldContain(": paused.");
            rolled.Out.ShouldContain("A person continues it in PBI-Ops");

            foreach (var args in new[]
            {
                new[] { "rollout", releaseId.ToString(), "--wait" },
                ["rollout", "the-latest-one"],
                ["rollout", releaseId.ToString(), "--target", "all"],
                ["rollout", releaseId.ToString(), "--first-wave", "0"],
                ["release", "upload"],
                ["plan", "not-an-id"],
            })
            {
                (await Run(factory, key, args)).Code.ShouldBe(FleetCli.Usage, string.Join(' ', args));
            }

            (await Run(factory, key, ["release", "upload", "not-there.rdl"], folder)).Code.ShouldBe(FleetCli.Failed);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_expected_customers_are_replaced_from_a_file_or_from_standard_input()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var key = await DemoFleetKey(factory, "Manage");

        (await Run(factory, key, ["expected"])).Out.ShouldContain("No customers are expected");

        var set = await Run(factory, key, ["expected", "set", "-"], input: "# from the CRM\nAlderBuilders, crm-1\n\nPromisedCo , crm-42\n");
        set.Code.ShouldBe(FleetCli.Done, set.Error);
        var lines = Lines(set.Out);
        lines.ShouldContain(x => x.StartsWith("AlderBuilders") && x.Contains("crm-1") && x.EndsWith("yes"));
        lines.ShouldContain(x => x.StartsWith("PromisedCo") && x.Contains("crm-42") && x.EndsWith("no"));
        lines[^1].ShouldBe("2 expected. 1 not found in Power BI, 59 in Power BI and not expected.");

        var folder = Directory.CreateTempSubdirectory("pbiops-cli-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "customers.txt"), "", Cancel);
            (await Run(factory, key, ["expected", "set", "customers.txt"], folder)).Out.ShouldContain("No customers are expected");
            var missing = await Run(factory, key, ["expected", "set", "not-there.txt"], folder);
            (missing.Code, missing.Out).ShouldBe((FleetCli.Failed, ""));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_command_line_knows_only_the_server_it_is_pointed_at()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "..", "apps", "cli"));
        var sources = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(x => !x.Contains("/bin/") && !x.Contains("/obj/") && !x.Contains("\\bin\\") && !x.Contains("\\obj\\")).ToList();
        sources.ShouldNotBeEmpty();

        // It never talks to Microsoft: the one address it sends to is the one it was given.
        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            foreach (var host in new[] { "api.powerbi.com", "fabric.microsoft.com", "login.microsoftonline.com", "analysis.windows.net" })
            {
                text.ShouldNotContain(host, Case.Insensitive, Path.GetFileName(file));
            }
        }

        // And it holds none of the product's code, least of all the part that can change Power BI.
        File.ReadAllText(Path.Combine(root, "PbiOps.Cli.csproj")).ShouldNotContain("Reference Include");
    }

    private static string Here([CallerFilePath] string here = "") => here;
}
