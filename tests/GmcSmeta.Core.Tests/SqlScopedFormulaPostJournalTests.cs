using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedFormulaPostJournalTests
{
    [Theory]
    [InlineData(null, "2*3", true, true, true)]
    [InlineData(null, "2*3", true, false, false)]
    [InlineData("null", "2*3", true, true, true)]
    [InlineData(null, "6", true, true, false)]
    [InlineData(null, "2*3", false, true, false)]
    [InlineData("\"1*6\"", "2*3", true, true, true)]
    [InlineData("\"2*3\"", "3*4", true, true, true)]
    [InlineData("\"2*3\"", "3*4", true, false, false)]
    [InlineData("\"2*3\"", "3*4", false, true, false)]
    [InlineData("\"2*4\"", "6", true, true, false)]
    public void OnlyDirectEstimateFormulaAndItsOwnHistoryRequireJournalProof(
        string? nativeFormula, string input, bool inEstimate, bool fromEstimateEditor, bool expectedJournalProof)
    {
        var session = Guid.NewGuid();
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),
            Original(nativeFormula), Guid.NewGuid(), session, input, requireInEstimate: inEstimate,
            formulaCreationFromEstimateEditor: fromEstimateEditor);
        Assert.Equal(expectedJournalProof, command.RequiresOwnedFormulaCreationJournalProof);
        if (!expectedJournalProof) return;

        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.True(undo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(nativeFormula, undo.Intent.Changes[0].Desired.Value);
        Assert.Equal(6d, undo.Intent.Changes[1].Desired.Value);
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.True(redo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    private static SqlScopedNumericCell Original(string? nativeFormula)
    {
        // Only construct the SqlDataReader-backed identity synthetically; the
        // real command, canonical formula, receipt, and inverse are used.
        var basis = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(basis, value);
        Set(nameof(basis.Schema32Fixture), true);
        Set(nameof(basis.ProtocolEpoch), Guid.NewGuid());
        Set(nameof(basis.ContractId), 12L);
        Set(nameof(basis.ObjectId), 13L);
        Set(nameof(basis.SystemId), 14L);
        Set(nameof(basis.PositionId), 15L);
        Set(nameof(basis.Field), "note");
        Set(nameof(basis.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(basis.Unit), SqlWriteValue.From("шт"));
        Set(nameof(basis.CatalogId), SqlWriteValue.From(null));
        Set(nameof(basis.Form), SqlWriteValue.From(null));
        return new(basis, SqlPositionNumericField.Quantity, SqlWriteValue.From(6d), SqlWriteValue.From(nativeFormula));
    }

    [Fact]
    public void DirectFormulaCreationAndItsInverseUseTheExistingPostJournalWitness()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var cells = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedCells.cs"));
        Assert.Contains("bool formulaCreationFromEstimateEditor = false", cells);
        Assert.Contains("formulaCreationFromEstimateEditor: formulaCreationFromEstimateEditor", cells);
        Assert.Contains("formulaCreationFromEstimateEditor: true", cells);
        Assert.Contains("formulaCreationFromEstimateEditor: !row.IsGroup", cells);
        foreach (var other in new[] { "Materials", "CostSummary", "Work" })
            Assert.DoesNotContain("formulaCreationFromEstimateEditor",
                File.ReadAllText(Path.Combine(app, $"EstimateView.{other}.cs")));
        var executor = File.ReadAllText(Path.Combine(db, "SqlWriteExecutor.cs"));
        var command = File.ReadAllText(Path.Combine(db, "SqlPurchasePriceKeyCommand.cs"));
        var physical = File.ReadAllText(Path.Combine(db, "SqlPurchasePriceWriteSql.cs"));
        Assert.Contains("SqlPurchasePriceKeyCommand { RequiresOwnedFormulaCreationJournalProof: true }", executor);
        Assert.Contains("FixtureNonce, materialsSaleClear, formulaCreationHistory: true", command);
        Assert.Contains("directFormulaJournalProof: RequiresOwnedFormulaCreationJournalProof", command);
        var journal = physical.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var proof = physical.IndexOf("cmd.CommandText = terminalGroup is null ? replay + finalRead", StringComparison.Ordinal);
        Assert.True(journal >= 0 && proof > journal);
        Assert.Contains("|| directFormulaJournalProof)", physical);
    }
}
