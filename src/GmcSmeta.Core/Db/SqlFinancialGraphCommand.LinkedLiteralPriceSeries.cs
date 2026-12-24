using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed partial class AddressedPurchase
    {
        internal bool MatchesPriceSeriesRoot(SqlFinancialGraphOriginal original, long id) =>
            Position == id && Matches(original);
    }

    private LinkedLiteralPriceSeries? priceSeries;
    private ImmutableHashSet<long>? priceSeriesRoots;

    // Full native publication only. The caller captures the actual ACCEPTED
    // order and confirmed receipts before opening the same feed/row Snapshot.
    // A terminal graph alone cannot prove its own intermediate writes.
    internal static bool MatchesLinkedPriceSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        SqlFinancialGraphOriginal current,Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        SqlWriteFeedCursor currentCursor)
    {
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty ||
            floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch ||
            currentCursor.Version!=page.Cursor.Version || !currentCursor.IsCompletedContinuationOf(page.Cursor) ||
            current.Identity!=displayed.Identity || current.FixtureNonce!=displayed.FixtureNonce ||
            !current.EstimateCells || current.SummaryLink is not null ||
            !ReferenceEquals(writes[0].Command.original,displayed) || writes[0].Command.priceSeries is not { } series)
            return false;

        var receipts=new SqlWriteReceipt[writes.Count];
        var priorRoots=ImmutableHashSet<long>.Empty;
        var priorGraph=displayed.Graph;
        for(int i=0;i<writes.Count;i++)
        {
            var (command,receipt)=writes[i];
            if(!ReferenceEquals(command.priceSeries,series) || command.priceSeriesRoots is not { } roots ||
                roots.Count!=i+1 || !priorRoots.IsSubsetOf(roots) || command.inverse ||
                command.original.Identity!=displayed.Identity || command.FixtureNonce!=displayed.FixtureNonce ||
                !ReferenceEquals(command.original.Graph,priorGraph) || command.Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
                command.Intent.ClientSessionId!=session || command.Intent.AtomicGroupId is not null ||
                receipt.OperationId!=command.Intent.OperationId || receipt.ClientSessionId!=session ||
                receipt.RequestFingerprint!=command.Intent.RequestFingerprint || receipt.GeneratedIdentity is not null ||
                receipt.Changes.Count!=command.Intent.Changes.Count) return false;
            for(int j=0;j<receipt.Changes.Count;j++)
            {
                var wanted=command.Intent.Changes[j];var actual=receipt.Changes[j];
                if(actual.Target!=wanted.Target || !actual.Before.Equals(wanted.Expected) || !actual.After.Equals(wanted.Desired))
                    return false;
            }
            // The preparation proof reserves one NEW physical root per step.
            // A repeated root or a different branch cannot stand in for the
            // actual predecessor even if its final scalar happens to match.
            var id=roots.Except(priorRoots).Single();
            var valueTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"price");
            var formulaTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas");
            if(!receipt.Changes.Any(c=>c.Target==valueTarget && !c.Before.Equals(c.After)) ||
                !receipt.Changes.Any(c=>c.Target==formulaTarget && c.Before.Equals(c.After)))
                return false;
            receipts[i]=receipt;
            priorRoots=roots;
            priorGraph=command.expected;
        }
        return page.ProvesCellWrites(floor,receipts,exactFifo:true) && writes[^1].Command.MatchesReadback(current);
    }

    // Admission evidence, not a second writer or a queue. Capture on the existing
    // worker using the parent EstimateDocument and financial graph from ONE complete
    // checkpoint. Only exact references may subsequently admit a physical editor.
    // The full graph writer, its CAS, stage refresh, receipt and inverse are unchanged.
    internal sealed class LinkedLiteralPriceSeries
    {
        private sealed record Root(EstimateRow Row, AddressedPurchase Proof, SqlWriteValue Price, SqlWriteValue Map,
            IReadOnlySet<long>? StagePrices);
        private readonly SqlFinancialGraphOriginal basis;
        private readonly EstimateDocument document;
        private readonly FrozenDictionary<long, Root> roots;

        private LinkedLiteralPriceSeries(SqlFinancialGraphOriginal basis, EstimateDocument document, Dictionary<long, Root> roots)
            => (this.basis,this.document,this.roots) = (basis,document,roots.ToFrozenDictionary());

        internal static LinkedLiteralPriceSeries? Capture(SqlFinancialGraphOriginal basis, EstimateDocument document,
            CancellationToken token = default)
        {
            if (basis is not { EstimateCells:true, SummaryLink:null, AddressedPurchases:{ } proofs } ||
                basis.Identity is not { Schema32Fixture:true,Kind:"kp",CompanyId:>0,AgreementId:null,BaseContractId:null,
                    StageOf:null,Locked:false,Form:"" or "kp",AnnexNumber:"" } owner ||
                owner.ContractId!=basis.Graph.OwnerId || owner.ContractId!=document.ContractId || document.Locked ||
                !document.MoneyFromStages || document.RoundRows is null || document.Form!=owner.Form || document.Positions!=document.PositionsInOrder.Count ||
                !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(basis.FixtureNonce) || !basis.Graph.HasOtherContract)
                return null;

            var cells=basis.Graph.Cells;
            SqlWriteValue? Cell(SqlWriteEntity entity,long id,string field) => cells.GetValueOrDefault(new(entity,id,field));
            bool Is(SqlWriteEntity entity,long id,string field,object? value) => Cell(entity,id,field)?.MatchesNative(value)==true;
            const SqlWriteEntity C=SqlWriteEntity.Contract,S=SqlWriteEntity.System,P=SqlWriteEntity.Position;
            if(!Is(C,owner.ContractId,"object_id",owner.ObjectId) || !Is(C,owner.ContractId,"kind","kp") ||
                !Is(C,owner.ContractId,"stage_of",null) || !Is(C,owner.ContractId,"locked",false) ||
                !Is(SqlWriteEntity.Object,owner.ObjectId,"archived",false)) return null;

            // A fixed non-rest stage suppresses the entire proportional money
            // refresh (PlanMoney/StageMoneyRefreshFrom). Mere absence of a linked
            // row cannot prove that the owner's price will not reallocate money.
            bool fixedStage=false;
            var blocked=new HashSet<long>();
            var actPositions=new HashSet<long>();
            var protectedStageOwners=new HashSet<long>();
            var links=new List<(long Position,long Root)>();
            foreach(var (key,value) in cells)
            {
                token.ThrowIfCancellationRequested();
                if(key.Entity==C && key.Field=="stage_of" && key.Id!=owner.ContractId && value.MatchesNative(owner.ContractId) &&
                    Is(C,key.Id,"stage_rest",false) && Cell(C,key.Id,"stage_sum")?.Value is double target && double.IsFinite(target))
                    fixedStage=true;
                else if(key.Entity==P && key.Field=="parent_id" && value.Value is long parent)
                    blocked.Add(parent);
                else if(key.Entity==P && key.Field=="stage_src" && value.Value is long root)
                    links.Add((key.Id,root));
                else if(key.Entity==SqlWriteEntity.ActLine && key.Field=="position_id" && value.Value is long actPosition)
                    actPositions.Add(actPosition);
                else if(key.Entity==SqlWriteEntity.Act && key.Field=="contract_id" && value.Value is long actOwner &&
                    !Is(SqlWriteEntity.Act,key.Id,"signed",false))
                    protectedStageOwners.Add(actOwner);
            }
            if(!fixedStage) return null;
            blocked.UnionWith(actPositions);

            var stagePrices=new Dictionary<long,HashSet<long>>();
            foreach(var (position,root) in links)
            {
                token.ThrowIfCancellationRequested();
                if (Cell(P,position,"system_id")?.Value is not long sy || sy<=0 ||
                    Cell(S,sy,"contract_id")?.Value is not long stage || stage<=0 || stage==owner.ContractId ||
                    !Is(C,stage,"stage_of",owner.ContractId) || !Is(C,stage,"object_id",owner.ObjectId) || !Is(C,stage,"kind","kp") ||
                    Cell(C,stage,"stage_rest")?.Value is not bool rest || Cell(C,stage,"locked")?.Value is not bool locked ||
                    Cell(C,stage,"stage_sum") is not { } target || target.Value is not (null or double))
                { blocked.Add(root); continue; }
                // Fixed targets and locked non-rest stages are explicitly
                // excluded from the canonical linked price UPDATE. Do not
                // admit any change to a rest/locked/signed stage or act.
                if(target.Value is double || !rest && locked) continue;
                if(rest || locked || protectedStageOwners.Contains(stage) || actPositions.Contains(position))
                { blocked.Add(root); continue; }
                if(!stagePrices.TryGetValue(root,out var allowed)) stagePrices.Add(root,allowed=new());
                allowed.Add(position);
            }

            var roots=new Dictionary<long,Root>();
            var seen=new HashSet<long>();
            foreach(var row in document.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(!seen.Add(row.Id)) return null;
                long id=row.Id;
                // Area shape is from the authoritative estimate decoder reading
                // extra_json, not inferred from absence of a child in a filtered grid.
                if(id<=0 || row.SystemId<=0 || row.IsSystem || row.IsSub || row.ParentPositionId is not null || row.IsAreaSummary || row.OutOfKp ||
                    blocked.Contains(id) || !proofs.TryGetValue(id,out var proof) || !proof.MatchesPriceSeriesRoot(basis,id) ||
                    !SupportsCell(basis,id,"price") || !Is(P,id,"parent_id",null) || !Is(P,id,"stage_src",null) ||
                    !Is(P,id,"out_of_kp",false) || !Is(P,id,"system_id",(long)row.SystemId) ||
                    !Is(S,row.SystemId,"contract_id",owner.ContractId) || !Is(S,row.SystemId,"stage_sys_src",null) ||
                    !Is(P,id,"name",row.Name) || !Is(P,id,"unit",row.Unit) ||
                    Cell(P,id,"qty") is not { } qty || Cell(P,id,"price") is not { } price ||
                    Cell(P,id,"formulas") is not { Value:string raw } map || raw.Length>1024 || row.Formulas!=raw)
                    continue;
                try
                {
                    if(!MatchesAmount(qty,row.Qty) || !MatchesAmount(price,row.Price) ||
                        row.Amount!=Money.Amount(row.Qty,row.Price) || SqlFormulaKeyEvidence.Read(map,"price").Value is not null)
                        continue;
                    // Check the old writer's exact normalization even for a
                    // changed literal. A no-op can otherwise retain a raw map
                    // that the next real edit would rewrite.
                    var sample=Convert.ToDecimal(price.Value)==1m ? "2" : "1";
                    if(!SqlServerDatabase.PrepareScopedPurchasePrice(price,map,sample,"price").Formulas.Equals(map)) continue;
                    roots.Add(id,new(row,proof,price,map,stagePrices.GetValueOrDefault(id)));
                }
                catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException) { }
            }
            return roots.Count!=0 ? new(basis,document,roots) : null;

            static bool MatchesAmount(SqlWriteValue native,decimal shown) => shown>=0 && (native.Value switch
            {
                null=>shown==0m,
                double d when double.IsFinite(d) && d>=0=>Money.FromDouble(d)==shown,
                _=>false
            });
        }

        // O(1), exact physical row reference; caller still owns nonce/session,
        // cursor/grid/layout/projection and reserved-root checks on the dispatcher.
        internal bool CanReserve(SqlFinancialGraphOriginal original,EstimateDocument displayed,EstimateRow row) =>
            ReferenceEquals(basis,original) && ReferenceEquals(document,displayed) &&
            roots.TryGetValue(row.Id,out var root) && ReferenceEquals(root.Row,row);

        internal bool TryLiteral(SqlFinancialGraphOriginal original,EstimateDocument displayed,EstimateRow row,
            string input,[NotNullWhen(true)] out SqlWriteChange? change)
        {
            change=null;
            if(!CanReserve(original,displayed,row) || string.IsNullOrWhiteSpace(input) || input.Length>32 ||
                input.TrimStart().StartsWith('=') || NumberText.FormulaText(input) is not null) return false;
            var root=roots[row.Id];
            try
            {
                var next=SqlServerDatabase.PrepareScopedPurchasePrice(root.Price,root.Map,input,"price");
                if(!next.Formulas.Equals(root.Map) || root.Price.Equals(next.Price) || next.Price.Value is not double native) return false;
                _=Money.Amount(row.Qty,Money.FromDouble(native));
                change=new(new(SqlWriteEntity.Position,row.Id,"price"),root.Price,next.Price);
                return true;
            }
            catch(Exception ex) when(ex is ArgumentException or OverflowException) { return false; }
        }

        // Worker only. No draft can become the next authoritative graph: a
        // previous member must be our own exact confirmed receipt and Advance.
        internal SqlFinancialGraphCommand Prepare(SqlFinancialGraphOriginal original,EstimateDocument displayed,EstimateRow row,
            string input,Guid operation,Guid session,SqlFinancialGraphCommand? predecessor=null,SqlWriteExecutionResult? confirmation=null)
        {
            if(!TryLiteral(original,displayed,row,input,out var amount) || session==Guid.Empty)
                throw Invalid();
            var visited=ImmutableHashSet<long>.Empty;
            var current=original;
            if(predecessor is not null)
            {
                if(!ReferenceEquals(predecessor.priceSeries,this) || predecessor.priceSeriesRoots is not { } prior ||
                    prior.Count>=SqlWriteQueueMode.MaxPendingCommands || prior.Contains(row.Id) ||
                    !SqlWriteReceipt.IsConfirmed(session,predecessor.Intent,confirmation)) throw Invalid();
                current=predecessor.Advance(session,confirmation);
                visited=prior;
            }
            else if(confirmation is not null) throw Invalid();

            var root=roots[row.Id];
            if(!root.Proof.MatchesPriceSeriesRoot(current,row.Id) || !SupportsCell(current,row.Id,"price") ||
                !current.Graph.Cells.TryGetValue(amount.Target,out var present) || !present.Equals(amount.Expected)) throw Invalid();
            var command=CreateCells(current,"price",new Dictionary<long,string>{[row.Id]=input},operation,session);
            var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"formulas");
            if(!command.Intent.Changes.Contains(amount) ||
                !command.Intent.Changes.Contains(new(mapTarget,root.Map,root.Map)) ||
                command.Intent.Changes.Any(c=>c.Target!=amount.Target && c.Target!=mapTarget &&
                    (c.Target.Entity!=SqlWriteEntity.Position || c.Target.Field!="price" || root.StagePrices?.Contains(c.Target.Id)!=true)))
                throw Invalid(); // never publish an unproved linked/signed/money effect
            command.priceSeries=this;
            command.priceSeriesRoots=visited.Add(row.Id);
            return command;
        }

        private static SqlWriteDependencyException Invalid() => new("Independent linked literal sale proof is no longer current.");
    }
}
