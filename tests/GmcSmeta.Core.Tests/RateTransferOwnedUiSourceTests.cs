namespace GmcSmeta.Core.Tests;

public sealed class RateTransferOwnedUiSourceTests
{
    [Fact]
    public void ScopedMenuNamesRateCopyAndRequiresTheRegisteredOptionalKind()
    {
        var menu = AppResourceSource.ReadSource("EstimateView.DocumentActions.cs");
        Assert.Contains("Скопировать расценки…", menu);
        Assert.Contains("Current() && CanOpenRateTransfer()", menu);
        var header = AppResourceSource.ReadSource("EstimateView.Header.cs");
        var shared = header[header.IndexOf("private bool CanOpenRateTransfer()", StringComparison.Ordinal)..
            header.IndexOf("private string RateTransferUnavailableReason()", StringComparison.Ordinal)];
        Assert.Contains("_estimate is { } snapshot && _isKp && !_doc.IsStage && !_doc.StageRest", shared);
        Assert.Contains("_scopedReadNonce is null ? CanChangeHeader(snapshot, _publishedEstimateRevision, false) : CanOpenScopedRateTransfer()", shared);
        var route = AppResourceSource.ReadSource("EstimateView.ScopedRateTransfer.cs");
        Assert.Contains("CanOpenScopedRateTransfer() => !_scopedRateTransferOpen && ScopedRateTransferReady();", route);
        Assert.Contains("ScopedRateTransferAdmitted() &&", route);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", route);
        Assert.Contains("SqlWriteProtocolAdmission.IsFixture32Kind(SqlServerRateTransfer.OwnedCommand.FixtureKind)", route);
        Assert.Contains("_scopedFeedKinds?.Contains(SqlServerRateTransfer.OwnedCommand.FixtureKind) == true", route);
    }

    [Fact]
    public void OwnedHeaderRoutesExclusivelyToOwnedDialogAndOneFifoCommand()
    {
        var header = AppResourceSource.ReadSource("EstimateView.Header.cs").ReplaceLineEndings("\n");
        var handler = header[header.IndexOf("private void TransferRates_Click", StringComparison.Ordinal)..];
        Assert.Contains("if (_scopedReadNonce is not null)", handler);
        Assert.Contains("OpenScopedRateTransfer(snapshot);\n            return;", handler);
        var route = AppResourceSource.ReadSource("EstimateView.ScopedRateTransfer.cs");
        Assert.Contains("CaptureOwnedAsync", route);
        Assert.Contains("reviewed.PrepareSingleCustomerPrice(", AppResourceSource.ReadSource("RateTransferDialog.xaml.cs"));
        Assert.Contains("SubmitScopedEstimateAsync", route);
        Assert.DoesNotContain("ApplyTransferWithReceipt", route);
    }

    [Fact]
    public void OwnedSourcePickerChecksTheSelectedObjectAndInvalidatesLatePreviews()
    {
        var route = AppResourceSource.ReadSource("EstimateView.ScopedRateTransfer.cs");
        Assert.Contains("main.CaptureScopedRateDonors(doc, this, allowOtherObjects: true)", route);
        Assert.Contains("requiredSourceObjectId: sources[source].ObjectId", route);
        Assert.Contains("requiredObjectId: doc.ObjectId", route);
        Assert.Contains("ownerBeforeAdmission: () => Owner() && SourceCurrent(command.SourceId)", route);
        Assert.DoesNotContain("dbo.contracts", route);
        var shell = AppResourceSource.ReadSource("MainWindow.ScopedRateDonors.cs");
        Assert.Contains("d.ObjectId == target.ObjectId", shell);
        Assert.Contains("bool allowOtherObjects = false", shell);
        Assert.Contains("o.Id == donor.ObjectId && !o.Archived", shell);
        Assert.Contains("DocumentLocallyCurrent(donor) && CanStartDocumentMutation(donor)", shell);
        Assert.Contains("DocumentLocallyCurrent(d) && CanStartDocumentMutation(d)",shell);
        var mutation=AppResourceSource.ReadSource("MainWindow.DocumentMutation.cs");
        Assert.Contains("cached.CanTransferDocument",mutation);
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        Assert.Contains("++_previewGeneration", dialog);
        var capture = dialog.IndexOf("await owned.Capture(sourceId, materials, purchase)", StringComparison.Ordinal);
        var stale = dialog.IndexOf("generation != _previewGeneration", capture, StringComparison.Ordinal);
        var source = dialog.IndexOf("original.SourceObject != source.ObjectId", capture, StringComparison.Ordinal);
        var publish = dialog.IndexOf("_ownedOriginal = original", capture, StringComparison.Ordinal);
        Assert.True(capture >= 0 && stale > capture && source > stale && publish > source);
    }

    [Fact]
    public void OwnedComponentOrStagePairHasAnExplanationAndCannotConfirmZeroOrApply()
    {
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        Assert.Contains("original.HasOwnedOrdinaryRatePair(row.Source.Id, target.Id)", dialog);
        Assert.Contains("OwnedPairUnavailable(row) ? OwnedPairUnavailableText : row.Status", dialog);
        Assert.Contains("selected.ZeroReview && !OwnedPairUnavailable(selected)", dialog);
        Assert.Contains("ZeroButton.IsEnabled = canReview && !pairUnavailable", dialog);
        Assert.Contains("!_excluded.Contains(row.Source.Id) && !OwnedPairUnavailable(row) && OwnedTargetReviewed(row)",dialog);
        Assert.Contains("(row.Changes.Length>0 || OwnedPurchaseMode && row.SupplierChange is not null)",dialog);
        Assert.Contains("PreviewGrid.SelectedItems.OfType<RatePreviewRow>().All(item => OwnedRowReady(item.Row))",dialog);
        Assert.Contains("selection.Length != PreviewGrid.SelectedItems.Count",dialog);
        Assert.Contains("selection.Any(row => !OwnedRowReady(row))",dialog);
        Assert.Contains("WriteAttempted || !ApplyButton.IsEnabled", dialog);
        Assert.Contains("SelectedRow() is not { Target: { } target } row || !OwnedRowReady(row)",dialog);
    }

    [Fact]
    public void OwnedReplacementConfirmsTheOneSelectedRowAndRejectsAnEditedPreview()
    {
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        Assert.Contains("""OverwriteCheck.Content = "Предлагать замену цены клиента";""", dialog);
        var route = dialog.Split("private async Task ApplyOwnedSelectionAsync(", 2)[1]
            .Split("private async Task SubmitOwnedAsync(", 2)[0];
        var selected = route.IndexOf("SelectedRow() is not", StringComparison.Ordinal);
        var confirm = route.IndexOf("Заменить только эту цену?", StringComparison.Ordinal);
        var recheck = route.IndexOf("!ReferenceEquals(SelectedRow(), row)", StringComparison.Ordinal);
        var submit = route.IndexOf("await SubmitOwnedAsync", StringComparison.Ordinal);
        Assert.True(selected >= 0 && confirm > selected && recheck > confirm && submit > recheck);
        Assert.Contains("generation != _previewGeneration", route[confirm..submit]);
        Assert.Contains("!owned.SourceCurrent(sourceId)", route[confirm..submit]);
        Assert.Contains("replaceConfirmed: replaceFilled", route[submit..]);
        var toggle = dialog.Split("private void Invalidate_Changed(", 2)[1]
            .Split("private void Refresh_Changed(", 2)[0];
        Assert.Contains("ReferenceEquals(sender, OverwriteCheck)", toggle);
        Assert.Contains("++_previewGeneration;", toggle);
        Assert.Contains("RefreshRows();", toggle);
        Assert.DoesNotContain("Capture(", toggle);
        Assert.DoesNotContain("ApplyTransferWithReceipt", route);
    }

    [Fact]
    public void WorkModeShowsBothReviewedRatesAndSubmitsThemThroughTheSameFifo()
    {
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        Assert.Contains("Вместо цены клиента: расценки СМР", dialog);
        Assert.Contains("SmrCheck.IsChecked == true ? RateFields.Work : [RateFields.Price]", dialog);
        Assert.Contains("row.Changes.Select", dialog);
        Assert.Contains("reviewed.PrepareSingleWorkRates(row.Source.Id, target.Id, row.Changes", dialog);
        Assert.Contains("await owned.Submit(command)", dialog);
    }

    [Fact]
    public void PurchaseModeCapturesItsOwnProtectedPreviewAndUsesTheOwnedWriterForOneOrMany()
    {
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        Assert.Contains("Закупочные цены и поставщики", dialog);
        Assert.Contains("if (purchase != OwnedPurchaseMode)", dialog);
        Assert.Contains("original.HasOwnedPurchaseRatePair(row.Source.Id, target.Id)", dialog);
        Assert.Contains("reviewed.PreparePurchaseRates([new(row.Source.Id, target.Id, row.Changes, row.SupplierChange)], overwrite", dialog);
        Assert.Contains("original.HasOwnedSupplierOnlyPair(row.Source.Id,target.Id)",dialog);
        Assert.Contains("Перенести только поставщика? Цена останется без изменений.",dialog);
        var writer=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerRateTransfer.OwnedCommand.cs");
        Assert.Contains("var changed=positions.Where(pair=>pair.Value.Count>0).ToArray()",writer);
        Assert.Contains("if(changed.Length==0) return;",writer);
        Assert.Contains("SupplierOnlyPriceDependencies",writer);
        Assert.Contains("reviewed.PreparePurchaseRates(chosen, overwrite", dialog);
        Assert.Contains("chosen.Add(new(row.Source.Id, target.Id, row.Changes,row.SupplierChange))",dialog);
        Assert.Contains("Поставщики в {supplierChanges} закупках будут назначены или заменены",dialog);
        var sql = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerRateTransfer.OwnedBatch.cs");
        Assert.Contains("SET purchase_price=v.purchase_price", sql);
        Assert.Contains("IF @@ROWCOUNT<>@purchase", sql);
        Assert.Contains("SET purchase_price=v.purchase_price,formulas=v.formulas",sql);
        Assert.Contains("IF @@ROWCOUNT<>@purchaseFormula",sql);
        Assert.Contains("SET price=v.price,formulas=v.formulas",sql);
        Assert.Contains("IF @@ROWCOUNT<>@priceFormula",sql);
        Assert.Contains("Формула цены получателя будет заменена числом.",dialog);
        Assert.Contains("Формул получателя, заменяемых числом:",dialog);
    }

    [Fact]
    public void PreparingAnOwnedTransferDoesNotBlockTheDispatcherOrSubmitAReplacedPreview()
    {
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        var route = dialog[dialog.IndexOf("private async Task SubmitOwnedAsync(", StringComparison.Ordinal)..];
        var prepare = route.IndexOf("await Task.Run(prepare)", StringComparison.Ordinal);
        var recheck = route.IndexOf("!ReferenceEquals(_ownedOriginal, reviewed)", StringComparison.Ordinal);
        var submit = route.IndexOf("await owned.Submit(command)", StringComparison.Ordinal);
        Assert.True(prepare >= 0 && recheck > prepare && submit > recheck);
    }

    [Fact]
    public void ReadbackAndInverseUseExistingScopedOwnerAndReceipt()
    {
        var host = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("RateTransferReadbackOperation", host);
        Assert.Contains("await TryRunScopedRateTransferHistoryAsync(undo, previous)", host);
        var route = AppResourceSource.ReadSource("EstimateView.ScopedRateTransfer.cs");
        var history = route[route.IndexOf("private async Task<bool> TryRunScopedRateTransferHistoryAsync(", StringComparison.Ordinal)..];
        Assert.Contains("var session = _scopedSession;", history);
        Assert.Contains("ReferenceEquals(steps[^1].Command, previous.Command)", history);
        Assert.Contains("ReferenceEquals(steps[^1].Result, previous.Result)", history);
        Assert.Contains("session == _scopedSession", history);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(session, previous.Command.Intent, previous.Result) && ScopedRateTransferHistorySurfaceCurrent(command)", history);
        var guard = history.IndexOf("if (!Owner()) return true;", StringComparison.Ordinal);
        var inverse = history.IndexOf("CreateInverse(Guid.NewGuid(), session, previous.Result)", StringComparison.Ordinal);
        var submit = history.IndexOf("ownerBeforeAdmission: Owner", StringComparison.Ordinal);
        Assert.True(guard >= 0 && inverse > guard && submit > inverse);
    }
}
