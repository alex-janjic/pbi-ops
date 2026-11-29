using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Alerts;
using PbiOps.Data;
using PbiOps.Server.Webhooks;

namespace PbiOps.Server.Alerts;

/// <param name="PublicUrl">The address people open PBI-Ops at. Messages link to the page that shows more when it is set.</param>
/// <param name="Poll">How often the sender looks for messages that are due.</param>
public sealed record AlertOptions(Uri? PublicUrl, TimeSpan Poll)
{
    /// <summary>A path such as /refresh as a full address, or null when the server does not know its own address.</summary>
    public string? LinkTo(string? path) =>
        path is null || PublicUrl is null ? null : new Uri(PublicUrl, path.TrimStart('/')).ToString();

    public static Uri? ParsePublicUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        // A trailing slash makes the links land below the address rather than beside it.
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri + "/");
    }
}

/// <summary>Which Teams addresses an alert may post to. Checked when an alert is added, and again before every message.</summary>
public static class TeamsAddresses
{
    /// <summary>
    /// The hosts Teams gives out for a channel's workflow ("Post to a channel when a webhook request is
    /// received") and for the older incoming-webhook connector. Nothing else on Microsoft's side is posted
    /// to: the only way PBI-Ops talks to Power BI stays its guarded pipeline.
    /// </summary>
    private static readonly string[] Hosts = ["logic.azure.com", "powerplatform.com", "powerautomate.com", "webhook.office.com"];

    /// <summary>Why the address cannot be posted to, in a sentence. Null when it can.</summary>
    public static string? Validate(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > Alert.MaximumAddressLength || !Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri))
        {
            return "Paste the whole address Teams gave for the channel's workflow.";
        }

        if (uri.Scheme != Uri.UriSchemeHttps) return "The address must start with https://.";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "That is not an address Teams gives out.";
        if (!Hosts.Any(x => uri.Host.EndsWith("." + x, StringComparison.OrdinalIgnoreCase)))
        {
            return "That is not an address Teams gives out. In Teams, add the workflow \"Post to a channel when a webhook request is received\" to the channel and paste the address it shows.";
        }

        return uri.AbsolutePath.Length <= 1 ? "Paste the whole address, including the part after the host name." : null;
    }

    public static string Hint(string address) => new Uri(address.Trim()).Host.ToLowerInvariant();
}

/// <summary>Sends one alert message, to Teams or by email, and says how it went.</summary>
internal sealed class AlertSender(WebhookTransport transport, IEmailSender email, ConnectionSecrets secrets, AlertOptions options, TimeProvider time)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public async Task SendAsync(Alert alert, AlertDelivery delivery, CancellationToken cancellationToken)
    {
        var link = options.LinkTo(delivery.Link);
        if (alert.Channel == AlertChannel.Email)
        {
            await EmailAsync(alert, delivery, link, cancellationToken);
        }
        else
        {
            await TeamsAsync(alert, delivery, link, cancellationToken);
        }
    }

    private async Task EmailAsync(Alert alert, AlertDelivery delivery, string? link, CancellationToken cancellationToken)
    {
        var body = new StringBuilder();
        foreach (var line in delivery.Lines) body.Append("- ").AppendLine(line);
        if (link is not null) body.AppendLine().Append("More in PBI-Ops: ").AppendLine(link);
        body.AppendLine().Append("This is the alert \"").Append(alert.Name).AppendLine("\" of PBI-Ops.");

        try
        {
            await email.SendAsync(new EmailMessage(alert.Recipients, "PBI-Ops: " + delivery.Title, body.ToString()), cancellationToken);
            delivery.Delivered(time.GetUtcNow());
        }
        catch (EmailFailedException exception)
        {
            delivery.Failed(exception.Message, time.GetUtcNow());
        }
    }

    private async Task TeamsAsync(Alert alert, AlertDelivery delivery, string? link, CancellationToken cancellationToken)
    {
        var address = alert.ProtectedAddress is null ? null : secrets.Unprotect(alert.ProtectedAddress);
        if (address is null)
        {
            delivery.Failed("Its Teams address can no longer be read. Give the alert its address again.", time.GetUtcNow());
            return;
        }

        if (TeamsAddresses.Validate(address) is { } problem)
        {
            delivery.Failed(problem, time.GetUtcNow());
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new StringContent(TeamsCard.For(delivery, link), Encoding.UTF8, "application/json"),
        };
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);

        try
        {
            using var response = await transport.Invoker.SendAsync(request, patience.Token);
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300) delivery.Delivered(time.GetUtcNow());
            else delivery.Failed(status switch
            {
                >= 300 and < 400 => "Teams answered with a redirect, which is not followed.",
                401 or 403 or 404 => $"Teams answered {status}. The workflow may have been switched off or removed; give the alert a new address.",
                _ => $"Teams answered {status}.",
            }, time.GetUtcNow());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            delivery.Failed("Teams did not answer within 10 seconds.", time.GetUtcNow());
        }
        catch (HttpRequestException)
        {
            delivery.Failed("Teams could not be reached.", time.GetUtcNow());
        }
    }
}

/// <summary>A message as an Adaptive Card, which is what a Teams channel's workflow posts.</summary>
public static class TeamsCard
{
    public static string For(AlertDelivery delivery, string? link)
    {
        var body = new JsonArray
        {
            new JsonObject { ["type"] = "TextBlock", ["text"] = delivery.Title, ["weight"] = "Bolder", ["size"] = "Medium", ["wrap"] = true },
        };
        foreach (var line in delivery.Lines)
        {
            body.Add(new JsonObject { ["type"] = "TextBlock", ["text"] = line, ["wrap"] = true, ["spacing"] = "Small" });
        }

        var card = new JsonObject
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = body,
        };
        if (link is not null)
        {
            card["actions"] = new JsonArray { new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = "Open in PBI-Ops", ["url"] = link } };
        }

        var message = new JsonObject
        {
            ["type"] = "message",
            ["attachments"] = new JsonArray
            {
                new JsonObject { ["contentType"] = "application/vnd.microsoft.card.adaptive", ["contentUrl"] = null, ["content"] = card },
            },
        };
        return message.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }
}

/// <summary>
/// Sends the alert messages that are due, in the background. One that fails is
/// tried again later, a few times with growing gaps, and then given up; it
/// stays on record either way.
/// </summary>
internal sealed class AlertService(IServiceScopeFactory scopes, AlertOptions options, TimeProvider time, ILogger<AlertService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.Poll, stoppingToken);
                await SendDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The alert sender hit an error and carries on.");
            }
        }
    }

    private async Task SendDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<AlertSender>();
        var now = time.GetUtcNow();

        var due = await db.AlertDeliveries.Where(x => x.NextAttemptAt != null && x.NextAttemptAt <= now)
            .OrderBy(x => x.NextAttemptAt).Take(25).ToListAsync(cancellationToken);
        if (due.Count == 0) return;

        var alerts = await db.Alerts.AsNoTracking().ToDictionaryAsync(x => x.Id, cancellationToken);
        foreach (var delivery in due)
        {
            if (!alerts.TryGetValue(delivery.AlertId, out var alert)) continue;
            await sender.SendAsync(alert, delivery, cancellationToken);
            // Saved one by one: a message that got through is never sent again because a later one failed to save.
            await db.SaveChangesAsync(cancellationToken);
            if (delivery.GivenUp) logger.LogWarning("Gave up sending an alert message after {Attempts} attempts: {Error}", delivery.Attempts, delivery.LastError);
        }
    }
}
