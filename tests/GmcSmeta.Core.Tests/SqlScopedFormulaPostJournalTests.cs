using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedFormulaPostJournalTests
{
    [Theory]
    [InlineData(true, null, "9", false)]
    [InlineData(true, 6d, "6", true)]
    [InlineData(false, 0d, "9", false)]
    [InlineData(false, 6d, "6", true)]
    public void DirectEstimateQuantityAndCustomerPriceOwnTheirNativeScalarAndFormulaAfterJournal(
        bool quantity, double? before, string input, bool unchanged)
    {
        var field = quantity ? SqlPositionNumericField.Quantity : SqlPositionNumericField.SalePrice;
        var original = Original(null, field, before);
        var owner = Guid.NewGuid();
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),
            original, Guid.NewGuid(), owner, input, requireInEstimate: true, formulaCreationFromEstimateEditor: true);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        Assert.True(command.RequiresOwnedFormulaCreationJournalProof);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        Assert.Equal(unchanged, command.Intent.Changes.All(c => c.Expected.Equals(c.Desired)));
        if (unchanged)
        {
            Assert.Throws<InvalidOperationException>(() => command.CreateInverse(owner, Confirm(command), Guid.NewGuid()));
            return;
        }
        var undo = command.CreateInverse(owner, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        Assert.True(undo.RequiresOwnedFormulaCreationJournalProof && redo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(original.Value, undo.Intent.Changes[1].Desired);
        Assert.Equal(original.FormulaEvidence, undo.Intent.Changes[0].Desired);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        var logical = command.AdvanceOwnedLogical(owner, Confirm(command));
        var key = (original.PositionId, SqlPositionNumericPolicy.Column(field));
        var receipt = Confirm(command).Receipt!;
        Assert.True(command.MatchesOwnedReadback(receipt, new Dictionary<(long, string), SqlScopedNumericCell>() { [key] = logical }));
        Assert.False(command.MatchesOwnedReadback(receipt, new Dictionary<(long, string), SqlScopedNumericCell>() { [key] = original }));
    }

    [Theory]
    [InlineData(null, "2*3", true, true, true)]
    [InlineData(null, "2*3", true, false, false)]
    [InlineData("null", "2*3", true, true, true)]
    [InlineData(null, "7", true, true, true)]
    [InlineData(null, "2*3", false, true, false)]
    [InlineData("\"1*6\"", "2*3", true, true, true)]
    [InlineData("\"2*3\"", "3*4", true, true, true)]
    [InlineData("\"2*3\"", "3*4", true, false, false)]
    [InlineData("\"2*3\"", "3*4", false, true, false)]
    [InlineData("\"2*4\"", "6", true, true, true)]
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

    [Fact]
    public void ReadbackRetainedComponentQuantityHasASelectedNativeDisplayButNoStandaloneMoneyToken()
    {
        const double raw=6.000000000000001d;
        var original=Original(null,value:raw,component:true);var owner=Guid.NewGuid();
        var command=SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),owner,"9",
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var section=new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,""){SystemId=14};
        var root=new EstimateRow(RowKind.Position,1,1,16,false,"1","Родитель","шт",1m,20m,20m,null,false,""){SystemId=14};
        EstimateRow Child(double qty,int parent=16)=>new EstimateRow(RowKind.Position,2,2,15,true,"","Фланец","шт",Money.FromDouble(qty),0m,0m,null,false,"")
            {SystemId=14,ParentPositionId=parent}.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(qty,0d,null));
        EstimateDocument Document(EstimateRow child)
        {
            var doc=new EstimateDocument(12,"","","","","",0m,false,false,"",1,2,[section,root,child],[root,child],
                new ContractTotals(12,"kp","",0m,0m,0m,0m,0m,0m,2)){RoundRows=true,SmrMode="sum"};
            return EstimateDeletePreview.Calculate(doc,doc.Rows,true);
        }
        var child=Child(raw);var doc=Document(child);
        var change=Assert.IsType<SqlWriteChange>(command.PreparedEstimateComponentQuantity(doc,child,"NOT A NUMBER"));
        Assert.Equal(SqlWriteValue.From(raw),change.Expected);Assert.Equal(SqlWriteValue.From(9d),change.Desired);
        Assert.Null(command.PreparedEstimatePreviewEdit(15,"qty","9"));
        Assert.Null(command.PreparedEstimatePreviewEdits("qty","9"));
        var stale=Child(6d);Assert.Equal(child.Qty,stale.Qty);Assert.Null(command.PreparedEstimateComponentQuantity(Document(stale),stale,"9"));
        var foreign=Child(raw,17);Assert.Null(command.PreparedEstimateComponentQuantity(Document(foreign),foreign,"9"));
        Assert.Equal(20m,doc.PositionsInOrder[0].Amount);
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        var undo=command.CreateInverse(owner,result,Guid.NewGuid());
        Assert.All(undo.Intent.Changes,c=>Assert.Equal(15L,c.Target.Id));
        Assert.Equal(SqlWriteValue.From(raw),undo.Intent.Changes.Single(c=>c.Target.Field=="qty").Desired);
    }

    [Theory]
    [InlineData(true, "9", true, false)]
    [InlineData(true, "1*6", true, true)]
    [InlineData(false, "9", true, false)]
    [InlineData(false, "1*6", true, true)]
    public void DirectOwnedComponentQuantityFromEstimateOrMaterialsUsesJournalThroughItsOwnHistory(
        bool fromEstimateEditor, string text, bool journalProof, bool unchanged)
    {
        var owner = Guid.NewGuid();
        var original = Original("\"=1*6\"", component: true);
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),
            original, Guid.NewGuid(), owner, text, requireInEstimate: true,
            formulaCreationFromEstimateEditor: fromEstimateEditor);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var preview = GmcSmeta.Core.Domain.MaterialsMerge.PreparedCellText(command.Intent.Changes, [original.PositionId], "qty");
        Assert.Equal(text == "9" ? "9" : "6", preview); // the native desired number, not "=1*6"
        Assert.Equal(journalProof, command.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(unchanged, command.Intent.Changes.All(c => c.Expected.Equals(c.Desired)));
        if (journalProof)
            Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Confirm(command), Guid.NewGuid()));
        if (unchanged)
        {
            Assert.Throws<InvalidOperationException>(() => command.CreateInverse(owner, Confirm(command), Guid.NewGuid()));
            return;
        }

        var undo = command.CreateInverse(owner, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        Assert.Equal(journalProof, undo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(journalProof, redo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(original.FormulaEvidence, undo.Intent.Changes.Single(c => c.Target.Field == "formula_qty").Desired);
        Assert.Equal(original.Value, undo.Intent.Changes.Single(c => c.Target.Field == "qty").Desired);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData(null, null, "", true, true)]
    [InlineData(0d, null, "", true, false)]
    [InlineData(6.000000000000001d, null, "6", true, true)]
    [InlineData(6d, "null", "2*3", true, false)]
    [InlineData(6d, "\"=1*6\"", "1*6", true, true)]
    [InlineData(6d, "\"=1*6\"", "", true, false)]
    [InlineData(6d, null, "7", false, false)]
    public void SingletonMaterialsComponentPlanAndOwnHistoryUseTerminalNativeProof(
        double? value, string? formula, string input, bool component, bool unchanged)
    {
        var original = Original(formula, SqlPositionNumericField.PurchasePrice, value, component);
        var owner = Guid.NewGuid();
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),
            original, Guid.NewGuid(), owner, input, requireInEstimate: true);
        Assert.Equal(component, command.RequiresOwnedFormulaCreationJournalProof);
        if (!component) return;

        var scope = command.PrepareScope(command.Intent).Requests;
        foreach (var role in new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, 16, role), SqlWriteLockMode.Shared), scope);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        Assert.Equal(unchanged, command.Intent.Changes.All(c => c.Expected.Equals(c.Desired)));
        Assert.Equal(new[] { "formula_purchase_price", "purchase_price" }, command.Intent.Changes.Select(c => c.Target.Field));

        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        if (unchanged)
        {
            Assert.Throws<InvalidOperationException>(() => command.CreateInverse(owner, Confirm(command), Guid.NewGuid()));
            return;
        }

        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Confirm(command), Guid.NewGuid()));
        var undo = command.CreateInverse(owner, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        Assert.True(undo.RequiresOwnedFormulaCreationJournalProof);
        Assert.True(redo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(original.FormulaEvidence, undo.Intent.Changes.Single(c => c.Target.Field == "formula_purchase_price").Desired);
        Assert.Equal(original.Value, undo.Intent.Changes.Single(c => c.Target.Field == "purchase_price").Desired);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData(0d, "", false, true)]
    [InlineData(3.0000000000000004d, " ", false, true)]
    [InlineData(null, "2", false, false)]
    [InlineData(null, "0", false, false)]
    [InlineData(null, "", false, false)]
    [InlineData(3d, "0", false, false)]
    [InlineData(3d, "", true, true)]
    [InlineData(0d, "", true, true)]
    [InlineData(3.0000000000000004d, " ", true, true)]
    [InlineData(null, "2", true, false)]
    [InlineData(null, "", true, false)]
    public void OnlyDirectAreaClearAndItsOwnHistoryRequireJournalProof(
        double? native, string input, bool component, bool expectedJournalProof)
    {
        var session = Guid.NewGuid();
        var original = Original(null, SqlPositionNumericField.ManualArea, native, component);
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),
            original, Guid.NewGuid(), session, input, requireInEstimate: true);
        Assert.Equal(expectedJournalProof, command.RequiresOwnedAreaClearJournalProof);
        var change = Assert.Single(command.Intent.Changes);
        if (component)
        {
            var domain = command.PrepareScope(command.Intent).Requests;
            foreach (var role in new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
                Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, 16, role), SqlWriteLockMode.Shared), domain);
        }
        if (change.Expected.Equals(change.Desired)) return;
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(expectedJournalProof, undo.RequiresOwnedAreaClearJournalProof);
        Assert.Equal(expectedJournalProof, redo.RequiresOwnedAreaClearJournalProof);
        Assert.Equal(change, Assert.Single(redo.Intent.Changes));
        Assert.Equal(SqlWriteValue.From(native), Assert.Single(undo.Intent.Changes).Desired);
        if (expectedJournalProof)
        {
            Assert.Null(change.Desired.Value);
            Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        }
    }

    [Theory]
    [InlineData(80d, "\"40*2\"", false)]
    [InlineData(120d, null, true)]
    public void ActualMaterialMarkupAndOwnHistoryRequireTheSameTerminalProof(
        double retail, string? formula, bool unchanged)
    {
        var original = Original(formula, SqlPositionNumericField.SalePrice, retail);
        var fact = new SqlProcurementFieldOriginal(original.Identity, 57, SqlProcurementField.FactCost,
            SqlWriteValue.From(Math.BitIncrement(100d)), null);
        var owner = Guid.NewGuid();
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkup(Guid.NewGuid().ToString("N"),
            original, fact, Guid.NewGuid(), owner, 20m);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        void Verify(SqlPurchasePriceKeyCommand action)
        {
            Assert.True(action.RequiresOwnedMaterialsJournalProof);
            Assert.True(action.HasMaterialFactMarkupDependency);
            Assert.All(action.Intent.Changes, change => Assert.Equal(SqlWriteEntity.Position, change.Target.Entity));
            Assert.Equal(fact.Value, action.Intent.Expectations.Single(e => e.Target == fact.Target("cost_price")).Expected);
            Assert.Throws<InvalidOperationException>(() => action.Apply(null!, null!, action.Intent));
        }
        Verify(command);
        Assert.Equal(unchanged, command.Intent.Changes.All(c => c.Expected.Equals(c.Desired)));
        if (unchanged)
        {
            Assert.Throws<InvalidOperationException>(() => command.CreateInverse(owner, Confirm(command), Guid.NewGuid()));
            return;
        }
        var undo = command.CreateInverse(owner, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        Verify(undo);
        Verify(redo);
        Assert.Equal(original.FormulaEvidence, undo.Intent.Changes.Single(c => c.Target.Field == "formula_price").Desired);
        Assert.Equal(original.Value, undo.Intent.Changes.Single(c => c.Target.Field == "price").Desired);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    public void EstimateChildPurchaseReadbackAndOwnUndoKeepPeerQuantity(string? originalToken)
    {
        const string field = "purchase_price";
        var epoch = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var original = Original(originalToken, SqlPositionNumericField.PurchasePrice, null, component: true, epoch: epoch);
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),
            original, Guid.NewGuid(), owner, "12,25", requireInEstimate: true, formulaCreationFromEstimateEditor: true);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent, c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        var applied = Confirm(command);
        var after = command.AdvanceOwnedLogical(owner, applied);
        Assert.True(command.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(12.25d, after.Value.Value);
        // Model reopening the same physical child after a colleague entered a quantity formula.
        var peerMap = SqlWriteValue.From("""{"qty":"=1+2"}""");
        var observed = SqlScopedNumericCell.From(new SqlPurchasePriceOriginal(original.Identity, after.Value,
            peerMap, SqlPositionNumericField.PurchasePrice));
        bool Readback(SqlScopedNumericCell cell) => command.MatchesOwnedReadback(applied.Receipt!,
            new Dictionary<(long,string), SqlScopedNumericCell> { [(cell.PositionId, field)] = cell });
        Assert.True(Readback(observed));
        Assert.False(Readback(Original(null, SqlPositionNumericField.PurchasePrice, 13d, true, epoch)));
        Assert.False(Readback(Original(null, SqlPositionNumericField.PurchasePrice, 12.25d, true, epoch, parentId: 17)));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), applied, Guid.NewGuid()));

        var undo = command.CreateInverse(owner, applied, Guid.NewGuid());
        var token = undo.Intent.Changes.Single(c => c.Target.Field == "formula_purchase_price");
        var scalar = undo.Intent.Changes.Single(c => c.Target.Field == field);
        Assert.Equal(12.25d, scalar.Expected.Value);
        Assert.Null(scalar.Desired.Value);
        var restoredMap = SqlFormulaKeyEvidence.Patch(peerMap, field, token.Expected, token.Desired);
        Assert.Equal(original.FormulaEvidence, SqlFormulaKeyEvidence.Read(restoredMap, field));
        Assert.Equal(SqlFormulaKeyEvidence.Read(peerMap, "qty"), SqlFormulaKeyEvidence.Read(restoredMap, "qty"));
        Assert.Equal(command.Intent.Changes.ToArray(), undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid()).Intent.Changes.ToArray());

        var child = new CostMaterialsPosition(original.PositionId, 14, original.Identity.ParentId,
            "Фланец", "шт", 3m, 100m, Convert.ToDecimal(observed.Value.Value), null, "", "", "", false);
        var amounts = GmcSmeta.Core.Domain.MaterialsTileTotals.Count([child]);
        Assert.Equal((0m, 36.75m), (amounts.Rev, amounts.Cost));
        Assert.Equal(0m, GmcSmeta.Core.Domain.MaterialsTileTotals.Count([child with { Plan = null }]).Cost);
    }

    private static SqlScopedNumericCell Original(string? nativeFormula,
        SqlPositionNumericField field = SqlPositionNumericField.Quantity, double? value = 6d, bool component = false,
        Guid? epoch = null, long positionId = 15, long systemId = 14, long parentId = 16)
    {
        // Only construct the SqlDataReader-backed identity synthetically; the
        // real command, canonical formula, receipt, and inverse are used.
        var basis = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(basis, value);
        Set(nameof(basis.Schema32Fixture), true);
        Set(nameof(basis.ProtocolEpoch), epoch ?? Guid.NewGuid());
        Set(nameof(basis.ContractId), 12L);
        Set(nameof(basis.ObjectId), 13L);
        Set(nameof(basis.SystemId), systemId);
        Set(nameof(basis.PositionId), positionId);
        Set(nameof(basis.Field), "note");
        Set(nameof(basis.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(basis.Unit), SqlWriteValue.From("шт"));
        Set(nameof(basis.CatalogId), SqlWriteValue.From(null));
        Set(nameof(basis.Form), SqlWriteValue.From(null));
        if (component)
        {
            Set(nameof(basis.ParentId), parentId);
            Set(nameof(basis.ComponentNumeric), true);
        }
        return new(basis, field, SqlWriteValue.From(value), SqlWriteValue.From(nativeFormula));
    }

    [Fact]
    public void DirectAreaClearMovesTheOnlyPersistedRowProofBehindTheProvisionalJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var executor = File.ReadAllText(Path.Combine(db, "SqlWriteExecutor.cs"));
        Assert.Contains("SqlPurchasePriceKeyCommand { RequiresOwnedAreaClearJournalProof: true })", executor);
        var writer = File.ReadAllText(Path.Combine(db, "SqlPurchasePriceWriteSql.cs"));
        var slice = writer.IndexOf("var finalRead = terminalInput", StringComparison.Ordinal);
        var truncate = writer.IndexOf("sql.Length = finalReadStart;", StringComparison.Ordinal);
        var readOutput = writer.IndexOf("sql.AppendLine(\"SELECT id,bp FROM @actual;\");", StringComparison.Ordinal);
        var preimage = writer.IndexOf("!witness.Matches(reader, 1, change.Expected)", StringComparison.Ordinal);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var terminal = writer.IndexOf("replay + finalRead", StringComparison.Ordinal);
        Assert.True(slice >= 0 && truncate > slice && readOutput > truncate &&
            preimage > readOutput && journal > preimage && terminal > journal);
        Assert.Contains("ManualAreaReceiptEligibility", writer[..slice]);
        Assert.Contains("!witness.Matches(reader, 2, afterPrice)", writer[terminal..]);
    }

    [Theory]
    [InlineData(null, "1*6", SqlPositionNumericField.WorkPrice, true, true, true)]
    [InlineData("null", "1*6", SqlPositionNumericField.WorkPrice, true, true, true)]
    [InlineData("\"=1*6\"", "1*6", SqlPositionNumericField.WorkPrice, true, true, true)]
    [InlineData(null, "1*6", SqlPositionNumericField.WorkPrice, false, true, false)]
    [InlineData(null, "1*6", SqlPositionNumericField.WorkPrice, true, false, false)]
    [InlineData(null, "6", SqlPositionNumericField.WorkPrice, true, true, true)]
    [InlineData(null, "1*6", SqlPositionNumericField.PurchasePrice, true, true, true)]
    [InlineData(null, "1*6", SqlPositionNumericField.SalePrice, true, true, true)]
    public void EstimateFormulaGroupsAndClearsCarryTheJournalWitnessAndOwnInverse(string? native, string input,
        SqlPositionNumericField field, bool estimate, bool editor, bool journal)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var first = Original(native, field, epoch: epoch);
        // Same displayed section-independent group, including an unchanged member.
        var second = Original("\"=1*6\"", field, epoch: epoch, positionId: 17, systemId: 18);
        var rows = new[] { first, second };
        var key = GmcSmeta.Core.Domain.EstimateGroups.Key("Фланец", "шт");
        var group = SqlCostGroupOriginal.FromOwnedEstimate(rows, key);
        var groupId = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        SqlPurchasePriceKeyCommand Prepare(SqlCostGroupOriginal witness) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, rows, Guid.NewGuid(), session,
                rows.ToDictionary(row=>row.PositionId,_=>input), groupId, witness, requireInEstimate: estimate,
                formulaCreationFromEstimateEditor: editor);
        var command = Prepare(group);
        var changed = command.Intent.Changes;
        Assert.Equal(journal,command.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(groupId,command.Intent.AtomicGroupId);
        Assert.Equal(4,changed.Count);
        Assert.Contains(group.Evidence,command.Intent.Expectations);
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(SqlCostGroupOriginal.FromOwnedEstimate(
            [first, Original(null, field, epoch: epoch, positionId: 19, systemId: 18)], key)));
        if (!journal) return;

        Assert.Throws<InvalidOperationException>(()=>command.Apply(null!,null!,command.Intent));
        if (input == "1*6")
            Assert.All(changed.Where(c=>c.Target.Id==second.PositionId), c=>Assert.Equal(c.Expected,c.Desired));
        else Assert.Null(changed.Single(c => c.Target.Id == second.PositionId &&
            c.Target.Field == SqlPositionNumericPolicy.FormulaTarget(field)).Desired.Value);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent,action.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        if (native is "\"=1*6\"")
        {
            Assert.All(changed,c=>Assert.Equal(c.Expected,c.Desired));
            Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,Confirm(command),Guid.NewGuid()));
            return;
        }
        var undo = command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(undo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Contains(group.Evidence,undo.Intent.Expectations);
        Assert.Equal(native,undo.Intent.Changes.Single(c=>c.Target.Id==first.PositionId && c.Target.Field==SqlPositionNumericPolicy.FormulaTarget(field)).Desired.Value);
        Assert.Equal(6d,undo.Intent.Changes.Single(c=>c.Target.Id==first.PositionId && c.Target.Field==SqlPositionNumericPolicy.Column(field)).Desired.Value);
        var redo = undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.True(redo.RequiresOwnedFormulaCreationJournalProof);
        Assert.Contains(group.Evidence,redo.Intent.Expectations);
        Assert.Equal(changed.ToArray(),redo.Intent.Changes.ToArray());
    }

    [Fact]
    public void EstimateSameWorkFormulaMovesTheExactGroupWitnessBehindTheJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var cells = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedCells.cs"));
        var grouped = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.FinancialGraph.cs"));
        Assert.Contains("var key = row.GroupKey;",grouped);
        Assert.Contains("PrepareScopedNumeric(field, inputs, cells!, nonce!, session, key, formulaCreationFromEstimateEditor: true)",grouped);
        Assert.Contains("if (!displayedMembers.SequenceEqual(ids)) throw new SqlWriteDependencyException",grouped);
        var command = File.ReadAllText(Path.Combine(db, "SqlPurchasePriceKeyCommand.cs"));
        var physical = File.ReadAllText(Path.Combine(db, "SqlPurchasePriceWriteSql.cs"));
        Assert.Contains("RequiresOwnedFormulaCreationJournalProof && displayGroup?.Mode == SqlCostGroupMode.EstimateSame", command);
        var groupProofStart = physical.IndexOf("var groupedOwnedEstimateFormula = directFormulaJournalProof",StringComparison.Ordinal);
        var groupProofEnd = physical.IndexOf("var preparedSaleGroup",groupProofStart,StringComparison.Ordinal);
        Assert.True(groupProofStart >= 0 && groupProofEnd > groupProofStart);
        var groupProof = physical[groupProofStart..groupProofEnd];
        Assert.Contains("terminalGroup is { Mode: SqlCostGroupMode.EstimateSame, IsOwnedEstimateColor: false }",groupProof);
        Assert.Contains("field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.WorkPrice)",groupProof);
        Assert.Contains("intent.AtomicGroupId is not null && edits.Count >= 2",groupProof);
        Assert.Contains("edits.All(edit => edit.Original.Identity is { Schema32Fixture: true, ParentId: null, ComponentNumeric: false })",groupProof);
        var read = physical.IndexOf("else if (groupedOwnedEstimateFormula)",StringComparison.Ordinal);
        var componentRead = physical.IndexOf("else if (componentNumeric)",read,StringComparison.Ordinal);
        Assert.True(read >= 0 && componentRead > read);
        var groupRead = physical[read..componentRead];
        Assert.Contains("sql.Append(field == SqlPositionNumericField.WorkPrice",groupRead);
        Assert.Contains("c.smr_mode COLLATE Latin1_General_100_BIN2=N'pos' AND DATALENGTH(c.smr_mode)=DATALENGTH(N'pos')",groupRead);
        // The EstimateSame financial group contains roots only, unlike
        // direct components' separate CostText receipt admission.
        Assert.Contains("SqlPlainPositionRead.PlainOwnedRootReceiptEligibility",groupRead);
        Assert.DoesNotContain("CostTextReceiptEligibility",groupRead);
        var journal = physical.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("replay + finalRead + terminalGroup!.BindCurrent(cmd)",physical[journal..]);
        Assert.Contains("terminalGroup!.ReadCurrentResult(reader)",physical[journal..]);
        Assert.Contains("|| directFormulaJournalProof)",physical);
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
        var grouped = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.FinancialGraph.cs"));
        Assert.Contains("var key = row.GroupKey;",grouped);
        Assert.Contains("PrepareScopedNumeric(field, inputs, cells!, nonce!, session, key, formulaCreationFromEstimateEditor: true)",grouped);
        Assert.Contains("if (!displayedMembers.SequenceEqual(ids)) throw new SqlWriteDependencyException",grouped);
        foreach (var other in new[] { "Materials", "CostSummary", "Work" })
            Assert.DoesNotContain("formulaCreationFromEstimateEditor",
                File.ReadAllText(Path.Combine(app, $"EstimateView.{other}.cs")));
        var executor = File.ReadAllText(Path.Combine(db, "SqlWriteExecutor.cs"));
        var command = File.ReadAllText(Path.Combine(db, "SqlPurchasePriceKeyCommand.cs"));
        var physical = File.ReadAllText(Path.Combine(db, "SqlPurchasePriceWriteSql.cs"));
        Assert.Contains("SqlPurchasePriceKeyCommand { RequiresOwnedFormulaCreationJournalProof: true }", executor);
        Assert.Contains("FixtureNonce, materialsPriceClear, formulaCreationHistory: true", command);
        Assert.Contains("directFormulaJournalProof: RequiresOwnedFormulaCreationJournalProof", command);
        var journal = physical.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var proof = physical.IndexOf("cmd.CommandText = terminalGroup is null ? replay + finalRead", StringComparison.Ordinal);
        Assert.True(journal >= 0 && proof > journal);
        var summaryWork = physical.IndexOf("else if (independentSummaryMarkup || summaryWorkDirect || summarySaleGroup && field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell))",StringComparison.Ordinal);
        var directRoot = physical.IndexOf("else if (preparedPurchaseGroup || preparedSaleGroup || summarySaleGroup || directEstimateRoot || clipboardPrice || materialsPriceClear && terminalGroup is null)",StringComparison.Ordinal);
        var directMaterials = physical.IndexOf("else if (directMaterialsPrice)",directRoot,StringComparison.Ordinal);
        Assert.True(summaryWork >= 0 && directRoot > summaryWork && directMaterials > directRoot && directMaterials < journal);
        Assert.Contains("SqlPlainPositionRead.IndependentSummaryWorkReceiptEligibility", physical[summaryWork..directRoot]);
        Assert.Contains("SqlPlainPositionRead.PlainOwnedRootReceiptEligibility", physical[directRoot..directMaterials]);
        Assert.Contains("var exactPreimageFormula = directMaterialsPrice || directEstimateRoot", physical[..journal]);
        Assert.Contains("var verifyAreaRole = preparedGroupMoney || directEstimateRoot ||", physical[..journal]);
        Assert.Contains("|| directFormulaJournalProof)", physical);
    }
}
