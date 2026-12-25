using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateOrdinarySalesTests
{
    private static EstimateRow Row(double price) =>
        new(RowKind.Position,1,0,9,false,"1","Труба","м",1m,Money.FromDouble(price),
            Money.Amount(1m,Money.FromDouble(price)),null,false,"") { SystemId=7 };

    private static EstimateDocument Document(EstimateRow row) =>
        new(3,"Смета","КП","Объект","","A",0m,false,false,"",1,1,[row],[row],
            new(3,"kp","A",0,2.675m,0,2.675m,2.675m,0,1)) { RoundRows=false,SmrMode="sum" };

    [Fact]
    public void ApprovedNativeLineBelongsToTheExactDisplayedSnapshotNotItsDecimalLookalike()
    {
        const double lower=2.67499951, higher=2.67500049;
        var row=Row(lower);var equal=Row(higher);
        Assert.Equal(row,equal);Assert.NotSame(row,equal);
        var doc=Document(row);var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),3,1,7);
        var old=OrdinarySaleEvidence.Capture(3,7,9,false,1d,lower)!;
        var fresh=OrdinarySaleEvidence.Capture(3,7,9,false,1d,higher)!;
        var publication=EstimateReader.OrdinarySalesRead.Freeze(doc,cursor,[(equal,1d,higher),(row,1d,lower)],
            (_,_,p) => p==lower ? old : fresh,default);
        var shown=new EditableEstimateRow(row);
        Assert.Same(old,shown.ConfirmedSaleEvidence(doc,cursor,publication));
        Assert.Equal(2.67m,old.Amount); Assert.Equal(2.68m,shown.DisplayAmount); // no one-grid switch
        Assert.Null(new EditableEstimateRow(equal).ConfirmedSaleEvidence(doc,cursor,publication));
        Assert.Null(shown.ConfirmedSaleEvidence(doc with {},cursor,publication));
        Assert.Null(shown.ConfirmedSaleEvidence(doc,new(cursor.ProtocolEpoch,3,1,7),publication));
        var replaced=Document(equal);var next=new SqlWriteFeedCursor(cursor.ProtocolEpoch,4,1,7);
        var bad=EstimateReader.OrdinarySalesRead.Freeze(replaced,next,[(equal,1d,higher)],(_,_,_) => old,default);
        Assert.Null(bad.For(replaced,next,equal)); // stale native postimage despite matching six-place decimals
        var yes=EstimateReader.OrdinarySalesRead.Freeze(replaced,next,[(equal,1d,higher)],(_,_,_) => fresh,default);
        Assert.Equal(2.68m,new EditableEstimateRow(equal).ConfirmedSaleEvidence(replaced,next,yes)!.Amount);

        var settle=shown.BeginNumericPreview("price","2,68",2.675m);
        Assert.Null(shown.ConfirmedSaleEvidence(doc,cursor,publication));
        settle(PendingCellOutcome.Uncertain);
        Assert.Null(shown.ConfirmedSaleEvidence(doc,cursor,publication));
        shown.ClearPricePreview();var withdraw=shown.ShareCostPrice(null,()=>true,row with { Price=7m });
        Assert.Null(shown.ConfirmedSaleEvidence(doc,cursor,publication));
        withdraw();Assert.Same(old,shown.ConfirmedSaleEvidence(doc,cursor,publication));
        shown.QtyText="3";Assert.Null(shown.ConfirmedSaleEvidence(doc,cursor,publication));
    }

    [Fact]
    public void RawOwnedPendingRowCentsDoNotChangeCanonicalMoneyAndUnknownCannotPaint()
    {
        const double lower=2.67499951d,higher=2.67500049d;
        EstimateRow Native(double price,int id,int sort) => (Row(price) with {Id=id,SortKey=sort})
            .CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d,price,null));
        OrdinarySaleEvidence Proof(EstimateRow row,double raw)=>OrdinarySaleEvidence.Capture(3,7,row.Id,false,1d,raw)!;
        OrdinarySaleForecast Forecast(OrdinarySaleEvidence source,double raw)
        {
            Assert.True(Money.TryNativeSaleProduct(1d,raw,out var product));
            return new(source,1d,raw,product,Money.NativeSaleCents(product));
        }
        var a=Native(lower,9,1);var b=Native(lower,10,2);
        var aProof=Proof(a,lower);var bProof=Proof(b,lower);
        var shown=new EditableEstimateRow(a,aProof);var untouched=new EditableEstimateRow(b,bProof);
        var header=Row(lower) with {Kind=RowKind.System,Id=7,SortKey=0,Level=0,Qty=0m,Price=0m,Amount=5.35m};
        var doc=Document(a) with {Rows=[header,a,b],PositionsInOrder=[a,b],Positions=2,
            Totals=new(3,"kp","A",0m,5.35m,0m,5.35m,5.35m,0m,2)};
        string Text(decimal amount)=>EstimateVisualPolicy.AmountText(amount);
        Assert.Equal(Text(2.67m),shown.DisplayAmountText);
        var up=Forecast(aProof,higher);
        shown.PriceText="2.67500049";
        var first=shown.BeginNumericPreview("price","2,68",2.675m,up);
        Assert.Equal(Text(2.68m),shown.DisplayAmountText);
        var later=shown.BeginNumericPreview("price","2,68",2.675m,up);
        first(PendingCellOutcome.Rejected); // stale token must not erase the accepted successor
        Assert.Equal(Text(2.68m),shown.DisplayAmountText);
        later(PendingCellOutcome.Uncertain);
        Assert.Equal("…",shown.DisplayAmountText);
        later(PendingCellOutcome.Rejected);
        shown.RestoreRejectedNumericText("price","2.67500049");
        Assert.Equal(Text(2.67m),shown.DisplayAmountText);
        var applied=shown.BeginNumericPreview("price","2,68",2.675m,up);
        applied(PendingCellOutcome.Confirmed);
        Assert.Equal(Text(2.68m),shown.DisplayAmountText);

        // Same rendered price and canonical sum, different exact native sale.
        var higherRow=Native(higher,9,1);
        Assert.Equal(a,higherRow);
        var projected=a with {};
        var image=doc with { Rows=[header,projected,b],PositionsInOrder=[projected,b] };
        Assert.Null(SharedSaleFrame.Capture(doc,image,a,header));
        Assert.Same(up,SharedSaleFrame.Capture(doc,image,a,header,up)!.OrdinarySale);
        Assert.Null(SharedSaleFrame.Capture(doc,image,a,header,Forecast(Proof(a,higher),higher)));
        var highProof=Proof(higherRow,higher);
        shown=new EditableEstimateRow(higherRow,highProof);
        Assert.Equal(Text(2.68m),shown.DisplayAmountText);
        var inverse=shown.BeginNumericPreview("price","2,68",2.675m,Forecast(highProof,lower));
        Assert.Equal(Text(2.67m),shown.DisplayAmountText);
        inverse(PendingCellOutcome.Confirmed);
        Assert.Equal(Text(2.67m),shown.DisplayAmountText);
        Assert.Equal(2.68m,shown.DisplayAmount); // canonical calculation was not replaced
        var restored=Native(lower,9,1);
        Assert.Equal(Text(2.67m),new EditableEstimateRow(restored,Proof(restored,lower)).DisplayAmountText);
        Assert.Equal(Text(2.67m),untouched.DisplayAmountText);
        Assert.Equal(5.35m,image.Totals.Total);
    }

    [Theory]
    [InlineData(0d,0d,true)]
    [InlineData(0.0000001d,0d,false)]
    [InlineData(0d,0.0000001d,false)]
    public void CanonicalSparseContractReaderObservesUnconvertedTerms(double vat,double discount,bool expected)
    {
        using var table=new System.Data.DataTable();
        foreach(var type in new[] {typeof(int),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(double),typeof(double),typeof(double),typeof(double),typeof(double)}) table.Columns.Add("C"+table.Columns.Count,type);
        table.Rows.Add(3,"kp","A",vat,"sum",0d,0d,0d,0d,discount);
        using var reader=table.CreateDataReader(); bool? exact=null;
        var terms=Totals.ReadOwnedContractTerms(reader,(id,v,d) =>
        {
            Assert.Equal(3,id); Assert.Equal(vat,Assert.IsType<double>(v)); Assert.Equal(discount,Assert.IsType<double>(d));
            exact=EstimateReader.OrdinarySalesRead.ZeroTerms(v,d);
        });
        Assert.True(terms.HasValue); Assert.Equal(0m,terms.Value.VatRate); Assert.Equal(expected,exact);
    }

    [Fact]
    public void ZeroRatesCannotComeFromRoundedHeaderOrMissingColumns()
    {
        Assert.True(EstimateReader.OrdinarySalesRead.ZeroTerms(0d,0d));
        Assert.Equal(0m,Money.FromDouble(0.0000001d));
        Assert.False(EstimateReader.OrdinarySalesRead.ZeroTerms(0.0000001d,0d));
        Assert.False(EstimateReader.OrdinarySalesRead.ZeroTerms(0d,0.0000001d));
        Assert.False(EstimateReader.OrdinarySalesRead.ZeroTerms(DBNull.Value,0d));
        Assert.False(EstimateReader.OrdinarySalesRead.ZeroTerms(0d,null));
    }
}
