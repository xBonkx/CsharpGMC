using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsLocalReferenceReadbackTests
{
    private static readonly Guid Owner=Guid.NewGuid();
    private static SqlWriteValue V(double n)=>SqlWriteValue.From(n);
    private static SqlActQuantityCommand.Row Line(long id,double n,string formula="")=>
        new(51,id,71,V(n),V(50),V(11),V(3),formula,HistoricalPrice:10.005,HistoricalWorkPrice:2.5);
    private static SqlActQuantityCommand.Original Graph(params SqlActQuantityCommand.Row[] rows)=>Graph(null,rows);
    private static SqlActQuantityCommand.Original Graph(SqlWriteValue? storedWork,params SqlActQuantityCommand.Row[] rows)=>
        Graph(storedWork is null ? "sum" : "pos",storedWork,rows);
    private static SqlActQuantityCommand.Original Graph(string mode,SqlWriteValue? storedWork,params SqlActQuantityCommand.Row[] rows)
    {
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,mode,"main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        var header=(SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,V(0),true,Array.Empty<SqlWriteValue>(),null,null]);
        return new(header,rows,[],true,storedWork);
    }
    private static SqlActQuantityCommand Prepare(SqlActQuantityCommand.Original graph,long id,decimal qty,string formula)=>
        SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),graph,Guid.NewGuid(),Owner,
            [new(id,qty,formula,false)],Guid.NewGuid());
    private static SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>
        new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
    private static bool Matches(SqlActQuantityCommand c,SqlActQuantityCommand.Original g,SqlWriteReceipt? evidence=null)=>
        c.ProvesPlainQuantityReadback(41,51,evidence??Receipt(c),new Dictionary<long,SqlActQuantityCommand.Original>(),g);

    [Theory]
    [InlineData(true)] // introduce a reference to an existing native line
    [InlineData(false)] // edit its source; the existing dependent is recalculated by the normal graph planner
    public void OneLocalReferenceBindsBothNativeOperandsAndOwnInverse(bool introduce)
    {
        var source=Line(61,2); var dependent=Line(62,introduce?3:4,introduce?"":"@61*2");
        var before=Graph(source,dependent);
        var c=introduce ? Prepare(before,62,0m,"@61*2") : Prepare(before,61,6m,"");
        var a=source with {Quantity=V(introduce?2:6)}; var b=dependent with {Quantity=V(introduce?4:12),Formula="@61*2"};
        var after=before with {Rows=[a,b]};
        Assert.True(Matches(c,after));
        Assert.False(Matches(c,after with {Rows=[a with {Quantity=V(Math.BitIncrement((double)a.Quantity.Value!))},b]}));
        Assert.False(Matches(c,after with {Rows=[a with {HistoricalPrice=Math.BitIncrement(10.005)},b]}));
        Assert.False(Matches(c,after with {Rows=[a,b with {HistoricalWorkPrice=Math.BitIncrement(2.5)}]}));
        Assert.False(Matches(c,after with {Rows=[a,b with {Formula="@61+@61"}]}));
        Assert.False(Matches(c,after with {Rows=[a,b with {Quantity=V(Math.BitIncrement((double)b.Quantity.Value!))}]}));
        Assert.False(Matches(c,after with {OtherLines=[new(7,52,61,V(1))]}));
        Assert.False(Matches(c,Graph(a,b))); // fresh epoch, even with identical native cells
        var undo=c.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(c)),Guid.NewGuid());
        Assert.True(Matches(undo,before));
        Assert.False(Matches(undo,before,Receipt(c)));
        Assert.True(Matches(undo.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid()),after));
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("systems")]
    [InlineData("pos")]
    public void AbsentNativeSourceIntroductionKeepsExactOwnReceiptInEverySmrMode(string mode)
    {
        var absent=Line(61,2) with {Quantity=SqlWriteValue.From(null),HistoricalPrice=null,HistoricalWorkPrice=null};
        var dependent=Line(62,3);
        var positional=mode=="pos";
        var before=Graph(mode,positional ? V(7.5) : null,absent,dependent);
        var command=Prepare(before,62,0m,"@61+5");
        var changed=dependent with {Quantity=V(5),Formula="@61+5"};
        var after=before with {Rows=[absent,changed],PositionalSmr=positional ? V(12.5) : null};
        Assert.True(Matches(command,after));
        Assert.False(Matches(command,after with {Rows=[absent with {Quantity=V(0)},changed]}));
        Assert.False(Matches(command,after with {Rows=[absent with {PositionId=63},changed]}));
        Assert.False(Matches(command,after with {Rows=[absent,changed with {Formula="@61+5.0"}]}));
        Assert.False(Matches(command,after with {Rows=[absent,changed with {Quantity=V(Math.BitIncrement(5d))}]}));
        Assert.False(Matches(command,after with {OtherLines=[new(7,52,61,V(1))]}));
        if(positional) Assert.False(Matches(command,after with {PositionalSmr=V(Math.BitIncrement(12.5))}));
        var undo=command.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        Assert.True(Matches(undo,before));
        Assert.False(Matches(undo,before,Receipt(command)));
        var redo=undo.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(Matches(redo,after));
    }

    [Fact]
    public void AbsentNativeSourceAndCompleteLocalChangesShareTheSameWitness()
    {
        var a=Line(61,2); var b=Line(62,3); var other=Line(63,5);
        var absent=a with {Quantity=SqlWriteValue.From(null),HistoricalPrice=null,HistoricalWorkPrice=null};
        var g=Graph(absent,b);
        var command=Prepare(g,62,0,"@61+5");
        var fresh=g with {Rows=[absent,b with {Quantity=V(5),Formula="@61+5"}]};
        Assert.True(Matches(command,fresh));
        Assert.False(Matches(command,fresh with {Rows=[absent with {Quantity=V(0)},fresh.Rows[1]]}));
        Assert.False(Matches(command,fresh with {Rows=[absent with {PositionId=64},fresh.Rows[1]]}));
        Assert.False(Matches(command,fresh with {Rows=[absent with {HistoricalPrice=11},fresh.Rows[1]]}));
        Assert.False(Matches(command,fresh with {OtherLines=[new(7,52,61,V(1))]}));
        var undo=command.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        Assert.True(Matches(undo,g));
        Assert.True(Matches(undo.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid()),fresh));
        g=Graph(a,b,other);
        Assert.True(Matches(Prepare(g,62,0,"@61+@63"),g with {Rows=[a,b with {Quantity=V(7),Formula="@61+@63"},other]}));
        b=b with {Quantity=V(4),Formula="@61*2"};
        g=g with {Rows=[a,b,other]};
        Assert.True(Matches(Prepare(g,62,0,"@63*2"),g with {Rows=[a,b with {Quantity=V(10),Formula="@63*2"},other]}));
        Assert.True(Matches(Prepare(g,63,0,"@62+1"),g with {Rows=[a,b,other with {Formula="@62+1"}]}));
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("systems")]
    [InlineData("pos")]
    public void ClearingNativeSourceKeepsDependentFormulaReadbackAndOwnInverse(string mode)
    {
        var positional=mode=="pos";
        var a=Line(61,2); var b=Line(62,7,"@61+5");
        var before=Graph(mode,positional ? V(22.5) : null,a,b);
        var command=Prepare(before,61,0m,"");
        var absent=a with {Quantity=SqlWriteValue.From(null),HistoricalPrice=null,HistoricalWorkPrice=null};
        var dependent=b with {Quantity=V(5)};
        var fresh=before with {Rows=[absent,dependent],PositionalSmr=positional ? V(12.5) : null};
        Assert.True(Matches(command,fresh));
        Assert.False(Matches(command,fresh with {Rows=[a,dependent]}));
        Assert.False(Matches(command,fresh with {Rows=[absent with {SystemId=72},dependent]}));
        Assert.False(Matches(command,fresh with {Rows=[absent,dependent with {Quantity=V(Math.BitIncrement(5d))}]}));
        Assert.False(Matches(command,fresh with {Rows=[absent,dependent with {Formula="@61+5.0"}]}));
        if(positional)
            Assert.False(Matches(command,fresh with {PositionalSmr=V(Math.BitIncrement(12.5))}));
        var undo=command.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        Assert.True(Matches(undo,before));
        Assert.False(Matches(undo,fresh));
        Assert.True(Matches(undo.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid()),fresh));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BranchingChainAndOwnHistoryRequireEveryExactOperand(bool positional)
    {
        var a=Line(61,2); var b=Line(62,4,"@61*2");
        var c=Line(63,6,"@61+@62"); var d=Line(64,10,"@62+@63");
        var g=Graph(positional ? V(55) : null,a,b,c,d);
        var command=Prepare(g,61,3m,"");
        var rows=new[]{a with {Quantity=V(3)},b with {Quantity=V(6)},c with {Quantity=V(9)},d with {Quantity=V(15)}};
        var fresh=g with {Rows=rows,PositionalSmr=positional ? V(82.5) : null}; // (3+6+9+15)*2.5
        Assert.True(Matches(command,fresh));
        if(positional)
        {
            Assert.False(Matches(command,fresh with {PositionalSmr=null}));
            Assert.False(Matches(command,fresh with {PositionalSmr=V(Math.BitIncrement(82.5))}));
        }
        foreach(var idx in Enumerable.Range(0,rows.Length))
        {
            var changed=rows.ToArray();
            changed[idx]=changed[idx] with {HistoricalPrice=Math.BitIncrement(10.005)};
            Assert.False(Matches(command,fresh with {Rows=changed}));
            changed[idx]=rows[idx] with {Quantity=V(Math.BitIncrement((double)rows[idx].Quantity.Value!))};
            Assert.False(Matches(command,fresh with {Rows=changed}));
        }
        // A different graph can produce the same displayed quantity. It is not our postimage.
        Assert.False(Matches(command,fresh with {Rows=[rows[0],rows[1],rows[2],rows[3] with {Formula="@61*5"}]}));
        Assert.False(Matches(command,fresh with {Rows=[rows[0],rows[1] with {Formula="@64"},rows[2],rows[3]]}));
        Assert.False(Matches(command,fresh with {Rows=[rows[0],rows[1],rows[2] with {PositionId=62},rows[3]]}));
        Assert.False(Matches(command,fresh with {OtherLines=[new(7,52,61,V(1))]}));
        Assert.False(Matches(command,fresh with {ExtraLines=[new(8,65,V(1),V(2),V(3))]}));
        var undo=command.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(command)),Guid.NewGuid());
        Assert.True(Matches(undo,g));
        Assert.False(Matches(undo,g,Receipt(command)));
        Assert.True(Matches(undo.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid()),fresh));

        // A rewire with equal quantity and total is valid only for its own new receipt.
        var rewired=Prepare(fresh,64,0m,"@61*5");
        var sameMoney=fresh with {Rows=[rows[0],rows[1],rows[2],rows[3] with {Formula="@61*5"}]};
        Assert.True(Matches(rewired,sameMoney));
        Assert.False(Matches(command,sameMoney));
        Assert.False(Matches(rewired,fresh));

        // The existing writer, not a second readback calculator, rejects cycles and foreign sources.
        Assert.Throws<InvalidOperationException>(()=>Prepare(g,61,0m,"@64+1"));
        Assert.Throws<InvalidOperationException>(()=>Prepare(g,63,0m,"@999+1"));
    }
}
