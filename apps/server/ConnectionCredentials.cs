using Azure.Core;
using Azure.Identity;
using PbiOps.Core.Connections;
using PbiOps.PowerBi;

namespace PbiOps.Server;

/// <summary>
/// The credential a real connection signs in with. There is one place that
/// builds it, so reading and changing always act as the same identity: the one
/// the connection names.
/// </summary>
internal sealed class ConnectionCredentials(AzureCliSignIn azureCli, IIdentitySignIn identities, IdentityOptions identityOptions, ConnectionSecrets secrets)
{
    // One credential per identity for the life of the server, so its token is reused until it nears expiry.
    // The key holds everything a credential is built from: a connection that signs in another way gets a new one.
    private readonly Lock _lock = new();
    private (string Key, TokenCredential Credential)? _cached;

    public TokenCredential For(Connection connection)
    {
        if (connection.Kind == ConnectionKind.AzureCli) return azureCli.Credential;

        var key = $"{connection.Id}|{connection.Kind}|{connection.TenantId}|{connection.ClientId}|{connection.ProtectedSecret}";
        lock (_lock)
        {
            if (_cached is { } cached && cached.Key == key) return cached.Credential;
            var credential = connection.Kind switch
            {
                ConnectionKind.ServicePrincipal => ServicePrincipal(connection),
                ConnectionKind.ManagedIdentity => identities.ForManagedIdentity(connection.ClientId),
                _ => throw new NotSupportedException($"A {connection.Kind} connection does not sign in."),
            };
            _cached = (key, credential);
            return credential;
        }
    }

    private TokenCredential ServicePrincipal(Connection connection)
    {
        if (connection.TenantId is not { } tenantId || connection.ClientId is not { } clientId) return new Missing("The connection does not say which service principal it uses.");

        // A stored secret is the one that was pasted. Without one, the server's own configuration must still name this principal.
        var secret = connection.ProtectedSecret is { } stored
            ? secrets.Unprotect(stored)
            : identityOptions.ServicePrincipal is { } configured && configured.ClientId == clientId && configured.TenantId == tenantId ? configured.ClientSecret : null;

        return secret is null
            ? new Missing(connection.ProtectedSecret is null
                ? "The server's configuration no longer names this service principal. Set PowerBi__ServicePrincipal__TenantId, __ClientId and __ClientSecret, or change how PBI-Ops signs in on the System page."
                : "The stored secret can no longer be read. Enter the secret again on the System page.")
            : identities.ForServicePrincipal(tenantId, clientId, secret);
    }

    /// <summary>Stands in where no credential can be built, so the capability check says why instead of the server failing.</summary>
    private sealed class Missing(string why) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new CredentialUnavailableException(why);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException(why);
    }
}
