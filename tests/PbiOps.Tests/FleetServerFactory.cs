using Azure.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PbiOps.PowerBi;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests;

/// <summary>
/// Runs the real server in memory against a given database, with a stand-in
/// admin UI in the web root, as in the container image.
/// </summary>
public sealed class FleetServerFactory(string connectionString) : WebApplicationFactory<Program>
{
    public const string AdminUiMarker = "<title>PBI-Ops test UI</title>";
    public const string SetupCode = "TEST-CODE";

    private readonly string _webRoot = Directory.CreateTempSubdirectory("pbiops-webroot-").FullName;
    private readonly string _snapshots = Directory.CreateTempSubdirectory("pbiops-no-snapshots-").FullName;

    /// <summary>Stands in for the Azure CLI. The default has no sign-in, as on a machine without `az`.</summary>
    public TokenCredential AzureCli { get; init; } = new FakeCredential(works: false);

    /// <summary>Stands in for Microsoft Entra ID when a service principal or managed identity signs in. The default builds real credentials, which no test should reach.</summary>
    public IIdentitySignIn? Identities { get; init; }

    /// <summary>Stands in for the network webhooks are delivered over. Without one, a test that adds a webhook would reach for the real network.</summary>
    public HttpMessageHandler? WebhookNetwork { get; init; }

    /// <summary>
    /// Stands in for the network that changes to Power BI are sent over. Without one, a change, an embed token
    /// or an export that a test lets through fails loudly instead of reaching for the real network.
    /// </summary>
    public HttpMessageHandler? WriteNetwork { get; init; }

    /// <summary>Stands in for the mail server. Without one the server has no mail server configured, as on a fresh installation.</summary>
    public PbiOps.Server.Alerts.IEmailSender? Email { get; init; }

    /// <summary>How many password or setup-code attempts one address may make per minute.</summary>
    public int AttemptsPerMinute { get; init; } = 1000;

    /// <summary>Any other configuration the test wants the server to run with.</summary>
    public Dictionary<string, string> Settings { get; init; } = [];

    public static async Task<FleetServerFactory> CreateAsync(PostgresFixture postgres) =>
        new(await postgres.CreateDatabaseAsync());

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), $"<!doctype html>{AdminUiMarker}");

        builder.UseEnvironment("Testing");
        builder.UseWebRoot(_webRoot);
        builder.UseSetting("ConnectionStrings:Fleet", connectionString);
        builder.UseSetting("Setup:Code", SetupCode);
        builder.UseSetting("Auth:AttemptsPerMinute", AttemptsPerMinute.ToString());

        // Tests never reach Microsoft: replay mode over an empty folder answers nothing and sends nothing,
        // and the Azure CLI is replaced so no `az` process is started.
        builder.UseSetting("PowerBi:Snapshot:Mode", "Replay");
        builder.UseSetting("PowerBi:Snapshot:Directory", _snapshots);
        // Deliveries are looked for often, so a test does not wait on the sender.
        builder.UseSetting("Webhooks:PollMilliseconds", "100");
        builder.UseSetting("Alerts:PollMilliseconds", "100");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AzureCliSignIn>();
            services.AddSingleton(new AzureCliSignIn(AzureCli));
            if (WebhookNetwork is not null)
            {
                services.RemoveAll<PbiOps.Server.Webhooks.WebhookTransport>();
                services.AddSingleton(new PbiOps.Server.Webhooks.WebhookTransport(new HttpMessageInvoker(WebhookNetwork)));
            }

            // Each writer disposes the handler it was given, so each gets its own, relaying to the one stand-in.
            var tenant = new HttpMessageInvoker(WriteNetwork ?? new NoNetwork(), disposeHandler: false);
            services.AddSingleton(new PbiOps.Server.Changes.WriteNetwork(() => new Relay(tenant)));

            if (Email is not null)
            {
                services.RemoveAll<PbiOps.Server.Alerts.IEmailSender>();
                services.AddSingleton(Email);
            }

            if (Identities is not null)
            {
                services.RemoveAll<IIdentitySignIn>();
                services.AddSingleton(Identities);
            }
        });
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException($"A test sent {request.Method} {request.RequestUri?.AbsolutePath} to Power BI without a stand-in for it.");
    }

    private sealed class Relay(HttpMessageInvoker to) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => to.SendAsync(request, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        if (Directory.Exists(_webRoot)) Directory.Delete(_webRoot, recursive: true);
        if (Directory.Exists(_snapshots)) Directory.Delete(_snapshots, recursive: true);
    }
}
