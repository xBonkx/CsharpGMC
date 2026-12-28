using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySamePendingMoneyTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);

    private static (SqlFinancialGraphOriginal Basis,SqlMaterialMarkupOriginal Qty) Opening(string? formulas="{}")
    {
        var epoch=Guid.NewGuid();
        var identity=new SqlSectionIdentity(10,19,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void C(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        C(SqlWriteEntity.Object,19,"archived",false);C(SqlWriteEntity.Contract,10,"name","KP");
        C(SqlWriteEntity.Contract,10,"kind","kp");C(SqlWriteEntity.Contract,10,"stage_of",null);
        C(SqlWriteEntity.System,22,"contract_id",10L);C(SqlWriteEntity.System,22,"stage_sys_src",null);
        C(SqlWriteEntity.System,22,"name","system");
        foreach(long id in new[]{3L,4L,5L})
        {
            void Put(string f,object? value)=>C(SqlWriteEntity.Position,id,f,value);
            Put("system_id",22L);Put("parent_id",null);Put("stage_src",null);Put("out_of_kp",false);
            Put("name",id==5?"valve":"panel");Put("unit","m");Put("price",12d);Put("purchase_price",4d);
            Put("qty",8d);Put("formulas",id==5?formulas:"{}");
        }
        // The same native typed root constructor used by the financial series tests.
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(long),typeof(double),typeof(long)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(epoch,22L,19L,"valve","m",DBNull.Value,12d,"KP","system","",4d,
            (object?)formulas??DBNull.Value,505L,DBNull.Value,5L);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var root=new SqlNoteWriteBaseline(reader,10,5,schema32Fixture:true);
        var operand=new SqlMaterialMarkupOriginal(
            new SqlPurchasePriceOriginal(root,V(12d),V(formulas),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(root,V(4d),V(formulas),SqlPositionNumericField.PurchasePrice),
            505L,V(null)) with {Quantity=V(8d),ProcurementId=null};
        return (new(Guid.NewGuid().ToString("N"),identity,new(10,cells)){EstimateCells=false,
            IndependentCompanyQuantities=new HashSet<long>{3,4,5}},operand);
    }

    [Fact]
    public void CompleteGroupLiteralAndSealedQuantityExcludeStaleOrChangedNativeFormulas()
    {
        var (basis,operand)=Opening();
        SqlWriteChange Price(long id,double before=12,double after=13)=>new(P(id,"price"),V(before),V(after));
        SqlWriteChange Formula(long id,object? before=null,object? after=null)=>new(P(id,"formula_price"),V(before),V(after));
        SqlWriteChange[] changes=[Formula(3),Price(3),Formula(4),Price(4)];
        Assert.Equal(new[]{Price(3),Price(4)},SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],changes));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,3],changes));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3),Price(3),Formula(4),Price(5)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Price(3),Price(3),Formula(4),Price(4)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3),Price(3,11),Formula(4),Price(4)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3,"=2*6",null),Price(3),Formula(4),Price(4)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3),Price(3,12,12),Formula(4),Price(4,12,12)]));
        var cells=basis.Graph.Cells.ToDictionary();
        cells[P(3,"formulas")]=V("{\"price\":\"=2*6\"}");
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis with {Graph=new(10,cells)},[3,4],changes));

        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,operand}})!;
        Assert.True(series.TryProject(basis,5,"qty","9",null,out var ticket));
        Assert.Equal(new SqlWriteChange(P(5,"qty"),V(8d),V(9d)),SqlSummarySamePendingMoney.QuantityLiteral(basis,series,ticket));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis with {},series,ticket));
        Assert.True(series.TryProject(basis,5,"qty","10",ticket,out var repeated));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis,series,repeated));
        Assert.True(series.TryProject(basis,5,"price","17",null,out var otherField));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis,series,otherField));
        var (formulaBasis,formulaOperand)=Opening("{\"qty\":\"=2*4\"}");
        var formulaSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(formulaBasis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,formulaOperand}})!;
        Assert.True(formulaSeries.TryProject(formulaBasis,5,"qty","9",null,out var removesFormula));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(formulaBasis,formulaSeries,removesFormula));
    }
}