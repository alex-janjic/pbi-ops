namespace PbiOps.Core.Fleet;

/// <summary>The things a connection must be able to read. Each is checked on its own.</summary>
public static class Capability
{
    /// <summary>A token can be obtained for the identity.</summary>
    public const string SignIn = "sign-in";

    /// <summary>Capacities can be listed.</summary>
    public const string Capacities = "capacities";

    /// <summary>Workspaces, reports, semantic models and access can be listed across the organisation.</summary>
    public const string Inventory = "inventory";

    /// <summary>Data gateways can be listed.</summary>
    public const string Gateways = "gateways";

    /// <summary>Connections (data sources) can be listed.</summary>
    public const string Connections = "connections";

    public static readonly IReadOnlyList<string> All = [SignIn, Capacities, Inventory, Gateways, Connections];
}

public enum CapabilityStatus
{
    /// <summary>Checked and working.</summary>
    Ok,

    /// <summary>Checked and not working. Detail says why.</summary>
    Failed,

    /// <summary>Could not be checked, for example because an earlier check failed.</summary>
    Unknown,
}

/// <summary>The result of checking one capability.</summary>
public sealed class CapabilityResult
{
    public CapabilityResult(string key, CapabilityStatus status, string? detail)
    {
        Key = key;
        Status = status;
        Detail = detail;
    }

    /// <summary>One of the <see cref="Capability"/> keys.</summary>
    public string Key { get; private set; }

    public CapabilityStatus Status { get; private set; }

    /// <summary>What the source answered, in a sentence an operator can act on.</summary>
    public string? Detail { get; private set; }
}
