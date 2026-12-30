using System.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateRootSalePreviewTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void DistinctPublicationMatchesEverySuffixIncludingDuplicatesParentsAndEmpty()
    {
        var projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(
            EstimateDeletePreview.RootSaleProjection.Capture(Source(true,"sum"),default));

        void CheckSuffixes()
        {
            for(int after=0;after<=projection.Applied+1;after++)
                Assert.Equal(projection.AffectedSections(after).Distinct().ToArray(),
                    projection.DistinctAffectedSections(after).ToArray());
            Assert.Throws<ArgumentOutOfRangeException>(()=>projection.AffectedSections(-1).Distinct().ToArray());
            Assert.Throws<ArgumentOutOfRangeException>(()=>projection.DistinctAffectedSections(-1).ToArray());
        }

        CheckSuffixes(); // empty immutable history
        projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(projection.Append(new(2,"price","7.255")));
        CheckSuffixes();
        Assert.Equal(new[]{8,7},projection.DistinctAffectedSections(0));

        projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(projection.Append(new(1,"price","3.005")));
        CheckSuffixes();
        Assert.Equal(new[]{7},projection.DistinctAffectedSections(1)); // no parent

        projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(projection.Append(new(2,"qty","4.125")));
        CheckSuffixes();
        projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(projection.Append(new(4,"price","6.125")));
        CheckSuffixes();
        Assert.Equal(new[]{8,7,9},projection.DistinctAffectedSections(0));
        Assert.Equal(new[]{7,8,9},projection.DistinctAffectedSections(1)); // first occurrence order
        Assert.Equal(new[]{9},projection.DistinctAffectedSections(3));
        Assert.Empty(projection.DistinctAffectedSections(4));
    }

    [Theory]
    [InlineData(1,7)]
    [InlineData(2,15)]
    public void SingleSuffixPublicationAllocatesLessThanDistinct(int id,int expectedSum)
    {
        var initial=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(
            EstimateDeletePreview.RootSaleProjection.Capture(Source(true,"sum"),default));
        var projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(initial.Append(new(id,"price","7.255")));
        const int repeats=2000;
        static (long Bytes,int Sum) Measure(EstimateDeletePreview.RootSaleProjection p,bool baseline,int count)
        {
            int sum=0;
            long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<count;i++)
                foreach(var section in baseline?p.AffectedSections(0).Distinct():p.DistinctAffectedSections(0))
                    sum+=section;
            return (GC.GetAllocatedBytesForCurrentThread()-start,sum);
        }
        // Warm both exact enumeration paths before the synchronous allocation measurement.
        _=Measure(projection,true,1000);
        _=Measure(projection,false,1000);
        var before=Measure(projection,true,repeats);
        var after=Measure(projection,false,repeats);
        Assert.Equal(expectedSum*repeats,before.Sum);
        Assert.Equal(before.Sum,after.Sum);
        output.WriteLine($"section IDs per publication: {(id==1?1:2)}, {repeats} repetitions, allocation {before.Bytes} -> {after.Bytes} bytes");
        Assert.True(after.Bytes<before.Bytes,$"Expected less allocation: {before.Bytes} -> {after.Bytes} bytes.");
    }

    private static EstimateDocument Source(bool roundRows,string mode,decimal tiny=0m)
    {
        using var table=new DataTable();
        table.Columns.Add("key",typeof(string));table.Columns.Add("rules",typeof(string));
        table.Rows.Add("qa",roundRows?"{\"round_rows\":true,\"vat_top\":true}":"{}");
        using var reader=table.CreateDataReader();
        var rules=TagRules.Read(reader);
        var terms=new TotalsContract(13,"kp","qa",22m,mode,9m,13m,5m,7m,2.5m);
        var systems=new[]{new TotalsSystem(7,3m),new TotalsSystem(8,4m),new TotalsSystem(9,2m)};
        EstimateRow Section(int i,int id,int? parent=null)=>new(RowKind.System,parent is null?0:1,i,0,false,
            "",$"Section {id}","",0m,0m,0m,null,false,""){SystemId=id,ParentSystemId=parent};
        EstimateRow Row(int i,int id,int system,int? parent,decimal qty,decimal price,string name,bool outside=false)=>
            new(RowKind.Position,parent is null?1:2,i,id,parent is not null,id.ToString(),name,"unit",qty,price,
                Money.Amount(qty,price),null,outside,""){SystemId=system,ParentPositionId=parent,WorkPrice=.125m};
        var a=Row(1,1,7,null,3m,1.005m,"Material");
        var b=Row(3,2,8,null,3m,2.005m,"\u041c\u043e\u043d\u0442\u0430\u0436");
        var child=Row(4,3,8,2,99m,999m,"Child");
        var c=Row(6,4,9,null,tiny==0m?3m:tiny,tiny==0m?4.125m:tiny,"Material");
        var outside=Row(7,5,9,null,3m,999m,"Outside",true);
        var positions=new[]{a,b,child,c,outside};
        var rows=new[]{Section(0,7),a,Section(2,8,7),b,child,Section(5,9),c,outside};
        var totals=Totals.CalculateOne(rules,terms,systems,
            positions.Select(r=>new TotalsPosition(r.SystemId,r.Qty,r.Price,r.WorkPrice??0m,r.OutOfKp,r.IsSub)).ToArray(),positions.Length);
        var source=new EstimateDocument(13,"","","","","qa",22m,roundRows,false,"",systems.Length,positions.Length,rows,positions,totals)
        {RoundRows=roundRows,SmrMode=mode,SmrPercent=13m};
        // Produce the same canonical section amounts/statistics as the existing
        // full display calculation from the exact decimal fixture.
        return EstimateDeletePreview.Calculate(source,rows,roundRows);
    }

    [Theory]
    [InlineData(true,"sum")]
    [InlineData(false,"sum")]
    [InlineData(true,"percent")]
    [InlineData(false,"percent")]
    [InlineData(true,"pos")]
    [InlineData(false,"pos")]
    [InlineData(true,"systems")]
    [InlineData(false,"systems")]
    public void DistinctLiteralSalesMatchTheFullCanonicalPrefix(bool roundRows,string mode)
    {
        var source=Source(roundRows,mode);
        var initial=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(
            EstimateDeletePreview.RootSaleProjection.Capture(source,CancellationToken.None));
        Assert.Same(source,initial.Document);
        var e1=new EstimateEditPreview.Edit(2,"price","7.255");
        var e2=new EstimateEditPreview.Edit(1,"price","3.005");
        var first=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(initial.Append(e1));
        var one=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[e1]));
        Assert.Equal(one.Totals,first.Document.Totals);
        Assert.Equal(one.Statistics,first.Document.Statistics);
        Assert.Equal(one.Rows.ToArray(),first.Document.Rows.ToArray());
        Assert.Equal(new[]{8,7},first.AffectedSections(0));
        Assert.Same(source.Rows[4],first.Document.Rows[4]); // child unchanged
        Assert.Same(source.Rows[5],first.Document.Rows[5]); // unrelated section unchanged
        Assert.Same(source.Rows[6],first.Document.Rows[6]);
        Assert.True(first.TrySection(8,out var original,out var next));
        Assert.Same(source.Rows[2],original);
        Assert.Equal(one.Rows[2],next);

        var second=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(first.Append(e2));
        var two=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[e1,e2]));
        Assert.Equal(two.Totals,second.Document.Totals);
        Assert.Equal(two.Statistics,second.Document.Statistics);
        Assert.Equal(two.Rows.ToArray(),second.Document.Rows.ToArray());
        Assert.Equal(two.PositionsInOrder.ToArray(),second.Document.PositionsInOrder.ToArray());
        Assert.Equal(new[]{7},second.AffectedSections(1));
        Assert.Equal(0,initial.Applied);
        Assert.Equal(1,first.Applied);
        Assert.Equal(2,second.Applied);
        Assert.Equal(2.005m,source.PositionsInOrder[1].Price);
        Assert.Equal(7.255m,first.Document.PositionsInOrder[1].Price);
        Assert.Null(second.Append(new(4,"price","=1+2")));
        Assert.Null(second.Append(new(3,"price","3")));
        Assert.Null(second.Append(new(5,"price","3")));
        Assert.Null(second.Append(new(4,"qty","-3")));
        Assert.Null(second.Append(new(4,"work_price","3")));
        Assert.Null(second.Append(new(4,"purchase_price","3")));
    }

    [Theory]
    [InlineData(true,"sum")]
    [InlineData(false,"sum")]
    [InlineData(true,"percent")]
    [InlineData(false,"percent")]
    [InlineData(true,"pos")]
    [InlineData(false,"pos")]
    [InlineData(true,"systems")]
    [InlineData(false,"systems")]
    public void MixedAndRepeatedRootMoneyMatchesEveryFullCanonicalPrefix(bool roundRows,string mode)
    {
        var source=Source(roundRows,mode);
        var projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(
            EstimateDeletePreview.RootSaleProjection.Capture(source,default));
        EstimateEditPreview.Edit[] edits=[new(2,"qty","4.125"),new(2,"price","7.255"),
            new(2,"purchase_price","9.25"),new(2,"qty","3"),new(2,"price","2.005"),
            new(1,"qty","5.005"),new(1,"price","0"),new(1,"qty","0"),new(1,"price","1.005"),new(1,"qty","3")];
        var prefix=new List<EstimateEditPreview.Edit>();
        foreach(var edit in edits)
        {
            prefix.Add(edit);
            var prior=projection;
            if(EstimateEditPreview.AffectsMoney(edit.Field))
            {
                projection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(prior.Append(edit));
                Assert.Equal(prior.Applied+1,projection.Applied);
                Assert.Equal(edit.PositionId==2?new[]{8,7}:new[]{7},projection.AffectedSections(prior.Applied));
            }
            var expected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,prefix));
            Assert.Equal(expected.Totals,projection.Document.Totals);
            Assert.Equal(expected.Statistics,projection.Document.Statistics);
            Assert.Equal(expected.Rows.ToArray(),projection.Document.Rows.ToArray());
            Assert.Equal(expected.PositionsInOrder.ToArray(),projection.Document.PositionsInOrder.ToArray());
            Assert.Same(source.Rows[4],projection.Document.Rows[4]); // no dependent-row recreation
            Assert.Same(source.Rows[5],projection.Document.Rows[5]); // unrelated section
            Assert.Same(source.Rows[6],projection.Document.Rows[6]);
        }
        // Both repeated roots return exactly to their original numerics and sums.
        Assert.Equal(source.Totals,projection.Document.Totals);
        Assert.Equal(source.Statistics,projection.Document.Statistics);
        Assert.Equal(source.Rows.ToArray(),projection.Document.Rows.ToArray());
        Assert.Equal(source.PositionsInOrder.ToArray(),projection.Document.PositionsInOrder.ToArray());
        Assert.Null(projection.Append(new(4,"qty","=1+2")));
        Assert.Null(projection.Append(new(3,"qty","3")));
        Assert.Null(projection.Append(new(5,"qty","3")));
        Assert.Null(projection.Append(new(4,"qty","0.000001"))); // exact-sum certificate refuses scale >8
    }

    [Fact]
    public void NativeReservationPostimageIsRequiredForRepeatedRootMoney()
    {
        var source=Source(false,"pos");
        var row=source.PositionsInOrder[0];
        var epoch=Guid.NewGuid();var owner=new SqlSectionIdentity(13,19,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        const string formula="{\"qty\":\"=1+2\",\"work_price\":\"=5*2\"}";
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(epoch,(long)row.SystemId,19L,row.Name,row.Unit,DBNull.Value,"","KP","system","");
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var identity=new SqlNoteWriteBaseline(reader,13,row.Id,schema32Fixture:true);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var native=new SqlMaterialMarkupOriginal(
            new SqlPurchasePriceOriginal(identity,V((double)row.Price),V(formula),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(identity,V(4d),V(formula),SqlPositionNumericField.PurchasePrice),
            501,V(null)){Quantity=V((double)row.Qty)};
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void C(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        C(SqlWriteEntity.Object,19,"archived",false);C(SqlWriteEntity.Contract,13,"name","KP");
        C(SqlWriteEntity.Contract,13,"kind","kp");C(SqlWriteEntity.Contract,13,"stage_of",null);
        C(SqlWriteEntity.System,row.SystemId,"contract_id",13L);C(SqlWriteEntity.System,row.SystemId,"stage_sys_src",null);
        C(SqlWriteEntity.System,row.SystemId,"name","system");
        void P(string field,object? value)=>C(SqlWriteEntity.Position,row.Id,field,value);
        P("system_id",(long)row.SystemId);P("parent_id",null);P("stage_src",null);P("out_of_kp",false);
        P("name",row.Name);P("unit",row.Unit);P("qty",(double)row.Qty);P("price",(double)row.Price);
        P("purchase_price",4d);P("formulas",formula);
        var graph=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,new(13,cells)){EstimateCells=true};
        var series=Assert.IsType<SqlFinancialGraphCommand.FinancialRootSeries>(
            SqlFinancialGraphCommand.FinancialRootSeries.Capture(graph,new Dictionary<long,SqlMaterialMarkupOriginal>{[row.Id]=native}));
        var initial=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(EstimateDeletePreview.RootSaleProjection.Capture(source,default));
        Assert.True(series.TryProject(graph,row.Id,"qty","3",null,out var formulaOnly));
        var unchanged=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(initial.Append(new(row.Id,"qty","3"){FinancialReservation=formulaOnly}));
        Assert.Equal(source.Totals,unchanged.Document.Totals); // literal removal with unchanged native amount
        Assert.True(series.TryProject(graph,row.Id,"qty","4.125",null,out var staleEqual));
        Assert.Null(unchanged.Append(new(row.Id,"qty","4.125"){FinancialReservation=staleEqual}));
        Assert.Null(unchanged.Append(new(row.Id,"qty","4.125"))); // no relabel as pure draft
        Assert.True(series.TryProject(graph,row.Id,"qty","4.125",formulaOnly,out var qty));
        var q=new EstimateEditPreview.Edit(row.Id,"qty","4.125"){FinancialReservation=qty};
        var first=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(unchanged.Append(q));
        Assert.True(series.TryProject(graph,row.Id,"price","7.255",null,out var stale));
        Assert.Null(first.Append(new(row.Id,"price","7.255"){FinancialReservation=stale}));
        Assert.True(series.TryProject(graph,row.Id,"price","7.255",qty,out var sale));
        var sell=new EstimateEditPreview.Edit(row.Id,"price","7.255"){FinancialReservation=sale};
        var second=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(first.Append(sell));
        Assert.True(series.TryProject(graph,row.Id,"purchase_price","5",sale,out var purchase));
        Assert.True(series.TryProject(graph,row.Id,"qty","3",purchase,out var repeat));
        var repeated=new EstimateEditPreview.Edit(row.Id,"qty","3"){FinancialReservation=repeat};
        var final=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(second.Append(repeated));
        // The independent plain arithmetic reference does not carry native tokens.
        var expected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,
            [new(row.Id,"qty","4.125"),new(row.Id,"price","7.255"),new(row.Id,"purchase_price","5"),new(row.Id,"qty","3")]));
        var firstEdit=new EstimateEditPreview.Edit(row.Id,"qty","3"){FinancialReservation=formulaOnly};
        var nativeFallback=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[firstEdit,q,sell,new(row.Id,"purchase_price","5"),repeated]));
        // Literal qty removes its own formula, not the unrelated native work formula.
        // The untyped arithmetic reference has no native formula evidence.
        const string unrelatedNativeFormula="{\"work_price\":\"=5*2\"}";
        Assert.Equal(unrelatedNativeFormula, formulaOnly!.After.Plan.Formulas.Value);
        Assert.Equal(unrelatedNativeFormula, qty!.After.Plan.Formulas.Value);
        Assert.Equal(unrelatedNativeFormula, sale!.After.Plan.Formulas.Value);
        Assert.Equal(unrelatedNativeFormula, purchase!.After.Plan.Formulas.Value);
        Assert.Equal(unrelatedNativeFormula, repeat!.After.Plan.Formulas.Value);
        var expectedNativeRows=expected.Rows.Select(r=>r.Id==row.Id?r with {Formulas=unrelatedNativeFormula}:r).ToArray();
        var expectedNativePositions=expected.PositionsInOrder.Select(r=>r.Id==row.Id?r with {Formulas=unrelatedNativeFormula}:r).ToArray();
        Assert.Equal(expectedNativeRows,nativeFallback.Rows.ToArray());
        Assert.Equal(expectedNativePositions,nativeFallback.PositionsInOrder.ToArray());
        Assert.Equal(expected.Totals,nativeFallback.Totals);
        Assert.Equal(expected.Statistics,nativeFallback.Statistics);
        Assert.Null(EstimateEditPreview.TryCreate(source,[q])); // missing the admitted no-op native predecessor
        var staleRow=(row with {}).CaptureNativeSaleInputs(Totals.NativeClientValues.Read(Math.BitIncrement((double)row.Qty),(double)row.Price,null));
        var staleSource=source with {Rows=source.Rows.Select(r=>ReferenceEquals(r,row)?staleRow:r).ToArray(),
            PositionsInOrder=source.PositionsInOrder.Select(r=>ReferenceEquals(r,row)?staleRow:r).ToArray()};
        var staleProjection=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(EstimateDeletePreview.RootSaleProjection.Capture(staleSource,default));
        Assert.Null(staleProjection.Append(firstEdit));
        Assert.Null(EstimateEditPreview.TryCreate(staleSource,[firstEdit]));
        Assert.Equal(expected.Totals,final.Document.Totals);
        Assert.Equal(expected.Statistics,final.Document.Statistics);
        Assert.Equal(expectedNativeRows,final.Document.Rows.ToArray());
        Assert.Equal(expectedNativePositions,final.Document.PositionsInOrder.ToArray());
        Assert.Equal(unrelatedNativeFormula,final.Document.Rows[1].Formulas); // actual native postimage retains unrelated work formula
        Assert.Null(final.Append(q)); // stale native Before even when input is otherwise valid
        Assert.Null(final.Append(new(row.Id,"qty","7"){FinancialReservation=repeat}));
    }

    [Theory]
    [InlineData(true,"sum")]
    [InlineData(false,"sum")]
    [InlineData(true,"percent")]
    [InlineData(false,"percent")]
    [InlineData(true,"pos")]
    [InlineData(false,"pos")]
    [InlineData(true,"systems")]
    [InlineData(false,"systems")]
    public void OnlyAddressedLinkedParentUsesExactFullCanonicalMoney(bool roundRows,string mode)
    {
        // Reuse the reviewed fixed/locked native topology and captured index
        // evidence from the addressed linked FIFO tests; never forge a series.
        var (basis,display,roots)=SqlLinkedLiteralPriceSeriesTests.Basis("{}",fixedOnly:true);
        var positions=roots.Select(row=>row with {WorkPrice=.125m}).ToArray();
        var header=new EstimateRow(RowKind.System,0,0,0,false,"1","S","",0m,0m,0m,null,false,""){SystemId=3};
        var rows=new[]{header}.Concat(positions).ToArray();
        var original=display with {Rows=rows,PositionsInOrder=positions,RoundRows=roundRows,SmrMode=mode,SmrPercent=13m,
            VatRate=22m,Totals=display.Totals with {Smr=9.125m,Transport=5.1m,Pnr=2.2m,DiscountPercent=2.5m}};
        original=EstimateDeletePreview.Calculate(original,rows,roundRows);
        original=original with {Statistics=EstimateReader.Statistics(original.Totals)};
        var series=Assert.IsType<SqlFinancialGraphCommand.LinkedLiteralPriceSeries>(
            SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,original,indexes:SqlLinkedLiteralPriceSeriesTests.Indexes()));
        Assert.True(series.IsAddressedOnly);
        EstimateEditPreview.Edit Edit(EstimateRow row,string input,SqlFinancialGraphCommand.LinkedLiteralPriceSeries proof)
        {
            Assert.True(proof.TryLiteral(basis,original,row,input,out var amount));
            return new(row.Id,"price",input){LinkedPrice=new(basis,proof,row,input,amount!)};
        }
        var firstEdit=Edit(positions[0],"8.127",series);
        var secondEdit=Edit(positions[1],"9.127",series);
        Assert.Null(EstimateEditPreview.TryCreate(original,[firstEdit])); // ordinary stage refusal unchanged
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(original,default));
        Assert.Null(EstimateDeletePreview.RootSaleProjection.CaptureLinked(original with {},firstEdit,default));
        var initial=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(
            EstimateDeletePreview.RootSaleProjection.CaptureLinked(original,firstEdit,default));
        var first=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(initial.Append(firstEdit));
        var second=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(first.Append(secondEdit));
        foreach(var (projection,price1,price2) in new[]{(first,8.127m,7m),(second,8.127m,9.127m)})
        {
            // Independent full common calculation, no use of sparse suffix or
            // stage price/copy data. The reader's parent stats are authoritative.
            var expectedRows=original.Rows.Select(row=>row.Id==10?row with {Price=price1,Amount=Money.Amount(row.Qty,price1)}:
                row.Id==20?row with {Price=price2,Amount=Money.Amount(row.Qty,price2)}:row).ToArray();
            var expected=EstimateDeletePreview.Calculate(original,expectedRows,roundRows);
            expected=expected with {Statistics=EstimateReader.Statistics(expected.Totals)};
            Assert.Equal(expected.Totals,projection.Document.Totals);
            Assert.Equal(expected.Statistics,projection.Document.Statistics);
            Assert.Equal(expected.Rows.ToArray(),projection.Document.Rows.ToArray());
            Assert.True(projection.Document.MoneyFromStages);
            if(mode!="percent")Assert.Equal(original.Totals.Smr,projection.Document.Totals.Smr);
            Assert.Equal(original.Totals.Transport,projection.Document.Totals.Transport);
            Assert.Equal(original.Totals.Pnr,projection.Document.Totals.Pnr);
            Assert.Same(original.Rows[^1],projection.Document.Rows[^1]); // Rest-linked root untouched
            Assert.Equal(new[]{3},projection.AffectedSections(projection.Applied-1));
        }
        Assert.Null(second.Append(firstEdit)); // linked roots must remain distinct
        Assert.Null(initial.Append(firstEdit with {Input="10"}));
        Assert.Null(initial.Append(new(positions[0].Id,"qty","3")));
        var legacy=Assert.IsType<SqlFinancialGraphCommand.LinkedLiteralPriceSeries>(
            SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,original));
        Assert.False(legacy.IsAddressedOnly);
        Assert.Null(EstimateDeletePreview.RootSaleProjection.CaptureLinked(original,Edit(positions[0],"8.127",legacy),default));
    }

    [Fact]
    public void NoSparseProofForInexactOrStaleSources()
    {
        var source=Source(false,"sum");
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(source with {MoneyFromStages=true},default));
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(source with {RoundRows=null},default));
        var rows=source.Rows.ToArray();
        rows[0]=rows[0] with {Amount=rows[0].Amount+1m};
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(source with {Rows=rows},default));
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(Source(false,"sum",.000001m),default));
    }
}
