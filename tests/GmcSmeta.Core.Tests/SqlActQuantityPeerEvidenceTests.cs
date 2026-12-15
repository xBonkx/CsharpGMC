using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActQuantityPeerEvidenceTests
{
    [Theory]
    [InlineData(0,false,0,33333)]
    [InlineData(72,false,0,33213)]
    [InlineData(1,false,2,33330)]
    [InlineData(10000,true,0,13332)]
    [InlineData(10000,true,20000,6666)]
    public void PeerRowsReserveMandatoryOrdinaryAndDigestTargets(int rows,bool full,int historical,int expected)
    {
        var budget=SqlActQuantityCommand.PeerEvidenceRowBudget(rows,full,historical);
        Assert.Equal(expected,budget);
        var mandatory=(full?6L:5L)*rows+historical+(full?1:0)+1;
        Assert.True(mandatory+3L*budget<=SqlWriteBinaryCodec.MaxItems);
        Assert.True(mandatory+3L*(budget+1)>SqlWriteBinaryCodec.MaxItems);
    }

    [Fact]
    public void SamePeerQuantityDoesNotHideNativeHistoricalCollateralEdits()
    {
        var peer=new SqlActQuantityCommand.OtherLine(11,22,33,SqlWriteValue.From(2d),
            SqlWriteValue.From(15d),SqlWriteValue.From(12d),SqlWriteValue.From(null));
        Assert.Equal(peer,peer with {});
        Assert.NotEqual(peer,peer with {HistoricalPrice=SqlWriteValue.From(Math.BitIncrement(15d))});
        Assert.NotEqual(peer,peer with {HistoricalWorkPrice=SqlWriteValue.From(null)});
        Assert.NotEqual(peer,peer with {Formula=SqlWriteValue.From("")});
        Assert.NotEqual(peer,peer with {Formula=SqlWriteValue.From("2")});
    }

    [Fact]
    public void RowHistoricalChangesKeepExactNativeBitsAndClearOnLineDeletion()
    {
        var price = Math.BitIncrement(15d);
        var work = Math.BitIncrement(12d);
        var row = new SqlActQuantityCommand.Row(7, 31, 3,
            SqlWriteValue.From(4.0000001d), SqlWriteValue.From(4.0000001d),
            SqlWriteValue.From(price), SqlWriteValue.From(work),
            "=4.0000001", price, work);
        long Bits(object? value) => BitConverter.DoubleToInt64Bits((double)value!);
        var kept = row.HistoricalChanges(SqlWriteValue.From(5.0000002d)).ToArray();
        Assert.Equal(2, kept.Length);
        Assert.Contains(kept, c => c.Target == row.HistoricalPriceTarget &&
            Bits(c.Expected.Value) == Bits(price) && Bits(c.Desired.Value) == Bits(price));
        Assert.Contains(kept, c => c.Target == row.HistoricalWorkTarget &&
            Bits(c.Expected.Value) == Bits(work) && Bits(c.Desired.Value) == Bits(work));
        var cleared = row.HistoricalChanges(SqlWriteValue.From(null)).ToArray();
        Assert.Equal(2, cleared.Length);
        Assert.All(cleared, c => Assert.Null(c.Desired.Value));
        Assert.Contains(cleared, c => c.Target == row.HistoricalPriceTarget && Bits(c.Expected.Value) == Bits(price));
        Assert.Contains(cleared, c => c.Target == row.HistoricalWorkTarget && Bits(c.Expected.Value) == Bits(work));
        Assert.True(row.SameNative(row with { Quantity = row.Quantity }));
        Assert.False(row.SameNative(row with { HistoricalPrice = Math.BitIncrement(price) }));
        Assert.False(row.SameNative(row with { HistoricalWorkPrice = Math.BitIncrement(work) }));
    }
}
