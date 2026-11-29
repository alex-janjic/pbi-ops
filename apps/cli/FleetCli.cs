using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PbiOps.Cli;

/// <summary>
/// The command line: one command per run, answered in plain text for a person,
/// or with --json as the server's own answer for a script. It reads from a
/// PBI-Ops server and asks it to do things; it never talks to Power BI itself.
/// </summary>
public static class FleetCli
{
    /// <summary>The command did what it was asked.</summary>
    public const int Done = 0;

    /// <summary>The server refused, could not be reached, or what was asked for failed.</summary>
    public const int Failed = 1;

    /// <summary>The command was not written in a way that can be run.</summary>
    public const int Usage = 2;

    private const string Help = """
        pbi-ops: the command line for a PBI-Ops server.

        Where the server is and the API key to use come from the environment, or from an option:
          PBIOPS_URL       or --url    for example https://fleet.example.com
          PBIOPS_API_KEY   or --key    a key created in PBI-Ops under Integrations

        Commands:
          status                                   Whether Power BI is connected and how fresh the picture is.
          customers                                Every customer with its health.
          customer <customer>                      One customer with its workspaces and reports.
          reports <customer> [--name <name>]       A customer's reports with their IDs.
          parameters <customer> <report>           The parameters of a paginated report.
          findings [--customer <customer>] [--fail-if-any]
                                                   What needs attention. With --fail-if-any the command
                                                   fails when anything is open, for use in a pipeline.
          import [--wait] [--timeout <seconds>]    Read the fleet again. Needs a key that may manage.
          export <customer> <report> [--format <format>] [--param <name>=<value>]... [--out <file>]
                                                   Export a report to a file.
          embed-token <customer> <report> [--username <name>] [--role <role>]... [--lifetime <minutes>]
                                                   A token to show a report in a browser.
          expected                                 The customers that are expected to exist.
          expected set <file>                      Replace that list. One customer a line, optionally
                                                   followed by a comma and your own ID for it. "-" reads
                                                   standard input. Needs a key that may manage.

        Publishing a report (each needs a key that may manage, except reading):
          releases [--item <name>]                 The uploaded releases, newest first.
          release upload <file> [--item <name>] [--label <version>]
                                                   Upload a .rdl or .pbix as a new release of a catalog
                                                   item. Prints the release's ID. Publishes nothing.
          release <release> [--environment <env>]  What changed in a release, and what was checked.
          rollout <release> [--environment <env>] [--customer <customer>] [--target have|everyone|expected]
                  [--first-wave <n>] [--wave-size <n>] [--pause-after-first-wave]
                  [--apply [--confirm <text>] [--wait] [--timeout <seconds>]]
                                                   Write a rollout of a release, and with --apply start
                                                   it. Prints the plan's ID.
          plan <plan> [--wait] [--timeout <seconds>]
                                                   How far a plan has got. With --wait, wait for it to stop.
          apply <plan> [--confirm <text>] [--wait] [--timeout <seconds>]
                                                   Start a plan that has been written.

        A rollout that is waited for ends with 0 when it is done or paused after its first wave, and
        with 1 when it failed or was stopped.

        A customer is named by its name in any spelling, or by its ID. A report by its ID, or by its
        name when the customer has only one report of that name.

        Everywhere:
          --json       Print the server's answer as JSON instead of text.
          --help       Show this.
          --version    Show the version.

        The command ends with 0 when it did what was asked, 1 when the server refused or it failed,
        and 2 when the command was not written correctly.

        """;

    private static readonly string Version =
        typeof(FleetCli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken cancellationToken = default)
    {
        try
        {
            var parsed = Arguments.Parse(args);
            if (parsed.Has("version"))
            {
                host.Out.WriteLine(Version);
                return Done;
            }

            if (parsed.Has("help") || parsed.Words.Count == 0 || parsed.Words[0] == "help")
            {
                host.Out.Write(Help);
                return Done;
            }

            using var api = Connect(parsed, host);
            return await new Run(api, parsed, host).CommandAsync(cancellationToken);
        }
        catch (UsageException exception)
        {
            host.Error.WriteLine(exception.Message);
            host.Error.WriteLine("Run \"pbi-ops help\" for the commands.");
            return Usage;
        }
        catch (RefusedException exception)
        {
            host.Error.WriteLine(exception.Message);
            return Failed;
        }
        catch (HttpRequestException exception)
        {
            host.Error.WriteLine($"The server could not be reached: {exception.Message}");
            return Failed;
        }
        catch (OperationCanceledException)
        {
            host.Error.WriteLine(cancellationToken.IsCancellationRequested ? "Stopped." : "The server took too long to answer.");
            return Failed;
        }
        catch (IOException exception)
        {
            host.Error.WriteLine(exception.Message);
            return Failed;
        }
        catch (UnauthorizedAccessException exception)
        {
            host.Error.WriteLine(exception.Message);
            return Failed;
        }
    }

    private static FleetApi Connect(Arguments parsed, CliHost host)
    {
        var address = parsed.One("url") ?? host.Environment("PBIOPS_URL");
        var key = parsed.One("key") ?? host.Environment("PBIOPS_API_KEY");
        if (string.IsNullOrWhiteSpace(address)) throw new UsageException("Say where the PBI-Ops server is, with PBIOPS_URL or --url.");
        if (string.IsNullOrWhiteSpace(key)) throw new UsageException("Give an API key, with PBIOPS_API_KEY or --key. Keys are created in PBI-Ops under Integrations.");

        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var server) || (server.Scheme != Uri.UriSchemeHttps && server.Scheme != Uri.UriSchemeHttp))
        {
            throw new UsageException($"\"{address}\" is not an address. Use one like https://fleet.example.com.");
        }

        // The key travels with every request. Over plain http anyone on the way could read it.
        if (server.Scheme == Uri.UriSchemeHttp && !server.IsLoopback && !IsYes(host.Environment("PBIOPS_ALLOW_HTTP")))
        {
            throw new UsageException(
                "The address starts with http://, which would send the API key unprotected. Use https://, " +
                "or set PBIOPS_ALLOW_HTTP=true when the network between here and the server is private.");
        }

        return new FleetApi(server, key.Trim(), host.Handler, Version);
    }

    private static bool IsYes(string? value) => value is not null && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1");

    /* -------------------------------- Answers -------------------------------- */

    private sealed record Status(string Version, bool Connected, bool ActionsLocked, DateTimeOffset? LastImportAt, int Customers);

    private sealed record Workspace(Guid Id, string Name);

    private sealed record Customer(Guid Id, string Key, string Name, string Health, List<Workspace> Workspaces);

    private sealed record Report(Guid Id, string Name, string Kind, Guid WorkspaceId);

    private sealed record CustomerDetail(Customer Customer, List<Report> Reports);

    private sealed record Finding(string Rule, string Title, string Severity, string? Customer, string SubjectType, string SubjectName, string Text);

    private sealed record ImportStep(string Name, string Status, int Count, string? Detail);

    private sealed record ImportRun(
        Guid Id, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, int Workspaces, int Reports, int SemanticModels, int Removed,
        string? Error, List<ImportStep> Steps);

    private sealed record Export(string Id, string Status, int PercentComplete, string? FileExtension);

    private sealed record EmbedToken(string Token, Guid TokenId, DateTimeOffset ExpiresAt, Guid ReportId, string EmbedUrl);

    private sealed record Choice(string Value, string? Label);

    private sealed record Parameter(
        string Name, string DataType, string? Prompt, bool Nullable, bool AllowBlank, bool MultiValue, bool Hidden, List<string> DefaultValues, List<Choice> AllowedValues);

    private sealed record Parameters(string Release, [property: JsonPropertyName("parameters")] List<Parameter> Items);

    private sealed record ExpectedCustomer(string Name, string? ExternalId, bool Found);

    private sealed record Expected(int Missing, int NotExpected, DateTimeOffset? UpdatedAt, List<ExpectedCustomer> Customers);

    private sealed record Release(Guid Id, string Name, string Kind, string Version, string FileName, long Size, DateTimeOffset UploadedAt, string UploadedBy, bool Latest);

    private sealed record ReleaseList(List<Release> Releases);

    private sealed record ReleaseContents(bool Readable, string? Unreadable);

    private sealed record ReleaseChange(string Area, string Kind, string Name, string Text, bool NeedsFollowing);

    private sealed record ReleaseCheck(string Code, string Status, string Title, string Text);

    private sealed record ReleaseDetail(Release Release, ReleaseContents Contents, Release? Since, bool SameFile, List<ReleaseChange> Changes, List<ReleaseCheck> Checks);

    private sealed record Plan(
        Guid Id, string Kind, string Title, string Status, string? Detail, int Steps, int Done, int Failed, int Skipped, int Pending, int Waves,
        List<string> Notes, bool Locked, string? LockReason, string? ConfirmationText);

    private sealed record Rollout(Plan Plan, bool Applied, string? NotApplied);

    /* -------------------------------- Commands -------------------------------- */

    private sealed class Run(FleetApi api, Arguments args, CliHost host)
    {
        private bool AsJson => args.Has("json");

        public Task<int> CommandAsync(CancellationToken cancellationToken) => args.Words[0] switch
        {
            "status" => StatusAsync(cancellationToken),
            "customers" => CustomersAsync(cancellationToken),
            "customer" => CustomerAsync(cancellationToken),
            "reports" => ReportsAsync(cancellationToken),
            "parameters" => ParametersAsync(cancellationToken),
            "findings" => FindingsAsync(cancellationToken),
            "import" => ImportAsync(cancellationToken),
            "export" => ExportAsync(cancellationToken),
            "embed-token" => EmbedTokenAsync(cancellationToken),
            "expected" => ExpectedAsync(cancellationToken),
            "releases" => ReleasesAsync(cancellationToken),
            "release" => ReleaseAsync(cancellationToken),
            "rollout" => RolloutAsync(cancellationToken),
            "plan" => PlanAsync(cancellationToken),
            "apply" => ApplyAsync(cancellationToken),
            var unknown => throw new UsageException($"There is no command \"{unknown}\"."),
        };

        private async Task<int> StatusAsync(CancellationToken cancellationToken)
        {
            Expect(0, "status");
            args.Allow();
            var body = await api.GetAsync("status", cancellationToken);
            if (Raw(body)) return Done;

            var status = FleetApi.Read<Status>(body);
            host.Out.WriteLine($"PBI-Ops {status.Version} at {api.Server.GetLeftPart(UriPartial.Path).TrimEnd('/')}");
            host.Out.WriteLine($"Power BI:                 {(status.Connected ? "connected" : "not connected")}");
            host.Out.WriteLine($"Embed tokens and exports: {(status.ActionsLocked ? "locked" : "available")}");
            host.Out.WriteLine($"Last import:              {(status.LastImportAt is { } at ? Time(at) : "none yet")}");
            host.Out.WriteLine($"Customers:                {status.Customers.ToString("N0", CultureInfo.InvariantCulture)}");
            return Done;
        }

        private async Task<int> CustomersAsync(CancellationToken cancellationToken)
        {
            Expect(0, "customers");
            args.Allow();
            var body = await api.GetAsync("customers", cancellationToken);
            if (Raw(body)) return Done;

            var customers = FleetApi.Read<List<Customer>>(body);
            Table(["CUSTOMER", "HEALTH", "WORKSPACES"], customers.Select(x => new[] { x.Name, x.Health, string.Join(", ", x.Workspaces.Select(w => w.Name)) }));
            host.Out.WriteLine();
            host.Out.WriteLine(Count(customers.Count, "customer", "customers") + ".");
            return Done;
        }

        private async Task<int> CustomerAsync(CancellationToken cancellationToken)
        {
            Expect(1, "customer <customer>");
            args.Allow();
            var body = await api.GetAsync($"customers/{Segment(args.Words[1])}", cancellationToken);
            if (Raw(body)) return Done;

            var detail = FleetApi.Read<CustomerDetail>(body);
            host.Out.WriteLine($"{detail.Customer.Name} ({detail.Customer.Health})");
            foreach (var workspace in detail.Customer.Workspaces) host.Out.WriteLine($"Workspace: {workspace.Name}  {workspace.Id}");
            host.Out.WriteLine();
            Reports(detail.Reports);
            return Done;
        }

        private async Task<int> ReportsAsync(CancellationToken cancellationToken)
        {
            Expect(1, "reports <customer>");
            args.Allow("name");
            var query = args.One("name") is { } name ? "?name=" + Uri.EscapeDataString(name) : "";
            var body = await api.GetAsync($"customers/{Segment(args.Words[1])}/reports{query}", cancellationToken);
            if (Raw(body)) return Done;

            Reports(FleetApi.Read<List<Report>>(body));
            return Done;
        }

        private async Task<int> ParametersAsync(CancellationToken cancellationToken)
        {
            Expect(2, "parameters <customer> <report>");
            args.Allow();
            var report = await ReportIdAsync(cancellationToken);
            var body = await api.GetAsync($"customers/{Segment(args.Words[1])}/reports/{report}/parameters", cancellationToken);
            if (Raw(body)) return Done;

            var parameters = FleetApi.Read<Parameters>(body);
            Table(["PARAMETER", "TYPE", "ASKS", "DEFAULT", "CHOICES"], parameters.Items.Select(x => new[]
            {
                x.Name,
                x.DataType + (x.MultiValue ? ", several" : "") + (x.Hidden ? ", hidden" : ""),
                x.Prompt ?? "",
                string.Join(", ", x.DefaultValues),
                string.Join(", ", x.AllowedValues.Select(c => c.Value)),
            }));
            host.Out.WriteLine();
            host.Out.WriteLine($"Read from release {parameters.Release} of the report.");
            return Done;
        }

        private async Task<int> FindingsAsync(CancellationToken cancellationToken)
        {
            Expect(0, "findings");
            args.Allow("customer", "fail-if-any");
            var query = args.One("customer") is { } customer ? "?customer=" + Uri.EscapeDataString(customer) : "";
            var body = await api.GetAsync("findings" + query, cancellationToken);
            var findings = FleetApi.Read<List<Finding>>(body);

            if (!Raw(body))
            {
                if (findings.Count == 0)
                {
                    host.Out.WriteLine("Nothing needs attention.");
                }
                else
                {
                    Table(["SEVERITY", "CUSTOMER", "WHAT", "ABOUT", "DETAIL"],
                        findings.Select(x => new[] { x.Severity, x.Customer ?? "", x.Title, x.SubjectName, x.Text }));
                    host.Out.WriteLine();
                    host.Out.WriteLine(Count(findings.Count, "finding is", "findings are") + " open.");
                }
            }

            return findings.Count > 0 && args.Has("fail-if-any") ? Failed : Done;
        }

        private async Task<int> ImportAsync(CancellationToken cancellationToken)
        {
            Expect(0, "import");
            args.Allow("wait", "timeout");
            var patience = Seconds("timeout", 1800);
            var body = await api.SendAsync(HttpMethod.Post, "imports", new { }, cancellationToken);
            var run = FleetApi.Read<ImportRun>(body);

            if (!args.Has("wait"))
            {
                if (!Raw(body)) host.Out.WriteLine("The import has started. Run \"pbi-ops import --wait\" another time to wait for the end, or look at \"pbi-ops status\".");
                return Done;
            }

            var waited = TimeSpan.Zero;
            var pause = TimeSpan.FromSeconds(2);
            while (run.Status == "Running")
            {
                if (waited >= patience) throw new RefusedException($"The import was still running after {patience.TotalSeconds:N0} seconds. It carries on; look at \"pbi-ops status\".");
                await host.Wait(pause, cancellationToken);
                waited += pause;
                // The latest import is the one just started: the server runs one at a time.
                using var latest = JsonDocument.Parse(await api.GetAsync("imports/latest", cancellationToken));
                body = latest.RootElement.GetProperty("run").GetRawText();
                run = FleetApi.Read<ImportRun>(body);
            }

            if (!Raw(body))
            {
                host.Out.WriteLine($"The import {Say(run.Status)}: {run.Workspaces:N0} workspaces, {run.Reports:N0} reports, {run.SemanticModels:N0} semantic models, {run.Removed:N0} no longer there.");
                foreach (var step in run.Steps.Where(x => x.Detail is not null)) host.Out.WriteLine($"  {step.Name}: {step.Detail}");
                if (run.Error is not null) host.Error.WriteLine(run.Error);
            }

            return run.Status == "Failed" ? Failed : Done;
        }

        private async Task<int> ExportAsync(CancellationToken cancellationToken)
        {
            Expect(2, "export <customer> <report>");
            args.Allow("format", "param", "out", "timeout");
            var patience = Seconds("timeout", 600);
            var parameters = args.All("param").Select(x =>
            {
                var at = x.IndexOf('=');
                if (at <= 0) throw new UsageException($"Write a parameter as name=value, not \"{x}\".");
                return new { name = x[..at], value = x[(at + 1)..] };
            }).ToList();

            var customer = Segment(args.Words[1]);
            var report = await ReportIdAsync(cancellationToken);
            var exports = $"customers/{customer}/reports/{report}/exports";
            var export = FleetApi.Read<Export>(await api.SendAsync(
                HttpMethod.Post, exports, new { format = args.One("format") ?? "PDF", parameters }, cancellationToken));

            var waited = TimeSpan.Zero;
            var pause = TimeSpan.FromSeconds(2);
            while (export.Status == "Running")
            {
                if (waited >= patience) throw new RefusedException($"The export had not finished after {patience.TotalSeconds:N0} seconds.");
                await host.Wait(pause, cancellationToken);
                waited += pause;
                export = FleetApi.Read<Export>(await api.GetAsync($"{exports}/{Segment(export.Id)}", cancellationToken));
            }

            if (export.Status != "Succeeded") throw new RefusedException("Power BI could not export the report.");

            var (content, served) = await api.DownloadAsync($"{exports}/{Segment(export.Id)}/file", cancellationToken);
            // A name the server gave is only ever used as a file name here, never as a path.
            var given = Path.GetFileName(served ?? "");
            var name = args.One("out") ?? (given.Length > 0 ? Clean(given) : "report" + export.FileExtension);
            var path = Path.GetFullPath(name, host.Directory);
            await File.WriteAllBytesAsync(path, content, cancellationToken);

            if (AsJson) host.Out.WriteLine(JsonSerializer.Serialize(new { file = path, bytes = content.Length }, Indented));
            else host.Out.WriteLine($"Wrote {path} ({content.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes).");
            return Done;
        }

        private async Task<int> EmbedTokenAsync(CancellationToken cancellationToken)
        {
            Expect(2, "embed-token <customer> <report>");
            args.Allow("username", "role", "lifetime");
            int? lifetime = null;
            if (args.One("lifetime") is { } minutes)
            {
                lifetime = int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : throw new UsageException("Give --lifetime as a number of minutes.");
            }

            var report = await ReportIdAsync(cancellationToken);
            var body = await api.SendAsync(
                HttpMethod.Post, $"customers/{Segment(args.Words[1])}/reports/{report}/embed-token",
                new { username = args.One("username"), roles = args.All("role"), lifetimeMinutes = lifetime }, cancellationToken);
            if (Raw(body)) return Done;

            // The token alone goes to the output, so it can be piped; the rest is said beside it.
            var token = FleetApi.Read<EmbedToken>(body);
            host.Out.WriteLine(token.Token);
            host.Error.WriteLine($"Valid until {Time(token.ExpiresAt)}. Embed from {token.EmbedUrl}");
            return Done;
        }

        private async Task<int> ExpectedAsync(CancellationToken cancellationToken)
        {
            args.Allow();
            string body;
            if (args.Words.Count == 1)
            {
                body = await api.GetAsync("expected-customers", cancellationToken);
            }
            else if (args.Words.Count == 3 && args.Words[1] == "set")
            {
                var text = args.Words[2] == "-"
                    ? await host.In.ReadToEndAsync(cancellationToken)
                    : await File.ReadAllTextAsync(Path.GetFullPath(args.Words[2], host.Directory), cancellationToken);
                var customers = text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && !x.StartsWith('#')).Select(x =>
                {
                    var at = x.IndexOf(',');
                    var id = at < 0 ? "" : x[(at + 1)..].Trim();
                    return new { name = at < 0 ? x : x[..at].Trim(), externalId = id.Length == 0 ? null : id };
                }).ToList();
                body = await api.SendAsync(HttpMethod.Put, "expected-customers", new { customers }, cancellationToken);
            }
            else
            {
                throw new UsageException("Write \"pbi-ops expected\" or \"pbi-ops expected set <file>\".");
            }

            if (Raw(body)) return Done;

            var expected = FleetApi.Read<Expected>(body);
            if (expected.Customers.Count == 0)
            {
                host.Out.WriteLine("No customers are expected, so the fleet is not compared with a list.");
                return Done;
            }

            Table(["CUSTOMER", "YOUR ID", "IN POWER BI"], expected.Customers.Select(x => new[] { x.Name, x.ExternalId ?? "", x.Found ? "yes" : "no" }));
            host.Out.WriteLine();
            host.Out.WriteLine(
                $"{expected.Customers.Count.ToString("N0", CultureInfo.InvariantCulture)} expected. {expected.Missing:N0} not found in Power BI, {expected.NotExpected:N0} in Power BI and not expected.");
            return Done;
        }

        /* ------------------------------ Publishing ------------------------------ */

        private async Task<int> ReleasesAsync(CancellationToken cancellationToken)
        {
            Expect(0, "releases");
            args.Allow("item");
            var query = args.One("item") is { } item ? "?name=" + Uri.EscapeDataString(item) : "";
            var body = await api.GetAsync("releases" + query, cancellationToken);
            if (Raw(body)) return Done;

            var releases = FleetApi.Read<ReleaseList>(body).Releases;
            if (releases.Count == 0)
            {
                host.Out.WriteLine("No releases.");
                return Done;
            }

            Table(["ITEM", "VERSION", "FILE", "UPLOADED", "BY", "ID"], releases.Select(x => new[]
            {
                x.Name, x.Version + (x.Latest ? " (latest)" : ""), x.FileName, Time(x.UploadedAt), x.UploadedBy, x.Id.ToString(),
            }));
            return Done;
        }

        private Task<int> ReleaseAsync(CancellationToken cancellationToken) =>
            args.Words.Count > 1 && args.Words[1] == "upload" ? UploadAsync(cancellationToken) : ShowReleaseAsync(cancellationToken);

        private async Task<int> UploadAsync(CancellationToken cancellationToken)
        {
            if (args.Words.Count != 3) throw new UsageException("Write it as: pbi-ops release upload <file> [--item <name>] [--label <version>]");
            args.Allow("item", "label");
            var path = Path.GetFullPath(args.Words[2], host.Directory);
            var query = "fileName=" + Uri.EscapeDataString(Path.GetFileName(path))
                + (args.One("item") is { } item ? "&name=" + Uri.EscapeDataString(item) : "")
                + (args.One("label") is { } label ? "&version=" + Uri.EscapeDataString(label) : "");

            string body;
            await using (var file = File.OpenRead(path))
            {
                body = await api.UploadAsync("releases?" + query, file, cancellationToken);
            }

            if (Raw(body)) return Done;

            // The ID alone goes to the output, so a pipeline can hand it to "pbi-ops rollout"; the rest is said beside it.
            var release = FleetApi.Read<Release>(body);
            host.Out.WriteLine(release.Id);
            host.Error.WriteLine($"Uploaded {release.Name} {release.Version} ({release.Size.ToString("N0", CultureInfo.InvariantCulture)} bytes). Nothing was published.");
            return Done;
        }

        private async Task<int> ShowReleaseAsync(CancellationToken cancellationToken)
        {
            Expect(1, "release <release ID>");
            args.Allow("environment");
            var query = args.One("environment") is { } environment ? "?environment=" + Uri.EscapeDataString(environment) : "";
            var body = await api.GetAsync($"releases/{Segment(args.Words[1])}{query}", cancellationToken);
            if (Raw(body)) return Done;

            var detail = FleetApi.Read<ReleaseDetail>(body);
            var release = detail.Release;
            host.Out.WriteLine($"{release.Name} {release.Version}{(release.Latest ? " (latest)" : "")}, {release.FileName}, uploaded {Time(release.UploadedAt)} by {release.UploadedBy}");
            if (!detail.Contents.Readable) host.Out.WriteLine($"The file could not be read: {detail.Contents.Unreadable}");

            if (detail.Since is { } since)
            {
                host.Out.WriteLine();
                host.Out.WriteLine(detail.SameFile
                    ? $"The same file as {since.Version}."
                    : detail.Changes.Count == 0 ? $"No change from {since.Version} that the files show." : $"Changed since {since.Version}:");
                foreach (var change in detail.Changes) host.Out.WriteLine($"  {change.Text}{(change.NeedsFollowing ? " Something outside the report has to change with it." : "")}");
            }

            if (detail.Checks.Count > 0)
            {
                host.Out.WriteLine();
                Table(["CHECK", "FOUND", "DETAIL"], detail.Checks.OrderBy(x => x.Status switch { "Problem" => 0, "Warning" => 1, _ => 2 })
                    .Select(x => new[] { x.Title, x.Status switch { "Problem" => "will not work", "Warning" => "read this", _ => "fits" }, x.Text }));
            }

            return Done;
        }

        private async Task<int> RolloutAsync(CancellationToken cancellationToken)
        {
            Expect(1, "rollout <release ID>");
            args.Allow("environment", "customer", "target", "first-wave", "wave-size", "pause-after-first-wave", "apply", "confirm", "wait", "timeout");
            if (!Guid.TryParse(args.Words[1], out var releaseId)) throw new UsageException("Name the release by its ID, as \"pbi-ops release upload\" printed it.");
            if (args.Has("wait") && !args.Has("apply")) throw new UsageException("--wait goes with --apply: a plan that is only written has nothing to wait for.");
            if (args.One("confirm") is not null && !args.Has("apply")) throw new UsageException("--confirm goes with --apply.");
            var patience = Seconds("timeout", 3600);

            var target = args.One("target") switch
            {
                null => null,
                "have" => "CustomersWithIt",
                "everyone" => "EveryCustomer",
                "expected" => "CustomersThatShouldHaveIt",
                var other => throw new UsageException($"--target is have, everyone or expected, not \"{other}\"."),
            };

            var body = await api.SendAsync(HttpMethod.Post, "rollouts", new
            {
                releaseId,
                environment = args.One("environment"),
                customer = args.One("customer"),
                target,
                firstWave = Number("first-wave"),
                waveSize = Number("wave-size"),
                pauseAfterFirstWave = args.Has("pause-after-first-wave") ? true : (bool?)null,
                apply = args.Has("apply"),
                confirm = args.One("confirm"),
            }, cancellationToken);
            var written = FleetApi.Read<Rollout>(body);
            var plan = written.Plan;

            if (!args.Has("wait") || !written.Applied)
            {
                if (!Raw(body))
                {
                    host.Out.WriteLine(plan.Id);
                    host.Error.WriteLine($"{plan.Title}: {Count(plan.Steps, "step", "steps")} in {Count(plan.Waves, "wave", "waves")}.");
                    foreach (var note in plan.Notes) host.Error.WriteLine($"  {note}");
                    host.Error.WriteLine(written.Applied
                        ? "It has started. \"pbi-ops plan " + plan.Id + " --wait\" waits for it to stop."
                        : written.NotApplied is { } why ? $"It was written but not started: {why}" : "It is written and waits to be applied.");
                }

                return args.Has("apply") && !written.Applied ? Failed : Done;
            }

            return await FollowAsync(plan.Id, patience, cancellationToken);
        }

        private async Task<int> PlanAsync(CancellationToken cancellationToken)
        {
            Expect(1, "plan <plan ID>");
            args.Allow("wait", "timeout");
            if (!Guid.TryParse(args.Words[1], out var planId)) throw new UsageException("Name the plan by its ID.");
            if (args.Has("wait")) return await FollowAsync(planId, Seconds("timeout", 3600), cancellationToken);

            var body = await api.GetAsync($"plans/{planId}", cancellationToken);
            if (Raw(body)) return Done;
            Describe(FleetApi.Read<Plan>(body));
            return Done;
        }

        private async Task<int> ApplyAsync(CancellationToken cancellationToken)
        {
            Expect(1, "apply <plan ID>");
            args.Allow("confirm", "wait", "timeout");
            if (!Guid.TryParse(args.Words[1], out var planId)) throw new UsageException("Name the plan by its ID.");
            var patience = Seconds("timeout", 3600);

            var body = await api.SendAsync(HttpMethod.Post, $"plans/{planId}/apply", new { confirm = args.One("confirm") }, cancellationToken);
            if (args.Has("wait")) return await FollowAsync(planId, patience, cancellationToken);
            if (!Raw(body)) host.Out.WriteLine($"{FleetApi.Read<Plan>(body).Title} has started.");
            return Done;
        }

        /// <summary>Waits until a plan stops, says how it ended, and ends with 1 when it did not get to the end.</summary>
        private async Task<int> FollowAsync(Guid planId, TimeSpan patience, CancellationToken cancellationToken)
        {
            var body = await api.GetAsync($"plans/{planId}", cancellationToken);
            var plan = FleetApi.Read<Plan>(body);
            var waited = TimeSpan.Zero;
            var pause = TimeSpan.FromSeconds(3);
            while (plan.Status == "Running")
            {
                if (waited >= patience)
                {
                    throw new RefusedException(
                        $"The plan was still running after {patience.TotalSeconds:N0} seconds. It carries on; \"pbi-ops plan {planId}\" says how far it has got.");
                }

                await host.Wait(pause, cancellationToken);
                waited += pause;
                body = await api.GetAsync($"plans/{planId}", cancellationToken);
                plan = FleetApi.Read<Plan>(body);
            }

            if (!Raw(body)) Describe(plan);
            return plan.Status is "Succeeded" or "Paused" ? Done : Failed;
        }

        private void Describe(Plan plan)
        {
            host.Out.WriteLine($"{plan.Title}: {plan.Status switch
            {
                "Draft" => "written, not started",
                "Running" => "running",
                "Paused" => "paused",
                "Succeeded" => "done",
                "Failed" => "failed",
                "Cancelled" => "stopped by a person",
                var other => other,
            }}.");
            host.Out.WriteLine($"{plan.Done:N0} of {Count(plan.Steps, "step", "steps")} done, {plan.Failed:N0} failed, {plan.Skipped:N0} skipped, {plan.Pending:N0} to go.");
            if (plan.Detail is not null) host.Out.WriteLine(plan.Detail);
            if (plan.Status == "Paused") host.Out.WriteLine("A person continues it in PBI-Ops, on the plan's page.");
            if (plan.Status == "Draft" && plan.Locked && plan.LockReason is not null) host.Out.WriteLine(plan.LockReason);
            if (plan.Status == "Draft" && plan.ConfirmationText is { } text) host.Out.WriteLine($"To apply it: pbi-ops apply {plan.Id} --confirm \"{text}\"");
        }

        private int? Number(string option) => args.One(option) is not { } text
            ? null
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? number
                : throw new UsageException($"Give --{option} as a whole number above 0.");

        /* -------------------------------- Helpers -------------------------------- */

        /// <summary>The report the second word names: its ID as given, or the one report of that name the customer has.</summary>
        private async Task<Guid> ReportIdAsync(CancellationToken cancellationToken)
        {
            var named = args.Words[2];
            if (Guid.TryParse(named, out var id)) return id;

            var found = FleetApi.Read<List<Report>>(
                await api.GetAsync($"customers/{Segment(args.Words[1])}/reports?name={Uri.EscapeDataString(named)}", cancellationToken));
            return found.Count switch
            {
                1 => found[0].Id,
                0 => throw new RefusedException($"{args.Words[1]} has no report named \"{named}\". \"pbi-ops reports {args.Words[1]}\" lists them."),
                _ => throw new RefusedException(
                    $"{args.Words[1]} has {found.Count} reports named \"{named}\". Name one by its ID:{Environment.NewLine}"
                    + string.Join(Environment.NewLine, found.Select(x => $"  {x.Id}  {Kind(x.Kind)}"))),
            };
        }

        private void Reports(List<Report> reports)
        {
            if (reports.Count == 0)
            {
                host.Out.WriteLine("No reports.");
                return;
            }

            Table(["REPORT", "KIND", "ID"], reports.Select(x => new[] { x.Name, Kind(x.Kind), x.Id.ToString() }));
        }

        /// <summary>With --json, prints the server's answer and says so. Otherwise leaves the printing to the command.</summary>
        private bool Raw(string body)
        {
            if (!AsJson) return false;
            using var document = JsonDocument.Parse(body);
            host.Out.WriteLine(JsonSerializer.Serialize(document.RootElement, Indented));
            return true;
        }

        private void Table(string[] headings, IEnumerable<string[]> rows)
        {
            var all = rows.ToList();
            var widths = headings.Select((heading, i) => Math.Max(heading.Length, all.Count == 0 ? 0 : all.Max(row => row[i].Length))).ToArray();
            string Line(string[] cells) => string.Join("  ", cells.Select((cell, i) => i == cells.Length - 1 ? cell : cell.PadRight(widths[i]))).TrimEnd();

            host.Out.WriteLine(Line(headings));
            foreach (var row in all) host.Out.WriteLine(Line(row));
        }

        private void Expect(int words, string usage)
        {
            if (args.Words.Count != words + 1) throw new UsageException($"Write it as: pbi-ops {usage}");
        }

        private TimeSpan Seconds(string option, int otherwise) => args.One(option) is not { } text
            ? TimeSpan.FromSeconds(otherwise)
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and <= 86_400
                ? TimeSpan.FromSeconds(seconds)
                : throw new UsageException($"Give --{option} as a number of seconds.");

        private static string Segment(string value) => Uri.EscapeDataString(value);

        private static string Kind(string kind) => kind == "Paginated" ? "paginated" : "Power BI";

        private static string Say(string status) => status switch
        {
            "Succeeded" => "finished",
            "PartlySucceeded" => "finished, but not every part of it worked",
            "Failed" => "failed",
            _ => status,
        };

        private static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count.ToString("N0", CultureInfo.InvariantCulture)} {many}";

        private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

        private static string Clean(string name) => string.Concat(name.Select(x => Path.GetInvalidFileNameChars().Contains(x) ? '_' : x));
    }
}
