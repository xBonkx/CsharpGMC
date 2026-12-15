using System.Data.Common;

namespace GmcSmeta.Core.Db;

/// <summary>Compare actual SQL evidence with the immutable expected scalar.
/// Opt in to buffered SQL text only for a normal (non-SequentialAccess)
/// SqlClient reader and native string columns. The default uses exact UTF-16
/// chunks. Neither mode changes the reader's SQL or provider buffering.</summary>
internal sealed class SqlNativeValueWitness(bool bufferedSqlText = false)
{
    internal const int TextChunkChars = 1024;
    private char[]? buffer;

    internal bool Matches(DbDataReader reader, int ordinal, SqlWriteValue expected)
    {
        if (reader.IsDBNull(ordinal)) return expected.Value is null;
        if (expected.Value is null || reader.GetFieldType(ordinal) != expected.Value.GetType())
            return false;
        if (expected.Value is not string text)
            return expected.MatchesNative(reader.GetValue(ordinal));

        if (text.Length > SqlWriteBinaryCodec.MaxTextLength) return false;
        // SqlClient GetChars on a buffered reader copies the full string to
        // char[] even for a length probe. GetString uses the buffered value.
        if (bufferedSqlText)
            return string.Equals(text, reader.GetString(ordinal), StringComparison.Ordinal);

        if (reader.GetChars(ordinal, 0, null, 0, 0) != text.Length)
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
