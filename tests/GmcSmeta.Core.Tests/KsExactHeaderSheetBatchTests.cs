using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsExactHeaderSheetBatchTests
{
    private static DataTable Shape(int fields)
    {
        var table = new DataTable();
        for (int i = 0; i < fields; i++) table.Columns.Add("c" + i, typeof(object));
        return table;
    }

    private static DataTable Header(int count = 1, long contract = 7)
    {
        var t = Shape(23);
        for (int i = 0; i < count; i++)
        {
            var cells = Enumerable.Repeat<object>(DBNull.Value, 23).ToArray();
            cells[0] = 9L; cells[1] = contract; cells[2] = "A";
            cells[3] = new DateTime(2026, 1, 15);
            cells[6] = true; cells[7] = true; cells[8] = 2.125d;
            cells[17] = 0.123456789d; cells[19] = 1001L;
            t.Rows.Add(cells);
        }
        return t;
    }

    [Fact]
    public void GuardedBatchKeepsPhysicalActStagePredicateAndBothSheetQueriesAfterExactlyOneHeader()
    {
        var sheet = SqlServerActs.KnownActSheetQuery(false);
        var sql = SqlServerActs.KnownActSheetQuery(true);
        Assert.StartsWith("SELECT s.id, s.name", sheet);
        Assert.EndsWith(SqlServerActs.ActSheetPositionsQuery(), sheet);
        var guard = sql.IndexOf("; IF @@ROWCOUNT = 1 BEGIN ", StringComparison.Ordinal);
        Assert.True(guard > 0);
        Assert.Contains("WHERE a.id=@act AND a.contract_id=@cid", sql[..guard]);
        Assert.Contains(SqlServerActs.InvalidActLinesPredicate, sql[..guard]);
        Assert.Contains("ss.contract_id=c.stage_of AND sy.stage_sys_src=ss.id", sql[..guard]);
        Assert.EndsWith("BEGIN " + sheet + "; END", sql);
    }

    [Fact]
    public void ExactHeaderRetainsSignedLockMoneyAndOrderedSystemsPositions()
    {
        var systems = Shape(3);
        systems.Rows.Add(42L); systems.Rows.Add(14L);
        var positions = Shape(17);
        positions.Rows.Add(102L); positions.Rows.Add(99L);
        using var r = new DataTableReader([Header(), systems, positions]);
        var read = new List<long>();
        void Consume(IDataReader rows) { while (rows.Read()) read.Add(rows.GetInt64(0)); }
        var details = SqlServerActs.ReadKnownSheetResults(r, true, 9, 7, default, Consume, Consume);
        Assert.NotNull(details);
        Assert.True(details!.Signed && details.ContractLocked);
        Assert.Equal(2.125m, details.Smr);
        Assert.Equal(0.123456789m, details.DiscountPercent);
        Assert.Equal(1001L, details.ManualTotalCents);
        Assert.Equal(details.Date, details.PeriodFrom);
        Assert.Equal(new long[] { 42,14,102,99 }, read);
    }

    [Theory]
    [InlineData(0,7,9)]
    [InlineData(2,7,9)]
    [InlineData(1,8,9)]
    [InlineData(1,7,10)]
    public void WrongMissingOrAmbiguousHeaderNeverReachesSheet(int count, int owner, int act)
    {
        using var r = new DataTableReader([Header(count, owner), Shape(3), Shape(17)]);
        var visits = 0;
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerActs.ReadKnownSheetResults(r, true,
            act, 7, default, _ => visits++, _ => visits++));
        Assert.Equal(0, visits);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void MissingSwappedShortAndExtraSetsCannotPublish(int flaw)
    {
        DataTable[] sets = flaw switch
        {
            0 => [Header(), Shape(3)],
            1 => [Header(), Shape(17), Shape(3)],
            2 => [Header(), Shape(3), Shape(16)],
            _ => [Header(), Shape(3), Shape(17), Shape(1)]
        };
        using var r = new DataTableReader(sets);
        Assert.Throws<InvalidOperationException>(() => SqlServerActs.ReadKnownSheetResults(r, true,
            9, 7, default, _ => { }, _ => { }));
    }

    [Fact]
    public void CancellationBetweenResultsNeverVisitsPositions()
    {
        using var cts = new CancellationTokenSource();
        using var r = new DataTableReader([Header(), Shape(3), Shape(17)]);
        var visits = 0;
        Assert.Throws<OperationCanceledException>(() => SqlServerActs.ReadKnownSheetResults(r, true,
            9, 7, cts.Token, _ => cts.Cancel(), _ => visits++));
        Assert.Equal(0, visits);
    }
}
