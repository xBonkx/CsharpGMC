using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementReportReadTests
{
    [Fact]
    public void QueryIncludesOnlyNeededReportResultSets()
    {
        var supplier = ProcurementRequestPlanner.ReportQuery(ProcurementRequestPlanner.ReportKind.Supplier);
        var shop = ProcurementRequestPlanner.ReportQuery(ProcurementRequestPlanner.ReportKind.Shop);
        var control = ProcurementRequestPlanner.ReportQuery(ProcurementRequestPlanner.ReportKind.Control);
        Assert.Contains("WHERE c.id=@id", shop);
        Assert.Contains(SqlServerProcurement.BuyRowsQuery(), shop);
        Assert.StartsWith(shop + ";\n", supplier);
        Assert.StartsWith(shop + ";\n", control);
        Assert.Contains("SELECT order_ref FROM dbo.procurement", supplier);
        Assert.DoesNotContain("SELECT order_ref FROM dbo.procurement", shop);
        Assert.DoesNotContain("SELECT order_ref FROM dbo.procurement", control);
        Assert.Contains("WHERE sy.contract_id=@id AND m.kind=N'out'", control);
        Assert.DoesNotContain("SELECT m.position_id,m.qty,m.[date]", supplier);
    }

    [Fact]
    public void IssueDatesPreserveMovementOrderPrecisionAndMissingDates()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("qty", typeof(decimal));
        table.Columns.Add("date", typeof(DateTime));
        table.Rows.Add(1L, 1.25m, new DateTime(2026, 11, 27));
        table.Rows.Add(1L, 0.125m, DBNull.Value);
        table.Rows.Add(2L, 3m, new DateTime(2026, 11, 28));
        table.Rows.Add(1L, -0.1234567m, new DateTime(2026, 12, 1));
        using var reader = table.CreateDataReader();
        var result = ProcurementRequestPlanner.ReadIssueDates(reader);
        Assert.Equal("1,25 (27.11.26), 0,125 (б/д), -0,123457 (01.12.26)", result[1]);
        Assert.Equal("3 (28.11.26)", result[2]);
    }

    [Fact]
    public void CancelledReportAndInvalidIdDoNotOpenSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => ProcurementRequestPlanner.ReadReport(
            "invalid", 1, ProcurementRequestPlanner.ReportKind.Shop, token: cancellation.Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProcurementRequestPlanner.ReadReport(
            "invalid", 0, ProcurementRequestPlanner.ReportKind.Control));
    }

    [Fact]
    public void ScopedControlUsesExactPrintedRowsAndNativeOrderedMovementsNotHiddenWorkOrFinance()
    {
        var material = Row(1);
        var work = Row(2) with { Work = true };
        var report = Report(ProcurementRequestPlanner.ReportKind.Control, material, work);
        var other = report with { Rows = [material with { Price = 90, Responsible = "не печатается" }, work with { Name = "изменён" }] };
        Assert.True(ProcurementRequestPlanner.SameExportProjection(report, other, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with
            { Rows = [material with { Note = "новая" }, work] }, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with
            { Rows = [material with { ProcurementId = 999 }, work] }, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with
            { ExportOwner = report.ExportOwner! with { ObjectId = 99 } }, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with
            { ExportOwner = report.ExportOwner! with { CompanyId = 5 } }, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with
            { NativeIssues = report.NativeIssues!.Reverse().ToArray() }, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with
            { NativeIssues = [report.NativeIssues![0] with { Quantity = SqlWriteValue.From(Math.BitIncrement(1d)) }, report.NativeIssues[1]] }, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with
            { NativeIssues = [report.NativeIssues![0] with { Date = SqlWriteValue.From(DateTime.MinValue) }, report.NativeIssues[1]] }, null));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, other with { NativeIssues = null }, null));
        var ordered = Report(ProcurementRequestPlanner.ReportKind.Control, Row(1), Row(2));
        Assert.False(ProcurementRequestPlanner.SameExportProjection(ordered, ordered with { Rows = ordered.Rows.Reverse().ToArray() }, null));
    }

    [Fact]
    public void ScopedShopUsesLegacyFallbackAndRejectsSelectedOrFallbackRowDrift()
    {
        var ordinary = Row(1);
        var issuedShop = Row(2) with { Source = "shop", Status = "issued" };
        var queuedShop = Row(3) with { Source = "shop", Status = "shop_queued" };
        var report = Report(ProcurementRequestPlanner.ReportKind.Shop, ordinary, issuedShop, queuedShop);
        var fallback = new HashSet<long> { ordinary.PositionId };
        var selected = new HashSet<long> { issuedShop.PositionId };
        ProcurementRequestPlanner.RequireShownReportRows(report, 20, report.Rows, fallback);
        Assert.Equal(3, Assert.Single(ProcurementRequestPlanner.SelectShopRows(report.Rows, fallback)).PositionId);
        Assert.Equal(2, Assert.Single(ProcurementRequestPlanner.SelectShopRows(report.Rows, selected)).PositionId);
        var unrelated = report with { Rows = [ordinary with { Name = "другая закупка" }, issuedShop, queuedShop] };
        Assert.True(ProcurementRequestPlanner.SameExportProjection(report, unrelated, fallback));
        Assert.True(ProcurementRequestPlanner.SameExportProjection(report, unrelated, selected));
        var changed = report with { Rows = [ordinary, issuedShop, queuedShop with { Qty = 2m }] };
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, changed, fallback));
        Assert.True(ProcurementRequestPlanner.SameExportProjection(report, changed, selected));
        var nativeDrift = report with { Rows = [ordinary, issuedShop with
            { RequestValues = issuedShop.RequestValues! with { Qty = SqlWriteValue.From(Math.BitIncrement(1d)) } }, queuedShop] };
        Assert.False(ProcurementRequestPlanner.SameExportProjection(report, nativeDrift, selected));
        Assert.Throws<SqlWriteDependencyException>(() => ProcurementRequestPlanner.RequireShownReportRows(changed, 20, report.Rows, fallback));
        Assert.Throws<SqlWriteDependencyException>(() => ProcurementRequestPlanner.RequireShownReportRows(report, 21, report.Rows, fallback));
    }

    [Theory]
    [InlineData(ProcurementRequestPlanner.ReportKind.Control)]
    [InlineData(ProcurementRequestPlanner.ReportKind.Shop)]
    public void PeerFeedRequiresExactReportThenReturnsFinalCursor(ProcurementRequestPlanner.ReportKind kind)
    {
        var epoch = Guid.NewGuid();
        var before = new SqlWriteFeedCursor(epoch, 15, 5, 6);
        var after = new SqlWriteFeedCursor(epoch, 16, 5, 6);
        var peer = new SqlWriteFeedPage(after,
            [new(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 16, [new(SqlWriteEntity.Contract, 99, "name")])]);
        var manifest = new HashSet<string> { "fixture32_note" };
        var row = Row(1) with { Source = "shop", Status = "shop_queued" };
        var report = Report(kind, row);
        var selected = new HashSet<long>();
        int comparisons = 0;
        Assert.Same(after, SqlKpExportProjection.Confirm(before, manifest, peer, 14, manifest, () =>
        {
            ++comparisons;
            return ProcurementRequestPlanner.SameExportProjection(report, report with { Rows = [row with { }] }, selected);
        }));
        Assert.Equal(1, comparisons);
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(before, manifest, peer, 14, manifest, () =>
            ProcurementRequestPlanner.SameExportProjection(report, report with { Rows = [row with { Name = "изменено" }] }, selected)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(before, manifest, peer, 16, manifest,
            () => throw new InvalidOperationException("Просроченная история не должна читать отчёт")));
    }

    [Fact]
    public void LiveExportFloorRejectsPartialMissingAndForeignOwnerAndTakesNewestCompleteObservation()
    {
        var epoch = Guid.NewGuid();
        var start = new SqlWriteFeedCursor(epoch, 15, 5, 6);
        var finalRead = new SqlWriteFeedCursor(epoch, 16, 5, 6);
        var advancedOwner = new SqlWriteFeedCursor(epoch, 17, 5, 6);
        Assert.Same(advancedOwner, ProcurementRequestPlanner.CompleteReportFloor(start, advancedOwner));
        Assert.Same(finalRead, ProcurementRequestPlanner.CompleteReportFloor(finalRead, start));
        Assert.False(finalRead.IsCompletedContinuationOf(ProcurementRequestPlanner.CompleteReportFloor(start, advancedOwner)));
        Assert.Null(ProcurementRequestPlanner.CompleteReportFloor(start, null));
        Assert.Null(ProcurementRequestPlanner.CompleteReportFloor(start, new SqlWriteFeedCursor(epoch, 17, 5, 66)));
        Assert.Null(ProcurementRequestPlanner.CompleteReportFloor(start, new SqlWriteFeedCursor(epoch, 17, 5, 6, 18, 18, Guid.NewGuid())));
    }

    private static ProcurementRequestPlanner.ReportSnapshot Report(ProcurementRequestPlanner.ReportKind kind,
        params SqlServerProcurement.BuyRow[] rows) => new(new("объект", "", "договор", ""), rows,
            new HashSet<long>(), "", new Dictionary<long, string>(), "")
        {
            ExportOwner = new(10, 20, null, kind, DateTime.Today),
            NativeIssues = [new(1, 101, SqlWriteValue.From(1d), SqlWriteValue.From(null)),
                new(1, 102, SqlWriteValue.From(1d), SqlWriteValue.From(new DateTime(2026, 12, 17)))],
        };

    private static SqlServerProcurement.BuyRow Row(long id) => new(id, "Отопление", "Строка", "шт.",
        1, 2, "none", "Ожидает", "#fff", "#000", "поставщик", "", "", "", null, null, "", "",
        false, 0, 0, false, false, [], SystemId: 7, SystemOrder: 1, PositionOrder: id)
        {
            ProcurementId = id + 30,
            RequestValues = new(SqlWriteValue.From(1d), SqlWriteValue.From(0d), SqlWriteValue.From(0d), 8,
                SqlWriteValue.From(null)),
        };

    [Fact]
    public void SourceKeepsRevisionFenceAndDoesNotReopenConnectionsForEachResult()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "ProcurementRequestPlanner.ReportRead.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "ProcurementRequestPlanner.ReportRead.cs"));
        Assert.Contains("expectedRevision is not null && revision != expectedRevision", source);
        Assert.Contains("using (var cmd = new SqlCommand(query, conn, transaction))", source);
        Assert.Contains("ReadReportProjection(conn, null, contractId, kind, query, day, token, revision)", source);
        var scoped = source[source.IndexOf("internal static ReportSnapshot ReadOwnedReportOnWorker", StringComparison.Ordinal)..
            source.IndexOf("private static ReportSnapshot ReadReportProjection", StringComparison.Ordinal)];
        Assert.Contains("kind is not (ReportKind.Control or ReportKind.Shop or ReportKind.Supplier) || displayed.IsPartial", scoped);
        Assert.Contains("var query = OwnedExportQuery(kind);", scoped);
        Assert.Contains("includeProcurementIdentity: true, includeRequestEvidence: true", source);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", scoped);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", scoped);
        Assert.Contains("ReadReportProjection(conn, tx, contractId, kind, query, day, ct, \"\", captureExport: true)", scoped);
        Assert.Contains("RequestBasis = CaptureRequestBasis(conn, tx, contractId, cursor, snapshot, ct)", scoped);
        Assert.Contains("SqlPositionFeedFields.OrderRef | SqlPositionFeedFields.Supplier", scoped);
        Assert.Contains("SqlProcurementFeedProjection.CaptureEligibleOwned", scoped);
        Assert.Contains("SqlFeedSnapshot.MaxLargeRows", scoped);
        Assert.Contains("original.ProtocolEpoch != cursor.ProtocolEpoch", scoped);
        Assert.Contains("originals.ToImmutable()", scoped);
        Assert.DoesNotContain("Revision()", scoped);
        Assert.DoesNotContain("ReadCellWriteBaseline", scoped);
        Assert.Contains("SqlServerProcurement.ReadBuyRows(reader, day, token)", source);
        var projection = source[source.IndexOf("private static ReportSnapshot ReadReportProjection", StringComparison.Ordinal)..
            source.IndexOf("private static void NextResult", StringComparison.Ordinal)];
        var header = projection.IndexOf("document = ReadDocumentInfo(reader);", StringComparison.Ordinal);
        var duplicate = projection.IndexOf("if (reader.Read()) throw", StringComparison.Ordinal);
        var next = projection.IndexOf("NextResult(reader, token);", StringComparison.Ordinal);
        var tail = projection.IndexOf("if (reader.NextResult()) throw", StringComparison.Ordinal);
        var result = projection.IndexOf("return new ReportSnapshot", StringComparison.Ordinal);
        Assert.True(header >= 0 && duplicate > header && next > duplicate);
        Assert.True(tail > next && result > tail);
        Assert.Contains("if (Revision() != revision || DateTime.Today != day)", source);
        Assert.DoesNotContain("BuyRows(connectionString", source);
        Assert.DoesNotContain("ChildPositionIds(connectionString", source);
        Assert.DoesNotContain("NextNumber(connectionString", source);
    }
}
