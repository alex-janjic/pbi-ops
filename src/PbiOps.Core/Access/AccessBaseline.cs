using PbiOps.Core.Fleet;

namespace PbiOps.Core.Access;

/// <summary>One grant: who, as what, with which role.</summary>
public readonly record struct Grant(string PrincipalId, string DisplayName, PrincipalKind Kind, string Role);

/// <param name="Extra">Grants this workspace has that most do not.</param>
/// <param name="Missing">Grants most workspaces have that this one lacks.</param>
public sealed record AccessException(Guid WorkspaceId, IReadOnlyList<Grant> Extra, IReadOnlyList<Grant> Missing);

/// <param name="Usual">The grants most workspaces share, with how many workspaces have each.</param>
public sealed record AccessBaselineResult(IReadOnlyList<(Grant Grant, int Workspaces)> Usual, IReadOnlyList<AccessException> Exceptions);

/// <summary>
/// Finds what access normally looks like in a fleet (the grants most workspaces
/// share) and which workspaces differ from it. Nothing is declared up front:
/// the usual set is read from the fleet itself.
/// </summary>
public static class AccessBaseline
{
    /// <summary>A grant is "usual" when at least this share of workspaces has it.</summary>
    public const double UsualShare = 0.5;

    public static AccessBaselineResult Find(IReadOnlyDictionary<Guid, IReadOnlyList<Grant>> grantsByWorkspace)
    {
        var total = grantsByWorkspace.Count;
        if (total == 0) return new AccessBaselineResult([], []);

        // Two grants are the same when the same principal has the same role; the display name may differ in case.
        static (string, string) Key(Grant grant) => (grant.PrincipalId, grant.Role);

        var counted = grantsByWorkspace.Values.SelectMany(x => x.DistinctBy(Key))
            .GroupBy(Key).Select(g => (Grant: g.First(), Workspaces: g.Count())).ToList();
        var usual = counted.Where(x => (double)x.Workspaces / total >= UsualShare)
            .OrderByDescending(x => x.Workspaces).ThenBy(x => x.Grant.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var usualKeys = usual.Select(x => Key(x.Grant)).ToHashSet();

        var exceptions = new List<AccessException>();
        foreach (var (workspaceId, grants) in grantsByWorkspace)
        {
            var has = grants.Select(Key).ToHashSet();
            var extra = grants.Where(x => !usualKeys.Contains(Key(x))).DistinctBy(Key).ToList();
            var missing = usual.Where(x => !has.Contains(Key(x.Grant))).Select(x => x.Grant).ToList();
            if (extra.Count > 0 || missing.Count > 0) exceptions.Add(new AccessException(workspaceId, extra, missing));
        }

        return new AccessBaselineResult(usual, exceptions);
    }
}
