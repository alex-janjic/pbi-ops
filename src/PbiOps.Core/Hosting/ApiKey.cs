using System.Security.Cryptography;
using System.Text;

namespace PbiOps.Core.Hosting;

public enum ApiKeyScope
{
    /// <summary>Can read: customers, reports, findings, and ask for embed tokens and exports.</summary>
    Read,

    /// <summary>Can also start imports and say which customers are expected.</summary>
    Manage,
}

/// <summary>
/// A key another system uses to call PBI-Ops: the product the reports are
/// shown in, a pipeline, the command line. Only a hash of the key is stored;
/// the key itself is shown once, when it is created.
/// </summary>
public sealed class ApiKey
{
    public const string Marker = "pbiops_";
    public const int MaximumNameLength = 100;

    public Guid Id { get; private set; }

    /// <summary>The tenant the key gives access to, and the only one. Set when it is saved, from the tenant being worked in.</summary>
    public Guid ConnectionId { get; private set; }

    /// <summary>What the key is for, in the owner's words.</summary>
    public string Name { get; private set; } = "";

    /// <summary>The start of the key, enough to recognise it by and nothing to guess the rest from.</summary>
    public string Prefix { get; private set; } = "";

    /// <summary>SHA-256 of the key, in hex.</summary>
    public string Hash { get; private set; } = "";

    public ApiKeyScope Scope { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public string CreatedBy { get; private set; } = "";

    public DateTimeOffset? LastUsedAt { get; private set; }

    private ApiKey() { }

    /// <summary>Makes a new key. The secret is returned here and nowhere else, ever again.</summary>
    public static (ApiKey Key, string Secret) Create(string name, ApiKeyScope scope, string createdBy, DateTimeOffset now)
    {
        // 32 random bytes: far beyond guessing, so a plain fast hash is enough to store it by.
        var secret = Marker + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var key = new ApiKey
        {
            Id = Guid.CreateVersion7(now),
            Name = name,
            Prefix = secret[..(Marker.Length + 6)],
            Hash = HashOf(secret),
            Scope = scope,
            CreatedAt = now,
            CreatedBy = createdBy,
        };
        return (key, secret);
    }

    public static string HashOf(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public void Used(DateTimeOffset now) => LastUsedAt = now;
}
