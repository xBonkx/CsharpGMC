using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Win32;

namespace GmcSmeta.App;

public partial class PeopleView
{
    private bool IsScopedAccess => IsScoped && IsAccess;
    private SqlAccessListIssueCommand.Snapshot? _initialScopedAccess, _scopedAccessBasis;
    private bool _scopedAccessInitialized, _scopedCompanyNeedsReview;
    private List<SqlServerPeopleAccess.Issue> _scopedListHistory = new();
    private PendingListIssue? _pendingListIssue;
    private string? _unregisteredListFile;
    private sealed record PendingListIssue(SqlAccessListIssueCommand Command, SqlWriteFeedCursor Cursor,
        SqlWriteExecutionResult? Confirmed = null);

    private bool CanEditScopedAccessDraft() => IsScopedAccess && ScopedAdmissionCurrent &&
        _scopedAccessBasis is { ListIssueReady: true } && ReferenceEquals(_scopedCarsSource, _cars) &&
        ReferenceEquals(_scopedPeopleSource, _people) && _pendingListIssue is null && !_loading && !_operationBusy && !_inlinePending;

    private bool CanEditScopedAccessSelection(DataGridColumn column) => CanEditScopedAccessDraft() &&
        (ReferenceEquals(column, PeopleSelectedColumn) || ReferenceEquals(column, CarsSelectedColumn));

    private void ApplyScopedAccessMode()
    {
        // Only local checkmarks and the draft letterhead/text remain editable.
        // Native directory edits and the old order writer stay unavailable here.
        PeopleGrid.IsReadOnly = CarsGrid.IsReadOnly = false;
        foreach (var column in PeopleGrid.Columns) column.IsReadOnly = !ReferenceEquals(column, PeopleSelectedColumn);
        foreach (var column in CarsGrid.Columns) column.IsReadOnly = !ReferenceEquals(column, CarsSelectedColumn);
        foreach (var control in new Control[] { ImportButton, PersonUpButton, PersonDownButton, PersonAddButton,
                     PersonDeleteButton, PersonActiveButton, CarUpButton, CarDownButton, CarAddButton, CarDeleteButton, CarActiveButton })
            control.IsEnabled = false;
        OrdersButton.Visibility = OpenHistoryButton.Visibility = Visibility.Collapsed;
        HistoryBox.DisplayMemberPath = "Caption";
        UpdateScopedAccessControls();
    }

    private void UpdateScopedAccessControls()
    {
        if (!IsScopedAccess || _closed) return;
        var draft = CanEditScopedAccessDraft();
        var people = _people.Count(p => p.Selected);
        var cars = _cars.Count(c => c.Selected);
        CompanyBox.IsEnabled = IntroBox.IsEnabled = PeopleAll.IsEnabled = PeopleNone.IsEnabled =
            CarsAll.IsEnabled = CarsNone.IsEnabled = draft;
        HistoryBox.IsEnabled = draft && _scopedListHistory.Count != 0;
        ShowInactive.IsEnabled = ScopedAdmissionCurrent && _pendingListIssue is null && !_loading && !_operationBusy;
        SearchBox.IsEnabled = draft;
        PersonActiveButton.IsEnabled = CarActiveButton.IsEnabled = false;
        if (_pendingListIssue is not null)
        {
            ExportButton.Content = "Проверить регистрацию";
            // Recovery is the same operation, never a new file/write. Source
            // navigation may have retired since submission; the pinned owned
            // connection and journal identity still authorize the recovery.
            ExportButton.IsEnabled = !_loading && !_operationBusy;
        }
        else
        {
            ExportButton.Content = $"Сформировать список (Excel) — {people} чел., {cars} авто";
            ExportButton.IsEnabled = draft && !_scopedCompanyNeedsReview && people > 0 &&
                people + cars <= SqlAccessListIssueCommand.MaxSelected;
        }
    }

    private async Task RefreshScopedAccessAsync(UIElement content, bool initial)
    {
        if (!IsScopedAccess || _closed || _operationBusy || _inlinePending || _pendingListIssue is not null ||
            _reloadCancellation is not null || !ScopedAdmissionCurrent || !initial && _loading) return;
        if (!initial && !CommitChecks()) return;
        RememberChecks();
        var owner = _objectId!.Value;
        var selectedP = (PeopleGrid.SelectedItem as PeoplePerson)?.Id;
        var selectedC = (CarsGrid.SelectedItem as PeopleCar)?.Id;
        var selectedCompany = (CompanyBox.SelectedItem as AccessCompany)?.Id;
        var visit = _scopedDirectoryVisit;
        using var cancellation = new CancellationTokenSource();
        _reloadCancellation = cancellation;
        var token = cancellation.Token;
        _loading = true;
        _scopedAccessBasis = null;
        try
        {
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            content.IsEnabled = false;
            HintText.Text = "Читаю состав и допуск выдачи списка…";
            var floor = ScopedDirectoryReadFloor();
            var loan = initial ? _initialScopedAccess : null;
            _initialScopedAccess = null;
            var basis = loan is { ListIssueReady: true } && loan.Cursor.IsCompletedContinuationOf(floor) && ShowInactive.IsChecked != true
                ? loan : await SqlAccessListIssueCommand.CaptureOwnedSchema32Async(_scopedConnectionString, _scopedNonce!,
                    owner, ShowInactive.IsChecked == true, floor, token);
            if (!ScopedDirectoryReadCurrent(visit, token, basis.Cursor))
                throw new SqlWriteDependencyException("Снимок состава устарел. Откройте список заново.");
            if (!basis.ListIssueReady)
                throw new SqlWriteDependencyException("Выдача списка не разрешена текущим сервером. Доступна история объекта.");
            var observed = basis.Cursor;
            List<SqlServerPeopleAccess.Issue>? headers = null;
            string? lastData = null;
            if (initial)
            {
                var history = await SqlServerPeopleAccess.IssuedListsAsync(_scopedConnectionString, _scopedNonce!, observed, owner, token);
                if (!ScopedDirectoryReadCurrent(visit, token, history.Cursor)) return;
                headers = history.Items;
                observed = history.Cursor;
                if (headers.Count > 0)
                {
                    var last = await SqlServerPeopleAccess.IssuedListDataAsync(_scopedConnectionString, _scopedNonce!,
                        observed, owner, headers[0], token);
                    if (!ScopedDirectoryReadCurrent(visit, token, last.Cursor)) return;
                    lastData = last.Data;
                    observed = last.Cursor;
                }
            }
            bool PublicationCurrent() => ScopedDirectoryReadCurrent(visit, token, basis.Cursor);
            if (!PublicationCurrent()) return;
            _site = basis.Site;
            _companies = basis.Companies.ToList();
            CompanyBox.ItemsSource = _companies;
            CompanyBox.SelectedItem = initial ? _companies.FirstOrDefault(c => c.Name.Contains("ГМЦ", StringComparison.OrdinalIgnoreCase)) ??
                _companies.FirstOrDefault() : _companies.FirstOrDefault(c => c.Id == selectedCompany);
            if (!initial && selectedCompany.HasValue && CompanyBox.SelectedItem is null) _scopedCompanyNeedsReview = true;
            string? historyWarning = null;
            if (initial)
            {
                SubtitleText.Text = _site.Name + " · Отметьте людей и автомобили для выбранного объекта. История каждого объекта независима.";
                IntroBox.Text = PeopleRules.DefaultIntro(_site);
                _scopedListHistory = headers ?? new();
                HistoryBox.ItemsSource = _scopedListHistory;
                HistoryBox.SelectedItem = _scopedListHistory.FirstOrDefault();
                // Preserve the genuine old default: all active only when no
                // issued list exists. A former list restores its own physical IDs.
                _defaultsApplied = _scopedListHistory.Count > 0;
                if (lastData is not null && !TryRestoreScopedHistoryData(lastData, basis.People, basis.Cars, out historyWarning))
                    HistoryBox.SelectedItem = null;
            }
            if (!ApplyDirectory(basis.People, basis.Cars, ScopedRevision(basis.Cursor), selectedP, selectedC, PublicationCurrent) ||
                !PublicationCurrent()) throw new SqlWriteDependencyException("Состав изменился до показа.");
            _scopedAccessBasis = basis;
            _scopedObservedCursor = observed;
            _scopedCarsSource = _cars;
            _scopedPeopleSource = _people;
            _scopedAccessInitialized = true;
            ApplyScopedMode();
            HintText.Text = historyWarning ?? (_scopedCompanyNeedsReview ? "Выбранная организация больше недоступна. Укажите её заново." :
                "Отметьте состав и сформируйте XLSX. Выдача зарегистрируется одним действием; отмены выдачи нет.");
        }
        catch (Exception ex)
        {
            if (!ScopedDirectoryReadCurrent(visit, token)) return;
            _scopedAccessBasis = null;
            HintText.Text = "Не удалось подтвердить состав. Выдача недоступна.";
            MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (ReferenceEquals(_reloadCancellation, cancellation)) _reloadCancellation = null;
            _loading = false;
            if (ScopedDirectoryReadCurrent(visit, token))
            {
                content.IsEnabled = true;
                ApplyScopedAccessMode();
            }
            if (!_closed && visit != _scopedDirectoryVisit && IsLoaded && base.IsVisible)
                await RefreshScopedAccessAsync(content, initial: !_scopedAccessInitialized);
        }
    }

    private bool TryRestoreScopedHistoryData(string data, IReadOnlyList<PeoplePerson> availablePeople,
        IReadOnlyList<PeopleCar> availableCars, out string? warning)
    {
        warning = null;
        AccessListHistoryPreview.Selection selection;
        try { selection = AccessListHistoryPreview.ReadSelection(data); }
        catch (InvalidDataException ex)
        {
            warning = ex.Message + " Текущий состав не изменён.";
            return false;
        }
        var missing = selection.Missing(availablePeople.Select(p => p.Id), availableCars.Select(c => c.Id), _companies.Select(c => c.Id));
        if (missing.Any)
        {
            var parts = new List<string>();
            if (missing.People.Count != 0) parts.Add("люди: " + FormatIds(missing.People));
            if (missing.Cars.Count != 0) parts.Add("авто: " + FormatIds(missing.Cars));
            if (missing.Company is long company) parts.Add("организация ID " + company);
            warning = "Прежний состав недоступен (" + string.Join("; ", parts) + "). Текущие отметки не изменены. Проверьте фильтр неактивных.";
            return false;
        }
        // Every supplied ID and optional field has been validated before the
        // first assignment. An incomplete history never clears the draft.
        _checkedPeople.Clear(); _checkedCars.Clear();
        _checkedPeople.UnionWith(selection.People); _checkedCars.UnionWith(selection.Cars);
        if (selection.Intro is not null) IntroBox.Text = selection.Intro;
        if (selection.HasCompany)
        {
            CompanyBox.SelectedItem = selection.CompanyId is long selectedCompany
                ? _companies.Single(c => c.Id == selectedCompany) : null;
            _scopedCompanyNeedsReview = false;
        }
        _defaultsApplied = true;
        return true;

        static string FormatIds(IReadOnlyList<long> ids) => $"{ids.Count} (ID " + string.Join(", ", ids.Take(5)) +
            (ids.Count > 5 ? ", …)" : ")");
    }

    private void DeselectScopedHistory()
    {
        var loading = _loading; _loading = true;
        try { HistoryBox.SelectedItem = null; }
        finally { _loading = loading; }
    }

    private async Task RestoreScopedAccessSelectionAsync(SqlServerPeopleAccess.Issue issue)
    {
        if (!CanEditScopedAccessDraft() || !_scopedListHistory.Contains(issue) || !CommitChecks()) return;
        await RunScopedOperationAsync(async () =>
        {
            var basis = _scopedAccessBasis;
            try
            {
                var selected = await SqlServerPeopleAccess.IssuedListDataAsync(_scopedConnectionString, _scopedNonce!,
                    ScopedDirectoryReadFloor(), _objectId!.Value, issue, default);
                if (!ScopedAdmissionCurrent || !ReferenceEquals(basis, _scopedAccessBasis) || !Equals(HistoryBox.SelectedItem, issue) ||
                    !selected.Cursor.IsCompletedContinuationOf(ScopedDirectoryReadFloor())) return;
                if (!TryRestoreScopedHistoryData(selected.Data, _people, _cars, out var warning))
                {
                    DeselectScopedHistory();
                    HintText.Text = warning ?? "Прежний состав не восстановлен. Текущие отметки не изменены.";
                    return;
                }
                foreach (var p in _people) p.Selected = _checkedPeople.Contains(p.Id);
                foreach (var c in _cars) c.Selected = _checkedCars.Contains(c.Id);
                PeopleGrid.Items.Refresh(); CarsGrid.Items.Refresh();
                _scopedObservedCursor = selected.Cursor;
                HintText.Text = $"Отметки из списка № {issue.Id} восстановлены. Новая выдача не выполнялась.";
                UpdateCounts();
            }
            catch (Exception ex)
            {
                if (Equals(HistoryBox.SelectedItem, issue)) DeselectScopedHistory();
                HintText.Text = "Не удалось прочитать состав прежней выдачи. Текущий список не отправлен.";
                MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        });
    }

    private void RequireScopedAccessDraft(SqlAccessListIssueCommand.Snapshot basis)
    {
        if (!ScopedAdmissionCurrent || !ReferenceEquals(_scopedAccessBasis, basis) || !basis.ListIssueReady ||
            !ReferenceEquals(_scopedCarsSource, _cars) || !ReferenceEquals(_scopedPeopleSource, _people))
            throw new SqlWriteDependencyException("Изменился исходный снимок или допуск выдачи.");
        RequireScopedGeneration(basis.Cursor);
    }

    private Task ExportScopedAccessAsync()
    {
        if (_pendingListIssue is not null) return RunScopedOperationAsync(ResolveScopedListIssueAsync);
        if (!CanEditScopedAccessDraft() || _scopedCompanyNeedsReview || !CommitChecks()) return Task.CompletedTask;
        // This is a new issue, not recovery. A prepare/cancel before a new
        // file exists must never report an earlier failed operation's path.
        _unregisteredListFile = null;
        RememberChecks();
        return RunScopedOperationAsync(async () =>
        {
            var basis = _scopedAccessBasis ?? throw new SqlWriteDependencyException("Нет исходного состава списка.");
            RequireScopedAccessDraft(basis);
            var plan = SqlAccessListIssueCommand.Prepare(basis, _people.Where(p => p.Selected).Select(p => p.Id).ToArray(),
                _cars.Where(c => c.Selected).Select(c => c.Id).ToArray(), (CompanyBox.SelectedItem as AccessCompany)?.Id,
                IntroBox.Text, Guid.NewGuid());
            var initialFolder = await Task.Run(() => GmcSmeta.Core.AppConfig.InitialObjectExportDirectory(plan.Site.Folder));
            RequireScopedAccessDraft(basis);
            var picker = new SaveFileDialog
            {
                Title = "Сохранить список на допуск", Filter = "Excel (*.xlsx)|*.xlsx", DefaultExt = ".xlsx",
                FileName = PeopleRules.SafeFileName("Список людей " + plan.Site.Name + " " + DateTime.Today.ToString("dd.MM.yyyy")) + ".xlsx",
                InitialDirectory = initialFolder
            };
            if (picker.ShowDialog(OwnerWindow) != true)
            {
                HintText.Text = "Формирование отменено. Файл не создан, выдачи нет.";
                return;
            }
            RequireScopedAccessDraft(basis);
            HintText.Text = "Формирую XLSX без перезаписи…";
            var evidence = await Task.Run(() => PeopleDocuments.ExportAccessList(picker.FileName, plan));
            _unregisteredListFile = evidence.Path;
            RequireScopedAccessDraft(basis);
            SqlAccessListIssueCommand? command = null;
            try
            {
                command = await Task.Run(() => SqlAccessListIssueCommand.OpenPublished(_scopedNonce!, plan, evidence, _scopedSession));
                RequireScopedAccessDraft(basis);
                await SubmitScopedListIssueAsync(command, basis);
            }
            finally
            {
                // Unknown submission owns the lease until terminal recovery.
                // Neither refusal nor unknown outcome deletes the issued file.
                if (command is not null && !ReferenceEquals(_pendingListIssue?.Command, command)) command.Dispose();
            }
        });
    }

    private async Task SubmitScopedListIssueAsync(SqlAccessListIssueCommand command, SqlAccessListIssueCommand.Snapshot basis)
    {
        RequireScopedAccessDraft(basis);
        if (_pendingListIssue is not null) throw new InvalidOperationException("Предыдущая выдача не подтверждена.");
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedSession, basis.Cursor.ProtocolEpoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_scopedConnectionString, c))));
        var submitted = new PendingListIssue(command, basis.Cursor);
        _pendingListIssue = submitted;
        ContractCellSaveQueue.Receipt ack;
        OrderedWriteGate.Ticket? reservation = null;
        try
        {
            RequireScopedAccessDraft(basis);
            HintText.Text = "Регистрирую сохранённый список в SQL Server…";
            UpdateScopedAccessControls();
            reservation = _scopedOrder.Reserve();
            ack = await queue.EnqueueScoped(prepared, reservation);
        }
        catch
        {
            reservation?.DiscardIfUnused();
            if (reservation is null || !reservation.HasQueueAdmission) _pendingListIssue = null;
            throw;
        }
        finally { await queue.SealScopedAndDrainAsync(); }
        RequirePendingList(submitted);
        var result = ack.ScopedResult;
        var unknown = ack.RequiresScopedReconciliation(_scopedSession, command.Intent);
        if (!unknown && !ack.Saved)
        {
            _pendingListIssue = null;
            _scopedAccessBasis = null;
            throw new SqlWriteDependencyException(ack.Error ?? "Регистрация списка отклонена. Файл сохранён без выдачи.");
        }
        if (!unknown && SqlWriteReceipt.IsConfirmed(_scopedSession, command.Intent, result))
            _pendingListIssue = submitted with { Confirmed = result };
        await ResolveScopedListIssueAsync();
    }

    private void RequirePendingList(PendingListIssue pending)
    {
        if (_closed || !ReferenceEquals(_pendingListIssue, pending))
            throw new SqlWriteDependencyException("Изменилось владение незавершённой выдачей.");
    }

    private async Task ResolveScopedListIssueAsync()
    {
        if (_pendingListIssue is not { } pending) return;
        RequirePendingList(pending);
        HintText.Text = "Проверяю квитанцию ранее отправленной выдачи…";
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(_scopedConnectionString, _scopedNonce!, pending.Command.Intent));
        RequirePendingList(pending);
        if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Command.Intent, result, journalOnly: true))
        {
            // Shared fence confirms absence, without re-running publication or INSERT.
            _pendingListIssue = null;
            pending.Command.Dispose();
            _scopedAccessBasis = null;
            HintText.Text = "Выдача не выполнена. XLSX оставлен на месте; повторная регистрация не выполнялась.";
            MessageBox.Show(OwnerWindow, HintText.Text, Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Command.Intent, result))
            throw new SqlWriteDependencyException("Исход COMMIT не подтверждён. Не создавайте список повторно; выполните проверку регистрации.");
        var accepted = pending with { Confirmed = result };
        _pendingListIssue = accepted;
        var readback = await accepted.Command.ReadConfirmedAsync(_scopedConnectionString, _scopedSession, result);
        RequirePendingList(accepted);
        var file = accepted.Command.FilePath;
        _pendingListIssue = null;
        accepted.Command.Dispose(); // only after independent exact readback / confirmed terminal mismatch
        _unregisteredListFile = null;
        if (!readback.NativeExact || !readback.FileExact || readback.Row is not { } row)
        {
            _scopedAccessBasis = null;
            HintText.Text = $"SQL подтвердил выдачу № {readback.Id}, но текущий файл или запись изменились. Не повторяйте выдачу.";
            MessageBox.Show(OwnerWindow, HintText.Text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // Publish the exact affected generated row, not a second directory/
        // entire history read. Never assign its newer cursor to the old basis.
        _scopedObservedCursor = readback.Cursor;
        if (ScopedAdmissionCurrent)
        {
            var issue = new SqlServerPeopleAccess.Issue(row.Id, row.ObjectId, row.CreatedAt, row.User);
            _scopedListHistory = _scopedListHistory.Where(h => h.Id != issue.Id).Append(issue).OrderByDescending(h => h.Id).Take(200).ToList();
            var loading = _loading; _loading = true;
            try { HistoryBox.ItemsSource = _scopedListHistory; HistoryBox.SelectedItem = issue; }
            finally { _loading = loading; }
        }
        HintText.Text = $"Список создан и зарегистрирован в SQL Server (№ {readback.Id}).";
        if (ScopedAdmissionCurrent)
        {
            try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
            catch (Exception ex) { HintText.Text += " Не удалось открыть XLSX: " + ex.Message; }
        }
    }

    private void ReportScopedAccessFailure(Exception ex)
    {
        HintText.Text = _pendingListIssue is { Confirmed: not null } ? "Выдача подтверждена SQL. Повторите только сверку." :
            _pendingListIssue is not null ? "Исход COMMIT не подтверждён. Файл сохранён; разрешена только проверка регистрации." :
            _unregisteredListFile is not null ? "Файл сохранён, но выдача не зарегистрирована." : "Список не выдан.";
        MessageBox.Show(OwnerWindow, HintText.Text + "\n" + ex.Message +
            (_unregisteredListFile is { } path ? "\nXLSX: " + path : ""), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
