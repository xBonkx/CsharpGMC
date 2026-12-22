using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class RepeatedEstimateNumberSeriesTests
{
    private readonly Guid session = Guid.NewGuid(), epoch = Guid.NewGuid();

    private SqlWriteReceipt Make(string field, double before, double after, string? expression = null)
    {
        var intent = new SqlWriteIntent(Guid.NewGuid(), session, SqlPurchasePriceKeyCommand.CommandKind, [
            new(new(SqlWriteEntity.Position, 42, field), SqlWriteValue.From(before), SqlWriteValue.From(after)),
            new(new(SqlWriteEntity.Position, 42, "formula_" + field), SqlWriteValue.From(null), SqlWriteValue.From(expression))
        ], protocolEpoch: epoch);
        return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
    }

    [Fact]
    public void MixedQuantityAndPriceUseEveryJournalEventButOnlyLastNativeValuePerCell()
    {
        var qty = Make("qty", 1, 3);
        var price = Make("price", 10, 12.5);
        var next = Make("qty", 3, 4);
        SqlWriteReceipt[] fifo = [qty, price, next];
        Assert.True(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session, fifo, [next, price]));
        var basis = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var page = new SqlWriteFeedPage(new(epoch, 13, 1, 7), fifo.Select((r, i) =>
            SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r, epoch),
                r.OperationId, session, epoch, r.RequestFingerprint, 11 + i)));
        Assert.True(page.ProvesCellWrites(basis, fifo));
        Assert.False(page.ProvesCellWrites(basis, [price, next]));
        Assert.False(page.ProvesCellWrites(basis, [Make("qty", 1, 3), price, next]));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session, fifo, [qty, price]));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session, fifo, [next]));
    }

    [Fact]
    public void StaleRepeatedBasisUnknownOperationAndFormulaFallBackToFullRead()
    {
        var qty = Make("qty", 1, 3);
        var stale = Make("qty", 1, 4);
        var formula = Make("qty", 3, 4, "=2+2");
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session, [qty, stale], [stale]));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session, [qty, qty], [qty]));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session, [qty, formula], [formula]));
        var next = Make("qty", 3, 4);
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(Guid.NewGuid(), [qty, next], [next]));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session, [qty, next], [Make("qty", 3, 4)]));
    }
}
