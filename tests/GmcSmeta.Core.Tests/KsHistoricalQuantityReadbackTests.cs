using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsHistoricalQuantityReadbackTests
{
    private static SqlActChargeOriginal Header()
    {
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,"sum","main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
    }

    [Fact]
    public void MixedHistoryIsProvedForEveryLineIncludingDeletionAndOwnUndo()
    {
        static SqlWriteValue V(double n)=>SqlWriteValue.From(n);
        var header=Header();
        var remove=new SqlActQuantityCommand.Row(51,80,71,V(1),V(50),V(13),V(3),
            HistoricalPrice:11.5,HistoricalWorkPrice:2.5);
        var keep=remove with {PositionId=61,HistoricalWorkPrice=null};
        var original=new SqlActQuantityCommand.Original(header,[remove,keep],[]);
        var owner=Guid.NewGuid();
        var op=SqlActQuantityCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),owner,
            new Dictionary<long,decimal>{[remove.PositionId]=0,[keep.PositionId]=4},Guid.NewGuid());
        static SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var receipt=Receipt(op);
        var kept=keep with {Quantity=V(4)};
        var absent=remove with {Quantity=SqlWriteValue.From(null),HistoricalPrice=null,HistoricalWorkPrice=null};
        var fresh=new Dictionary<long,SqlActQuantityCommand.Original>();
        void Snapshot(SqlActQuantityCommand.Row a,SqlActQuantityCommand.Row b)
        {
            fresh[a.PositionId]=original with {Rows=[a]};
            fresh[b.PositionId]=original with {Rows=[b]};
        }
        bool Matches()=>op.ProvesPlainQuantityReadback(41,51,receipt,fresh);
        Snapshot(absent,kept);
        Assert.True(Matches());
        Snapshot(absent,kept with {Price=V(15)}); // repricing the source does not reprice a saved line
        Assert.True(Matches());
        Snapshot(absent,kept with {HistoricalPrice=Math.BitIncrement(11.5)});
        Assert.False(Matches());
        Snapshot(absent,kept with {HistoricalWorkPrice=Math.BitIncrement(3d)});
        Assert.False(Matches()); // even a non-journaled effective line rate is a witness
        Snapshot(absent with {HistoricalPrice=11.5},kept);
        Assert.False(Matches());
        Snapshot(absent with {Quantity=V(0)},kept);
        Assert.False(Matches());
        var undo=op.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var inverseReceipt=Receipt(undo);
        bool Undone()=>undo.ProvesPlainQuantityReadback(41,51,inverseReceipt,fresh);
        Snapshot(remove,keep);
        Assert.True(Undone()); // inverse's old line was absent: both rates are supplied by its receipt
        Assert.False(undo.ProvesPlainQuantityReadback(41,51,receipt,fresh));
        Snapshot(remove with {HistoricalWorkPrice=null},keep);
        Assert.False(Undone());
        Snapshot(remove with {HistoricalWorkPrice=Math.BitIncrement(2.5)},keep);
        Assert.False(Undone());
    }
}
