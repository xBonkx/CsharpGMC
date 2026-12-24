using System.Collections.ObjectModel;
using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // One literal internal purchase of an unsigned, ordinary company KP root.
    // Linked stages and components can exist: the established purchase DML does
    // not write them. Other financial fields and actual procurement remain on
    // their existing reviewed routes. Do not publish this proof outside its owner.
    internal sealed class AddressedPurchase
    {
        private readonly SqlSectionIdentity owner;
        private readonly string nonce;
        private readonly IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> native;
        internal long Position { get; }
        private AddressedPurchase(SqlSectionIdentity owner,string nonce,long position,Dictionary<SqlWriteTarget,SqlWriteValue> cells)
            =>(this.owner,this.nonce,Position,native)=(owner,nonce,position,new ReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>(cells));
        private SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Position,Position,field);
        private bool Matches(SqlFinancialGraphOriginal original) => original.Identity==owner && original.FixtureNonce==nonce &&
            original.EstimateCells && original.Graph.OwnerId==owner.ContractId && native.All(p=>
                !original.Graph.Cells.TryGetValue(p.Key,out var value) ? p.Key==Target("catalog_item_id") : value.Equals(p.Value));
        private static bool Owner(SqlSectionIdentity id) => id is { Schema32Fixture:true,Kind:"kp",CompanyId:>0,
            AgreementId:null,BaseContractId:null,StageOf:null,Locked:false,Form:"" or "kp",AnnexNumber:"" };
        internal static AddressedPurchase? Capture(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,long position)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(!original.EstimateCells || !Owner(original.Identity) || position<=0) return null;
            var cells=Read(conn,tx,original.Identity,position,write:false);
            var candidate=cells is null?null:new AddressedPurchase(original.Identity,original.FixtureNonce,position,cells);
            return candidate is not null && candidate.Matches(original)?candidate:null;
        }
        private static Dictionary<SqlWriteTarget,SqlWriteValue>? Read(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,long position,bool write)
        {
            var hold=write?" WITH(HOLDLOCK,FORCESEEK)":""; var root=write?" WITH(UPDLOCK,HOLDLOCK,FORCESEEK)":"";
            using var cmd=new SqlCommand($"""
                SELECT p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.name,p.unit,p.catalog_item_id,p.purchase_price,p.formulas,s.name,s.contract_id,c.name
                FROM dbo.positions p{root} JOIN dbo.systems s{hold} ON s.id=p.system_id JOIN dbo.contracts c{hold} ON c.id=s.contract_id
                WHERE p.id=@position AND c.id=@contract AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                  AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr{hold} WHERE pr.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a{hold} WHERE a.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sh{hold} WHERE sh.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.movements m{hold} WHERE m.position_id=p.id);
                """,conn,tx);
            cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position;
            cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=owner.ContractId;
            using var reader=cmd.ExecuteReader();
            if(!reader.Read()) return null;
            long system=SqlInteger.ReadInt64(reader,0);
            if(system<=0 || SqlInteger.ReadInt64(reader,10)!=owner.ContractId) return null;
            SqlWriteValue Text(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetString(i));
            SqlWriteValue Id(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:SqlInteger.ReadInt64(reader,i));
            var result=new Dictionary<SqlWriteTarget,SqlWriteValue>
            {
                [new(SqlWriteEntity.Position,position,"system_id")]=Id(0),[new(SqlWriteEntity.Position,position,"parent_id")]=Id(1),
                [new(SqlWriteEntity.Position,position,"stage_src")]=Id(2),[new(SqlWriteEntity.Position,position,"out_of_kp")]=SqlWriteValue.From(SqlFlag.Read(reader,3)),
                [new(SqlWriteEntity.Position,position,"name")]=Text(4),[new(SqlWriteEntity.Position,position,"unit")]=Text(5),
                [new(SqlWriteEntity.Position,position,"catalog_item_id")]=Id(6),
                [new(SqlWriteEntity.Position,position,"purchase_price")]=SqlWriteValue.From(reader.IsDBNull(7)?null:reader.GetDouble(7)),
                [new(SqlWriteEntity.Position,position,"formulas")]=Text(8),[new(SqlWriteEntity.System,system,"name")]=Text(9),
                [new(SqlWriteEntity.System,system,"contract_id")]=Id(10),[new(SqlWriteEntity.Contract,owner.ContractId,"name")]=Text(11)
            };
            if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Ambiguous addressed purchase root.");
            return result;
        }
        internal bool CanApply(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,IReadOnlyList<SqlWriteChange> changes)
        {
            if(!Matches(original) || changes.Count!=2 || changes.Select(c=>c.Target).ToHashSet().SetEquals([Target("purchase_price"),Target("formulas")])==false) return false;
            var amount=changes.Single(c=>c.Target==Target("purchase_price"));
            var map=changes.Single(c=>c.Target==Target("formulas"));
            if(amount.Expected.Equals(amount.Desired) || amount.Expected.Value is not (null or double) || amount.Desired.Value is not (null or double) ||
                !map.Expected.Equals(map.Desired) || SqlFormulaKeyEvidence.Read(map.Expected,"purchase_price").Value is not null) return false;
            return SqlLinkedFinancialGraph.Changes(original.Graph,expected).All(c=>c.Target==amount.Target) &&
                expected.Cells[amount.Target].Equals(amount.Desired);
        }
        internal IEnumerable<SqlWriteExpectation> Dependencies(IReadOnlySet<SqlWriteTarget> writes)=>
            native.Where(p=>!writes.Contains(p.Key)).Select(p=>new SqlWriteExpectation(p.Key,p.Value))
                .Concat(new[]{"linked_purchase_procurement_absent","linked_purchase_act_absent","linked_purchase_shipment_absent","linked_purchase_movement_absent"}
                    .Select(f=>new SqlWriteExpectation(Target(f),SqlWriteValue.From(true))));
        internal SqlWriteScopePlan Scope(IReadOnlySet<SqlWriteTarget> writes)
        {
            var requests=owner.IdentityScopes(false)
                .Concat(native.Keys.Select(k=>(k.Entity,k.Id)).Distinct().SelectMany(k=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure}
                    .Select(role=>new SqlWriteScopeRequest(new(k.Entity,k.Id,role),SqlWriteLockMode.Shared))))
                .Concat(owner.Dependencies().Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
                .Concat(native.Keys.Select(k=>SqlPlainPositionRead.FieldScope(k,writes.Contains(k)?SqlWriteLockMode.Exclusive:SqlWriteLockMode.Shared)));
            var plan=new SqlWriteScopePlan(requests,estimateColorSelection:false,financialSelection:true);
            if(plan.Requests.Count>SqlWriteScopeLocks.MaxDomainRequests) throw new SqlWriteDependencyException("Addressed purchase scope too large.");
            return plan;
        }
        internal AddressedPurchase Advance(SqlLinkedFinancialGraph.Snapshot expected)
        {
            var next=native.ToDictionary(p=>p.Key,p=>p.Value);
            next[Target("purchase_price")]=expected.Cells[Target("purchase_price")];
            return new(owner,nonce,Position,next);
        }
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx)
        {
            var now=Read(conn,tx,owner,Position,write:true);
            if(now is null || now.Count!=native.Count || native.Any(p=>!now.TryGetValue(p.Key,out var value)||!p.Value.Equals(value)))
                throw new SqlWriteDependencyException("Addressed purchase native root or dependency changed.");
        }
    }

    internal static SqlFinancialGraphCommand CreateAddressedPurchase(SqlFinancialGraphOriginal original,AddressedPurchase proof,string input,Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(proof);
        if(NumberText.FormulaText(input) is not null) throw new SqlWriteDependencyException("Addressed purchase requires a literal.");
        return CreateCellsCore(original,"purchase_price",new Dictionary<long,string>{{proof.Position,input}},operation,session,
            nullActPriceIsZero:true,addressedPurchase:proof);
    }
}
