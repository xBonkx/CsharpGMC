using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using ContractHeaderCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedContractHeaderOpening;
    private Action? _ownedDocumentActionAfterRead;
    private (string Connection, string Nonce, Guid Session, long Id, string Name, string Note, long? CompanyId, string? VatText, long? BasisCompany, long BasisVatBits, string? DateText, string? BasisDate, string? NumberText, string? BasisNumber, ContractHeaderCommand.ApplicationCard? Card, string? BasisName, string? BasisNote, string? Form)? _scopedContractHeaderDraft;

    // The properties belong to the document header, not to an active
    // estimate-grid editor. An ordinary KP keeps that header over its
    // financial tabs; the visible panel owns this specific modal visit.
    private FrameworkElement? ScopedContractHeaderPanel() => _visibleEstimateMode switch
    {
        "estimate" => EstimateTablePanel,
        "materials" when _doc.Kind == "kp" => MaterialsPanel,
        "summary" when _doc.Kind == "kp" => SummaryPanel,
        "totals" when _doc.Kind == "kp" => TotalsPanel,
        _ => null
    };

    private static bool IsLinkedApplicationHeader(DocRow doc) => doc is
        { IsStage: false, StageRest: false, LegalIdentity: { ActiveCard: true, AgreementId: > 0 } } &&
        (doc is { Kind: "main", BaseContractId: null } || doc.Kind == "dop");

    internal static bool IsOwnedContractHeaderDocument(DocRow doc) =>
        !doc.Locked && !doc.IsKpArchived &&
        (doc is { Kind: "kp" or "dop", IsStage: false, StageRest: false,
            BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" } } || IsLinkedApplicationHeader(doc));

    private bool ScopedContractHeaderAdmitted => IsOwnedContractHeaderDocument(_doc) &&
        _scopedFeedKinds?.Contains(ContractHeaderCommand.FixtureKind) == true;

    private bool ScopedContractHeaderLifecycleCurrent(EstimateDocument snapshot) =>
        !_detached && IsLoaded && IsVisible && IsEnabled &&
        _scopedReadNonce is not null && !snapshot.Locked &&
        _scopedCursor is { IsPartial: false } cursor && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
        ScopedContractHeaderAdmitted &&
        DocumentHeaderLayout.IsVisible && ScopedContractHeaderPanel() is { IsVisible: true } &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this);

    // A read-only preparation of the hidden Materials tab does not edit the header.
    // Foreground loads, write/readback and recovery barriers still apply.
    private bool ScopedContractHeaderCurrent(EstimateDocument snapshot) =>
        ScopedContractHeaderLifecycleCurrent(snapshot) && ScopedEstimateReady(snapshot) &&
        IsSettledForRead(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery;

    private string ScopedHeaderUnavailableReason()
    {
        if (_estimate?.Locked == true) return "Документ подписан. Изменять реквизиты нельзя.";
        if (!IsLinkedApplicationHeader(_doc) && _doc is { Kind: "main" or "dop", LegalIdentity.AgreementId: > 0 })
            return "Реквизиты приложения к договору пока не редактируются в S-01.";
        if (_scopedFeedKinds is { } kinds && !kinds.Contains(ContractHeaderCommand.FixtureKind))
            return "На этом подключении S-01 не разрешено изменение свойств документа.";
        return !IsLinkedApplicationHeader(_doc) && _doc is not { Kind: "kp" or "dop", IsStage: false, StageRest: false, IsKpArchived: false,
            BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" } }
            ? "Здесь можно изменить реквизиты самостоятельного КП или несвязанного ДС."
            : "Смета ещё не готова к изменению реквизитов. Завершите ввод и дождитесь сверки.";
    }

    private void ShowScopedHeaderIssue(string reason)
    {
        if (_detached || !IsVisible || Window.GetWindow(this) is not MainWindow main ||
            !main.IsCurrentEstimatePage(_contractId, _objectId, this)) return;
        SetStatus(reason, true);
        MessageBox.Show(main, reason, "Реквизиты документа", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private bool CanStartScopedContractHeader(EstimateDocument snapshot) =>
        !_scopedContractHeaderOpening && ScopedContractHeaderCurrent(snapshot);

    // A tree popup may belong to a row other than the document open in this editor.
    internal Func<Task>? CaptureTreeHeaderEdit(DocRow target, string connection, string nonce,
        Func<SqlWriteFeedCursor?> shellFloor, Func<bool>? editOwner = null)
    {
        if (_estimate is not { } snapshot || HeaderOnly(target) != HeaderOnly(_doc)) return null;
        var document = _doc;
        var visit = _scopedEstimateVisit;
        var panel = ScopedContractHeaderPanel();
        bool TreeTargetCurrent() => _sqlConnectionString == connection && _scopedReadNonce == nonce &&
            ReferenceEquals(document, _doc) && ReferenceEquals(snapshot, _estimate) && visit == _scopedEstimateVisit &&
            ReferenceEquals(panel, ScopedContractHeaderPanel()) && shellFloor() is { IsPartial: false } floor &&
            _scopedFeedCursor?.IsCompletedContinuationOf(floor) == true && CanStartScopedContractHeader(snapshot);
        if (!TreeTargetCurrent()) return null;
        return () => TreeTargetCurrent() ? EditScopedContractHeaderAsync(snapshot, editOwner) : Task.CompletedTask;
    }

    internal void RequestAgreementHeaderEdit(DocRow target, string connection, string nonce,
        SqlWriteFeedCursor shown, Func<SqlWriteFeedCursor?> shellFloor)
    {
        if (IsLinkedApplicationHeader(target))
            RequestOwnedHeaderEdit(target, connection, nonce, shown, shellFloor);
    }

    internal void RequestOwnedHeaderEdit(DocRow target, string connection, string nonce,
        SqlWriteFeedCursor shown, Func<SqlWriteFeedCursor?> shellFloor, Func<bool>? editOwner = null)
    {
        RunAfterOwnedEstimateRead(target, connection, nonce, async () =>
        {
            if (editOwner?.Invoke() == false) return;
            var edit = CaptureTreeHeaderEdit(target, connection, nonce,
                () => shellFloor() is { } live && _scopedFeedCursor?.IsCompletedContinuationOf(shown) == true ? live : null,
                editOwner);
            if (edit is not null) await edit();
            else ShowScopedHeaderIssue(ScopedHeaderUnavailableReason());
        });
    }

    internal void RunAfterOwnedEstimateRead(DocRow target, string connection, string nonce, Func<Task> action,
        bool showEstimateTab = true)
    {
        if (!MatchesDocumentMetadata(target)) return;
        var originalMode = _visibleEstimateMode;
        var originalWorkspace = _activeContractWorkspace;
        // A newly attached editor may still be loading. Do not start a second SQL read.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_detached || !IsLoaded || !IsVisible || _sqlConnectionString != connection ||
                _scopedReadNonce != nonce || !MatchesDocumentMetadata(target) ||
                originalMode != _visibleEstimateMode || originalWorkspace != _activeContractWorkspace ||
                Window.GetWindow(this) is not MainWindow main || !main.IsCurrentEstimatePage(target.Id, target.ObjectId, this))
                return;
            if (showEstimateTab) ContractEstimateTab.IsChecked = true;
            var visit = _scopedEstimateVisit;
            var mode = _visibleEstimateMode;
            var workspace = _activeContractWorkspace;
            async void OpenWhenRead()
            {
                if (visit != _scopedEstimateVisit || mode != _visibleEstimateMode || workspace != _activeContractWorkspace ||
                    !main.IsCurrentEstimatePage(target.Id, target.ObjectId, this)) return;
                await action();
            }
            if (_reloadCancellation is not null) _ownedDocumentActionAfterRead = OpenWhenRead;
            else OpenWhenRead();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private async Task EditScopedContractHeaderAsync(EstimateDocument snapshot, Func<bool>? editOwner = null)
    {
        if (_scopedContractHeaderOpening || editOwner?.Invoke() == false) return;
        if (!CanStartScopedContractHeader(snapshot) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } cursor || ScopedContractHeaderPanel() is not { IsVisible: true } ownerPanel ||
            Window.GetWindow(this) is not MainWindow main)
        {
            ShowScopedHeaderIssue(ScopedHeaderUnavailableReason());
            return;
        }
        var document = _doc;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var id = _contractId;
        var objectId = _objectId;
        var visit = _scopedEstimateVisit;
        using var cancellation = new CancellationTokenSource();
        void LostPage(object sender, RoutedEventArgs e) => cancellation.Cancel();
        void LostEstimate(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) cancellation.Cancel();
        }
        // The common submit may run synchronous UI callbacks before FIFO reserve.
        // Recheck identity there, not the idle gates (our write is already counted).
        bool OwnerBeforeAdmission() => editOwner?.Invoke() != false && !cancellation.IsCancellationRequested &&
            ReferenceEquals(document, _doc) && ReferenceEquals(snapshot, _estimate) &&
            ReferenceEquals(main, Window.GetWindow(this)) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(ownerPanel, ScopedContractHeaderPanel()) &&
            _contractId == id && _objectId == objectId && visit == _scopedEstimateVisit &&
            _sqlConnectionString == connection && _scopedReadNonce == nonce && _scopedSession == session &&
            ScopedContractHeaderLifecycleCurrent(snapshot);
        bool Current() => OwnerBeforeAdmission() && ScopedContractHeaderCurrent(snapshot);
        _scopedContractHeaderOpening = true;
        Unloaded += LostPage;
        ownerPanel.IsVisibleChanged += LostEstimate;
        try
        {
            var recovery = SqlFeedSnapshot.RequireRecoveryBasis(cursor, _scopedFeedCursor) ?? cursor;
            var basis = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: recovery);
                if (checkpoint.Cursor.IsPartial || !checkpoint.EnabledKinds.Contains(ContractHeaderCommand.FixtureKind) ||
                    !checkpoint.Cursor.IsCompletedContinuationOf(recovery))
                    throw new SqlWriteDependencyException("Реквизиты КП не допущены.");
                var fresh = Workspace.ReadDocumentMetadata(conn, id, ct, tx);
                if (fresh is null || HeaderOnly(fresh) != HeaderOnly(document))
                    throw new SqlWriteDependencyException("КП изменилось. Обновите вкладку и повторите.");
                return ContractHeaderCommand.ReadInSnapshot(conn, tx, id, document.ObjectId, checkpoint.Cursor.ProtocolEpoch, ct, includeCompanies: true, includeNumberAdmission: true,
                    expectedAgreementId: IsLinkedApplicationHeader(document) ? document.LegalIdentity!.AgreementId : null);
            }, cancellation.Token);
            if (!Current())
            {
                if (!cancellation.IsCancellationRequested && editOwner?.Invoke() != false)
                    ShowScopedHeaderIssue(ScopedHeaderUnavailableReason());
                return;
            }
            var info = basis.Row.Display;
            var companies = basis.Companies?.Select(company => company.Display).ToList() ?? [];
            if (info.CompanyId is long existing && companies.All(company => company.Id != existing))
                companies.Add(new(existing, snapshot.Company, (decimal)info.VatRate));
            IReadOnlyList<ObjectTag> tags = basis.FormOptions?.Select(tag =>
                new ObjectTag(tag.Key, tag.Key == "" ? "— обычный" : tag.Name ?? tag.Key)).ToArray()
                ?? (info.Form.Length == 0 ? [] : [new(info.Form, info.Form)]);
            var dialog = new ContractDialog(snapshot.ObjectName, info, companies, tags, [], false) { Owner = main };
            var linkedApplication = basis.Card is not null;
            var historicalDs = info.Kind == "dop" && !linkedApplication;
            if (linkedApplication && info.Kind == "dop" && basis.FormOptions is not { Count: > 1 })
            {
                ShowScopedHeaderIssue("Для смены формы ДС нужен подтверждённый комплект и доступный справочник форм.");
                return;
            }
            dialog.CaptionText.Text = historicalDs ? "Организация и НДС ДС" : "Реквизиты КП";
            if (linkedApplication)
            {
                dialog.CaptionText.Text = info.Kind == "dop" ? "Форма ДС" : "Реквизиты приложения";
                if (info.Kind == "dop")
                {
                    dialog.BaseCombo.IsEnabled = false;
                    dialog.NameBox.IsReadOnly = dialog.NoteBox.IsReadOnly = true;
                }
                dialog.DateBox.IsReadOnly = dialog.VatBox.IsReadOnly = true;
                dialog.CompanyCombo.IsEnabled = false;
                dialog.VatHint.Text = "Номер, дата, организация и НДС здесь не изменяются.";
            }
            if (historicalDs)
            {
                dialog.BaseCombo.IsEnabled = false;
                dialog.NameBox.IsReadOnly = dialog.NoteBox.IsReadOnly = dialog.DateBox.IsReadOnly = true;
            }
            // Do not turn a name/note edit of an existing unassigned KP into
            // an implicit assignment by the dialog's new-document default.
            if (info.CompanyId is null) dialog.CompanyCombo.SelectedIndex = 0;
            dialog.KindCombo.IsEnabled = false;
            dialog.TagCombo.IsEnabled = basis.FormOptions is { Count: > 1 };
            dialog.TagCombo.ToolTip = dialog.TagCombo.IsEnabled
                ? "Сохраняйте изменение формы отдельно от других реквизитов." : null;
            dialog.NumberBox.IsReadOnly = !basis.NumberEligible;
            if (!basis.NumberEligible && !linkedApplication) dialog.NumberBox.ToolTip = "Номер нельзя изменить: для этого КП не подтверждено безопасное перенумерование.";
            var initialVatText = dialog.VatBox.Text;
            var initialVatValue = dialog.VatValue();
            dialog.CompanyCombo.SelectionChanged += (_, _) =>
            {
                var sameCompany = dialog.SelectedCompanyId == info.CompanyId;
                dialog.VatBox.IsReadOnly = !historicalDs && !sameCompany;
                if (sameCompany) dialog.VatBox.Text = initialVatText;
            };
            if (_scopedContractHeaderDraft is { } draft && draft.Connection == connection &&
                draft.Nonce == nonce && draft.Session == session && draft.Id == id && draft.Card == basis.Card &&
                (!linkedApplication || (draft.BasisName == basis.Row.Name && draft.BasisNote == basis.Row.Note)))
            {
                dialog.NameBox.Text = draft.Name;
                dialog.NoteBox.Text = draft.Note;
                if (draft.DateText is { } dateText)
                {
                    if (StringComparer.Ordinal.Equals(draft.BasisDate, basis.Identity.NativeDate))
                        dialog.DateBox.Text = dateText;
                    else
                        dialog.DateBox.ToolTip = $"Дата изменилась. Дата из черновика: «{dateText}». Проверьте и введите нужную дату.";
                }
                if (draft.NumberText is { } numberText)
                {
                    if (basis.NumberEligible && StringComparer.Ordinal.Equals(draft.BasisNumber, basis.Identity.NativeNumber))
                        dialog.NumberBox.Text = numberText;
                    else
                        dialog.NumberBox.ToolTip = $"Номер из черновика: «{numberText}». Сверьте номер и связанность документа.";
                }
                if (draft.Form is { } form)
                    dialog.TagCombo.ToolTip = $"Форма из черновика: «{form}». Сверьте справочник и выберите форму заново.";
                if (draft.VatText is { } vatText)
                {
                    if (draft.BasisCompany != info.CompanyId || draft.BasisVatBits != BitConverter.DoubleToInt64Bits(info.VatRate))
                        dialog.VatHint.Text = $"Организация или НДС изменились. НДС из черновика: {vatText}. Проверьте и введите нужную ставку.";
                    else if (!dialog.RestoreScopedCompanyDraft(draft.CompanyId, vatText))
                        dialog.VatHint.Text = "Организация из черновика больше недоступна. Выберите организацию заново.";
                }
            }
            if (editOwner?.Invoke() == false || dialog.ShowDialog() != true || dialog.Result is not { } value) return;
            var changedDate = !StringComparer.Ordinal.Equals(value.Date, info.Date.Trim());
            var changedNumber = basis.NumberEligible && !StringComparer.Ordinal.Equals(value.Number, info.Number.Trim());
            var changedCompany = value.CompanyId != info.CompanyId;
            var changedVat = value.VatRate != initialVatValue;
            var changedForm = dialog.TagCombo.IsEnabled && value.Form != info.Form;
            // Do not write the rounded display of an untouched native FLOAT, including a name/note retry.
            var submittedVat = changedCompany || changedVat ? value.VatRate : null;
            _scopedContractHeaderDraft = (connection, nonce, session, id, value.Name, value.Note, value.CompanyId,
                changedCompany || changedVat ? dialog.VatBox.Text : null, info.CompanyId, BitConverter.DoubleToInt64Bits(info.VatRate),
                changedDate ? dialog.DateBox.Text : null, basis.Identity.NativeDate,
                changedNumber ? dialog.NumberBox.Text : null, basis.Identity.NativeNumber, basis.Card, basis.Row.Name, basis.Row.Note,
                changedForm ? value.Form : null);
            if (!Current()) throw new SqlWriteDependencyException("Вкладка изменилась. Введённые реквизиты оставлены в черновике.");
            async Task Save(Action<PendingCellOutcome>? outcome)
            {
                if (!Current()) throw new SqlWriteDependencyException("Вкладка изменилась. Введённые реквизиты оставлены в черновике.");
                var prepared = await Task.Run(() =>
                {
                    var command = linkedApplication
                        ? ContractHeaderCommand.Create(nonce, basis, new ContractProperties(Kind: info.Kind, Number: info.Number, Date: info.Date,
                            CompanyId: info.CompanyId, BaseContractId: info.BaseContractId, Form: changedForm ? value.Form : info.Form,
                            Name: info.Kind == "dop" ? info.Name : value.Name, Note: info.Kind == "dop" ? info.Note : value.Note)
                            { AgreementId = basis.Card!.Id, AnnexNumber = basis.Identity.AnnexNumber }, Guid.NewGuid(), session)
                        : ContractHeaderCommand.Create(nonce, basis, new(Kind: info.Kind, Number: changedNumber ? value.Number : info.Number, Date: value.Date,
                        Name: value.Name, CompanyId: value.CompanyId, VatRate: submittedVat,
                        Note: value.Note, Form: changedForm ? value.Form : info.Form), Guid.NewGuid(), session);
                    return command is null ? null : SqlWriteExecutor.Prepare(command.Intent, command);
                }, cancellation.Token);
                if (!Current()) throw new SqlWriteDependencyException("Вкладка изменилась. Введённые реквизиты оставлены в черновике.");
                if (prepared is null) { _scopedContractHeaderDraft = null; return; }
                await SubmitScopedEstimateAsync(prepared,
                    linkedApplication ? "Реквизиты документа" : historicalDs ? "Организация и НДС ДС" : "Реквизиты КП", "header", value.Name,
                    ownerBeforeAdmission: OwnerBeforeAdmission, cellOutcome: outcome);
            }
            // NumberEligible is already the native proof of no incoming stages,
            // supplements or acts. Leave other header combinations on the unchanged route.
            if (!linkedApplication && basis.NumberEligible && document.Kind == "kp" &&
                !changedDate && !changedNumber && !changedCompany && !changedVat && !changedForm &&
                value.Note == info.Note && value.Name.Length <= 255 &&
                !StringComparer.Ordinal.Equals(basis.Row.Name, SqlServerWorkspace.ResolveOrdinaryContractName(basis.Row.Name, value.Name)))
                await PreviewKpNameAsync(snapshot, document, value.Name, Save);
            else
                await Save(null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { if (!cancellation.IsCancellationRequested && editOwner?.Invoke() != false) ShowScopedHeaderIssue(ex.Message); }
        finally
        {
            Unloaded -= LostPage;
            ownerPanel.IsVisibleChanged -= LostEstimate;
            _scopedContractHeaderOpening = false;
        }
    }

    private void OpenScopedKpPhase(Button button, EstimateDocument snapshot)
    {
        if (_scopedContractHeaderOpening) return;
        // A phase is a header field, not a document transfer. The shared
        // header guard already fences foreground operations and recovery.
        if (!CanStartScopedContractHeader(snapshot) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } cursor || ScopedContractHeaderPanel() is not { } panel ||
            Window.GetWindow(this) is not MainWindow main)
        {
            SetStatus("Изменение этапа подготовки недоступно: проверьте, что КП открыто, не подписано и данные обновлены.", true);
            return;
        }

        var document = _doc;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var costVisits = (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit);
        var id = _contractId;
        bool OwnerBeforeAdmission() => document.Kind == "kp" && ReferenceEquals(document, _doc) &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(main, Window.GetWindow(this)) && _contractId == id &&
            _scopedEstimateVisit == visit && ReferenceEquals(panel, ScopedContractHeaderPanel()) &&
            costVisits == (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit) && _sqlConnectionString == connection &&
            _scopedReadNonce == nonce && _scopedSession == session && button.IsVisible &&
            ScopedContractHeaderLifecycleCurrent(snapshot);
        bool Current() => OwnerBeforeAdmission() && ScopedContractHeaderCurrent(snapshot);

        OpenKpPhaseMenu(button, snapshot.KpPhase, phase => !Current() ? Task.CompletedTask : PreviewKpPhaseAsync(snapshot, phase, async () =>
        {
            if (_scopedContractHeaderOpening) return;
            _scopedContractHeaderOpening = true;
            try
            {
                var floor = SqlFeedSnapshot.RequireRecoveryBasis(cursor, _scopedFeedCursor) ?? cursor;
                await RunScopedPalettePreparationAsync(() =>
                {
                    var basis = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection, nonce, (conn, tx, token) =>
                    {
                        var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token, displayed: floor);
                        if (checkpoint.Cursor.IsPartial || !checkpoint.Cursor.IsCompletedContinuationOf(floor) ||
                            !checkpoint.EnabledKinds.Contains(ContractHeaderCommand.FixtureKind) ||
                            Workspace.ReadDocumentMetadata(conn, id, token, tx) is not { } fresh ||
                            HeaderOnly(fresh) != HeaderOnly(document))
                            throw new SqlWriteDependencyException("КП изменилось. Обновите вкладку и выберите этап заново.");
                        return ContractHeaderCommand.ReadInSnapshot(conn, tx, id, document.ObjectId,
                            checkpoint.Cursor.ProtocolEpoch, token);
                    }, CancellationToken.None);
                    if ((basis.Controls?.KpPhase ?? "") != snapshot.KpPhase)
                        throw new SqlWriteDependencyException("Этап подготовки уже изменился. Обновите КП.");
                    var command = ContractHeaderCommand.CreateKpPhase(nonce, basis, phase, Guid.NewGuid(), session)
                        ?? throw new SqlWriteDependencyException("Этап подготовки уже назначен.");
                    return SqlWriteExecutor.Prepare(command.Intent, command);
                }, Current, prepared => SubmitScopedEstimateAsync(prepared,
                    "Этап подготовки", "kp_phase", phase, ownerBeforeAdmission: OwnerBeforeAdmission),
                    progress: "Сохранение этапа подготовки…");
            }
            catch (Exception ex) { if (OwnerBeforeAdmission()) SetStatus(ex.Message, true); }
            finally { _scopedContractHeaderOpening = false; }
        }));
    }

    private static DocRow HeaderOnly(DocRow row) =>
        row with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 };
}
