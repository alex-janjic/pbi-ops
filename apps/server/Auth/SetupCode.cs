using System.Security.Cryptography;
using System.Text;

namespace PbiOps.Server.Auth;

/// <summary>
/// The one-time code that proves whoever creates the owner account can read
/// the server log. Without it, the first stranger to reach a fresh
/// installation could claim it. A new code is made on every start unless
/// Setup:Code is configured (for automated installs).
/// </summary>
public sealed class SetupCode
{
    // No 0/O, 1/I/L: the code is read from a log and typed by hand.
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    private const int Length = 8;

    private readonly byte[] _normalized;

    public SetupCode(IConfiguration configuration)
    {
        var configured = configuration["Setup:Code"];
        Display = string.IsNullOrWhiteSpace(configured) ? Generate() : configured.Trim();
        _normalized = Normalize(Display);
    }

    /// <summary>The code as shown in the log, for example K7Q4-M2XD.</summary>
    public string Display { get; }

    public bool Matches(string? candidate) =>
        candidate is not null && CryptographicOperations.FixedTimeEquals(Normalize(candidate), _normalized);

    private static string Generate()
    {
        var characters = RandomNumberGenerator.GetItems<char>(Alphabet, Length);
        return $"{new string(characters, 0, Length / 2)}-{new string(characters, Length / 2, Length / 2)}";
    }

    /// <summary>Case, dashes and spaces do not matter when typing the code. Hashed so every comparison has the same length.</summary>
    private static byte[] Normalize(string code)
    {
        var significant = code.Where(c => !char.IsWhiteSpace(c) && c != '-').Select(char.ToUpperInvariant).ToArray();
        return SHA256.HashData(Encoding.UTF8.GetBytes(significant));
    }
}
