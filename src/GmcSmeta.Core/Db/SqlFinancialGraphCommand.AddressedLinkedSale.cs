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
            if(next.Formulas.Equals(raw))
                proof=AddressedLinkedSale.TryCreate(original,indexes,position,
                    new(new(SqlWriteEntity.Position,position,"price"),price,next.Price));
        }
        return CreateCellsCore(original,"price",new Dictionary<long,string>{{position,input}},operation,session,
            nullActPriceIsZero:true,addressedLinkedSale:proof);
    }
    // One fixed-stage sale whose existing linked price UPDATE has no effects.
    // The full canonical planner still supplies the expected postimage. This
    // proof replaces only graph-wide locks/native CAS for a rigorously bounded
    // operation; no stage/act/proportional-money writer may enter this route.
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
        private readonly IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> native;
        private readonly SqlWriteValue price,qty,map;
        internal long Position=>root.Position;

        private AddressedLinkedSale(SqlFinancialGraphOriginal basis,AddressedPurchase root,Indexes indexes,
            Stage[] stages,Copy[] copies,SqlWriteValue price,SqlWriteValue qty,SqlWriteValue map)
        {
            (this.basis,this.root,this.indexes,this.stages,this.copies,this.price,this.qty,this.map)=
                (basis,root,indexes,stages,copies,price,qty,map);
            var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            void Add(SqlWriteEntity entity,long id,string field,SqlWriteValue value)=>cells[new(entity,id,field)]=value;
            Add(SqlWriteEntity.Position,Position,"price",price);Add(SqlWriteEntity.Position,Position,"qty",qty);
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
            native=new ReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>(cells);
        }

        // Worker only. The existing display root proof came from CaptureAll in
        // the authoritative Snapshot; stage/copy membership comes from that
        // same complete native graph. Current SQL must match the WHOLE incoming
        // root range (not merely the copy IDs that happen to be written).
        internal static AddressedLinkedSale? TryCreate(SqlFinancialGraphOriginal original,Indexes indexes,long id,SqlWriteChange amount)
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
                Cell(P,id,"qty") is not {Value:null or double} qty || Cell(P,id,"formulas") is not {Value:string} map)
                return null;

            var stages=new Dictionary<long,Stage>();
            var incoming=new List<long>();
            var actPositions=new HashSet<long>();var protectedOwners=new HashSet<long>();
            foreach(var (key,value) in cells)
            {
                if(key.Entity==C && key.Field=="stage_of" && key.Id!=owner.ContractId)
                {
                    if(!value.MatchesNative(owner.ContractId) || stages.Count==MaxMembers ||
                        Cell(C,key.Id,"object_id") is not { } obj || !obj.MatchesNative(owner.ObjectId) ||
                        Cell(C,key.Id,"kind") is not { } kind || !kind.MatchesNative("kp") ||
                        Cell(C,key.Id,"stage_rest") is not {Value:bool} rest ||
                        Cell(C,key.Id,"stage_sum") is not {Value:null or double} sum ||
                        Cell(C,key.Id,"locked") is not {Value:bool} locked) return null;
                    stages.Add(key.Id,new(key.Id,obj,kind,value,rest,sum,locked));
                }
                else if(key.Entity==P && key.Field=="stage_src" && value.MatchesNative(id))
                { if(incoming.Count==MaxMembers)return null;incoming.Add(key.Id); }
                else if(key.Entity==P && key.Field=="parent_id" && value.MatchesNative(id)) return null;
                else if(key.Entity==SqlWriteEntity.ActLine && key.Field=="position_id" && value.Value is long pos) actPositions.Add(pos);
                else if(key.Entity==SqlWriteEntity.Act && key.Field=="contract_id" && value.Value is long contract &&
                    !Is(SqlWriteEntity.Act,key.Id,"signed",false)) protectedOwners.Add(contract);
            }
            if(!stages.Values.Any(s=>s.Fixed) || actPositions.Contains(id))return null;
            var copies=new List<Copy>();
            foreach(long copy in incoming)
            {
                if(Cell(P,copy,"system_id")?.Value is not long system || system<=0 ||
                    Cell(S,system,"contract_id")?.Value is not long contract || !stages.TryGetValue(contract,out var stage) ||
                    Cell(P,copy,"parent_id") is not { } parent || Cell(P,copy,"out_of_kp") is not { } outside ||
                    Cell(P,copy,"stage_src") is not { } source || stage.Rest.MatchesNative(true))return null;
                SqlWriteValue? eligiblePrice=null;
                if(stage.Eligible)
                {
                    if(protectedOwners.Contains(contract) || actPositions.Contains(copy) ||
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
                amount.Desired.Value is (null or double) && f.Expected.Equals(map) && f.Desired.Equals(map) &&
                (inverse || amount.Desired.Value is double value &&
                    copies.All(c=>c.EligiblePrice?.Value is not double old || old==value)) &&
                expected.Cells[target].Equals(amount.Desired);
        }

        internal IEnumerable<SqlWriteExpectation> Dependencies(IReadOnlySet<SqlWriteTarget> writes) =>
            root.Dependencies(writes).Concat(native.Where(p=>!writes.Contains(p.Key)).Select(p=>new SqlWriteExpectation(p.Key,p.Value)))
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
            var requests=root.Scope(writes).Requests
                .Concat(writes.Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Exclusive)))
                .Concat(native.Keys.Where(t=>!writes.Contains(t)).Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Shared)))
                .Concat(native.Keys.Select(t=>(t.Entity,t.Id)).Distinct().SelectMany(k=>
                    new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure}
                        .Select(role=>new SqlWriteScopeRequest(new(k.Entity,k.Id,role),SqlWriteLockMode.Shared))));
            var plan=new SqlWriteScopePlan(requests,estimateColorSelection:false,financialSelection:true);
            if(plan.Requests.Count>SqlWriteScopeLocks.MaxDomainRequests)throw new SqlWriteDependencyException("Addressed linked sale scope too large.");
            return plan;
        }

        internal AddressedLinkedSale Advance(SqlLinkedFinancialGraph.Snapshot expected)=>
            new(basis with {Graph=expected},root.Advance(expected),indexes,stages,copies,
                expected.Cells[new(SqlWriteEntity.Position,Position,"price")],qty,map);
    }
}
