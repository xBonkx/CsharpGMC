using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsPositionalQuantityReadbackTests
{
    [Theory]
    [InlineData(6,27,"")]
    [InlineData(0,12,"")]
    [InlineData(6,27,"=2*3")]
    [InlineData(6,27,"@62*2")]
    public void OwnQuantityAndPositionalWorkRequireExactStoredMoneyAndEveryLine(int qty,int work,string formula)
    {
        static SqlWriteValue V(double n)=>SqlWriteValue.From(n);
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,"pos","main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        SqlActChargeOriginal Header(SqlActChargeOriginal.Scope s)=>(SqlActChargeOriginal)ctor.Invoke(
            [s,51L,SqlActChargeField.Pnr,V(0),true,Array.Empty<SqlWriteValue>(),null,null]);
        var a=new SqlActQuantityCommand.Row(51,61,71,V(2),V(50),V(13),V(9),HistoricalPrice:11.5,HistoricalWorkPrice:2.5);
        var b=new SqlActQuantityCommand.Row(51,62,71,V(3),V(50),V(17),V(4));
        var old=new SqlActQuantityCommand.Original(Header(scope),[a,b],[],true,V(17));
        var owner=Guid.NewGuid();
        var cmd=SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),old,Guid.NewGuid(),owner,
            [new(61,qty,formula,false)],Guid.NewGuid());
        static SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>
            new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var receipt=Receipt(cmd);
        Assert.Equal(V(work),receipt.Changes.Single(c=>c.Target==old.SmrTarget).After);
        var changed=qty==0 ? a with {Quantity=SqlWriteValue.From(null),HistoricalPrice=null,HistoricalWorkPrice=null} : a with {Quantity=V(qty),Formula=formula};
        var current=old with {Rows=[changed,b],PositionalSmr=V(work)};
        var rows=new Dictionary<long,SqlActQuantityCommand.Original>();
        bool Matches(SqlActQuantityCommand.Original? actual)=>cmd.ProvesPlainQuantityReadback(41,51,receipt,rows,actual);
        Assert.True(Matches(current));
        if(formula.Length!=0)
        {
            // Same numeric amount and SMR, different expression: not the own receipt.
            Assert.False(Matches(current with {Rows=[changed with {Formula="=3*2"},b]}));
            Assert.False(Matches(current with {Rows=[changed with {Quantity=V(Math.BitIncrement((double)qty))},b]}));
            var twoRefs=SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),old,Guid.NewGuid(),owner,
                [new(61,0m,"@62+@62",false)],Guid.NewGuid());
            Assert.False(twoRefs.ProvesPlainQuantityReadback(41,51,Receipt(twoRefs),rows,
                current with {Rows=[changed with {Formula="@62+@62"},b]}));
        }
        if(formula.Contains('@'))
        {
            var changedSource=b with {Quantity=V(4)};
            var dependent=changed with {Quantity=V(8)};
            SqlActQuantityCommand EditSource(SqlActQuantityCommand.Original basis)=>
                SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),basis,Guid.NewGuid(),owner,
                    [new(62,4m,"",false)],Guid.NewGuid());
            var edit=EditSource(current);
            // Current source and historical dependent work tariffs: 4*4 + 8*2.5 = 36.
            var result=current with {Rows=[dependent,changedSource],PositionalSmr=V(36)};
            Assert.True(edit.ProvesPlainQuantityReadback(41,51,Receipt(edit),rows,result));
            Assert.False(edit.ProvesPlainQuantityReadback(41,51,Receipt(edit),rows,result with {Rows=[dependent,b]}));
            Assert.False(edit.ProvesPlainQuantityReadback(41,51,Receipt(edit),rows,result with {Rows=[changed,changedSource]}));
            var inverse=edit.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(edit)),Guid.NewGuid());
            Assert.True(inverse.ProvesPlainQuantityReadback(41,51,Receipt(inverse),rows,current));
            // Identical formula text on two dependents is still two edges.
            var twoLines=current with {Rows=[changed,b,changed with {PositionId=63}],PositionalSmr=V(42)};
            var wider=EditSource(twoLines);
            Assert.False(wider.ProvesPlainQuantityReadback(41,51,Receipt(wider),rows,
                result with {Rows=[dependent,changedSource,dependent with {PositionId=63}],PositionalSmr=V(56)}));
        }
        Assert.False(Matches(null));
        Assert.False(Matches(current with {PositionalSmr=null}));
        Assert.False(Matches(current with {PositionalSmr=V(Math.BitIncrement((double)work))}));
        Assert.False(Matches(current with {Rows=[changed,b with {HistoricalWorkPrice=Math.BitIncrement(4d)}]}));
        Assert.False(Matches(current with {Rows=[changed,b with {Price=V(Math.BitIncrement(17d))}]}));
        Assert.False(Matches(current with {Rows=[changed]}));
        Assert.False(Matches(current with {OtherLines=[new(7,52,61,V(1))]}));
        Assert.False(Matches(current with {Header=Header(scope with {SmrBySystem=true})}));
        Assert.False(Matches(current with {Header=Header(scope with {Signed=true})}));
        var undo=cmd.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(undo.ProvesPlainQuantityReadback(41,51,Receipt(undo),rows,old));
        Assert.False(undo.ProvesPlainQuantityReadback(41,51,receipt,rows,old));
        var redo=undo.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(redo.ProvesPlainQuantityReadback(41,51,Receipt(redo),rows,current));
    }
}
