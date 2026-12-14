using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedExportSourceTests
{
    [Fact]
    public void InvalidPrintIdIsRejectedBeforeConnectionAccess()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Workspace.ReadDocumentMetadata(null!, 0));
    }

    [Fact]
    public void ExportUsesScopedHeaderAndCapturedProfile()
    {
        var source = Source("MainWindow.ContractExport.cs");
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, contractId, token, transaction)", source);
        Assert.DoesNotContain("Workspace.Documents(conn)", source);
        Assert.DoesNotContain("SqlServerWorkspace.ReadContract(conn, contractId)", source);
        Assert.DoesNotContain("TagRules.Load(conn)", source);
        Assert.Contains("requisites.RawSmrPercent", source);
        Assert.Contains("estimate.PrintManualNumbering", source);
        Assert.Contains("LoadKpPrintData(connectionString, expected.Id, expectedRevision)", source);
        Assert.Contains("LoadKpPrintData(connectionString, doc, expectedRevision, nonce, displayed)", source);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", source);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, token, displayed)", source);
        Assert.Contains("ReadKpPrintProjection(conn, expected.Id, tx, token)", source);
        Assert.Contains("EstimateReader.LoadSqlAsync(conn, contractId, token, transaction, includeDiscount: true)", source);
        Assert.Contains("SqlServerKpRequisites.Read(conn, contractId, transaction, token)", source);
        Assert.Contains("CaptureDocumentFileRoute(connectionString)", source);
        Assert.Contains("route.ScopedOwner?.ScopedCursor", source);
        var projection = source[source.IndexOf("private static KpSnapshot ReadKpPrintProjection", StringComparison.Ordinal)..
            source.IndexOf("private static KpSnapshot LoadKpPrintData(string connectionString, DocRow", StringComparison.Ordinal)];
        Assert.DoesNotContain("SqlServerDatabase.Revision", projection);
        Assert.Equal(2, projection.Split("conn, transaction))").Length - 1);
        Assert.Contains("if (_kpExportInProgress ||", source);
        Assert.Contains("finally { _kpExportInProgress = false; }", source);
    }

    [Fact]
    public void ControlReportChecksRevisionAfterReaderDisposalAndGuardsLateDialog()
    {
        var source = Source("ProcurementControlExport.cs");
        Assert.Contains("ProcurementRequestPlanner.ReadReport(connectionString, contractId,", source);
        Assert.Contains("ProcurementRequestPlanner.ReportKind.Control", source);
        var pane = Source("ProcurementPane.Exports.cs");
        Assert.Contains("if (_controlExportBusy || !IsLoaded) return;", pane);
        Assert.Contains("if (!IsCurrent()) return;", pane);
        Assert.Contains("finally { _controlExportBusy = false; }", pane);
    }

    [Fact]
    public void SummaryExportCancelledOnDetachAndAuthoritativeInvalidation()
    {
        Assert.Contains("_summaryExcelCancellation?.Cancel();", Source("EstimateView.xaml.cs"));
        Assert.Contains("_summaryExcelCancellation?.Cancel();", Source("EstimateView.CostSummary.cs"));
    }

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }
}
