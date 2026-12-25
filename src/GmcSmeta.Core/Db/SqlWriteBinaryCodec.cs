using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;

namespace GmcSmeta.Core.Db;

/// <summary>Exact scalar encoding shared by request identity and transactional receipts.</summary>
internal static class SqlWriteBinaryCodec
{
    private const int TextChunkUnits = 256;
    internal const int MaxTextLength = 1_000_000;
    internal const int MaxItems = 100_000;
    internal const int MaxPayloadBytes = 16 * 1024 * 1024;
    // Minimum: entity (int32), legacy ID (int64), field length (int32), one UTF-16 unit.
    // Reserved GUID domains use 16 identity bytes instead, never a truncated Int64.
    internal const int MinTargetSize = 4 + 8 + 4 + 2;

    // Version + operation + session + optional epoch + SHA-256 + target count.
    internal static int JournalHeaderSize(bool includesEpoch) => 4 + 16 + 16 + (includesEpoch ? 16 : 0) + 32 + 4;

    internal static int ReadJournalCount(BinaryReader reader, int minEntrySize, int? expectedCount = null)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > MaxItems || (expectedCount.HasValue && count != expectedCount.Value))
            throw new InvalidDataException("Journal target count invalid.");
        // Reject impossible counts before allocating arrays or a distinct-target set.
        // The precise scalar/target decoding and trailing-data checks still follow.
        var stream = reader.BaseStream;
        if (stream.CanSeek && stream.Length - stream.Position < (long)count * minEntrySize)
            throw new EndOfStreamException("Truncated journal targets.");
        return count;
    }

    // Receipt and notification v1 share the identity fields; notification
    // alone includes an epoch between session and fingerprint. Keep the
    // exact historical ordering and representation of both formats.
    internal static void WriteJournalIdentity(BinaryWriter writer, int version,
        Guid operation, Guid session, Guid? epoch, string fingerprint)
    {
        writer.Write(version);
        WriteGuid(writer, operation);
        WriteGuid(writer, session);
        if (epoch is Guid value) WriteGuid(writer, value);
        writer.Write(Convert.FromHexString(fingerprint));
    }

    internal static bool MatchesJournalIdentity(BinaryReader reader, int version,
        Guid operation, Guid session, Guid? epoch, string fingerprint) =>
        reader.ReadInt32() == version &&
        ReadGuid(reader) == operation &&
        ReadGuid(reader) == session &&
        (!epoch.HasValue || ReadGuid(reader) == epoch.Value) &&
        MatchesJournalFingerprint(reader, fingerprint);

    private static bool MatchesJournalFingerprint(BinaryReader reader, string fingerprint)
    {
        // The v1 identity is exactly 32 bytes and an uppercase ordinal hex string.
        // Keep truncated evidence an error, but allocate neither a byte array nor a string.
        Span<byte> bytes = stackalloc byte[32];
        reader.BaseStream.ReadExactly(bytes);
        Span<char> hex = stackalloc char[64];
        return Convert.TryToHexString(bytes, hex, out var written) &&
            hex[..written].SequenceEqual(fingerprint.AsSpan());
    }

    // Guid's default mixed-endian binary representation is the historical
    // v1/v2 layout. Use a fixed stack buffer, never a new 16-byte array.
    internal static void WriteGuid(BinaryWriter writer, Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        if (!value.TryWriteBytes(bytes)) throw new InvalidOperationException("GUID encoding size mismatch.");
        writer.Write(bytes);
    }

    internal static Guid ReadGuid(BinaryReader reader)
    {
        Span<byte> bytes = stackalloc byte[16];
        reader.BaseStream.ReadExactly(bytes);
        return new Guid(bytes);
    }

    private static string CanonicalDecimal(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);

    // Exact v1 byte counts, used to allocate only the final journal payload.
    // These mirror the explicit little-endian wire encoding below.
    internal static int TextSize(string text)
    {
        if (text.Length > MaxTextLength) throw new ArgumentException("SQL scalar exceeds the bounded protocol text limit.");
        return 4 + text.Length * 2;
    }

    internal static int TargetSize(SqlWriteTarget target) => (target.GuidId.HasValue ? 20 : 12) + TextSize(target.Field);

    internal static int ScalarSize(SqlWriteValue value) => 1 + (value.Value switch
    {
        null => 0,
        string text => TextSize(text),
        bool or byte => 1,
        short => 2,
        int or float => 4,
        long or double or DateTime => 8,
        decimal number => TextSize(CanonicalDecimal(number)),
        DateTimeOffset or Guid => 16,
        _ => throw new InvalidOperationException("Unsupported request scalar.")
    });

    internal static int AddPayloadSize(int total, int additional)
    {
        if (total < 0 || additional < 0 || additional > MaxPayloadBytes - total)
            throw new InvalidOperationException("Journal payload budget exceeded.");
        return total + additional;
    }

    internal static void Target(BinaryWriter writer, SqlWriteTarget target)
    {
        writer.Write((int)target.Entity);
        if (target.GuidId is Guid guid) WriteGuid(writer,guid);
        else writer.Write(target.Id);
        Text(writer, target.Field);
    }

    internal static SqlWriteTarget Target(BinaryReader reader)
    {
        var entity = (SqlWriteEntity)reader.ReadInt32();
        var guid = SqlWriteTarget.UsesGuid(entity);
        var nativeGuid = guid ? ReadGuid(reader) : Guid.Empty;
        var id = guid ? 0L : reader.ReadInt64();
        var field = Text(reader, 64);
        var target = guid ? new SqlWriteTarget(entity,nativeGuid,field) : new SqlWriteTarget(entity,id,field);
        if (!string.Equals(field, target.Field, StringComparison.Ordinal))
            throw new InvalidDataException("Noncanonical target field encoding.");
        return target;
    }

    internal static void Text(BinaryWriter writer, string text)
    {
        if (text.Length > MaxTextLength) throw new ArgumentException("SQL scalar exceeds the bounded protocol text limit.");
        writer.Write(text.Length);
        // Preserve exact UTF-16 code units, including unpaired surrogates.
        // Chunking avoids a hash/stream call per character.
        Span<byte> bytes = stackalloc byte[TextChunkUnits * 2];
        for (var offset = 0; offset < text.Length;)
        {
            var count = Math.Min(TextChunkUnits, text.Length - offset);
            if (BitConverter.IsLittleEndian)
                writer.Write(MemoryMarshal.AsBytes(text.AsSpan(offset, count)));
            else
            {
                for (var index = 0; index < count; index++)
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(index * 2, 2), text[offset + index]);
                writer.Write(bytes[..(count * 2)]);
            }
            offset += count;
        }
    }

    private static int ReadTextLength(BinaryReader reader, int maxLength)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > maxLength) throw new InvalidDataException("Invalid scalar text length.");
        var stream = reader.BaseStream;
        if (stream.CanSeek && stream.Length - stream.Position < (long)count * 2)
            throw new EndOfStreamException("Truncated scalar text.");
        return count;
    }

    internal static string Text(BinaryReader reader, int maxLength = MaxTextLength)
    {
        var count = ReadTextLength(reader, maxLength);
        return string.Create(count, reader, static (chars, source) => ReadTextUnits(source, chars));
    }

    // Raw code units, not an Encoding decoder: preserve isolated surrogates.
    // The final string (or bounded replay scratch) is the destination itself.
    private static void ReadTextUnits(BinaryReader reader, Span<char> chars)
    {
        if (BitConverter.IsLittleEndian)
        {
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(chars));
            return;
        }
        // The wire representation is little-endian on every architecture.
        for (var index = 0; index < chars.Length; index++) chars[index] = (char)reader.ReadUInt16();
    }

    internal static void Scalar(BinaryWriter writer, SqlWriteValue value)
    {
        switch (value.Value)
        {
            case null: writer.Write((byte)0); break;
            case string text: writer.Write((byte)1); Text(writer, text); break;
            case bool flag: writer.Write((byte)2); writer.Write(flag); break;
            case byte number: writer.Write((byte)3); writer.Write(number); break;
            case short number: writer.Write((byte)4); writer.Write(number); break;
            case int number: writer.Write((byte)5); writer.Write(number); break;
            case long number: writer.Write((byte)6); writer.Write(number); break;
            case decimal number: writer.Write((byte)7); Text(writer, CanonicalDecimal(number)); break;
            case double number: writer.Write((byte)8); writer.Write(BitConverter.DoubleToInt64Bits(number)); break;
            case float number: writer.Write((byte)9); writer.Write(BitConverter.SingleToInt32Bits(number)); break;
            case DateTime date: writer.Write((byte)10); writer.Write(date.ToBinary()); break;
            case DateTimeOffset date: writer.Write((byte)11); writer.Write(date.Ticks); writer.Write(date.Offset.Ticks); break;
            case Guid id: writer.Write((byte)12); WriteGuid(writer, id); break;
            default: throw new InvalidOperationException("Unsupported request scalar.");
        }
    }

    internal static SqlWriteValue Scalar(BinaryReader reader) => Scalar(reader, reader.ReadByte());

    // A replay already owns immutable exact originals. Verify the complete
    // serialized UTF-16 evidence without allocating a second long string.
    // Other scalar types keep the existing canonical decoding and equality.
    internal static SqlWriteValue ReceiptScalar(BinaryReader reader, SqlWriteValue expected)
    {
        var tag = reader.ReadByte();
        if (tag != 1) return Scalar(reader, tag);
        var count = ReadTextLength(reader, MaxTextLength);
        if (expected.Value is not string text || text.Length != count)
            throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
        Span<char> scratch = stackalloc char[TextChunkUnits];
        for (var offset = 0; offset < count;)
        {
            var length = Math.Min(scratch.Length, count - offset);
            var units = scratch[..length];
            ReadTextUnits(reader, units);
            if (!units.SequenceEqual(text.AsSpan(offset, length)))
                throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
            offset += length;
        }
        return expected;
    }

    private static SqlWriteValue Scalar(BinaryReader reader, byte tag)
    {
        object? value = tag switch
        {
            0 => null,
            1 => Text(reader),
            2 => reader.ReadByte() switch
            {
                0 => false,
                1 => true,
                _ => throw new InvalidDataException("Invalid Boolean scalar encoding.")
            },
            3 => reader.ReadByte(),
            4 => reader.ReadInt16(),
            5 => reader.ReadInt32(),
            6 => reader.ReadInt64(),
            7 => ReadDecimal(reader),
            8 => BitConverter.Int64BitsToDouble(reader.ReadInt64()),
            9 => BitConverter.Int32BitsToSingle(reader.ReadInt32()),
            10 => DateTime.FromBinary(reader.ReadInt64()),
            11 => new DateTimeOffset(reader.ReadInt64(), TimeSpan.FromTicks(reader.ReadInt64())),
            12 => ReadGuid(reader),
            _ => throw new InvalidDataException("Unknown scalar encoding.")
        };
        return SqlWriteValue.From(value);
    }

    private static decimal ReadDecimal(BinaryReader reader)
    {
        // G29 emits at most 29 significant digits plus sign, point and exponent.
        // Parsing alone may silently round excess precision or accept aliases.
        var text = Text(reader, 40);
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !string.Equals(text, CanonicalDecimal(value), StringComparison.Ordinal))
            throw new InvalidDataException("Noncanonical decimal scalar encoding.");
        return value;
    }

}
