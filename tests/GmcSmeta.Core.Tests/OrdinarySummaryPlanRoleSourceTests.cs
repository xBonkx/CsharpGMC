namespace GmcSmeta.Core.Tests;

public sealed class OrdinarySummaryPlanRoleSourceTests
{
    [Fact]
    public void ConfirmedRootReadbackRetainsOnlyAnExistingOrdinaryMenuRoleOnTheSameGraph()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","EstimateView.AddressedPurchaseCostReadback.cs"));
        int begin=source.IndexOf("private static ScopedFinancialBasis? AdvanceOrdinarySummaryPlanRole(",StringComparison.Ordinal);
        int end=source.IndexOf("private static AddressedCostReadback? PrepareAddressedCostRead(",StringComparison.Ordinal);
        Assert.True(begin>=0 && end>begin);
        var role=source[begin..end];
        foreach(var guard in new[]{"Kind:\"kp\"","CompanyId:null or >0","Locked:false","StageOf:null","BaseContractId:null",
            "AgreementId:null","!ReferenceEquals(original.Graph,oldTab.Original.Graph)",
            "!ReferenceEquals(plan.Cursor,oldTab.Cursor)","original.Identity!=owner","original.FixtureNonce!=oldTab.Original.FixtureNonce",
            "!original.EstimateCells","link.ParentNumber!=owner.Number","link.ParentAnnex!=owner.AnnexNumber","link.BaseAnnex is not null",
            "plan.FinancialRoots is not null","plan.LegalMainSummaryPriceProven","plan.LegalAddendumSummaryPlanProven",
            "!terminal.Cursor.IsCompletedContinuationOf(plan.Cursor)"})
            Assert.Contains(guard,role);
        Assert.Contains("return plan with {Cursor=terminal.Cursor,Original=original with {Graph=terminal.Original.Graph}};",role);
        Assert.DoesNotContain("ReadSummaryPlanBasis(",role);
        Assert.DoesNotContain("new SqlFinancialGraphOriginal",role);
        Assert.Contains("numberedPlan=AdvanceOrdinarySummaryPlanRole(ownPlan,source.Tab,verified.Financial);",source);
        Assert.Contains("if(numberedPlan is null)return Refused(\"numbered_plan_role\");",source);
        Assert.Contains("NumberedPlan=numberedPlan,OrdinarySales=sales",source);
    }
}
