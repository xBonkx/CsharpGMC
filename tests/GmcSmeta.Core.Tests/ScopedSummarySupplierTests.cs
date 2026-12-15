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
