using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace PbiOps.Cli;

/// <summary>The server said no, or said something that cannot be used. The message is what to tell the person.</summary>
public sealed class RefusedException(string message) : Exception(message);

/// <summary>
/// The PBI-Ops server's host API, signed in with an API key. This is the only
/// place the command line sends anything, and it sends it only to the server it
/// was pointed at.
/// </summary>
internal sealed class FleetApi : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // The network is opened by the first request, so a command that turns out to be written wrongly opens none.
    private readonly Lazy<HttpClient> client;

    public FleetApi(Uri server, string key, Func<HttpMessageHandler> handler, string version)
    {
        // A trailing slash, so a server published below a path keeps that path.
        Server = server.AbsoluteUri.EndsWith('/') ? server : new Uri(server.AbsoluteUri + "/");
        client = new Lazy<HttpClient>(() =>
        {
            var http = new HttpClient(handler()) { BaseAddress = Server, Timeout = TimeSpan.FromSeconds(100) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("pbi-ops-cli", version));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return http;
        });
    }

    private HttpClient Http => client.Value;

    public Uri Server { get; }

    /// <summary>The body of the answer, as the server wrote it.</summary>
    public async Task<string> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync("api/v1/" + path, cancellationToken);
        return await ReadAsync(response, cancellationToken);
    }

    public async Task<string> SendAsync(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, "api/v1/" + path) { Content = JsonContent.Create(body, options: Json) };
        using var response = await Http.SendAsync(request, cancellationToken);
        return await ReadAsync(response, cancellationToken);
    }

    /// <summary>Sends a file as the body of a request, and returns the body of the answer.</summary>
    public async Task<string> UploadAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        using var body = new StreamContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await Http.PostAsync("api/v1/" + path, body, cancellationToken);
        return await ReadAsync(response, cancellationToken);
    }

    /// <summary>A file, with the name the server gave it.</summary>
    public async Task<(byte[] Content, string? FileName)> DownloadAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync("api/v1/" + path, cancellationToken);
        if (!response.IsSuccessStatusCode) throw await RefusalAsync(response, cancellationToken);
        var disposition = response.Content.Headers.ContentDisposition;
        var name = (disposition?.FileNameStar ?? disposition?.FileName)?.Trim('"');
        return (await response.Content.ReadAsByteArrayAsync(cancellationToken), name);
    }

    public static T Read<T>(string body) =>
        JsonSerializer.Deserialize<T>(body, Json) ?? throw new RefusedException("The server sent an empty answer.");

    private static async Task<string> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode) throw await RefusalAsync(response, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        // Something in between answered instead of PBI-Ops, for example a sign-in page of a proxy.
        if (response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
        {
            throw new RefusedException($"{response.RequestMessage?.RequestUri?.GetLeftPart(UriPartial.Authority)} did not answer as a PBI-Ops server. Check the address.");
        }

        return body;
    }

    /// <summary>Why the server refused, from the problem it sent: its title, its detail, and what was wrong with each field.</summary>
    private static async Task<RefusedException> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = problem.RootElement;
            if (root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String) text.Append(title.GetString());
            if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String) text.Append(text.Length > 0 ? " " : "").Append(detail.GetString());
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                text.Clear();
                foreach (var field in errors.EnumerateObject())
                {
                    foreach (var message in field.Value.EnumerateArray()) text.AppendLine(message.GetString());
                }
            }
        }
        catch (JsonException)
        {
            // Not a problem document. The status code below says what there is to say.
        }

        var said = text.ToString().Trim();
        return new RefusedException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "The server did not accept the API key. Check it, and that it has not been revoked.",
            HttpStatusCode.Forbidden => "This key may only read. Use a key that may manage.",
            _ when said.Length > 0 => said,
            HttpStatusCode.NotFound => "The server has nothing at that address. Check the address, and that the server is a current PBI-Ops.",
            _ => $"The server answered {(int)response.StatusCode}.",
        });
    }

    public void Dispose()
    {
        if (client.IsValueCreated) client.Value.Dispose();
    }
}
