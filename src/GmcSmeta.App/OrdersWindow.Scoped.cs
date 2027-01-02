using System.Data;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class OrdersWindow
{
    private string? _scopedNonce;
    private string _scopedConnectionString = "";
    private Func<bool>? _scopedAdmission;
    private Func<SqlWriteFeedCursor?>? _liveScopedCursor;
    private SqlWriteFeedCursor? _displayedScopedCursor;
    private readonly Guid _scopedSession = Guid.NewGuid();
    private readonly OrderedWriteGate _scopedOrder = new();
    private SqlOrderIssueCommand.Snapshot? _scopedBasis;
    private PendingScopedOrder? _pendingScopedOrder;

    private sealed record PendingScopedOrder(SqlOrderIssueCommand Command, SqlWriteFeedCursor Cursor,
        IReadOnlyList<string> Files, SqlWriteExecutionResult? Confirmed = null);

    private bool IsScoped => _scopedNonce is not null;
    internal bool ScopedAdmissionCurrent => !_closed && IsScoped && _scopedAdmission?.Invoke() == true;

    private static string ScopedRevision(SqlWriteFeedCursor cursor) =>
        "s01:" + cursor.ProtocolEpoch.ToString("N") + ":" +
        cursor.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private SqlWriteFeedCursor ScopedReadFloor()
    {
        var retained = SqlFeedSnapshot.RequireRecoveryBasis(_displayedScopedCursor, _scopedBasis?.Cursor);
        var live = _liveScopedCursor?.Invoke();
        return SqlFeedSnapshot.RequireRecoveryBasis(retained, live)
            ?? throw new SqlWriteDependencyException("Нет исходного снимка приказов S-01.");
    }

    private void RequireScopedGeneration(SqlWriteFeedCursor cursor)
    {
        var basis = _scopedBasis?.Cursor ?? _displayedScopedCursor
            ?? throw new SqlWriteDependencyException("Нет исходного снимка приказов S-01.");
        if (!cursor.IsCompletedContinuationOf(basis) && !basis.IsCompletedContinuationOf(cursor))
            throw new SqlWriteDependencyException("Изменилось поколение операции S-01.");
        var live = _liveScopedCursor?.Invoke();
        if (live is null) return;
        if (live.ProtocolEpoch != cursor.ProtocolEpoch ||
            (!live.IsCompletedContinuationOf(cursor) && !cursor.IsCompletedContinuationOf(live)))
            throw new SqlWriteDependencyException("Изменилось поколение оболочки S-01.");
    }

    private async Task InitializeScopedAsync()
    {
        if (_closed || !IsScoped || !_initializing || _initialCancellation is not null) return;
        if (!ScopedAdmissionCurrent) { StatusInfo.Text = "Допуск изменился. Откройте окно заново."; return; }
        using var cancellation = new CancellationTokenSource();
        _initialCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var floor = ScopedReadFloor();
            var loaded = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var snapshot = SqlOrderIssueCommand.CaptureOwnedSchema32Async(
                    _scopedConnectionString, _scopedNonce!, _objectId, _documentId, floor, token)
                    .GetAwaiter().GetResult();
                token.ThrowIfCancellationRequested();
                var folder = DefaultFolder(snapshot.Site);
                var uncheckedNames = DisabledTemplates();
                var templates = PeopleDocuments.Templates().Select(path => new OrderTemplateChoice
                {
                    Path = path, Title = PeopleDocuments.TemplateTitle(path),
                    Checked = !uncheckedNames.Contains(Path.GetFileName(path))
                }).ToArray();
                var lastResponsible = LastResponsible(snapshot.History);
                token.ThrowIfCancellationRequested();
                return (Snapshot: snapshot, Folder: folder, Templates: templates, LastResponsible: lastResponsible);
            }, token);
            if (_closed || token.IsCancellationRequested) return;
            if (!ScopedAdmissionCurrent) { StatusInfo.Text = "Допуск изменился. Откройте окно заново."; return; }
            if (!loaded.Snapshot.Cursor.IsCompletedContinuationOf(floor))
                throw new SqlWriteDependencyException("Снимок приказов устарел. Откройте окно заново.");
            var snapshot = loaded.Snapshot;
            _scopedBasis = snapshot;
            _companies = snapshot.Companies.ToList();
            _folder = loaded.Folder;
            _revision = ScopedRevision(snapshot.Cursor);
            BindScopedSite(snapshot.Site, initial: true);
            BindScopedPeople(snapshot.People, loaded.LastResponsible, chooseDefault: true);
            DayPicker.SelectedDate = DateTime.Today;
            NumberBox.Text = DateTime.Today.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture) + "-01";
            FolderInfo.Text = _folder;
            BindScopedTemplates(loaded.Templates);
            if (_templates.Count == 0)
                StatusInfo.Text = "Нет Word-шаблонов. Положите .docx в папку шаблонов.";
            if (_people.Count == 0)
                StatusInfo.Text = "Нет активных сотрудников. Добавьте человека в общий справочник.";
            ApplyHistory(snapshot.History);
            _initializing = false;
            UpdateInflection();
            OrderContent.IsEnabled = true;
            var blocked = OrderAgreementPolicy.BlockReason(_site, _companies);
            StatusInfo.Text = blocked ?? "Данные приказов загружены из согласованного снимка S-01.";
            UpdateScopedControls();
        }
        catch (Exception ex)
        {
            if (_closed || token.IsCancellationRequested) return;
            _revision = "";
            Error(ex.Message);
            Close();
        }
        finally
        {
            if (ReferenceEquals(_initialCancellation, cancellation)) _initialCancellation = null;
        }
    }

    private static string DefaultFolder(AccessSite site) => GmcSmeta.Core.Isolation.IsolatedProfile.Active
        ? GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(GmcSmeta.Core.Isolation.IsolatedProfile.ProfileRoot,
            "workspace", "orders", PeopleRules.SafeFileName(site.Name), "допуск"))
        : Directory.Exists(site.Folder) ? Path.Combine(site.Folder, "допуск") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Допуск", PeopleRules.SafeFileName(site.Name), "допуск");

    private void BindScopedSite(AccessSite site, bool initial)
    {
        var previous = _site;
        _site = site;
        ObjectName.Text = site.Name;
        // Keep intentional order text when the authoritative defaults did not
        // change, but never carry another legal agreement's default forward.
        if (initial || previous.AgreementId != site.AgreementId || previous.AgreementCompanyId != site.AgreementCompanyId ||
            previous.ContractNumber != site.ContractNumber || previous.ContractDate != site.ContractDate)
            ContractBox.Text = ContractReference(site);
        if (initial || previous.Name != site.Name || previous.Address != site.Address || previous.SiteFull != site.SiteFull)
            SiteBox.Text = PeopleRules.Clean(string.IsNullOrWhiteSpace(site.SiteFull) ?
                (string.IsNullOrWhiteSpace(site.Address) ? site.Name : site.Address) : site.SiteFull)
                .Trim('«', '»', '"', ' ');
    }

    private void BindScopedPeople(IReadOnlyList<PeoplePerson> people, long? selectedId, bool chooseDefault)
    {
        // WPF can retain the old selected object when the refreshed record
        // compares equal by value. Detach first; the strict current-reference
        // admission below must see the actual record in the new native basis.
        PersonBox.SelectedItem = null;
        PersonBox.ItemsSource = null;
        _people = people.ToList();
        PersonBox.ItemsSource = _people;
        PersonBox.SelectedItem = _people.FirstOrDefault(p => p.Id == selectedId && p.Active) ??
            (chooseDefault ? _people.FirstOrDefault(p => p.Active && p.Post.Contains("прораб", StringComparison.OrdinalIgnoreCase)) ??
                _people.FirstOrDefault(p => p.Active) : null);
        UpdateInflection();
    }

    private void BindScopedTemplates(IReadOnlyList<OrderTemplateChoice> templates)
    {
        _templates.AddRange(templates);
        foreach (var template in templates) template.CheckedChanged += UpdateScopedControls;
        TemplateList.ItemsSource = _templates;
    }

    private bool IsScopedPersonCurrent(PeoplePerson person) => person.Active &&
        ReferenceEquals(PersonBox.ItemsSource, _people) &&
        _scopedBasis?.People.Any(p => ReferenceEquals(p, person)) == true;

    private void UpdateScopedControls()
    {
        if (!IsScoped || _closed) return;
        MakeButton.Content = _pendingScopedOrder is not null ? "Проверить регистрацию" : "Сформировать приказы";
        var pending = _pendingScopedOrder is not null;
        var canIssue = !_initializing && PersonBox.SelectedItem is PeoplePerson person && IsScopedPersonCurrent(person) &&
            _templates.Any(t => t.Checked) && OrderAgreementPolicy.BlockReason(_site, _companies) is null;
        MakeButton.IsEnabled = ScopedAdmissionCurrent && !_issuing && !_folderActionBusy && _historyOpenCancellation is null &&
            (pending || canIssue);
        UpdateHistoryAvailability();
    }

    private async Task MakeScopedAsync()
    {
        if (_closed) return;
        if (!ScopedAdmissionCurrent) { Error("Допуск к записи приказов изменился. Откройте окно заново."); return; }
        if (_pendingScopedOrder is not null) { await RecoverScopedAsync(); return; }
        if (_historyOpenCancellation is not null || _issuing || _folderActionBusy) return;
        if (OrderAgreementPolicy.BlockReason(_site, _companies) is { } blocked) { Error(blocked); return; }
        var chosen = _templates.Where(x => x.Checked)
            .Select(x => new OrderIssueService.Template(x.Path, x.Title)).ToArray();
        if (chosen.Length == 0) { Error("Отметьте хотя бы один шаблон приказа."); return; }
        if (PersonBox.SelectedItem is not PeoplePerson person) { Error("Выберите ответственного."); return; }
        if (!KsCreateActDialog.TryParseVisibleDate(DayPicker, out var selectedDate))
        {
            Error("Выберите дату.");
            DayPicker.Focus();
            return;
        }
        var when = selectedDate.Date;
        var number = PeopleRules.Clean(NumberBox.Text);
        if (!Regex.IsMatch(number, @"\d+\D*$")) { Error("Номер должен заканчиваться числом."); return; }
        var siteName = PeopleRules.Clean(SiteBox.Text);
        if (siteName.Length == 0) { Error("Укажите объект в приказе."); return; }
        if (string.IsNullOrWhiteSpace(_folder)) { Error("Выберите папку выдачи приказов."); return; }
        var basis = _scopedBasis;
        if (basis is null) { Error("Нет исходного снимка приказов. Откройте окно заново."); return; }
        try { RequireScopedGeneration(basis.Cursor); }
        catch (SqlWriteDependencyException ex) { Error(ex.Message); return; }
        var company = OrderAgreementPolicy.Company(_site, _companies);
        if (!IsScopedPersonCurrent(person) || _companies.All(c => c.Id != company.Id))
        { Error("Выбранные данные отсутствуют в снимке. Откройте окно заново."); return; }
        var operation = Guid.NewGuid();
        var disabledTemplates = _templates.Where(x => !x.Checked).Select(x => Path.GetFileName(x.Path)).ToArray();
        var request = new ScopedOrderIssueService.Request(_objectId, _documentId, _site, company,
            person with { }, when, number, NumberBox.Text, ContractBox.Text.Trim(), siteName,
            _folder, chosen, operation);
        _issuing = true;
        OrderContent.IsEnabled = false;
        UpdateHistoryAvailability();
        MakeButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        StatusInfo.Text = "Формирование приказов и регистрация в SQL Server…";
        ScopedOrderIssueService.Generated? generated = null;
        var registered = false;
        try
        {
            // Generation runs on a worker; no SQL transaction is open here.
            generated = await Task.Run(() => ScopedOrderIssueService.Generate(request));
            if (!ScopedAdmissionCurrent) throw new InvalidOperationException("Допуск к записи приказов изменился.");
            var command = SqlOrderIssueCommand.Create(_scopedNonce!, basis, person.Id, company.Id,
                request.Folder, generated.Payload, request.SiteName, operation, _scopedSession);
            registered = await SubmitScopedOrderAsync(command, basis.Cursor, generated.Files);
        }
        catch (Exception ex)
        {
            if (generated is not null && _pendingScopedOrder is null)
                ScopedOrderIssueService.DeleteOwnedFiles(generated.Files);
            if (!_closed)
            {
                StatusInfo.Text = _pendingScopedOrder is null
                    ? "Не удалось завершить формирование приказов."
                    : "Исход регистрации не подтверждён. Файлы сохранены; выполните проверку регистрации.";
                Error(ex.Message);
            }
        }
        finally
        {
            _issuing = false;
            if (!_closed)
            {
                OrderContent.IsEnabled = true;
                CloseButton.IsEnabled = true;
                UpdateScopedControls();
            }
        }
        if (registered && !_closed)
        {
            try { await Task.Run(() => SaveTemplateSettings(disabledTemplates)); }
            catch (Exception) { /* optional UI preference cannot invalidate issued orders */ }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(request.Folder) { UseShellExecute = true }); }
            catch (Exception ex) { StatusInfo.Text += " Не удалось открыть папку: " + ex.Message; }
        }
    }

    private async Task RecoverScopedAsync()
    {
        if (_closed || _issuing || _pendingScopedOrder is null) return;
        if (!ScopedAdmissionCurrent) { Error("Допуск к записи приказов изменился. Откройте окно заново."); return; }
        _issuing = true;
        OrderContent.IsEnabled = false;
        UpdateHistoryAvailability();
        MakeButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        StatusInfo.Text = "Сверка регистрации приказов в SQL Server…";
        try
        {
            var registered = await ResolveScopedOrderAsync();
            if (registered && !_closed)
                StatusInfo.Text = "Регистрация подтверждена, история обновлена.";
        }
        catch (Exception ex)
        {
            if (!_closed) Error(ex.Message);
        }
        finally
        {
            _issuing = false;
            if (!_closed)
            {
                OrderContent.IsEnabled = true;
                CloseButton.IsEnabled = true;
                UpdateScopedControls();
            }
        }
    }

    private void RequirePendingScoped(PendingScopedOrder pending)
    {
        if (_closed || !ScopedAdmissionCurrent || !ReferenceEquals(_pendingScopedOrder, pending))
            throw new SqlWriteDependencyException("Изменился владелец операции приказов.");
    }

    private async Task<bool> SubmitScopedOrderAsync(SqlOrderIssueCommand command, SqlWriteFeedCursor cursor,
        IReadOnlyList<string> files)
    {
        if (_pendingScopedOrder is not null)
        {
            await ResolveScopedOrderAsync();
            return false;
        }
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedSession, cursor.ProtocolEpoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_scopedConnectionString, c))));
        var submitted = new PendingScopedOrder(command, cursor, files);
        _pendingScopedOrder = submitted;
        ContractCellSaveQueue.Receipt ack;
        OrderedWriteGate.Ticket? reservation = null;
        try
        {
            UpdateScopedControls();
            RequirePendingScoped(submitted);
            RequireScopedGeneration(cursor);
            reservation = _scopedOrder.Reserve();
            ack = await queue.EnqueueScoped(prepared, reservation);
        }
        catch
        {
            reservation?.DiscardIfUnused();
            if (reservation is null || !reservation.HasQueueAdmission)
            {
                _pendingScopedOrder = null;
                ScopedOrderIssueService.DeleteOwnedFiles(files);
            }
            throw;
        }
        finally
        {
            await queue.SealScopedAndDrainAsync();
        }
        if (!ReferenceEquals(_pendingScopedOrder, submitted)) return false;
        var result = ack.ScopedResult;
        var unknown = ack.RequiresScopedReconciliation(_scopedSession, command.Intent);
        if (!unknown && !ack.Saved)
        {
            _pendingScopedOrder = null;
            _registrationUncertain = false;
            if (result is null ||
                AttachmentFileRecovery.Disposition(result, queriedJournal: false) ==
                    AttachmentFileRecovery.Result.BeforeCommitRejected)
                ScopedOrderIssueService.DeleteOwnedFiles(files);
            throw new InvalidOperationException(ack.Error ??
                (result is null ? "Запись не отправлена." : "Запись отклонена."));
        }
        if (!unknown && result is not null &&
            SqlWriteReceipt.IsConfirmed(_scopedSession, command.Intent, result))
            _pendingScopedOrder = submitted with { Confirmed = result };
        else
            _registrationUncertain = true;
        return await ResolveScopedOrderAsync();
    }

    private async Task<bool> ResolveScopedOrderAsync()
    {
        if (_pendingScopedOrder is not { } pending) return false;
        RequirePendingScoped(pending);
        if (pending.Confirmed is null) RequireScopedGeneration(pending.Cursor);
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(_scopedConnectionString, _scopedNonce!, pending.Command.Intent));
        RequirePendingScoped(pending);
        if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Command.Intent, result,
                journalOnly: true))
        {
            // Confirmed fence: SQL registration did not happen. Copies stay for
            // inspection and are never deleted under an uncertain outcome.
            _pendingScopedOrder = null;
            _registrationUncertain = false;
            _displayedScopedCursor = pending.Cursor;
            StatusInfo.Text = "Регистрация не выполнена. Сформированные файлы оставлены в папке.";
            UpdateScopedControls();
            return false;
        }
        if (!SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Command.Intent, result))
        {
            _registrationUncertain = true;
            StatusInfo.Text = "Исход COMMIT не подтверждён. Файлы оставлены на месте; повторите проверку регистрации.";
            UpdateScopedControls();
            throw new InvalidOperationException(
                "Результат записи не подтверждён. Выполните сверку журнала; не создавайте приказы повторно.");
        }
        var confirmed = result;
        var accepted = pending with { Confirmed = confirmed };
        _pendingScopedOrder = accepted;
        RequirePendingScoped(accepted);
        RequireScopedGeneration(accepted.Cursor);
        var fresh = await pending.Command.CaptureReadbackAsync(_scopedConnectionString, confirmed);
        RequirePendingScoped(accepted);
        if (!fresh.Cursor.IsCompletedContinuationOf(accepted.Cursor) ||
            _liveScopedCursor?.Invoke() is { } live && !fresh.Cursor.IsCompletedContinuationOf(live))
            throw new SqlWriteDependencyException("Запись подтверждена SQL; история устарела. Повторите проверку регистрации.");
        var exact = pending.Command.AssessReadback(fresh, confirmed);
        // The readback is an authoritative local snapshot: update the history
        // and next-order basis without reloading the whole database.
        ApplyHistory(fresh.History);
        var selectedPersonId = (PersonBox.SelectedItem as PeoplePerson)?.Id;
        _scopedBasis = fresh;
        _displayedScopedCursor = fresh.Cursor;
        BindScopedSite(fresh.Site, initial: false);
        _companies = fresh.Companies.ToList();
        // Refresh the displayed row, not just its ID. A removed employee must
        // be explicitly reselected; a changed name/post is never used stale.
        BindScopedPeople(fresh.People, selectedPersonId, chooseDefault: false);
        _revision = ScopedRevision(fresh.Cursor);
        _pendingScopedOrder = null;
        _registrationUncertain = false;
        StatusInfo.Text = exact
            ? $"Сформировано {accepted.Files.Count} приказов, история записана в SQL Server."
            : "Запись подтверждена SQL Server, история обновлена. Не повторяйте эту операцию.";
        UpdateScopedControls();
        if (!exact)
            MessageBox.Show(this,
                "Запись подтверждена SQL, но точная запись не совпала с ожидаемой. Показана актуальная история; не повторяйте операцию.",
                "Приказы", MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }
}
