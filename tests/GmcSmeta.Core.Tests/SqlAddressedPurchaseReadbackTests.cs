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
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(1,2,epoch,"","kp",8,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>();
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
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
        var a=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[10],mode=="clear"?"":"8",Guid.NewGuid(),session);
        var b=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[mode=="duplicate-root"?10:20],"9",Guid.NewGuid(),session);
        var cmds=new[]{a,b};
        var writes=cmds.Select(c=>(Adapter:(ISqlWriteAdapter)c,Receipt:new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))))).ToArray();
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
}
