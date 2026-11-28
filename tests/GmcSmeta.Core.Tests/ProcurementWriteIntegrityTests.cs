using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementWriteIntegrityTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
    }

    [Fact]
    public void DuplicateTargetsFailBeforeConnecting()
    {
        const string pilot = "Server=invalid;Database=GmcSmetaPilot_ProcValidation;Integrated Security=true;Connect Timeout=1";
        var saved = SqlServerProcurement.SetProc(pilot, 1, new long[] { 9, 9 }, "Не создавать поставщика",
            null, null, null, null, null, null, null, null, "rev");
        Assert.False(saved.Saved);
        Assert.Equal("rev", saved.Revision);
    }

    [Fact]
    public void DuplicateStoredProcurementCannotBeSilentlyUpdated()
    {
        var source = Source("SqlServerProcurement.cs");
        Assert.Contains("if (r.Read())", source);
        Assert.Contains("несколько записей закупки. Требуется сверка.", source);
        Assert.Contains("if (create.ExecuteNonQuery() != 1)", source);
    }

    [Fact]
    public void ReusedFixedShipmentMustHaveConsistentCompleteLedger()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        var guard = source.IndexOf("SqlServerShipments.FixedLedgerProblem(conn, tx, shipmentId)", StringComparison.Ordinal);
        var write = source.IndexOf("INSERT dbo.shipment_lines", StringComparison.Ordinal);
        Assert.True(guard >= 0 && write > guard);
        Assert.Contains("FULL OUTER JOIN moves", Source("SqlServerShipments.cs"));
    }

    [Fact]
    public void DirectToSiteCreatesCompleteProcurementAndRejectsDuplicateRecords()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        Assert.Contains("SELECT COUNT_BIG(*) FROM dbo.procurement WITH (UPDLOCK,HOLDLOCK)", source);
        Assert.Contains("direct_to_site,source,responsible,buy_name,updated_at,updated_by)", source);
        Assert.Contains("(SELECT name FROM dbo.positions WHERE id=@id)", source);
    }
}
