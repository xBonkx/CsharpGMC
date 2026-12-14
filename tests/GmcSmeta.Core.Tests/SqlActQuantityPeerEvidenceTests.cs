using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActQuantityPeerEvidenceTests
{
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
