using System.Security.Cryptography;
using System.Text.Json;

namespace GmcSmeta.Core.Db;

/// <summary>Versioned, culture-independent request identity; not authentication or permission evidence.</summary>
internal static class SqlWriteFingerprint
{
    internal static string Compute(SqlWriteIntent intent) => Compute(intent, out _);

    internal static string Compute(SqlWriteIntent intent, out int encodedBytes) =>
        Convert.ToHexString(ComputeEvidenceBytes(intent, static (writer, request) =>
        {
            // Existing v1 intents retain their encoding; admitted execution requires the epoch-bound v2 form.
            writer.Write(request.ProtocolEpoch.HasValue ? (byte)2 : (byte)1);
            SqlWriteBinaryCodec.WriteGuid(writer, request.OperationId);
            SqlWriteBinaryCodec.WriteGuid(writer, request.ClientSessionId);
            if (request.ProtocolEpoch is Guid epoch) SqlWriteBinaryCodec.WriteGuid(writer, epoch);
            writer.Write(request.AtomicGroupId.HasValue);
            if (request.AtomicGroupId is Guid group) SqlWriteBinaryCodec.WriteGuid(writer, group);
            SqlWriteBinaryCodec.Text(writer, request.Kind);
            writer.Write(request.Changes.Count);
            foreach (var change in request.Changes)
            {
                SqlWriteBinaryCodec.Target(writer, change.Target);
                SqlWriteBinaryCodec.Scalar(writer, change.Expected);
                SqlWriteBinaryCodec.Scalar(writer, change.Desired);
            }
            writer.Write(request.Expectations.Count);
            foreach (var expected in request.Expectations)
            {
                SqlWriteBinaryCodec.Target(writer, expected.Target);
                SqlWriteBinaryCodec.Scalar(writer, expected.Expected);
            }
        }, out encodedBytes));

    // The existing default UTF-8 JSON domain evidence format is distinct
    // from the bounded native request protocol. Hash it directly without
    // allocating a second serialized representation or changing its options.
    internal static string ComputeJsonEvidence<T>(T value)
    {
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, value);
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    // Reuse the exact bounded scalar encoding for a native domain preimage.
    // This digest is evidence inside an intent, not the intent fingerprint.
    internal static string ComputeEvidence(Action<BinaryWriter> encode) =>
        Convert.ToHexString(ComputeEvidenceBytes(encode, out _));

    // The same bounded streaming SHA-256 for binary journal evidence.
    // Avoid a serialized buffer or hex round-trip when only the digest is needed.
    internal static byte[] ComputeEvidenceBytes(Action<BinaryWriter> encode, out int encodedBytes)
    {
        ArgumentNullException.ThrowIfNull(encode);
        return ComputeEvidenceBytes(encode, static (writer, callback) => callback(writer), out encodedBytes);
    }

    // One bounded binary hash pipeline; static callbacks avoid capturing a
    // request on the hot path. Each format still owns its exact byte layout.
    internal static byte[] ComputeEvidenceBytes<T>(T state, Action<BinaryWriter, T> encode, out int encodedBytes)
    {
        using var buffer = new BoundedHashStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            encode(writer, state);
        encodedBytes = checked((int)buffer.Length);
        return buffer.FinishBytes();
    }

    // Two compatible native digests from one sequential reader: the full
    // projection contains the selected header, while the companion projection
    // deliberately excludes it. Stream the common owner/tag suffix once.
    internal static (string Full,string Shared) ComputeEvidenceWithSharedTail(string domain,
        Action<BinaryWriter> fullOnly,Action<BinaryWriter> shared)
    {
        using var full=new BoundedHashStream();
        using var tail=new BoundedHashStream();
        using var first=new BinaryWriter(full,System.Text.Encoding.UTF8,leaveOpen:true);
        using var second=new BinaryWriter(tail,System.Text.Encoding.UTF8,leaveOpen:true);
        SqlWriteBinaryCodec.Text(first,domain);
        SqlWriteBinaryCodec.Text(second,domain);
        fullOnly(first);
        using(var both=new BinaryWriter(new MirroredEvidenceStream(full,tail),System.Text.Encoding.UTF8))
            shared(both);
        return (Convert.ToHexString(full.FinishBytes()),Convert.ToHexString(tail.FinishBytes()));
    }

    private sealed class MirroredEvidenceStream(Stream first,Stream second):Stream
    {
        public override bool CanRead=>false;
        public override bool CanSeek=>false;
        public override bool CanWrite=>true;
        public override long Length=>throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush() {first.Flush();second.Flush();}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>Write(buffer.AsSpan(offset,count));
        public override void Write(ReadOnlySpan<byte> bytes) {first.Write(bytes);second.Write(bytes);}
        public override void WriteByte(byte value) {first.WriteByte(value);second.WriteByte(value);}
    }

    // BinaryWriter emits the same versioned little-endian bytes as before,
    // but no complete serialized request is retained.
    private sealed class BoundedHashStream : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _length;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > SqlWriteBinaryCodec.MaxPayloadBytes - _length)
                throw new ArgumentException("Submitted command payload budget exceeded; prepare a bounded operation before SQL.");
            _hash.AppendData(bytes);
            _length += bytes.Length;
        }
        public override void WriteByte(byte value)
        {
            Span<byte> one = stackalloc byte[1];
            one[0] = value;
            Write(one);
        }
        internal byte[] FinishBytes() => _hash.GetHashAndReset();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _hash.Dispose();
            base.Dispose(disposing);
        }
    }

}
