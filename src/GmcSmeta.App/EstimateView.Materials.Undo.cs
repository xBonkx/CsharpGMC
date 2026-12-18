using System.Threading;
using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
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
