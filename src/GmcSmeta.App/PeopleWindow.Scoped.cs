using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Owned S-01 route of the people/cars directory. The typed active toggle
/// serves cars and explicitly enabled employees; other mutations stay unavailable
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
    private IReadOnlyList<PeoplePerson>? _scopedPeopleSource;
    private PendingCarActive? _pendingCarActive;

    // Keep one directory operation slot, queue, recovery and publication path.
    // The creation receipt is distinct from active-toggle history.
    private sealed record PendingCarActive(SqlCarActiveCommand? Command, SqlWriteFeedCursor Cursor,
        SqlWriteExecutionResult? Confirmed = null, bool IsUndo = false, bool IsRedo = false,
        SqlPersonCreateCommand? Creation = null, SqlCarCreateCommand? CarCreation = null, SqlDirectoryReorderCommand? Reorder = null,
        SqlDirectoryDeleteCommand? Deletion=null)
    {
        internal ISqlWriteAdapter Adapter => (ISqlWriteAdapter?)Command ?? (ISqlWriteAdapter?)Creation ?? (ISqlWriteAdapter?)CarCreation ??
            (ISqlWriteAdapter?)Reorder ?? Deletion!;
        internal SqlWriteIntent Intent => Command?.Intent ?? Creation?.Intent ?? CarCreation?.Intent ?? Reorder?.Intent ?? Deletion!.Intent;
        internal bool IsCreation => Creation is not null || CarCreation is not null;
    }

    private bool IsScoped => _scopedNonce is not null;
    internal bool ScopedAdmissionCurrent => !_closed && IsScoped && _scopedAdmission?.Invoke() == true;
    internal bool ScopedHasPending => _pendingCarActive is not null || _pendingListIssue is not null;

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
        if (IsScopedAccess) await RefreshScopedAccessAsync(content, initial: !_scopedAccessInitialized);
        else if (_scopedBasis is null) await InitializeScopedAsync(content);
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
            _scopedPeopleSource = _people;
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
        if (IsScopedAccess) { ApplyScopedAccessMode(); return; }
        PeopleGrid.IsReadOnly = true;
        CarsGrid.IsReadOnly = true;
        // Not transferred to the scoped route yet: keep them unavailable
        // instead of silently issuing the legacy meta.rev writer.
        foreach (var control in new Control[]
                 {
                     ImportButton, PersonUpButton, PersonDownButton, PersonAddButton,
                     PersonDeleteButton, CarUpButton, CarDownButton, CarAddButton, CarDeleteButton
                 })
            control.IsEnabled = false;
        HintText.Text = ScopedHint;
        UpdateScopedControls();
    }

    private string ScopedHint => _scopedBasis?.PersonActiveReady == true ?
        "Выберите сотрудников или автомобили и нажмите «Не работает / Снова работает». Ctrl+Z / Ctrl+Y — своя отмена и повтор." :
        "Выберите автомобили и нажмите «Не работает / Снова работает». Ctrl+Z / Ctrl+Y — своя отмена и повтор.";

    private bool CanChangeScopedActive(bool person) =>
        !IsScopedAccess && ScopedAdmissionCurrent && _scopedBasis is not null &&
        ReferenceEquals(_scopedCarsSource, _cars) && ReferenceEquals(_scopedPeopleSource, _people) &&
        _pendingCarActive is null && !_loading && !_operationBusy && !_inlinePending &&
        (person ? _scopedBasis.PersonActiveReady && PeopleGrid.SelectedItems.OfType<PeoplePerson>().Any()
            : CarsGrid.SelectedItems.OfType<PeopleCar>().Any());

    private void UpdateScopedControls()
    {
        if (!IsScoped || _closed) return;
        if (IsScopedAccess) { UpdateScopedAccessControls(); return; }
        CarActiveButton.IsEnabled = CanChangeScopedActive(false);
        PersonActiveButton.IsEnabled = CanChangeScopedActive(true);
        PersonAddButton.IsEnabled = CanCreateScopedPerson();
        CarAddButton.IsEnabled = CanCreateScopedCar();
        PersonUpButton.IsEnabled=CanMoveScopedDirectory(true,-1);
        PersonDownButton.IsEnabled=CanMoveScopedDirectory(true,+1);
        CarUpButton.IsEnabled=CanMoveScopedDirectory(false,-1);
        CarDownButton.IsEnabled=CanMoveScopedDirectory(false,+1);
        PersonDeleteButton.IsEnabled=CanDeleteScopedDirectory(true);
        CarDeleteButton.IsEnabled=CanDeleteScopedDirectory(false);
    }

    private bool CanCreateScopedPerson() =>
        !IsAccess && ScopedAdmissionCurrent && _scopedBasis is { PersonCreateReady: true } &&
        ReferenceEquals(_scopedPeopleSource,_people) && ReferenceEquals(_scopedCarsSource,_cars) &&
        _pendingCarActive is null && !_loading && !_operationBusy && !_inlinePending;

    private Task CreateScopedPersonAsync()
    {
        if (!CanCreateScopedPerson()) return Task.CompletedTask;
        var basis=_scopedBasis!;
        return RunScopedOperationAsync(async () =>
        {
            if (PromptNewPerson() is not { } row) return;
            if (!ReferenceEquals(basis,_scopedBasis) || !ScopedAdmissionCurrent || !basis.PersonCreateReady)
                throw new SqlWriteDependencyException("Снимок справочника устарел.");
            var command=new SqlPersonCreateCommand(_scopedNonce!,basis,row,Guid.NewGuid(),_scopedSession);
            await SubmitScopedDirectoryAsync(new(null,basis.Cursor,Creation:command),basis);
        });
    }

    private bool CanCreateScopedCar() =>
        !IsAccess && ScopedAdmissionCurrent && _scopedBasis is { CarCreateReady: true } &&
        ReferenceEquals(_scopedPeopleSource,_people) && ReferenceEquals(_scopedCarsSource,_cars) &&
        _pendingCarActive is null && !_loading && !_operationBusy && !_inlinePending;

    private Task CreateScopedCarAsync()
    {
        if (!CanCreateScopedCar()) return Task.CompletedTask;
        var basis=_scopedBasis!;
        return RunScopedOperationAsync(async () =>
        {
            if (PromptNewCar() is not { } row) return;
            if (!ReferenceEquals(basis,_scopedBasis) || !ScopedAdmissionCurrent || !basis.CarCreateReady)
                throw SqlServerPeopleAccess.CarCreateChanged();
            var command=new SqlCarCreateCommand(_scopedNonce!,basis,row,Guid.NewGuid(),_scopedSession);
            await SubmitScopedDirectoryAsync(new(null,basis.Cursor,CarCreation:command),basis);
        });
    }

    private bool CanMoveScopedDirectory(bool person,int delta)
    {
        if(IsAccess||!ScopedAdmissionCurrent||_scopedBasis is not { } basis||
            !ReferenceEquals(_scopedPeopleSource,_people)||!ReferenceEquals(_scopedCarsSource,_cars)||
            _pendingCarActive is not null||_loading||_operationBusy||_inlinePending||
            !(person?basis.PersonReorderReady:basis.CarReorderReady)||delta is not (-1 or 1))return false;
        var selected=person?SelectedPerson()?.Id:SelectedCar()?.Id;
        if(selected is not long id)return false;
        var index=person?_people.FindIndex(row=>row.Id==id):_cars.FindIndex(row=>row.Id==id);
        var count=person?_people.Count:_cars.Count;
        return count<=SqlDirectoryReorderCommand.MaxRows&&index>=0&&index+delta>=0&&index+delta<count;
    }

    private Task MoveScopedDirectoryAsync(bool person,int delta)
    {
        if(!CanMoveScopedDirectory(person,delta))return Task.CompletedTask;
        var selected=(person?SelectedPerson()?.Id:SelectedCar()?.Id)!.Value;
        var basis=_scopedBasis!;
        var showInactive=ShowInactive.IsChecked==true;
        var loaded=person?_people.Select(row=>row.Id).ToArray():_cars.Select(row=>row.Id).ToArray();
        return RunScopedOperationAsync(async ()=>
        {
            if(!ReferenceEquals(basis,_scopedBasis)||(person?SelectedPerson()?.Id:SelectedCar()?.Id)!=selected||
                showInactive!=(ShowInactive.IsChecked==true)||!ScopedAdmissionCurrent)
                throw SqlServerPeopleAccess.DirectoryReorderChanged();
            var command=new SqlDirectoryReorderCommand(_scopedNonce!,basis,person,showInactive,loaded,selected,delta,Guid.NewGuid(),_scopedSession);
            await SubmitScopedDirectoryAsync(new(null,basis.Cursor,Reorder:command),basis);
        });
    }

    private bool CanDeleteScopedDirectory(bool person)=> !IsAccess&&ScopedAdmissionCurrent&&_scopedBasis is { } basis&&
        ReferenceEquals(_scopedPeopleSource,_people)&&ReferenceEquals(_scopedCarsSource,_cars)&&
        _pendingCarActive is null&&!_loading&&!_operationBusy&&!_inlinePending&&
        (person?basis.PersonDeletion:basis.CarDeletion) is { } deletion&&
        (person?PeopleGrid:CarsGrid).SelectedItems.Count==1&&(person?SelectedPerson()?.Id:SelectedCar()?.Id) is long id&&deletion.Eligible.ContainsKey(id);

    private Task DeleteScopedDirectoryAsync(bool person,(long Id,bool Active,string Name)[] entries,string revision)
    {
        if(entries.Length!=1||!CanDeleteScopedDirectory(person)||!IsMenuSnapshot(person,entries,revision))return Task.CompletedTask;
        var basis=_scopedBasis!;var id=entries[0].Id;
        return RunScopedOperationAsync(async ()=>
        {
            var name=person?"\u0441\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a\u0430":"\u0430\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u044c";
            var linked=person?"\u0441\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a\u043e\u0432":"\u0430\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u0435\u0439";
            if(MessageBox.Show(OwnerWindow,
                $"\u0423\u0434\u0430\u043b\u0438\u0442\u044c {name} \u0438\u0437 \u0441\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a\u0430: {entries[0].Name}?\n\n\u0411\u0435\u0437 \u0432\u043e\u0437\u043c\u043e\u0436\u043d\u043e\u0441\u0442\u0438 \u043e\u0442\u043c\u0435\u043d\u044b. \u0414\u043b\u044f \u0441\u0432\u044f\u0437\u0430\u043d\u043d\u044b\u0445 {linked} \u0438\u0441\u043f\u043e\u043b\u044c\u0437\u0443\u0439\u0442\u0435 \u00ab\u041d\u0435 \u0440\u0430\u0431\u043e\u0442\u0430\u0435\u0442\u00bb.",
                "\u0423\u0434\u0430\u043b\u0438\u0442\u044c \u0438\u0437 \u0431\u0430\u0437\u044b",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(!ReferenceEquals(basis,_scopedBasis)||!ScopedAdmissionCurrent||!IsMenuSnapshot(person,entries,revision)||
                (person?basis.PersonDeletion:basis.CarDeletion) is not { } proof||!proof.Eligible.ContainsKey(id))throw SqlServerPeopleAccess.DirectoryDeleteChanged(person);
            SqlDirectoryDeleteCommand command=person?new SqlPersonDeleteCommand(_scopedNonce!,basis,id,Guid.NewGuid(),_scopedSession):
                new SqlCarDeleteCommand(_scopedNonce!,basis,id,Guid.NewGuid(),_scopedSession);
            await SubmitScopedDirectoryAsync(new(null,basis.Cursor,Deletion:command),basis);
        });
    }

    private async Task ReloadScopedDirectoryAsync()
    {
        if (IsScopedAccess) { await RefreshScopedAccessAsync((UIElement)Content, initial: !_scopedAccessInitialized); return; }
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
            _scopedPeopleSource = _people;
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

    private Task ChangeActiveScopedAsync(bool person, (long Id, bool Active, string Name)[] entries,
        bool active, string revision)
    {
        if (!CanChangeScopedActive(person)) return Task.CompletedTask;
        if (!IsMenuSnapshot(person, entries, revision)) return Task.CompletedTask;
        var ids = PeopleEntrySelection.ChangedIds(entries, active);
        if (ids.Length == 0) return Task.CompletedTask;
        return RunScopedOperationAsync(async () =>
        {
            var basis = _scopedBasis;
            if (basis is null || !ReferenceEquals(_scopedCarsSource, _cars) || !ReferenceEquals(_scopedPeopleSource, _people))
                throw new SqlWriteDependencyException("Нет полного исходного снимка справочника S-01.");
            var command = SqlCarActiveCommand.Create(_scopedNonce!, basis, ids, active,
                Guid.NewGuid(), _scopedSession, person);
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
            if (previous.Command.IsPerson && !basis.PersonActiveReady)
                throw new SqlWriteDependencyException("Изменение активности сотрудников не разрешено текущим сервером.");
            var command = previous.Command.CreateInverse(_scopedSession, previous.Result,
                Guid.NewGuid(), basis.Cursor);
            await SubmitScopedCarActiveAsync(command, basis, isUndo: undo, isRedo: !undo);
        });
    }

    private async Task RunScopedOperationAsync(Func<Task> action)
    {
        if (_closed || _loading || _operationBusy || _inlinePending ||
            !ScopedAdmissionCurrent && !(IsScopedAccess && _pendingListIssue is not null)) return;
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
            if (IsScopedAccess) ReportScopedAccessFailure(ex);
            else
            {
                HintText.Text = "Операция отклонена. Обновите справочник и повторите действие.";
                MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (DBConcurrencyException ex)
        {
            if (IsScopedAccess) ReportScopedAccessFailure(ex);
            else MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            if (IsScopedAccess) ReportScopedAccessFailure(ex);
            else MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operationBusy = false;
            if (!_closed) content.IsEnabled = true;
            UpdateScopedControls();
        }
        // A definitive refusal invalidates the displayed writer basis. This
        // reload is read-only and never replays an uncertain or rejected write.
        if (!_closed && IsLoaded && base.IsVisible && !ScopedHasPending &&
            (IsScopedAccess ? _scopedAccessBasis is null : _scopedBasis is null))
            await ReloadScopedDirectoryAsync();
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

    private Task SubmitScopedCarActiveAsync(SqlCarActiveCommand command,
        SqlCarActiveCommand.Snapshot displayed, bool isUndo, bool isRedo) =>
        SubmitScopedDirectoryAsync(new(command,displayed.Cursor,IsUndo:isUndo,IsRedo:isRedo),displayed);

    private async Task SubmitScopedDirectoryAsync(PendingCarActive submitted,SqlCarActiveCommand.Snapshot displayed)
    {
        var cursor = displayed.Cursor;
        if (_pendingCarActive is not null)
        {
            await ResumePendingScopedAsync();
            return;
        }
        if (!ReferenceEquals(_scopedBasis, displayed) || !ReferenceEquals(_scopedCarsSource, _cars) ||
            !ReferenceEquals(_scopedPeopleSource, _people) ||
            submitted.Command is { IsPerson:true } && !displayed.PersonActiveReady ||
            submitted.Creation is not null && (IsAccess || !displayed.PersonCreateReady) ||
            submitted.CarCreation is not null && (IsAccess || !displayed.CarCreateReady) ||
            submitted.Reorder is { } reorder && (IsAccess || !(reorder.IsPerson?displayed.PersonReorderReady:displayed.CarReorderReady)) ||
            submitted.Deletion is { } deletion && (IsAccess || (deletion.IsPerson?displayed.PersonDeletion:displayed.CarDeletion) is not { } proof || !proof.Eligible.ContainsKey(deletion.TargetId)) ||
            !cursor.IsCompletedContinuationOf(submitted.Cursor))
            throw new SqlWriteDependencyException("Снимок справочника устарел.");
        var prepared = SqlWriteExecutor.Prepare(submitted.Intent, submitted.Adapter);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedSession, cursor.ProtocolEpoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_scopedConnectionString, c))));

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
        var unknown = ack.RequiresScopedReconciliation(_scopedSession, submitted.Intent);
        if (!unknown && !ack.Saved)
        {
            _pendingCarActive = null;
            _scopedBasis = null;
            throw new InvalidOperationException(ack.Error ??
                (result is null ? "Запись не отправлена." : "Запись отклонена."));
        }
        if (!unknown && result is not null &&
            SqlWriteReceipt.IsConfirmed(_scopedSession, submitted.Intent, result))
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
                _scopedConnectionString, _scopedNonce!, pending.Intent));
        if (!ReferenceEquals(_pendingCarActive, pending)) return;
        // Do not settle or report a recovery result into another attempt or closed window.
        RequireCarAttemptCurrent(pending);
        if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Intent, result,
                journalOnly: true))
        {
            _pendingCarActive = null;
            _scopedBasis = null;
            throw new InvalidOperationException("Запись не выполнена. Справочник не изменён.");
        }
        if (!SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Intent, result))
            throw new InvalidOperationException("Результат записи не подтверждён. Выполните сверку журнала.");
        var confirmed = result!;
        var accepted = pending with { Confirmed = confirmed };
        _pendingCarActive = accepted;
        _scopedBasis = null;
        RequireCarAttemptCurrent(accepted);
        RequireScopedGeneration(accepted.Cursor);
        SqlCarActiveCommand.Snapshot fresh;
        bool matches;
        long? createdId=null;
        if (pending.Creation is { } creation)
        {
            var read=await creation.CaptureReadbackAsync(_scopedConnectionString,confirmed);
            fresh=read.Snapshot; matches=read.Matches;
            if (matches) createdId=read.Id;
        }
        else if(pending.CarCreation is { } carCreation)
        {
            var read=await carCreation.CaptureReadbackAsync(_scopedConnectionString,confirmed);
            fresh=read.Snapshot; matches=read.Matches;
            if(matches) createdId=read.Id;
        }
        else if(pending.Reorder is { } reorder)
        {
            fresh=await reorder.CaptureReadbackAsync(_scopedConnectionString,confirmed);
            matches=reorder.AssessReadback(fresh,confirmed);
        }
        else if(pending.Deletion is { } deletion)
        {
            var read=await deletion.CaptureReadbackAsync(_scopedConnectionString,confirmed);
            fresh=read.Snapshot;matches=read.Matches;
        }
        else
        {
            fresh=await pending.Command!.CaptureReadbackAsync(_scopedConnectionString, confirmed);
            matches=pending.Command!.AssessReadback(fresh, confirmed);
        }
        RequireCarAttemptCurrent(accepted);
        if (!fresh.Cursor.IsCompletedContinuationOf(accepted.Cursor) ||
            _liveScopedCursor?.Invoke() is { } live && !fresh.Cursor.IsCompletedContinuationOf(live))
            throw new SqlWriteDependencyException("Запись подтверждена SQL; список устарел. Повторите сверку.");
        var reorderedP=pending.Reorder is {IsPerson:true} personReorder?(long?)personReorder.SelectedId:null;
        var reorderedC=pending.Reorder is {IsPerson:false} carReorder?(long?)carReorder.SelectedId:null;
        var selectedP=(pending.Creation is not null?createdId:reorderedP)??(PeopleGrid.SelectedItem as PeoplePerson)?.Id;
        var selectedC=(pending.CarCreation is not null?createdId:reorderedC)??(CarsGrid.SelectedItem as PeopleCar)?.Id;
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
        _scopedPeopleSource = _people;
        _pendingCarActive = null;
        if (pending.IsCreation)
        {
            // Legacy Add has no inverse. Do not repurpose active Undo as
            // deletion and do not erase prior independently owned toggles.
            _scopedRedo.Clear();
            if (matches)
                HintText.Text = pending.CarCreation is not null ? "Автомобиль добавлен. Ctrl+Z / Ctrl+Y - только изменения активности." : "Сотрудник добавлен. Ctrl+Z / Ctrl+Y — только изменение активности.";
            else
                MessageBox.Show(OwnerWindow,
                    "Создание подтверждено SQL, но текущая запись уже отличается. Показан актуальный список; не повторяйте создание.",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if(pending.Reorder is not null)
        {
            // Legacy rank movement had no inverse. The confirmed receipt is
            // not inserted into the unrelated active-toggle Undo/Redo stack.
            _scopedRedo.Clear();
            if(matches) HintText.Text="\u041f\u043e\u0440\u044f\u0434\u043e\u043a \u0441\u043e\u0445\u0440\u0430\u043d\u0451\u043d.";
            else MessageBox.Show(OwnerWindow,
                "\u041f\u043e\u0440\u044f\u0434\u043e\u043a \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0451\u043d SQL, \u043d\u043e \u0441\u043f\u0438\u0441\u043e\u043a \u0443\u0436\u0435 \u0438\u0437\u043c\u0435\u043d\u0438\u043b\u0441\u044f. \u041f\u043e\u043a\u0430\u0437\u0430\u043d\u044b \u0430\u043a\u0442\u0443\u0430\u043b\u044c\u043d\u044b\u0435 \u0441\u0442\u0440\u043e\u043a\u0438.",
                Title,MessageBoxButton.OK,MessageBoxImage.Information);
        }
        else if(pending.Deletion is { } deleted)
        {
            // A physical directory deletion never creates active-toggle Undo.
            _scopedRedo.Clear();
            if(matches)HintText.Text=deleted.IsPerson?"\u0421\u043e\u0442\u0440\u0443\u0434\u043d\u0438\u043a \u0443\u0434\u0430\u043b\u0451\u043d \u0438\u0437 \u0441\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a\u0430.":
                "\u0410\u0432\u0442\u043e\u043c\u043e\u0431\u0438\u043b\u044c \u0443\u0434\u0430\u043b\u0451\u043d \u0438\u0437 \u0441\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a\u0430.";
            else MessageBox.Show(OwnerWindow,
                "\u0423\u0434\u0430\u043b\u0435\u043d\u0438\u0435 \u043f\u043e\u0434\u0442\u0432\u0435\u0440\u0436\u0434\u0435\u043d\u043e SQL, \u043d\u043e \u0441\u043f\u0438\u0441\u043e\u043a \u0443\u0436\u0435 \u0438\u0437\u043c\u0435\u043d\u0438\u043b\u0441\u044f. \u041d\u0435 \u043f\u043e\u0432\u0442\u043e\u0440\u044f\u0439\u0442\u0435 \u043e\u043f\u0435\u0440\u0430\u0446\u0438\u044e.",
                Title,MessageBoxButton.OK,MessageBoxImage.Information);
        }
        else if (matches)
        {
            if (pending.IsUndo)
            {
                _scopedUndo.RemoveAt(_scopedUndo.Count - 1);
                _scopedRedo.Add((pending.Command!, confirmed));
            }
            else if (pending.IsRedo)
            {
                _scopedRedo.RemoveAt(_scopedRedo.Count - 1);
                _scopedUndo.Add((pending.Command!, confirmed));
            }
            else
            {
                _scopedUndo.Add((pending.Command!, confirmed));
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
        if (IsScopedAccess) return; // lists are issued, not undoable directory changes
        if (e.Key == Key.Z) BeginUndoScopedCarActive();
        else BeginRedoScopedCarActive();
    }
}
