namespace GmcSmeta.Core.Tests;

public sealed class MaterialsMixedSupplierSourceTests
{
    [Fact]
    public void MixedExplicitAssignmentCreatesOrReusesSupplierInOneOwnedCommand()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        var snapshot = route[route.IndexOf("CaptureMixedMaterialsSupplier(ScopedMaterialsSupplierBasis basis,", StringComparison.Ordinal)..
            route.IndexOf("private async Task AssignScopedMaterialsSupplierAsync()", StringComparison.Ordinal)];
        Assert.Contains("_materialsMode is not (\"kp\" or \"sup\" or \"same\")", snapshot);
        Assert.Contains("HasChildren: false", snapshot);
        Assert.Contains("CompanyId: null", snapshot);
        Assert.Contains("original.MaterialCompanyId is null", snapshot);
        Assert.Contains("MaterialCompanyId: null", snapshot);
        Assert.Contains("!groupBasis.Locked || rows.Any(r => r.IsGroup)", route);
        var selection = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        Assert.Contains("ids.Any(headerBasis.Originals.ContainsKey) && ids.Any(headerBasis.Absent.ContainsKey)", selection);
        Assert.Contains("!remaining.Remove(source.Id)", snapshot);
        Assert.Contains("!ids.Any(basis.Originals.ContainsKey) || !ids.Any(basis.Absent.ContainsKey)", snapshot);
        Assert.Contains("MatchesScopedMaterialsMarkup(source.Id, markup)", snapshot);
        Assert.Contains("native.Sale.Identity.CatalogId.Value", snapshot);
        Assert.Contains("CanReassign(previous, wideMaterials: true)", snapshot);

        var submit = route[route.IndexOf("if (mixed is { } assignment)", StringComparison.Ordinal)..
            route.IndexOf("if (first is not null && dialog.Value", StringComparison.Ordinal)];
        Assert.Contains("if (input.Length == 0) return;", submit);
        Assert.Contains("можно ввести нового", route[route.IndexOf("mixed is { } batch ?", StringComparison.Ordinal)..
            route.IndexOf("first is not null || firstBatch", StringComparison.Ordinal)]);
        Assert.Contains("!SqlSupplierChoice.TryResolveDirectoryName(directory, input, out var choice) &&", submit);
        Assert.Contains("directory.Any(item => string.Equals(item.Name.Trim(), input, StringComparison.OrdinalIgnoreCase))", submit);
        Assert.Contains("var name = choice?.Name ?? input;", submit);
        Assert.Contains("AssignSummaryMixed(nonce, assignment.Existing,", submit);
        Assert.Contains("assignment.Missing, choice, name", submit);
        Assert.Contains("wideMaterials: true", submit);
        Assert.Contains("ReferenceEquals(assignment.Markup, _scopedMaterialsMarkup)", submit);
        Assert.Contains("_materialsRevision == _serverRevision && ReferenceEquals(owner, _scopedCursor)", submit);
        Assert.Contains("ReferenceEquals(basis.Cursor, _scopedMaterialsCursor)", submit);
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", submit);
        Assert.Single(submit.Split("await SubmitMaterialsMenuEditAsync").Skip(1));
    }
}
