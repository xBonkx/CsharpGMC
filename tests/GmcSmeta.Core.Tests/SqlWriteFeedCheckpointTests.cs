using System.Security.Cryptography;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteFeedCheckpointTests
{
    [Fact]
    public void AcceptedDisplayRequiresIdenticalCompletedVersionGenerationKindsAndRetention()
    {
        var epoch = Guid.NewGuid();
        var floor = new SqlWriteFeedCursor(epoch, 10, 2, 123);
        var equal = new SqlWriteFeedCursor(epoch, 10, 2, 123);
        IReadOnlySet<string> kinds = new HashSet<string> { "fixture32_a", "fixture32_b" };
        var checkpoint = new SqlFeedSnapshot.OwnedProjectionCheckpoint(equal,
            new HashSet<string>(kinds.Reverse()), false, false) { MinimumValidVersion = 10 };
        Assert.True(equal.IsSameCompletedCheckpoint(floor));
        Assert.True(checkpoint.MatchesDisplayFloor(floor,kinds));
        var later = new SqlWriteFeedCursor(epoch, 11, 2, 123);
        Assert.True(later.IsCompletedContinuationOf(floor)); // new authoritative result is allowed
        foreach (var other in new[] { later, new SqlWriteFeedCursor(epoch,9,2,123),
            new SqlWriteFeedCursor(Guid.NewGuid(),10,2,123), new SqlWriteFeedCursor(epoch,10,3,123),
            new SqlWriteFeedCursor(epoch,10,2,124), new SqlWriteFeedCursor(epoch,10,2,123,12,11,Guid.NewGuid()) })
        {
            Assert.False(other.IsSameCompletedCheckpoint(floor));
            Assert.False((checkpoint with { Cursor=other }).MatchesDisplayFloor(floor,kinds));
        }
        Assert.False(checkpoint.MatchesDisplayFloor(new(epoch,10,2,123,12,11,Guid.NewGuid()),kinds));
        Assert.False((checkpoint with { HistoryLost=true }).MatchesDisplayFloor(floor,kinds));
        Assert.False((checkpoint with { MinimumValidVersion=11 }).MatchesDisplayFloor(floor,kinds));
        Assert.False((checkpoint with { EnabledKinds=new HashSet<string>{ "fixture32_a" } }).MatchesDisplayFloor(floor,kinds));
        Assert.False((checkpoint with { EnabledKinds=new HashSet<string>{ "fixture32_a", "fixture32_b", "foreign" } }).MatchesDisplayFloor(floor,kinds));
        Assert.False(checkpoint.MatchesDisplayFloor(floor,null));
    }

    [Fact]
    public void ReconnectRejectsIncompatibleDisplayedAndObservedCursorsBeforeStartingSql()
    {
        var epoch = Guid.NewGuid();
        var displayed = new SqlWriteFeedCursor(epoch, 10, 2, 123);
        foreach (var observed in new SqlWriteFeedCursor[]
        {
            new(Guid.NewGuid(), 15, 2, 123),
            new(epoch, 15, 3, 123),
            new(epoch, 15, 2, 124),
            new(epoch, 10, 2, 123, 20, 15, Guid.NewGuid())
        })
        {
            // With a probe but no capability cache, reconnect still requires
            // both cursors to describe one completed journal generation.
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(null!, null!, default, displayed, observed));
        }
    }

    [Fact]
    public void ReconnectRejectsIncompatibleRetainedProjectionEvenWithFreshObservation()
    {
        var epoch = Guid.NewGuid();
        var observed = new SqlWriteFeedCursor(epoch, 15, 2, 123);
        foreach (var retained in new SqlWriteFeedCursor[]
        {
            new(Guid.NewGuid(), 10, 2, 123),
            new(epoch, 10, 3, 123),
            new(epoch, 10, 2, 124),
            new(epoch, 10, 2, 123, 20, 12, Guid.NewGuid())
        })
        {
            // Neither the idle probe nor the full-read fallback may replace
            // an incompatible retained projection with a fresh observation.
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(null!, null!, default,
                    probeCursor: observed, retainedDisplayed: retained));
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(null!, null!, default,
                    probeCursor: observed, probeKinds: new HashSet<string>(), retainedDisplayed: retained));
        }
        var displayed = new SqlWriteFeedCursor(epoch, 10, 2, 123);
        var current = new SqlWriteFeedCursor(epoch, 21, 2, 123);
        Assert.Same(observed, SqlFeedSnapshot.RequireRecoveryBasis(displayed, observed));
        Assert.False(SqlFeedSnapshot.CannotRetainHistory(current, observed, 11));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(current, displayed, 11));
        Assert.False(SqlFeedSnapshot.CannotRetainHistory(current, displayed, 10));
    }

    [Theory]
    [InlineData(10,15,11,true,false)] // newer cost page cannot keep expired parent
    [InlineData(15,10,11,false,true)] // only cost expired: no parent reload
    [InlineData(10,15,10,false,false)] // exact inclusive retention boundary
    [InlineData(15,10,16,true,true)]
    public void CostTabRetainsOldestDisplayAndDistinguishesParentExpiry(long parentVersion,long costVersion,long minimum,
        bool parentExpired,bool costExpired)
    {
        var epoch=Guid.NewGuid();var parent=new SqlWriteFeedCursor(epoch,parentVersion,2,123);
        var cost=new SqlWriteFeedCursor(epoch,costVersion,2,123);var newest=new SqlWriteFeedCursor(epoch,19,2,123);
        var current=new SqlWriteFeedCursor(epoch,21,2,123);
        var oldest=SqlFeedSnapshot.OldestDisplayed(parent,cost);
        Assert.Same(parentVersion<=costVersion?parent:cost,oldest);
        Assert.Same(newest,SqlFeedSnapshot.RequireRecoveryBasis(oldest,newest));
        Assert.False(SqlFeedSnapshot.CannotRetainHistory(current,newest,minimum));
        Assert.Equal(parentExpired||costExpired,SqlFeedSnapshot.CannotRetainHistory(current,oldest,minimum));
        Assert.Equal(parentExpired,SqlFeedSnapshot.IsExpiredDisplayedHistory(current,parent,minimum));
        Assert.Equal(costExpired,SqlFeedSnapshot.IsExpiredDisplayedHistory(current,cost,minimum));
        Assert.Same(parent,SqlFeedSnapshot.OldestDisplayed(parent,null));
        foreach(var bad in new SqlWriteFeedCursor[]{new(Guid.NewGuid(),19,2,123),new(epoch,19,3,123),new(epoch,19,2,124),
            new(epoch,19,2,123,20,20,Guid.NewGuid())})
        {
            Assert.Throws<SqlWriteDependencyException>(()=>SqlFeedSnapshot.OldestDisplayed(parent,bad));
            Assert.False(SqlFeedSnapshot.IsExpiredDisplayedHistory(current,bad,21));
        }
    }

    [Fact]
    public void CheckpointPreservesCompletedAndPartialWatermarksAndRejectsDamage()
    {
        var epoch = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        var operation = Guid.Parse("fedcba98-7654-3210-0123-456789abcdef");
        var complete = new SqlWriteFeedCursor(epoch, 10, 2, 123);
        var partial = new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 15, operation);
        foreach (var original in new[] { complete, partial })
        {
            var bytes = SqlWriteFeedCheckpointCodec.Encode(original);
            var decoded = SqlWriteFeedCheckpointCodec.Decode(bytes);
            Assert.Equal(105, bytes.Length);
            // Independent historical v1 body: BinaryWriter primitives and
            // Guid.ToByteArray, not the new shared writer.
            using var legacy = new MemoryStream();
            using var writer = new BinaryWriter(legacy);
            writer.Write(1);
            writer.Write(original.ProtocolEpoch.ToByteArray());
            writer.Write(original.Version);
            writer.Write(original.TrackingStartVersion);
            writer.Write(original.JournalTableObjectId);
            writer.Write(original.IsPartial);
            writer.Write(original.WindowUpper ?? -1);
            writer.Write(original.AfterVersion);
            writer.Write((original.AfterOperation ?? Guid.Empty).ToByteArray());
            var body = legacy.ToArray();
            Assert.Equal(73, body.Length);
            Assert.Equal(body.Concat(SHA256.HashData(body)).ToArray(), bytes);
            Assert.Equal(bytes, SqlWriteFeedCheckpointCodec.Encode(decoded));
            Assert.Equal(original.ProtocolEpoch, decoded.ProtocolEpoch);
            Assert.Equal(original.Version, decoded.Version);
            Assert.Equal(original.TrackingStartVersion, decoded.TrackingStartVersion);
            Assert.Equal(original.JournalTableObjectId, decoded.JournalTableObjectId);
            Assert.Equal(original.WindowUpper, decoded.WindowUpper);
            Assert.Equal(original.AfterVersion, decoded.AfterVersion);
            Assert.Equal(original.AfterOperation, decoded.AfterOperation);
            Assert.Equal(original.IsPartial, decoded.IsPartial);
            Assert.Throws<InvalidDataException>(() => SqlWriteFeedCheckpointCodec.Decode(bytes[..^1]));
            bytes[25] ^= 1;
            Assert.Throws<InvalidDataException>(() => SqlWriteFeedCheckpointCodec.Decode(bytes));
        }
    }

    [Fact]
    public void ReconnectedPartialPageRetainsSqlGuidTieBreakAndFrozenWindow()
    {
        var epoch = Guid.NewGuid();
        // SQL orders the last six bytes first; Guid.CompareTo gives the opposite order.
        var lower = Guid.Parse("2aaaaaaa-bbbb-cccc-dddd-1eeeeeeeeeee");
        var higher = Guid.Parse("1aaaaaaa-bbbb-cccc-dddd-3eeeeeeeeeee");
        Assert.True(lower.CompareTo(higher) > 0);
        SqlWriteFeedCursor Partial(long upper, long after, Guid operation) =>
            new(epoch, 10, 2, 123, upper, after, operation);
        var previous = SqlWriteFeedCheckpointCodec.Decode(SqlWriteFeedCheckpointCodec.Encode(Partial(20, 15, lower)));
        var forward = new SqlWriteFeedPage(Partial(20, 15, higher), [], more: true);
        Assert.True(forward.HasValidContinuationFrom(previous));
        Assert.False(new SqlWriteFeedPage(Partial(20, 15, lower), [], more: true).HasValidContinuationFrom(previous));
        Assert.False(new SqlWriteFeedPage(Partial(21, 16, higher), [], more: true).HasValidContinuationFrom(previous));
        Assert.False(new SqlWriteFeedPage(Partial(20, 14, higher), [], more: true).HasValidContinuationFrom(previous));
        Assert.False(new SqlWriteFeedPage(new(epoch, 19, 2, 123), []).HasValidContinuationFrom(previous));
        Assert.False(new SqlWriteFeedPage(new(epoch, 21, 2, 123), []).HasValidContinuationFrom(previous));
        Assert.True(new SqlWriteFeedPage(new(epoch, 20, 2, 123), []).HasValidContinuationFrom(previous));

        SqlWriteNotification Event(long version, Guid operation) =>
            new(operation, Guid.NewGuid(), epoch, new string('A', 64), version, [new(SqlWriteEntity.Position, 17, "note")]);
        Assert.True(forward.ContainsNotificationAfter(previous, Event(15, higher)));
        Assert.False(forward.ContainsNotificationAfter(previous, Event(15, lower)));
        Assert.False(forward.ContainsNotificationAfter(previous, Event(16, higher)));
        Assert.False(forward.ContainsNotificationAfter(previous, Event(14, higher)));
        Assert.False(forward.ContainsNotificationAfter(previous,
            new(higher, Guid.NewGuid(), Guid.NewGuid(), new string('A', 64), 15, [new(SqlWriteEntity.Position, 17, "note")])));
    }

    [Fact]
    public void InvalidContinuationAndUnknownCheckpointVersionAreRejectedEvenWithValidChecksum()
    {
        var epoch = Guid.NewGuid();
        var op = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, 10, 10, op));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 21, op));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 15, Guid.Empty));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, null, 11, null));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 11, 123));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 11, 123, 20, 15, op));
        Assert.Equal(10L, new SqlWriteFeedCursor(epoch, 10, 10, 123).Version);
        // A valid checksum is not enough: a checkpoint cannot claim a
        // completed watermark before the start of its own journal generation.
        foreach (var original in new[] {
            new SqlWriteFeedCursor(epoch, 10, 2, 123),
            new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 15, op) })
        {
            var impossible = SqlWriteFeedCheckpointCodec.Encode(original);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(impossible.AsSpan(28, 8), 11);
            SHA256.HashData(impossible.AsSpan(0, 73)).CopyTo(impossible, 73);
            Assert.Throws<InvalidDataException>(() => SqlWriteFeedCheckpointCodec.Decode(impossible));
        }
        // Reject noncanonical continuation fields even if a damaged image has
        // a matching checksum. The offsets are the historical v1 wire layout.
        foreach (var original in new[] {
            new SqlWriteFeedCursor(epoch, 10, 2, 123),
            new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 15, op) })
        {
            var invalidFlag = SqlWriteFeedCheckpointCodec.Encode(original);
            invalidFlag[40] = 2;
            SHA256.HashData(invalidFlag.AsSpan(0, 73)).CopyTo(invalidFlag, 73);
            Assert.Throws<InvalidDataException>(() => SqlWriteFeedCheckpointCodec.Decode(invalidFlag));
            var invalidAfter = SqlWriteFeedCheckpointCodec.Encode(original);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(invalidAfter.AsSpan(49, 8), 11L + (original.IsPartial ? 10L : 0L));
            SHA256.HashData(invalidAfter.AsSpan(0, 73)).CopyTo(invalidAfter, 73);
            Assert.Throws<InvalidDataException>(() => SqlWriteFeedCheckpointCodec.Decode(invalidAfter));
        }
        // Equal or newer complete watermark in the same journal is reusable.
        var previous = new SqlWriteFeedCursor(epoch, 10, 2, 123);
        Assert.True(previous.IsCompletedContinuationOf(previous));
        Assert.True(new SqlWriteFeedCursor(epoch, 11, 2, 123).IsCompletedContinuationOf(previous));
        Assert.False(new SqlWriteFeedCursor(epoch, 9, 2, 123).IsCompletedContinuationOf(previous));
        Assert.False(new SqlWriteFeedCursor(epoch, 11, 3, 123).IsCompletedContinuationOf(previous));
        Assert.False(new SqlWriteFeedCursor(epoch, 11, 2, 124).IsCompletedContinuationOf(previous));
        Assert.False(new SqlWriteFeedCursor(Guid.NewGuid(), 11, 2, 123).IsCompletedContinuationOf(previous));
        var partial = new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 15, op);
        Assert.False(partial.IsCompletedContinuationOf(previous));
        Assert.False(previous.IsCompletedContinuationOf(partial));
        Assert.False(previous.IsCompletedContinuationOf(null));

        // A full reload does not make expired or incomplete local history
        // reusable, even when the adapter-kind probe was skipped.
        var current = new SqlWriteFeedCursor(epoch, 21, 2, 123);
        Assert.False(SqlFeedSnapshot.CannotRetainHistory(current, null, 11));
        Assert.False(SqlFeedSnapshot.CannotRetainHistory(current, previous, 10));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(current, previous, 11));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(current, partial, 2));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(current, new(epoch, 22, 2, 123), 2));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(current, new(epoch, 10, 3, 123), 3));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(current, new(epoch, 10, 2, 124), 2));
        Assert.True(SqlFeedSnapshot.CannotRetainHistory(current, new(Guid.NewGuid(), 10, 2, 123), 2));
        var observed = new SqlWriteFeedCursor(epoch, 15, 2, 123);
        Assert.Same(observed, SqlFeedSnapshot.RequireRecoveryBasis(previous, observed));
        Assert.Same(observed, SqlFeedSnapshot.RequireRecoveryBasis(observed, previous));
        Assert.Same(observed, SqlFeedSnapshot.RequireRecoveryBasis(null, observed));
        Assert.Same(observed, SqlFeedSnapshot.RequireRecoveryBasis(observed, null));
        Assert.Null(SqlFeedSnapshot.RequireRecoveryBasis(null, null));
        Assert.False(SqlFeedSnapshot.CannotRetainHistory(current,
            SqlFeedSnapshot.RequireRecoveryBasis(previous, observed), 11));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFeedSnapshot.RequireRecoveryBasis(previous, partial));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFeedSnapshot.RequireRecoveryBasis(previous, new(epoch, 10, 3, 123)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFeedSnapshot.RequireRecoveryBasis(previous, new(epoch, 10, 2, 124)));

        var next = new SqlWriteFeedCursor(epoch, 11, 2, 123);
        SqlWriteNotification Event(SqlWriteTarget target, long version = 11) =>
            new(Guid.NewGuid(), Guid.NewGuid(), epoch, new string('A', 64), version, [target]);
        bool CanReuse(SqlWriteFeedPage page) => SqlWriteNotificationFeed.CanReuseUnchangedProjection(
            previous, page, SqlTrashForgetCommand.IsTrashOnlyTarget);
        var trash = Event(new(SqlWriteEntity.Trash, 17, "snapshot"));
        var live = Event(new(SqlWriteEntity.Position, 17, "note"));
        Assert.True(CanReuse(new(next, [])));
        Assert.True(CanReuse(new(next, [trash])));
        Assert.False(CanReuse(new(next, [trash, live])));
        Assert.False(CanReuse(new(next, [Event(new(SqlWriteEntity.Trash, 17, "snapshot"), 12)])));
        Assert.False(CanReuse(new(next, [], reason: "CursorExpired")));
        Assert.False(CanReuse(new(partial, [trash], more: true)));
        Assert.False(CanReuse(new(new SqlWriteFeedCursor(Guid.NewGuid(), 11, 2, 123), [])));
        var bytes = SqlWriteFeedCheckpointCodec.Encode(new SqlWriteFeedCursor(epoch, 10, 2, 123));
        bytes[0] = 2;
        SHA256.HashData(bytes.AsSpan(0, 73)).CopyTo(bytes, 73);
        Assert.Throws<InvalidDataException>(() => SqlWriteFeedCheckpointCodec.Decode(bytes));
    }
}
