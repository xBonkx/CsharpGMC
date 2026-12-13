using System.Security.Cryptography;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteFeedCheckpointTests
{
    [Fact]
    public void CheckpointPreservesCompletedAndPartialWatermarksAndRejectsDamage()
    {
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var complete = new SqlWriteFeedCursor(epoch, 10, 2, 123);
        var partial = new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 15, operation);
        foreach (var original in new[] { complete, partial })
        {
            var bytes = SqlWriteFeedCheckpointCodec.Encode(original);
            var decoded = SqlWriteFeedCheckpointCodec.Decode(bytes);
            Assert.Equal(105, bytes.Length);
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
    public void InvalidContinuationAndUnknownCheckpointVersionAreRejectedEvenWithValidChecksum()
    {
        var epoch = Guid.NewGuid();
        var op = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, 10, 10, op));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 21, op));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, 20, 15, Guid.Empty));
        Assert.Throws<ArgumentException>(() => new SqlWriteFeedCursor(epoch, 10, 2, 123, null, 11, null));
        var bytes = SqlWriteFeedCheckpointCodec.Encode(new SqlWriteFeedCursor(epoch, 10, 2, 123));
        bytes[0] = 2;
        SHA256.HashData(bytes.AsSpan(0, 73)).CopyTo(bytes, 73);
        Assert.Throws<InvalidDataException>(() => SqlWriteFeedCheckpointCodec.Decode(bytes));
    }
}
