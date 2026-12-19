using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMaterialsPlannedPurchaseTests
{
    private static SqlWriteTarget P(string field) => new(SqlWriteEntity.Position, 3, field);
    private static (SqlFinancialGraphOriginal Graph, SqlMaterialMarkupOriginal Row) Original(
        long? procurement, double? actual, double? plan = null)
    {
        Guid epoch = Guid.NewGuid();
        var identity = new SqlSectionIdentity(1,9,epoch,"","kp",12,null,null,"",null,null,null,false,true,null);
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>
        {
            [P("name")] = SqlWriteValue.From("Example"),
            [P("unit")] = SqlWriteValue.From("pcs"),
            [P("system_id")] = SqlWriteValue.From(2L),
            [P("parent_id")] = SqlWriteValue.From(null),
            [P("stage_src")] = SqlWriteValue.From(null),
            [P("out_of_kp")] = SqlWriteValue.From(false),
            [P("purchase_price")] = SqlWriteValue.From(plan),
            [P("price")] = SqlWriteValue.From(9d),
            [P("formulas")] = SqlWriteValue.From(" { \"price\":\"=3*3\" } "),
            [new(SqlWriteEntity.System,2,"contract_id")] = SqlWriteValue.From(1L),
        };
        var native = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true);
        Set(nameof(native.ProtocolEpoch), epoch);
        Set(nameof(native.ContractId), 1L);
        Set(nameof(native.ObjectId), 9L);
        Set(nameof(native.SystemId), 2L);
        Set(nameof(native.PositionId), 3L);
        Set(nameof(native.Field), "note");
        Set(nameof(native.Name), cells[P("name")]);
        Set(nameof(native.Unit), cells[P("unit")]);
        Set(nameof(native.CatalogId), SqlWriteValue.From(null));
        Set(nameof(native.Form), SqlWriteValue.From(""));
        return (new(Guid.NewGuid().ToString("N"), identity, new(1, cells)),
            new(new(native, cells[P("price")], cells[P("formulas")], SqlPositionNumericField.SalePrice),
                new(native, cells[P("purchase_price")], cells[P("formulas")], SqlPositionNumericField.PurchasePrice),
                procurement, SqlWriteValue.From(actual)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(71L, 0d)]
    public void CompanyBearingUnsignedRootKeepsExactPlanAndProcurementAcrossHistory(long? procurement, double? plan)
    {
        var (graph,row) = Original(procurement, null, plan);
        Assert.True(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph, row));
        var session = Guid.NewGuid();
        var edit = SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(graph, row, "10.5", Guid.NewGuid(), session);
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = edit.CreateInverse(session, Confirm(edit), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        foreach (var command in new[] { edit, undo, redo })
        {
            Assert.Equal(3L, command.MaterialsPlannedPurchasePositionId);
            Assert.Contains(command.Intent.Expectations, w => w.Target == P("material_plan_procurement_id") &&
                w.Expected.MatchesNative(procurement));
            Assert.True(command.MatchesMaterialsPlannedPurchaseFact(row));
            Assert.False(command.MatchesMaterialsPlannedPurchaseFact(row with { Fact = SqlWriteValue.From(0d) }));
            Assert.False(command.MatchesMaterialsPlannedPurchaseFact(row with { ProcurementId = (procurement ?? 71L) + 1 }));
            Assert.False(command.MatchesMaterialsPlannedPurchaseFact(null));
            Assert.Throws<InvalidOperationException>(()=>command.Apply(null!, null!, command.Intent));
        }
        Assert.Equal(10.5d, edit.ExpectedGraph.Cells[P("purchase_price")].Value);
        Assert.Equal(graph.Graph.Cells[P("purchase_price")], undo.ExpectedGraph.Cells[P("purchase_price")]);
        Assert.Equal(graph.Graph.Cells[P("formulas")], undo.ExpectedGraph.Cells[P("formulas")]);
        Assert.Equal(edit.ExpectedGraph.Cells[P("purchase_price")], redo.ExpectedGraph.Cells[P("purchase_price")]);
        Assert.Equal(graph.Graph.Cells[P("price")], redo.ExpectedGraph.Cells[P("price")]);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(7d)]
    public void InvoiceEvenRealZeroForbidsEditingHiddenPlan(double fact)
    {
        var (graph,row) = Original(71, fact);
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph, row));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(
            graph, row, "10", Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void RefusesStaleNativePlanDifferentOwnerOrDocumentLock()
    {
        var (graph,row) = Original(71, null, 2d);
        var before = row.Plan;
        var stale = new SqlPurchasePriceOriginal(before.Identity, SqlWriteValue.From(Math.BitIncrement(2d)),
            before.Formulas, SqlPositionNumericField.PurchasePrice);
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph, row with { Plan = stale }));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(
            graph with { Identity = graph.Identity with { Locked = true } }, row));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(
            graph with { Identity = graph.Identity with { ObjectId = 122L } }, row));
    }

    [Theory]
    [InlineData(null, "missing", true)]
    [InlineData(71L, "missing", false)]
    [InlineData(71L, "one", true)]
    [InlineData(null, "one", false)]
    [InlineData(71L, "different", false)]
    [InlineData(71L, "zero", false)]
    [InlineData(71L, "duplicate", false)]
    public void PhysicalGuardNeverMistakesMissingRowForNullFact(long? expected, string fixture, bool pass)
    {
        using var rows = new DataTable();
        rows.Columns.Add("id", typeof(long));
        rows.Columns.Add("cost_price", typeof(double));
        if (fixture != "missing") rows.Rows.Add(fixture == "different" ? 73L : 71L,
            fixture == "zero" ? (object)0d : DBNull.Value);
        if (fixture == "duplicate") rows.Rows.Add(74L, DBNull.Value);
        using var reader = rows.CreateDataReader();
        var result = SqlFinancialGraphCommand.IsExactMaterialsPlannedPurchaseFact(reader, expected);
        Assert.Equal(pass, result);
    }
    [Fact]
    public void ParentReadbackRequiresExactProcurementWitnessInTheSameSnapshot()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.MaterialMarkup.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var entry = source.IndexOf("private static ScopedFinancialBasis? ReadScopedFinancialBasisForMarkupPublication(", StringComparison.Ordinal);
        Assert.True(entry >= 0);
        var body = source[entry..];
        var read = body.IndexOf("SqlMaterialMarkupOriginal.ReadCurrent(connection, transaction, contract, [id], snapshotRead: true)", StringComparison.Ordinal);
        var check = body.IndexOf("rows.Count != 1 || !plan.MatchesMaterialsPlannedPurchaseFact(rows[0])", StringComparison.Ordinal);
        var publish = body.IndexOf("return basis;", StringComparison.Ordinal);
        Assert.True(read >= 0 && check > read && publish > check);
        Assert.Contains("MaterialsPlannedPurchasePositionId: long id", body);
        Assert.Contains("catch (SqlWriteDependencyException) { return null; }", body);
        Assert.DoesNotContain("catch (Exception", body);
        Assert.DoesNotContain("catch (OperationCanceledException", body);

        var parent = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs"));
        Assert.Contains("Financial: ReadScopedFinancialBasisForMarkupPublication(conn, tx, nonce", parent);
        Assert.Contains("loaded.Financial is { } currentFinancial && financial.MatchesReadback(currentFinancial.Original)", parent);
    }
    [Theory]
    [InlineData("EstimateView.Materials.cs", "ScopedMaterialsCompanyQuantityBasis", "SubmitScopedMaterialsCompanyQuantityAsync", "FinancialPlan")]
    [InlineData("EstimateView.CostSummary.cs", "ScopedSummaryCompanyQuantityBasis", "SubmitScopedSummaryCompanyQuantityAsync", "SinglePlanOriginal")]
    public void TabKeepsQuantityPlanAndIdentityOnSeparateEditorRoutes(string file, string selectQuantity,
        string submitQuantity, string plan)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        string FileAt(string name) => Path.Combine(root!.FullName, "src/GmcSmeta.App", name);
        while (root is not null && !File.Exists(FileAt(file))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(FileAt(file));
        Assert.Contains("CompanyQuantityBasis = ", source);
        Assert.Contains(selectQuantity, source);
        Assert.Contains(submitQuantity, source);
        Assert.Contains(plan, source);
        Assert.Contains("CostTabIdentity", source);
        var quantity = File.ReadAllText(FileAt("EstimateView.CostCompanyQuantity.cs"));
        Assert.Contains("await Task.Run", quantity);
        Assert.Contains("SqlFinancialGraphCommand.CreateDirectCompanyQuantity", quantity);
        Assert.Contains("await SubmitScopedCellAsync(prepared,ids,name,\"qty\"", quantity);
        Assert.DoesNotContain("SaveSummaryCells", quantity);
    }
    [Fact]
    public void SummaryIndentForARegularSystemPositionDoesNotBlockIdentityInput()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.CostTabIdentity.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf("private SqlEstimateIdentityOriginal? SummaryCostTabIdentity", StringComparison.Ordinal);
        var end = source.IndexOf("private void QueueMaterialsCostTabIdentity", start, StringComparison.Ordinal);
        var approval = source[start..end];
        Assert.Contains("row.MemberIds is [var id] && id == row.PositionId", approval);
        Assert.Contains("!row.HasKids", approval);
        Assert.DoesNotContain("row.IsIndented", approval);
        var projection = File.ReadAllText(Path.Combine(root.FullName,
            "src/GmcSmeta.App/EstimateView.CostSummary.Projection.cs"));
        Assert.Contains("SummaryRowFromRec(records[i], markKinds, odd: false, indented: true)", projection);
    }
}
