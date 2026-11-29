namespace PbiOps.Core.Operators;

public enum OperatorRole
{
    /// <summary>Can do everything, including managing who else may sign in, and connecting and disconnecting Power BI.</summary>
    Owner,

    /// <summary>Runs the fleet day to day: imports, rulings, plans. Cannot manage people or the connection.</summary>
    Operator,

    /// <summary>Can read everything and change nothing.</summary>
    Viewer,
}

/// <summary>A person who signs in to PBI-Ops.</summary>
public sealed class Operator
{
    public const int MinimumPasswordLength = 12;
    public const int MaximumPasswordLength = 256;
    public const int MaximumEmailLength = 254;

    public Guid Id { get; private set; }

    /// <summary>Trimmed and lower-cased, so two spellings of one address are one operator.</summary>
    public string Email { get; private set; } = "";

    /// <summary>Empty for someone who only ever signs in through the organisation's single sign-on.</summary>
    public string PasswordHash { get; private set; } = "";

    public OperatorRole Role { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? LastSignedInAt { get; private set; }

    private Operator() { }

    public static Operator Create(string email, OperatorRole role, DateTimeOffset now) =>
        new() { Id = Guid.CreateVersion7(now), Email = NormalizeEmail(email), Role = role, CreatedAt = now };

    public bool HasPassword => PasswordHash.Length > 0;

    public void SetPasswordHash(string passwordHash) => PasswordHash = passwordHash;

    public void ChangeRole(OperatorRole role) => Role = role;

    public void RecordSignIn(DateTimeOffset now) => LastSignedInAt = now;

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>A light check: one @, something on both sides, no spaces. The real proof is a person signing in.</summary>
    public static bool IsPlausibleEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var value = email.Trim();
        if (value.Length > MaximumEmailLength || value.Any(char.IsWhiteSpace)) return false;
        var at = value.IndexOf('@');
        return at > 0 && at == value.LastIndexOf('@') && at < value.Length - 1;
    }
}

/// <summary>
/// One line of the audit log: who asked PBI-Ops to do what, and how it was
/// answered. It holds no request body, so no password, secret or file is in it.
/// </summary>
public sealed class AuditEvent
{
    public const int MaximumActorLength = 320;

    public Guid Id { get; private set; }

    public DateTimeOffset At { get; private set; }

    /// <summary>The operator's email, or the name of an API key, or the address tried at a failed sign-in.</summary>
    public string Actor { get; private set; } = "";

    /// <summary>What was asked, by the API operation's name, for example "ApplyPlan".</summary>
    public string Action { get; private set; } = "";

    /// <summary>What was asked in a sentence, as the API describes the operation.</summary>
    public string Summary { get; private set; } = "";

    public string Method { get; private set; } = "";

    /// <summary>The path of the request. Paths hold IDs, never names or secrets.</summary>
    public string Path { get; private set; } = "";

    /// <summary>The HTTP status it was answered with.</summary>
    public int Status { get; private set; }

    private AuditEvent() { }

    public static AuditEvent Create(DateTimeOffset at, string actor, string action, string summary, string method, string path, int status) => new()
    {
        Id = Guid.CreateVersion7(at),
        At = at,
        Actor = Cut(actor, MaximumActorLength),
        Action = Cut(action, 100),
        Summary = Cut(summary, 500),
        Method = Cut(method, 16),
        Path = Cut(path, 300),
        Status = status,
    };

    private static string Cut(string value, int length) => value.Length <= length ? value : value[..length];
}
