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

    private bool CardSnapshotCurrent(long visit, SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        CardVisitCurrent(visit) && ReferenceEquals(snapshot, _snapshot);

    private void ClearPendingPdf()
    {
        _pendingPdf = null;
        _pendingPdfResult = null;
    }

    // Button availability is derived from the exact selected legal file
    // context, not from permission to edit unrelated card fields.
    private bool HasLegalPdfContext(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        snapshot is { LegalEnabled: true, RequiresLegalSelection: false, SelectedLegal: not null } &&
        (_scopedNonce is null
            ? Equals(LegalSelector.SelectedValue, snapshot.SelectedLegal?.Id)
            : snapshot.ScopedPdfHistory is not null && LegalSelectionCurrent(snapshot));

    private bool CanOpenLegalPdf(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        HasLegalPdfContext(snapshot) && snapshot.SignedLegalFiles.Count != 0;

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
            AddLegalPdfButton.IsEnabled = HasLegalPdfContext(snapshot);
            OpenLegalPdfButton.IsEnabled = CanOpenLegalPdf(snapshot);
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
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit) || _snapshot is null || _loadingLegal || _saving || _loadingCard || _pendingPdf is not null || _ownedLegalCreatePending is not null || _ownedLegalCreateDraft ||
            LegalSelector.SelectedValue is not long id || id == _snapshot?.SelectedLegal?.Id) return;
        if (_scopedNonce is null && HasUnsavedChanges() || _snapshot is { } shown && HasUnsavedOwnedSubject(shown))
        {
            StatusText.Text = "Сначала сохраните текущие реквизиты.";
            _loadingLegal = true;
            LegalSelector.SelectedValue = _snapshot?.SelectedLegal?.Id;
            _loadingLegal = false;
            return;
        }
        if (CardVisitCurrent(visit)) await LoadCard(id);
    }

    private async void NewLegal_Click(object sender, RoutedEventArgs e)
    {
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit)) return;
        if (_scopedNonce is not null) { BeginOwnedLegalCreate(); return; }
        if (_saving || _loadingCard || _snapshot is null) return;
        if (HasUnsavedChanges()) { StatusText.Text = "Сначала сохраните текущие реквизиты."; return; }
        if (CardVisitCurrent(visit)) await LoadCard(0);
    }

    private bool HasUnsavedOwnedSubject(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        HasOtherOwnedCardChanges(snapshot) || HasUnsavedOwnedDate(snapshot);

    private bool HasOtherOwnedCardChanges(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        _scopedNonce is not null && (snapshot.OwnedSubjectBasis is { } basis &&
        !StringComparer.Ordinal.Equals(LegalSubjectBox.Text,basis.Subject) ||
        snapshot.OwnedAddressBasis is { } address && !StringComparer.Ordinal.Equals(LegalCustomerAddressBox.Text,address.Subject) ||
        ChangedSignerEditors(snapshot).Length!=0 || CompanyChanged(snapshot));

    private async void LegalPdf_Add(object sender, RoutedEventArgs e)
    {
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit)) return;
        if (_saving || _loadingCard || _pendingPdf is not null || _ownedLegalCreateDraft || _ownedLegalCreatePending is not null ||
            _snapshot is not { SelectedLegal: { } legal } snapshot)
        { StatusText.Text = "Сначала сохраните договор."; return; }
        if (!HasLegalPdfContext(snapshot)) return;
        if (_scopedNonce is null && HasUnsavedChanges() || HasUnsavedOwnedSubject(snapshot))
        { StatusText.Text = "Сначала сохраните реквизиты и папку документов."; return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PDF (*.pdf)|*.pdf", Title = "Подписанный договор" };
        IsolatedFileDialogPolicy.Apply(dialog);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!CardSnapshotCurrent(visit, snapshot) || _saving || _loadingCard || _pendingPdf is not null || _ownedLegalCreatePending is not null ||
            _ownedLegalCreateDraft || !HasLegalPdfContext(snapshot) ||
            (_scopedNonce is null && HasUnsavedChanges()) || HasUnsavedOwnedSubject(snapshot)) return;
        var source = dialog.FileName;
        if(_ownedDateRead is not null) CancelOwnedDateRead();
        _saving = true;
        try
        {
            Fields.IsEnabled = SaveButton.IsEnabled = false;
            if (!CardSnapshotCurrent(visit, snapshot) || !HasLegalPdfContext(snapshot)) return;
            Action<SqlServerWorkspace.AgreementCardSnapshot>? verify = null;
            SqlAgreementPdfRegisterCommand.PdfReadback? shownPdf = null;
            SqlAgreementPdfRegisterCommand? ownedPdf = null;
            if (_scopedNonce is { } nonce)
            {
                var history = snapshot.ScopedPdfHistory!;
                await Task.Run(() => SqlServerAgreementFiles.PublishOwnedSchema32(_connection, nonce,
                    history.Original, source, Guid.NewGuid(), _pdfSession, command =>
                        Dispatcher.InvokeAsync(() => SubmitPdfAsync(command, visit, snapshot)).Task.Unwrap().GetAwaiter().GetResult()));
                if (_pendingPdf is not { } pending || _pendingPdfResult is not { } result ||
                    !SqlWriteReceipt.IsConfirmed(_pdfSession, pending.Intent, result))
                    throw new InvalidOperationException("Нет подтверждённой квитанции PDF.");
                ownedPdf = pending;
                verify = fresh => { shownPdf = pending.AssessConfirmedReadback(fresh, result); };
            }
            else await Task.Run(() => SqlServerAgreementFiles.AddSignedPdf(_connection, legal.Id, source, snapshot.Revision));
            // A confirmed receipt remains pending if the initiating visit is gone.
            if (!CardVisitCurrent(visit)) return;
            if (await LoadCard(legal.Id, verify) && CardVisitCurrent(visit))
            {
                if (ownedPdf is not null && !CompletePdfReadback(visit, ownedPdf)) return;
                var path = ownedPdf?.Published.Path;
                StatusText.Text = shownPdf is { } verdict && verdict != SqlAgreementPdfRegisterCommand.PdfReadback.Exact
                    ? ConfirmedPdfReadbackStatus(verdict, path!)
                    : "Добавлен новый PDF. Ранее добавленные файлы сохранены.";
            }
            else if (CardVisitCurrent(visit))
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
            if (CardVisitCurrent(visit)) StatusText.Text = (confirmed ? "Запись PDF подтверждена. " :
                "Исход записи PDF пока неизвестен. ") + error.Message +
                " Копия сохранена: " + unresolved.Published.Path + " Используйте «Сверить запись PDF…».";
        }
        catch (Exception error)
        {
            if (CardSnapshotCurrent(visit, snapshot)) _snapshot = null;
            if (CardVisitCurrent(visit)) StatusText.Text = error.Message + " Откройте карточку заново перед повтором.";
        }
        finally
        {
            _saving = false;
            UpdatePdfRecovery();
        }
    }

    // The filesystem worker invokes the Dispatcher asynchronously. The UI
    // owns pending state; the common FIFO still executes SQL off the UI thread.
    private async Task<SqlWriteExecutionResult> SubmitPdfAsync(SqlAgreementPdfRegisterCommand command, long visit,
        SqlServerWorkspace.AgreementCardSnapshot snapshot)
    {
        var nonce = _scopedNonce ?? throw new InvalidOperationException("Нет допуска S-01.");
        if (!CardSnapshotCurrent(visit, snapshot) || !HasLegalPdfContext(snapshot) || !_saving || _pendingPdf is not null)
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
        var queriedJournal = ack.RequiresScopedReconciliation(_pdfSession, command.Intent);
        if (!queriedJournal && !ack.Saved && result is null)
            result = new(SqlWriteExecutionState.Rejected, errorType: "NotDispatched");
        else if (queriedJournal)
        {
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
        var visit = _cardVisit;
        var pending = _pendingPdf;
        PaintAddressUndo();
        bool Current() => CardVisitCurrent(visit) && ReferenceEquals(_pendingPdf, pending);
        if (!Current()) return;
        if (pending is not null)
        {
            // Re-entry after interrupted subject-control painting must still
            // show the pending-write policy and never issue a retry.
            LegalSubjectBox.IsReadOnly = true;
            if (!Current()) return;
            LegalCustomerAddressBox.IsReadOnly = true;
            if (!Current()) return;
            AgreementDateBox.IsReadOnly = true;
            if (!Current()) return;
            if (!PaintSignerEditors(null,Current)) return;
            if (!Current()) return;
            SaveButton.IsEnabled = false;
            if (!Current()) return;
        }
        RecoverPdfButton.Visibility = pending is null ? Visibility.Collapsed : Visibility.Visible;
        if (!Current()) return;
        RecoverPdfButton.IsEnabled = !_saving && _pendingPdf is not null;
    }

    private async void RecoverPdf_Click(object sender, RoutedEventArgs e)
    {
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit) || _saving || _loadingCard || _ownedLegalCreatePending is not null || _ownedLegalCreateDraft ||
            _scopedNonce is not { } nonce || _pendingPdf is not { } pending) return;
        _saving = true;
        try
        {
            UpdatePdfRecovery();
            if (!CardVisitCurrent(visit)) return;
            var result = _pendingPdfResult ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(_connection, nonce, pending.Intent));
            // A superseded card visit or a replaced pending command must not
            // consume or release this recovery result.
            if (!CardVisitCurrent(visit) || !ReferenceEquals(_pendingPdf, pending)) return;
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
            if (!CardVisitCurrent(visit)) return;
            if (await LoadCard(legalId, verify) && CardVisitCurrent(visit))
            {
                if (confirmed && !CompletePdfReadback(visit, pending)) return;
                StatusText.Text = shownPdf is { } verdict && verdict != SqlAgreementPdfRegisterCommand.PdfReadback.Exact
                    ? ConfirmedPdfReadbackStatus(verdict, pending.Published.Path) : status;
            }
            else if (CardVisitCurrent(visit))
                StatusText.Text = status + " Перечитывание карточки не удалось." +
                    (confirmed ? " Повторите сверку записи PDF." : "");
        }
        catch (Exception error)
        {
            if (CardVisitCurrent(visit)) StatusText.Text = error.Message + " Копия сохранена: " + pending.Published.Path;
        }
        finally
        {
            _saving = false;
            UpdatePdfRecovery();
        }
    }

    private bool CompletePdfReadback(long visit, SqlAgreementPdfRegisterCommand pending)
    {
        if (_snapshot is not { } snapshot) return false;
        bool Current() => CardSnapshotCurrent(visit, snapshot) && IsAcceptedPdfReadback(snapshot, pending);
        if (!Current()) return false;
        // LoadCard keeps the subject readonly while the receipt is retained.
        // Reapply its normal policy only for this accepted card, then retire.
        LegalSubjectBox.IsReadOnly = !CanEditOwnedSubject(snapshot, pending);
        if (!Current()) return false;
        LegalCustomerAddressBox.IsReadOnly = !CanEditOwnedAddress(snapshot,pending);
        if (!Current()) return false;
        if (!PaintSignerEditors(snapshot,Current,pending)) return false;
        if (!Current()) return false;
        SaveButton.IsEnabled = CanSaveCard(snapshot, pending);
        if (!Current()) return false;
        ClearPendingPdf();
        return true;
    }

    private bool IsAcceptedPdfReadback(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlAgreementPdfRegisterCommand pending) =>
        ReferenceEquals(_pendingPdf, pending) && _pendingPdfResult is { } result &&
        SqlWriteReceipt.IsConfirmed(_pdfSession, pending.Intent, result) &&
        snapshot.ScopedCursor is { IsPartial: false } cursor && ReferenceEquals(cursor, _lastPublishedCardCursor) &&
        snapshot.SelectedLegal is { } legal && Equals(LegalSelector.SelectedValue, legal.Id) &&
        legal.Id == pending.Intent.Changes.Single().Target.Id;

    private static string ConfirmedPdfReadbackStatus(SqlAgreementPdfRegisterCommand.PdfReadback verdict, string path) =>
        (verdict == SqlAgreementPdfRegisterCommand.PdfReadback.DifferentHistory
            ? "PDF подтверждён в прежней истории SQL. Показана текущая карточка."
            : verdict == SqlAgreementPdfRegisterCommand.PdfReadback.PhysicalIdentityUnproven
                ? "PDF подтверждён журналом, но исходная строка файла не подтверждена. Показана текущая карточка."
                : "PDF подтверждён журналом, но текущий список отличается. Показана текущая карточка.") +
        " Повторная запись не выполнялась. Копия сохранена: " + path;

    private async void LegalPdf_Open(object sender, RoutedEventArgs e)
    {
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit) || _saving || _loadingCard || _pendingPdf is not null || _snapshot is not { SelectedLegal: { } legal } snapshot ||
            !CanOpenLegalPdf(snapshot)) return;
        // A loaded modal does not prove its scoped shell still owns this legal
        // selection. Recheck the same accepted floor before reads and shell launch.
        bool Current() => CardSnapshotCurrent(visit, snapshot) && CanOpenLegalPdf(snapshot);
        _saving = true;
        try
        {
            Fields.IsEnabled = SaveButton.IsEnabled = false;
            if (!Current()) return;
            var selected = snapshot.SignedLegalFiles.Count == 1 ? snapshot.SignedLegalFiles[0]
                : AgreementPdfVersionDialog.Choose(Window.GetWindow(this), snapshot.SignedLegalFiles);
            if (selected is null || !Current()) return;
            var path = _scopedNonce is { } nonce
                ? await SqlServerAgreementFiles.VerifySelectedOwnedSchema32Async(_connection, nonce,
                    snapshot.ScopedPdfHistory ?? throw new InvalidOperationException("Нет исходной истории PDF."), selected)
                : await Task.Run(() => SqlServerAgreementFiles.VerifySelected(_connection,
                    _objectId, legal.Id, selected, snapshot.Revision));
            if (Current())
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) { if (Current()) StatusText.Text = error.Message; }
        finally
        {
            try
            {
                if (Current())
                {
                    Fields.IsEnabled = true;
                    if (Current())
                        SaveButton.IsEnabled = CanSaveCard(snapshot);
                    if (!Current() && CardSnapshotCurrent(visit, snapshot))
                        Fields.IsEnabled = SaveButton.IsEnabled = false;
                }
            }
            finally { _saving = false; }
        }
    }

    private void LegalCompany_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingLegal || _loadingCard || _saving) return;
        var basis = _snapshot?.OwnedCompany;
        if (!LegacyCardCurrent() && (_snapshot is not { } current || !CanEditCompany(current))) return;
        var fields = _scopedNonce is not null && !CompanyChanged(_snapshot!) ? basis?.Value :
            LegalCompanySelector.SelectedItem is SqlServerAgreements.Company company
                ? SqlAgreementCompanyCommand.Contractor.From(company) : null;
        if (fields is null) return;
        LegalContractorFullBox.Text = fields.Full ?? "";
        LegalContractorPostBox.Text = fields.Post ?? "";
        LegalContractorNameBox.Text = fields.Name ?? "";
        PaintAddressUndo();
    }
}
