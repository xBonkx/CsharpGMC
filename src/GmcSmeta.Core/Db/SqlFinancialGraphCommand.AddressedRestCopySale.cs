using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal bool IsAddressedRestCopySale=>restCopySale is {Field:"price"};
    internal bool IsAddressedRestCopyPurchase=>restCopySale is {Field:"purchase_price"};
    // Used only for the bounded contiguous local history suffix. A full graph
    // is never retained under the enlarged exact sparse history allowance.
    internal bool IsCompactAddressedRestCopyHistory=>restCopySale is not null && materialsPlannedPurchase is null &&
        original.EstimateCells && SqlLinkedFinancialGraph.IsExactCellChanges(original.Graph,expected,Intent.Changes);

    // A single already-admitted literal sale only. This optional factory is
    // called from the same existing exact editor owner/checkpoint, never
    // from a group, formula, quantity, plan/fact or history selector.
    internal static SqlFinancialGraphCommand? TryPrepareAddressedRestCopySale(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal original,long position,string input,Guid operation,Guid session,CancellationToken token)
    {
        if(position<=0 || input.Length>32 || string.IsNullOrWhiteSpace(input) || input.TrimStart().StartsWith('=') ||
            NumberText.FormulaText(input) is not null || !original.Graph.HasOtherContract ||
            original is not {SummaryLink:null,HistoricalSale:null} ||
            original.Graph.LinkedTopology(token).Incoming(position) is not [var copy])return null;
        try
        {
            var proof=AddressedRestCopySale.Capture(conn,tx,original,position,copy,token);
            if(proof is null)return null;
            return CreateCellsCore(original,"price",new Dictionary<long,string>{{position,input}},operation,session,
                nullActPriceIsZero:true,restCopySale:proof);
        }
        catch(Exception ex) when(!token.IsCancellationRequested && ex is SqlWriteDependencyException or
            InvalidDataException or ArgumentException or OverflowException)
        {return null;} // Existing full verified writer is the exact fallback.
    }

    // Same exact native pair and dependency closure; the established purchase
    // DML writes only the root and must leave the empty fact row untouched.
    // This is an optional faster proof for an already admitted literal edit.
    internal static SqlFinancialGraphCommand? TryPrepareAddressedRestCopyPurchase(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal original,long position,string input,Guid operation,Guid session,CancellationToken token)
    {
        if(position<=0 || input.Length>32 || string.IsNullOrWhiteSpace(input) || input.TrimStart().StartsWith('=') ||
            NumberText.FormulaText(input) is not null || !original.EstimateCells || !original.Graph.HasOtherContract ||
            original is not {SummaryLink:null,HistoricalSale:null} ||
            original.Graph.LinkedTopology(token).Incoming(position) is not [var copy])return null;
        try
        {
            var proof=AddressedRestCopySale.Capture(conn,tx,original,position,copy,token,field:"purchase_price");
            if(proof is null)return null;
            return CreateCellsCore(original,"purchase_price",new Dictionary<long,string>{{position,input}},operation,session,
                nullActPriceIsZero:true,restCopySale:proof);
        }
        catch(Exception ex) when(!token.IsCancellationRequested && ex is SqlWriteDependencyException or
            InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    // The cost tabs additionally pin the exact displayed existing procurement
    // operand. Never reuse Estimate admission or omit the plan/fact guard.
    internal static SqlFinancialGraphCommand? TryPrepareAddressedRestCopyCostPurchase(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal original,SqlMaterialMarkupOriginal row,string input,Guid operation,Guid session,CancellationToken token)
    {
        if(input.Length>32 || string.IsNullOrWhiteSpace(input) || input.TrimStart().StartsWith('=') ||
            NumberText.FormulaText(input) is not null || !SupportsLinkedMaterialsPlannedPurchase(original,row,token) ||
            original.Graph.LinkedTopology(token).Incoming(row.PositionId) is not [var copy])return null;
        try
        {
            var proof=AddressedRestCopySale.Capture(conn,tx,original,row.PositionId,copy,token,field:"purchase_price");
            if(proof?.MatchesCostPlan(row)!=true)return null;
            return CreateCellsCore(original,"purchase_price",new Dictionary<long,string>{{row.PositionId,input}},operation,session,
                nullActPriceIsZero:true,materialsPlan:row,restCopySale:proof);
        }
        catch(Exception ex) when(!token.IsCancellationRequested && ex is SqlWriteDependencyException or
            InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    // One explicit literal sale, one physical rest copy. Procurement
    // absence and an existing empty row are distinct exact native operands.
    // The full canonical price projection and DML remain the authority.
    private sealed class AddressedRestCopySale
    {
        private const SqlWriteEntity P=SqlWriteEntity.Position,S=SqlWriteEntity.System,C=SqlWriteEntity.Contract;
        private static readonly string[] PositionFields=["name","unit","system_id","stage_src","parent_id","out_of_kp",
            "qty","price","purchase_price","formulas","work_price","work_sell","work_cost","catalog_item_id","area_manual","extra_json"];
        private static readonly string[] ContractFields=["name","object_id","kind","stage_of","stage_rest","stage_sum","locked",
            "smr_mode","company_id","agreement_id","base_contract_id"];
        private readonly SqlFinancialGraphOriginal basis;
        private readonly AddressedLinkedSale.Indexes indexes;
        private readonly IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> native;
        internal string Field {get;}
        internal long Root {get;}
        internal long Copy {get;}
        private long RestStage {get;}
        private long[] Stages {get;}

        private AddressedRestCopySale(SqlFinancialGraphOriginal basis,AddressedLinkedSale.Indexes indexes,long root,long copy,
            long restStage,long[] stages,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> native,string field) =>
            (this.basis,this.indexes,Root,Copy,RestStage,Stages,this.native,Field)=(basis,indexes,root,copy,restStage,stages,native,field);

        private static SqlWriteTarget Target(SqlWriteEntity entity,long id,string field)=>new(entity,id,field);
        private static SqlWriteDependencyException Invalid()=>new("Addressed rest-copy sale native proof changed.");

        internal static AddressedRestCopySale? Capture(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,
            long root,long copy,CancellationToken token,string field="price") =>
            field is "price" or "purchase_price" ? CapturePair(conn,tx,basis,root,copy,token,field,planningWork:false):null;

        // The shared native pair/range reader is not a new sale authority.
        // Its Work-only caller is the separate typed proof below; no old sale
        // or purchase factory may obtain a Work proof or use its CanApply.
        internal static AddressedRestCopySale? CapturePlanningWork(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,
            SqlEstimateIdentityCommand.LinkedRestCopyWitness parentWitness,string field,CancellationToken token)
        {
            if(field is not ("work_cost" or "work_sell") || basis.EstimateCells || !SupportsSummaryWork(basis,parentWitness.Root,field))return null;
            var proof=CapturePair(conn,tx,basis,parentWitness.Root,parentWitness.Copy,token,field,planningWork:true);
            return proof?.MatchesPlanningWorkWitness(parentWitness)==true?proof:null;
        }

        private static AddressedRestCopySale? CapturePair(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,
            long root,long copy,CancellationToken token,string field,bool planningWork)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var owner=basis.Identity;var graph=basis.Graph;
            if((planningWork ? field is not ("work_cost" or "work_sell") : field is not ("price" or "purchase_price")) || basis is not {SummaryLink:null,HistoricalSale:null} ||
                owner is not {Schema32Fixture:true,Kind:"kp",CompanyId:>0,AgreementId:null,BaseContractId:null,
                    StageOf:null,Locked:false,Form:"" or "kp",AnnexNumber:""} ||
                graph.OwnerId!=owner.ContractId || !graph.HasOtherContract || root<=0 || copy<=0 || root==copy ||
                (basis.EstimateCells?SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,owner.ContractId,token):
                    SqlFinancialGraphOriginal.ReadIdentity(conn,tx,owner.ContractId))!=owner)return null;
            SqlWriteValue? V(SqlWriteEntity e,long id,string f)=>graph.Cells.GetValueOrDefault(Target(e,id,f));
            bool Is(SqlWriteEntity e,long id,string f,object? value)=>V(e,id,f)?.MatchesNative(value)==true;
            var topology=graph.LinkedTopology(token);
            if(topology.Incoming(root) is not [var linked] || linked!=copy || topology.Incoming(copy).Count!=0 ||
                topology.Parents.Contains(root)||topology.Parents.Contains(copy)||topology.ActPositions.Contains(root)||
                topology.ActPositions.Contains(copy)||topology.ProtectedOwners.Contains(owner.ContractId)||
                topology.StageHeaders.Count is <1 or >64 ||
                V(P,root,"system_id")?.Value is not long sy || V(P,copy,"system_id")?.Value is not long cs ||
                sy<=0 || cs<=0 || sy==cs || V(S,cs,"contract_id")?.Value is not long rest || rest<=0 || rest==owner.ContractId ||
                !Is(S,sy,"contract_id",owner.ContractId)||!Is(S,sy,"stage_sys_src",null)||!Is(S,cs,"stage_sys_src",sy)||
                !Is(P,root,"parent_id",null)||!Is(P,copy,"parent_id",null)||!Is(P,root,"stage_src",null)||
                !Is(P,copy,"stage_src",root)||!Is(P,root,"out_of_kp",false)||!Is(P,copy,"out_of_kp",false)||
                !planningWork && (V(P,root,"price") is not {Value:double amount} rate || amount<0 || !rate.Equals(V(P,copy,"price"))) ||
                !Is(C,owner.ContractId,"smr_mode","sum")||!Is(C,owner.ContractId,"stage_rest",false)||
                !Is(C,rest,"object_id",owner.ObjectId)||!Is(C,rest,"kind","kp")||!Is(C,rest,"stage_of",owner.ContractId)||
                !Is(C,rest,"stage_rest",true)||!Is(C,rest,"stage_sum",null)||!Is(C,rest,"locked",false)||
                !Is(SqlWriteEntity.Object,owner.ObjectId,"archived",false) ||
                graph.Cells.Any(p=>p.Key is {Entity:SqlWriteEntity.Act,Field:"contract_id"} && p.Value.MatchesNative(rest)))return null;
            var stages=topology.StageHeaders.Select(h=>h.Id).Order().ToArray();
            if(!stages.Contains(rest)||!stages.Any(id=>Is(C,id,"stage_rest",false) &&
                V(C,id,"stage_sum")?.Value is double fixedSum && fixedSum>=0 && Is(C,id,"locked",true))||
                stages.Any(id=>!Is(C,id,"stage_of",owner.ContractId)||!Is(C,id,"object_id",owner.ObjectId)||
                    !Is(C,id,"kind","kp")))return null;
            var indexes=AddressedLinkedSale.Indexes.Capture(conn,tx,token);
            if(indexes is null)return null;
            var candidate=new AddressedRestCopySale(basis,indexes,root,copy,rest,stages,new Dictionary<SqlWriteTarget,SqlWriteValue>(),field);
            var values=candidate.Read(conn,tx,write:false,terminal:false,token);
            return new(basis,indexes,root,copy,rest,stages,values,field);
        }

        // Snapshot and locked current/terminal share the same exact shape,
        // including the complete stage and both global incoming ranges.
        private Dictionary<SqlWriteTarget,SqlWriteValue> Read(SqlConnection conn,SqlTransaction tx,bool write,bool terminal,CancellationToken token=default)
        {
            if(write && tx.IsolationLevel!=IsolationLevel.ReadCommitted)throw Invalid();
            if(write)indexes.RequireCurrent(conn,tx);
            string H(string table,string column)=>write?indexes.Hold(table,column):"";
            string seek=write?" WITH(HOLDLOCK,FORCESEEK)":"";
            string update=write?" WITH(UPDLOCK,HOLDLOCK,FORCESEEK)":"";
            using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
            cmd.Parameters.Add("@root",SqlDbType.BigInt).Value=Root;
            cmd.Parameters.Add("@copy",SqlDbType.BigInt).Value=Copy;
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=basis.Identity.ContractId;
            cmd.Parameters.Add("@rest",SqlDbType.BigInt).Value=RestStage;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=basis.Identity.ObjectId;
            string ContractColumns=string.Join(",",ContractFields);
            cmd.CommandText=$"""
                SELECT p.id,{string.Join(",",PositionFields.Select(f=>"p."+f))},s.contract_id,s.stage_sys_src,s.name
                FROM dbo.positions p{update} JOIN dbo.systems s{seek} ON s.id=p.system_id
                WHERE p.id IN(@root,@copy) ORDER BY p.id;
                SELECT id,{ContractColumns} FROM dbo.contracts{H("contracts","stage_of")} WHERE stage_of=@owner ORDER BY id;
                SELECT id,{ContractColumns} FROM dbo.contracts{seek} WHERE id=@owner;
                SELECT archived FROM dbo.objects{seek} WHERE id=@object;
                SELECT stage_src,id FROM dbo.positions{H("positions","stage_src")} WHERE stage_src IN(@root,@copy) ORDER BY stage_src,id;
                SELECT id,position_id,cost_price,supplier_id FROM dbo.procurement{H("procurement","position_id")}
                WHERE position_id IN(@root,@copy) ORDER BY id;
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.positions{H("positions","parent_id")} WHERE parent_id IN(@root,@copy))
                    OR EXISTS(SELECT 1 FROM dbo.act_lines{H("act_lines","position_id")} WHERE position_id IN(@root,@copy))
                    OR EXISTS(SELECT 1 FROM dbo.acts{H("acts","contract_id")} WHERE contract_id=@rest)
                    OR EXISTS(SELECT 1 FROM dbo.shipment_lines{H("shipment_lines","position_id")} WHERE position_id IN(@root,@copy))
                    OR EXISTS(SELECT 1 FROM dbo.movements{H("movements","position_id")} WHERE position_id IN(@root,@copy))
                    THEN 0 ELSE 1 END;
                """+(terminal?"SELECT CASE WHEN ("+SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+") THEN 1 ELSE 0 END;":"");
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            var values=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            SqlWriteValue Cell(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i));
            void Take(SqlWriteEntity e,long id,string field,int i,bool extra=false)
            {
                token.ThrowIfCancellationRequested();
                var target=Target(e,id,field);var value=Cell(i);
                if(!extra && (!basis.Graph.Cells.TryGetValue(target,out var old)||!old.Equals(value))||
                    extra && basis.Graph.Cells.TryGetValue(target,out var present)&&!present.Equals(value)||
                    !values.TryAdd(target,value))throw Invalid();
            }
            void Next(){if(reader.Read()||!reader.NextResult())throw Invalid();}
            foreach(var id in new[]{Root,Copy}.Order())
            {
                if(!reader.Read()||SqlInteger.ReadInt64(reader,0)!=id)throw Invalid();
                for(int i=0;i<PositionFields.Length;i++)Take(P,id,PositionFields[i],i+1,extra:i>=13);
                int column=PositionFields.Length+1;
                long sy=(long)values[Target(P,id,"system_id")].Value!;
                Take(S,sy,"contract_id",column++);Take(S,sy,"stage_sys_src",column++);Take(S,sy,"name",column);
                if(values[Target(P,id,"area_manual")].Value is not null ||
                    !IsOrdinaryQuantityRow(reader,new SqlFeedProjectionBudget(),PositionFields.Length))throw Invalid();
            }
            Next();
            void Header(long id)
            {
                if(!reader.Read()||SqlInteger.ReadInt64(reader,0)!=id)throw Invalid();
                for(int i=0;i<ContractFields.Length;i++)Take(C,id,ContractFields[i],i+1,extra:i>=8);
                if(!values[Target(C,id,"company_id")].MatchesNative(basis.Identity.CompanyId)||
                    values[Target(C,id,"agreement_id")].Value is not null || values[Target(C,id,"base_contract_id")].Value is not null)throw Invalid();
            }
            foreach(var stage in Stages)Header(stage);
            Next();Header(basis.Identity.ContractId);
            Next();
            if(!reader.Read())throw Invalid();
            Take(SqlWriteEntity.Object,basis.Identity.ObjectId,"archived",0);
            Next();
            if(!reader.Read()||!Cell(0).MatchesNative(Root)||!Cell(1).MatchesNative(Copy))throw Invalid();
            Next();
            long? procurement=null;
            if(reader.Read())
            {
                if(Field is ("work_cost" or "work_sell") || !Cell(1).MatchesNative(Root)||!reader.IsDBNull(2)||!reader.IsDBNull(3))throw Invalid();
                procurement=SqlInteger.ReadInt64(reader,0);
                if(procurement<=0)throw Invalid();
                Take(SqlWriteEntity.Procurement,procurement.Value,"position_id",1,extra:true);
                Take(SqlWriteEntity.Procurement,procurement.Value,"cost_price",2,extra:true);
                Take(SqlWriteEntity.Procurement,procurement.Value,"supplier_id",3,extra:true);
                if(reader.Read())throw Invalid();
            }
            // Absence is explicit, never inferred from the financial graph.
            values.Add(Target(P,Root,"rest_sale_procurement_id"),SqlWriteValue.From(procurement));
            values.Add(Target(P,Copy,"rest_sale_procurement_id"),SqlWriteValue.From(null));
            values.Add(Target(P,Root,"rest_sale_incoming"),SqlWriteValue.From(Copy));
            values.Add(Target(P,Copy,"rest_sale_incoming"),SqlWriteValue.From(null));
            if(!reader.NextResult()||!reader.Read()||reader.GetInt32(0)!=1)throw Invalid();
            values.Add(Target(P,Root,"rest_sale_protected_refs_absent"),SqlWriteValue.From(true));
            values.Add(Target(C,RestStage,"rest_sale_acts_absent"),SqlWriteValue.From(true));
            if(reader.Read())throw Invalid();
            if(terminal && (!reader.NextResult()||!reader.Read()||reader.GetInt32(0)!=1||reader.Read()))throw Invalid();
            if(reader.NextResult())throw Invalid();
            return values;
        }

        internal SqlLinkedFinancialGraph.Snapshot ProjectExpected(IReadOnlyList<SqlWriteChange> direct,bool nullActPriceIsZero,
            bool refresh,IReadOnlySet<long> linkedIds)
        {
            // Purchase has no price/work/act/stage refresh effects. The normal
            // literal preparation still produces the exact amount and raw map.
            if(Field=="purchase_price")
            {
                if(refresh || direct.Count!=2 || !direct.Select(c=>c.Target).ToHashSet().SetEquals([
                    Target(P,Root,"purchase_price"),Target(P,Root,"formulas")]))throw Invalid();
                var sparse=basis.Graph.ProjectCells(direct);
                _=sparse.LinkedTopology();
                return sparse;
            }
            // Sale keeps the COMPLETE existing canonical stage-money calculation.
            // Only if that calculation changed precisely this root/copy and raw
            // map may we share the immutable opening graph instead of retaining
            // another full 79k-cell dictionary in every own Undo step.
            var canonical=SqlLinkedFinancialGraph.ProjectPlanned(basis.Graph,direct,nullActPriceIsZero,refresh,linkedIds);
            var effects=SqlLinkedFinancialGraph.Changes(basis.Graph,canonical);
            var edge=effects.Concat(direct.Where(c=>!effects.Any(e=>e.Target==c.Target))).ToArray();
            if(edge.Length!=3 || !edge.Select(c=>c.Target).ToHashSet().SetEquals([
                Target(P,Root,"price"),Target(P,Root,"formulas"),Target(P,Copy,"price")]))throw Invalid();
            var projected=basis.Graph.ProjectAddressedRestCopyCells(edge);
            _=projected.LinkedTopology();
            return projected;
        }

        internal bool CanApply(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,
            IReadOnlyList<SqlWriteChange> changes,bool inverse)
        {
            if(!ReferenceEquals(basis.Graph,original.Graph)||basis.Identity!=original.Identity||basis.FixtureNonce!=original.FixtureNonce||
                expected.OwnerId!=original.Graph.OwnerId)return false;
            if(Field=="purchase_price")
            {
                // No change to a sale, copy, fact, supplier or stage
                // is covered by this proof, even for Undo. The exact raw map
                // before/after is the canonical literal preparation, not a new formula.
                if(changes.Count!=2)return false;
                var plan=changes.SingleOrDefault(c=>c.Target==Target(P,Root,"purchase_price"));
                var witness=changes.SingleOrDefault(c=>c.Target==Target(P,Root,"formulas"));
                return plan is not null && witness is not null && !plan.Expected.Equals(plan.Desired) &&
                    plan.Expected.Value is (null or double) && plan.Desired.Value is (null or double) &&
                    SqlFormulaKeyEvidence.Read(witness.Expected,"purchase_price").Value is null &&
                    SqlFormulaKeyEvidence.Read(witness.Desired,"purchase_price").Value is null &&
                    native[plan.Target].Equals(plan.Expected) && native[witness.Target].Equals(witness.Expected) &&
                    changes.All(c=>expected.Cells.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired));
            }
            if(Field!="price" || changes.Count!=3)return false;
            var price=changes.SingleOrDefault(c=>c.Target==Target(P,Root,"price"));
            var map=changes.SingleOrDefault(c=>c.Target==Target(P,Root,"formulas"));
            var copy=changes.SingleOrDefault(c=>c.Target==Target(P,Copy,"price"));
            return price is not null&&map is not null&&copy is not null&&price.Expected.Equals(copy.Expected)&&
                price.Desired.Equals(copy.Desired)&&!price.Expected.Equals(price.Desired)&&
                price.Desired.Value is double n&&n>=0&&native[price.Target].Equals(price.Expected)&&
                native[map.Target].Equals(map.Expected)&&native[copy.Target].Equals(copy.Expected)&&
                (inverse||SqlFormulaKeyEvidence.Read(map.Expected,"price").Value is null&&SqlFormulaKeyEvidence.Read(map.Desired,"price").Value is null)&&
                changes.All(c=>expected.Cells.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired));
        }

        internal bool MatchesPlanningWorkWitness(SqlEstimateIdentityCommand.LinkedRestCopyWitness parent)=>
            Field is ("work_cost" or "work_sell") && Root==parent.Root && Copy==parent.Copy && RestStage==parent.RestStage &&
            Stages.Contains(parent.FixedStage) && native.GetValueOrDefault(Target(P,Root,"rest_sale_procurement_id"))?.MatchesNative(null)==true &&
            native.GetValueOrDefault(Target(P,Copy,"rest_sale_procurement_id"))?.MatchesNative(null)==true &&
            parent.NativeValues.All(p=>native.TryGetValue(p.Key,out var value)&&value.Equals(p.Value));

        internal bool MatchesPlanningWorkChange(SqlWriteChange change)=>Field is ("work_cost" or "work_sell") &&
            change.Target==Target(P,Root,Field) && native.TryGetValue(change.Target,out var before) && before.Equals(change.Expected);

        internal bool MatchesCostPlan(SqlMaterialMarkupOriginal row)=>Field=="purchase_price" && !basis.EstimateCells &&
            row.PositionId==Root && row.ProcurementId is >0 && row.Fact.Value is null &&
            native.GetValueOrDefault(Target(P,Root,"rest_sale_procurement_id"))?.MatchesNative(row.ProcurementId)==true &&
            native.GetValueOrDefault(Target(SqlWriteEntity.Procurement,row.ProcurementId.Value,"cost_price"))?.MatchesNative(null)==true &&
            native.GetValueOrDefault(Target(SqlWriteEntity.Procurement,row.ProcurementId.Value,"supplier_id"))?.MatchesNative(null)==true;

        internal IEnumerable<SqlWriteExpectation> Dependencies(IReadOnlySet<SqlWriteTarget> writes)=>native
            .Where(p=>!writes.Contains(p.Key)).Select(p=>new SqlWriteExpectation(p.Key,p.Value));

        internal SqlWriteScopePlan Scope(IReadOnlySet<SqlWriteTarget> writes,IReadOnlyList<SqlWriteExpectation>? extra=null)
        {
            var requests=basis.Identity.IdentityScopes(false)
                .Concat(basis.Identity.Dependencies().Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
                .Concat(native.Keys.Where(t=>!writes.Contains(t)).Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Shared)))
                .Concat(writes.Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Exclusive)))
                .Concat((extra??[]).Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
                .Concat(native.Keys.Select(t=>(t.Entity,t.Id)).Distinct().SelectMany(k=>
                    new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure}
                    .Select(role=>new SqlWriteScopeRequest(new(k.Entity,k.Id,role),SqlWriteLockMode.Shared))));
            return new(requests,estimateColorSelection:false,financialSelection:true);
        }

        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,bool terminal=false)
        {
            var current=Read(conn,tx,write:true,terminal:terminal);
            if(current.Count!=native.Count||native.Any(p=>!current.TryGetValue(p.Key,out var value)||!value.Equals(p.Value)))throw Invalid();
        }

        // Read-only, in the same completed notification Snapshot as the retained
        // graph publication. The complete pair, procurement, incoming ranges,
        // protected-reference absence and guard coverage remain native evidence.
        internal bool MatchesReadSnapshot(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var current=Read(conn,tx,write:false,terminal:true,token);
            return current.Count==native.Count && native.All(p=>current.TryGetValue(p.Key,out var value)&&value.Equals(p.Value));
        }

        internal AddressedRestCopySale Advance(SqlLinkedFinancialGraph.Snapshot expected)
        {
            var values=native.ToDictionary(p=>p.Key,p=>expected.Cells.GetValueOrDefault(p.Key)??p.Value);
            return new(basis with {Graph=expected},indexes,Root,Copy,RestStage,Stages,values,Field);
        }
    }
}
