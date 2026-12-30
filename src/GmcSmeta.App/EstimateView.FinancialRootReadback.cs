using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One typed shell confirmation per exact price burst. The certificate is
    // consumed only by the complete native read; never part of the edit FIFO.
    private abstract record IndependentShellReceipt(SqlFinancialGraphOriginal Opening,
        SqlWriteFeedCursor Floor,SqlWriteFeedCursor Published,Guid EstimateSession,Guid ShellSession,
        SqlWriteIntent Intent,SqlWriteExecutionResult Result,long OtherObject)
    {
        internal bool Matches(SqlWriteNotification notification) =>
            notification.OperationId==Intent.OperationId && notification.ClientSessionId==ShellSession &&
            notification.ProtocolEpoch==Intent.ProtocolEpoch && notification.RequestFingerprint==Intent.RequestFingerprint &&
            notification.CommitVersion>Floor.Version && notification.CommitVersion<=Published.Version &&
            Result.Receipt!.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).SequenceEqual(notification.Targets);
        internal abstract bool VerifyNative(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,CancellationToken token);
    }

    private sealed record IndependentTrashReceipt(SqlFinancialGraphOriginal Opening,
        SqlWriteFeedCursor Floor,SqlWriteFeedCursor Published,Guid EstimateSession,Guid ShellSession,
        TrashCommand Command,SqlWriteExecutionResult Result,long Entry)
        : IndependentShellReceipt(Opening,Floor,Published,EstimateSession,ShellSession,Command.Intent,Result,Command.Basis.ObjectId)
    {
        internal override bool VerifyNative(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,CancellationToken token) =>
            Command.ReadConfirmedEntry(conn,tx,ShellSession,Result,cursor,token)==Entry;
    }

    private sealed record IndependentCopyReceipt(SqlFinancialGraphOriginal Opening,
        SqlWriteFeedCursor Floor,SqlWriteFeedCursor Published,Guid EstimateSession,Guid ShellSession,
        SqlKpCopyCommand Command,SqlWriteExecutionResult Result,long Created)
        : IndependentShellReceipt(Opening,Floor,Published,EstimateSession,ShellSession,Command.Intent,Result,Command.IndependentReceiptBasis.ObjectId)
    {
        internal override bool VerifyNative(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,CancellationToken token) =>
            Command.ReadConfirmedTargetInSnapshot(conn,tx,ShellSession,Result,cursor,token)==Created;
    }

    private bool CanRetainIndependentShellReceipt(ScopedCellBurst burst) =>
        burst.FinancialRootBasis is {} basis &&
        burst.GroupLane is null && burst.CostTabOwner is null && burst.CompanyFirstMaterial is null &&
        _visibleEstimateMode=="estimate" && basis.Original.Identity is
            {Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null,Locked:false} identity &&
        identity.ContractId==_contractId && identity.ObjectId==_objectId && !basis.Original.Graph.HasOtherContract &&
        basis.Original.FixtureNonce==burst.Nonce && ReferenceEquals(basis.Cursor,burst.Cursor) &&
        burst.Accepted.Count>0 && burst.Accepted.All(i=>i.Field=="price" &&
            i.Command.Intent.ClientSessionId==_scopedSession && i.Command.Intent.AtomicGroupId is null &&
            i.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} command &&
            command.Original.Identity==identity && command.FixtureNonce==burst.Nonce);

    internal bool CanStartIndependentShellReceipt => _scopedCellBurst is {IndependentShellReceipt:null} burst &&
        CanRetainIndependentShellReceipt(burst);

    private bool CanBindIndependentReceipt(ScopedCellBurst burst,SqlWriteFeedCursor prepared,
        SqlWriteFeedCursor published,string nonce,Guid shellSession,SqlWriteIntent intent,SqlWriteExecutionResult result,long otherObject) =>
        burst.IndependentShellReceipt is null && CanRetainIndependentShellReceipt(burst) && !_detached && !_serverConflict && _scopedReadNonce==nonce &&
        burst.Nonce==nonce && otherObject>0 && otherObject!=_objectId &&
        shellSession!=_scopedSession && SqlWriteReceipt.IsConfirmed(shellSession,intent,result) &&
        intent.ProtocolEpoch==burst.Cursor.ProtocolEpoch && prepared.IsCompletedContinuationOf(burst.Cursor) &&
        published.IsCompletedContinuationOf(prepared) && published.Version>burst.Cursor.Version;

    internal bool TryRetainIndependentKpTrashReceipt(TrashCommand command,Guid shellSession,
        SqlWriteExecutionResult result,SqlWriteFeedCursor published,long entry)
    {
        if(_scopedCellBurst is not {} burst)return true;
        if(command.Kind!=TrashCommand.PopulatedFixtureKind || command.Basis.Id==_contractId || entry<=0 ||
            !CanBindIndependentReceipt(burst,command.Basis.Cursor,published,command.FixtureNonce,shellSession,
                command.Intent,result,command.Basis.ObjectId) ||
            result.Receipt is not {Changes:[var removed]} ||
            removed.Target!=new SqlWriteTarget(SqlWriteEntity.Contract,command.Basis.Id,"exists") ||
            !removed.Before.Equals(SqlWriteValue.From(true)) || !removed.After.Equals(SqlWriteValue.From(false)))return false;
        burst.IndependentShellReceipt=new IndependentTrashReceipt(burst.FinancialRootBasis!.Original,burst.Cursor,published,
            _scopedSession,shellSession,command,result,entry);
        return true;
    }

    internal bool TryRetainIndependentKpCopyReceipt(SqlKpCopyCommand command,Guid shellSession,
        SqlWriteExecutionResult result,SqlEmptyKpCreateCommand.PublishedResult published)
    {
        if(_scopedCellBurst is not {} burst)return true;
        var basis=command.IndependentReceiptBasis;
        if(!command.IsOrdinaryIndependentReceiptCopy || published.Superseded || published.Navigation is null ||
            published.Id<=0 || published.Id==_contractId || basis.SourceId==_contractId ||
            !CanBindIndependentReceipt(burst,basis.Cursor,published.Cursor,command.FixtureNonce,shellSession,
                command.Intent,result,basis.ObjectId) ||
            result.Receipt is not {Changes:[var copied]} ||
            copied.Target!=new SqlWriteTarget(SqlWriteEntity.Object,basis.ObjectId,"kp_copy") ||
            !copied.Before.Equals(SqlWriteValue.From(null)) || !copied.After.Equals(SqlWriteValue.From(command.Intent.OperationId.ToString("N"))))return false;
        burst.IndependentShellReceipt=new IndependentCopyReceipt(burst.FinancialRootBasis!.Original,burst.Cursor,published.Cursor,
            _scopedSession,shellSession,command,result,published.Id);
        return true;
    }

    // Every actual receipt remains in FIFO order. Only the derived native
    // display changes are folded by field (including exact zero-net edits).
    // The core verifier still proves the complete ordered command chain.
    private sealed record FinancialRootEffects(Dictionary<SqlWriteTarget,SqlWriteAppliedChange> Values,
        Dictionary<long,SqlWriteAppliedChange> FormulaMaps,
        Dictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> Last,
        HashSet<Guid> Operations);

    private static FinancialRootEffects? CaptureFinancialRootEffects(
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,Guid session,CancellationToken token)
    {
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty)return null;
        var values=new Dictionary<SqlWriteTarget,SqlWriteAppliedChange>();
        var formulas=new Dictionary<long,SqlWriteAppliedChange>();
        var last=new Dictionary<long,(SqlFinancialGraphCommand,SqlWriteReceipt)>();
        var operations=new HashSet<Guid>();
        foreach(var (command,receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(!command.IsAddressedFinancialRoot || command.OwnFinancialRootValue(receipt,session) is not {} delta ||
                delta.Target.Field is not ("price" or "purchase_price" or "qty" or "work_price" or "work_cost" or "work_sell") ||
                !operations.Add(receipt.OperationId) || !Fold(values,delta.Target,delta))return null;
            if(IsFinancialPlanningField(delta.Target.Field))
            {
                // Work planning is a physical scalar, never a fabricated formula-map change.
                if(receipt.Changes.Count!=1)return null;
            }
            else if(receipt.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,delta.Target.Id,"formulas")) is not {} map ||
                !Fold(formulas,delta.Target.Id,map))return null;
            last[delta.Target.Id]=(command,receipt);
        }
        return new(values,formulas,last,operations);

        static bool Fold<TKey>(Dictionary<TKey,SqlWriteAppliedChange> effects,TKey key,SqlWriteAppliedChange change) where TKey:notnull
        {
            if(effects.TryGetValue(key,out var prior))
            {
                if(prior.Target!=change.Target || !prior.After.Equals(change.Before))return false;
                effects[key]=new(change.Target,prior.Before,change.After);
            }
            else effects.Add(key,change);
            return true;
        }
    }

    private static bool IsFinancialPlanningField(string field)=>field is "work_cost" or "work_sell";

    private static SqlWriteValue? FinancialRootOperand(SqlMaterialMarkupOriginal operand,string field)=>field switch
    {
        "qty"=>operand.Quantity,"price"=>operand.Sale.Price,"purchase_price"=>operand.Plan.Price,
        "work_cost"=>operand.WorkCost,"work_sell"=>operand.WorkSell,"work_price"=>operand.WorkPrice,"formulas"=>operand.Plan.Formulas,_=>null
    };

    // The collector holds only the latest receipt for each target's first
    // native change (often the same raw-map witness). Require that exact
    // terminal dictionary, while retaining ALL accepted FIFO receipts.
    private static bool MatchesFinancialRootTerminalReceipts(
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> terminal)
    {
        if(writes.Count==0 || writes.Any(w=>w.Receipt.Changes.Count==0))return false;
        var expected=writes.Where(w=>w.Adapter is SqlFinancialGraphCommand).GroupBy(w=>w.Receipt.Changes[0].Target).ToDictionary(g=>g.Key,g=>g.Last());
        return expected.Count==terminal.Count && terminal.All(w=>w.Receipt.Changes.Count>0 &&
            expected.TryGetValue(w.Receipt.Changes[0].Target,out var held) &&
            ReferenceEquals(held.Adapter,w.Command) && ReferenceEquals(held.Receipt,w.Receipt));
    }

    // A native full refresh can retain own Undo while a different physical
    // root was also edited. This is acknowledgement only: the caller must
    // publish the COMPLETE authoritative Snapshot, never a partial overlay.
    private static IReadOnlySet<Guid>? ConfirmFinancialRootFullRead(SqlConnection conn,SqlTransaction tx,string nonce,
        ScopedFinancialBasis current,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        Guid session,CancellationToken token,SqlFinancialGraphOriginal? forwardBasis=null,
        IReadOnlyList<SqlWriteReceipt>? verifiedWindow=null,IReadOnlySet<long>? noteRoots=null,
        IReadOnlyList<SqlWriteReceipt>? materialNotes=null,SqlFinancialGraphOriginal? retainedWorkHistoryBasis=null,
        IReadOnlyList<SqlWriteReceipt>? colorReceipts=null,
        (SqlMaterialSupplierCreateCommand.CompanyFirstMaterial Supplier,SqlFinancialGraphCommand.FinancialRootSeries.Reservation Number,
            SqlFinancialGraphCommand Command)? ownedCompanyFirstMaterial=null,SqlEstimateIdentityOriginal? currentSupplierIdentity=null, IndependentShellReceipt? independentShellReceipt=null)
    {
        var receiptWindow=verifiedWindow??writes.Select(w=>w.Receipt).ToArray();
        if(ownedCompanyFirstMaterial is {} supplierPair && (currentSupplierIdentity is null || forwardBasis is null ||
            verifiedWindow is null || receiptWindow.Count!=2 || writes.Count!=1 ||
            !ReferenceEquals(writes[0].Command,supplierPair.Command) || !ReferenceEquals(writes[0].Receipt,receiptWindow[1]) ||
            supplierPair.Supplier.Prepared.Intent.ClientSessionId!=session || supplierPair.Supplier.Prepared.FixtureNonce!=nonce ||
            noteRoots is not null || materialNotes is not null || retainedWorkHistoryBasis is not null || colorReceipts is not null ||
            !supplierPair.Supplier.MatchesPair(supplierPair.Number,supplierPair.Command,receiptWindow)))return null;
        if(receiptWindow.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || writes.Count==0 && verifiedWindow is null || session==Guid.Empty ||
            current.Original.FixtureNonce!=nonce || current.Cursor.IsPartial ||
            !current.Cursor.IsCompletedContinuationOf(floor) ||
            page.Cursor.Version!=current.Cursor.Version || !page.Cursor.IsCompletedContinuationOf(current.Cursor) ||
            !page.HasValidContinuationFrom(floor) || page.MoreInWindow || page.HasSilentJournalEntries ||
            current.Cursor.ProtocolEpoch!=current.Original.Identity.ProtocolEpoch ||
            forwardBasis is not null && (forwardBasis.Identity!=current.Original.Identity ||
                forwardBasis.FixtureNonce!=nonce || writes.Count!=0 && !ReferenceEquals(writes[0].Command.Original.Graph,forwardBasis.Graph)))return null;
        var effects=writes.Count==0?new FinancialRootEffects(new(),new(),new(),new()):CaptureFinancialRootEffects(writes,session,token);
        if(effects is null)return null;
        var graph=forwardBasis?.Graph;
        foreach(var (command,_) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(command.Original.Identity!=current.Original.Identity || command.FixtureNonce!=nonce ||
                command.Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
                graph is not null && !ReferenceEquals(command.Original.Graph,graph))return null;
            graph=command.ExpectedGraph;
        }
        var values=effects.Values;var operations=receiptWindow.Select(w=>w.OperationId).ToHashSet();var ids=effects.Last.Keys;
        if(operations.Count!=receiptWindow.Count)return null;
        List<SqlWriteNotification>? distinctPeerWork=null;
        if(independentShellReceipt is {} shell &&
            (forwardBasis is null || !ReferenceEquals(shell.Opening,forwardBasis) ||
             shell.EstimateSession!=session || shell.ShellSession==session ||
             shell.Intent.ProtocolEpoch!=floor.ProtocolEpoch || !shell.Floor.IsSameCompletedCheckpoint(floor) ||
             !current.Cursor.IsCompletedContinuationOf(shell.Published) ||
             shell.OtherObject==current.Original.Identity.ObjectId ||
             verifiedWindow is not null || noteRoots is not null || materialNotes is not null ||
             retainedWorkHistoryBasis is not null || colorReceipts is not null || ownedCompanyFirstMaterial is not null ||
             page.Notifications.Count!=receiptWindow.Count+1 || graph is null ||
             writes.Any(w=>w.Command.Intent.AtomicGroupId is not null ||
                 w.Command.OwnFinancialRootValue(w.Receipt,session)?.Target.Field!="price") ||
             !SqlLinkedFinancialGraph.Same(graph,current.Original.Graph)))return null;
        bool sawShell=false;

        // Prefer the existing strict proof. A guarded complete mixed window
        // is allowed only for acknowledgement on the FULL native read. Check
        // actual own receipt order, fingerprints, targets and disjointness.
        var qtyMaps=values.Values.Where(v=>v.Target.Field=="qty")
            .Select(v=>new SqlWriteTarget(SqlWriteEntity.Position,v.Target.Id,"formulas")).ToHashSet();
        var rateMaps=writes.Where(w=>w.Command.OwnsFinancialRateKey).Select(w=>(w.Command.Intent,w.Receipt)).ToArray();
        if(!page.ProvesCellWrites(floor,receiptWindow,exactFifo:true,ownedQtyMaps:qtyMaps,ownedRateFormulaReceipts:rateMaps,
            ownedMaterialNoteReceipts:materialNotes,ownedEstimateColorReceipts:colorReceipts,
            ownedCompanyFirstMaterial:ownedCompanyFirstMaterial))
        {
            if(ownedCompanyFirstMaterial is not null)return null;
            if(page.Notifications.Count<=receiptWindow.Count)return null;
            int own=0;long previous=floor.Version;
            var seen=new HashSet<Guid>();
            foreach(var change in page.Notifications)
            {
                token.ThrowIfCancellationRequested();
                if(!page.ContainsNotificationAfter(floor,change) || change.CommitVersion<=previous ||
                    !seen.Add(change.OperationId))return null;
                previous=change.CommitVersion;
                if(change.ClientSessionId==session)
                {
                    if(own>=receiptWindow.Count)return null;
                    var receipt=receiptWindow[own++];
                    if(change.OperationId!=receipt.OperationId || change.RequestFingerprint!=receipt.RequestFingerprint ||
                        !receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).SequenceEqual(change.Targets))return null;
                }
                else
                {
                    if(independentShellReceipt is {} exactShell)
                    {
                        if(sawShell || operations.Contains(change.OperationId) || !exactShell.Matches(change))return null;
                        sawShell=true;
                        continue;
                    }
                    // Physical row overlap is still a conflict except for the
                    // two proven independent work columns. The exact own
                    // immutable command must not read or write the opposite.
                    bool oppositeWork=change.Targets is [var opposite] && writes.Count==1 && values.Count==1 &&
                        writes[0].Command.AllowsOppositeWorkPeerAcknowledgement(writes[0].Receipt,session,opposite);
                    if(operations.Contains(change.OperationId) || change.ClientSessionId==Guid.Empty || change.Targets.Count==0 ||
                        change.Targets.Any(t=>t.Entity!=SqlWriteEntity.Position ||
                            effects.Last.ContainsKey(t.Id) && !oppositeWork || noteRoots?.Contains(t.Id)==true))
                        return null;
                    if(change.Targets.Any(t=>t.Field is not ("price" or "purchase_price" or "qty" or "work_price" or "note")))
                    {
                        // A single foreign company work scalar is NOT a generic
                        // whitelist expansion. Prove its actual durable receipt,
                        // native distinct-root operands and full authoritative
                        // graph separately, never publish an own-only overlay.
                        bool forward=forwardBasis is not null && retainedWorkHistoryBasis is null && page.Notifications.Count==2 && distinctPeerWork is null;
                        bool history=forwardBasis is null && retainedWorkHistoryBasis is not null &&
                            (page.Notifications.Count==3 || page.Notifications.Count==2 && oppositeWork && distinctPeerWork is null) &&
                            own==0 && writes.Count==1 && writes[0].Command.OwnFinancialWorkHistoryValue(writes[0].Receipt,session) is not null &&
                            (distinctPeerWork is null || distinctPeerWork is [var priorPeer] && priorPeer.ClientSessionId==change.ClientSessionId &&
                                priorPeer.Targets.Count==1 && change.Targets.Count==1 && priorPeer.Targets[0]==change.Targets[0]);
                        if(!(forward||history) || verifiedWindow is not null || noteRoots is not null || materialNotes is not null ||
                            writes.Count!=1 || values.Count!=1 || !values.Keys.All(t=>IsFinancialPlanningField(t.Field)) ||
                            change.Targets is not [var work] || !IsFinancialPlanningField(work.Field))return null;
                        (distinctPeerWork??=[]).Add(change);
                    }
                }
            }
            if(own!=receiptWindow.Count || distinctPeerWork is not null &&
                distinctPeerWork.Count!=(retainedWorkHistoryBasis is null?1:page.Notifications.Count-1))return null;
        }

        if(independentShellReceipt is not null && !sawShell)return null;
        try
        {
            if(independentShellReceipt is {} nativeShell && !nativeShell.VerifyNative(conn,tx,current.Cursor,token))return null;
            if(ids.Count==0)return operations; // every note was already verified in this full native Snapshot
            // The full read's optional root candidate capture carried exact
            // native operands in this same Snapshot. Reuse those operands
            // when complete; otherwise read just the affected roots together.
            var operands=current.FinancialRoots?.Operands;
            var includeWork=ownedCompanyFirstMaterial is not null || values.Keys.Any(t=>IsFinancialPlanningField(t.Field)) ||
                operands?.Values.Any(o=>o.WorkCost is not null || o.WorkSell is not null)==true;
            var includeWorkPrice=SqlFinancialGraphCommand.FinancialRootHasPositionWorkPrices(current.Original);
            // The one distinct peer root, when present, belongs to this same
            // selected native packet and range proof, not another full read.
            IEnumerable<long> nativeIds=distinctPeerWork is null || ids.Contains(distinctPeerWork[0].Targets[0].Id)?
                ids:ids.Append(distinctPeerWork[0].Targets[0].Id);
            if(ownedCompanyFirstMaterial is {} supplierRoot)nativeIds=nativeIds.Append(supplierRoot.Supplier.Absence.PositionId);
            if(operands is null || nativeIds.Any(id=>!operands.TryGetValue(id,out var operand) ||
                includeWork && (operand.WorkCost is null || operand.WorkSell is null) ||
                includeWorkPrice && operand.WorkPrice is null))
                operands=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,current.Original.Identity.ContractId,nativeIds.ToArray(),
                    snapshotRead:true,token:token,includeQuantity:true,includeWork:includeWork,includeWorkPrice:includeWorkPrice).ToDictionary(o=>o.PositionId);
            // Earlier receipts may have changed another field of this same
            // root; the complete current root must match every net terminal
            // operand and its exact last receipt. Do not compare intermediate
            // postimages to a later authoritative row.
            foreach(var delta in values.Values.Concat(effects.FormulaMaps.Values))
            {
                token.ThrowIfCancellationRequested();
                if(!operands.TryGetValue(delta.Target.Id,out var operand) ||
                    !current.Original.Graph.Cells.TryGetValue(delta.Target,out var native) || !native.Equals(delta.After) ||
                    FinancialRootOperand(operand,delta.Target.Field) is not {} actual || !actual.Equals(delta.After))return null;
            }
            var verified=distinctPeerWork is null?
                SqlFinancialGraphCommand.MatchesAddressedFinancialRootReceipts(conn,tx,current.Original,operands,effects.Last,session,token):
                retainedWorkHistoryBasis is {} historyBasis?
                    (distinctPeerWork is [var historyPeer]?
                        SqlFinancialGraphCommand.MatchesAddressedFinancialRootAndOppositePeerWorkHistory(conn,tx,historyBasis,current.Original,
                            operands,effects.Last,session,historyPeer,token):
                        SqlFinancialGraphCommand.MatchesAddressedFinancialRootAndNetZeroPeerWorkHistory(conn,tx,historyBasis,current.Original,
                            operands,effects.Last,session,distinctPeerWork,token)):
                    SqlFinancialGraphCommand.MatchesAddressedFinancialRootAndDistinctPeerWork(conn,tx,forwardBasis!,current.Original,
                        operands,effects.Last,session,distinctPeerWork.Single(),token);
            if(verified && ownedCompanyFirstMaterial is {} supplier)
                verified=operands.TryGetValue(supplier.Supplier.Absence.PositionId,out var actualSupplier) &&
                    supplier.Supplier.ReadCurrent(conn,tx,receiptWindow[0],session,current.Original,currentSupplierIdentity!,actualSupplier,token) is not null;
            if(verified&&distinctPeerWork is not null)
            {
                bool sameRoot=ids.Contains(distinctPeerWork[0].Targets[0].Id);
                StartupTrace.Mark(retainedWorkHistoryBasis is null?
                    (sameRoot?"estimate_scoped_financial_root_opposite_peer_work_full_exact":"estimate_scoped_financial_root_distinct_peer_work_full_exact"):
                    (distinctPeerWork.Count==1?"estimate_scoped_financial_root_opposite_peer_history_full_exact":
                        sameRoot?"estimate_scoped_financial_root_opposite_net_zero_peer_history_full_exact":"estimate_scoped_financial_root_net_zero_peer_history_full_exact"));
            }
            return verified?operations:null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;}
    }

    // One exact native result from the common confirmed FIFO. Its graph can
    // advance the parent and the mounted cost table only at this checkpoint.
    private sealed record OwnFinancialRootRead(ScopedFinancialBasis Financial,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Operands,
        FinancialRootEffects Effects,
        (SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)[] Writes,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? Notes=null,
        IReadOnlySet<Guid>? AllOperations=null,SqlFinancialGraphCommand.FinancialRootNoteRead? MixedNotes=null,SqlWriteFeedPage? HistoryPage=null,
        SqlEstimateIdentityOriginal? SummarySameQuantityIdentity=null)
    {
        internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteAppliedChange> Values=>Effects.Values;
        internal IReadOnlyDictionary<long,SqlWriteAppliedChange> FormulaMaps=>Effects.FormulaMaps;
        internal IReadOnlySet<Guid> Operations=>AllOperations??Effects.Operations;
    }

    private static OwnFinancialRootRead? ReadOwnSelectedFinancialHistory(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token)
    {
        var prior=source.Parent;var floor=prior.Cursor;var displayed=prior.Original;
        if(source.Summary is null && source.Materials is null || source.Readback.Writes is not [(SqlFinancialGraphCommand writer,var receipt)] ||
            !ReferenceEquals(source.Readback.FinancialRootOriginal,source.Tab.Original) ||
            prior.FinancialRoots is not {} retained || displayed.FixtureNonce!=nonce ||
            (source.SummarySameQuantityHistory?writer.OwnFinancialSummarySameQuantityHistoryValue(receipt,source.Session):
                writer.OwnFinancialSelectedHistoryValue(receipt,source.Session)) is not {} change ||
            !retained.Operands.TryGetValue(change.Target.Id,out var priorOperand) ||
            IsFinancialPlanningField(change.Target.Field) && source.Summary is null ||
            !cursor.IsSameCompletedCheckpoint(page.Cursor) || !page.ProvesCellWrites(floor,[receipt],exactFifo:true) ||
            CaptureFinancialRootEffects([(writer,receipt)],source.Session,token) is not {} effects)return null;
        var qtyIdentity=source.SummarySameQuantityHistory?source.Readback.FinancialIdentitySource:null;
        if(source.SummarySameQuantityHistory && (qtyIdentity is null || source.Summary?.Options.Mode!="same" ||
            !qtyIdentity.Rows.TryGetValue(change.Target.Id,out var raw) ||
            !writer.MatchesSummarySameQuantityHistoryIdentity(receipt,source.Session,qtyIdentity,raw)))return null;
        try
        {
            // The one actual native operand includes both work fields, qty,
            // sale/plan and procurement absence. The old command's graph is
            // not a readback source; only its own receipt/typed range is used.
            var operands=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,displayed.Identity.ContractId,[change.Target.Id],
                snapshotRead:true,token:token,includeQuantity:true,includeWork:priorOperand.WorkCost is not null && priorOperand.WorkSell is not null,
                includeWorkPrice:priorOperand.WorkPrice is not null).ToDictionary(o=>o.PositionId);
            if(operands.Count!=1 || !operands.TryGetValue(change.Target.Id,out var actual))return null;
            if(qtyIdentity is not null)
            {
                if(SqlFinancialGraphCommand.ReadOwnSummarySameQuantityHistory(conn,tx,displayed,writer,receipt,actual,
                    qtyIdentity,source.Session,floor,page,cursor,token) is not {} qtyTerminal ||
                    retained.AdvanceOwnSummarySameQuantityHistory(displayed,qtyTerminal,writer,receipt,actual,qtyIdentity,
                        source.Session,floor,page,cursor) is not {} qtySeries)return null;
                return new(new(cursor,qtyTerminal){FinancialRoots=qtySeries},operands,effects,[(writer,receipt)],
                    HistoryPage:page,SummarySameQuantityIdentity:qtyIdentity);
            }
            if(SqlFinancialGraphCommand.ReadOwnFinancialSelectedHistory(conn,tx,displayed,writer,receipt,actual,
                    source.Session,floor,page,cursor,token) is not {} terminal ||
                retained.AdvanceOwnSelectedHistory(displayed,terminal,writer,receipt,actual,source.Session,floor,page,cursor) is not {} series)
                return null;
            return new(new(cursor,terminal){FinancialRoots=series},operands,effects,[(writer,receipt)],HistoryPage:page);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException)
        {return null;}
    }

    private sealed record FinancialRootNativePacket(EstimateDocument Document,DocRow Metadata,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> Rows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Operands);

    // One selected native/display packet for label, mixed and grouped receipts.
    // The exact terminal role is proved separately by the shared Core verifier.
    private static FinancialRootNativePacket? ReadFinancialRootNativePacket(SqlConnection conn,SqlTransaction tx,int contract,
        SqlWriteFeedCursor floor,EstimateDocument document,SqlEstimateIdentityOriginal identity,ScopedFinancialBasis prior,
        SqlFinancialGraphCommand.FinancialRootSeries writerRoots,SqlFinancialGraphCommand.FinancialRootSeries parentRoots,
        long[] ids,bool needWork,string phase,CancellationToken token)
    {
        FinancialRootNativePacket? Refused(string reason){StartupTrace.Mark("p0_native_"+phase+"_"+reason+"_refused");return null;}
        if(ids.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands || ids.Distinct().Count()!=ids.Length)return Refused("members");
        var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
        if(metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null} ||
            SqlSectionOrderOriginal.ReadRenameOrderIdentityWithGeneratedSlot(conn,tx,contract,token)!=identity.Owner ||
            !SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,identity.Owner,floor) ||
            metadata.Title!=document.Title || metadata.KindTitle!=document.KindTitle || metadata.KpPhase!=document.KpPhase)return Refused("metadata");
        var rows=new Dictionary<long,SqlEstimateIdentityOriginal.Row>(ids.Length);
        var sales=new Dictionary<long,SqlWriteValue>(ids.Length);
        var projected=EstimateReader.ReadSparseSqlAsync(conn,contract,document,ids,token,tx,null,identityReady:(r,s)=>{rows.Add(r.Id,r);sales.Add(r.Id,s);}).GetAwaiter().GetResult();
        if(projected is null || rows.Count!=ids.Length || !EstimateReader.SameFinancialReuseTerms(document,projected))return Refused("sparse_rows");
        bool Work(SqlFinancialGraphCommand.FinancialRootSeries s,long id)=>s.Operands.TryGetValue(id,out var o)&&(o.WorkCost is not null || o.WorkSell is not null);
        var includeWork=needWork||ids.Any(id=>Work(writerRoots,id)||Work(parentRoots,id));
        var operands=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,contract,ids,snapshotRead:true,token:token,includeQuantity:true,
            includeWork:includeWork,includeWorkPrice:SqlFinancialGraphCommand.FinancialRootHasPositionWorkPrices(prior.Original)||
            ids.Any(id=>writerRoots.Operands.GetValueOrDefault(id)?.WorkPrice is not null || parentRoots.Operands.GetValueOrDefault(id)?.WorkPrice is not null)).ToDictionary(o=>o.PositionId);
        if(operands.Count!=ids.Length||ids.Any(id=>!operands.TryGetValue(id,out var operand)||!sales.TryGetValue(id,out var sale)||!sale.Equals(operand.Sale.Price)))return Refused("operands");
        var selected=ids.ToHashSet();var displayed=projected.PositionsInOrder.Where(r=>selected.Contains(r.Id)).ToDictionary(r=>(long)r.Id);
        if(displayed.Count!=ids.Length||ids.Any(id=>!displayed.TryGetValue(id,out var r)||!rows.TryGetValue(id,out var row)||r.IsSub||r.OutOfKp||r.IsAreaSummary||
            r.ParentPositionId is not null||r.SystemId!=row.System||!MatchesFinancialRootDisplay(r,row,operands[id])||
            r.PurchasePrice!=(operands[id].Plan.Price.Value is double plan?Money.FromDouble(plan):(decimal?)null)))return Refused("display");
        return new(projected,metadata,rows,operands);
    }

    private sealed record OwnFinancialGroupRead(CompanyScalarSparse Sparse,ScopedCells Cells,
        SqlFinancialGraphCommand.FinancialIdentityLabelsRead Native,SqlEstimateIdentityOriginal Source,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Operands,IReadOnlyDictionary<SqlWriteTarget,SqlWriteAppliedChange> Values,
        IReadOnlyDictionary<long,SqlWriteAppliedChange> FormulaMaps,SummaryGroupReceiptProof Proof,AddressedCostRead? StandaloneMarkupSource=null);

    private static OwnFinancialGroupRead? TryReadOwnFinancialMaterialGroups(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CellReadback sparse,SqlEstimateIdentityOriginal? identity,
        ScopedFinancialBasis prior,Guid session,CancellationToken token,AddressedCostRead? standaloneMarkup=null)
    {
        bool physical=standaloneMarkup is {Summary:not null,CrossTab:false} && ReferenceEquals(standaloneMarkup.Readback,sparse) &&
            ReferenceEquals(standaloneMarkup.Parent,prior) && sparse is {SummaryGroupWork:false,MaterialsScalarGroupWork:false,GroupSource:null,FinancialRootOriginal:null,
                Writes:[(SqlPurchasePriceKeyCommand {IsCompanyPhysicalMarkupSparseReadback:true} physicalWriter,var physicalReceipt)]} &&
            ReferenceEquals(identity,sparse.FinancialIdentitySource) && physicalWriter.MatchesCompanySystemWorkSparseReceipt(physicalReceipt,session);
        var offer=sparse.GroupSource;var writerBasis=physical?standaloneMarkup!.Tab:offer?.Basis;var mode=physical?"summary":offer?.Mode;
        bool companyWork=physical||CompanySystemWorkWindow(sparse);
        var phase=physical?"physical_work_markup":companyWork?"system_work_group":"material_group";
        OwnFinancialGroupRead? Refused(string reason){StartupTrace.Mark("p0_native_"+phase+"_"+reason+"_refused");return null;}
        if(standaloneMarkup is not null && !physical || !physical && sparse is not {SummaryGroupWork:true,MaterialsScalarGroupWork:false,GroupSource:not null} ||
            identity is not {EstimateCells:true} || !physical && !ReferenceEquals(identity,offer!.Identity) || writerBasis is null || mode is null ||
            identity.Nonce!=nonce || !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) ||
            !cursor.IsCompletedContinuationOf(floor) || !writerBasis.Cursor.IsSameCompletedCheckpoint(floor) || writerBasis.Original.Identity!=identity.Owner ||
            prior.Original.Identity!=identity.Owner||writerBasis.Original.FixtureNonce!=nonce||prior.Original.FixtureNonce!=nonce||
            sparse.Document.ContractId!=contract||sparse.Document.Locked||sparse.Document.MoneyFromStages||writerBasis.FinancialRoots is not {} writerRoots||
            prior.FinancialRoots is not {} parentRoots||sparse.Writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands||
            !companyWork && sparse.Writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsCompanySystemWorkSparseReadback:true}) ||
            !physical && sparse.Writes.Any(w=>!MaterialGroupRootAdapter(w.Adapter,w.Receipt,identity,mode,session)))return Refused("owner");
        try
        {
            var first=writerBasis.Original;
            var groups=sparse.Writes.Where(w=>w.Adapter is SqlPurchasePriceKeyCommand).ToArray();
            var numbers=sparse.Writes.Where(w=>w.Adapter is SqlFinancialGraphCommand).Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
            var effects=numbers.Length==0?new FinancialRootEffects(new(),new(),new(),new()):CaptureFinancialRootEffects(numbers,session,token);
            if(effects is null||effects.Last.Count!=numbers.Length)return Refused("scalar_members");
            var groupIds=groups.SelectMany(w=>((SqlPurchasePriceKeyCommand)w.Adapter).PositionIds).ToArray();
            // CompanySystemWorkWindow already proves the exact ordered
            // same-field cohort; only its distinct native rows are reread.
            if(groupIds.Distinct().Count()!=groupIds.Length && !companyWork &&
                SqlPurchasePriceKeyCommand.IndependentCompanyMaterialGroupSparseCohorts(groups.Select(w=>(SqlPurchasePriceKeyCommand)w.Adapter)) is null)
                return Refused("members");
            var ids=groupIds.Distinct().Concat(effects.Last.Keys).Take(SqlWriteQueueMode.MaxPendingCommands+1).ToArray();
            if(ids.Length<(companyWork||numbers.Length!=0?1:2)||ids.Length>SqlWriteQueueMode.MaxPendingCommands||ids.Distinct().Count()!=ids.Length)return Refused("members");
            var selected=ids.ToHashSet();
            if(ReadFinancialRootNativePacket(conn,tx,contract,floor,sparse.Document,identity,prior,writerRoots,parentRoots,ids,
                companyWork || effects.Values.Keys.Any(t=>IsFinancialPlanningField(t.Field)) ||
                sparse.Cells.Numbers.Keys.Any(k=>selected.Contains(k.Id)&&IsFinancialPlanningField(k.Field)) ||
                (mode is "summary" or "materials") && ids.Any(id=>identity.Rows.TryGetValue(id,out var opening)&&opening.Outside is null),
                phase,token) is not {} packet)return null;
            Action<string>? refusal=StartupTrace.LiveInputEnabled
                ? reason=>StartupTrace.LiveMark("live_ui_p0_native_"+phase+"_core_"+reason+"_refused") : null;
            var native=companyWork
                ? SqlFinancialGraphCommand.ReadOwnFinancialSystemWorkGroups(conn,tx,first,writerRoots,identity,
                    groups.Select(w=>((SqlPurchasePriceKeyCommand)w.Adapter,w.Receipt)).ToArray(),packet.Rows,packet.Operands,
                    session,floor,page,cursor,token,prior.Original,parentRoots,refusal)
                : SqlFinancialGraphCommand.ReadOwnFinancialMaterialGroups(conn,tx,first,writerRoots,identity,sparse.Writes,packet.Rows,packet.Operands,
                    session,floor,page,cursor,token,parentOriginal:prior.Original,parentSeries:parentRoots,allowNumbers:numbers.Length!=0,refusal:refusal);
            if(native is null)return Refused("native_proof");
            if(!native.Operations.SetEquals(sparse.Writes.Select(w=>w.Receipt.OperationId)))return Refused("operations");
            var values=new Dictionary<SqlWriteTarget,SqlWriteAppliedChange>(effects.Values);
            foreach(var (adapter,receipt) in groups)
            {
                var field=SqlPositionNumericPolicy.Column(((SqlPurchasePriceKeyCommand)adapter).Field);
                foreach(var change in receipt.Changes.Where(c=>c.Target.Field==field))
                {
                    if(values.TryGetValue(change.Target,out var previous))
                    {
                        if(!previous.After.Equals(change.Before))return Refused("duplicate_value");
                        values[change.Target]=new(change.Target,previous.Before,change.After);
                    }
                    else values.Add(change.Target,change);
                }
            }
            if(values.Count!=ids.Length||!selected.SetEquals(values.Keys.Select(t=>t.Id)))return Refused("values");
            var maps=ids.ToDictionary(id=>id,id=>new SqlWriteAppliedChange(new(SqlWriteEntity.Position,id,"formulas"),identity.Rows[id].Formulas,native.Identity.Rows[id].Formulas));
            var cells=ReadOwnRootParentCells(conn,tx,nonce,contract,cursor,packet.Document,sparse.Cells,identity,native.Identity,
                selected,token,values,maps,packet.Operands,prior.Original,native.ParentOriginal);
            if(cells is null)return Refused("cell_roles");
            var financial=new ScopedFinancialBasis(cursor,native.ParentOriginal){FinancialRoots=native.ParentRoots};
            var projected=new CompanyScalarSparse(packet.Document,packet.Metadata,native.Identity,financial,native.Operations);
            var proof=new SummaryGroupReceiptProof(cursor,identity.Owner,session,nonce,sparse.Writes,cells.Numbers);
            return new(projected,cells,native,identity,packet.Operands,values,maps,proof,StandaloneMarkupSource:physical?standaloneMarkup:null);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException){return Refused("exception");}
    }

    private sealed record EstimateGroupLabelRead(EstimateDocument Document,ScopedCells Cells,ScopedFinancialBasis Basis,
        SqlEstimateIdentityOriginal Identity,SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,long[] Members,AddressedCostRead? Cost=null);

    private EstimateGroupLabelRead? CaptureEstimateGroupLabelRead(ScopedFinancialBasis? prior,SqlWriteFeedCursor? floor,
        SqlEstimateIdentityOriginal? identity)
    {
        if(_scopedConfirmedReadback is not {HistoryOwnerCurrent:true,Command.Adapter:SqlEstimateIdentityCommand command} ack ||
            !ReferenceEquals(ack.Command.Intent,command.Intent) || _scopedCellBurst is not null ||
            _scopedCellReadbacks.Count!=0 || _scopedStageReadbacks.Count!=0 || _stageReadbackRequired ||
            !_saveAwaitingReadback || _scopedWritePending || _serverConflict || _saveError is not null || _scopedUnresolved is not null ||
            Volatile.Read(ref _pendingWrites)!=0 || ScopedQueuePending!=0 || ScopedQueueBlocked ||
            (command.IsSummaryGroupText?_visibleEstimateMode!="summary":_visibleEstimateMode is not ("estimate" or "materials")) || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not >0 ||
            _publishedEstimateRevision.Length==0 || _publishedEstimateRevision!=_serverRevision ||
            _estimate is not {Locked:false} document || _scopedCells is not {} cells || _financialRootPassive is not null ||
            floor is not {IsPartial:false} || !ReferenceEquals(floor,_scopedCursor) || !ReferenceEquals(floor,_scopedIdentityCursor) ||
            identity is not {EstimateCells:true} || !ReferenceEquals(identity,_scopedEstimateIdentity) || identity.Owner!=_scopedStructureIdentity ||
            identity.Owner.CompanyId!=_doc.CompanyId || identity.Nonce!=_scopedReadNonce || identity.Owner.ProtocolEpoch!=floor.ProtocolEpoch ||
            prior is not {FinancialRoots:not null,Original.EstimateCells:true} || !FinancialBasisCurrent(prior,floor) ||
            prior.Original.Identity!=identity.Owner || prior.Original.FixtureNonce!=identity.Nonce || prior.Original.Graph.HasOtherContract ||
            prior.Original.SummaryLink is not null || _scopedFeedKinds?.Contains(command.Kind)!=true ||
            _scopedFeedKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            ack.Receipt.ClientSessionId!=_scopedSession || ack.Command.Intent.ClientSessionId!=_scopedSession ||
            ack.Receipt.OperationId!=ack.Command.Intent.OperationId || ack.Receipt.RequestFingerprint!=ack.Command.Intent.RequestFingerprint ||
            command.CompanyFinancialGroupLabelIds(identity) is not {Count:>=2 and <=SqlWriteQueueMode.MaxPendingCommands} ids)return null;
        var offer=new EstimateGroupLabelRead(document,cells,prior,identity,command,ack.Receipt,ids.ToArray());
        if(_visibleEstimateMode=="estimate")return offer;
        var cost=CaptureGroupLabelCostRead(offer,floor);
        if(_visibleEstimateMode=="materials")
            StartupTrace.Mark(cost is null?"p0_native_materials_group_label_capture_refused":"p0_native_materials_group_label_capture_exact");
        return cost is null?null:offer with {Cost=cost};
    }

    private static OwnFinancialRootLabelRead? ReadEstimateGroupLabel(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,EstimateGroupLabelRead offer,Guid session,CancellationToken token)
    {
        try
        {
            var prior=offer.Basis;var writer=offer.Cost?.Summary is not null?offer.Cost.Tab:prior;var identity=offer.Identity;var ids=offer.Members;var own=offer.Receipt;
            if(!ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) || !cursor.IsCompletedContinuationOf(floor) ||
                page.MoreInWindow || page.HasSilentJournalEntries || page.Notifications is not [var notice] ||
                notice.OperationId!=own.OperationId || notice.ClientSessionId!=session || notice.RequestFingerprint!=own.RequestFingerprint ||
                prior.FinancialRoots is not {} roots || writer.FinancialRoots is not {} writerRoots || identity.Nonce!=nonce || offer.Document.ContractId!=contract ||
                identity.Owner!=prior.Original.Identity || identity.Owner.ContractId!=contract)return null;
            var selected=ids.ToHashSet();
            if(ReadFinancialRootNativePacket(conn,tx,contract,floor,offer.Document,identity,prior,writerRoots,roots,ids,
                offer.Cost is not null || offer.Cells.Numbers.Keys.Any(k=>selected.Contains(k.Id)&&IsFinancialPlanningField(k.Field)),"estimate_group_label",token) is not {} packet ||
                SqlFinancialGraphCommand.ReadOwnFinancialRootIdentityLabels(conn,tx,writer.Original,writerRoots,identity,
                    [(offer.Command,own)],packet.Rows,packet.Operands,session,floor,page,cursor,token,parentOriginal:prior.Original,parentSeries:roots) is not {} native ||
                !native.Operations.SetEquals([own.OperationId]))return null;
            // Materials submits the estimate command. Keep that writer's proof
            // and advance the separately mounted tab only on an identical graph.
            if(offer.Cost is {Materials:not null,Tab:var tab})
            {
                if(tab.FinancialRoots is not {} retained || !SqlLinkedFinancialGraph.Same(tab.Original.Graph,prior.Original.Graph))return null;
                var terminalTab=tab.Original with {Graph=native.ParentOriginal.Graph};
                if(retained.AdvanceOwnIdentityLabels(tab.Original,terminalTab,identity,native.Identity,
                    [(offer.Command,own)],packet.Operands,session) is not {} advanced)return null;
                native=native with {Original=terminalTab,Roots=advanced};
            }
            var structural=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            foreach(var delta in own.Changes)
            {
                if(!selected.Contains(delta.Target.Id) || !packet.Rows.TryGetValue(delta.Target.Id,out var row) ||
                    !native.Identity.Rows.TryGetValue(row.Id,out var current) || current!=row)return null;
                var actual=delta.Target.Field switch {"name"=>row.Name,"unit"=>row.Unit,_=>null};
                if(actual is null || !actual.Equals(delta.After) || !structural.TryAdd(delta.Target,actual))return null;
            }
            var cells=ReadOwnRootParentCells(conn,tx,nonce,contract,cursor,packet.Document,offer.Cells,identity,native.Identity,selected,token,
                planningOperands:packet.Operands,openingFinancial:prior.Original,terminalFinancial:native.ParentOriginal);
            if(cells is null)return null;
            var terminal=new ScopedFinancialBasis(cursor,native.ParentOriginal){FinancialRoots=native.ParentRoots};
            return new(new(packet.Document,packet.Metadata,native.Identity,terminal,native.Operations,structural),cells,native,identity,
                packet.Operands,new FinancialRootEffects(new(),new(),new(),new()),selected);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException){return null;}
    }

    private sealed record OwnFinancialRootLabelRead(CompanyScalarSparse Sparse,ScopedCells Cells,
        SqlFinancialGraphCommand.FinancialIdentityLabelsRead Native,SqlEstimateIdentityOriginal Source,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Operands,FinancialRootEffects Effects,IReadOnlySet<long> LabelIds);

    private static OwnFinancialRootLabelRead? TryReadOwnFinancialRootLabels(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CellReadback sparse,
        SqlEstimateIdentityOriginal? identity,ScopedFinancialBasis prior,Guid session,CancellationToken token)
    {
        static OwnFinancialRootLabelRead? Refused(string phase)
        {
            StartupTrace.Mark("p0_native_root_label_"+phase+"_refused");
            return null;
        }
        if(identity is not {EstimateCells:true} || identity.Nonce!=nonce || !ReferenceEquals(identity,sparse.FinancialIdentitySource) ||
            !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) || !cursor.IsCompletedContinuationOf(floor) ||
            prior.FinancialRoots is not {} parentRoots || sparse is not {FinancialRootOriginal:{} first,FinancialNoteSeries:{} writerRoots,
                Journal:null,Expense:null,HeaderOriginal:null,MixedTotals:null,LinkedPriceSeries:null} ||
            sparse.Writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands || first.Identity!=prior.Original.Identity ||
            identity.Owner!=first.Identity || first.FixtureNonce!=nonce || prior.Original.FixtureNonce!=nonce || first.Identity.ContractId!=contract ||
            sparse.Document.ContractId!=contract || sparse.Document.Locked || sparse.Document.MoneyFromStages ||
            !sparse.Writes.Any(w=>w.Adapter is SqlEstimateIdentityCommand) ||
            sparse.Writes.Any(w=>w.Adapter switch
            {
                SqlEstimateIdentityCommand=>w.Receipt.Changes is not [{Target:{Entity:SqlWriteEntity.Position,Field:"name" or "unit"}}],
                SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}=>false,
                _=>true
            }))return Refused("owner");
        try
        {
            var labelWrites=sparse.Writes.Where(w=>w.Adapter is SqlEstimateIdentityCommand).ToArray();
            var labelIds=labelWrites.Select(w=>w.Receipt.Changes[0].Target.Id).ToHashSet();
            var numbers=sparse.Writes.Where(w=>w.Adapter is SqlFinancialGraphCommand).Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
            var effects=numbers.Length==0?new FinancialRootEffects(new(),new(),new(),new()):CaptureFinancialRootEffects(numbers,session,token);
            if(effects is null||labelIds.Count!=labelWrites.Length||effects.Last.Count!=numbers.Length||labelIds.Overlaps(effects.Last.Keys))return Refused("duplicates");
            var ids=labelIds.Concat(effects.Last.Keys).ToArray();
            if(ReadFinancialRootNativePacket(conn,tx,contract,floor,sparse.Document,identity,prior,writerRoots,parentRoots,ids,
                effects.Values.Keys.Any(t=>IsFinancialPlanningField(t.Field)),"root_label",token) is not {} packet)return null;
            if(SqlFinancialGraphCommand.ReadOwnFinancialRootIdentityLabels(conn,tx,first,writerRoots,identity,sparse.Writes,
                packet.Rows,packet.Operands,session,floor,page,cursor,token,parentOriginal:prior.Original,parentSeries:parentRoots,allowNumbers:numbers.Length!=0) is not {} native)return Refused("native_proof");
            var selected=ids.ToHashSet();
            var cells=ReadOwnRootParentCells(conn,tx,nonce,contract,cursor,packet.Document,sparse.Cells,identity,native.Identity,selected,token,effects.Values,effects.FormulaMaps);
            if(cells is null)return Refused("cell_roles");
            var financial=new ScopedFinancialBasis(cursor,native.ParentOriginal){FinancialRoots=native.ParentRoots};
            return new(new(packet.Document,packet.Metadata,native.Identity,financial,native.Operations),cells,native,identity,packet.Operands,effects,labelIds);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException){return Refused("exception");}
    }

    private static ScopedCells? ReadOwnRootParentCells(SqlConnection conn,SqlTransaction tx,string nonce,int contract,SqlWriteFeedCursor cursor,
        EstimateDocument document,ScopedCells retained,SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal terminal,
        IReadOnlySet<long> ids,CancellationToken token,IReadOnlyDictionary<SqlWriteTarget,SqlWriteAppliedChange>? values=null,
        IReadOnlyDictionary<long,SqlWriteAppliedChange>? maps=null,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? planningOperands=null,SqlFinancialGraphOriginal? openingFinancial=null,
        SqlFinancialGraphOriginal? terminalFinancial=null)
    {
        if(!retained.Notes.Keys.Any(ids.Contains) && !retained.Numbers.Keys.Any(k=>ids.Contains(k.Id)) && !retained.AdditionalText.Keys.Any(k=>ids.Contains(k.Id)))return retained;
        var notes=ids.Where(retained.Notes.ContainsKey).ToArray();
        var colors=ids.Where(id=>retained.AdditionalText.ContainsKey((id,"cost_color"))).ToArray();
        var costNotes=ids.Where(id=>retained.AdditionalText.ContainsKey((id,"cost_note"))).ToArray();
        var noteIds=notes.Concat(ids.Where(id=>retained.AdditionalText.ContainsKey((id,"basis")))).Distinct().ToArray();
        var fresh=ReadScopedCellsForIds(conn,tx,nonce,contract,ids,SqlPositionFeedProjection.EstimateDraftFields,token,
            includeEstimateFields:true,includeCostNote:costNotes.Length!=0,expectedEpoch:cursor.ProtocolEpoch,maxRows:SqlWriteQueueMode.MaxPendingCommands,
            estimateNoteIds:noteIds,estimateColorIds:colors,includeEstimateBasis:document.BasisAllowed,
            materialNoteIds:costNotes.Length==0?null:costNotes,combineEstimateRoots:true);
        if(fresh is null)return null;
        // The EstimateDraftFields query does not request existing planning
        // roles from earlier cost-group receipts. Reuse the exact selected
        // native work operands from this same verified financial Snapshot.
        if(planningOperands is not null)
        {
            if(openingFinancial is not {} opening || terminalFinancial is not {} final ||
                opening.Identity!=source.Owner || final.Identity!=source.Owner ||
                opening.FixtureNonce!=source.Nonce || final.FixtureNonce!=source.Nonce)return null;
            Dictionary<(long,string),SqlScopedNumericCell>? work=null;
            foreach(var (key,old) in retained.Numbers.Where(p=>ids.Contains(p.Key.Id)&&IsFinancialPlanningField(p.Key.Field)))
            {
                if(fresh.Numbers.ContainsKey(key))continue;
                token.ThrowIfCancellationRequested();
                var target=new SqlWriteTarget(SqlWriteEntity.Position,key.Id,key.Field);
                if(old.Identity.NumericOwner!=source.Owner || old.GroupMaterialPriceOnly || old.FormulaEvidence.Value is not null ||
                    SqlPositionNumericPolicy.Column(old.Field)!=key.Field || !planningOperands.TryGetValue(key.Id,out var operand) ||
                    FinancialRootOperand(operand,key.Field) is not {} actual || !(actual.Value is null || actual.Value is double raw && double.IsFinite(raw)) ||
                    !opening.Graph.Cells.TryGetValue(target,out var before) || !final.Graph.Cells.TryGetValue(target,out var after) ||
                    !old.Value.Equals(before) || !actual.Equals(after))return null;
                var native=operand.Plan.Identity.WithNumericOwner(source.Owner);
                if(!SqlPlainPositionRead.SameIdentity(old.Identity,native) || old.Identity.ContractName!=native.ContractName ||
                    old.Identity.SystemName!=native.SystemName)return null;
                (work??=new(fresh.Numbers))[key]=new(native,old.Field,actual,old.FormulaEvidence);
            }
            if(work is not null)fresh=new(fresh.Notes,work,fresh.AdditionalText);
        }
        return RetainOwnRootCells(retained,fresh,source,terminal,ids,token,values,maps);
    }

    private static ScopedCells? RetainOwnRootCells(ScopedCells retained,ScopedCells fresh,SqlEstimateIdentityOriginal source,
        SqlEstimateIdentityOriginal terminal,IReadOnlySet<long> ids,CancellationToken token,IReadOnlyDictionary<SqlWriteTarget,SqlWriteAppliedChange>? values=null,
        IReadOnlyDictionary<long,SqlWriteAppliedChange>? maps=null)
    {
        if(source.Owner!=terminal.Owner || source.Nonce!=terminal.Nonce)return null;
        var notes=new Dictionary<long,SqlNoteWriteBaseline>(retained.Notes);
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>(retained.Numbers);
        var text=new Dictionary<(long,string),SqlNoteWriteBaseline>(retained.AdditionalText);
        bool Match(SqlNoteWriteBaseline before,SqlNoteWriteBaseline after,long id)
        {
            token.ThrowIfCancellationRequested();
            return source.Rows.TryGetValue(id,out var old) && terminal.Rows.TryGetValue(id,out var row) && before.Field==after.Field &&
                SqlPlainPositionRead.SameIdentityOwner(before,after) && before.Name.Equals(old.Name) && before.Unit.Equals(old.Unit) &&
                before.CatalogId.Equals(old.Catalog) && after.Name.Equals(row.Name) && after.Unit.Equals(row.Unit) &&
                after.CatalogId.Equals(row.Catalog) && before.ContractName==after.ContractName && before.SystemName==after.SystemName &&
                after.OriginalNote.Equals(before.Field=="name"?row.Name:before.Field=="unit"?row.Unit:before.OriginalNote);
        }
        bool MatchNumber((long Id,string Field) key,SqlScopedNumericCell before,SqlScopedNumericCell after)
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,key.Id,key.Field);
            if(values?.TryGetValue(target,out var delta)==true)
            {if(!before.Value.Equals(delta.Before)||!after.Value.Equals(delta.After))return false;}
            else if(!before.Value.Equals(after.Value))return false;
            if(SqlPositionNumericPolicy.HasFormula(before.Field) && maps?.TryGetValue(key.Id,out var map)==true)
                return before.FormulaEvidence.Equals(SqlFormulaKeyEvidence.Read(map.Before,key.Field)) && after.FormulaEvidence.Equals(SqlFormulaKeyEvidence.Read(map.After,key.Field));
            return before.FormulaEvidence.Equals(after.FormulaEvidence);
        }
        foreach(var (id,old) in retained.Notes.Where(p=>ids.Contains(p.Key)))
        {if(!fresh.Notes.TryGetValue(id,out var now)||!Match(old,now,id))return null;notes[id]=now;}
        foreach(var (key,old) in retained.Numbers.Where(p=>ids.Contains(p.Key.Id)))
        {if(!fresh.Numbers.TryGetValue(key,out var now)||old.Field!=now.Field||old.GroupMaterialPriceOnly!=now.GroupMaterialPriceOnly||
            !MatchNumber(key,old,now)||!Match(old.Identity,now.Identity,key.Id))return null;numbers[key]=now;}
        foreach(var (key,old) in retained.AdditionalText.Where(p=>ids.Contains(p.Key.Id)))
        {if(!fresh.AdditionalText.TryGetValue(key,out var now)||!Match(old,now,key.Id))return null;text[key]=now;}
        return new(notes,numbers,text);
    }

    private static OwnFinancialRootRead? ReadOwnFinancialRootReadback(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CellReadback sparse,
        ScopedFinancialBasis? prior,Guid session,CancellationToken token)
    {
        if(prior is null || !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) ||
            !cursor.IsCompletedContinuationOf(floor) ||
            sparse is not {FinancialRootOriginal:{} first,Journal:null,Expense:null,HeaderOriginal:null,MixedTotals:null,LinkedPriceSeries:null} ||
            sparse.Writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            // The sparse numeric/note projector does not replace CostColor.
            // Verify and publish a complete native Snapshot for color FIFO.
            sparse.Writes.Any(w=>w.Adapter is SqlSchema32NoteCommand {IsDirectEstimateColor:true} ||
                w.Adapter is not (SqlFinancialGraphCommand or SqlSchema32NoteCommand)) ||
            prior.Original is not {EstimateCells:true,SummaryLink:null} displayed ||
            displayed.Identity!=first.Identity || displayed.FixtureNonce!=nonce || first.FixtureNonce!=nonce ||
            displayed.Identity.ContractId!=contract || sparse.Document.ContractId!=contract || sparse.Document.Locked ||
            sparse.Document.MoneyFromStages || sparse.Document.SmrMode is not ("sum" or "pos" or "percent" or "systems") ||
            (sparse.Document.SmrMode=="systems")!=SqlFinancialGraphCommand.FinancialRootHasSystemTerms(displayed.Graph))return null;
        var writes=sparse.Writes.Where(w=>w.Adapter is SqlFinancialGraphCommand).Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
        if(writes.Length!=0 && !ReferenceEquals(writes[0].Item1.Original.Graph,first.Graph))return null;
        var effects=writes.Length==0?new FinancialRootEffects(new(),new(),new(),new()):CaptureFinancialRootEffects(writes,session,token);
        if(effects is null || sparse.Document.SmrMode=="systems" && (effects.Values.Keys.Any(t=>t.Field is not ("price" or "qty")) ||
            sparse.Writes.Any(w=>w.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true})))return null;
        try
        {
            // Complete native plan/fact operands for ALL changed roots, never
            // merely the visible plan text. The core verifier shares one
            // current root range/terms proof with the entire ordered receipt window.
            // The shared core proof owns the complete typed window, including
            // the guarded qty raw-formula target (not the older scalar mask).
            var noteIds=sparse.FinancialNoteOriginals?.Keys.ToArray()??[];
            var ids=effects.Last.Keys.Concat(noteIds).Distinct().ToArray();
            var includeWork=effects.Values.Keys.Any(t=>IsFinancialPlanningField(t.Field)) ||
                prior.FinancialRoots?.Operands.Values.Any(o=>o.WorkCost is not null || o.WorkSell is not null)==true;
            var allOperands=ids.Length==0?new Dictionary<long,SqlMaterialMarkupOriginal>():SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,contract,ids,
                snapshotRead:true,token:token,includeQuantity:true,includeWork:includeWork,
                includeWorkPrice:SqlFinancialGraphCommand.FinancialRootHasPositionWorkPrices(displayed)).ToDictionary(o=>o.PositionId);
            var operands=allOperands.Where(p=>effects.Last.ContainsKey(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
            if(writes.Length!=sparse.Writes.Length)
            {
                if(sparse.FinancialNoteSeries is not {} series || sparse.FinancialNoteOriginals is not {} notes ||
                    SqlFinancialGraphCommand.ReadOwnFinancialRootMixedSeries(conn,tx,displayed,series,
                    sparse.Writes,operands,notes,session,floor,page,cursor,token,proofBasis:first,
                    noteOperands:allOperands.Where(p=>!effects.Last.ContainsKey(p.Key)).ToDictionary(p=>p.Key,p=>p.Value)) is not {} mixed)return null;
                return new(new(cursor,mixed.Original),operands,effects,writes,mixed.Notes,mixed.Operations,mixed);
            }
            var financial=SqlFinancialGraphCommand.ReadOwnFinancialRootSeries(conn,tx,displayed,writes,operands,
                session,floor,page,cursor,token);
            if(financial is null)return null;
            return new(new(cursor,financial),operands,effects,writes);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;} // stale evidence: mandatory authoritative full fallback; no write replay
    }

    // The existing linked sale lane owns a different proof from ordinary
    // procurement-bearing financial roots. Only its zero-copy addressed series
    // (or a single exact owned history ticket) may retain the prior graph.
    private sealed record OwnLinkedSaleRead(ScopedFinancialBasis Financial,
        IReadOnlyDictionary<long,(SqlWriteAppliedChange Price,SqlWriteAppliedChange Formulas)> Values,
        IReadOnlySet<Guid> Operations);

    private static OwnLinkedSaleRead? ReadOwnLinkedSaleReadback(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CellReadback sparse,
        ScopedFinancialBasis prior,Guid session,CancellationToken token,bool history)
    {
        var displayed=prior.Original;
        bool historical=displayed.HistoricalSale is not null;
        if(!ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) || !cursor.IsCompletedContinuationOf(floor) ||
            displayed.EstimateCells==historical || displayed.SummaryLink is not null ||
            displayed.FixtureNonce!=nonce || displayed.Identity.ContractId!=contract ||
            sparse.Document.ContractId!=contract || sparse.Document.Locked || sparse.Document.MoneyFromStages==historical ||
            sparse is not {Journal:null,Expense:null,HeaderOriginal:null,MixedTotals:null,FinancialRootOriginal:null,Structure:null} ||
            sparse.Writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            (history ? sparse.Writes.Length!=1 || sparse.LinkedPriceSeries is not null :
                sparse.LinkedPriceSeries is not {RootOnlyPrice:true} series || !ReferenceEquals(prior.LinkedPriceSeries,series)) ||
            sparse.Writes.Any(w=>w.Adapter is not SqlFinancialGraphCommand sale ||
                (historical ? !sale.IsHistoricalSale : !sale.IsAddressedLinkedSale))) return null;
        try
        {
            var writes=sparse.Writes.Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
            var values=new Dictionary<long,(SqlWriteAppliedChange Price,SqlWriteAppliedChange Formulas)>();
            var operations=new HashSet<Guid>();
            foreach(var (command,receipt) in writes)
            {
                token.ThrowIfCancellationRequested();
                if(command.OwnRootOnlyLinkedSaleValue(receipt,session) is not {} price ||
                    price.Target.Entity!=SqlWriteEntity.Position || price.Target.Field!="price" ||
                    receipt.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,price.Target.Id,"formulas")) is not {} map ||
                    !values.TryAdd(price.Target.Id,(price,map)) || !operations.Add(receipt.OperationId))return null;
            }
            var terminal=SqlFinancialGraphCommand.ReadOwnAddressedLinkedPriceSeries(conn,tx,displayed,writes,session,floor,page,cursor,token,history:history);
            return terminal is null?null:new(new(cursor,terminal),values,operations);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;} // mandatory canonical fallback, never replay the write
    }

    private static (CompanyScalarSparse Sparse,ScopedCells Cells)? TryProjectOwnLinkedSaleRead(
        SqlConnection conn,SqlTransaction tx,string nonce,int contract,SqlWriteFeedCursor cursor,CellReadback sparse,
        SqlEstimateIdentityOriginal? identity,ScopedFinancialBasis prior,OwnLinkedSaleRead verified,CancellationToken token)
    {
        bool historical=prior.Original.HistoricalSale is not null;
        var owner=prior.Original.Identity;
        if(owner!=verified.Financial.Original.Identity || (verified.Financial.Original.HistoricalSale is not null)!=historical ||
            // Its DOP exception belongs only to the price proof. Do not construct
            // a general structural/identity capability from these sparse rows.
            (historical ? identity is not null : identity is not {EstimateCells:true} || identity.Nonce!=nonce || identity.Owner!=owner))return null;
        try
        {
            if(!historical && SqlSectionOrderOriginal.ReadRenameOrderIdentityWithGeneratedSlot(conn,tx,contract,token)!=owner)return null;
            var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
            var document=sparse.Document;
            if(metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null} ||
                metadata.Id!=contract || metadata.ObjectId!=owner.ObjectId || metadata.CompanyId!=owner.CompanyId ||
                historical && !SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,owner,prior.Cursor) ||
                metadata.Title!=document.Title || metadata.KindTitle!=document.KindTitle || metadata.KpPhase!=document.KpPhase)return null;

            // Reuse the canonical sparse decoder and client totals of the
            // parent KP. MoneyFromStages is an additional header capability,
            // not permission to substitute a proportional/ordinary draft.
            // Core already proved that no stage/act/copy operand changed.
            var ids=verified.Values.Keys.ToArray();
            var nativeRows=new Dictionary<long,(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Sale)>(ids.Length);
            var projected=EstimateReader.ReadSparseSqlAsync(conn,contract,document,ids,token,tx,null,
                identityReady:(row,sale)=>nativeRows.Add(row.Id,(row,sale))).GetAwaiter().GetResult();
            if(projected is null || projected.MoneyFromStages==historical || nativeRows.Count!=ids.Length ||
                historical && !EstimateReader.SameFinancialReuseTerms(document,projected))return null;
            var changes=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteValue NativePrice,SqlWriteAppliedChange Price,SqlWriteAppliedChange Formulas)>();
            foreach(var (id,effects) in verified.Values)
            {
                token.ThrowIfCancellationRequested();
                var (price,map)=effects;
                if(!nativeRows.TryGetValue(id,out var native) ||
                    !prior.Original.Graph.Cells.TryGetValue(price.Target,out var beforePrice) || !beforePrice.Equals(price.Before) ||
                    !prior.Original.Graph.Cells.TryGetValue(map.Target,out var beforeMap) || !beforeMap.Equals(map.Before) ||
                    !verified.Financial.Original.Graph.Cells.TryGetValue(price.Target,out var terminalPrice) || !terminalPrice.Equals(price.After) ||
                    !verified.Financial.Original.Graph.Cells.TryGetValue(map.Target,out var terminalMap) || !terminalMap.Equals(map.After))return null;
                if(historical)
                {
                    var graph=verified.Financial.Original.Graph.Cells;
                    bool Native(string field,SqlWriteValue value)=>graph.TryGetValue(new(SqlWriteEntity.Position,id,field),out var actual) && actual.Equals(value);
                    if(native.Row is not {Parent:null,StageSource:null,Outside:false} || SqlEstimateIdentityOriginal.Summary(native.Row) ||
                        !Native("system_id",SqlWriteValue.From(native.Row.System)) || !Native("name",native.Row.Name) || !Native("unit",native.Row.Unit) ||
                        !Native("qty",native.Row.Quantity) || !native.Sale.Equals(price.After) || !native.Row.Formulas.Equals(map.After))return null;
                }
                changes.Add((native.Row,native.Sale,price,map));
            }
            var advancedIdentity=identity?.AfterOwnAddressedLinkedSales(nonce,owner,changes);
            if(!historical && advancedIdentity is null)return null;

            // Retain every unedited display field byte for byte. The decoder
            // already recalculated the affected line, section and contract sums.
            var oldRows=document.PositionsInOrder.Where(r=>verified.Values.ContainsKey(r.Id)).ToDictionary(r=>r.Id);
            var count=0;
            Dictionary<(long Id,string Field),SqlScopedNumericCell>? numbers=null;
            foreach(var row in projected.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(!verified.Values.TryGetValue(row.Id,out var effects))continue;
                if(!oldRows.TryGetValue(row.Id,out var old) || old.IsSub || old.OutOfKp || old.IsAreaSummary || old.ParentPositionId is not null ||
                    old.Price!=Amount(effects.Price.Before) || old.Formulas!=(effects.Formulas.Before.Value as string??"") ||
                    row.Price!=Amount(effects.Price.After) || row.Formulas!=(effects.Formulas.After.Value as string??"") ||
                    (row with {Price=old.Price,Amount=old.Amount,Formulas=old.Formulas})!=old)return null;
                count++;
                if(sparse.Cells.Numbers.TryGetValue((row.Id,"price"),out var cell))
                {
                    var beforeToken=SqlFormulaKeyEvidence.Read(effects.Formulas.Before,"price");
                    var afterToken=SqlFormulaKeyEvidence.Read(effects.Formulas.After,"price");
                    if(cell.ContractId!=contract || cell.PositionId!=row.Id || cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch ||
                        cell.Field!=SqlPositionNumericField.SalePrice || !cell.Value.Equals(effects.Price.Before) ||
                        !cell.FormulaEvidence.Equals(beforeToken))return null;
                    (numbers??=new(sparse.Cells.Numbers))[(row.Id,"price")]=new(cell.Identity,cell.Field,effects.Price.After,afterToken);
                }
            }
            if(count!=ids.Length || oldRows.Count!=ids.Length)return null;
            return (new(projected,metadata,advancedIdentity,verified.Financial,verified.Operations),
                numbers is null?sparse.Cells:sparse.Cells with {Numbers=numbers});
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException or ArgumentException)
        {return null;}

        static decimal Amount(SqlWriteValue value)=>value.Value is double amount?Money.FromDouble(amount):0m;
    }

    private static bool MatchesFinancialRootDisplay(EstimateRow row,SqlEstimateIdentityOriginal.Row native,SqlMaterialMarkupOriginal operand)=>
        operand.Sale.Identity.SystemId==native.System && operand.Sale.Identity.PositionId==native.Id &&
        operand.Sale.Identity.Name.Equals(native.Name) && operand.Sale.Identity.Unit.Equals(native.Unit) &&
        operand.Sale.Identity.CatalogId.Equals(native.Catalog) && operand.Sale.Formulas.Equals(native.Formulas) &&
        operand.Quantity is {} qty && qty.Equals(native.Quantity) && row.Name==(native.Name.Value as string??"") &&
        row.Unit==(native.Unit.Value as string??"") && row.Formulas==(native.Formulas.Value as string??"") &&
        row.Qty==(native.Quantity.Value is double quantity?Money.FromDouble(quantity):0m) &&
        row.Price==(operand.Sale.Price.Value is double sale?Money.FromDouble(sale):0m) &&
        (operand.WorkPrice is not {} work || row.MatchesNativeNumber("work_price",work) &&
            row.WorkPrice==(work.Value is double rate?Money.FromDouble(rate):(decimal?)null));

    private static (CompanyScalarSparse Sparse,ScopedCells Cells)? TryProjectOwnFinancialRootRead(
        SqlConnection conn,SqlTransaction tx,string nonce,int contract,SqlWriteFeedCursor floor,SqlWriteFeedCursor cursor,
        CellReadback sparse,SqlEstimateIdentityOriginal? identity,ScopedFinancialBasis prior,
        OwnFinancialRootRead verified,Guid session,CancellationToken token)
    {
        bool selectedSaleHistory=verified.HistoryPage is not null && verified.Writes is [var history] &&
            history.Command.OwnFinancialSaleHistoryValue(history.Receipt,session) is not null;
        (CompanyScalarSparse Sparse,ScopedCells Cells)? Refused(string stage)
        {
            if(selectedSaleHistory)StartupTrace.Mark("p0_native_selected_sale_history_project_"+stage+"_refused");
            if(verified.SummarySameQuantityIdentity is not null)StartupTrace.Mark("p1_summary_same_qty_history_project_"+stage+"_refused");
            return null;
        }
        if(identity is not {EstimateCells:true} || identity.Nonce!=nonce || identity.Owner!=prior.Original.Identity ||
            identity.Owner!=verified.Financial.Original.Identity || verified.Operands.Count!=verified.Effects.Last.Count) return Refused("owner");
        try
        {
            if(SqlSectionOrderOriginal.ReadRenameOrderIdentityWithGeneratedSlot(conn,tx,contract,token)!=identity.Owner) return Refused("native_owner");
            var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
            var document=sparse.Document;
            if(metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null} ||
                !SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,identity.Owner,floor) ||
                metadata.Title!=document.Title || metadata.KindTitle!=document.KindTitle || metadata.KpPhase!=document.KpPhase) return Refused("metadata");

            // Both native price kinds retain the exact identity, quantities and
            // raw formula map; only a sale price changes client totals.
            bool MatchesRow(EstimateRow row,SqlEstimateIdentityOriginal.Row native)=>
                !identity.HasChildren(native.Id)&&native.Manual.Value is null&&!SqlEstimateIdentityOriginal.Summary(native)&&
                verified.Operands.TryGetValue(native.Id,out var operand)&&MatchesFinancialRootDisplay(row,native,operand);

            // Internal cost notes are not EstimateRow.Note. Retain their exact
            // typed postimage separately without touching client totals.
            var estimateNotes=verified.Notes?.Where(p=>p.Value.Field=="note").ToDictionary(p=>p.Key,p=>p.Value);
            var materialNotes=verified.Notes?.Where(p=>p.Value.Field=="cost_note").ToArray()??[];
            ScopedCells WithMaterialNotes(ScopedCells cells)
            {
                if(materialNotes.Length==0)return cells;
                var text=new Dictionary<(long,string),SqlNoteWriteBaseline>(cells.AdditionalText);
                foreach(var (id,note) in materialNotes)text[(id,note.Field)]=note;
                return cells with {AdditionalText=text};
            }
            // All native target postimages are exact before any retained client
            // display or sparse row decoder can be reused.
            foreach(var value in verified.Values.Values)
                if(!prior.Original.Graph.Cells.TryGetValue(value.Target,out var original) || !original.Equals(value.Before) ||
                    !verified.Financial.Original.Graph.Cells.TryGetValue(value.Target,out var terminal) || !terminal.Equals(value.After) ||
                    FinancialRootOperand(verified.Operands[value.Target.Id],value.Target.Field) is not {} actual ||
                    !actual.Equals(value.After))return Refused("postimage");

            if(verified.SummarySameQuantityIdentity is {} selectedQtyIdentity &&
                (!ReferenceEquals(sparse.FinancialIdentitySource,selectedQtyIdentity) || !ReferenceEquals(identity,selectedQtyIdentity) ||
                 verified.Writes is not [var qtyHistory] || qtyHistory.Command.OwnFinancialSummarySameQuantityHistoryValue(qtyHistory.Receipt,session) is null ||
                 verified.Values.Count!=1 || verified.FormulaMaps.Count!=1))return Refused("same_qty_owner");
            var numericIds=verified.Values.Keys.Where(t=>!IsFinancialPlanningField(t.Field)).Select(t=>t.Id).ToHashSet();
            var workOnly=verified.Effects.Last.Keys.Where(id=>!numericIds.Contains(id)).ToHashSet();
            var workSeen=new HashSet<long>();
            if(workOnly.Count!=0)
            foreach(var row in CostRowPreview.IndexedCandidatesOrAll(document.PositionsInOrder,workOnly,r=>r.Id))
            {
                token.ThrowIfCancellationRequested();
                if(!workOnly.Contains(row.Id))continue;
                if(!workSeen.Add(row.Id) || !identity.Rows.TryGetValue(row.Id,out var native) || native is not {Parent:null,StageSource:null,Outside:false} ||
                    row.IsSub || row.OutOfKp || row.IsAreaSummary || row.SystemId!=native.System || row.ParentPositionId is not null ||
                    !MatchesRow(row,native) || verified.FormulaMaps.ContainsKey(row.Id) ||
                    row.PurchasePrice!=(verified.Operands[row.Id].Plan.Price.Value is double plan?Money.FromDouble(plan):(decimal?)null))return null;
                foreach(var field in new[]{"qty","price","purchase_price","formulas"})
                {
                    var key=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,field);
                    if(!prior.Original.Graph.Cells.TryGetValue(key,out var before) ||
                        !verified.Financial.Original.Graph.Cells.TryGetValue(key,out var after) || !before.Equals(after) ||
                        FinancialRootOperand(verified.Operands[row.Id],field) is not {} exact || !exact.Equals(after))return null;
                }
            }
            if(!workSeen.SetEquals(workOnly))return null;
            ScopedCells? AdvanceWork(ScopedCells cells)
            {
                Dictionary<(long,string),SqlScopedNumericCell>? numbers=null;
                foreach(var delta in verified.Values.Values.Where(d=>IsFinancialPlanningField(d.Target.Field)))
                {
                    if(!cells.Numbers.TryGetValue((delta.Target.Id,delta.Target.Field),out var cell))continue;
                    var field=delta.Target.Field=="work_cost"?SqlPositionNumericField.WorkCost:SqlPositionNumericField.WorkSell;
                    if(cell.Field!=field || cell.ContractId!=contract || cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch ||
                        cell.PositionId!=delta.Target.Id || cell.FormulaEvidence.Value is not null || !cell.Value.Equals(delta.Before) ||
                        !SqlPlainPositionRead.SameIdentity(cell.Identity,verified.Operands[delta.Target.Id].Plan.Identity))return null;
                    (numbers??=new(cells.Numbers))[(delta.Target.Id,delta.Target.Field)]=new(cell.Identity,field,delta.After,cell.FormulaEvidence);
                }
                return numbers is null?cells:cells with {Numbers=numbers};
            }
            // Work is private planning only. Preserve the exact parent document,
            // rows and identity; no client sparse SQL or sums are necessary.
            if(workOnly.Count!=0 && numericIds.Count==0 && estimateNotes is not {Count:>0})
            {
                var cells=AdvanceWork(WithMaterialNotes(sparse.Cells));
                return cells is null?null:(new(document,metadata,identity,verified.Financial,verified.Operations),cells);
            }
            // Purchase-only (with an independent planning tail) keeps the same
            // existing no-client-sum projection as addressed linked purchase.
            if(verified.Values.Values.All(v=>v.Target.Field=="purchase_price" || IsFinancialPlanningField(v.Target.Field)) &&
                (!verified.Writes.Any(w=>w.Command.OwnsFinancialRateKey) ||
                    verified.Writes.All(w=>!w.Command.OwnsFinancialRateKey || w.Command.OwnsFinancialPlanClear(w.Receipt,session)) &&
                    verified.Values.Values.Where(v=>v.Target.Field=="purchase_price").All(v=>
                        verified.FormulaMaps.TryGetValue(v.Target.Id,out var planMap) && planMap.Before.Equals(planMap.After) &&
                        SqlFormulaKeyEvidence.Read(planMap.Before,"purchase_price").Value is null &&
                        verified.Operands.TryGetValue(v.Target.Id,out var nativePlan) && nativePlan.Fact.Value is null)))
            {
                var purchase=ProjectOwnPurchaseReadback(sparse,identity,prior,metadata,cursor,verified.Financial.Original,
                    verified.Values.Values.Where(v=>v.Target.Field=="purchase_price").ToDictionary(v=>v.Target.Id),verified.Operations,estimateNotes,MatchesRow,token,
                    noteNative:estimateNotes is null?null:(id,note)=>prior.FinancialRoots?.MatchesNoteNative(prior.Original,id,note)==true);
                if(purchase is not {} result || AdvanceWork(WithMaterialNotes(result.Cells)) is not {} cells)return null;
                return (result.Sparse,cells);
            }

            // Sale prices and quantity affect client sums and system headers. Use the
            // existing canonical sparse row/totals reader once for the WHOLE
            // affected set; do not calculate percentages or rounding here.
            var ids=numericIds.Concat(estimateNotes?.Keys??Enumerable.Empty<long>()).Distinct().ToArray();
            var nativeRows=new Dictionary<long,(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Sale)>(ids.Length);
            var projected=EstimateReader.ReadSparseSqlAsync(conn,contract,document,ids,token,tx,null,
                identityReady:(row,sale)=>nativeRows.Add(row.Id,(row,sale))).GetAwaiter().GetResult();
            if(projected is null || !EstimateReader.SameFinancialReuseTerms(document,projected) ||
                document.SmrMode=="systems" && projected.Totals.Smr!=document.Totals.Smr ||
                nativeRows.Count!=ids.Length) return Refused("sparse_rows");
            // The native row reader also decoded the exact quantity and raw
            // formula map. Advance the complete identity original only after
            // all changed roots agree with their typed receipt and the same
            // material operand batch; no inferred JSON or per-row clone.
            var formulaMaps=verified.FormulaMaps;
            var quantities=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange Quantity,SqlWriteAppliedChange Formulas)>();
            var rateChanges=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange? Quantity,
                SqlMaterialMarkupOriginal Operand,IReadOnlyList<SqlWriteAppliedChange> Rates,SqlWriteAppliedChange Formulas)>();
            foreach(var id in numericIds)
            {
                token.ThrowIfCancellationRequested();
                if(!nativeRows.TryGetValue(id,out var native) ||
                    !identity.Rows.TryGetValue(id,out var old) ||
                    !verified.Operands.TryGetValue(id,out var operand) ||
                    operand.Quantity is not {} nativeQuantity || !nativeQuantity.Equals(native.Row.Quantity) ||
                    !native.Sale.Equals(operand.Sale.Price) ||
                    !operand.Plan.Formulas.Equals(native.Row.Formulas) || !formulaMaps.TryGetValue(id,out var rawMap) ||
                    !old.Formulas.Equals(rawMap.Before) || !native.Row.Formulas.Equals(rawMap.After))return Refused("row_raw");
                if(verified.SummarySameQuantityIdentity is not null &&
                    !verified.Writes[0].Command.MatchesSummarySameQuantityHistoryIdentity(verified.Writes[0].Receipt,session,identity,old,native.Row))
                    return Refused("same_qty_raw_identity");
                verified.Values.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var qty);
                var rates=new List<SqlWriteAppliedChange>(3);
                foreach(var field in new[]{"price","purchase_price","work_price"})
                    if(verified.Values.TryGetValue(new(SqlWriteEntity.Position,id,field),out var rate))rates.Add(rate);
                if(rates.Count!=0 && (!rawMap.Before.Equals(rawMap.After) ||
                    rates.Any(rate=>rate.Target.Field=="work_price")))
                {
                    rateChanges.Add((native.Row,qty,operand,rates,rawMap));
                }
                else if(qty is not null &&
                    (!qty.Before.Equals(qty.After) || !rawMap.Before.Equals(rawMap.After)))
                    quantities.Add((native.Row,qty,rawMap));
                else if(old!=native.Row || !rawMap.Before.Equals(rawMap.After))
                {
                    if(selectedSaleHistory && StartupTrace.LiveInputEnabled)
                    {
                        // Fixed field names only, never raw values or IDs.
                        if(!old.Price.Equals(native.Row.Price))StartupTrace.Mark("p0_native_selected_sale_history_project_identity_price_diff");
                        if(!old.Purchase.Equals(native.Row.Purchase))StartupTrace.Mark("p0_native_selected_sale_history_project_identity_purchase_diff");
                        if(!old.Order.Equals(native.Row.Order))StartupTrace.Mark("p0_native_selected_sale_history_project_identity_order_diff");
                        if(!old.Quantity.Equals(native.Row.Quantity))StartupTrace.Mark("p0_native_selected_sale_history_project_identity_quantity_diff");
                        if(!old.Formulas.Equals(native.Row.Formulas))StartupTrace.Mark("p0_native_selected_sale_history_project_identity_map_diff");
                        if(!old.Name.Equals(native.Row.Name) || !old.Unit.Equals(native.Row.Unit) || !old.Catalog.Equals(native.Row.Catalog))
                            StartupTrace.Mark("p0_native_selected_sale_history_project_identity_label_diff");
                        if(!old.Manual.Equals(native.Row.Manual) || !old.Extra.Equals(native.Row.Extra))
                            StartupTrace.Mark("p0_native_selected_sale_history_project_identity_area_diff");
                        if(old.WorkScalarsCaptured!=native.Row.WorkScalarsCaptured || !old.WorkCost.Equals(native.Row.WorkCost) ||
                            !old.WorkSell.Equals(native.Row.WorkSell))
                            StartupTrace.Mark("p0_native_selected_sale_history_project_identity_work_diff");
                        if(old.Parent!=native.Row.Parent || old.System!=native.Row.System || old.StageSource!=native.Row.StageSource ||
                            old.Outside!=native.Row.Outside || old.SourceOwner!=native.Row.SourceOwner)
                            StartupTrace.Mark("p0_native_selected_sale_history_project_identity_structure_diff");
                    }
                    return Refused("identity");
                }
            }
            var advancedIdentity=quantities.Count==0?identity:identity.AfterOwnFinancialRootQuantities(nonce,identity.Owner,quantities);
            if(advancedIdentity is not null && rateChanges.Count!=0)
            {
                // Only the terminal actual purchase receipt for a root grants SQL NULL.
                // An earlier clear followed by another write cannot prove that terminal.
                var ownedPlanClears=verified.Writes.Select(w=>(w.Command,w.Receipt,Delta:w.Command.OwnFinancialRootValue(w.Receipt,session)))
                    .Where(w=>w.Delta is {Target.Field:"purchase_price"}).GroupBy(w=>w.Delta!.Target.Id)
                    .Select(g=>g.Last()).Where(w=>w.Command.OwnsFinancialPlanClear(w.Receipt,session)).Select(w=>w.Delta!.Target.Id).ToHashSet();
                advancedIdentity=advancedIdentity.AfterOwnFinancialRootRates(nonce,identity.Owner,rateChanges,ownedPlanClears:ownedPlanClears);
            }
            if(advancedIdentity is null)return Refused("advance_identity");
            // The projected rows are still based on the exact retained layout.
            // Compare the visible postimage to the same native price operands.
            var count=0;
            foreach(var row in projected.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(!numericIds.Contains(row.Id))continue;
                var native=nativeRows[row.Id].Row;
                var operand=verified.Operands[row.Id];
                if(row.IsSub || row.OutOfKp || row.IsAreaSummary || row.ParentPositionId is not null ||
                    row.SystemId!=native.System || !MatchesRow(row,native) ||
                    row.PurchasePrice!=(operand.Plan.Price.Value is double plan?Money.FromDouble(plan):(decimal?)null))
                    return Refused("visible_postimage");
                count++;
            }
            if(count!=numericIds.Count)return Refused("visible_membership");
            // Do not retain any stale numeric original if another admitted
            // editing route also reads this native column.
            Dictionary<(long Id,string Field),SqlScopedNumericCell>? numbers=null;
            foreach(var value in verified.Values.Values)
            {
                if(IsFinancialPlanningField(value.Target.Field))continue;
                var id=value.Target.Id;
                if(!sparse.Cells.Numbers.TryGetValue((id,value.Target.Field),out var cell))continue;
                var field=value.Target.Field switch {
                    "price"=>SqlPositionNumericField.SalePrice,"qty"=>SqlPositionNumericField.Quantity,
                    "work_price"=>SqlPositionNumericField.WorkPrice,_=>SqlPositionNumericField.PurchasePrice};
                var priorToken=SqlWriteValue.From(null);var nextToken=priorToken;
                if(field is SqlPositionNumericField.Quantity or SqlPositionNumericField.WorkPrice ||
                    verified.Writes.Any(w=>w.Command.OwnsFinancialRateKey))
                {
                    if(!formulaMaps.TryGetValue(id,out var rawMap))return Refused("cell_map");
                    priorToken=SqlFormulaKeyEvidence.Read(rawMap.Before,value.Target.Field);
                    nextToken=SqlFormulaKeyEvidence.Read(rawMap.After,value.Target.Field);
                    if(field==SqlPositionNumericField.Quantity && nextToken.Value is not null)return null;
                }
                if(cell.ContractId!=contract || cell.PositionId!=id || cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch ||
                    cell.Field!=field || !cell.FormulaEvidence.Equals(priorToken) || !cell.Value.Equals(value.Before))return Refused("cell_before");
                (numbers??=new(sparse.Cells.Numbers))[(id,value.Target.Field)]=new(cell.Identity,cell.Field,value.After,nextToken);
            }
            Dictionary<long,SqlNoteWriteBaseline>? notes=null;
            if(estimateNotes is {} changedNotes)
            {
                var beforeRows=document.PositionsInOrder.Where(r=>changedNotes.ContainsKey(r.Id)).ToDictionary(r=>(long)r.Id);
                var afterRows=projected.PositionsInOrder.Where(r=>changedNotes.ContainsKey(r.Id)).ToDictionary(r=>(long)r.Id);
                foreach(var (id,note) in changedNotes)
                {
                    if(!nativeRows.TryGetValue(id,out var native) || !identity.Rows.TryGetValue(id,out var old) || native.Row!=old ||
                        !sparse.Cells.Notes.TryGetValue(id,out var original) || !beforeRows.TryGetValue(id,out var before) ||
                        !afterRows.TryGetValue(id,out var after) || before.Note!=(original.OriginalNote.Value as string??"") ||
                        after.Note!=(note.OriginalNote.Value as string??"") || prior.FinancialRoots?.MatchesNoteNative(prior.Original,id,note)!=true)return null;
                    (notes??=new(sparse.Cells.Notes))[id]=note;
                }
            }
            var advancedCells=AdvanceWork(WithMaterialNotes(numbers is null && notes is null?sparse.Cells:sparse.Cells with
                {Numbers=numbers is null?sparse.Cells.Numbers:numbers,Notes=notes is null?sparse.Cells.Notes:notes}));
            return advancedCells is null?Refused("advance_cells"):(new(projected,metadata,advancedIdentity,verified.Financial,verified.Operations),advancedCells);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return Refused("exception_"+ex.GetType().Name);}
    }

}
