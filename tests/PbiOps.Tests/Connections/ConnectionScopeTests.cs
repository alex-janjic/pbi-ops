using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;

namespace PbiOps.Tests.Connections;

/// <summary>The scope a connection hands to the guard is exactly what the operator chose.</summary>
public sealed class ConnectionScopeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly CapacityInfo A = new(Guid.NewGuid(), "a", "A1", "West Europe", "Active", null);
    private static readonly CapacityInfo B = new(Guid.NewGuid(), "b", "A2", "West Europe", "Active", null);

    [Fact]
    public void A_new_connection_allows_no_capacity()
    {
        var connection = Connection.CreateAzureCli(null, null, Now);

        connection.Scope.ShouldBeEmpty();
        connection.ReadScope.AllowsCapacity(A.Id).ShouldBeFalse();
        connection.ReadScope.AllowsCapacity(Guid.Empty).ShouldBeFalse();
    }

    [Fact]
    public void Only_chosen_capacities_are_allowed_and_no_workspace_is()
    {
        var connection = Connection.CreateAzureCli(null, null, Now);

        connection.SetScope([A]);

        connection.ReadScope.AllowsCapacity(A.Id).ShouldBeTrue();
        connection.ReadScope.AllowsCapacity(B.Id).ShouldBeFalse();
        connection.ReadScope.AllowsWorkspace(Guid.NewGuid()).ShouldBeFalse("workspaces come into scope when they are imported");
    }

    [Fact]
    public void Setting_the_scope_replaces_it_and_keeps_the_latest_names()
    {
        var connection = Connection.CreateAzureCli(null, null, Now);
        connection.SetScope([A, B]);
        var keptRow = connection.Scope.Single(x => x.CapacityId == B.Id);

        connection.SetScope([B with { Name = "b-renamed" }, B]);

        connection.Scope.ShouldHaveSingleItem().ShouldBeSameAs(keptRow);
        keptRow.Name.ShouldBe("b-renamed");
        connection.ReadScope.AllowsCapacity(A.Id).ShouldBeFalse();
    }
}
