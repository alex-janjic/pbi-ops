using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Alerts;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Freshness;
using PbiOps.Core.Hosting;
using PbiOps.Core.Installations;
using PbiOps.Core.Operators;
using PbiOps.Core.Requests;
using PbiOps.Core.Usage;

namespace PbiOps.Data;

public sealed class FleetDbContext(DbContextOptions<FleetDbContext> options, TenantContext? tenant = null)
    : DbContext(options), IDataProtectionKeyContext
{
    /// <summary>The tenant every query of tenant data is filtered to. Null: none is chosen, and nothing is filtered.</summary>
    public Guid? CurrentConnectionId => tenant?.ConnectionId;

    public DbSet<Installation> Installations => Set<Installation>();

    public DbSet<Operator> Operators => Set<Operator>();

    /// <summary>Keys other systems call PBI-Ops with. Only their hashes are kept.</summary>
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<Webhook> Webhooks => Set<Webhook>();

    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    public DbSet<Alert> Alerts => Set<Alert>();

    public DbSet<AlertDelivery> AlertDeliveries => Set<AlertDelivery>();

    /// <summary>The customers the host product says should exist.</summary>
    public DbSet<ExpectedCustomer> ExpectedCustomers => Set<ExpectedCustomer>();

    /// <summary>The findings open after the last import, so the next one can tell what changed.</summary>
    public DbSet<KnownFinding> KnownFindings => Set<KnownFinding>();

    /// <summary>The workspaces PBI-Ops itself created in a real estate.</summary>
    public DbSet<ManagedWorkspace> ManagedWorkspaces => Set<ManagedWorkspace>();

    /// <summary>Who asked PBI-Ops to do what.</summary>
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<Connection> Connections => Set<Connection>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<CatalogDecision> CatalogDecisions => Set<CatalogDecision>();

    public DbSet<Pack> Packs => Set<Pack>();

    public DbSet<PackAssignment> PackAssignments => Set<PackAssignment>();

    public DbSet<FindingDismissal> FindingDismissals => Set<FindingDismissal>();

    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();

    public DbSet<ChangePlan> ChangePlans => Set<ChangePlan>();

    public DbSet<ChangeStep> ChangeSteps => Set<ChangeStep>();

    public DbSet<Release> Releases => Set<Release>();

    public DbSet<ReleaseContent> ReleaseContents => Set<ReleaseContent>();

    /// <summary>What plans did to the demo fleet. Empty for a real connection.</summary>
    public DbSet<SimulatorOperation> SimulatorOperations => Set<SimulatorOperation>();

    public DbSet<Workspace> Workspaces => Set<Workspace>();

    public DbSet<Report> Reports => Set<Report>();

    public DbSet<SemanticModel> SemanticModels => Set<SemanticModel>();

    public DbSet<WorkspaceAccess> WorkspaceAccess => Set<WorkspaceAccess>();

    public DbSet<Gateway> Gateways => Set<Gateway>();

    public DbSet<DataConnection> DataConnections => Set<DataConnection>();

    public DbSet<ModelDatasource> ModelDatasources => Set<ModelDatasource>();

    /// <summary>How often each report was used, per day. Counts only.</summary>
    public DbSet<ReportUsage> ReportUsage => Set<ReportUsage>();

    /// <summary>The days of Power BI's activity log that have been read.</summary>
    public DbSet<UsageDay> UsageDays => Set<UsageDay>();

    /// <summary>Power BI subscriptions on imported reports, read per owner.</summary>
    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    /// <summary>The people whose subscriptions are read, and when they last were.</summary>
    public DbSet<SubscriptionOwner> SubscriptionOwners => Set<SubscriptionOwner>();

    /// <summary>How old each customer's data was at each import.</summary>
    public DbSet<FreshnessSample> FreshnessSamples => Set<FreshnessSample>();

    /// <summary>The promises semantic models have of their own, by name.</summary>
    public DbSet<ModelPromise> ModelPromises => Set<ModelPromise>();

    /// <summary>The API receipt: every request made, or refused, to Microsoft.</summary>
    public DbSet<MicrosoftRequest> MicrosoftRequests => Set<MicrosoftRequest>();

    /// <summary>Keys that sign the session cookie, kept here so sessions survive a restart.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Installation>(installation =>
        {
            installation.ToTable("installation", table =>
                table.HasCheckConstraint("ck_installation_singleton", $"id = {Installation.SingletonId}"));
            installation.HasKey(x => x.Id);
            installation.Property(x => x.Id).ValueGeneratedNever();
            installation.Ignore(x => x.IsSetupCompleted);
            installation.Property(x => x.Approval).HasConversion<string>().HasMaxLength(16).HasDefaultValueSql("'Off'");
        });

        modelBuilder.Entity<Operator>(op =>
        {
            op.ToTable("operator");
            op.HasKey(x => x.Id);
            op.Property(x => x.Id).ValueGeneratedNever();
            op.Property(x => x.Email).HasMaxLength(Operator.MaximumEmailLength);
            op.HasIndex(x => x.Email).IsUnique();
            op.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
            op.Ignore(x => x.HasPassword);
        });

        modelBuilder.Entity<ApiKey>(key =>
        {
            key.ToTable("api_key");
            key.HasKey(x => x.Id);
            key.Property(x => x.Id).ValueGeneratedNever();
            key.Property(x => x.Name).HasMaxLength(ApiKey.MaximumNameLength);
            key.Property(x => x.Prefix).HasMaxLength(32);
            key.Property(x => x.Hash).HasMaxLength(64);
            key.Property(x => x.Scope).HasConversion<string>().HasMaxLength(16);
            key.Property(x => x.CreatedBy).HasMaxLength(320);
            key.HasIndex(x => x.Hash).IsUnique();
            key.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Webhook>(webhook =>
        {
            webhook.ToTable("webhook");
            webhook.HasKey(x => x.Id);
            webhook.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            webhook.Property(x => x.Id).ValueGeneratedNever();
            webhook.Property(x => x.Url).HasMaxLength(Webhook.MaximumUrlLength);
            webhook.Property(x => x.ProtectedSecret).HasMaxLength(2000);
            webhook.Property(x => x.CreatedBy).HasMaxLength(320);
        });

        modelBuilder.Entity<WebhookDelivery>(delivery =>
        {
            delivery.ToTable("webhook_delivery");
            delivery.HasKey(x => x.Id);
            delivery.Property(x => x.Id).ValueGeneratedNever();
            delivery.Property(x => x.Event).HasMaxLength(64);
            delivery.Property(x => x.LastError).HasMaxLength(300);
            delivery.Ignore(x => x.GivenUp);
            delivery.HasOne<Webhook>().WithMany().HasForeignKey(x => x.WebhookId).OnDelete(DeleteBehavior.Cascade);
            // The sender asks for what is due; the screen asks for an address's newest.
            delivery.HasIndex(x => x.NextAttemptAt);
            delivery.HasIndex(x => new { x.WebhookId, x.CreatedAt });
        });

        modelBuilder.Entity<Alert>(alert =>
        {
            alert.ToTable("alert");
            alert.HasKey(x => x.Id);
            alert.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            alert.Property(x => x.Id).ValueGeneratedNever();
            alert.Property(x => x.Name).HasMaxLength(Alert.MaximumNameLength);
            alert.Property(x => x.Channel).HasConversion<string>().HasMaxLength(16);
            alert.Property(x => x.ProtectedAddress).HasMaxLength(4000);
            alert.Property(x => x.AddressHint).HasMaxLength(255);
            alert.Property(x => x.CreatedBy).HasMaxLength(320);
        });

        modelBuilder.Entity<AlertDelivery>(delivery =>
        {
            delivery.ToTable("alert_delivery");
            delivery.HasKey(x => x.Id);
            delivery.Property(x => x.Id).ValueGeneratedNever();
            delivery.Property(x => x.Topic).HasMaxLength(64);
            delivery.Property(x => x.Title).HasMaxLength(AlertDelivery.MaximumTitleLength);
            delivery.Property(x => x.Link).HasMaxLength(500);
            delivery.Property(x => x.LastError).HasMaxLength(300);
            delivery.Ignore(x => x.GivenUp);
            delivery.HasOne<Alert>().WithMany().HasForeignKey(x => x.AlertId).OnDelete(DeleteBehavior.Cascade);
            delivery.HasIndex(x => x.NextAttemptAt);
            delivery.HasIndex(x => new { x.AlertId, x.CreatedAt });
        });

        modelBuilder.Entity<ExpectedCustomer>(expected =>
        {
            expected.ToTable("expected_customer");
            expected.HasKey(x => new { x.ConnectionId, x.Key });
            expected.Property(x => x.Key).HasMaxLength(ExpectedCustomer.MaximumNameLength);
            expected.Property(x => x.Name).HasMaxLength(ExpectedCustomer.MaximumNameLength);
            expected.Property(x => x.ExternalId).HasMaxLength(200);
            expected.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ManagedWorkspace>(managed =>
        {
            managed.ToTable("managed_workspace");
            managed.HasKey(x => new { x.ConnectionId, x.WorkspaceId });
            managed.Property(x => x.Name).HasMaxLength(ManagedWorkspace.MaximumNameLength);
            // Disconnecting forgets them: what a connection may change is decided afresh when it is made.
            managed.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<KnownFinding>(known =>
        {
            known.ToTable("known_finding");
            known.HasKey(x => new { x.ConnectionId, x.Key });
            known.Property(x => x.Key).HasMaxLength(FindingDismissal.MaximumKeyLength);
            known.Property(x => x.Rule).HasMaxLength(64);
            known.Property(x => x.SubjectName).HasMaxLength(400);
            known.Property(x => x.Customer).HasMaxLength(400);
            known.Property(x => x.Text).HasMaxLength(1000);
            known.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditEvent>(audit =>
        {
            audit.ToTable("audit_event");
            audit.HasKey(x => x.Id);
            audit.Property(x => x.Id).ValueGeneratedNever();
            audit.Property(x => x.Actor).HasMaxLength(AuditEvent.MaximumActorLength);
            audit.Property(x => x.Action).HasMaxLength(100);
            audit.Property(x => x.Summary).HasMaxLength(500);
            audit.Property(x => x.Method).HasMaxLength(16);
            audit.Property(x => x.Path).HasMaxLength(300);
            audit.HasIndex(x => x.At);
        });

        modelBuilder.Entity<Connection>(connection =>
        {
            // The database refuses a mode it does not know, so a mistyped value can never be read as one that allows more.
            connection.ToTable("connection", table => table.HasCheckConstraint(
                "ck_connection_mode", $"mode in ({string.Join(", ", Enum.GetNames<ConnectionMode>().Select(x => $"'{x}'"))})"));
            connection.HasKey(x => x.Id);
            connection.Property(x => x.Id).ValueGeneratedNever();
            connection.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            connection.Property(x => x.Mode).HasConversion<string>().HasMaxLength(32);
            connection.Property(x => x.DisplayName).HasMaxLength(200);
            connection.Property(x => x.Account).HasMaxLength(320);
            connection.Property(x => x.ProtectedSecret).HasMaxLength(4000);
            connection.Ignore(x => x.IsReady);
            connection.Ignore(x => x.ReadScope);
            connection.OwnsOne(x => x.NamingRule, rule =>
            {
                rule.ToJson("naming_rule");
                rule.OwnsMany(x => x.Prefixes);
            });
            connection.OwnsOne(x => x.BindingRule, rule => rule.ToJson("binding_rule"));
            // Connections stored before the order could be stated have none, and read it off the names.
            connection.Property(x => x.EnvironmentOrder).HasDefaultValueSql("'{}'");
            connection.OwnsMany(x => x.Gateways, gateway => gateway.ToJson("gateways"));
            connection.OwnsMany(x => x.Templates, template => template.ToJson("templates"));
            connection.OwnsMany(x => x.Scope, capacity =>
            {
                capacity.ToTable("connection_capacity");
                capacity.WithOwner().HasForeignKey("ConnectionId");
                capacity.HasKey("ConnectionId", nameof(ScopedCapacity.CapacityId));
                capacity.Property(x => x.CapacityId).ValueGeneratedNever();
                capacity.Property(x => x.Name).HasMaxLength(200);
                capacity.Property(x => x.Sku).HasMaxLength(50);
                capacity.Property(x => x.Region).HasMaxLength(100);
            });
            connection.OwnsMany(x => x.Capabilities, capability =>
            {
                capability.ToJson("capabilities");
                capability.Property(x => x.Status).HasConversion<string>();
            });
        });

        modelBuilder.Entity<Customer>(customer =>
        {
            customer.ToTable("customer");
            customer.HasKey(x => x.Id);
            customer.Property(x => x.Id).ValueGeneratedNever();
            customer.Property(x => x.Key).HasMaxLength(400);
            customer.Property(x => x.DisplayName).HasMaxLength(400);
            customer.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            customer.HasIndex(x => new { x.ConnectionId, x.Key }).IsUnique();
        });

        modelBuilder.Entity<CatalogDecision>(decision =>
        {
            decision.ToTable("catalog_decision");
            decision.HasKey(x => new { x.ConnectionId, x.Name, x.Kind });
            decision.Property(x => x.Name).HasMaxLength(400);
            decision.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            decision.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FindingDismissal>(dismissal =>
        {
            dismissal.ToTable("finding_dismissal");
            dismissal.HasKey(x => new { x.ConnectionId, x.Key });
            dismissal.Property(x => x.Key).HasMaxLength(FindingDismissal.MaximumKeyLength);
            dismissal.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SyncRun>(run =>
        {
            run.ToTable("sync_run");
            run.HasKey(x => x.Id);
            run.Property(x => x.Id).ValueGeneratedNever();
            run.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            run.Property(x => x.Error).HasMaxLength(500);
            run.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            // At most one import runs at a time; the database enforces it.
            // One import at a time per tenant; tenants import side by side.
            run.HasIndex(x => x.ConnectionId).IsUnique().HasFilter("status = 'Running'").HasDatabaseName("ux_sync_run_single_running");
            run.HasIndex(x => x.StartedAt);
            run.OwnsMany(x => x.Steps, step =>
            {
                step.ToJson("steps");
                step.Property(x => x.Status).HasConversion<string>();
            });
        });

        modelBuilder.Entity<Pack>(pack =>
        {
            pack.ToTable("pack");
            pack.HasKey(x => x.Id);
            pack.Property(x => x.Id).ValueGeneratedNever();
            pack.Property(x => x.Name).HasMaxLength(Pack.MaximumNameLength);
            pack.OwnsMany(x => x.Items, item => item.ToJson("items"));
            pack.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            pack.HasIndex(x => new { x.ConnectionId, x.Name }).IsUnique();
        });

        modelBuilder.Entity<PackAssignment>(assignment =>
        {
            assignment.ToTable("pack_customer");
            assignment.HasKey(x => new { x.PackId, x.CustomerKey });
            assignment.Property(x => x.CustomerKey).HasMaxLength(400);
            assignment.HasOne<Pack>().WithMany().HasForeignKey(x => x.PackId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChangePlan>(plan =>
        {
            plan.ToTable("change_plan");
            plan.HasKey(x => x.Id);
            plan.Property(x => x.Id).ValueGeneratedNever();
            plan.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            plan.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            plan.Property(x => x.Title).HasMaxLength(ChangePlan.MaximumTitleLength);
            plan.Property(x => x.CreatedBy).HasMaxLength(320);
            plan.Property(x => x.Detail).HasMaxLength(1000);
            plan.Property(x => x.GivesTo).HasMaxLength(400);
            plan.Property(x => x.ApprovedBy).HasMaxLength(320);
            // Plans written before packs existed give none.
            plan.Property(x => x.GivesPacks).HasDefaultValueSql("'{}'");
            plan.Ignore(x => x.CanStart);
            plan.Ignore(x => x.CanContinue);
            plan.Ignore(x => x.CanCancel);
            plan.Ignore(x => x.CanDelete);
            plan.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            plan.HasMany(x => x.Steps).WithOne().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Cascade);
            // Two plans changing the same estate at once could undo each other; the database allows one.
            plan.HasIndex(x => x.ConnectionId).IsUnique().HasFilter("status = 'Running'").HasDatabaseName("ux_change_plan_single_running");
            plan.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<ChangeStep>(step =>
        {
            step.ToTable("change_step");
            step.HasKey(x => new { x.PlanId, x.Ordinal });
            step.Property(x => x.Operation).HasColumnType("jsonb")
                .HasConversion(operation => OperationJson.Write(operation), json => OperationJson.Read(json));
            step.Property(x => x.Summary).HasMaxLength(2000);
            step.Property(x => x.CustomerName).HasMaxLength(400);
            step.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            step.Property(x => x.Error).HasMaxLength(ChangeStep.MaximumErrorLength);
        });

        modelBuilder.Entity<Release>(release =>
        {
            release.ToTable("release");
            release.HasKey(x => x.Id);
            release.Property(x => x.Id).ValueGeneratedNever();
            release.Property(x => x.Name).HasMaxLength(Release.MaximumNameLength);
            release.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            release.Property(x => x.Version).HasMaxLength(Release.MaximumVersionLength);
            release.Property(x => x.FileName).HasMaxLength(Release.MaximumFileNameLength);
            release.Property(x => x.Sha256).HasMaxLength(64);
            release.Property(x => x.UploadedBy).HasMaxLength(320);
            release.Property(x => x.PromotedFrom).HasMaxLength(Release.MaximumPromotedFromLength);
            release.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            // A version names one file: the same version cannot be uploaded twice for an item.
            release.HasIndex(x => new { x.ConnectionId, x.Name, x.Kind, x.Version }).IsUnique();
        });

        modelBuilder.Entity<ReleaseContent>(content =>
        {
            content.ToTable("release_content");
            content.HasKey(x => x.ReleaseId);
            content.Property(x => x.ReleaseId).ValueGeneratedNever();
            content.HasOne<Release>().WithOne().HasForeignKey<ReleaseContent>(x => x.ReleaseId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SimulatorOperation>(operation =>
        {
            operation.ToTable("simulator_operation");
            operation.HasKey(x => x.Id);
            operation.Property(x => x.Id).UseIdentityAlwaysColumn();
            operation.Property(x => x.Operation).HasColumnType("jsonb")
                .HasConversion(value => OperationJson.Write(value), json => OperationJson.Read(json));
            // Disconnecting the demo fleet forgets what was done to it.
            operation.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            operation.HasIndex(x => new { x.ConnectionId, x.Id });
        });

        modelBuilder.Entity<Gateway>(gateway =>
        {
            gateway.ToTable("gateway");
            gateway.HasKey(x => x.Id);
            gateway.Property(x => x.Id).ValueGeneratedNever();
            gateway.Property(x => x.Name).HasMaxLength(400);
            gateway.Property(x => x.Type).HasMaxLength(100);
            gateway.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DataConnection>(connection =>
        {
            connection.ToTable("data_connection");
            connection.HasKey(x => x.Id);
            connection.Property(x => x.Id).ValueGeneratedNever();
            connection.Property(x => x.Name).HasMaxLength(400);
            connection.Property(x => x.Type).HasMaxLength(100);
            connection.Property(x => x.Path).HasMaxLength(2000);
            connection.Property(x => x.CredentialType).HasMaxLength(100);
            connection.Property(x => x.ConnectivityType).HasMaxLength(100);
            connection.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            connection.HasIndex(x => x.GatewayId);
            connection.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<ModelDatasource>(datasource =>
        {
            datasource.ToTable("model_datasource");
            datasource.HasKey(x => new { x.SemanticModelId, x.DatasourceId });
            datasource.Property(x => x.Type).HasMaxLength(100);
            datasource.Property(x => x.Server).HasMaxLength(500);
            datasource.Property(x => x.Database).HasMaxLength(500);
            datasource.HasOne<SemanticModel>().WithMany().HasForeignKey(x => x.SemanticModelId).OnDelete(DeleteBehavior.Cascade);
            // No foreign key to data_connection on purpose: a model can point at a connection the identity cannot see.
            datasource.HasIndex(x => x.DatasourceId);
        });

        modelBuilder.Entity<ReportUsage>(usage =>
        {
            usage.ToTable("report_usage");
            usage.HasKey(x => new { x.ReportId, x.Day });
            usage.HasOne<Report>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Cascade);
            usage.HasIndex(x => new { x.WorkspaceId, x.Day });
            usage.HasIndex(x => x.Day);
        });

        modelBuilder.Entity<FreshnessSample>(sample =>
        {
            sample.ToTable("freshness_sample");
            sample.HasKey(x => x.Id);
            sample.Property(x => x.Id).UseIdentityAlwaysColumn();
            sample.HasIndex(x => x.At);
            sample.HasIndex(x => new { x.CustomerId, x.At });
            sample.Property(x => x.ModelName).HasMaxLength(ModelPromise.MaximumNameLength);
        });

        modelBuilder.Entity<ModelPromise>(promise =>
        {
            promise.ToTable("model_promise");
            promise.HasKey(x => new { x.ConnectionId, x.Name });
            promise.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            promise.Property(x => x.Name).HasMaxLength(ModelPromise.MaximumNameLength);
        });

        modelBuilder.Entity<UsageDay>(day =>
        {
            day.ToTable("usage_day");
            day.HasKey(x => new { x.ConnectionId, x.Day });
            day.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Workspace>(workspace =>
        {
            workspace.ToTable("workspace");
            workspace.HasKey(x => x.Id);
            workspace.Property(x => x.Id).ValueGeneratedNever();
            workspace.Property(x => x.Name).HasMaxLength(400);
            workspace.Property(x => x.State).HasMaxLength(50);
            // Disconnecting forgets everything imported through the connection.
            workspace.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            workspace.HasIndex(x => x.CapacityId);
            workspace.Property(x => x.Environment).HasMaxLength(100);
            // A customer that goes away leaves its workspaces unassigned; it never takes them with it.
            workspace.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Report>(report =>
        {
            report.ToTable("report");
            report.HasKey(x => x.Id);
            report.Property(x => x.Id).ValueGeneratedNever();
            report.Property(x => x.Name).HasMaxLength(400);
            report.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            report.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            report.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<SemanticModel>(model =>
        {
            model.ToTable("semantic_model");
            model.HasKey(x => x.Id);
            model.Property(x => x.Id).ValueGeneratedNever();
            model.Property(x => x.Name).HasMaxLength(400);
            model.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            model.HasIndex(x => x.Name);
            model.Property(x => x.LastRefreshStatus).HasMaxLength(50);
        });

        modelBuilder.Entity<WorkspaceAccess>(access =>
        {
            access.ToTable("workspace_access");
            access.HasKey(x => new { x.WorkspaceId, x.PrincipalId });
            access.Property(x => x.PrincipalId).HasMaxLength(200);
            access.Property(x => x.DisplayName).HasMaxLength(400);
            access.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            access.Property(x => x.Role).HasMaxLength(50);
            access.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            // The subscription step asks which people have access.
            access.HasIndex(x => x.GraphId);
        });

        modelBuilder.Entity<Subscription>(subscription =>
        {
            subscription.ToTable("subscription");
            subscription.HasKey(x => x.Id);
            subscription.Property(x => x.Id).ValueGeneratedNever();
            subscription.Property(x => x.Title).HasMaxLength(Subscription.MaximumTitleLength);
            subscription.Property(x => x.Frequency).HasMaxLength(50);
            subscription.Property(x => x.AttachmentFormat).HasMaxLength(50);
            subscription.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            subscription.HasIndex(x => new { x.ConnectionId, x.OwnerId });
            subscription.HasIndex(x => x.ReportId);
        });

        modelBuilder.Entity<SubscriptionOwner>(owner =>
        {
            owner.ToTable("subscription_owner");
            owner.HasKey(x => new { x.ConnectionId, x.PersonId });
            owner.Property(x => x.DisplayName).HasMaxLength(400);
            owner.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MicrosoftRequest>(request =>
        {
            request.ToTable("ms_request");
            request.HasKey(x => x.Id);
            request.Property(x => x.Id).ValueGeneratedNever();
            request.Property(x => x.Method).HasMaxLength(16);
            request.Property(x => x.Host).HasMaxLength(255);
            request.Property(x => x.Route).HasMaxLength(200);
            request.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16);
            request.Property(x => x.RequestId).HasMaxLength(100);
            request.Property(x => x.Reason).HasMaxLength(500);
            // The rate budget counts by route over the last hour; the receipt screen reads newest first.
            request.HasIndex(x => new { x.Route, x.At });
            // No foreign key: a connection check is recorded before the connection is kept, and may never be.
            request.HasIndex(x => new { x.ConnectionId, x.Route, x.At });
            request.HasIndex(x => x.At);
        });

        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_key");

        FilterToTenant(modelBuilder);
    }

    /// <summary>
    /// Every table of tenant data is filtered to the tenant being worked in, so no query can reach another tenant's data,
    /// whoever wrote it. Records that carry the tenant are filtered by it; the rest by what they belong to. What the whole
    /// installation shares is not filtered: the team, sign-in, the audit log, and the installation itself.
    /// </summary>
    private void FilterToTenant(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Connection>().HasQueryFilter(x => CurrentConnectionId == null || x.Id == CurrentConnectionId);
        modelBuilder.Entity<Customer>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<CatalogDecision>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<Pack>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<FindingDismissal>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<SyncRun>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<ChangePlan>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<Release>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<ManagedWorkspace>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<ExpectedCustomer>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<KnownFinding>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<Workspace>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<Gateway>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<DataConnection>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<UsageDay>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<Subscription>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<SubscriptionOwner>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<SimulatorOperation>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<Alert>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<ApiKey>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<Webhook>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<ModelPromise>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);
        modelBuilder.Entity<MicrosoftRequest>().HasQueryFilter(x => CurrentConnectionId == null || x.ConnectionId == CurrentConnectionId);

        // What belongs to something that carries the tenant is filtered through it.
        modelBuilder.Entity<Report>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Workspace>().Any(w => w.Id == x.WorkspaceId && w.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<SemanticModel>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Workspace>().Any(w => w.Id == x.WorkspaceId && w.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<WorkspaceAccess>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Workspace>().Any(w => w.Id == x.WorkspaceId && w.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<ReportUsage>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Workspace>().Any(w => w.Id == x.WorkspaceId && w.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<ModelDatasource>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<SemanticModel>().Any(m => m.Id == x.SemanticModelId));
        modelBuilder.Entity<FreshnessSample>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Customer>().Any(c => c.Id == x.CustomerId && c.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<ChangeStep>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<ChangePlan>().Any(p => p.Id == x.PlanId && p.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<ReleaseContent>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Release>().Any(r => r.Id == x.ReleaseId && r.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<PackAssignment>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Pack>().Any(p => p.Id == x.PackId && p.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<WebhookDelivery>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Webhook>().Any(w => w.Id == x.WebhookId && w.ConnectionId == CurrentConnectionId));
        modelBuilder.Entity<AlertDelivery>().HasQueryFilter(x => CurrentConnectionId == null
            || Set<Alert>().Any(a => a.Id == x.AlertId && a.ConnectionId == CurrentConnectionId));
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Something new that belongs to a tenant and was not told which belongs to the tenant being worked in. With no tenant
    /// chosen it is refused: it would otherwise belong to none.
    /// </summary>
    private void StampTenant()
    {
        foreach (var entry in ChangeTracker.Entries().Where(x => x.State == EntityState.Added && x.Entity is Alert or ApiKey or Webhook or ModelPromise))
        {
            var property = entry.Property(nameof(Alert.ConnectionId));
            if ((Guid)property.CurrentValue! != Guid.Empty) continue;
            property.CurrentValue = CurrentConnectionId
                ?? throw new InvalidOperationException($"A {entry.Entity.GetType().Name} was saved with no tenant chosen.");
        }
    }
}
