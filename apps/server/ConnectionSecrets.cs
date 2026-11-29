using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace PbiOps.Server;

/// <summary>
/// Encrypts a service principal's client secret before it is stored, with the
/// server's data-protection keys. The keys live in the same database, so this
/// keeps the secret out of backups read as text and out of casual sight; it is
/// not a vault. Giving the secret to the server in its configuration instead
/// keeps it out of the database altogether.
/// </summary>
internal sealed class ConnectionSecrets(IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector = protection.CreateProtector("PBI-Ops.ConnectionSecret.v1");

    public string Protect(string secret) => _protector.Protect(secret);

    /// <summary>Null when the stored value cannot be read, for example after the keys were lost.</summary>
    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
