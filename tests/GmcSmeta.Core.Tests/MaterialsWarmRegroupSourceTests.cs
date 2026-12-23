namespace GmcSmeta.Core.Tests;

public sealed class MaterialsWarmRegroupSourceTests
{
    [Fact]
    public void OnlySettledRegroupOfExactPublishedImageCanReusePrivateMemberPlacements()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs");
        Assert.Contains("bool regroupPublished = false", route);
        Assert.Contains("regroupPublished && initialFilter is null && gridOpening is null", route);
        Assert.Contains("ReferenceEquals(published, _materialsBuilt) && MaterialsRowsPublished(data)", route);
        Assert.Contains("!_materialsSearchDirty && !_materialsFilterDeferred && !_scopedWritePending", route);
        Assert.Contains("filter == CaptureMaterialsFilter()", route);
        var warm = route.IndexOf("previousCounts: previousCounts, regroupPublished: regroup", StringComparison.Ordinal);
        var guard = route.IndexOf("if (regroup && !SettledRows())", warm, StringComparison.Ordinal);
        var eager = route.IndexOf("previousCounts: previousCounts), token)", guard, StringComparison.Ordinal);
        var publish = route.IndexOf("MaterialsRebuild(preserveRows: true);", eager, StringComparison.Ordinal);
        Assert.True(warm >= 0 && guard > warm && eager > guard && publish > eager);
        Assert.Contains("if (Obsolete()) return;", route[eager..publish]);
        var resolver = AppResourceSource.ReadSource("EstimateView.Materials.Queue.cs");
        Assert.Contains("GridRestoreIdentity.MatchUniqueRows(current, next, Key)", resolver);
        Assert.Contains("!ReferenceEquals(Source, placement.Source)", resolver);
        Assert.Contains("candidate = next[i] = MaterialsPositionRow(", resolver);
    }
}
