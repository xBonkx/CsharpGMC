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
        Assert.Contains("includeProcurementIdentity:true,includeRequestEvidence:true", scoped);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", scoped);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", scoped);
        Assert.Contains("ReadReportProjection(conn, tx, contractId, kind, query, day, ct, \"\")", scoped);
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
