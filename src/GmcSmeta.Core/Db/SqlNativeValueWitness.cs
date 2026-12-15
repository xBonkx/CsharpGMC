using System.Data.Common;

namespace GmcSmeta.Core.Db;

/// <summary>Compare actual SQL evidence with the immutable expected scalar.
/// Large text is compared as exact UTF-16 code units, without creating a
/// second full managed string. This does not change provider-side buffering.
/// One reusable bounded buffer per result reader; no SQL or transaction here.</summary>
internal sealed class SqlNativeValueWitness
{
    internal const int TextChunkChars = 1024;
    private char[]? buffer;

    internal bool Matches(DbDataReader reader, int ordinal, SqlWriteValue expected)
    {
        if (reader.IsDBNull(ordinal)) return expected.Value is null;
        if (expected.Value is null || reader.GetFieldType(ordinal) != expected.Value.GetType())
            return false;
        if (expected.Value is not string text)
            return expected.Equals(SqlWriteValue.From(reader.GetValue(ordinal)));

        if (text.Length > SqlWriteBinaryCodec.MaxTextLength ||
            reader.GetChars(ordinal, 0, null, 0, 0) != text.Length)
            return false;
        if (text.Length == 0) return true;
        buffer ??= new char[TextChunkChars];
        for (var offset = 0; offset < text.Length;)
        {
            var count = Math.Min(buffer.Length, text.Length - offset);
            var read = reader.GetChars(ordinal, offset, buffer, 0, count);
            if (read <= 0 || read > count ||
                !buffer.AsSpan(0, (int)read).SequenceEqual(text.AsSpan(offset, (int)read)))
                return false;
            offset += (int)read;
        }
        return true;
    }
}
