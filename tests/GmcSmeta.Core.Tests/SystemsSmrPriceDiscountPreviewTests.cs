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

    [Theory]
    [InlineData("pos",true)]
    [InlineData("pos",false)]
    [InlineData("systems",true)]
    [InlineData("systems",false)]
    public void MixedDiscountUsesItsOwnPositionAndSectionEffectsAcrossWarmSiblingsAndConfirmedHistory(string mode,bool vatTop)
    {
        var (native,doc)=mode=="systems" ? Basis(vatTop:vatTop) :
            FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos",vatTop:vatTop,smr:999);
        var command=Discount(native,percent:mode=="systems" ? 10m : 25m);
        var preview=command.PreviewEstimatePriceDiscount(doc)!;
        Assert.Null(AcceptedMoneyImage.Create(doc,preview.Money,[command.Intent.Changes],default));
        var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(doc,command,preview,default));
        Assert.Same(preview.Money,delta.Document);
        var writer=SqlWriteExecutor.Prepare(command.Intent,command);
        var cursor=new SqlWriteFeedCursor(native.Identity.ProtocolEpoch,80,7,48);
        HashSet<string> kinds=[writer.Intent.Kind];
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor,kinds,false,false);
        Assert.True(delta.OwnsColdCheckpoint(writer,doc,native.FixtureNonce,Session,cursor,kinds,checkpoint));
        Assert.False(delta.OwnsColdCheckpoint(writer,doc,native.FixtureNonce,Session,cursor,kinds,checkpoint with {HistoryLost=true}));
        var pos=Assert.Single(doc.PositionsInOrder);
        var unit=mode=="systems" ? 111m : 93m;
        var smr=mode=="systems" ? 20m : 9m;
        var systems=doc.Rows.Where(r=>r.IsSystem).ToArray();
        var material=new CostMaterialsPosition(pos.Id,pos.SystemId,null,pos.Name,pos.Unit,pos.Qty,pos.Price,null,null,"","","",false);
        var mat=new CostMaterialsData(systems.Select(r=>((long)r.SystemId,r.Name,r.ParentSystemId.HasValue,(long?)r.ParentSystemId)).ToArray(),
            [material],doc.Totals.Transport,null,false);
        var sr=SqlServerCostSummary.FinalizeRow(new CostSummaryRow(pos.Id,pos.SystemId,pos.Name,pos.Unit,pos.Qty,"",
            0,0,0,0,true,false,true,false,null,pos.Price,null,17m,false,null,false,false),roundClientRows:true);
        var sum=new CostSummaryData(systems.Select(r=>((long)r.SystemId,r.Name,r.ParentSystemId.HasValue)).ToArray(),
            [sr],[],[],doc.Totals.Smr) {DocumentTotals=doc.Totals,RoundClientRows=true,
                SystemParents=systems.Where(r=>r.ParentSystemId.HasValue).ToDictionary(r=>(long)r.SystemId,r=>(long)r.ParentSystemId!.Value)};
        var nextMat=Assert.IsType<CostMaterialsData>(delta.Materials(mat,default));
        var nextSum=Assert.IsType<CostSummaryData>(delta.Summary(sum,default));
        Assert.Equal(unit,nextMat.Positions.Single().Price);Assert.Equal(3m*unit,nextSum.Rows.Single().MSell);
        Assert.Same(preview.Money.Totals,nextSum.DocumentTotals);Assert.Equal(smr,nextSum.SmrContract);
        var amounts=CostSummaryAmounts.PrepareSnapshot(nextSum).Amounts;
        Assert.Equal(smr,amounts.DocumentWorkSell);Assert.Equal(51m,amounts.WorkSell); // procurement, not estimate work_price
        Assert.Equal(17m,nextSum.Rows.Single().UWsell);Assert.Equal(sr.WSell,nextSum.Rows.Single().WSell);
        if(mode=="systems")
        {
            Assert.Contains(delta.Sections,s=>s.After.SystemId==Parent && s.After.Note==EstimateReader.SystemSmrNote(0m,20m));
            Assert.Contains(delta.Sections,s=>s.After.SystemId==Child && s.After.SystemSmrBasis==(20m,(int?)Parent));
            Assert.Null(delta.Materials(mat with {Systems=[(Parent,"Раздел",false,null),(Child,"Подраздел",true,999L)]},default));
            Assert.Null(delta.Summary(sum with {Systems=[(Parent,"Раздел",false),(Child,"Подраздел",false)]},default));
            Assert.Null(delta.Summary(sum with {SystemParents=new Dictionary<long,long>{{Child,999L}}},default));
        }
        else
        {
            Assert.Equal(3m,delta.Positions[pos.Id].After.WorkPrice);
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="smr_amount" && c.Desired.MatchesNative(749.25d));
        }
        Assert.Null(AcceptedMoneyImage.FromSmrDiscount(doc,Discount(native),preview,default));
        Assert.Null(delta.Summary(sum with {DocumentTotals=null},default));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var inv=command.CreateInverse(Session,Confirm(command),Guid.NewGuid());
        var back=inv.PreviewEstimatePriceDiscount(preview.Money)!;
        var undo=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(preview.Money,inv,back,default));
        Assert.Equal(pos.Price,undo.Materials(nextMat,default)!.Positions.Single().Price);
        var restored=undo.Summary(nextSum,default)!;
        Assert.Equal(doc.Totals,restored.DocumentTotals);Assert.Equal(doc.Totals.Smr,restored.SmrContract);
        Assert.Equal(sr,restored.Rows.Single());
        var redo=inv.CreateInverse(Session,Confirm(inv),Guid.NewGuid());
        Assert.Equal(nextSum.DocumentTotals,AcceptedMoneyImage.FromSmrDiscount(back.Money,redo,
            redo.PreviewEstimatePriceDiscount(back.Money)!,default)!.Summary(restored,default)!.DocumentTotals);
    }

    [Fact]
    public void HeaderOnlySystemDeltasCanChangeNotesEvenIfRoundedDocumentArticleDidNotMove()
    {
        var (native,doc)=Basis(own:.49d,sub:.51d,sale:0d);
        // After 1% with whole rubles: .49 -> 0 and .51 -> 1. Sum unchanged; root note switches to children.
        var cmd=Discount(native,1m);
        var shown=cmd.PreviewEstimatePriceDiscount(doc)!;
        Assert.Empty(shown.Prices);Assert.Equal(doc.Totals,shown.Money.Totals);
        Assert.Null(AcceptedMoneyImage.FromSmrDiscount(doc,cmd,shown,default));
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
