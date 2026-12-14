using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Only provenance of a draft standalone document, never a legal annex,
    // stage, locked document or a document carrying acts. Aliases are fixed.
    internal const string SafeKpSourceLinkPredicate = """
        source.kind=N'kp' AND linked.kind IN(N'kp',N'main')
        AND linked.object_id=source.object_id AND linked.stage_of IS NULL
        AND ISNULL(linked.stage_rest,0)=0 AND ISNULL(linked.locked,0)=0
        AND NOT EXISTS(SELECT 1 FROM dbo.acts protectedAct WHERE protectedAct.contract_id=linked.id)
        """;

    private static void CaptureKpSourceLinks(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<long> contractIds, Dictionary<string, object?> dump)
    {
        var links = new List<Dictionary<string, object?>>();
        // A whole-object dump cannot have same-object provenance outside it.
        if (contractIds.Count == 1)
        {
            using var cmd = new SqlCommand($"""
                SELECT linked.id,linked.base_contract_id,linked.object_id,linked.kind
                FROM dbo.contracts linked JOIN dbo.contracts source ON source.id=linked.base_contract_id
                WHERE source.id=@id AND linked.id<>source.id AND ({SafeKpSourceLinkPredicate})
                ORDER BY linked.id
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractIds[0];
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) links.Add(new()
            {
                ["id"] = SqlInteger.ReadInt64(reader, 0),
                ["base_contract_id"] = SqlInteger.ReadInt64(reader, 1),
                ["object_id"] = SqlInteger.ReadInt64(reader, 2),
                ["kind"] = reader.GetString(3)
            });
        }
        if (links.Count == 0) return;
        dump["kp_source_links"] = links;
        var captured = links.Select(r => SqlInteger.RequireInt64(r["id"])).ToHashSet();
        var other = (List<Dictionary<string, object?>>)dump["contract_links"]!;
        other.RemoveAll(r => captured.Contains(SqlInteger.RequireInt64(r["id"])));
    }

    internal static void DetachKpSourceLinks(SqlConnection conn, SqlTransaction tx, long sourceId)
    {
        // The same SERIALIZABLE transaction has already captured these exact
        // rows in the trash. No content, ownership or legal agreement is changed.
        using var cmd = new SqlCommand($"""
            UPDATE linked SET base_contract_id=NULL
            FROM dbo.contracts linked JOIN dbo.contracts source ON source.id=linked.base_contract_id
            WHERE source.id=@id AND linked.id<>source.id AND ({SafeKpSourceLinkPredicate})
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = sourceId;
        cmd.ExecuteNonQuery();
    }

    private static void ValidateCurrentKpSourceLinks(SqlConnection conn, SqlTransaction tx,
        JsonElement snapshot, bool restoring)
    {
        if (!snapshot.TryGetProperty("kp_source_links", out var links)) return;
        foreach (var link in links.EnumerateArray())
        {
            var id = link.GetProperty("id").GetInt64();
            // Capture may run in a read-only preview; only restoration
            // intends to change the detached link. Protect that row and the
            // absence of acts until commit, including under READ COMMITTED.
            var hint = restoring ? " WITH(UPDLOCK,HOLDLOCK)" : " WITH(HOLDLOCK)";
            using var cmd = new SqlCommand($"""
                SELECT COUNT_BIG(*) FROM dbo.contracts linked{hint}
                JOIN dbo.objects o WITH(HOLDLOCK) ON o.id=linked.object_id
                WHERE linked.id=@id AND linked.object_id=@object AND linked.kind=@kind
                AND o.archived=0 AND linked.stage_of IS NULL AND ISNULL(linked.stage_rest,0)=0
                AND ISNULL(linked.locked,0)=0
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WITH(HOLDLOCK) WHERE a.contract_id=linked.id)
                AND (linked.base_contract_id IS NULL OR (@restore=0 AND linked.base_contract_id=@source))
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = link.GetProperty("object_id").GetInt64();
            cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = link.GetProperty("base_contract_id").GetInt64();
            cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = link.GetProperty("kind").GetString()!;
            cmd.Parameters.Add("@restore", SqlDbType.Bit).Value = restoring;
            if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 1)
                throw new InvalidOperationException($"Производный документ ID {id} изменён, удалён, заблокирован или связан с актами. Связь с исходным КП не будет перезаписана.");
        }
    }

    private static void RestoreKpSourceLinks(SqlConnection conn, SqlTransaction tx, JsonElement snapshot,
        IReadOnlyDictionary<long, long> restored)
    {
        if (!snapshot.TryGetProperty("kp_source_links", out var links)) return;
        foreach (var link in links.EnumerateArray())
        {
            if (!restored.TryGetValue(link.GetProperty("base_contract_id").GetInt64(), out var newId))
                throw new InvalidDataException("Исходное КП не восстановлено.");
            using var cmd = new SqlCommand("""
                UPDATE linked SET base_contract_id=@source FROM dbo.contracts linked
                JOIN dbo.contracts source ON source.id=@source AND source.kind=N'kp'
                    AND source.object_id=linked.object_id
                WHERE linked.id=@id AND linked.base_contract_id IS NULL
                """, conn, tx);
            cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = newId;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = link.GetProperty("id").GetInt64();
            if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Связь производного документа изменилась или выбран другой объект для восстановления КП.");
        }
    }
}
