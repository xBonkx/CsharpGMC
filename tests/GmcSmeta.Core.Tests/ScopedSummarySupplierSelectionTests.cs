using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummarySupplierSelectionTests
{
    [Fact]
    public void WholeExplicitSelectionUsesOnePreparedCommandAndNoLegacyFallback()
    {
        var menu = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("CaptureScopedSummarySupplierSelection(selection)", menu);
        Assert.Contains("await ApplyScopedSummarySupplierSelectionAsync(batch, hit, MenuOwnerCurrent)", menu);
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("ApplyScopedSummarySupplierSelectionAsync(", source);
        var route = source.Split("private async Task ApplyScopedSummarySupplierSelectionAsync(")[1];
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(SummaryGrid, rows, hit)", route);
        Assert.Contains("window is { IsLoaded: true, IsVisible: true }", route);
        Assert.DoesNotContain("IsActive:", route);
        Assert.Contains("MessageBoxResult.No", route);
        Assert.Contains("SelectedOriginal.Matches(", route);
        Assert.Contains("SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(", route);
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", route);
        Assert.Single(route.Split("await SubmitScopedCellAsync(").Skip(1));
        Assert.DoesNotContain("QueueSummaryCellAsync", route);
        Assert.DoesNotContain("ReassignByName", route);
    }

    [Fact]
    public void WriterChecksEverySummaryLeafBeforeDmlAndThroughTheNativeReceiptReader()
    {
        var source = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("AssignOwnedSummarySupplierSelection(", source);
        Assert.Contains("rows.Select(row => new SqlWriteExpectation(new(SqlWriteEntity.Position,", source);
        Assert.Contains("WHERE parent_id IN (", source);
        Assert.Contains("RequireSummaryLeaves(connection, transaction, token);", source.Split("ReadRequestReceiptValues(")[1]);
        Assert.Contains("RequireSummaryLeaves(connection, transaction, default);", source.Split("public void Validate(")[1]);
        var apply = source.Split("private SqlWriteReceipt ApplyCore(")[1];
        Assert.True(apply.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal) <
            apply.IndexOf("ReadRequestReceiptValues(", StringComparison.Ordinal));
        Assert.Contains("reverse, materialInvoiceFact, summaryLeaves", source);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedPriorSuppliersAndSourcesHaveOneExactOwnInverse(bool assign)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        SqlProcurementFieldOriginal Original(long pos, long? supplier, string source,
            long? parent = null, bool locked = false, string form = "kp")
        {
            var readerData = new System.Data.DataTable();
            readerData.Columns.Add("epoch", typeof(Guid));
            readerData.Columns.Add("system", typeof(long));
            readerData.Columns.Add("obj", typeof(long));
            readerData.Columns.Add("name", typeof(string));
            readerData.Columns.Add("unit", typeof(string));
            readerData.Columns.Add("catalog", typeof(long));
            readerData.Columns.Add("note", typeof(string));
            readerData.Columns.Add("contract", typeof(string));
            readerData.Columns.Add("systemname", typeof(string));
            readerData.Columns.Add("form", typeof(string));
            readerData.Rows.Add(epoch, 8L, 9L, "Труба " + pos, "м", 4L, "", "КП", "Система", form);
            using var reader = readerData.CreateDataReader();
            Assert.True(reader.Read());
            var identity = new SqlNoteWriteBaseline(reader, 1, pos, schema32Fixture: true);
            return new(identity, pos + 20, SqlProcurementField.Supplier, SqlWriteValue.From(supplier),
                SqlWriteValue.From(source), supplier is null ? null : "Прежний", nativeParentId: parent,
                materialSupplier: true, documentLocked: locked);
        }
        var rows = new[] { Original(2, null, "shop"), Original(3, 13, "buy") };
        var selected = assign ? new SqlSupplierChoice(15, "Новый поставщик", epoch) : null;
        SqlProcurementFieldCommand Build(params SqlProcurementFieldOriginal[] input) =>
            SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce, input, operation, session, selected, group);
        var command = Build(rows);
        Assert.Equal(group, command.Intent.AtomicGroupId);
        Assert.Equal(new long[] { 2, 3 }, LeafIds(command));
        Assert.Equal(new[] { "shop", "buy" }, command.Intent.Changes.Where(c => c.Target.Field == "source")
            .Select(c => Assert.IsType<string>(c.Desired.Value)).ToArray());
        Assert.NotEqual(command.Intent.RequestFingerprint, SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            rows, operation, session, selected, group, []).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0]));
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0], Original(3, 13, "buy", parent: 50)));
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0], Original(3, 13, "buy", locked: true)));
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0], Original(3, 13, "buy", form: "foreign")));
        Assert.Throws<ArgumentException>(() => Build(rows[0], rows[0]));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Equal(group, inverse.Intent.AtomicGroupId);
        Assert.Equal(new long[] { 2, 3 }, LeafIds(inverse));
        Assert.Equal(new object?[] { null, 13L }, inverse.Intent.Changes.Where(c => c.Target.Field == "supplier_id")
            .Select(c => c.Desired.Value).ToArray());
        Assert.All(inverse.Intent.Changes.Where(c => c.Target.Field == "source"),
            c => Assert.Equal(c.Expected, c.Desired));

        static long[] LeafIds(SqlProcurementFieldCommand command) => command.Intent.Expectations
            .Where(e => e.Target.Field == "summary_supplier_leaf").Select(e => e.Target.Id).Order().ToArray();
    }

}
