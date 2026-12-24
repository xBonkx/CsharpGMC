using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsLiteralFormulaReadbackTests
{
    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("systems")]
    public void OwnLiteralQuantityRequiresEntirePrivateGraphAndExactFormulaMoneyAndReceipt(string mode)
    {
        static SqlWriteValue V(double n)=>SqlWriteValue.From(n);
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,mode,"main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        SqlActChargeOriginal Header(SqlActChargeOriginal.Scope identity)=>
            (SqlActChargeOriginal)ctor.Invoke([identity,51L,SqlActChargeField.Pnr,V(0),true,Array.Empty<SqlWriteValue>(),null,null]);
        var first=new SqlActQuantityCommand.Row(51,61,71,V(2),V(50),V(11),V(3),HistoricalPrice:10.005);
        var other=new SqlActQuantityCommand.Row(51,62,71,V(3),V(50),V(17),V(4));
        var original=new SqlActQuantityCommand.Original(Header(scope),[first,other],[],true);
        var owner=Guid.NewGuid();
        var cmd=SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),owner,
            [new(61,6m,"=2*3",false)],Guid.NewGuid());
        static SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var receipt=Receipt(cmd);
        var changed=first with {Quantity=V(6),Formula="=2*3"};
        var published=original with {Rows=[changed,other]};
        var narrow=new Dictionary<long,SqlActQuantityCommand.Original>();
        bool Matches(SqlActQuantityCommand.Original? graph)=>cmd.ProvesPlainQuantityReadback(41,51,receipt,narrow,graph);
        Assert.True(Matches(published));
        Assert.False(Matches(null));
        Assert.False(Matches(published with {Header=Header(scope with {SmrMode=mode=="sum" ? "percent" : "sum"})}));
        Assert.False(Matches(published with {PositionalSmr=V(0)}));
        foreach(var wrong in new[]{changed with {Formula="=3*2"},changed with {Quantity=V(Math.BitIncrement(6d))},
            changed with {HistoricalPrice=Math.BitIncrement(10.005)},changed with {WorkPrice=V(Math.BitIncrement(3d))},
            changed with {SystemId=72}})
            Assert.False(Matches(published with {Rows=[wrong,other]}));
        Assert.False(Matches(published with {Rows=[changed]}));
        Assert.False(Matches(published with {Rows=[changed,other with {PositionId=63}]}));
        Assert.False(Matches(published with {Rows=[changed,other with {Formula="@61*2"}]}));
        Assert.False(Matches(published with {OtherLines=[new(7,52,61,V(1))]}));
        Assert.False(Matches(published with {ExtraLines=[new(8,63,V(1),V(2),V(3))]}));
        Assert.False(Matches(published with {Header=Header(scope with {Epoch=Guid.NewGuid()})}));
        Assert.False(Matches(published with {Header=Header(scope with {Signed=true})}));
        var undo=cmd.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(undo.ProvesPlainQuantityReadback(41,51,Receipt(undo),narrow,original));
        Assert.False(undo.ProvesPlainQuantityReadback(41,51,receipt,narrow,original));
        var redo=undo.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(redo.ProvesPlainQuantityReadback(41,51,Receipt(redo),narrow,published));
    }
}
