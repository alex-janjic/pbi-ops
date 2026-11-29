using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.Data;
using PbiOps.Data.Changes;

namespace PbiOps.Server.Changes;

/// <summary>A release looked at before it goes out: what its file holds, what changed, and what was checked.</summary>
/// <param name="Since">The release it is compared with. Null when there is none to compare with.</param>
/// <param name="Siblings">Every release of the same report, newest first, this one included.</param>
/// <param name="CustomersOnIt">How many customers a plan last gave this release. What was published by hand is not known.</param>
/// <param name="Environments">Where the release is, environment by environment, first to last. Empty when the naming rule names none.</param>
/// <param name="PromoteTo">The environment after the last one a plan published it in. Null when there is none, or it has not gone anywhere yet.</param>
public sealed record ReleaseReview(
    Release Release, ReleaseFacts Contents, Release? Since, IReadOnlyList<ReleaseChange> Changes, IReadOnlyList<ReleaseCheck> Checks,
    IReadOnlyList<Release> Siblings, int CustomersOnIt, IReadOnlyList<ReleasePlace> Environments, string? PromoteTo);

/// <summary>One environment, and how far a release has got in it.</summary>
/// <param name="Customers">How many customers have a workspace there.</param>
/// <param name="Have">How many of them have the report, in whatever version.</param>
/// <param name="OnIt">How many of them a plan last gave this release.</param>
public sealed record ReleasePlace(string Name, int Customers, int Have, int OnIt);

/// <summary>
/// Reads a release's file and holds it against the fleet as last imported. It asks Power BI nothing and
/// renders nothing, so it is safe to run at any time and on a read-only connection.
/// </summary>
public sealed class ReleaseReviewService(FleetDbContext db, IReleaseStore store, PlanFactsReader reader)
{
    /// <param name="sinceId">The release to compare with. Null for the one uploaded just before.</param>
    /// <param name="environment">The environment it is about to go to, so the checks look at the customers there. Null for every environment.</param>
    public async Task<ReleaseReview?> ReadAsync(
        Connection connection, Guid releaseId, Guid? sinceId, CancellationToken cancellationToken, string? environment = null)
    {
        if (await store.ReadAsync(releaseId, cancellationToken) is not var (release, content) || release.ConnectionId != connection.Id) return null;

        var siblings = await db.Releases.AsNoTracking()
            .Where(x => x.ConnectionId == connection.Id && x.Name == release.Name && x.Kind == release.Kind)
            .OrderByDescending(x => x.UploadedAt).ThenByDescending(x => x.Id).ToListAsync(cancellationToken);
        var since = sinceId is { } asked
            ? siblings.FirstOrDefault(x => x.Id == asked && x.Id != release.Id)
            : siblings.SkipWhile(x => x.Id != release.Id).Skip(1).FirstOrDefault();

        var contents = ReleaseInspector.Read(release.Kind, content);
        var earlier = since is not null && await store.ReadAsync(since.Id, cancellationToken) is var (_, older)
            ? ReleaseInspector.Read(since.Kind, older)
            : null;

        var facts = await reader.ReadAsync(connection, cancellationToken);

        var checks = ReleaseChecks.Run(
            facts, release, contents, earlier, since?.Version,
            [.. siblings.Select(x => new SiblingRelease(x.Id, x.Version, x.Sha256, x.UploadedAt))],
            environment);

        // How far it has got: in each environment, who has the report at all and who a plan last gave this release.
        var on = Publications.On(facts.Publications ?? [], release.Id).Select(x => x.WorkspaceId).ToHashSet();
        var holds = facts.Items.Where(x => x.Name == release.Name && x.Kind == release.Kind).Select(x => x.WorkspaceId).ToHashSet();
        var places = facts.Environments.Select(name =>
        {
            var mains = facts.Mains(name).Values.ToList();
            return new ReleasePlace(name, mains.Count, mains.Count(x => holds.Contains(x.Id)), mains.Count(x => on.Contains(x.Id)));
        }).ToList();

        return new ReleaseReview(
            release, contents, since,
            earlier is null ? [] : ReleaseDiff.Between(earlier, contents),
            checks, siblings, on.Count, places,
            places.LastOrDefault(x => x.OnIt > 0) is { } furthest ? Core.Customers.EnvironmentOrder.After(facts.Environments, furthest.Name) : null);
    }
}
