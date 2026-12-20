using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    internal bool CanOfferCreateActFor(long documentId) => documentId > 0 &&
        (_scopedReadNonce is not null ? documentId==_contractId && ScopedCreateCanSubmit :
            documentId == _contractId ? CanCreateAct : CanNavigateWorkspace);

    // Navigate the existing editor to the selected source. Its normal load
    // verifies access and the current database revision, including empty documents.
    internal async Task CreateWorkspaceActAsync(string connectionString, int contractId, string title,
        string expectedRevision, Func<bool> stillCurrent, SqlServerKsContractScope.Scope originalScope)
    {
        if(_scopedReadNonce is not null)
        {
            // Never reopen the legacy writer from an owned binding.
            if(_connectionString==connectionString && _contractId==contractId)
                await CreateScopedWorkspaceActAsync(stillCurrent,originalScope);
            return;
        }
        if (originalScope.Revision != expectedRevision || !originalScope.Documents.Any(d => d.Id == contractId)) return;
        if (!IsLoaded || !IsVisible || !stillCurrent() || !TryCommitWorkspaceNavigation()) return;
        var sameDocument = _connectionString == connectionString && _contractId == contractId;
        if (!sameDocument || _revision != expectedRevision || !CanCreateAct)
            await BindDocument(connectionString, contractId, title, sameDocument ? SelectedActId : 0, exactAct: false);

        if (!stillCurrent() || !IsLoaded || !IsVisible || _connectionString != connectionString ||
            _contractId != contractId || !CanCreateAct)
        {
            SetStatus("Состав договора или данные КС изменились. Обновите список перед созданием.", true);
            return;
        }
        // Navigation can publish a later global revision. Do not silently
        // adopt a changed legal scope; retain the exact tree evidence for SQL.
        if (_revision != expectedRevision)
        {
            var revision = _revision;
            try
            {
                var current = await Task.Run(() => SqlServerKsContractScope.ReadOverview(
                    connectionString, originalScope.SelectedDocumentId));
                if (!stillCurrent() || !CanCreateAct || _contractId != contractId ||
                    _connectionString != connectionString || _revision != revision ||
                    !SqlServerKsContractScope.MatchesGroupWrite(originalScope, current))
                {
                    SetStatus("Изменился состав КС этого договора. Обновите список.", true);
                    return;
                }
            }
            catch (Exception ex)
            {
                if (stillCurrent()) SetStatus("Не удалось проверить состав КС: " + ex.Message, true);
                return;
            }
        }

        await CreateActCoreAsync(_revision, stillCurrent, originalScope);
    }

    private bool _scopedCreationEnabled;
    private bool _openingScopedCreation;

    // The existing dialog is reused by the scoped workspace. The exact
    // source/period evidence is captured before showing it.
    internal async Task CreateScopedWorkspaceActAsync(Func<bool> stillCurrent,
        SqlServerKsContractScope.Scope? displayedScope=null)
    {
        if(_openingScopedCreation || !ScopedCreateCanSubmit || !stillCurrent() ||
            ScopedReadCursor is not { IsPartial:false } cursor) return;
        var nonce=_scopedReadNonce!;
        var cs=_connectionString;
        var cid=_contractId;
        var generation=_actLoadGeneration;
        var attachment=_exportAttachmentGeneration;
        var expectedAgreementId = _scopedActAgreementId;
        if (expectedAgreementId is long shownAgreement && displayedScope is not null &&
            displayedScope.LegalAgreementId != shownAgreement)
        {
            SetStatus("Изменилась юридическая принадлежность КС-2. Откройте договор заново.",true);
            return;
        }
        bool SameTarget()=>ScopedCreateCanSubmit && stillCurrent() && _connectionString==cs &&
            _scopedReadNonce==nonce &&
            _contractId==cid && _actLoadGeneration==generation && _exportAttachmentGeneration==attachment &&
            expectedAgreementId == _scopedActAgreementId && ReferenceEquals(cursor,ScopedReadCursor);
        bool CurrentTarget()=>SameTarget() &&
            !ScopedChargeHasPendingInput() && !GridEditInteraction.HasPendingEdit(ActGrid);
        if(!SameTarget() || !TryCommitWorkspaceNavigation() || !CurrentTarget()) return;
        _openingScopedCreation=true;
        try
        {
            var basis=await SqlActLifecycleCommand.CaptureCreationAsync(cs,nonce,cid,cursor);
            if(!CurrentTarget() || expectedAgreementId is long agreement &&
                (basis.AgreementId != agreement || basis.Scope.LegalAgreementId != agreement) ||
                !basis.Scope.Acts.Where(a=>a.ContractId==cid)
                .Select(a=>a with { SourceName="",Ks3OrderGroup=null,Ks3OrderIndex=null,
                    ExplicitKs3Group=null,ExplicitKs3Date=null }).SequenceEqual(_acts) ||
                displayedScope is not null && !SqlServerKsContractScope.MatchesGroupWrite(displayedScope,basis.Scope))
            {
                SetStatus("Изменился состав КС. Обновите список перед созданием.",true);
                return;
            }
            var period=KsCreateActDialog.Show(this,_title,_acts.ToArray(),basis.ContractStart);
            if(period is null || !CurrentTarget()) return;
            var command=SqlActLifecycleCommand.CreateOwnedSchema32(nonce,basis,period,Guid.NewGuid(),_scopedSession);
            await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),
                $"Создание КС-2 от {period.Date:dd.MM.yyyy}");
        }
        catch(Exception ex) { if(SameTarget()) SetStatus("Создание КС-2: "+ex.Message,true); }
        finally { _openingScopedCreation=false; }
    }

    private bool _openingScopedDeletion;

    internal Task DeleteOwnedTreeActAsync(AllContractActsWindow.OwnedReadOnlyActTarget target,
        Func<bool> workspaceCurrent)
    {
        if (!workspaceCurrent() || target.Act.Signed || target.ReportLines is not null || !target.FromTree ||
            _ownedLinkedAct is not null || _scopedActAgreementId != target.AgreementId ||
            CaptureScopedReadTarget() is not { } shown || shown.ContractId != target.OverviewDocumentId ||
            shown.ActId != target.Act.Id || shown.ActNumber != target.Act.Number || shown.ActDate != target.Act.Date ||
            shown.ScopedNonce != target.Nonce || shown.ConnectionString != target.Connection ||
            shown.ScopedCursor?.IsCompletedContinuationOf(target.ReadFloor) != true)
            return Task.CompletedTask;
        return DeleteScopedActAsync(this, workspaceCurrent);
    }

    private async Task DeleteScopedActAsync(object sender, Func<bool>? workspaceCurrent = null)
    {
        if(_openingScopedDeletion || workspaceCurrent?.Invoke() == false) return;
        var target=CaptureReadCommand(sender);
        var basis=_scopedInputs?.Deletion;
        if(!ScopedDeleteCanSubmit || target is null || basis is null || Current is not { } act)
        {
            SetStatus(ScopedDeleteUnavailableReason(),true);
            return;
        }
        bool CurrentTarget()=>workspaceCurrent?.Invoke() != false && ScopedDeleteCanSubmit && IsCurrentReadCommand(target) &&
            ReferenceEquals(basis,_scopedInputs?.Deletion) && !ScopedChargeHasPendingInput() &&
            !GridEditInteraction.HasPendingEdit(ActGrid);
        if(!CurrentTarget()) return;
        _openingScopedDeletion=true;
        try
        {
            var extras=basis.HasExtras
                ? await SqlActLifecycleCommand.CaptureDeletionExtrasAsync(target.ConnectionString,target.ScopedNonce!,basis,
                    displayedCursor:target.ScopedCursor)
                : null;
            if(!CurrentTarget()) return;
            var group=basis.Header.Identity.ExplicitGroup;
            var membership=group is null
                ? basis.LegalScope is null ? "" : "\nАкт будет исключён из сохранённого порядка КС-3."
                : $"\nАкт будет удалён из сохранённой КС-3 № {group}.";
            if(extras is not null)
                membership+=$"\nДоппозиции: {extras.Ids.Count}. Общие позиции останутся в других актах."+
                    (extras.Positions.Any(p=>p.RetainOnDelete) ? "\nПозиции с закупками, выдачей или комплектующими сохранятся." : "");
            if(!StyledMessageBox.ConfirmDelete(System.Windows.Window.GetWindow(this),"Удаление КС-2",
                $"Удалить КС-2 № {act.Number} от {act.Date:dd.MM.yyyy}?"+membership+"\n\n"+
                "Объёмы вернутся в остаток. Восстановление акта не предусмотрено.")) return;
            if(!CurrentTarget()) return;
            var command=SqlActLifecycleCommand.DeleteOwnedSchema32(target.ScopedNonce!,basis,Guid.NewGuid(),_scopedSession,extras);
            await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),$"Удаление КС-2 № {act.Number}");
        }
        catch(Exception ex) { if(IsCurrentReadCommand(target)) SetStatus("Удаление КС-2: "+ex.Message,true); }
        finally { _openingScopedDeletion=false; }
    }

    // Sole existing creation path: same SQL operation, access checks, commit
    // guard, captured revision and required post-write readback.
    private async Task CreateActCoreAsync(string expectedRevision, Func<bool> stillCurrent,
        SqlServerKsContractScope.Scope originalScope)
    {
        if (!CanCreateAct || !IsVisible || !stillCurrent() || _revision != expectedRevision)
        {
            SetStatus("Создание КС-2 недоступно: завершите загрузку или проверьте доступ к договору.", true);
            return;
        }
        var connectionString = _connectionString;
        var contractId = _contractId;
        var revision = _revision;
        var generation = _actLoadGeneration;
        var baseline = ActBaselineAt(revision);
        if (!GridEditInteraction.TryCommitEditor(ActGrid) ||
            !CanCreateAct || !IsVisible || !stillCurrent() || _connectionString != connectionString || _contractId != contractId ||
            _revision != revision || _actLoadGeneration != generation) return;
        DateTime? contractStart;
        try
        {
            var defaults = await Task.Run(() => SqlServerKsRequisites.ReadCreationStartSnapshot(
                connectionString, contractId, revision, baseline));
            if (!CanCreateAct || !IsVisible || !stillCurrent() || _connectionString != connectionString ||
                _contractId != contractId || _revision != revision || _actLoadGeneration != generation ||
                defaults.Revision != revision) return;
            contractStart = defaults.Start;
        }
        catch (Exception ex)
        {
            if (_connectionString == connectionString && _contractId == contractId)
                SetStatus("Не удалось прочитать даты договора: " + ex.Message, true);
            return;
        }
        var period = KsCreateActDialog.Show(this, _title, _acts.ToArray(), contractStart);
        if (period is null) return;
        if (!CanCreateAct || !IsVisible || !stillCurrent() || _connectionString != connectionString ||
            _contractId != contractId || _revision != revision || _actLoadGeneration != generation) return;
        try
        {
            var createdId = await RunActWriteAsync(() => SqlServerActs.Create(connectionString, contractId, revision, period,
                baseline, originalScope));
            if (_connectionString != connectionString || _contractId != contractId) return;
            _actId = createdId;
            _exactOverviewActId = createdId;
            _revision = string.Empty;
            SetStatus("Новый акт создан — отметьте, что сдаёте");
            await ReloadAsync(createdId, reuseList: false, requiredReadback: true);
        }
        catch (Exception ex)
        {
            if (_connectionString != connectionString || _contractId != contractId) return;
            _revision = "";
            SetStatus("Создание КС не подтверждено: " + ex.Message + ". Обновите список перед повтором.", true);
            await ReloadAsync(null, reuseList: false, requiredReadback: true);
        }
    }
}
