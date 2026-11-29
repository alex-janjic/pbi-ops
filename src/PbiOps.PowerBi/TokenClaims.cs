using System.Text;
using System.Text.Json;

namespace PbiOps.PowerBi;

/// <summary>
/// Reads who an access token was issued to. The token is not verified here: Microsoft verifies it on
/// every request. These values are only ever compared with what was imported, to say something to the
/// operator; nothing is allowed or refused on the strength of them.
/// </summary>
/// <param name="ObjectId">The identity's object ID in Microsoft Entra ("oid").</param>
/// <param name="ClientId">The application the token was issued to ("appid" or "azp").</param>
/// <param name="Account">The account of a person ("upn", "unique_name" or "preferred_username").</param>
public sealed record TokenClaims(string? ObjectId, string? ClientId, string? Account)
{
    public static TokenClaims None { get; } = new(null, null, null);

    public static TokenClaims Read(string? jwt)
    {
        try
        {
            if (string.IsNullOrEmpty(jwt)) return None;
            var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            var root = document.RootElement;

            string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

            return new TokenClaims(Text("oid"), Text("appid") ?? Text("azp"), Text("upn") ?? Text("unique_name") ?? Text("preferred_username"));
        }
        catch (Exception exception) when (exception is FormatException or JsonException or IndexOutOfRangeException or InvalidOperationException)
        {
            return None;
        }
    }
}
