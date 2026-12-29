namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryPriceFeedbackSourceTests
{
    [Fact]
    public void ActualRateEditShowsOnlyTheEditedCellBeforeBackgroundPreparation()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var preview = Source("EstimateView.CostSummary.SalePreview.cs");
        Assert.Contains("IsScopedSummaryRate(column)", source);
        Assert.DoesNotContain("edit.Mode != \"kp\"", preview);
        Assert.Contains("row.Kind is not (\"pos\" or \"system\")", preview);
        var immediate = source.IndexOf("pricePreview = BeginScopedSummarySalePreview(edit, input)", StringComparison.Ordinal);
        var prepare = source.IndexOf("await Task.Run", immediate, StringComparison.Ordinal);
        var writer = source.IndexOf("PrepareScopedSummaryRateCommand", prepare, StringComparison.Ordinal);
        Assert.True(immediate >= 0 && prepare > immediate && writer > prepare);
    }

    [Fact]
    public void GroupRetailRatesAndMarkupPaintOnlyTheirPreparedNativeValuesAfterAdmission()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var route = source[source.IndexOf("private async Task SubmitScopedSummarySinglePriceAsync", StringComparison.Ordinal)..
            source.IndexOf("private static string? SummaryInlineText", StringComparison.Ordinal)];
        var tentative=route.IndexOf("pricePreview = BeginScopedSummarySalePreview(edit, input);",StringComparison.Ordinal);
        var preparation=route.IndexOf("await Task.Run",StringComparison.Ordinal);
        Assert.True(tentative>=0 && preparation>tentative);
        Assert.Contains("EstimateGroups.PreparedRates(ids,field,command.Intent.Changes,", route);
        var group = route[route.IndexOf("if (edit.IsComplexGroup)", StringComparison.Ordinal)..];
        var admitted = group.IndexOf("displayAccepted: () =>", StringComparison.Ordinal);
        Assert.True(admitted >= 0 && group.IndexOf("BeginAdmittedSummaryGroupRate(edit,rates,groupMoney)", StringComparison.Ordinal) > admitted);
        Assert.Contains("NotifyPendingCellOutcome(tentative,PendingCellOutcome.Rejected)",group[admitted..]);
        Assert.Contains("if (!Current()) { NotifyPendingCellOutcome(exact,PendingCellOutcome.Rejected); return; }",group[admitted..]);
        Assert.Contains("pricePreview = WithSummaryDraft(exact,prepared,groupDraft!,groupEdit:edit)",group);
        var labels = Source("EstimateView.CostSummary.SalePreview.cs");
        var tentativeRate=labels[labels.IndexOf("private Action<PendingCellOutcome>? BeginScopedSummarySalePreview",StringComparison.Ordinal)..
            labels.IndexOf("private Action<PendingCellOutcome>? BeginAdmittedSummarySingleRate",StringComparison.Ordinal)];
        // Instant tentative group feedback owns only the entered rate token;
        // dependent money still belongs to the exact admitted native frame.
        Assert.Contains("!ScopedSummaryInlineAdmissionCurrent(edit)",tentativeRate);
        Assert.Contains("if(problem is not null)return null;",tentativeRate);
        Assert.Contains("_summaryGroupNative.TryGetValue(originals,out var proof)",tentativeRate);
        Assert.Contains("ReferenceEquals(proof.Data,edit.Data) && proof.Contract==edit.Contract",tentativeRate);
        Assert.Contains("proof.Epoch==edit.Cursor.ProtocolEpoch && proof.Field==field",tentativeRate);
        Assert.Contains("edit.MemberIds.AsSpan().SequenceEqual(proof.Members)",tentativeRate);
        Assert.Contains("edit.MemberIds.All(id=>originals.Numbers.TryGetValue((id,field),out var native)",tentativeRate);
        Assert.Contains("native.Identity.ProtocolEpoch==edit.Cursor.ProtocolEpoch && native.ContractId==edit.Contract",tentativeRate);
        Assert.Contains("edit.IsComplexGroup ? planning || materialGroup ? row.BeginSalePricePreview(text,edit.Field) : null",tentativeRate);
        Assert.DoesNotContain("money:",tentativeRate);
        Assert.Contains("SummaryGroupRateText(rates.Uniform)", labels);
        Assert.Contains("SummaryMoneyDisplay.Unit(rates.Uniform, !rates.IsUniform, false)", labels);
        var markup=Source("EstimateView.CostSummary.Markup.cs");
        Assert.Contains("displayAccepted: () =>", markup);
        var frame=markup.IndexOf("display=PrepareSummaryMarkupDisplay(prepared,ids,lookup)",StringComparison.Ordinal);
        var submit=markup.IndexOf("return SubmitPreparedSummaryMarkupAsync(prepared,ids,caption,input,current,edit.Row,",StringComparison.Ordinal);
        Assert.True(frame>=0 && submit>frame);
        Assert.Contains("if(data is not null)money=SqlServerCostSummary.PreparedMoneyRows(data,ids,prepared.Intent.Changes)",markup);
        Assert.Contains("if(!ReferenceEquals(display.Writer,prepared) || display.Prices.Count==0)return;",markup);
        Assert.Contains("PreparedSummaryMarkupLabel(row, display.Prices)",markup);
    }

    [Fact]
    public void StandaloneRateReplacesTentativeTextOnlyWithTheActualAdmittedNativeFrame()
    {
        var source=Source("EstimateView.CostSummary.cs");
        var route=source[source.IndexOf("private async Task SubmitScopedSummarySinglePriceAsync",StringComparison.Ordinal)..
            source.IndexOf("private static string? SummaryInlineText",StringComparison.Ordinal)];
        var prepare=route.IndexOf("EstimateGroups.PreparedRates(ids,field,command.Intent.Changes,",StringComparison.Ordinal);
        var single=route.LastIndexOf("await SubmitScopedCellAsync(prepared, ids, name, field, input, ownerBeforeAdmission: Current,",StringComparison.Ordinal);
        var admit=route.IndexOf("displayAccepted: () =>",single,StringComparison.Ordinal);
        var revoke=route.IndexOf("NotifyPendingCellOutcome(tentative,PendingCellOutcome.Rejected)",admit,StringComparison.Ordinal);
        var paint=route.IndexOf("var exact=BeginAdmittedSummarySingleRate(edit,rates,money,prepared)",revoke,StringComparison.Ordinal);
        Assert.True(prepare>=0 && single>prepare && admit>single && revoke>admit && paint>revoke);
        Assert.Contains("if(!Current())return;",route[revoke..paint]);
        Assert.Contains("WithSummaryAggregate(exact,prepared,exact is null ? null : money)",route[paint..]);
        Assert.DoesNotContain("BeginScopedSummarySalePreview(edit, input, money)",route);
        var preview=Source("EstimateView.CostSummary.SalePreview.cs");
        var singlePaint=preview[preview.IndexOf("private Action<PendingCellOutcome>? BeginAdmittedSummarySingleRate",StringComparison.Ordinal)..
            preview.IndexOf("private Action<PendingCellOutcome>? BeginAdmittedSummaryGroupRate",StringComparison.Ordinal)];
        Assert.Contains("rates.Rates.TryGetValue(id,out var rate)",singlePaint);
        Assert.Contains("money.Count!=1",singlePaint);
        Assert.Contains("post.UPrice==(rate??0m)",singlePaint);
        Assert.DoesNotContain("ValidateCellInput",singlePaint);
    }

    [Fact]
    public void EqualWatermarkCanAdvanceObserverInstanceButQuietIsNotNoRecovery()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var writer = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("observed.Version == edit.Observed.Version", source);
        Assert.Contains("observed.IsCompletedContinuationOf(edit.Observed)", source);
        Assert.DoesNotContain("Подготовка цены Сводной…", source);
        Assert.DoesNotContain("ToolTip=\"{Binding PreviewSalePriceStatus}\"", Source("EstimateSummaryPanel.xaml"));
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(", writer);
        Assert.Contains("PendingCellOutcome.Uncertain", writer);
    }

    private static string Source(string name)
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, app, name));
    }
}
