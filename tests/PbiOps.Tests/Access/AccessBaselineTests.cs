using PbiOps.Core.Access;
using PbiOps.Core.Fleet;

namespace PbiOps.Tests.Access;

public sealed class AccessBaselineTests
{
    private static readonly Grant Service = new("app-1", "Service", PrincipalKind.App, "Admin");
    private static readonly Grant Admins = new("group-1", "Admins", PrincipalKind.Group, "Admin");
    private static readonly Grant Guest = new("user-9", "Guest", PrincipalKind.User, "Viewer");

    private static Dictionary<Guid, IReadOnlyList<Grant>> Fleet(int count, Func<int, IReadOnlyList<Grant>> grants) =>
        Enumerable.Range(0, count).ToDictionary(_ => Guid.NewGuid(), grants);

    [Fact]
    public void What_most_workspaces_share_is_usual_and_a_uniform_fleet_has_no_exceptions()
    {
        var result = AccessBaseline.Find(Fleet(20, _ => [Service, Admins]));

        result.Usual.Select(x => (x.Grant.DisplayName, x.Workspaces)).ShouldBe([("Admins", 20), ("Service", 20)]);
        result.Exceptions.ShouldBeEmpty();
    }

    [Fact]
    public void An_extra_grant_and_a_missing_grant_are_both_exceptions()
    {
        var fleet = Fleet(20, i => i == 3 ? [Service, Admins, Guest] : i == 7 ? [Service] : [Service, Admins]);

        var result = AccessBaseline.Find(fleet);

        result.Exceptions.Count.ShouldBe(2);
        result.Exceptions.Single(x => x.Extra.Count > 0).Extra.ShouldBe([Guest]);
        result.Exceptions.Single(x => x.Missing.Count > 0).Missing.ShouldBe([Admins]);
    }

    [Fact]
    public void The_same_principal_with_another_role_is_a_different_grant()
    {
        var demoted = Admins with { Role = "Viewer" };

        var result = AccessBaseline.Find(Fleet(10, i => i == 0 ? [Service, demoted] : [Service, Admins]));

        var exception = result.Exceptions.ShouldHaveSingleItem();
        exception.Extra.ShouldBe([demoted]);
        exception.Missing.ShouldBe([Admins]);
    }

    [Fact]
    public void A_grant_on_fewer_than_half_the_workspaces_is_never_usual()
    {
        var result = AccessBaseline.Find(Fleet(10, i => i < 4 ? [Service, Guest] : [Service]));

        result.Usual.Select(x => x.Grant).ShouldBe([Service]);
        result.Exceptions.Count.ShouldBe(4);
    }

    [Fact]
    public void An_empty_fleet_has_no_baseline()
    {
        var result = AccessBaseline.Find(new Dictionary<Guid, IReadOnlyList<Grant>>());

        (result.Usual.Count, result.Exceptions.Count).ShouldBe((0, 0));
    }
}
