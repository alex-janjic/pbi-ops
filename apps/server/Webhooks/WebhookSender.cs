using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using PbiOps.Core.Hosting;

namespace PbiOps.Server.Webhooks;

/// <param name="AllowHttp">True to deliver to plain http addresses. For development; a delivery is signed either way, but is not private over http.</param>
/// <param name="AllowLoopback">True to deliver to this machine itself, where the receiving product runs next to PBI-Ops.</param>
/// <param name="Poll">How often the sender looks for deliveries that are due.</param>
public sealed record WebhookOptions(bool AllowHttp, bool AllowLoopback, TimeSpan Poll);

/// <summary>Which addresses PBI-Ops delivers to. Checked when a webhook is added, and again at the moment of connecting.</summary>
public static class WebhookTargets
{
    /// <summary>
    /// Microsoft's own services. The only way PBI-Ops talks to Power BI is its guarded pipeline;
    /// a webhook must never be a second way.
    /// </summary>
    private static readonly string[] Microsoft =
        ["powerbi.com", "fabric.microsoft.com", "analysis.windows.net", "microsoftonline.com", "microsoft.com", "windows.net", "azure.com"];

    /// <summary>Why the address cannot be delivered to, in a sentence. Null when it can.</summary>
    public static string? Validate(string? url, WebhookOptions options)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > Webhook.MaximumUrlLength || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return "Enter a full address, like https://portal.example.com/hooks/pbi-ops.";
        }

        if (uri.Scheme != Uri.UriSchemeHttps && !(options.AllowHttp && uri.Scheme == Uri.UriSchemeHttp)) return "The address must start with https://.";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "Leave any user name and password out of the address. Deliveries are signed instead.";
        if (Microsoft.Any(x => uri.Host.Equals(x, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + x, StringComparison.OrdinalIgnoreCase)))
        {
            return "PBI-Ops does not deliver to Microsoft's own services.";
        }

        return IPAddress.TryParse(uri.Host, out var address) && !IsAllowed(address, options) ? "That address is not one PBI-Ops delivers to." : null;
    }

    /// <summary>
    /// Private networks are allowed, because that is where the receiving product usually lives. The
    /// link-local range is never allowed: it is where cloud platforms keep a machine's own credentials.
    /// </summary>
    public static bool IsAllowed(IPAddress address, WebhookOptions options)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return options.AllowLoopback;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast)) return false;
        if (address.IsIPv6LinkLocal || address.IsIPv6Multicast) return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            // 169.254.0.0/16 (link-local, cloud metadata) and 224.0.0.0/4 (multicast).
            if (bytes[0] == 169 && bytes[1] == 254) return false;
            if (bytes[0] >= 224) return false;
        }

        return true;
    }
}

/// <summary>
/// The one place, apart from the Power BI pipeline, where the product opens a
/// network connection: to deliver events to the addresses an owner entered. It
/// follows no redirect, carries no cookies or credentials, and checks the
/// address it is really connecting to, so a name cannot be pointed somewhere
/// else between being entered and being used.
/// </summary>
public sealed class WebhookTransport(HttpMessageInvoker invoker) : IDisposable
{
    public HttpMessageInvoker Invoker { get; } = invoker;

    public void Dispose() => Invoker.Dispose();

    public static WebhookTransport Create(WebhookOptions options) => new(new HttpMessageInvoker(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = async (context, cancellationToken) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
            var allowed = addresses.Where(x => WebhookTargets.IsAllowed(x, options)).ToArray();
            if (allowed.Length == 0) throw new HttpRequestException("That address is not one PBI-Ops delivers to.");

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    }));
}

/// <summary>Sends one delivery and says how it went.</summary>
internal sealed class WebhookSender(WebhookTransport transport, WebhookOptions options, ConnectionSecrets secrets, TimeProvider time)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly string Agent =
        "PBI-Ops/" + (typeof(WebhookSender).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0");

    public async Task SendAsync(Webhook webhook, WebhookDelivery delivery, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();

        // An address that was fine when it was entered may not be allowed any more, for example after a setting changed.
        if (WebhookTargets.Validate(webhook.Url, options) is { } problem)
        {
            delivery.Failed(null, problem, now);
            return;
        }

        if (secrets.Unprotect(webhook.ProtectedSecret) is not { } secret)
        {
            delivery.Failed(null, "Its signing secret can no longer be read. Remove the webhook and add it again.", now);
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, webhook.Url) { Content = new StringContent(delivery.Payload, Encoding.UTF8, "application/json") };
        var timestamp = now.ToUnixTimeSeconds();
        request.Headers.TryAddWithoutValidation("User-Agent", Agent);
        request.Headers.TryAddWithoutValidation("X-PbiOps-Event", delivery.Event);
        request.Headers.TryAddWithoutValidation("X-PbiOps-Delivery", delivery.Id.ToString());
        request.Headers.TryAddWithoutValidation("X-PbiOps-Timestamp", timestamp.ToString());
        request.Headers.TryAddWithoutValidation("X-PbiOps-Signature", Webhook.Sign(secret, timestamp, delivery.Payload));

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);

        try
        {
            using var response = await transport.Invoker.SendAsync(request, patience.Token);
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300) delivery.Delivered(status, time.GetUtcNow());
            else delivery.Failed(status, status is >= 300 and < 400 ? "It answered with a redirect, which is not followed." : $"It answered {status}.", time.GetUtcNow());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            delivery.Failed(null, "It did not answer within 10 seconds.", time.GetUtcNow());
        }
        catch (HttpRequestException exception)
        {
            delivery.Failed(null, exception.Message.Contains("not one PBI-Ops delivers to") ? exception.Message : "It could not be reached.", time.GetUtcNow());
        }
    }
}
