using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Changes;

namespace PbiOps.Data
{
    /// <summary>One change a plan made to the demo fleet, kept so the demo fleet reads back changed.</summary>
    public sealed class SimulatorOperation
    {
        /// <summary>Counts up, so the changes are replayed in the order they were made.</summary>
        public long Id { get; private set; }

        public Guid ConnectionId { get; private set; }

        public FleetOperation Operation { get; private set; } = null!;

        public DateTimeOffset At { get; private set; }

        private SimulatorOperation() { }

        public static SimulatorOperation Create(Guid connectionId, AppliedOperation applied) =>
            new() { ConnectionId = connectionId, Operation = applied.Operation, At = applied.At };
    }
}

namespace PbiOps.Data.Changes
{
    /// <summary>
    /// Keeps the simulator's journal in PostgreSQL. Each call uses its own
    /// short-lived database context, like the API receipt.
    /// </summary>
    public sealed class DbOperationJournal(IServiceScopeFactory scopes) : IOperationJournal
    {
        public async Task<IReadOnlyList<AppliedOperation>> ReadAsync(Guid connectionId, CancellationToken cancellationToken)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var rows = await db.SimulatorOperations.AsNoTracking()
                .Where(x => x.ConnectionId == connectionId).OrderBy(x => x.Id).ToListAsync(cancellationToken);
            return [.. rows.Select(x => new AppliedOperation(x.Operation, x.At))];
        }

        public async Task AppendAsync(Guid connectionId, AppliedOperation operation, CancellationToken cancellationToken)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            db.SimulatorOperations.Add(SimulatorOperation.Create(connectionId, operation));
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
