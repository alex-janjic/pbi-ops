using System.Text.Json;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;

namespace PbiOps.Tests.Changes;

public sealed class OperationTests
{
    private static readonly Guid A = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid B = Guid.Parse("22222222-2222-4222-8222-222222222222");

    public static TheoryData<FleetOperation> Every => new()
    {
        new CreateWorkspace("ACME-PROD-Alder", A, "capacity"),
        new DeleteWorkspace(ItemRef.Existing(A), "ACME-PROD-Alder", 3, 1),
        new GrantAccess(ItemRef.CreatedBy(1), "ACME-PROD-Alder", "p1", "Admins", PrincipalKind.Group, "Admin"),
        new RevokeAccess(ItemRef.Existing(A), "ACME-PROD-Alder", "p1", "Guest"),
        new CreateConnection("ACME-PROD-Alder-Pg", "PostgreSql", B, "gateway", "db;alder", "Basic"),
        new DeleteConnection(A, B, "ACME-PROD-Alder-Pg"),
        new PublishItem(ItemRef.CreatedBy(1), "ACME-PROD-Alder", "Sales", CatalogKind.PowerBiReport, B, "1.2", false),
        new DeleteItem(A, "ACME-PROD-Alder", B, "Sales", CatalogKind.PaginatedReport),
        new BindToConnection(ItemRef.CreatedBy(1), "ACME-PROD-Alder", null, "Sales", CatalogKind.SemanticModel, ItemRef.CreatedBy(4), "ACME-PROD-Alder-Pg"),
        new RefreshModel(A, "ACME-PROD-Alder", B, "Sales"),
        new EnableRefreshSchedule(A, "ACME-PROD-Alder", B, "Sales"),
    };

    [Theory]
    [MemberData(nameof(Every))]
    public void An_operation_survives_being_written_down_and_read_back(FleetOperation operation)
    {
        var json = OperationJson.Write(operation);

        OperationJson.Read(json).ShouldBe(operation);
        json.ShouldContain($"\"op\":\"{operation.Action}\"");
        operation.Describe().ShouldEndWith(".");
        operation.Target.ShouldBeOneOf("workspace", "access", "connection", "report", "model");
    }

    [Fact]
    public void Every_kind_of_operation_is_covered_by_the_test_above()
    {
        var kinds = typeof(FleetOperation).Assembly.GetTypes().Where(x => x.IsSubclassOf(typeof(FleetOperation))).ToList();

        Every.Select(x => x.Data.GetType()).Distinct().Order(Comparer<Type>.Create((a, b) => string.CompareOrdinal(a.Name, b.Name)))
            .ShouldBe(kinds.Order(Comparer<Type>.Create((a, b) => string.CompareOrdinal(a.Name, b.Name))));
        Every.Select(x => x.Data.Action).ShouldBeUnique();
    }

    [Fact]
    public void An_operation_reads_back_whatever_order_the_database_stored_its_keys_in()
    {
        // PostgreSQL's jsonb does not keep key order, so the kind may come last.
        var stored = $$"""{"capacityId":"{{A}}","capacityName":"capacity","workspaceName":"ACME-PROD-Alder","op":"create-workspace"}""";

        OperationJson.Read(stored).ShouldBe(new CreateWorkspace("ACME-PROD-Alder", A, "capacity"));
    }

    [Fact]
    public void An_unknown_kind_of_operation_is_refused_rather_than_guessed()
    {
        Should.Throw<JsonException>(() => OperationJson.Read("""{"op":"format-disk","workspaceName":"x"}"""));
    }

    [Fact]
    public void Only_operations_that_remove_something_are_marked_destructive()
    {
        Every.Where(x => x.Data.Destructive).Select(x => x.Data.Action).Order()
            .ShouldBe(["delete-connection", "delete-item", "delete-workspace", "revoke-access"]);
    }

    [Fact]
    public void A_reference_to_an_earlier_step_becomes_the_id_that_step_produced()
    {
        var bind = new BindToConnection(ItemRef.CreatedBy(1), "w", null, "Sales", CatalogKind.SemanticModel, ItemRef.CreatedBy(4), "c");

        var resolved = (BindToConnection)bind.Resolve(step => step == 1 ? A : B);

        (resolved.Workspace.Value, resolved.Connection.Value).ShouldBe((A, B));
        Should.Throw<InvalidOperationException>(() => bind.Workspace.Value);
        // A reference that already has an ID is left alone.
        new DeleteWorkspace(ItemRef.Existing(A), "w", 0, 0).Resolve(_ => throw new InvalidOperationException()).ShouldBe(new DeleteWorkspace(ItemRef.Existing(A), "w", 0, 0));
    }

    [Fact]
    public void A_credential_never_prints_itself()
    {
        var credential = new ConnectionCredential("reporting", "s3cret-value");

        credential.ToString().ShouldNotContain("s3cret");
        $"{credential}".ShouldNotContain("reporting");
    }
}
