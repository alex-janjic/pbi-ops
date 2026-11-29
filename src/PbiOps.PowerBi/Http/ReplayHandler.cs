using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PbiOps.PowerBi.Http;

public enum SnapshotMode
{
    /// <summary>Every request goes to Microsoft. The default.</summary>
    Off,

    /// <summary>Requests go to Microsoft and each answer is saved.</summary>
    Record,

    /// <summary>Answers come from saved files. Nothing is sent, and a request with no saved answer fails.</summary>
    Replay,
}

/// <summary>
/// Lets development and tests run against one captured set of answers instead
/// of calling Microsoft again. A snapshot of a real tenant contains real names,
/// so it belongs in the git-ignored .local folder and nowhere else.
/// </summary>
public sealed class ReplayHandler(SnapshotMode mode, string directory) : DelegatingHandler
{
    private sealed record Saved(int Status, string ContentType, string Body);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (mode == SnapshotMode.Off) return await base.SendAsync(request, cancellationToken);

        var route = request.Options.TryGetValue(RequestState.Route, out var name) ? name : "unknown";
        var file = Path.Combine(directory, await FileNameAsync(request, route, cancellationToken));

        if (mode == SnapshotMode.Replay)
        {
            if (!File.Exists(file)) throw new SnapshotMissingException(route, Path.GetFileName(file));

            var saved = JsonSerializer.Deserialize<Saved>(await File.ReadAllTextAsync(file, cancellationToken))!;
            request.Options.Set(RequestState.Replayed, true);
            return new HttpResponseMessage((HttpStatusCode)saved.Status)
            {
                RequestMessage = request,
                Content = new StringContent(saved.Body, Encoding.UTF8, saved.ContentType),
            };
        }

        var response = await base.SendAsync(request, cancellationToken);

        // Only complete, successful answers are worth replaying.
        if (response.IsSuccessStatusCode)
        {
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/json";

            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                file, JsonSerializer.Serialize(new Saved((int)response.StatusCode, contentType, body)), cancellationToken);
        }

        return response;
    }

    /// <summary>One file per distinct request: the route's name plus a hash of the exact address and body.</summary>
    internal static async Task<string> FileNameAsync(HttpRequestMessage request, string route, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var key = $"{request.Method} {request.RequestUri} {body}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        var safe = new string([.. route.Select(c => char.IsLetterOrDigit(c) ? c : '-')]).Trim('-');
        return $"{safe}.{hash}.json";
    }
}
