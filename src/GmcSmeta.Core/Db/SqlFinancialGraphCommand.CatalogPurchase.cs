using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private readonly bool catalogPurchase;

    internal static bool SupportsCatalogPurchase(SqlFinancialGraphOriginal o) =>
        o.Identity is { Kind:"kp",StageOf:null,Locked:false,BaseContractId:null,AgreementId:null,AnnexNumber:"",Schema32Fixture:true } &&
        o.Identity.ContractId==o.Graph.OwnerId &&
        o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Object,o.Identity.ObjectId,"archived"),out var archived) && archived.MatchesNative(false) &&
        o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,o.Graph.OwnerId,"stage_rest"),out var rest) && rest.MatchesNative(false);

    internal static SqlFinancialGraphCommand? CreateCatalogPurchase(SqlFinancialGraphOriginal o,SqlCatalogPurchaseSource source,Guid operation,Guid session)
    {
        if (!SupportsCatalogPurchase(o) || source.Owner!=o.Graph.OwnerId)
            throw new SqlWriteDependencyException("Заполнение закупа доступно только для открытого обычного КП.");
        var selected=source.Choices();
        if (selected.Count==0) return null;
        var direct=new List<SqlWriteChange>();
        foreach (var (id,amount) in selected)
        {
            if (!TryGetEditorEvidence(o,id,"purchase_price",out var blank,out var formula) || blank.Value is not null)
                throw new SqlWriteDependencyException("Исходная цена уже заполнена или изменилась формула.");
            var value=new SqlWriteTarget(SqlWriteEntity.Position,id,"purchase_price");
            var map=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas"); var raw=o.Graph.Cells[map];
            direct.Add(new(value,blank,SqlWriteValue.From(amount)));
            // The common batch physically sets the raw formula map even when no
            // key was present. Reserve its exclusive scope and unchanged receipt.
            direct.Add(new(map,raw,formula.Value is null ? raw : SqlFormulaKeyEvidence.Patch(raw,"purchase_price",formula,SqlWriteValue.From(null))));
        }
        var expected=SqlLinkedFinancialGraph.Project(o.Graph,direct,false,false,[]);
        var ids=selected.Keys.ToHashSet(); var witness=source.Evidence(ids);
        void Guard(SqlConnection c,SqlTransaction tx)
        {
            var current=SqlCatalogPurchaseSource.Read(c,tx,source.Owner,ids,default);
            if (witness!=current.Evidence(ids)) throw new SqlWriteDependencyException("Состав номенклатуры или цена источника изменились. Обновите Материалы.");
        }
        return new(o,expected,operation,session,(conn,tx,_)=>SqlServerDatabase.ApplyFinancialCellsCore(conn,tx,
            source.Owner,o.Identity.ObjectId,"purchase_price",direct,o.Graph,expected),externalGuard:Guard,
            extraDependencies:[new(new(SqlWriteEntity.Contract,source.Owner,"catalog_purchase_source"),SqlWriteValue.From(witness))],witnesses:direct,catalogPurchase:true);
    }
}
