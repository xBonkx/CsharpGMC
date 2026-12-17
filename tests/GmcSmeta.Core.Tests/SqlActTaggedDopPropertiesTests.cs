using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActTaggedDopPropertiesTests
{
    private static readonly SqlServerKsContractScope.Document Main = new(7, 42, "main", "1", "Main", null, "", 20m, "");
    private static readonly SqlServerKsContractScope.Document Dop = new(8, 42, "dop", "2", "Annex", 7, "special", 20m, "");

    [Fact]
    public void TaggedAnnexRequiresTheExactLocalUntaggedParent()
    {
        Assert.True(Admits(Main,Dop));
        Assert.True(Admits(Dop,Main));
        Assert.False(Admits(Dop));
        Assert.False(Admits(Main with { ObjectId=43 },Dop));
        Assert.False(Admits(Main with { Id=9 },Dop));
        Assert.False(Admits(Main with { Form="other" },Dop));
        Assert.False(Admits(Main,Dop with { Form="Special" }));
        Assert.False(Admits(Main,Dop,Dop with { Id=9 }));
    }

    [Fact]
    public void TaggedStandaloneMainRetainsItsExistingShape()
    {
        var tagged = Main with { Form="special" };
        Assert.True(SqlActPropertiesCommand.MatchesOrdinaryTaggedDocuments([tagged],42,7,"main",null,"special"));
        Assert.False(SqlActPropertiesCommand.MatchesOrdinaryTaggedDocuments([tagged,Dop],42,7,"main",null,"special"));
    }

    private static bool Admits(params SqlServerKsContractScope.Document[] docs) =>
        SqlActPropertiesCommand.MatchesOrdinaryTaggedDocuments(docs,42,8,"dop",7,"special");
}
