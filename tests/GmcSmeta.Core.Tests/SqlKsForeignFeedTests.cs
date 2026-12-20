using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKsForeignFeedTests
{
    [Fact]
    public void ActAndOverviewIdlePollsAskTheirExistingSnapshotToProveForeignChanges()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var act = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/ActsEditorView.Loading.cs"));
        var overview = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlKsGroupCommand.cs"));
        Assert.Contains("mayReuse && linked is null", act);
        Assert.Contains("SqlKsForeignFeed.CanReuse", act);
        Assert.Contains("SqlKsForeignFeed.CanReuse", overview);
        Assert.Contains("retainedDisplayed:retainedDisplayed", overview);
    }

    private readonly Guid _epoch = Guid.NewGuid();
    private SqlWriteFeedCursor Cursor(long version) => new(_epoch, version, 1, 21);

    private SqlWriteNotification Change(long id, string field, SqlWriteEntity entity = SqlWriteEntity.Act,
        long version = 11) =>
        new(Guid.NewGuid(), Guid.NewGuid(), _epoch, new string('A', 64), version, [new(entity, id, field)]);

    [Fact]
    public void ReusesOnlyAfterProofForEveryDistinctActInTheCompleteWindow()
    {
        var change = new SqlWriteFeedPage(Cursor(11), [
            Change(7, "smr_amount"), Change(7, "pnr_amount"), Change(8, "transport_amount"),
            Change(9, "snapshot", SqlWriteEntity.Trash)]);
        Assert.True(SqlKsForeignFeed.CanReuse(Cursor(10), change, ids => ids.SetEquals([7L, 8L])));
        Assert.False(SqlKsForeignFeed.CanReuse(Cursor(10), change, ids => !ids.Contains(8)));
        Assert.True(SqlKsForeignFeed.CanReuse(Cursor(10), new(Cursor(11), []), _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(SqlWriteEntity.Act, "date")]
    [InlineData(SqlWriteEntity.Act, "signed")]
    [InlineData(SqlWriteEntity.Act, "exists")]
    [InlineData(SqlWriteEntity.Act, "unknown_field")]
    [InlineData(SqlWriteEntity.ActLine, "qty")]
    [InlineData(SqlWriteEntity.Contract, "agreement_id")]
    [InlineData(SqlWriteEntity.Agreement, "ks3_explicit")]
    public void MixedOrUnknownTargetsForceTheFullReadEvenIfOtherActWasForeign(SqlWriteEntity entity, string field)
    {
        var mixed = new SqlWriteFeedPage(Cursor(11), [Change(7, "smr_amount"), Change(7, field, entity)]);
        Assert.False(SqlKsForeignFeed.CanReuse(Cursor(10), mixed, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void ExpiredPartialOversizedOrWrongGenerationWindowCannotReuse()
    {
        var partial = new SqlWriteFeedCursor(_epoch, 10, 1, 21, 12, 11, Guid.NewGuid());
        var wrong = new SqlWriteFeedCursor(Guid.NewGuid(), 11, 1, 21);
        var pages = new SqlWriteFeedPage[] {
            new(Cursor(11), [], reason: "CursorExpired"),
            new(partial, [Change(17, "smr_amount")], more: true),
            new(wrong, []),
            new(Cursor(11), [Change(17, "smr_amount", version: 12)]),
            new(Cursor(11), Enumerable.Range(1, 129).Select(id => Change(id, "smr_amount")))
        };
        foreach (var page in pages)
            Assert.False(SqlKsForeignFeed.CanReuse(Cursor(10), page, _ => throw new InvalidOperationException()));
    }
}
