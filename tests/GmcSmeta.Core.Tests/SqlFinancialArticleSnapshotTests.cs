using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFinancialArticleSnapshotTests
{
    private static SqlWriteFeedCursor Cursor() => new(Guid.NewGuid(), 10, 2, 1);

    private static SqlWriteFeedPage Page(SqlWriteFeedCursor cursor, params SqlWriteTarget[] targets)
    {
        var next = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 11, cursor.TrackingStartVersion, cursor.JournalTableObjectId);
        return new(next, [new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(), cursor.ProtocolEpoch,
            new string('A', 64), 11, targets)]);
    }

    [Fact]
    public void CompleteWindowAcceptsOnlyInternalArticlesAndNonfinancialNotes()
    {
        var cursor = Cursor();
        Assert.True(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, Page(cursor,
            new(SqlWriteEntity.Contract, 7, "transport_cost"),
            new(SqlWriteEntity.Contract, 8, "reserve_cost"),
            new(SqlWriteEntity.Position, 9, "note"),
            new(SqlWriteEntity.Procurement, 10, "note"))));
        Assert.True(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(cursor, [])));
    }

    [Theory]
    [InlineData(SqlWriteEntity.Position, "purchase_price")]
    [InlineData(SqlWriteEntity.Position, "qty")]
    [InlineData(SqlWriteEntity.Position, "cost_note")]
    [InlineData(SqlWriteEntity.Procurement, "cost_price")]
    [InlineData(SqlWriteEntity.Procurement, "supplier_id")]
    [InlineData(SqlWriteEntity.Contract, "smr_amount")]
    [InlineData(SqlWriteEntity.Contract, "locked")]
    [InlineData(SqlWriteEntity.Contract, "discount_percent")]
    public void AnyDependentTargetForcesFullRefresh(SqlWriteEntity entity, string field)
    {
        var cursor = Cursor();
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor,
            Page(cursor, new(SqlWriteEntity.Contract, 7, "pnr_cost"), new(entity, 9, field))));
    }

    [Fact]
    public void PartialOrStaleWindowCannotPublishFinancialSnapshot()
    {
        var cursor = Cursor();
        var partial = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 10, 2, 1, 12, 11, Guid.NewGuid());
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(partial, [], more: true)));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(partial, Page(partial, new(SqlWriteEntity.Contract, 7, "pnr_cost"))));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(new SqlWriteFeedCursor(cursor.ProtocolEpoch, 9, 2, 1), [])));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(new SqlWriteFeedCursor(cursor.ProtocolEpoch, 11, 3, 1), [])));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(Cursor(), [])));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(cursor, [], reason: "GuardChanged")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(cursor, []), cts.Token));
    }

    [Fact]
    public void CanonicalArticleLayoutRetainsOrderAndDistinguishesNullTransportFromZero()
    {
        var extra = new List<(string Name, decimal Cost, decimal Sell, string Kind)> {
            ("Прочие затраты на монтаж", 7m, 0m, "works"), ("Куплено вне КП", 8m, 0m, "mat")
        };
        var notes = new List<string>();
        CostArticleProjection.Append(extra, notes, 0m, 20m, null, 30m, 2m, 0m, 3m);
        Assert.Equal(new[] { "works", "mat", "pnr", "consumables", "reserve", "trans" }, extra.Select(e => e.Kind));
        Assert.Equal((0m, 20m), (extra[2].Cost, extra[2].Sell));
        Assert.Equal((0m, 30m), (extra[^1].Cost, extra[^1].Sell));
        Assert.Equal(CostArticleProjection.MissingTransportNote, Assert.Single(notes));
        extra.Clear(); notes.Clear();
        CostArticleProjection.Append(extra, notes, null, 0m, 0m, 30m, null, null, null);
        Assert.Equal("trans", Assert.Single(extra).Kind);
        Assert.Empty(notes);
        Assert.Null(CostArticleProjection.DisplayCost(null));
        Assert.Null(CostArticleProjection.DisplayCost(0m));
        Assert.Equal(1.234m, CostArticleProjection.DisplayCost(1.234m));
    }

    [Fact]
    public async Task CancelledFinancialBootstrapDoesNotOpenSql()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlFinancialArticleSnapshot.CaptureAsync("must not connect", 7, cts.Token));
    }
}
