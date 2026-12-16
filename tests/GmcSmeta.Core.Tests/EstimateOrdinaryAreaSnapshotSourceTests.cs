namespace GmcSmeta.Core.Tests;

public sealed class EstimateOrdinaryAreaSnapshotSourceTests
{
    [Fact]
    public void NumericOnlyEstimateReusesOwnedComponentAreaProjectionWithoutNoteOrPalette()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedCells.cs"));
        var start = app.IndexOf("if (!noteAdapterEnabled)", StringComparison.Ordinal);
        var end = app.IndexOf("var materialParentIds", start, StringComparison.Ordinal);
        var numericOnly = app[start..end];
        Assert.Contains("componentAreaIds: ordinaryAreaChildren", numericOnly);
        Assert.DoesNotContain("includeEstimateFields:", numericOnly);
        Assert.DoesNotContain("includeCostNote:", numericOnly);
        Assert.Contains("componentAreaIds is not null && expectedEpoch is null", app);
        Assert.Contains("require the displayed unsigned Snapshot", app);
    }

    [Fact]
    public void NumericOnlyEstimateReadsManualAreaInTheSameBoundedSnapshotWithoutNoteFields()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedCells.cs"));
        var start = app.IndexOf("if (!noteAdapterEnabled)", StringComparison.Ordinal);
        var end = app.IndexOf("var materialParentIds", start, StringComparison.Ordinal);
        Assert.Contains("var manualAreaIds = document.Locked ? null", app[start..end]);
        Assert.Contains("!r.IsSub && !r.OutOfKp && r.Id > 0 && !r.IsAreaSummary", app[start..end]);
        Assert.Contains("manualAreaIds: manualAreaIds", app);
        Assert.Contains("projection.Numbers.Count(n => n.Field != SqlPositionNumericField.ManualArea) != requiredNumbers", app);
        var core = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var read = File.ReadAllText(Path.Combine(core, "SqlPlainPositionRead.cs"));
        Assert.Contains("manualAreaIds?.Contains(t.PositionId) == true ? ManualAreaProjectionMask : 0", read);
        Assert.Contains(")<>0 THEN p.area_manual END", read);
        Assert.Contains("includeManualArea && (!schema32Fixture", read);
        var decode = File.ReadAllText(Path.Combine(core, "SqlPositionFeedProjection.cs"));
        Assert.Contains("(mask & SqlPlainPositionRead.ManualAreaProjectionMask) != 0", decode);
        Assert.Contains("reader.IsDBNull(19) ? null : reader.GetDouble(19)", decode);
        Assert.Contains("var ordinal = includeEstimateFields ? 24 : 19;", decode);
    }
}
