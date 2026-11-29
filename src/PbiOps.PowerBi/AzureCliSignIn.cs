using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;

namespace PbiOps.PowerBi;

/// <param name="Available">True when the machine running the server has a usable Azure CLI sign-in.</param>
/// <param name="Account">Who is signed in, as the token names them.</param>
/// <param name="Detail">Why it is not available, in a sentence an operator can act on.</param>
public sealed record AzureCliStatus(bool Available, string? Account, Guid? TenantId, string? Detail);

/// <summary>
/// The Azure CLI sign-in of whoever runs the server: the easiest way to connect
/// a real tenant, because there is nothing to register and no secret to store.
/// It works only where the server process can run `az`, so not inside a container.
/// </summary>
public sealed class AzureCliSignIn
{
    public AzureCliSignIn()
        : this(new AzureCliCredential(new AzureCliCredentialOptions { ProcessTimeout = TimeSpan.FromSeconds(30) }))
    {
    }

    /// <summary>For tests: the same behaviour over a stand-in for the Azure CLI.</summary>
    public AzureCliSignIn(TokenCredential credential) => Credential = new CachingCredential(credential);

    /// <summary>An installation that must not use the Azure CLI, such as a container or a test run. It never starts `az`.</summary>
    public static AzureCliSignIn Disabled { get; } = new(new NoCredential());

    private sealed class NoCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException("The Azure CLI sign-in is turned off for this installation.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException("The Azure CLI sign-in is turned off for this installation.");
    }

    /// <summary>One credential for the whole server: it keeps the token until shortly before it expires.</summary>
    public TokenCredential Credential { get; }

    public async Task<AzureCliStatus> DetectAsync(CancellationToken cancellationToken)
    {
        try
        {
            var token = await Credential.GetTokenAsync(new TokenRequestContext([PowerBiFleetReader.PowerBiScope]), cancellationToken);
            var (account, tenantId) = ReadClaims(token.Token);
            return new AzureCliStatus(true, account, tenantId, null);
        }
        catch (CredentialUnavailableException)
        {
            return new AzureCliStatus(false, null, null,
                "No Azure CLI sign-in was found on the machine that runs the server. Run 'az login' there, then check again.");
        }
        catch (AuthenticationFailedException)
        {
            return new AzureCliStatus(false, null, null,
                "The Azure CLI sign-in could not issue a token for Power BI. Run 'az login' again, then check again.");
        }
    }

    /// <summary>
    /// Reads who the token is for, for display only. The token is not verified here:
    /// Microsoft verifies it on every request, and nothing is trusted on the strength of these two values.
    /// </summary>
    internal static (string? Account, Guid? TenantId) ReadClaims(string jwt)
    {
        try
        {
            var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            var root = document.RootElement;

            string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

            var account = Text("upn") ?? Text("unique_name") ?? Text("preferred_username") ?? Text("appid");
            return (account, Guid.TryParse(Text("tid"), out var tenant) ? tenant : null);
        }
        catch (Exception exception) when (exception is FormatException or JsonException or IndexOutOfRangeException)
        {
            return (null, null);
        }
    }

    /// <summary>Asking the Azure CLI for a token starts a process each time; this keeps the answer until it is nearly stale.</summary>
    private sealed class CachingCredential(TokenCredential inner) : TokenCredential
    {
        private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
        private readonly Dictionary<string, AccessToken> _tokens = [];
        private readonly SemaphoreSlim _gate = new(1, 1);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            GetTokenAsync(requestContext, cancellationToken).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            var key = string.Join(' ', requestContext.Scopes);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_tokens.TryGetValue(key, out var cached) && cached.ExpiresOn - Margin > DateTimeOffset.UtcNow) return cached;
                var fresh = await inner.GetTokenAsync(requestContext, cancellationToken);
                _tokens[key] = fresh;
                return fresh;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
