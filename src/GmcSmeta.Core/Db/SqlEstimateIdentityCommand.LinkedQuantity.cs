using System.Collections.Frozen;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Only the explicit linked-root quantity factory uses this proof. None of the
    // old company, component, stage-allocation or area routes acquires admission.
    private readonly LinkedQuantitySeries? linkedQuantity;
    internal bool IsLinkedIndependentQuantity => linkedQuantity is not null;
    internal bool IsLinkedRestCopyQuantity => linkedQuantity is {} series && selected is [var id] && series.HasRestCopy(id);

    internal sealed class LinkedQuantitySeries
    {
        private readonly SqlEstimateIdentityOriginal identity;
        private readonly SqlFinancialGraphOriginal financial;
        private readonly EstimateDocument document;
        private readonly SqlWriteFeedCursor floor;
        private readonly long fixedStage;
        private readonly double fixedSum;
        internal bool FromOwnReadback {get;private init;}
        private readonly FrozenDictionary<long,EstimateRow> roots;
        private FrozenDictionary<long,LinkedRestCopyWitness>? restCopies {get;init;}
        private FrozenSet<string>? restKinds {get;init;}
        internal bool HasRestCopies=>restCopies is not null;
        internal bool HasRestCopy(long id)=>restCopies?.ContainsKey(id)==true;
        internal long? MixedHistoryCopy(long id)=>restCopies?.GetValueOrDefault(id)?.Copy;

        // Native witness export for one complete linked Work group. No
        // new writer can be prepared from this read-only export alone.
        internal LinkedRestCopyWitness[]? CaptureLinkedSystemWorkPairs(SqlEstimateIdentityOriginal displayed,
            SqlFinancialGraphOriginal original,EstimateDocument current,SqlWriteFeedCursor cursor,IReadOnlyList<long> ids)
        {
            if(!ReferenceEquals(displayed,identity)||!ReferenceEquals(original,financial)||!ReferenceEquals(current,document)||
                !ReferenceEquals(cursor,floor)||restCopies is null||ids.Count is <2 or >8||ids.Distinct().Count()!=ids.Count)return null;
            var pairs=new List<LinkedRestCopyWitness>(ids.Count);
            foreach(var id in ids)
                if(!roots.TryGetValue(id,out var row)||!CanReserve(displayed,original,current,cursor,row)||
                    !restCopies.TryGetValue(id,out var proof)||!proof.IsNativeFor(original,cursor,id)||
                    !displayed.Rows.TryGetValue(id,out var native)||!proof.MatchesIdentity(native))return null;
                else pairs.Add(proof);
            return pairs.SelectMany(p=>new[]{p.Root,p.Copy}).Distinct().Count()==2*pairs.Count?pairs.ToArray():null;
        }
        internal bool MayHaveCopiedRoot(CancellationToken token)
        {
            var topology=financial.Graph.LinkedTopology(token);
            foreach(var row in document.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(PhysicalRoot(row)&&!roots.ContainsKey(row.Id)&&topology.Incoming(row.Id).Count==1)return true;
            }
            return false; // no graph-local candidate; never treated as proof of global absence
        }

        // Merge only the two disjoint cohorts actually proved by the native
        // readers on this exact opening. No new proof from an absent graph edge.
        internal LinkedQuantitySeries? WithUncopiedOpening(LinkedQuantitySeries plain)
        {
            if(restCopies is null || restKinds is null || restCopies.Count!=roots.Count || plain.HasRestCopies ||
                FromOwnReadback || plain.FromOwnReadback || !ReferenceEquals(identity,plain.identity) || !ReferenceEquals(financial,plain.financial) ||
                !ReferenceEquals(document,plain.document) || !ReferenceEquals(floor,plain.floor) || fixedStage!=plain.fixedStage || fixedSum!=plain.fixedSum ||
                restCopies.Values.Any(p=>plain.roots.ContainsKey(p.Root)||plain.roots.ContainsKey(p.Copy)))return null;
            return new(identity,financial,document,floor,fixedStage,fixedSum,roots.Concat(plain.roots).ToDictionary())
                {restCopies=restCopies,restKinds=restKinds};
        }

        private LinkedQuantitySeries(SqlEstimateIdentityOriginal identity,SqlFinancialGraphOriginal financial,
            EstimateDocument document,SqlWriteFeedCursor floor,long fixedStage,double fixedSum,Dictionary<long,EstimateRow> roots)
            => (this.identity,this.financial,this.document,this.floor,this.fixedStage,this.fixedSum,this.roots)=
                (identity,financial,document,floor,fixedStage,fixedSum,roots.ToFrozenDictionary());

        internal static bool Owner(SqlSectionIdentity owner) => owner is {Schema32Fixture:true,Kind:"kp",CompanyId:>0,
            AgreementId:null,BaseContractId:null,StageOf:null,Locked:false,Form:"" or "kp",AnnexNumber:""};

        internal static bool TryFixedStage(SqlLinkedFinancialGraph.Snapshot graph,SqlSectionIdentity owner,
            CancellationToken token,out long stage,out double sum)
        {
            var cells=graph.Cells;
            SqlWriteValue? Cell(SqlWriteEntity entity,long id,string field)=>cells.GetValueOrDefault(new(entity,id,field));
            bool Is(SqlWriteEntity entity,long id,string field,object? value)=>Cell(entity,id,field)?.MatchesNative(value)==true;
            const SqlWriteEntity C=SqlWriteEntity.Contract;
            // Keep one exact locked non-rest target. Quantity DML never refreshes
            // stage price or money. The witness is held (not changed) through ACK.
            stage=0;sum=0;
            foreach(var (key,value) in cells)
            {
                token.ThrowIfCancellationRequested();
                if(key.Entity==C && key.Field=="stage_of" && key.Id!=owner.ContractId && value.MatchesNative(owner.ContractId) &&
                    Is(C,key.Id,"kind","kp") && Is(C,key.Id,"object_id",owner.ObjectId) && Is(C,key.Id,"stage_rest",false) &&
                    Is(C,key.Id,"locked",true) && Cell(C,key.Id,"stage_sum")?.Value is double target &&
                    double.IsFinite(target) && target>=0 && (stage==0 || key.Id<stage))
                {stage=key.Id;sum=target;}
            }
            return stage>0;
        }

        internal static LinkedQuantitySeries? Capture(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal identity,
            SqlFinancialGraphOriginal financial,EstimateDocument document,SqlWriteFeedCursor floor,CancellationToken token,
            SqlFeedSnapshot.OwnedProjectionCheckpoint? checkpoint=null) =>
            CaptureCore(conn,tx,identity,financial,document,floor,token,null,null,false,checkpoint);

        // Only this typed capture may add positively proved copies; the original
        // no-copy Capture and global absence predicates stay unchanged.
        internal static LinkedQuantitySeries? CaptureRestCopies(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal identity,
            SqlFinancialGraphOriginal financial,EstimateDocument document,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
            IReadOnlyList<LinkedRestCopyWitness> proofs,CancellationToken token,bool openingSubset=false)
        {
            if(!financial.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx)||!checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)||
                proofs.Count<1||proofs.Count>(openingSubset?SqlPurchasePriceKeyCommand.MaxOwnedPositions:SqlWriteQueueMode.MaxPendingCommands)||proofs.Select(p=>p.Root).Distinct().Count()!=proofs.Count||
                proofs.Any(p=>!p.IsNativeFor(financial,checkpoint.Cursor,p.Root)))return null;
            return CaptureCore(conn,tx,identity,financial,document,checkpoint.Cursor,token,proofs.ToFrozenDictionary(p=>p.Root),checkpoint.EnabledKinds.ToFrozenSet(StringComparer.Ordinal),openingSubset);
        }

        private static LinkedQuantitySeries? CaptureCore(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal identity,
            SqlFinancialGraphOriginal financial,EstimateDocument document,SqlWriteFeedCursor floor,CancellationToken token,
            FrozenDictionary<long,LinkedRestCopyWitness>? restCopies,FrozenSet<string>? restKinds,bool openingSubset,
            SqlFeedSnapshot.OwnedProjectionCheckpoint? checkpoint=null)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var owner=identity.Owner;
            if (!identity.EstimateCells || !financial.EstimateCells || financial.SummaryLink is not null ||
                !Owner(owner) || identity.Nonce!=financial.FixtureNonce || owner!=financial.Identity ||
                owner.ContractId!=financial.Graph.OwnerId || owner.ContractId!=document.ContractId || document.Form!=owner.Form ||
                floor.IsPartial || floor.ProtocolEpoch!=owner.ProtocolEpoch || document.Locked || !document.MoneyFromStages ||
                document.SmrMode!="sum" || document.RoundRows is null || document.Positions!=document.PositionsInOrder.Count ||
                !financial.Graph.HasOtherContract || financial.AddressedPurchases is not {} purchases) return null;
            var cells=financial.Graph.Cells;
            SqlWriteValue? Cell(SqlWriteEntity entity,long id,string field)=>cells.GetValueOrDefault(new(entity,id,field));
            bool Is(SqlWriteEntity entity,long id,string field,object? value)=>Cell(entity,id,field)?.MatchesNative(value)==true;
            const SqlWriteEntity C=SqlWriteEntity.Contract,P=SqlWriteEntity.Position,S=SqlWriteEntity.System;
            if(!Is(C,owner.ContractId,"smr_mode","sum"))return null;
            if(!TryFixedStage(financial.Graph,owner,token,out long stage,out double sum))return null;
            // Reuse the already-decoded row originals. Only linked-root absence
            // predicates absent from those originals need this bounded ID reader.
            if(restCopies is not null&&restCopies.Values.Any(p=>p.FixedStage!=stage||p.FixedSum!=sum))return null;
            // Every possible no-copy displayed root has an already decoded
            // *positive* incoming edge in the same complete native Snapshot.
            // No absence is inferred from the owner graph. A mixed, missing,
            // stale or unsealed source still uses the original global SQL.
            if(restCopies is null&&checkpoint is {} sealedCheckpoint&&ReferenceEquals(sealedCheckpoint.Cursor,floor)&&
                sealedCheckpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)&&sealedCheckpoint.IsLinkedReadIn(tx)&&financial.IsLinkedReadIn(tx)&&
                PositiveNoCopyExclusion(financial.Graph,document,token))
            {
                StartupTrace.Mark("estimate_scoped_linked_no_copy_sql_excluded");return null;
            }
            var eligible=restCopies is null?ReadIds(conn,tx,owner,stage,sum,null,token):restCopies.Keys.ToHashSet();
            if(eligible is null || eligible.Count==0)return null;
            var roots=new Dictionary<long,EstimateRow>();
            foreach(var row in document.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                long id=row.Id;
                if(!eligible.Contains(id) || !PhysicalRoot(row) || !identity.Supports(id,"qty") || identity.HasChildren(id) ||
                    !identity.Rows.TryGetValue(id,out var native) || native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} ||
                    native.Manual.Value is not null || native.System!=row.SystemId || !PlainExtra(native.Extra) ||
                    !purchases.TryGetValue(id,out var purchase) || !purchase.MatchesDisplay(financial,id,row.SystemId,row.Name,row.Unit) ||
                    !Is(S,row.SystemId,"contract_id",owner.ContractId) || !Is(S,row.SystemId,"stage_sys_src",null) ||
                    !Is(P,id,"parent_id",null) || !Is(P,id,"stage_src",null) || !Is(P,id,"out_of_kp",false) ||
                    Cell(P,id,"qty")?.Equals(native.Quantity)!=true || Cell(P,id,"formulas")?.Equals(native.Formulas)!=true ||
                    (native.Formulas.Value as string??"")!=row.Formulas) continue;
                if(restCopies is not null && (!restCopies.TryGetValue(id,out var rest) ||
                    !rest.MatchesIdentity(native) || row.NativeReadValues is not {} raw ||
                    !raw.MatchesSaleBefore("qty",native.Quantity) || Cell(P,id,"price") is not {} rawPrice ||
                    !raw.MatchesSaleBefore("price",rawPrice)))continue;
                try
                {
                    if(!MatchesAmount(native.Quantity,row.Qty) || Cell(P,id,"price") is not {} price ||
                        Cell(P,id,"work_price") is not {} work || !MatchesAmount(price,row.Price) ||
                        !MatchesAmount(work,row.WorkPrice??0m) || row.Amount!=Money.Amount(row.Qty,row.Price) ||
                        SqlFormulaKeyEvidence.Read(native.Formulas,"qty").Value is not null)continue;
                    if(!roots.TryAdd(id,row))return null;
                }
                catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException) { }
            }
            if(roots.Count==0||restCopies is not null&&!openingSubset&&roots.Count!=restCopies.Count)return null;
            var captured=restCopies is not null&&roots.Count!=restCopies.Count?restCopies.Where(p=>roots.ContainsKey(p.Key)).ToFrozenDictionary():restCopies;
            return new(identity,financial,document,floor,stage,sum,roots){restCopies=captured,restKinds=restKinds};
        }

        // Common physical candidate superset for both native capture routes.
        internal static bool PhysicalRoot(EstimateRow row) => row.Id>0&&row.SystemId>0&&!row.IsSystem&&!row.IsSub&&
            row.ParentPositionId is null&&!row.OutOfKp&&!row.IsAreaSummary&&row.AreaManual is null;

        // Pure negative conclusion; the caller must own the complete native
        // graph and checkpoint seals. Every candidate must be an exact root
        // of this owner AND have a known incoming edge. One unknown candidate
        // means the ordinary global no-copy query is still required.
        internal static bool PositiveNoCopyExclusion(SqlLinkedFinancialGraph.Snapshot graph,EstimateDocument document,CancellationToken token=default)
        {
            if(graph.OwnerId!=document.ContractId||!graph.HasOtherContract||document.Positions<1||document.Positions!=document.PositionsInOrder.Count)return false;
            var topology=graph.LinkedTopology(token);
            bool any=false;
            foreach(var row in document.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(!PhysicalRoot(row))continue;
                any=true;
                bool Is(SqlWriteEntity entity,long id,string field,object? value)=>graph.Cells.TryGetValue(new(entity,id,field),out var cell)&&cell.MatchesNative(value);
                if(!Is(SqlWriteEntity.Position,row.Id,"system_id",(long)row.SystemId)||
                    !Is(SqlWriteEntity.Position,row.Id,"parent_id",null)||!Is(SqlWriteEntity.Position,row.Id,"stage_src",null)||
                    !Is(SqlWriteEntity.System,row.SystemId,"contract_id",(long)document.ContractId)||topology.Incoming(row.Id).Count==0)return false;
            }
            return any;
        }

        private static bool MatchesAmount(SqlWriteValue native,decimal shown) => shown>=0 && (native.Value switch
        {null=>shown==0m,double x when double.IsFinite(x) && x>=0=>Money.FromDouble(x)==shown,_=>false});

        internal static bool PlainExtra(SqlWriteValue extra)
        {
            if(extra.Value is null)return true;
            if(extra.Value is not string text)return false;
            if(string.IsNullOrWhiteSpace(text))return true;
            try
            {
                using var json=JsonDocument.Parse(text);
                return json.RootElement.ValueKind==JsonValueKind.Object &&
                    (!json.RootElement.TryGetProperty("m2",out var area) || area.ValueKind==JsonValueKind.Null);
            }
            catch(JsonException){return false;}
        }

        internal bool CanReserve(SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal basis,
            EstimateDocument displayed,SqlWriteFeedCursor cursor,EstimateRow row) =>
            ReferenceEquals(original,identity) && ReferenceEquals(basis,financial) && ReferenceEquals(displayed,document) &&
            ReferenceEquals(cursor,floor) && roots.TryGetValue(row.Id,out var confirmed) && ReferenceEquals(confirmed,row);

        // Return only an exact already-native rest-copy witness bound to the
        // real mounted parent row, not a graph-local guessed copy identity.
        internal LinkedRestCopyWitness? PlanningWorkWitness(SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal basis,
            EstimateDocument displayed,SqlWriteFeedCursor cursor,EstimateRow row,string field)
        {
            if(field is not ("work_cost" or "work_sell") || !CanReserve(original,basis,displayed,cursor,row) ||
                restCopies?.GetValueOrDefault(row.Id) is not {} proof || !proof.IsNativeFor(basis,cursor,row.Id) ||
                !original.Rows.TryGetValue(row.Id,out var identityRow) || !proof.MatchesIdentity(identityRow))return null;
            return proof;
        }

        internal bool TryLiteral(SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal basis,
            EstimateDocument displayed,SqlWriteFeedCursor cursor,EstimateRow row,string input,
            [NotNullWhen(true)] out SqlWriteChange? change)
        {
            change=null;
            if(!CanReserve(original,basis,displayed,cursor,row) || string.IsNullOrWhiteSpace(input) ||
                input.Length>32 || input.TrimStart().StartsWith('=') || NumberText.FormulaText(input) is not null) return false;
            try
            {
                var old=identity.Rows[row.Id];var formula=SqlFormulaKeyEvidence.Read(old.Formulas,"qty");
                var next=SqlPositionNumericPolicy.Prepare(SqlPositionNumericField.Quantity,old.Quantity,formula,input);
                if(formula.Value is not null || next.Formula.Value is not null || old.Quantity.Equals(next.Value) ||
                    next.Value.Value is not double quantity || !double.IsFinite(quantity) || quantity<0 ||
                    !SqlFormulaKeyEvidence.Patch(old.Formulas,"qty",formula,next.Formula).Equals(old.Formulas))return false;
                var shown=Money.FromDouble(quantity);
                _=Money.Amount(shown,row.Price); _=shown*(row.WorkPrice??0m);
                change=new(Target(row.Id,"qty"),old.Quantity,next.Value);
                return true;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException){return false;}
        }

        internal bool MatchesDisplayChange(SqlFinancialGraphOriginal basis,EstimateDocument shown,EstimateRow row,string input,SqlWriteChange change) =>
            TryLiteral(identity,basis,shown,floor,row,input,out var checkedChange) && checkedChange==change && HasDisplayOperands(row,change);

        // Only a display preimage check, never literal validation or writer admission.
        internal bool HasDisplayOperands(EstimateRow row,SqlWriteChange change) =>
            roots.TryGetValue(row.Id,out var confirmed) && ReferenceEquals(confirmed,row) && change.Target==Target(row.Id,"qty") &&
            row.NativeReadValues is {} raw && raw.MatchesSaleBefore("qty",change.Expected) &&
            financial.Graph.Cells.TryGetValue(Target(row.Id,"price"),out var price) && raw.MatchesSaleBefore("price",price);

        internal SqlEstimateIdentityCommand Prepare(SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal basis,
            EstimateDocument displayed,SqlWriteFeedCursor cursor,EstimateRow row,string input,Guid operation,Guid session)
        {
            if(!TryLiteral(original,basis,displayed,cursor,row,input,out _) || session==Guid.Empty)
                throw new SqlWriteDependencyException("Linked independent literal quantity is no longer admitted.");
            return CreateCore(original,"qty",[row.Id],input,operation,session,null,costTabRootText:false,linkedQuantity:this);
        }

        // A history ticket still uses its own original fixed-stage / no-copy SQL ranges.
        // On this displayed checkpoint, require the same exact native stage and root as well.
        internal bool CanVerifyReceipt(SqlEstimateIdentityOriginal shown,SqlFinancialGraphOriginal basis,EstimateDocument displayed,
            SqlWriteFeedCursor cursor,SqlEstimateIdentityCommand command,SqlWriteReceipt receipt,Guid session,bool single,out SqlWriteAppliedChange? change)
        {
            change=null;
            if(command.linkedQuantity is not {} captured || !ReferenceEquals(identity,shown) || !ReferenceEquals(financial,basis) ||
                !ReferenceEquals(document,displayed) || !ReferenceEquals(floor,cursor) || command.selected is not [var id] ||
                !roots.ContainsKey(id) || HasRestCopy(id)!=command.IsLinkedRestCopyQuantity || captured.fixedStage!=fixedStage || captured.fixedSum!=fixedSum ||
                captured.identity.Owner!=identity.Owner || captured.identity.Nonce!=identity.Nonce ||
                (command.previous is null ? !MatchesForwardCommand(command,shown,id) : !single) ||
                command.OwnLiteralCompanyQuantity(receipt,session,shown) is not {} delta ||
                !financial.Graph.Cells.TryGetValue(delta.Target,out var old) || !old.Equals(delta.Before))return false;
            if(restCopies?.TryGetValue(id,out var current)==true&&(captured.restCopies is not {} previousCopies||
                !previousCopies.TryGetValue(id,out var previousCopy)||!current.IsNativeFor(basis,cursor,id)||!current.SameOwnHistory(previousCopy)))return false;
            change=delta;
            return true;
        }

        // Exact same-Snapshot own window and immutable projection, not a
        // fresh read seal or a second queue. Only the dedicated Confirm
        // method can publish the copied native evidence and retained series.
        internal RestReadback? ProjectRestCopyReadback(SqlTransaction tx,SqlEstimateIdentityOriginal shown,
            SqlFinancialGraphOriginal basis,EstimateDocument displayed,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
            (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,Guid session) =>
            RestReadback.Project(this,tx,shown,basis,displayed,checkpoint,writes,session);

        internal sealed record RestPublication(SqlFinancialGraphOriginal Original,LinkedQuantitySeries Series,
            IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)> Confirmations);

        internal sealed class RestReadback
        {
            private readonly LinkedQuantitySeries source;
            private readonly SqlTransaction transaction;
            private readonly SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint;
            private readonly (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes;
            private readonly Guid session;
            private int consumed;
            private readonly FrozenDictionary<long,SqlWriteAppliedChange> changes;
            internal IReadOnlyDictionary<long,SqlWriteAppliedChange> Changes=>changes;
            private readonly SqlFinancialGraphOriginal terminal;
            internal SqlLinkedFinancialGraph.Snapshot Graph=>terminal.Graph;
            private RestReadback(LinkedQuantitySeries source,SqlTransaction tx,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
                (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,Guid session,
                Dictionary<long,SqlWriteAppliedChange> changes,SqlLinkedFinancialGraph.Snapshot graph)
            {
                this.source=source;transaction=tx;this.checkpoint=checkpoint;this.writes=writes.ToArray();this.session=session;
                this.changes=changes.ToFrozenDictionary();terminal=source.financial with {Graph=graph};
            }

            internal static RestReadback? Project(LinkedQuantitySeries source,SqlTransaction tx,SqlEstimateIdentityOriginal shown,
                SqlFinancialGraphOriginal basis,EstimateDocument displayed,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
                (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,Guid session)
            {
                if(source.restCopies is null||source.restKinds is null||!checkpoint.IsLinkedReadIn(tx)||
                    checkpoint.MinimumValidVersion>source.floor.Version||!checkpoint.EnabledKinds.SetEquals(source.restKinds)||
                    !ReferenceEquals(source.identity,shown)||!ReferenceEquals(source.financial,basis)||!ReferenceEquals(source.document,displayed)||
                    checkpoint.Window is not {} page||!ReferenceEquals(page.Cursor,checkpoint.Cursor)||
                    !checkpoint.Cursor.IsCompletedContinuationOf(source.floor)||writes.Length is <1 or >SqlLinkedFinancialGraph.MaxLinkedTerminalPositions/2||
                    !SingleRowProofBatchShape(writes)||writes.Any(w=>!w.Command.IsLinkedIndependentQuantity)||
                    !page.ProvesCellWrites(source.floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true))return null;
                var deltas=new Dictionary<long,SqlWriteAppliedChange>();
                var graph=basis.Graph;
                foreach(var (cmd,receipt) in writes)
                {
                    if(!source.CanVerifyReceipt(shown,basis,displayed,source.floor,cmd,receipt,session,writes.Length==1,out var effect)||
                        effect is null||!deltas.TryAdd(effect.Target.Id,effect))return null;
                    graph=graph.ProjectCell(new(effect.Target,effect.Before,effect.After));
                }
                return new(source,tx,checkpoint,writes,session,deltas,graph);
            }

            // The caller supplies the actual existing sparse native row/DTO
            // reader in this same Snapshot. No detached postimage, stale
            // receipt, missing artifact or foreign window may retain a series.
            internal RestPublication? Confirm(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal native,
                EstimateDocument published,SqlSectionIdentity currentOwner,CancellationToken token)
            {
                if(!ReferenceEquals(tx,transaction)||!checkpoint.IsLinkedReadIn(tx)||!ReferenceEquals(conn,tx.Connection)||
                    currentOwner!=source.identity.Owner||native.Owner!=currentOwner||Interlocked.Exchange(ref consumed,1)!=0)return null;
                var pairs=changes.Values.Where(d=>source.HasRestCopy(d.Target.Id)).Select(d=>(source.restCopies![d.Target.Id],d)).ToArray();
                var plain=changes.Keys.Where(id=>!source.HasRestCopy(id)).ToHashSet();
                // The two proofs are not interchangeable. On a mixed window
                // the same Snapshot must confirm BOTH before issuing any ACK.
                if(pairs.Length!=0&&!LinkedRestCopyWitness.ConfirmTerminal(conn,tx,terminal.Graph,pairs,token))return null;
                if(plain.Count!=0&&(!SqlLinkedFinancialGraph.LinkedTerminalCurrent(conn,tx,terminal.Graph,plain,token)||
                    !source.ConfirmNativeRoots(conn,tx,plain.ToArray(),token)))return null;
                if(ReadCompanyQuantityArtifacts(conn,tx,source.identity,native,currentOwner,writes,session,token) is not {} verified)return null;
                var retained=source.RetainCore(native,terminal,published,checkpoint.Cursor,changes,token,verifiedRestCopies:true);
                return retained is null?null:new(terminal,retained,verified);
            }
        }

        // All writes, including a single own inverse, already passed persisted receipts,
        // native postimages, exact FIFO/checkpoint and the current linked ranges.
        internal LinkedQuantitySeries? Retain(SqlEstimateIdentityOriginal native,SqlFinancialGraphOriginal terminal,
            EstimateDocument published,SqlWriteFeedCursor next,IReadOnlyDictionary<long,SqlWriteAppliedChange> changes,CancellationToken token) =>
            RetainCore(native,terminal,published,next,changes,token,false);

        private LinkedQuantitySeries? RetainCore(SqlEstimateIdentityOriginal native,SqlFinancialGraphOriginal terminal,
            EstimateDocument published,SqlWriteFeedCursor next,IReadOnlyDictionary<long,SqlWriteAppliedChange> changes,CancellationToken token,bool verifiedRestCopies)
        {
            if(HasRestCopies!=verifiedRestCopies || native.Owner!=identity.Owner || native.Nonce!=identity.Nonce || terminal.Identity!=financial.Identity ||
                terminal.FixtureNonce!=financial.FixtureNonce || published.ContractId!=document.ContractId || published.Locked ||
                !published.MoneyFromStages || published.SmrMode!="sum" || !next.IsCompletedContinuationOf(floor) ||
                !changes.Keys.All(roots.ContainsKey))return null;
            var kept=new Dictionary<long,EstimateRow>();
            foreach(var r in published.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(!roots.TryGetValue(r.Id,out var old))continue;
                if(changes.TryGetValue(r.Id,out var change))
                {
                    var qty=Target(r.Id,"qty");var price=Target(r.Id,"price");
                    if(!native.Rows.TryGetValue(r.Id,out var post) || !identity.MatchesOwnCompanyQuantity(native.Nonce,native.Owner,post,change) ||
                        !financial.Graph.Cells.TryGetValue(qty,out var from) || !from.Equals(change.Before) ||
                        !terminal.Graph.Cells.TryGetValue(qty,out var to) || !to.Equals(change.After) ||
                        !financial.Graph.Cells.TryGetValue(price,out var oldPrice) || !terminal.Graph.Cells.TryGetValue(price,out var newPrice) ||
                        !oldPrice.Equals(newPrice) || !MatchesAmount(change.After,r.Qty) || r.Amount!=Money.Amount(r.Qty,r.Price) ||
                        (r with {Qty=old.Qty,Amount=old.Amount})!=old ||
                        r.NativeReadValues is not {} raw || !raw.MatchesSaleBefore("qty",change.After) || !raw.MatchesSaleBefore("price",newPrice))return null;
                }
                else if(!ReferenceEquals(r,old))continue;
                if(!kept.TryAdd(r.Id,r))return null;
            }
            if(!changes.Keys.All(kept.ContainsKey))return null;
            FrozenDictionary<long,LinkedRestCopyWitness>? retainedCopies=null;
            if(restCopies is not null)
            {
                var retained=new Dictionary<long,LinkedRestCopyWitness>();
                foreach(var id in kept.Keys)
                {
                    if(!restCopies.TryGetValue(id,out var captured))continue; // admitted by the separate native no-copy predicate
                    if(captured.AdvanceVerified(terminal,next,changes.GetValueOrDefault(id)) is not {} witness)return null;
                    retained.Add(id,witness);
                }
                retainedCopies=retained.Count==0?null:retained.ToFrozenDictionary();
            }
            return new LinkedQuantitySeries(native,terminal,published,next,fixedStage,fixedSum,kept)
                {FromOwnReadback=true,restCopies=retainedCopies,restKinds=retainedCopies is null?null:restKinds};
        }

        internal IEnumerable<SqlWriteExpectation> Dependencies(long id)
        {
            if(!roots.ContainsKey(id))throw new SqlWriteDependencyException("Unproved linked quantity root.");
            if(restCopies?.TryGetValue(id,out var proof)==true)
            {
                // Qty is an owned change (forward OR inverse). Do not pin its
                // earlier value as a second expectation on the inverse.
                foreach(var expectation in proof.Dependencies())yield return expectation;
            }
            else yield return new(Target(id,"linked_quantity_independent"),SqlWriteValue.From(true));
            yield return new(new(SqlWriteEntity.Contract,identity.Owner.ContractId,"smr_mode"),SqlWriteValue.From("sum"));
            foreach(var (field,value) in new (string,object?)[] {("stage_of",identity.Owner.ContractId),("object_id",identity.Owner.ObjectId),
                ("kind","kp"),("stage_rest",false),("locked",true),("stage_sum",fixedSum)})
                yield return new(new(SqlWriteEntity.Contract,fixedStage,field),SqlWriteValue.From(value));
        }

        internal IEnumerable<SqlWriteScopeRequest> Scopes(long id) =>
            new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Identity}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,fixedStage,role),SqlWriteLockMode.Shared))
                .Concat(Dependencies(id).Select(d=>SqlPlainPositionRead.FieldScope(d.Target,SqlWriteLockMode.Shared)))
                .Concat(restCopies?.GetValueOrDefault(id)?.SharedScopes()??[]);

        // Used by the existing identity writer's exact before AND terminal row SELECT.
        // On writes every negative dependency is a separate indexed key range; no
        // OR scan locks over graph membership and no exclusive document lock.
        private bool CopiedRange(long? position) => position is long id&&roots.ContainsKey(id)?HasRestCopy(id):
            position is null && !HasRestCopies?false:throw new SqlWriteDependencyException("Exact linked quantity root required.");
        internal string CurrentRangeSql(bool writing,long? position=null) => RangeSql(writing,restCopy:CopiedRange(position));
        internal void BindCurrentRange(SqlCommand cmd,long? position=null)
        {
            if(!CopiedRange(position)){BindRange(cmd,identity.Owner,fixedStage,fixedSum);return;}
            cmd.Parameters.Add("@qtyRestRoot",SqlDbType.BigInt).Value=position!.Value;
        }

        internal void RequireRestCopyCurrent(SqlConnection conn,SqlTransaction tx,long id,SqlWriteValue expectedQuantity,CancellationToken token)
        {
            if(!CopiedRange(id))return;
            var rest=restCopies![id];
            if(!(tx.IsolationLevel switch
            {
                IsolationLevel.ReadCommitted=>rest.CheckNativeQuantity(conn,tx,expectedQuantity,token),
                IsolationLevel.Snapshot=>rest.CheckSnapshotQuantity(conn,tx,expectedQuantity,token),
                _=>false
            }))throw new SqlWriteDependencyException("Mutable rest-copy native root/copy range changed.");
        }

        private static string RangeSql(bool writing,bool restCopy=false)
        {
            // The explicit copied command is revalidated by the full shared
            // native pair query after this exact selected root read. Do not
            // repeat its root/fixed-stage/auxiliary ranges in the row query.
            if(restCopy)return " AND p.id=@qtyRestRoot";
            string hold=writing?" WITH(HOLDLOCK,FORCESEEK)":"";
            return $"""
                AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.area_manual IS NULL
                AND targetSystem.stage_sys_src IS NULL
                AND EXISTS(SELECT 1 FROM dbo.contracts own{hold} WHERE own.id=@owner AND own.smr_mode=N'sum')
                AND EXISTS(SELECT 1 FROM dbo.contracts fixedStage{hold} WHERE fixedStage.id=@qtyFixedStage
                    AND fixedStage.stage_of=@owner AND fixedStage.object_id=@qtyObject AND fixedStage.kind=N'kp'
                    AND fixedStage.stage_rest=0 AND fixedStage.locked=1 AND fixedStage.stage_sum=@qtyFixedSum)
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts based{hold} WHERE based.base_contract_id=@owner)
                AND NOT EXISTS(SELECT 1 FROM dbo.positions child{hold} WHERE child.parent_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.positions copy{hold} WHERE copy.stage_src=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines actLine{hold} WHERE actLine.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.procurement procurement{hold} WHERE procurement.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines shipment{hold} WHERE shipment.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.movements movement{hold} WHERE movement.position_id=p.id)
                """;
        }

        private static void BindRange(SqlCommand cmd,SqlSectionIdentity owner,long stage,double sum)
        {
            cmd.Parameters.Add("@qtyObject",SqlDbType.BigInt).Value=owner.ObjectId;
            cmd.Parameters.Add("@qtyFixedStage",SqlDbType.BigInt).Value=stage;
            cmd.Parameters.Add("@qtyFixedSum",SqlDbType.Float).Value=sum;
        }

        private static HashSet<long>? ReadIds(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,long stage,double sum,
            IReadOnlyList<long>? ids,CancellationToken token)
        {
            using var cmd=new SqlCommand("",conn,tx);
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner.ContractId;
            BindRange(cmd,owner,stage,sum);
            string selected="";
            if(ids is not null)
            {
                if(ids.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Count)return null;
                selected=" AND p.id IN ("+string.Join(",",Enumerable.Range(0,ids.Count).Select(i=>"@q"+i))+")";
                for(int i=0;i<ids.Count;i++)cmd.Parameters.Add("@q"+i,SqlDbType.BigInt).Value=ids[i];
            }
            cmd.CommandText="SELECT p.id FROM dbo.positions p JOIN dbo.systems targetSystem ON targetSystem.id=p.system_id"+
                " WHERE targetSystem.contract_id=@owner"+selected+"\n"+RangeSql(false)+";";
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            var found=new HashSet<long>();
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if(!found.Add(SqlInteger.ReadInt64(reader,0)) || found.Count>SqlPurchasePriceKeyCommand.MaxOwnedPositions)return null;
            }
            return reader.NextResult()?null:found;
        }

        internal bool ConfirmNativeRoots(SqlConnection conn,SqlTransaction tx,IReadOnlyList<long> ids,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            return ids.All(id=>roots.ContainsKey(id)&&!HasRestCopy(id)) && ReadIds(conn,tx,identity.Owner,fixedStage,fixedSum,ids,token) is {} current &&
                current.SetEquals(ids);
        }

        internal bool MatchesForwardCommand(SqlEstimateIdentityCommand command,SqlEstimateIdentityOriginal displayed,long id) =>
            ReferenceEquals(displayed,identity) && ReferenceEquals(command.original,displayed) &&
            ReferenceEquals(command.linkedQuantity,this) && command.previous is null && command.field=="qty" &&
            command.selected is [var position] && position==id && roots.ContainsKey(id) &&
            command.Intent.AtomicGroupId is null && command.ForwardQuantityInput is not null;

        internal SqlWriteAppliedChange? OwnReceipt(SqlEstimateIdentityCommand command,SqlWriteReceipt receipt,
            Guid session,SqlEstimateIdentityOriginal displayed) =>
            command.selected is [var id] && MatchesForwardCommand(command,displayed,id) &&
            command.OwnLiteralCompanyQuantity(receipt,session,displayed) is {} delta && delta.Target.Id==id ? delta : null;

        internal IReadOnlyDictionary<long,SqlWriteAppliedChange>? OwnReceipts(
            SqlEstimateIdentityOriginal displayed,SqlWriteFeedCursor cursor,SqlWriteFeedPage page,
            IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)> writes,Guid session)
        {
            if(!ReferenceEquals(displayed,identity) || !ReferenceEquals(cursor,floor) ||
                writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
                !page.ProvesCellWrites(cursor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true))return null;
            var confirmed=new Dictionary<long,SqlWriteAppliedChange>();
            foreach(var (command,receipt) in writes)
                if(OwnReceipt(command,receipt,session,displayed) is not {} delta ||
                    !confirmed.TryAdd(delta.Target.Id,delta))return null;
            return confirmed;
        }
    }
}
