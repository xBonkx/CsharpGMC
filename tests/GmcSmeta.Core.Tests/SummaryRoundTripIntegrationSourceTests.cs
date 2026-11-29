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

    [Theory]
    [InlineData("EstimateView.SummaryRoundTrip.cs", "SummaryRoundTripCanImport(target)", "RunSummaryWriteAsync(target.Revision")]
    [InlineData("CostSummaryPane.SummaryRoundTrip.cs", "RoundTripCanImport(target, attachment, generation)", "BeginCostOperation()")]
    public void UiRechecksAfterExplicitPreviewAndRecordsOneUndo(string name, string guard, string queue)
    {
        var source = Source("GmcSmeta.App/" + name);
        var preview = source.IndexOf("SummaryRoundTripUi.ReadPreviewAsync", StringComparison.Ordinal);
        var dialog = source.IndexOf("SummaryRoundTripUi.Confirm", preview, StringComparison.Ordinal);
        var recheck = source.IndexOf(guard, dialog, StringComparison.Ordinal);
        var gate = source.IndexOf(queue, recheck, StringComparison.Ordinal);
        var apply = source.IndexOf("SqlServerSummaryExcel.Apply(target.ConnectionString", gate, StringComparison.Ordinal);
        var undo = source.IndexOf("undo.RecordChange(target.ContractId, result.Before, result.After)", apply, StringComparison.Ordinal);
        Assert.True(preview >= 0 && dialog > preview && recheck > dialog && gate > recheck && apply > gate && undo > apply);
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
        Assert.Contains("Click=\"SummaryRoundTripMenu_Click\"", Source("GmcSmeta.App/CostSummaryPane.xaml"));
    }
}
