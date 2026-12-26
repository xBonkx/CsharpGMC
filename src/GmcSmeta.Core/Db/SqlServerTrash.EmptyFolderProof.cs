using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Only the modern object snapshot (with native mode evidence) opts in.
    // Keep the decoded original, not a row read back from the new ID. Otherwise
    // an edit between a successful COMMIT and F5 would certify a different card.
    internal sealed class EmptyFolderRestoreProof
    {
        private readonly Dictionary<string, object?> header;
        private readonly List<ColumnMeta> columns;

        private EmptyFolderRestoreProof(Dictionary<string, object?> header, List<ColumnMeta> columns)
            => (this.header, this.columns) = (header, columns);

        internal static EmptyFolderRestoreProof? FromSnapshot(SqlConnection conn, SqlTransaction tx, JsonElement root)
        {
            // ValidateSnapshot has already checked section names, duplicates and the single active root.
            if (root.EnumerateObject().Any(p => p.Name != "objects" && p.Name != SavedFolderMode.Section &&
                    p.Value.GetArrayLength() != 0)) return null;
            // Older schemas could not save legal-card membership. Leave their
            // existing restore behaviour unchanged; they are not an empty-folder proof.
            if (!root.TryGetProperty("agreements", out _)) return null;
            foreach (var key in new[] { "contracts", "agreements", "access_lists", "shipments", "metal_links" })
                if (!root.TryGetProperty(key, out var rows) || rows.ValueKind != JsonValueKind.Array)
                    throw new SqlWriteDependencyException("В снимке не подтверждён состав пустой папки: " + key);

            var columns = LoadColumns(conn, tx, ["objects"])["objects"];
            var native = SnapshotRows(root, "objects", columns);
            RequireCompleteSnapshotColumns(columns, native);
            return new(native.Single(), columns);
        }

        internal void RequireSourceHeader(List<Dictionary<string, object?>> rows)
            => VerifyRestoredTable("objects", rows, [header], columns);

        internal void RequireRestored(SqlConnection conn, SqlTransaction tx, long id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (id <= 0 || id == RequiredId(header, "id"))
                throw new SqlWriteDependencyException("Не подтверждён новый ID пустой папки.");
            var remapped = new Dictionary<string, object?>(header, StringComparer.OrdinalIgnoreCase) { ["id"] = id };
            VerifyRestoredTable("objects", DumpRows(conn, tx, "objects", [id], "id"), [remapped], columns);
            var hold = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH(HOLDLOCK)" : "";
            using var cmd = new SqlCommand($"""
                SELECT CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.contracts{hold} WHERE object_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.agreements{hold} WHERE object_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.access_lists{hold} WHERE object_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.shipments{hold} WHERE object_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.metal_entries{hold} WHERE object_id=@id) THEN 1 ELSE 0 END);
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (SqlReadCancellation.Scalar(cmd, token) is not true)
                throw new SqlWriteDependencyException("Восстановленная папка больше не пуста.");
        }
    }
}
