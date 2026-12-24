using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedLiteralPriceSeriesTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field="price")=>new(SqlWriteEntity.Position,id,field);

    private static (SqlFinancialGraphOriginal Basis,EstimateDocument Document,EstimateRow[] Rows) Basis()
    {
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var nonce=Guid.NewGuid().ToString("N");
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        void Header(long id,object? stage,object? target,bool locked,bool rest=false)
        {
            void C(string field,object? value)=>Set(SqlWriteEntity.Contract,id,field,value);
            C("object_id",2L);C("kind","kp");C("stage_of",stage);C("stage_rest",rest);C("stage_sum",target);C("locked",locked);
        }
        Header(1,null,null,false);
        Header(4,1L,100d,true); // fixed non-rest target blocks proportional money refresh
        Header(5,1L,null,false);
        Header(6,1L,null,true); // linked position in a signed/locked stage must be untouched
        Set(SqlWriteEntity.Object,2,"archived",false);
        Set(SqlWriteEntity.System,3,"stage_sys_src",null);
        for(int i=5;i<=6;i++)
            Set(SqlWriteEntity.System,i*10,"contract_id",(long)i);
        var rows=new[]{10,20,30}.Select((id,i)=>new EstimateRow(RowKind.Position,1,i+1,id,false,$"{id}","A","m",
            2m,7m,14m,3m,false,""){SystemId=3,Formulas="{}"}).ToArray();
        foreach(var row in rows)
        {
            var id=row.Id;
            var native=new Dictionary<SqlWriteTarget,SqlWriteValue>
            {
                [P(id,"system_id")]=V(3L),[P(id,"parent_id")]=V(null),[P(id,"stage_src")]=V(null),
                [P(id,"out_of_kp")]=V(false),[P(id,"name")]=V(row.Name),[P(id,"unit")]=V(row.Unit),
                [P(id,"catalog_item_id")]=V(null),[P(id,"purchase_price")]=V(3d),[P(id,"formulas")]=V("{}"),
                [new(SqlWriteEntity.System,3,"name")]=V("S"),[new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
                [new(SqlWriteEntity.Contract,1,"name")]=V("KP")
            };
            var ctor=typeof(SqlFinancialGraphCommand.AddressedPurchase).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
            proofs.Add(id,(SqlFinancialGraphCommand.AddressedPurchase)ctor.Invoke([owner,nonce,(long)id,native]));
            foreach(var pair in native.Where(p=>p.Key.Field!="catalog_item_id")) cells[pair.Key]=pair.Value;
            cells[P(id,"qty")]=V(2d);cells[P(id)]=V(7d);
        }
        void Link(long id,long root,long sy)
        {
            cells[P(id,"stage_src")]=V(root);cells[P(id,"system_id")]=V(sy);cells[P(id)]=V(7d);
        }
        Link(110,10,50);Link(120,20,50);Link(210,10,60);
        var basis=new SqlFinancialGraphOriginal(nonce,owner,new(1,cells)){EstimateCells=true,AddressedPurchases=proofs};
        var document=new EstimateDocument(1,"KP","kp","","","",0m,true,false,"",1,rows.Length,rows,rows,
            new(1,"kp","",0m,42m,0m,42m,42m,0m,rows.Length)){MoneyFromStages=true,RoundRows=true};
        return (basis,document,rows);
    }

    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command)=>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Fact]
    public void LiteralSeriesUsesConfirmedFullGraphChainAndKeepsLockedStageAndOwnInverse()
    {
        var (basis,doc,rows)=Basis();
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc)!;
        Assert.NotNull(series);
        Assert.True(series.CanReserve(basis,doc,rows[0]));
        Assert.False(series.CanReserve(basis,doc,rows[0] with {}));
        Assert.False(series.CanReserve(basis with {},doc,rows[0]));
        Assert.False(series.CanReserve(basis,doc with {},rows[0]));
        Assert.False(series.TryLiteral(basis,doc,rows[0],"=2+3",out _));
        Assert.False(series.TryLiteral(basis,doc,rows[0],"7",out _));
        Assert.True(series.TryLiteral(basis,doc,rows[0],"8",out var a));
        Assert.Equal(V(8d),a!.Desired);
        var session=Guid.NewGuid();
        var first=series.Prepare(basis,doc,rows[0],"8",Guid.NewGuid(),session);
        Assert.Contains(first.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.Equal(V(8d),first.ExpectedGraph.Cells[P(10)]);
        Assert.Equal(V(8d),first.ExpectedGraph.Cells[P(110)]);
        Assert.Equal(V(7d),first.ExpectedGraph.Cells[P(210)]);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),Guid.NewGuid(),first,Confirm(first)));
        var second=series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first,Confirm(first));
        Assert.Same(first.ExpectedGraph,second.Original.Graph);
        Assert.Equal(V(8d),second.ExpectedGraph.Cells[P(110)]);
        Assert.Equal(V(9d),second.ExpectedGraph.Cells[P(120)]);
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,doc,rows[0],"12",Guid.NewGuid(),session,second,Confirm(second)));
        var undo=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(first.ExpectedGraph,undo.ExpectedGraph));
        Assert.Equal(V(7d),undo.ExpectedGraph.Cells[P(120)]);
        Assert.Equal(V(7d),basis.Graph.Cells[P(110)]);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("reverse")]
    [InlineData("silent")]
    [InlineData("peer")]
    [InlineData("same-commit")]
    [InlineData("wrong-target")]
    [InlineData("missing")]
    [InlineData("wrong-receipt")]
    [InlineData("different-branch")]
    [InlineData("stale-terminal")]
    [InlineData("wrong-basis")]
    [InlineData("wrong-nonce")]
    [InlineData("wrong-cursor")]
    [InlineData("one")]
    public void FullReadbackNeedsEveryActualOwnedReceiptInItsAcceptedOrder(string mode)
    {
        var (basis,doc,rows)=Basis();
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(basis,doc)!;
        var session=Guid.NewGuid();var epoch=basis.Identity.ProtocolEpoch;
        var first=series.Prepare(basis,doc,rows[0],"8",Guid.NewGuid(),session);
        var second=mode=="different-branch"
            ? series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session)
            : series.Prepare(basis,doc,rows[1],"9",Guid.NewGuid(),session,first,Confirm(first));
        var commands=mode=="one" ? new[]{first} : new[]{first,second};
        var writes=commands.Select(c=>(Command:c,Receipt:Confirm(c).Receipt!)).ToArray();
        var notices=writes.Select((w,i)=>new SqlWriteNotification(w.Receipt.OperationId,
            mode=="peer" && i==1?Guid.NewGuid():session,epoch,w.Receipt.RequestFingerprint,
            mode=="same-commit"?11:11+i,
            w.Receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target)
                .Where(t=>mode!="wrong-target" || t.Id!=110).ToArray())).ToArray();
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var cursor=new SqlWriteFeedCursor(epoch,10+writes.Length,1,7);
        var page=new SqlWriteFeedPage(cursor,mode=="missing"?notices.Take(1):notices,
            silentJournalEntries:mode=="silent");
        var current=basis with {Graph=mode=="stale-terminal"?first.ExpectedGraph:commands[^1].ExpectedGraph};
        if(mode=="reverse")Array.Reverse(writes);
        if(mode=="wrong-receipt")writes[1]=(second,writes[0].Receipt);
        if(mode=="wrong-nonce")current=current with {FixtureNonce=Guid.NewGuid().ToString("N")};
        var observed=mode=="wrong-cursor"?new SqlWriteFeedCursor(epoch,cursor.Version+1,1,7):cursor;
        Assert.Equal(mode is "exact" or "one",SqlFinancialGraphCommand.MatchesLinkedPriceSeries(
            mode=="wrong-basis"?basis with {}:basis,writes,current,session,floor,page,observed));
    }

    [Theory]
    [InlineData("no-fixed")]
    [InlineData("signed-stage")]
    [InlineData("linked-act")]
    [InlineData("rest-stage")]
    [InlineData("area")]
    [InlineData("child")]
    [InlineData("missing-native")]
    [InlineData("malformed-map")]
    public void UnprovedRootCannotReserve(string mode)
    {
        var (basis,doc,rows)=Basis();
        var cells=basis.Graph.Cells.ToDictionary();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        switch(mode)
        {
            case "no-fixed":Set(SqlWriteEntity.Contract,4,"stage_sum",null);break;
            case "signed-stage":
                Set(SqlWriteEntity.Act,8,"contract_id",5L);Set(SqlWriteEntity.Act,8,"signed",true);break;
            case "linked-act":Set(SqlWriteEntity.ActLine,8,"position_id",110L);break;
            case "rest-stage":Set(SqlWriteEntity.Contract,5,"stage_rest",true);break;
            case "child":Set(SqlWriteEntity.Position,999,"parent_id",10L);break;
            case "area":
                rows[0]=rows[0] with {IsAreaSummary=true};break;
            case "missing-native":
                basis=basis with {AddressedPurchases=basis.AddressedPurchases!.Where(p=>p.Key!=10).ToDictionary()};break;
            case "malformed-map":
                cells[P(10,"formulas")]=V("invalid");break;
        }
        var actual=basis with {Graph=new(1,cells)};
        var series=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.Capture(actual,doc);
        Assert.False(series?.CanReserve(actual,doc,rows[0])==true);
        if(mode!="no-fixed") Assert.True(series?.CanReserve(actual,doc,rows[2])==true);
    }
}
