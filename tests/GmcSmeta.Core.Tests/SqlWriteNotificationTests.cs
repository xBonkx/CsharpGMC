using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteNotificationTests
{
    private static (SqlWriteIntent Intent, SqlWriteReceipt Receipt) Sample(bool noop = false)
    {
        var source = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From(new string('x', 100_000)), SqlWriteValue.From("new")),
             new(new(SqlWriteEntity.Position, 2, "note"), SqlWriteValue.From("same"), SqlWriteValue.From(noop ? "changed" : "same"))],
            protocolEpoch: Guid.NewGuid());
        return (source, new(source, source.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
    }

    [Fact]
    public void NotificationKeepsIdentityAndOnlyChangedAddressesWithoutReceiptValues()
    {
        var (intent, receipt) = Sample();
        var payload = SqlWriteNotificationCodec.Encode(receipt, intent.ProtocolEpoch);
        Assert.True(payload.Length < 256);
        var notification = SqlWriteNotificationCodec.Decode(payload, intent.OperationId, intent.ClientSessionId,
            intent.ProtocolEpoch!.Value, intent.RequestFingerprint, 42);
        Assert.Equal(42, notification.CommitVersion);
        Assert.Equal(intent.OperationId, notification.OperationId);
        Assert.Equal(intent.Changes[0].Target, Assert.Single(notification.Targets));
    }

    [Fact]
    public void StreamedDigestMatchesStoredV1BytesForBoundedGroupAndEpochVariants()
    {
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note",
            Enumerable.Range(1, 4096).Select(id => new SqlWriteChange(
                new(SqlWriteEntity.Position, id, new string('a', 64)),
                SqlWriteValue.From(id), SqlWriteValue.From(id % 2 == 0 ? id : -id))),
            protocolEpoch: Guid.NewGuid());
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        foreach (var epoch in new Guid?[] { null, intent.ProtocolEpoch, Guid.NewGuid() })
        {
            var bytes = SqlWriteNotificationCodec.Encode(receipt, epoch);
            var digest = SqlWriteNotificationCodec.Digest(receipt, epoch, out var length);
            Assert.Equal(bytes.Length, length);
            Assert.Equal(System.Security.Cryptography.SHA256.HashData(bytes), digest);
            Assert.True(length > 256 * 1024);
        }
    }

    [Fact]
    public void ReusedPageBufferNeverDecodesOrRetainsBytesOutsideExactEventLength()
    {
        var (largeIntent, largeReceipt) = Sample(true);
        var (smallIntent, smallReceipt) = Sample();
        var buffer = SqlWriteNotificationCodec.Encode(largeReceipt, largeIntent.ProtocolEpoch);
        var first = SqlWriteNotificationCodec.Decode(buffer, buffer.Length, largeIntent.OperationId,
            largeIntent.ClientSessionId, largeIntent.ProtocolEpoch!.Value, largeIntent.RequestFingerprint, 1);
        var small = SqlWriteNotificationCodec.Encode(smallReceipt, smallIntent.ProtocolEpoch);
        Assert.True(small.Length < buffer.Length);
        small.CopyTo(buffer, 0); // stale tail from the first event
        SqlWriteNotification Read(int length) => SqlWriteNotificationCodec.Decode(buffer, length,
            smallIntent.OperationId, smallIntent.ClientSessionId, smallIntent.ProtocolEpoch!.Value, smallIntent.RequestFingerprint, 2);
        var second = Read(small.Length);
        Assert.Equal(smallIntent.Changes[0].Target, Assert.Single(second.Targets));
        Assert.Throws<EndOfStreamException>(() => Read(small.Length - 1));
        Assert.Throws<InvalidDataException>(() => Read(small.Length + 1));
        Assert.Throws<InvalidDataException>(() => Read(buffer.Length + 1));
        Array.Clear(buffer);
        Assert.Equal(2, first.Targets.Count);
        Assert.Equal(smallIntent.Changes[0].Target, Assert.Single(second.Targets));
    }

    [Fact]
    public void IdentityEpochTruncationUnknownVersionAndTrailingDataFailClosed()
    {
        var (intent, receipt) = Sample(true);
        var payload = SqlWriteNotificationCodec.Encode(receipt, intent.ProtocolEpoch);
        SqlWriteNotification Decode(byte[] bytes, Guid? epoch = null, Guid? owner = null) =>
            SqlWriteNotificationCodec.Decode(bytes, intent.OperationId, owner ?? intent.ClientSessionId,
                epoch ?? intent.ProtocolEpoch!.Value, intent.RequestFingerprint, 42);
        Assert.Throws<InvalidDataException>(() => Decode(payload, Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(() => Decode(payload, owner: Guid.NewGuid()));
        Assert.Throws<EndOfStreamException>(() => Decode(payload[..^1]));
        Assert.Throws<InvalidDataException>(() => Decode([.. payload, 0]));
        // A forged in-range count must not allocate a huge target array from a tiny payload.
        var impossibleCount = payload.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(impossibleCount.AsSpan(84, 4), 100_000);
        Assert.Throws<EndOfStreamException>(() => Decode(impossibleCount));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(impossibleCount.AsSpan(84, 4), 100_001);
        Assert.Throws<InvalidDataException>(() => Decode(impossibleCount));
        var badVersion = payload.ToArray(); badVersion[0] = 100;
        Assert.Throws<InvalidDataException>(() => Decode(badVersion));
        // Header 88 + entity/id/length 16. The v1 writer always emits lowercase fields.
        var alias = payload.ToArray();
        Assert.Equal((byte)'n', alias[104]);
        alias[104] = (byte)'N';
        Assert.Throws<InvalidDataException>(() => Decode(alias));
    }

    [Fact]
    public void NoopHasNoInvalidationTargetsAndCursorRequiresProtocolAndTrackingIdentity()
    {
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From(null), SqlWriteValue.From(null))], protocolEpoch: Guid.NewGuid());
        var actual = new SqlWriteReceipt(intent, [new(intent.Changes[0].Target, SqlWriteValue.From(null), SqlWriteValue.From(null))]);
        var payload = SqlWriteNotificationCodec.Encode(actual, intent.ProtocolEpoch);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(payload),
            SqlWriteNotificationCodec.Digest(actual, intent.ProtocolEpoch, out var length));
        Assert.Equal(88, length);
        Assert.Empty(SqlWriteNotificationCodec.Decode(payload, intent.OperationId, intent.ClientSessionId,
            intent.ProtocolEpoch!.Value, intent.RequestFingerprint, 1).Targets);
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(Guid.Empty, 0, 0, 1));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(Guid.NewGuid(), -1, 0, 1));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(Guid.NewGuid(), 0, -1, 1));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(Guid.NewGuid(), 0, 0, 0));

        // Terminal journal rows without notifications must obey the same SQL key order.
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        Assert.True(SqlWriteFeedCursor.IsAfter(10, first, 10, second));
        Assert.False(SqlWriteFeedCursor.IsAfter(10, second, 10, first));
        Assert.False(SqlWriteFeedCursor.IsAfter(10, first, 10, first));
        Assert.False(SqlWriteFeedCursor.IsAfter(10, null, 10, first));
        Assert.False(SqlWriteFeedCursor.IsAfter(10, first, 9, second));
        Assert.False(SqlWriteFeedCursor.IsAfter(10, first, 11, Guid.Empty));
        Assert.True(SqlWriteFeedCursor.IsAfter(10, second, 11, first));
    }
}
