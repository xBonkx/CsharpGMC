using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Absent section: old format, not a witness. New format: [] means no key,
    // [null] a native NULL, [""] an empty value. Only a fixed object key is writable.
    internal sealed record SavedFolderMode(bool Exists, string? Value)
    {
        internal const string Section = "empty_object_mode";
        private static readonly UTF8Encoding ExactText = new(false, true);

        internal string?[] Snapshot() => Exists ? [Value] : [];

        internal static SavedFolderMode? Decode(JsonElement root)
        {
            if (!root.TryGetProperty(Section, out var rows)) return null;
            if (rows.ValueKind == JsonValueKind.Array)
            {
                if (rows.GetArrayLength() == 0) return new(false, null);
                if (rows.GetArrayLength() == 1)
                {
                    if (rows[0].ValueKind == JsonValueKind.Null) return new(true, null);
                    if (rows[0].ValueKind == JsonValueKind.String &&
                        rows[0].GetString() is { Length: <= SqlWriteBinaryCodec.MaxTextLength } value)
                        return new(true, value);
                }
            }
            throw new InvalidDataException("Повреждён исходный режим папки в корзине.");
        }

        internal static SavedFolderMode Read(SqlConnection conn, SqlTransaction tx, long id,
            bool forInsert = false, CancellationToken token = default)
        {
            var key = SqlServerWorkspace.EmptyObjectModeKey(id);
            using var cmd = new SqlCommand("SELECT [key], DATALENGTH([value]), " +
                "CASE WHEN DATALENGTH([value]) <= @limit THEN [value] END FROM dbo.meta" +
                (forInsert ? " WITH(UPDLOCK,HOLDLOCK)" : "") + " WHERE [key]=@key", conn, tx);
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 64).Value = key;
            cmd.Parameters.Add("@limit", SqlDbType.Int).Value = 2 * SqlWriteBinaryCodec.MaxTextLength;
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            var exists = r.Read();
            string? value = null;
            if (exists)
            {
                // SQL collation can match a differently spelled key. Never clone or overwrite it.
                if (r.GetString(0) != key || !r.IsDBNull(1) && r.IsDBNull(2))
                    throw new SqlWriteDependencyException("Точное значение режима папки не подтверждено.");
                if (!r.IsDBNull(2))
                {
                    value = r.GetString(2);
                    if (value.Length > SqlWriteBinaryCodec.MaxTextLength)
                        throw new SqlWriteDependencyException("Значение режима папки превышает размер снимка.");
                    // JSON cannot represent an unpaired UTF-16 surrogate without replacing it.
                    try { _ = ExactText.GetByteCount(value); }
                    catch (EncoderFallbackException)
                    {
                        throw new SqlWriteDependencyException("Режим папки нельзя сохранить в JSON без потери данных.");
                    }
                }
                if (r.Read()) throw new SqlWriteDependencyException("Неоднозначный ключ режима папки.");
            }
            if (r.NextResult()) throw new InvalidDataException("Лишний результат чтения режима папки.");
            token.ThrowIfCancellationRequested();
            return new(exists, value);
        }

        internal void RestoreToNewId(SqlConnection conn, SqlTransaction tx, long newId)
        {
            if (Read(conn, tx, newId, forInsert: true).Exists)
                throw new SqlWriteDependencyException("Ключ режима нового объекта уже занят.");
            if (!Exists) return;
            using var cmd = new SqlCommand("INSERT dbo.meta ([key],[value]) VALUES (@key,@value)", conn, tx);
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 64).Value = SqlServerWorkspace.EmptyObjectModeKey(newId);
            cmd.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = (object?)Value ?? DBNull.Value;
            if (SqlDmlCount.Execute(cmd) != 1)
                throw new SqlWriteDependencyException("Режим папки не восстановлен.");
        }

        internal void RequireCurrent(SqlConnection conn, SqlTransaction tx, long id, CancellationToken token = default)
        {
            if (Read(conn, tx, id, token: token) != this)
                throw new SqlWriteDependencyException("Итоговый режим восстановленной папки не совпадает со снимком.");
        }
    }
}
