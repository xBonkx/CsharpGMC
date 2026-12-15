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
}
