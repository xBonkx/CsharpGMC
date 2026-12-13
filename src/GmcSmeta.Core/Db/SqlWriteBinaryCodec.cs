using System.Globalization;

namespace GmcSmeta.Core.Db;

/// <summary>Exact scalar encoding shared by request identity and transactional receipts.</summary>
internal static class SqlWriteBinaryCodec
{
    internal const int MaxTextLength = 1_000_000;
    internal const int MaxItems = 100_000;
    internal const int MaxPayloadBytes = 16 * 1024 * 1024;

    internal static void Target(BinaryWriter writer, SqlWriteTarget target)
    {
        writer.Write((int)target.Entity);
        writer.Write(target.Id);
        Text(writer, target.Field);
    }

    internal static SqlWriteTarget Target(BinaryReader reader) =>
        new((SqlWriteEntity)reader.ReadInt32(), reader.ReadInt64(), Text(reader));

    internal static void Text(BinaryWriter writer, string text)
    {
        if (text.Length > MaxTextLength) throw new ArgumentException("SQL scalar exceeds the bounded protocol text limit.");
        writer.Write(text.Length);
        foreach (var character in text) writer.Write((ushort)character);
    }

    internal static string Text(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        if (count is < 0 or > MaxTextLength) throw new InvalidDataException("Invalid scalar text length.");
        var chars = new char[count];
        for (var index = 0; index < count; index++) chars[index] = (char)reader.ReadUInt16();
        return new string(chars);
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
            case decimal number: writer.Write((byte)7); Text(writer, number.ToString("G29", CultureInfo.InvariantCulture)); break;
            case double number: writer.Write((byte)8); writer.Write(BitConverter.DoubleToInt64Bits(number)); break;
            case float number: writer.Write((byte)9); writer.Write(BitConverter.SingleToInt32Bits(number)); break;
            case DateTime date: writer.Write((byte)10); writer.Write(date.ToBinary()); break;
            case DateTimeOffset date: writer.Write((byte)11); writer.Write(date.Ticks); writer.Write(date.Offset.Ticks); break;
            case Guid id: writer.Write((byte)12); writer.Write(id.ToByteArray()); break;
            default: throw new InvalidOperationException("Unsupported request scalar.");
        }
    }

    internal static SqlWriteValue Scalar(BinaryReader reader)
    {
        object? value = reader.ReadByte() switch
        {
            0 => null,
            1 => Text(reader),
            2 => reader.ReadBoolean(),
            3 => reader.ReadByte(),
            4 => reader.ReadInt16(),
            5 => reader.ReadInt32(),
            6 => reader.ReadInt64(),
            7 => decimal.Parse(Text(reader), NumberStyles.Float, CultureInfo.InvariantCulture),
            8 => BitConverter.Int64BitsToDouble(reader.ReadInt64()),
            9 => BitConverter.Int32BitsToSingle(reader.ReadInt32()),
            10 => DateTime.FromBinary(reader.ReadInt64()),
            11 => new DateTimeOffset(reader.ReadInt64(), TimeSpan.FromTicks(reader.ReadInt64())),
            12 => new Guid(Bytes(reader, 16)),
            _ => throw new InvalidDataException("Unknown scalar encoding.")
        };
        return SqlWriteValue.From(value);
    }

    internal static byte[] Bytes(BinaryReader reader, int count)
    {
        var bytes = reader.ReadBytes(count);
        if (bytes.Length != count) throw new EndOfStreamException("Truncated receipt.");
        return bytes;
    }
}
