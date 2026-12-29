using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateLinkedNumericEditorSourceTests
{
    [Fact]
    public void LinkedNumericEditorPinsItsExistingGraphAndNativeFormulaRatherThanRequiringPlainOriginal()
    {
        var formula = Read("EstimateView.Formulas.cs");
        Assert.Contains("var financial = EstimateFormulaFinancialBasis(ids,field);", formula);
        Assert.Contains("TryGetFormulaEditorOriginal(ids[i], field, financial, out var original,groupFifo)", formula);
        Assert.Contains("!ReferenceEquals(pinned.Financial, EstimateFormulaFinancialBasis(", formula);
        Assert.Contains("!original.SameOwner(current)", formula);
        Assert.Contains("!TryGetFormulaEditorOriginal(pinned.Ids[i], field, pinned.Financial, out var current,pinned.GroupFifo)",formula);
        var graph = Read("EstimateView.FinancialGraph.cs");
        Assert.Contains("NeedsFinancialEditorGraph(ids,field) ? FinancialForEditor(ids,field)", graph);
        Assert.Contains("SqlFinancialGraphCommand.TryGetEditorEvidence(basis.Original, id, field", graph);
        Assert.Contains("original = new(basis, native, formula);", graph);
        Assert.Contains("ScopedFormulaOriginal(object Owner, SqlWriteValue Value, SqlWriteValue Formula)",formula);
        Assert.Contains("internal string InputText => SqlScopedNumericCell.DisplayEvidence(Value, Formula);",formula);
    }

    [Fact]
    public void LinkedRootQuantityUsesOnlyDirectEstimateRouteAndNotPasteOrGroup()
    {
        var cells = Read("EstimateView.ScopedCells.cs");
        var graph = Read("EstimateView.FinancialGraph.cs");
        Assert.Contains("""field == "qty" && (row.IsGroup || row.Source.ParentPositionId is not null)""", graph);
        Assert.Contains("SqlFinancialGraphCommand.CreateEstimateRootQuantity", graph);
        Assert.Contains("""field == "qty" && NeedsFinancialEditorGraph([row.Id], field)""", cells);
        Assert.Contains("var basis = ordinaryGroup?_scopedEstimateFinancial:FinancialForEditor(ids,field);", graph);
        Assert.Contains("ReferenceEquals(basis, ordinaryGroup?_scopedEstimateFinancial:FinancialForEditor(ids,field))", graph);
    }

    [Fact]
    public void LinkedFinancialEditorDoesNotRefuseItsOwnCountedPendingWriteBeforeQueue()
    {
        var route = Read("EstimateView.FinancialGraph.cs");
        route = route[route.IndexOf("private async Task SubmitFinancialInputAsync", StringComparison.Ordinal)..
            route.IndexOf("private async Task SubmitFinancialSummaryMarkupInputAsync", StringComparison.Ordinal)];
        var dispatch = Read("EstimateView.ScopedDiscount.cs");
        dispatch = dispatch[dispatch.IndexOf("private async Task SubmitScopedEstimateAsync", StringComparison.Ordinal)..
            dispatch.IndexOf("private sealed record ScopedDispatchOutcome", StringComparison.Ordinal)];
        Assert.True(dispatch.IndexOf("_scopedWritePending = true", StringComparison.Ordinal) <
            dispatch.IndexOf("await DispatchScopedEstimateAsync", StringComparison.Ordinal));
        Assert.Contains("Interlocked.Increment(ref _pendingWrites)", dispatch);
        Assert.Contains("SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input, HandoffCurrent,", route);
        var handoff = route[route.IndexOf("bool HandoffCurrent()", StringComparison.Ordinal)..route.IndexOf("        try", StringComparison.Ordinal)];
        Assert.Contains("OwnerCurrent() && ScopedIdentityHandoffReady()", handoff);
        Assert.DoesNotContain("ScopedEstimateReady", handoff);
        Assert.DoesNotContain("CanEditFinancialCell", handoff);
        Assert.Contains("ReferenceEquals(row.GroupMemberIds,displayedMembers)", handoff);
        Assert.Contains("ContainsEstimateRow(row) && ids.Count == 1 && row.Id == ids[0]", handoff);
        Assert.Contains("return (uint)index<(uint)_rows.Count && ReferenceEquals(_rows[index],row) || _rows.Contains(row);",Read("EstimateView.CrossTabNotes.cs"));
        Assert.Contains("OwnsDeferredFinancialDrain(deferred)&&",route);
        Assert.Contains("DeferredWriterVisitCurrent(drain.Origin.Burst,visit)",route);
        Assert.Contains("FinancialBasisCurrent(basis, cursor)", handoff);
        Assert.Contains("visit == _scopedEstimateVisit", route);
        Assert.Contains("await Task.Run", route);
    }

    private static string Read(string name, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.App", name)));
}
