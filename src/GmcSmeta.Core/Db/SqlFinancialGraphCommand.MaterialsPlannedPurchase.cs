using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal long? MaterialsPlannedPurchasePositionId => materialsPlannedPurchase?.PositionId;

    // The full financial graph knows the native price and its owner, but not
    // whether that price is obscured by a current invoice. The exact operand
    // comes from the same Materials Snapshot, never from display text.
    internal static bool MaterialsPlanOwner(SqlSectionIdentity owner) =>
        owner is { Kind: "kp", CompanyId: > 0, AgreementId: null, BaseContractId: null,
            StageOf: null, AnnexNumber: "", Locked: false, Schema32Fixture: true };

    internal static bool SupportsMaterialsPlannedPurchase(SqlFinancialGraphOriginal graph, SqlMaterialMarkupOriginal row) =>
        SupportsMaterialsPlannedPurchase(graph, row, null);

    // Construction and use are scoped to this immutable graph. A caller cannot
    // supply a foreign/empty link set to bypass the scalar command's predicate.
    internal static Func<SqlMaterialMarkupOriginal, bool> SummaryPlanSelection(SqlFinancialGraphOriginal graph,
        int count, CancellationToken token)
    {
        if (count < 2) return row => SupportsMaterialsPlannedPurchase(graph, row) || SupportsLinkedMaterialsPlannedPurchase(graph,row,token);
        HashSet<long>? linked = null;
        bool Linked(long position)
        {
            if (linked is null)
            {
                linked = [];
                foreach (var cell in graph.Graph.Cells)
                {
                    token.ThrowIfCancellationRequested();
                    if (cell.Key.Entity == SqlWriteEntity.Position && cell.Key.Field is "parent_id" or "stage_src" &&
                        cell.Value.Value is long id) linked.Add(id); // exact MatchesNative(long), not a conversion
                }
            }
            return linked.Contains(position);
        }
        return row => { token.ThrowIfCancellationRequested(); return SupportsMaterialsPlannedPurchase(graph, row, Linked) || SupportsLinkedMaterialsPlannedPurchase(graph,row,token); };
    }

    private static bool SupportsMaterialsPlannedPurchase(SqlFinancialGraphOriginal graph, SqlMaterialMarkupOriginal row,
        Func<long,bool>? linked) => SupportsMaterialsPlannedPurchaseCore(graph,row) &&
        !(linked?.Invoke(row.PositionId) ?? graph.Graph.Cells.Any(cell => cell.Key.Entity == SqlWriteEntity.Position &&
            cell.Key.Field is "parent_id" or "stage_src" && cell.Value.MatchesNative(row.PositionId)));

    private static bool SupportsMaterialsPlannedPurchaseCore(SqlFinancialGraphOriginal graph,SqlMaterialMarkupOriginal row)
    {
        var owner = graph.Identity;
        var plan = row.Plan;
        var id = plan.PositionId;
        if (!MaterialsPlanOwner(owner) || graph.Graph.OwnerId != owner.ContractId || row.ProcurementId is <= 0 || row.Fact.Value is not null ||
            plan.Field != SqlPositionNumericField.PurchasePrice || plan.Price.Value is double raw && !double.IsFinite(raw) ||
            plan.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false } ||
            !SqlPlainPositionRead.SameIdentity(row.Sale.Identity, plan.Identity) ||
            plan.ContractId != owner.ContractId || plan.ProtocolEpoch != owner.ProtocolEpoch ||
            plan.Identity.ObjectId != owner.ObjectId || !plan.Identity.Form.MatchesNative(owner.Form) ||
            !TryGetEditorEvidence(graph,id,"purchase_price",out var native,out _) || !plan.Price.Equals(native))
            return false;

        bool Match(string field, object? value) =>
            graph.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var cell) && cell.MatchesNative(value);
        return Match("parent_id",null) && Match("stage_src",null) && Match("out_of_kp",false) &&
            Match("system_id",plan.Identity.SystemId) && Match("name",plan.Identity.Name.Value) &&
            Match("unit",plan.Identity.Unit.Value) && Match("formulas",plan.Formulas.Value);
    }

    // This only selects an idle linked literal candidate. The same native pair,
    // complete incoming ranges and empty fact/supplier still require Capture.
    internal static bool SupportsLinkedMaterialsPlannedPurchase(SqlFinancialGraphOriginal graph,SqlMaterialMarkupOriginal row,
        CancellationToken token=default)
    {
        if(graph.EstimateCells || !graph.Graph.HasOtherContract || graph is not {SummaryLink:null,HistoricalSale:null} ||
            !SupportsMaterialsPlannedPurchaseCore(graph,row))return false;
        var owner=graph.Identity;var id=row.PositionId;var topology=graph.Graph.LinkedTopology(token);
        if(topology.Incoming(id) is not [var copy] || topology.Incoming(copy).Count!=0 ||
            topology.Parents.Contains(id) || topology.Parents.Contains(copy) || topology.ActPositions.Contains(id) ||
            topology.ActPositions.Contains(copy) || topology.ProtectedOwners.Contains(owner.ContractId) ||
            topology.StageHeaders.Count is <1 or >64)return false;
        SqlWriteValue? V(SqlWriteEntity e,long position,string field)=>graph.Graph.Cells.GetValueOrDefault(new(e,position,field));
        bool Is(SqlWriteEntity e,long position,string field,object? value)=>V(e,position,field)?.MatchesNative(value)==true;
        const SqlWriteEntity P=SqlWriteEntity.Position,S=SqlWriteEntity.System,C=SqlWriteEntity.Contract;
        return V(P,id,"system_id")?.Value is long sy && V(P,copy,"system_id")?.Value is long cs && sy!=cs &&
            V(S,cs,"contract_id")?.Value is long rest && rest!=owner.ContractId &&
            Is(S,sy,"contract_id",owner.ContractId) && Is(S,sy,"stage_sys_src",null) && Is(S,cs,"stage_sys_src",sy) &&
            Is(P,copy,"parent_id",null) && Is(P,copy,"stage_src",id) && Is(P,copy,"out_of_kp",false) &&
            V(P,id,"price") is {Value:double amount} sale && amount>=0 && sale.Equals(V(P,copy,"price")) &&
            Is(C,owner.ContractId,"smr_mode","sum") && Is(C,owner.ContractId,"stage_rest",false) &&
            Is(C,rest,"object_id",owner.ObjectId) && Is(C,rest,"kind","kp") && Is(C,rest,"stage_of",owner.ContractId) &&
            Is(C,rest,"stage_rest",true) && Is(C,rest,"stage_sum",null) && Is(C,rest,"locked",false) &&
            Is(SqlWriteEntity.Object,owner.ObjectId,"archived",false) &&
            topology.StageHeaders.Any(h=>h.Id==rest) && topology.StageHeaders.Any(h=>Is(C,h.Id,"stage_rest",false) &&
                V(C,h.Id,"stage_sum")?.Value is double fixedSum && fixedSum>=0 && Is(C,h.Id,"locked",true));
    }

    internal static bool MatchesLinkedPlanNative(SqlMaterialMarkupOriginal row,long? procurement,
        GmcSmeta.Core.Domain.Totals.NativeClientValues? sale,NativeCostInputs? costs) =>
        row.ProcurementId is >0 && row.ProcurementId==procurement && row.Fact.Value is null &&
        row.Quantity is {} qty && sale is {} raw && raw.MatchesSaleBefore("qty",qty) &&
        raw.MatchesSaleBefore("price",row.Sale.Price) && costs is {SupplierKnown:true,SupplierId:null} native &&
        native.MatchesBefore("purchase_price",row.Plan.Price) && native.MatchesBefore("cost_price",row.Fact);

    // This witness is only for the existing idle, full graph price writer.
    // It is not a plain scalar/series operand or a new route for child edits.
    internal sealed record DerivedMaterialsPlan(SqlEstimateIdentityOriginal Identity,CostMaterialsPosition Source,
        IReadOnlyList<CostMaterialsPosition> Children);

    internal static bool SupportsDerivedMaterialsPlannedPurchase(SqlFinancialGraphOriginal graph,SqlMaterialMarkupOriginal row,
        DerivedMaterialsPlan derived)
    {
        var source=derived.Source;var identity=derived.Identity;long id=row.PositionId;
        if(!SupportsMaterialsPlannedPurchaseCore(graph,row) || !SupportsMaterialsDerivedRootSale(graph,identity,source) ||
            graph.Graph.HasLinkedWarmTerms || source.Id!=id || row.ProcurementId is not >0 || row.ProcurementId!=source.NativeProcurementId ||
            row.Quantity is not {} qty || source.NativeReadValues is not {} raw || !raw.MatchesSaleBefore("qty",qty) ||
            !raw.MatchesSaleBefore("price",row.Sale.Price) || source.NativeCostValues is not {SupplierKnown:true} costs ||
            !costs.MatchesBefore("purchase_price",row.Plan.Price) || !costs.MatchesBefore("cost_price",row.Fact) ||
            SqlMaterialMarkupOriginal.SummaryPlanDisplay(row.Plan.Price)!=source.Plan || !identity.Rows.TryGetValue(id,out var root) ||
            root.Manual.Value is not null || !qty.Equals(root.Quantity) || !root.Catalog.Equals(row.Plan.Identity.CatalogId) ||
            derived.Children.Count==0)return false;
        bool Exact(long position,string field,SqlWriteValue native)=>
            graph.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,field),out var actual)&&actual.Equals(native);
        var direct=identity.Rows.Values.Where(p=>p.Parent==id).ToDictionary(p=>p.Id);
        if(direct.Count!=derived.Children.Count)return false;
        var children=new HashSet<long>();
        foreach(var child in derived.Children)
        {
            if(!children.Add(child.Id) || !direct.TryGetValue(child.Id,out var own) || own is not {StageSource:null,SourceOwner:null,Outside:false} ||
                own.System!=source.SystemId || identity.HasChildren(child.Id) || child.ParentId!=id || child.SystemId!=source.SystemId ||
                child.IsAreaSummary || child.Work || child.Plan is not null || child.Fact is not null ||
                !own.Name.MatchesNative(child.Name) || !own.Unit.MatchesNative(child.Unit) ||
                child.NativeReadValues is not {} childRaw || !childRaw.MatchesSaleDisplay(child.Qty,child.Price) ||
                !childRaw.MatchesSaleBefore("qty",own.Quantity) ||
                !Exact(child.Id,"qty",own.Quantity) || !Exact(child.Id,"name",own.Name) || !Exact(child.Id,"unit",own.Unit) ||
                !Exact(child.Id,"formulas",own.Formulas) ||
                child.NativeCostValues is not {SupplierKnown:true} native ||
                !native.MatchesBefore("purchase_price",SqlWriteValue.From(null)) || !native.MatchesBefore("cost_price",SqlWriteValue.From(null)) ||
                !Exact(child.Id,"parent_id",SqlWriteValue.From(id)) || !Exact(child.Id,"stage_src",SqlWriteValue.From(null)) ||
                !Exact(child.Id,"out_of_kp",SqlWriteValue.From(false)) || !Exact(child.Id,"system_id",SqlWriteValue.From(own.System)) ||
                !Exact(child.Id,"purchase_price",SqlWriteValue.From(null)))return false;
        }
        // Every incoming parent must be one of the reviewed direct children;
        // stage links and grandchildren are not admitted by this route.
        return graph.Graph.Cells.All(cell=>cell.Key.Entity!=SqlWriteEntity.Position || cell.Value.Value is not long target ||
            target!=id && !children.Contains(target) || (cell.Key.Field switch
            {"stage_src"=>false,"parent_id"=>target==id && children.Contains(cell.Key.Id),_=>true}));
    }

    private bool derivedMaterialsPlan;
    internal bool IsDerivedMaterialsPlan=>derivedMaterialsPlan;
    internal static SqlFinancialGraphCommand CreateMaterialsPlannedPurchase(SqlFinancialGraphOriginal graph,
        SqlMaterialMarkupOriginal row, string input, Guid operation, Guid session,DerivedMaterialsPlan? derived=null)
    {
        if (derived is null ? !SupportsMaterialsPlannedPurchase(graph,row) : !SupportsDerivedMaterialsPlannedPurchase(graph,row,derived))
            throw new SqlWriteDependencyException("План закупа недоступен: изменились исходные данные или есть факт по счёту.");
        var command=CreateCellsCore(graph,"purchase_price",new Dictionary<long,string> { [row.PositionId] = input },
            operation,session,nullActPriceIsZero:true,materialsPlan:row);
        command.derivedMaterialsPlan=derived is not null;
        return command;
    }

    internal bool MatchesMaterialsPlannedPurchaseFact(SqlMaterialMarkupOriginal? row) =>
        materialsPlannedPurchase is { } basis && row is not null &&
        basis.ProcurementId == row.ProcurementId && row.Fact.Value is null &&
        SqlPlainPositionRead.SameIdentity(basis.Plan.Identity,row.Plan.Identity);

    internal SqlWriteAppliedChange? OwnLiteralCompanyPlan(SqlWriteReceipt receipt,Guid session) =>
        !derivedMaterialsPlan && materialsPlannedPurchase is {ProcurementId:>0} basis && basis.Fact.Value is null &&
        IsIndependentCompanyQuantityOwner(original.Identity)
            ? OwnLiteralCompanyScalar(receipt,session,basis.PositionId,"purchase_price") : null;

    // The writer's graph terminal and the native plan/FLOAT, sale and exact
    // existing procurement row with NULL fact must agree in the same Snapshot.
    // The plan must not be mistaken for an independent no-procurement root.
    internal SqlFinancialGraphOriginal? AfterOwnCompanyPlan(SqlFinancialGraphOriginal displayed,
        SqlEstimateIdentityOriginal native,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteReceipt own,Guid session,
        SqlMaterialMarkupOriginal currentPlan,Func<bool> termsCurrent)
    {
        if(OwnLiteralCompanyPlan(own,session) is not { } value || !MatchesOwnCompanyGraphOriginal(displayed) ||
            !SqlLinkedFinancialGraph.Same(original.Graph,displayed.Graph) || !page.ProvesCellWrites(floor,[own],exactFifo:true) ||
            !MatchesMaterialsPlannedPurchaseFact(currentPlan) || currentPlan.PositionId!=value.Target.Id ||
            displayed.IndependentCompanyQuantities?.Contains(value.Target.Id)!=false) return null;
        return ConfirmOwnCompanyScalarRows(displayed,native,floor,[(value,own.Changes[0].After,currentPlan.Plan.Price)],
            expected,null,termsCurrent,currentPlan);
    }

    private static IEnumerable<SqlWriteExpectation> MaterialsPlannedPurchaseDependencies(SqlMaterialMarkupOriginal row)
    {
        // Absence and an existing procurement row with NULL cost are distinct.
        yield return new(new(SqlWriteEntity.Position,row.PositionId,"material_plan_procurement_id"),
            SqlWriteValue.From(row.ProcurementId));
        if (row.ProcurementId is long procurement)
            yield return new(new(SqlWriteEntity.Procurement,procurement,"cost_price"),row.Fact);
    }

    internal const string MaterialsPlannedPurchaseFactSql = """
        SELECT TOP(2) id,cost_price
        FROM dbo.procurement WITH (HOLDLOCK,FORCESEEK)
        WHERE position_id=@id;
        """;

    private static void RequireMaterialsPlannedPurchaseFact(SqlConnection conn, SqlTransaction tx,
        SqlMaterialMarkupOriginal row)
    {
        // Lock either the exact existing row or the missing position_id key
        // range in the existing unique index, through the journal and COMMIT.
        using var command = new SqlCommand(MaterialsPlannedPurchaseFactSql,conn,tx);
        command.Parameters.Add("@id",SqlDbType.BigInt).Value=row.PositionId;
        using var reader = command.ExecuteReader();
        if (!IsExactMaterialsPlannedPurchaseFact(reader,row.ProcurementId))
            throw new SqlWriteDependencyException("Изменился факт по счёту или строка закупки. План не сохранён.");
    }

    internal static bool IsExactMaterialsPlannedPurchaseFact(IDataReader reader, long? expectedProcurement)
    {
        if (!reader.Read()) return expectedProcurement is null && !reader.NextResult();
        return expectedProcurement is > 0 && !reader.IsDBNull(0) &&
            SqlInteger.ReadInt64(reader,0) == expectedProcurement && reader.IsDBNull(1) &&
            !reader.Read() && !reader.NextResult();
    }
}
