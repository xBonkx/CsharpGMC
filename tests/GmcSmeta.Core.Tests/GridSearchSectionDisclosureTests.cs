using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridSearchSectionDisclosureTests
{
    [Fact]
    public void SearchRevealsSectionsAndManualFoldsDoNotRewriteNormalView()
    {
        var normal = new HashSet<int> { 1 };
        var search = new GridSearchSectionDisclosure<int>();
        search.UpdateQuery("клапан");
        Assert.Empty(search.CaptureCollapsed(normal));
        Assert.False(search.IsCollapsed(1, true));
        search.Toggle(2, normal);
        Assert.True(search.IsCollapsed(2, false));
        Assert.Equal(new[] { 1 }, normal);
        search.UpdateQuery("клапан");
        Assert.True(search.IsCollapsed(2, false));
        search.UpdateQuery(" ");
        Assert.True(search.IsCollapsed(1, true));
        Assert.False(search.IsCollapsed(2, false));
    }

    [Theory]
    [InlineData("КЛАПАН север")]
    [InlineData("север клапан")]
    [InlineData(" \tклапан\nсевер ")]
    [InlineData("север клапан клапан")]
    public void EquivalentSearchKeepsManualFolds(string equivalent)
    {
        var normal = new HashSet<int> { 1 };
        var search = new GridSearchSectionDisclosure<int>();
        search.UpdateQuery("клапан север");
        search.Toggle(2, normal);

        search.UpdateQuery(equivalent);
        Assert.True(search.IsCollapsed(2, false));
        Assert.False(search.IsCollapsed(1, true));

        search.UpdateQuery("клапан юг");
        Assert.Empty(search.SearchCollapsed);
        search.UpdateQuery(null);
        Assert.True(search.IsCollapsed(1, true));
    }

    [Fact]
    public void ChangedQueryClearsOverridesAndCapturedWorkerStateIsIndependent()
    {
        var normal = new HashSet<string>(StringComparer.Ordinal) { "П1" };
        var search = new GridSearchSectionDisclosure<string>();
        search.UpdateQuery("труба");
        search.Toggle("П2", normal);
        var captured = search.CaptureCollapsed(normal);
        search.UpdateQuery("клапан");
        Assert.Empty(search.CaptureCollapsed(normal));
        Assert.Contains("П2", captured);
        search.Toggle("П3", normal);
        search.ExpandSearchSections();
        Assert.Empty(search.CaptureCollapsed(normal));
        search.UpdateQuery(null);
        Assert.Contains("П1", search.CaptureCollapsed(normal));
    }
}
