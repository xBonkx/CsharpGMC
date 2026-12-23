using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SystemsSmrPriceDiscountPreviewTests
{
    private static readonly Guid Session=Guid.NewGuid();
    private const int Contract=42, Parent=7, Child=8;

    private static (SqlFinancialGraphOriginal Native, EstimateDocument Source) Basis(
        double own=0d,double sub=22.215123d,double sale=123.45d,bool vatTop=true)
    {
        var (native,doc)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"systems",vatTop:vatTop,sale:sale,smr:999);
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.System,Parent,"smr_amount")]=SqlWriteValue.From(own);
        cells[new(SqlWriteEntity.System,Child,"contract_id")]=SqlWriteValue.From((long)Contract);
        cells[new(SqlWriteEntity.System,Child,"stage_sys_src")]=SqlWriteValue.From(null);
        cells[new(SqlWriteEntity.System,Child,"smr_amount")]=SqlWriteValue.From(sub);
        decimal a=Money.FromDouble(own),b=Money.FromDouble(sub);
        var root=doc.Rows[0] with {SystemSmrBasis=(a,null),Note=EstimateReader.SystemSmrNote(a,b)};
        var child=root with {SystemId=Child,ParentSystemId=Parent,SortKey=2,Name="Подраздел",Level=1,
            SystemSmrBasis=(b,Parent),Note=EstimateReader.SystemSmrNote(b,null)};
        doc=doc with {Systems=2,NativeSectionOrders=new Dictionary<int,int?>{[Parent]=0,[Child]=0},
            NativeSectionSources=new Dictionary<int,long?>{[Parent]=null,[Child]=null},
            Totals=doc.Totals with {Smr=Money.Round2(a+b)}};
        doc=EstimateDeletePreview.Calculate(doc,[root,doc.Rows[1],child],true);
        return (native with {Graph=new(Contract,cells)},doc with {Statistics=EstimateReader.Statistics(doc.Totals)});
    }

    private static SqlFinancialGraphCommand Discount(SqlFinancialGraphOriginal native,decimal percent=10,bool whole=true) =>
        SqlFinancialGraphCommand.CreateEstimatePriceDiscount(native,percent,true,whole,Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChildAmountUpdatesRootNoteButCountsOnceInSmrAcrossOwnUndoRedo(bool vatTop)
    {
        var (native,doc)=Basis(vatTop:vatTop);
        var cmd=Discount(native);
        Assert.Equal("systems",cmd.PriceDiscountSmrMode);
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.Contract);
        var shown=cmd.PreviewEstimatePriceDiscount(doc)!;
        Assert.Empty(shown.WorkPrices);Assert.Equal(111m,Assert.Single(shown.Prices).Value);
        Assert.Equal(333m,shown.Money.Rows[0].Amount);
        Assert.Equal($"СМР раздела {Money.Format(20m)}",shown.Money.Rows[0].Note);
        Assert.Equal($"СМР {Money.Format(20m)}",shown.Money.Rows[2].Note);
        Assert.Equal(20m,shown.Money.Totals.Smr);
        Assert.Equal(356.5m,shown.Money.Totals.Net);
        Assert.Equal(vatTop ? 71.3m : 356.5m*20m/120m,shown.Money.Totals.Vat);
        Assert.Equal(vatTop ? 427.8m : 356.5m,shown.Money.Totals.Total);
        Assert.Equal(20m,shown.Money.Statistics.Smr);
        var receipt=Confirm(cmd);
        Assert.True(cmd.MatchesReadback(cmd.Advance(Session,receipt)));Assert.False(cmd.MatchesReadback(native));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var undo=cmd.CreateInverse(Session,receipt,Guid.NewGuid());
        var before=undo.PreviewEstimatePriceDiscount(shown.Money)!.Money;
        Assert.Equal(doc.Totals,before.Totals);Assert.Equal(doc.Rows[0],before.Rows[0]);Assert.Equal(doc.Rows[2],before.Rows[2]);
        var redo=undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(shown.Money.Totals,redo.PreviewEstimatePriceDiscount(before)!.Money.Totals);
    }

    [Fact]
    public void HeaderOnlySystemDeltasCanChangeNotesEvenIfRoundedDocumentArticleDidNotMove()
    {
        var (native,doc)=Basis(own:.49d,sub:.51d,sale:0d);
        // After 1% with whole rubles: .49 -> 0 and .51 -> 1. Sum unchanged; root note switches to children.
        var cmd=Discount(native,1m);
        var shown=cmd.PreviewEstimatePriceDiscount(doc)!;
        Assert.Empty(shown.Prices);Assert.Equal(doc.Totals,shown.Money.Totals);
        Assert.Equal($"СМР {Money.Format(.49m)}",doc.Rows[0].Note);
        Assert.Equal($"СМР раздела {Money.Format(1m)}",shown.Money.Rows[0].Note);
        Assert.Equal($"СМР {Money.Format(1m)}",shown.Money.Rows[2].Note);
    }

    [Fact]
    public void EvenEqualTotalsAndRoundedNoteCannotReplaceTypedNativeSectionBasis()
    {
        var (native,doc)=Basis();
        var cmd=Discount(native);
        foreach (var damaged in new[]{doc.Rows[2] with {SystemSmrBasis=null},
            doc.Rows[2] with {SystemSmrBasis=(22.21512m,Parent)},doc.Rows[2] with {ParentSystemId=null},
            doc.Rows[2] with {Note="СМР —"}})
            Assert.Null(cmd.PreviewEstimatePriceDiscount(doc with {Rows=[doc.Rows[0],doc.Rows[1],damaged]}));
        foreach (var bad in new[]{doc with {Locked=true},doc with {RoundRows=false},doc with {RoundRows=null},
            doc with {MoneyFromStages=true},doc with {Totals=doc.Totals with {Smr=0m}}})
            Assert.Null(cmd.PreviewEstimatePriceDiscount(bad));
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.Act,23,"signed")]=SqlWriteValue.From(true);
        Assert.Null(Discount(native with {Graph=new(Contract,cells)}).PreviewEstimatePriceDiscount(doc));
    }

    [Fact]
    public void WholeRubleRoundingIsPerPreparedSectionNotOnceOnTheirSum()
    {
        var (native,doc)=Basis(own:.55d,sub:.55d,sale:0d);
        var shown=Discount(native).PreviewEstimatePriceDiscount(doc)!.Money;
        Assert.Equal(0m,shown.Totals.Smr);
        Assert.Equal("СМР раздела —",shown.Rows[0].Note); Assert.Equal("СМР —",shown.Rows[2].Note);
    }

    [Fact]
    public void SectionNoteIsDisplayOnlyAndSharesTheExistingWithdrawalLifecycle()
    {
        var xaml=AppResourceSource.ReadSource("EstimateView.xaml");
        Assert.Contains("TextBlock Text=\"{Binding DisplayNote}\"",xaml);
        Assert.Contains("TextBox Text=\"{Binding Note, Mode=TwoWay",xaml);
        var paint=AppResourceSource.ReadSource("EstimateView.PriceDiscountPreview.cs");
        Assert.Contains("row.SetSectionDiscountPreview(amount,note)",paint);
        Assert.Contains("row.SetSectionDiscountPreview(null,null)",paint);
        Assert.Contains("tokens.Remove(e.Row, out var old)",paint);
    }
}
