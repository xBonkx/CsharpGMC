using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Restore assigns new IDs. Before moving a standalone KP verify, using
    // the restore routine itself, that every saved m² origin can be remapped.
    // Identity mapping is only a dry run: never rewrite the saved native JSON.
    private static void RequireRestorableKpPositionMetadata(JsonElement snapshot)
    {
        Dictionary<long, long>? systems = null;
        foreach (var row in snapshot.GetProperty("positions").EnumerateArray())
        {
            if (!row.TryGetProperty("extra_json", out var extra) || extra.ValueKind != JsonValueKind.String) continue;
            var metadata = extra.GetString();
            if (string.IsNullOrWhiteSpace(metadata)) continue;
            systems ??= snapshot.GetProperty("systems").EnumerateArray()
                .Select(s => s.GetProperty("id").GetInt64()).ToDictionary(id => id);
            try { _ = AreaCollapsePlan.RemapOriginalLocation(metadata, systems); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                var id = row.GetProperty("id").GetInt64();
                throw new InvalidOperationException($"Перенос КП отменён: корзина не восстановит данные позиции №{id}.", ex);
            }
        }
    }

    // Use the ordinary independently-restorable snapshot, never the discard
    // preview, which deliberately drops data that the trash cannot restore.
    internal static Dictionary<string, object?> CaptureEmptyKpPayload(SqlConnection conn, SqlTransaction tx,
        long document, long owner)
    {
        var dump = BuildContractDump(conn, tx, document, allowStage: false, expectedObjectId: owner);
        RequireEmptyKpPayload(JsonSerializer.SerializeToElement(dump, JsonOptions), document, owner);
        return dump;
    }

    internal static void RequireEmptyKpPayload(JsonElement snapshot, long document, long owner)
    {
        TrashRestoreSafety.ValidateSnapshot(snapshot, "contract");
        var root = snapshot.GetProperty("contracts")[0];
        if (root.GetProperty("id").GetInt64() != document || root.GetProperty("object_id").GetInt64() != owner ||
            snapshot.EnumerateObject().Any(section => section.Name != "contracts" && section.Value.GetArrayLength() != 0))
            throw new SqlWriteDependencyException("В корзину доступно только пустое КП без связанных документов и данных.");
    }

    // Use the lossless standalone snapshot, never the explicit-discard path.
    // The existing restore joins all three native tables and checks every
    // remapped value after recording its receipt.
    internal static Dictionary<string, object?> CapturePopulatedKpPayload(SqlConnection conn, SqlTransaction tx,
        long document, long owner, out RetiredTrashRows rows)
    {
        var dump = BuildContractDump(conn, tx, document, allowStage: false, expectedObjectId: owner, populatedCapture: true);
        var snapshot = JsonSerializer.SerializeToElement(dump, JsonOptions);
        rows = RequirePopulatedKpPayload(snapshot, document, owner);
        RequireOrdinaryForgetColumns(conn, tx, snapshot);
        return dump;
    }

    internal static RetiredTrashRows RequirePopulatedKpPayload(JsonElement snapshot, long document, long owner)
    {
        var rows = ReadOrdinaryForgetRows(snapshot, "contract", snapshot.GetProperty("positions").GetArrayLength());
        if (rows.Documents.Length != 1 || rows.Documents[0] != document || rows.Systems.Length == 0 ||
            snapshot.GetProperty("contracts")[0].GetProperty("object_id").GetInt64() != owner ||
            snapshot.EnumerateObject().Any(s => s.Name is not ("contracts" or "systems" or "positions") &&
                s.Value.GetArrayLength() != 0))
            throw new SqlWriteDependencyException("Доступно только самостоятельное неподписанное КП без зависимых документов.");
        // A reopened S-01 area group carries an operation and original native
        // IDs. Remapping m2_sys alone cannot rebind that protected history.
        // Leave these groups in place instead of restoring an unusable copy.
        if (snapshot.GetProperty("contracts")[0].TryGetProperty("m2_mode",out var mode) &&
            mode.ValueKind==JsonValueKind.String && !string.IsNullOrEmpty(mode.GetString()))
            throw new SqlWriteDependencyException("Перед переносом в корзину разверните группы м².");
        foreach (var row in snapshot.GetProperty("positions").EnumerateArray())
            if (row.TryGetProperty("extra_json",out var extra) && extra.ValueKind==JsonValueKind.String &&
                extra.GetString() is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                using var metadata=JsonDocument.Parse(raw);
                if (metadata.RootElement.ValueKind==JsonValueKind.Object &&
                    metadata.RootElement.EnumerateObject().Any(p=>p.Name is "m2_source" or "m2_sys" or "m2_order" or "m2"))
                    throw new SqlWriteDependencyException("В КП есть свёрнутая позиция м². Сначала разверните её.");
            }
        return rows;
    }

    // A trigger in this transaction can change a directory row or an optional
    // archive even though the pre-write capture holds the external read locks.
    // Reuse the same restore guard for the exact snapshot before COMMIT.
    internal static void RecheckEmptyKpRestoreDependencies(SqlConnection conn, SqlTransaction tx,
        Dictionary<string, object?> dump) =>
        _ = RequireNoExternalDependencies(conn, tx, JsonSerializer.SerializeToElement(dump, JsonOptions));

    // dbo.trash.data is native NVARCHAR. Use the same exact bytes as the
    // standard restoration reader; do not hash a reserialized parsed document.
    internal static string EmptyKpPayloadDigest(Dictionary<string, object?> dump) =>
        Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(JsonSerializer.Serialize(dump, JsonOptions))));

    internal static long KeepEmptyKpPayload(SqlConnection conn, SqlTransaction tx, long document, long owner,
        string title, string objectName, Dictionary<string, object?> dump)
    {
        RequireEmptyKpPayload(JsonSerializer.SerializeToElement(dump, JsonOptions), document, owner);
        return KeepCapturedKpPayload(conn, tx, title, objectName, dump);
    }

    internal static long KeepCapturedKpPayload(SqlConnection conn, SqlTransaction tx, string title,
        string objectName, Dictionary<string, object?> dump) => Store(conn, tx, "contract", title, objectName, dump).Id;
}
