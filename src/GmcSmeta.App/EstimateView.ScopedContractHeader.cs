using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using ContractHeaderCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedContractHeaderOpening;
    private (string Connection, string Nonce, Guid Session, long Id, string Name, string Note, long? CompanyId, string VatText)? _scopedContractHeaderDraft;

    private bool ScopedContractHeaderCurrent(EstimateDocument snapshot) =>
        _scopedReadNonce is not null && !snapshot.Locked &&
        _scopedCursor is { IsPartial: false } cursor && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
        _scopedFeedKinds?.Contains(ContractHeaderCommand.FixtureKind) == true &&
        ScopedEstimateReady(snapshot) && CanTransferDocument && _visibleEstimateMode == "estimate" &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false, BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" } } &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private bool CanStartScopedContractHeader(EstimateDocument snapshot) =>
        !_scopedContractHeaderOpening && ScopedContractHeaderCurrent(snapshot);

    private async Task EditScopedContractHeaderAsync(EstimateDocument snapshot)
    {
        if (!CanStartScopedContractHeader(snapshot) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } cursor || Window.GetWindow(this) is not MainWindow main) return;
        var document = _doc;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var id = _contractId;
        using var cancellation = new CancellationTokenSource();
        void LostPage(object sender, RoutedEventArgs e) => cancellation.Cancel();
        void LostEstimate(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) cancellation.Cancel();
        }
        bool Current() => !cancellation.IsCancellationRequested && ReferenceEquals(document, _doc) &&
            ReferenceEquals(cursor, _scopedCursor) && _contractId == id && _sqlConnectionString == connection &&
            _scopedReadNonce == nonce && _scopedSession == session && ScopedContractHeaderCurrent(snapshot);
        _scopedContractHeaderOpening = true;
        Unloaded += LostPage;
        EstimateTablePanel.IsVisibleChanged += LostEstimate;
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
                return ContractHeaderCommand.ReadInSnapshot(conn, tx, id, document.ObjectId, checkpoint.Cursor.ProtocolEpoch, ct, includeCompanies: true);
            }, cancellation.Token);
            if (!Current()) return;
            var info = basis.Row.Display;
            var companies = basis.Companies!.Select(company => company.Display).ToList();
            if (info.CompanyId is long existing && companies.All(company => company.Id != existing))
                companies.Add(new(existing, snapshot.Company, (decimal)info.VatRate));
            IReadOnlyList<ObjectTag> tags = info.Form.Length == 0 ? [] : [new(info.Form, info.Form)];
            var dialog = new ContractDialog(snapshot.ObjectName, info, companies, tags, [], false) { Owner = main };
            dialog.CaptionText.Text = "Реквизиты КП";
            // Do not turn a name/note edit of an existing unassigned KP into
            // an implicit assignment by the dialog's new-document default.
            if (info.CompanyId is null) dialog.CompanyCombo.SelectedIndex = 0;
            dialog.KindCombo.IsEnabled = dialog.TagCombo.IsEnabled = false;
            dialog.NumberBox.IsReadOnly = dialog.DateBox.IsReadOnly = dialog.VatBox.IsReadOnly = true;
            if (_scopedContractHeaderDraft is { } draft && draft.Connection == connection &&
                draft.Nonce == nonce && draft.Session == session && draft.Id == id)
            {
                dialog.NameBox.Text = draft.Name;
                dialog.NoteBox.Text = draft.Note;
                if (!dialog.RestoreScopedCompanyDraft(draft.CompanyId, draft.VatText))
                    dialog.VatHint.Text = "Организация из черновика больше недоступна. Выберите организацию заново.";
            }
            if (dialog.ShowDialog() != true || dialog.Result is not { } value) return;
            _scopedContractHeaderDraft = (connection, nonce, session, id, value.Name, value.Note, value.CompanyId, dialog.VatBox.Text);
            if (!Current()) throw new SqlWriteDependencyException("Вкладка изменилась. Введённые реквизиты оставлены в черновике.");
            var command = ContractHeaderCommand.Create(nonce, basis, new(Number: info.Number, Date: info.Date,
                Name: value.Name, CompanyId: value.CompanyId, VatRate: value.CompanyId != info.CompanyId ? value.VatRate : null,
                Note: value.Note, Form: info.Form), Guid.NewGuid(), session);
            if (command is null) { _scopedContractHeaderDraft = null; return; }
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                "Реквизиты КП", "header", value.Name);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { if (IsLoaded && !_detached && !cancellation.IsCancellationRequested) SetStatus(ex.Message, true); }
        finally
        {
            Unloaded -= LostPage;
            EstimateTablePanel.IsVisibleChanged -= LostEstimate;
            _scopedContractHeaderOpening = false;
        }
    }

    private static DocRow HeaderOnly(DocRow row) =>
        row with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 };
}
