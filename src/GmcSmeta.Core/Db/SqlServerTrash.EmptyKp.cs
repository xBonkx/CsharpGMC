using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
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
        return Store(conn, tx, "contract", title, objectName, dump).Id;
    }
}
