using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Do not infer identity admission from a financial writer. Legal
    // ownership and the exact native name/unit have their own snapshot.
    private SqlEstimateIdentityOriginal? CostTabRootIdentity(long id, long system, string name, string unit,
        string field, SqlWriteFeedCursor? visible, IReadOnlySet<string>? enabled)
    {
        if (field is not ("name" or "unit") || visible?.IsCompletedContinuationOf(_scopedCursor) != true ||
            _scopedCursor is not { IsPartial: false } owner || !ReferenceEquals(_scopedIdentityCursor, owner) ||
            _scopedEstimateIdentity is not { } native || native.Nonce != _scopedReadNonce ||
            native.Owner.ContractId != _contractId || native.Owner.ObjectId != _objectId ||
            native.Owner.ProtocolEpoch != owner.ProtocolEpoch ||
            enabled?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            _doc is not { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } ||
            _estimate is not { Locked: false, MoneyFromStages: false } ||
            !SqlEstimateIdentityCommand.SupportsCostTabRootText(native, id, field))
            return null;
        var source = native.Rows[id];
        return source.System == system && (source.Name.Value as string ?? "") == name &&
            (source.Unit.Value as string ?? "") == unit ? native : null;
    }

    // In the plain supplier view a header groups positions for display, not for writing.
    // The target is still one explicitly edited native position, never all header members.
    internal static bool MaterialsIdentityVisualTarget(string mode, MaterialsRow row) =>
        !row.IsSystemHeader && !row.IsGroup && !row.IsSub && !row.HasChildren &&
        (mode == "kp" || mode == "sup" &&
         row.Parent is { IsSystemHeader: true, IsGroup: true, Parent: null } header &&
         header.MemberIds.Contains(row.PositionId));

    private SqlEstimateIdentityOriginal? MaterialsCostTabIdentity(MaterialsRow row, string field, SqlWriteFeedCursor cursor)
    {
        if (field is not ("name" or "unit") || !MaterialsIdentityVisualTarget(_materialsMode, row) ||
            row.Source is not { ParentId: null, IsAreaSummary: false, Work: false } source ||
            source.Id != row.PositionId || !ReferenceEquals(source, _materialsById.GetValueOrDefault(source.Id)) ||
            source.Name != row.Name || source.Unit != row.Unit) return null;
        var native = CostTabRootIdentity(row.PositionId, source.SystemId, row.Name, row.Unit, field, cursor, _materialsFeedKinds);
        // The supplier projection hides components, so HasChildren alone is not evidence here.
        return _materialsMode == "sup" && native?.HasChildren(row.PositionId) == true
            ? null : native;
    }

    // Summary indents regular positions under a system header; that is
    // presentation, not a component/ownership flag. SQL proves ParentId.
    private SqlEstimateIdentityOriginal? SummaryCostTabIdentity(SummaryRow row, string field)
    {
        if (_summaryMode != "kp" || row.Kind != "pos" || row.IsTransport || row.IsFact && field!="name" ||
            row.MemberIds is not [var id] || id != row.PositionId ||
            _summaryFeedObserved?.IsCompletedContinuationOf(_scopedSummaryCursor) != true) return null;
        var native = CostTabRootIdentity(id, row.SystemId, row.Name, row.Unit, field, _scopedSummaryCursor, _summaryFeedKinds);
        if(native is not null && SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(native,_costSummaryData,id,field))
            return _scopedCursor is { } owner && _scopedSummaryCursor?.Version==owner.Version &&
                SqlEstimateIdentityCommand.SupportsCostTabFamilyText(native,_costSummaryData,id,field)
                    ? native : null;
        if(row.HasKids || row.IsFact) return null;
        if (!row.IsWork || native is null) return native;
        return field == "name" && row is { SupplierRaw.Length: 0, SupplierMixed: false, SupplierGroupKey: null } &&
            (SummarySupplierSelectionDocument && SqlServerCostSummary.MatchesSummaryWorkRenameSource(native,
                _scopedSummaryNumbers?.Numbers.GetValueOrDefault((id, "qty")), id, row.SystemId, row.Name, row.Unit) ||
             FinancialBasisCurrent(_scopedSummaryFinancial,_scopedSummaryCursor) &&
                SqlServerCostSummary.MatchesSummaryCompanyRenameSource(native,_scopedSummaryFinancial!.Original,
                    id,row.SystemId,row.Name,row.Unit))
            ? native : null;
    }

    // Linked company text is deliberately a separate, narrow shape of the OLD
    // identity FIFO, not permission to mix its exclusive membership/catalog
    // command with an independent financial lane.
    private bool LinkedCompanyEstimateTextScope(SqlEstimateIdentityOriginal original,EstimateDocument document) =>
        document.MoneyFromStages || original.Owner.CompanyId is >0 &&
        FinancialBasisCurrent(_scopedEstimateFinancial,_scopedCursor) &&
        _scopedEstimateFinancial!.Original.Graph.HasOtherContract;

    // Native proof only. The caller separately freezes the mounted document,
    // cursor, visit and all pending receipts before dispatch.
    private static bool LinkedCompanyEstimateTextNative(SqlEstimateIdentityOriginal original,
        SqlFinancialGraphOriginal financial,EstimateRow row,DocRow metadata,string form,string field)
    {
        if (original.Owner is not {Schema32Fixture:true,Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null,Form:"" or "kp",AnnexNumber:""} owner ||
            !original.EstimateCells || !financial.EstimateCells || financial.SummaryLink is not null ||
            financial.Identity!=owner || financial.FixtureNonce!=original.Nonce ||
            financial.Graph.OwnerId!=owner.ContractId || !financial.Graph.HasOtherContract ||
            form!=owner.Form || metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,
                IsKpArchived:false,BaseContractId:null,CompanyId:>0} ||
            metadata.Id!=owner.ContractId || metadata.ObjectId!=owner.ObjectId || metadata.CompanyId!=owner.CompanyId ||
            row is not {IsSystem:false,IsSub:false,OutOfKp:false,IsAreaSummary:false,ParentPositionId:null,Id:>0} ||
            !SqlEstimateIdentityCommand.SupportsEstimateTextBurst(original,row.Id,field) ||
            !SqlEstimateIdentityCommand.SupportsCostTabRootText(original,row.Id,field) || original.HasChildren(row.Id) ||
            !original.Rows.TryGetValue(row.Id,out var native) ||
            native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} ||
            native.System!=row.SystemId) return false;
        return (native.Name.Value as string??"")==row.Name && (native.Unit.Value as string??"")==row.Unit;
    }

    private bool LinkedCompanyEstimateRootTextReady(SqlEstimateIdentityOriginal original,long id,string field,
        EstimateDocument document,DocRow metadata) =>
        SharedSaleLayout && !_estimateProjectionPublishing && FinancialBasisCurrent(_scopedEstimateFinancial,_scopedCursor) &&
        _scopedEstimateFinancial is {} basis && original.Nonce==_scopedReadNonce &&
        id is >0 and <=int.MaxValue && RowViewIndex.ByPositionId.TryGetValue((int)id,out var displayed) &&
        displayed is {IsVirtual:false,IsGroup:false,IsPendingInsert:false} &&
        displayed.Source.SortKey>=0 && displayed.Source.SortKey<document.Rows.Count &&
        // Unchanged editable rows can be reused across immutable document publications.
        displayed.Source==document.Rows[displayed.Source.SortKey] &&
        LinkedCompanyEstimateTextNative(original,basis.Original,displayed.Source,metadata,document.Form,field);

    // Recheck the actual prepared command before EnqueueScopedBurstInput, for a
    // running prefix as well as a revocable own-read prefix. The reviewed pure
    // text helper only ignores serialized membership collisions in its local
    // admission; neither command's real SQL scope is altered.
    private bool CanAppendLinkedCompanyEstimateText(ScopedCellBurst burst,SqlWritePreparedCommand next,long id,string field)
    {
        if (_scopedEstimateIdentity is not {} original || _estimate is not {} document) return false;
        if (!LinkedCompanyEstimateTextScope(original,document)) return true;
        if (!ReferenceEquals(burst.Document,document) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            burst.Nonce!=original.Nonce || !IdentityBurstReady(original,id,field,"estimate") ||
            next.Adapter is not SqlEstimateIdentityCommand text || !ReferenceEquals(next.Intent,text.Intent) ||
            !text.MatchesOrdinaryTextQueueOriginal(original,id,field)) return false;
        return burst.Accepted.Count==0 ? _scopedCellBurst is null :
            ReferenceEquals(burst,_scopedCellBurst) && OrdinaryIdentityTextPrefix(burst,id) &&
            burst.Accepted.All(a=>ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
                SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a.Command,next));
    }

    private bool IdentityBurstReady(SqlEstimateIdentityOriginal? original, long id, string? field, string mode,bool resumingRead=false)
    {
        if (field is not ("name" or "unit") || original is null || !ReferenceEquals(original, _scopedEstimateIdentity) ||
            _inlineStagesOn || _visibleEstimateMode != mode || _estimate is not { Locked: false } document ||
            _doc is not { StageRest: false, IsKpArchived: false, Locked: false } metadata ||
            metadata.Id != original.Owner.ContractId || metadata.ObjectId != original.Owner.ObjectId ||
            metadata.Kind != original.Owner.Kind || metadata.StageOf != original.Owner.StageOf ||
            (mode == "materials" && _materialsMode is not ("kp" or "sup") || mode == "summary" && _summaryMode != "kp") ||
            !ReferenceEquals(_scopedIdentityCursor, _scopedCursor) || _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            !(mode == "estimate" ? SqlEstimateIdentityCommand.SupportsEstimateTextBurst(original, id, field) :
                SqlEstimateIdentityCommand.SupportsCostTabRootText(original, id, field) && !original.HasChildren(id) &&
                    (mode!="summary" || !SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(original,_costSummaryData,id,field)))) return false;
        var linkedEstimate=mode=="estimate" && LinkedCompanyEstimateTextScope(original,document);
        if(document.MoneyFromStages && !linkedEstimate || linkedEstimate &&
            !LinkedCompanyEstimateRootTextReady(original,id,field,document,metadata)) return false;

        return _scopedCellBurst is { } burst
            ? ScopedCellBurstCurrent(burst, mode == "estimate" ? null : mode,readingOwn:resumingRead) &&
              burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands && !burst.Accepted.Any(a => a.Id == id) &&
              (linkedEstimate
                ? burst.CompanyRows is null && burst.PurchasePair is null && burst.CostTabOwner is null &&
                    (!resumingRead || !burst.Running) && OrdinaryIdentityTextPrefix(burst,id)
                : !resumingRead && burst.SupersededOwnRead is null ||
                    (!resumingRead || !burst.Running) && OrdinaryIdentityTextPrefix(burst,id) &&
                    SqlEstimateIdentityCommand.SupportsCostTabRootText(original,id,field) && !original.HasChildren(id))
            : !resumingRead && ScopedEstimateReady(document);
    }

    private void QueueMaterialsCostTabIdentity(ScopedMaterialsEditor editor, SqlEstimateIdentityOriginal original, string input)
    {
        var row = editor.Row;
        var mode = _materialsMode;
        var parent = row.Parent;
        var observed = _materialsFeedObserved;
        var generation = _materialsLoadVersion;
        var order = _materialsOrderVersion;
        var owner = _scopedCursor;
        bool Current() => _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
            editor.Visit == _materialsFeedVisit && generation == _materialsLoadVersion && order == _materialsOrderVersion &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) &&
            ReferenceEquals(observed, _materialsFeedObserved) && ReferenceEquals(editor.Snapshot, _materialsData) &&
            ReferenceEquals(original, MaterialsCostTabIdentity(row, editor.Field, editor.Cursor)) &&
            mode == _materialsMode && ReferenceEquals(parent, row.Parent) && GridSelectionScope.IsCurrentRow(MaterialsGrid, row) &&
            !_materialsLoading && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending;
        _ = SubmitCostTabRootIdentityAsync(original, row.PositionId, editor.Field, input, row.Name, row, Current);
    }

    private async Task SubmitCostTabRootIdentityAsync(SqlEstimateIdentityOriginal original, long id, string field,
        string input, string name, object row, Func<bool> capturedTab)
    {
        var snapshot = _estimate;
        var session = _scopedSession;
        var connection = _sqlConnectionString;
        var metadata = _doc;
        var cursor = _scopedCursor;
        var window = Window.GetWindow(this);
        var label = (_visibleEstimateMode == "summary" ? "Сводная: " : "Материалы: ") + name;
        var recovery = _cellRecovery.Begin([id], field, input, name);
        var preparing = false;
        Action<PendingCellOutcome>? preview = null;
        bool Current() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            snapshot is { Locked: false, MoneyFromStages: false } && ReferenceEquals(snapshot, _estimate) &&
            session == _scopedSession && connection == _sqlConnectionString && original.Nonce == _scopedReadNonce &&
            ReferenceEquals(metadata, _doc) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(original, _scopedEstimateIdentity) && ReferenceEquals(window, Window.GetWindow(this)) &&
            capturedTab();
        try
        {
            if (_scopedWritePending || snapshot is null || !ScopedEstimateReady(snapshot) || !Current())
                throw new SqlWriteDependencyException("Изменился исходный редактор.");
            if (SqlServerDatabase.ValidateCellInput(field, input, out _, out var trimmed, out _) is { } error)
                throw new ArgumentException(error);
            _scopedWritePending = true;
            preparing = true;
            preview = BeginCostTabIdentityPreview(row, field, trimmed);
            var prepared = row is SummaryRow && _costSummaryData is { } data && cursor is not null &&
                SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(original,data,id,field,input)
                ? await SqlEstimateIdentityCommand.PrepareCostTabFamilyTextAsync(connection,original,data,id,field,input,cursor,session)
                : await Task.Run(() =>
            {
                var command = SqlEstimateIdentityCommand.CreateCostTabRootText(original, id, field, input, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            _scopedWritePending = false;
            preparing = false;
            if (!Current())
                throw new SqlWriteDependencyException("Данные изменились во время подготовки. Ввод не отправлен.");
            if (row is SummaryRow) preview = WithSummaryText(preview, prepared);
            // The common owner has already counted this one edit when it calls
            // the gate; check the captured publication, not idle readiness.
            await SubmitScopedCellAsync(prepared, [id], label, field, input,
                ownerBeforeAdmission: () => Current() && ScopedIdentityHandoffReady(), cellOutcome: preview);
        }
        catch (Exception ex)
        {
            NotifyPendingCellOutcome(preview, PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        finally { if (preparing) _scopedWritePending = false; }
    }
}
