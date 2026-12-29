using System.Xml.Linq;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

/// <summary>Source-level guard for SUM-VIS-01. Does not replace WPF runtime acceptance.</summary>
public sealed class SummaryViewSourceTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Local = "clr-namespace:GmcSmeta.App";

    private static XElement Panel()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return XDocument.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateSummaryPanel.xaml")).Root!;
    }

    [Fact]
    public void SummaryCacheReopenSettlesEditorBeforeReadbackWithoutReplayingWrites()
    {
        var summary = SummarySource("EstimateView.CostSummary.cs");
        var end=summary.IndexOf("try { EndSummaryCellEdit(sender,e,endingEditor,exactOrigin); }",StringComparison.Ordinal);
        var finishAfter=summary.IndexOf("GridEditInteraction.FinishRowAfterCellEdit(grid,e,DispatcherPriority.Loaded,",StringComparison.Ordinal);
        Assert.True(end>=0 && finishAfter>end);
        Assert.Contains("visit==_summaryFeedVisit && ReferenceEquals(source,grid.ItemsSource)",summary[end..finishAfter]);
        Assert.Contains("visit==_summaryFeedVisit && ReferenceEquals(grid,SummaryGrid)",summary[finishAfter..]);
        var interaction = SummarySource("GridEditInteraction.cs");
        var finish = interaction[interaction.IndexOf("internal static void FinishRowAfterCellEdit(", StringComparison.Ordinal)..
            interaction.IndexOf("internal static bool FinishIdleRowEdit(", StringComparison.Ordinal)];
        Assert.Contains("if (Current() && !e.Cancel)", finish);
        Assert.Contains("var ending=EndingNativeEditor(grid,e)", finish);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.Items, items)", finish);
        Assert.Contains("current is null || ending is not null && ReferenceEquals(ending,AcceptedCurrentEditor(grid))", finish);
        Assert.Contains("items is System.ComponentModel.IEditableCollectionView view && ReferenceEquals(view.CurrentEditItem,row)", finish);
        Assert.Contains("!HasPendingEdit(grid)))FinishIdleRowEdit(grid,Current);", finish);
        Assert.Contains("RetireSettledNativeEditors(grid,Current)", finish);
        var idle = interaction[interaction.IndexOf("internal static bool FinishIdleRowEdit(", StringComparison.Ordinal)..
            interaction.IndexOf("internal static bool IsEditorInput(", StringComparison.Ordinal)];
        Assert.Contains("if(!FinishAcceptedCurrentEditor(grid,ownerCurrent))return false;", idle);
        Assert.Contains("EditingCellContent(grid) is not null || HasUnacceptedTrackedEditor(grid)", idle);
        Assert.Contains("!SameContext() || !editView.IsEditingItem || editView.IsAddingNew", idle);
        Assert.Contains("!ReferenceEquals(editView.CurrentEditItem, owner)", idle);
        Assert.Contains("!grid.CommitEdit(DataGridEditingUnit.Row,true) || !SameContext() || HasPendingEdit(grid)", idle);
        var accepted = interaction[interaction.IndexOf("private static bool FinishAcceptedCurrentEditor(", StringComparison.Ordinal)..
            interaction.IndexOf("private static bool HasTrackedEditingCell(", StringComparison.Ordinal)];
        Assert.Contains("AcceptedCurrentEditor(grid) is not {} ticket || ownerCurrent?.Invoke()==false", accepted);
        Assert.Contains("ReferenceEquals(ticket.Source,grid.ItemsSource)", accepted);
        Assert.Contains("ReferenceEquals(ticket.Item,grid.CurrentCell.Item) && ReferenceEquals(ticket.Column,grid.CurrentCell.Column)", accepted);
        Assert.Contains("SameCell() && ReferenceEquals(AcceptedCurrentEditor(grid),ticket)", accepted);
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Cell,true) && SameCell() && EditingCellContent(grid) is null", accepted);
        var recovery = SummarySource("EstimateView.CostSummary.CacheRecovery.cs");
        Assert.Contains("return GridEditInteraction.FinishIdleRowEdit(grid);", recovery);
        Assert.Contains("CacheReadOrWriteInProgress || NestedCacheAsyncInProgress || IsEnabled", recovery);
        Assert.Contains("GridEditInteraction.EditingCellContent(grid)", recovery);
        Assert.Contains("editor.Text", recovery);
        Assert.Contains("_cellRecovery.RecordFailure(attempt, true", recovery);
        Assert.DoesNotContain("QueueSummary", recovery);
        Assert.DoesNotContain("SqlServer", recovery);
        var main = SummarySource("MainWindow.xaml.cs");
        Assert.True(main.IndexOf("cached.TryFinishSummaryEditorForCache()", StringComparison.Ordinal) <
            main.IndexOf("WorkspaceNavigationPolicy.CanReplaceCachedEstimate", StringComparison.Ordinal));
        Assert.Contains("cached.ScheduleCellRecoveryReport();", main);

        // Owned Summary row objects may be reused by an in-place presentation patch.
        var edit = summary[summary.IndexOf("private bool ScopedSummaryInlineCurrent", StringComparison.Ordinal)..
            summary.IndexOf("private static string? SummaryInlineText", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(edit.Row, row)", edit);
        Assert.Contains("ReferenceEquals(edit.Column, column)", edit);
        Assert.Contains("edit.Selector == SummaryEditSelector.Capture(row)", edit);
        Assert.Contains("edit.MemberIds.AsSpan().SequenceEqual(row.MemberIds)", edit);
        Assert.Contains("edit.OriginalText == SummaryInlineText", edit);
        Assert.Contains("ReferenceEquals(edit.Cursor, _scopedSummaryCursor)", edit);
        Assert.Contains("ReferenceEquals(edit.Owner, _scopedCursor)", edit);
        Assert.Contains("ReferenceEquals(edit.Observed, _summaryFeedObserved)", edit);
        Assert.Contains("edit.Nonce == _scopedReadNonce", edit);
        Assert.Contains("edit.Connection == _sqlConnectionString", edit);
        Assert.Contains("edit.Contract == _contractId", edit);
        Assert.Contains("edit.Visit == _summaryFeedVisit", edit);
        Assert.Contains("edit.LoadVersion == _summaryLoadVersion", edit);
        var begin = summary[summary.IndexOf("internal void SummaryGrid_BeginningEdit", StringComparison.Ordinal)..
            summary.IndexOf("internal void SummaryGrid_PreparingCellForEdit", StringComparison.Ordinal)];
        Assert.Contains("!observed.IsCompletedContinuationOf(cursor)", begin);
        Assert.Contains("row.MemberIds.ToArray()", begin);
        var ending = summary[summary.IndexOf("internal void SummaryGrid_CellEditEnding", StringComparison.Ordinal)..
            summary.IndexOf("private sealed record SummaryWriteReceipt", StringComparison.Ordinal)];
        var guard = ending.IndexOf("if (originalEdit is not null || _scopedReadNonce is not null)", StringComparison.Ordinal);
        var verify = ending.IndexOf("!ScopedSummaryInlineCurrent(originalEdit, row, e.Column)", StringComparison.Ordinal);
        var prepare = ending.IndexOf("PrepareScopedSummaryNumeric(row,column,text)", StringComparison.Ordinal);
        var submit = ending.IndexOf("SubmitScopedCellAsync(prepared, ids", StringComparison.Ordinal);
        var legacy = ending.IndexOf("SummaryCommitAsync(column, ids, text", StringComparison.Ordinal);
        Assert.True(guard >= 0 && verify > guard && prepare > verify && submit > prepare && legacy > submit);
        Assert.Contains("e.Cancel = true;", ending[verify..prepare]);
        Assert.Contains("CostEditorUnchanged(originalEdit?.NativeLiteral,SummaryInlineText(row,column),text)", ending);
        var unchanged=SummarySource("EstimateView.PricePreview.cs");
        Assert.Contains("literal is null ? input==displayed : literal.Length==0 ? string.IsNullOrWhiteSpace(input)",unchanged);
        Assert.Contains("NumberText.FormulaText(literal) is {} formula && NumberText.Parse(literal) is not null",unchanged);
        Assert.Contains("NumberText.Parse(input) is not null && string.Equals(formula,NumberText.FormulaText(input),StringComparison.Ordinal)",unchanged);
        Assert.Contains(": NumberText.SamePlainLiteral(literal,input)",unchanged);
    }

    [Fact]
    public void OwnedSummaryInlineRechecksTheFrozenPublicationBeforeFifoAdmission()
    {
        var summary = SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("ownerBeforeAdmission: () => ScopedSummaryInlineAdmissionCurrent(edit)", summary);
        Assert.Contains("ownerBeforeAdmission: ownerBeforeAdmission", SummarySource("EstimateView.ScopedCells.cs"));
        var check = summary[summary.IndexOf("private bool ScopedSummaryInlineAdmissionCurrent", StringComparison.Ordinal)..
            summary.IndexOf("private static string? SummaryInlineText", StringComparison.Ordinal)];
        Assert.Contains("ScopedSummaryInlinePublicationCurrent(edit, edit.Row, edit.Column)", check);
        Assert.Contains("SummaryRowMounted(edit.Row)", check);
        Assert.Contains("ReferenceEquals(edit.NumericOriginals, _scopedSummaryNumbers)", check);
        Assert.Contains("ReferenceEquals(edit.Articles, _scopedSummaryArticles)", check);
        Assert.Contains("ReferenceEquals(edit.Data, _costSummaryData)", check);
        Assert.DoesNotContain("SummarySnapshotReady", check); // Handoff itself sets the pending flag.
    }

    [Fact]
    public void OwnedSummaryNameRequiresTheSameDirectNativeProofAndPinsItsOwnField()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        var panel = SummarySource("EstimateSummaryPanel.xaml");
        Assert.Contains("SortMemberPath=\"name\"", panel);
        Assert.Contains("case \"name\":", source);
        Assert.Contains("if (text.Trim().Length == 0)", source);
        Assert.Contains("column is \"name\" or \"unit\"", source);
        Assert.Contains("edit.IdentityTextField == ScopedSummaryIdentityTextField(SummaryColumnKey(column))", source);
        Assert.Contains("original.WithProjectedIdentityText(field)", source);
        Assert.Contains("PrepareScopedSummaryIdentityText(originalEdit, text)", source);
        Assert.Contains("_ = SubmitScopedCellAsync(prepared, ids, row.Name, field, text,", source);
    }

    [Fact]
    public void OwnedSummaryIdentityTextUsesFrozenNativeValuesOnlyForAnUncataloguedSingleton()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        var proofStart = source.IndexOf("private SqlNoteWriteBaseline? ScopedSummaryIdentityTextOriginal(", StringComparison.Ordinal);
        Assert.True(proofStart >= 0);
        var prepare = source.IndexOf("private SqlWritePreparedCommand PrepareScopedSummaryIdentityText(", proofStart, StringComparison.Ordinal);
        Assert.True(prepare > proofStart);
        var proof = source[proofStart..prepare];
        Assert.Contains("_summaryMode != \"kp\"", proof);
        Assert.Contains("row.MemberIds.Length != 1 || row.MemberIds[0] != row.PositionId", proof);
        Assert.Contains("_estimate is not { Locked: false }", proof);
        Assert.Contains("SqlSchema32NoteCommand.CommandKind", proof);
        Assert.Contains("identity.CatalogId.Value is null", proof);
        Assert.Contains("!identity.ComponentNumeric", proof);
        Assert.Contains("identity.Unit.Value as string ?? \"\", row.Unit", proof);
        Assert.Contains("identity.Name.Value as string ?? \"\", row.Name", proof);
        Assert.Contains("ReferenceEquals(edit.IdentityTextOriginal, ScopedSummaryIdentityTextOriginal(row))", source);
        Assert.Contains("identityTextField is not null && identityTextOriginal is null", source);
        var ending = source[source.IndexOf("internal void SummaryGrid_CellEditEnding", StringComparison.Ordinal)..
            source.IndexOf("private sealed record SummaryWriteReceipt", StringComparison.Ordinal)];
        var markup = ending.IndexOf("if (column == \"markup\")", ending.IndexOf("try", StringComparison.Ordinal), StringComparison.Ordinal);
        var prepareIdentity = ending.IndexOf("PrepareScopedSummaryIdentityText(originalEdit, text)", StringComparison.Ordinal);
        var field = ending.IndexOf("originalEdit?.IdentityTextField ?? ScopedSummaryNumericField(column)!", StringComparison.Ordinal);
        var exact = ending.IndexOf("if (originalEdit?.IdentityTextField is not null)", field, StringComparison.Ordinal);
        var submit = ending.IndexOf("_ = SubmitScopedCellAsync(prepared, ids, row.Name, field, text,", exact, StringComparison.Ordinal);
        Assert.True(markup >= 0 && markup < prepareIdentity && prepareIdentity < field && field < exact && exact < submit);
        Assert.Contains("if (originalEdit is not { } edit || !ScopedSummaryInlineAdmissionCurrent(edit))", ending);
        Assert.Contains(": SubmitFinancialSummaryMarkupInputAsync(edit, text);", ending[markup..prepareIdentity]);
        Assert.Contains("return;", ending[markup..prepareIdentity]);
        Assert.Contains("ownerBeforeAdmission: () => ScopedSummaryInlineAdmissionCurrent(edit)", ending[submit..]);
        Assert.Contains("originalEdit is { IdentityTextField: not null }", ending[markup..prepareIdentity]);
    }

    [Fact]
    public void SummaryHeadersHaveAtMostTwoExplicitLinesAndNumericDisplayHasNoTooltip()
    {
        var panel = Panel();
        var grid = panel.Descendants(Wpf + "DataGrid").Single(e => (string?)e.Attribute(Xaml + "Name") == "SummaryGrid");
        var headers = grid.Descendants().Where(e => e.Name.LocalName.EndsWith("Column.Header"))
            .Select(e => Assert.Single(e.Elements(Wpf + "TextBlock"))).ToArray();
        Assert.Equal(20, headers.Length);
        Assert.All(headers, header =>
        {
            Assert.Equal("NoWrap", (string?)header.Attribute("TextWrapping"));
            Assert.InRange(((string)header.Attribute("Text")!).Split('\n').Length, 1, 2);
        });
        foreach (var key in new[] { "SummaryMoney", "SummaryQuantity" })
        {
            var style = grid.Descendants(Wpf + "Style").Single(e => (string?)e.Attribute(Xaml + "Key") == key);
            Assert.Contains(style.Elements(Wpf + "Setter"), e =>
                (string?)e.Attribute("Property") == "ToolTipService.IsEnabled" && (string?)e.Attribute("Value") == "False");
        }
        Assert.DoesNotContain(grid.Descendants(Wpf + "TextBlock"), e =>
            ((string?)e.Attribute("ToolTip"))?.EndsWith("Tip}", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void EmbeddedSummaryHasOnlyTheActiveRouteAndPixelSafeAnchor()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Cells.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var logic = File.ReadAllText(Path.Combine(app, "EstimateView.CostSummary.cs"));
        Assert.Contains("GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey)", logic);
        Assert.Contains("state.Restore(grid, CostViewportKey, () => IsCurrent() && !HasGridEdit(grid))", logic);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source)", logic);
        var viewport = File.ReadAllText(Path.Combine(app, "GridViewportOffsets.cs"));
        Assert.Contains("VirtualizingPanel.GetScrollUnit(grid) != ScrollUnit.Pixel", viewport);
        Assert.Contains("ReferenceEquals(row.Item, anchor.Item)", viewport);
        Assert.Contains("ReferenceEquals(source, grid.ItemsSource)", viewport);
        Assert.Contains("SummaryViewportAnchor.Offset(scroll.VerticalOffset, y, anchor.Y, scroll.ScrollableHeight)", viewport);
        Assert.DoesNotContain("new CostSummaryWindow(", File.ReadAllText(Path.Combine(app, "EstimateView.Cells.cs")));
        Assert.Contains("ContractCostsPanel.Visibility = Visibility.Collapsed", File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs")));
    }

    [Fact]
    public void MissingOptionsRefreshOnlyCaptionWhenFilterIsOff()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("if (_summaryMissingOn) SummaryRefreshExplicitView(forceRebind: !HasGridEdit(SummaryGrid));", source);
        Assert.Contains("SummaryUpdateMissingCounts(_summaryMissingChecked.Aggregate(", source);
        Assert.Contains("if (_summaryMissingOn == enabled) return;", source);
        Assert.Contains("if ((_summaryMode == key && !_summarySearchDirty) || !SummaryViewChangeAllowed()) return;", source);
        Assert.Contains("if (_summarySelectedSystems.SetEquals(selected)) return true;", source);
        Assert.Contains("_summarySort = key;", source);
        Assert.Contains("ReferenceEquals(_summaryMissingItems, menuItems)", source);
    }

    [Fact]
    public void ExplicitSummarySortRebindsOnceAndAllowsTheBackgroundQueue()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        var helper = source.IndexOf("private bool SummaryViewChangeAllowed()", StringComparison.Ordinal);
        var sort = source.IndexOf("internal void SummarySort_Click", StringComparison.Ordinal);
        var reset = source.IndexOf("internal void SummaryResetView_Click", StringComparison.Ordinal);
        Assert.True(helper >= 0 && sort > helper && reset > sort);
        Assert.Contains("if (HasGridEdit(SummaryGrid))", source[helper..sort]);
        Assert.Contains("_summaryLoading || _summaryBusy || _costSummaryData is null", source[helper..sort]);
        Assert.DoesNotContain("_summaryCellWorkerActive", source[helper..sort]);
        Assert.Contains("if (!SummaryViewChangeAllowed() || sender is not Button button) return;", source[sort..reset]);
        Assert.Contains("if (!SummaryViewChangeAllowed()) return;", source[sort..reset]);
        Assert.Contains("SummaryRefreshExplicitView();", source[sort..reset]);
        Assert.Contains("if (!SummaryViewChangeAllowed()) return;", source[reset..]);
        Assert.Contains("private void SummaryRebuild(bool forceRebind = false, Func<bool, bool>? continuePublication = null)", source);
        Assert.Contains("SummaryReplaceRows(built, forceRebind, continuePublication, directRows:", source);
        Assert.Contains("if (source is not null && !forceRebind)", source);
        Assert.Contains("var firstBind = source is null;", source);
    }

    [Fact]
    public void SummaryRefreshDoesNotPromoteStaleCurrentCellToAStableKey()
    {
        var host=SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey)",host);
        var source = SummarySource("GridViewportOffsets.cs");
        var captureAt = source.IndexOf("internal static KeyedView Capture(", StringComparison.Ordinal);
        Assert.True(captureAt >= 0);
        var end = source.IndexOf("return new(selected.Where", captureAt, StringComparison.Ordinal);
        Assert.True(end > captureAt);
        var capture = source[captureAt..end];
        var guard = capture.IndexOf("GridSelectionScope.IsCurrentVisibleCell(grid, current)", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        var key = capture.IndexOf("var currentKey", StringComparison.Ordinal);
        Assert.True(key >= 0 && key <= guard);
    }

    [Fact]
    public void RetiredComplexEditorKeepsExactUnsubmittedInputAndOriginalGroupMembership()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        // Preserve the actual owner's row/column and frozen IDs, not the
        // new set of visible members or their potentially renamed title.
        var capture=source[source.IndexOf("private ScopedSummaryInlineEdit? CaptureSummaryEdit",StringComparison.Ordinal)..
            source.IndexOf("internal void SummaryGrid_PreparingCellForEdit",StringComparison.Ordinal)];
        Assert.Contains("row.MemberIds.ToArray()",capture);
        Assert.Contains("IsComplexGroup = row.IsMerged || row.IsSystemHeader",capture);
        Assert.Contains("RecoveryLabel = row.Name",capture);
        var recovery=source[source.IndexOf("private bool PreserveRetiredSummaryGroupDraft",StringComparison.Ordinal)..
            source.IndexOf("private bool ScopedSummaryInlineCurrent",StringComparison.Ordinal)];
        Assert.Contains("!edit.IsComplexGroup || !ReferenceEquals(edit.Row, row) || !ReferenceEquals(edit.Column, column)",recovery);
        Assert.Contains("CostEditorUnchanged(edit.NativeLiteral,edit.OriginalText,input)",recovery);
        Assert.Contains("if (!force && SummaryGroupEditorCurrent(edit)) return false;",recovery);
        Assert.Contains("PreserveComplexCostDraft(edit.MemberIds, edit.Field, input, edit.RecoveryLabel, edit.RecoveredDraft",recovery);
        var owner=source[source.IndexOf("private bool SummaryGroupEditorCurrent",StringComparison.Ordinal)..
            source.IndexOf("private bool PreserveRetiredSummaryGroupDraft",StringComparison.Ordinal)];
        Assert.Contains("ScopedSummaryInlinePublicationCurrent(edit, edit.Row, edit.Column) && ReferenceEquals(edit.Data, _costSummaryData)",owner);
        Assert.Contains("ReferenceEquals(edit.NumericOriginals, _scopedSummaryNumbers) && edit.Unfiltered == ScopedSummaryUnfiltered",owner);
        var common=SummarySource("EstimateView.ComplexCostRecovery.cs");
        Assert.Contains("string.Equals(recovered, input, StringComparison.Ordinal)", common);
        Assert.Contains("_cellRecovery.Begin(ids, field, input, label)",common);
        Assert.Contains("_cellRecovery.RecordFailure(attempt, false, reason)",common);
        Assert.Contains("ScheduleCellRecoveryReport();",common);
        Assert.DoesNotContain("SubmitScoped",recovery);
        Assert.DoesNotContain("row.MemberIds",recovery);
        var ending=source[source.IndexOf("internal void SummaryGrid_CellEditEnding",StringComparison.Ordinal)..];
        var stale=ending.IndexOf("!ScopedSummaryInlineCurrent(originalEdit, row, e.Column)",StringComparison.Ordinal);
        var preserve=ending.IndexOf("PreserveRetiredSummaryGroupDraft(originalEdit,row,e.Column,editor.Text)",StringComparison.Ordinal);
        var ready=ending.IndexOf("!SummarySnapshotReady && !SummaryBurstScalarReady(row,column)",StringComparison.Ordinal);
        Assert.True(stale>=0 && preserve>stale && ready>preserve);
        var resolve=ending[ending.IndexOf("bool ResolveUnsubmittedSummaryGroup()",StringComparison.Ordinal)..
            ending.IndexOf("void RefuseUnsubmittedSummaryInput()",StringComparison.Ordinal)];
        Assert.Contains("if(originalEdit is not {} draft || draft.HandedOffInput is not null)return false;",resolve);
        Assert.Contains("var raw=editor.Text;",resolve);
        Assert.Contains("PreserveRetiredSummaryGroupDraft(draft,row,e.Column,raw)",resolve);
        Assert.Contains("ClearEdit(draft);ResolvedNativeEditor(raw);",resolve);
        Assert.Contains("!ReferenceEquals(draft,exactOrigin) || !draft.IsComplexGroup",resolve);
        Assert.Contains("!ReferenceEquals(terminal.Document,_estimate) || !ReferenceEquals(terminal.Cursor,draft.Owner)",resolve);
        Assert.Contains("PreserveComplexCostDraft(draft.MemberIds,column==\"markup\"?\"markup\":field,raw,draft.RecoveryLabel,draft.RecoveredDraft,",resolve);
        Assert.DoesNotContain("SubmitScoped",resolve);
        Assert.DoesNotContain("row.MemberIds",resolve);
        Assert.Contains("e.Cancel=!ResolveUnsubmittedSummaryGroup()",ending);
        Assert.Contains("if(ResolveUnsubmittedSummaryGroup())return;",ending);
        var retired=source[source.IndexOf("private bool FinishRetiredSummaryEditor(",StringComparison.Ordinal)..
            source.IndexOf("private bool SummaryGroupEditorCurrent(",StringComparison.Ordinal)];
        Assert.Contains("if(edit.HandedOffInput is {} handed && handed==input)return true;",retired);
        Assert.Contains("edit.Contract!=_contractId || edit.Nonce!=_scopedReadNonce || edit.Connection!=_sqlConnectionString",retired);
        Assert.Contains("if(!PreserveComplexCostDraft(edit.MemberIds,edit.Field,input,edit.RecoveryLabel,edit.RecoveredDraft,",retired);
        Assert.DoesNotContain("SubmitScoped",retired);
        var cancel=source[source.IndexOf("private void CancelSummaryRead()",StringComparison.Ordinal)..
            source.IndexOf("private void InvalidateCostSummary()",StringComparison.Ordinal)];
        Assert.Contains("_summaryDeferredRows = null;",cancel);
    }

    [Fact]
    public void SummaryStructuralRefreshClearsOldIndicesAndRestoresActualRowsAfterLayout()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        var start = source.IndexOf("private void SummaryReplaceRows(", StringComparison.Ordinal);
        var end = source.IndexOf("private static void MergeInto(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var replace = source[start..end];
        Assert.Contains("var patch = SummaryRowSequence.PreparePatch(source, built);", replace);
        Assert.Contains("if (patch.Structural && !editing) state ??= CaptureSummaryView(grid);", replace);
        Assert.Contains("if (!HasGridEdit(grid)) return true;", replace);
        Assert.Contains("if (!orderOnly) _summaryDeferredRows = built;", replace);
        Assert.Contains("var presentationOk=orderOnly || patch.ApplyPresentation(ContinuePresentation,patch.Structural?null:Changed);",replace);
        Assert.Contains("if(!presentationOk)return;",replace);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, expectedSource);", replace);
        var clear = replace.IndexOf("if (!ClearBeforeStructure() || !patch.ApplyStructure", StringComparison.Ordinal);
        var patch = replace.IndexOf("patch.ApplyStructure(source, ContinueStructure)", StringComparison.Ordinal);
        var dispatch = replace.IndexOf("grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded", StringComparison.Ordinal);
        var restore = replace.IndexOf("state.Restore(grid, CostViewportKey,", StringComparison.Ordinal);
        Assert.True(clear >= 0 && patch > clear && dispatch > patch && restore > dispatch);
        var common = SummarySource("GridViewportOffsets.cs");
        var candidates = common.IndexOf("GridRestoreIdentity.FindUnique(grid.Items.Cast<object>()", StringComparison.Ordinal);
        var current = common.IndexOf("new(restoredCurrent, column)", StringComparison.Ordinal);
        var fenced = common.IndexOf("TryReplaceResolvedCellsAndCurrent(grid,", StringComparison.Ordinal);
        Assert.True(candidates >= 0 && current > candidates && fenced > current);
        Assert.Contains("grid.UnselectAllCells();", replace);
        Assert.Contains("grid.CurrentCell = default;", replace);
        var guard = replace.IndexOf("if (!ContinueStructure()) return;", replace.IndexOf("if(!presentationOk)return;", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < clear);
        Assert.Contains("if (HasGridEdit(grid)) return;", replace);
        Assert.Contains("() => IsCurrent() && !HasGridEdit(grid)", replace);
        // Horizontal scrolling can raise UI callbacks before vertical restoration.
        Assert.Contains("RestoreResolvedAnchor(grid, resolved, Owns)", common);
        var offsets = SummarySource("GridViewportOffsets.cs");
        var horizontal = offsets.IndexOf("scroll.ScrollToHorizontalOffset(Horizontal);", StringComparison.Ordinal);
        var recheck = offsets.IndexOf("if (!Owns() || !ReferenceEquals(scroll, FindScrollViewer(grid))) return;", horizontal, StringComparison.Ordinal);
        var vertical = offsets.IndexOf("scroll.ScrollToVerticalOffset(Vertical);", horizontal, StringComparison.Ordinal);
        Assert.True(horizontal >= 0 && recheck > horizontal && vertical > recheck);
        var scope = SummarySource("GridSelectionScope.cs");
        Assert.Contains("!IsCurrentRow(grid, item)) return false;", scope);
        Assert.Contains("generation == _summaryViewRestoreGeneration", replace);
        Assert.Contains("_contractId == contractId", replace);
        Assert.DoesNotContain("RestoreCandidates(built,", replace);

        // A delayed CellEditEnding must not flush a projection from an invalidated snapshot.
        var invalidate = source.IndexOf("private void InvalidateCostSummary()", StringComparison.Ordinal);
        var load = source.IndexOf("private async Task LoadCostSummaryAsync", invalidate, StringComparison.Ordinal);
        Assert.True(invalidate >= 0 && load > invalidate);
        var invalidation = source[invalidate..load];
        var cancel = invalidation.IndexOf("CancelSummaryRead();", StringComparison.Ordinal);
        var discard = invalidation.IndexOf("_summaryDeferredRows = null;", StringComparison.Ordinal);
        var clearData = invalidation.IndexOf("_costSummaryData = null;", StringComparison.Ordinal);
        Assert.True(cancel >= 0 && discard > cancel && clearData > discard);
        Assert.Contains("_summaryPendingView ??= CaptureSummaryView(grid)", invalidation);
    }

    [Fact]
    public void InlineRateAndIdentityEditorFreezeTheWholeSelectorNotOnlyViewportMemberKey()
    {
        var source=SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("Selector = SummaryEditSelector.Capture(row)",source);
        Assert.Contains("edit.Selector == SummaryEditSelector.Capture(row)",source);
        Assert.Contains("edit.MemberIds.AsSpan().SequenceEqual(row.MemberIds)",source);
        Assert.Contains("edit.Selector.Name, edit.Selector.Unit, edit.Selector.SupplierGroup",source);
        Assert.Contains("SqlEstimateIdentityOriginal.Summary(source)",source);
        Assert.Contains("SummaryKnownDerivedArea(row,column)",source);
        Assert.Contains("!SummaryKnownDerivedArea(edit.Row,edit.Field)",source);
        Assert.Contains("SummarySelectedIds(GridSelectionScope.Rows(SummaryGrid))",source);
        Assert.Contains("SummaryCommandPolicy.ExactPositionSelection(selectedRows.Select",source);
        AssertSupplierSelection(source);
    }

    [Fact]
    public void SummaryRefreshDoesNotFreezeSelectionWhileExistingRowsStayVisible()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        var start = source.IndexOf("private void InvalidateCostSummary()", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task LoadCostSummaryAsync", start, StringComparison.Ordinal);
        var invalidation = source[start..end];
        var clearOnly = invalidation.IndexOf("if ((_detached || _estimate is null) && SummaryGrid is { } grid)",
            StringComparison.Ordinal);
        var capture = invalidation.IndexOf("_summaryPendingView ??= CaptureSummaryView(grid)", StringComparison.Ordinal);
        var clear = invalidation.IndexOf("grid.ItemsSource = null;", StringComparison.Ordinal);
        // Retained rows are still selectable during the read; only an actual clear needs an early capture.
        Assert.True(clearOnly >= 0 && capture > clearOnly && clear > capture);
    }

    [Fact]
    public void ThirdClickGridSortResetIsDeferredUntilSortingEventHasReturned()
    {
        var source = SummarySource("GridSortInteraction.cs");
        var handled = source.IndexOf("e.Handled = true;", StringComparison.Ordinal);
        var dispatch = source.IndexOf("grid.Dispatcher.BeginInvoke(DispatcherPriority.DataBind", StringComparison.Ordinal);
        var clear = source.IndexOf("view.SortDescriptions.Clear();", StringComparison.Ordinal);
        Assert.True(handled >= 0 && dispatch > handled && clear > dispatch);
        Assert.Contains("ReferenceEquals(CollectionViewSource.GetDefaultView(grid.ItemsSource), view)", source);
        Assert.Contains("current.PropertyName != sortMemberPath", source);
        Assert.Contains("!ReferenceEquals(grid.ItemsSource, itemsSource)", source);
        Assert.Contains("!grid.Columns.Contains(sortColumn) || sortColumn.Visibility != Visibility.Visible", source);
        Assert.Contains("sortColumn.SortMemberPath != sortMemberPath", source);
        Assert.Contains("sortColumn.SortDirection != ListSortDirection.Descending", source);
        Assert.Contains("ConditionalWeakTable<DataGrid, SortGeneration>", source);
        Assert.Contains("var requested = ++generation.Value;", source);
        Assert.Contains("generation.Value != requested || !grid.IsLoaded || !grid.IsVisible", source);
        // The collection refresh raised by Clear can change the view or
        // synchronously restore another order without another header click.
        var arrows = source.IndexOf("column.SortDirection = null;", clear, StringComparison.Ordinal);
        Assert.True(arrows > clear);
        var postRefresh = source[clear..arrows];
        Assert.Contains("generation.Value != requested", postRefresh);
        Assert.Contains("!grid.IsLoaded || !grid.IsVisible || !grid.IsEnabled", postRefresh);
        Assert.Contains("!ReferenceEquals(grid.ItemsSource, itemsSource)", postRefresh);
        Assert.Contains("!ReferenceEquals(CollectionViewSource.GetDefaultView(itemsSource), view)", postRefresh);
        Assert.Contains("view.SortDescriptions.Count != 0 || view.CustomSort is not null || view.GroupDescriptions.Count != 0", postRefresh);
        Assert.Contains("return;", postRefresh);
    }

    [Fact]
    public void SummaryTransferUsesRevisionFencedNoOpAwareWriterAndTracksButtonReadiness()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("SummaryUpdateTransferButton();", source);
        Assert.Contains("private bool SummaryPilotWritable()", source);
        Assert.Contains("var scoped = _scopedReadNonce is not null;", source);
        Assert.Contains("var supported = scoped || SummaryPilotWritable();", source);
        Assert.Contains("button.IsEnabled = supported && _estimate is { Locked: false } estimate", source);
        Assert.Contains("scoped ? ScopedSummaryTransferReady(estimate) : SummaryWriteReady && !_summaryCellWorkerActive", source);
        Assert.Contains("if (!SummaryWriteReady || _summaryCellWorkerActive || revision != _summaryRevision)", source);
        Assert.Contains("TransferSmrToSystemsWithOutcome", source);
        var queue = SummarySource("EstimateView.CostSummary.Queue.cs").ReplaceLineEndings("\n");
        Assert.Contains("new CostTabScopedReceipt(result.WriteReceipt", source);
        Assert.Contains("result.CommittedDocumentBaseline", queue);
        Assert.Contains("await edit.Write(revision, cellBaseline)", queue);
        Assert.Contains("committed?.MatchesDocument(baseline)", SummarySource("../GmcSmeta.Core/Db/CostTabRevisionPolicy.cs"));
        Assert.DoesNotContain("var before = await Task.Run(() => SqlServerUndo.ReadConsistent", queue);
        Assert.Contains("if (result.Changed)", source);
        Assert.Contains("A clean no-op", source);
        Assert.Contains("_summaryCellWorkerActive = false;\n            Interlocked.Decrement(ref _pendingWrites);\n            SummaryUpdateTransferButton();", queue);
    }

    [Fact]
    public void SummaryMarkupRechecksLockedAndRevisionAndUsesSetEquality()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        var menu = source[source.IndexOf("internal void SummaryGrid_ContextMenuOpening", StringComparison.Ordinal)..
            source.IndexOf("private long[] SummarySupplierIds", StringComparison.Ordinal)];
        Assert.Contains("new MenuItem { Header = \"Наценка на СМР…\", IsEnabled = _estimate?.Locked == false &&", menu);
        Assert.Contains("var selectedRows = GridSelectionScope.Rows(SummaryGrid);", menu);
        Assert.Contains("var ids = SummarySelectedIds(selectedRows);", menu);
        Assert.Contains("var scopedMarkupReady = nonce is not null && ScopedSummaryMarkupReady(ids, allRows: false, capturedRows: selectedRows);", menu);
        Assert.Contains("nonce is null || scopedMarkupReady", menu);
        var ready = source[source.IndexOf("private bool ScopedSummaryMarkupReady(", StringComparison.Ordinal)..
            source.IndexOf("private async Task ApplyScopedSummaryMarkupAsync(", StringComparison.Ordinal)];
        Assert.Contains("var selected=allRows ? null : capturedRows ?? GridSelectionScope.Rows(SummaryGrid);", ready);
        Assert.Contains("ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count", ready);
        Assert.Contains("OrdinarySummaryMarkupPairsReady(ids,_scopedSummaryNumbers)", ready);
        Assert.Contains("new HashSet<long>(ids).SetEquals(allRows ? SummaryRecs.Select(row => row.Id) : SummarySelectedIds(selected!))", ready);
        var selector = source[source.IndexOf("private bool SummaryMarkupSelectionCurrent(", StringComparison.Ordinal)..
            source.IndexOf("private bool ScopedSummaryMarkupReady(", StringComparison.Ordinal)];
        Assert.Contains("var current = GridSelectionScope.Rows(SummaryGrid);", selector);
        Assert.Contains("current.SequenceEqual<object>(expected, ReferenceEqualityComparer.Instance)", selector);
        Assert.Contains("ids.SetEquals(SummarySelectedIds(current))", selector);
        var guard = menu[menu.IndexOf("bool MenuCurrent()", StringComparison.Ordinal)..
            menu.IndexOf("var menu = new ContextMenu()", StringComparison.Ordinal)];
        Assert.Contains("_scopedReadNonce == nonce", guard);
        Assert.Contains("ReferenceEquals(estimateAtMenu, _estimate)", guard);
        Assert.Contains("ReferenceEquals(data, _costSummaryData)", guard);
        Assert.Contains("mode == _summaryMode && visit == _summaryFeedVisit && load == _summaryLoadVersion", guard);
        Assert.Contains("session == _scopedSession && ReferenceEquals(owner, _scopedCursor)", guard);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor) && ReferenceEquals(originals, _scopedSummaryNumbers)", guard);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit)", guard);
        var click = menu[menu.IndexOf("item.Click +=", StringComparison.Ordinal)..];
        Assert.Contains("MenuCurrent() && new HashSet<long>(ids).SetEquals(SummarySelectedIds())", click);
        Assert.True(click.IndexOf("MenuCurrent()", StringComparison.Ordinal) <
            click.IndexOf("SummaryMarkupAsync(ids, allRows: false)", StringComparison.Ordinal));
        Assert.Contains("new HashSet<long>(ids).SetEquals(SummarySelectedIds())", source);
        Assert.Contains("!SummarySnapshotReady || _estimate?.Locked != false || revision != _summaryRevision", source);
        Assert.Contains("IsCancel = true", source);
    }

    [Fact]
    public void SupplierCommandRechecksScopeAfterModalAndUsesSharedWriteQueue()
    {
        var source = SummarySource("EstimateView.CostSummary.cs");
        AssertSupplierSelection(source);
        Assert.Contains("new HashSet<long>(ids).SetEquals(SummarySupplierIds())", source);
        var start = source.IndexOf("private async Task SummarySupplierAsync(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var dialog = source.IndexOf("PromptSummarySupplier(ids.Length, suppliers, _sqlConnectionString, positionName)", start, StringComparison.Ordinal);
        var scope = source.IndexOf("if (!SummarySupplierScopeCurrent(contractId, revision, ids))", dialog, StringComparison.Ordinal);
        var write = source.IndexOf("await QueueSummaryCellAsync(\"supplier\"", scope, StringComparison.Ordinal);
        Assert.True(start < dialog && dialog < scope && scope < write);
        var prompt = source.IndexOf("private string? PromptSummarySupplier(", write, StringComparison.Ordinal);
        var endPrompt = source.IndexOf("private List<long> SummarySelectedIds()", prompt, StringComparison.Ordinal);
        Assert.Contains("dialog.ShowDialog() != true", source[prompt..endPrompt]);
        Assert.Contains("MessageBoxResult.No", source[prompt..endPrompt]);
        Assert.Contains("SqlServerCostOperations.SetSupplierBatch(", source);
        Assert.Contains("await WriteSummaryCellSqlAsync", SummarySource("EstimateView.CostSummary.Queue.cs"));
    }

    [Fact]
    public void SummaryReportCapturesRowsBeforeSaveAndRejectsStaleSnapshot()
    {
        var source = SummarySource("EstimateView.SummaryExcel.cs");
        Assert.Contains("if (!SummarySnapshotReady ||", source);
        Assert.True(source.IndexOf("var snapshot = rows.ToArray();", StringComparison.Ordinal) <
            source.IndexOf("await ContractDocumentSave.XlsxAsync", StringComparison.Ordinal));
        Assert.Contains("SummaryDisplayedExcel.Create(snapshot, token)", source);
        Assert.Contains("if (_summaryExcelCancellation is not null) return;", source);
        Assert.Contains("token.ThrowIfCancellationRequested();", source);
        Assert.DoesNotContain("NumberText.Parse", source);
        Assert.DoesNotContain("FormulaA1 =", source);
    }

    private static string SummarySource(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void EmbeddedSummaryPreservesVisibleIdentityAnchorAndSelectedCellRange()
    {
        var host=SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey)",host);
        Assert.Contains("state ??= CaptureSummaryView(grid)",host);
        Assert.Contains("generation == _summaryViewRestoreGeneration",host);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source)",host);
        Assert.Contains("state.Restore(grid, CostViewportKey, () => IsCurrent() && !HasGridEdit(grid))",host);
        var source=SummarySource("GridViewportOffsets.cs");
        var capture=source[source.IndexOf("internal static KeyedView Capture(",StringComparison.Ordinal)..
            source.IndexOf("internal bool Restore(DataGrid grid, Func<object, string?> identity",StringComparison.Ordinal)];
        Assert.Contains("GridSelectionScope.CaptureVisibleCells<object>(grid)",capture);
        Assert.Contains("GridSelectionScope.IsCurrentVisibleCell(grid, current)",capture);
        Assert.Contains("GridRestoreIdentity.FindUnique(grid.Items.Cast<object>(), wanted",capture);
        Assert.Contains("currentKey is not null && unique.ContainsKey(currentKey)",capture);
        Assert.Contains("active is { } a && unique.ContainsKey(a.Key)",capture);
        var restore=source[source.IndexOf("internal bool Restore(DataGrid grid, Func<object, string?> identity",StringComparison.Ordinal)..
            source.IndexOf("internal void RestoreReferenceAnchorDeferred",StringComparison.Ordinal)];
        Assert.Contains("!GridEditInteraction.HasLayoutBlockingEdit(grid)",restore);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source)",restore);
        Assert.Contains("GridRestoreIdentity.FindUnique",restore);
        Assert.Contains("GridSelectionScope.TryReplaceResolvedCellsAndCurrent",restore);
        Assert.Contains("currentCell, Owns)) return false",restore);
        Assert.Contains("SummaryViewportAnchor.Choose(CurrentAnchor, TopAnchor",restore);
        Assert.Contains("if (Owns()) Offsets?.RestoreResolvedAnchor(grid, resolved, Owns)",restore);
        var scroll=source[source.IndexOf("private void RestoreAnchor(",StringComparison.Ordinal)..
            source.IndexOf("internal void RestoreDeferred(",StringComparison.Ordinal)];
        Assert.Contains("grid.CurrentCell.Equals(selectedCell)",scroll);
        Assert.Contains("ReferenceEquals(template, grid.Template)",scroll);
        Assert.Contains("!GridEditInteraction.HasLayoutBlockingEdit(grid)",scroll);
        Assert.Contains("!ReferenceEquals(scroll, FindScrollViewer(grid))",scroll);
        Assert.Contains("currentAnchor is { } current && GridSelectionScope.IsCurrentRow(grid, current.Item) ? current :",scroll);
        Assert.Contains("topAnchor is { } top && GridSelectionScope.IsCurrentRow(grid, top.Item) ? top :",scroll);
        Assert.Equal(2, scroll.Split("GridSelectionScope.IsCurrentRow(", StringSplitOptions.None).Length - 1);
        Assert.Contains("VirtualizingPanel.GetScrollUnit(grid) != ScrollUnit.Pixel",scroll);
        Assert.Contains("ReferenceEquals(row.Item, anchor.Item)",scroll);
        Assert.Contains("SummaryViewportAnchor.Offset(scroll.VerticalOffset, y, anchor.Y",scroll);
        Assert.Contains("else if (realize) grid.ScrollIntoView(anchor.Item)",scroll);
        Assert.Contains("if (realize && Owns()) grid.Dispatcher.BeginInvoke",scroll);
    }

    [Fact]
    public void SummaryHostIsEmptyAndCompiledPanelPreservesTemplateAndEditHandlers()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var editor = XDocument.Load(Path.Combine(app, "EstimateView.xaml"));
        var host = editor.Descendants(Wpf + "Border").Single(e => (string?)e.Attribute(Xaml + "Name") == "SummaryPanel");
        Assert.Empty(host.Elements());
        Assert.Equal("Collapsed", (string?)host.Attribute("Visibility"));
        var panel = Panel();
        Assert.Equal("GmcSmeta.App.EstimateSummaryPanel", (string?)panel.Attribute(Xaml + "Class"));
        Assert.Single(panel.Descendants(Wpf + "Button").Where(e =>
            (string?)e.Attribute("Click") == "SummaryToggleSystem_Click"));
        var grid = panel.Descendants(Wpf + "DataGrid").Single();
        Assert.Equal("Cell", (string?)grid.Attribute("SelectionUnit"));
        Assert.Equal("Extended", (string?)grid.Attribute("SelectionMode"));
        Assert.Equal("ExcludeHeader", (string?)grid.Attribute("ClipboardCopyMode"));
        Assert.All(grid.Descendants(Wpf + "DataGridTemplateColumn"), c =>
            Assert.NotNull(c.Attribute("ClipboardContentBinding")));
        Assert.Equal("SummaryGrid_BeginningEdit", (string?)grid.Attribute("BeginningEdit"));
        Assert.Equal("SummaryGrid_PreparingCellForEdit", (string?)grid.Attribute("PreparingCellForEdit"));
        Assert.Equal("SummaryGrid_CellEditEnding", (string?)grid.Attribute("CellEditEnding"));
        Assert.Equal("SummaryGrid_ContextMenuOpening", (string?)grid.Attribute("ContextMenuOpening"));
        var forwarding = File.ReadAllText(Path.Combine(app, "EstimateSummaryPanel.xaml.cs"));
        Assert.Contains("Owner?.SummaryToggleSystem_Click(sender, e)", forwarding);
        Assert.Contains("Owner?.SummaryGrid_CellEditEnding(sender, e)", forwarding);
        var factory = File.ReadAllText(Path.Combine(app, "EstimateView.SummaryPanel.cs"));
        Assert.Contains("if (host.Child is EstimateSummaryPanel existing) return existing;", factory);
        var logic = File.ReadAllText(Path.Combine(app, "EstimateView.CostSummary.cs"));
        Assert.Contains("if (_visibleEstimateMode != \"summary\" || SummaryPanel is null) return;", logic);
    }

    [Fact]
    public void SummaryDoesNotOwnDuplicateRowsOrRetainSupersededMeasurementSource()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var logic = File.ReadAllText(Path.Combine(app, "EstimateView.CostSummary.cs"));
        Assert.Contains("SummaryRecs => _costSummaryData?.Rows ?? Array.Empty<CostSummaryRow>()", logic);
        Assert.DoesNotContain("snapshot.Data.Rows.ToList()", logic);
        var fit = File.ReadAllText(Path.Combine(app, "SummaryColumnFit.cs"));
        Assert.Contains("WeakReference<object>? _measuredSource", fit);
        Assert.Contains("_measuredSource.TryGetTarget(out var measured)", fit);
        Assert.DoesNotContain("private object? _measuredSource", fit);
    }

    [Fact]
    public void SummaryMergeConsumesOriginalRowsAndFactoriesBuildFinalPresentationOnce()
    {
        var logic = SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("MergeInto(SummaryRec m, CostSummaryRow r)", logic);
        Assert.Contains("m.Ids.Add(r.Id);", logic);
        Assert.DoesNotContain("m.Supplier.Split(", logic);
        Assert.DoesNotContain("AddStripe(", logic);
        var rows = SummarySource("EstimateView.CostSummary.Rows.cs");
        Assert.Contains("Kind = \"pos\", IsOdd = odd, IsIndented = indented,", rows);
        Assert.Contains("QtyRaw = r.Ids.Count == 1 ? qty : \"\"", rows);
        Assert.Contains("PriceMark = price.Marked", rows);
        Assert.Contains("(row.MatMarginText, row.MatMarginNeg) = SummaryMoneyDisplay.Margin(mCost, mSell)", rows);
    }

    [Fact]
    public void SummaryColumnsHaveStableKeysAndDefaultVisibility()
    {
        var grid = Panel().Descendants(Wpf + "DataGrid").Single();
        var columns = grid.Element(Wpf + "DataGrid.Columns")!.Elements().ToArray();
        var keys = columns.Select(c => (string)c.Attribute("SortMemberPath")!).ToArray();
        Assert.Equal(20, keys.Length);
        Assert.Equal(keys.Length, keys.Distinct().Count());
        Assert.Equal("name", keys[0]);
        Assert.Equal("False", (string?)columns[0].Attribute("CanUserReorder"));
        Assert.True(Array.IndexOf(keys, "markup") < Array.IndexOf(keys, "t_cost"));
        var hidden = columns.Where(c => (string?)c.Attribute(Local + "TableColumnMenu.DefaultHidden") == "True").ToArray();
        Assert.Equal(new[] { "supplier", "m_legacy_margin", "w_legacy_margin", "t_legacy_margin" },
            hidden.Select(c => (string)c.Attribute("SortMemberPath")!).ToArray());
        Assert.All(hidden, c => {
            Assert.Equal("Collapsed", (string?)c.Attribute("Visibility"));
            if ((string?)c.Attribute("SortMemberPath") != "supplier")
                Assert.Equal("True", (string?)c.Attribute("IsReadOnly"));
        });
        Assert.All(keys, key => Assert.True(Enum.IsDefined(SummaryHeaderLayout.GroupFor(key))));
        Assert.Equal("supplier", keys[3]);
        var supplier = columns.Single(c => (string?)c.Attribute("SortMemberPath") == "supplier");
        Assert.NotEqual("True", (string?)supplier.Attribute("IsReadOnly"));
        Assert.Contains("SupplierRaw", supplier.ToString());
        Assert.Equal("estimate-summary", (string?)grid.Attribute(Local + "TableColumnMenu.Key"));
        Assert.Equal("True", (string?)grid.Attribute("CanUserReorderColumns"));
        Assert.Equal("True", (string?)grid.Attribute("EnableRowVirtualization"));
        Assert.Equal("True", (string?)grid.Attribute("EnableColumnVirtualization"));
        Assert.Equal("Pixel", (string?)grid.Attribute("VirtualizingPanel.ScrollUnit"));
    }

    [Fact]
    public void MaterialAndWorkRetailUseDifferentBindings()
    {
        var columns = Panel().Descendants(Wpf + "DataGrid.Columns").Single().Elements()
            .ToDictionary(c => (string)c.Attribute("SortMemberPath")!);
        void HasBinding(string key, string property)
        {
            var attributes = columns[key].DescendantsAndSelf().Attributes();
            Assert.Contains(attributes, a => a.Value == "{Binding " + property + "}");
        }
        HasBinding("m_uprice", "PriceUnitText");
        HasBinding("m_uprice", "PreviewSalePriceText");
        HasBinding("m_msell", "MSellText");
        HasBinding("w_usell", "WorkSellText");
        HasBinding("w_wsell", "WSellText");
        HasBinding("t_sell", "TotalSellText");
    }

    [Fact]
    public void HeaderToolbarAndFiveTilesRemainOnTheSamePanel()
    {
        var panel = Panel();
        var frame = panel.Descendants(Local + "SummaryTableFrame").Single();
        var header = frame.Descendants(Local + "SummaryHeaderBands").Single();
        Assert.Single(frame.Descendants(Wpf + "DataGrid"));
        Assert.Equal("{Binding ElementName=SummaryGrid}", (string?)header.Attribute("SourceGrid"));
        Assert.Equal("False", (string?)header.Attribute("IsHitTestVisible"));
        var toolbar = panel.Descendants(Local + "SummaryToolbarPanel").Single();
        Assert.Equal(new[] { "SummaryActions", "SummaryFilters" },
            toolbar.Elements().Select(e => (string?)e.Attribute(Xaml + "Name")).ToArray());
        foreach (var name in new[] { "SummaryMissingChrome", "SummaryMissingToggle",
                     "SummaryMissingArrow", "SummarySystemFilter", "SummarySearch" })
            Assert.Single(toolbar.Descendants().Where(e => (string?)e.Attribute(Xaml + "Name") == name));
        var tiles = panel.Descendants(Wpf + "Border")
            .Where(e => (string?)e.Attribute("Style") == "{StaticResource SummaryTileFrame}").ToArray();
        Assert.Equal(new[] { "0", "2", "4", "6", "8" }, tiles.Select(e => (string?)e.Attribute("Grid.Column")).ToArray());
    }

    [Fact]
    public void SummaryPurchaseQueue_ContinuesOnlyDisjointPurchaseGroupsAndForcesRefresh()
    {
        var queue = SummarySource("EstimateView.CostSummary.Queue.cs");
        var source = SummarySource("EstimateView.CostSummary.cs");
        Assert.Contains("continueAfterConflict: column == \"m_ucost\" && targets.Count > 0", queue);
        Assert.Contains("afterIsolatedConflict: true", queue);
        Assert.Contains("edit.Recovery.PositionIds.Any(conflictedRows.Contains)", queue);
        Assert.Contains("_cellRecovery.RecordFailure(edit.Recovery, false, error);", queue);
        Assert.Contains("if (edit.ContinueAfterConflict is null)", queue);
        Assert.Contains("if (_summaryCellQueue.Count > 0 || isolatedFailure is not null) continue;", queue);
        Assert.Contains("if (failed) RequestRefresh();", queue);
        Assert.Contains("if (_summaryCellWorkerActive && _saveError is not null)", queue);
        Assert.Contains("_cellRecovery.RecordFailure(recovery, false", queue);
        Assert.Contains("purchaseBaseline: baseline, afterIsolatedConflict: afterIsolatedConflict, preservePurchaseGrouping: true", source);
        Assert.Contains("documentBaseline: baseline", source);
    }

    private static void AssertSupplierSelection(string source)
    {
        var menu = source[source.IndexOf("internal void SummaryGrid_ContextMenuOpening", StringComparison.Ordinal)..
            source.IndexOf("private long[] SummarySupplierIds(", StringComparison.Ordinal)];
        Assert.Contains("var selectedRows = GridSelectionScope.Rows(SummaryGrid);", menu);
        Assert.Contains("_scopedReadNonce is null ? SummarySupplierIds(selectedRows) : Array.Empty<long>()", menu);
        var selection = source[source.IndexOf("private long[] SummarySupplierIds(", StringComparison.Ordinal)..
            source.IndexOf("private async Task SummarySupplierAsync(", StringComparison.Ordinal)];
        Assert.Contains("IEnumerable<object>? capturedRows=null", selection);
        Assert.Contains("SummaryCommandPolicy.SupplierTargetIds((capturedRows ?? GridSelectionScope.Rows(SummaryGrid))", selection);
        Assert.Contains("item is SummaryRow row", selection);
        Assert.Contains("(row.Kind, (IReadOnlyList<long>)row.MemberIds)", selection);
        Assert.Contains("ids.Length > 0 && new HashSet<long>(ids).SetEquals(SummarySupplierIds())", selection);
    }
}
