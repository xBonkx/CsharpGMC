using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedFillWorkTests
{
    private static SqlWriteTarget P(long id, string field) => new(SqlWriteEntity.Position, id, field);
    private static SqlWriteTarget C(string field) => new(SqlWriteEntity.Contract, 77, field);
    private static FillWorkRatePlan.Row Row(long id, string key, long? catalog, double? work) =>
        new(id, key, catalog, work, true, "Система", key);

    private static (SqlFinancialGraphOriginal Original, SqlCatalogFillWorkSource Source) Sample(long? actLink = null,
        int rowsBeyond = 0)
    {
        var rows = new[] { Row(1, "x", 105, null), Row(2, "y", 106, 0), Row(3, "x", 105, -2.25), Row(4, "z", 105, 11), Row(5, "w", 106, null) }
            .Concat(Enumerable.Range(0, rowsBeyond).Select(i => Row(i + 100, "y", 106, null))).ToArray();
        var values = new Dictionary<SqlWriteTarget, SqlWriteValue>
        {
            [new(SqlWriteEntity.Object, 9, "archived")] = SqlWriteValue.From(false),
            [C("stage_rest")] = SqlWriteValue.From(false),
            [C("smr_mode")] = SqlWriteValue.From("pos"),
            [new(SqlWriteEntity.System, 8, "contract_id")] = SqlWriteValue.From(77L)
        };
        foreach (var row in rows)
        {
            values.Add(P(row.Id, "stage_src"), SqlWriteValue.From(null));
            values.Add(P(row.Id, "system_id"), SqlWriteValue.From(8L));
            values.Add(P(row.Id, "work_price"), SqlWriteValue.From(row.Work));
            values.Add(P(row.Id, "formulas"), SqlWriteValue.From(""" { "work_price":"3*9", "qty":"10/2" } """));
        }
        if (actLink is not null) values.Add(new(SqlWriteEntity.ActLine, 5, "position_id"), SqlWriteValue.From(actLink));
        var identity = new SqlSectionIdentity(77, 9, Guid.NewGuid(), "", "kp", 91, null, null, "",
            null, null, null, false, true);
        return (new(Guid.NewGuid().ToString("N"), identity, new(77, values)), new(77, rows,
            new Dictionary<long, FillWorkRatePlan.Source> { [105] = new(70, 99), [106] = new(88, Math.BitIncrement(7d)) }));
    }

    [Fact]
    public void WholePacketKeepsBothSourceRulesNativeValuesFormulaAndOwnUndo()
    {
        var (original, source) = Sample();
        var session = Guid.NewGuid();
        var fill = SqlFinancialGraphCommand.CreateFillWork(original, source, Guid.NewGuid(), session)!;
        Assert.NotNull(fill);
        Assert.Equal(new long[] { 1, 5 }, fill.PositionIds.Order());
        Assert.Equal(SqlWriteValue.From(0d), fill.ExpectedGraph.Cells[P(2, "work_price")]);
        Assert.Equal(original.Graph.Cells[P(2, "formulas")], fill.ExpectedGraph.Cells[P(2, "formulas")]);
        Assert.Equal(SqlWriteValue.From(-2.25d), fill.ExpectedGraph.Cells[P(1, "work_price")]);
        Assert.Equal(SqlWriteValue.From(Math.BitIncrement(7d)), fill.ExpectedGraph.Cells[P(5, "work_price")]);
        Assert.Equal(SqlWriteValue.From("""{"qty":"10/2"}"""), fill.ExpectedGraph.Cells[P(5, "formulas")]);
        Assert.Equal(original.Graph.Cells[P(4, "work_price")], fill.ExpectedGraph.Cells[P(4, "work_price")]);
        Assert.Contains(fill.Intent.Expectations, x => x.Target == C("fill_work_source"));
        Assert.NotEmpty(SqlWriteExecutor.Prepare(fill.Intent, fill).ExecutionScope.Requests);
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand c, bool replay = false) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent, c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))),
            alreadyRecorded: replay);
        Assert.Throws<InvalidOperationException>(() => fill.CreateInverse(Guid.NewGuid(), Confirm(fill), Guid.NewGuid()));
        var undo = fill.CreateInverse(session, Confirm(fill, true), Guid.NewGuid());
        Assert.Equal(SqlWriteValue.From(null), undo.ExpectedGraph.Cells[P(1, "work_price")]);
        Assert.Equal(SqlWriteValue.From(0d), undo.ExpectedGraph.Cells[P(2, "work_price")]);
        Assert.Equal(SqlWriteValue.From(null), undo.ExpectedGraph.Cells[P(5, "work_price")]);
        Assert.Equal(original.Graph.Cells[P(2, "formulas")], undo.ExpectedGraph.Cells[P(2, "formulas")]);
        Assert.Contains(undo.Intent.Expectations, x => x.Target == C("fill_work_source"));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(fill.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Fact]
    public void AnySelectedActLinkOrOversizePacketRefusesTheWholeOperation()
    {
        foreach (var (original, source) in new[] { Sample(actLink: 5), Sample(rowsBeyond: 31) })
            Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateFillWork(original,
                source, Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void OwnWritesCannotChangeTheSourceWitnessButDonorIdOrderAndRawAmountCan()
    {
        var (_, source) = Sample();
        var blanks = new HashSet<long> { 1, 5 };
        var baseline = source.Evidence(blanks);
        var fill = source with { Rows = source.Rows.Select(x => blanks.Contains(x.Id) ? x with { Work = 77 } : x).ToArray() };
        Assert.Equal(baseline, fill.Evidence(blanks));
        Assert.NotEqual(baseline, (fill with { Rows = fill.Rows.Reverse().ToArray() }).Evidence(blanks));
        var latest = source.Latest.ToDictionary();
        latest[106] = latest[106] with { PositionId = 89 };
        Assert.NotEqual(baseline, (fill with { Latest = latest }).Evidence(blanks));
        latest[106] = new(88, 7d);
        Assert.NotEqual(baseline, (fill with { Latest = latest }).Evidence(blanks));
    }

    [Fact]
    public void AnEmptyPlanDoesNotCreateAnIntentAndNativeMixedUpNullZeroFailsClosed()
    {
        var (original, source) = Sample();
        var noMatch = source with { Rows = [Row(1, "z", null, null)], Latest = new Dictionary<long, FillWorkRatePlan.Source>() };
        Assert.Null(SqlFinancialGraphCommand.CreateFillWork(original, noMatch, Guid.NewGuid(), Guid.NewGuid()));
        var stale = source with { Rows = source.Rows.Select(row => row.Id == 2 ? row with { Work = null } : row).ToArray() };
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateFillWork(original,
            stale, Guid.NewGuid(), Guid.NewGuid()));
    }
}
