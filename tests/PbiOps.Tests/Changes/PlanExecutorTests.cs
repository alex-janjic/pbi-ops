using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.Data;
using PbiOps.Data.Changes;

namespace PbiOps.Tests.Changes;

[Collection(PostgresCollection.Name)]
public sealed class PlanExecutorTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Capacity = Guid.Parse("c0000000-0000-4000-8000-000000000001");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(Now);

    /// <summary>A writer the test scripts: it records what it was asked to do and fails where told to.</summary>
    private sealed class ScriptedWriter(Func<FleetOperation, int, OperationOutcome>? script = null) : IFleetWriter
    {
        public List<(FleetOperation Operation, ConnectionCredential? Credential)> Applied { get; } = [];

        public void Dispose() { }

        public Task<OperationOutcome> ApplyAsync(FleetOperation operation, ConnectionCredential? credential, CancellationToken cancellationToken)
        {
            Applied.Add((operation, credential));
            var outcome = script?.Invoke(operation, Applied.Count(x => x.Operation == operation)) ?? new OperationOutcome();
            return Task.FromResult(outcome);
        }
    }

    /// <summary>The data layer on its own: no server, so nothing else picks the plan up while the test drives it.</summary>
    private async Task<ServiceProvider> BuildAsync()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(_time)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Fleet"] = await postgres.CreateDatabaseAsync() })
                .Build())
            .AddFleetData()
            .BuildServiceProvider();
        await services.InitializeFleetDatabaseAsync(_time, Cancel);
        return services;
    }

    private static StepDraft Create(string customer, int wave = 1) => new(new CreateWorkspace($"W-{customer}", Capacity, "c"), null, customer, wave);

    private static StepDraft Grant(string customer, int createdBy, int wave = 1) => new(
        new GrantAccess(ItemRef.CreatedBy(createdBy), $"W-{customer}", "p", "Admins", PrincipalKind.Group, "Admin"), null, customer, wave);

    private async Task<Guid> StartedPlanAsync(ServiceProvider services, IReadOnlyList<StepDraft> steps, bool pauseAfterFirstWave = false, PlanKind kind = PlanKind.Onboard)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = await db.Connections.SingleOrDefaultAsync(Cancel);
        if (connection is null)
        {
            connection = Connection.CreateSimulator(Now);
            db.Connections.Add(connection);
        }

        var plan = ChangePlan.Create(connection.Id, kind, new PlanDraft("Test plan", steps, []), "owner@example.com", Now, pauseAfterFirstWave);
        plan.Start(Now);
        db.ChangePlans.Add(plan);
        await db.SaveChangesAsync(Cancel);
        return plan.Id;
    }

    private static async Task RunAsync(ServiceProvider services, Guid planId, IFleetWriter writer, IReadOnlyDictionary<string, ConnectionCredential>? credentials = null)
    {
        await using var scope = services.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<PlanExecutor>();
        (await executor.TryClaimAsync(planId, Cancel)).ShouldBeTrue();
        await executor.RunAsync(planId, writer, credentials ?? new Dictionary<string, ConnectionCredential>(), Cancel);
    }

    private static async Task<ChangePlan> PlanAsync(ServiceProvider services, Guid planId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FleetDbContext>().ChangePlans.AsNoTracking().Include(x => x.Steps).SingleAsync(x => x.Id == planId, Cancel);
    }

    private static List<ChangeStepStatus> Statuses(ChangePlan plan) => [.. plan.Steps.OrderBy(x => x.Ordinal).Select(x => x.Status)];

    [Fact]
    public async Task Steps_run_in_order_and_a_later_step_gets_what_an_earlier_one_created()
    {
        await using var services = await BuildAsync();
        var workspaceId = Guid.NewGuid();
        var writer = new ScriptedWriter((operation, _) => operation is CreateWorkspace ? new OperationOutcome(workspaceId) : new OperationOutcome());
        var planId = await StartedPlanAsync(services, [Create("Alder"), Grant("Alder", 1)]);

        await RunAsync(services, planId, writer);

        var plan = await PlanAsync(services, planId);
        (plan.Status, plan.FinishedAt, plan.LeaseUntil, plan.Detail).ShouldBe((PlanStatus.Succeeded, Now, null, null));
        Statuses(plan).ShouldBe([ChangeStepStatus.Done, ChangeStepStatus.Done]);
        plan.Steps.Single(x => x.Ordinal == 1).ResultId.ShouldBe(workspaceId);
        plan.Steps.ShouldAllBe(x => x.Attempts == 1 && x.StartedAt == Now && x.FinishedAt == Now);

        // The writer was handed the real ID, not "whatever step 1 creates".
        writer.Applied.Select(x => x.Operation.Action).ShouldBe(["create-workspace", "grant-access"]);
        ((GrantAccess)writer.Applied[1].Operation).Workspace.ShouldBe(ItemRef.Existing(workspaceId));
        // What is stored still says where the ID comes from, so the plan reads the same before and after.
        ((GrantAccess)plan.Steps.Single(x => x.Ordinal == 2).Operation).Workspace.ShouldBe(ItemRef.CreatedBy(1));
    }

    [Fact]
    public async Task A_failed_step_stops_that_customer_only_and_the_plan_says_what_happened()
    {
        await using var services = await BuildAsync();
        var writer = new ScriptedWriter((operation, _) => operation is CreateWorkspace { WorkspaceName: "W-Birch" }
            ? throw new ChangeFailedException("The capacity is full.")
            : new OperationOutcome(Guid.NewGuid()));
        var planId = await StartedPlanAsync(services, [Create("Alder"), Create("Birch"), Grant("Birch", 2), Grant("Alder", 1), Create("Cedar", wave: 2)]);

        await RunAsync(services, planId, writer);

        var plan = await PlanAsync(services, planId);
        plan.Status.ShouldBe(PlanStatus.Failed);
        plan.Detail.ShouldBe("Wave 1: 1 step failed and 1 was skipped. Nothing after it was started. Continue to try again from there.");
        Statuses(plan).ShouldBe([ChangeStepStatus.Done, ChangeStepStatus.Failed, ChangeStepStatus.Skipped, ChangeStepStatus.Done, ChangeStepStatus.Pending]);
        plan.Steps.Single(x => x.Ordinal == 2).Error.ShouldBe("The capacity is full.");
        plan.Steps.Single(x => x.Ordinal == 3).Error.ShouldBe("An earlier step for the same customer failed.");
        // The next wave was not touched.
        writer.Applied.Select(x => x.Operation).OfType<CreateWorkspace>().Select(x => x.WorkspaceName).ShouldBe(["W-Alder", "W-Birch"]);
    }

    [Fact]
    public async Task Continuing_tries_the_failed_and_skipped_steps_again_and_leaves_the_done_ones_alone()
    {
        await using var services = await BuildAsync();
        var down = true;
        var writer = new ScriptedWriter((operation, _) => operation is CreateWorkspace { WorkspaceName: "W-Birch" } && down
            ? throw new ChangeFailedException("The capacity is full.")
            : new OperationOutcome(Guid.NewGuid()));
        var planId = await StartedPlanAsync(services, [Create("Alder"), Create("Birch"), Grant("Birch", 2)]);
        await RunAsync(services, planId, writer);

        down = false;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            (await db.ChangePlans.Include(x => x.Steps).SingleAsync(Cancel)).Continue();
            await db.SaveChangesAsync(Cancel);
        }

        await RunAsync(services, planId, writer);

        var plan = await PlanAsync(services, planId);
        plan.Status.ShouldBe(PlanStatus.Succeeded);
        Statuses(plan).ShouldAllBe(x => x == ChangeStepStatus.Done);
        plan.Steps.OrderBy(x => x.Ordinal).Select(x => x.Attempts).ShouldBe([1, 2, 1]);
        writer.Applied.Count(x => x.Operation is CreateWorkspace { WorkspaceName: "W-Alder" }).ShouldBe(1);
    }

    [Fact]
    public async Task A_plan_interrupted_mid_step_is_picked_up_again_once_its_hold_runs_out()
    {
        await using var services = await BuildAsync();
        var planId = await StartedPlanAsync(services, [Create("Alder"), Grant("Alder", 1)]);

        // The server "died" while step 1 was running: the step says running, and the plan is held.
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var plan = await db.ChangePlans.Include(x => x.Steps).SingleAsync(Cancel);
            plan.Steps.Single(x => x.Ordinal == 1).Begin(Now);
            plan.Lease(Now.AddMinutes(2));
            await db.SaveChangesAsync(Cancel);

            // While the hold is fresh nobody else may take it.
            (await scope.ServiceProvider.GetRequiredService<PlanExecutor>().TryClaimAsync(planId, Cancel)).ShouldBeFalse();
        }

        _time.Advance(TimeSpan.FromMinutes(3));
        var writer = new ScriptedWriter((_, _) => new OperationOutcome(Guid.NewGuid()));
        await RunAsync(services, planId, writer);

        var after = await PlanAsync(services, planId);
        after.Status.ShouldBe(PlanStatus.Succeeded);
        // The interrupted step was run again, which is why every operation must be safe to repeat.
        after.Steps.OrderBy(x => x.Ordinal).Select(x => x.Attempts).ShouldBe([2, 1]);
        writer.Applied.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_rollout_can_wait_for_a_person_after_its_first_wave()
    {
        await using var services = await BuildAsync();
        var writer = new ScriptedWriter((_, _) => new OperationOutcome(Guid.NewGuid()));
        var planId = await StartedPlanAsync(services, [Create("Alder", 1), Create("Birch", 2), Create("Cedar", 3)], pauseAfterFirstWave: true, PlanKind.Rollout);

        await RunAsync(services, planId, writer);

        var paused = await PlanAsync(services, planId);
        (paused.Status, paused.Detail).ShouldBe((PlanStatus.Paused, "The first wave is done. Check it, then continue with the rest."));
        Statuses(paused).ShouldBe([ChangeStepStatus.Done, ChangeStepStatus.Pending, ChangeStepStatus.Pending]);

        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            (await db.ChangePlans.Include(x => x.Steps).SingleAsync(Cancel)).Continue();
            await db.SaveChangesAsync(Cancel);
        }

        await RunAsync(services, planId, writer);
        (await PlanAsync(services, planId)).Status.ShouldBe(PlanStatus.Succeeded);
        writer.Applied.Count.ShouldBe(3);
    }

    [Fact]
    public async Task A_cancel_request_stops_the_plan_before_its_next_step()
    {
        await using var services = await BuildAsync();
        Guid planId = default;
        var writer = new ScriptedWriter((operation, _) =>
        {
            if (operation is CreateWorkspace { WorkspaceName: "W-Alder" })
            {
                // The operator presses Cancel while the first step is running.
                using var scope = services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
                db.ChangePlans.Where(x => x.Id == planId).ExecuteUpdate(x => x.SetProperty(p => p.CancelRequested, true));
            }

            return new OperationOutcome(Guid.NewGuid());
        });
        planId = await StartedPlanAsync(services, [Create("Alder"), Create("Birch"), Create("Cedar")]);

        await RunAsync(services, planId, writer);

        var plan = await PlanAsync(services, planId);
        (plan.Status, plan.CancelRequested).ShouldBe((PlanStatus.Cancelled, false));
        Statuses(plan).ShouldBe([ChangeStepStatus.Done, ChangeStepStatus.Skipped, ChangeStepStatus.Skipped]);
        writer.Applied.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_busy_service_is_tried_again_and_a_long_wait_fails_the_step_instead()
    {
        await using var services = await BuildAsync();
        var writer = new ScriptedWriter((operation, time) => operation switch
        {
            CreateWorkspace { WorkspaceName: "W-Alder" } when time < 3 => throw new TransientChangeException("Power BI is busy.", TimeSpan.Zero),
            CreateWorkspace { WorkspaceName: "W-Birch" } => throw new TransientChangeException("Power BI asked to wait.", TimeSpan.FromMinutes(30)),
            _ => new OperationOutcome(Guid.NewGuid()),
        });
        var planId = await StartedPlanAsync(services, [Create("Alder"), Create("Birch")]);

        await RunAsync(services, planId, writer);

        var plan = await PlanAsync(services, planId);
        Statuses(plan).ShouldBe([ChangeStepStatus.Done, ChangeStepStatus.Failed]);
        writer.Applied.Count(x => x.Operation is CreateWorkspace { WorkspaceName: "W-Alder" }).ShouldBe(3);
        writer.Applied.Count(x => x.Operation is CreateWorkspace { WorkspaceName: "W-Birch" }).ShouldBe(1);
        plan.Steps.Single(x => x.Ordinal == 2).Error.ShouldBe("Power BI asked to wait. Try again in 30 minutes.");
    }

    [Fact]
    public async Task An_unexpected_error_is_kept_out_of_what_the_operator_sees()
    {
        await using var services = await BuildAsync();
        var writer = new ScriptedWriter((_, _) => throw new InvalidOperationException("Host=db-internal-7;Password=hunter2"));
        var planId = await StartedPlanAsync(services, [Create("Alder")]);

        await RunAsync(services, planId, writer);

        var plan = await PlanAsync(services, planId);
        plan.Status.ShouldBe(PlanStatus.Failed);
        plan.Steps.Single().Error.ShouldBe("An unexpected error stopped this step. The server log has the details.");
        plan.Detail.ShouldBe("1 step failed. Nothing after it was started. Continue to try again from there.");
    }

    [Fact]
    public async Task A_credential_reaches_only_the_step_that_creates_its_connection_and_is_never_stored()
    {
        await using var services = await BuildAsync();
        var writer = new ScriptedWriter((_, _) => new OperationOutcome(Guid.NewGuid()));
        var planId = await StartedPlanAsync(services,
        [
            Create("Alder"),
            new StepDraft(new CreateConnection("W-Alder-Pg", "PostgreSql", null, null, "h;d", "Basic"), null, "Alder"),
            new StepDraft(new CreateConnection("W-Alder-Odbc", "Odbc", null, null, "h;d", "Basic"), null, "Alder"),
        ]);

        await RunAsync(services, planId, writer, new Dictionary<string, ConnectionCredential> { ["W-Alder-Pg"] = new("reporting", "s3cret-value") });

        writer.Applied.Select(x => x.Credential?.Username).ShouldBe([null, "reporting", null]);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var stored = await db.Database.SqlQuery<string>($"select operation::text as \"Value\" from change_step").ToListAsync(Cancel);
        stored.ShouldAllBe(x => !x.Contains("s3cret") && !x.Contains("reporting"));
    }

    [Fact]
    public async Task Only_one_plan_can_be_running_at_a_time()
    {
        await using var services = await BuildAsync();
        await StartedPlanAsync(services, [Create("Alder")]);

        await Should.ThrowAsync<DbUpdateException>(() => StartedPlanAsync(services, [Create("Birch")]));
    }
}
