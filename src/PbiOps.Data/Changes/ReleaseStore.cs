using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Changes;

namespace PbiOps.Data.Changes;

/// <summary>Reads release files from the database, where they are kept so the product stays two containers.</summary>
public sealed class ReleaseStore(FleetDbContext db) : IReleaseStore
{
    public async Task<(Release Release, byte[] Content)?> ReadAsync(Guid releaseId, CancellationToken cancellationToken)
    {
        var release = await db.Releases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == releaseId, cancellationToken);
        if (release is null) return null;
        var content = await db.ReleaseContents.AsNoTracking().Where(x => x.ReleaseId == releaseId).Select(x => x.Content).SingleAsync(cancellationToken);
        return (release, content);
    }
}
