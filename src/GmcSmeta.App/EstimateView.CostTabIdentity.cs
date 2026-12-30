using System.Windows;
using RootInput = GmcSmeta.Core.Db.SqlEstimateIdentityCommand.IndependentRootInput;
using GmcSmeta.Core;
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

    // A Same header owns exactly the displayed set. The estimate key folds
    // more spellings, so never enlarge a Materials selection to match it.
    private SqlEstimateIdentityOriginal? MaterialsEstimateLabel(MaterialsRow row,string field,SqlWriteFeedCursor cursor)
    {
        if(field is not ("name" or "unit") || _materialsMode!="same" || _scopedCellBurst is not null ||
            MaterialsGroupKey(row,_materialsMode) is not {Mode:SqlCostGroupMode.Same} ||
            _scopedCursor is not {IsPartial:false} floor || !ReferenceEquals(floor,_scopedIdentityCursor) ||
            !ReferenceEquals(cursor,_scopedMaterialsCursor) || !cursor.IsSameCompletedCheckpoint(floor) ||
            !(_scopedFeedCursor??floor).IsSameCompletedCheckpoint(floor) || !CostGroupIdentityMetadata(_doc) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(floor)!=true || _materialsFilterDeferred ||
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)!=true ||
            _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)!=true ||
            _scopedEstimateIdentity is not {EstimateCells:true} original || original.Nonce!=_scopedReadNonce ||
            original.Owner.ContractId!=_contractId || original.Owner.ObjectId!=_objectId ||
            original.Owner.CompanyId!=_doc.CompanyId || original.Owner.ProtocolEpoch!=floor.ProtocolEpoch ||
            _doc is not {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false} ||
            _estimate is not {Locked:false,MoneyFromStages:false} || _materialsData is not {Locked:false} data ||
            !ReferenceEquals(_materialsCachedPositions,data.Positions) || MaterialsGrid is not {} grid ||
            !GridSelectionScope.IsCurrentRow(grid,row))
            return null;
        var ids=MaterialsGroupMemberIds(row);
        if(row.IsGroup ? ids.Length<2 : !MaterialsSameSingletonCurrent(row,data))return null;
        var key=MaterialsMerge.IdentityKey(row.Name,row.Unit);
        if(!original.SupportsGroupLabel(EstimateGroups.Key(row.Name,row.Unit),ids,field) ||
            !original.SummaryGroup(key).SequenceEqual(ids.Order()))return null;
        foreach(var id in ids)
        {
            var raw=original.Rows[id];
            if(!_materialsById.TryGetValue(id,out var shown) || shown.ParentId is not null ||
                shown.SystemId!=raw.System || shown.Name!=(raw.Name.Value as string??"") ||
                shown.Unit!=(raw.Unit.Value as string??"") || MaterialsMerge.IdentityKey(shown.Name,shown.Unit)!=key)return null;
        }
        return original;
    }

    private SqlEstimateIdentityOriginal? MaterialsCostTabIdentity(MaterialsRow row, string field, SqlWriteFeedCursor cursor)
    {
        if (field == "qty") return MaterialsAreaQuantityIdentity(row,cursor);
        if (_materialsMode=="same" && _doc.CompanyId is >0)
        {
            var singleton=CostTabRootIdentity(row.PositionId,row.SystemId,row.Name,row.Unit,field,cursor,_materialsFeedKinds);
            return singleton is not null && MaterialsSameSingletonLabelSource(singleton,row,field,cursor)?singleton:null;
        }
        if (field is not ("name" or "unit") || !MaterialsIdentityVisualTarget(_materialsMode, row) ||
            row.Source is not { ParentId: null, IsAreaSummary: false, Work: false } source ||
            source.Id != row.PositionId || !ReferenceEquals(source, _materialsById.GetValueOrDefault(source.Id)) ||
            source.Name != row.Name || source.Unit != row.Unit) return null;
        var native = CostTabRootIdentity(row.PositionId, source.SystemId, row.Name, row.Unit, field, cursor, _materialsFeedKinds);
        // The supplier projection hides components, so HasChildren alone is not evidence here.
        return _materialsMode == "sup" && native?.HasChildren(row.PositionId) == true
            ? null : native;
    }

    // Same is an actual full-top native grouping, not a filtered physical
    // remnant. The label must retain the exact two ordinary FinancialRoot
    // roles; a generic identity original cannot infer procurement absence.
    private bool MaterialsSameSingletonLabelSource(SqlEstimateIdentityOriginal original,MaterialsRow row,string field,
        SqlWriteFeedCursor cursor)
    {
        if(field is not ("name" or "unit") || _materialsMode!="same" || _materialsSort!="kp" ||
            ExportFilter() is not {NoCost:false,NoPrice:false,SystemId:null} filter || !string.IsNullOrWhiteSpace(filter.Query) ||
            _visibleEstimateMode!="materials" || !MaterialsPanel.IsVisible || !OrdinaryEstimateMoneyOwner ||
            !CompanyMaterialsLegalMetadataMatches(_doc) || _materialsFilterDeferred || _materialsLoading || _materialsBusy ||
            _materialsSearchDirty || _materialsProjection.IsPending || _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending ||
            _materialsRevision!=_serverRevision || _materialsData is not {Locked:false} data || !MaterialsSameSingletonCurrent(row,data) ||
            row is not {IsGroup:false,IsSystemHeader:false,IsSub:false,HasChildren:false,HasFact:false,Parent:null,Source:{} shown} ||
            MaterialsGrid is not {} grid || !GridSelectionScope.IsCurrentRow(grid,row) ||
            !ReferenceEquals(original,_scopedEstimateIdentity) || _scopedCursor is not {IsPartial:false} floor ||
            !ReferenceEquals(floor,_scopedIdentityCursor) || (_scopedFeedCursor??floor).IsSameCompletedCheckpoint(floor)!=true ||
            cursor.IsPartial || !ReferenceEquals(cursor,_scopedMaterialsCursor) || !ReferenceEquals(cursor,_materialsFeedBasis) ||
            !cursor.IsSameCompletedCheckpoint(floor) || _materialsFeedObserved?.IsSameCompletedCheckpoint(floor)!=true ||
            _scopedFeedKinds is not {} kinds || _materialsFeedKinds?.SetEquals(kinds)!=true ||
            _scopedEstimateFinancial is not {Original.EstimateCells:true,FinancialRoots:{} parentRoots} parent ||
            _scopedMaterialsFinancial is not {Original.EstimateCells:false,FinancialRoots:{} writerRoots} writer ||
            !FinancialBasisCurrent(parent,floor) || !FinancialRootBasisCurrent(writer,"materials") ||
            parent.Original.Identity!=original.Owner || writer.Original.Identity!=original.Owner ||
            parent.Original.FixtureNonce!=original.Nonce || writer.Original.FixtureNonce!=original.Nonce ||
            parent.Original.Graph.HasOtherContract || writer.Original.Graph.HasOtherContract ||
            !parentRoots.MatchesIdentityOriginal(parent.Original,original,row.PositionId,field) ||
            !writerRoots.MatchesIdentityOriginal(writer.Original,original,row.PositionId,field) ||
            !writerRoots.Operands.TryGetValue(row.PositionId,out var operand) ||
            !parentRoots.Operands.TryGetValue(row.PositionId,out var retained) ||
            !SqlFinancialGraphCommand.SameFinancialRootOperands(operand,retained,requireWorkPrice:false))return false;
        return SqlEstimateIdentityCommand.SupportsMaterialsSameSingletonText(original,data,shown,field,operand.ProcurementId);
    }

    // Summary indents regular positions under a system header; that is
    // presentation, not a component/ownership flag. SQL proves ParentId.
    private SqlEstimateIdentityOriginal? SummaryCostTabIdentity(SummaryRow row, string field)
    {
        if (row.IsMerged) return SummaryGroupIdentity(row,field);
        if (_summaryMode=="same")
        {
            if(row.MemberIds is not [var single] || row.PositionId!=single ||
                CostTabRootIdentity(single,row.SystemId,row.Name,row.Unit,field,_scopedSummaryCursor,_summaryFeedKinds) is not {} original)
                return null;
            return SummarySingletonSource(original,row,field) is not null ? original:null;
        }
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

    // The optional legal card is a LEFT JOIN to the agreement's company,
    // not the contract's company. Reuse the ordinary-company metadata proof
    // used by Materials; the exact native owner below already guards c.company_id.
    private static bool CostGroupIdentityMetadata(DocRow doc) =>
        doc.CompanyId is >0 && !doc.IsStage ? CompanyMaterialsLegalMetadataMatches(doc) :
        doc.LegalIdentity is {AgreementId:null} legal && legal.CompanyId==doc.CompanyId;

    // The complete unfiltered Same projection has already grouped every native
    // Summary row by the very same key as the identity writer. Borrow that
    // exact published amount/index owner; never build a second lookup on Enter.
    private sealed record SummaryGroupNativeSource(ScopedFinancialBasis Writer,ScopedFinancialBasis Parent,
        CostSummaryAmounts.Snapshot Display,long Generation)
    {
        // Only the explicit retained-procurement numeric proof owns this
        // actual supplier publication. Vacant and label sources don't adopt it.
        internal IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? RetainedSuppliers {get;init;}
        // Selected actual reader-owned rows only, not a document snapshot.
        internal CostSummaryRow[]? RetainedMembers {get;init;}
        // Actual independently proved vacant native rows, never inferred
        // from the positive supplier publication or a missing witness key.
        internal CostSummaryRow[]? VacantMembers {get;init;}
        // Nonempty legacy provenance is admitted only by the separately
        // sealed forward retained qty route, using this exact identity.
        internal SqlEstimateIdentityOriginal? SourceOnlyQuantityIdentity {get;init;}
    }

    private SummaryGroupNativeSource? CaptureSummaryGroupNativeSource(SqlEstimateIdentityOriginal original,
        SummaryRow row,CostSummaryData? data,bool singleton=false)
    {
        if(_visibleEstimateMode!="summary" || _summaryMode!="same" || !ScopedSummaryUnfiltered ||
            !OrdinaryEstimateMoneyOwner || !SummaryDisplayOwnerCurrent || _summaryReadOnlyShape ||
            _summaryDeferredRows is not null || _summaryProjection.IsPending || _summarySearchProjection.IsPending ||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,IsFact:false,HasKids:false,
                SupplierGroupKey:null,MemberIds.Length:>=1 and <=128} ||
            (singleton ? row.MemberIds is not [var member] || member!=row.PositionId || row.IsMerged :
                !row.IsMerged || row.PositionId!=0) ||
            !ReferenceEquals(data,_costSummaryData) || data is null ||
            _summaryAggregateBaseline is not {Filtered:false} published || published.Shown!=data.Rows.Count ||
            !ReferenceEquals(published.AmountSnapshot.Data,data) || !ReferenceEquals(published.AmountSnapshot,_summaryPublishedAmounts) ||
            SummaryGrid is not {} grid || grid.Items.Filter is not null || grid.Items.SortDescriptions.Count!=0 ||
            grid.Items.GroupDescriptions?.Count is >0 || !SummaryRowMounted(row) ||
            _scopedCursor is not {IsPartial:false} floor || !ReferenceEquals(original,_scopedEstimateIdentity) ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || !ReferenceEquals(floor,_scopedSummaryOwner) ||
            (_scopedFeedCursor??floor).IsSameCompletedCheckpoint(floor)!=true ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !ReferenceEquals(cursor,_summaryFeedBasis) ||
            !cursor.IsSameCompletedCheckpoint(floor) || _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)!=true ||
            _scopedFeedKinds is not {} kinds || _summaryFeedKinds?.SetEquals(kinds)!=true ||
            _scopedEstimateFinancial is not {Original.EstimateCells:true,FinancialRoots:not null} parent ||
            _scopedSummaryFinancial is not {Original.EstimateCells:false,FinancialRoots:not null} writer ||
            !FinancialBasisCurrent(parent,floor) || !FinancialRootBasisCurrent(writer,"summary") ||
            parent.Original.Identity!=original.Owner || writer.Original.Identity!=original.Owner ||
            parent.Original.FixtureNonce!=original.Nonce || writer.Original.FixtureNonce!=original.Nonce || original.Owner.CompanyId is not >0)
            return null;
        return new(writer,parent,published.AmountSnapshot,_summaryViewRestoreGeneration);
    }

    // Reuse the two independently published, same-checkpoint bases. In
    // particular an absent purchase requires the real FinancialRoot writer,
    // not the generic identity writer with an absence inferred from the UI.
    private SummaryGroupNativeSource? SummarySingletonSource(SqlEstimateIdentityOriginal original,SummaryRow row,string field)
    {
        if(row.MemberIds is not [var id] || row.PositionId!=id || row.SupplierMixed || !CostGroupIdentityMetadata(_doc) ||
            CaptureSummaryGroupNativeSource(original,row,_costSummaryData,singleton:true) is not {} source ||
            source.Writer.Original.Graph.HasOtherContract || source.Parent.Original.Graph.HasOtherContract ||
            !source.Writer.FinancialRoots!.MatchesIdentityOriginal(source.Writer.Original,original,id,field) ||
            !source.Parent.FinancialRoots!.MatchesIdentityOriginal(source.Parent.Original,original,id,field) ||
            !SqlFinancialGraphCommand.SameFinancialRootOperands(source.Writer.FinancialRoots.Operands[id],
                source.Parent.FinancialRoots.Operands[id],requireWorkPrice:false) ||
            !SqlEstimateIdentityCommand.SupportsSummarySameSingletonText(original,_costSummaryData,id,row.SystemId,row.Name,row.Unit,field,
                source.Writer.FinancialRoots.Operands[id].ProcurementId))
            return null;
        return source;
    }

    private SqlEstimateIdentityOriginal? SummaryGroupIdentity(SummaryRow row,string field)
    {
        // A filter can hide unrelated groups, but must never hide a member
        // of the edited group. The shared native writer below proves exact
        // full-key membership against both original SQL and full Summary data.
        SqlEstimateIdentityOriginal? Refused(string stage)
        {
            if(StartupTrace.LiveInputEnabled)StartupTrace.LiveMark("live_ui_summary_group_identity_"+stage+"_refused");
            return null;
        }
        if (_summaryMode != "same" || row is not { Kind: "pos", IsMerged: true, PositionId: 0, IsTransport: false, SupplierGroupKey: null } ||
            _estimate is not { Locked: false }) return Refused("shape");
        if(_doc is not {Kind:"kp",Locked:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null or >0} ||
            !CostGroupIdentityMetadata(_doc))return Refused("metadata");
        if(_scopedCursor is not { IsPartial: false } owner || _scopedSummaryCursor is not { IsPartial: false } cursor ||
            !ReferenceEquals(_scopedIdentityCursor,owner) || cursor.Version != owner.Version ||
            !cursor.IsCompletedContinuationOf(owner) || _summaryFeedObserved?.IsCompletedContinuationOf(cursor) != true)return Refused("checkpoint");
        if(_scopedEstimateIdentity is not { } native || native.Nonce != _scopedReadNonce ||
            native.Owner.ContractId != _contractId || native.Owner.ObjectId != _objectId || native.Owner.ProtocolEpoch != owner.ProtocolEpoch ||
            native.Owner.CompanyId != _doc.CompanyId || native.Owner.StageOf != _doc.StageOf || _summaryFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true)return Refused("native_owner");
        var groupSource=CaptureSummaryGroupNativeSource(native,row,_costSummaryData);
        if(!SqlEstimateIdentityCommand.SupportsSummaryGroupText(native,_costSummaryData,row.MemberIds,row.Name,row.Unit,field,
            groupSource?.Display,groupSource is null?null:row.MemberIds))return Refused("selector");
        if((_doc.IsStage || _estimate.MoneyFromStages) && (!FinancialBasisCurrent(_scopedEstimateFinancial,owner) ||
            _scopedEstimateFinancial is not {Original.Graph.HasCompleteNativeSnapshot:true} related || related.Original.Identity!=native.Owner))return Refused("related");
        return native;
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

    // Availability and the actual handoff must recognize the same linked
    // history shape. Other estimate/cost-tab history keeps its existing guards.
    private bool IsLinkedCompanyEstimateTextHistory(SqlWritePreparedCommand command) =>
        _visibleEstimateMode=="estimate" && _doc is {Kind:"kp",CompanyId:>0} &&
        _estimate is {} document &&
        (document.MoneyFromStages || _scopedEstimateFinancial?.Original.Graph.HasOtherContract==true) &&
        command.Adapter is SqlEstimateIdentityCommand {IsCostTabRootText:false} &&
        command.Intent.AtomicGroupId is null &&
        command.Intent.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"name" or "unit"}}];

    // Compare the actual journal-derived catalog artifact and current native
    // identity, not the old displayed catalog or the selected cell. An inverse
    // itself has a newly confirmed artifact, so this also proves Redo.
    private static bool LinkedCompanyTextTerminal(SqlEstimateIdentityOriginal original,SqlWritePreparedCommand command,
        SqlWriteExecutionResult result,Guid session)
    {
        if(command.Adapter is not SqlEstimateIdentityCommand {IsCostTabRootText:false} text ||
            !ReferenceEquals(command.Intent,text.Intent) || text.Nonce!=original.Nonce ||
            command.Intent.AtomicGroupId is not null || command.Intent.ProtocolEpoch!=original.Owner.ProtocolEpoch ||
            command.Intent.Changes is not [var change] ||
            change.Target is not {Entity:SqlWriteEntity.Position,Field:"name" or "unit"} target ||
            !SqlWriteReceipt.IsConfirmed(session,command.Intent,result) ||
            result.Receipt is not {GeneratedIdentity:{},Changes:[var delta]} receipt ||
            delta.Target!=target || !delta.Before.Equals(change.Expected) || !delta.After.Equals(change.Desired) ||
            !original.Owner.Dependencies().All(e=>command.Intent.Expectations.Contains(e)) ||
            !original.Rows.TryGetValue(target.Id,out var native)) return false;

        // Identity writer binds the original native row in these exact
        // expectations, including extra_json, the opposite text field, roles
        // and owner. Preserve every one, substituting only our own after value.
        var position=command.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.Position).ToArray();
        if(text.IsLinkedRetainedCatalogText)
        {
            if(!text.MatchesLinkedRetainedCatalogIntent(original)||!text.MatchesLinkedRetainedCatalogArtifact(receipt))return false;
            position=position.Where(e=>e.Target.Field is not ("estimate_linked_retained_catalog" or "estimate_linked_retained_pair")).ToArray();
        }
        else if(text.IsLinkedExistingKeyText)
        {
            if(!text.MatchesLinkedExistingKeyIntent(original)||!text.MatchesLinkedExistingKeyArtifact(receipt))return false;
            position=position.Where(e=>e.Target.Field is not ("estimate_linked_existing_old_catalog" or "estimate_linked_existing_new_catalog" or "estimate_linked_existing_pair")).ToArray();
        }
        else if(text.IsLinkedNewKeyText)
        {
            if(!text.MatchesLinkedNewKeyIntent(original,receipt)||!text.MatchesLinkedNewKeyArtifact(receipt))return false;
            position=position.Where(e=>e.Target.Field is not ("estimate_linked_new_key_old_catalog" or "estimate_linked_new_key_name" or
                "estimate_linked_new_key_pair" or "estimate_linked_new_key_absent" or "estimate_linked_new_key_created_catalog")).ToArray();
        }
        if(position.Any(e=>e.Target.Id!=target.Id)) return false;
        var expected=position.ToDictionary(e=>e.Target.Field,e=>e.Expected,StringComparer.Ordinal);
        var terminal=new (string Field,SqlWriteValue Value)[]
        {
            ("system_id",SqlWriteValue.From(native.System)),("parent_id",SqlWriteValue.From(native.Parent)),
            ("stage_src",SqlWriteValue.From(native.StageSource)),("stage_source_owner",SqlWriteValue.From(native.SourceOwner)),
            ("out_of_kp",SqlWriteValue.From(native.Outside)),("name",native.Name),("unit",native.Unit),("extra_json",native.Extra)
        };
        if(!terminal.All(e=>expected.TryGetValue(e.Field,out var before) &&
            (e.Field==target.Field?delta.After:before).Equals(e.Value))) return false;

        // A forward command includes the catalog original; its own history
        // inverse instead includes a prior operation/fingerprint. The actual
        // confirmed artifact supplies both catalog IDs in either direction.
        bool forward=expected.ContainsKey("catalog_item_id");
        if(forward ? expected.Count!=terminal.Length+1 : expected.Count!=terminal.Length+2 ||
            !expected.ContainsKey("identity_history_operation") || !expected.ContainsKey("identity_history_fingerprint")) return false;
        try
        {
            var proof=text.DecodeProof(receipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(command.Intent));
            return proof.Count==1 && proof.TryGetValue(target.Id,out var catalog) &&
                (!forward || expected["catalog_item_id"].MatchesNative(catalog.Before)) &&
                native.Catalog.MatchesNative(catalog.After);
        }
        catch(System.IO.InvalidDataException) { return false; }
    }

    private bool LinkedCompanyEstimateTextHistoryCurrent((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step)
    {
        if(!IsLinkedCompanyEstimateTextHistory(step.Command) || _inlineStagesOn ||
            _estimate is not {Locked:false} document || _doc is not {} metadata ||
            _scopedEstimateIdentity is not {} original || original.Nonce!=_scopedReadNonce ||
            _scopedCursor is not {IsPartial:false} cursor || !ReferenceEquals(_scopedIdentityCursor,cursor) ||
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor)!=true || _scopedFeedCursor.Version!=cursor.Version ||
            (_scopedAttachFloor is not null && !cursor.IsCompletedContinuationOf(_scopedAttachFloor)) ||
            !FinancialBasisCurrent(_scopedEstimateFinancial,cursor) || _scopedEstimateFinancial is not {} basis ||
            _scopedFeedKinds?.Contains(step.Command.Adapter.Kind)!=true) return false;
        var target=step.Command.Intent.Changes[0].Target;
        // A history ticket belongs to its immutable document row even if it is
        // now scrolled out, filtered or not selected. No editor is manufactured.
        if(document.PositionsInOrder.FirstOrDefault(row=>row.Id==target.Id) is not {} row ||
            !LinkedCompanyEstimateTextNative(original,basis.Original,row,metadata,document.Form,target.Field) ||
            !LinkedCompanyTextTerminal(original,step.Command,step.Result,_scopedSession)) return false;
        var native=original.Rows[target.Id];
        return basis.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,target.Id,"name"),out var name) &&
            basis.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,target.Id,"unit"),out var unit) &&
            native.Name.Equals(name) && native.Unit.Equals(unit);
    }

    // One owner/cursor and the same exact native number on the parent and
    // mounted tab. No displayed rounding or transient preview is a write original.
    private SqlScopedNumericCell? MixedRootNumber(string mode,long id,string? field)
    {
        if(!SqlEstimateIdentityCommand.IsPlainTextNumberField(field) ||
            _scopedCells?.Numbers.GetValueOrDefault((id,field!)) is not {} parent)return null;
        var local=mode switch
        {
            "estimate"=>parent,
            "materials"=>_scopedMaterialsCells?.Numbers.GetValueOrDefault((id,field!)),
            "summary"=>_scopedSummaryNumbers?.Numbers.GetValueOrDefault((id,field!)),
            _=>null
        };
        return local is not null && SqlPlainPositionRead.SameIdentity(local.Identity,parent.Identity) &&
            local.Value.Equals(parent.Value) && local.FormulaEvidence.Equals(parent.FormulaEvidence)
            ? local:null;
    }

    private bool OrdinaryMixedRootLane(ScopedCellBurst burst,SqlEstimateIdentityOriginal source,string mode) =>
        mode==_visibleEstimateMode && (mode=="estimate" || mode=="materials" && _materialsMode=="kp" || mode=="summary" && _summaryMode=="kp") &&
        OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && source.Owner.CompanyId is null && ReferenceEquals(source,_scopedEstimateIdentity) &&
        ReferenceEquals(_scopedIdentityCursor,burst.Cursor) && burst.Arrival is null && burst.AdoptedPrefix is null &&
        (mode=="estimate"?burst.CostTabOwner is null:burst.CostTabOwner is not null) &&
        ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
        burst.CompanyRows is null && burst.PurchasePair is null && !burst.AddressedPurchaseLane && burst.FinancialRootBasis is null && burst.LinkedPriceSeries is null &&
        burst.Accepted.Count is >0 and <=SqlWriteQueueMode.MaxPendingCommands;

    private bool ConfirmedMixedRootLane(ScopedCellBurst burst,SqlEstimateIdentityOriginal source,string mode) =>
        !burst.Running && burst.Accepted.Count<SqlWriteQueueMode.MaxPendingCommands && OrdinaryMixedRootLane(burst,source,mode);

    private bool ConfirmedRootNumbersBeforeText(ScopedCellBurst burst,SqlEstimateIdentityOriginal source,long nextId,string mode)
    {
        if(!ConfirmedMixedRootLane(burst,source,mode))return false;
        var seen=new HashSet<long>();
        return burst.Accepted.All(a=>(a.Id!=nextId || burst.Accepted.Count==1 &&
                (mode!="summary" || ConfirmedSummaryNumberDraft(a) is not null)) && seen.Add(a.Id) && OwnCellReceipt(burst,a) &&
            MixedRootNumber(mode,a.Id,a.Field) is {} cell &&
            SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,a.Command,a.Completion.Result.ScopedResult,cell,_scopedSession,
                allowProtectedFormula:true));
    }

    private static string? OrdinaryRootNoteField(string mode) => mode switch {"estimate"=>"note","materials"=>"cost_note",_=>null};

    private SqlNoteWriteBaseline? MixedRootNote(string mode,long id)
    {
        var note=mode switch
        {
            "estimate"=>_scopedCells?.Notes.GetValueOrDefault(id),
            "materials"=>_scopedMaterialsCells?.AdditionalText.GetValueOrDefault((id,"cost_note")),
            _=>null
        };
        return note is not null && _scopedEstimateIdentity is {} source && SqlEstimateIdentityCommand.MatchesPlainRootNote(source,note) &&
            (mode=="estimate" || MixedRootNumber(mode,id,"price") is {} sale && SqlPlainPositionRead.SameIdentity(note,sale.Identity))?note:null;
    }

    private RootInput? IndependentRootInput(SqlEstimateIdentityOriginal source,
        string mode,SqlWritePreparedCommand command,long id,string? field,SqlScopedNumericCell? currentNumber=null)
    {
        using var timing=GridEditInteraction.MeasureEstimateRowInputPhase("independent_root_capture");
        if(mode=="estimate" && field=="cost_color" && command.Adapter is SqlSchema32NoteCommand {IsIndependentEstimatePalette:true})
            return _scopedCells is {} c && RootInput.CapturePalette(source,command,c.AdditionalText) is {} p && p.Position==id?p:null;
        Func<string,IDisposable?>? phase=timing is null?null:GridEditInteraction.MeasureEstimateRowInputPhase;
        var text=field==OrdinaryRootNoteField(mode)?MixedRootNote(mode,id):
            mode=="estimate" && field=="cost_color" && command.Adapter is SqlSchema32NoteCommand {IsDirectEstimateColor:true} ?
                _scopedCells?.AdditionalText.GetValueOrDefault((id,field)) : null;
        return RootInput.Capture(source,command,id,currentNumber??MixedRootNumber(mode,id,field),text,phase:phase);
    }

    // Owned by the document/cursor and the actual FIFO slots, not the most
    // recently visited cost tab. The destination proves its own native input;
    // an already accepted original does not have to exist on that destination.
    private sealed record AcceptedIndependentRootProof(SqlEstimateIdentityOriginal Source,
        ScopedCells Parent,RootInput.Prefix Prefix)
    {
        internal (string Mode,ScopedCells Local,RootInput.Prefix Prefix)? Offered {get;set;}
    }

    private AcceptedIndependentRootProof? AcceptedRootProofOwner(ScopedCellBurst burst,SqlEstimateIdentityOriginal source) =>
        burst.AcceptedRootProof is {} proof && ReferenceEquals(proof.Source,source) &&
        ReferenceEquals(proof.Parent,_scopedCells) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) ? proof : null;

    private ScopedCells? PendingRootLocal(string mode)=>mode switch
    {
        "estimate"=>_scopedCells,"materials"=>_scopedMaterialsCells,"summary"=>_scopedSummaryNumbers,_=>null
    };

    private bool IndependentRootCurrent(ScopedCellBurst burst,ScopedCellInput item,RootInput? input,int index,bool confirmed)
    {
        if(!ScopedQueueIntentCurrent(item.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            !PendingOrConfirmedPrice(item) || input is null || !ReferenceEquals(input.Command,item.Command) || input.Position!=item.Id)return false;
        if(item.Completion.IsCompleted || confirmed || index<(burst.SupersededOwnRead?.Count??0))
            return OwnCellReceipt(burst,item) && input.Confirmed(item.Completion.Result.ScopedResult,_scopedSession);
        return item.ConfirmedReceipt is null;
    }

    private RootInput.Prefix? CurrentAcceptedRootProof(ScopedCellBurst burst,SqlEstimateIdentityOriginal source,bool confirmed)
    {
        if(AcceptedRootProofOwner(burst,source) is not {} proof || proof.Prefix.Inputs.Count!=burst.Accepted.Count)return null;
        var index=0;
        foreach(var input in proof.Prefix.Inputs)
        {
            // Every real ticket is still checked, including the exact own
            // receipt once it finishes. The immutable SQL scope fold is not
            // rebuilt when a command completes or another tab becomes visible.
            if(!IndependentRootCurrent(burst,burst.Accepted[index],input,index++,confirmed))return null;
        }
        return proof.Prefix;
    }

    private void RetainAcceptedIndependentRoot(ScopedCellBurst burst,ScopedCellInput item,string mode)
    {
        using var timing=GridEditInteraction.MeasureEstimateRowInputPhase("independent_root_retain");
        using var ownerTiming=GridEditInteraction.MeasureEstimateRowInputPhase("independent_root_retain_owner");
        if(_scopedEstimateIdentity is not {} source || !OrdinaryMixedRootLane(burst,source,mode) ||
            _scopedCells is not {} parent || PendingRootLocal(mode) is not {} local)
        { burst.AcceptedRootProof=null;return; }
        ownerTiming?.Dispose();
        var preceding=AcceptedRootProofOwner(burst,source);
        // The exact explicit palette opening was already prepared off-thread.
        // Never rebuild its full native set on the Dispatcher after reservation.
        if(mode=="estimate" && burst.Accepted.Count==1 && preceding?.Prefix.Inputs is [var palette] &&
            palette.IsPalette && palette.Position==item.Id && item.Field=="cost_color" &&
            ReferenceEquals(palette.Command,item.Command))return;
        var prior=burst.Accepted.Count==1 ? RootInput.Prefix.Empty :
            preceding?.Prefix.Inputs.Count==burst.Accepted.Count-1 ? preceding.Prefix : null;
        RootInput.Prefix? next=null;
        if(prior is not null)
        {
            // Admission still needs the actual command, source and the visible
            // target's immutable original. Preserve the existing speculative
            // literal optimization only while that same target owner is held.
            var original=MixedRootNumber(mode,item.Id,item.Field);
            if(preceding?.Offered is {} offered && offered.Mode==mode && ReferenceEquals(offered.Local,local) &&
                offered.Prefix.Inputs.Count==burst.Accepted.Count &&
                offered.Prefix.Inputs[^1].MatchesPendingLiteral(source,item.Command,item.Id,original))
                next=offered.Prefix;
            else if((burst.CrossNoteSeries is {} cross && ReferenceEquals(cross.Origin.Identity,source) &&
                ReferenceEquals(cross.Target.Command,item.Command) ? cross.Target :
                IndependentRootInput(source,mode,item.Command,item.Id,item.Field,original)) is {} own)
                next=prior.Append(own);
        }
        // Unlike a speculative offer, this proof is installed only after the
        // actual slot was added to Accepted. SQL may already have completed;
        // CurrentAcceptedRootProof still requires its positive own receipt.
        burst.AcceptedRootProof=next is null?null:new(source,parent,next);
    }

    // Capture only the current common FIFO's actual commands and originals.
    // Pending distinct roots do not depend on a prior ACK; the executing FIFO
    // still serializes every membership fence and stops at an uncertain result.
    private RootInput.Prefix? IndependentRootSeries(ScopedCellBurst burst,string mode,bool confirmed=false)
    {
        using var timing=GridEditInteraction.MeasureEstimateRowInputPhase("independent_root_prefix");
        if(_scopedEstimateIdentity is not {} source || !OrdinaryMixedRootLane(burst,source,mode) ||
            mode!="estimate" && (HasDirectColorPrefix(burst) || HasManualAreaPrefix(burst)) ||
            burst.SupersededOwnRead is {} lease && (!InputVisitCurrent(lease) || lease.Count<1 || lease.Count>burst.Accepted.Count))return null;
        if(AcceptedRootProofOwner(burst,source) is not null)
            return CurrentAcceptedRootProof(burst,source,confirmed);
        // Keep the existing guarded reader for a specialized/older handoff
        // that did not retain every actual slot. No new permission follows
        // from the absence of the immutable prefix.
        var inputs=new List<RootInput>(burst.Accepted.Count);
        foreach(var item in burst.Accepted)
        {
            var input=burst.CrossNoteSeries is {} cross
                ? ReferenceEquals(cross.Origin.Identity,source) && burst.Accepted.Count==2
                    ? ReferenceEquals(cross.Origin.First,item) ? cross.Origin.Native :
                        ReferenceEquals(cross.Target.Command,item.Command) ? cross.Target : null
                    : null
                : IndependentRootInput(source,mode,item.Command,item.Id,item.Field);
            if(!IndependentRootCurrent(burst,item,input,inputs.Count,confirmed))return null;
            inputs.Add(input!);
        }
        return RootInput.Prefix.Capture(inputs);
    }

    private RootInput[]? IndependentRootPrefix(ScopedCellBurst burst,string mode,bool confirmed=false)=>
        IndependentRootSeries(burst,mode,confirmed)?.Inputs.ToArray();

    private bool IndependentRootCandidate(ScopedCellBurst burst,long id,string? field,string mode,bool confirmed=false)
    {
        using var timing=GridEditInteraction.MeasureEstimateRowInputPhase("independent_root_candidate");
        return burst.Accepted.Count<SqlWriteQueueMode.MaxPendingCommands && _scopedEstimateIdentity is {} source &&
            IndependentRootSeries(burst,mode,confirmed) is {} prefix && !prefix.ContainsPosition(id) &&
            (field is "name" or "unit" ? SqlEstimateIdentityCommand.SupportsCostTabRootText(source,id,field) && !source.HasChildren(id) :
                field==OrdinaryRootNoteField(mode) ? MixedRootNote(mode,id) is not null :
                MixedRootNumber(mode,id,field) is {} target && SqlEstimateIdentityCommand.SupportsIndependentRootNumber(source,target));
    }

    private bool CanAppendIndependentRootInput(ScopedCellBurst burst,SqlWritePreparedCommand next,string mode)
    {
        using var timing=GridEditInteraction.MeasureEstimateRowInputPhase("independent_root_can_append");
        if(_scopedEstimateIdentity is not {} source || next.Intent.Changes.LastOrDefault()?.Target is not {Entity:SqlWriteEntity.Position} target ||
            IndependentRootSeries(burst,mode) is not {} prior)return false;
        var retained=AcceptedRootProofOwner(burst,source);
        var owner=ReferenceEquals(retained?.Prefix,prior)?retained:null;
        var original=MixedRootNumber(mode,target.Id,target.Field);
        var local=PendingRootLocal(mode);
        if(owner?.Offered is {} offered && offered.Mode==mode && ReferenceEquals(offered.Local,local) &&
            offered.Prefix.Inputs.Count==prior.Inputs.Count+1 &&
            offered.Prefix.Inputs[^1].MatchesPendingLiteral(source,next,target.Id,original))return true;
        if(IndependentRootInput(source,mode,next,target.Id,target.Field,original) is not {} input)return false;
        RootInput.Prefix? appended;
        using(GridEditInteraction.MeasureEstimateRowInputPhase("independent_root_suffix_scope_fold"))
            appended=prior.Append(input);
        if(appended is null)return false;
        // Only immutable speculative native proof. The actual slot and current
        // destination's original are rechecked when it is accepted.
        if(owner is not null)owner.Offered=local is not null && input.MatchesPendingLiteral(source,next,target.Id,original)?(mode,local,appended):null;
        return true;
    }

    // Only the exact acknowledged predecessor may release its old read lease.
    // The following editor still has to prepare its actual native command,
    // including the updated label/catalog when it writes a note on that root.
    private bool ConfirmedMixedNoteEditor(ScopedCellBurst burst,long id,string? field,string mode)
    {
        if(OrdinaryRootNoteField(mode) is not {} noteField || _scopedEstimateIdentity is not {} source ||
            !ConfirmedMixedRootLane(burst,source,mode) || burst.Accepted is not [var head] || !OwnCellReceipt(burst,head))return false;
        var result=head.Completion.Result.ScopedResult;
        if(field==noteField && MixedRootNote(mode,id) is {} note)
            return MixedRootNumber(mode,head.Id,head.Field) is {} number && SqlEstimateIdentityCommand.IsConfirmedPlainRootNumber(source,head.Command,result,number,_scopedSession,true) ||
                SqlEstimateIdentityCommand.RebaseConfirmedTextNote(source,head.Command,result,note,_scopedSession) is not null;
        return head.Field==noteField && MixedRootNote(mode,head.Id) is {} prior &&
            SqlEstimateIdentityCommand.IsConfirmedPlainRootNote(source,head.Command,result,prior,_scopedSession) &&
            (field is "name" or "unit" ? SqlEstimateIdentityCommand.SupportsCostTabRootText(source,id,field) && !source.HasChildren(id) :
                MixedRootNumber(mode,id,field) is not null);
    }

    private bool CanAppendConfirmedMixedNote(ScopedCellBurst burst,SqlWritePreparedCommand next,string mode)
    {
        if(burst.SupersededOwnRead is not {} lease || !InputVisitCurrent(lease) || burst.Accepted is not [var head] ||
            _scopedEstimateIdentity is not {} source || OrdinaryRootNoteField(mode) is not {} noteField ||
            next.Intent.Changes.LastOrDefault()?.Target is not {Entity:SqlWriteEntity.Position} target ||
            !ConfirmedMixedNoteEditor(burst,target.Id,target.Field,mode))return false;
        var noteFirst=head.Field==noteField;
        if(MixedRootNote(mode,noteFirst?head.Id:target.Id) is not {} note)return false;
        var result=head.Completion.Result.ScopedResult;
        if(noteFirst && target.Field is ("name" or "unit"))return SqlEstimateIdentityCommand.CanFollowConfirmedNoteWithText(source,head.Command,result,next,note);
        if(!noteFirst && head.Field is ("name" or "unit"))return SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNote(source,head.Command,result,next,note);
        return MixedRootNumber(mode,noteFirst?target.Id:head.Id,noteFirst?target.Field:head.Field) is {} number &&
            SqlEstimateIdentityCommand.CanFollowConfirmedNoteNumber(source,head.Command,result,next,note,number,noteFirst);
    }

    private SqlNoteWriteBaseline MixedNoteWriterOriginal(string mode,SqlNoteWriteBaseline note)
    {
        if(_scopedCellBurst is not {SupersededOwnRead:{} lease,Accepted:[var head]} burst ||
            head.Id!=note.PositionId || head.Command.Adapter is not SqlEstimateIdentityCommand)return note;
        if(!InputVisitCurrent(lease) || _scopedEstimateIdentity is not {} source || !ConfirmedMixedNoteEditor(burst,note.PositionId,note.Field,mode) ||
            SqlEstimateIdentityCommand.RebaseConfirmedTextNote(source,head.Command,head.Completion.Result.ScopedResult,note,_scopedSession) is not {} rebased)
            throw new SqlWriteDependencyException("Не подтверждены реквизиты строки для примечания.");
        return rebased;
    }

    private SqlEstimateIdentityCommand CreateMixedAwareRootText(SqlEstimateIdentityOriginal source,long id,string field,string input,string mode)
    {
        var operation=Guid.NewGuid();var costTab=mode!="estimate";
        if(_scopedCellBurst is {SupersededOwnRead:{} lease,Accepted:[var number]} burst && number.Id==id && number.Command.Adapter is SqlPurchasePriceKeyCommand)
        {
            if(!InputVisitCurrent(lease) || !ConfirmedRootNumbersBeforeText(burst,source,id,mode) ||
                MixedRootNumber(mode,id,number.Field) is not {} prior)
                throw new SqlWriteDependencyException("Не подтверждена исходная формула строки.");
            return SqlEstimateIdentityCommand.CreateAfterConfirmedNumber(source,id,field,input,operation,_scopedSession,costTab,
                number.Command,number.Completion.Result.ScopedResult,prior);
        }
        return costTab?SqlEstimateIdentityCommand.CreateCostTabRootText(source,id,field,input,operation,_scopedSession):
            SqlEstimateIdentityCommand.Create(source,field,[id],input,operation,_scopedSession);
    }

    private bool ProtectedOrdinaryCostQuantity(SqlScopedNumericCell cell,string mode) =>
        cell.Field==SqlPositionNumericField.Quantity && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null &&
        _scopedEstimateIdentity is {EstimateCells:true} source && source.Owner.CompanyId is null && !source.HasChildren(cell.PositionId) &&
        SqlEstimateIdentityCommand.SupportsCostTabRootText(source,cell.PositionId,"name") &&
        MixedRootNumber(mode,cell.PositionId,"qty") is {} current && ReferenceEquals(current,cell);

    // A same-row numeric editor needs its new native catalog identity, not
    // just the displayed label. Admit only the exact one acknowledged text root.
    private bool ConfirmedRootTextsBeforeNumber(ScopedCellBurst burst,long id,string? field,string mode) =>
        _scopedEstimateIdentity is {} source && ConfirmedMixedRootLane(burst,source,mode) &&
        MixedRootNumber(mode,id,field) is {} number && source.Rows.ContainsKey(id) && !source.HasChildren(id) &&
        OrdinaryIdentityTextPrefix(burst) && burst.Accepted.All(a=>(a.Id!=id || burst.Accepted.Count==1 &&
            (mode!="summary" || ConfirmedSummaryTextDraft(a) is not null)) && OwnCellReceipt(burst,a) &&
            SqlEstimateIdentityCommand.RebaseConfirmedTextNumber(source,a.Command,a.Completion.Result.ScopedResult,number,_scopedSession) is not null);

    // All three ordinary physical-root editors use the same typed factory.
    // The existing cost-root price/quantity and estimate formula flags remain
    // distinct; neither the text receipt nor its preview changes those guards.
    private static SqlPurchasePriceKeyCommand CreateDirectScopedRootNumber(string nonce,SqlScopedNumericCell cell,Guid operation,
        Guid session,string input,bool directCostPrice=false,bool estimateFormula=false,bool protectCostQuantity=false,bool clearPrice=false)
    {
        using var timing=GridEditInteraction.MeasureEstimateRowInputPhase("estimate_create_direct_number");
        Func<string,IDisposable?>? phase=timing is null?null:GridEditInteraction.MeasureEstimateRowInputPhase;
        return directCostPrice?SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,operation,session,input,phase:phase):
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,operation,session,input,requireInEstimate:true,
                clearMaterialsPrice:clearPrice,formulaCreationFromEstimateEditor:estimateFormula,protectCostTabQuantity:protectCostQuantity,phase:phase);
    }

    private SqlWritePreparedCommand? PrepareConfirmedMixedNumber(string mode,long id,string? field,string input)
    {
        if(_scopedCellBurst is not {SupersededOwnRead:{} lease,Accepted:[var text]} burst ||
            text.Id!=id || text.Command.Adapter is not SqlEstimateIdentityCommand || !SqlEstimateIdentityCommand.IsPlainTextNumberField(field))return null;
        if(!InputVisitCurrent(lease) || _scopedEstimateIdentity is not {} source || !ConfirmedRootTextsBeforeNumber(burst,id,field,mode) ||
            MixedRootNumber(mode,id,field) is not {} prior ||
            SqlEstimateIdentityCommand.RebaseConfirmedTextNumber(source,text.Command,text.Completion.Result.ScopedResult,prior,_scopedSession) is not {} rebased)
            throw new SqlWriteDependencyException("Не подтверждены реквизиты строки для следующей числовой правки.");
        var adapter=CreateDirectScopedRootNumber(burst.Nonce,rebased,Guid.NewGuid(),_scopedSession,input,
            directCostPrice:mode!="estimate" && field is ("price" or "purchase_price"),
            estimateFormula:mode=="estimate" || field=="qty",protectCostQuantity:mode!="estimate");
        return SqlWriteExecutor.Prepare(adapter.Intent,adapter);
    }

    // The common calculator receives only the exact detached identity of this
    // confirmed text + prepared number. Do not modify the published grid/DTO,
    // nor treat the derived owner as a new SQL or navigation witness.
    private SqlEstimateIdentityCommand.ConfirmedTextNumberProjection? CaptureMixedTextNumberProjection(string mode,SqlWritePreparedCommand? writer)
    {
        if(writer is null || _scopedCellBurst is not {SupersededOwnRead:{} lease,Accepted:[var text,var number]} burst ||
            !ReferenceEquals(number.Command,writer) || text.Id!=number.Id || number.Field is not ("qty" or "price") ||
            lease.Mode!=mode || !InputVisitCurrent(lease) || !ReferenceEquals(burst.Document,_estimate) ||
            !ReferenceEquals(burst.Cursor,_scopedCursor) || !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) ||
            !OwnCellReceipt(burst,text) || !PendingOrConfirmedPrice(number) || _scopedEstimateIdentity is not {} source ||
            MixedRootNumber(mode,number.Id,number.Field) is not {} prior)return null;
        return SqlEstimateIdentityCommand.ConfirmedTextNumberProjection.Capture(source,text.Command,text.Completion.Result.ScopedResult,
            prior,writer,_scopedSession);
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
              burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands &&
              ((resumingRead || burst.SupersededOwnRead is not null) &&
                    (ConfirmedRootNumbersBeforeText(burst,original,id,mode) || ConfirmedMixedNoteEditor(burst,id,field,mode) ||
                        IndependentRootCandidate(burst,id,field,mode,confirmed:resumingRead)) ||
                !burst.Accepted.Any(a=>a.Id==id) && (linkedEstimate
                    ? burst.CompanyRows is null && burst.PurchasePair is null && burst.CostTabOwner is null &&
                        (!resumingRead || !burst.Running) && OrdinaryIdentityTextPrefix(burst,id)
                    : !resumingRead && burst.SupersededOwnRead is null ||
                        (!resumingRead || !burst.Running) && OrdinaryIdentityTextPrefix(burst,id) &&
                        SqlEstimateIdentityCommand.SupportsCostTabRootText(original,id,field) && !original.HasChildren(id)))
            : !resumingRead && ScopedEstimateReady(document);
    }

    private void QueueMaterialsCostTabIdentity(ScopedMaterialsEditor editor, SqlEstimateIdentityOriginal original, string input)
    {
        var row = editor.Row;
        var mode = _materialsMode;
        var parent = row.Parent;
        var observed = _materialsFeedObserved;
        bool estimateLabel=mode=="same" && editor.Field is ("name" or "unit");
        var generation = _materialsLoadVersion;
        var order = _materialsOrderVersion;
        var owner = _scopedCursor;
        bool Current() => _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
            editor.Visit == _materialsFeedVisit && generation == _materialsLoadVersion && order == _materialsOrderVersion &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) &&
            ReferenceEquals(observed, _materialsFeedObserved) && ReferenceEquals(editor.Snapshot, _materialsData) &&
            (estimateLabel ? ReferenceEquals(original,MaterialsEstimateLabel(row,editor.Field,editor.Cursor)) &&
                (row.IsGroup?row.MemberIds.AsSpan().SequenceEqual(editor.Ids):editor.Ids is [var id] && id==row.PositionId) :
                ReferenceEquals(original, MaterialsCostTabIdentity(row, editor.Field, editor.Cursor))) &&
            mode == _materialsMode && ReferenceEquals(parent, row.Parent) && MaterialsGrid is {} grid && GridSelectionScope.IsCurrentRow(grid, row) &&
            !_materialsLoading && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending;
        if (editor.Field=="qty") _ = SubmitMaterialsAreaQuantityAsync(editor,original,input,Current);
        else _ = SubmitCostTabRootIdentityAsync(original, row.PositionId, editor.Field, input, row.Name, row, Current,
            groupMembers:estimateLabel?editor.Ids:null);
    }

    private async Task SubmitCostTabRootIdentityAsync(SqlEstimateIdentityOriginal original, long id, string field,
        string input, string name, object row, Func<bool> capturedTab, long[]? groupMembers = null,
        CostSummaryData? groupData = null)
    {
        var snapshot = _estimate;
        var session = _scopedSession;
        var connection = _sqlConnectionString;
        var metadata = _doc;
        var cursor = _scopedCursor;
        var window = Window.GetWindow(this);
        var label = (_visibleEstimateMode == "summary" ? "Сводная: " : "Материалы: ") + name;
        var ids = groupMembers ?? [id];
        var recovery = _cellRecovery.Begin(ids, field, input, name);
        var materialKey=row is MaterialsRow {IsGroup:true} material ? EstimateGroups.Key(name,material.Unit) : null;
        var groupUnit = groupMembers is not null && row is SummaryRow group ? group.Unit : null;
        var relatedGraph=groupMembers is not null && FinancialBasisCurrent(_scopedEstimateFinancial,cursor) &&
            _scopedEstimateFinancial is {} graph && graph.Original.Identity==original.Owner ? graph.Original.Graph:null;
        var groupSource=groupMembers is not null && row is SummaryRow merged && groupMembers.AsSpan().SequenceEqual(merged.MemberIds)
            ? CaptureSummaryGroupNativeSource(original,merged,groupData):null;
        bool DirectGroupCurrent() => groupSource is {} source && row is SummaryRow current &&
            groupMembers!.AsSpan().SequenceEqual(current.MemberIds) &&
            CaptureSummaryGroupNativeSource(original,current,groupData) is {} next &&
            ReferenceEquals(source.Writer,next.Writer) && ReferenceEquals(source.Parent,next.Parent) &&
            ReferenceEquals(source.Display,next.Display) && source.Generation==next.Generation;
        var singleton=groupMembers is null && row is SummaryRow same && _summaryMode=="same"
            ? SummarySingletonSource(original,same,field):null;
        var samePhysical = groupMembers is null && row is SummaryRow && _summaryMode=="same";
        bool SingletonCurrent()=>!samePhysical || singleton is not null && row is SummaryRow present &&
            SummarySingletonSource(original,present,field) is {} next && ReferenceEquals(singleton.Writer,next.Writer) &&
            ReferenceEquals(singleton.Parent,next.Parent) && ReferenceEquals(singleton.Display,next.Display) && singleton.Generation==next.Generation;
        var directGroupPrepared=false;
        var preparing = false;
        Action<PendingCellOutcome>? preview = null;
        bool Current() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            snapshot is { Locked: false } && (!snapshot.MoneyFromStages || groupMembers is not null && relatedGraph is {HasCompleteNativeSnapshot:true,HasOtherContract:true}) && ReferenceEquals(snapshot, _estimate) &&
            session == _scopedSession && connection == _sqlConnectionString && original.Nonce == _scopedReadNonce &&
            ReferenceEquals(metadata, _doc) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(original, _scopedEstimateIdentity) && ReferenceEquals(window, Window.GetWindow(this)) &&
            capturedTab() && SingletonCurrent() && (!directGroupPrepared || DirectGroupCurrent());
        try
        {
            if (_scopedWritePending || snapshot is null || !ScopedEstimateReady(snapshot) || !Current())
                throw new SqlWriteDependencyException("Изменился исходный редактор.");
            if (SqlServerDatabase.ValidateCellInput(field, input, out _, out var trimmed, out _) is { } error)
                throw new ArgumentException(error);
            // A Same singleton is a physical row, not a bulk rename. Keep
            // this exact source alive through preparation and recheck it at
            // admission; don't substitute the older generic company writer.
            if(singleton is not null && (EstimateStatistics.IsWorkName(field=="name"?trimmed:name) ||
                Area.AutoArea(field=="name"?trimmed:name,field=="unit"?trimmed:((SummaryRow)row).Unit).Value is not null))
                throw new SqlWriteDependencyException("Изменение типа строки в группе недоступно.");
            _scopedWritePending = true;
            preparing = true;
            preview = BeginCostTabIdentityPreview(row, field, trimmed);
            // All group preparation, including the fallback's native-proof
            // classification, runs off the Dispatcher. The original owner is
            // rechecked before admission; the actual writer still rechecks SQL.
            async Task<SqlWritePreparedCommand> PrepareGroupAsync()
            {
                if(row is MaterialsRow)
                {
                    var rename=SqlEstimateIdentityCommand.Create(original,field,ids,input,Guid.NewGuid(),session,materialKey);
                    return SqlWriteExecutor.Prepare(rename.Intent,rename);
                }
                var direct=groupSource is {} source && groupData is not null && cursor is not null
                    ? SqlEstimateIdentityCommand.PrepareFinancialSummaryGroupText(original,groupData,ids,name,groupUnit??"",field,input,
                        connection,cursor,session,source.Writer.Original,source.Writer.FinancialRoots!,source.Writer.Cursor,
                        source.Parent.Original,source.Parent.FinancialRoots!,source.Parent.Cursor,source.Display,ids):null;
                if(direct is not null)
                {
                    directGroupPrepared=true;
                    StartupTrace.LiveMark("live_ui_summary_group_identity_prepared_native");
                    return direct;
                }
                if(groupData is null)throw new SqlWriteDependencyException("Недоступен исходный снимок группы.");
                if(cursor is not null && SqlEstimateIdentityCommand.RequiresSummaryGroupNativeProof(original,groupData,ids,field,input,relatedGraph))
                    return await SqlEstimateIdentityCommand.PrepareSummaryGroupTextAsync(connection,original,groupData,ids,name,groupUnit??"",field,input,cursor,session,relatedGraph);
                var command=SqlEstimateIdentityCommand.CreateSummaryGroupText(original,groupData,ids,name,groupUnit??"",field,input,Guid.NewGuid(),session);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            }
            var prepared = groupMembers is not null ? await Task.Run(PrepareGroupAsync)
                : singleton is null && row is SummaryRow && _costSummaryData is { } data && cursor is not null &&
                SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(original,data,id,field,input)
                ? await SqlEstimateIdentityCommand.PrepareCostTabFamilyTextAsync(connection,original,data,id,field,input,cursor,session)
                : await Task.Run(() =>
            {
                var command = singleton is {} actual
                    ? SqlEstimateIdentityCommand.CreateFinancialRootText(original,actual.Writer.Original,actual.Writer.FinancialRoots!,id,field,input,Guid.NewGuid(),session)
                    : SqlEstimateIdentityCommand.CreateCostTabRootText(original, id, field, input, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            _scopedWritePending = false;
            preparing = false;
            if (!Current())
                throw new SqlWriteDependencyException("Данные изменились во время подготовки. Ввод не отправлен.");
            if (row is SummaryRow) preview = WithSummaryText(preview, prepared);
            // The common owner has already counted this one edit when it calls
            // the gate; check the captured publication, not idle readiness.
            await SubmitScopedCellAsync(prepared, ids, label, field, input,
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
