using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Runtime.CompilerServices;
using System.IO;
using FinancialReservation = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries.Reservation;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CostGroupKey(SqlCostGroupMode Mode,long System,string Name,string Unit,string? Supplier=null)
    {
        internal bool Matches(long system,string? name,string? unit,string? supplier=null)=>Mode==SqlCostGroupMode.System ? system==System :
            Mode==SqlCostGroupMode.Supplier ? string.Equals(Supplier,supplier,StringComparison.Ordinal) :
            (Mode!=SqlCostGroupMode.SupplierSame || string.Equals(Supplier,supplier,StringComparison.Ordinal)) &&
            MaterialsMerge.IdentityKey(name,unit)==(Name,Unit);
    }

    private static CostGroupKey? SummaryGroupKey(SummaryRow row,string mode)
    {
        if(mode=="kp" && row.Kind=="system" && row.SystemId>0 && row.SupplierGroupKey is null)
            return new(SqlCostGroupMode.System,row.SystemId,"","");
        if(mode=="sup" && row.Kind=="system" && row.SupplierGroupKey is {} supplier)
            return new(SqlCostGroupMode.Supplier,0,"","",supplier);
        if(mode!="same" || row.Kind!="pos")return null;
        var (name,unit)=MaterialsMerge.IdentityKey(row.Name,row.Unit);
        return new(SqlCostGroupMode.Same,0,name,unit);
    }

    // Immutable complete selected members occupy the existing FIFO lane before
    // CPU preparation. The native selector checks that exact membership again.
    private sealed record CostGroupReservation(CostGroupKey? Key,long[] MemberIds,ScopedCells Originals,string Field,string Input,
        object Row,
        CellEditRecoveryLedger.Attempt Recovery)
    {
        internal SqlWritePreparedCommand? Prepared { get; set; }
        // A genuine company scalar is an existing FinancialRootSeries token,
        // never a fabricated one-member group or a second SQL writer.
        internal ScopedFinancialBasis? FinancialBasis {get;init;}
        internal FinancialReservation? FinancialReservation {get;init;}
        // Only the forward positive Same anchor and its independent qty
        // slots carry this exact opening-role witness.
        internal SummaryGroupNativeSource? SameNumericSource {get;init;}
        internal bool RefusedBeforeTicket {get;set;}
        internal long[]? FullMembership { get; set; }
        internal SqlWritePreparedCommand[]? ConflictFreePrefix { get; set; }
        internal int SummarySlot { get; init; } = -1;
        internal bool SummaryMarkup { get; init; }
        internal bool SummaryMissingMayChange {get;init;}
        internal SummaryRow[]? SummaryMissingChildren {get;init;}
        internal bool OrderedMaterialRate {get;init;}
        internal bool SerialWorkRepeat {get;init;}
        internal CompleteSystemWorkOpening? WorkOpening {get;init;}
        internal long[]? MaterialDisplayMembers {get;init;}
        // Latest actual predecessor per material key; only this exact same
        // selector is permitted to serialize a conflicting prepared scope.
        internal ScopedCellInput[] SerialPredecessors { get; set; } = [];
    }
    private sealed class CostGroupLane(string mode,Func<bool> owner)
    {
        internal string Mode { get; } = mode;
        internal Func<bool> Owner { get; } = owner;
        internal ScopedFinancialBasis? CompanyBasis {get;init;}
        // The positive Same lane anchors this exact supplier publication.
        // Each forward scalar still owns its own retained or vacant role.
        // Reverse promotion retains its separate two-entry shape.
        internal IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? RetainedSameSuppliers {get;init;}
        internal List<CostGroupReservation> Reservations { get; } = new();
        internal string? RefusedTailError {get;set;}
        internal HashSet<long> Members { get; } = new();
        internal HashSet<long> FullMembers { get; } = new();
        internal bool StartsPreparedEstimate {get;init;}
        internal InitialEstimateGroupFallback? InitialFallback {get;set;}
    }

    // Only a provably unsubmitted first reservation may return to the
    // old exclusive preparation route, with the same recovery attempt.
    private sealed record InitialEstimateGroupFallback(Func<bool> Owner,Action Start,CellEditRecoveryLedger.Attempt Recovery);

    private sealed record PreparedCostGroupWork(SqlWritePreparedCommand Command,long[] FullMembers,
        Func<Func<bool>,Action<PendingCellOutcome>?> Paint,SqlPurchasePriceKeyCommand.PreparedEstimateGroup? FirstEstimatePair=null);

    // Both cost tabs can consume the exact admitted company root operands
    // already held by their owned Snapshot, without a new SQL lookup.
    private static (SqlPurchasePriceOriginal Sale,SqlPurchasePriceOriginal Plan)? VacantCompanyGroupPrices(
        ScopedFinancialBasis financial,long id)
    {
        var basis=financial.Original;
        var owner=basis.Identity;
        if(!SqlNoteWriteBaseline.IsIndependentNumericOwner(owner) ||
            basis.IndependentCompanyQuantities?.Contains(id)!=true ||
            financial.FinancialRoots is not {} roots || !roots.CanReserve(basis,id,"price") ||
            !roots.CanReserve(basis,id,"purchase_price") || !roots.Operands.TryGetValue(id,out var operand) ||
            operand.ProcurementId is not null || operand.Fact.Value is not null)return null;
        var identity=operand.Sale.Identity.WithNumericOwner(owner);
        return (new(identity,operand.Sale.Price,operand.Sale.Formulas,SqlPositionNumericField.SalePrice),
            new(identity,operand.Plan.Price,operand.Plan.Formulas,SqlPositionNumericField.PurchasePrice));
    }

    // Text and system selectors are stable under a rate edit. The command
    // retains their displayed subset and independently verifies the full native
    // group. A missing-price selector is also stable when none of its
    // selected flags reads this edited field (NoCost also reads retail).
    private bool SummaryGroupFilterStable(string field)
    {
        if(!_summaryMissingOn)return true;
        var affected=field switch
        {
            "price"=>CostMissingPrice.MaterialPrice|CostMissingPrice.MaterialCost,
            "purchase_price"=>CostMissingPrice.MaterialCost,
            "work_cost"=>CostMissingPrice.WorkCost,
            "work_sell"=>CostMissingPrice.WorkSell,
            _=>CostMissingPrice.None
        };
        return affected!=CostMissingPrice.None && SummaryMissingSelected().All(kind=>(SummaryFlag(kind)&affected)==0);
    }

    // A group retains its complete opened subset while its canonical filter
    // membership changes. An expanded header must also own exactly the
    // contiguous mounted children at reservation and again at publication.
    private bool SummaryGroupSearchScope(SummaryRow row,CostGroupKey? key,string column) =>
        ScopedSummaryNumericField(column) is {} field &&
        (SummaryGroupFilterStable(field) || key is {Mode:SqlCostGroupMode.Same} && row.Kind=="pos" ||
            key is {Mode:SqlCostGroupMode.System or SqlCostGroupMode.Supplier} && row.IsSystemHeader && row.CollapseMark is "▸" or "▾");

    private SummaryRow[]? CaptureHeldSummaryChildren(SummaryRow header,CostGroupKey key,long[] ids,int slot,SummaryRow[]? held=null)
    {
        if(!header.IsSystemHeader || header.CollapseMark!="▾" ||
            !(key.Mode==SqlCostGroupMode.System && header.SystemId==key.System && header.SupplierGroupKey is null ||
                key.Mode==SqlCostGroupMode.Supplier && header.SupplierGroupKey==key.Supplier) ||
            !SummaryMountedAt(header,slot) || !header.MemberIds.AsSpan().SequenceEqual(ids) ||
            SummaryGrid.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<SummaryRow> source ||
            SummaryGrid.Items.Count!=source.Count || !ReferenceEquals(SummaryGrid.Items[slot],header) ||
            ids.Length==0 || slot+ids.Length+1>=source.Count || source[slot+ids.Length+1].IsPositionRow ||
            !ReferenceEquals(SummaryGrid.Items[slot+ids.Length+1],source[slot+ids.Length+1]) ||
            held is not null && held.Length!=ids.Length)return null;
        var children=held??new SummaryRow[ids.Length];
        for(int i=0;i<ids.Length;i++)
        {
            var child=source[slot+i+1];
            if(!ReferenceEquals(SummaryGrid.Items[slot+i+1],child) ||
                !GroupWorkLeaf(child) || !child.IsIndented || child.PositionId!=ids[i] || child.SupplierMixed ||
                !key.Matches(child.SystemId,child.Name,child.Unit,child.SupplierRaw) ||
                held is not null && !ReferenceEquals(held[i],child))return null;
            if(held is null)children[i]=child;
        }
        return children;
    }

    private bool SummaryGroupOrderScope => _summaryMode is "kp" or "same" or "sup";

    // WPF queries availability several times per keypress. Reuse only the
    // immutable native part, never the current editor, view or FIFO admission.
    private sealed record SummaryGroupNativeProof(CostGroupKey Key,string Field,long Contract,long Object,
        Guid Epoch,SqlSectionIdentity? Owner,long[] Members,bool MarkupCost,bool OrderedMaterialKeys,CostSummaryData Data,
        SummaryMarkupOpening? MarkupOpening);

    private static bool CostGroupMaterialField(string field)=>field is "price" or "purchase_price";
    // Retain the actual logical formula text, not its evaluated decimal.
    // Blank purchase remains NULL; blank selling price remains zero.
    private static string CostGroupMaterialEditorLiteral(string field,string input)=>NumberText.FormulaText(input) ??
        (string.IsNullOrWhiteSpace(input) ? (field=="price"?"0":"") : NumberText.Normalize(input.Trim()));

    // One raw formula source for Materials, Summary and КП. A group can
    // show its native formula only when every selected member owns exactly
    // the same constant-arithmetic key, never the first member's formula.
    private struct UniformMaterialGroupFormula
    {
        private SqlWriteValue? value,formula;
        private bool mixed;
        internal void Add(SqlWriteValue native,SqlWriteValue key)
        {
            if(mixed)return;
            if(key.Value is not string || formula is not null && !formula.Equals(key))
            {mixed=true;return;}
            if(formula is null){value=native;formula=key;}
        }
        internal string? Text
        {
            get
            {
                if(mixed || value is null || formula is null)return null;
                var text=SqlScopedNumericCell.DisplayEvidence(value,formula);
                return NumberText.FormulaText(text) is not null && NumberText.Parse(text) is not null?text:null;
            }
        }
    }

    // Repeated or opposite material keys have a real serial predecessor, not
    // independent conflicting scopes. The worker verifies its native chain.
    private static bool SerialMaterialCohort(CostGroupReservation[] cohort,CostGroupKey? key,long[] ids,object row,string field,bool displayOrder=false)=>
        key is {Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System or SqlCostGroupMode.SupplierSame or SqlCostGroupMode.EstimateSame} &&
        CostGroupMaterialField(field) && cohort.Length!=0 && cohort.All(r=>r.Key==key && ReferenceEquals(r.Row,row) &&
            !r.SummaryMarkup && r.OrderedMaterialRate && CostGroupMaterialField(r.Field) &&
            (key.Mode!=SqlCostGroupMode.EstimateSame || r.Field==field) &&
            (displayOrder?r.MaterialDisplayMembers??r.MemberIds:r.MemberIds).AsSpan().SequenceEqual(ids));

    // A planning rate is one literal key, not another material/formula-map grant.
    // The full selector stays bound to its real submitted ticket. Only a
    // complete System may interleave its two literal planning keys; the
    // actual same-field ticket remains the sole serial predecessor.
    private bool SerialWorkCohort(ScopedCellBurst burst,CostGroupReservation[] cohort,CostGroupKey? key,
        long[] ids,object row,string field) =>
        burst.SummaryGroupLane is {CompanyBasis:null} lane && !lane.Reservations.Any(r=>r.Key is null) &&
        key is {Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System} && field is ("work_cost" or "work_sell") &&
        cohort.Length!=0 &&
        (cohort.All(r=>r.Field==field) || key.Mode==SqlCostGroupMode.System &&
            cohort.All(r=>r.Prepared?.Adapter is SqlPurchasePriceKeyCommand {IsOrderedCompleteSummarySystemWorkRate:true})) &&
        cohort.All(r=>r.Key==key && ReferenceEquals(r.Row,row) &&
            !r.SummaryMarkup && !r.SummaryMissingMayChange && !r.RefusedBeforeTicket && r.FullMembership is not null &&
            r.MemberIds.AsSpan().SequenceEqual(ids) && SqlPurchasePriceKeyCommand.IsOrderedSummaryWorkInput(r.Field,r.Input) &&
            r.Prepared?.Adapter is SqlPurchasePriceKeyCommand {IsOrderedSummaryWorkRate:true} && lane.Reservations.IndexOf(r) is var i &&
            i>=0 && i<burst.Accepted.Count && GroupWorkMatches(r,burst.Accepted[i]) && PendingOrConfirmedPrice(burst.Accepted[i]));

    // UI-only witness for one exact complete unfiltered mounted System.
    // It permits an immutable local reservation before CPU preparation, never
    // creates a SQL selector, command, receipt, or native FullMembership.
    private sealed record CompleteSystemWorkOpening(CostGroupKey Key,SummaryRow Row,long[] Members,ScopedCells Originals,
        CostSummaryData Data,SummaryProjection Baseline,SummaryKpMembership Membership,SummaryKpGroupProjection Group,
        CostSummaryGroupDelta Delta,SqlWriteFeedCursor Cursor,SqlWriteFeedCursor Parent,SqlSectionIdentity? NativeOwner,
        Guid Session,string Nonce,long Filter,object Source);

    private bool CompleteSystemWorkOpeningCurrent(CompleteSystemWorkOpening opening,CostGroupKey? key,long[] ids,object row) =>
        key==opening.Key && ReferenceEquals(row,opening.Row) && opening.Members.AsSpan().SequenceEqual(ids) &&
        opening.Members.AsSpan().SequenceEqual(opening.Row.MemberIds) && _summaryMode=="kp" && _summarySort=="kp" &&
        ScopedSummaryUnfiltered && SummaryDisplayCurrent && SummaryRowMounted(opening.Row) &&
        ReferenceEquals(opening.Data,_costSummaryData) && ReferenceEquals(opening.Originals,_scopedSummaryNumbers) &&
        ReferenceEquals(opening.Baseline,_summaryAggregateBaseline) && ReferenceEquals(opening.Membership,_summaryPublishedKpMembership) &&
        ReferenceEquals(opening.Group,_summaryPublishedKpGroups?.GetValueOrDefault(opening.Key.System)) &&
        ReferenceEquals(opening.Delta,opening.Group.Delta) &&
        ReferenceEquals(opening.Cursor,_scopedSummaryCursor) && ReferenceEquals(opening.Parent,_scopedCursor) &&
        opening.NativeOwner==_scopedEstimateIdentity?.Owner && opening.Session==_scopedSession &&
        opening.Nonce==_scopedReadNonce && opening.Filter==_summaryTransportFilterVersion &&
        ReferenceEquals(opening.Source,SummaryGrid.ItemsSource);

    private CompleteSystemWorkOpening? CaptureCompleteSystemWorkOpening(ScopedSummaryInlineEdit edit,CostGroupKey? key)
    {
        if(key is not {Mode:SqlCostGroupMode.System} || !edit.Row.IsSystemHeader || !edit.Unfiltered ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            edit.MemberIds.Length is <1 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            edit.Data is not {} data || edit.NumericOriginals is not {} numbers ||
            _summaryAggregateBaseline is not {} baseline || baseline.Filtered || !baseline.AmountSnapshot.Exact ||
            baseline.Shown!=data.Rows.Count || !ReferenceEquals(data,baseline.AmountSnapshot.Data) ||
            !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            _summaryPublishedKpMembership is not {} membership || _summaryPublishedKpGroups is not {} groups ||
            !ReferenceEquals(groups,membership.Groups) ||
            !membership.Matches(MakeSummaryProjectionInput(data,_summarySearchIndex,_summaryLabels,CaptureSummaryProjectionOptions()) with
                {RawSales=CaptureSummaryRawProjection(data)}) ||
            groups.GetValueOrDefault(key.System) is not {} group || group.CaptureMountedDelta(edit.Row) is not {} delta ||
            delta.Count!=edit.MemberIds.Length || SummaryGrid.ItemsSource is not {} source ||
            _scopedEstimateIdentity?.Owner is not {} nativeOwner)return null;
        var owner=_doc.CompanyId is null?null:nativeOwner;var distinct=new HashSet<long>(edit.MemberIds.Length);
        foreach(var id in edit.MemberIds)
        {
            if(!distinct.Add(id) || !delta.Contains(id) ||
                !numbers.Numbers.TryGetValue((id,"work_cost"),out var cost) ||
                !numbers.Numbers.TryGetValue((id,"work_sell"),out var sell) ||
                cost.PositionId!=id || sell.PositionId!=id || cost.Field!=SqlPositionNumericField.WorkCost || sell.Field!=SqlPositionNumericField.WorkSell ||
                cost.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                cost.Identity.NumericOwner!=owner || cost.Identity.ContractId!=_contractId || cost.Identity.ObjectId!=_objectId ||
                cost.Identity.ProtocolEpoch!=edit.Cursor.ProtocolEpoch || cost.Identity.SystemId!=key.System ||
                !SqlPlainPositionRead.SameIdentity(cost.Identity,sell.Identity) ||
                cost.FormulaEvidence.Value is not null || sell.FormulaEvidence.Value is not null ||
                !SqlPurchasePriceKeyCommand.NativePlanOperand(cost.Value) || !SqlPurchasePriceKeyCommand.NativePlanOperand(sell.Value))return null;
        }
        var opening=new CompleteSystemWorkOpening(key,edit.Row,edit.MemberIds.ToArray(),numbers,data,baseline,membership,group,
            delta,edit.Cursor,edit.Owner,nativeOwner,edit.Session,edit.Nonce,_summaryTransportFilterVersion,source);
        return CompleteSystemWorkOpeningCurrent(opening,key,edit.MemberIds,edit.Row)?opening:null;
    }

    private bool TentativeCompleteSystemWorkCohort(ScopedCellBurst burst,CostGroupReservation[] cohort,CostGroupKey? key,
        long[] ids,object row,string field)
    {
        if(burst.SummaryGroupLane is not {CompanyBasis:null} lane || !lane.Owner() || !burst.Running ||
            key is not {Mode:SqlCostGroupMode.System} || field is not ("work_cost" or "work_sell") ||
            cohort.Length==0 || cohort.Length!=lane.Reservations.Count || cohort[0].WorkOpening is not {} opening ||
            !CompleteSystemWorkOpeningCurrent(opening,key,ids,row))return false;
        // A prepared prefix still owns actual tickets. Only a genuinely
        // unprepared local tail may use the witness; never treat it as ACKed.
        bool pending=false;
        for(int i=0;i<cohort.Length;i++)
        {
            var r=cohort[i];
            if(!ReferenceEquals(r,lane.Reservations[i]) || !ReferenceEquals(r.WorkOpening,opening) ||
                r.Key!=key || !ReferenceEquals(r.Row,row) || !ReferenceEquals(r.Originals,opening.Originals) ||
                !r.MemberIds.AsSpan().SequenceEqual(ids) || r.SummaryMarkup || r.SummaryMissingMayChange || r.RefusedBeforeTicket ||
                !SqlPurchasePriceKeyCommand.IsOrderedSummaryWorkInput(r.Field,r.Input))return false;
            if(i<burst.Accepted.Count)
            {
                if(r.Prepared?.Adapter is not SqlPurchasePriceKeyCommand {IsOrderedCompleteSummarySystemWorkRate:true} ||
                    r.FullMembership is null || !GroupWorkMatches(r,burst.Accepted[i]) ||
                    !PendingOrConfirmedPrice(burst.Accepted[i]))return false;
            }
            else
            {
                if(r.Prepared is not null || r.FullMembership is not null || r.ConflictFreePrefix is not null ||
                    burst.Preparation.IsCompleted || !burst.Pending.Contains((r.MemberIds[0],r.Field)))return false;
                pending=true;
            }
        }
        return pending;
    }

    private bool GroupRateUnchanged(CostGroupKey key,long[] ids,ScopedCells originals,string field,string input)
    {
        var previous=_scopedCellBurst?.GroupLane?.Reservations.LastOrDefault(r=>r.Key==key && r.Field==field);
        if(previous is not null && (!previous.OrderedMaterialRate || !previous.MemberIds.AsSpan().SequenceEqual(ids)))return false;
        return ids.Length>0 && ids.All(id=>originals.Numbers.TryGetValue((id,field),out var cell) &&
            SqlPositionNumericPolicy.Unchanged(cell.Field,cell.Value,cell.FormulaEvidence,input,previous?.Input));
    }

    // A worker rebases only the selected logical key of the actual previous
    // material writer. Never copy or mutate the whole opening cell publication.
    private static ScopedCells RebaseCostGroupMaterialOriginals(CostGroupReservation reservation,SqlPurchasePriceKeyCommand[] prior) =>
        prior.LastOrDefault(w=>SqlPositionNumericPolicy.Column(w.Field)==reservation.Field) is {} previous
            ? RebaseCostGroupMaterialOriginals(reservation.Originals,reservation.MemberIds,reservation.Field,previous) : reservation.Originals;

    private static ScopedCells RebaseCostGroupMaterialOriginals(ScopedCells originals,long[] ids,string field,SqlPurchasePriceKeyCommand previous)
    {
        if(previous.ProjectOwnedSummaryGroupNumbers() is not {} projected || projected.Length!=ids.Length)
            throw new SqlWriteDependencyException("Exact preceding material group postimage is missing.");
        var rebased=new Dictionary<(long,string),SqlScopedNumericCell>(projected.Length);
        foreach(var cell in projected)
        {
            var target=(cell.PositionId,field);
            if(!originals.Numbers.TryGetValue(target,out var opening) || opening.Field!=cell.Field ||
                !SqlPlainPositionRead.SameIdentity(opening.Identity,cell.Identity) || !rebased.TryAdd(target,cell))
                throw new SqlWriteDependencyException("Exact preceding material group original changed.");
        }
        if(!ids.All(id=>rebased.ContainsKey((id,field))) ||
            !(previous.IsOrderedSummaryWorkRate && field==SqlPositionNumericPolicy.Column(previous.Field)
                ? ids.All(id=>originals.Numbers[(id,field)] is {} cell && cell.FormulaEvidence.Value is null &&
                    SqlPurchasePriceKeyCommand.NativePlanOperand(cell.Value))
                : SqlPurchasePriceKeyCommand.AreOrderedSummaryMaterialOriginals(ids
                    .Select(id=>originals.Numbers[(id,field)]).Concat(projected))))
            throw new SqlWriteDependencyException("Exact preceding material group membership or logical rate changed.");
        return new(originals.Notes,rebased,originals.AdditionalText);
    }
    private readonly ConditionalWeakTable<ScopedCells,SummaryGroupNativeProof> _summaryGroupNative=new();

    // Physical scalar admission is a native witness, never a group caption.
    // A named supplier work selector excludes the vacant scalar's branch;
    // the worker still verifies the actual complete native membership.
    private static bool SummaryGroupExcludesPhysical(CostGroupKey key,SummaryRow scalar) =>
        key is {Mode:SqlCostGroupMode.System} && key.System!=scalar.SystemId ||
        key is {Mode:SqlCostGroupMode.Supplier,Supplier:{Length:>0}} && scalar.SupplierRaw.Length==0 && !scalar.SupplierMixed;

    // A physical leaf needs its own native scalar original (not the grouped
    // material-only cell). Every selector still owns its full members.
    private bool SummaryGroupLaneScalarSource(SummaryRow row,string field,ScopedCells numbers,ScopedCells kp,CostSummaryData data)
    {
        if(_doc.CompanyId is not null)
            return _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered &&
                ReferenceEquals(data,_costSummaryData) && ReferenceEquals(numbers,_scopedSummaryNumbers) &&
                ReferenceEquals(kp,_scopedCells) && CurrentCompanyWorkRoot(row,field) is not null;
        if(_summaryMode is not ("kp" or "sup") || !ScopedSummaryUnfiltered ||
            _summaryMode=="sup" && (field is not ("price" or "purchase_price") ||
                SummarySupplierScalarLeaf(row,field=="price"?"m_uprice":"m_ucost") is not {IsProcurementAbsent:true}) ||
            row is not {Kind:"pos",IsTransport:false,HasKids:false,IsFact:false,SupplierGroupKey:null,MemberIds:[var id]} ||
            id<=0 || id!=row.PositionId || row.SystemId<=0 || row.SupplierMixed || !string.IsNullOrEmpty(row.SupplierRaw) ||
            !numbers.Numbers.TryGetValue((id,field),out var cell) || cell.GroupMaterialPriceOnly || cell.FormulaEvidence.Value is not null ||
            cell.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false,NumericOwner:null} ||
            cell.Identity.SystemId!=row.SystemId || cell.Identity.ContractId!=_contractId || cell.Identity.ObjectId!=_objectId ||
            cell.Identity.ProtocolEpoch!=_scopedCursor?.ProtocolEpoch ||
            !kp.Numbers.TryGetValue((id,field is "work_cost" or "work_sell"?"purchase_price":field),out var basis) ||
            !SqlPlainPositionRead.SameIdentity(cell.Identity,basis.Identity) ||
            field is ("price" or "purchase_price") && (!cell.Value.Equals(basis.Value)||!cell.FormulaEvidence.Equals(basis.FormulaEvidence)) ||
            _scopedSummarySuppliers?.GetValueOrDefault(id) is {IsProcurementAbsent:false})return false;
        var lookup=SummaryDisplayLookup(data);
        return (lookup.Rows.Count<=SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers ||
            CostRowPreview.HasMatchingIndex(lookup.Rows,SqlServerCostSummary.PreviewRowId)) &&
            CostRowPreview.TryGetUniqueById(lookup.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) &&
            native is {ProcurementIdentityKnown:true,NativeProcurementId:null,Fact:false,FactPrice:null,Kids:false,ComponentCost:0m} &&
            native.SystemId==row.SystemId && native.Name==row.Name && native.Unit==row.Unit && native.Work==row.IsWork;
    }

    // A formerly ordinary scalar burst keeps its existing route until an
    // actual complete disjoint selector needs to join. Reuse its real accepted
    // input, preview, recovery token and (if settled) own receipt.
    private CostGroupReservation[]? SummaryGroupScalarPrefix(ScopedCellBurst burst,bool confirmed=false)
    {
        if(_visibleEstimateMode!="summary" || SummaryGrid is not {IsLoaded:true,IsVisible:true} ||
            _summaryMode is not ("kp" or "sup") || !ScopedSummaryUnfiltered ||
            _doc.CompanyId is not null && (_summaryMode!="kp" || _summarySort!="kp") ||
            burst is not {GroupLane:null,CostTabOwner:not null,Arrival:null,CompanyRows:null,StageSnapshot:null,
                PurchasePair:null,FinancialRootBasis:null,LinkedPriceSeries:null,AddressedPurchaseLane:false,CrossNotesJoined:false} ||
            burst.Accepted.Count is <1 or >=SqlWriteQueueMode.MaxPendingCommands || !burst.Preparation.IsCompletedSuccessfully ||
            !burst.CostTabOwner() || _scopedSummaryNumbers is not {} numbers || _scopedCells is not {} kp ||
            _costSummaryData is not {} data || burst.SummaryPrices is null || !ReferenceEquals(burst.SummaryPrices,_summarySalePreviewOwner) ||
            _summaryMoneyDrafts.Count!=burst.Accepted.Count)return null;
        var retained=new CostGroupReservation[burst.Accepted.Count];var ids=new HashSet<long>();
        for(int i=0;i<retained.Length;i++)
        {
            var item=burst.Accepted[i];
            if(!ids.Add(item.Id) || item.Command.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentSummaryLaneScalar:true} ||
                !PendingOrConfirmedPrice(item) || (confirmed || item.Completion.IsCompleted) && !OwnCellReceipt(burst,item) ||
                !ScopedQueueIntentCurrent(item.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
                item.PricePreview is null || !_summaryMoneyDrafts.TryGetValue(item.Command.Intent.OperationId,out var draft) ||
                !draft.Complete || !ReferenceEquals(draft.DisplayWriter,item.Command) || !ReferenceEquals(draft.Inputs,item.Command.Intent.Changes) ||
                draft.PriceOwner is not {} row || row.PositionId!=item.Id || !SummaryMountedAt(row,draft.MountedSlot) ||
                !SummaryGroupLaneScalarSource(row,item.Field,numbers,kp,data))return null;
            var slot=new CostGroupReservation(null,[item.Id],numbers,item.Field,item.Recovery.Input,row,item.Recovery)
                {Prepared=item.Command,FullMembership=[item.Id],ConflictFreePrefix=burst.Accepted.Take(i).Select(a=>a.Command).ToArray()};
            if(!ExactGroupWorkCommand("summary",slot,item.Command,[item.Id]))return null;
            retained[i]=slot;
        }
        return retained;
    }

    private bool ExactSummaryGroupPromotionPrefix(ScopedCellBurst burst) => OrdinaryEstimateMoneyOwner &&
        SummaryGroupScalarPrefix(burst,confirmed:true) is not null;

    private bool CanContinueSummaryGroupPromotion(ScopedCellBurst burst) =>
        _inputReadback is {} lease && lease.Mode=="summary" && ReferenceEquals(lease.Burst,burst) &&
        lease.Count==burst.Accepted.Count && InputVisitCurrent(lease) &&
        CanContinueInputReadback(lease.Request,lease.Read,burst) && ExactSummaryGroupPromotionPrefix(burst);

    private bool CompanySummarySystemGroup(CostGroupKey key,string field,bool markup) =>
        !markup && key.Mode==SqlCostGroupMode.System && field is ("work_cost" or "work_sell") &&
        _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered;

    private bool CompanySummaryMaterialSystemGroup(CostGroupKey? key,string field,bool markup) =>
        _doc.CompanyId is >0 && !markup && key is {Mode:SqlCostGroupMode.System} && CostGroupMaterialField(field) &&
        _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered;

    // Do not widen a System or supplier selector. Only this complete Same
    // material-price group owns vacant independent native roots.
    private bool CompanySummarySameMaterialGroup(CostGroupKey? key,SummaryRow row,string field,bool markup) =>
        !markup && key is {Mode:SqlCostGroupMode.Same} && _summaryMode=="same" && CostGroupMaterialField(field) &&
        row is {IsMerged:true,PositionId:0,MemberIds.Length:>=2 and <=CompanyEstimateGroupLimit} &&
        SummarySameVacantNumericSource(row,singleton:false,field) is not null;

    // Positive Same uses the same complete native selector in both
    // directions; literal input is rechecked separately at actual Enter.
    private SummaryGroupNativeSource? CompanySummaryRetainedMaterialGroup(CostGroupKey? key,SummaryRow row,string field,bool markup) =>
        !markup && key is {Mode:SqlCostGroupMode.Same} && _summaryMode=="same" && field=="price" &&
        row is {IsMerged:true,PositionId:0,MemberIds.Length:>=2 and <=CompanyEstimateGroupLimit}
        ? SummarySameRetainedNumericSource(row,singleton:false,field) : null;

    private CostGroupReservation[]? CompanySummaryScalarPrefix(ScopedCellBurst burst,ScopedFinancialBasis financial,bool confirmed,
        SummaryGroupNativeSource? retainedGroup=null)
    {
        bool same=_summaryMode=="same";
        using var prefixTiming=same?StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_reverse_scalar_prefix_total"):null;
        if((_summaryMode!="kp" && !same) || _summarySort!="kp" || !ScopedSummaryUnfiltered || !SummaryDisplayOwnerCurrent ||
            !ReferenceEquals(financial,_scopedSummaryFinancial) || _scopedSummaryNumbers is not {} cells ||
            _costSummaryData is not {} data || _summaryAggregateBaseline is not {} baseline ||
            !ReferenceEquals(data,baseline.AmountSnapshot.Data) || _summaryMoneyDrafts.Count!=burst.Accepted.Count ||
            retainedGroup is not null && (!same || burst.Accepted.Count!=1 || !ReferenceEquals(retainedGroup.Writer,financial) ||
                !ReferenceEquals(retainedGroup.Display,baseline.AmountSnapshot) ||
                !ReferenceEquals(retainedGroup.RetainedSuppliers,_scopedSummarySuppliers)))return null;
        var retained=CompanyFinancialScalarPrefix(burst,financial,"summary",cells,confirmed,(ticket,accepted)=>
        {
            // Preserve the actual scalar's immutable draft and callback: the
            // new group may not adopt an equal-looking row or recompute it.
            SummaryRow physical;SummaryMoneyDraft heldDraft;
            using(same?StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_reverse_mounted_draft_slot"):null)
            {
                if(!_summaryMoneyDrafts.TryGetValue(accepted.Command.Intent.OperationId,out var own) ||
                    own is not {Complete:true,Text:false,PriceOwner:{} row} ||
                    !ReferenceEquals(own.DisplayWriter,accepted.Command) || !ReferenceEquals(own.Inputs,accepted.Command.Intent.Changes) ||
                    !ReferenceEquals(own.RootReservation,ticket) || !ReferenceEquals(own.Rows,own.RootCombined) ||
                    own.Rows.Count!=1 || !own.Rows.ContainsKey(ticket.Position) ||
                    row is not {Kind:"pos",IsTransport:false,HasKids:false,MemberIds:[var id]} || id!=ticket.Position ||
                    row.PositionId!=id || !SummaryMountedAt(row,own.MountedSlot) || !SummaryFinancialRootPaintCurrent(row,ticket))return null;
                physical=row;heldDraft=own;
            }
            if(same && retainedGroup is null)
            {
                using var proof=StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_reverse_vacant_slot_proof");
                if(ticket.Field!="qty" || SummarySameVacantNumericSource(physical,singleton:true,"qty") is not {} vacancy ||
                    !ReferenceEquals(vacancy.Writer,financial))return null;
            }
            else if(retainedGroup is not null)
            {
                using var proof=StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_reverse_retained_slot_proof");
                if(ticket.Field!="qty" || SummarySameRetainedNumericSource(physical,singleton:true,"qty",retainedTicket:ticket) is not {} singleton ||
                    !ReferenceEquals(singleton.Writer,financial) || !ReferenceEquals(singleton.Parent,retainedGroup.Parent) ||
                    !ReferenceEquals(singleton.Display,retainedGroup.Display) || singleton.Generation!=retainedGroup.Generation ||
                    singleton.RetainedSuppliers is not {} supplierProof || !ReferenceEquals(supplierProof,retainedGroup.RetainedSuppliers) ||
                    singleton.RetainedMembers is not [var opening] ||
                    !_addressedSummaryBefore.TryGetValue(heldDraft,out var draftOpening) || !ReferenceEquals(opening,draftOpening) ||
                    SameQuantityChange(singleton,financial,ticket,opening) is null)return null;
            }
            return physical;
        });
        return retained?.Select(r=>r with {SummarySlot=_summaryMoneyDrafts[r.Prepared!.Intent.OperationId].MountedSlot}).ToArray();
    }

    private CostGroupReservation[]? CompanySummaryGroupPromotion(ScopedCellBurst burst,ScopedFinancialBasis financial,
        SummaryRow group,string field,bool readingOwn=false,bool checkedLease=false)
    {
        var key=SummaryGroupKey(group,_summaryMode);
        var retainedGroup=CompanySummaryRetainedMaterialGroup(key,group,field,markup:false);
        bool same=retainedGroup is not null || CompanySummarySameMaterialGroup(key,group,field,markup:false);
        if(!same && (!CompanySummaryMaterialSystemGroup(key,field,markup:false) || group is not {IsSystemHeader:true,IsTransport:false,HasKids:false}) ||
            !SummaryRowMounted(group) || group.MemberIds.Length<2 ||
            CompanySummaryScalarPrefix(burst,financial,confirmed:readingOwn || !burst.Running,retainedGroup:retainedGroup) is not {} prior ||
            group.MemberIds.Length>CompanyEstimateGroupLimit-prior.Length || prior.Length>=SqlWriteQueueMode.MaxPendingCommands)return null;
        var members=group.MemberIds.ToHashSet();
        if(members.Count!=group.MemberIds.Length || prior.Any(r=>r.Row is not SummaryRow physical ||
            (same?key!.Matches(physical.SystemId,physical.Name,physical.Unit):!SummaryGroupExcludesPhysical(key!,physical)) ||
            members.Contains(r.MemberIds[0])))return null;
        if(retainedGroup is not null && (retainedGroup.RetainedSuppliers is not {} retained || prior is not [var scalar] ||
            scalar.FinancialReservation is not {Field:"qty",Before.ProcurementId:long procurement} token ||
            !SqlSummarySameNumericSelection.DisjointRetainedProcurements(retained,group.MemberIds,token.Position,procurement)))return null;
        // BeginningEdit already proved the exact native group before asking to
        // retire its old scalar read. Confirm that same cached proof, not a
        // different selector, when the shared read lease repeats the check.
        if(checkedLease && (_scopedSummaryNumbers is not {} numbers || !_summaryGroupNative.TryGetValue(numbers,out var native) ||
            native.Key!=key || native.Field!=field || native.Owner!=financial.Original.Identity || !native.OrderedMaterialKeys ||
            !ReferenceEquals(native.Data,_costSummaryData) || !native.Members.AsSpan().SequenceEqual(group.MemberIds)))return null;
        return CompanyFinancialGroupPromotionCurrent(burst,"summary",readingOwn,checkedLease)?prior:null;
    }

    // Only the issued local reservation and its own provisional display
    // authorize Enter. The normal promotion proof runs again after preparation.
    private bool CanReserveSummaryGroupAfterQuantity(ScopedCellBurst burst,ScopedFinancialBasis basis,
        SummaryRow group,string field)
    {
        if(_summaryMode!="same" || burst.Preparation.IsCompleted || burst is not
            {Running:true,GroupLane:null,Arrival:null,Accepted.Count:0,PromotingScalarPreparation:null,
             FinancialReservations:[{Field:"qty",Previous:null} ticket],FinancialTextReservations.Count:0,
             CompanyRows.Count:1,LastFinancialReservation.Count:1,Pending.Count:1} ||
            !ReferenceEquals(burst.FinancialRootBasis,basis) || !ReferenceEquals(basis,_scopedSummaryFinancial) ||
            !ReferenceEquals(burst.LastFinancialReservation.GetValueOrDefault(ticket.Position),ticket) ||
            !burst.CompanyRows.Contains(ticket.Position) || !burst.Pending.Contains((ticket.Position,"qty")) ||
            !ScopedCellBurstCurrent(burst,"summary") || !FinancialRootBasisCurrent(basis,"summary") ||
            !FinancialRootReadLeaseCurrent(burst) || _summaryMoneyDrafts.Values.ToArray() is not
                [{Complete:true,PriceOwner:{} row,DisplayWriter:null,RootWriter:null} draft] ||
            !ReferenceEquals(draft.RootReservation,ticket) || !SummaryFinancialRootPaintCurrent(row,ticket) ||
            !SummaryRowMounted(row) || !_addressedSummaryBefore.TryGetValue(draft,out var native) ||
            SummaryGroupKey(group,_summaryMode) is not {Mode:SqlCostGroupMode.Same} key ||
            key.Matches(row.SystemId,row.Name,row.Unit) || group.MemberIds.Contains(ticket.Position) ||
            group.MemberIds.Length>=CompanyEstimateGroupLimit)return false;
        var source=ticket.Before.ProcurementId is null ? SummarySameVacantNumericSource(row,true,"qty") :
            SummarySameRetainedNumericSource(row,true,"qty",ticket);
        if(source is null || SameQuantityChange(source,basis,ticket,native) is null)return false;
        if(ticket.Before.ProcurementId is not long procurement)return CompanySummarySameMaterialGroup(key,group,field,false);
        return CompanySummaryRetainedMaterialGroup(key,group,field,false) is {RetainedSuppliers:{} suppliers} &&
            ReferenceEquals(suppliers,source.RetainedSuppliers) &&
            SqlSummarySameNumericSelection.DisjointRetainedProcurements(suppliers,group.MemberIds,ticket.Position,procurement);
    }

    // One confirmed positive Same group may lend its exact reader to a
    // disjoint complete retained price selector. No mixed tail, repeat or
    // third group inherits this role.
    private (CostGroupReservation First,SummaryGroupNativeSource Next,int Slot)? CaptureRetainedSameGroupContinuation(
        ScopedCellBurst burst,SummaryRow row,CostGroupKey? key,string field,bool readingOwn)
    {
        if(field!="price" || key is not {Mode:SqlCostGroupMode.Same} ||
            burst.SummaryGroupLane is not {CompanyBasis:{} basis,Reservations:[var first]} lane ||
            first.Prepared is not {Adapter:SqlPurchasePriceKeyCommand writer} prepared ||
            !CompleteGroupWorkReceipts(burst) || !CostGroupLaneAvailable(burst,"summary",readingOwn) ||
            burst.Accepted[0].ConfirmedReceipt is not {} receipt ||
            !writer.IsIndependentSummaryMaterialPriceGroup || !writer.MatchesCompanyMaterialGroupSparseReceipt(receipt,_scopedSession) ||
            writer.IndependentGroupOwner!=basis.Original.Identity || writer.FixtureNonce!=basis.Original.FixtureNonce ||
            SqlSummarySamePendingMoney.SaleGroupLiterals(basis.Original,first.MemberIds,prepared.Intent.Changes) is null ||
            CompanySummaryRetainedMaterialGroup(key,row,field,false) is not {} next ||
            !SummaryRowMounted(row))return null;
        var slot=_summaryLastMountedSlot;
        return RetainedSameGroupPairCurrent(burst,lane,first,next,row,key,row.MemberIds,slot)?(first,next,slot):null;
    }

    private bool RetainedSameGroupPairCurrent(ScopedCellBurst burst,CostGroupLane lane,CostGroupReservation first,
        SummaryGroupNativeSource next,SummaryRow row,CostGroupKey key,IReadOnlyList<long> members,int slot)
    {
        if(!ReferenceEquals(burst.SummaryGroupLane,lane) || lane.CompanyBasis is not {} basis || !lane.Owner() ||
            lane.RetainedSameSuppliers is not {} suppliers || !ReferenceEquals(suppliers,next.RetainedSuppliers) ||
            lane.Reservations.Count is <1 or >2 || !ReferenceEquals(lane.Reservations[0],first) ||
            first is not {Key.Mode:SqlCostGroupMode.Same,Field:"price",FinancialReservation:null,SummaryMarkup:false,
                OrderedMaterialRate:true,SummaryMissingMayChange:false,RefusedBeforeTicket:false,FullMembership:{} full,
                Row:SummaryRow anchorRow,SameNumericSource:{RetainedSuppliers:{} firstSuppliers} anchor} ||
            !ReferenceEquals(firstSuppliers,suppliers) || !first.MemberIds.SequenceEqual(full) ||
            key==first.Key || SummaryGroupKey(anchorRow,"same")!=first.Key || SummaryGroupKey(row,"same")!=key ||
            !SummaryMountedAt(anchorRow,first.SummarySlot) || !SummaryMountedAt(row,slot) ||
            !first.MemberIds.SequenceEqual(anchorRow.MemberIds) || !members.SequenceEqual(row.MemberIds) ||
            anchorRow is not {IsMerged:true,IsFact:false,SupplierMixed:false} || row is not {IsMerged:true,IsFact:false,SupplierMixed:false} ||
            ForwardSameMoneyRows(anchor,basis,first.MemberIds) is not {} a || ForwardSameMoneyRows(next,basis,members) is not {} b ||
            a.Any(r=>r.Supplier!=anchorRow.SupplierRaw) || b.Any(r=>r.Supplier!=row.SupplierRaw) ||
            !SqlSummarySameNumericSelection.DisjointForwardSameProcurements(suppliers,a,b))return false;
        // The second slot, once reserved, is the exact captured source and
        // physical selector; never recapture from a changed display.
        return lane.Reservations.Count==1 || lane.Reservations[1] is
            {Field:"price",FinancialReservation:null,SummaryMarkup:false,SummaryMissingMayChange:false,
                RefusedBeforeTicket:false} tail && ReferenceEquals(tail.Row,row) && tail.Key==key &&
            tail.SummarySlot==slot && tail.MemberIds.SequenceEqual(members) && ReferenceEquals(tail.SameNumericSource,next);
    }

    private bool SummaryGroupWorkAvailable(SummaryRow row,string column,bool readingOwn=false) =>
        SummaryGroupWorkAvailableCore(row,column,readingOwn,out _);

    private bool SummaryGroupWorkAvailableCore(SummaryRow row,string column,bool readingOwn,
        out (CostGroupReservation First,SummaryGroupNativeSource Next,int Slot)? retainedContinuation)
    {
        retainedContinuation=null;
        if(_scopedCellBurst?.PromotingScalarPreparation is not null)return false;
        if(_scopedCellBurst?.SummaryGroupLane?.CompanyBasis is not null && _estimate is {} root &&
            SummaryFinancialRoot(row,column,root,readingOwn)?.GroupLane is not null)return true;
        var key=SummaryGroupKey(row,_summaryMode);var markup=column=="markup";
        if(!IsScopedSummaryGroupRate(column) || key?.Mode==SqlCostGroupMode.Supplier && !IsScopedSummarySupplierRateHeader(row,column) ||
            key is null && (markup || _scopedCellBurst?.SummaryGroupLane is null || _summaryMode is not ("kp" or "sup")) ||
            row is not {IsTransport:false,HasKids:false} || !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible || !(readingOwn?SummaryDisplayOwnerCurrent:SummaryDisplayCurrent) ||
            !SummaryGroupOrderScope || !SummaryGroupSearchScope(row,key,column) || _summaryReadOnlyShape ||
            _summaryConfirmedOrder is not null || _summarySupplierDialogOpen || _summaryProjection.IsPending ||
            _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            _estimate is not { } doc || _scopedCursor is not {IsPartial:false} floor ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !cursor.IsSameCompletedCheckpoint(floor) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)!=true ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedSummaryNumbers is not { } numbers || _scopedCells is null || _costSummaryData is not { } data ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || _scopedEstimateIdentity?.Owner is not { } nativeOwner ||
            _scopedStructureIdentity!=nativeOwner || nativeOwner.CompanyId!=_doc.CompanyId ||
            _doc.CompanyId is not null && !SqlNoteWriteBaseline.IsIndependentNumericOwner(nativeOwner) ||
            _summaryAggregateBaseline is not { } baseline || !ReferenceEquals(baseline.AmountSnapshot.Data,data) ||
            !SummaryRowMounted(row) || row.MemberIds.Length is <1 or >SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            ScopedSummaryNumericField(column) is not { } field)return false;
        if(_scopedCellBurst is {SummaryGroupLane.RetainedSameSuppliers:not null} retained &&
            (retainedContinuation=CaptureRetainedSameGroupContinuation(retained,row,key,field,readingOwn)) is null)return false;
        if(_summaryMissingOn && (key is null || _summarySearchIndex is null || !ReferenceEquals(_summaryIndexedData,data)))return false;
        if(key is null && !SummaryGroupLaneScalarSource(row,field,numbers,_scopedCells,data))return false;
        bool serialMaterial=false;
        bool typedPromotion=false;
        if(_scopedCellBurst is { } burst)
        {
            if(burst.SummaryGroupLane is not { } lane)
            {
                // No mutation or new queue on BeginningEdit; only an exact
                // disjoint selector can consume a positive old reader.
                if(burst.FinancialRootBasis is {} financial)
                {
                    if(CompanySummaryGroupPromotion(burst,financial,row,field,readingOwn) is null &&
                        (readingOwn || !CanReserveSummaryGroupAfterQuantity(burst,financial,row,field)))return false;
                    typedPromotion=true;
                }
                else if(key is not {Mode:SqlCostGroupMode.System or SqlCostGroupMode.Supplier} ||
                    _doc.CompanyId is not null && !CompanySummarySystemGroup(key,field,markup) || SummaryGroupScalarPrefix(burst,confirmed:readingOwn || !burst.Running) is not {} prior ||
                    prior.Length>=SqlWriteQueueMode.MaxPendingCommands || row.MemberIds.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions-prior.Length ||
                    prior.Any(r=>r.Row is not SummaryRow scalar || !SummaryGroupExcludesPhysical(key,scalar) || row.MemberIds.Contains(r.MemberIds[0])) ||
                    !(readingOwn?CanContinueSummaryGroupPromotion(burst):ScopedCellBurstCurrent(burst,"summary") &&
                        (burst.Running || _saveAwaitingReadback && !_scopedWritePending && ScopedQueuePending==0)))return false;
            }
            else
            {
            var cohort=key is null?Array.Empty<CostGroupReservation>():lane.Reservations.Where(r=>r.Key==key).ToArray();
            if(!CostGroupLaneAvailable(burst,"summary",readingOwn) || lane.Reservations.Count>=SqlWriteQueueMode.MaxPendingCommands ||
                lane.Reservations.Any(r=>r.SerialWorkRepeat && (key is null || key==r.Key && (markup || field!=r.Field &&
                    (!SummaryGroupFilterStable(field) || !SerialWorkCohort(burst,cohort,key,row.MemberIds,row,field) &&
                        !TentativeCompleteSystemWorkCohort(burst,cohort,key,row.MemberIds,row,field))))))return false;
            if(_doc.CompanyId is not null && (key is null || lane.Reservations.Any(r=>r.Key is null)) &&
                (!ScopedSummaryUnfiltered || _summaryMode!="kp" || _summarySort!="kp" ||
                 key is not null && !CompanySummarySystemGroup(key,field,markup) ||
                 lane.Reservations.Any(r=>r.Key is not null && !CompanySummarySystemGroup(r.Key,r.Field,r.SummaryMarkup))))return false;
            // Disjoint means full physical selector membership, including an
            // unshown member, not only the selected/visible IDs of the header.
            if(key is null && (!lane.Reservations.All(r=>r.Key is null || SummaryGroupExcludesPhysical(r.Key,row)) ||
                lane.Members.Contains(row.PositionId)) || key is not null &&
                lane.Reservations.Any(r=>r.Key is null && (!ScopedSummaryUnfiltered ||
                    r.Row is not SummaryRow scalar || !SummaryGroupExcludesPhysical(key,scalar))))return false;
            if(cohort.Length==0)
            {
                if(row.MemberIds.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions-lane.Members.Count ||
                    row.MemberIds.Any(lane.Members.Contains))return false;
            }
            else
            {
                if(cohort.Any(r=>r.SummaryMissingMayChange || !ReferenceEquals(r.Originals,numbers) ||
                    !ReferenceEquals(r.Row,row) || !r.MemberIds.SequenceEqual(row.MemberIds) ||
                    markup && !r.OrderedMaterialRate || r.SummaryMarkup && !CostGroupMaterialField(field)))return false;
                if(CostGroupMaterialField(field))
                {
                    var material=cohort.Where(r=>CostGroupMaterialField(r.Field)).ToArray();
                    if(material.Length!=0 && !SerialMaterialCohort(material,key,row.MemberIds,row,field))return false;
                    // A markup owns unchanged work_cost; only exact ordered
                    // material keys may accompany that native dependency.
                    serialMaterial=material.Length!=0 || cohort.Any(r=>r.SummaryMarkup);
                }
                else if(cohort.Any(r=>r.Field==field) && (markup || !SummaryGroupFilterStable(field) ||
                    !SerialWorkCohort(burst,cohort,key,row.MemberIds,row,field) &&
                    !TentativeCompleteSystemWorkCohort(burst,cohort,key,row.MemberIds,row,field)))return false;
            }
            }
        }
        else if(!ScopedSummaryInputReady(doc))return false;
        if(key is null)return true;
        var members=row.MemberIds;
        var owner=_doc.CompanyId is null?null:nativeOwner;
        var supplierGroup=key.Mode==SqlCostGroupMode.Supplier;
        bool cacheable=members.Length>1 || supplierGroup;
        if(cacheable && _summaryGroupNative.TryGetValue(numbers,out var cached) &&
            ReferenceEquals(cached.Data,data) && cached.Key==key && cached.Field==field && cached.Contract==_contractId && cached.Object==_objectId &&
            cached.Epoch==cursor.ProtocolEpoch && cached.Owner==owner && (!markup || cached.MarkupCost) &&
            (!(serialMaterial || typedPromotion) || cached.OrderedMaterialKeys) && members.AsSpan().SequenceEqual(cached.Members))return true;
        if(supplierGroup && (key.Supplier is null || BuildSummarySupplierWorkMembers(data.Rows,members,column,numbers,key.Supplier) is null))
            return false;
        var seen=members.Length>1?new HashSet<long>(members.Length):null;
        bool orderedMaterialKeys=true;
        List<SqlScopedNumericCell>? storedFormulaCells=null;
        // The existing native admission already visits every selected pair.
        // Retain only bounded distinct raw operands for a later instant rate
        // preview, never scan the mounted rows again at Enter.
        Dictionary<SqlWriteValue,long>? markupRates=markup && cacheable?new():null;
        SqlWriteValue? markupCost=null;
        foreach(var id in members)
        {
            if(id<=0 || seen is not null && !seen.Add(id) || !numbers.Numbers.TryGetValue((id,field),out var cell) ||
                cell.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                cell.Identity.ContractId!=_contractId || cell.Identity.ObjectId!=_objectId ||
                cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || cell.Identity.NumericOwner!=owner ||
                !supplierGroup && !key.Matches(cell.Identity.SystemId,cell.Identity.Name.Value as string,cell.Identity.Unit.Value as string))return false;
            if(CostGroupMaterialField(field))
            {
                if(cell.FormulaEvidence.Value is null)orderedMaterialKeys&=SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(cell);
                else (storedFormulaCells??=[]).Add(cell);
            }
            if(markup)
            {
                if(cell.Field!=SqlPositionNumericField.WorkSell || cell.FormulaEvidence.Value is not null ||
                    !numbers.Numbers.TryGetValue((id,"work_cost"),out var cost) || cost.Field!=SqlPositionNumericField.WorkCost ||
                    cost.FormulaEvidence.Value is not null || !SqlPlainPositionRead.SameIdentity(cell.Identity,cost.Identity))return false;
                if(markupRates is not null)
                {
                    if(cost.Value.Value is not double raw || raw<=0d || cell.Value.Value is not (null or double) ||
                        markupCost is not null && !markupCost.Equals(cost.Value) ||
                        markupRates.Count>=SummaryMarkupEnterLimit && !markupRates.ContainsKey(cell.Value))
                        markupRates=null; // Missing/mixed cost or an unbounded forecast: keep the actual writer.
                    else {markupCost=cost.Value;markupRates.TryAdd(cell.Value,id);}
                }
            }
        }
        if(storedFormulaCells is not null)orderedMaterialKeys&=SqlPurchasePriceKeyCommand.AreOrderedSummaryMaterialOriginals(storedFormulaCells);
        if((serialMaterial || typedPromotion) && !orderedMaterialKeys)return false;
        // The live row exposes a mutable array. Retain one private copy per
        // publication, so an in-place replacement/reorder cannot pass by reference.
        if(cacheable)_summaryGroupNative.AddOrUpdate(numbers,new(key,field,_contractId,_objectId,
            cursor.ProtocolEpoch,owner,members.ToArray(),markup,orderedMaterialKeys,data,
            markupRates is not null && markupCost is not null?new(markupCost,markupRates):null));
        return true;
    }

    // One typed physical role per tab. The actual issuing FinancialRootSeries
    // must still own its reservation, native command and exact field scopes.
    private static bool CompanyGroupedFinancialMode(string mode,SqlFinancialGraphOriginal original,string field) =>
        SqlNoteWriteBaseline.IsIndependentNumericOwner(original.Identity) && (mode switch
        {
            "estimate"=>original.EstimateCells && field is ("price" or "purchase_price" or "qty" or "work_price"),
            "materials"=>!original.EstimateCells && field is ("price" or "purchase_price" or "qty"),
            "summary"=>!original.EstimateCells && field is ("price" or "purchase_price" or "qty" or "work_cost" or "work_sell"),
            _=>false
        });

    // Shared cost-tab group-first admission. Only one complete native material
    // group lane, with disjoint physical reservations, may lend its existing
    // owner to the ordinary scalar editor. Filtered/supplier/Work groups and
    // repeated material cohorts keep their established independent lanes.
    private bool CompanyCostGroupScalarLaneAvailable(ScopedCellBurst burst,string mode,ScopedFinancialBasis financial,long id,string field,bool readingOwn=false)
    {
        if(mode is not ("materials" or "summary") || !CompanyGroupedFinancialMode(mode,financial.Original,field) ||
            !FinancialRootBasisCurrent(financial,mode) || financial.FinancialRoots?.CanReserve(financial.Original,id,field)!=true ||
            burst.GroupLane is not {} lane || lane.Mode!=mode || !ReferenceEquals(lane.CompanyBasis,financial) ||
            lane.Reservations.Count is <1 or >=SqlWriteQueueMode.MaxPendingCommands || lane.Members.Contains(id) || lane.FullMembers.Contains(id) ||
            lane.Members.Count>=SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            lane.Members.Count!=lane.Reservations.Sum(r=>r.MemberIds.Length) || !lane.Reservations.Any(r=>r.Key is not null) ||
            lane.Reservations.Any(r=>r.FullMembership is {} full && (full.Length!=r.MemberIds.Length || !full.ToHashSet().SetEquals(r.MemberIds)) ||
                (r.FinancialReservation is not null ? r.Key is not null || !ReferenceEquals(r.FinancialBasis,financial) ||
                    r.Prepared is not null && r.Prepared.Adapter is not SqlFinancialGraphCommand :
                    r.Key is not {Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System} || r.MemberIds.Length<2 || !CostGroupMaterialField(r.Field) ||
                    r.SummaryMarkup || !r.OrderedMaterialRate ||
                    r.Prepared is not null && r.Prepared.Adapter is not SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true})))return false;
        return CostGroupLaneAvailable(burst,mode,readingOwn);
    }

    // Recheck the actual complete native adapters, not just displayed row
    // captions or the speculative reservation. This branch is only for a
    // cost-tab lane that contains a genuine addressed scalar.
    private static bool ExactCompanyCostGroupMixedPrefix(string mode,ScopedFinancialBasis? financial,
        SqlWritePreparedCommand[] prefix,SqlWritePreparedCommand next)
    {
        if(mode is not ("materials" or "summary") || !prefix.Append(next).Any(p=>p.Adapter is SqlFinancialGraphCommand))return true;
        if(financial is null || financial.Original.EstimateCells || !SqlNoteWriteBaseline.IsIndependentNumericOwner(financial.Original.Identity))return false;
        var ids=new HashSet<long>();bool hasGroup=false;
        foreach(var prepared in prefix.Append(next))
        {
            if(prepared.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true,IsCompanyEstimateMaterialGroup:false} group &&
                group.IndependentGroupOwner==financial.Original.Identity && group.FixtureNonce==financial.Original.FixtureNonce)
            {
                hasGroup=true;
                if(group.PositionIds.Any(id=>!ids.Add(id)))return false;
            }
            else if(prepared.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} scalar &&
                scalar.Original.Identity==financial.Original.Identity && scalar.FixtureNonce==financial.Original.FixtureNonce &&
                scalar.Intent.AtomicGroupId is null && scalar.Intent.Changes.Count is >=1 and <=2 &&
                scalar.Intent.Changes.Where(c=>c.Target.Field!="formulas").ToArray() is [var change] &&
                change.Target.Entity==SqlWriteEntity.Position && CompanyGroupedFinancialMode(mode,financial.Original,change.Target.Field) &&
                scalar.Intent.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==change.Target.Id))
            {
                if(!ids.Add(change.Target.Id))return false;
            }
            else return false;
        }
        return hasGroup && ids.Count<=SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers;
    }

    private static bool ExactGroupWorkCommand(string mode,CostGroupReservation reservation,SqlWritePreparedCommand prepared,long[] fullMembership,ScopedCells? effectiveOriginals=null)
    {
        var ids=reservation.MemberIds;var key=reservation.Key;
        if(reservation.FinancialReservation is {} scalar)
            return key is null && ids is [var financialPosition] && fullMembership.SequenceEqual(ids) &&
                reservation.FinancialBasis is {} financial && CompanyGroupedFinancialMode(mode,financial.Original,reservation.Field) &&
                financial.FinancialRoots is {} series &&
                scalar.Position==financialPosition && scalar.Field==reservation.Field && scalar.Input==reservation.Input &&
                scalar.Previous is null && scalar.Label is null && series.OwnsReservation(financial.Original,scalar,null) &&
                prepared.Adapter is SqlFinancialGraphCommand graph && ReferenceEquals(prepared.Intent,graph.Intent) &&
                prepared.Intent.AtomicGroupId is null && series.OwnsCommand(graph,financial.Original,financialPosition,reservation.Field,scalar) &&
                series.ReservationScope(financial.Original,scalar) is {} expected && expected.Requests.SequenceEqual(prepared.DomainScope.Requests) &&
                reservation.Recovery.PositionIds.SequenceEqual(ids);
        if(prepared.Adapter is not SqlPurchasePriceKeyCommand number ||
            !(key is null ? ids is [var physical] && fullMembership.SequenceEqual(ids) && prepared.Intent.AtomicGroupId is null &&
                (mode=="estimate" ? number.IsIndependentEstimateLaneScalar && number.PositionIds.SequenceEqual(ids) :
                    mode=="materials" ? number.IsIndependentMaterialsLaneScalar && number.PositionIds.SequenceEqual(ids) :
                    mode=="summary" && number.IsIndependentSummaryLaneScalar && IsDirectCostBurstScalarCommand(prepared,physical,reservation.Field)) :
              mode=="estimate" ? number.IsIndependentEstimateNumericGroup && number.MatchesOwnedEstimateNumericSelection(key.Name,ids,fullMembership) :
              mode=="summary" ? number.IsIndependentSummaryNumericGroup &&
                number.MatchesOwnedSummaryNumericSelection(key.Mode,key.System,key.Name,key.Unit,ids,fullMembership,key.Supplier) :
                mode=="materials" && number.IsIndependentSummaryMaterialPriceGroup &&
                number.MatchesOwnedSummaryNumericSelection(key.Mode,key.System,key.Name,key.Unit,ids,fullMembership,key.Supplier)) ||
            !ReferenceEquals(number.Intent,prepared.Intent) || SqlPositionNumericPolicy.Column(number.Field)!=reservation.Field ||
            mode=="summary" && !ExactSummaryMarkupReservation(reservation,number) ||
            key is not null && (!number.MatchesOwnedGroupComposition(ids) || prepared.Intent.AtomicGroupId is null) ||
            !reservation.Recovery.PositionIds.SequenceEqual(ids))return false;
        var formula=SqlPositionNumericPolicy.HasFormula(number.Field);
        var targets=new HashSet<SqlWriteTarget>();
        return prepared.Intent.Changes.Count==ids.Length*(formula?2:1) && prepared.Intent.Changes.All(c=>
            c.Target.Entity==SqlWriteEntity.Position && targets.Add(c.Target) &&
            (effectiveOriginals??reservation.Originals).Numbers.TryGetValue((c.Target.Id,reservation.Field),out var original) &&
            (c.Target.Field==reservation.Field && c.Expected.Equals(original.Value) ||
                formula && c.Target.Field==SqlPositionNumericPolicy.FormulaTarget(number.Field) && c.Expected.Equals(original.FormulaEvidence))) &&
            targets.Select(t=>t.Id).ToHashSet().SetEquals(ids);
    }

    private static bool GroupWorkEnqueue(ScopedCellBurst burst,long id,string field,SqlWritePreparedCommand prepared,
        CellEditRecoveryLedger.Attempt? recovery) => burst.GroupLane is { } lane &&
        burst.Accepted.Count<lane.Reservations.Count && lane.Reservations[burst.Accepted.Count] is { } own &&
        ReferenceEquals(own.Prepared,prepared) && ReferenceEquals(own.Recovery,recovery) && own.Field==field &&
        own.MemberIds[0]==id && own.FullMembership is not null && own.ConflictFreePrefix is {} prefix &&
        GroupWorkPrefixCurrent(burst,prefix);

    private static bool GroupWorkPrefixCurrent(ScopedCellBurst burst,SqlWritePreparedCommand[] prefix)
    {
        if(burst.Accepted.Count!=prefix.Length)return false;
        for(var i=0;i<prefix.Length;i++)
            if(!ReferenceEquals(prefix[i],burst.Accepted[i].Command))return false;
        return true;
    }

    private static bool GroupWorkMatches(CostGroupReservation reservation,ScopedCellInput item) =>
        ReferenceEquals(reservation.Prepared,item.Command) && ReferenceEquals(reservation.Recovery,item.Recovery) &&
        reservation.MemberIds[0]==item.Id && reservation.Field==item.Field &&
        reservation.FullMembership is not null && reservation.ConflictFreePrefix is not null;

    private static bool GroupWorkAccepted(ScopedCellBurst burst,ScopedCellInput item) =>
        burst.GroupLane is { } lane && lane.Reservations.Any(r=>GroupWorkMatches(r,item));

    // The previous group may reach its own terminal ACK while the next
    // exact editor is still open. That editor correctly defers readback;
    // it must also be able to append to the confirmed but unpublished FIFO.
    // An active, unpublished reader can be superseded only by BeginningEdit
    // after proving the whole positive group prefix and the exact new selector.
    private bool CostGroupLaneAvailable(ScopedCellBurst burst,string mode,bool readingOwn=false) =>
        readingOwn ? CanContinueCostGroupReadback(burst,mode) :
        burst.Running ? CostGroupBurstCurrent(burst,mode) :
            CompleteIdleCostGroupLane(burst,mode);

    private bool CostGroupBurstCurrent(ScopedCellBurst burst,string mode,bool reserved=false) =>
        burst.GroupLane is {} lane && lane.Mode==mode && (mode!="estimate" || lane.Owner()) &&
        ScopedCellBurstCurrent(burst,mode=="estimate"?null:mode,reserved:reserved);

    private bool CompleteIdleCostGroupLane(ScopedCellBurst burst,string mode) =>
        !burst.Running && burst.GroupLane?.Mode==mode && _saveAwaitingReadback && !_scopedWritePending &&
        ScopedQueuePending==0 && CostGroupBurstCurrent(burst,mode) && CompleteGroupWorkReceipts(burst);

    private bool CompleteGroupWorkReceipts(ScopedCellBurst burst) => burst is {Running:false,GroupLane:{ } lane,Arrival:null} &&
        lane.Reservations.Count==burst.Accepted.Count && burst.Accepted.Count>0 && burst.Next==burst.Accepted.Count &&
        burst.Pending.Count==0 && burst.Preparation.IsCompletedSuccessfully && ExactGroupWorkReceiptPrefix(burst,burst.Accepted.Count);

    // Recovery only. A reserved but provably never submitted tail has no
    // receipt. Only reconcile the actual, successful prefix with the native
    // reader; this must never re-open or supersede an editor after refusal.
    private bool CanCollectGroupPrefixAfterRefusal(ScopedCellBurst burst) =>
        burst is {Running:false,GroupLane:{} lane,Arrival:null,ReadbackFailure:null} && _saveAwaitingReadback &&
        _serverConflict && lane.RefusedTailError is not null && ReferenceEquals(lane.RefusedTailError,_saveError) &&
        !_scopedWritePending && _scopedQueue is {Blocked:false} && ScopedQueuePending==0 && _scopedUnresolved is null &&
        _scopedConfirmedReadback is null && _scopedStageReadbacks.Count==0 && !_stageReadbackRequired &&
        ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
        burst.Nonce==_scopedReadNonce && burst.Connection==_sqlConnectionString &&
        burst.Accepted.Count>0 && burst.Next==burst.Accepted.Count && burst.Pending.Count==0 &&
        burst.Preparation.IsCompletedSuccessfully && lane.Reservations.Count>burst.Accepted.Count &&
        lane.Reservations.Skip(burst.Accepted.Count).All(r=>r.RefusedBeforeTicket) &&
        (lane.Reservations.Take(burst.Accepted.Count).Any(r=>r.Key is not null) ||
            lane.Mode is ("estimate" or "materials" or "summary") && lane.CompanyBasis is {} financial &&
                lane.Reservations.Take(burst.Accepted.Count).All(r=>r is {Key:null,FinancialReservation:not null,Prepared.Adapter:SqlFinancialGraphCommand} &&
                    ReferenceEquals(r.FinancialBasis,financial)) ||
            lane.Mode=="summary" && burst.Accepted.All(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand {IsIndependentCompanySummaryWorkScalar:true})) &&
        ExactGroupWorkReceiptPrefix(burst,burst.Accepted.Count);

    // Historical accepted operations retain their actual positive receipts.
    // The existing target-index map owns only the last confirmed operation
    // at a key; an older same-field receipt is not a newer current value.
    private bool ExactGroupWorkReceiptPrefix(ScopedCellBurst burst,int count)
    {
        if(burst.GroupLane is not {} lane || count<=0 || count>burst.Accepted.Count ||
            burst.Accepted.Count>lane.Reservations.Count)return false;
        var terminal=new Dictionary<SqlWriteTarget,ScopedCellInput>();
        for(int i=0;i<burst.Accepted.Count;i++)
        {
            var item=burst.Accepted[i];var slot=lane.Reservations[i];
            if(item.ConfirmedReceipt is not {} own)
            {if(i<count)return false;continue;}
            if(!GroupWorkMatches(slot,item) || slot.ConflictFreePrefix!.Length!=i || !OwnCellCompletion(burst,item))return false;
            var target=own.Changes[0].Target;
            if(terminal.TryGetValue(target,out var prior) && !slot.SerialPredecessors.Any(p=>ReferenceEquals(p,prior)))return false;
            terminal[target]=item;
        }
        return terminal.Count==_scopedCellReadbacks.Count && terminal.All(p=>_scopedCellReadbacks.TryGetValue(p.Key,out var held) &&
            ReferenceEquals(held.Adapter,p.Value.Command.Adapter) && ReferenceEquals(held.Receipt,p.Value.ConfirmedReceipt));
    }

    private static bool CostGroupReadOwnerCurrent(InputReadback lease,string mode) =>
        lease.Burst.GroupLane is {} lane && lane.Mode==mode && lane.Owner() &&
        lease.Count==lease.Burst.Accepted.Count;

    private bool CanContinueCostGroupReadback(ScopedCellBurst burst,string mode) =>
        _inputReadback is {} lease && lease.Mode==mode && ReferenceEquals(lease.Burst,burst) &&
        CostGroupReadOwnerCurrent(lease,mode) && InputVisitCurrent(lease) &&
        CanContinueInputReadback(lease.Request,lease.Read,burst);

    private bool TryContinueCostGroupReadback(string mode) => TryContinueScopedInputReadback(mode,costGroupReadback:true);

    // The original quick or prepared KP pair still owns its first group and
    // existing scalar/note/member-quantity routes. Only a second, proven
    // disjoint literal group may adopt that single actual slot here.
    private (EstimatePurchasePair Pair,ScopedCellInput Input,EditableEstimateRow Header)? EstimateGroupFifoAnchor(ScopedCellBurst burst)
    {
        if(burst is not {GroupLane:null,CostTabOwner:null,CompanyRows:null,StageSnapshot:null,Arrival:null,
                PurchasePair:{} pair,Accepted:[var first],CanProjectEstimateMoney:true} ||
            !burst.Preparation.IsCompletedSuccessfully || pair.Members.Length is <2 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            pair.Projection is {MemberQuantity:not null} || pair.Projection is {} sale && !sale.Following.IsEmpty ||
            first.Field is not ("price" or "purchase_price") || first.Field=="price" && pair.Projection is null ||
            first.Command.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentEstimateNumericGroup:true} number ||
            first.Command.Intent.OperationId!=pair.Operation || first.Id!=pair.Members[0] || first.PricePreview is null ||
            !first.Recovery.PositionIds.SequenceEqual(pair.Members) || !number.MatchesOwnedEstimateNumericSelection(pair.Key,pair.Members,pair.Members) ||
            !PendingOrConfirmedPrice(first) || first.Completion.IsCompleted && !OwnCellReceipt(burst,first) ||
            !ScopedQueueIntentCurrent(first.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            _scopedGroupPricePreview is not {} header || !pair.Holds(header) || !GridSelectionScope.IsCurrentRow(EstimateGrid,header) ||
            _cellMoneyUnknown || _cellMoneyEdits.Count!=(first.Field=="price" && !pair.IsBulk?pair.Members.Length:0) ||
            _cellMoneyEdits.Any(e=>e.Field!="price" || !pair.Contains(e.PositionId)))return null;
        if(pair.IsBulk)
        {
            if(pair.Projection is not {Prepared:{IsBulk:true} bulk} projection ||
                !ReferenceEquals(bulk.Command,number) || !ReferenceEquals(projection.Command,number) ||
                projection.Price!=bulk.Price || projection.Amount!=(bulk.Amount??header.Source.Amount) ||
                _scopedCells is not {} native || _scopedEstimateIdentity is not {} identity ||
                !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) || !bulk.HoldsIndependentBulk(identity,pair.Key,native.Numbers) ||
                !header.GroupMemberIds.SequenceEqual(pair.Members) ||
                (first.Field=="price" ? bulk.MoneyPreview is null || !ReferenceEquals(_bulkMoneyBasis,bulk.MoneyPreview) :
                    bulk.MoneyPreview is not null || _bulkMoneyBasis is not null))return null;
        }
        else if(pair.Members.Length>SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers)
        {
            // Both medium rates were proved by the existing worker. A sale
            // owns its native quantities and amount; a plan owns its exact
            // purchase keys, but no monetary image or change to the footer.
            if(pair.Projection is not {Prepared:{IsBulk:false} proof} projected ||
                !ReferenceEquals(proof.Command,number) || !ReferenceEquals(projected.Command,number) || projected.Price!=proof.Price ||
                SqlPositionNumericPolicy.Column(proof.Command.Field)!=first.Field ||
                (first.Field=="price" ? proof.Amount is null || proof.MoneyPreview is null || projected.Amount!=proof.Amount :
                    proof.Amount is not null || proof.MoneyPreview is not null || projected.Amount!=header.Source.Amount) ||
                _scopedCells is not {} native || _scopedEstimateIdentity is not {} identity ||
                !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) || !proof.MatchesOwner(identity,pair.Key) ||
                !(first.Field=="purchase_price"?proof.MatchesPurchaseOpening(native.Numbers):proof.Matches(native.Numbers)))return null;
        }
        else if(pair.Projection?.Prepared is not null || (first.Field=="price")!=(pair.Projection is not null))return null; // unchanged quick route
        return (pair,first,header);
    }

    // Same grouping uses the mounted physical root even when it is a member
    // of an expanded group. The edited group itself stays excluded by its
    // native key/membership; neither hidden rows nor component rows can enter.
    private static string EstimateGroupFifoKey(EditableEstimateRow row) => row.IsGroup?row.GroupKey:EstimateGroups.Key(row.Source.Name,row.Source.Unit);
    private bool EstimateGroupPhysicalMounted(EditableEstimateRow row) =>
        (row.DisplayIndentLevel==0 || row.DisplayIndentLevel==1 && _expandedGroupKeys.Contains(EstimateGroupFifoKey(row))) &&
        ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) && GridSelectionScope.IsCurrentRow(EstimateGrid,row);

    private Func<bool> CaptureEstimateGroupFifoOwner(ScopedCellBurst burst,ScopedCells originals,SqlEstimateIdentityOriginal identity)
    {
        var items=EstimateGrid.ItemsSource;var viewRows=_rows;var groups=_preparedGroups;var visit=_scopedEstimateVisit;var session=_scopedSession;
        var publication=EstimateGridRowUpdates.PublicationVersionFor(EstimateGrid);
        return ()=>session==_scopedSession && visit==_scopedEstimateVisit && OrdinaryEstimateMoneyOwner &&
            _doc.CompanyId is null && _temporaryGroupMode==EstimateGroups.Same && !_noPriceTemporaryView && !_searchPending &&
            !_estimateProjectionPublishing && _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible &&
            ReferenceEquals(groups,_preparedGroups) && ReferenceEquals(groups?.Rows,burst.Document.Rows) &&
            ReferenceEquals(viewRows,_rows) && ReferenceEquals(items,EstimateGrid.ItemsSource) &&
            publication==EstimateGridRowUpdates.PublicationVersionFor(EstimateGrid) &&
            ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) && ReferenceEquals(originals,_scopedCells) &&
            ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) &&
            burst.Nonce==_scopedReadNonce && burst.Connection==_sqlConnectionString;
    }

    private CostGroupReservation? RetainEstimateGroupPair(
        (EstimatePurchasePair Pair,ScopedCellInput Input,EditableEstimateRow Header) anchor,ScopedCells originals,SqlEstimateIdentityOriginal identity)
    {
        if(anchor.Input.Command.Adapter is not SqlPurchasePriceKeyCommand first ||
            (anchor.Pair.IsBulk ? anchor.Pair.Projection?.Prepared?.HoldsIndependentBulk(identity,anchor.Pair.Key,originals.Numbers)!=true :
                !first.MatchesOwnedEstimateNumericSelection(identity,anchor.Pair.Key,anchor.Pair.Members,anchor.Pair.Members) ||
                !EstimateGroupPriceNativeReady(anchor.Header,anchor.Input.Field,anchor.Pair.Members,originals,allowPreparedGroup:true)))return null;
        var retained=new CostGroupReservation(new(SqlCostGroupMode.EstimateSame,0,anchor.Pair.Key,""),anchor.Pair.Members,originals,
            anchor.Input.Field,anchor.Input.Recovery.Input,anchor.Header,anchor.Input.Recovery)
            {Prepared=anchor.Input.Command,FullMembership=anchor.Pair.Members,ConflictFreePrefix=[]};
        return anchor.Pair.IsBulk || ExactGroupWorkCommand("estimate",retained,anchor.Input.Command,anchor.Pair.Members)?retained:null;
    }

    private bool EstimateGroupPhysicalSource(EditableEstimateRow row,string field,ScopedCells cells,SqlEstimateIdentityOriginal identity)
    {
        if(field is not ("qty" or "price" or "purchase_price") || row is not
            {IsGroup:false,IsVirtual:false,IsSystem:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null} ||
            row.Id<=0 || !EstimateGroupPhysicalMounted(row) || !identity.Rows.TryGetValue(row.Id,out var root) || root.SourceOwner is not null ||
            !HasPublishedIndependentLeaf(row.Id,_scopedCursor,_scopedReadNonce) || !cells.Numbers.TryGetValue((row.Id,field),out var native) ||
            native is {GroupMaterialPriceOnly:true} || native.FormulaEvidence.Value is not null ||
            native.Identity is not {NumericOwner:null,NoteOwner:null,Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
            !SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,native))return false;
        return field=="purchase_price" ? (native.Value.Value is double raw ? double.IsFinite(raw) && raw>=0 &&
            Money.FromDouble(raw)==row.Source.PurchasePrice : native.Value.Value is null && row.Source.PurchasePrice is null) :
            CanProjectIndependentLeaf(row.Source,field,cells);
    }

    // Only the actual solitary old scalar can be adopted in reverse. No
    // repeat, opposing dependent field, note, warm tab or linked graph enters
    // the group lane merely because its first ID is different.
    private CostGroupReservation? EstimateGroupScalarAnchor(ScopedCellBurst burst,bool confirmed=false)
    {
        if(burst is not {GroupLane:null,PurchasePair:null,CostTabOwner:null,CompanyRows:null,StageSnapshot:null,Arrival:null,
                FinancialRootBasis:null,LinkedPriceSeries:null,LinkedQuantities:null,AddressedPurchaseLane:false,CrossNotesJoined:false,
                Accepted:[var first],CanProjectEstimateMoney:true} || !burst.Preparation.IsCompletedSuccessfully || _cellMoneyUnknown ||
            _doc.CompanyId is not null || _temporaryGroupMode!=EstimateGroups.Same || _noPriceTemporaryView ||
            _scopedCells is not {} native || _scopedEstimateIdentity is not {} identity || !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) ||
            first.Id is <=0 or >int.MaxValue || first.Command.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentEstimateLaneScalar:true} ||
            first.PricePreview is null || !PendingOrConfirmedPrice(first) || (confirmed || first.Completion.IsCompleted) && !OwnCellReceipt(burst,first) ||
            !ScopedQueueIntentCurrent(first.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            RowViewIndex.MountedPosition((int)first.Id) is not {} row || !EstimateGroupPhysicalSource(row,first.Field,native,identity) ||
            !(first.Field=="purchase_price"?_cellMoneyEdits.Count==0:HasMixedRootDraft(first,allowWaiting:true)))return null;
        var retained=new CostGroupReservation(null,[first.Id],native,first.Field,first.Recovery.Input,row,first.Recovery)
            {Prepared=first.Command,FullMembership=[first.Id],ConflictFreePrefix=[]};
        return ExactGroupWorkCommand("estimate",retained,first.Command,[first.Id])?retained:null;
    }

    private bool ExactEstimateGroupPromotionPrefix(ScopedCellBurst burst) =>
        OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && _temporaryGroupMode==EstimateGroups.Same && !_noPriceTemporaryView &&
        (EstimateGroupFifoAnchor(burst) is {} anchor && OwnCellReceipt(burst,anchor.Input) || EstimateGroupScalarAnchor(burst,confirmed:true) is not null);

    private const int CompanyEstimateGroupLimit=128;

    // One reverse-promotion proof for all three native financial views.
    // The issuing series, immutable reservation and actual FIFO receipt stay
    // authoritative. Each tab supplies its already-mounted actual draft only.
    private CostGroupReservation[]? CompanyFinancialScalarPrefix(ScopedCellBurst burst,ScopedFinancialBasis financial,
        string mode,ScopedCells cells,bool confirmed,Func<FinancialReservation,ScopedCellInput,object?> mounted)
    {
        if(burst is not {GroupLane:null,PurchasePair:null,CostTabReadOwner:null,Arrival:null,
                StageSnapshot:null,AddressedPurchaseLane:false,LinkedPriceSeries:null,LinkedQuantities:null,
                DeferredFinancial:null,CrossNotesJoined:false,CrossNoteSeries:null,HasCrossTabSale:false,
                FinancialTextReservations:{Count:0},CompanyRows:{} touched,FinancialReservations:{} slots,
                LastFinancialReservation:{} latest,FinancialParentDeferred:false,ReadbackFailure:null} ||
            !ReferenceEquals(burst.FinancialRootBasis,financial) || financial.FinancialRoots is not {} series ||
            _financialRootPassive is not null || !OrdinaryEstimateMoneyOwner || _visibleEstimateMode!=mode ||
            (mode=="estimate"?burst.CostTabOwner is not null:burst.CostTabOwner?.Invoke()!=true) ||
            !ReferenceEquals(cells,mode switch {"estimate"=>_scopedCells,"materials"=>_scopedMaterialsCells,"summary"=>_scopedSummaryNumbers,_=>null}) ||
            !ReferenceEquals(burst.Document,_estimate) || !FinancialRootBasisCurrent(financial,mode) ||
            !ReferenceEquals(burst.Cursor,_scopedCursor) || !ReferenceEquals(burst.Cursor,_scopedIdentityCursor) ||
            !ReferenceEquals(burst,_scopedCellBurst) || burst.Nonce!=_scopedReadNonce || burst.Connection!=_sqlConnectionString ||
            _scopedEstimateIdentity is not {} identity || identity.Owner!=financial.Original.Identity || identity.Nonce!=burst.Nonce ||
            !(burst.PromotingScalarPreparation??burst.Preparation).IsCompletedSuccessfully || slots.Count is <1 or >=CompanyEstimateGroupLimit || slots.Count!=burst.Accepted.Count ||
            slots.Count!=touched.Count || slots.Count!=latest.Count || !FinancialRootReadLeaseCurrent(burst) ||
            confirmed && !ExactFinancialRootPrefix(burst))return null;
        var retained=new CostGroupReservation[slots.Count];var ids=new HashSet<long>();
        for(int i=0;i<slots.Count;i++)
        {
            var ticket=slots[i];var accepted=burst.Accepted[i];var id=ticket.Position;
            if(ticket.Previous is not null || ticket.Label is not null || id is <=0 or >int.MaxValue ||
                !ids.Add(id) || !touched.Contains(id) || !ReferenceEquals(latest.GetValueOrDefault(id),ticket) ||
                accepted.Id!=id || accepted.Field!=ticket.Field || accepted.PricePreview is null ||
                !PendingOrConfirmedPrice(accepted) || !ScopedQueueIntentCurrent(accepted.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
                accepted.Command.Adapter is not SqlFinancialGraphCommand writer ||
                (confirmed || accepted.Completion.IsCompleted) && (!OwnCellReceipt(burst,accepted) ||
                    !series.OwnsReceipt(writer,accepted.ConfirmedReceipt!,_scopedSession)) ||
                mounted(ticket,accepted) is not {} physical)return null;
            // The public cell map is only the opening reference. The scalar
            // proof remains the issuing series and actual prepared ticket.
            var reservation=new CostGroupReservation(null,[id],cells,ticket.Field,ticket.Input,physical,accepted.Recovery)
            {
                FinancialBasis=financial,FinancialReservation=ticket,Prepared=accepted.Command,
                FullMembership=[id]
            };
            if(!ExactGroupWorkCommand(mode,reservation,accepted.Command,[id]))return null;
            retained[i]=reservation;
        }
        return retained;
    }

    private CostGroupReservation[]? CompanyEstimateScalarPrefix(ScopedCellBurst burst,ScopedFinancialBasis financial,bool confirmed)
    {
        if(_cellMoneyUnknown || _bulkMoneyBasis is not null || _scopedCells is not {} cells ||
            !ReferenceEquals(burst.FinancialRootOriginRows,EstimateGrid.ItemsSource) || burst.FinancialRootOriginVisit!=_scopedEstimateVisit ||
            !SingletonGroupedMoneyView(burst.Document))return null;
        int money=0;
        var retained=CompanyFinancialScalarPrefix(burst,financial,"estimate",cells,confirmed,(ticket,_)=>
        {
            if(RowViewIndex.MountedPosition((int)ticket.Position) is not {} physical ||
                _preparedGroups?.IsSingletonLeaf(physical.Source)!=true || !FinancialRootNumericDisplayReady(physical,ticket.Field,financial))return null;
            // Keep the existing common totals draft; never replay an inferred
            // value or manufacture another scalar after promotion.
            if(EstimateEditPreview.AffectsMoney(ticket.Field) && (money>=_cellMoneyEdits.Count ||
                !ReferenceEquals(_cellMoneyEdits[money++].FinancialReservation,ticket)))return null;
            return physical;
        });
        return money==_cellMoneyEdits.Count?retained:null;
    }

    // Availability probes do not mutate a burst or its readback lease.
    // BeginningEdit can retire only its actual positively confirmed reader;
    // Enter rechecks the same disjoint scalar prefix before transfer.
    private bool CompanyFinancialGroupPromotionCurrent(ScopedCellBurst burst,string mode,bool readingOwn=false,bool checkedLease=false) =>
        readingOwn ? _inputReadback is {} lease && lease.Mode==mode && ReferenceEquals(lease.Burst,burst) &&
            lease.Count==burst.Accepted.Count && InputVisitCurrent(lease) &&
            (checkedLease || CanContinueInputReadback(lease.Request,lease.Read,burst)) :
            ScopedCellBurstCurrent(burst,mode=="estimate"?null:mode) &&
                (burst.Running || _saveAwaitingReadback && !_scopedWritePending && ScopedQueuePending==0);

    private CostGroupReservation[]? CompanyEstimateGroupPromotion(ScopedCellBurst burst,ScopedFinancialBasis financial,
        EditableEstimateRow group,bool readingOwn=false,bool checkedLease=false)
    {
        if(!group.IsGroup || !GridSelectionScope.IsCurrentRow(EstimateGrid,group) ||
            CompanyEstimateScalarPrefix(burst,financial,confirmed:readingOwn || !burst.Running) is not {} prior ||
            group.GroupMemberIds.Count>CompanyEstimateGroupLimit-prior.Length || prior.Length>=SqlWriteQueueMode.MaxPendingCommands)return null;
        var members=group.GroupMemberIds.ToHashSet();
        if(prior.Any(r=>r.Row is not EditableEstimateRow physical || EstimateGroupFifoKey(physical)==group.GroupKey ||
            members.Contains(r.MemberIds[0])))return null;
        return CompanyFinancialGroupPromotionCurrent(burst,"estimate",readingOwn,checkedLease)?prior:null;
    }

    private sealed class CompanyFinancialGroupPromotionLease(CostGroupLane lane,Func<bool> rollbackNeeded,Action rollback):IDisposable
    {
        internal CostGroupLane Lane=>lane;
        internal bool RollbackNeeded=>rollbackNeeded();
        public void Dispose(){if(RollbackNeeded)rollback();}
    }

    // Transfer only at Enter after the actual group opener and prefix have
    // been proved. Keep the same burst, accepted writers, SQL and history.
    // If no group reserves, restore the original scalar lane, not another queue.
    private CompanyFinancialGroupPromotionLease? PromoteCompanyFinancialGroup(ScopedCellBurst burst,
        ScopedFinancialBasis financial,string mode,Func<bool> owner,CostGroupReservation[] prior,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? retainedSameSuppliers=null)
    {
        if(retainedSameSuppliers is not null && (mode!="summary" || prior.Length!=1) ||
            burst.GroupLane is not null || !ReferenceEquals(burst.FinancialRootBasis,financial) ||
            prior.Length==0 || prior.Length!=burst.Accepted.Count || burst.FinancialReservations is not {} slots ||
            slots.Count!=prior.Length || !ReferenceEquals(burst,_scopedCellBurst) ||
            prior.Where((r,i)=>!ReferenceEquals(r.Prepared,burst.Accepted[i].Command) ||
                !ReferenceEquals(r.Recovery,burst.Accepted[i].Recovery) || !ReferenceEquals(r.FinancialReservation,slots[i]) ||
                !ReferenceEquals(r.FinancialBasis,financial)).Any() || !owner())return null;
        var oldRows=burst.CompanyRows;var oldBasis=burst.FinancialRootBasis;var oldNumbers=burst.FinancialReservations;
        var oldLatest=burst.LastFinancialReservation;var oldText=burst.FinancialTextReservations;
        var oldOwner=burst.CostTabOwner;var oldReadOwner=burst.CostTabReadOwner;var oldMoney=burst.CanProjectEstimateMoney;
        if(mode=="estimate"?oldOwner is not null:oldOwner?.Invoke()!=true)return null;
        var lane=new CostGroupLane(mode,()=>owner() && (oldOwner?.Invoke()??true)){CompanyBasis=financial,
            RetainedSameSuppliers=retainedSameSuppliers};
        for(int i=0;i<prior.Length;i++)
        {
            var slot=prior[i];
            slot.ConflictFreePrefix=burst.Accepted.Take(i).Select(a=>a.Command).ToArray();
            lane.Reservations.Add(slot);lane.Members.UnionWith(slot.MemberIds);lane.FullMembers.UnionWith(slot.FullMembership!);
        }
        burst.GroupLane=lane;
        burst.CompanyRows=null;burst.FinancialRootBasis=null;burst.FinancialReservations=null;
        burst.LastFinancialReservation=null;burst.FinancialTextReservations=null;
        if(mode!="estimate")
        {burst.CostTabOwner=lane.Owner;burst.CostTabReadOwner=null;burst.CanProjectEstimateMoney=false;}
        return new(lane,()=>ReferenceEquals(burst.GroupLane,lane) && lane.Reservations.Count==prior.Length,()=>
        {
            burst.GroupLane=null;burst.CompanyRows=oldRows;burst.FinancialRootBasis=oldBasis;
            burst.FinancialReservations=oldNumbers;burst.LastFinancialReservation=oldLatest;burst.FinancialTextReservations=oldText;
            burst.CostTabOwner=oldOwner;burst.CostTabReadOwner=oldReadOwner;burst.CanProjectEstimateMoney=oldMoney;
        });
    }

    // A repeat may open from the already submitted typed postimage, never a
    // formatted pending value or a group whose worker still has no real ticket.
    // Keep this first serial KP route pure: mixed scalar/group windows are disjoint.
    private CostGroupReservation? CompanyEstimateSerialPredecessor(EditableEstimateRow row,string field)
    {
        if(!row.IsGroup || _scopedCellBurst is not {GroupLane:{Mode:"estimate",CompanyBasis:not null} lane} burst ||
            lane.Reservations.Any(r=>r.FinancialReservation is not null))return null;
        var key=new CostGroupKey(SqlCostGroupMode.EstimateSame,0,EstimateGroupFifoKey(row),"");
        var cohort=lane.Reservations.Where(r=>r.Key==key).ToArray();
        if(cohort.Length==0)return null;
        var ids=row.GroupMemberIds.ToArray();
        if(!SerialMaterialCohort(cohort,key,ids,row,field))return null;
        foreach(var prior in cohort)
        {
            var index=lane.Reservations.IndexOf(prior);
            if(prior.FullMembership is not {} full || !full.SequenceEqual(ids) || prior.RefusedBeforeTicket ||
                prior.Prepared?.Adapter is not SqlPurchasePriceKeyCommand {IsCompanyEstimateMaterialGroup:true} ||
                index<0 || index>=burst.Accepted.Count || !GroupWorkMatches(prior,burst.Accepted[index]) ||
                !PendingOrConfirmedPrice(burst.Accepted[index]))return null;
        }
        return cohort[^1];
    }

    // Native company group-only operands stay private to the editor and its
    // real reservation. Do not publish them into the scalar KP map or infer
    // a vacant procurement from a displayed zero/fact.
    private (ScopedFinancialBasis Financial,SqlEstimateIdentityOriginal Identity)? CompanyEstimateGroupContext(
        EditableEstimateRow row,string? field,bool readingOwn=false)
    {
        if((row.IsGroup ? field is not ("price" or "purchase_price") :
                field is not ("price" or "purchase_price" or "qty" or "work_price")) || _doc.CompanyId is not >0 ||
            !OrdinaryEstimateMoneyOwner || _temporaryGroupMode!=EstimateGroups.Same || _noPriceTemporaryView || _searchPending ||
            _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible || _estimateProjectionPublishing ||
            _estimate is not {Locked:false} document || !ReferenceEquals(_preparedGroups?.Rows,document.Rows) ||
            _scopedCursor is not {IsPartial:false} floor || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || _scopedEstimateFinancial is not {} financial ||
            !FinancialBasisCurrent(financial,floor) || financial.Original.Identity!=identity.Owner ||
            !SqlNoteWriteBaseline.IsIndependentNumericOwner(identity.Owner) || identity.Owner.CompanyId!=_doc.CompanyId ||
            financial.Original.FixtureNonce!=_scopedReadNonce || financial.FinancialRoots is null ||
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            row is not {IsAreaSummary:false,OutOfKp:false} ||
            (row.IsGroup ? row.GroupMemberIds.Count is <2 or >CompanyEstimateGroupLimit :
                row is not {IsVirtual:false,IsSystem:false,IsSub:false,Source.ParentPositionId:null} ||
                (row.DisplayIndentLevel==0 ? !FinancialRootNumericView(row) || _preparedGroups!.IsSingletonLeaf(row.Source)!=true :
                    field is not ("qty" or "price" or "purchase_price") || CaptureCompanyExpandedEstimateGroup(row,document,identity) is null)) ||
            !GridSelectionScope.IsCurrentRow(EstimateGrid,row))return null;
        if(_scopedCellBurst is {} burst)
        {
            if(burst.GroupLane is null)
                return row.IsGroup && CompanyEstimateGroupPromotion(burst,financial,row,readingOwn) is not null?(financial,identity):null;
            var key=EstimateGroupFifoKey(row);
            if(burst.GroupLane is not {Mode:"estimate"} lane || !ReferenceEquals(lane.CompanyBasis,financial) ||
                lane.Reservations.Count>=SqlWriteQueueMode.MaxPendingCommands ||
                // The mixed typed terminal reader owns at most 128 physical
                // originals in a window. Keep pure group limits unchanged.
                (!row.IsGroup || lane.Reservations.Any(r=>r.FinancialReservation is not null)) &&
                    lane.Members.Count+(row.IsGroup?row.GroupMemberIds.Count:1)>CompanyEstimateGroupLimit ||
                !row.IsGroup && lane.Reservations.Where(r=>r.Key is not null).GroupBy(r=>r.Key).Any(g=>g.Count()>1) ||
                !CostGroupLaneAvailable(burst,"estimate",readingOwn))return null;
            var overlap=row.IsGroup?row.GroupMemberIds.Any(lane.Members.Contains):lane.Members.Contains(row.Id);
            var repeated=overlap && row.IsGroup?CompanyEstimateSerialPredecessor(row,field!):null;
            if(overlap && repeated is null)return null;
            // Preserve the cheap disjoint path. Only an overlapping exact
            // cohort needs to exclude all other prior physical memberships.
            var repeatedIds=repeated?.MemberIds.ToHashSet();
            if(lane.Reservations.Any(r=>r.Row is not EditableEstimateRow prior ||
                    (EstimateGroupFifoKey(prior)==key || repeatedIds is not null && r.MemberIds.Any(repeatedIds.Contains)) &&
                        (repeated is null || r.Key!=repeated.Key || !ReferenceEquals(r.Row,row)) ||
                    (r.FinancialReservation is not null ? !ReferenceEquals(r.FinancialBasis,financial) ||
                        r.Prepared is not null && r.Prepared.Adapter is not SqlFinancialGraphCommand :
                        r.Prepared is not null && r.Prepared.Adapter is not SqlPurchasePriceKeyCommand {IsCompanyEstimateMaterialGroup:true})))return null;
            // A failed optimistic *display* calculation cannot revoke a
            // positively confirmed, disjoint native group. An idle/own-read
            // lane above already proves every actual receipt and fences
            // failed/unknown writes; do not extend an unconfirmed prefix.
            if(_cellMoneyUnknown && (burst.Running || lane.Reservations.Any(r=>r.FinancialReservation is null ?
                r.Prepared?.Adapter is not SqlPurchasePriceKeyCommand {IsCompanyEstimateMaterialGroup:true} :
                r.Prepared?.Adapter is not SqlFinancialGraphCommand)))return null;
        }
        else if(!row.IsGroup || readingOwn || !ScopedEstimateReady(document) || !PreparedGroupMoneyReady)return null;
        return (financial,identity);
    }

    // BeginningEdit's eligibility probe and its actual editor capture ask
    // for the same native group. Keep only the last positive proof; it can
    // be handed to the existing pinned editor, never promoted to a new owner.
    private sealed record CompanyEstimateGroupProbe(EditableEstimateRow Row,EstimateRow Header,string Field,
        SqlEstimateIdentityOriginal Identity,long[] Ids,
        (ScopedFinancialBasis Financial,ScopedCells Numbers,EstimateRow[] Sources,decimal? Amount) Native);
    private CompanyEstimateGroupProbe? _companyEstimateGroupProbe;

    private bool CompanyEstimateGroupSourcesCurrent(IReadOnlyList<long> ids,EstimateRow[] sources)
    {
        if(sources.Length!=ids.Count)return false;
        var rows=RowViewIndex.ByPositionId;
        for(int i=0;i<ids.Count;i++)
            if(ids[i] is <=0 or >int.MaxValue || !rows.TryGetValue((int)ids[i],out var member) ||
                member is not {IsVirtual:false,IsGroup:false,IsSystem:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null} ||
                !ReferenceEquals(member.Source,sources[i]))return false;
        return true;
    }

    private (ScopedFinancialBasis Financial,ScopedCells Numbers,EstimateRow[] Sources,decimal? Amount)? CompanyEstimateGroupNative(
        EditableEstimateRow row,string? field,bool readingOwn=false)
    {
        if(!row.IsGroup || field is not ("price" or "purchase_price") ||
            CompanyEstimateGroupContext(row,field,readingOwn) is not {} context ||
            context.Financial.FinancialRoots is not {} roots)return null;
        var (financial,identity)=context;
        if(_companyEstimateGroupProbe is {} proved && ReferenceEquals(proved.Row,row) &&
            ReferenceEquals(proved.Header,row.Source) && proved.Field==field && ReferenceEquals(proved.Identity,identity) &&
            ReferenceEquals(proved.Native.Financial,financial) && row.GroupMemberIds.SequenceEqual(proved.Ids) &&
            CompanyEstimateGroupSourcesCurrent(proved.Ids,proved.Native.Sources))return proved.Native;
        _companyEstimateGroupProbe=null;
        var sources=new List<EstimateRow>(row.GroupMemberIds.Count);
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>(row.GroupMemberIds.Count);
        decimal openingAmount=0m;
        foreach(var id in row.GroupMemberIds)
        {
            if(id is <=0 or >int.MaxValue || !identity.Rows.TryGetValue(id,out var nativeRow) ||
                identity.HasChildren(id) || nativeRow is not {Parent:null,StageSource:null,Outside:false} ||
                !roots.CanReserve(financial.Original,id,field) || !roots.Operands.TryGetValue(id,out var operand) ||
                field=="purchase_price" && operand.Fact.Value is not null ||
                !RowViewIndex.ByPositionId.TryGetValue((int)id,out var member) ||
                member is not {IsVirtual:false,IsGroup:false,IsSystem:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null} ||
                EstimateGroups.Key(member.Source.Name,member.Source.Unit)!=row.GroupKey ||
                nativeRow.System!=member.Source.SystemId || nativeRow.Name.Value as string!=member.Source.Name ||
                nativeRow.Unit.Value as string!=member.Source.Unit)return null;
            var price=field=="price"?operand.Sale:operand.Plan;
            SqlWriteValue formula;
            try{formula=SqlFormulaKeyEvidence.Read(nativeRow.Formulas,field);}
            catch(InvalidDataException){return null;}
            if(!formula.Equals(price.FormulaEvidence) ||
                price.Price.Value is not (null or double) ||
                (price.Price.Value is double raw ? !double.IsFinite(raw) || raw<0d || raw>(double)NumberText.MaxNumber ||
                    Money.FromDouble(raw)!=(field=="price"?member.Source.Price:member.Source.PurchasePrice) :
                    field=="price"?member.Source.Price!=0m:member.Source.PurchasePrice is not null))return null;
            // The common group amount projector requires the unchanged
            // opening display. A native NULL price is distinct from numeric
            // zero; only its own raw witness may prove the same displayed 0.
            if(field=="price")
            {
                if(!nativeRow.Quantity.Equals(operand.Quantity) ||
                    (operand.Quantity.Value is double q ? !double.IsFinite(q) || q<0d || q>(double)NumberText.MaxNumber ||
                        Money.FromDouble(q)!=member.Source.Qty : operand.Quantity.Value is not null || member.Source.Qty!=0m) ||
                    member.Source.NativeReadValues is {} qtyRaw && !qtyRaw.MatchesSaleBefore("qty",operand.Quantity))return null;
                if(price.Price.Value is null && member.Source.NativeReadValues?.MatchesSaleBefore("price",price.Price)!=true ||
                    member.Source.NativeReadValues is {} rawSale && !rawSale.MatchesSaleBefore("price",price.Price))return null;
                try
                {
                    if(member.Source.Amount!=Money.Amount(member.Source.Qty,member.Source.Price))return null;
                    openingAmount+=member.Source.Amount;
                }
                catch(OverflowException){return null;}
            }
            var cell=new SqlScopedNumericCell(price.Identity.WithNumericOwner(identity.Owner),price.Field,price.Price,price.FormulaEvidence)
                {GroupMaterialPriceOnly=true};
            if(!numbers.TryAdd((id,field),cell))return null;
            sources.Add(member.Source);
        }
        // The group renders an exact zero amount as an empty/dash cell.
        // Admission owns the canonical source sum, not its nullable display.
        if(field=="price" && row.Source.Amount!=openingAmount ||
            !SqlPurchasePriceKeyCommand.AreOrderedSummaryMaterialOriginals(numbers.Values))return null;
        var proof=(Financial:financial,Numbers:new ScopedCells(new Dictionary<long,SqlNoteWriteBaseline>(),numbers,
            new Dictionary<(long,string),SqlNoteWriteBaseline>()),Sources:sources.ToArray(),Amount:field=="price"?(decimal?)openingAmount:null);
        _companyEstimateGroupProbe=new(row,row.Source,field,identity,row.GroupMemberIds.ToArray(),proof);
        return proof;
    }

    // Materials pins its group originals once at editor entry. КП must not
    // reconstruct those same native keys on every TextChanged/Enter ownership
    // check: check the exact frozen source references and current lane instead.
    // The actual command still runs the complete native selector proof below.
    private bool CompanyEstimateGroupOpeningCurrent(GroupFifoEditorOwner opening)
    {
        return opening.CompanyBasis is not null && opening.CompanyOriginals is not null &&
            opening.CompanySources is {} sources &&
            (opening.Field!="price" || opening.Row.Source.Amount==opening.CompanyAmount) &&
            (opening.CompanyPredecessor is null)==(opening.CompanyProjectedOriginals is null) &&
            (!opening.Row.IsGroup || ReferenceEquals(opening.CompanyPredecessor,CompanyEstimateSerialPredecessor(opening.Row,opening.Field))) &&
            EstimateGroupFifoOwnerCurrent(opening) && CompanyEstimateGroupSourcesCurrent(opening.Ids,sources);
    }

    private bool? TryQueueCompanyEstimateGroup(EditableEstimateRow row,string field,string input,string nonce,
        Func<bool>? ownerBeforeAdmission,Action? onReserved)
    {
        if(_doc.CompanyId is not >0 || !row.IsGroup || field is not ("price" or "purchase_price") ||
            _scopedFormulaEdit?.GroupFifo is not {CompanyBasis:{} financial,CompanyOriginals:{} numbers} opening)return null;
        if(!CompanyEstimateGroupOpeningCurrent(opening) || !ReferenceEquals(row,opening.Row) ||
            ownerBeforeAdmission?.Invoke()==false || _estimate is not {} document || _scopedCursor is not {} floor)return false;
        // The native material writer already owns the bounded arithmetic
        // parser and exact logical formula pre/post checks. Keep the same
        // rule as Materials/Summary; never create a second graph writer here.
        if(!SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input))
        {
            SetStatus(SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _)??"Недопустимая цена группы.",true);
            return false;
        }
        // The input callback may have changed the owner. Recheck the live
        // context and every pinned source, not a second parse of the same raw
        // formula maps. The worker below still proves the typed full selector.
        if(CompanyEstimateGroupContext(row,field) is not {} available || !ReferenceEquals(available.Financial,financial) ||
            !ReferenceEquals(available.Identity,opening.Identity) || !CompanyEstimateGroupOpeningCurrent(opening) ||
            opening.CompanySources is not {} members)return false;
        var ids=opening.Ids;var key=new CostGroupKey(SqlCostGroupMode.EstimateSame,0,opening.Key,"");
        var identity=opening.Identity;
        var displayed=opening.CompanyAmount;var session=_scopedSession;
        if(field=="price" && displayed is null)return false;
        bool Owner()=>EstimateGroupFifoOwnerCurrent(opening) && ReferenceEquals(financial,_scopedEstimateFinancial) &&
            FinancialBasisCurrent(financial,floor) && ReferenceEquals(document,_estimate);
        // The context above excludes overlaps except a proved predecessor.
        // A disjoint pending group must not turn a no-op into a SQL ticket.
        // The existing predecessor's own recovery remains authoritative.
        // Compare native nullable FLOAT and logical formula, not display price.
        bool NativeNoEffect()
        {
            var displayedNumbers=opening.CompanyProjectedOriginals??numbers;
            if(displayedNumbers.Numbers.Count!=ids.Length)return false;
            try
            {
                foreach(var id in ids)
                {
                    if(!displayedNumbers.Numbers.TryGetValue((id,field),out var cell) || !cell.GroupMaterialPriceOnly)return false;
                    if(!SqlPositionNumericPolicy.Unchanged(cell.Field,cell.Value,cell.FormulaEvidence,input))return false;
                }
                return identity.Group(key.Name).SequenceEqual(ids.Order());
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException){return false;}
        }
        if(Owner() && NativeNoEffect() && CompanyEstimateGroupOpeningCurrent(opening) && Owner())
        {
            StartupTrace.LiveMark("live_ui_estimate_group_exact_no_effect");
            // Retire the unchanged native textbox through its existing
            // callback; no receipt or pending local write is manufactured.
            try{onReserved?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            return true;
        }
        var burst=_scopedCellBurst??new ScopedCellBurst(document,floor,nonce,_sqlConnectionString,null){GroupLane=new("estimate",Owner){CompanyBasis=financial}};
        var promoted=burst.GroupLane is null?CompanyEstimateGroupPromotion(burst,financial,row):null;
        if(burst.GroupLane is null && promoted is null || !Owner())return false;
        // Preserve the exact pinned KP rows in the shared promotion owner.
        var pinned=promoted?.Select(r=>(Row:(EditableEstimateRow)r.Row,Source:((EditableEstimateRow)r.Row).Source)).ToArray();
        using var promotion=promoted is null?null:PromoteCompanyFinancialGroup(burst,financial,"estimate",()=>Owner() && pinned!.All(p=>
            ReferenceEquals(p.Row.Source,p.Source) && ReferenceEquals(RowViewIndex.MountedPosition(p.Row.Id),p.Row)),promoted);
        if(promoted is not null && promotion is null || burst.GroupLane is not {Mode:"estimate"})return false;
            var reservation=new CostGroupReservation(key,ids,numbers,field,input,row,_cellRecovery.Begin(ids,field,input,row.Source.Name))
                {OrderedMaterialRate=true};
            var queued=QueueCostGroup(burst,reservation,row.Source.Name,Owner,Owner,
                ()=>BeginEnteredGroupPricePreview(row,field,input),(priorWriters,effective)=>
                {
                    // The pinned second editor saw this exact typed postimage.
                    // Do not rebase its intended edit onto a newer group.
                    if(!ReferenceEquals(priorWriters.LastOrDefault(),opening.CompanyPredecessor?.Prepared?.Adapter))
                        throw new SqlWriteDependencyException("Изменился исходный редактор группы КП.");
                    var cells=ids.Select(id=>effective.Numbers[(id,field)]).ToArray();
                    var command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,cells,Guid.NewGuid(),session,
                        ids.ToDictionary(id=>id,_=>input),Guid.NewGuid(),SqlCostGroupOriginal.FromOwnedEstimate(cells,key.Name),
                        requireInEstimate:true,formulaCreationFromEstimateEditor:true,independentSummaryMaterialPrice:true);
                    if(!command.IsCompanyEstimateMaterialGroup ||
                        !command.MatchesCompanyEstimateMaterialGroupOriginal(identity,key.Name,effective.Numbers,priorWriters))
                        throw new SqlWriteDependencyException("Изменился исходный состав группы КП.");
                    var rates=EstimateGroups.PreparedRates(ids,field,command.Intent.Changes);
                    // Preview a repeated group's complete opening→latest raw
                    // price transition, not B.Expected against the old rows.
                    IReadOnlyList<SqlWriteChange>? cumulative=priorWriters.Length==0?command.Intent.Changes:
                        SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges(priorWriters.Append(command).ToArray());
                    var amount=field=="price" && cumulative is not null?
                        EstimateGroups.PreviewPreparedPriceAmount(members,ids,displayed!.Value,cumulative):null;
                    if(rates is not {IsUniform:true} || field=="price" && (rates.Uniform is null || amount is null))
                        throw new SqlWriteDependencyException("Не подтверждён пересчёт группы КП.");
                    var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                    return new PreparedCostGroupWork(prepared,ids,current=>BeginQueuedEstimateGroupPricePreview(row,field,input,ids,
                        rates.Uniform,amount,command,current));
                },onReserved:onReserved);
            if(queued && promoted is not null)StartupTrace.LiveMark("live_ui_estimate_company_scalar_group_reserved");
            return queued;
    }

    private bool EstimateGroupFifoEditorReady(EditableEstimateRow row,string? field,bool readingOwn=false,GroupFifoEditorOwner? pinnedGroup=null)
    {
        if(_doc.CompanyId is not null)
        {
            if(!readingOwn && pinnedGroup is {CompanyBasis:{} basis} opening &&
                ReferenceEquals(row,opening.Row) && field==opening.Field)
                return CompanyEstimateGroupContext(row,field) is {} context && ReferenceEquals(context.Financial,basis) &&
                    ReferenceEquals(context.Identity,opening.Identity) && CompanyEstimateGroupOpeningCurrent(opening);
            return row.IsGroup ? CompanyEstimateGroupNative(row,field,readingOwn) is not null :
                CompanyEstimateGroupScalarNative(row,field,readingOwn) is not null;
        }
        if(field is null || row.IsGroup&&(field is not ("price" or "purchase_price") ||
            row.GroupMemberIds.Count>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers) ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || _temporaryGroupMode!=EstimateGroups.Same ||
            _noPriceTemporaryView || _searchPending || _estimateProjectionPublishing || _cellMoneyUnknown ||
            _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible ||
            _scopedCellBurst is not {} burst || !ReferenceEquals(_preparedGroups?.Rows,burst.Document.Rows) ||
            !GridSelectionScope.IsCurrentRow(EstimateGrid,row) || _scopedCells is not {} cells || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(_scopedIdentityCursor,burst.Cursor))return false;
        var key=EstimateGroupFifoKey(row);
        if(!row.IsGroup)
        {
            if(!EstimateGroupPhysicalSource(row,field,cells,identity))return false;
            if(burst.GroupLane is {} scalarLane)
                return scalarLane is {Mode:"estimate",InitialFallback:null} &&
                    (!scalarLane.StartsPreparedEstimate || scalarLane.Reservations.Count>1 || burst.Accepted.Count>0) &&
                    CostGroupLaneAvailable(burst,"estimate",readingOwn) &&
                    scalarLane.Reservations.Count<SqlWriteQueueMode.MaxPendingCommands && scalarLane.Members.Count<SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
                    !scalarLane.Members.Contains(row.Id) && !scalarLane.Reservations.Any(r=>r.Key?.Name==key);
            // The old solitary pair's singleton routes remain unchanged.
            // An expanded physical member must promote the exact first group
            // into the same shared lane, not append a special second pair.
            if(row.DisplayIndentLevel!=1 || EstimateGroupFifoAnchor(burst) is not {} first ||
                first.Pair.Key==key || first.Pair.Contains(row.Id) ||
                first.Pair.Members.Length>=SqlPurchasePriceKeyCommand.MaxOwnedPositions)return false;
            return EstimateGroupPromotionReady(burst,readingOwn);
        }
        if(row.IsAreaSummary || row.OutOfKp || !EstimateGroupPriceNativeReady(row,field,row.GroupMemberIds.ToArray(),cells,allowPreparedGroup:true))return false;
        if(burst.GroupLane is {} lane)
            return lane.Mode=="estimate" && lane.InitialFallback is null && CostGroupLaneAvailable(burst,"estimate",readingOwn) &&
                lane.Reservations.Count<SqlWriteQueueMode.MaxPendingCommands &&
                row.GroupMemberIds.Count<=SqlPurchasePriceKeyCommand.MaxOwnedPositions-lane.Members.Count &&
                !lane.Reservations.Any(r=>r.Key?.Name==key || r.Key is null && r.Row is EditableEstimateRow scalar && EstimateGroupFifoKey(scalar)==key) &&
                !row.GroupMemberIds.Any(lane.Members.Contains);
        if(EstimateGroupFifoAnchor(burst) is {} anchor)
        {
            if(anchor.Pair.Key==key || row.GroupMemberIds.Any(anchor.Pair.Contains))return false;
        }
        else if(EstimateGroupScalarAnchor(burst,confirmed:readingOwn || !burst.Running) is not {} retained ||
            retained.Row is not EditableEstimateRow physical || EstimateGroupFifoKey(physical)==key || row.GroupMemberIds.Contains(retained.MemberIds[0]))return false;
        return EstimateGroupPromotionReady(burst,readingOwn);
    }

    private bool EstimateGroupPromotionReady(ScopedCellBurst burst,bool readingOwn) =>
        readingOwn ? _inputReadback is {} lease && lease.Mode=="estimate" && ReferenceEquals(lease.Burst,burst) &&
            InputVisitCurrent(lease) && CanContinueInputReadback(lease.Request,lease.Read,burst) && ExactEstimateGroupPromotionPrefix(burst) :
            ScopedCellBurstCurrent(burst) && (burst.Running || _saveAwaitingReadback && !_scopedWritePending &&
                ScopedQueuePending==0 && ExactEstimateGroupPromotionPrefix(burst));

    private bool TryContinueEstimateGroupFifoReadback(EditableEstimateRow row,string? field)
    {
        var ready=EstimateGroupFifoEditorReady(row,field,readingOwn:true);
        var resumed=ready && TryContinueScopedInputReadback("estimate",costGroupReadback:true,
            companyEstimateGroup:row.IsGroup?row:null);
        if(_doc.CompanyId is >0 && row.IsGroup && field is ("price" or "purchase_price"))
        {
            StartupTrace.LiveMark(!ready?"live_ui_estimate_company_group_read_candidate_refused":
                resumed?"live_ui_estimate_company_group_read_retired":"live_ui_estimate_company_group_read_lease_refused");
            if(_cellMoneyUnknown)StartupTrace.LiveMark("live_ui_estimate_company_group_money_preview_unavailable");
        }
        return resumed;
    }

    // Only the already published ordinary Same projection can reserve its
    // first medium literal group ahead of CPU preparation. The complete
    // native selector is still proved in the existing worker; never scan
    // the whole estimate to open a textbox on the dispatcher.
    private bool InitialEstimatePreparedGroupReady(EditableEstimateRow row,string field,string input,long[] ids,ScopedCells originals,string nonce)
    {
        if(field is not ("price" or "purchase_price") || ids.Length is <=SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers or >SqlPurchasePriceWriteCommand.MaxPositions ||
            input.Length>32 || field=="price" && string.IsNullOrWhiteSpace(input) || SqlFormulaKeyEvidence.FromInput(field,input).Value is not null ||
            SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out var value) is not null || field=="price" && value is not decimal ||
            _scopedCellBurst is not null || _scopedWritePending || _scopedUnresolved is not null || _estimate is not {} document ||
            !ScopedEstimateReady(document) || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null ||
            !PreparedGroupMoneyReady || _temporaryGroupMode!=EstimateGroups.Same || _noPriceTemporaryView || _searchPending ||
            _estimateProjectionPublishing || _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible ||
            !ReferenceEquals(_preparedGroups?.Rows,document.Rows) || !ReferenceEquals(originals,_scopedCells) ||
            _scopedEstimateIdentity is not {EstimateCells:true,Owner:{Schema32Fixture:true,CompanyId:null,AgreementId:null,AnnexNumber:"",Form:"" or "kp"}} identity ||
            identity.Owner!=_scopedStructureIdentity || nonce!=_scopedReadNonce || identity.Nonce!=nonce ||
            !ReferenceEquals(_scopedIdentityCursor,_scopedCursor) || _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            !row.IsGroup || !GridSelectionScope.IsCurrentRow(EstimateGrid,row) || !row.GroupMemberIds.SequenceEqual(ids) ||
            !EstimateGroupPriceNativeReady(row,field,ids,originals,allowPreparedGroup:true))return false;
        foreach(var id in ids)
        {
            var native=originals.Numbers[(id,field)];
            if(native.GroupMaterialPriceOnly || !identity.Rows.TryGetValue(id,out var root) || root.SourceOwner is not null ||
                native.Identity is not {NumericOwner:null,NoteOwner:null,Schema32Fixture:true} ||
                !SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,native))return false;
            var source=RowViewIndex.ByPositionId[(int)id].Source;
            if(field=="price"? !CanProjectIndependentLeaf(source,field,originals) ||
                    source.NativeReadValues is {} raw && !raw.MatchesSaleBefore("price",native.Value):
                native.Value.Value is double plan ? !double.IsFinite(plan) || plan<0 || plan>(double)NumberText.MaxNumber ||
                    Money.FromDouble(plan)!=source.PurchasePrice : native.Value.Value is not null || source.PurchasePrice is not null)return false;
        }
        return true;
    }

    private bool? TryQueueInitialEstimatePreparedGroup(EditableEstimateRow row,string field,string input,long[] ids,ScopedCells originals,
        string nonce,Func<bool>? ownerBeforeAdmission,Action? onReserved)
    {
        if(!InitialEstimatePreparedGroupReady(row,field,input,ids,originals,nonce) ||
            _estimate is not {} document || _scopedCursor is not {} cursor)return null;
        return TryQueueEstimateGroupFifo(row,field,input,ids,originals,nonce,ownerBeforeAdmission,onReserved,
            new ScopedCellBurst(document,cursor,nonce,_sqlConnectionString,null));
    }

    private bool TryQueueEstimateGroupFifo(EditableEstimateRow row,string field,string input,long[] ids,ScopedCells originals,
        string nonce,Func<bool>? ownerBeforeAdmission,Action? onReserved,ScopedCellBurst? initialBurst=null)
    {
        ScopedCellBurst? promotedBurst=null;
        CostGroupLane? promotedLane=null;
        EstimatePurchasePair? promotedPair=null;
        try
        {
            var initial=initialBurst is not null;
            bool EditorReady()=>initial?InitialEstimatePreparedGroupReady(row,field,input,ids,originals,nonce):EstimateGroupFifoEditorReady(row,field);
            var medium=ids.Length>SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers;
            var bulk=ids.Length>SqlPurchasePriceWriteCommand.MaxPositions;
            var clearPlan=medium && !bulk && field=="purchase_price" && string.IsNullOrWhiteSpace(input);
            if(!EditorReady() || (initialBurst??_scopedCellBurst) is not {} burst ||
                input.Length>32 || !clearPlan && string.IsNullOrWhiteSpace(input) || SqlFormulaKeyEvidence.FromInput(field,input).Value is not null ||
                !ReferenceEquals(originals,_scopedCells) || !row.GroupMemberIds.SequenceEqual(ids) ||
                _scopedEstimateIdentity is not {} identity || !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) ||
                ownerBeforeAdmission?.Invoke()==false)return false;
            var key=new CostGroupKey(SqlCostGroupMode.EstimateSame,0,row.GroupKey,"");
            if(SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out var value) is not null || value is null && !clearPlan)return false;
            // Hold the original mounted group view, not the retiring textbox.
            var Owner=CaptureEstimateGroupFifoOwner(burst,originals,identity);var session=_scopedSession;
            var displayedMembers=row.GroupMemberIds;var document=burst.Document;var displayedAmount=row.Source.Amount;
            var quickMembers=!medium && field=="price"?ids.Select(id=>RowViewIndex.ByPositionId[(int)id].Source).ToArray():null;
            PreparedCostGroupWork? PrepareQuick(ScopedCells effective)
            {
                var command=PrepareScopedNumeric(field,ids.ToDictionary(id=>id,_=>input),effective,nonce,session,key.Name,formulaCreationFromEstimateEditor:true);
                if(command.Adapter is not SqlPurchasePriceKeyCommand number ||
                    !number.TryGetInteractiveEstimatePrice(field=="price"?SqlPositionNumericField.SalePrice:SqlPositionNumericField.PurchasePrice,out var rate) ||
                    !number.MatchesOwnedEstimateNumericSelection(identity,key.Name,ids,ids))return null;
                decimal? amount=null;
                if(field=="price")
                {
                    var quantities=number.PositionIds.Select(id=>effective.Numbers[(id,"qty")]).ToArray();
                    amount=EstimateGroups.PreviewPreparedPriceAmount(quickMembers!,ids,displayedAmount,command.Intent.Changes);
                    if(amount is null || !number.MatchesSaleGroupQuantities(quantities,effective.Numbers) || (decimal)(double)rate!=rate)return null;
                }
                return new(command,ids,current=>BeginQueuedEstimateGroupPricePreview(row,field,input,ids,rate,amount,number,current));
            }
            PreparedCostGroupWork? quick=null;
            // Do not demand the possibly cold full native group index from
            // the dispatcher while A is still preparing. The same small
            // command is prepared after A on the existing worker. Otherwise
            // retain the established bounded interactive route.
            if(!medium && burst.PurchasePair?.IsBulk!=true && !(burst.GroupLane is {StartsPreparedEstimate:true} && burst.Accepted.Count==0))
            {
                if((quick=PrepareQuick(originals)) is null ||
                    !ScopedQueueIntentCurrent(quick.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
                    quick.Command.Intent.EncodedPayloadBytes>SqlWriteBinaryCodec.MaxPayloadBytes-burst.Bytes ||
                    burst.Accepted.Any(a=>a.Command.DomainScope.ConflictsWith(quick.Command.DomainScope)))return false;
            }
            bool CurrentRow()=>Owner() && row.GroupKey==key.Name && ReferenceEquals(displayedMembers,row.GroupMemberIds) &&
                row.GroupMemberIds.SequenceEqual(ids) && GridSelectionScope.IsCurrentRow(EstimateGrid,row);
            if(!CurrentRow() || !EditorReady() || ownerBeforeAdmission?.Invoke()==false)return false;
            var reservation=new CostGroupReservation(key,ids,originals,field,input,row,_cellRecovery.Begin(ids,field,input,row.Source.Name));
            if(quick is not null && !ExactGroupWorkCommand("estimate",reservation,quick.Command,ids))return false;
            if(initial)burst.GroupLane=new CostGroupLane("estimate",Owner){StartsPreparedEstimate=true};
            var promoted=burst.GroupLane is null?EstimateGroupFifoAnchor(burst):null;
            CostGroupReservation? retainedScalar=null,retainedBulk=null;
            string? scalarKey=null;
            if(burst.GroupLane is null)
            {
                CostGroupReservation retained;
                if(promoted is {} anchor)
                {
                    if(RetainEstimateGroupPair(anchor,originals,identity) is not {} held)return false;
                    retained=held;
                    if(anchor.Pair.IsBulk)retainedBulk=retained;
                }
                else
                {
                    if(EstimateGroupScalarAnchor(burst,confirmed:!burst.Running) is not {} scalar ||
                        scalar.Row is not EditableEstimateRow physical)return false;
                    retained=retainedScalar=scalar;
                    scalarKey=EstimateGroupFifoKey(physical);
                }
                var lane=new CostGroupLane("estimate",Owner);
                lane.Reservations.Add(retained);lane.Members.UnionWith(retained.MemberIds);lane.FullMembers.UnionWith(retained.MemberIds);
                promotedBurst=burst;promotedLane=lane;promotedPair=promoted?.Pair;
                burst.GroupLane=lane;
                burst.PurchasePair=null;
            }
            return QueueCostGroup(burst,reservation,row.Source.Name,Owner,CurrentRow,
                ()=>BeginEnteredGroupPricePreview(row,field,input),(prior,effective)=>
                {
                    if(retainedBulk is {} first && !ExactGroupWorkCommand("estimate",first,first.Prepared!,first.MemberIds))
                        throw new SqlWriteDependencyException("Complete preceding bulk KP group differs from its reservation.");
                    if(retainedScalar is {} scalar && (scalar.Prepared?.Adapter is not SqlPurchasePriceKeyCommand priorNumber ||
                        !priorNumber.MatchesIndependentEstimateLaneScalarOriginal(identity,originals.Numbers[(scalar.MemberIds[0],scalar.Field)]) ||
                        !priorNumber.MatchesOwnedEstimateLaneScalarSelection(identity,scalarKey!,scalar.MemberIds[0])))
                        throw new SqlWriteDependencyException("Complete preceding KP singleton differs from its reservation.");
                    if(!medium)
                        return quick??PrepareQuick(effective)??throw new SqlWriteDependencyException("Exact interactive KP group differs from its reservation.");
                    // Reuse the standalone medium/bulk adapters on the ordered worker.
                    // A purchase proof has no monetary image; a sale's B-only
                    // image must never replace the cumulative A+B projection.
                    var next=PrepareScopedNumeric(field,ids.ToDictionary(id=>id,_=>input),effective,nonce,session,key.Name,
                        formulaCreationFromEstimateEditor:true);
                    if(next.Adapter is not SqlPurchasePriceKeyCommand candidate)
                        throw new SqlWriteDependencyException("Exact prepared KP group differs from its reservation.");
                    var proof=bulk?SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromBulk(candidate,identity,key.Name,document,displayedAmount,effective.Numbers):
                        field=="purchase_price"?SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromPurchase(candidate,identity,key.Name,document,displayedAmount,effective.Numbers):
                        SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(candidate,identity,key.Name,document,displayedAmount,effective.Numbers);
                    if(proof is null || proof.IsBulk!=bulk ||
                        (field=="price"?proof.Price is null || proof.Amount is null || proof.MoneyPreview is null:
                            proof.Amount is not null || proof.MoneyPreview is not null || (proof.Price is null)!=clearPlan) ||
                        !(bulk?proof.HoldsIndependentBulk(identity,key.Name,effective.Numbers):
                            proof.Command.MatchesOwnedEstimateNumericSelection(identity,key.Name,ids,ids)))
                    {
                        if(initial)return null; // no SQL ticket; the sole input may retain its old preparation route
                        throw new SqlWriteDependencyException("Exact prepared KP group differs from its reservation.");
                    }
                    var guarded=SqlWriteExecutor.Prepare(proof.Command.Intent,proof.Command);
                    return new PreparedCostGroupWork(guarded,ids,current=>BeginQueuedEstimateGroupPricePreview(row,field,input,ids,proof.Price,proof.Amount,proof.Command,current,
                        firstMoney:initial?proof.MoneyPreview:null),FirstEstimatePair:initial?proof:null);
                },onReserved:()=>
                {
                    onReserved?.Invoke();
                    if(promotedPair?.Projection?.Prepared is not null)PromotePreparedEstimateGroupPreview(burst);
                },initialFallback:initial?new(CurrentRow,
                    ()=>{_ = SubmitFinancialInputAsync(row,field,input,ids,CurrentRow,ordinaryGroup:true,preparedRecovery:reservation.Recovery);},
                    reservation.Recovery):null);
        }
        catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or InvalidDataException or OverflowException)
        {SetStatus(ex.Message,true);return false;}
        finally
        {
            // A refused second reservation does not retire A's old route or
            // receipts. Once B owns a real reservation, normal FIFO recovery
            // owns it and it must not be sent again through the old pair.
            if(promotedBurst is {} source && promotedLane is {Reservations.Count:1} &&
                ReferenceEquals(source.GroupLane,promotedLane) && source.Accepted.Count==1)
            {source.GroupLane=null;source.PurchasePair=promotedPair;}
        }
    }

    // A real physical singleton uses the same reservation, preparation,
    // ticket and historical receipt lane as the groups. No atomic selector
    // is manufactured for the scalar. Its complete native selector is
    // checked in the ordered worker, not by scanning the mounted grid.
    private bool TryQueueEstimateGroupScalar(EditableEstimateRow row,string field,string input,ScopedCells originals,string nonce,
        Func<bool>? ownerBeforeAdmission,Action? onReserved)
    {
        if(row.IsGroup || !EstimateGroupFifoEditorReady(row,field) || _scopedCellBurst is not {} burst ||
            _scopedEstimateIdentity is not {} identity || !ReferenceEquals(originals,_scopedCells) ||
            !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) || input.Length>32 ||
            SqlFormulaKeyEvidence.FromInput(field,input).Value is not null ||
            SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out var value) is not null ||
            ownerBeforeAdmission?.Invoke()==false)return false;
        long id=row.Id;
        var source=row.Source;var key=EstimateGroupFifoKey(row);var session=_scopedSession;
        var sourceOwner=CaptureEstimateGroupFifoOwner(burst,originals,identity);
        var lane=burst.GroupLane;
        EstimatePurchasePair? promotedPair=null;
        CostGroupReservation? retainedBulk=null;
        bool Owner()=>sourceOwner() && (lane?.Owner()??true);
        bool CurrentRow()=>Owner() && ReferenceEquals(row.Source,source) && EstimateGroupFifoKey(row)==key &&
            EstimateGroupPhysicalSource(row,field,originals,identity);
        if(!CurrentRow() || !EstimateGroupFifoEditorReady(row,field) || ownerBeforeAdmission?.Invoke()==false)return false;
        var reservation=new CostGroupReservation(null,[id],originals,field,input,row,_cellRecovery.Begin([id],field,input,source.Name));
        if(lane is null)
        {
            if(EstimateGroupFifoAnchor(burst) is not {} first || RetainEstimateGroupPair(first,originals,identity) is not {} retained)return false;
            lane=new CostGroupLane("estimate",sourceOwner);
            lane.Reservations.Add(retained);lane.Members.UnionWith(retained.MemberIds);lane.FullMembers.UnionWith(retained.MemberIds);
            promotedPair=first.Pair;if(first.Pair.IsBulk)retainedBulk=retained;
            burst.GroupLane=lane;burst.PurchasePair=null;
        }
        try
        {
            return QueueCostGroup(burst,reservation,source.Name,Owner,CurrentRow,
                ()=>row.BeginNumericPreview(field,field=="qty"?EstimateVisualPolicy.Quantity(value??0m):GroupRateDisplayText(field,value)),(_,effective)=>
                {
                    if(retainedBulk is {} first && !ExactGroupWorkCommand("estimate",first,first.Prepared!,first.MemberIds))
                        throw new SqlWriteDependencyException("Complete preceding bulk KP group differs from its reservation.");
                    var prepared=PrepareScopedNumeric(field,new Dictionary<long,string>{{id,input}},effective,nonce,session,
                        formulaCreationFromEstimateEditor:true);
                    if(prepared.Adapter is not SqlPurchasePriceKeyCommand command ||
                        !command.MatchesIndependentEstimateLaneScalarOriginal(identity,effective.Numbers[(id,field)]) ||
                        !command.MatchesOwnedEstimateLaneScalarSelection(identity,key,id) ||
                        command.PreparedEstimatePreviewEdit(id,field,input)?.PreparedNumber is not {} native)
                        throw new SqlWriteDependencyException("Exact KP physical row differs from its reservation.");
                    return new PreparedCostGroupWork(prepared,[id],current=>BeginQueuedEstimateGroupScalarPreview(row,field,input,command,native.Change,current));
                },onReserved:()=>
                {
                    onReserved?.Invoke();
                    if(promotedPair?.Projection?.Prepared is not null)PromotePreparedEstimateGroupPreview(burst);
                });
        }
        finally
        {
            if(promotedPair is not null && lane.Reservations.Count==1 && ReferenceEquals(burst.GroupLane,lane))
            {burst.GroupLane=null;burst.PurchasePair=promotedPair;}
        }
    }

    private bool? TryQueueSummaryGroupWork(ScopedSummaryInlineEdit edit,string input,Action? onReserved=null)
    {
        if(!SummaryGroupWorkAvailableCore(edit.Row,edit.Field,false,out var retainedContinuation))return _scopedCellBurst?.SummaryGroupLane is null?null:false;
        var key=SummaryGroupKey(edit.Row,edit.Mode);
        if(!ScopedSummaryInlineAdmissionCurrent(edit) || _estimate is not { } doc || edit.Data is not { } data ||
            ScopedSummaryNumericField(edit.Field) is not { } field || _scopedCells is not { } kp ||
            edit.NumericOriginals is not {} originals || key is null && (string.IsNullOrWhiteSpace(input) || NumberText.Parse(input) is null ||
                NumberText.FormulaText(input) is not null))return false;
        if(_scopedCellBurst?.SummaryGroupLane is {} active && key is not null && CostGroupMaterialField(field) &&
            active.Reservations.Any(r=>r.Key==key && (CostGroupMaterialField(r.Field) || r.SummaryMarkup)) &&
            !SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input))return false;
        var workRepeat=key is not null && field is ("work_cost" or "work_sell") &&
            _scopedCellBurst?.SummaryGroupLane?.Reservations.Any(r=>r.Key==key && r.Field==field)==true;
        if(workRepeat && !SqlPurchasePriceKeyCommand.IsOrderedSummaryWorkInput(field,input))return false;
        var companyWorkBefore=_doc.CompanyId is not null && key is null ? CurrentCompanyWorkRoot(edit.Row,field):null;
        if(_doc.CompanyId is not null && key is null && companyWorkBefore is null)return false;
        var plan=SummaryRatePlan(edit);var session=_scopedSession;var source=SummaryGrid.ItemsSource;
        var filter=_summaryTransportFilterVersion;var baseline=_summaryAggregateBaseline;
        var options=CaptureSummaryProjectionOptions();
        var indices=options.MissingOnly?CaptureSummaryIndices():null;
        if(options.MissingOnly && (key is null || indices is null || !ReferenceEquals(indices.Data,data)))return false;
        var openedFilter=indices is null?null:MakeSummaryProjectionInput(data,indices.Search,indices.Labels,options);
        bool mayChange=options.MissingOnly && !SummaryGroupFilterStable(field);
        if(!SummaryRowMounted(edit.Row))return false;
        var summarySlot=_summaryLastMountedSlot;
        SummaryRow[]? heldChildren=null;
        if(mayChange && key?.Mode!=SqlCostGroupMode.Same)
        {
            bool? collapsed=key switch
            {
                {Mode:SqlCostGroupMode.System,System:var system}=>options.CollapsedSystems.Contains(system),
                {Mode:SqlCostGroupMode.Supplier,Supplier:{ } supplier}=>options.CollapsedSuppliers.Contains(supplier),
                _=>null
            };
            if(collapsed is null || edit.Row.CollapseMark!=(collapsed.Value?"▸":"▾"))return false;
            if(!collapsed.Value && (heldChildren=CaptureHeldSummaryChildren(edit.Row,key!,edit.MemberIds,summarySlot)) is null)
                return _scopedCellBurst?.SummaryGroupLane is null?null:false;
        }
        // Positive group-first, exact reverse promotion, or the separately
        // proved independent positive pair; all retain literal sale input.
        bool firstRetained=_scopedCellBurst is null || _scopedCellBurst is {GroupLane:null,FinancialRootBasis:not null};
        bool literalRetained=(firstRetained || retainedContinuation is not null) && !string.IsNullOrWhiteSpace(input) &&
            NumberText.FormulaText(input) is null && SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input);
        if(retainedContinuation is not null && !literalRetained)return false;
        var retainedSource=retainedContinuation?.Next ?? (firstRetained && literalRetained
            ? CompanySummaryRetainedMaterialGroup(key,edit.Row,field,edit.Field=="markup") : null);
        var retainedSuppliers=retainedSource?.RetainedSuppliers;
        bool Owner()=>session==_scopedSession && OrdinaryEstimateMoneyOwner &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && SummaryDisplayOwnerCurrent &&
            (retainedSource is null || retainedSource.Generation==_summaryViewRestoreGeneration &&
                ReferenceEquals(retainedSuppliers,_scopedSummarySuppliers) &&
                ReferenceEquals(retainedSource.Parent,_scopedEstimateFinancial) &&
                ReferenceEquals(retainedSource.Writer,_scopedSummaryFinancial) &&
                ReferenceEquals(retainedSource.Display,_summaryPublishedAmounts)) &&
            (retainedContinuation is not {} continuation || _scopedCellBurst is {SummaryGroupLane:{} retainedLane} retainedBurst &&
                key is not null && RetainedSameGroupPairCurrent(retainedBurst,retainedLane,continuation.First,
                    continuation.Next,edit.Row,key,edit.MemberIds,continuation.Slot) && ExactGroupWorkReceiptPrefix(retainedBurst,1)) &&
            _summaryMode==edit.Mode && SummaryGroupOrderScope && SummaryGroupSearchScope(edit.Row,key,edit.Field) && edit.Unfiltered==ScopedSummaryUnfiltered &&
            (openedFilter is null || ReferenceEquals(_summaryIndexedData,data) && ReferenceEquals(_summarySearchIndex,openedFilter.SearchIndex) &&
                ReferenceEquals(_summaryLabels,openedFilter.Labels)) &&
            SummaryOptionsStillCurrent(options) && !_summaryReadOnlyShape &&
            !_summarySupplierDialogOpen && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            filter==_summaryTransportFilterVersion && ReferenceEquals(source,SummaryGrid.ItemsSource) &&
            edit.Visit==_summaryFeedVisit && edit.LoadVersion==_summaryLoadVersion && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(edit.NumericOriginals,_scopedSummaryNumbers) &&
            ReferenceEquals(kp,_scopedCells) &&
            ReferenceEquals(edit.Cursor,_scopedSummaryCursor) && ReferenceEquals(edit.Owner,_scopedCursor) &&
            _summaryFeedObserved?.IsSameCompletedCheckpoint(edit.Observed)==true &&
            ReferenceEquals(doc,_estimate) && edit.Nonce==_scopedReadNonce && edit.Connection==_sqlConnectionString;
        if(key is not null && CostGroupMaterialField(field) && Owner() &&
            GroupRateUnchanged(key,edit.MemberIds,originals,field,input) && Owner())
        {
            onReserved?.Invoke();
            return true;
        }
        var burst=_scopedCellBurst ?? new ScopedCellBurst(doc,edit.Owner,edit.Nonce,edit.Connection,null);
        var typedBasis=burst.GroupLane is null?burst.FinancialRootBasis:null;
        var typedPrior=typedBasis is not null?CompanySummaryGroupPromotion(burst,typedBasis,edit.Row,field):null;
        var deferred=typedBasis is not null && typedPrior is null && CanReserveSummaryGroupAfterQuantity(burst,typedBasis,edit.Row,field);
        if(typedBasis is not null && (typedPrior is null && !deferred || !SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input) ||
            _summaryMode=="same" && burst.FinancialReservations!.Any(r=>r.Before.ProcurementId is not null) &&
                (retainedSource is null || !ReferenceEquals(retainedSource.Writer,typedBasis))))return false;
        var promoted=typedBasis is null && burst.GroupLane is null && _scopedCellBurst is not null?SummaryGroupScalarPrefix(burst):null;
        if(!Owner() || burst.GroupLane is null && _scopedCellBurst is not null && promoted is null && typedPrior is null && !deferred)return false;
        var oldOwner=burst.CostTabOwner;var oldReadOwner=burst.CostTabReadOwner;var oldMoney=burst.CanProjectEstimateMoney;
        using var transfer=typedPrior is not null?PromoteCompanyFinancialGroup(burst,typedBasis!,"summary",Owner,typedPrior,retainedSuppliers):null;
        if(typedPrior is not null && transfer is null)return false;
        if(!deferred && (burst.GroupLane is null || transfer is not null))
        {
            if(transfer is null)
            {
                // An idle complete unfiltered company material system may
                // start this same mixed native lane. The old Work/filtered
                // and ordinary scalar promotions retain their existing roles.
                var companyBasis=promoted is null && (CompanySummaryMaterialSystemGroup(key,field,edit.Field=="markup") ||
                    CompanySummarySameMaterialGroup(key,edit.Row,field,edit.Field=="markup") && SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input) ||
                    retainedSource is not null) &&
                    edit.MemberIds.Length is >=2 and <=CompanyEstimateGroupLimit && _scopedSummaryFinancial is {} financial &&
                    (retainedSource is null || ReferenceEquals(retainedSource.Writer,financial)) &&
                    FinancialRootBasisCurrent(financial,"summary") ? financial:null;
                var newLane=new CostGroupLane("summary",Owner){CompanyBasis=companyBasis,
                    RetainedSameSuppliers=companyBasis is null?null:retainedSuppliers};
                if(promoted is not null)
                    foreach(var prior in promoted)
                    {newLane.Reservations.Add(prior);newLane.Members.UnionWith(prior.MemberIds);newLane.FullMembers.UnionWith(prior.MemberIds);}
                burst.GroupLane=newLane;burst.CostTabOwner=Owner;burst.CanProjectEstimateMoney=false;
            }
            BindReadOwner();
        }
        void BindReadOwner()
        {
            burst.CostTabReadOwner=()=>!burst.Running && _saveAwaitingReadback && !_scopedWritePending &&
                (burst.GroupLane?.Owner()==true || ReferenceEquals(burst,_scopedCellBurst) && CompleteGroupWorkReceipts(burst) &&
                    OrdinaryEstimateMoneyOwner && session==_scopedSession &&
                    _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && filter==_summaryTransportFilterVersion &&
                    ReferenceEquals(doc,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
                    ReferenceEquals(source,SummaryGrid.ItemsSource) && ReferenceEquals(data,_costSummaryData) &&
                    NavigableCellTab is {Mode:"summary",Navigated:true,SummaryOriginReturn:{ } returned} tab &&
                    ReferenceEquals(tab.Burst,burst) && ReferenceEquals(tab.Grid,SummaryGrid) && ReferenceEquals(tab.Rows,source) && returned());
        }
        CostGroupLane? ActivateGroup(CostGroupReservation reserved)
        {
            if(typedBasis is null || !Owner() || !ScopedSummaryInlineAdmissionCurrent(edit) ||
                CompanySummaryGroupPromotion(burst,typedBasis,edit.Row,field) is not {} prefix)return null;
            using var lease=PromoteCompanyFinancialGroup(burst,typedBasis,"summary",Owner,prefix,retainedSuppliers);
            if(lease is null)return null;
            lease.Lane.Reservations.Add(reserved);
            lease.Lane.Members.UnionWith(reserved.MemberIds);
            BindReadOwner();
            return lease.Lane;
        }
        var lane=deferred ? new CostGroupLane("summary",Owner){CompanyBasis=typedBasis} : burst.SummaryGroupLane;
        if(lane is null)return false;
        try
        {
        var lookup=SummaryDisplayLookup(data);var markup=edit.Field=="markup";
        OpenedSummaryGroupMarkupFrame? enteredMarkup=null;
        var markupOpening=markup && key is not null && _summaryGroupNative.TryGetValue(originals,out var markupProof) &&
            markupProof.Key==key && markupProof.Field==field && markupProof.MarkupCost &&
            ReferenceEquals(markupProof.Data,data) && markupProof.Epoch==edit.Cursor.ProtocolEpoch &&
            edit.MemberIds.AsSpan().SequenceEqual(markupProof.Members) ? markupProof.MarkupOpening:null;
        // A same-cohort material predecessor may already change the whole
        // group amount, but cannot change the captured work-cost/sell pair.
        var markupMoney=markup && !options.MissingOnly && key is not null && !lane.Reservations.Any(r=>r.Key==key);
        var orderedMaterial=key is not null && CostGroupMaterialField(field) && SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input) &&
            (edit.MemberIds.Length==1 ? originals.Numbers.TryGetValue((edit.MemberIds[0],field),out var only) && SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(only) :
                _summaryGroupNative.TryGetValue(originals,out var native) && native.Key==key && native.Field==field && native.OrderedMaterialKeys &&
                edit.MemberIds.AsSpan().SequenceEqual(native.Members));
        CompleteSystemWorkOpening? workOpening=null;
        if(!markup && !mayChange && key is {Mode:SqlCostGroupMode.System} &&
            lane.CompanyBasis is null && SqlPurchasePriceKeyCommand.IsOrderedSummaryWorkInput(field,input))
        {
            if(lane.Reservations.Count==0)workOpening=CaptureCompleteSystemWorkOpening(edit,key);
            else if(lane.Reservations[0].WorkOpening is {} opening &&
                lane.Reservations.All(r=>ReferenceEquals(r.WorkOpening,opening)) &&
                CompleteSystemWorkOpeningCurrent(opening,key,edit.MemberIds,edit.Row))workOpening=opening;
        }
        return QueueCostGroup(burst,new(key,edit.MemberIds,originals,field,input,edit.Row,
            _cellRecovery.Begin(edit.MemberIds,markup?"markup":field,input,edit.Row.Name))
            {SummarySlot=summarySlot,SummaryMarkup=markup,OrderedMaterialRate=orderedMaterial,SerialWorkRepeat=workRepeat,WorkOpening=workOpening,
                 SameNumericSource=(lane.Reservations.Count==0 || retainedContinuation is not null) && retainedSource?.RetainedSuppliers is not null &&
                     ReferenceEquals(lane.RetainedSameSuppliers,retainedSource.RetainedSuppliers)?retainedSource:null,
                SummaryMissingMayChange=mayChange,SummaryMissingChildren=heldChildren},edit.Row.Name,Owner,
            ()=>ScopedSummaryInlineAdmissionCurrent(edit),()=>markup ? BeginEnteredSummaryGroupMarkup(edit,input,
                plan,markupOpening,lookup,markupMoney,frame=>enteredMarkup=frame) :
                key is null ? edit.Row.BeginSalePricePreview(Money.Format(NumberText.Parse(input)!.Value),edit.Field)
                : BeginScopedSummarySalePreview(edit,input),
            (priorWriters,effective)=>
            {
                // In MissingOnly the mounted group is the original filtered
                // subset, not the whole native selector. Prove it against the
                // exact opening predicate, even if a predecessor now hides
                // its own distinct cohort in the canonical projection.
                if(openedFilter is not null && (key is null ||
                    !openedFilter.Index.Filter(openedFilter.Search,openedFilter.SystemIds,openedFilter.MissingOnly,
                        openedFilter.MissingMask,default,owner:data).Where(r=>key.Matches(r.SystemId,r.Name,r.Unit,r.Supplier))
                        .Select(r=>r.Id).Order().SequenceEqual(plan.MemberIds.Order())))
                    throw new SqlWriteDependencyException("Complete opened Summary filter selection differs.");
                var full=key is null?plan.MemberIds:(key.Mode switch
                {
                    SqlCostGroupMode.System=>CostViewGroups.SummarySystem.Members(data.Rows,key.System),
                    SqlCostGroupMode.Supplier=>CostViewGroups.SummarySupplier.Members(data.Rows,key.Supplier!),
                    SqlCostGroupMode.Same=>CostViewGroups.SummarySame.Members(data.Rows,(key.Name,key.Unit)),
                    _=>throw new SqlWriteDependencyException("Unknown Summary group mode.")
                }).Select(r=>r.Id).ToArray();
                var cmd=PrepareScopedSummaryRateCommand(plan with {Originals=effective},input,session,independentGroupRates:true);
                if(cmd.Adapter is not SqlPurchasePriceKeyCommand number || key is null && !number.IsIndependentSummaryLaneScalar ||
                    key is not null && !number.MatchesOwnedSummaryNumericSelection(key.Mode,key.System,key.Name,key.Unit,plan.MemberIds,full,key.Supplier))
                    throw new SqlWriteDependencyException("Complete Summary group membership differs.");
                if(retainedContinuation is {} retained && (!number.IsIndependentSummaryMaterialPriceGroup ||
                    !number.IsCompanyMaterialGroupSparseReadback || number.IndependentGroupOwner!=retained.Next.Writer.Original.Identity ||
                    number.FixtureNonce!=retained.Next.Writer.Original.FixtureNonce ||
                    !full.SequenceEqual(edit.MemberIds) ||
                    SqlSummarySamePendingMoney.SaleGroupLiterals(retained.Next.Writer.Original,edit.MemberIds,number.Intent.Changes) is null))
                    throw new SqlWriteDependencyException("Exact retained Same price selector changed.");
                var jointWriters=priorWriters.Append(number).ToArray();
                var serial=workRepeat || CostGroupMaterialField(field) && priorWriters.Any(w=>CostGroupMaterialField(SqlPositionNumericPolicy.Column(w.Field)));
                // The repeated command's Before is its predecessor's After.
                // Display needs the validated opening→terminal net image,
                // while history/SQL still own every actual command unchanged.
                var entered=markup && priorWriters.Length==0 && enteredMarkup is {} forecast &&
                    forecast.Changes is {} changes && changes.SequenceEqual(cmd.Intent.Changes) ? forecast:null;
                var rows=serial?SqlServerCostSummary.ComposeSummaryPriceInputs(lookup,jointWriters):
                    entered?.Money??SqlServerCostSummary.PreparedMoneyRows(lookup,edit.MemberIds,cmd.Intent.Changes);
                if(rows is null)throw new SqlWriteDependencyException("Ordered Summary group price projection changed.");
                var frame=entered?.Rates??EstimateGroups.PreparedRates(edit.MemberIds,field,cmd.Intent.Changes,financialGraph:false);
                var money=PrepareSummaryMoneyDraft(cmd,rows);
                var joint=priorWriters.Length==0||serial?rows:SqlServerCostSummary.ComposeSummaryPriceInputs(lookup,jointWriters);
                if(joint is null)throw new SqlWriteDependencyException("Independent Summary group fields changed.");
                // Verify the canonical postimage with the existing filter
                // membership fold. An affected held selector may change its
                // visible subset, but no other native group can borrow it.
                if(options.MissingOnly && (SqlServerCostSummary.OverlaySummaryMoney(lookup,[joint],options.MissingMask,
                    out var stableMembership,default) is null || !stableMembership && !mayChange))
                    throw new SqlWriteDependencyException("Summary missing-price selection changed.");
                if(priorWriters.Length!=0)money=money with {GroupCombined=(jointWriters,joint)};
                var shown=money is {Complete:true} && frame is not null
                    ? entered?.Label??PreparedSummaryMoneyLabel(edit.Selector.Kind,edit.Selector.PositionId,edit.Selector.IsTransport,edit.MemberIds,joint):null;
                if(shown is null || rows.Count!=edit.MemberIds.Length || rows.Values.Any(r=>r is not
                    {Id:>0,Kids:false,ProcurementIdentityKnown:true,ComponentCost:0m} ||
                    field=="purchase_price" && (r.Fact || r.FactPrice is not null) ||
                    (key is null?r.Id!=edit.Selector.PositionId || r.SystemId!=edit.Selector.SystemId ||
                        (number.IsIndependentCompanySummaryWorkScalar ?
                            companyWorkBefore is null || r.NativeProcurementId!=companyWorkBefore.NativeProcurementId ||
                            r.Supplier!=companyWorkBefore.Supplier || r.Fact!=companyWorkBefore.Fact || r.FactPrice!=companyWorkBefore.FactPrice :
                            r.NativeProcurementId is not null):
                        !key.Matches(r.SystemId,r.Name,r.Unit,r.Supplier))))
                    throw new SqlWriteDependencyException("Exact ordinary group money scope changed.");
                money=money with {GroupLabel=shown};
                return new(cmd,full,current=>
                {
                    if(!current())return null;
                    if(key is null)
                    {
                        var scalar=BeginSummaryBurstPrice(burst,edit,cmd,null,rows);
                        if(_summaryAggregateBaseline is {} active)RefreshSummaryMoneyDrafts(active);
                        return scalar;
                    }
                    var cell=BeginAdmittedSummaryGroupRate(edit,frame,shown,burst,prepared:cmd);
                    if(cell is not null && current())
                        ReplaceSummaryAggregateLabel(SummaryAggregateLabels,_summaryPaintedGroups,edit.Row,shown);
                    return WithSummaryDraft(cell,cmd,money,groupEdit:edit);
                });
            },()=>CaptureScopedSummaryAckIdleRow(doc,edit.Owner,edit.MemberIds),onReserved,
                staging:deferred?lane:null,activate:deferred?ActivateGroup:null);
        }
        finally
        {
            if(promoted is not null && ReferenceEquals(burst.GroupLane,lane) && lane.Reservations.Count==promoted.Length)
            {burst.GroupLane=null;burst.CostTabOwner=oldOwner;burst.CostTabReadOwner=oldReadOwner;burst.CanProjectEstimateMoney=oldMoney;}
        }
    }

    // Both cost tabs reserve the same kind of grouped edit before CPU work.
    // Only the native selector, renderer and terminal read route are tab-specific.
    private bool QueueCostGroup(ScopedCellBurst burst,CostGroupReservation reservation,string caption,Func<bool> owner,
        Func<bool> editCurrent,Func<Action<PendingCellOutcome>?> beginEntered,
        Func<SqlPurchasePriceKeyCommand[],ScopedCells,PreparedCostGroupWork?>? prepare,Func<Action?>? finishRow=null,Action? onReserved=null,
        InitialEstimateGroupFallback? initialFallback=null,
        Func<SqlWritePreparedCommand,Func<bool>,Action<PendingCellOutcome>?>? companyNumberPaint=null,bool retainCompanyEntered=false,
        CostGroupLane? staging=null,Func<CostGroupReservation,CostGroupLane?>? activate=null)
    {
        if((staging is null)!=(activate is null) || staging is not null && (burst.GroupLane is not null || !burst.Running ||
            burst.PromotingScalarPreparation is not null || burst.Preparation.IsCompleted) ||
            (staging??burst.GroupLane) is not { } lane || !lane.Owner() || !owner() ||
            retainCompanyEntered && (reservation.FinancialReservation is null ||
                lane.Mode is not ("materials" or "summary") && !(lane.Mode=="estimate" && reservation.Row is EditableEstimateRow {DisplayIndentLevel:1,IsGroup:false})) ||
            (reservation.FinancialReservation is not null ? companyNumberPaint is null || prepare is not null ||
                !ReferenceEquals(reservation.FinancialBasis,lane.CompanyBasis) : prepare is null || companyNumberPaint is not null))return false;
        var (key,ids,_,field,input,_,recovery)=reservation;
        var queue=GetOrCreateScopedQueue(burst.Connection,burst.Cursor.ProtocolEpoch);
        _scopedCellBurst=burst;
        if(staging is not null)burst.PromotingScalarPreparation=burst.Preparation;
        lane.Reservations.Add(reservation);
        lane.Members.UnionWith(ids);
        burst.Pending.Add((ids[0],field));
        // This is the actual immutable reservation, before any WPF preview or
        // status callback can reenter CellEditEnding for its existing editor.
        try{onReserved?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        Action<PendingCellOutcome>? entered=null;
        // Reserve the ordinary FIFO preparation tail first, so reentrant UI
        // input cannot overtake it. For a real retained scalar, wait for the
        // synchronous Enter paint to return its actual terminal callback
        // before its worker can promote the draft (no artificial delay).
        var enteredReady=retainCompanyEntered?new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously):null;
        burst.Preparation=PrepareReserved(burst.Preparation);
        if(!burst.Running)StartCellBurst(burst,queue);
        try{if(owner() && lane.Owner())entered=beginEntered();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        finally{enteredReady?.TrySetResult(true);}
        return true;

        async Task PrepareReserved(Task prior)
        {
            await Task.Yield();
            // An exception after handing the command to the enqueue path
            // cannot prove non-application. A plain false is a pre-ticket refusal.
            bool submissionPossible=false;
            try
            {
                await prior;
                if(activate is not null)
                {
                    if(!ReferenceEquals(prior,burst.PromotingScalarPreparation) || activate(reservation) is not {} promoted)
                        throw new SqlWriteDependencyException("Изменился исходный состав группы Сводной.");
                    lane=promoted;
                    burst.PromotingScalarPreparation=null;
                }
                if(enteredReady is not null)await enteredReady.Task;
                bool Current()=>owner() && lane.Owner() && ScopedCellBurstCurrent(burst,lane.Mode=="estimate"?null:lane.Mode,reserved:true) && editCurrent();
                if(!Current())throw new SqlWriteDependencyException("Cost group input owner changed.");
                var priorCohort=key is null?Array.Empty<CostGroupReservation>():lane.Reservations.TakeWhile(r=>!ReferenceEquals(r,reservation)).Where(r=>r.Key==key).ToArray();
                if(priorCohort.Any(r=>r.Prepared?.Adapter is not SqlPurchasePriceKeyCommand || r.FullMembership is null))
                    throw new SqlWriteDependencyException("Exact preceding cost group is missing.");
                var priorWriters=priorCohort.Select(r=>(SqlPurchasePriceKeyCommand)r.Prepared!.Adapter).ToArray();
                // Only material writers share the physical formula-map lock.
                // Work rates remain real FIFO members, never material rebases
                // or synthetic predecessors of the ordered native key chain.
                var materialCohort=lane.Mode=="summary"?priorCohort.Where(r=>CostGroupMaterialField(r.Field)).ToArray():priorCohort;
                var serialCohort=reservation.SerialWorkRepeat?priorCohort.Where(r=>r.Field==field).ToArray():materialCohort;
                var serial=reservation.SerialWorkRepeat || SerialMaterialCohort(materialCohort,key,ids,reservation.Row,field);
                if(reservation.SerialWorkRepeat ? !SerialWorkCohort(burst,priorCohort,key,ids,reservation.Row,field) ||
                    !SqlPurchasePriceKeyCommand.IsOrderedSummaryWorkInput(field,input) :
                    serial && !SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input))
                    throw new SqlWriteDependencyException("Exact independent group rate required.");
                var lastByField=serial?serialCohort.GroupBy(r=>r.Field).Select(g=>g.Last()).ToHashSet():null;
                var dependencies=serial?burst.Accepted.Where(a=>lastByField!.Any(r=>GroupWorkMatches(r,a))).ToArray():Array.Empty<ScopedCellInput>();
                if(serial && dependencies.Length!=lastByField!.Count)
                    throw new SqlWriteDependencyException("Exact preceding cost group ticket is missing.");
                // Earlier preparations have now completed and own real FIFO
                // tickets. Freeze that prefix; a later reservation cannot
                // publish its command before this preparation has finished.
                var prefix=burst.Accepted.Select(a=>a.Command).ToArray();
                var numericPrefix=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
                SqlWriteExecutionResult? numericConfirmation=null;
                if(reservation.FinancialReservation is {} numberSlot)
                {
                    // A distinct group is not a financial graph predecessor.
                    // Only the genuine earlier numeric tickets advance this
                    // existing series, and only through their actual receipts.
                    foreach(var priorInput in burst.Accepted.Where(a=>a.Command.Adapter is SqlFinancialGraphCommand))
                    {
                        var result=(await priorInput.Completion).ScopedResult;
                        if(!SqlWriteReceipt.IsConfirmed(_scopedSession,priorInput.Command.Intent,result))
                            throw new SqlWriteDependencyException("Предыдущая финансовая запись не подтверждена.");
                        numericConfirmation=result;
                        numericPrefix.Add(((SqlFinancialGraphCommand)priorInput.Command.Adapter,result!.Receipt!));
                    }
                    if(!Current() || !GroupWorkPrefixCurrent(burst,prefix) || reservation.FinancialBasis?.FinancialRoots is not {} series ||
                        !series.OwnsReservation(reservation.FinancialBasis.Original,numberSlot,null))
                        throw new SqlWriteDependencyException("Изменился исходный редактор цены.");
                }
                var session=_scopedSession;
                var work=await Task.Run(()=>
                {
                    var effective=serial?RebaseCostGroupMaterialOriginals(reservation,priorWriters):reservation.Originals;
                    PreparedCostGroupWork? result;
                    if(reservation.FinancialReservation is {} numeric)
                    {
                        var financial=reservation.FinancialBasis!;var roots=financial.FinancialRoots!;
                        var predecessor=numericPrefix.Count==0?null:numericPrefix[^1].Command;
                        var graph=roots.Prepare(financial.Original,numeric,Guid.NewGuid(),session,predecessor,numericConfirmation);
                        if(!roots.FollowsConfirmedPrefix(graph,numericPrefix,session))
                            throw new SqlWriteDependencyException("Изменился исходный состав финансовой записи.");
                        var command=SqlWriteExecutor.Prepare(graph.Intent,graph);
                        result=new(command,ids,current=>companyNumberPaint!(command,current));
                    }
                    else result=prepare!(priorWriters,effective);
                    if(result is null)return null;
                    // This immutable command's complete member/operand proof
                    // is expensive for a large group. Check it once before
                    // publishing the reservation, not again for every ACK
                    // or every previously accepted draft on the dispatcher.
                    if(!ExactGroupWorkCommand(lane.Mode,reservation,result.Command,result.FullMembers,effective))
                        throw new SqlWriteDependencyException("Exact cost group command differs from its reservation.");
                    if(serial && (result.Command.Adapter is not SqlPurchasePriceKeyCommand next ||
                        (key is {Mode:SqlCostGroupMode.EstimateSame}
                            ? SqlPurchasePriceKeyCommand.IndependentCompanyEstimateGroupCohorts(priorWriters.Append(next))
                            : SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(priorWriters.Append(next),includeOrderedMaterialPrices:true)) is not [_] ||
                        dependencies.Any(p=>!next.FollowsOwnedSummaryGroup((SqlPurchasePriceKeyCommand)p.Command.Adapter))))
                        throw new SqlWriteDependencyException("Exact serial group predecessor changed.");
                    if(!ExactCompanyCostGroupMixedPrefix(lane.Mode,lane.CompanyBasis,prefix,result.Command))
                        throw new SqlWriteDependencyException("Exact mixed company group/physical selection differs.");
                    if(lane.Mode=="summary" && result.Command.Adapter is SqlPurchasePriceKeyCommand nextSummary &&
                        (nextSummary.IsIndependentCompanySummaryWorkScalar ||
                            prefix.Any(p=>p.Adapter is SqlPurchasePriceKeyCommand {IsIndependentCompanySummaryWorkScalar:true})) &&
                        (prefix.Any(p=>p.Adapter is not SqlPurchasePriceKeyCommand) ||
                            SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(prefix.Select(p=>(SqlPurchasePriceKeyCommand)p.Adapter)
                                .Append(nextSummary),includeOrdinaryScalar:true,includeOrderedMaterialPrices:true) is null))
                        throw new SqlWriteDependencyException("Exact company Summary scalar/system selection differs.");
                    if(prefix.Any(p=>p.DomainScope.ConflictsWith(result.Command.DomainScope) &&
                        !(serial && serialCohort.Any(r=>ReferenceEquals(r.Prepared,p)))))
                        throw new SqlWriteDependencyException("Exact cost group command conflicts with the accepted FIFO.");
                    return result;
                });
                if(work is null)
                {
                    // There was no actual ticket. If no other input took a
                    // reservation, the collector may release this empty
                    // burst to the old preparation path. Otherwise A and
                    // the later reserved drafts all receive normal refusal.
                    if(initialFallback is not null && lane.StartsPreparedEstimate && lane.Reservations.Count==1 &&
                        ReferenceEquals(lane.Reservations[0],reservation) && burst.Accepted.Count==0 && burst.Next==0 &&
                        burst.Pending.Count==1 && Current() && ScopedQueuePending==0)
                    {
                        lane.InitialFallback=initialFallback;
                        burst.Pending.Remove((ids[0],field));
                        return;
                    }
                    throw new SqlWriteDependencyException("Exact first prepared KP group could not be proved.");
                }
                var (prepared,fullMembers,paint,firstEstimatePair)=work;
                // Hidden members may be shared only by the same independently
                // proved selector; another group must remain physically disjoint.
                if(!Current() || !GroupWorkPrefixCurrent(burst,prefix) || (priorCohort.Length==0 ? fullMembers.Any(lane.FullMembers.Contains) :
                    priorCohort.Any(r=>!r.FullMembership!.SequenceEqual(fullMembers))))
                    throw new SqlWriteDependencyException("Complete cost group membership overlaps or changed.");
                lane.FullMembers.UnionWith(fullMembers);
                reservation.FullMembership=fullMembers;
                reservation.ConflictFreePrefix=prefix;
                reservation.SerialPredecessors=dependencies;
                reservation.Prepared=prepared;
                if(!Current() || !ScopedQueueIntentCurrent(prepared,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch))
                    throw new SqlWriteDependencyException("Exact cost group FIFO admission refused.");
                if(firstEstimatePair is {} witness && lane.StartsPreparedEstimate && lane.Reservations.Count==1 &&
                    burst.Accepted.Count==0 && burst.Next==0 && reservation.Row is EditableEstimateRow header)
                {
                    // A second editor may already be open, but merely
                    // opening it is not another FIFO reservation. Retain the
                    // exact old prepared-pair route until B really reserves.
                    if(!ReferenceEquals(prepared.Adapter,witness.Command))throw new SqlWriteDependencyException("Exact first KP writer changed.");
                    burst.PurchasePair=PreparedEstimatePricePair(header,ids,burst.Document,prepared,witness);
                    burst.GroupLane=null;
                    var accepted=false;
                    try
                    {
                        submissionPossible=true;
                        accepted=EnqueueScopedBurstInput(burst,ids[0],field,input,caption,prepared,
                            ()=>BeginPreparedGroupPricePreview(header,burst,field,witness),preparedRecovery:recovery);
                    }
                    finally
                    {
                        if(!accepted && burst.Accepted.Count==0){burst.GroupLane=lane;burst.PurchasePair=null;}
                    }
                    if(!accepted){submissionPossible=false;throw new SqlWriteDependencyException("Exact prepared KP pair admission refused.");}
                }
                else
                {
                    var finish=finishRow?.Invoke();
                    submissionPossible=true;
                    Action<PendingCellOutcome>? AcceptedPaint()
                    {
                        var admitted=paint(Current);
                        if(!retainCompanyEntered || entered is null || !Current())return admitted;
                        // A genuine scalar's existing draft started at
                        // Enter and was just promoted to this actual ticket.
                        // Transfer its terminal callback, not a second draft.
                        var held=entered;entered=null;
                        return outcome=>{NotifyPendingCellOutcome(held,outcome);NotifyPendingCellOutcome(admitted,outcome);};
                    }
                    if(!EnqueueScopedBurstInput(burst,ids[0],field,input,caption,prepared,AcceptedPaint,finish,preparedRecovery:recovery))
                    {submissionPossible=false;throw new SqlWriteDependencyException("Exact cost group FIFO admission refused.");}
                }
            }
            catch(Exception ex)
            {
                if(activate is not null)burst.PromotingScalarPreparation=null;
                // No later reserved group can acquire a ticket after this refusal.
                reservation.RefusedBeforeTicket=!submissionPossible;
                var firstLocalRefusal=!submissionPossible && !_serverConflict && _saveError is null;
                _serverConflict=true;_saveError??=ex.Message;
                if(firstLocalRefusal)lane.RefusedTailError=_saveError;
                burst.Pending.Remove((ids[0],field));
                _cellRecovery.RecordFailure(recovery,false,ex.Message);
                InvalidateScopedBurstMoney(burst);
                ScheduleCellRecoveryReport();
            }
            finally
            {
                // A successfully admitted group has replaced this tentative
                // token. Otherwise release exactly its local input on failure.
                NotifyPendingCellOutcome(entered,PendingCellOutcome.Rejected);
            }
        }
    }
}
