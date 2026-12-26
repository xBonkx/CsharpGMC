namespace GmcSmeta.Core.Tests;

public sealed class SummaryRoundTripIntegrationSourceTests
{
    private static string Source(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", relative);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void PreviewAndExportShareRawInputsWithinRevisionFence()
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerSummaryExcel.cs");
        Assert.Equal(2, source.Split("ReadWriteInputs(conn, null, contractId, before, token)").Length - 1);
        Assert.Equal(2, source.Split("before != SqlReadCancellation.Revision(conn, token)").Length - 1);
        Assert.Contains("CombineExportInputs(raw, financial)", source);
        Assert.Contains("SummaryRoundTripPlan.Build(raw, file)", source);
    }

    [Fact]
    public void ApplyProducesUndoPairBeforeAcknowledgedCommit()
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerSummaryExcel.Apply.cs");
        var confirm = source.IndexOf("SummaryRoundTripPlan.Confirm(expected, current)", StringComparison.Ordinal);
        var before = source.IndexOf("var beforeUndo = SqlServerUndo.Snapshot", StringComparison.Ordinal);
        var after = source.IndexOf("var afterUndo = SqlServerUndo.Snapshot", StringComparison.Ordinal);
        var commit = source.IndexOf("tx.Commit()", StringComparison.Ordinal);
        var result = source.IndexOf("return new(changed, committed, beforeUndo, afterUndo)", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && before > confirm && after > before && commit > after && result > commit);
        Assert.Contains("RequirePilotDatabase(connectionString)", source);
        Assert.Contains("IsolationLevel.Serializable", source);
    }

    [Fact]
    public void UiRechecksAfterExplicitPreviewAndRecordsOneUndo()
    {
        var source = Source("GmcSmeta.App/EstimateView.SummaryRoundTrip.cs");
        const string guard="SummaryRoundTripCanImport(target)", queue="RunSummaryWriteAsync(target.Revision";
        var preview = source.IndexOf("SummaryRoundTripUi.ReadPreviewAsync", StringComparison.Ordinal);
        var dialog = source.IndexOf("SummaryRoundTripUi.Confirm", preview, StringComparison.Ordinal);
        var recheck = source.IndexOf(guard, dialog, StringComparison.Ordinal);
        var gate = source.IndexOf(queue, recheck, StringComparison.Ordinal);
        var apply = source.IndexOf("SqlServerSummaryExcel.Apply(target.ConnectionString", gate, StringComparison.Ordinal);
        var undo = source.IndexOf("undo.RecordChange(target.ContractId, result.Before, result.After)", apply, StringComparison.Ordinal);
        Assert.True(preview >= 0 && dialog > preview && recheck > dialog && gate > recheck && apply > gate && undo > apply);
    }

    [Fact]
    public void OwnedWorkbookRechecksAfterExplicitPreviewAndUsesReceiptOwnedHistory()
    {
        var source=Source("GmcSmeta.App/EstimateView.SummaryWorkbookExchange.cs");
        var confirm=source.IndexOf("if(!Current() || !SummaryRoundTripUi.Confirm(window,preview))return;",StringComparison.Ordinal);
        var after=source.IndexOf("await Fresh(ct);",confirm,StringComparison.Ordinal);
        var guard=source.IndexOf("if(!Current())throw Changed();",after,StringComparison.Ordinal);
        var queue=source.IndexOf("await SubmitScopedCellAsync(prepared,ids",guard,StringComparison.Ordinal);
        Assert.True(confirm>=0 && after>confirm && guard>after && queue>guard);
        Assert.Contains("OwnerCurrent);",source[queue..]);
        var inverse=source[source.IndexOf("private async Task<bool> TryRunScopedSummaryWorkbookHistoryAsync",StringComparison.Ordinal)..
            source.IndexOf("private static IReadOnlyList<SqlEstimateIdentityCommand.ExcelReplacement> SummaryReplacementInputs",StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(previous.Result,steps[^1].Result)",inverse);
        Assert.Contains("command.Intent.ProtocolEpoch==cursor.ProtocolEpoch",inverse);
        Assert.Contains("command.CreateInverse(session,previous.Result,Guid.NewGuid())",inverse);
        Assert.Contains("if(!Ready())return true;",inverse);
        Assert.Contains("ownerBeforeAdmission:OwnerCurrent",inverse);
        Assert.DoesNotContain("SqlServerSummaryExcel.Apply",inverse);
    }

    [Fact]
    public void EditableWorkbookRoutesRecheckLegacyProtocolBeforeAndAfterFileDialogs()
    {
        var ui = Source("GmcSmeta.App/SummaryRoundTripUi.cs");
        Assert.Contains("!main._startupClosed && main.ScopedShellNonce is null", ui);
        Assert.Contains("!main._startupClosed && main.SqlWritesEnabled", ui);
        Assert.Contains("}, token, isCurrent);", ui);
        var preview = ui.IndexOf("internal static async Task<ImportRequest?> ReadPreviewAsync", StringComparison.Ordinal);
        var before = ui.IndexOf("!isCurrent()", preview, StringComparison.Ordinal);
        var picker = ui.IndexOf("picker.ShowDialog()", before, StringComparison.Ordinal);
        var after = ui.IndexOf("!isCurrent()", picker, StringComparison.Ordinal);
        var dispatch = ui.IndexOf("Task.Run", after, StringComparison.Ordinal);
        Assert.True(preview >= 0 && before > preview && picker > before && after > picker && dispatch > after);

        var save = Source("GmcSmeta.App/ContractDocumentSave.cs");
        var first = save.IndexOf("isCurrent?.Invoke() == false", StringComparison.Ordinal);
        var modal = save.IndexOf("var path = Destination", first, StringComparison.Ordinal);
        var second = save.IndexOf("isCurrent?.Invoke() == false", modal, StringComparison.Ordinal);
        var render = save.IndexOf("return await SaveAsync", second, StringComparison.Ordinal);
        Assert.True(first >= 0 && modal > first && second > modal && render > second);

        var estimate = Source("GmcSmeta.App/EstimateView.SummaryRoundTrip.cs");
        Assert.Contains("_scopedReadNonce is null && MainWindow.LegacySummaryRoundTripCurrent(target.ConnectionString)", estimate);
        Assert.Contains("() => SummaryRoundTripCurrent(target)", estimate);
        Assert.Contains("() => SummaryRoundTripCanImport(target)", estimate);
        Assert.Contains("_scopedReadNonce is not null || !MainWindow.LegacySummaryRoundTripCurrent", estimate);
        // Keep the existing non-editable scoped report; no legacy read fallback.
        Assert.Contains("SummaryExcel_Click(sender, e);", estimate);
    }

    [Fact]
    public void OwnedCalculationExportReusesCompleteReadersAndNeverOffersImport()
    {
        var menu = Source("GmcSmeta.App/EstimateView.SummaryRoundTrip.cs");
        Assert.Contains("ExportSummaryExcelAsync(calculation: true)", menu);
        Assert.Contains("import: null, report:", menu);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor)", menu);
        var writer = Source("GmcSmeta.App/EstimateView.SummaryExcel.cs");
        Assert.Contains("CaptureOwnedProjectionCheckpoint(conn, tx, inner, displayed: observed)", writer);
        Assert.Contains("SqlKpExportProjection.SameSummary(data, capture.Financial)", writer);
        Assert.Contains("connection, nonce, calculationCursor, kinds,", writer);
        Assert.Contains("fresh.Document == source.Document && SqlKpExportProjection.SameSummary(source.Summary, fresh.Summary)", writer);
        Assert.Contains("SummaryRoundTripExport.Create", writer);
        Assert.Contains("calculationOnly: true", writer);
        Assert.Contains("requireFresh: nonce is null ? null : RequireFresh", writer);
        Assert.DoesNotContain("SqlServerSummaryExcel.Apply", writer);

        var sql = Source("GmcSmeta.Core/Db/SqlServerSummaryExcel.cs");
        var read = sql[sql.IndexOf("CaptureForCalculation", StringComparison.Ordinal)..
            sql.IndexOf("public static SummaryRoundTripPlan.Preview", StringComparison.Ordinal)];
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, tx)", read);
        Assert.Contains("ReadWriteInputs(conn, tx, contractId", read);
        Assert.Contains("transaction: tx, rehearsalSchema: 32", read);
        Assert.Contains("SummaryRoundTripPlan.CombineExportInputs(raw, financial)", read);
        Assert.DoesNotContain("Revision(", read);
        Assert.Contains("tx.IsolationLevel == IsolationLevel.Snapshot", Source("GmcSmeta.Core/Db/SqlServerSummaryExcel.Apply.cs"));
        Assert.Contains("Загрузки обратно в S‑01 нет.", Source("GmcSmeta.App/SummaryRoundTripExport.cs"));
    }

    [Fact]
    public void MenuKeepsReportAndShowsFullPreviewWithSafeCancel()
    {
        var ui = Source("GmcSmeta.App/SummaryRoundTripUi.cs");
        Assert.Contains("Выгрузить сводную…", ui);
        Assert.Contains("Загрузить изменения…", ui);
        Assert.Contains("Выгрузить текущий вид (отчёт)…", ui);
        Assert.Contains("preview.Changes.Select", ui);
        Assert.Contains("IsCancel = true, IsDefault = true", ui);
        Assert.Contains("IsDefault = false", ui);
        Assert.Contains("IsWritablePilot", ui);
        Assert.Contains("Click=\"SummaryExcelMenu_Click\"", Source("GmcSmeta.App/EstimateSummaryPanel.xaml"));
        Assert.Contains("SummaryRoundTripUi.OpenMenu(button, SummaryRoundTripCanImport(target)", Source("GmcSmeta.App/EstimateView.SummaryRoundTrip.cs"));
    }
}
