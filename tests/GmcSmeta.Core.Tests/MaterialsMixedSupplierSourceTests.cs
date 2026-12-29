namespace GmcSmeta.Core.Tests;

public sealed class MaterialsMixedSupplierSourceTests
{
    [Fact]
    public void MixedExplicitAssignmentCreatesOrReusesSupplierInOneOwnedCommand()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        var snapshot = route[route.IndexOf("private (SqlProcurementFieldOriginal[] Existing, (SqlMaterialSupplierAbsence Original, long? CatalogId)[] Missing,", StringComparison.Ordinal)..
            route.IndexOf("private (string Name, string Unit)? ScopedMaterialsReassignmentGroup(", StringComparison.Ordinal)];
        Assert.Contains("_materialsMode is not (\"kp\" or \"sup\" or \"same\")", snapshot);
        Assert.Contains("HasChildren: false", snapshot);
        Assert.Contains("var companyMixed = company is > 0 && (grouped || _materialsMode == \"kp\") &&", snapshot);
        Assert.Contains("ScopedMaterialsCompanyFirstBatch(basis, selection, ids)", snapshot);
        Assert.Contains("company is not null && !companyMixed", snapshot);
        Assert.Contains("var markup = companyMixed ? null : _scopedMaterialsMarkup;", snapshot);
        Assert.Contains("!companyMixed && (markup is null || !ReferenceEquals(markup.Cursor, basis.Cursor))", snapshot);
        Assert.Contains("original.MaterialCompanyId == company", snapshot);
        Assert.Contains("absent.MaterialCompanyId == company", snapshot);
        Assert.Contains("companyMixed && absent.CompanyCatalog is { Value: null or long } catalog", snapshot);
        Assert.Contains("MaterialSupplierFacts(basis, previous)", snapshot);
        Assert.Contains("FitsCreationScope(previous.Length, missing.Count, facts is not null, companyMixed)", snapshot);
        Assert.Contains("!groupBasis.Locked || rows.Any(r => r.IsGroup)", route);
        var selection = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        Assert.Contains("ids.Any(headerBasis.Originals.ContainsKey) && ids.Any(headerBasis.Absent.ContainsKey)", selection);
        Assert.Contains("!remaining.Remove(source.Id)", snapshot);
        Assert.Contains("!ids.Any(basis.Originals.ContainsKey) || !ids.Any(basis.Absent.ContainsKey)", snapshot);
        Assert.Contains("MatchesScopedMaterialsMarkup(source.Id, markup)", snapshot);
        Assert.Contains("native.Sale.Identity.CatalogId.Value", snapshot);
        Assert.Contains("CanReassign(previous, wideMaterials: true, allowWork: true)", snapshot);

        var submit = route[route.IndexOf("private SqlWritePreparedCommand? PrepareSupplierNameOffer(",StringComparison.Ordinal)..
            route.IndexOf("private long[]? ScopedInlineMaterialSupplierTargets(",StringComparison.Ordinal)];
        Assert.Contains("basis.Locked || string.IsNullOrWhiteSpace(input) || basis.Directory is not {} directory",submit);
        Assert.Contains("можно ввести нового", route[route.IndexOf("mixed is { } batch ?", StringComparison.Ordinal)..
            route.IndexOf("first is not null || firstBatch", StringComparison.Ordinal)]);
        Assert.Contains("var resolved = SqlSupplierChoice.TryResolveDirectoryName(directory, input, out var choice)",submit);
        Assert.Contains("!resolved && directory.Any(s => string.Equals(s.Name.Trim(), input, StringComparison.OrdinalIgnoreCase))",submit);
        Assert.Contains("AssignSummaryMixed(nonce, m.Existing, m.Missing, choice, choice?.Name ?? input",submit);
        Assert.Contains("wideMaterials: true", submit);
        Assert.Contains("exactFacts: m.Markup is null ? m.Facts : MaterialSupplierFacts(basis, m.Existing)", submit);
        var admit = route[route.IndexOf("if (PrepareSupplierNameOffer(writeNonce",StringComparison.Ordinal)..
            route.IndexOf("else await SubmitScopedMaterialsSelectionAsync",StringComparison.Ordinal)];
        Assert.Contains("m.Markup is null ?",admit);
        Assert.Contains("ScopedMaterialsCompanyFirstBatch(basis,selection,ids) : ReferenceEquals(m.Markup,_scopedMaterialsMarkup)",admit);
        Assert.Contains("GroupsCurrent() &&",admit);
        Assert.Contains("MenuSelectionCurrent()",admit);
        var writer = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db", "SqlMaterialSupplierCreateCommand.SummaryMixed.cs"));
        Assert.Contains("var companyMaterials = wideMaterials && company is > 0;", writer);
        Assert.Contains("company is not null && !companyMaterials", writer);
        Assert.Contains("row.MaterialCompanyId != company", writer);
        Assert.Contains("row.Original.MaterialCompanyId != company", writer);
        Assert.Contains("row.Original.CompanyCatalog is not { } catalog || !catalog.MatchesNative(row.CatalogId)", writer);
        Assert.Contains("RequireOriginal(nonce, target, companyBatch: companyMaterials, allowWork: wideMaterials)", writer);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups(missing, sameGroups, existing)", writer);
        Assert.Contains("_materialsRevision==_serverRevision && ReferenceEquals(owner,_scopedCursor)", admit);
        Assert.Contains("ReferenceEquals(basis.Cursor,_scopedMaterialsCursor)", admit);
        Assert.Contains("await SubmitMaterialsMenuEditAsync(preparedName, ids, \"Поставщик материалов\", \"supplier\", dialog.Value.Trim(), OwnerCurrent)", admit);
        Assert.Single(admit.Split("await SubmitMaterialsMenuEditAsync").Skip(1));
        var queue=AppResourceSource.ReadSource("EstimateView.Materials.PricePreview.cs");
        Assert.Contains("await SubmitScopedCellAsync(prepared, ids, caption, field, input, clearMoney",queue);
        Assert.Contains("? () => Current() && (ownerBeforeAdmission?.Invoke() ?? true) : ownerBeforeAdmission",queue);
    }
}
