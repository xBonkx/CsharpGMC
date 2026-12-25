using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

// Fixed pre-activation money references. Exact native operands do not replace
// the existing contract sum or the separately calculated signed-act amount.
public sealed class HistoricalMoneyBoundaryTests
{
    private const double Lower=2.67499951d,Higher=2.67500049d;
    private const decimal Rate=3.543436268m;
    private static readonly (int Section,double Qty,double Price,double Work)[] Roots=
        [(0,1d,Lower,1.005d),(0,1d,Higher,2.015d),(0,1d,.125d,.125d),(1,1d,.125d,.125d),(1,-1d,.375d,.335d)];

    // Expected figures from the existing half-up contract rules, independently
    // fixed here before changing the native cents policy. Included VAT stays
    // unrounded in the canonical model; top VAT is already rounded.
    public static IEnumerable<object[]> ContractCases()
    {
        var values=new (string Mode,bool Round,decimal Smr,decimal Net,decimal Discount,decimal Pay,decimal Vat,
            decimal TopDiscount,decimal TopPay,decimal TopVat,decimal NextSmr,decimal NextNet,decimal NextDiscount,
            decimal NextPay,decimal NextVat,decimal NextTopDiscount,decimal NextTopPay,decimal NextTopVat)[]
        {
            ("sum",false,19.125m,25.815m,.91m,24.91m,4.49m,1.12m,30.38m,5.68m,19.125m,26.265m,.93m,25.34m,4.57m,1.14m,30.91m,5.78m),
            ("pos",false,2.94m,9.630m,.34m,9.29m,1.68m,.42m,11.33m,2.12m,2.94m,10.080m,.36m,9.72m,1.75m,.44m,11.86m,2.22m),
            ("systems",false,7.13m,13.820m,.49m,13.33m,2.40m,.60m,16.26m,3.04m,7.13m,14.270m,.51m,13.76m,2.48m,.62m,16.79m,3.14m),
            ("percent",false,.65m,7.340m,.26m,7.08m,1.28m,.32m,8.63m,1.61m,.71m,7.850m,.28m,7.57m,1.37m,.34m,9.24m,1.73m),
            ("sum",true,19.125m,25.825m,.92m,24.91m,4.49m,1.12m,30.39m,5.68m,19.125m,26.275m,.93m,25.35m,4.57m,1.14m,30.92m,5.78m),
            ("pos",true,2.94m,9.640m,.34m,9.30m,1.68m,.42m,11.34m,2.12m,2.94m,10.090m,.36m,9.73m,1.75m,.44m,11.87m,2.22m),
            ("systems",true,7.13m,13.830m,.49m,13.34m,2.41m,.60m,16.27m,3.04m,7.13m,14.280m,.51m,13.77m,2.48m,.62m,16.80m,3.14m),
            ("percent",true,.66m,7.360m,.26m,7.10m,1.28m,.32m,8.66m,1.62m,.71m,7.860m,.28m,7.58m,1.37m,.34m,9.25m,1.73m),
        };
        foreach(var v in values)
        foreach(var rule in v.Round?new[]{"true"}:new[]{"false","absent"})
        foreach(var top in new[]{false,true})
            yield return [v.Mode,rule,top,v.Round?5.24m:5.23m,v.Smr,v.Net,top?v.TopDiscount:v.Discount,
                top?v.TopPay:v.Pay,top?v.TopVat:v.Vat,v.Round?5.69m:5.68m,v.NextSmr,v.NextNet,
                top?v.NextTopDiscount:v.NextDiscount,top?v.NextTopPay:v.NextPay,top?v.NextTopVat:v.NextVat];
    }

    private static string Rules(string rule,bool top)=>rule=="absent"
        ? (top?"{\"vat_top\":true}":"{}"):$"{{\"round_rows\":{rule},\"vat_top\":{(top?"true":"false")}}}";
    private static DataTable Table(params object[] first)
    {
        var table=new DataTable();
        for(int i=0;i<first.Length;i++)table.Columns.Add($"c{i}",first[i].GetType());
        table.Rows.Add(first);return table;
    }

    [Theory]
    [MemberData(nameof(ContractCases))]
    public void FullSqlAndNativeAcceptedBasisKeepHistoricalDiscountAndVat(string mode,string rule,bool top,
        decimal mat,decimal smr,decimal net,decimal discount,decimal pay,decimal vat,
        decimal nextMat,decimal nextSmr,decimal nextNet,decimal nextDiscount,decimal nextPay,decimal nextVat)
    {
        var terms=new TotalsContract(41,"kp","qa",22m,mode,19.125m,12.5m,1.125m,.335m,Rate);
        void Golden(ContractTotals got,decimal m,decimal s,decimal n,decimal d,decimal p,decimal v)
        {
            Assert.Equal((m,s,n,d,p,7),(got.Materials,got.Smr,got.Net,got.DiscountAmount,got.Total,got.Positions));
            Assert.Equal(Rate,got.DiscountPercent);Assert.Equal(v,Money.Round2(got.Vat));
            Assert.Equal(top?v:p*22m/122m,got.Vat); // no extra rounding of included VAT
            Assert.Equal(top?v:0m,SqlServerCostTotals.DisplayVat(got,top));
        }
        (ContractTotals Document,Totals.ClientBasis Basis) Read(double firstPrice)
        {
            using var tags=Table("qa",Rules(rule,top));
            using var head=Table(41L,"kp","qa",22d,mode,19.125d,12.5d,1.125d,.335d,(double)Rate);
            using var systems=Table(71L,41L,6.005d);systems.Rows.Add(72L,41L,1.12d);
            using var positions=Table(71L,1d,firstPrice,1.005d,1L);
            foreach(var (r,i) in Roots.Select((r,i)=>(r,i)).Skip(1))
                positions.Rows.Add(71L+r.Section,r.Qty,r.Price,r.Work,i+1L);
            using var counts=Table(41L,7L); // also contains the component and the out-of-KP row
            using var reader=new DataTableReader([tags,head,systems,positions,counts]);
            var capture=new Totals.ClientCapture(requireNative:true);
            var actual=Assert.Single(Totals.ReadSqlResultSets(reader,out var rules,true,default,capture));
            // KP's already-read root projection includes two excluded rows. Neither
            // huge component nor outside-KP value may enter the historical contract sum.
            var all=Roots.Select((r,i)=>new TotalsPosition(71+r.Section,Money.FromDouble(r.Qty),
                Money.FromDouble(i==0?firstPrice:r.Price),Money.FromDouble(r.Work),false,false))
                .Concat([new(71,99m,999m,999m,false,true),new(72,99m,999m,999m,true,false)]).ToArray();
            Assert.Equal(actual,Totals.CalculateOne(rules,terms,[new(71,6.005m),new(72,1.12m)],all,all.Length));
            Assert.Equal(actual,Totals.WithClientArticles(actual,top,actual.Transport,actual.Pnr));
            return (actual,Assert.IsType<Totals.ClientBasis>(capture.Basis));
        }
        var old=Read(Lower);Golden(old.Document,mat,smr,net,discount,pay,vat);
        VerifyLockedComplexOpening(old.Document,mode,rule,top);
        var sameDisplay=Read(Higher);Assert.Equal(old.Document,sameDisplay.Document);
        var fresh=Read(3.125d);Golden(fresh.Document,nextMat,nextSmr,nextNet,nextDiscount,nextPay,nextVat);
        Totals.ClientRow Row(double price)=>new(1,71,1m,Money.FromDouble(price),1.005m)
            {Native=Totals.NativeClientValues.Read(1d,price,1.005d)};
        var mask=new Dictionary<long,SqlPositionFeedFields>{{1,SqlPositionFeedFields.SalePrice}};
        Totals.ClientBasis Advance(Totals.ClientBasis source,double before,double after)
        {
            var change=new SqlWriteChange(new(SqlWriteEntity.Position,1,"price"),SqlWriteValue.From(before),SqlWriteValue.From(after));
            Assert.True(source.TryProjectLiteral(change,Row(after),out var projected));
            return Assert.IsType<Totals.ClientBasis>(source.TryAdvance(mask,new Dictionary<long,Totals.ClientRow>{{1,projected}},default));
        }
        var equal=Advance(old.Basis,Lower,Higher);Assert.Equal(sameDisplay.Document,equal.Document);
        var next=Advance(equal,Higher,3.125d);Assert.Equal(fresh.Document,next.Document);
        Assert.Equal(old.Document,Advance(next,3.125d,Lower).Document);
    }

    // Existing historical fixture only, entirely in-memory. Open the actual
    // EstimateReader, not a row constructed with already rounded display money.
    private static void VerifyLockedComplexOpening(ContractTotals reference,string mode,string rule,bool top)
    {
        using var conn=new SqliteConnection("Data Source=:memory:");conn.Open();Database.EnsureSchema(conn);
        // The legacy offline fixture describes schema 28. As in the existing
        // EstimateSparseReadbackTests, explicitly provide the schema 29 column.
        Database.Exec(conn,"ALTER TABLE contracts ADD COLUMN discount_percent REAL NOT NULL DEFAULT 0");
        RowWriter.Insert(conn,"tags",new Dictionary<string,object?>
            {{"key","qa"},{"name","Исторический тег"},{"note",""},{"rules",Rules(rule,top)}});
        var obj=LegacyDocuments.CreateObject(conn,"Historical",form:"qa");
        var contract=checked((int)LegacyDocuments.CreateContract(conn,obj,"kp",vatRate:22m));
        var a=LegacyDocuments.AddSystem(conn,contract,"Раздел");
        var b=LegacyDocuments.AddSystem(conn,contract,"Подраздел",a);
        RowWriter.Update(conn,"systems",a,new Dictionary<string,object?>{{"smr_amount",6.005d}});
        RowWriter.Update(conn,"systems",b,new Dictionary<string,object?>{{"smr_amount",1.12d}});
        string[] names=["Воздуховоды","Формула","Монтаж системы","Обычный материал","Корректировка"];
        var ids=Roots.Select((r,i)=>
        {
            var id=LegacyDocuments.AddPosition(conn,r.Section==0?a:b,names[i],i==0?"м2":"шт",(decimal)r.Qty);
            RowWriter.Update(conn,"positions",id,new Dictionary<string,object?>{{"price",r.Price},{"work_price",r.Work}});
            return id;
        }).ToArray();
        RowWriter.Update(conn,"positions",ids[0],new Dictionary<string,object?>{{"extra_json","{\"m2\":true}"}});
        RowWriter.Update(conn,"positions",ids[1],new Dictionary<string,object?>{{"formulas","{\"price\":\"=2.67500049\"}"}});
        var child=LegacyDocuments.AddPosition(conn,a,"Комплектующая","шт",1m,parentPositionId:ids[0]);
        RowWriter.Update(conn,"positions",child,new Dictionary<string,object?>{{"area_manual",1d},{"price",999d},{"work_price",999d}});
        var outside=LegacyDocuments.AddPosition(conn,b,"Вне КП","шт",99m,999m);
        RowWriter.Update(conn,"positions",outside,new Dictionary<string,object?>{{"out_of_kp",true},{"work_price",999d}});
        RowWriter.Update(conn,"contracts",contract,new Dictionary<string,object?>{{"smr_mode",mode},
            {"smr_amount",19.125d},{"smr_percent",12.5d},{"transport_amount",1.125d},{"pnr_amount",.335d},
            {"locked",true}});
        using(var discount=conn.CreateCommand())
        {
            discount.CommandText="UPDATE contracts SET discount_percent=@rate WHERE id=@id";
            discount.Parameters.AddWithValue("@rate",(double)Rate);discount.Parameters.AddWithValue("@id",contract);
            Assert.Equal(1,discount.ExecuteNonQuery());
        }
        var opened=EstimateReader.Load(conn,contract,includeDiscount:true);
        Assert.True(opened.Locked);Assert.Equal(reference with{Id=contract},opened.Totals);
        Assert.Equal(opened.Totals,Assert.Single(Totals.ReadSqlBatch(conn,null,out _,rehearsalSchema:31)));
        Assert.Equal(7,opened.PositionsInOrder.Count);
        EstimateRow Row(long id)=>opened.PositionsInOrder.Single(p=>p.Id==id);
        Assert.True(Row(ids[0]).IsAreaSummary);Assert.Equal(2.68m,Row(ids[0]).Amount);
        Assert.True(Row(child).IsSub);Assert.Null(Row(child).DisplayAmount);Assert.Null(Row(child).NativeSaleValues);
        Assert.Null(Row(ids[0]).NativeSaleValues);Assert.Null(Row(ids[2]).NativeSaleValues);Assert.Null(Row(outside).NativeSaleValues);
        Assert.Equal("{\"price\":\"=2.67500049\"}",Row(ids[1]).Formulas);Assert.Equal(2.68m,Row(ids[1]).Amount);
        Assert.Equal(.13m,Row(ids[3]).Amount);Assert.Equal(-.38m,Row(ids[4]).Amount);
        // Opening/reopening the history doesn't mutate stored values or use
        // the independent ordinary-row evidence as a fresh financial writer.
        var again=EstimateReader.Load(conn,contract,includeDiscount:true);Assert.Equal(opened.Totals,again.Totals);
        Assert.Equal(opened.PositionsInOrder.ToArray(),again.PositionsInOrder.ToArray());
        Assert.Null(AcceptedMoneyImage.Create(opened,opened,[[new(new(SqlWriteEntity.Position,ids[3],"price"),
            SqlWriteValue.From(.125d),SqlWriteValue.From(3d))]],default));
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("pos")]
    [InlineData("systems")]
    [InlineData("percent")]
    public void NativeSignedActAmountsSurviveActualEstimateSaleAndWorkWritersAndOwnInverse(string mode)
    {
        const long owner=41,system=71,objectId=91,signed=81,draft=82;
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Put(SqlWriteEntity e,long id,string f,object? v)=>cells[new(e,id,f)]=SqlWriteValue.From(v);
        void Header(string f,object? v)=>Put(SqlWriteEntity.Contract,owner,f,v);
        Header("object_id",objectId);Header("kind","main");Header("smr_mode",mode);Header("locked",false);Header("stage_of",null);
        Put(SqlWriteEntity.Object,objectId,"archived",false);Put(SqlWriteEntity.System,system,"contract_id",owner);
        void Act(long id,bool isSigned)
        { Put(SqlWriteEntity.Act,id,"contract_id",owner);Put(SqlWriteEntity.Act,id,"signed",isSigned);Put(SqlWriteEntity.Act,id,"smr_amount",1.005d); }
        Act(signed,true);Act(draft,false);
        void Line(long id,long act,long pos,double qty,double price,double work)
        { Put(SqlWriteEntity.ActLine,id,"act_id",act);Put(SqlWriteEntity.ActLine,id,"position_id",pos);
          Put(SqlWriteEntity.ActLine,id,"qty",qty);Put(SqlWriteEntity.ActLine,id,"price",price);Put(SqlWriteEntity.ActLine,id,"work_price",work); }
        foreach(var (r,i) in Roots.Select((r,i)=>(r,i)))
        {
            long pos=i+1L;
            Put(SqlWriteEntity.Position,pos,"system_id",system);Put(SqlWriteEntity.Position,pos,"stage_src",null);
            Put(SqlWriteEntity.Position,pos,"price",r.Price);Put(SqlWriteEntity.Position,pos,"work_price",r.Work);
            Put(SqlWriteEntity.Position,pos,"qty",r.Qty);Put(SqlWriteEntity.Position,pos,"formulas",null);
            Put(SqlWriteEntity.Position,pos,"parent_id",null);Put(SqlWriteEntity.Position,pos,"out_of_kp",false);
            Line(101L+i,signed,pos,r.Qty,r.Price,r.Work);
        }
        Line(201,draft,1,1d,Lower,1.005d);
        var identity=new SqlSectionIdentity(owner,objectId,Guid.NewGuid(),"qa","main",8L,20L,null,"",
            "00000000000000AA","Д-20",null,false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(owner,cells)){EstimateCells=true};
        var protectedKeys=cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Act && k.Id==signed ||
            k.Entity==SqlWriteEntity.ActLine && k.Id is >=101 and <=105).ToArray();
        void Historical(SqlLinkedFinancialGraph.Snapshot graph)
        {
            Assert.All(protectedKeys,k=>Assert.Equal(cells[k],graph.Cells[k]));
            double Native(SqlWriteEntity e,long id,string field)=>(double)graph.Cells[new(e,id,field)].Value!;
            foreach(var exact in new[]{false,true})
            foreach(var rows in new[]{false,true})
            foreach(var top in new[]{false,true})
            {
                var accumulator=new KsFinancialPolicy.MaterialAccumulator(exact,rows);
                for(long i=101;i<=105;i++)accumulator.Add(KsFinancialPolicy.NativeDecimal(Native(SqlWriteEntity.ActLine,i,"qty")),
                    KsFinancialPolicy.NativeDecimal(Native(SqlWriteEntity.ActLine,i,"price")));
                var materials=exact||rows?5.23m:5.21m;
                Assert.Equal((materials,5),(accumulator.Total,accumulator.Count));
                // Stored signed rate/override/manual total is independent of
                // estimate discount. Native act lines feed the old accumulator.
                foreach(var (rate,manual) in new[]{(Rate,-1L),(0m,-1L),(Rate,777L)})
                {
                    var calc=KsFinancialPolicy.Calculate(accumulator.Total,Money.FromDouble(Native(SqlWriteEntity.Act,signed,"smr_amount")),
                        1.125m,.335m,22m,top,3,rate,manual);
                    decimal expectedNet=exact||rows?7.70m:7.68m;
                    decimal gross=manual>=0?7.77m:top?(rate==0m?(exact||rows?9.42m:9.40m):(exact||rows?9.09m:9.07m)):
                        rate==0m?expectedNet:exact||rows?7.43m:7.41m;
                    decimal vat=top?1.69m:manual>=0?1.40m:rate==0m?(exact||rows?1.39m:1.38m):1.34m;
                    Assert.Equal((expectedNet,gross,vat,gross-vat),(calc.Net,calc.Gross,calc.Vat,calc.Ks3Net));
                }
            }
        }
        Historical(original.Graph);
        foreach(var field in new[]{"price","work_price"})
        {
            var session=Guid.NewGuid();var command=SqlFinancialGraphCommand.CreateCells(original,field,
                new Dictionary<long,string>{{1,"3.125"}},Guid.NewGuid(),session);
            Assert.Equal(SqlWriteValue.From(3.125d),command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,1,field)]);
            Assert.Equal(SqlWriteValue.From(3.125d),command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine,201,field)]);
            Assert.DoesNotContain(command.Intent.Changes,c=>protectedKeys.Contains(c.Target));
            Historical(command.ExpectedGraph);
            var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
            Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));Historical(undo.ExpectedGraph);
        }
    }
}
