using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class AgreementCardView
{
    private bool _loadingLegal;
    private SqlServerAgreements.Values? _legalBaseline;
    private readonly Guid _pdfSession = Guid.NewGuid();
    private readonly OrderedWriteGate _pdfOrder = new();
    private SqlAgreementPdfRegisterCommand? _pendingPdf;
    private SqlWriteExecutionResult? _pendingPdfResult;

    private void ClearPendingPdf()
    {
        _pendingPdf = null;
        _pendingPdfResult = null;
    }

    private void InitializeLegal(SqlServerWorkspace.AgreementCardSnapshot snapshot)
    {
        _loadingLegal = true;
        try
        {
            LegalSelectorPanel.Visibility = LegalDetailsPanel.Visibility = LegalCompanySelector.Visibility = snapshot.LegalEnabled ? Visibility.Visible : Visibility.Collapsed;
            CompanyBox.Visibility = snapshot.LegalEnabled ? Visibility.Collapsed : Visibility.Visible;
            AgreementNumberBox.IsReadOnly = AgreementDateBox.IsReadOnly = !snapshot.LegalEnabled;
            LegalSelector.ItemsSource = snapshot.LegalCards;
            LegalSelector.SelectedValue = snapshot.SelectedLegal?.Id;
            LegalCompanySelector.ItemsSource = snapshot.LegalCompanies;
            var legal = snapshot.SelectedLegal;
            if (snapshot.LegalEnabled)
            {
                AgreementNumberBox.Text = legal?.Number ?? "";
                AgreementDateBox.Text = legal?.Date ?? "";
                LegalCompanySelector.SelectedValue = legal?.CompanyId;
                LegalPdfBox.Text = snapshot.SignedLegalPdf;
                LegalPdfBox.ToolTip = snapshot.SignedLegalFiles.Count > 1
                    ? $"Сохранено PDF: {snapshot.SignedLegalFiles.Count}. При открытии можно выбрать версию."
                    : snapshot.SignedLegalPdf;
                LegalSubjectBox.Text = legal?.Subject ?? "";
                LegalCustomerAddressBox.Text = legal?.CustomerAddress ?? "";
                LegalContractorFullBox.Text = legal?.ContractorFull ?? "";
                LegalContractorPostBox.Text = legal?.ContractorPosition ?? "";
                LegalContractorNameBox.Text = legal?.ContractorName ?? "";
                LegalWorksEndBox.Text = legal?.WorksEnd ?? "";
                AgreementText.Text = "Реквизиты и подписанты принадлежат выбранному договору. Название, адрес стройки, папка, тег и примечание общие для объекта.";
                _legalBaseline = ReadLegal(snapshot.Print);
            }
            else _legalBaseline = null;
        }
        finally { _loadingLegal = false; }
    }

    private SqlServerAgreements.Values? ReadLegal(SqlServerKsRequisites.Values print) =>
        _snapshot is { LegalEnabled: true, RequiresLegalSelection: false } snapshot ? new(snapshot.SelectedLegal?.Id ?? 0, _objectId,
            AgreementNumberBox.Text, AgreementDateBox.Text, LegalCompanySelector.SelectedValue is long id ? id : null,
            LegalSubjectBox.Text, LegalWorksEndBox.Text, LegalCustomerAddressBox.Text, LegalContractorFullBox.Text,
            LegalContractorPostBox.Text, LegalContractorNameBox.Text, print) : null;

    private bool LegalHasChanges(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        snapshot.LegalEnabled && ReadLegal(ReadPrint(snapshot.Print)) != _legalBaseline;

    private async void LegalSelector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingLegal || _saving || _loadingCard || _pendingPdf is not null || _ownedLegalCreatePending is not null || _ownedLegalCreateDraft ||
            LegalSelector.SelectedValue is not long id || id == _snapshot?.SelectedLegal?.Id) return;
        if (_scopedNonce is null && HasUnsavedChanges())
        {
            StatusText.Text = "Сначала сохраните текущие реквизиты.";
            _loadingLegal = true;
            LegalSelector.SelectedValue = _snapshot?.SelectedLegal?.Id;
            _loadingLegal = false;
            return;
        }
        Fields.IsEnabled = SaveButton.IsEnabled = false;
        await LoadCard(id);
    }

    private async void NewLegal_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null) { BeginOwnedLegalCreate(); return; }
        if (_saving || _loadingCard || _snapshot is null) return;
        if (HasUnsavedChanges()) { StatusText.Text = "Сначала сохраните текущие реквизиты."; return; }
        Fields.IsEnabled = SaveButton.IsEnabled = false;
        await LoadCard(0);
    }

    private async void LegalPdf_Add(object sender, RoutedEventArgs e)
    {
        if (_saving || _loadingCard || _pendingPdf is not null || _ownedLegalCreateDraft || _ownedLegalCreatePending is not null ||
            _snapshot is not { SelectedLegal: { } legal } snapshot)
        { StatusText.Text = "Сначала сохраните договор."; return; }
        if (_scopedNonce is not null && snapshot.ScopedPdfHistory is null) return;
        if (_scopedNonce is null && HasUnsavedChanges()) { StatusText.Text = "Сначала сохраните реквизиты и папку документов."; return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PDF (*.pdf)|*.pdf", Title = "Подписанный договор" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!IsLoaded || _saving || _loadingCard || _pendingPdf is not null || _ownedLegalCreatePending is not null ||
            _ownedLegalCreateDraft || !ReferenceEquals(snapshot, _snapshot) ||
            (_scopedNonce is null && HasUnsavedChanges())) return;
        var source = dialog.FileName;
        _saving = true; Fields.IsEnabled = SaveButton.IsEnabled = false;
        try
        {
            Action<SqlServerWorkspace.AgreementCardSnapshot>? verify = null;
            SqlAgreementPdfRegisterCommand.PdfReadback? shownPdf = null;
            if (_scopedNonce is { } nonce)
            {
                var history = snapshot.ScopedPdfHistory!;
                await Task.Run(() => SqlServerAgreementFiles.PublishOwnedSchema32(_connection, nonce,
                    history.Original, source, Guid.NewGuid(), _pdfSession, command =>
                        Dispatcher.InvokeAsync(() => SubmitPdfAsync(command)).Task.Unwrap().GetAwaiter().GetResult()));
                if (_pendingPdf is not { } pending || _pendingPdfResult is not { } result ||
                    !SqlWriteReceipt.IsConfirmed(_pdfSession, pending.Intent, result))
                    throw new InvalidOperationException("Нет подтверждённой квитанции PDF.");
                verify = fresh => { shownPdf = pending.AssessConfirmedReadback(fresh, result); };
            }
            else await Task.Run(() => SqlServerAgreementFiles.AddSignedPdf(_connection, legal.Id, source, snapshot.Revision));
            if (await LoadCard(legal.Id, verify))
            {
                var path = _pendingPdf?.Published.Path;
                if (_scopedNonce is not null) ClearPendingPdf();
                StatusText.Text = shownPdf is { } verdict && verdict != SqlAgreementPdfRegisterCommand.PdfReadback.Exact
                    ? ConfirmedPdfReadbackStatus(verdict, path!)
                    : "Добавлен новый PDF. Ранее добавленные файлы сохранены.";
            }
            else if (IsLoaded)
                StatusText.Text = "PDF зарегистрирован, но перечитывание карточки не удалось. " +
                    (_pendingPdf is not null ? "Повторите сверку записи PDF." : "Откройте её заново.");
        }
        catch (Exception error) when (_scopedNonce is not null && _pendingPdf is { } unresolved)
        {
            // FinishCopies may wrap an uncertain registration or a confirmed
            // write in a cleanup error. Preserve the exact pending owner and
            // direct the user to reconciliation, not a new registration.
            var confirmed = _pendingPdfResult is { } result &&
                SqlWriteReceipt.IsConfirmed(_pdfSession, unresolved.Intent, result);
            if (IsLoaded) StatusText.Text = (confirmed ? "Запись PDF подтверждена. " :
                "Исход записи PDF пока неизвестен. ") + error.Message +
                " Копия сохранена: " + unresolved.Published.Path + " Используйте «Сверить запись PDF…».";
        }
        catch (Exception error)
        {
            _snapshot = null;
            if (IsLoaded) StatusText.Text = error.Message + " Откройте карточку заново перед повтором.";
        }
        finally
        {
            _saving = false;
            UpdatePdfRecovery();
        }
    }

    // The filesystem worker invokes the Dispatcher asynchronously. The UI
    // owns pending state; the common FIFO still executes SQL off the UI thread.
    private async Task<SqlWriteExecutionResult> SubmitPdfAsync(SqlAgreementPdfRegisterCommand command)
    {
        var nonce = _scopedNonce ?? throw new InvalidOperationException("Нет допуска S-01.");
        if (!IsLoaded || !_saving || _pendingPdf is not null)
            return new(SqlWriteExecutionState.Rejected, errorType: "OwnerChanged");
        SqlWritePreparedCommand prepared;
        ContractCellSaveQueue queue;
        try
        {
            prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_pdfSession, command.Intent.ProtocolEpoch!.Value,
                c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connection, c))));
        }
        catch (Exception error)
        {
            return new(SqlWriteExecutionState.Rejected, errorType: error.GetType().Name);
        }
        _pendingPdf = command;
        ContractCellSaveQueue.Receipt ack;
        OrderedWriteGate.Ticket? reservation = null;
        try
        {
            reservation = _pdfOrder.Reserve();
            ack = await queue.EnqueueScoped(prepared, reservation);
        }
        catch
        {
            reservation?.DiscardIfUnused();
            if (reservation is null || !reservation.HasQueueAdmission)
            {
                ClearPendingPdf();
                return new(SqlWriteExecutionState.Rejected, errorType: "NotDispatched");
            }
            throw; // transferred: retain the pending file and reconcile, never replay
        }
        finally { await queue.SealScopedAndDrainAsync(); }
        var result = ack.ScopedResult;
        var queriedJournal = false;
        if (!ack.Saved && !ack.UnknownCommit && result is null)
            result = new(SqlWriteExecutionState.Rejected, errorType: "NotDispatched");
        else if (ack.UnknownCommit || result is null || result.State == SqlWriteExecutionState.Unconfirmed)
        {
            queriedJournal = true;
            result = await Task.Run(() => SqlWriteExecutor.ReconcileOwnedSchema32(_connection, nonce, command.Intent));
        }
        if (SqlWriteReceipt.IsConfirmed(_pdfSession, command.Intent, result))
            _pendingPdfResult = result; // keep exact receipt until readback
        else
        {
            switch (AttachmentFileRecovery.Disposition(result, queriedJournal))
            {
                case AttachmentFileRecovery.Result.BeforeCommitRejected:
                case AttachmentFileRecovery.Result.FencedKeepCopies:
                    ClearPendingPdf();
                    break;
                default:
                    // The file worker must not treat a failed journal query as
                    // a direct dispatch rejection; keep the pending command.
                    throw new InvalidOperationException("Исход записи PDF не подтверждён.");
            }
        }
        return result;
    }

    private void UpdatePdfRecovery()
    {
        if (!IsLoaded) return;
        RecoverPdfButton.Visibility = _pendingPdf is null ? Visibility.Collapsed : Visibility.Visible;
        RecoverPdfButton.IsEnabled = !_saving && _pendingPdf is not null;
    }

    private async void RecoverPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _loadingCard || _ownedLegalCreatePending is not null || _ownedLegalCreateDraft ||
            _scopedNonce is not { } nonce || _pendingPdf is not { } pending) return;
        _saving = true;
        UpdatePdfRecovery();
        try
        {
            var result = _pendingPdfResult ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(_connection, nonce, pending.Intent));
            var confirmed = SqlWriteReceipt.IsConfirmed(_pdfSession, pending.Intent, result);
            if (!confirmed && AttachmentFileRecovery.Disposition(result, queriedJournal: true) !=
                AttachmentFileRecovery.Result.FencedKeepCopies)
                throw new InvalidOperationException("Исход записи пока не подтверждён.");
            if (confirmed) _pendingPdfResult = result;
            else ClearPendingPdf(); // fenced; retain the published file
            var legalId = pending.Intent.Changes.Single().Target.Id;
            SqlAgreementPdfRegisterCommand.PdfReadback? shownPdf = null;
            Action<SqlServerWorkspace.AgreementCardSnapshot>? verify = confirmed
                ? fresh => { shownPdf = pending.AssessConfirmedReadback(fresh, result); } : null;
            var status = confirmed ? "Регистрация PDF подтверждена по журналу." :
                "Запись не выполнена. Копия сохранена: " + pending.Published.Path;
            if (await LoadCard(legalId, verify) && IsLoaded)
            {
                if (confirmed) ClearPendingPdf();
                StatusText.Text = shownPdf is { } verdict && verdict != SqlAgreementPdfRegisterCommand.PdfReadback.Exact
                    ? ConfirmedPdfReadbackStatus(verdict, pending.Published.Path) : status;
            }
            else if (IsLoaded)
                StatusText.Text = status + " Перечитывание карточки не удалось." +
                    (confirmed ? " Повторите сверку записи PDF." : "");
        }
        catch (Exception error)
        {
            if (IsLoaded) StatusText.Text = error.Message + " Копия сохранена: " + pending.Published.Path;
        }
        finally
        {
            _saving = false;
            UpdatePdfRecovery();
        }
    }

    private static string ConfirmedPdfReadbackStatus(SqlAgreementPdfRegisterCommand.PdfReadback verdict, string path) =>
        (verdict == SqlAgreementPdfRegisterCommand.PdfReadback.DifferentHistory
            ? "PDF подтверждён в прежней истории SQL. Показана текущая карточка."
            : "PDF подтверждён журналом, но текущий список отличается. Показана текущая карточка.") +
        " Повторная запись не выполнялась. Копия сохранена: " + path;

    private async void LegalPdf_Open(object sender, RoutedEventArgs e)
    {
        if (_saving || _loadingCard || _pendingPdf is not null || _snapshot is not { SelectedLegal: { } legal } snapshot ||
            snapshot.SignedLegalFiles.Count == 0) return;
        _saving = true;
        Fields.IsEnabled = SaveButton.IsEnabled = false;
        try
        {
            var selected = snapshot.SignedLegalFiles.Count == 1 ? snapshot.SignedLegalFiles[0]
                : AgreementPdfVersionDialog.Choose(Window.GetWindow(this), snapshot.SignedLegalFiles);
            if (selected is null || !IsLoaded || !ReferenceEquals(snapshot, _snapshot)) return;
            var path = _scopedNonce is { } nonce
                ? await SqlServerAgreementFiles.VerifySelectedOwnedSchema32Async(_connection, nonce,
                    snapshot.ScopedPdfHistory ?? throw new InvalidOperationException("Нет исходной истории PDF."), selected)
                : await Task.Run(() => SqlServerAgreementFiles.VerifySelected(_connection,
                    _objectId, legal.Id, selected, snapshot.Revision));
            if (IsLoaded && ReferenceEquals(snapshot, _snapshot))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) { if (IsLoaded) StatusText.Text = error.Message; }
        finally
        {
            _saving = false;
            if (IsLoaded && ReferenceEquals(snapshot, _snapshot))
            {
                Fields.IsEnabled = true;
                SaveButton.IsEnabled = _scopedNonce is null && !snapshot.RequiresLegalSelection;
            }
        }
    }

    private void LegalCompany_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingLegal || LegalCompanySelector.SelectedItem is not SqlServerAgreements.Company company) return;
        LegalContractorFullBox.Text = string.IsNullOrWhiteSpace(company.FullName) ? company.Name : company.FullName;
        LegalContractorPostBox.Text = company.Position;
        LegalContractorNameBox.Text = company.Signer;
    }
}
