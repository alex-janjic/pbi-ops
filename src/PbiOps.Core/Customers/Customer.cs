namespace PbiOps.Core.Customers;

/// <summary>A business customer, worked out from workspace names and confirmed by the operator.</summary>
public sealed class Customer
{
    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    /// <summary>The name in lower case. One customer per key.</summary>
    public string Key { get; private set; } = "";

    public string DisplayName { get; private set; } = "";

    public DateTimeOffset CreatedAt { get; private set; }

    private Customer() { }

    public static Customer Create(Guid connectionId, string key, string displayName, DateTimeOffset now) =>
        new() { Id = Guid.CreateVersion7(now), ConnectionId = connectionId, Key = key, DisplayName = displayName, CreatedAt = now };

    public void Rename(string displayName) => DisplayName = displayName;
}
