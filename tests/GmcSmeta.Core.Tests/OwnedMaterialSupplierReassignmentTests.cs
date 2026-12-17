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
        Assert.Contains("AND pr.id=@procurement", route);
        Assert.Contains("var from = delete ? prior!.Supplier : old", route);
        Assert.Contains("to = delete ? old : supplier", route);
        Assert.Contains("prior?.Supplier ??", route);
        Assert.DoesNotContain("DELETE dbo", route, StringComparison.OrdinalIgnoreCase);
        var journal = route.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal > 0);
        Assert.Contains("RequireDirectory(conn, tx, old, supplier)", route[journal..]);
        Assert.Contains("native.SequenceEqual(ReadReassignmentNative(conn, tx, row))", route[journal..]);
        Assert.Contains("!MatchesReassignment(conn, tx, row, to)", route[journal..]);
    }
}
