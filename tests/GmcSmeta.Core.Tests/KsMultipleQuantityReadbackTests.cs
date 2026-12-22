using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsMultipleQuantityReadbackTests
{
    private static SqlActChargeOriginal Header()
    {
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,"sum","main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
    }

    [Fact]
    public void OwnPacketRequiresEveryNativeRowRegardlessOfGridOrder()
    {
        static SqlWriteValue V(double value)=>SqlWriteValue.From(value);
        static SqlActQuantityCommand.Row Line(long id)=>new(51,id,71,V(1),V(50),V(1.005),V(7));
        var remove=Line(90);
        var keep=Line(62);
        var header=Header();
        var original=new SqlActQuantityCommand.Original(header,[remove,keep],[]);
        var nonce=Guid.NewGuid().ToString("N"); var session=Guid.NewGuid();
        SqlActQuantityCommand Prepare() => SqlActQuantityCommand.CreateOwnedSchema32(nonce,original,
            Guid.NewGuid(),session,new Dictionary<long,decimal>{[remove.PositionId]=0,[keep.PositionId]=2},Guid.NewGuid());
        var cmd=Prepare();
        static SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var receipt=Receipt(cmd);
        var retained=keep with { Quantity=V(2), Price=V(9), HistoricalPrice=1.005 };
        var removed=remove with { Quantity=SqlWriteValue.From(null) };
        var fresh=new Dictionary<long,SqlActQuantityCommand.Original>
        {
            [keep.PositionId]=original with {Rows=[retained]},
            [remove.PositionId]=original with {Rows=[removed]}
        };
        bool Matches(SqlWriteReceipt? evidence=null)=>cmd.ProvesPlainQuantityReadback(41,51,evidence??receipt,fresh);
        Assert.True(Matches());
        Assert.False(Matches(Receipt(Prepare())));
        var restored=new Dictionary<long,SqlActQuantityCommand.Original>
        {
            [keep.PositionId]=original with {Rows=[keep]},
            [remove.PositionId]=original with {Rows=[remove]}
        };
        var inverse=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(inverse.ProvesPlainQuantityReadback(41,51,Receipt(inverse),restored));
        Assert.False(inverse.ProvesPlainQuantityReadback(41,51,receipt,restored));
        Assert.False(inverse.ProvesPlainQuantityReadback(41,51,Receipt(inverse),fresh));
        foreach(var wrong in new[]{retained with {Quantity=V(Math.BitIncrement(2d))},
            retained with {SystemId=72},retained with {HistoricalPrice=Math.BitIncrement(1.005)},
            retained with {WorkPrice=V(Math.BitIncrement(7d))},retained with {Formula="@90*2"}})
        {
            fresh[keep.PositionId]=original with {Rows=[wrong]};
            Assert.False(Matches());
        }
        fresh[keep.PositionId]=original with {Rows=[retained]};
        fresh[remove.PositionId]=original with {Rows=[removed with {Quantity=V(0)}]};
        Assert.False(Matches()); // SQL NULL is not a persisted zero.
        fresh[remove.PositionId]=original with {Header=Header(),Rows=[removed]};
        Assert.False(Matches()); // one row came from a different owner generation.
        fresh.Remove(remove.PositionId);
        Assert.False(Matches()); // no prefix/partial packet can authorize the inverse.
    }
}
