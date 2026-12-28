namespace GmcSmeta.Core.Tests;

public sealed class ShipmentCommittedReadbackSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void FullReadbackMustPublishBeforeSuccess()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        var loading = Source("ShipmentsPane.Loading.cs");
        Assert.Contains("HasCacheActivity => _shipmentReadback is not null", source);
        Assert.Contains("outcome.ShipmentId ?? shipmentId", source);
        Assert.Contains("new ShipmentReadback(shipmentId, ex.Message, Committed: false)", source);
        Assert.Contains("if (_shipmentReadback is not null)", source);
        Assert.Contains("readback?.ShipmentId ?? requestedId", loading);
        Assert.Contains("!IsVisible && (!requiredReadback || readback is not null)", loading);
        Assert.Contains("PublishShipmentSnapshot(snapshot, gridState, targetId, CurrentVisit)", loading);
        Assert.Contains("ReferenceEquals(_shipmentReadback, readback)", loading);
        var unknown = loading.IndexOf("if (!readback.Committed)", StringComparison.Ordinal);
        var missingCreation = loading.IndexOf("readback.MustMatchTarget && snapshot.ShipmentId != readback.ShipmentId", StringComparison.Ordinal);
        var settle = loading.IndexOf("_shipmentReadback = null;", StringComparison.Ordinal);
        Assert.True(unknown >= 0 && missingCreation > unknown && settle > missingCreation);
        Assert.Contains("MustMatchTarget: outcome.ShipmentId.HasValue", source);
        Assert.Contains("не подтверждён", loading);
    }

    [Fact]
    public void OnlyTheExactNewPublishedSnapshotCanSettleACommittedReceipt()
    {
        var loading = Source("ShipmentsPane.Loading.cs");
        var reload = loading[loading.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal)..
            loading.IndexOf("private bool PublishShipmentSnapshot", StringComparison.Ordinal)];
        var identity = reload.IndexOf("bool CurrentVisitIdentity()", StringComparison.Ordinal);
        var oldCursor = reload.IndexOf("bool CurrentVisit() => CurrentVisitIdentity()", StringComparison.Ordinal);
        var publish = reload.IndexOf("if (!PublishShipmentSnapshot(snapshot, gridState, targetId, CurrentVisit)) return;", StringComparison.Ordinal);
        var settle = reload.IndexOf("if (readback is not null && CurrentVisitIdentity()", StringComparison.Ordinal);
        var unknown = reload.IndexOf("if (!readback.Committed)", StringComparison.Ordinal);
        var confirmed = reload.IndexOf("else if (_pendingScopedShipment is { Result: not null } scopedPending)", StringComparison.Ordinal);
        Assert.True(identity >= 0 && oldCursor > identity && publish > oldCursor && settle > publish &&
            unknown > settle && confirmed > unknown);
        var visit = reload[identity..oldCursor];
        Assert.Contains("!token.IsCancellationRequested", visit);
        Assert.Contains("generation == _loadGeneration && attachment == _attachmentGeneration", visit);
        Assert.Contains("IsLoaded && (IsVisible", visit);
        Assert.Contains("ReadAdmissionCurrent && ReceiptVisitCurrent() && !HasShipmentGridEdit()", visit);
        Assert.Contains("ReferenceEquals(displayed, _scopedShipmentCursor)", reload[oldCursor..publish]);
        Assert.Contains("readbackSelectionGeneration != _shipmentSelectionGeneration", reload[..publish]);
        var receiptIdentity = reload[settle..unknown];
        Assert.Contains("ReferenceEquals(snapshot.Object, _objectSnapshot)", receiptIdentity);
        Assert.Contains("ReferenceEquals(snapshot.Object.Cursor, _scopedShipmentCursor)", receiptIdentity);
        Assert.Contains("_shipmentId == snapshot.ShipmentId && (Current?.Id ?? 0) == snapshot.ShipmentId", receiptIdentity);
        Assert.Contains("ReferenceEquals(_shipmentReadback, readback)", receiptIdentity);
        Assert.DoesNotContain("ReferenceEquals(displayed, _scopedShipmentCursor)", receiptIdentity);
        var unknownEnd = reload.IndexOf("else if (readback.MustMatchTarget", unknown, StringComparison.Ordinal);
        Assert.DoesNotContain("_shipmentReadback = null", reload[unknown..unknownEnd]);
        Assert.DoesNotContain("_pendingScopedShipment = null", reload[unknown..unknownEnd]);
        var matching = reload.IndexOf("VerifyScopedShipmentReadback(scopedPending, snapshot)", confirmed, StringComparison.Ordinal);
        var clearing = reload.IndexOf("_shipmentReadback = null", confirmed, StringComparison.Ordinal);
        Assert.True(matching > confirmed && clearing > matching);
    }

    [Fact]
    public void LiveEditorBlocksReadbackBeforeMutationAndPreservesReceipt()
    {
        var loading = Source("ShipmentsPane.Loading.cs");
        var reload = loading[loading.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal)..];
        var editor = reload.IndexOf("GridEditInteraction.EditingCellContent(LinesGrid) is not null", StringComparison.Ordinal);
        var idle = reload.IndexOf("!GridEditInteraction.FinishIdleRowEdit(LinesGrid)", StringComparison.Ordinal);
        var invalidate = reload.IndexOf("_revision = string.Empty;", StringComparison.Ordinal);
        Assert.True(editor >= 0 && idle > editor && invalidate > idle);
        Assert.Contains("!ReferenceEquals(pendingBefore, _shipmentReadback)) return;", reload[idle..invalidate]);
        Assert.DoesNotContain("_shipmentReadback = null;", reload[..invalidate]);
        Assert.Contains("bool CurrentVisit() => !HasShipmentGridEdit() && (scopedVisitCurrent?.Invoke() ?? true);", reload);
        var failure = reload.IndexOf("// A failed refresh must not clear a live editor", StringComparison.Ordinal);
        var clear = reload.IndexOf("ClearShipment(ShipmentReadbackFailure(readback, ex), nonce is null ? null : ScopedFailureCurrent);", StringComparison.Ordinal);
        Assert.True(failure >= 0 && clear > failure);
        Assert.Contains("if (HasShipmentGridEdit())", reload[failure..clear]);
        var pane = Source("ShipmentsPane.xaml.cs");
        var delta = pane[pane.IndexOf("private async Task<bool> TryApplyChangedRowsAsync", StringComparison.Ordinal)..];
        var read = delta.IndexOf("await Task.Run", StringComparison.Ordinal);
        var guard = delta.IndexOf("if (!CurrentProjection() || selection != _shipmentSelectionGeneration", StringComparison.Ordinal);
        var replace = delta.IndexOf("_rows[index] = row;", StringComparison.Ordinal);
        var revision = delta.IndexOf("_revision = changes.Revision;", StringComparison.Ordinal);
        Assert.True(read >= 0 && guard > read && replace > guard && revision > replace);
        Assert.Contains("!HasShipmentGridEdit();", delta[..read]);
        Assert.Contains("if (!CurrentProjection() || !Equals(Current, changes.Shipment)) return false;", delta[replace..revision]);
    }

    [Fact]
    public void CommittedReadbackOwnsTheSelectionBeforeAndDuringPublication()
    {
        var loading = Source("ShipmentsPane.Loading.cs");
        var reload = loading.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal);
        var capture = loading.IndexOf("var readbackSelectionGeneration = _shipmentSelectionGeneration;", reload, StringComparison.Ordinal);
        var disable = loading.IndexOf("IsEnabled = false;", loading.IndexOf("_building = true;", reload, StringComparison.Ordinal), StringComparison.Ordinal);
        var read = loading.IndexOf("await Task.Run(() => ReadSnapshot", disable, StringComparison.Ordinal);
        var fence = loading.IndexOf("readbackSelectionGeneration != _shipmentSelectionGeneration", read, StringComparison.Ordinal);
        var publish = loading.IndexOf("PublishShipmentSnapshot(snapshot, gridState", read, StringComparison.Ordinal);
        Assert.True(capture > reload && capture < disable && read > disable && fence > read && fence < publish);

        var bind = loading[loading.IndexOf("bool CurrentBind()", publish, StringComparison.Ordinal)..];
        Assert.Contains("CurrentVisit() && (scopedVisitCurrent is null ||", bind);
        Assert.Contains("selectionGeneration == _shipmentSelectionGeneration && (Current?.Id ?? 0) == snapshot.ShipmentId", bind);
    }

    [Fact]
    public void HiddenAndShownWithoutUnloadRetiresOnlyTheReceiptPublication()
    {
        var loading = Source("ShipmentsPane.Loading.cs");
        var pane = Source("ShipmentsPane.xaml.cs");
        var visibility = pane[pane.IndexOf("IsVisibleChanged +=", StringComparison.Ordinal)..
            pane.IndexOf("Unloaded +=", StringComparison.Ordinal)];
        Assert.Contains("++_receiptVisibilityGeneration;", visibility);
        Assert.Contains("var receiptVisibility = _receiptVisibilityGeneration;", loading);
        Assert.Contains("receiptVisibility == _receiptVisibilityGeneration", loading);
        Assert.Contains("if (!ReceiptVisitCurrent()) return;", loading);
        Assert.Contains("ReadAdmissionCurrent && ReceiptVisitCurrent() &&", loading);
        Assert.Contains("!ReceiptVisitCurrent()) return;", loading);

        var operation = pane[pane.IndexOf("private async Task RunOperationAsync", StringComparison.Ordinal)..];
        var capture = operation.IndexOf("var receiptVisibility = _receiptVisibilityGeneration;", StringComparison.Ordinal);
        var read = operation.IndexOf("await ReloadAsync(preserveStatus: true)", StringComparison.Ordinal);
        var release = operation.IndexOf("_quantityBusy = false;", StringComparison.Ordinal);
        var resume = operation.IndexOf("receiptVisibility != _receiptVisibilityGeneration", StringComparison.Ordinal);
        Assert.True(capture >= 0 && read > capture && release > read && resume > release);
        Assert.Contains("ResumeShipmentReadIfNeeded();", operation[resume..]);
    }

    [Fact]
    public void ScopedOrdinaryReadDefersTabReturnUntilInterruptedBindingUnwinds()
    {
        var loading = Source("ShipmentsPane.Loading.cs");
        var cancel = loading[loading.IndexOf("private void CancelOrdinaryShipmentRead()", StringComparison.Ordinal)..
            loading.IndexOf("private void ResumeShipmentReadIfNeeded()", StringComparison.Ordinal)];
        Assert.Contains("_resumeShipmentId = _activeShipmentReadId;", cancel);
        Assert.Contains("if (!_bindingOrdinaryScopedShipment)", cancel);
        Assert.Contains("cancellation.Cancel();", cancel);
        var reload = loading[loading.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal)..
            loading.IndexOf("private bool PublishShipmentSnapshot", StringComparison.Ordinal)];
        Assert.Contains("if (!IsLoaded || _building || _bindingOrdinaryScopedShipment) return;", reload);
        var begin = reload.IndexOf("_bindingOrdinaryScopedShipment = bindingOrdinaryScopedShipment = nonce is not null && cancellation is not null;", StringComparison.Ordinal);
        var publish = reload.IndexOf("PublishShipmentSnapshot(snapshot, gridState, targetId, CurrentVisit)", StringComparison.Ordinal);
        var release = reload.IndexOf("_bindingOrdinaryScopedShipment = false;", StringComparison.Ordinal);
        var resume = reload.IndexOf("ResumeShipmentReadIfNeeded();", StringComparison.Ordinal);
        Assert.True(begin >= 0 && publish > begin && release > publish && resume > release);
        Assert.Contains("if (token.IsCancellationRequested) ResumeShipmentReadIfNeeded();", reload);
    }

    [Fact]
    public void UnknownWriteNeedsExplicitVerificationOnTheSameVisit()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        var refresh = source[source.IndexOf("private async void Refresh_Click", StringComparison.Ordinal)..
            source.IndexOf("private async void Shipment_Changed", StringComparison.Ordinal)];
        var read = refresh.IndexOf("await ReloadAsync", StringComparison.Ordinal);
        var dialog = refresh.IndexOf("Ask(\"Сверка ведомости", StringComparison.Ordinal);
        Assert.True(read >= 0 && dialog > read);
        var recheck = refresh.IndexOf("CanConfirmReadback())", dialog, StringComparison.Ordinal);
        var settle = refresh.IndexOf("_shipmentReadback = null", StringComparison.Ordinal);
        Assert.True(recheck > dialog && settle > recheck);
        Assert.Contains("readback is { Committed: false }", refresh);
        Assert.Contains("attachment == _attachmentGeneration && load == _loadGeneration", refresh);
        Assert.Contains("_shipmentReadback is null && !_needsReloadAfterAttach", source);
    }

    [Fact]
    public void HiddenShipmentCannotInitiateOrConfirmWrite()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("CanStartWrite => LegacyAdmissionCurrent && IsLoaded && IsVisible && IsEnabled", source);
        Assert.Contains("CurrentTarget() => LegacyAdmissionCurrent && IsLoaded && IsVisible && _quantityBusy", source);
        Assert.Contains("if (!LegacyAdmissionCurrent || !IsLoaded || !IsVisible || attachment != _attachmentGeneration) return;", source);
    }

    [Fact]
    public void CreationAndQuantityWritesDistinguishCommitFromCancellation()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("new OperationOutcome(\"Ведомость создана.\", Committed: true, ShipmentId: createdId)", source);
        Assert.Contains("new OperationOutcome(success, Reload: false, Committed: true)", source);
        Assert.Contains("new OperationOutcome(success, Committed: true)", source);
        Assert.Contains("bool Committed = false", source);
    }

    [Fact]
    public void SupplierRequestCannotMarkRowsOutsideItsSnapshot()
    {
        var source = Source("ProcurementPane.Requests.cs");
        var check = source.IndexOf("marked.Any(id => !allowed.Contains(id))", StringComparison.Ordinal);
        var write = source.IndexOf("var revision = operation.BeginWrite();", StringComparison.Ordinal);
        Assert.True(check >= 0 && write > check);
        Assert.Contains("!snapshot.Children.Contains(row.PositionId)", source);
        Assert.Contains("marked.Distinct().Count() != marked.Length", source);
    }
}
