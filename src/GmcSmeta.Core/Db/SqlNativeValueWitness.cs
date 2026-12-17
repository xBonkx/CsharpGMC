using System.Data.Common;
using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace GmcSmeta.Core.Db;

/// <summary>Compare actual SQL evidence with the immutable expected scalar.
/// Opt in to buffered SQL text only for a normal (non-SequentialAccess)
/// SqlClient reader and native string columns. Use the sequential option
/// only on forward-read native NVARCHAR(MAX) columns; it does not probe PLP length.</summary>
internal sealed class SqlNativeValueWitness(bool bufferedSqlText = false, bool sequentialSqlText = false)
{
    // Native preservation evidence is a digest, not a submitted mutable scalar.
    // Long peer notes must not inherit the command text/payload length limit.
    // Read text in ordinal order when the caller uses SequentialAccess.
    internal static void WriteEvidence(BinaryWriter writer,DbDataReader reader,int ordinal,CancellationToken token=default)
    {
        if(reader.GetFieldType(ordinal)!=typeof(string))
        {
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(reader.IsDBNull(ordinal)?null:reader.GetValue(ordinal)));
            return;
        }
        using var text=reader.IsDBNull(ordinal)?null:reader.GetTextReader(ordinal);
        WriteTextEvidence(writer,text,token);
    }

    internal static void WriteTextEvidence(BinaryWriter writer,TextReader? text,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        // Reserved native-evidence type tag; this never enters the mutable
        // scalar decoder. The enclosing native graph carries its v2 format.
        writer.Write((byte)255);
        writer.Write(text is not null);
        if(text is null) return;
        var chars=ArrayPool<char>.Shared.Rent(TextChunkChars);
        byte[]? bytes=null;
        try
        {
            var read=text.Read(chars,0,TextChunkChars);
            if(read==0) { writer.Write(0L); return; }
            bytes=ArrayPool<byte>.Shared.Rent(TextChunkChars*sizeof(char));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length=0;
            do
            {
                token.ThrowIfCancellationRequested();
                for(var i=0;i<read;i++)
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i*sizeof(char),sizeof(char)),chars[i]);
                hash.AppendData(bytes,0,read*sizeof(char));
                length=checked(length+read);
            } while((read=text.Read(chars,0,TextChunkChars))!=0);
            token.ThrowIfCancellationRequested();
            writer.Write(length);
            writer.Write(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
            if(bytes is not null) ArrayPool<byte>.Shared.Return(bytes);
        }
    }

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

        if (!sequentialSqlText && reader.GetChars(ordinal, 0, null, 0, 0) != text.Length)
            return false;
        if (text.Length == 0 && !sequentialSqlText) return true;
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
        // Sequential PLP can have unknown length. GetChars reads raw UTF-16
        // code units, including unpaired surrogates, and this one-character
        // probe proves EOF without revisiting the column or decoding it.
        return !sequentialSqlText || reader.GetChars(ordinal, text.Length, buffer, 0, 1) == 0;
    }
}
