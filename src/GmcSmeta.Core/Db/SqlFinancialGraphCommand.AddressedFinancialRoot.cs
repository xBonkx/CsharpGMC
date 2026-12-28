using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Display-only witness for an actual inverse's currently published root.
    // Keep the native quantity/map/procurement/fact comparison in the same
    // selector as the writer; no history admission or receipt is inferred.
    internal bool MatchesAddressedFinancialRootHistoryPreview(SqlFinancialGraphOriginal current,SqlMaterialMarkupOriginal row) =>
        inverse && addressedFinancialRoot is {} proof && current.Identity==original.Identity && current.FixtureNonce==FixtureNonce &&
        proof.MatchesNative(row) && AddressedFinancialRoot.MatchesGraph(current,row,allowSaleFact:proof.Field is "price" or "work_price");

    // Exact standalone company root with either witnessed procurement absence
    // or one existing unpriced procurement row. The same canonical material/sale DML and full raw map receipt are
    // reused; only the irrelevant graph-wide dependencies are removed.
    private sealed class AddressedFinancialRoot(SqlFinancialGraphOriginal basis,SqlMaterialMarkupOriginal row,string rootField,
        decimal? markupPercent=null,bool priceFormulaKey=false,bool materialsRateFormula=false,
        FinancialRootSeries.SummarySourceQuantityMetadata? sameSourceQuantity=null)
    {
        internal decimal? MarkupPercent=>markupPercent;
        internal long Position=>row.PositionId;
        internal string Field=>rootField;
        internal SqlMaterialMarkupOriginal Row=>row;
        internal static bool IsWorkField(string field)=>field is "work_cost" or "work_sell";
        private bool Work=>IsWorkField(rootField);
        private bool WorkPrice=>rootField=="work_price";
        internal bool ExactRateKey=>WorkPrice || priceFormulaKey;
        internal bool MaterialsRateFormula=>materialsRateFormula;
        internal FinancialRootSeries.SummarySourceQuantityMetadata? SameSourceQuantity=>sameSourceQuantity;
        internal static SqlWriteValue? Operand(SqlMaterialMarkupOriginal operand,string field)=>field switch
        {
            "qty"=>operand.Quantity,"price"=>operand.Sale.Price,"purchase_price"=>operand.Plan.Price,
            "work_cost"=>operand.WorkCost,"work_sell"=>operand.WorkSell,"work_price"=>operand.WorkPrice,_=>null
        };
        private SqlWriteValue? Amount=>Operand(row,rootField);
        private SqlWriteTarget ValueTarget=>new(SqlWriteEntity.Position,Position,rootField);
        private SqlWriteTarget FormulaTarget=>new(SqlWriteEntity.Position,Position,"formulas");
        // Formula-bearing roots retain their exact raw-map witness. A
        // work price has no formula target and reserves only its own field.
        internal SqlWriteScopePlan ReservedScope()=>Scope(Work?new HashSet<SqlWriteTarget>{ValueTarget}:
            new HashSet<SqlWriteTarget>{ValueTarget,FormulaTarget});

        // Reuse the owned identity quantity semantics: preserve all unrelated
        // logical keys and exact raw bytes when the quantity key is unchanged.
        internal static (SqlWriteValue Price,SqlWriteValue Formulas) PrepareQuantity(
            SqlWriteValue original,SqlWriteValue raw,string input)
            =>PrepareFormulaNumber(SqlPositionNumericField.Quantity,original,raw,input);

        internal static (SqlWriteValue Price,SqlWriteValue Formulas) PrepareEstimateRate(
            string field,SqlWriteValue original,SqlWriteValue raw,string input)
            =>PrepareFormulaNumber(field switch {
                "price"=>SqlPositionNumericField.SalePrice,"purchase_price"=>SqlPositionNumericField.PurchasePrice,
                "work_price"=>SqlPositionNumericField.WorkPrice,_=>throw InvalidRoot()
            },original,raw,input);

        private static (SqlWriteValue Price,SqlWriteValue Formulas) PrepareFormulaNumber(
            SqlPositionNumericField field,SqlWriteValue original,SqlWriteValue raw,string input)
        {
            var column=SqlPositionNumericPolicy.Column(field);
            var key=SqlFormulaKeyEvidence.Read(raw,column);
            var desired=SqlPositionNumericPolicy.Prepare(field,original,key,input);
            return (desired.Value,SqlFormulaKeyEvidence.Patch(raw,column,key,desired.Formula));
        }

        internal static bool SupportsWorkPrice(SqlFinancialGraphOriginal original,SqlMaterialMarkupOriginal row) =>
            row.WorkPrice is not null && FinancialRootHasPositionWorkPrices(original);

        // A sale may retain an actual procurement cost, including native zero.
        // The procurement row and its exact fact remain guarded operands, not
        // a plan-price write capability.
        internal static bool HasRetainedFact(SqlMaterialMarkupOriginal row) =>
            row.ProcurementId is >0 && row.Fact.Value is double fact && double.IsFinite(fact);

        internal static bool MatchesGraph(SqlFinancialGraphOriginal original,SqlMaterialMarkupOriginal row,bool allowSaleFact=false) =>
            MatchesGraphCore(original,row,allowSaleFact,groupOnlyOutsideNull:false);

        // The atomic material group writer uses ISNULL(out_of_kp,0)=0.
        // Only its separate native group authority may acknowledge raw NULL;
        // this is not a scalar root candidate or a quantity range witness.
        internal static bool MatchesNullOutsideMaterialGroupGraph(SqlFinancialGraphOriginal original,SqlMaterialMarkupOriginal row,bool sale) =>
            MatchesGraphCore(original,row,sale,groupOnlyOutsideNull:true);

        // The atomic System Work writer has its own current native range
        // proof, including procurement-bearing and raw NULL outside roots.
        // This read-side graph comparison never creates a scalar role.
        internal static bool MatchesSystemWorkGroupGraph(SqlFinancialGraphOriginal original,SqlMaterialMarkupOriginal row,bool outsideNull) =>
            MatchesGraphCore(original,row,allowSaleFact:true,groupOnlyOutsideNull:outsideNull,groupOnlyWork:true);

        private static bool MatchesGraphCore(SqlFinancialGraphOriginal original,SqlMaterialMarkupOriginal row,bool allowSaleFact,bool groupOnlyOutsideNull,bool groupOnlyWork=false)
        {
            var owner=original.Identity;var identity=row.Sale.Identity;var id=row.PositionId;
            if(!IsIndependentCompanyQuantityOwner(owner) || original.SummaryLink is not null ||
                original.Graph.OwnerId!=owner.ContractId || original.Graph.HasOtherContract ||
                row.ProcurementId is <=0 || row.Fact.Value is not null &&
                    !(allowSaleFact && HasRetainedFact(row)) ||
                row.ProcurementId is null && !groupOnlyOutsideNull && !groupOnlyWork && original.IndependentCompanyQuantities?.Contains(id)!=true ||
                row.Sale.Field!=SqlPositionNumericField.SalePrice || row.Plan.Field!=SqlPositionNumericField.PurchasePrice ||
                identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                !SqlPlainPositionRead.SameIdentity(identity,row.Plan.Identity) ||
                identity.ContractId!=owner.ContractId || identity.ObjectId!=owner.ObjectId ||
                identity.ProtocolEpoch!=owner.ProtocolEpoch || !identity.Form.MatchesNative(owner.Form) ||
                !row.Sale.Formulas.Equals(row.Plan.Formulas) || (row.WorkCost is null)!=(row.WorkSell is null))return false;
            var cells=original.Graph.Cells;
            bool Is(SqlWriteEntity entity,long key,string f,object? value)=>
                cells.TryGetValue(new(entity,key,f),out var actual)&&actual.MatchesNative(value);
            bool P(string f,object? value)=>Is(SqlWriteEntity.Position,id,f,value);
            return P("parent_id",null) && P("stage_src",null) && P("out_of_kp",groupOnlyOutsideNull?null:(object)false) &&
                P("system_id",identity.SystemId) && P("name",identity.Name.Value) && P("unit",identity.Unit.Value) &&
                P("price",row.Sale.Price.Value) && P("purchase_price",row.Plan.Price.Value) &&
                (row.Quantity is null || P("qty",row.Quantity.Value)) &&
                (row.WorkPrice is null || P("work_price",row.WorkPrice.Value)) &&
                (row.WorkCost is null || P("work_cost",row.WorkCost.Value) && P("work_sell",row.WorkSell!.Value)) &&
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

        internal bool CanApply(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,
            IReadOnlyList<SqlWriteChange> changes,bool inverse)
        {
            if(!ReferenceEquals(basis.Graph,original.Graph) || original.Identity!=basis.Identity || original.FixtureNonce!=basis.FixtureNonce ||
                changes.Count!=(Work?1:2) || !MatchesGraph(original,row,allowSaleFact:rootField is "price" or "work_price") ||
                WorkPrice && !SupportsWorkPrice(original,row) ||
                materialsRateFormula && (original.EstimateCells || rootField is not ("price" or "purchase_price") || !priceFormulaKey) ||
                priceFormulaKey && (rootField is not ("price" or "purchase_price") ||
                    !original.EstimateCells && !materialsRateFormula) ||
                sameSourceQuantity is {} metadata &&
                    (rootField!="qty" || original.EstimateCells || metadata.Owner!=original.Identity ||
                     metadata.Nonce!=original.FixtureNonce || metadata.Row.Id!=Position ||
                     metadata.Row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null} ||
                     metadata.Row.System!=row.Plan.Identity.SystemId || !metadata.Row.Name.Equals(row.Plan.Identity.Name) ||
                     !metadata.Row.Unit.Equals(row.Plan.Identity.Unit) || !metadata.Row.Catalog.Equals(row.Plan.Identity.CatalogId) ||
                     row.ProcurementId is not >0 || row.Fact.Value is not null ||
                     !SqlSummarySameNumericSelection.SourceOnlyQuantityExtra(metadata.Row.Extra)))return false;
            var amount=changes.SingleOrDefault(c=>c.Target==ValueTarget);
            if(Work)
                return row.ProcurementId is null && SupportsSummaryWork(original,Position,rootField) &&
                    amount is not null && Amount is {} before && before.Equals(amount.Expected) &&
                    amount.Desired.Value is null or double && (inverse || amount.Desired.Value is double) &&
                    !amount.Expected.Equals(amount.Desired) && SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,amount);
            var formula=changes.SingleOrDefault(c=>c.Target==FormulaTarget);
            if(amount is null || formula is null || Amount is not { } native || !amount.Expected.Equals(native) ||
                !formula.Expected.Equals(row.Plan.Formulas) ||
                sameSourceQuantity is {} sourceMap &&
                    !(formula.Expected.Equals(sourceMap.Row.Formulas) && formula.Desired.Equals(sourceMap.AfterFormulas) ||
                      inverse && formula.Expected.Equals(sourceMap.AfterFormulas) && formula.Desired.Equals(sourceMap.Row.Formulas)))return false;
            if(ExactRateKey)
                return SqlLinkedFinancialGraph.IsExactCellChanges(original.Graph,expected,changes) &&
                    (inverse || (amount.Desired.Value is double || materialsRateFormula && rootField=="purchase_price" &&
                        amount.Desired.Value is null && SqlFormulaKeyEvidence.Read(formula.Desired,rootField).Value is null) &&
                    formula.Desired.Equals(SqlFormulaKeyEvidence.Patch(formula.Expected,rootField,
                        SqlFormulaKeyEvidence.Read(formula.Expected,rootField),SqlFormulaKeyEvidence.Read(formula.Desired,rootField))));
            if(rootField!="qty")
                return formula.Desired.Equals(row.Plan.Formulas) && SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,amount);
            // Exact inverse is constructed only from the confirmed previous
            // command. It may restore the original raw bytes, not a normalized map.
            if(!SqlLinkedFinancialGraph.IsExactCellChanges(original.Graph,expected,changes))return false;
            if(inverse)return true;
            if(amount.Desired.Value is not double)return false;
            var desiredKey=SqlFormulaKeyEvidence.Read(formula.Desired,"qty");
            if(desiredKey.Value is string)
            {
                if(original.EstimateCells)return false;
                var verified=PrepareQuantity(native,formula.Expected,SqlScopedNumericCell.DisplayEvidence(amount.Desired,desiredKey));
                return verified.Price.Equals(amount.Desired) && verified.Formulas.Equals(formula.Desired);
            }
            return formula.Desired.Equals(SqlFormulaKeyEvidence.Patch(formula.Expected,"qty",
                SqlFormulaKeyEvidence.Read(formula.Expected,"qty"),SqlWriteValue.From(null)));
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
                new SqlWriteExpectation(new(SqlWriteEntity.Contract,id.ContractId,"name"),SqlWriteValue.From(id.ContractName))
            };
            var native=row.Quantity is null ? values.AsEnumerable() : values.Append(P("qty",row.Quantity.Value));
            // NULL is an exact absence witness, not a fictional procurement id.
            // Only a real retained row contributes an entity/fact dependency.
            if(row.ProcurementId is long plan)
                native=native.Append(new(new(SqlWriteEntity.Procurement,plan,"cost_price"),row.Fact));
            // Shared exact metadata dependencies, never write fields or
            // an extra fake receipt. The existing locked native guard
            // compares UTF-16 bytes and verifies manual-area absence.
            if(sameSourceQuantity is {} metadata)
                native=native.Append(P("extra_json",metadata.Row.Extra.Value)).Append(P("area_manual",null));
            if(Work)native=native.Append(P("formulas",row.Plan.Formulas.Value));
            if(WorkPrice)native=native.Append(new(new(SqlWriteEntity.Contract,id.ContractId,"smr_mode"),SqlWriteValue.From("pos")));
            // Only a calculated sale consumes the opposite work field.
            if(markupPercent.HasValue)native=native.Append(P("work_cost",row.WorkCost!.Value));
            return (rootField=="qty"?native.Append(P("area_summary",false)):native).Where(e=>!writes.Contains(e.Target));
        }

        internal SqlWriteScopePlan Scope(IReadOnlySet<SqlWriteTarget> writes)
        {
            var id=row.Sale.Identity;
            var read=Dependencies(writes).Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared));
            // Shared Position membership still conflicts with a supplier create,
            // even when there is no Procurement entity to pin. The native
            // guard also locks the position_id absence range before and after DML.
            var members=new List<(SqlWriteEntity,long)>{(SqlWriteEntity.System,id.SystemId),(SqlWriteEntity.Position,id.PositionId)};
            if(row.ProcurementId is long plan)members.Add((SqlWriteEntity.Procurement,plan));
            var membership=members.SelectMany(item=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure}
                    .Select(role=>new SqlWriteScopeRequest(new(item.Item1,item.Item2,role),SqlWriteLockMode.Shared)));
            return new(basis.Identity.IdentityScopes(false).Concat(membership).Concat(read)
                .Concat(basis.Identity.Dependencies().Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
                .Concat(writes.Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Exclusive))),estimateColorSelection:false,financialSelection:true);
        }

        internal bool MatchesNative(SqlMaterialMarkupOriginal actual)=>SameOperands(row,actual) &&
            (!markupPercent.HasValue || row.WorkCost is not null && row.WorkCost.Equals(actual.WorkCost)) &&
            (row.Quantity is null ? rootField!="qty" : row.Quantity.Equals(actual.Quantity)) &&
            (!(Work || WorkPrice) || Amount is {} expected && Operand(actual,rootField) is {} observed && expected.Equals(observed));

        // The existing independent-company guard locks the root and absence
        // ranges (including procurement), allowing only the exact retained
        // row if it exists. The operand reader verifies exact fact, both
        // scalars, native catalog/identity and raw formula bytes. A captured
        // quantity remains a peer CAS witness even in a later sale/plan edit.
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx)
        {
            var actual=RequireAddressedFinancialRootCurrent(conn,tx,basis,Position,row.ProcurementId,includeQuantity:row.Quantity is not null,
                includeWork:Work,includeWorkPrice:WorkPrice,retailPrice:rootField=="price",
                sameSourceOnlyExtra:sameSourceQuantity is null?null:(string)sameSourceQuantity.Row.Extra.Value!);
            if(!MatchesNative(actual))throw InvalidRoot();
        }

        // The pre-ACK reservation already holds one proven, immutable native
        // row (or the same seal's exact predecessor). Its next scalar and raw
        // map describe the whole local postimage; no temporary graph is needed.
        internal static SqlMaterialMarkupOriginal ProjectOperand(SqlMaterialMarkupOriginal row,SqlWriteChange amount,SqlWriteValue map,
            bool priceFormulaKey=false,bool allowMaterialGroupNull=false,bool allowPlanClear=false)
        {
            var field=amount.Target.Field;
            var before=Operand(row,field);
            if(amount.Target.Entity!=SqlWriteEntity.Position || amount.Target.Id!=row.PositionId ||
                before is null || !before.Equals(amount.Expected) ||
                amount.Desired.Value is not double && !(priceFormulaKey && amount.Desired.Value is null &&
                    (allowMaterialGroupNull && field is ("price" or "purchase_price") || allowPlanClear && field=="purchase_price")) ||
                !row.Sale.Formulas.Equals(row.Plan.Formulas) ||
                priceFormulaKey && field is not ("price" or "purchase_price") ||
                !priceFormulaKey && field is not ("qty" or "work_price") && !row.Plan.Formulas.Equals(map))throw InvalidRoot();
            return WithNativeScalars(row,field=="price"?amount.Desired:row.Sale.Price,
                field=="purchase_price"?amount.Desired:row.Plan.Price,map,field=="qty"?amount.Desired:row.Quantity,
                field=="work_cost"?amount.Desired:row.WorkCost,field=="work_sell"?amount.Desired:row.WorkSell,
                field=="work_price"?amount.Desired:row.WorkPrice);
        }

        // Both optimistic native rows and actual verified graph postimages use
        // the same operand construction. Never fabricate an uncaptured qty.
        private static SqlMaterialMarkupOriginal WithNativeScalars(SqlMaterialMarkupOriginal source,SqlWriteValue price,
            SqlWriteValue plan,SqlWriteValue map,SqlWriteValue? qty,SqlWriteValue? workCost,SqlWriteValue? workSell,SqlWriteValue? workPrice) => source with
        {
            Sale=source.Sale.Price.Equals(price) && source.Sale.Formulas.Equals(map)?source.Sale:
                new SqlPurchasePriceOriginal(source.Sale.Identity,price,map,SqlPositionNumericField.SalePrice),
            Plan=source.Plan.Price.Equals(plan) && source.Plan.Formulas.Equals(map)?source.Plan:
                new SqlPurchasePriceOriginal(source.Plan.Identity,plan,map,SqlPositionNumericField.PurchasePrice),
            Quantity=qty,WorkCost=workCost,WorkSell=workSell,WorkPrice=workPrice
        };

        internal AddressedFinancialRoot Advance(SqlLinkedFinancialGraph.Snapshot expected)
        {
            var price=expected.Cells[new(SqlWriteEntity.Position,Position,"price")];
            var plan=expected.Cells[new(SqlWriteEntity.Position,Position,"purchase_price")];
            var map=expected.Cells[new(SqlWriteEntity.Position,Position,"formulas")];
            return new(basis with {Graph=expected},WithNativeScalars(row,price,plan,map,
                row.Quantity is null?null:expected.Cells[new(SqlWriteEntity.Position,Position,"qty")],
                row.WorkCost is null?null:expected.Cells[new(SqlWriteEntity.Position,Position,"work_cost")],
                row.WorkSell is null?null:expected.Cells[new(SqlWriteEntity.Position,Position,"work_sell")],
                row.WorkPrice is null?null:expected.Cells[new(SqlWriteEntity.Position,Position,"work_price")]),rootField,markupPercent,
                priceFormulaKey,materialsRateFormula,sameSourceQuantity);
        }
    }
}
