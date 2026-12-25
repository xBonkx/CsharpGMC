using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSectionOrderTests
{
    [Fact]
    public void OneRowMovesWithinItsFrozenSectionWithoutChangingMembership()
    {
        Assert.Equal(new long[] {3,1,2,4}, MaterialsSectionOrder.Plan([1,2,3,4],[3],null));
        Assert.Equal(new long[] {1,3,4,2}, MaterialsSectionOrder.Plan([1,2,3,4],[2],4));
        Assert.Equal(new long[] {1,3,2,4}, MaterialsSectionOrder.Plan([1,2,3,4],[3],1));
    }

    [Fact]
    public void NoopMissingForeignAndDuplicateIdsNeverPrepareAWrite()
    {
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],[2],1));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],[1],null));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],[2],2));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],[2],9));
        Assert.Null(MaterialsSectionOrder.Plan([1,2,3],[9],1));
        Assert.Null(MaterialsSectionOrder.Plan([1,1,2],[2],null));
        Assert.Null(MaterialsSectionOrder.Plan([1,-2,3],[3],null));
    }
    [Fact]
    public void SeveralRowsFollowDocumentOrderAndNeverMoveATargetOutsideTheirSection()
    {
        Assert.Equal(new long[] {1, 3, 5, 2, 4}, MaterialsSectionOrder.Plan([1, 2, 3, 4, 5], [4, 2], 5));
        Assert.Equal(new long[] {2, 4, 1, 3, 5}, MaterialsSectionOrder.Plan([1, 2, 3, 4, 5], [4, 2], null));
        Assert.Equal(new long[] {1, 3, 2, 4, 5}, MaterialsSectionOrder.Plan([1, 2, 3, 4, 5], [4, 2], 3));
        Assert.Null(MaterialsSectionOrder.Plan([1, 2, 3, 4, 5], [2, 4], 4));
        Assert.Null(MaterialsSectionOrder.Plan([1, 2, 3, 4, 5], [2, 6], 5));
        Assert.Null(MaterialsSectionOrder.Plan([1, 2, 3, 4, 5], [2, 2], 5));
        Assert.Null(MaterialsSectionOrder.Plan([1, 2, 3, 4, 5], [2, 3], 1));
    }

    [Fact]
    public void CompleteFamiliesUseCanonicalRootPlacementWithoutSplittingChildren()
    {
        EstimateDragPlan.Position P(long id,long? parent,int order)=>new(id,7,parent,order);
        var section=new[]{P(1,null,0),P(11,1,1),P(12,1,2),P(2,null,3),P(21,2,4),P(3,null,5)};
        Assert.Equal(new long[]{2,21,1,11,12,3},MaterialsSectionOrder.PlanFamilies(section,[3,1],2));
        Assert.Equal(new long[]{2,21,1,11,12,3},MaterialsSectionOrder.PlanFamilies(section,[2],null));
        Assert.Null(MaterialsSectionOrder.PlanFamilies(section,[11],2));
        Assert.Null(MaterialsSectionOrder.PlanFamilies(section,[1],21));
        Assert.Null(MaterialsSectionOrder.PlanFamilies(section,[1],1));
        Assert.Null(MaterialsSectionOrder.PlanFamilies(section,[1,2,3],null));
        Assert.Null(MaterialsSectionOrder.PlanFamilies(section,[1,1],2));
        Assert.Null(MaterialsSectionOrder.PlanFamilies(section.Where(r=>r.Id!=2).ToArray(),[1],3));
        Assert.Null(MaterialsSectionOrder.PlanFamilies(section.Append(P(111,11,6)).ToArray(),[1],3));
        var route=AppResourceSource.ReadSource("EstimateView.Materials.Order.cs");
        Assert.Contains("MatchesStageMaterialsFamilies(data,complete,header,system)",route);
        Assert.Contains("!identity.StageOf.HasValue",route);
        Assert.Contains("expected.Length!=native.Length",route);
        Assert.Contains("!ReferenceEquals(row.Parent,parent)",route);
        Assert.Contains("CaptureTransferExpansion(published,null)",route);
        Assert.Contains("var complete=built.Where",route);
        Assert.Contains("basis.FullSection.Select",route);
        Assert.Contains("nativeRequested.Where(visible.Contains)",route);
        Assert.Contains("Guid.NewGuid(), nativeRequested,stageMaterialFamilies:basis.Families",route);
        Assert.Contains("basis.DisclosureCurrent()",route);
        Assert.DoesNotContain("hasChildren && !row.IsExpanded",route);
        Assert.Contains("preview.Basis.Moving.OrderBy",route);
        Assert.Contains("Where(row=>!row.IsSub).Select(row => row.Num)",route);
        Assert.Contains("stageMaterialFamilies:basis.Families",route);
    }

    [Fact]
    public void LargeSectionUsesTheSameExactNativeScopeWithoutAnExtraUiCap()
    {
        var shown = Enumerable.Range(1, 2500).Select(i => (long)i).ToArray();
        var moving = shown.Where(id => id % 4 == 0).ToArray();
        var expected = moving.Concat(shown.Where(id => id % 4 != 0)).ToArray();
        Assert.Equal(expected, MaterialsSectionOrder.Plan(shown, moving.Reverse().ToArray(), null));
        Assert.Null(MaterialsSectionOrder.Plan(shown, moving.Concat([moving[0]]).ToArray(), null));
        var oversized = Enumerable.Range(1, EstimateDragPlan.MaxPositions + 1).Select(i => (long)i).ToArray();
        Assert.Null(MaterialsSectionOrder.Plan(oversized, [2L], null));
        var route = AppResourceSource.ReadSource("EstimateView.Materials.Order.cs");
        Assert.Contains("MaxMaterialsOrderPreviewRows = EstimateDragPlan.MaxPositions", route);
        Assert.Contains("original.MatchesMaterialsOrder(shown,basis.Families)", route);
        var guard = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "../GmcSmeta.Core/Db/SqlPositionOrderCommand.cs"));
        Assert.Contains("SequenceEqual(shown)", guard);
    }

    [Fact]
    public void GripUsesOneWholeSelectionAndKeepsItAtAdmission()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.Order.cs");
        Assert.Contains("MaterialsSectionOrder.Plan(shown, source.Roots, after)", route);
        Assert.Contains("selection.Any(row => row.SystemId != system)", route);
        Assert.Contains("GridSelectionScope.RestoreResolvedCells", route);
        Assert.Contains("ownerBeforeAdmission: () => Current() && SelectionCurrent()", route);
    }

    [Fact]
    public void PhysicalStageReusesTheExistingMaterialsOrderAndRejectsCrossSectionTransfer()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.Order.cs");
        Assert.Contains("SqlPositionOrderOriginal.SupportsMaterialsOrderOwner(identity)", route);
        Assert.Contains("StageHasTarget: false, LegalHasActs: false, Locked.Value: false", route);
        Assert.Contains("stage.LegalOwner == identity", route);
        Assert.Contains("original.MatchesMaterialsOrder(shown,basis.Families)", route);
        Assert.Contains("SqlPositionOrderCommand.CreateOwnedSchema32", route);
        var drag = AppResourceSource.ReadSource("EstimateView.Materials.DragDrop.cs");
        Assert.Contains("if (_doc.IsStage && (source.SourceSystems.Count != 1 || !source.SourceSystems.Contains(system))) return false;", drag);
        Assert.Contains("sameSystem ? source.Order?.DragCurrent() != true : source.Scoped?.Current() != true", drag);
        var legacy=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerDatabase.DragDrop.cs");
        Assert.Contains("Внутри КП этапа перетаскивание пока запрещено",legacy);
        var owner=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlSectionOrderCommand.cs");
        Assert.Contains("src.system_id<>sy.stage_sys_src",owner);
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
        Assert.Contains("original.MatchesMaterialsOrder(shown,basis.Families)", route);
        Assert.Contains("ownerBeforeAdmission: () => Current()", route);
        Assert.Contains("cellOutcome: Complete", route);
        Assert.Contains("if (outcome != PendingCellOutcome.Rejected", route);
        Assert.Contains("if (!preview.IsDisplayed || !basis.OwnerCurrent() || !basis.DisclosureCurrent()) return;", route);
        Assert.Contains("ownerBeforeAdmission: () => Current() && SelectionCurrent() && basis.DisclosureCurrent()", route);
        Assert.Contains("observedOutcome is PendingCellOutcome.Confirmed or PendingCellOutcome.Uncertain", route);
        Assert.DoesNotContain("_materialsData =", route);
        Assert.DoesNotContain("DragPositions(", route);
        var feed = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedMaterialsFeed.cs"));
        Assert.Contains("published && !orderPreviewDisplayed", feed);
    }
}
