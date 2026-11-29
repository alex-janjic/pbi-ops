using System.Runtime.CompilerServices;

namespace PbiOps.Tests.Requests;

/// <summary>
/// A request can only bypass the guard if someone builds an HTTP client
/// somewhere else. This test reads the product's source and fails if anything
/// outside the one pipeline factory does.
/// </summary>
public sealed class HttpBoundaryTests
{
    /// <summary>Types that can open a network connection. Naming one is enough to be flagged, however it is built.</summary>
    private static readonly string[] NetworkTypes =
    [
        "SocketsHttpHandler", "HttpClientHandler", "WinHttpHandler", "IHttpClientFactory", "AddHttpClient",
        "WebClient", "WebRequest", "TcpClient", "ClientWebSocket", "Socket(", "SmtpClient", "ImapClient", "Pop3Client",
    ];

    /// <summary>Building a client is allowed only inside the Power BI project, where it must be given the guarded handler.</summary>
    private const string HttpClientType = "HttpClient";

    private const string PowerBiProject = "src/PbiOps.PowerBi/";
    private const string WritesProject = "src/PbiOps.Writes/";
    private const string TheOnePlace = "src/PbiOps.PowerBi/Http/MicrosoftHttp.cs";

    /// <summary>The one other network client: it delivers events to addresses an owner entered, and refuses Microsoft's own.</summary>
    private const string WebhookSender = "apps/server/Webhooks/WebhookSender.cs";

    /// <summary>And the mail sender, which only ever connects to the one mail server set in the server's configuration.</summary>
    private const string MailSender = "apps/server/Alerts/Email.cs";

    private static string RepositoryRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    [Fact]
    public void Only_the_pipeline_factory_builds_a_network_client()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();

        foreach (var folder in new[] { "src", Path.Combine("apps", "server") })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/bin/") || relative.Contains("/obj/") || relative == TheOnePlace || relative == WebhookSender || relative == MailSender) continue;

                var text = File.ReadAllText(file);
                offenders.AddRange(NetworkTypes.Where(text.Contains).Select(type => $"{relative}: {type}"));
                // The write assembly may hold a client too, and only over the handler it is handed; it can name none of the types above.
                if (!relative.StartsWith(PowerBiProject) && !relative.StartsWith(WritesProject) && text.Contains(HttpClientType)) offenders.Add($"{relative}: {HttpClientType}");
            }
        }

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void The_webhook_sender_follows_no_redirect_and_cannot_be_pointed_at_microsoft()
    {
        var sender = File.ReadAllText(Path.Combine(RepositoryRoot(), WebhookSender));
        sender.ShouldContain("AllowAutoRedirect = false");
        sender.ShouldContain("UseCookies = false");

        var options = new PbiOps.Server.Webhooks.WebhookOptions(AllowHttp: false, AllowLoopback: false, TimeSpan.FromSeconds(5));
        foreach (var url in new[]
        {
            "https://api.powerbi.com/v1.0/myorg/groups", "https://API.PowerBI.com/x", "https://api.fabric.microsoft.com/v1/workspaces",
            "https://login.microsoftonline.com/common/oauth2/token", "https://management.azure.com/subscriptions", "https://wabi-west-europe-redirect.analysis.windows.net/x",
        })
        {
            PbiOps.Server.Webhooks.WebhookTargets.Validate(url, options).ShouldBe("PBI-Ops does not deliver to Microsoft's own services.", url);
        }
    }

    [Fact]
    public void The_pipeline_factory_turns_redirects_off()
    {
        var factory = File.ReadAllText(Path.Combine(RepositoryRoot(), TheOnePlace));

        factory.ShouldContain("AllowAutoRedirect = false");
        factory.ShouldContain("SocketsHttpHandler", Case.Sensitive, "the scan above must be looking for the right thing");
    }
}
