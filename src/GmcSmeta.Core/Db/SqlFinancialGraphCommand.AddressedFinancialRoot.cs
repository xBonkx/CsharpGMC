using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Exact standalone company root with one EXISTING, unpriced procurement
    // row. The same canonical material/sale DML and full raw map receipt are
    // reused; only the irrelevant graph-wide dependencies are removed.
    private sealed class AddressedFinancialRoot(SqlFinancialGraphOriginal basis,SqlMaterialMarkupOriginal row,string rootField)
    {
        internal long Position=>row.PositionId;
        internal string Field=>rootField;
        internal SqlMaterialMarkupOriginal Row=>row;
        private SqlPurchasePriceOriginal Amount=>rootField=="price"?row.Sale:row.Plan;

        internal static bool MatchesGraph(SqlFinancialGraphOriginal original,SqlMaterialMarkupOriginal row)
        {
            var owner=original.Identity;var identity=row.Sale.Identity;var id=row.PositionId;
            if(!IsIndependentCompanyQuantityOwner(owner) || original.SummaryLink is not null ||
                original.Graph.OwnerId!=owner.ContractId || original.Graph.HasOtherContract ||
                row.ProcurementId is not >0 || row.Fact.Value is not null ||
                row.Sale.Field!=SqlPositionNumericField.SalePrice || row.Plan.Field!=SqlPositionNumericField.PurchasePrice ||
                identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                !SqlPlainPositionRead.SameIdentity(identity,row.Plan.Identity) ||
                identity.ContractId!=owner.ContractId || identity.ObjectId!=owner.ObjectId ||
                identity.ProtocolEpoch!=owner.ProtocolEpoch || !identity.Form.MatchesNative(owner.Form) ||
                !row.Sale.Formulas.Equals(row.Plan.Formulas))return false;
            var cells=original.Graph.Cells;
            bool Is(SqlWriteEntity entity,long key,string f,object? value)=>
                cells.TryGetValue(new(entity,key,f),out var actual)&&actual.MatchesNative(value);
            bool P(string f,object? value)=>Is(SqlWriteEntity.Position,id,f,value);
            return P("parent_id",null) && P("stage_src",null) && P("out_of_kp",false) &&
                P("system_id",identity.SystemId) && P("name",identity.Name.Value) && P("unit",identity.Unit.Value) &&
                P("price",row.Sale.Price.Value) && P("purchase_price",row.Plan.Price.Value) &&
                P("formulas",row.Plan.Formulas.Value) &&
                Is(SqlWriteEntity.System,identity.SystemId,"contract_id",owner.ContractId) &&
                Is(SqlWriteEntity.System,identity.SystemId,"stage_sys_src",null) &&
                Is(SqlWriteEntity.System,identity.SystemId,"name",identity.SystemName) &&
                Is(SqlWriteEntity.Contract,owner.ContractId,"name",identity.ContractName);
        }

        internal static bool SameOperands(SqlMaterialMarkupOriginal left,SqlMaterialMarkupOriginal right)=>
            left.PositionId==right.PositionId && left.ProcurementId==right.ProcurementId && left.Fact.Equals(right.Fact) &&
            SqlPlainPositionRead.SameIdentity(left.Sale.Identity,right.Sale.Identity) &&
            SqlPlainPositionRead.SameIdentity(left.Plan.Identity,right.Plan.Identity) &&
            left.Sale.Identity.ContractName==right.Sale.Identity.ContractName && left.Sale.Identity.SystemName==right.Sale.Identity.SystemName &&
            left.Sale.Price.Equals(right.Sale.Price) && left.Plan.Price.Equals(right.Plan.Price) &&
            left.Sale.Formulas.Equals(right.Sale.Formulas) && left.Plan.Formulas.Equals(right.Plan.Formulas);

        internal bool CanApply(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,IReadOnlyList<SqlWriteChange> changes)
        {
            if(!ReferenceEquals(basis.Graph,original.Graph) || original.Identity!=basis.Identity || original.FixtureNonce!=basis.FixtureNonce ||
                changes.Count!=2 || !MatchesGraph(original,row))return false;
            var target=new SqlWriteTarget(SqlWriteEntity.Position,Position,rootField);
            var map=new SqlWriteTarget(SqlWriteEntity.Position,Position,"formulas");
            var amount=changes.SingleOrDefault(c=>c.Target==target);
            var formula=changes.SingleOrDefault(c=>c.Target==map);
            return amount is not null && formula is not null && amount.Expected.Equals(Amount.Price) &&
                formula.Expected.Equals(Amount.Formulas) && formula.Desired.Equals(Amount.Formulas) &&
                SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,amount);
        }

        internal IEnumerable<SqlWriteExpectation> Dependencies(IReadOnlySet<SqlWriteTarget> writes)
        {
            var id=row.Sale.Identity;var pos=id.PositionId;
            SqlWriteExpectation P(string name,object? value)=>new(new(SqlWriteEntity.Position,pos,name),SqlWriteValue.From(value));
            var values=new[]
            {
                P("system_id",id.SystemId),P("parent_id",null),P("stage_src",null),P("out_of_kp",false),
                P("name",id.Name.Value),P("unit",id.Unit.Value),P("catalog_item_id",id.CatalogId.Value),
                P("price",row.Sale.Price.Value),P("purchase_price",row.Plan.Price.Value),
                P("financial_root_independent",true),P("financial_root_procurement_id",row.ProcurementId),
                new SqlWriteExpectation(new(SqlWriteEntity.System,id.SystemId,"contract_id"),SqlWriteValue.From(id.ContractId)),
                new SqlWriteExpectation(new(SqlWriteEntity.System,id.SystemId,"name"),SqlWriteValue.From(id.SystemName)),
                new SqlWriteExpectation(new(SqlWriteEntity.Contract,id.ContractId,"name"),SqlWriteValue.From(id.ContractName)),
                new SqlWriteExpectation(new(SqlWriteEntity.Procurement,row.ProcurementId!.Value,"cost_price"),row.Fact)
            };
            return values.Where(e=>!writes.Contains(e.Target));
        }

        internal SqlWriteScopePlan Scope(IReadOnlySet<SqlWriteTarget> writes)
        {
            var id=row.Sale.Identity;
            var read=Dependencies(writes).Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared));
            var membership=new[]{(SqlWriteEntity.System,id.SystemId),(SqlWriteEntity.Position,id.PositionId),
                (SqlWriteEntity.Procurement,row.ProcurementId!.Value)}
                .SelectMany(item=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure}
                    .Select(role=>new SqlWriteScopeRequest(new(item.Item1,item.Item2,role),SqlWriteLockMode.Shared)));
            return new(basis.Identity.IdentityScopes(false).Concat(membership).Concat(read)
                .Concat(basis.Identity.Dependencies().Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
                .Concat(writes.Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Exclusive))),estimateColorSelection:false,financialSelection:true);
        }

        internal bool MatchesNative(SqlMaterialMarkupOriginal actual)=>SameOperands(row,actual);

        // Existing independent-company guard has exactly this retained-plan
        // exception; it locks the root and all native absence ranges. The
        // existing operand reader verifies the retained row, NULL fact, both
        // scalars, native catalog/identity and raw formula bytes.
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx)
        {
            RequireIndependentCompanyRow(conn,tx,basis.Identity,Position,retainedRootPlan:row.ProcurementId);
            var actual=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,basis.Identity.ContractId,[Position]).Single();
            if(!MatchesNative(actual))throw InvalidRoot();
        }

        internal AddressedFinancialRoot Advance(SqlLinkedFinancialGraph.Snapshot expected)
        {
            var price=expected.Cells[new(SqlWriteEntity.Position,Position,"price")];
            var plan=expected.Cells[new(SqlWriteEntity.Position,Position,"purchase_price")];
            return new(basis with {Graph=expected},row with
            {
                Sale=new SqlPurchasePriceOriginal(row.Sale.Identity,price,row.Sale.Formulas,SqlPositionNumericField.SalePrice),
                Plan=new SqlPurchasePriceOriginal(row.Plan.Identity,plan,row.Plan.Formulas,SqlPositionNumericField.PurchasePrice)
            },rootField);
        }
    }
}
