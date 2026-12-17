using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummarySupplierTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(9L, "Поставщик")]
    public void NativeProcurementWitnessRequiresIdNullableSupplierExactNameAndSource(long? supplier, string? name)
    {
        var witness = new SqlServerCostSummary.SummarySupplierWitness(8, supplier, "shop", name, 5, 6, "Позиция", "шт", "", null);
        var originalSupplier = SqlWriteValue.From(supplier);
        var originalSource = SqlWriteValue.From("shop");
        Assert.True(witness.MatchesProcurement(8, originalSupplier, originalSource, name));
        Assert.False(witness.MatchesProcurement(7, originalSupplier, originalSource, name));
        Assert.False(witness.MatchesProcurement(8, SqlWriteValue.From(supplier is null ? 9L : null), originalSource, name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, SqlWriteValue.From("Shop"), name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, SqlWriteValue.From("shop "), name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, SqlWriteValue.From(null), name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, originalSource, name + " "));
    }

    [Fact]
    public void SourceKeepsWitnessInPublishedSnapshotAndUsesReceiptCapableSingletonWriter()
    {
        var reader = Source("GmcSmeta.Core/Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("pr.id, pr.supplier_id, pr.source", reader);
        Assert.Contains("supplierWitnesses is not null ? SupplierSummaryReadBatchSql", reader);
        Assert.Contains("supplierWitnesses.Remove(SqlInteger.ReadInt64(r, 0))", reader);

        var snapshot = Source("GmcSmeta.App/EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("transaction: tx, rehearsalSchema: 32, supplierWitnesses: suppliers", snapshot);
        Assert.Contains("_scopedSummarySuppliers = owned?.Suppliers;", snapshot);
        Assert.Contains("_scopedSummarySuppliers = null;", snapshot);
        Assert.DoesNotContain("ReadDirectory", snapshot);

        var grid = Source("GmcSmeta.App/EstimateView.CostSummary.cs");
        Assert.Contains("ReferenceEquals(edit.SupplierOriginal, ScopedSummarySupplierOriginal(row))", grid);
        Assert.Contains("SubmitScopedSummarySupplierAsync(originalEdit, text)", grid);

        var route = Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("row.MemberIds.Length != 1", route);
        Assert.Contains("frozen.Matches(original, edit.Cursor.ProtocolEpoch, edit.Contract, position)", route);
        var awaitedLookup = route.IndexOf("await SqlFeedSnapshot.RunOwnedSchema32Async", StringComparison.Ordinal);
        var recheck = route.IndexOf("if (!Current()) return;", awaitedLookup, StringComparison.Ordinal);
        var prepare = route.IndexOf("AssignOwnedMaterialSupplier", StringComparison.Ordinal);
        Assert.True(awaitedLookup >= 0 && recheck > awaitedLookup && prepare > recheck);
        Assert.Contains("groups: [], summarySingleton: true", route);
        var writer = Source("GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("if (!summarySingleton) return;", writer);
        Assert.Contains("WHERE parent_id=@position", writer);
        Assert.Contains("summary_supplier_leaf", writer);
        Assert.Contains("materialGroup, reverse, materialInvoiceFact, summarySingleton", writer);
        var validate = writer.IndexOf("public void Validate(", StringComparison.Ordinal);
        var apply = writer.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        Assert.Contains("RequireSummarySingleton(connection, transaction, default);", writer[validate..apply]);
        Assert.Contains("RequireSummarySingleton(connection, transaction, token);", writer[..validate]);
        Assert.Contains("ReadRequestReceiptValues(connection, transaction, ContractId, default)", writer[apply..]);
        Assert.Contains("SubmitScopedCellAsync", route);
        Assert.Contains("if (Current()) SetStatus(", route);
        Assert.DoesNotContain("AssignOwnedSchema32Supplier", route);
    }

    [Fact]
    public void TypedNameKeepsSummaryLeafOwnerAndUsesItsOwnAuditAndSharedReceipt()
    {
        var route = Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("SqlMaterialSupplierCreateCommand.ReassignSummaryByName(", route);
        Assert.Contains("ownerBeforeAdmission:", route);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)", route);
        Assert.Contains("creationAdmitted", route);
        var writer = Source("GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs");
        var apply = writer[writer.IndexOf("private SqlWriteReceipt ApplyReassignment", StringComparison.Ordinal)..
            writer.IndexOf("private SqlServerSuppliers.Identity?[] AssignedToAll", StringComparison.Ordinal)];
        var audit = apply.IndexOf("SqlServerCostSummary.LogSupplierAssignment(", StringComparison.Ordinal);
        var journal = apply.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        Assert.True(audit > 0 && journal > audit);
        Assert.Contains("RequireSummaryLeaf(conn, tx, default)", apply[..audit]);
        Assert.Contains("RequireSummaryLeaf(conn, tx, default)", apply[journal..]);
        Assert.Contains("RequireSummaryLeaf(conn, tx, token)", writer[writer.IndexOf("ReadReceiptValues(", StringComparison.Ordinal)..]);
        Assert.Contains("summary_supplier_source", writer);
        Assert.Contains("Equals(pair.First.Companion, pair.Second.Companion)", writer);
        var legacy = Source("GmcSmeta.Core/Db/SqlServerCostSummary.cs");
        Assert.Contains("LogSupplierAssignment(conn, tx, positionId, supplierName)", legacy);
        Assert.Contains("N'procurement',@id,N'update',@details", legacy);
    }

    [Fact]
    public void SummaryTypedIntentBindsNativeSourceAndRejectsReceiptsFromMaterials()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(identity, value);
        Set("ProtocolEpoch", epoch);
        Set("Schema32Fixture", true);
        Set("ContractId", 1L);
        Set("PositionId", 2L);
        Set("SystemId", 8L);
        Set("ObjectId", 9L);
        Set("Name", SqlWriteValue.From("Клапан"));
        Set("Unit", SqlWriteValue.From("шт"));
        Set("CatalogId", SqlWriteValue.From(null));
        Set("Form", SqlWriteValue.From("kp"));
        SqlProcurementFieldOriginal Original(string source) => new(identity, 23, SqlProcurementField.Supplier,
            SqlWriteValue.From(null), SqlWriteValue.From(source), materialSupplier: true);
        var summary = SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce, Original("shop"), "Новый", operation, session);
        var sourceChanged = SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce, Original("buy"), "Новый", operation, session);
        var materials = SqlMaterialSupplierCreateCommand.ReassignByName(nonce, [Original("shop")], "Новый", operation, session);
        Assert.NotEqual(summary.Intent.RequestFingerprint, sourceChanged.Intent.RequestFingerprint);
        Assert.NotEqual(summary.Intent.RequestFingerprint, materials.Intent.RequestFingerprint);
        Assert.Contains(summary.Intent.Expectations,
            e => e.Target.Field == "summary_supplier_source" && Equals(e.Expected.Value, "shop"));

        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(23, default, "", new(12, "Новый "));
        var payload = summary.EncodeProof(summary.Intent, proof);
        Assert.Equal(proof, summary.DecodeProof(payload, new(summary.Intent)));
        Assert.Throws<InvalidDataException>(() => materials.DecodeProof(payload, new(materials.Intent)));
        var receipt = new SqlWriteReceipt(summary.Intent, summary.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = summary.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Null(Assert.Single(inverse.Intent.Changes).Desired.Value);
        Assert.Contains(inverse.Intent.Expectations,
            e => e.Target.Field == "summary_supplier_source" && Equals(e.Expected.Value, "shop"));
    }

    private static string Source(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", file);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new FileNotFoundException(file);
    }
}
