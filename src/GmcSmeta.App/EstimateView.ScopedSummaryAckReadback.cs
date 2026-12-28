using System.ComponentModel;
using System.Windows.Controls;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Distinct receipt proof from the current native full Snapshot. Unlike
    // EstimatePurchasePairProof it owns every ordered complete Summary group.
    private sealed record SummaryGroupReceiptProof(SqlWriteFeedCursor Cursor,SqlSectionIdentity Owner,Guid Session,string Nonce,
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] Writes,IReadOnlyDictionary<(long,string),SqlScopedNumericCell> Numbers,
        bool MaterialsScalars=false)
    {
        internal bool Owns(ISqlWriteAdapter adapter,SqlWriteReceipt receipt,IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? native) =>
            ReferenceEquals(Numbers,native) && Writes.Any(w=>ReferenceEquals(w.Adapter,adapter)&&ReferenceEquals(w.Receipt,receipt));
    }

    private static bool HasPlainSummaryWorkParents(ScopedCells? cells,
        IEnumerable<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes) => cells is not null &&
        writes.All(w=>w.Receipt.Changes.All(c=>cells.Numbers.ContainsKey((c.Target.Id,"purchase_price"))));

    // Work rates on roots with procurement have no plain KP purchase original.
    // The independent writer owns the exact native work operand and selector;
    // do not manufacture a purchase cell merely to use the old packed read.
    private ScopedCells? ReadSummaryWorkCells(SqlConnection conn,SqlTransaction tx,string nonce,CellReadback basis,
        Guid epoch,Guid session,CancellationToken token,out HashSet<long> ids,out bool independentlyVerified)
    {
        independentlyVerified=false;
        if(!basis.Writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IndependentGroupOwner:not null}) &&
            HasPlainSummaryWorkParents(basis.Cells,basis.Writes) &&
            ReadCellOriginals(conn,tx,nonce,basis,epoch,token,out ids,out _) is {} plain)return plain;
        ids=[];
        var updates=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var (adapter,receipt) in basis.Writes)
        {
            token.ThrowIfCancellationRequested();
            if(adapter is not SqlPurchasePriceKeyCommand writer ||
                !(writer.IsIndependentSummaryWork || writer.IsOwnedSummarySupplierWorkCost) ||
                writer.FixtureNonce!=nonce || writer.Intent.ProtocolEpoch!=epoch || writer.Intent.ClientSessionId!=session ||
                receipt.GeneratedIdentity is not null || !receipt.Changes.SequenceEqual(writer.Intent.Changes.Select(c=>
                    new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) ||
                !writer.MatchesSummaryWorkReadback(conn,tx,receipt,token,out var native) || native is null)return null;
            foreach(var change in receipt.Changes)
            {
                var target=change.Target;
                if(target.Entity!=SqlWriteEntity.Position || target.Field!=SqlPositionNumericPolicy.Column(writer.Field) ||
                    !native.TryGetValue((target.Id,target.Field),out var cell) || cell.ContractId!=basis.Document.ContractId ||
                    cell.Identity.ProtocolEpoch!=epoch || !updates.TryAdd((target.Id,target.Field),cell))return null;
                // The typed terminal reader has also proved the unchanged
                // exact native cost for a markup. Retain that operand, not a
                // stale opening cell or the formatted planning amount.
                if(writer.HasMarkupCostDependency &&
                    (!native.TryGetValue((target.Id,"work_cost"),out var cost) ||
                     !updates.TryAdd((target.Id,"work_cost"),cost)))return null;
                ids.Add(target.Id);
            }
        }
        if(ids.Count is <1 or >SqlPurchasePriceKeyCommand.MaxOwnedPositions)return null;
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>(basis.Cells.Numbers);
        foreach(var pair in updates)numbers[pair.Key]=pair.Value;
        independentlyVerified=true;
        return basis.Cells with {Numbers=numbers};
    }

    private (ScopedCells Cells,SummaryGroupReceiptProof Proof)? ReadSummaryGroupReceipts(SqlConnection conn,SqlTransaction tx,string nonce,
        CellReadback read,ScopedCells cells,EstimateDocument document,SqlSectionIdentity? oldOwner,SqlSectionIdentity? currentOwner,
        SqlWriteFeedCursor floor,SqlWriteFeedCursor cursor,SqlWriteFeedPage page,IReadOnlySet<string> kinds,Guid session,CancellationToken token,
        SqlEstimateIdentityOriginal? currentIdentity=null)
    {
        var writes=read.Writes;
        if(!read.SummaryGroupWork || writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            oldOwner is not {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null or >0,StageOf:null,AgreementId:null,BaseContractId:null,AnnexNumber:""} ||
            currentOwner!=oldOwner || oldOwner.ContractId!=document.ContractId || document.Locked || document.MoneyFromStages ||
            oldOwner.ProtocolEpoch!=cursor.ProtocolEpoch || floor.ProtocolEpoch!=cursor.ProtocolEpoch ||
            floor.IsPartial || cursor.IsPartial || !page.Cursor.IsSameCompletedCheckpoint(cursor) || page.MoreInWindow ||
            !page.HasValidContinuationFrom(floor))return null;
        var mixedEstimate=writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentEstimateLaneScalar:true});
        var estimateGroups=writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentEstimateNumericGroup:true}) &&
            writes.All(w=>w.Adapter is SqlPurchasePriceKeyCommand number &&
                (number.IsIndependentEstimateNumericGroup || number.IsIndependentEstimateLaneScalar));
        var mixedMaterials=read.MaterialsScalarGroupWork;
        var mixedSummary=!mixedMaterials && writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryLaneScalar:true});
        if(mixedMaterials && (oldOwner.CompanyId is not null ||
            !writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true}) ||
            !writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryMaterialPriceGroup:true})))return null;
        if(mixedSummary && (oldOwner.CompanyId is null
            ? !writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryNumericGroup:true})
            : !writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentCompanySummaryWorkScalar:true})))return null;
        var companyEstimateGroups=estimateGroups && oldOwner.CompanyId is not null && !mixedEstimate &&
            writes.All(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsCompanyEstimateMaterialGroup:true});
        if(estimateGroups && (oldOwner.CompanyId is not null && !companyEstimateGroups || currentIdentity is not {} nativeIdentity ||
            nativeIdentity.Owner!=currentOwner || nativeIdentity.Nonce!=nonce))return null;
        var ids=new HashSet<long>();var allTargets=new Dictionary<SqlWriteTarget,(SqlPurchasePriceKeyCommand Command,SqlWriteAppliedChange Change)>();
        var commands=new List<SqlPurchasePriceKeyCommand>(writes.Length);var operations=new HashSet<Guid>();
        var ownEvents=page.Notifications.Where(n=>n.ClientSessionId==session).ToArray();int next=0;long last=0;
        foreach(var (adapter,receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(adapter is not SqlPurchasePriceKeyCommand number ||
                !(estimateGroups?number.IsIndependentEstimateNumericGroup || mixedEstimate && number.IsIndependentEstimateLaneScalar:
                    number.IsIndependentSummaryNumericGroup || mixedSummary && number.IsIndependentSummaryLaneScalar ||
                    mixedMaterials && number.IsIndependentMaterialsLaneScalar) ||
                number.IndependentGroupOwner!=(oldOwner.CompanyId is null?null:oldOwner) ||
                number.FixtureNonce!=nonce || number.Intent.ProtocolEpoch!=cursor.ProtocolEpoch || number.Intent.ClientSessionId!=session ||
                receipt.ClientSessionId!=session || receipt.OperationId!=number.Intent.OperationId || !operations.Add(receipt.OperationId) || receipt.RequestFingerprint!=number.Intent.RequestFingerprint ||
                receipt.GeneratedIdentity is not null || !kinds.Contains(number.Kind) ||
                !receipt.Changes.SequenceEqual(number.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) ||
                !((number.IsIndependentEstimateLaneScalar && mixedEstimate || number.IsIndependentSummaryLaneScalar && mixedSummary ||
                    mixedMaterials && number.IsIndependentMaterialsLaneScalar) ?
                    number.PositionIds.Count()==1 && number.Intent.AtomicGroupId is null :
                    number.MatchesOwnedGroupComposition(number.PositionIds)))return null;
            var positions=number.PositionIds.ToHashSet();var column=SqlPositionNumericPolicy.Column(number.Field);
            var formula=SqlPositionNumericPolicy.HasFormula(number.Field);var targetsSeen=new HashSet<SqlWriteTarget>();
            if(positions.Count==0 || receipt.Changes.Count!=positions.Count*(formula?2:1))return null;
            foreach(var change in receipt.Changes)
            {
                var target=change.Target;
                if(target.Entity!=SqlWriteEntity.Position || !positions.Contains(target.Id) || !targetsSeen.Add(target) ||
                    target.Field!=column && (!formula || target.Field!=SqlPositionNumericPolicy.FormulaTarget(number.Field)))return null;
                // Only an exact ordered cohort can supersede an earlier
                // value/key. The cohort proof below checks the full
                // common selector, owner and every command's native chain.
                if(allTargets.TryGetValue(target,out var prior) &&
                    ((estimateGroups ? !companyEstimateGroups :
                        !(number.IsIndependentSummaryMaterialPriceGroup && prior.Command.IsIndependentSummaryMaterialPriceGroup ||
                          number.IsIndependentSummaryWorkGroup && prior.Command.IsIndependentSummaryWorkGroup)) ||
                        !prior.Change.After.Equals(change.Before)))return null;
                allTargets[target]=(number,change);
            }
            ids.UnionWith(positions);commands.Add(number);
            var targets=receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray();
            // A confirmed no-op has no notification; still require the real
            // complete journal continuation and the exact native membership/value.
            if(targets.Length==0){if(!page.HasSilentJournalEntries)return null;continue;}
            if(next>=ownEvents.Length || ownEvents[next++] is not {} notice || !page.ContainsNotificationAfter(floor,notice) ||
                notice.CommitVersion<=last || notice.OperationId!=receipt.OperationId || notice.RequestFingerprint!=receipt.RequestFingerprint ||
                !targets.SequenceEqual(notice.Targets))return null;
            last=notice.CommitVersion;
        }
        var cohorts=estimateGroups?null:SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(commands,
            includeOrdinaryScalar:mixedSummary,includeOrderedMaterialPrices:true,includeMaterialsScalar:mixedMaterials);
        var companyCohorts=companyEstimateGroups?SqlPurchasePriceKeyCommand.IndependentCompanyEstimateGroupCohorts(commands):null;
        if(next!=ownEvents.Length || ids.Count is <1 or >SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            (estimateGroups ? companyEstimateGroups ? companyCohorts is null :
                !SqlPurchasePriceKeyCommand.IndependentEstimateGroupSeries(commands,includeOrdinaryScalar:mixedEstimate) : cohorts is null))return null;
        if(companyCohorts?.Any(c=>c.Length>1)==true && (page.HasSilentJournalEntries ||
            page.Notifications.Any(n=>n.ClientSessionId!=session &&
                (n.Targets.Count==0 || n.Targets.Any(t=>t.Entity!=SqlWriteEntity.Position || ids.Contains(t.Id))))))return null;
        // The entire fresh parent has already been read, including any peer
        // changes. Reuse its native selected-cell transport once, then verify
        // every full native selector in this same Snapshot. Never claim an
        // own-only feed when an unrelated peer notification is present.
        try
        {
            if(companyEstimateGroups)
            {
                var companyReceipts=writes.ToDictionary(w=>w.Receipt.OperationId,w=>w.Receipt);
                return companyCohorts!.All(cohort=>
                {
                    var terminal=cohort[^1];
                    return terminal.MatchesCompanyEstimateMaterialGroupReadback(conn,tx,currentIdentity,
                        companyReceipts[terminal.Intent.OperationId],cells.Numbers,token);
                }) ? (cells,new(cursor,oldOwner,session,nonce,writes,cells.Numbers)):null;
            }
            if(estimateGroups)
                return writes.All(w=>w.Adapter is SqlPurchasePriceKeyCommand number &&
                    (number.IsIndependentEstimateLaneScalar && mixedEstimate
                        ? number.MatchesIndependentEstimateLaneScalarReadback(currentIdentity,w.Receipt,cells.Numbers)
                        : number.MatchesIndependentEstimateGroupReadback(currentIdentity,w.Receipt,cells.Numbers)))
                    ? (cells,new(cursor,oldOwner,session,nonce,writes,cells.Numbers)):null;
            var work=writes.Where(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryWorkGroup:true} ||
                mixedSummary && w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryLaneScalar:true,RequiresOwnedSummaryWorkJournalProof:true}).ToArray();
            var updated=cells;
            if(work.Length!=0)
            {
                // All historical entries above have their own journal, membership
                // and exact before/after chain. Only terminal rates can now be in SQL.
                var terminalWork=work.Where(w=>w.Receipt.Changes.All(c=>
                    ReferenceEquals(allTargets[c.Target].Command,w.Adapter))).ToArray();
                if(terminalWork.Length==0 || work.Any(w=>
                    w.Receipt.Changes.Any(c=>ReferenceEquals(allTargets[c.Target].Command,w.Adapter)) &&
                    !w.Receipt.Changes.All(c=>ReferenceEquals(allTargets[c.Target].Command,w.Adapter))))return null;
                updated=ReadSummaryWorkCells(conn,tx,nonce,new(document,cells,terminalWork,SummaryGroupWork:true),cursor.ProtocolEpoch,
                    session,token,out var observed,out var independentlyVerified);
                if(updated is null || !observed.SetEquals(work.SelectMany(w=>((SqlPurchasePriceKeyCommand)w.Adapter).PositionIds)) ||
                    !independentlyVerified && !terminalWork.All(w=>w.Adapter is SqlPurchasePriceKeyCommand number &&
                        number.MatchesOrdinarySummaryWorkReadback(conn,tx,w.Receipt,updated.Numbers,token)))return null;
            }
            // All historical journal entries were matched in FIFO order.
            // Check terminal native values only for the latest write of each
            // logical material key, retaining the actual receipt chain and
            // the complete current selector. Standalone legacy group formulas
            // and clears keep their unchanged independent readback.
            var byOperation=writes.ToDictionary(w=>w.Receipt.OperationId,w=>w.Receipt);
            foreach(var cohort in cohorts!)
            {
                var price=cohort.Where(w=>w.IsIndependentSummaryMaterialPriceGroup).ToArray();
                if(price.Length==1 && !price[0].MatchesSummaryMaterialPriceReadback(conn,tx,byOperation[price[0].Intent.OperationId],cells.Numbers,token))return null;
                if(price.Length>1 && !SqlPurchasePriceKeyCommand.MatchesOrderedSummaryMaterialPriceReadback(conn,tx,
                    price.Select(w=>(w,byOperation[w.Intent.OperationId])).ToArray(),cells.Numbers,token))return null;
            }
            if(mixedSummary && writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryLaneScalar:true} scalar &&
                !scalar.MatchesOwnedReadback(w.Receipt,updated.Numbers)))return null;
            // The real existing-procurement scalar owns the exact invoice
            // role and terminal native value via its established adapter. Do
            // not insert a procurement-backed original into the KP cell map.
            if(mixedMaterials && writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true} scalar &&
                !(scalar.IsDirectExistingMaterialsPrice ? scalar.MatchesMaterialFactMarkupReadback(conn,tx,w.Receipt,token) :
                    scalar.MatchesOwnedReadback(w.Receipt,updated.Numbers))))return null;
            return (updated,new(cursor,oldOwner,session,nonce,writes,updated.Numbers,mixedMaterials));
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException)
        {return null;}
    }

    private static bool IsSummaryWorkReadback(SqlPurchasePriceKeyCommand writer) =>
        writer.Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        (writer.IsIndependentSummaryWork || writer.IsOwnedSummarySupplierWorkCost || writer.RequiresOwnedSummaryWorkJournalProof || writer.RequiresOwnedSummarySaleJournalProof);

    private static SqlWriteIntent? SummaryPlanningIntent(ISqlWriteAdapter adapter)=>adapter switch
    {
        SqlPurchasePriceKeyCommand work when IsSummaryWorkReadback(work)=>work.Intent,
        SqlProcurementFieldCommand {IsOwnedSummarySupplier:true} supplier=>supplier.Intent,
        SqlProcurementFieldCommand {IsMaterialInvoiceFact:true} fact=>fact.Intent,
        SqlMaterialSupplierCreateCommand {IsOwnedSummaryReassignment:true} named=>named.Intent,
        SqlMaterialSupplierCreateCommand {IsOwnedSummaryCreation:true} create=>create.Intent,
        _=>null
    };

    private AddressedCostRead? CaptureConfirmedSummaryPlanningRead(ScopedFinancialBasis? parent,SqlWriteFeedCursor? floor,
        (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? pending)
    {
        if(!OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || _visibleEstimateMode!="summary" ||
            !SummaryDisplayOwnerCurrent || _scopedCursor is null || floor is null || !ReferenceEquals(floor,_scopedCursor) ||
            parent is null || !ReferenceEquals(parent.Cursor,floor) || _scopedEstimateIdentity?.Owner!=parent.Original.Identity ||
            _scopedCells is not {} cells || _estimate is not {} document || _scopedSummaryFinancial is not {} financial ||
            _scopedSummaryCursor is not {} cursor || !ReferenceEquals(cursor,financial.Cursor) || !cursor.IsSameCompletedCheckpoint(floor) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)!=true || !ReferenceEquals(cursor,_summaryFeedBasis) ||
            _scopedFeedKinds is not {} kinds || _summaryFeedKinds?.SetEquals(kinds)!=true ||
            !ReferenceEquals(_scopedSummaryOwner,floor))return null;
        var nonce=_scopedReadNonce;var contract=_contractId;var connection=_sqlConnectionString;var session=_scopedSession;
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] writes;
        ScopedCellBurst? capturedBurst=null;
        if(pending is {HistoryOwnerCurrent:true} own && ReferenceEquals(SummaryPlanningIntent(own.Command.Adapter),own.Command.Intent) &&
            kinds.Contains(own.Command.Adapter.Kind))
            writes=[(own.Command.Adapter,own.Receipt)];
        else if(pending is null && _scopedCellBurst is {SummaryGroupLane:not null} groupBurst &&
            ReferenceEquals(groupBurst.Document,document) && ReferenceEquals(groupBurst.Cursor,floor) &&
            groupBurst.Nonce==nonce && groupBurst.Connection==connection && CompleteGroupWorkReceipts(groupBurst) &&
            groupBurst.Accepted.All(a=>kinds.Contains(a.Command.Adapter.Kind) &&
                a.Command.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryWorkGroup:true}))
        {
            // Exact FIFO of complete native groups; never use the scalar-only sparse reader.
            writes=groupBurst.Accepted.Select(a=>(a.Command.Adapter,a.ConfirmedReceipt!)).ToArray();
            capturedBurst=groupBurst;
        }
        else if(pending is null && _scopedCellBurst is {Running:false,CostTabOwner:not null,Arrival:null,FinancialRootBasis:null,
                LinkedPriceSeries:null,AddressedPurchaseLane:false,CompanyRows:null} burst &&
            _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered &&
            ReferenceEquals(burst.Document,document) && ReferenceEquals(burst.Cursor,floor) && burst.Nonce==nonce &&
            burst.Connection==connection && burst.Preparation.IsCompletedSuccessfully && burst.Pending.Count==0 &&
            burst.Accepted.Count is >=1 and <=SqlWriteQueueMode.MaxPendingCommands &&
            burst.Next==burst.Accepted.Count && _scopedCellReadbacks.Count==burst.Accepted.Count &&
            _scopedCellReadbackEpoch==floor.ProtocolEpoch)
        {
            // The target-key map is not FIFO order. Only the actual settled
            // submitted inputs and their exact own receipts can own this window.
            // Distinct physical work fields may share one root; the same
            // field never owns two concurrent terminal tickets.
            var targets=new HashSet<SqlWriteTarget>();writes=new (ISqlWriteAdapter,SqlWriteReceipt)[burst.Accepted.Count];
            for(int i=0;i<writes.Length;i++)
            {
                var item=burst.Accepted[i];
                if(item.Command.Adapter is not SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true} writer ||
                    !ReferenceEquals(item.Command.Intent,writer.Intent) || !kinds.Contains(writer.Kind) ||
                    item.Field!=SqlPositionNumericPolicy.Column(writer.Field) ||
                    item.Command.Intent.Changes is not [var delta] || delta.Target.Entity!=SqlWriteEntity.Position ||
                    delta.Target.Id!=item.Id || delta.Target.Field!=item.Field || !targets.Add(delta.Target) ||
                    !OwnCellReceipt(burst,item) || item.ConfirmedReceipt is not {} receipt)return null;
                writes[i]=(writer,receipt);
            }
            capturedBurst=burst;
        }
        else return null;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && contract==_contractId && connection==_sqlConnectionString &&
            session==_scopedSession && !_serverConflict && _scopedUnresolved is null &&
            (capturedBurst is null || !capturedBurst.Running && capturedBurst.Accepted.Count==writes.Length &&
                capturedBurst.Next==writes.Length);
        // The work-only parent keeps its exact physical KP document and
        // identity. Preserve the existing protected insertion originals as
        // candidates only; the worker must still revalidate their native
        // tree, title and article values in this own-only Snapshot.
        var structure=ReferenceEquals(_scopedIdentityCursor,floor) && _scopedEstimateIdentity is {EstimateCells:true} identity &&
            identity.Nonce==nonce && identity.Owner==parent.Original.Identity &&
            _scopedPositionInsertOriginals is {Count:>0} inserts &&
            writes.All(w=>w.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true})
            ? new ScalarStructure(floor,identity,inserts):null;
        return CaptureAddressedSummaryRead(parent,new(document,cells,writes,Structure:structure),floor,session,Owner,work:true);
    }

    private static SqlSectionIdentity? ExactSummaryPlanningOwner(SqlConnection conn,string nonce,AddressedCostRead source,
        ScopedFinancialBasis terminal,EstimateDocument document,bool rebuildRoles=false)
    {
        if(source.Summary is not {} summary)return null;
        var old=summary.Original;var before=source.Parent.Original;var after=terminal.Original;var tab=source.Tab.Original;
        // This planning/procurement reader does not reattest the whole
        // ordinary opening rule (a procurement creation can revoke it).
        // Keep the canonical full fallback rather than carry a stale raw label.
        if(old.OrdinarySales is not null || !ReferenceEquals(old.Financial,source.Tab) || !rebuildRoles && source.Tab.FinancialRoots is not null || source.Tab.EstimateSales is not null ||
            source.Tab.LinkedPriceSeries is not null || tab.SummaryLink is not null || tab.HistoricalSale is not null || tab.AddressedPurchases is not null ||
            tab.IndependentCompanyQuantities is not null || before.Identity is not {Kind:"kp",Schema32Fixture:true,Locked:false,CompanyId:null,StageOf:null,
                AgreementId:null,BaseContractId:null} owner || tab.Identity!=owner || after.Identity!=owner ||
            !before.EstimateCells || !after.EstimateCells || tab.EstimateCells || before.FixtureNonce!=nonce || after.FixtureNonce!=nonce || tab.FixtureNonce!=nonce ||
            !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(before.Graph,owner) || !SqlLinkedFinancialGraph.Same(before.Graph,tab.Graph) ||
            before.Graph.Cells.Count!=after.Graph.Cells.Count || source.Readback.Document.Totals!=document.Totals ||
            old.Data.DocumentTotals!=document.Totals || old.Data.SmrContract!=document.Totals.Smr ||
            old.Data.RoundClientRows!=document.RoundRows || old.Data.RowRounding!=document.RowRounding ||
            !EstimateReader.SameFinancialReuseTerms(source.Readback.Document,document) || !CostSummaryOrigin.Matches(old.Data,conn,document.ContractId))return null;
        return owner;
    }

    // Ordinary (no company) Summary work-only history and the actual
    // admitted direct-work FIFO share this selected receipt publication.
    // These private planning fields have no client KP row/contract effect.
    private (CompanyScalarSparse Parent,ScopedCells Cells,AddressedCostReadback Summary)? TryReadOwnOrdinarySummaryWork(
        SqlConnection conn,SqlTransaction tx,string nonce,AddressedCostRead source,SqlEstimateIdentityOriginal? identity,
        SqlWriteFeedPage page,SqlWriteFeedCursor cursor,IReadOnlySet<string> kinds,CancellationToken token)
    {
        var before=source.Parent.Original;var floor=source.Parent.Cursor;var document=source.Readback.Document;
        var writes=source.Readback.Writes;
        if(source.Summary is not {} summary || summary.Original.OrdinarySales is not null ||
            OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(document,floor) is not null ||
            writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            before.Identity is not {Kind:"kp",Schema32Fixture:true,Locked:false,CompanyId:null,StageOf:null,
                AgreementId:null,BaseContractId:null,AnnexNumber:""} owner || !before.EstimateCells ||
            before.SummaryLink is not null || before.HistoricalSale is not null || before.AddressedPurchases is not null ||
            before.IndependentCompanyQuantities is not null || source.Parent.FinancialRoots is not null ||
            before.FixtureNonce!=nonce || document.ContractId!=owner.ContractId || document.Locked || document.MoneyFromStages ||
            document.SmrMode is not ("sum" or "pos" or "percent") ||
            !cursor.IsSameCompletedCheckpoint(page.Cursor) ||
            !page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true) ||
            !source.Kinds.SetEquals(kinds) || identity is not {EstimateCells:true} ||
            identity.Nonce!=nonce || identity.Owner!=owner)return null;
        var targets=new HashSet<SqlWriteTarget>();
        var ordered=new List<SqlWriteChange>(writes.Length);
        var roots=new Dictionary<long,SqlEstimateIdentityOriginal.Row>();
        foreach(var (adapter,receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(adapter is not SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true} writer ||
                writer.Intent.Changes is not [var delta] || receipt.Changes is not [var actual] ||
                actual.Target!=delta.Target || !actual.Before.Equals(delta.Expected) || !actual.After.Equals(delta.Desired) ||
                actual.Before.Equals(actual.After) || actual.Target.Entity!=SqlWriteEntity.Position ||
                actual.Target.Field is not ("work_cost" or "work_sell") || !targets.Add(actual.Target) ||
                writer.FixtureNonce!=nonce || writer.Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
                writer.Intent.ClientSessionId!=source.Session || receipt.ClientSessionId!=source.Session ||
                receipt.OperationId!=writer.Intent.OperationId || receipt.RequestFingerprint!=writer.Intent.RequestFingerprint ||
                receipt.GeneratedIdentity is not null || !kinds.Contains(writer.Kind) ||
                !before.Graph.Cells.TryGetValue(actual.Target,out var original) || !original.Equals(actual.Before) ||
                !identity.Rows.TryGetValue(actual.Target.Id,out var root) ||
                root is not {Parent:null,StageSource:null,Outside:false} || root.Manual.Value is not null ||
                SqlEstimateIdentityOriginal.Summary(root) || identity.HasChildren(root.Id))return null;
            ordered.Add(delta);
            roots.TryAdd(root.Id,root);
        }
        try
        {
            // Reuse the selected typed read for the complete accepted FIFO.
            // Opposite work fields on the same row share its native packet;
            // no client sparse KP decoder or per-field SQL reader.
            var cells=ReadSummaryWorkCells(conn,tx,nonce,source.Readback,cursor.ProtocolEpoch,source.Session,token,out var ids,out var independentlyVerified);
            if(cells is null || !ids.SetEquals(roots.Keys))return null;
            foreach(var delta in ordered)
            {
                var root=roots[delta.Target.Id];
                if(!cells.Numbers.TryGetValue((root.Id,delta.Target.Field),out var current) ||
                    !independentlyVerified && (!source.Readback.Cells.Numbers.TryGetValue((root.Id,"purchase_price"),out var oldCell) ||
                    !SqlPlainPositionRead.SameIdentity(oldCell.Identity,current.Identity)) || current.Identity.SystemId!=root.System ||
                    !current.Identity.Name.Equals(root.Name) || !current.Identity.Unit.Equals(root.Unit) ||
                    !current.Identity.CatalogId.Equals(root.Catalog) || current.FormulaEvidence.Value is not null ||
                    !current.Value.Equals(delta.Desired))return null;
            }
            if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,owner.ContractId,token,renameAndOrder:true)!=owner ||
                !SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,before.Graph,token))return null;
            var metadata=Workspace.ReadDocumentMetadata(conn,document.ContractId,token,tx);
            if(metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:null,BaseContractId:null} ||
                !SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,owner,floor) ||
                metadata.Title!=document.Title || metadata.KindTitle!=document.KindTitle || metadata.KpPhase!=document.KpPhase)return null;
            // The current displayed graph is the only predecessor. Its
            // persistent replacement map retains unrelated roots/fields;
            // actual receipts, not target-map enumeration, define the order.
            var graph=before.Graph;
            if(roots.Count==1 && ordered.Count==2)graph=graph.ProjectCells(ordered);
            else foreach(var delta in ordered)graph=graph.ProjectCell(delta);
            var terminal=new ScopedFinancialBasis(cursor,before with {Graph=graph});
            if(PrepareConfirmedSummaryWorkRead(conn,tx,nonce,source,terminal,document,page,kinds,cells.Numbers,token,
                requireNoProcurement:true) is not {} cost)return null;
            return (new(document,metadata,identity,terminal,writes.Select(w=>w.Receipt.OperationId).ToHashSet()),cells,cost);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException)
        {return null;}
    }

    // The global amount fold can seed an addressed work or invoice-fact ACK
    // only from the actual mounted opening. These are the very same native
    // row objects; never substitute an equal DTO, or a stale visit's cache.
    private static (CostSummaryData Data,SummaryPreparationCache Cache) SummaryAckBasis(
        AddressedSummarySeed summary,CancellationToken token)
    {
        var data=summary.Original.Data;var cache=summary.Cache;
        if(cache.Amounts is {} opening && ReferenceEquals(opening.Data,data) &&
            CostSummaryAmounts.TryPrepareIndexedSnapshot(opening,token) is {} seed)
            return (seed.Data,ReferenceEquals(seed,opening)?cache:cache with {Amounts=seed});
        return (data,cache);
    }

    private static AddressedCostReadback? PrepareConfirmedSummaryWorkRead(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,ScopedFinancialBasis terminal,EstimateDocument document,SqlWriteFeedPage page,
        IReadOnlySet<string> kinds,IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? native,CancellationToken token,bool requireNoProcurement=false,
        SummaryGroupReceiptProof? verifiedGroup=null,SqlWriteReceipt? verifiedIndependentWork=null)
    {
        var writes=source.Readback.Writes;
        if(source.Summary is not {} summary || writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands || native is null ||
            !source.Kinds.SetEquals(kinds) || !page.Cursor.IsSameCompletedCheckpoint(terminal.Cursor) ||
            !page.ProvesCellWrites(source.Parent.Cursor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true))return null;
        var old=summary.Original;var before=source.Parent.Original;var after=terminal.Original;var tab=source.Tab.Original;
        if(old.Numbers is not {} numbers || ExactSummaryPlanningOwner(conn,nonce,source,terminal,document) is not {} owner)return null;
        var changes=new Dictionary<SqlWriteTarget,SqlWriteAppliedChange>();
        var fields=new Dictionary<long,SqlPositionFeedFields>();
        var supplierGroupRows=new HashSet<long>();var markupRows=new HashSet<long>();bool independent=true;
        foreach(var (adapter,receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            bool groupVerified=verifiedGroup is {} group && ReferenceEquals(group.Cursor,terminal.Cursor) && group.Owner==owner &&
                group.Session==source.Session && group.Nonce==nonce && group.Owns(adapter,receipt,native);
            if(adapter is not SqlPurchasePriceKeyCommand writer || !IsSummaryWorkReadback(writer) ||
                writes.Length>1 && !writer.RequiresOwnedSummaryWorkJournalProof && !(writer.IsIndependentSummaryWorkGroup&&groupVerified) ||
                writer.FixtureNonce!=nonce || writer.Intent.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch ||
                writer.Intent.ClientSessionId!=source.Session || receipt.ClientSessionId!=source.Session || receipt.GeneratedIdentity is not null ||
                !kinds.Contains(writer.Kind) || receipt.OperationId!=writer.Intent.OperationId ||
                receipt.RequestFingerprint!=writer.Intent.RequestFingerprint ||
                !receipt.Changes.SequenceEqual(writer.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) ||
                !(writer.IsOwnedSummarySupplierWorkCost || writer.IsIndependentSummaryWork && ReferenceEquals(receipt,verifiedIndependentWork)
                    ? writer.MatchesOwnedReadback(receipt,native) :
                    groupVerified || writer.MatchesOrdinarySummaryWorkReadback(conn,tx,receipt,native,token)))return null;
            var column=SqlPositionNumericPolicy.Column(writer.Field);var mask=SqlPositionFeedProjection.GroupFor(column);
            var positions=writer.PositionIds.ToHashSet();
            if(positions.Count!=receipt.Changes.Count || positions.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions)return null;
            bool supplierGroup=writer.IsOwnedSummarySupplierWorkCost && groupVerified;
            independent &= writer.IsIndependentSummaryWork || supplierGroup;
            if(supplierGroup)supplierGroupRows.UnionWith(positions);
            if(writer.HasMarkupCostDependency)markupRows.UnionWith(positions);
            foreach(var delta in receipt.Changes)
            {
                if(delta.Target.Entity!=SqlWriteEntity.Position || delta.Target.Field!=column ||
                    !positions.Contains(delta.Target.Id) || !before.Graph.Cells.ContainsKey(delta.Target) ||
                    !changes.TryAdd(delta.Target,delta))return null;
                var previous=fields.GetValueOrDefault(delta.Target.Id);
                if((previous & mask)!=0 || previous!=0 && !writer.RequiresOwnedSummaryWorkJournalProof && !groupVerified)return null;
                fields[delta.Target.Id]=previous|mask;
            }
        }
        if(fields.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions)return null;
        // A direct edge, including the two verified work rates of one leaf,
        // retains every other native graph slot. Other predecessors still
        // require the complete before/after comparison.
        var direct=changes.Count==1?changes.Values.Single():null;
        var exactEdge=direct is not null ? SqlLinkedFinancialGraph.IsExactCellChange(before.Graph,after.Graph,
            new(direct.Target,direct.Before,direct.After)) :
            fields.Count==1 && changes.Count==2 && SqlLinkedFinancialGraph.IsExactCellChanges(before.Graph,after.Graph,
                changes.Values.Select(d=>new SqlWriteChange(d.Target,d.Before,d.After)).ToArray());
        if(!exactEdge)
            foreach(var (target,raw) in before.Graph.Cells)
            {
                token.ThrowIfCancellationRequested();
                if(!after.Graph.Cells.TryGetValue(target,out var actual) ||
                    (changes.TryGetValue(target,out var delta) ? !raw.Equals(delta.Before) || !actual.Equals(delta.After) : !raw.Equals(actual)))return null;
            }
        // Reuse the privately indexed opening and its ONE amount fold if this
        // exact source is available. The final patch contains actual native
        // readback rows; no provisional indexed image becomes SQL authority.
        var (baseline,cache)=SummaryAckBasis(summary,token);
        var ids=fields.Keys.ToHashSet();
        if(SqlServerCostSummary.SelectUniqueSummaryRows(baseline,ids,token) is not {} rows)return null;
        var procurement=new Dictionary<long,long>();
        var updatedNumbers=new Dictionary<(long,string),SqlScopedNumericCell>(numbers.Numbers);
        foreach(var (target,delta) in changes)
        {
            var id=target.Id;var column=target.Field;var row=rows[id];
            if(!SqlServerCostSummary.MatchesNativeSummaryWork(row,delta,before:true,allowWorkNamed:supplierGroupRows.Contains(id)) ||
                (requireNoProcurement || !independent && writes.Length>1) && row.NativeProcurementId is not null ||
                !numbers.Numbers.TryGetValue((id,column),out var cell) || !cell.Value.Equals(delta.Before) || cell.FormulaEvidence.Value is not null ||
                !native.TryGetValue((id,column),out var now) || !now.Value.Equals(delta.After) || now.FormulaEvidence.Value is not null ||
                !SqlPlainPositionRead.SameIdentity(cell.Identity,now.Identity))return null;
            if(row.NativeProcurementId is long key && (key<=0 || !procurement.TryAdd(key,id) && procurement[key]!=id))return null;
            updatedNumbers[(id,column)]=now;
        }
        // Markup owns unchanged work_cost, not just its written sell slot.
        // Retain the actual verified operand from this Snapshot.
        foreach(var id in markupRows)
        {
            if(!numbers.Numbers.TryGetValue((id,"work_cost"),out var oldCost) ||
                !native.TryGetValue((id,"work_cost"),out var currentCost) ||
                currentCost.Field!=SqlPositionNumericField.WorkCost || oldCost.Field!=currentCost.Field ||
                !SqlPlainPositionRead.SameIdentity(oldCost.Identity,currentCost.Identity) ||
                !oldCost.Value.Equals(currentCost.Value) || oldCost.FormulaEvidence.Value is not null || currentCost.FormulaEvidence.Value is not null ||
                rows[id].NativeCostValues?.MatchesBefore("work_cost",currentCost.Value)!=true)return null;
            updatedNumbers[(id,"work_cost")]=currentCost;
        }
        // Existing selected financial-root mapper, one bounded packed command
        // for the entire accepted FIFO (incl. strict native procurement proof).
        var view=SqlNoteFeedView.ForFinancialRows(owner.ContractId,ids,procurement);
        var leaf=requireNoProcurement && rows.Count==1 && procurement.Count==0 &&
            SqlServerCostSummary.IsSingleWorkLeaf(rows.Values.Single(),rows.Keys.Single()) ? rows.Values.Single() : null;
        // Every selected preimage above is a proved leaf. If all have exact
        // procurement IDs, use the same child-absence query as supplier/fact.
        var observed=SqlServerCostSummary.ReadFinancialRootRows(conn,tx,view,ids,token,roundClientRows:old.Data.RoundClientRows,
            singleWorkLeaf:leaf,existingProcurementLeaves:procurement.Count==ids.Count);
        foreach(var row in observed)
        {
            if(!fields.TryGetValue(row.Id,out var mask) ||
                (mask & SqlPositionFeedFields.WorkCost)!=0 && !MatchesTerminal("work_cost") ||
                (mask & SqlPositionFeedFields.WorkSell)!=0 && !MatchesTerminal("work_sell"))return null;
            bool MatchesTerminal(string column)=>changes.TryGetValue(new(SqlWriteEntity.Position,row.Id,column),out var delta) &&
                SqlServerCostSummary.MatchesNativeSummaryWork(row,delta,before:false,allowWorkNamed:supplierGroupRows.Contains(row.Id));
        }
        if(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,observed,out _,token) is not {} projected)return null;
        var financial=source.Tab with {Cursor=terminal.Cursor,Original=tab with {Graph=after.Graph}};
        var numbered=old.NumberedPlan is {} plan?AdvanceOrdinarySummaryPlanRole(plan,source.Tab,terminal):null;
        if(old.NumberedPlan is not null && numbered is null)return null;
        var (transfer,deferredTransfer)=RetainSummaryTransfer(old,projected,owner,kinds,changes.Values,token);
        var sales=CarrySummaryPlanningSales(old,projected,source.Tab.Cursor,terminal.Cursor,token);
        var snapshot=old with {Data=projected,Numbers=numbers with {Numbers=updatedNumbers},Financial=financial,
            NumberedPlan=numbered,Transfer=transfer,DeferredTransfer=deferredTransfer,OrdinarySales=sales};
        if(leaf is not null)StartupTrace.Mark("summary_single_work_leaf_readback");
        var prepared=PrepareSummaryProjection(projected,summary.Options,token,cache);
        return new(source,terminal,Summary:snapshot,SummaryProjection:prepared);
    }

    private static (string,OrdinarySalePublication<CostSummaryRow>)? CarrySummaryPlanningSales(OwnedSummarySnapshot old,
        CostSummaryData projected,SqlWriteFeedCursor floor,SqlWriteFeedCursor cursor,CancellationToken token,
        IReadOnlySet<long>? retired=null,(string Nonce,OrdinarySalePublication<CostSummaryRow> Publication)? fresh=null)
    {
        (string,OrdinarySalePublication<CostSummaryRow>)? sales=null;
        if(old.OrdinarySales is not null || fresh is not null)
        {
            var items=new List<(CostSummaryRow,OrdinarySaleEvidence)>();
            if(old.Data.Rows.Count!=projected.Rows.Count)throw new SqlWriteDependencyException("Summary membership changed.");
            for(int i=0;i<old.Data.Rows.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                if(old.Data.Rows[i].Id!=projected.Rows[i].Id)throw new SqlWriteDependencyException("Summary order changed.");
                if(fresh?.Publication.For(projected,cursor,projected.Rows[i]) is {} updated)items.Add((projected.Rows[i],updated));
                else if(retired?.Contains(old.Data.Rows[i].Id)!=true && old.OrdinarySales is {} proven &&
                    proven.Publication.For(old.Data,floor,old.Data.Rows[i]) is {} sale)items.Add((projected.Rows[i],sale));
            }
            sales=(fresh?.Nonce??old.OrdinarySales!.Value.Nonce,new(projected,cursor,items));
        }
        return sales;
    }

    // Native procurement receipts are not position-cell journal entries. The
    // exact one-operation Summary window is shared by supplier, generated
    // procurement and actual fact mutation; never publish from display parity.
    private static bool ExactSummaryProcurementReceipt(AddressedCostRead source,ScopedFinancialBasis terminal,
        SqlWriteFeedPage page,IReadOnlySet<string> kinds,SqlWriteIntent intent,SqlWriteReceipt receipt,bool generated) =>
        intent.ProtocolEpoch==terminal.Cursor.ProtocolEpoch && intent.ClientSessionId==source.Session &&
        receipt.ClientSessionId==source.Session && (receipt.GeneratedIdentity is not null)==generated &&
        receipt.OperationId==intent.OperationId && receipt.RequestFingerprint==intent.RequestFingerprint &&
        receipt.Changes.SequenceEqual(intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) &&
        source.Kinds.SetEquals(kinds) && page.Cursor.IsSameCompletedCheckpoint(terminal.Cursor) &&
        !source.Parent.Cursor.IsPartial && !page.MoreInWindow && !page.HasSilentJournalEntries &&
        page.HasValidContinuationFrom(source.Parent.Cursor) && page.Notifications is [var notification] &&
        page.ContainsNotificationAfter(source.Parent.Cursor,notification) && notification.OperationId==receipt.OperationId &&
        notification.ClientSessionId==source.Session && notification.RequestFingerprint==receipt.RequestFingerprint &&
        receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).SequenceEqual(notification.Targets);

    private static AddressedCostReadback? PrepareConfirmedSummaryFactRead(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,ScopedFinancialBasis terminal,EstimateDocument document,SqlWriteFeedPage page,
        IReadOnlySet<string> kinds,IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? native,
        CancellationToken token)
    {
        if(source.Summary is not {} summary || source.Readback.Writes is not [(SqlProcurementFieldCommand {IsMaterialInvoiceFact:true} writer,var receipt)] ||
            writer.FixtureNonce!=nonce || native is null ||
            !ExactSummaryProcurementReceipt(source,terminal,page,kinds,writer.Intent,receipt,generated:false) ||
            ExactSummaryPlanningOwner(conn,nonce,source,terminal,document,rebuildRoles:true) is not {} owner ||
            !SqlLinkedFinancialGraph.Same(source.Parent.Original.Graph,terminal.Original.Graph))return null;
        var old=summary.Original;
        if(old.Suppliers is not {} originalSuppliers || old.Data.Rows.Any(r=>!r.ProcurementIdentityKnown))return null;
        var ids=writer.PositionIds.ToHashSet();
        if(ids.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions || native.Count!=ids.Count || receipt.Changes.Count!=ids.Count ||
            receipt.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Procurement || c.Target.Field!="cost_price"))return null;
        var (baseline,cache)=SummaryAckBasis(summary,token);
        if(SqlServerCostSummary.SelectUniqueSummaryRows(baseline,ids,token) is not {} rows)return null;
        var cursor=terminal.Cursor;var suppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(originalSuppliers);
        var procurements=new Dictionary<long,long>();var seen=new HashSet<long>();var changes=receipt.Changes.ToDictionary(c=>c.Target);
        var facts=new Dictionary<long,SqlProcurementFieldOriginal>();
        bool presenceChanged=false;
        foreach(var (before,after) in native)
        {
            token.ThrowIfCancellationRequested();var id=before.PositionId;
            if(!ids.Contains(id) || !seen.Add(id) || !procurements.TryAdd(before.ProcurementId,id) ||
                !originalSuppliers.TryGetValue(id,out var witness) || !witness.MatchesFact(before,cursor.ProtocolEpoch,owner.ContractId,id) ||
                !before.SameOwnership(after) || after.Value.Value is not (null or double) ||
                after.Value.Value is double amount && (!double.IsFinite(amount) || amount<0) ||
                !changes.TryGetValue(new(SqlWriteEntity.Procurement,before.ProcurementId,"cost_price"),out var change) ||
                !before.Value.Equals(change.Before) || !after.Value.Equals(change.After) ||
                !SummaryProcurementRowMatches(rows[id],witness))return null;
            var next=witness with {NativeInvoiceFact=(double?)after.Value.Value};
            if(!next.MatchesFact(after,cursor.ProtocolEpoch,owner.ContractId,id))return null;
            presenceChanged|=witness.NativeInvoiceFact.HasValue!=next.NativeInvoiceFact.HasValue;
            suppliers[id]=next;facts.Add(id,after);
        }
        // The actual fact receipt reader verified the more restrictive
        // material-supplier native eligibility and owner in this Snapshot.
        // The selected financial root packet can now independently capture
        // the full retained supplier ID/name/source witness with its existing
        // mapper, instead of reading the same physical roots a second time.
        var currentSupplier=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>();
        var observed=SqlServerCostSummary.ReadFinancialRootRows(conn,tx,SqlNoteFeedView.ForFinancialRows(owner.ContractId,ids,procurements),
            ids,token,roundClientRows:old.Data.RoundClientRows,supplierWitnesses:currentSupplier,existingProcurementLeaves:true);
        var supplierBudget=new SqlFeedProjectionBudget();
        if(currentSupplier.Count!=ids.Count || observed.Any(r=>!facts.TryGetValue(r.Id,out var fact) ||
            !suppliers.TryGetValue(r.Id,out var expected) || !currentSupplier.TryGetValue(r.Id,out var current) ||
            !SqlServerCostSummary.MatchesSelectedSummaryFactSupplier(expected,current,r,fact,owner,supplierBudget)))return null;
        if(SqlServerCostSummary.TryPatchPlanningRows(baseline,ids.ToDictionary(id=>id,_=>SqlPositionFeedFields.FactCost),
            observed,out _,token) is not {} projected)return null;
        OwnedSummarySnapshot? snapshot;
        if(presenceChanged)
        {
            // NULL versus a real zero changes the plain, plan and group writer
            // eligibility. Reuse the same bounded current role rebuild as a
            // generated first procurement; no second full Summary projection.
            snapshot=RebuildSummaryProcurementRoles(conn,tx,nonce,source,terminal,document,projected,suppliers,owner,kinds,token);
        }
        else
        {
            var financial=source.Tab with {Cursor=cursor,Original=source.Tab.Original with {Graph=terminal.Original.Graph}};
            var numbered=old.NumberedPlan is {} plan?AdvanceOrdinarySummaryPlanRole(plan,source.Tab,terminal):null;
            if(old.NumberedPlan is not null && numbered is null)return null;
            snapshot=old with {Data=projected,Suppliers=suppliers,Financial=financial,NumberedPlan=numbered};
        }
        if(snapshot is null)return null;
        // Procurement presence does not change, so the existing ordinary sale
        // publication remains valid, re-bound to the same precise new cursor.
        snapshot=snapshot with {OrdinarySales=CarrySummaryPlanningSales(old,projected,source.Tab.Cursor,cursor,token)};
        return new(source,terminal,Summary:snapshot,SummaryProjection:PrepareSummaryProjection(projected,summary.Options,token,cache,
            confirmedSupplierSource:old.Data));
    }
    private static AddressedCostReadback? PrepareConfirmedSummarySupplierRead(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,ScopedFinancialBasis terminal,EstimateDocument document,SqlWriteFeedPage page,
        IReadOnlySet<string> kinds,IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? native,
        CancellationToken token)
    {
        if(source.Summary is not {} summary || source.Readback.Writes is not [(var adapter,var receipt)] || native is null)return null;
        var writer=adapter as SqlProcurementFieldCommand;
        var named=adapter as SqlMaterialSupplierCreateCommand;
        if(writer is not {IsOwnedSummarySupplier:true} && named is not {IsOwnedSummaryReassignment:true})return null;
        var intent=writer?.Intent??named!.Intent;
        var ids=(writer?.PositionIds??named!.SummaryReassignmentPositionIds).ToHashSet();
        bool generated=named is not null;
        if((writer?.FixtureNonce??named?.FixtureNonce)!=nonce ||
            !ExactSummaryProcurementReceipt(source,terminal,page,kinds,intent,receipt,generated) ||
            receipt.Changes.Any(c=>generated ? c.Target.Entity!=SqlWriteEntity.Position || c.Target.Field!="material_supplier_reassignment" || !ids.Contains(c.Target.Id) :
                c.Target.Entity!=SqlWriteEntity.Procurement || c.Target.Field is not ("supplier_id" or "source") ||
                c.Target.Field=="source" && !c.Before.Equals(c.After)) ||
            ExactSummaryPlanningOwner(conn,nonce,source,terminal,document) is not {} owner ||
            !SqlLinkedFinancialGraph.Same(source.Parent.Original.Graph,terminal.Original.Graph))return null;
        var old=summary.Original;
        if(old.Suppliers is not {} originalSuppliers)return null;
        if(ids.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions || native.Count!=ids.Count || receipt.Changes.Count!=(generated?1:2)*ids.Count)return null;
        var (baseline,cache)=SummaryAckBasis(summary,token);
        if(SqlServerCostSummary.SelectUniqueSummaryRows(baseline,ids,token) is not {} rows)return null;
        // The global numeric-role split still needs every purchased id. Check
        // the complete identity gate in that same pass rather than scanning twice.
        var purchased=new HashSet<long>();
        foreach(var row in old.Data.Rows)
        {
            token.ThrowIfCancellationRequested();
            if(!row.ProcurementIdentityKnown)return null;
            if(row.NativeProcurementId is >0)purchased.Add(row.Id);
        }
        var suppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(originalSuppliers);
        var procurements=new Dictionary<long,long>();var seen=new HashSet<long>();
        foreach(var (before,after) in native)
        {
            token.ThrowIfCancellationRequested();var id=before.PositionId;
            if(!ids.Contains(id) || !seen.Add(id) || !procurements.TryAdd(before.ProcurementId,id) ||
                !originalSuppliers.TryGetValue(id,out var witness) ||
                !witness.Matches(before,terminal.Cursor.ProtocolEpoch,owner.ContractId,id) || !before.SameOwnership(after) ||
                !rows.TryGetValue(id,out var row) ||
                !SummaryProcurementRowMatches(row,witness) ||
                after.Companion?.Value is not string sourceName || after.Value.Value is not (null or long))return null;
            var next=witness with {SupplierId=(long?)after.Value.Value,SupplierName=after.SupplierName,Source=sourceName};
            if(!next.Matches(after,terminal.Cursor.ProtocolEpoch,owner.ContractId,id))return null;
            suppliers[id]=next;
        }
        // The complete old positive witness dictionary was admitted by this
        // same opening; a newly chosen long name cannot overrun its budget.
        var budget=new SqlFeedProjectionBudget();var count=0;
        foreach(var witness in suppliers.Values.Where(w=>!w.IsProcurementAbsent))
        {
            token.ThrowIfCancellationRequested();
            if(++count>EstimateDragPlan.MaxPositions)return null;
            foreach(var text in new[]{witness.PositionName,witness.Unit,witness.SupplierName,witness.Source,witness.Form})
                if(text is not null)budget.Charge(text.Length);
        }
        var observed=SqlServerCostSummary.ReadFinancialRootRows(conn,tx,SqlNoteFeedView.ForFinancialRows(owner.ContractId,ids,procurements),
            ids,token,roundClientRows:old.Data.RoundClientRows,existingProcurementLeaves:true);
        // The supplier route already verified every native retained fact in
        // its receipt reader. The addressed row must prove the same exact
        // fact and all other operands again, in this very Snapshot.
        if(observed.Any(r=>!suppliers.TryGetValue(r.Id,out var w) || !SummaryProcurementRowMatches(r,w)))return null;
        if(SqlServerCostSummary.TryPatchPlanningRows(baseline,ids.ToDictionary(id=>id,_=>SqlPositionFeedFields.Supplier),observed,out _,token) is not {} projected)return null;
        // Existing procurement identity and fact did not change. Plain
        // eligibility (NoProcurement) and purchase-plan selection are fixed.
        // Supplier grouping has a GLOBAL budget: recompute both complete
        // selections. Reuse an exact complete old native work cohort only
        // when both ordered selections and every operand stay current; else
        // retain the full bounded reader, including changed global priority.
        var prior=SqlServerCostSummary.SummarySupplierWorkTargets(baseline,originalSuppliers,document.ContractId,false,kinds);
        var nextTargets=SqlServerCostSummary.SummarySupplierWorkTargets(projected,suppliers,document.ContractId,false,kinds);
        var oldTargets=prior.Keys.Concat(prior.FactKeys).Select(x=>x.PositionId).ToHashSet();
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        var retainedWork=new Dictionary<(long,string),SqlScopedNumericCell>();
        if(old.Numbers is {} oldNumbers)
            foreach(var (key,cell) in oldNumbers.Numbers)
            {
                if(purchased.Contains(key.Id))
                {
                    if(key.Field is not ("work_cost" or "work_sell"))return null;
                    if(oldTargets.Contains(key.Id))retainedWork.Add(key,cell);
                    continue;
                }
                numbers.Add(key,cell);
            }
        if(SqlServerCostSummary.CanRetainSummarySupplierWorkPairs(baseline,projected,originalSuppliers,suppliers,
            prior,nextTargets,retainedWork,owner,token))
        {
            foreach(var pair in retainedWork)numbers.Add(pair.Key,pair.Value);
        }
        else if(!AppendExactRegroupedSummaryWork(conn,tx,projected,suppliers,owner,terminal.Cursor,nextTargets,numbers,token))return null;
        CarryUnchangedIndependentSummaryWork(old,projected,suppliers,owner,numbers,token);
        if(kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind))
            AppendIndependentSummaryWorkNumbers(conn,tx,projected,false,"kp",numbers,document.ContractId,terminal.Cursor.ProtocolEpoch,token);
        ScopedCells? nativeNumbers=old.Numbers is {} map?map with {Numbers=numbers}: numbers.Count!=0?
            new(new Dictionary<long,SqlNoteWriteBaseline>(),numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>()):null;
        var financial=source.Tab with {Cursor=terminal.Cursor,Original=source.Tab.Original with {Graph=terminal.Original.Graph}};
        var numbered=old.NumberedPlan is {} plan?AdvanceOrdinarySummaryPlanRole(plan,source.Tab,terminal):null;
        if(old.NumberedPlan is not null && numbered is null)return null;
        // Same native plan/qty/work-sell/transfer/terms. No new writer role.
        var snapshot=old with {Data=projected,Numbers=nativeNumbers,Suppliers=suppliers,Financial=financial,NumberedPlan=numbered,
            OrdinarySales=CarrySummaryPlanningSales(old,projected,source.Tab.Cursor,terminal.Cursor,token)};
        var prepared=PrepareSummaryProjection(projected,summary.Options,token,cache,confirmedSupplierSource:old.Data);
        return new(source,terminal,Summary:snapshot,SummaryProjection:prepared);
    }

    private static bool AppendExactRegroupedSummaryWork(SqlConnection conn,SqlTransaction tx,CostSummaryData projected,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> suppliers,SqlSectionIdentity owner,SqlWriteFeedCursor cursor,
        ((long ContractId,long PositionId)[] Keys,(long ContractId,long PositionId)[] FactKeys) nextTargets,
        Dictionary<(long,string),SqlScopedNumericCell> numbers,CancellationToken token)
    {
        var supplierWork=ReadSummarySupplierWorkOpening(conn,tx,nextTargets.Keys,nextTargets.FactKeys,token);
        var expected=nextTargets.Keys.Concat(nextTargets.FactKeys).Select(x=>x.PositionId).ToHashSet();
        if(!SqlServerCostSummary.CompleteSummarySupplierWorkPairs(expected,supplierWork.Select(c=>(c.PositionId,c.Field))))return false;
        foreach(var cell in supplierWork)
        {
            if(!expected.Contains(cell.PositionId) || !suppliers.TryGetValue(cell.PositionId,out var w) ||
                !CostRowPreview.TryGetUniqueById(projected.Rows,cell.PositionId,SqlServerCostSummary.PreviewRowId,out var row,token) ||
                !SqlServerCostSummary.MatchesSummarySupplierWorkCell(row,w,owner,cell.Identity,cell.Field,cell.Price))return false;
        }
        SqlServerCostSummary.AppendSupplierWorkNumbers(numbers,supplierWork,owner.ContractId,cursor.ProtocolEpoch,token);
        return true;
    }

    // Supplier/fact transitions do not revoke an untouched root's work-only
    // price original. Reuse complete native pairs only on the exact retained
    // witness and raw operands; touched roots still take the missing-pair read.
    private static void CarryUnchangedIndependentSummaryWork(OwnedSummarySnapshot old,CostSummaryData projected,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> suppliers,SqlSectionIdentity owner,
        Dictionary<(long,string),SqlScopedNumericCell> numbers,CancellationToken token)
    {
        if(old.Numbers is not {} previous || old.Suppliers is not {} witnesses)return;
        foreach(var row in projected.Rows)
        {
            token.ThrowIfCancellationRequested();
            if(row.Kids || row.NativeProcurementId is not >0 ||
                numbers.ContainsKey((row.Id,"work_cost")) || numbers.ContainsKey((row.Id,"work_sell")) ||
                !witnesses.TryGetValue(row.Id,out var prior) || !suppliers.TryGetValue(row.Id,out var witness) ||
                !ReferenceEquals(prior,witness) || !witness.MatchesPublishedRow(row) ||
                !previous.Numbers.TryGetValue((row.Id,"work_cost"),out var cost) ||
                !previous.Numbers.TryGetValue((row.Id,"work_sell"),out var sell) ||
                cost.Field!=SqlPositionNumericField.WorkCost || sell.Field!=SqlPositionNumericField.WorkSell ||
                cost.FormulaEvidence.Value is not null || sell.FormulaEvidence.Value is not null ||
                !SqlServerCostSummary.MatchesSummarySupplierWorkCell(row,witness,owner,cost.Identity,cost.Field,cost.Value) ||
                !SqlServerCostSummary.MatchesSummarySupplierWorkCell(row,witness,owner,sell.Identity,sell.Field,sell.Value))continue;
            numbers.Add((row.Id,"work_cost"),cost);
            numbers.Add((row.Id,"work_sell"),sell);
        }
    }

    private static bool SummaryProcurementRowMatches(CostSummaryRow row,SqlServerCostSummary.SummarySupplierWitness witness)=>
        witness.MatchesPublishedRow(row);

    private static AddressedCostReadback? PrepareConfirmedSummaryCreationRead(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,ScopedFinancialBasis terminal,EstimateDocument document,SqlWriteFeedPage page,
        IReadOnlySet<string> kinds,SqlMaterialSupplierCreateCommand.CreationReadback? native,CancellationToken token)
    {
        if(source.Summary is not {} summary || source.Readback.Writes is not [(SqlMaterialSupplierCreateCommand {IsOwnedSummaryCreation:true} writer,var receipt)] ||
            native is null || native.Created.Count==0 || writer.FixtureNonce!=nonce ||
            !ExactSummaryProcurementReceipt(source,terminal,page,kinds,writer.Intent,receipt,generated:true) ||
            receipt.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position || c.Target.Field is not ("material_supplier_creation" or "material_supplier_reassignment")) ||
            ExactSummaryPlanningOwner(conn,nonce,source,terminal,document,rebuildRoles:true) is not {} owner ||
            !SqlLinkedFinancialGraph.Same(source.Parent.Original.Graph,terminal.Original.Graph))return null;
        var old=summary.Original;
        if(old.Suppliers is not {} originalSuppliers || old.Data.Rows.Count>SqlFeedSnapshot.MaxLargeRows ||
            old.Data.Rows.Any(r=>!r.ProcurementIdentityKnown || !r.Work && r.NativeProcurementId.HasValue && !originalSuppliers.ContainsKey(r.Id)))return null;
        var suppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(originalSuppliers);
        var transitions=new Dictionary<long,(long? Before,long? After)>();var ids=new HashSet<long>();
        var proc=new Dictionary<long,long>();var epoch=terminal.Cursor.ProtocolEpoch;
        foreach(var (absence,catalog,proof) in native.Created)
        {
            token.ThrowIfCancellationRequested();var id=absence.PositionId;
            if(!ids.Add(id) || absence.ContractId!=owner.ContractId || absence.ObjectId!=owner.ObjectId || absence.ProtocolEpoch!=epoch ||
                absence.ParentId is not null || absence.Locked || !originalSuppliers.TryGetValue(id,out var witness) ||
                !CostRowPreview.TryGetUniqueById(old.Data.Rows,id,SqlServerCostSummary.PreviewRowId,out var row,token) ||
                !SummaryProcurementRowMatches(row,witness))return null;
            var absent=new SqlServerCostSummary.SummarySupplierWitness(0,null,"",null,absence.SystemId,absence.ObjectId,
                absence.Name,absence.Unit,absence.OrdinaryRootForm,catalog);
            var present=absent with {ProcurementId=proof.Id,SupplierId=proof.Supplier.Id,SupplierName=proof.Supplier.Name,Source="buy"};
            if(witness!=(native.Delete?present:absent))return null;
            transitions.Add(id,native.Delete?(proof.Id,(long?)null):((long?)null,proof.Id));
            suppliers[id]=native.Delete?absent:present;
            if(!native.Delete && !proc.TryAdd(proof.Id,id))return null;
        }
        var facts=native.ExistingFacts?.ToDictionary(f=>f.PositionId);
        if(facts is not null && facts.Count!=native.Existing.Count)return null;
        foreach(var (before,after) in native.Existing)
        {
            token.ThrowIfCancellationRequested();var id=before.PositionId;
            if(!ids.Add(id) || !proc.TryAdd(before.ProcurementId,id) || !originalSuppliers.TryGetValue(id,out var witness) ||
                !witness.Matches(before,epoch,owner.ContractId,id) || !before.SameOwnership(after) ||
                !CostRowPreview.TryGetUniqueById(old.Data.Rows,id,SqlServerCostSummary.PreviewRowId,out var row,token) || !SummaryProcurementRowMatches(row,witness) ||
                (facts is null ? witness.NativeInvoiceFact is not null : !facts.TryGetValue(id,out var fact) || fact.ProcurementId!=before.ProcurementId ||
                    !SqlWriteValue.From(witness.NativeInvoiceFact).MatchesNative(fact.Value)) ||
                after.Companion?.Value is not string sourceName || after.Value.Value is not (null or long))return null;
            var next=witness with {SupplierId=(long?)after.Value.Value,SupplierName=after.SupplierName,Source=sourceName};
            if(!next.Matches(after,epoch,owner.ContractId,id))return null;
            suppliers[id]=next;
        }
        if(ids.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions || receipt.Changes.Count!=ids.Count ||
            !ids.SetEquals(receipt.Changes.Select(c=>c.Target.Id)))return null;
        var budget=new SqlFeedProjectionBudget();var count=0;
        foreach(var witness in suppliers.Values.Where(w=>!w.IsProcurementAbsent))
        {
            token.ThrowIfCancellationRequested();if(++count>EstimateDragPlan.MaxPositions)return null;
            foreach(var text in new[]{witness.PositionName,witness.Unit,witness.SupplierName,witness.Source,witness.Form})if(text is not null)budget.Charge(text.Length);
        }
        var probe=new SqlServerCostSummary.PlainProbeExclusions();
        var observed=SqlServerCostSummary.ReadFinancialRootRows(conn,tx,SqlNoteFeedView.ForFinancialRows(owner.ContractId,ids,proc),ids,
            token,roundClientRows:old.Data.RoundClientRows,saleProbe:probe);
        if(observed.Any(r=>!suppliers.TryGetValue(r.Id,out var w) || !SummaryProcurementRowMatches(r,w)))return null;
        if(SqlServerCostSummary.TryPatchPlanningRows(old.Data,ids.ToDictionary(id=>id,_=>SqlPositionFeedFields.Supplier),observed,
            out _,token,procurementTransitions:transitions) is not {} projected)return null;
        var cursor=terminal.Cursor;var contract=document.ContractId;
        if(RebuildSummaryProcurementRoles(conn,tx,nonce,source,terminal,document,projected,suppliers,owner,kinds,token) is not
            {Financial:{} financial} rebuilt)return null;
        var fresh=SqlServerCostSummary.CaptureOrdinarySales(conn,tx,contract,nonce,cursor,projected,old.Rules,probe,financial.Original,token);
        if(native.Delete && !old.Rules.Has(owner.Form,"vat_top") && projected.RowRounding is {Explicit:false} &&
            SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesOwner(financial.Original))
            foreach(var row in observed.Where(r=>r.NativeProcurementId is null))
                if(probe.TrySaleRoot(conn,tx,contract,row.Id,out var raw) && raw.TryLiteralSale(out var qty,out var price) &&
                    SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesRow(financial.Original.Graph,row.SystemId,row.Id,qty,price) &&
                    OrdinarySaleEvidence.Capture(contract,row.SystemId,row.Id,false,qty,price) is not null &&
                    fresh?.For(projected,cursor,row) is null)return null;
        // A newly restored literal/procurement-absent row can acquire raw
        // cents only through the exact current ordinary opening owner.
        if(fresh is not null)return null;
        var sales=CarrySummaryPlanningSales(old,projected,source.Tab.Cursor,cursor,token,ids);
        var snapshot=rebuilt with {OrdinarySales=sales};
        var prepared=PrepareSummaryProjection(projected,summary.Options,token,summary.Cache);
        return new(source,terminal,Summary:snapshot,SummaryProjection:prepared);
    }

    // A native procurement presence or NULL/fact role transition can change
    // eligibility anywhere the bounded global grouping budget applies. Both
    // receipt families use the exact same current opening role selection.
    private static OwnedSummarySnapshot? RebuildSummaryProcurementRoles(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,ScopedFinancialBasis terminal,EstimateDocument document,CostSummaryData projected,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> suppliers,SqlSectionIdentity owner,
        IReadOnlySet<string> kinds,CancellationToken token)
    {
        if(source.Summary is not {} summary || projected.Rows.Count>SqlFeedSnapshot.MaxLargeRows ||
            projected.Rows.Any(r=>!r.ProcurementIdentityKnown || !r.Work && r.NativeProcurementId.HasValue && !suppliers.ContainsKey(r.Id)))
            return null;
        var old=summary.Original;var cursor=terminal.Cursor;var contract=document.ContractId;var epoch=cursor.ProtocolEpoch;
        // A changed procurement role can change a grouped material original.
        // Let the exact full Summary opening rebuild that native selection.
        if(old.Numbers?.Numbers.Values.Any(c=>c.GroupMaterialPriceOnly)==true)return null;
        var exclusions=new SqlServerCostSummary.PlainProbeExclusions();
        var candidates=projected.Rows.Where(r=>!r.Fact && !r.Kids).Select(r=>SqlServerCostSummary.PlainProbeExclusions.ObserveCandidate(r,exclusions)).ToArray();
        var numbers=kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)?ReadScopedSummaryNumbers(conn,tx,nonce,contract,candidates,false,epoch,
            token,exclusions,"kp",[],null,0,out _):null;
        if(kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) && candidates.Length!=0 && numbers is null)return null;
        var targets=SqlServerCostSummary.SummarySupplierWorkTargets(projected,suppliers,contract,false,kinds);
        if(targets.Keys.Length!=0 || targets.FactKeys.Length!=0)
        {
            numbers??=new();
            if(old.Suppliers is {} oldSuppliers && old.Numbers is {} oldCells &&
                SqlServerCostSummary.TryAppendUnchangedSupplierWork(old.Data,projected,oldSuppliers,suppliers,
                    oldCells.Numbers,owner,kinds,targets,numbers,token))
                StartupTrace.Mark("summary_presence_ack_supplier_work_reused");
            else if(!AppendExactRegroupedSummaryWork(conn,tx,projected,suppliers,owner,cursor,targets,numbers,token))return null;
        }
        if(numbers is not null)
        {
            CarryUnchangedIndependentSummaryWork(old,projected,suppliers,owner,numbers,token);
            AppendIndependentSummaryWorkNumbers(conn,tx,projected,false,"kp",numbers,contract,epoch,token);
        }
        ScopedCells? cells=numbers is null?null:new(new Dictionary<long,SqlNoteWriteBaseline>(),numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>());
        var financial=source.Tab with {Cursor=cursor,Original=source.Tab.Original with {Graph=terminal.Original.Graph},FinancialRoots=null};
        var planCandidates=SummaryPlanCandidates(projected,cells,false,"kp",cursor,kinds);
        var plans=ReadScopedSummaryPlans(conn,tx,planCandidates,financial,null,cursor,token);
        if(planCandidates.Length is >0 and <=SqlPurchasePriceKeyCommand.MaxOwnedPositions && plans is null && old.Plans is not null)return null;
        financial=WithFinancialRootSeries(financial,plans,token)!;
        var numbered=old.NumberedPlan is {} plan?AdvanceOrdinarySummaryPlanRole(plan,source.Tab,terminal):null;
        if(old.NumberedPlan is not null && numbered is null)return null;
        return old with {Data=projected,Numbers=cells,Suppliers=suppliers,Financial=financial,Plans=plans,NumberedPlan=numbered};
    }

    // A procurement creation can revoke raw sale eligibility. If the sparse
    // reader declined, never carry its old labels to the resumed editor. Read
    // the canonical Summary ONCE in the parent's already proven mixed Snapshot.
    private static AddressedCostReadback? ReadParkedMixedSummary(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,ScopedFinancialBasis parent,EstimateDocument document,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        SqlWriteFeedPage page,SqlMaterialSupplierCreateCommand.CreationReadback? native,long[] members,bool ordinaryHint,CancellationToken token)
    {
        if(source.Summary is not {} seed || source.Readback.Writes is not [(SqlMaterialSupplierCreateCommand {IsSummaryMixed:true} writer,var receipt)] ||
            native is not {Delete:false,Created.Count:>0,Existing.Count:>0,ExistingFacts:not null} || !ReferenceEquals(native.VerifiedReceipt,receipt) ||
            !ReferenceEquals(checkpoint.Cursor,parent.Cursor) || !ExactSummaryProcurementReceipt(source,parent,page,checkpoint.EnabledKinds,
                writer.Intent,receipt,generated:true) || members.Length!=receipt.Changes.Count ||
            !members.ToHashSet().SetEquals(receipt.Changes.Select(c=>c.Target.Id)))return null;
        var snapshot=ReadScopedSummarySnapshot(conn,tx,nonce,document.ContractId,false,checkpoint,token,ordinaryHint:ordinaryHint);
        if(snapshot.Financial?.Original.Identity!=parent.Original.Identity || snapshot.Data.DocumentTotals!=document.Totals ||
            snapshot.Suppliers is not {} suppliers ||
            native.Created.Any(c=>!suppliers.TryGetValue(c.Absence.PositionId,out var w) || w.ProcurementId!=c.Proof.Id ||
                w.SupplierId!=c.Proof.Supplier.Id || w.SupplierName!=c.Proof.Supplier.Name) ||
            native.Existing.Any(e=>!suppliers.TryGetValue(e.After.PositionId,out var w) ||
                !w.Matches(e.After,parent.Cursor.ProtocolEpoch,document.ContractId,e.After.PositionId)) ||
            native.ExistingFacts.Any(f=>!suppliers.TryGetValue(f.PositionId,out var w) || w.ProcurementId!=f.ProcurementId ||
                !SqlWriteValue.From(w.NativeInvoiceFact).MatchesNative(f.Value)))return null;
        var raw=snapshot.OrdinarySales is {} sales ? new SummaryRawProjection(snapshot.Data,snapshot.Data,parent.Cursor,sales.Publication):null;
        var prepared=PrepareSummaryProjection(snapshot.Data,seed.Options,token,seed.Cache,rawSales:raw);
        return new(source,parent,Summary:snapshot,SummaryProjection:prepared);
    }

    // A group label and a supplier assignment are two separate user actions. Park
    // raw text, never a prepared label command. WPF and SQL can then use their
    // normal editor-free publication path; only a deliberate later Enter writes.
    private sealed record MixedSummaryDraft(ScopedSummaryInlineEdit Edit, TextBox OriginalEditor,
        string Text, int Start, int Length, Guid Session, object? Items)
    {
        internal SqlWritePreparedCommand? Command;
        internal (CostSummaryData Data, SqlWriteFeedCursor Cursor, SqlWriteReceipt Receipt)? Terminal;
        internal bool Suspended, LookupStarted, Interrupted, Reopening;
    }
    private MixedSummaryDraft? _mixedSummaryDraft;

    private MixedSummaryDraft? CaptureMixedSummaryDraft(SummaryRow hit, long[] members)
    {
        if (_mixedSummaryDraft is not null || !SummarySupplierSelectionDocument || !ScopedSummaryUnfiltered ||
            _scopedSummaryInlineEdit is not { IsComplexGroup: true, Mode: "same", GroupIdentitySort: "kp",
                Field: "name" or "unit", CostTabIdentity: not null } edit ||
            !ReferenceEquals(hit, edit.Row) || !edit.MemberIds.AsSpan().SequenceEqual(members) ||
            !ReferenceEquals(hit, SummaryGrid.CurrentCell.Item) || !ReferenceEquals(edit.Column, SummaryGrid.CurrentCell.Column) ||
            !SummaryGroupEditorCurrent(edit) || GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(SummaryGrid)) is not {} box)
            return null;
        return new(edit,box,box.Text,box.SelectionStart,box.SelectionLength,_scopedSession,SummaryGrid.ItemsSource);
    }

    private bool MixedDraftCellCurrent(MixedSummaryDraft draft) => !_detached && IsLoaded && SummaryGrid.IsVisible &&
        draft.Session == _scopedSession && draft.Edit.Nonce == _scopedReadNonce && draft.Edit.Connection == _sqlConnectionString &&
        draft.Edit.Contract == _contractId && _visibleEstimateMode == "summary" && _summaryMode == "same" &&
        _summarySort == draft.Edit.GroupIdentitySort && draft.Edit.TransportFilterVersion == _summaryTransportFilterVersion &&
        draft.Edit.Visit == _summaryFeedVisit && draft.Edit.LoadVersion == _summaryLoadVersion && ScopedSummaryUnfiltered &&
        ReferenceEquals(SummaryGrid.ItemsSource,draft.Items) && ReferenceEquals(SummaryGrid.CurrentCell.Item,draft.Edit.Row) &&
        ReferenceEquals(SummaryGrid.CurrentCell.Column,draft.Edit.Column) && draft.Edit.MemberIds.AsSpan().SequenceEqual(draft.Edit.Row.MemberIds);

    private bool MixedDraftStillEditing(MixedSummaryDraft draft) => MixedDraftCellCurrent(draft) &&
        ReferenceEquals(_scopedSummaryInlineEdit,draft.Edit) && SummaryGroupEditorCurrent(draft.Edit) &&
        ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(SummaryGrid)),draft.OriginalEditor) &&
        draft.OriginalEditor.Text == draft.Text && draft.OriginalEditor.SelectionStart == draft.Start &&
        draft.OriginalEditor.SelectionLength == draft.Length;

    private void ObserveMixedSummaryPublication(AddressedCostReadback read)
    {
        if (_mixedSummaryDraft is { Suspended: true, Interrupted: false, Command: {} command } draft &&
            command.Adapter is SqlMaterialSupplierCreateCommand { IsSummaryMixed: true } &&
            read.Summary is {} summary && read.Source.Readback.Writes is [(var adapter,var receipt)] &&
            ReferenceEquals(adapter,command.Adapter) && ReferenceEquals(read.Source.Summary?.Original.Data,draft.Edit.Data) &&
            ReferenceEquals(read.Source.Parent.Cursor,draft.Edit.Owner) && read.Source.Session == draft.Session &&
            receipt.OperationId == command.Intent.OperationId && ReferenceEquals(summary.Data,_costSummaryData) &&
            ReferenceEquals(read.Parent.Cursor,_scopedSummaryCursor))
            draft.Terminal=(summary.Data,read.Parent.Cursor,receipt);
    }

    private void FinishMixedSummaryDraft(MixedSummaryDraft draft)
    {
        try
        {
            if (!ReferenceEquals(draft,_mixedSummaryDraft)) return;
            if (MixedDraftStillEditing(draft)) { draft.Suspended=false; return; } // Cancellation was refused, raw is still live.
            var edit=draft.Edit;
            bool Current() => !draft.Interrupted && MixedDraftCellCurrent(draft) && SummaryGrid.IsKeyboardFocusWithin &&
                _estimate is {} document && ScopedSummaryInputReady(document) &&
                ContextMenuTarget.MenuScopeCurrent(SummaryGrid,[edit.Row],edit.Row) &&
                (draft.LookupStarted ? draft.Terminal is {} accepted && draft.Command is {} writer &&
                    ReferenceEquals(accepted.Cursor,_scopedCursor) && ReferenceEquals(accepted.Cursor,_scopedSummaryCursor) &&
                    ReferenceEquals(accepted.Data,_costSummaryData) && _scopedUndo.Count != 0 &&
                    ReferenceEquals(_scopedUndo[^1].Command,writer) && ReferenceEquals(_scopedUndo[^1].Result.Receipt,accepted.Receipt)
                : SummaryGroupEditorCurrent(edit));
            if (!Current() || HasGridEdit(SummaryGrid) || _scopedSummaryInlineEdit is not null ||
                SummaryGroupIdentity(edit.Row,edit.Field) is not {} native || edit.CostTabIdentity is not {} original ||
                native.Owner!=original.Owner || edit.MemberIds.Any(id=>native.Rows[id]!=original.Rows[id]) ||
                edit.OriginalText!=SummaryInlineText(edit.Row,edit.Field)) return;
            draft.Reopening=true;
            if (!SummaryGrid.BeginEdit() || _scopedSummaryInlineEdit is not {} fresh || !Current() ||
                !ReferenceEquals(fresh.Row,edit.Row) || !ReferenceEquals(fresh.Column,edit.Column) ||
                !ReferenceEquals(fresh.CostTabIdentity,native) || !SummaryGroupEditorCurrent(fresh) ||
                GridEditInteraction.EditingCellContent(SummaryGrid) is not {} content) return;
            if (content is ContentPresenter presenter) presenter.ApplyTemplate();
            if (GridEditInteraction.FindTextEditor(content) is not {} box) return;
            bool OwnsBox() => Current() && ReferenceEquals(fresh,_scopedSummaryInlineEdit) &&
                ReferenceEquals(content,GridEditInteraction.EditingCellContent(SummaryGrid)) &&
                ReferenceEquals(box,GridEditInteraction.FindTextEditor(content));
            if (!OwnsBox() || !box.Focus() || !OwnsBox()) return;
            box.SetCurrentValue(TextBox.TextProperty,draft.Text);
            if (!OwnsBox() || box.Text!=draft.Text) return;
            box.Select(draft.Start,draft.Length);
            if (OwnsBox() && box.Text==draft.Text && box.SelectionStart==draft.Start && box.SelectionLength==draft.Length)
            { draft.Suspended=false; return; }
        }
        catch (InvalidOperationException ex) { System.Diagnostics.Trace.WriteLine(ex); }
        finally
        {
            if (ReferenceEquals(draft,_mixedSummaryDraft)) _mixedSummaryDraft=null;
            var edit=draft.Edit;
            if (draft.Suspended && !CostEditorUnchanged(edit.NativeLiteral,edit.OriginalText,draft.Text) &&
                PreserveComplexCostDraft(edit.MemberIds,edit.Field,draft.Text,edit.RecoveryLabel,edit.RecoveredDraft,
                    text=>edit.RecoveredDraft=text,"Исходный редактор после выбора поставщика не подтверждён. Правка не отправлена.") &&
                !_detached && _saveError is null)
                SetStatus("Ввод не отправлен. Исходный текст сохранён в «Несохранённых правках».",true);
        }
    }

    // WPF's row transaction can outlive CellEditEnding. Remember only the row
    // whose exact positions were submitted; an idle retry must not commit a
    // row belonging to a later editor, visit, or selected document.
    private Action? CaptureScopedSummaryAckIdleRow(EstimateDocument document,
        SqlWriteFeedCursor cursor, IReadOnlyList<long>? positions)
    {
        if (_visibleEstimateMode != "summary" || positions is not { Count: > 0 } ||
            SummaryGrid is not { IsLoaded: true, IsVisible: true } grid ||
            grid.Items is not IEditableCollectionView
                { IsEditingItem: true, IsAddingNew: false, CurrentEditItem: SummaryRow row } ||
            !positions.SequenceEqual(row.MemberIds) ||
            _scopedSummaryCursor is not { IsPartial: false } summary ||
            _costSummaryData is not { } data)
            return null;

        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var session = _scopedSession;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        return CaptureCostGridIdleRow(grid, row, () => !_detached && IsLoaded && _visibleEstimateMode == "summary" &&
            grid.IsLoaded && grid.IsVisible && ReferenceEquals(grid, SummaryGrid) &&
            session == _scopedSession && nonce == _scopedReadNonce && connection == _sqlConnectionString &&
            visit == _summaryFeedVisit && load == _summaryLoadVersion &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(summary, _scopedSummaryCursor) && ReferenceEquals(data, _costSummaryData));
    }

    private Action? CaptureCostGridIdleRow(DataGrid grid, object row, Func<bool> ownerCurrent)
    {
        if (grid.Items is not IEditableCollectionView { IsEditingItem: true, IsAddingNew: false } items ||
            !ReferenceEquals(items.CurrentEditItem, row)) return null;
        var source = grid.ItemsSource; var cell = grid.CurrentCell;
        bool SameOwner() => ownerCurrent() && ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.Items, items) &&
            grid.CurrentCell.Equals(cell) && _saveAwaitingReadback && !_serverConflict &&
            _saveError is null && _scopedUnresolved is null && !_scopedWritePending &&
            Volatile.Read(ref _pendingWrites) == 0 && ScopedQueuePending == 0 &&
            !_refreshing && _reloadCancellation is null;
        return () =>
        {
            bool OwnsIdleRow() => SameOwner() &&
                (!items.IsEditingItem || ReferenceEquals(items.CurrentEditItem, row)) &&
                GridEditInteraction.EditingCellContent(grid) is null;
            // Another Loaded callback may already have completed this row.
            if (!items.IsEditingItem || !OwnsIdleRow()) return;
            try { GridEditInteraction.FinishIdleRowEdit(grid, OwnsIdleRow); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        };
    }
}
