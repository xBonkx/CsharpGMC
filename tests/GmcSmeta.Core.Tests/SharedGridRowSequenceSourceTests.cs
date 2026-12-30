namespace GmcSmeta.Core.Tests;

public sealed class SharedGridRowSequenceSourceTests
{
    [Fact]
    public void UnchangedEstimateSkipsSelectionAndViewportCapture()
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        var start = source.IndexOf("internal static bool PublishFull", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = source[start..];
        var noOp = body.IndexOf("GridRowSequence.SameReferences(reusable, next)) return true;", StringComparison.Ordinal);
        var capture = body.IndexOf("GridViewportOffsets.Capture(grid)", StringComparison.Ordinal);
        var map = body.IndexOf("EstimateSelectionRestore.Find(next", StringComparison.Ordinal);
        Assert.True(noOp >= 0 && capture > noOp && map > capture);
        Assert.Contains("grid.Items.Filter is null && !GridEditInteraction.HasLayoutBlockingEdit(grid)", body);
    }

    [Fact]
    public void ExactSmallFullRowCommandScopeDoesNotBuildAnotherSelection()
    {
        var source = AppResourceSource.ReadSource("GridSelectionScope.cs");
        var method = source.IndexOf("internal static bool MatchesRows<T>", StringComparison.Ordinal);
        Assert.True(method >= 0);
        var fallback = source.IndexOf("var current = Rows(grid);", method, StringComparison.Ordinal);
        Assert.True(fallback > method);
        var guarded = source[method..fallback];
        Assert.Contains("if (expected.Count == 0) return !HasSelection(grid);", guarded);
        Assert.Contains("grid.SelectionUnit == DataGridSelectionUnit.FullRow && expected.Count <= 32", guarded);
        Assert.Contains("var selected = grid.SelectedItems;", guarded);
        Assert.Contains("selected.Count != expected.Count", guarded);
        Assert.Contains("!ReferenceEquals(selected[i], row) || !IsCurrentRow(grid, row)", guarded);
        Assert.DoesNotContain("ToArray", guarded);
        Assert.Contains("current.SequenceEqual(expected, ReferenceEqualityComparer.Instance)", source[fallback..]);
    }

    [Fact]
    public void ResolvedFullRowRestoreConsumesOnlyItsOwnReferenceSet()
    {
        var sequence = AppResourceSource.ReadSource("GridRowSequence.cs");
        Assert.Contains("return RemovePresentReferences(current, new HashSet<object>(wanted, ReferenceEqualityComparer.Instance));", sequence);
        var owned = sequence.Split("internal static HashSet<object>? RemovePresentReferences(")[1]
            .Split("internal static bool ContainsIndexedReference")[0];
        Assert.Contains("if (missing.Count == 0) return null;", owned);
        Assert.Contains("if (missing.Remove(row) && missing.Count == 0) return null;", owned);
        Assert.DoesNotContain("new HashSet", owned);
        var scope = AppResourceSource.ReadSource("GridSelectionScope.cs");
        var restore = scope.Split("internal static bool RestoreResolvedRows<T>(")[1]
            .Split("internal static bool RestoreCell(")[0];
        Assert.Contains("selected.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance)", restore);
        Assert.Contains("wanted.Count <= 32 && wanted.All(row => IsCurrentRow(grid, row)) ? null :", restore);
        var consume = restore.IndexOf("GridRowSequence.RemovePresentReferences(grid.Items.Cast<object>(), wanted);", StringComparison.Ordinal);
        var ownership = restore.IndexOf("if (!fence.IsCurrent) return false;", consume, StringComparison.Ordinal);
        var select = restore.IndexOf("grid.SelectedItem = primary;", StringComparison.Ordinal);
        Assert.True(consume >= 0 && ownership > consume && select > ownership);
        Assert.DoesNotContain("MissingCurrentRows(grid, wanted)", restore);
    }

    [Fact]
    public void FullEstimateFallbackRejectsLiveEditorBeforeAnyRebind()
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        var start = source.IndexOf("internal static bool PublishFull", StringComparison.Ordinal);
        var end = source.IndexOf("// Prefer the next surviving row", start, StringComparison.Ordinal);
        var body = source[start..end];
        var guard = body.IndexOf("if (GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;", StringComparison.Ordinal);
        var capture = body.IndexOf("GridViewportOffsets.Capture(grid)", StringComparison.Ordinal);
        var recheck = body.IndexOf("if (generation != version.Value || !ReferenceEquals(grid.ItemsSource, previousSource)", StringComparison.Ordinal);
        var reset = body.IndexOf("reusable.ReplaceSnapshot(next);", StringComparison.Ordinal);
        var rebind = body.IndexOf("grid.ItemsSource = expected;", StringComparison.Ordinal);
        Assert.True(guard >= 0 && capture > guard && recheck > capture && reset > recheck && rebind > reset);
        Assert.Contains("GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;", body[recheck..reset]);
        Assert.Contains("return canRestore();", body[rebind..]);
    }

    [Theory]
    [InlineData("internal static bool TryReplace", "var replacements =")]
    [InlineData("internal static bool TryRemove", "var remove =")]
    public void EstimateDeltaRejectsRealizedEditorBeforeMutation(string method, string nextStep)
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        var start = source.IndexOf(method, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = source[start..];
        var guard = body.IndexOf("GridEditInteraction.HasLayoutBlockingEdit(grid)", StringComparison.Ordinal);
        var mutationPlan = body.IndexOf(nextStep, StringComparison.Ordinal);
        Assert.True(guard >= 0 && mutationPlan > guard);
        Assert.Contains("return false;", body[guard..mutationPlan]);
    }

    [Fact]
    public void InterruptedEstimateDeltaCannotBecomeFullResetOfANewerEditor()
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        Assert.Contains("version.Value == generation && ReferenceEquals(grid.ItemsSource, source)", source);
        Assert.Contains("attempted = true;", source);
        var replace = source[source.LastIndexOf("foreach (var i in changed)", StringComparison.Ordinal)..];
        Assert.Contains("if (!canRestore()) return false;", replace[..replace.IndexOf("existing[i] = next[i]", StringComparison.Ordinal)]);
        var remove = source.Split("for (var i = remove.Count - 1; i >= 0; i--)", StringSplitOptions.None)[1];
        Assert.Contains("if (!canRestore()) return false;", remove[..remove.IndexOf("existing.RemoveAt", StringComparison.Ordinal)]);
        var view = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("!attempted && _deletePreview is not null && EstimateGridRowUpdates.TryRemove", view);
        Assert.Contains("if (!patched && (attempted ||", view);
    }

    [Theory]
    [InlineData("ProcurementPane.Incremental.cs")]
    [InlineData("ProcurementPane.Filtering.cs")]
    [InlineData("ShipmentsPane.xaml.cs")]
    public void AuthoritativeRowIndexUsesSharedUniqueIdentityCheck(string file)
    {
        Assert.Contains("GridRowSequence.UniqueIndices(", AppResourceSource.ReadSource(file));
        Assert.Contains("if (!index.TryAdd(identity(rows[i]), i)) return null;",
            AppResourceSource.ReadSource("GridRowSequence.cs"));
    }
}
