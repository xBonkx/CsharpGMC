using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFixtureAdapterManifestTests
{
    [Fact]
    public void ManifestPredicateRequiresEveryExpectedKindDisabledAtExactVersion()
    {
        var sql=SqlWriteProtocolFixtureInstaller.ExactDisabledAdapterManifestPredicate(2);
        Assert.Equal("NOT EXISTS(SELECT DATALENGTH(expected.kind),CONVERT(varbinary(128),expected.kind) FROM (VALUES (@kind0),(@kind1)) expected(kind) " +
            "EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=0)",sql);
        Assert.Throws<ArgumentOutOfRangeException>(()=>
            SqlWriteProtocolFixtureInstaller.ExactDisabledAdapterManifestPredicate(0));
        Assert.Throws<ArgumentOutOfRangeException>(()=>
            SqlWriteProtocolFixtureInstaller.ExactDisabledAdapterManifestPredicate(513));
    }
}
