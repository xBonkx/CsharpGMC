using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class LegacyStorageBoundaryTests
{
    [Fact]
    public void SharedRuntimeTypesDoNotExposeHistoricalCrud()
    {
        Assert.Null(typeof(Catalog).GetMethod("Unit"));
        Assert.Null(typeof(Catalog).GetMethod("ItemId"));
        Assert.Null(typeof(ChangeLog).GetMethod("Log"));
        Assert.Null(typeof(Trash).GetMethod("KeepObject"));
        Assert.Null(typeof(Trash).GetMethod("KeepContract"));
        Assert.Null(typeof(Area).GetMethod("RefreshSummary"));
        Assert.Null(typeof(Area).GetMethod("SyncActSmr"));
        var isSummary = Assert.Single(typeof(Area).GetMethods().Where(m => m.Name == "IsSummary"));
        Assert.Equal(typeof(string), Assert.Single(isSummary.GetParameters()).ParameterType);
    }

    [Fact]
    public void HistoricalCrudTypesAreNotPublic()
    {
        Assert.False(typeof(LegacyCatalog).IsPublic);
        Assert.False(typeof(LegacyChangeLog).IsPublic);
        Assert.False(typeof(LegacyTrash).IsPublic);
        Assert.False(typeof(LegacyArea).IsPublic);
        var runtime = typeof(Documents).Assembly;
        Assert.DoesNotContain(runtime.GetReferencedAssemblies(), a => a.Name == "Microsoft.Data.Sqlite");
        Assert.Null(typeof(Documents).GetMethod("CreateObject"));
        Assert.Null(typeof(Documents).GetMethod("AddPosition"));
        foreach (var type in new[] { typeof(LegacyCatalog), typeof(LegacyChangeLog), typeof(LegacyTrash), typeof(LegacyArea), typeof(LegacyDocuments), typeof(PositionEditor), typeof(GmcSmeta.Core.Db.RowWriter) })
            Assert.NotEqual(runtime, type.Assembly);
    }
}
