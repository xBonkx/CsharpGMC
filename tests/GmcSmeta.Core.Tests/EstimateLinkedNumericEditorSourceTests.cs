using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateLinkedNumericEditorSourceTests
{
    [Fact]
    public void LinkedNumericEditorPinsItsExistingGraphAndNativeFormulaRatherThanRequiringPlainOriginal()
    {
        var formula = Read("EstimateView.Formulas.cs");
        Assert.Contains("var financial = NeedsFinancialEditorGraph(ids, field) ? _scopedEstimateFinancial : null;", formula);
        Assert.Contains("TryGetFormulaEditorOriginal(ids[i], field, financial, out var original)", formula);
        Assert.Contains("!ReferenceEquals(pinned.Financial, NeedsFinancialEditorGraph(", formula);
        Assert.Contains("!original.SameOwner(current)", formula);
        var graph = Read("EstimateView.FinancialGraph.cs");
        Assert.Contains("SqlFinancialGraphCommand.TryGetEditorEvidence(basis.Original, id, field", graph);
        Assert.Contains("SqlScopedNumericCell.DisplayEvidence(native, formula)", graph);
    }

    [Fact]
    public void LinkedRootQuantityUsesOnlyDirectEstimateRouteAndNotPasteOrGroup()
    {
        var cells = Read("EstimateView.ScopedCells.cs");
        var graph = Read("EstimateView.FinancialGraph.cs");
        Assert.Contains("""field == "qty" && (row.IsGroup || row.Source.ParentPositionId is not null)""", graph);
        Assert.Contains("SqlFinancialGraphCommand.CreateEstimateRootQuantity", graph);
        Assert.Contains("""field == "qty" && NeedsFinancialEditorGraph([row.Id], field)""", cells);
        Assert.Contains("var basis = _scopedEstimateFinancial;", graph);
        Assert.Contains("ReferenceEquals(basis, _scopedEstimateFinancial)", graph);
    }

    private static string Read(string name, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.App", name)));
}
