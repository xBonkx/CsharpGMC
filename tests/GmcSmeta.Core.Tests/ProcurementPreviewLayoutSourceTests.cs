namespace GmcSmeta.Core.Tests;

public sealed class ProcurementPreviewLayoutSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("ProcurementRequestDialog.cs", "PreviewLine", "var rows = _display.Select")]
    [InlineData("ProcurementMovementDialog.cs", "Line", "Items = _lines.Where")]
    [InlineData("ProcurementShopOrderPreview.cs", "PrintRow", "var rows = _rows.Select")]
    public void DetachedPreviewSupportsCellRangesWithoutNarrowingSavedScope(string file, string row, string scope)
    {
        var source = Source(file);
        Assert.Contains("SelectionUnit = DataGridSelectionUnit.Cell", source);
        Assert.Contains("SelectionMode = DataGridSelectionMode.Extended", source);
        Assert.Contains("ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader", source);
        Assert.Contains("PreviewGridPaste.Install<" + row + ">", source);
        Assert.Contains("GridEditInteraction.TryCommitEditor(_grid)", source);
        Assert.Contains(scope, source);
        Assert.DoesNotContain("_grid.SelectedItems", source);
        Assert.DoesNotContain("_grid.SelectedCells", source);
    }

    [Theory]
    [InlineData("ProcurementOrderDialog.cs")]
    [InlineData("ProcurementRequestDialog.cs")]
    [InlineData("ProcurementMovementDialog.cs")]
    [InlineData("ProcurementShopOrderPreview.cs")]
    public void PreviewActionsUseSharedAdaptiveMetrics(string file)
    {
        var source = Source(file);
        Assert.Contains("new WrapPanel", source);
        Assert.Contains("LayoutDialogActionGap", source);
        Assert.Contains("DynamicFormLayout.Field(", source);
        Assert.Contains("AutomationProperties.SetName(", source);
        Assert.Contains("ProcurementDialogChrome.Buttons(", source);
    }

    [Fact]
    public void ProcurementChromeUsesResourceMetrics()
    {
        var source = Source("ProcurementDialogChrome.cs");
        foreach (var key in new[] { "LayoutFormDialogMargin", "LayoutDialogMargin",
            "LayoutFormGroupSeparatorGap", "LayoutFormFooterGap", "LayoutFieldMinHeight" })
            Assert.Contains(key, source);
        Assert.DoesNotContain("=> new(", source);
    }

    [Fact]
    public void RangePasteChecksAllTargetsBeforeDetachedMutation()
    {
        var source = Source("PreviewGridPaste.cs");
        Assert.Contains("!editableProperties.Contains(propertyName)", source);
        Assert.Contains("column.IsReadOnly", source);
        Assert.Contains("NumberText.MaxNumber", source);
        Assert.Contains("Keyboard.FocusedElement is TextBoxBase", source);
        Assert.Contains("TryPasteInEditingCell(grid)", source);
        Assert.Contains("Distinct<T>(ReferenceEqualityComparer.Instance)", source);
        var plan = source.IndexOf("ClipboardRangePlan.TryCreate<", StringComparison.Ordinal);
        var mutation = source.IndexOf("target.Property.SetValue(", StringComparison.Ordinal);
        Assert.True(plan >= 0 && mutation > plan);
        Assert.Contains("GridSelectionScope.IsCurrentVisibleCell(grid, anchor)", source);
        Assert.Contains("GridSelectionScope.ReplaceResolvedCellsAndCurrent(grid, cells, anchor, SameView)", source);
        Assert.DoesNotContain("SqlServer", source);
    }

    [Fact]
    public void RangePasteReusesOnlyImmutablePropertyMetadataInsideOneValidatedRange()
    {
        var source=Source("PreviewGridPaste.cs");
        var apply=source.IndexOf("internal static bool TryApply<T>",StringComparison.Ordinal);
        var cache=source.IndexOf("var properties = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal)",StringComparison.Ordinal);
        var resolve=source.IndexOf("bool Resolve(ClipboardRangePlan.Cell cell",StringComparison.Ordinal);
        var row=source.IndexOf("grid.Items[cell.Row] is not T item",StringComparison.Ordinal);
        var binding=source.IndexOf("columns[cell.Column] is not DataGridTextColumn column || column.IsReadOnly",StringComparison.Ordinal);
        var allowed=source.IndexOf("!editableProperties.Contains(propertyName)",StringComparison.Ordinal);
        var lookup=source.IndexOf("!properties.TryGetValue(propertyName, out var property)",StringComparison.Ordinal);
        var reflection=source.IndexOf("typeof(T).GetProperty(propertyName)",StringComparison.Ordinal);
        var validate=source.IndexOf("property?.SetMethod is not { IsPublic: true } || property.GetIndexParameters().Length != 0",StringComparison.Ordinal);
        var remember=source.IndexOf("properties.Add(propertyName, property)",StringComparison.Ordinal);
        var input=source.IndexOf("var input = cell.Text;",StringComparison.Ordinal);
        var duplicate=source.IndexOf("!seen.Add(propertyName)",StringComparison.Ordinal);
        var plan=source.IndexOf("ClipboardRangePlan.TryCreate<",StringComparison.Ordinal);
        var current=source.IndexOf("if (!SameView() ||",plan,StringComparison.Ordinal);
        var mutation=source.IndexOf("target.Property.SetValue(",StringComparison.Ordinal);
        Assert.True(apply>=0 && cache>apply && resolve>cache && row>resolve && binding>row && allowed>binding &&
            lookup>allowed && reflection>lookup && validate>reflection && remember>validate && input>remember &&
            duplicate>input && plan>duplicate && current>plan && mutation>current);
        Assert.Single(source.Split("typeof(T).GetProperty(propertyName)", StringSplitOptions.None).Skip(1));
        Assert.Contains("binding.Source is not null",source[binding..lookup]);
        Assert.Contains("binding.Converter is not null",source[binding..lookup]);
        Assert.Contains("NumberText.MaxNumber",source[input..duplicate]);
        Assert.Contains("return false;",source[validate..remember]);
    }

    [Fact]
    public void RangePasteRejectsAliasedTargetsAndNonEditableBindingsBeforeMutation()
    {
        var source = Source("PreviewGridPaste.cs");
        Assert.Contains("binding.Mode is not (BindingMode.Default or BindingMode.TwoWay)", source);
        Assert.Contains("new Dictionary<T, HashSet<string>>(ReferenceEqualityComparer.Instance)", source);
        var alias = source.IndexOf("!seen.Add(propertyName)", StringComparison.Ordinal);
        var plan = source.IndexOf("ClipboardRangePlan.TryCreate<", StringComparison.Ordinal);
        var final = source.IndexOf("!SameView()", plan, StringComparison.Ordinal);
        var mutation = source.IndexOf("target.Property.SetValue(", StringComparison.Ordinal);
        Assert.True(alias >= 0 && plan > alias && final > plan && mutation > final);
        Assert.Contains("return false;", source[alias..plan]);
    }

    [Fact]
    public void RangePasteRefusesBindingsThatWriteOutsideThePreviewRow()
    {
        var source = Source("PreviewGridPaste.cs");
        var gate = source.IndexOf("binding.Source is not null", StringComparison.Ordinal);
        var plan = source.IndexOf("ClipboardRangePlan.TryCreate<", StringComparison.Ordinal);
        var mutation = source.IndexOf("target.Property.SetValue(", StringComparison.Ordinal);
        Assert.True(gate >= 0 && plan > gate && mutation > plan);
        var validation = source[gate..plan];
        Assert.Contains("!string.IsNullOrEmpty(binding.ElementName)", validation);
        Assert.Contains("binding.RelativeSource is not null", validation);
        Assert.Contains("binding.Converter is not null", validation);
        Assert.Contains("!string.IsNullOrEmpty(binding.XPath)", validation);
        Assert.Contains("return false;", validation);
    }

    [Fact]
    public void RangePasteCannotRestoreSelectionIntoASupersedingView()
    {
        var source = Source("PreviewGridPaste.cs");
        var capture = source.IndexOf("var source = grid.ItemsSource;", StringComparison.Ordinal);
        var commit = source.IndexOf("GridEditInteraction.TryCommitEditor(grid)", StringComparison.Ordinal);
        var validate = source.IndexOf("if (!SameView() ||", StringComparison.Ordinal);
        var mutation = source.IndexOf("target.Property.SetValue(", StringComparison.Ordinal);
        var refresh = source.IndexOf("grid.Items.Refresh();", StringComparison.Ordinal);
        var restore = source.IndexOf("GridSelectionScope.ReplaceResolvedCellsAndCurrent(", StringComparison.Ordinal);
        Assert.True(capture >= 0 && commit > capture && validate > commit &&
            mutation > validate && refresh > mutation && restore > refresh);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source)", source);
        Assert.Contains("!GridEditInteraction.HasPendingEdit(grid)", source);
        Assert.DoesNotContain("grid.SelectedCells.Clear()", source);

        var selection = Source("GridSelectionScope.cs");
        var fenced = selection.IndexOf("internal static void ReplaceResolvedCellsAndCurrent", StringComparison.Ordinal);
        Assert.True(fenced >= 0);
        var range = selection[fenced..selection.IndexOf("private sealed class CellReferenceComparer", fenced, StringComparison.Ordinal)];
        Assert.Contains("new CellRestoreFence(grid, isCurrent)", range);
        Assert.Contains("TryReplaceResolvedCellsAndCurrent(grid, cells, current, isCurrent)", range);
        Assert.Contains("if (!fence.IsCurrent) return false;", range);
        Assert.Contains("return ReplaceCells(grid, cells, fence)", range);
        Assert.Contains("RestoreCurrentCell(grid, anchor.Item, anchor.Column)", range);
    }
}
