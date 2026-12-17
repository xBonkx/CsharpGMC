using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OwnedMaterialSupplierReassignmentTests
{
    [Fact]
    public void TypedNameOnExistingMaterialProcurementUsesTheOwnedReassignmentRoute()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.Supplier.cs"));
        Assert.Contains("SqlMaterialSupplierCreateCommand.ReassignByName(", ui);
    }
    [Fact]
    public void ReassignmentReusesLegacyUpdateAndConfirmsAssignmentsAfterJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var legacy = File.ReadAllText(Path.Combine(db, "SqlServerCostOperations.Batch.cs"));
        Assert.Contains("MaterialSupplierUpdateSql(csv,", legacy);
        Assert.Contains("LogMaterialSupplierAssignment(conn, tx, contractId, supplierName, changed)", legacy);
        var writer = File.ReadAllText(Path.Combine(db, "SqlMaterialSupplierCreateCommand.cs"));
        var route = writer[writer.IndexOf("private SqlWriteReceipt ApplyReassignment", StringComparison.Ordinal)..
            writer.IndexOf("private static SqlServerSuppliers.Identity? OldSupplier", StringComparison.Ordinal)];
        Assert.Contains("SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!)", route);
        Assert.Contains("ReassignmentSql(rows.Length)", route);
        Assert.Contains("var from = delete ? prior!.Supplier : old", route);
        Assert.Contains("to = delete ? old : supplier", route);
        Assert.Contains("prior?.Supplier ??", route);
        Assert.DoesNotContain("DELETE dbo", route, StringComparison.OrdinalIgnoreCase);
        var journal = route.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal > 0);
        Assert.Contains("RequireDirectory(conn, tx, old, supplier)", route[journal..]);
        Assert.Contains("native.SequenceEqual(ReadReassignmentNative(conn, tx))", route[journal..]);
        Assert.Contains("!MatchesReassignment(conn, tx, to)", route[journal..]);
    }

    [Fact]
    public void ExplicitKpBatchKeepsPhysicalPairingAndOneJournalAcrossAllSelectedRoots()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.Supplier.cs"));
        Assert.Contains("_materialsMode == \"kp\" && selection.All(", ui);
        var writer = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlMaterialSupplierCreateCommand.cs"));
        Assert.Contains("material_procurement_id", writer);
        Assert.Contains("SqlProcurementFieldCommand.MaxPositions", writer);
        Assert.Contains("Intent.Changes.ToDictionary(", writer);
        var body = writer[writer.IndexOf("private SqlWriteReceipt ApplyReassignment", StringComparison.Ordinal)..
            writer.IndexOf("private static SqlServerSuppliers.Identity? OldSupplier", StringComparison.Ordinal)];
        Assert.Single(body.Split("SqlWriteReceiptStore.Record").Skip(1));
        Assert.Contains("intent.Changes.Select(", body);
        Assert.Contains("BindPairs(cmd)", body);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(32)]
    public void OneLegacyUpdateBindsEachPairAndRejectsPartialApplication(int count)
    {
        var sql = SqlMaterialSupplierCreateCommand.ReassignmentSql(count);
        for (var i = 0; i < count; i++)
            Assert.Contains($"(pr.id=@procurement{i} AND pr.position_id=@position{i})", sql);
        Assert.Contains("IF @@ROWCOUNT<>@count", sql);
        Assert.Contains("pr.supplier_id IS NULL AND @before IS NULL", sql);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlMaterialSupplierCreateCommand.ReassignmentSql(33));
    }

    [Fact]
    public void BatchFingerprintBindsEachPairAndInverseRequiresExactConfirmedOwnerReceipt()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var request = Guid.NewGuid();
        SqlProcurementFieldOriginal Root(long position, long procurement)
        {
            // In-memory projection of the native baseline; no provider or live fixture.
            var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
                .GetField($"<{property}>k__BackingField",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(identity, value);
            Set("ProtocolEpoch", epoch);
            Set("Schema32Fixture", true);
            Set("ContractId", 1L);
            Set("PositionId", position);
            Set("SystemId", 8L);
            Set("ObjectId", 9L);
            Set("Name", SqlWriteValue.From("Клапан"));
            Set("Unit", SqlWriteValue.From("шт"));
            Set("CatalogId", SqlWriteValue.From(null));
            Set("Form", SqlWriteValue.From("kp"));
            return new(identity, procurement, SqlProcurementField.Supplier, SqlWriteValue.From(7L), SqlWriteValue.From("buy"),
                supplierName: "Старый", materialSupplier: true);
        }
        SqlMaterialSupplierCreateCommand Prepare(params SqlProcurementFieldOriginal[] rows) =>
            SqlMaterialSupplierCreateCommand.ReassignByName(nonce, rows, "Новый", request, session);
        var command = Prepare(Root(2, 20), Root(3, 10));
        var reordered = Prepare(Root(3, 10), Root(2, 20));
        var swapped = Prepare(Root(2, 10), Root(3, 20));
        Assert.Equal(command.Intent.RequestFingerprint, reordered.Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint, swapped.Intent.RequestFingerprint);
        Assert.Single(command.PrepareScope(command.Intent).Requests.Where(r =>
            r.Key == new SqlWriteScopeKey(SqlWriteEntity.System, 8, SqlWriteScopeRole.Structure)));
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(20, default, "", new(22, "Новый"));
        var payload = command.EncodeProof(command.Intent, proof);
        Assert.Equal(proof, reordered.DecodeProof(payload, new(reordered.Intent)));
        Assert.Throws<InvalidDataException>(() => swapped.DecodeProof(payload, new(swapped.Intent)));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), result, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => swapped.CreateInverse(session, result, Guid.NewGuid()));
        var inverse = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.Equal(2, inverse.Intent.Changes.Count);
        Assert.All(inverse.Intent.Changes, c => Assert.Equal("Старый", c.Desired.Value));
    }
}
