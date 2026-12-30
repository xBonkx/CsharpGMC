using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementShipmentAcceptanceTests
{
    [Fact]
    public void FixedShipmentLedgerGuardsBothIdempotentFixAndDestructiveUnfix()
    {
        var source = Read("GmcSmeta.Core/Db/SqlServerShipments.cs");
        var fix = Slice(source, "SaveResult Fix(", "SaveResult Unfix(");
        var unfix = Slice(source, "SaveResult Unfix(", "internal static string? FixedLedgerProblem(");
        var ledger = Slice(source, "internal static string? FixedLedgerProblem(", "private static bool IsActiveShipment(");
        InOrder(fix, "BeginTransaction(IsolationLevel.Serializable)", "if (alreadyFixed)",
            "FixedLedgerProblem(conn, tx, shipmentId)", "SaveResult.Fail(problem, rev)",
            "SaveResult(true, null, rev)");
        InOrder(unfix, "BeginTransaction(IsolationLevel.Serializable)", "LockRevision(conn, tx)",
            "FixedLedgerProblem(conn, tx, shipmentId)", "SaveResult.Fail(problem, rev)",
            "UnfixMovementDelete, conn, tx", "SqlDmlCount.Execute(delete) != terminal.RemovedMovements",
            "UnfixHeaderSet, conn, tx", "SqlDmlCount.Execute(unmark) != 1", "tx.Commit()");
        Assert.Contains("UnfixMovementDelete=\"DELETE FROM dbo.movements WHERE shipment_id=@id AND kind=N'out'\"", source);
        Assert.Contains("UnfixHeaderSet=\"UPDATE dbo.shipments SET fixed=0, fixed_at=NULL,fixed_by=N'' WHERE id=@id AND fixed=1\"", source);
        foreach (var guard in new[] { "FULL OUTER JOIN", "l.n IS NULL", "m.n IS NULL", "l.n<>1",
                     "m.n<>1", "m.bad<>0", "l.qty IS NULL", "m.qty IS NULL", "l.qty<=0.000001",
                     "ABS(l.qty-m.qty)>0.000001", "c.id IS NULL", "c.object_id<>sh.object_id",
                     "SqlInteger.RequireInt64(count.ExecuteScalar()) == 0" })
            Assert.Contains(guard, ledger);
    }

    [Fact]
    public void ShipmentExportCapturesRevisionAndRejectsIncompleteSnapshot()
    {
        var source = Read("GmcSmeta.Core/Db/SqlServerShipmentPrintData.cs");
        InOrder(source, "var before = SqlServerDatabase.Revision(conn)",
            "before != expectedRevision", "var snapshot = ReadCore(conn, objectId, shipmentId)",
            "before == SqlServerDatabase.Revision(conn)", "return snapshot");
        Assert.Contains("if (expectedRevision is not null) break;", source);
        InOrder(source, "c.object_id=@object", "SELECT COUNT_BIG(*) FROM dbo.shipment_lines",
            "SqlInteger.ReadInt64(reader, 0) != lines.Count", "return new Snapshot");
        Assert.Equal(1, source.Split("new SqlCommand(", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, source.Split("SqlReadCancellation.ExecuteReader(cmd, token)", StringSplitOptions.None).Length - 1);
        Assert.Contains("reader.NextResult()", source);
        var ui = Read("GmcSmeta.App/ShipmentsPane.xaml.cs");
        var xlsx = Slice(ui, "private async void Export_Click(", "private async void ExportPdf_Click(");
        var pdf = ui[ui.IndexOf("private async void ExportPdf_Click(", StringComparison.Ordinal)..];
        Assert.Contains("await ExportShipmentAsync(pdf: false)", xlsx);
        Assert.Contains("await ExportShipmentAsync(pdf: true)", pdf);
        var shared = ui[ui.IndexOf("private async Task ExportShipmentAsync", StringComparison.Ordinal)..];
        InOrder(shared, "var revision = _revision;", "var displayed = _objectSnapshot?.Cursor;",
            "SqlServerShipmentPrintData.ReadOwnedOnWorker", "RequireLegacyWorkspace(conn)",
            "SqlServerShipmentPrintData.Read(conn, _objectId, current.Id, revision)");
        Assert.Contains("ShipmentExcelForms.Create(ReadPrint())", shared);
        Assert.Contains("ShipmentPdfForms.Create(ReadPrint())", shared);
        Assert.Contains("attachment == _attachmentGeneration", shared);
        Assert.Contains("load == _loadGeneration", shared);
        Assert.Contains("ReferenceEquals(displayed, _objectSnapshot?.Cursor)", shared);
        Assert.Contains("ReferenceEquals(displayed, _scopedShipmentCursor)", shared);
        Assert.Contains("Func<bool>? publishGuard = nonce is null ? null : CurrentExport;", shared);
        Assert.Contains("ShipmentPdfForms.Create(ReadPrint()), isCurrent: publishGuard", shared);
        Assert.Contains("ShipmentExcelForms.Create(ReadPrint()), default, isCurrent: publishGuard", shared);
        Assert.Contains("if (saved && CurrentExport())", shared);
        var owned = Slice(source, "internal static Snapshot ReadOwnedOnWorker", "private static Snapshot ReadCore");
        Assert.Contains("RunOwnedSchema32OnWorker", owned);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, requiredFloor, out var minimum)", owned);
        Assert.Contains("ReadCore(conn, objectId, expected.Id, tx, ct, captureNative: true)", owned);
        Assert.Contains("snapshot.Lines.Count != expected.Lines", owned);
        Assert.DoesNotContain("SqlServerDatabase.Revision", owned);
    }

    [Fact]
    public void DirectorCoverageDoesNotDropCompletelyUnpricedContract()
    {
        var combined = ContractFinance.Sum(new[]
        {
            new ContractFinance(Cost: 0m, CoveredRevenue: 100m) { MaterialRevenue = 100m },
            new ContractFinance(MissingPrices: 2) { MaterialRevenue = 300m },
            new ContractFinance(OutsideCost: 10m, SmrCost: 20m)
        });
        Assert.Equal(400m, combined.MaterialRevenue);
        Assert.Equal(100m, combined.CoveredRevenue);
        Assert.Equal(2, combined.MissingPrices);
        Assert.Equal((decimal?)25m, ContractFinance.CoveragePercent(combined.MaterialRevenue, combined.CoveredRevenue));
        var director = Read("GmcSmeta.Core/Db/SqlServerDirector.cs");
        InOrder(director, "revenue += f.MaterialRevenue;", "covered += f.CoveredRevenue;",
            "ContractFinance.CoveragePercent(revenue, covered)");
    }

    private static string Read(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", relative));
    }

    private static string Slice(string source, string start, string end)
    {
        var first = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0, start);
        var last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        Assert.True(last > first, end);
        return source[first..last];
    }

    private static void InOrder(string source, params string[] fragments)
    {
        var offset = 0;
        foreach (var fragment in fragments)
        {
            var index = source.IndexOf(fragment, offset, StringComparison.Ordinal);
            Assert.True(index >= 0, "Missing or out of order: " + fragment);
            offset = index + fragment.Length;
        }
    }
}
