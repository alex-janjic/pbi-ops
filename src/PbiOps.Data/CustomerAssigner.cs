using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Customers;

namespace PbiOps.Data;

/// <param name="Customers">Customers after the rule was applied.</param>
/// <param name="Unmatched">Workspaces whose names do not follow the rule.</param>
public sealed record AssignmentResult(int Customers, int Unmatched);

/// <summary>
/// Applies the confirmed naming rule: every workspace is given its customer,
/// customers are created as needed, and customers left without a workspace go.
/// Running it again with the same rule and the same workspaces changes nothing.
/// </summary>
public sealed class CustomerAssigner(FleetDbContext db, TimeProvider time)
{
    public async Task<AssignmentResult> ApplyAsync(Guid connectionId, NamingRule rule, CancellationToken cancellationToken)
    {
        var workspaces = await db.Workspaces.Where(x => x.ConnectionId == connectionId && x.RemovedAt == null).ToListAsync(cancellationToken);
        var customers = await db.Customers.Where(x => x.ConnectionId == connectionId).ToDictionaryAsync(x => x.Key, cancellationToken);
        var now = time.GetUtcNow();
        var used = new HashSet<string>();
        var unmatched = 0;

        foreach (var (workspace, match) in workspaces.Select(w => (w, rule.Match(w.Name))))
        {
            if (match is null)
            {
                workspace.AssignTo(null, null);
                unmatched++;
                continue;
            }

            if (!customers.TryGetValue(match.Key, out var customer))
            {
                customer = Customer.Create(connectionId, match.Key, match.DisplayName, now);
                customers[match.Key] = customer;
                db.Customers.Add(customer);
            }
            else if (used.Add(match.Key))
            {
                customer.Rename(match.DisplayName);
            }

            used.Add(match.Key);
            workspace.AssignTo(customer.Id, match.Environment);
        }

        db.Customers.RemoveRange(customers.Values.Where(x => !used.Contains(x.Key)));
        await db.SaveChangesAsync(cancellationToken);
        return new AssignmentResult(used.Count, unmatched);
    }
}
