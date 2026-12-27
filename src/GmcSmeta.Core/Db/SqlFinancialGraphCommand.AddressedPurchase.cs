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
    internal sealed partial class AddressedPurchase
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
        // One owner-scoped Snapshot result for the mounted KP, rather than a
        // query per editor. The local proof is still checked against each row
        // of the authoritative graph and re-read under its exact write locks.
        internal static IReadOnlyDictionary<long,AddressedPurchase>? CaptureAll(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(!original.EstimateCells || !Owner(original.Identity) || !original.Graph.HasOtherContract) return null;
            var proofs=new Dictionary<long,AddressedPurchase>();
            using var cmd=Command(conn,tx,original.Identity,null,write:false);
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var position=SqlInteger.ReadInt64(reader,0);
                var cells=Decode(reader,original.Identity,position);
                if(cells is null) return null;
                var proof=new AddressedPurchase(original.Identity,original.FixtureNonce,position,cells);
                if(!proof.Matches(original) || !proofs.TryAdd(position,proof) || proofs.Count>SqlPurchasePriceKeyCommand.MaxOwnedPositions) return null;
            }
            return reader.NextResult()?null:new ReadOnlyDictionary<long,AddressedPurchase>(proofs);
        }
        private static SqlCommand Command(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,long? position,bool write,IReadOnlyList<long>? positions=null,bool fixedSaleOperands=false)
        {
            if(fixedSaleOperands && (write || positions is null))throw new ArgumentException("Fixed sale operands require addressed Snapshot roots.");
            var extra=fixedSaleOperands?",p.price,p.qty,p.extra_json":"";
            var hold=write?" WITH(HOLDLOCK,FORCESEEK)":""; var root=write?" WITH(UPDLOCK,HOLDLOCK,FORCESEEK)":"";
            var exact=position.HasValue?" AND p.id=@position":"";
            if(positions is not null)
            {
                if(write || position.HasValue || positions.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || positions.Any(id=>id<=0) || positions.Distinct().Count()!=positions.Count)
                    throw new ArgumentException("Invalid addressed purchase read set.");
                exact=" AND p.id IN ("+string.Join(",",Enumerable.Range(0,positions.Count).Select(i=>"@rb"+i))+")";
            }
            var cmd=new SqlCommand($"""
                SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.name,p.unit,p.catalog_item_id,p.purchase_price,p.formulas,s.name,s.contract_id,c.name{extra}
                FROM dbo.positions p{root} JOIN dbo.systems s{hold} ON s.id=p.system_id JOIN dbo.contracts c{hold} ON c.id=s.contract_id
                WHERE c.id=@contract{exact} AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                  AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr{hold} WHERE pr.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a{hold} WHERE a.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sh{hold} WHERE sh.position_id=p.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.movements m{hold} WHERE m.position_id=p.id);
                """,conn,tx);
            if(position.HasValue)cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position.Value;
            if(positions is not null)for(int i=0;i<positions.Count;i++)cmd.Parameters.Add("@rb"+i,SqlDbType.BigInt).Value=positions[i];
            cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=owner.ContractId;
            return cmd;
        }
        private static Dictionary<SqlWriteTarget,SqlWriteValue>? Read(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,long position,bool write)
        {
            using var cmd=Command(conn,tx,owner,position,write);
            using var reader=cmd.ExecuteReader();
            if(!reader.Read()) return null;
            var result=Decode(reader,owner,position);
            if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Ambiguous addressed purchase root.");
            return result;
        }
        private static Dictionary<SqlWriteTarget,SqlWriteValue>? Decode(IDataRecord reader,SqlSectionIdentity owner,long position)
        {
            long system=SqlInteger.ReadInt64(reader,1);
            if(system<=0 || SqlInteger.ReadInt64(reader,0)!=position || SqlInteger.ReadInt64(reader,11)!=owner.ContractId) return null;
            SqlWriteValue Text(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetString(i));
            SqlWriteValue Id(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:SqlInteger.ReadInt64(reader,i));
            return new Dictionary<SqlWriteTarget,SqlWriteValue>
            {
                [new(SqlWriteEntity.Position,position,"system_id")]=Id(1),[new(SqlWriteEntity.Position,position,"parent_id")]=Id(2),
                [new(SqlWriteEntity.Position,position,"stage_src")]=Id(3),[new(SqlWriteEntity.Position,position,"out_of_kp")]=SqlWriteValue.From(SqlFlag.Read(reader,4)),
                [new(SqlWriteEntity.Position,position,"name")]=Text(5),[new(SqlWriteEntity.Position,position,"unit")]=Text(6),
                [new(SqlWriteEntity.Position,position,"catalog_item_id")]=Id(7),
                [new(SqlWriteEntity.Position,position,"purchase_price")]=SqlWriteValue.From(reader.IsDBNull(8)?null:reader.GetDouble(8)),
                [new(SqlWriteEntity.Position,position,"formulas")]=Text(9),[new(SqlWriteEntity.System,system,"name")]=Text(10),
                [new(SqlWriteEntity.System,system,"contract_id")]=Id(11),[new(SqlWriteEntity.Contract,owner.ContractId,"name")]=Text(12)
            };
        }
        internal bool AllowsLiteral(SqlFinancialGraphOriginal original,string input)=>TryLiteral(original,input,out _);
        internal bool TryLiteral(SqlFinancialGraphOriginal original,string input,out SqlWriteChange? price)
        {
            price=null;
            if(!Matches(original) || NumberText.FormulaText(input) is not null) return false;
            try
            {
                var raw=native[Target("formulas")];var old=native[Target("purchase_price")];
                // This addressed writer owns the scalar plus the unchanged raw
                // map witness, not a normalization of historical empty JSON.
                var next=SqlServerDatabase.PrepareScopedPurchasePrice(old,raw,input,preserveLiteralFormulaMap:true);
                if(old.Equals(next.Price) || !raw.Equals(next.Formulas) || SqlFormulaKeyEvidence.Read(raw,"purchase_price").Value is not null)return false;
                price=new(Target("purchase_price"),old,next.Price);return true;
            }
            catch(ArgumentException){return false;}
            catch(InvalidDataException){return false;}
        }
        internal bool MatchesDisplay(SqlFinancialGraphOriginal original,long position,long system,string name,string unit)=>
            Position==position && Matches(original) && native[Target("system_id")].MatchesNative(system) &&
            (native[Target("name")].Value as string??"")==name && (native[Target("unit")].Value as string??"")==unit;
        internal bool CanApply(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,IReadOnlyList<SqlWriteChange> changes)
        {
            if(!Matches(original) || changes.Count!=2 || changes.Select(c=>c.Target).ToHashSet().SetEquals([Target("purchase_price"),Target("formulas")])==false) return false;
            var amount=changes.Single(c=>c.Target==Target("purchase_price"));
            var map=changes.Single(c=>c.Target==Target("formulas"));
            if(amount.Expected.Equals(amount.Desired) || amount.Expected.Value is not (null or double) || amount.Desired.Value is not (null or double) ||
                !map.Expected.Equals(map.Desired) || SqlFormulaKeyEvidence.Read(map.Expected,"purchase_price").Value is not null) return false;
            return SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,amount);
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
        internal bool SameNative(AddressedPurchase other)=>owner==other.owner && nonce==other.nonce && Position==other.Position &&
            native.Count==other.native.Count && native.All(p=>other.native.TryGetValue(p.Key,out var value)&&p.Value.Equals(value));
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx)
        {
            var now=Read(conn,tx,owner,Position,write:true);
            if(now is null || now.Count!=native.Count || native.Any(p=>!now.TryGetValue(p.Key,out var value)||!p.Value.Equals(value)))
                throw new SqlWriteDependencyException("Addressed purchase native root or dependency changed.");
        }
    }

    internal bool IsAddressedPurchase => addressedPurchase is not null;
    private bool AddressedPurchasePublished(SqlFinancialGraphOriginal current)=>addressedPurchase is {} proof &&
        current.Identity==original.Identity && current.FixtureNonce==FixtureNonce &&
        current.AddressedPurchases?.TryGetValue(proof.Position,out var observed)==true && proof.Advance(expected).SameNative(observed);
    internal bool MatchesAddressedPurchaseReceipt(SqlFinancialGraphOriginal current,SqlWriteReceipt receipt,Guid session)=>
        AddressedPurchasePublished(current) && receipt.ClientSessionId==session && Intent.ClientSessionId==session &&
        receipt.OperationId==Intent.OperationId && receipt.RequestFingerprint==Intent.RequestFingerprint &&
        receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));

    internal static SqlFinancialGraphCommand CreateAddressedPurchase(SqlFinancialGraphOriginal original,AddressedPurchase proof,string input,Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(proof);
        if(NumberText.FormulaText(input) is not null) throw new SqlWriteDependencyException("Addressed purchase requires a literal.");
        return CreateCellsCore(original,"purchase_price",new Dictionary<long,string>{{proof.Position,input}},operation,session,
            nullActPriceIsZero:true,preserveLiteralFormulaMap:true,addressedPurchase:proof);
    }
}
