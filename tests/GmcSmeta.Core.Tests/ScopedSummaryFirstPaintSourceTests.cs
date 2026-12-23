namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryFirstPaintSourceTests
{
    [Fact]
    public void ColdReadOverlapsOneDisplayProjectionWithWriteWitnessesAndOnlyBindsAfterBothComplete()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var load = source.Split("private async Task LoadCostSummaryAsync(")[1]
            .Split("private void SummaryFillSystemFilter()")[0];
        Assert.Contains("void PostFirstRows(", load);
        var posted = load.Split("void PostFirstRows(")[1].Split("var snapshot = await Task.Run")[0];
        Assert.Contains("DispatcherPriority.Background", posted);
        Assert.Contains("!ReadCurrent() || !ScopedReadCurrent(cursor)", posted);
        Assert.Contains("!SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)", posted);
        Assert.Contains("SummaryGrid.ItemsSource is not null || _costSummaryData is not null", posted);
        Assert.DoesNotContain("PublishSummaryEvidence", posted);
        Assert.DoesNotContain("_summaryRevision =", posted);
        var worker = load.Split("var snapshot = await Task.Run")[1].Split("if (!ReadCurrent()) return;")[0];
        Assert.Single(worker.Split("RunOwnedSchema32OnWorker").Skip(1));
        Assert.Contains("rows => PostFirstRows(checkpoint.Cursor, rows, previewToken)", worker);
        Assert.Contains("if (data.Rows.Count <= firstPaintRows || !checkpoint.Cursor.IsCompletedContinuationOf(displayed)) return;", worker);
        Assert.Contains("previewCancel?.Cancel();", worker);
        Assert.Contains("await early.ConfigureAwait(false)", worker);
        Assert.Contains("previewToken.IsCancellationRequested", posted);
        var shared = AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        var borrow = shared.IndexOf("retained?.BorrowSummary(conn, nonce, contract, locked, checkpoint)", StringComparison.Ordinal);
        var data = shared.IndexOf("var summary = source?.Data ?? SqlServerCostSummary.Summary(", StringComparison.Ordinal);
        Assert.True(borrow >= 0 && data > borrow);
        var owner = shared.IndexOf("document.Id != contract", data, StringComparison.Ordinal);
        var ready = shared.IndexOf("displayReady?.Invoke(summary);", owner, StringComparison.Ordinal);
        var proof = shared.IndexOf("ReadScopedSummaryNumbers(conn, tx", ready, StringComparison.Ordinal);
        Assert.True(data >= 0 && data < owner && owner < ready && ready < proof);
        Assert.Contains("canPreview ? StartProjection : null", worker);
        Assert.Contains("PublishLoadedSummary(snapshot.Data", load);
        Assert.Contains("bool ReadCurrent() => CostReadCurrent(request, version, _summaryLoadVersion, contract, connection)", load);
        Assert.Contains("request.IsCurrent && version == currentVersion", AppResourceSource.ReadSource("EstimateView.CostTabQueue.cs"));
        var cleanup = load[load.IndexOf("finally", StringComparison.Ordinal)..];
        var dispose = cleanup.IndexOf("request.Dispose();", StringComparison.Ordinal);
        Assert.True(dispose >= 0 && cleanup.IndexOf("previewView?.ClearFirstPaint();", StringComparison.Ordinal) > dispose);
        var cancel = source.Split("private void CancelSummaryRead()")[1].Split("private void InvalidateCostSummary()")[0];
        Assert.Contains("_summaryLoadRequest.Cancel();", cancel);
        Assert.Contains("SummaryView?.ClearFirstPaint();", cancel);
    }

    [Fact]
    public void OnlyThePlainOrderedProjectionPostsBoundedDisplayRowsBeforeBuildingTheRest()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("List<SummaryFirstPaintRow>? prefix", source);
        var pending = source.Split("List<SummaryFirstPaintRow>? prefix")[1].Split("if (input.Mode == \"same\")")[0];
        Assert.Contains("input.Mode == \"kp\" && input.Sort == \"kp\"", pending);
        Assert.Contains("input.CollapsedSystems.Count == 0", pending);
        Assert.Contains("string.IsNullOrWhiteSpace(input.Search)", pending);
        Assert.Contains("prefix = null; // publish once", pending);
        Assert.Contains("CollectFirstRow(template);", source.Split("for (var i = 0; i < records.Count; i++)")[1]
            .Split("group = new SummaryKpGroupProjection")[0]);
        var panel = AppResourceSource.ReadSource("EstimateSummaryPanel.xaml");
        var overlay = panel.Split("x:Name=\"SummaryFirstPaintOverlay\"")[1].Split("</Border>")[0];
        Assert.Contains("IsHitTestVisible=\"False\"", overlay);
        Assert.Contains("Загружаются остальные строки…", overlay);
        Assert.DoesNotContain("<DataGrid", overlay);
        Assert.Contains("ElementName=SummaryFirstPaintOverlay", panel);
    }

    [Fact]
    public void ColdViewportLengthIsIndependentOfTheInteractiveSearchThreshold()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.Projection.cs");
        var eligibility = source.Split("List<SummaryFirstPaintRow>? prefix")[1].Split("void CollectFirstRow(")[0];
        Assert.Contains("data.Rows.Count > firstPaintRows", eligibility);
        Assert.DoesNotContain("512", eligibility);
        Assert.DoesNotContain("BackgroundSearchRowThreshold", eligibility);
        var view = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("OpeningViewportRowBudget(SummaryGrid.ActualHeight", view);
        Assert.Contains("data.Rows.Count >= BackgroundSearchRowThreshold", view);
    }

}
