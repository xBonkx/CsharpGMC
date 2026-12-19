using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Owned S-01 route of the people/cars directory. Only the car active toggle
/// is transferred; the other directory mutations stay explicitly unavailable
/// in owned mode instead of falling back to the legacy meta.rev writer.
/// </summary>
public partial class PeopleView
{
    private readonly string? _scopedNonce;
    private readonly Func<bool>? _scopedAdmission;
    private readonly Func<SqlWriteFeedCursor?>? _liveScopedCursor;
    private readonly Guid _scopedSession = Guid.NewGuid();
    private readonly OrderedWriteGate _scopedOrder = new();
    private readonly List<(SqlCarActiveCommand Command, SqlWriteExecutionResult Result)> _scopedUndo = new();
    private readonly List<(SqlCarActiveCommand Command, SqlWriteExecutionResult Result)> _scopedRedo = new();
    private string _scopedConnectionString = "";
    private SqlWriteFeedCursor? _displayedScopedCursor;
    private SqlWriteFeedCursor? _scopedObservedCursor;
    private long _scopedDirectoryVisit;
    private SqlCarActiveCommand.Snapshot? _scopedBasis;
    private IReadOnlyList<PeopleCar>? _scopedCarsSource;
    private PendingCarActive? _pendingCarActive;

    private sealed record PendingCarActive(SqlCarActiveCommand Command, SqlWriteFeedCursor Cursor,
        SqlWriteExecutionResult? Confirmed = null, bool IsUndo = false, bool IsRedo = false);

    private bool IsScoped => _scopedNonce is not null;
    internal bool ScopedAdmissionCurrent => !_closed && IsScoped && _scopedAdmission?.Invoke() == true;
    internal bool ScopedHasPending => _pendingCarActive is not null;

    private static string ScopedRevision(SqlWriteFeedCursor cursor) =>
        "s01:" + cursor.ProtocolEpoch.ToString("N") + ":" + cursor.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private SqlWriteFeedCursor ScopedDirectoryReadFloor()
    {
        var retained = SqlFeedSnapshot.RequireRecoveryBasis(_displayedScopedCursor, _scopedObservedCursor);
        var live = _liveScopedCursor is null ? retained : _liveScopedCursor.Invoke();
        if (live is null) throw new SqlWriteDependencyException("Нет актуального снимка оболочки S-01.");
        return SqlFeedSnapshot.RequireRecoveryBasis(retained, live)
            ?? throw new SqlWriteDependencyException("Нет исходного снимка справочника S-01.");
    }

    private bool ScopedDirectoryReadCurrent(long visit, CancellationToken token, SqlWriteFeedCursor? cursor = null)
    {
        if (token.IsCancellationRequested || visit != _scopedDirectoryVisit ||
            !IsLoaded || !base.IsVisible || !ScopedAdmissionCurrent) return false;
        if (cursor is null) return true;
        try { return cursor.IsCompletedContinuationOf(ScopedDirectoryReadFloor()); }
        catch (SqlWriteDependencyException) { return false; }
    }

    private async Task ScopedDirectoryVisibilityChangedAsync(UIElement content)
    {
        if (!IsScoped) return;
        ++_scopedDirectoryVisit;
        if (!IsLoaded || !base.IsVisible)
        {
            _initialCancellation?.Cancel();
            _reloadCancellation?.Cancel();
            return;
        }
        // The retiring ordinary worker owns its slot until finally. It will
        // restart the current visible visit; never overlap directory reads.
        if (_initialCancellation is not null || _reloadCancellation is not null || _operationBusy) return;
        if (_scopedBasis is null) await InitializeScopedAsync(content);
        else await ReloadScopedDirectoryAsync();
    }

    private async Task InitializeScopedAsync(UIElement content)
    {
        if (_closed || !IsScoped || _scopedBasis is not null || _initialCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _initialCancellation = cancellation;
        var token = cancellation.Token;
        var visit = _scopedDirectoryVisit;
        var showInactive = ShowInactive.IsChecked == true;
        try
        {
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            var floor = ScopedDirectoryReadFloor();
            var snapshot = await SqlCarActiveCommand.CaptureOwnedSchema32Async(
                _scopedConnectionString, _scopedNonce!, showInactive, floor, token);
            if (!ScopedDirectoryReadCurrent(visit, token, snapshot.Cursor))
            {
                if (ScopedDirectoryReadCurrent(visit, token))
                    throw new SqlWriteDependencyException("Снимок справочника устарел во время чтения. Повторите открытие.");
                return;
            }
            if (!ApplyDirectory(snapshot.People, snapshot.Cars, ScopedRevision(snapshot.Cursor), null, null,
                () => ScopedDirectoryReadCurrent(visit, token, snapshot.Cursor)))
            {
                if (ScopedDirectoryReadCurrent(visit, token))
                    throw new SqlWriteDependencyException("Изменился снимок справочника во время показа.");
                return;
            }
            if (!ScopedDirectoryReadCurrent(visit, token, snapshot.Cursor)) return;
            _scopedBasis = snapshot;
            _scopedObservedCursor = snapshot.Cursor;
            _scopedCarsSource = _cars;
            ApplyScopedMode();
            if (!ScopedDirectoryReadCurrent(visit, token, snapshot.Cursor))
            {
                if (ReferenceEquals(_scopedBasis, snapshot)) _scopedBasis = null;
                if (ScopedDirectoryReadCurrent(visit, token))
                    throw new SqlWriteDependencyException("Снимок справочника устарел во время показа.");
                return;
            }
            content.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            _revision = "";
            MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            if (ScopedDirectoryReadCurrent(visit, token)) CloseRequested?.Invoke();
        }
        finally
        {
            if (ReferenceEquals(_initialCancellation, cancellation)) _initialCancellation = null;
            if (!_closed && visit != _scopedDirectoryVisit && IsLoaded && base.IsVisible)
            {
                if (_scopedBasis is null) await InitializeScopedAsync(content);
                else await ReloadScopedDirectoryAsync();
            }
        }
    }

    private void ApplyScopedMode()
    {
        if (!IsScoped) return;
        PeopleGrid.IsReadOnly = true;
        CarsGrid.IsReadOnly = true;
        // Not transferred to the scoped route yet: keep them unavailable
        // instead of silently issuing the legacy meta.rev writer.
        foreach (var control in new Control[]
                 {
                     ImportButton, PersonUpButton, PersonDownButton, PersonAddButton, PersonActiveButton,
                     PersonDeleteButton, CarUpButton, CarDownButton, CarAddButton, CarDeleteButton
                 })
            control.IsEnabled = false;
        HintText.Text = ScopedHint;
        UpdateScopedControls();
    }

    private const string ScopedHint =
        "Выберите автомобили и нажмите «Не работает / Снова работает». Ctrl+Z / Ctrl+Y — своя отмена и повтор.";

    private void UpdateScopedControls()
    {
        if (!IsScoped || _closed) return;
        CarActiveButton.IsEnabled = ScopedAdmissionCurrent && _scopedBasis is not null &&
            _pendingCarActive is null && !_loading && !_operationBusy && !_inlinePending;
    }

    private bool RequireScopedRevision()
    {
        if (!ScopedAdmissionCurrent || _scopedBasis is null || string.IsNullOrWhiteSpace(_revision))
            return false;
        return _pendingCarActive is null;
    }

    private async Task ReloadScopedDirectoryAsync()
    {
        if (_closed || _loading || _operationBusy || _inlinePending || _reloadCancellation is not null) return;
        if (_pendingCarActive is not null)
        {
            await RunScopedOperationAsync(ResumePendingScopedAsync);
            return;
        }
        if (!ScopedAdmissionCurrent) return;
        var content = (UIElement)Content;
        using var cancellation = new CancellationTokenSource();
        _reloadCancellation = cancellation;
        var token = cancellation.Token;
        var visit = _scopedDirectoryVisit;
        var showInactive = ShowInactive.IsChecked == true;
        var selectedP = (PeopleGrid.SelectedItem as PeoplePerson)?.Id;
        var selectedC = (CarsGrid.SelectedItem as PeopleCar)?.Id;
        _loading = true;
        // Failure revokes only the writer's basis, never the accepted read floor.
        _scopedBasis = null;
        try
        {
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            content.IsEnabled = false;
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            HintText.Text = "Обновление справочника…";
            UpdateScopedControls();
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            var floor = ScopedDirectoryReadFloor();
            var fresh = await SqlCarActiveCommand.CaptureOwnedSchema32Async(
                _scopedConnectionString, _scopedNonce!, showInactive, floor, token);
            if (!ScopedDirectoryReadCurrent(visit, token, fresh.Cursor))
            {
                if (ScopedDirectoryReadCurrent(visit, token))
                    throw new SqlWriteDependencyException("Снимок справочника устарел во время чтения. Повторите открытие.");
                return;
            }
            if (!ApplyDirectory(fresh.People, fresh.Cars, ScopedRevision(fresh.Cursor), selectedP, selectedC,
                () => ScopedDirectoryReadCurrent(visit, token, fresh.Cursor)))
            {
                if (ScopedDirectoryReadCurrent(visit, token))
                    throw new SqlWriteDependencyException("Изменился снимок справочника во время показа.");
                return;
            }
            if (!ScopedDirectoryReadCurrent(visit, token, fresh.Cursor)) return;
            _scopedBasis = fresh;
            _scopedObservedCursor = fresh.Cursor;
            _scopedCarsSource = _cars;
            HintText.Text = ScopedHint;
            if (!ScopedDirectoryReadCurrent(visit, token, fresh.Cursor) && ReferenceEquals(_scopedBasis, fresh))
                _scopedBasis = null;
        }
        catch (Exception ex)
        {
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            HintText.Text = "Не удалось обновить справочник. Сохранение заблокировано; измените фильтр или откройте окно заново.";
            if (ScopedDirectoryReadCurrent(visit, token))
                MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (ReferenceEquals(_reloadCancellation, cancellation)) _reloadCancellation = null;
            _loading = false;
            if (ScopedDirectoryReadCurrent(visit, token))
            {
                content.IsEnabled = true;
                if (ScopedDirectoryReadCurrent(visit, token)) UpdateScopedControls();
            }
            if (!_closed && visit != _scopedDirectoryVisit && IsLoaded && base.IsVisible)
                await ReloadScopedDirectoryAsync();
        }
    }

    private Task ChangeCarActiveScopedAsync((long Id, bool Active, string Name)[] entries,
        bool active, string revision)
    {
        if (!ScopedAdmissionCurrent || _pendingCarActive is not null) return Task.CompletedTask;
        if (!IsMenuSnapshot(false, entries, revision)) return Task.CompletedTask;
        var ids = PeopleEntrySelection.ChangedIds(entries, active);
        if (ids.Length == 0) return Task.CompletedTask;
        return RunScopedOperationAsync(async () =>
        {
            var basis = _scopedBasis;
            if (basis is null || !ReferenceEquals(_scopedCarsSource, _cars))
                throw new SqlWriteDependencyException("Нет полного исходного снимка справочника S-01.");
            var command = SqlCarActiveCommand.Create(_scopedNonce!, basis, ids, active,
                Guid.NewGuid(), _scopedSession);
            await SubmitScopedCarActiveAsync(command, basis, isUndo: false, isRedo: false);
        });
    }

    private void BeginUndoScopedCarActive() => _ = ChangeHistoryScopedAsync(undo: true);
    private void BeginRedoScopedCarActive() => _ = ChangeHistoryScopedAsync(undo: false);

    private Task ChangeHistoryScopedAsync(bool undo)
    {
        if (!ScopedAdmissionCurrent || _pendingCarActive is not null) return Task.CompletedTask;
        return RunScopedOperationAsync(async () =>
        {
            var source = undo ? _scopedUndo : _scopedRedo;
            if (source.Count == 0) return;
            var basis = _scopedBasis;
            if (basis is null)
                throw new SqlWriteDependencyException("Нет исходного снимка справочника для отмены.");
            var previous = source[^1];
            var command = previous.Command.CreateInverse(_scopedSession, previous.Result,
                Guid.NewGuid(), basis.Cursor);
            await SubmitScopedCarActiveAsync(command, basis, isUndo: undo, isRedo: !undo);
        });
    }

    private async Task RunScopedOperationAsync(Func<Task> action)
    {
        if (_closed || _loading || _operationBusy || _inlinePending || !ScopedAdmissionCurrent) return;
        RememberChecks();
        _operationBusy = true;
        var content = (UIElement)Content;
        content.IsEnabled = false;
        try
        {
            await action();
        }
        catch (SqlWriteDependencyException ex)
        {
            HintText.Text = "Операция отклонена. Обновите справочник и повторите действие.";
            MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (DBConcurrencyException ex)
        {
            MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operationBusy = false;
            if (!_closed) content.IsEnabled = true;
            UpdateScopedControls();
        }
    }

    private void RequireCarAttemptCurrent(PendingCarActive pending)
    {
        if (_closed || !ScopedAdmissionCurrent || !ReferenceEquals(_pendingCarActive, pending))
            throw new SqlWriteDependencyException("Изменился владелец операции справочника.");
    }

    private void RequireScopedGeneration(SqlWriteFeedCursor cursor)
    {
        var floor = _liveScopedCursor?.Invoke() ?? _scopedObservedCursor;
        if (floor is null)
            throw new SqlWriteDependencyException("Нет актуального поколения истории S-01.");
        if (!cursor.IsCompletedContinuationOf(floor) && !floor.IsCompletedContinuationOf(cursor))
            throw new SqlWriteDependencyException("Изменилось поколение операции справочника S-01.");
    }

    private async Task SubmitScopedCarActiveAsync(SqlCarActiveCommand command,
        SqlCarActiveCommand.Snapshot displayed, bool isUndo, bool isRedo)
    {
        var cursor = displayed.Cursor;
        if (_pendingCarActive is not null)
        {
            await ResumePendingScopedAsync();
            return;
        }
        if (!ReferenceEquals(_scopedBasis, displayed) || !ReferenceEquals(_scopedCarsSource, _cars) ||
            !cursor.IsCompletedContinuationOf(displayed.Cursor))
            throw new SqlWriteDependencyException("Снимок справочника устарел.");
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedSession, cursor.ProtocolEpoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_scopedConnectionString, c))));
        var submitted = new PendingCarActive(command, cursor, IsUndo: isUndo, IsRedo: isRedo);
        _pendingCarActive = submitted;
        ContractCellSaveQueue.Receipt ack;
        OrderedWriteGate.Ticket? reservation = null;
        try
        {
            UpdateScopedControls();
            RequireCarAttemptCurrent(submitted);
            RequireScopedGeneration(cursor);
            reservation = _scopedOrder.Reserve();
            ack = await queue.EnqueueScoped(prepared, reservation);
        }
        catch
        {
            reservation?.DiscardIfUnused();
            if (reservation is null || !reservation.HasQueueAdmission) _pendingCarActive = null;
            throw;
        }
        finally
        {
            await queue.SealScopedAndDrainAsync();
        }
        if (!ReferenceEquals(_pendingCarActive, submitted)) return;
        var result = ack.ScopedResult;
        var unknown = ack.RequiresScopedReconciliation(_scopedSession, command.Intent);
        if (!unknown && !ack.Saved)
        {
            _pendingCarActive = null;
            throw new InvalidOperationException(ack.Error ??
                (result is null ? "Запись не отправлена." : "Запись отклонена."));
        }
        if (!unknown && result is not null &&
            SqlWriteReceipt.IsConfirmed(_scopedSession, command.Intent, result))
            _pendingCarActive = submitted with { Confirmed = result };
        await ResolveScopedCarActiveAsync(_pendingCarActive!);
    }

    private async Task ResumePendingScopedAsync()
    {
        if (_pendingCarActive is not { } pending) return;
        await ResolveScopedCarActiveAsync(pending);
    }

    private async Task ResolveScopedCarActiveAsync(PendingCarActive pending)
    {
        RequireCarAttemptCurrent(pending);
        if (pending.Confirmed is null) RequireScopedGeneration(pending.Cursor);
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(
                _scopedConnectionString, _scopedNonce!, pending.Command.Intent));
        if (!ReferenceEquals(_pendingCarActive, pending)) return;
        // Do not settle or report a recovery result into another attempt or closed window.
        RequireCarAttemptCurrent(pending);
        if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Command.Intent, result,
                journalOnly: true))
        {
            _pendingCarActive = null;
            _scopedBasis = null;
            throw new InvalidOperationException("Запись не выполнена. Справочник не изменён.");
        }
        if (!SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Command.Intent, result))
            throw new InvalidOperationException("Результат записи не подтверждён. Выполните сверку журнала.");
        var confirmed = result!;
        var accepted = pending with { Confirmed = confirmed };
        _pendingCarActive = accepted;
        _scopedBasis = null;
        RequireCarAttemptCurrent(accepted);
        RequireScopedGeneration(accepted.Cursor);
        var fresh = await pending.Command.CaptureReadbackAsync(_scopedConnectionString, confirmed);
        RequireCarAttemptCurrent(accepted);
        if (!fresh.Cursor.IsCompletedContinuationOf(accepted.Cursor) ||
            _liveScopedCursor?.Invoke() is { } live && !fresh.Cursor.IsCompletedContinuationOf(live))
            throw new SqlWriteDependencyException("Запись подтверждена SQL; список устарел. Повторите сверку.");
        var matches = pending.Command.AssessReadback(fresh, confirmed);
        var selectedP = (PeopleGrid.SelectedItem as PeoplePerson)?.Id;
        var selectedC = (CarsGrid.SelectedItem as PeopleCar)?.Id;
        // Readback proves the full native car image; display keeps the current
        // ShowInactive filter exactly like the legacy directory Load.
        var showInactive = ShowInactive.IsChecked == true;
        var people = showInactive ? fresh.People : fresh.People.Where(p => p.Active).ToArray();
        var cars = showInactive ? fresh.Cars : fresh.Cars.Where(c => c.Active).ToArray();
        bool ReadbackCurrent() => ScopedAdmissionCurrent && ReferenceEquals(_pendingCarActive, accepted) &&
            fresh.Cursor.IsCompletedContinuationOf(ScopedDirectoryReadFloor());
        if (!ApplyDirectory(people, cars, ScopedRevision(fresh.Cursor), selectedP, selectedC, ReadbackCurrent) ||
            !ReadbackCurrent())
            throw new SqlWriteDependencyException("Запись подтверждена SQL; повторите сверку текущего списка.");
        _scopedBasis = fresh;
        _scopedObservedCursor = fresh.Cursor;
        _scopedCarsSource = _cars;
        _pendingCarActive = null;
        if (matches)
        {
            if (pending.IsUndo)
            {
                _scopedUndo.RemoveAt(_scopedUndo.Count - 1);
                _scopedRedo.Add((pending.Command, confirmed));
            }
            else if (pending.IsRedo)
            {
                _scopedRedo.RemoveAt(_scopedRedo.Count - 1);
                _scopedUndo.Add((pending.Command, confirmed));
            }
            else
            {
                _scopedUndo.Add((pending.Command, confirmed));
                _scopedRedo.Clear();
            }
            while (_scopedUndo.Count > UndoManager.MaxSteps) _scopedUndo.RemoveAt(0);
            while (_scopedRedo.Count > UndoManager.MaxSteps) _scopedRedo.RemoveAt(0);
            RememberChecks();
            HintText.Text = ScopedHint;
        }
        else
        {
            _scopedUndo.Clear();
            _scopedRedo.Clear();
            MessageBox.Show(OwnerWindow,
                "Запись подтверждена SQL, но текущие данные справочника изменились. Показан актуальный список; не повторяйте операцию.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        UpdateScopedControls();
        UpdateCounts();
    }

    private void Scoped_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsScoped || Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Z or Key.Y) ||
            e.OriginalSource is TextBox) return;
        e.Handled = true;
        if (e.Key == Key.Z) BeginUndoScopedCarActive();
        else BeginRedoScopedCarActive();
    }

    private void OpenScopedEntryMenu(ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (_closed || _loading || _operationBusy || _inlinePending || _pendingCarActive is not null ||
            string.IsNullOrWhiteSpace(_revision)) return;
        if (_scopedBasis is null || ContextMenuTarget.SelectRow<PeopleCar>(CarsGrid, e) is null) return;
        var entries = SelectedEntries(false);
        if (entries.Length == 0) return;
        var revision = _revision;
        var menu = new ContextMenu
        {
            PlacementTarget = CarsGrid,
            Placement = e.CursorLeft < 0 && e.CursorTop < 0
                ? System.Windows.Controls.Primitives.PlacementMode.Bottom
                : System.Windows.Controls.Primitives.PlacementMode.MousePoint
        };
        void Add(string title, string glyph, Action action, bool enabled)
        {
            var item = ContextMenuIcons.Create(title, glyph, enabled);
            item.Click += (_, _) =>
            {
                if (!_operationBusy && IsMenuSnapshot(false, entries, revision)) action();
                else MessageBox.Show(OwnerWindow, "Выбор изменился. Откройте меню снова.", Title);
            };
            menu.Items.Add(item);
        }
        Add("Не работает у нас (скрыть из новых списков)", "X",
            () => ChangeActive(false, entries, false, revision), entries.Any(p => p.Active));
        if (ShowInactive.IsChecked == true)
            Add("Снова работает", "Check",
                () => ChangeActive(false, entries, true, revision), entries.Any(p => !p.Active));
        menu.IsOpen = true;
    }
}
