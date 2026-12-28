using System.Threading;
using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Display the actual confirmed-history inverse on the same native row
    // and through the same money preview as its forward editor. A stale or
    // unmounted cost projection must not veto an otherwise legal inverse.
    private (Action Begin,Action<PendingCellOutcome> Complete)? CaptureMaterialsHistoryPreview(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous,SqlWritePreparedCommand prepared)
    {
        if(!OrdinaryEstimateMoneyOwner || _visibleEstimateMode!="materials" || _materialsMode!="kp" ||
            _materialsData is not {} data || MaterialsWarmNumericPublication(data) is not {} publication ||
            MaterialsGrid is not {ItemsSource:{}} grid || _scopedCursor is not {} owner ||
            _scopedMaterialsCursor is not {} cursor || !cursor.IsSameCompletedCheckpoint(owner) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true || _scopedReadNonce is not {} nonce ||
            _materialsSalePreviews.Count!=0 || _costTabPreviews.Count!=0 ||
            !MatchesOwnHistoryPreviewInverse(previous,prepared) ||
            previous.Result.Receipt is not {GeneratedIdentity:null} receipt ||
            !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch) ||
            prepared.Intent.Changes.Count!=2 || receipt.Changes.Count!=2)return null;
        if(prepared.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
            c.Target.Field is ("qty" or "price" or "purchase_price")).ToArray() is not [var amount] ||
            amount.Expected.Equals(amount.Desired) || amount.Target.Id<=0 ||
            _materialsById.GetValueOrDefault(amount.Target.Id) is not {ParentId:null,Work:false,IsAreaSummary:false} source ||
            source.NativeReadValues is not {} raw || source.NativeCostValues is not {} costs ||
            !raw.MatchesSaleDisplay(source.Qty,source.Price) || !raw.MatchesSaleBefore(amount.Target.Field,amount.Expected) ||
            !costs.MatchesBefore(amount.Target.Field,amount.Expected) || amount.Target.Field!="price" && source.Fact is not null)return null;
        var id=amount.Target.Id;var field=amount.Target.Field;
        var index=_materialsSort=="kp"?_materialsKpRowIndex:_materialsOrderedIndex;
        var row=index?.Matches(_materialsBuilt)==true?index.Position(id):_materialsBuilt.FirstOrDefault(r=>r.PositionId==id);
        if(row is not {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false} ||
            !ReferenceEquals(row.Source,source) || !GridSelectionScope.IsCurrentRow(grid,row))return null;

        var basis=_scopedMaterialsFinancial;
        bool NativePublished()
        {
            if(!MaterialHistoryPublicationCurrent(previous.Command.Adapter.Kind,nonce) ||
                !ReferenceEquals(publication,MaterialsWarmNumericPublication(data)) ||
                !ReferenceEquals(_materialsById.GetValueOrDefault(id),source) || !ReferenceEquals(row.Source,source))return false;
            if(previous.Command.Adapter is SqlPurchasePriceKeyCommand number && prepared.Adapter is SqlPurchasePriceKeyCommand inverse)
                return ReferenceEquals(previous.Command.Intent,number.Intent) && ReferenceEquals(prepared.Intent,inverse.Intent) &&
                    number.Field==inverse.Field && SqlPositionNumericPolicy.Column(number.Field)==field &&
                    !number.HasDisplayedGroup && !inverse.HasDisplayedGroup && number.PositionIds.SequenceEqual([id]) &&
                    inverse.PositionIds.SequenceEqual([id]) && number.ComponentPositionIds.Length==0 &&
                    (number.IsDirectExistingMaterialsPrice ? MaterialsSaleHistoryPublished(previous) :
                        number.IsOrdinaryProtectedNumber && _scopedMaterialsCells is {} cells && number.MatchesOwnedReadback(receipt,cells.Numbers));
            return previous.Command.Adapter is SqlFinancialGraphCommand before && prepared.Adapter is SqlFinancialGraphCommand reverse &&
                ReferenceEquals(previous.Command.Intent,before.Intent) && ReferenceEquals(prepared.Intent,reverse.Intent) &&
                before.OwnFinancialRootValue(receipt,_scopedSession)?.Target==amount.Target &&
                ReferenceEquals(basis,_scopedMaterialsFinancial) && FinancialBasisCurrent(basis,cursor) &&
                basis?.FinancialRoots?.Operands.GetValueOrDefault(id) is {} operand &&
                _scopedMaterialsMarkup is {} markup && ReferenceEquals(markup.Cursor,cursor) &&
                ReferenceEquals(markup.Originals.GetValueOrDefault(id),operand) && MatchesScopedMaterialsMarkup(id,markup) &&
                reverse.MatchesAddressedFinancialRootHistoryPreview(basis.Original,operand);
        }
        var current=CaptureMaterialsScalarHistoryOwner(undo,previous,NativePublished);
        var paintOwner=new MaterialPaintOwner(_materialsFeedVisit,_contractId,nonce,data);
        if(!current())return null;
        var observed=_materialsFeedObserved;var parent=_estimate;var rows=grid.ItemsSource;
        var connection=_sqlConnectionString;var session=_scopedSession;
        var destination=undo?_scopedRedo:_scopedUndo;
        Action<PendingCellOutcome>? settle=null;
        void KeepHistoryOwner()
        {
            // This is the one actual accepted paint, not a second reservation.
            if(settle is null || !current() || _materialsSalePreviews.Count!=1)return;
            var (key,paint)=_materialsSalePreviews.Single();
            if(!ReferenceEquals(row,key.Row) || paint.Batch is not {} batch ||
                !ReferenceEquals(batch.NativeWriter,prepared) || !ReferenceEquals(batch.Inputs,prepared.Intent.Changes) ||
                batch.Before.Count!=1 || batch.After.Count!=1 ||
                !ReferenceEquals(batch.Before.GetValueOrDefault(id),source) || !batch.After.ContainsKey(id))return;
            batch.HistoryOwner=()=>
            {
                if(!paintOwner.Current(this) || !OrdinaryEstimateMoneyOwner || _scopedCellBurst is not null ||
                    _serverConflict || _scopedUnresolved is not null || _saveError is not null ||
                    !ReferenceEquals(parent,_estimate) || !ReferenceEquals(owner,_scopedCursor) ||
                    !ReferenceEquals(cursor,_scopedMaterialsCursor) || !ReferenceEquals(observed,_materialsFeedObserved) ||
                    !cursor.IsSameCompletedCheckpoint(owner) || observed?.IsSameCompletedCheckpoint(cursor)!=true ||
                    !ReferenceEquals(publication,MaterialsWarmNumericPublication(data)) ||
                    !ScopedQueueIntentCurrent(prepared,connection,nonce,cursor.ProtocolEpoch) || session!=_scopedSession ||
                    !ReferenceEquals(grid,MaterialsGrid) || !ReferenceEquals(rows,grid.ItemsSource) ||
                    !GridSelectionScope.IsCurrentRow(grid,row) || !ReferenceEquals(source,row.Source) ||
                    !ReferenceEquals(source,_materialsById.GetValueOrDefault(id)) ||
                    _materialsSalePreviews.Count!=1 || !ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault(key)) ||
                    !ReferenceEquals(batch,paint.Batch) || paint.Uncertain || paint.SupersededFinancial)return false;
                var confirmed=paint.SettledAfter!=long.MaxValue;
                if(field=="qty" ? !row.OwnsQuantityMoneyToken(paint.Token,confirmed) :
                    !row.OwnsLiteralPriceToken(field=="price"?MaterialDisplayCell.Sale:MaterialDisplayCell.Cost,paint.Token,confirmed))return false;
                return !confirmed ? _scopedWritePending && _scopedConfirmedReadback is null :
                    _saveAwaitingReadback && _scopedConfirmedReadback is {HistoryOwnerCurrent:true} acknowledgement &&
                    ReferenceEquals(acknowledgement.Command,prepared) && destination.Count!=0 &&
                    ReferenceEquals(destination[^1].Command,prepared) &&
                    ReferenceEquals(destination[^1].Result.Receipt,acknowledgement.Receipt) &&
                    SqlWriteReceipt.IsConfirmed(session,prepared.Intent,destination[^1].Result);
            };
        }
        void Begin()
        {
            if(!paintOwner.Current(this) || !current() || !GridSelectionScope.IsCurrentRow(grid,row) ||
                _materialsSalePreviews.Count!=0 || _costTabPreviews.Count!=0)return;
            // The common older quantity preview proves independent procurement
            // absence. This exact typed history proof also owns an existing
            // procurement row with NULL fact; use the forward typed projection.
            var graphQuantity=field=="qty" && prepared.Adapter is SqlFinancialGraphCommand && source.NativeProcurementId is >0;
            if(field=="qty" && !graphQuantity)
            {
                settle=BeginPreparedCostTabQuantityPreview(row,[id],prepared);
                KeepHistoryOwner();
                return;
            }
            // The already proved typed scalar feeds the normal money image;
            // retain the complete actual writer (including its formula map).
            var display=(graphQuantity || field=="purchase_price" && prepared.Adapter is SqlFinancialGraphCommand)
                ? ProjectFinancialRootMaterialMoney([amount],field,source,row)
                : PreparedMaterialMoneyRow(row,[id],prepared,field);
            if(display?.PreparedMoneyBatch is not {} batch || !paintOwner.Current(this))return;
            batch=batch with {Inputs=prepared.Intent.Changes,NativeWriter=prepared};
            display.PreparedMoneyBatch=batch;
            if(graphQuantity)
            {
                // Same two existing slots as an accepted quantity edit. A
                // replaced publication cannot receive the second paint.
                var money=PaintMaterialsCell(row,display.MarkupText,MaterialDisplayCell.Markup,paintOwner,display);
                if(money is null)return;
                bool StillCurrent()=>paintOwner.Current(this) && current() && GridSelectionScope.IsCurrentRow(grid,row);
                if(!StillCurrent()){money(PendingCellOutcome.Rejected);return;}
                var quantity=BeginCostTabIdentityPreview(row,"qty",display.QtyText);
                if(!StillCurrent())
                {quantity(PendingCellOutcome.Rejected);money(PendingCellOutcome.Rejected);return;}
                settle=outcome=>
                {
                    // Like the typed forward quantity, an unknown COMMIT
                    // withdraws the derived quantity, not its recovery record.
                    try{quantity(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);}
                    finally{money(outcome);}
                };
                KeepHistoryOwner();
                return;
            }
            var cell=field=="price"?MaterialDisplayCell.Sale:MaterialDisplayCell.Cost;
            if(source.NativeProcurementId is null && source.Fact is null && IsMaterialsLiteralPairCommand(prepared,id,field))batch.Scalar=cell;
            settle=PaintMaterialsCell(row,field=="price"?display.PriceText:display.CostText,cell,paintOwner,display);
            KeepHistoryOwner();
        }
        return (Begin,outcome=>NotifyPendingCellOutcome(settle,outcome));
    }

    // Only the transaction's actual receipt proves the local write.
    private async Task<SqlServerDatabase.SaveResult> RunMaterialsWriteWithUndoAsync(
        Func<SqlServerDatabase.SaveResult> writer)
    {
        var expected = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var undo = MainWindow.Undo;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback();
        UpdateUndoButtons();
        var acquired = false;
        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            if (_detached || _serverConflict || _serverRevision != expected ||
                _contractId != contract || !ActiveEstimateWriter())
                throw new InvalidOperationException("Документ изменился до сохранения материалов.");
            SqlServerDatabase.SaveResult result;
            try { result = await Task.Run(writer); }
            catch
            {
                // SQL may have committed; never retry or synthesize history.
                undo?.Forget(contract);
                _serverConflict = true;
                _saveAwaitingReadback = true;
                _saveError = "Исход сохранения материалов неизвестен. Требуется сверка.";
                RequestRefresh();
                throw;
            }
            if (result.Saved && result.Revision != expected && undo is not null &&
                ReferenceEquals(undo, MainWindow.Undo) && connection == _sqlConnectionString)
            {
                if (result.CellBefore is { } before && result.CellAfter is { } after)
                    await Task.Run(() => undo.RecordChange(contract, before, after));
                else
                    undo.Forget(contract);
                Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
            }
            return result;
        }
        finally
        {
            if (acquired) _writeLock.Release();
            Interlocked.Decrement(ref _pendingWrites);
            UpdateUndoButtons();
        }
    }

    private async Task RunMaterialGroupNoteHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous, SqlSchema32NoteCommand note)
    {
        var steps = undo ? _scopedUndo : _scopedRedo;
        var snapshot = _estimate;
        var cursor = _scopedCursor;
        var window = Window.GetWindow(this);
        var mode = _visibleEstimateMode;
        long Visit() => mode switch
        {
            "materials" => _materialsFeedVisit, "summary" => _summaryFeedVisit,
            "totals" => _totalsFeedVisit, _ => _scopedEstimateVisit
        };
        var visit = Visit();
        // The global shortcut belongs to this visit, not to the selected or visible rows.
        // Check just before the existing FIFO reservation, after any synchronous status callbacks.
        bool Current() => steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
            ReferenceEquals(steps[^1].Result, previous.Result) && _visibleEstimateMode == mode && visit == Visit() &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) && cursor is not null &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true && _scopedFeedKinds?.Contains(note.Kind) == true &&
            window is not null && ReferenceEquals(window, Window.GetWindow(this)) && !_detached && IsLoaded && IsVisible && IsEnabled &&
            !_serverConflict && _publishedEstimateRevision == _serverRevision && !HasActiveEstimateEdit() && !HasNestedCacheActivity;

        var inverse = note.CreateInverse(_scopedSession, previous.Result, Guid.NewGuid());
        var changes = inverse.Intent.Changes;
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent, inverse),
            undo ? "Отмена пометок группы" : "Повтор пометок группы", "cost_note",
            DescribeMaterialGroupNotes(changes, inverse.Intent.OperationId), undo ? -1 : 1,
            recoveryPositions: changes.Select(c => c.Target.Id).ToArray(), ownerBeforeAdmission: Current);
    }

    // One recovery entry for the atomic operation. Make each native value unambiguous and
    // copyable on one line, including empty text, NULL, line breaks and unpaired UTF-16.
    private static string DescribeMaterialGroupNotes(IReadOnlyList<SqlWriteChange> changes, Guid operation)
    {
        static int Width(char ch) => ch is '"' or '\\' ? 2 :
            char.IsControl(ch) || char.IsSurrogate(ch) || ch is '\u2028' or '\u2029' ? 6 : 1;
        string Omitted() => $"Операция {operation:D}. Значения пометок не показаны из-за размера. Сверьте указанные ID с SQL; не повторяйте правку всей группы.";
        // The old single-value recovery entry retained at most one SQL scalar.
        // Count the escaped report before allocating it; the reporting limit must never veto Undo.
        var length = (changes.Count - 1) * Environment.NewLine.Length;
        foreach (var change in changes)
        {
            length += 5 + change.Target.Id.ToString(System.Globalization.CultureInfo.InvariantCulture).Length +
                (change.Desired.Value is null ? 4 : 2);
            if (length > SqlWriteBinaryCodec.MaxTextLength) return Omitted();
            if (change.Desired.Value is string value)
                foreach (var ch in value)
                    if ((length += Width(ch)) > SqlWriteBinaryCodec.MaxTextLength) return Omitted();
        }
        var text = new System.Text.StringBuilder(length);
        foreach (var change in changes)
        {
            if (text.Length != 0) text.AppendLine();
            text.Append("ID ").Append(change.Target.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(": ");
            if (change.Desired.Value is null) { text.Append("NULL"); continue; }
            text.Append('"');
            foreach (var ch in (string)change.Desired.Value)
            {
                switch (Width(ch))
                {
                    case 2: text.Append('\\').Append(ch); break;
                    case 6: text.Append("\\u").Append(((int)ch).ToString("X4")); break;
                    default: text.Append(ch); break;
                }
            }
            text.Append('"');
        }
        return text.ToString();
    }
}
