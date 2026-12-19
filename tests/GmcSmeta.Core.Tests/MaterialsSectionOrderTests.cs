using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSectionOrderTests
{
    [Fact]
    public void OneRowMovesWithinItsFrozenSectionWithoutChangingMembership()
    {
        Assert.Equal(new long[] {3,1,2,4}, MaterialsSectionOrder.Plan([1,2,3,4],3,null));
        Assert.Equal(new long[] {1,3,4,2}, MaterialsSectionOrder.Plan([1,2,3,4],2,4));
        Assert.Equal(new long[] {1,3,2,4}, MaterialsSectionOrder.Plan([1,2,3,4],3,1));
    }

    [Fact]
    public void NoopMissingForeignAndDuplicateIdsNeverPrepareAWrite()
    {
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],2,1));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],1,null));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],2,2));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],2,9));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],9,1));
        Assert.Null(MaterialsSectionOrder.Plan([1,1,2],2,null));
        Assert.Null(MaterialsSectionOrder.Plan([1,-2,3],3,null));
    }
    [Fact]
    public void PreviewCannotBecomeNativeOrderOrOverwriteANewerPublication()
    {
        var app = AppResourceSource.AppDirectory();
        var route = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.Order.cs"));
        var publish = route.IndexOf("ApplyMaterialsOrder(preview, requested);", StringComparison.Ordinal);
        var prepare = route.IndexOf("await Task.Run", StringComparison.Ordinal);
        var native = route.IndexOf("SqlPositionOrderOriginal.FromDisplayed(basis.Identity, basis.Estimate, system)", StringComparison.Ordinal);
        var submit = route.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal);
        Assert.True(publish >= 0 && prepare > publish && native > prepare && submit > native);
        Assert.Contains("SequenceEqual(shown)", route);
        Assert.Contains("ownerBeforeAdmission: () => Current()", route);
        Assert.Contains("cellOutcome: Complete", route);
        Assert.Contains("if (outcome != PendingCellOutcome.Rejected", route);
        Assert.Contains("if (!preview.IsDisplayed || !basis.OwnerCurrent()) return;", route);
        Assert.Contains("observedOutcome is PendingCellOutcome.Confirmed or PendingCellOutcome.Uncertain", route);
        Assert.DoesNotContain("_materialsData =", route);
        Assert.DoesNotContain("DragPositions(", route);
        var feed = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedMaterialsFeed.cs"));
        Assert.Contains("published && !orderPreviewDisplayed", feed);
    }
}
