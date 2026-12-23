using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class RetainedSummaryPlainProbeTests
{
    private static CostSummaryRow Root(long id, long? procurement, bool known = true) =>
        new(id, 1, "Строка", "шт", 2m, "", 0m, 0m, 0m, 0m, false, false, false, false,
            1.005m, 12.345m, null, null, false, 1.005m, false, false)
        { ProcurementIdentityKnown = known, NativeProcurementId = procurement };

    [Theory]
    [InlineData("kp")]
    [InlineData("main")]
    [InlineData("dop")]
    public void UnchangedTotalsOpeningEliminatesTenEmptyKeyedBatchesButLaterJournalDoesNot(string kind)
    {
        using var conn = new SqlConnection("Server=A;Database=B;Integrated Security=true");
        var terms = new ContractTotals(7, kind, "", 0, 0, 0, 0, 0, 0, 0);
        var roots = Enumerable.Range(1, 2500).Select(id => Root(id, kind == "kp" ? 3000L + id : null)).ToList();
        var raw = new CostSummaryData([], roots, [], [], 0) { Origin = CostSummaryOrigin.From(conn,7), DocumentTotals = terms };
        var data = SqlServerCostSummary.FinalizePrivateSummaryRows(roots,default,openingBounds:true)!.Attach(raw);
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 100, 1, 2);
        var kinds = new HashSet<string> { SqlPurchasePriceKeyCommand.FixtureKind };
        var current = new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor, kinds, false, false);
        var publication = new SqlServerCostTotals.OwnedTotals(new([],0,false,0,0,0,false,true),null,cursor,kinds,false)
        { Document=terms, Opening = new("owner",data,new TagRules(),null) };

        var source = publication.BorrowSummary(conn,"owner",7,false,current);
        Assert.NotNull(source);
        var skip = new SqlServerCostSummary.PlainProbeExclusions();
        var candidates = source!.Data.Rows.Select(r => SqlServerCostSummary.PlainProbeExclusions.ObserveCandidate(r,skip)).ToArray();
        Assert.Equal(10, candidates.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Count());
        Assert.Empty(skip.Remaining(candidates,kind).Chunk(SqlNoteWriteBaseline.MaxRefreshPositions));
        Assert.Same(data,source.Data);
        Assert.Equal(24.69m,source.Data.Rows[0].MSell);
        Assert.Equal(2.01m,source.Data.Rows[0].MCost);
        Assert.Null(publication.BorrowSummary(conn,"owner",7,false,
            current with { Cursor = new(cursor.ProtocolEpoch,101,1,2) }));
    }

    [Fact]
    public void UnknownOrAbsentProcurementStillRequiresTheNativeProbe()
    {
        var skip = new SqlServerCostSummary.PlainProbeExclusions();
        CostSummaryRow[] rows = [Root(1,231),Root(2,null),Root(3,233,known:false),Root(4,0),Root(5,null)];
        var ids = rows.Select(r => SqlServerCostSummary.PlainProbeExclusions.ObserveCandidate(r,skip)).ToArray();
        Assert.Equal(new long[] {1,2,3,4,5},ids); // original pre-filter budget and validation
        Assert.Equal(new long[] {2,3,4,5},skip.Remaining(ids,"kp"));
        Assert.Equal(new long[] {2,3,4,5},skip.Remaining(ids,"unknown"));
    }
}
