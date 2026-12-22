using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class PriceDiscountDisplayTests
{
    private static (SqlFinancialGraphCommand Command, EstimateDocument Source) Example(
        string? formula = null, bool hasAct = false, double qty = 3)
    {
        const long kp = 10, system = 100;
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Add(SqlWriteEntity kind, long id, string field, object? value) =>
            cells.Add(new(kind,id,field), SqlWriteValue.From(value));
        Add(SqlWriteEntity.Contract,kp,"object_id",20L);
        Add(SqlWriteEntity.Contract,kp,"smr_mode","sum");
        Add(SqlWriteEntity.Contract,kp,"smr_amount",0d);
        Add(SqlWriteEntity.Contract,kp,"name","КП");
        Add(SqlWriteEntity.System,system,"contract_id",kp);
        Add(SqlWriteEntity.Position,1,"system_id",system);
        Add(SqlWriteEntity.Position,1,"parent_id",null);
        Add(SqlWriteEntity.Position,1,"out_of_kp",false);
        Add(SqlWriteEntity.Position,1,"qty",qty);
        Add(SqlWriteEntity.Position,1,"price",123.45d);
        Add(SqlWriteEntity.Position,1,"formulas",formula);
        if (hasAct) Add(SqlWriteEntity.Act,12,"signed",true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),
            new(kp,20,Guid.NewGuid(),"kp","kp",null,null,null,"",null,null,null,false,true),
            new(kp,cells)) { EstimateCells=true };
        var command = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(original,10,false,true,Guid.NewGuid(),Guid.NewGuid());
        EstimateRow[] rows = [
            new EstimateRow(RowKind.System,0,0,0,false,"1","Система","",0,0,370.35m,null,false,"") {SystemId=100},
            new EstimateRow(RowKind.Position,1,1,1,false,"2","Труба","шт",3,123.45m,370.35m,null,false,"") {SystemId=100}
        ];
        var source = new EstimateDocument(10,"КП","","","","kp",20,true,false,"",1,1,rows,rows[1..],
            new(10,"kp","kp",20,0,0,0,0,0,1)) { RoundRows=true, SmrMode="sum" };
        return (command,EstimateDeletePreview.Calculate(source,rows,true));
    }

    [Fact]
    public void WholeRubleProjectionUsesPreparedRowPriceAndCanonicalVatNotDialogApproximation()
    {
        var (command, source) = Example();
        var preview = Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(command.PreviewEstimatePriceDiscount(source));
        Assert.Equal(111m,preview.Prices[1]);
        Assert.Equal(333m,preview.Money.PositionsInOrder[0].Amount);
        Assert.Equal(333m,preview.Money.Rows[0].Amount);
        Assert.Equal(66.60m,preview.Money.Totals.Vat);
        Assert.Equal(399.60m,preview.Money.Totals.Total);
        Assert.Equal(123.45m,source.PositionsInOrder[0].Price);
    }

    [Theory]
    [InlineData("{\"price\":\"a\"}",false,3)]
    [InlineData(null,true,3)]
    [InlineData(null,false,4)]
    public void NoOverlayForChangedFormulaLinkedActOrMismatchedQuantity(string? formula, bool hasAct, double qty)
    {
        var (command,source)=Example(formula,hasAct,qty);
        Assert.Null(command.PreviewEstimatePriceDiscount(source));
    }

    [Fact]
    public void SignedPartialOrUnreproducibleDocumentCannotSupplyTheProjection()
    {
        var (command,source)=Example();
        Assert.Null(command.PreviewEstimatePriceDiscount(source with { Locked=true }));
        Assert.Null(command.PreviewEstimatePriceDiscount(source with { Rows=[source.Rows[0]] }));
        Assert.Null(command.PreviewEstimatePriceDiscount(source with { Totals=source.Totals with { Total=0 } }));
    }
}
