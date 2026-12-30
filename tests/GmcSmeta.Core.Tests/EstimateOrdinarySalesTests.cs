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
    public void ExactUnchangedNativeSaleReadbackDoesNotNotifyUntouchedRows()
    {
        const double raw = 2.67499951d;
        var notifications = 0;
        for (int id = 1; id <= 1000; id++)
        {
            var source = (Row(raw) with { Id = id }).CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d, raw, null));
            var proof = OrdinarySaleEvidence.Capture(3, 7, id, false, 1d, raw)!;
            var shown = new EditableEstimateRow(source, proof);
            shown.PropertyChanged += (_, _) => notifications++;
            Assert.True(shown.TryReuseAuthoritative(source, proof));
            Assert.Same(source, shown.Source);
            Assert.Equal(EstimateVisualPolicy.AmountText(2.67m), shown.DisplayAmountText);
            Assert.Equal(2.68m, shown.DisplayAmount);
        }
        Assert.Equal(0, notifications);

        // The preexisting no-native-proof fast path is unchanged.
        var plainSource = Row(raw);
        var plain = new EditableEstimateRow(plainSource);
        plain.PropertyChanged += (_, _) => notifications++;
        Assert.True(plain.TryReuseAuthoritative(plainSource));
        Assert.Equal(0, notifications);
    }

    [Fact]
    public void NativeSaleReadbackStillRefreshesDifferentProofOrSource()
    {
        const double lower = 2.67499951d, higher = 2.67500049d;
        var source = Row(lower).CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d, lower, null));
        var proof = OrdinarySaleEvidence.Capture(3, 7, source.Id, false, 1d, lower)!;
        var nextProof = OrdinarySaleEvidence.Capture(3, 7, source.Id, false, 1d, lower)!;
        Assert.NotSame(proof, nextProof);
        var shown = new EditableEstimateRow(source, proof);
        var notifications = new List<string?>();
        shown.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        Assert.True(shown.TryReuseAuthoritative(source, nextProof));
        Assert.Contains(nameof(EditableEstimateRow.DisplayAmountText), notifications);
        notifications.Clear();
        Assert.True(shown.TryReuseAuthoritative(source));
        Assert.Contains(nameof(EditableEstimateRow.DisplayAmountText), notifications);
        Assert.Equal(EstimateVisualPolicy.AmountText(2.68m), shown.DisplayAmountText);
        notifications.Clear();
        Assert.True(shown.TryReuseAuthoritative(source, proof));
        Assert.Contains(nameof(EditableEstimateRow.DisplayAmountText), notifications);
        Assert.Equal(EstimateVisualPolicy.AmountText(2.67m), shown.DisplayAmountText);

        var clone = Row(lower).CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d, lower, null));
        Assert.NotSame(source, clone);
        notifications.Clear();
        Assert.True(shown.TryReuseAuthoritative(clone, proof));
        Assert.Same(clone, shown.Source);
        Assert.Contains(nameof(EditableEstimateRow.DisplayAmountText), notifications);
        var changed = Row(higher).CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d, higher, null));
        var changedProof = OrdinarySaleEvidence.Capture(3, 7, changed.Id, false, 1d, higher)!;
        Assert.Equal(clone, changed); // canonical decimal equal, native operands not equal
        Assert.False(shown.TryReuseAuthoritative(changed, changedProof));
        Assert.Same(clone, shown.Source);
        Assert.Equal(EstimateVisualPolicy.AmountText(2.68m), new EditableEstimateRow(changed, changedProof).DisplayAmountText);
        Assert.False(shown.TryReuseAuthoritative(clone with { SortKey = clone.SortKey + 1 }, proof));
    }

    [Fact]
    public void SameNativeSaleProofDoesNotBypassAnyActivePreviewOrDirtyText()
    {
        const double raw = 2.67499951d;
        var source = (Row(raw) with { CostColor = "#FFF1A8", WorkPrice = 4m })
            .CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d, raw, null));
        var proof = OrdinarySaleEvidence.Capture(3, 7, source.Id, false, 1d, raw)!;
        var clean = new EditableEstimateRow(source, proof);
        clean.FillArea();
        void Check(Action<EditableEstimateRow> edit)
        {
            var row = new EditableEstimateRow(source, proof);
            row.FillArea();
            edit(row);
            var events = new List<string?>();
            row.PropertyChanged += (_, e) => events.Add(e.PropertyName);
            Assert.True(row.TryReuseAuthoritative(source, proof));
            Assert.Contains(nameof(EditableEstimateRow.DisplayAmountText), events);
            Assert.True(row.UneditedRootMoney);
            Assert.Equal(clean.DisplayAmountText, row.DisplayAmountText);
            Assert.Equal(clean.DisplayWorkAmount, row.DisplayWorkAmount);
            Assert.Equal(clean.Name, row.Name);
            Assert.Equal(clean.QtyText, row.QtyText);
            Assert.Equal(clean.PriceText, row.PriceText);
            Assert.Equal(clean.PreviewQtyText, row.PreviewQtyText);
            Assert.Equal(clean.PreviewPriceText, row.PreviewPriceText);
            Assert.Equal(clean.PreviewWorkText, row.PreviewWorkText);
            Assert.Equal(clean.PreviewPriceStatus, row.PreviewPriceStatus);
            Assert.Equal(clean.RowColor, row.RowColor);
            Assert.Equal(clean.AreaUnitEditText, row.AreaUnitEditText);
            Assert.Equal(clean.AreaManualFlag, row.AreaManualFlag);
        }
        Check(row => { row.Name = "changed"; row.QtyText = "8"; row.PriceText = "9"; row.WorkText = "10"; });
        Check(row => row.BeginNumericPreview("qty", "8", 8m)(PendingCellOutcome.Confirmed));
        Check(row => row.BeginPricePreview("9", 9m)(PendingCellOutcome.Uncertain));
        Check(row => row.BeginColorPreview("#D4F0C8")(PendingCellOutcome.Confirmed));
        Check(row => row.BeginManualAreaPreview(6d)(PendingCellOutcome.Confirmed));
        Check(row => { _ = row.ShareCostPrice(null, () => true, source with { Price = 9m }); });

        var retained = new EditableEstimateRow(source, proof);
        PendingCellDisplay.Edit? token = null;
        retained.BeginPricePreview("9", 9m, capturePriceEdit: edit => token = edit);
        var retainedEvents = new List<string?>();
        retained.PropertyChanged += (_, e) => retainedEvents.Add(e.PropertyName);
        Assert.True(retained.TryReuseAuthoritative(source, proof, token));
        Assert.True(retained.OwnsPendingPriceEdit(token!));
        Assert.Equal("9", retained.PreviewPriceText);
        Assert.Contains(nameof(EditableEstimateRow.DisplayAmountText), retainedEvents);
        Assert.False(new EditableEstimateRow(source, proof) { GroupMemberIds = [1L, 2L] }.TryReuseAuthoritative(source, proof));

        var systemSource = Row(raw) with { Kind = RowKind.System, Id = 7, Qty = 0m, Price = 0m };
        var system = new EditableEstimateRow(systemSource);
        system.SetEditAmountPreview(false, 123m);
        Assert.False(system.UneditedRootMoney);
        Assert.True(system.TryReuseAuthoritative(systemSource));
        Assert.Equal(EstimateVisualPolicy.AmountText(123m), system.DisplayAmountText);
    }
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
