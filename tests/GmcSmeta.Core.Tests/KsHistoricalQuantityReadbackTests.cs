using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsHistoricalQuantityReadbackTests
{
    private static SqlActChargeOriginal Header(string mode="sum")
    {
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,mode,"main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
    }

    [Theory]
    [InlineData(2.67500049d,"2,675","2.67500049")]
    [InlineData(2.675d,"2,67500049","2.675")]
    [InlineData(0.00000267500049d,"0,000003","0.00000267500049")]
    public void OrdinaryQuantityEditorUsesRoundTripNativeAndOwnUndo(double saved,string edit,string shown)
    {
        static SqlWriteValue V(double n)=>SqlWriteValue.From(n);
        var row=new SqlActQuantityCommand.Row(51,80,71,V(saved),V(50),V(13),V(3),HistoricalPrice:11.5);
        var display=Money.FromDouble(saved);
        var text=row.ExactEditorLiteral(display);
        Assert.Equal(shown,text);
        Assert.True(NumberText.SamePlainLiteral(text!,shown.Replace('.',',')+"0"));
        Assert.False(NumberText.SamePlainLiteral(text!,edit));
        Assert.Null((row with {Formula="=1+1"}).ExactEditorLiteral(display));
        Assert.Null((row with {Quantity=SqlWriteValue.From(null)}).ExactEditorLiteral(display));
        Assert.Null(row.ExactEditorLiteral(display+1m));
        var input=Domain.ActQuantityInput.Parse(edit,new Dictionary<long,string>());
        var owner=Guid.NewGuid();
        var op=SqlActQuantityCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),new(Header(),[row],[]),
            Guid.NewGuid(),owner,new Dictionary<long,decimal>{[80]=input.Quantity});
        SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>new(c.Intent,c.Intent.Changes
            .Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var actual=Receipt(op);
        var after=actual.Changes.Single(c=>c.Target==row.Target);
        Assert.True(after.Before.MatchesNative(saved));
        Assert.True(after.After.MatchesNative((double)input.Quantity));
        var inverse=op.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,actual),Guid.NewGuid());
        var back=Receipt(inverse).Changes.Single(c=>c.Target==row.Target);
        Assert.Equal(after.After,back.Before);
        Assert.Equal(after.Before,back.After);
        Assert.Equal(actual.Changes.Single(c=>c.Target==row.HistoricalPriceTarget).Before,
            Receipt(inverse).Changes.Single(c=>c.Target==row.HistoricalPriceTarget).After);
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("systems")]
    public void MixedHistoryIsProvedForEveryLineIncludingDeletionAndOwnUndo(string mode)
    {
        static SqlWriteValue V(double n)=>SqlWriteValue.From(n);
        var header=Header(mode);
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
        // A later estimate edit made its source equal the stored line's historical tariff.
        // The native row reader now omits that override; the SQL line still contains 11.5.
        var converged=kept with {Price=V(11.5),HistoricalPrice=null};
        Snapshot(absent,converged);
        Assert.True(Matches());
        Snapshot(absent,converged with {Price=V(Math.BitIncrement(11.5))});
        Assert.False(Matches());
        Snapshot(absent,converged);
        fresh[61]=fresh[61] with {OtherLines=[new(7,52,61,V(1))]};
        Assert.False(Matches()); // no extension to a different graph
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
        // After the own inverse is confirmed, both source rates may converge independently.
        var restored=remove with {Price=V(11.5),WorkPrice=V(2.5),HistoricalPrice=null,HistoricalWorkPrice=null};
        Snapshot(restored,converged with {Quantity=keep.Quantity});
        Assert.True(Undone());
        Snapshot(restored with {WorkPrice=V(Math.BitIncrement(2.5))},keep);
        Assert.False(Undone());
        Snapshot(restored with {Quantity=SqlWriteValue.From(null)},keep);
        Assert.False(Undone());
        Snapshot(remove with {HistoricalWorkPrice=null},keep);
        Assert.False(Undone());
        Snapshot(remove with {HistoricalWorkPrice=Math.BitIncrement(2.5)},keep);
        Assert.False(Undone());
    }
}
