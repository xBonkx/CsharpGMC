using System.Security.Cryptography;

namespace GmcSmeta.Core.Db;

/// <summary>Versioned, culture-independent request identity; not authentication or permission evidence.</summary>
internal static class SqlWriteFingerprint
{
    internal static string Compute(SqlWriteIntent intent)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            // Existing v1 intents retain their encoding; admitted execution requires the epoch-bound v2 form.
            writer.Write(intent.ProtocolEpoch.HasValue ? (byte)2 : (byte)1);
            writer.Write(intent.OperationId.ToByteArray());
            writer.Write(intent.ClientSessionId.ToByteArray());
            if (intent.ProtocolEpoch is Guid epoch) writer.Write(epoch.ToByteArray());
            writer.Write(intent.AtomicGroupId.HasValue);
            if (intent.AtomicGroupId is Guid group) writer.Write(group.ToByteArray());
            SqlWriteBinaryCodec.Text(writer, intent.Kind);
            writer.Write(intent.Changes.Count);
            foreach (var change in intent.Changes)
            {
                SqlWriteBinaryCodec.Target(writer, change.Target);
                SqlWriteBinaryCodec.Scalar(writer, change.Expected);
                SqlWriteBinaryCodec.Scalar(writer, change.Desired);
                EnsureBudget(buffer);
            }
            writer.Write(intent.Expectations.Count);
            foreach (var expected in intent.Expectations)
            {
                SqlWriteBinaryCodec.Target(writer, expected.Target);
                SqlWriteBinaryCodec.Scalar(writer, expected.Expected);
                EnsureBudget(buffer);
            }
        }
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }

    private static void EnsureBudget(MemoryStream buffer)
    {
        if (buffer.Length > SqlWriteBinaryCodec.MaxPayloadBytes)
            throw new ArgumentException("Submitted command payload budget exceeded; prepare a bounded operation before SQL.");
    }

}
