using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAddressedPurchaseReadbackTests
{
    [Theory]
    [InlineData("exact",1)]
    [InlineData("clear",1)]
    [InlineData("postimage",1)]
    [InlineData("reverse",0)]
    [InlineData("silent",0)]
    [InlineData("foreign",0)]
    [InlineData("duplicate-root",0)]
    [InlineData("other-basis",0)]
    [InlineData("other-session",0)]
    [InlineData("partial",0)]
    public void GuardedOwnOnlyFifoAdvancesOnlyItsActualRoots(string mode,int expectedReads)
    {
        var (basis,proofs,epoch,session)=CreateBasis();
        var a=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[10],mode=="clear"?"":"8",Guid.NewGuid(),session);
        var b=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[mode=="duplicate-root"?10:20],"9",Guid.NewGuid(),session);
        var cmds=new[]{a,b};
        var writes=cmds.Select(c=>(Adapter:(ISqlWriteAdapter)c,Receipt:Receipt(c))).ToArray();
        var notifications=writes.Select((w,i)=>new SqlWriteNotification(w.Receipt.OperationId,
            mode=="foreign" && i==1 ? Guid.NewGuid() : session,epoch,w.Receipt.RequestFingerprint,11+i,
            w.Receipt.Changes.Where(d=>!d.After.Equals(d.Before)).Select(d=>d.Target).ToArray())).ToArray();
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,12,1,7),notifications,more:mode=="partial",silentJournalEntries:mode=="silent");
        if(mode=="reverse")Array.Reverse(writes);
        int reads=0;
        var result=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(mode=="other-basis"?basis with {}:basis,
            floor,page,writes,mode=="other-session"?Guid.NewGuid():session,expected=>
            {
                reads++;
                return mode!="postimage" && expected.Count==2 &&
                    expected[10].SameNative(proofs[10].Advance(a.ExpectedGraph)) &&
                    expected[20].SameNative(proofs[20].Advance(b.ExpectedGraph));
            });
        Assert.Equal(expectedReads,reads);
        if(mode is not ("exact" or "clear")){Assert.Null(result);return;}
        Assert.NotNull(result);
        var posted=result!.Original;
        Assert.Equal(V(mode=="clear"?null:8d),posted.Graph.Cells[new(SqlWriteEntity.Position,10,"purchase_price")]);
        Assert.Equal(V(9d),posted.Graph.Cells[new(SqlWriteEntity.Position,20,"purchase_price")]);
        Assert.Same(proofs[30],posted.AddressedPurchases![30]);
        Assert.Equal(V(7d),basis.Graph.Cells[new(SqlWriteEntity.Position,10,"purchase_price")]);
        Assert.True(result.Operations.SetEquals(writes.Select(w=>w.Receipt.OperationId)));
        Assert.All(writes,w=>Assert.True(((SqlFinancialGraphCommand)w.Adapter).MatchesAddressedPurchaseReceipt(posted,w.Receipt,session)));
    }

    private static (SqlFinancialGraphOriginal Basis,Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase> Proofs,Guid Epoch,Guid Session) CreateBasis()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(1,2,epoch,"","kp",8,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>();
        foreach (long id in new long[]{10,20,30})
        {
            var native=new Dictionary<SqlWriteTarget,SqlWriteValue>{
                [new(SqlWriteEntity.Position,id,"system_id")]=V(3L),
                [new(SqlWriteEntity.Position,id,"parent_id")]=V(null),[new(SqlWriteEntity.Position,id,"stage_src")]=V(null),
                [new(SqlWriteEntity.Position,id,"out_of_kp")]=V(false),[new(SqlWriteEntity.Position,id,"name")]=V("A"),
                [new(SqlWriteEntity.Position,id,"unit")]=V("m"),[new(SqlWriteEntity.Position,id,"catalog_item_id")]=V(null),
                [new(SqlWriteEntity.Position,id,"purchase_price")]=V(7d),[new(SqlWriteEntity.Position,id,"formulas")]=V("{}"),
                [new(SqlWriteEntity.System,3,"name")]=V("S"),[new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
                [new(SqlWriteEntity.Contract,1,"name")]=V("KP")};
            // No public factory for forging SQL authority; exercise the real writer/receipt against a frozen fixture.
            var constructor=typeof(SqlFinancialGraphCommand.AddressedPurchase).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
            proofs.Add(id,(SqlFinancialGraphCommand.AddressedPurchase)constructor.Invoke([owner,nonce,id,native]));
            foreach(var pair in native.Where(p=>p.Key.Field!="catalog_item_id")) cells[pair.Key]=pair.Value;
        }
        cells[new(SqlWriteEntity.Contract,4,"stage_of")]=V(1L);
        var basis=new SqlFinancialGraphOriginal(nonce,owner,new(1,cells)){EstimateCells=true,AddressedPurchases=proofs};
        return (basis,proofs,epoch,session);
    }

    private static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
    private static SqlWriteReceipt Receipt(SqlFinancialGraphCommand c)=>new(c.Intent,
        c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
    private static SqlWriteTarget Target(long id,string field="purchase_price")=>new(SqlWriteEntity.Position,id,field);

    [Theory]
    [InlineData("exact")]
    [InlineData("clear")]
    [InlineData("foreign")]
    [InlineData("silent")]
    [InlineData("other-owner")]
    [InlineData("other-session")]
    [InlineData("foreign-formula")]
    [InlineData("stale-price")]
    [InlineData("forward-only")]
    [InlineData("history-burst")]
    [InlineData("terminal")]
    public void OwnInverseSharesTheNewDisplayedBasisWithoutRewindingDisjointPurchases(string mode)
    {
        var (basis,proofs,epoch,session)=CreateBasis();
        var a=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[10],"8",Guid.NewGuid(),session);
        var b=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[20],mode=="clear"?"":"9",Guid.NewGuid(),session);

        SqlWriteFeedCursor Cursor(long version)=>new(epoch,version,1,7);
        SqlWriteFeedPage Page(long from,bool silent,params SqlFinancialGraphCommand[] commands)=>new(Cursor(from+commands.Length),
            commands.Select((c,i)=>new SqlWriteNotification(c.Intent.OperationId,mode=="foreign" && from>10?Guid.NewGuid():session,
                epoch,c.Intent.RequestFingerprint,from+i+1,Receipt(c).Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())),
            silentJournalEntries:silent);
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt) Ticket(SqlFinancialGraphCommand c)=>(c,Receipt(c));
        SqlFinancialGraphCommand Reverse(SqlFinancialGraphCommand c)=>c.CreateInverse(session,
            new(SqlWriteExecutionState.ConfirmedApplied,Receipt(c)),Guid.NewGuid());
        var displayed=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(basis,Cursor(10),Page(10,false,a,b),
            [Ticket(a),Ticket(b)],session,_=>true)!.Original;
        Assert.Equal(V(8d),displayed.Graph.Cells[Target(10)]);
        Assert.Equal(V(mode=="clear"?null:9d),displayed.Graph.Cells[Target(20)]);
        var undoB=Reverse(b);
        Assert.NotSame(undoB.Original,displayed);
        Assert.Null(undoB.OwnAddressedPurchase(displayed,Receipt(undoB),session)); // never join forward lease

        var source=mode switch
        {
            "other-owner"=>displayed with { Identity=displayed.Identity with {CompanyId=9L} },
            "foreign-formula"=>displayed with { Graph=displayed.Graph.ProjectCell(new(Target(20,"formulas"),V("{}"),V("{\"purchase_price\":\"=3+6\"}"))) },
            "stale-price"=>displayed with { Graph=displayed.Graph.ProjectCell(new(Target(20),V(9d),V(15d))) },
            _=>displayed
        };
        var undoA=Reverse(a);
        SqlFinancialGraphCommand[] steps=mode=="history-burst"?[undoB,undoA]:[undoB];
        int reads=0;
        var restored=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(source,Cursor(12),Page(12,mode=="silent",steps),
            steps.Select(Ticket).ToArray(),mode=="other-session"?Guid.NewGuid():session,fresh=>
            {
                reads++;
                return mode!="terminal" && fresh.Count==1 && fresh[20].SameNative(proofs[20]);
            },history:mode!="forward-only");
        if(mode is not ("exact" or "clear"))
        {
            Assert.Null(restored);
            Assert.Equal(mode=="terminal"?1:0,reads);
            return;
        }
        Assert.NotNull(restored);
        Assert.Equal(1,reads);
        Assert.Equal(V(8d),restored!.Original.Graph.Cells[Target(10)]); // unrelated A remains
        Assert.Equal(V(7d),restored.Original.Graph.Cells[Target(20)]);
        Assert.Same(displayed.AddressedPurchases![10],restored.Original.AddressedPurchases![10]);
        Assert.True(undoB.MatchesAddressedPurchaseReceipt(restored.Original,Receipt(undoB),session));

        var redoB=Reverse(undoB);
        var reapplied=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(restored.Original,Cursor(13),Page(13,false,redoB),
            [Ticket(redoB)],session,fresh=>fresh[20].SameNative(displayed.AddressedPurchases![20]),history:true)!;
        Assert.Equal(V(mode=="clear"?null:9d),reapplied.Original.Graph.Cells[Target(20)]);
        Assert.Equal(V(8d),reapplied.Original.Graph.Cells[Target(10)]);
        var last=SqlFinancialGraphCommand.AfterOwnAddressedPurchases(reapplied.Original,Cursor(14),Page(14,false,undoA),
            [Ticket(undoA)],session,fresh=>fresh[10].SameNative(proofs[10]),history:true)!;
        Assert.Equal(V(7d),last.Original.Graph.Cells[Target(10)]);
        Assert.Equal(V(mode=="clear"?null:9d),last.Original.Graph.Cells[Target(20)]);
        Assert.True(last.Operations.SetEquals([undoA.Intent.OperationId]));
        Assert.Equal(V(8d),displayed.Graph.Cells[Target(10)]);
    }
}
