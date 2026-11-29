using Azure.Core;
using Azure.Identity;

namespace PbiOps.PowerBi;

/// <summary>A service principal the server was given in its own configuration, so no secret has to be stored.</summary>
/// <param name="ClientSecret">Read from PowerBi__ServicePrincipal__ClientSecret. Never returned by the API or logged.</param>
public sealed record ConfiguredServicePrincipal(Guid TenantId, Guid ClientId, string ClientSecret)
{
    public override string ToString() => $"ConfiguredServicePrincipal {{ TenantId = {TenantId}, ClientId = {ClientId}, ClientSecret = *** }}";
}

/// <param name="ServicePrincipal">Set when the server's configuration names a service principal completely.</param>
/// <param name="ManagedIdentity">True when the operator said the server runs with a managed or workload identity.</param>
/// <param name="ManagedIdentityClientId">The client ID of a user-assigned identity, when one is to be used.</param>
public sealed record IdentityOptions(ConfiguredServicePrincipal? ServicePrincipal, bool ManagedIdentity, Guid? ManagedIdentityClientId);

/// <summary>
/// Builds the credential for the ways of signing in that are not a person:
/// a service principal and a managed identity. Azure.Identity keeps each
/// token until shortly before it expires.
/// </summary>
public interface IIdentitySignIn
{
    TokenCredential ForServicePrincipal(Guid tenantId, Guid clientId, string clientSecret);

    /// <param name="clientId">The client ID of a user-assigned identity. Null for the machine's own.</param>
    TokenCredential ForManagedIdentity(Guid? clientId);
}

public sealed class IdentitySignIn : IIdentitySignIn
{
    public TokenCredential ForServicePrincipal(Guid tenantId, Guid clientId, string clientSecret) =>
        new ClientSecretCredential(tenantId.ToString(), clientId.ToString(), clientSecret);

    public TokenCredential ForManagedIdentity(Guid? clientId)
    {
        // A pod with workload identity is told where its token is; anything else on Azure asks the platform.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE")))
        {
            return new WorkloadIdentityCredential(new WorkloadIdentityCredentialOptions { ClientId = clientId?.ToString() });
        }

        return new ManagedIdentityCredential(clientId is { } id ? ManagedIdentityId.FromUserAssignedClientId(id.ToString()) : ManagedIdentityId.SystemAssigned);
    }
}
