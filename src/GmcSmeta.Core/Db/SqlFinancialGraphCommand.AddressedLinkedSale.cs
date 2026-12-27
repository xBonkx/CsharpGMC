using System.Collections.ObjectModel;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal bool IsAddressedLinkedSale => addressedLinkedSale is not null;

    // Explicit opt-in only after the caller has captured native seek evidence
    // in the same Snapshot and can publish the corresponding own readback.
    // All unsupported prices retain the existing complete graph command.
    internal static SqlFinancialGraphCommand CreateAddressedLinkedSaleOrFull(SqlFinancialGraphOriginal original,
        AddressedLinkedSale.Indexes? indexes,long position,string input,Guid operation,Guid session)
    {
        AddressedLinkedSale? proof=null;
        if(indexes is not null && position>0 && !string.IsNullOrWhiteSpace(input) && input.Length<=32 &&
            !input.TrimStart().StartsWith('=') && NumberText.FormulaText(input) is null &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"price"),out var price) &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"formulas"),out var raw))
        {
            var next=SqlServerDatabase.PrepareScopedPurchasePrice(price,raw,input,"price");
            proof=AddressedLinkedSale.TryCreate(original,indexes,position,
                new(new(SqlWriteEntity.Position,position,"price"),price,next.Price),
                new(new(SqlWriteEntity.Position,position,"formulas"),raw,next.Formulas));
        }
        return CreateCellsCore(original,"price",new Dictionary<long,string>{{position,input}},operation,session,
            nullActPriceIsZero:true,addressedLinkedSale:proof);
    }
    // One fixed-stage sale whose existing linked price UPDATE has no effects.
    // A fixed non-rest target suppresses proportional money, and all incoming
    // copies are excluded or exact SQL <> no-ops. The canonical scalar writer
    // can therefore use a structural root price/raw-map edge, not copy the full
    // graph. This remains explicit opt-in; no stage/act writer enters it.
    internal sealed partial class AddressedLinkedSale
    {
        private const int MaxMembers=64;
        private sealed record Stage(long Id,SqlWriteValue Object,SqlWriteValue Kind,SqlWriteValue Source,
            SqlWriteValue Rest,SqlWriteValue Sum,SqlWriteValue Locked)
        {
            internal bool Eligible=>Rest.MatchesNative(false) && Sum.Value is null && Locked.MatchesNative(false);
            internal bool Fixed=>Rest.MatchesNative(false) && Sum.Value is double;
        }
        private sealed record Copy(long Id,long System,long Owner,SqlWriteValue Parent,SqlWriteValue Outside,
            SqlWriteValue Source,SqlWriteValue? EligiblePrice);
        private readonly SqlFinancialGraphOriginal basis;
        private readonly AddressedPurchase root;
        private readonly Indexes indexes;
        private readonly Stage[] stages;
        private readonly Copy[] copies;
        private readonly IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> membership;
        private readonly SqlWriteValue price,qty,map;
        internal long Position=>root.Position;
        internal AddressedPurchase RootProof=>root;
        // The live FIFO activates only the tested fixed/locked-only slice.
        // Potentially eligible copies (even SQL NULL/equal no-ops) remain on
        // the earlier explicit factory/full route until individually accepted.
        internal bool FixedOnly=>copies.All(c=>c.EligiblePrice is null);

        private AddressedLinkedSale(SqlFinancialGraphOriginal basis,AddressedPurchase root,Indexes indexes,
            Stage[] stages,Copy[] copies,SqlWriteValue price,SqlWriteValue qty,SqlWriteValue map,
            IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? retainedMembership=null)
        {
            (this.basis,this.root,this.indexes,this.stages,this.copies,this.price,this.qty,this.map)=
                (basis,root,indexes,stages,copies,price,qty,map);
            // These private stage/copy witnesses are immutable across the proven scalar
            // price/map edge. The current root operands are bound separately below.
            if(retainedMembership is not null){membership=retainedMembership;return;}
            var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            void Add(SqlWriteEntity entity,long id,string field,SqlWriteValue value)=>cells[new(entity,id,field)]=value;
            foreach(var s in stages)
            {
                Add(SqlWriteEntity.Contract,s.Id,"object_id",s.Object);Add(SqlWriteEntity.Contract,s.Id,"kind",s.Kind);
                Add(SqlWriteEntity.Contract,s.Id,"stage_of",s.Source);Add(SqlWriteEntity.Contract,s.Id,"stage_rest",s.Rest);
                Add(SqlWriteEntity.Contract,s.Id,"stage_sum",s.Sum);Add(SqlWriteEntity.Contract,s.Id,"locked",s.Locked);
            }
            foreach(var p in copies)
            {
                Add(SqlWriteEntity.Position,p.Id,"system_id",SqlWriteValue.From(p.System));
                Add(SqlWriteEntity.System,p.System,"contract_id",SqlWriteValue.From(p.Owner));
                Add(SqlWriteEntity.Position,p.Id,"parent_id",p.Parent);Add(SqlWriteEntity.Position,p.Id,"out_of_kp",p.Outside);
                Add(SqlWriteEntity.Position,p.Id,"stage_src",p.Source);
                if(p.EligiblePrice is { } amount) Add(SqlWriteEntity.Position,p.Id,"price",amount);
            }
            membership=new ReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>(cells);
        }

        private IEnumerable<KeyValuePair<SqlWriteTarget,SqlWriteValue>> NativeCells()
        {
            yield return new(new(SqlWriteEntity.Position,Position,"price"),price);
            yield return new(new(SqlWriteEntity.Position,Position,"qty"),qty);
            foreach(var pair in membership)yield return pair;
        }

        // Worker only. The existing display root proof came from CaptureAll in
        // the authoritative Snapshot; stage/copy membership comes from that
        // same complete native graph. Current SQL must match the WHOLE incoming
        // root range (not merely the copy IDs that happen to be written).
        internal static AddressedLinkedSale? TryCreate(SqlFinancialGraphOriginal original,Indexes indexes,long id,
            SqlWriteChange amount,SqlWriteChange? formulaChange=null)
        {
            if(original is not {EstimateCells:true,SummaryLink:null,AddressedPurchases:{ } roots} ||
                original.Identity is not {Schema32Fixture:true,Kind:"kp",CompanyId:>0,AgreementId:null,BaseContractId:null,
                    StageOf:null,Locked:false,Form:"" or "kp",AnnexNumber:""} owner ||
                original.Graph.OwnerId!=owner.ContractId || !roots.TryGetValue(id,out var root) ||
                !root.MatchesPriceSeriesRoot(original,id) || amount.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,"price") ||
                amount.Desired.Value is not double desired || desired<0 || amount.Expected.Equals(amount.Desired)) return null;

            var cells=original.Graph.Cells;
            SqlWriteValue? Cell(SqlWriteEntity entity,long key,string field)=>cells.GetValueOrDefault(new(entity,key,field));
            bool Is(SqlWriteEntity entity,long key,string field,object? value)=>Cell(entity,key,field)?.MatchesNative(value)==true;
            const SqlWriteEntity C=SqlWriteEntity.Contract,S=SqlWriteEntity.System,P=SqlWriteEntity.Position;
            if(!Is(C,owner.ContractId,"object_id",owner.ObjectId) || !Is(C,owner.ContractId,"kind","kp") ||
                !Is(C,owner.ContractId,"stage_of",null) || !Is(C,owner.ContractId,"locked",false) ||
                !Is(SqlWriteEntity.Object,owner.ObjectId,"archived",false) ||
                !Is(P,id,"parent_id",null) || !Is(P,id,"stage_src",null) || !Is(P,id,"out_of_kp",false) ||
                Cell(P,id,"system_id")?.Value is not long sy || sy<=0 || !Is(S,sy,"contract_id",owner.ContractId) ||
                !Is(S,sy,"stage_sys_src",null) || Cell(P,id,"price") is not {Value:null or double} price || !price.Equals(amount.Expected) ||
                Cell(P,id,"qty") is not {Value:null or double} qty || Cell(P,id,"formulas") is not {Value:null or string} map)
                return null;

            var formulaTarget=new SqlWriteTarget(P,id,"formulas");
            var formula=formulaChange??new SqlWriteChange(formulaTarget,map,map);
            if(formula.Target!=formulaTarget || !formula.Expected.Equals(map) || !LiteralMap(map,formula.Desired))return null;

            var topology=original.Graph.LinkedTopology();
            var incoming=topology.Incoming(id);
            if(topology.Parents.Contains(id) || topology.ActPositions.Contains(id) ||
                topology.StageHeaders.Count>MaxMembers || incoming.Count>MaxMembers)return null;
            var stages=new Dictionary<long,Stage>();
            foreach(var (stageId,value) in topology.StageHeaders)
            {
                if(!value.MatchesNative(owner.ContractId) ||
                    Cell(C,stageId,"object_id") is not { } obj || !obj.MatchesNative(owner.ObjectId) ||
                    Cell(C,stageId,"kind") is not { } kind || !kind.MatchesNative("kp") ||
                    Cell(C,stageId,"stage_rest") is not {Value:bool} rest ||
                    Cell(C,stageId,"stage_sum") is not {Value:null or double} sum ||
                    Cell(C,stageId,"locked") is not {Value:bool} locked)return null;
                stages.Add(stageId,new(stageId,obj,kind,value,rest,sum,locked));
            }
            if(!stages.Values.Any(s=>s.Fixed))return null;
            var copies=new List<Copy>();
            foreach(long copy in incoming)
            {
                if(Cell(P,copy,"system_id")?.Value is not long system || system<=0 ||
                    Cell(S,system,"contract_id")?.Value is not long contract || !stages.TryGetValue(contract,out var stage) ||
                    Cell(P,copy,"parent_id") is not { } parent || Cell(P,copy,"out_of_kp") is not { } outside ||
                    Cell(P,copy,"stage_src") is not { } source ||
                    stage.Rest.MatchesNative(true) && stage.Sum.Value is null)return null;
                SqlWriteValue? eligiblePrice=null;
                if(stage.Eligible)
                {
                    if(topology.ProtectedOwners.Contains(contract) || topology.ActPositions.Contains(copy) ||
                        Cell(P,copy,"price") is not {Value:null or double} old ||
                        old.Value is double n && n!=desired) return null;
                    // Preserve SQL NULL/<> behavior. A signed or fixed copy
                    // is excluded by the owner header and never a price write.
                    eligiblePrice=old;
                }
                copies.Add(new(copy,system,contract,parent,outside,source,eligiblePrice));
            }
            return new(original,root,indexes,stages.Values.OrderBy(s=>s.Id).ToArray(),
                copies.OrderBy(c=>c.Id).ToArray(),price,qty,map);
        }

        // Keep the old exact raw map when there is no price key. If a PRICE
        // formula is replaced, allow only its logical removal as produced by
        // the existing scalar writer; no unrelated key mutation/normalization.
        private static bool LiteralMap(SqlWriteValue before,SqlWriteValue after)
        {
            try
            {
                var key=SqlFormulaKeyEvidence.Read(before,"price");
                if(key.Value is null)
                    // The native legacy scalar writer emits {} for a changed
                    // literal over an empty/NULL map. There are no unrelated
                    // keys in this case. Restore the exact original bytes.
                    return before.Equals(after) || (before.Value is null ||
                        before.Value is string text && string.IsNullOrWhiteSpace(text)) && after.MatchesNative("{}");
                return SqlFormulaKeyEvidence.Patch(before,"price",key,SqlWriteValue.From(null)).Equals(after);
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException){return false;}
        }

        internal bool AllowsDirect(SqlWriteChange amount,SqlWriteChange formula)=>
            amount.Target==new SqlWriteTarget(SqlWriteEntity.Position,Position,"price") && amount.Expected.Equals(price) &&
            amount.Desired.Value is double value && !amount.Expected.Equals(amount.Desired) &&
            formula.Target==new SqlWriteTarget(SqlWriteEntity.Position,Position,"formulas") &&
            formula.Expected.Equals(map) && LiteralMap(map,formula.Desired) &&
            copies.All(c=>c.EligiblePrice?.Value is not double old || old==value);

        internal SqlLinkedFinancialGraph.Snapshot ProjectExpected(IReadOnlyList<SqlWriteChange> direct)
        {
            var amount=direct.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,Position,"price"));
            var formula=direct.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,Position,"formulas"));
            if(direct.Count!=2 || amount is null || formula is null || !AllowsDirect(amount,formula))throw Invalid();
            var projected=formula.Expected.Equals(formula.Desired)?basis.Graph.ProjectCell(amount):
                basis.Graph.ProjectCells([amount,formula]);
            // Carry the exact previous topology certificate across this
            // neutral structural edge for the next distinct root, no scan.
            _=projected.LinkedTopology();
            return projected;
        }

        // Exact local published native root + all affected/excluded membership.
        // Current may contain unrelated peer edits that predate its checkpoint.
        internal bool MatchesPublished(SqlFinancialGraphOriginal current)
        {
            if(current.Identity!=basis.Identity || current.FixtureNonce!=basis.FixtureNonce ||
                !root.MatchesPriceSeriesRoot(current,Position) ||
                current.AddressedPurchases?.TryGetValue(Position,out var observed)!=true || !root.SameNative(observed) ||
                NativeCells().Any(p=>!current.Graph.Cells.TryGetValue(p.Key,out var value) || !value.Equals(p.Value)))return false;
            var topology=current.Graph.LinkedTopology();
            return !topology.Parents.Contains(Position) && !topology.ActPositions.Contains(Position) &&
                topology.StageHeaders.Select(h=>h.Id).ToHashSet().SetEquals(stages.Select(s=>s.Id)) &&
                topology.Incoming(Position).ToHashSet().SetEquals(copies.Select(c=>c.Id));
        }

        // Used only by the homogeneous series after its own actual predecessor
        // ACK. Membership index equality is structural, not matching totals.
        internal AddressedLinkedSale? Rebase(SqlFinancialGraphOriginal current)=>
            FixedOnly && ReferenceEquals(basis.Graph.LinkedTopology(),current.Graph.LinkedTopology()) && MatchesPublished(current)
                ? new(current,root,indexes,stages,copies,price,qty,map,membership):null;

        internal bool CanApply(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,
            IReadOnlyList<SqlWriteChange> changes,bool inverse)
        {
            if(!ReferenceEquals(original.Graph,basis.Graph) || original.Identity!=basis.Identity ||
                original.FixtureNonce!=basis.FixtureNonce || !root.MatchesPriceSeriesRoot(original,Position) ||
                expected.OwnerId!=original.Graph.OwnerId || changes.Count!=2) return false;
            var target=new SqlWriteTarget(SqlWriteEntity.Position,Position,"price");
            var formula=new SqlWriteTarget(SqlWriteEntity.Position,Position,"formulas");
            var amount=changes.SingleOrDefault(c=>c.Target==target);
            var f=changes.SingleOrDefault(c=>c.Target==formula);
            return amount is not null && f is not null && amount.Expected.Equals(price) && !price.Equals(amount.Desired) &&
                amount.Desired.Value is (null or double) && f.Expected.Equals(map) &&
                (inverse || amount.Desired.Value is double value && LiteralMap(map,f.Desired) &&
                    copies.All(c=>c.EligiblePrice?.Value is not double old || old==value)) &&
                (f.Expected.Equals(f.Desired)?SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,amount):
                    SqlLinkedFinancialGraph.IsExactCellChanges(original.Graph,expected,changes));
        }

        internal IEnumerable<SqlWriteExpectation> Dependencies(IReadOnlySet<SqlWriteTarget> writes) =>
            root.Dependencies(writes).Concat(NativeCells().Where(p=>!writes.Contains(p.Key)).Select(p=>new SqlWriteExpectation(p.Key,p.Value)))
                // Unique fields plus the exact membership/absence witnesses encode
                // the scope in the immutable intent, even for an empty range.
                .Append(new(new(SqlWriteEntity.Position,Position,"linked_sale_complete_membership"),
                    SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(w=>
                    {
                        w.Write(stages.Length);foreach(var s in stages)w.Write(s.Id);
                        w.Write(copies.Length);foreach(var p in copies)w.Write(p.Id);
                    }))))
                .Append(new(new(SqlWriteEntity.Position,Position,"linked_sale_children_absent"),SqlWriteValue.From(true)))
                .Concat(copies.Where(c=>c.EligiblePrice is not null).Select(c=>new SqlWriteExpectation(
                    new(SqlWriteEntity.Position,c.Id,"linked_sale_act_absent"),SqlWriteValue.From(true))))
                .Concat(copies.Where(c=>c.EligiblePrice is not null).Select(c=>c.Owner).Distinct().Select(id=>new SqlWriteExpectation(
                    new(SqlWriteEntity.Contract,id,"linked_sale_signed_acts_absent"),SqlWriteValue.From(true))));

        internal SqlWriteScopePlan Scope(IReadOnlySet<SqlWriteTarget> writes)
        {
            // Reuse the root's existing owner/membership/identity scopes;
            // the extra shared stage/copy membership blocks only structural
            // changes, while price/formula exclusivity stays on the root.
            var fields=NativeCells().Select(pair=>pair.Key);
            var requests=root.Scope(writes).Requests
                .Concat(writes.Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Exclusive)))
                .Concat(fields.Where(t=>!writes.Contains(t)).Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Shared)))
                .Concat(fields.Select(t=>(t.Entity,t.Id)).Distinct().SelectMany(k=>
                    new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure}
                        .Select(role=>new SqlWriteScopeRequest(new(k.Entity,k.Id,role),SqlWriteLockMode.Shared))));
            var plan=new SqlWriteScopePlan(requests,estimateColorSelection:false,financialSelection:true);
            if(plan.Requests.Count>SqlWriteScopeLocks.MaxDomainRequests)throw new SqlWriteDependencyException("Addressed linked sale scope too large.");
            return plan;
        }

        internal AddressedLinkedSale Advance(SqlLinkedFinancialGraph.Snapshot expected)=>
            new(basis with {Graph=expected},root.AdvancePriceSeriesRoot(expected),indexes,stages,copies,
                expected.Cells[new(SqlWriteEntity.Position,Position,"price")],qty,
                expected.Cells[new(SqlWriteEntity.Position,Position,"formulas")],membership);
    }
}
