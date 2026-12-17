using System.Data;
using System.Text;
using System.Text.Json;
using System.Xml;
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

    internal sealed record ContractDeleteSourceLink(long Id, long ContractId, long ObjectId, string Kind);

    private static ContractDeleteSourceLink[] CaptureContractDeleteSourceLinks(Dictionary<string, object?> dump) =>
        dump.TryGetValue("kp_source_links", out var witnesses) && witnesses is List<Dictionary<string, object?>> rows
            ? rows.Select(row => new ContractDeleteSourceLink(RequiredId(row, "id"),
                RequiredId(row, "base_contract_id"), RequiredId(row, "object_id"), (string)row["kind"]!)).ToArray()
            : [];

    internal static string EncodeContractDeleteSourceLinks(long sourceId, long objectId, IReadOnlyList<ContractDeleteSourceLink> links)
    {
        if (sourceId <= 0 || objectId <= 0) throw new ArgumentOutOfRangeException(nameof(sourceId));
        // At most the already captured/validated source links from the
        // trash snapshot, not another document graph or a SQL read-to-end.
        var payload = new StringBuilder();
        using (var xml = XmlWriter.Create(payload, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            xml.WriteStartElement("links");
            long previous = 0;
            foreach (var link in links)
            {
                if (link.Id <= previous || link.Id == sourceId || link.ContractId != sourceId ||
                    link.ObjectId != objectId || link.Kind is not ("kp" or "main"))
                    throw new InvalidDataException("Недопустимый состав производных документов КП.");
                xml.WriteStartElement("link");
                xml.WriteAttributeString("id", XmlConvert.ToString(link.Id));
                xml.WriteAttributeString("object", XmlConvert.ToString(link.ObjectId));
                xml.WriteAttributeString("kind", link.Kind);
                xml.WriteEndElement();
                previous = link.Id;
            }
            xml.WriteEndElement();
        }
        return payload.ToString();
    }

    internal static void DetachCapturedContractKpSourceLinks(SqlConnection conn, SqlTransaction tx,
        long sourceId, long objectId, IReadOnlyList<ContractDeleteSourceLink> links)
    {
        if (links.Count == 0) return;
        // Transfer the exact, already validated trash link set in the
        // existing provider batch. Only a snapshot member can be detached.
        using var cmd = new SqlCommand($"""
            INSERT #contract_delete_keys (kind,id,link_object_id,link_kind)
            SELECT 11,x.node.value('(@id)[1]','bigint'),x.node.value('(@object)[1]','bigint'),x.node.value('(@kind)[1]','nvarchar(16)')
            FROM @links.nodes('/links/link') x(node);
            IF @@ROWCOUNT<>@link_count THROW 51007,'Unexpected contract deletion link witness',1;
            UPDATE linked SET base_contract_id=NULL
            FROM dbo.contracts linked
            JOIN #contract_delete_keys snapshot ON snapshot.kind=11 AND snapshot.id=linked.id
                AND snapshot.link_object_id=linked.object_id AND DATALENGTH(linked.kind)=DATALENGTH(snapshot.link_kind)
                AND CONVERT(varbinary(32),linked.kind)=CONVERT(varbinary(32),snapshot.link_kind)
            JOIN dbo.contracts source ON source.id=linked.base_contract_id
            WHERE source.id=@id AND linked.id<>source.id AND ({SafeKpSourceLinkPredicate})
            """, conn, tx);
        cmd.Parameters.Add("@links", SqlDbType.Xml).Value = EncodeContractDeleteSourceLinks(sourceId, objectId, links);
        cmd.Parameters.Add("@link_count", SqlDbType.Int).Value = links.Count;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = sourceId;
        if (SqlDmlCount.Execute(cmd) != links.Count)
            throw new DBConcurrencyException("Состав производных документов КП изменился после записи в корзину.");
    }

    // Four parameters per link, bounded below SQL Server's 2100-parameter
    // limit. Preserve canonical IDs and use the same typed relation for
    // capture/restore validation and remapped UPDATE.
    private static string BindKpSourceLinks(SqlCommand cmd, JsonElement[] batch,
        IReadOnlyDictionary<long, long>? restored = null)
    {
        var tuples = new string[batch.Length];
        for (var i = 0; i < batch.Length; i++)
        {
            var link = batch[i];
            var source = link.GetProperty("base_contract_id").GetInt64();
            if (restored is not null && !restored.TryGetValue(source, out source))
                throw new InvalidDataException("Исходное КП не восстановлено.");
            cmd.Parameters.Add("@id" + i, SqlDbType.BigInt).Value = link.GetProperty("id").GetInt64();
            cmd.Parameters.Add("@object" + i, SqlDbType.BigInt).Value = link.GetProperty("object_id").GetInt64();
            cmd.Parameters.Add("@source" + i, SqlDbType.BigInt).Value = source;
            cmd.Parameters.Add("@kind" + i, SqlDbType.NVarChar, 16).Value = link.GetProperty("kind").GetString()!;
            tuples[i] = $"(@id{i},@object{i},@source{i},@kind{i})";
        }
        return "(VALUES " + string.Join(",", tuples) + ") wanted(id,object_id,source_id,kind)";
    }

    private static IEnumerable<JsonElement[]> KpSourceLinkBatches(JsonElement snapshot) =>
        snapshot.TryGetProperty("kp_source_links", out var links)
            ? links.EnumerateArray().OrderBy(link => link.GetProperty("id").GetInt64()).Chunk(256)
            : [];

    private static void ValidateCurrentKpSourceLinks(SqlConnection conn, SqlTransaction tx,
        JsonElement snapshot, bool restoring)
    {
        // Only restoration intends to change the detached links. Retain the
        // protected rows and the absence of acts until commit.
        var hint = restoring ? " WITH(UPDLOCK,HOLDLOCK)" : " WITH(HOLDLOCK)";
        foreach (var batch in KpSourceLinkBatches(snapshot))
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            var wanted = BindKpSourceLinks(cmd, batch);
            cmd.Parameters.Add("@restore", SqlDbType.Bit).Value = restoring;
            cmd.CommandText = $"""
                SELECT linked.id FROM {wanted}
                JOIN dbo.contracts linked{hint} ON linked.id=wanted.id
                    AND linked.object_id=wanted.object_id AND linked.kind=wanted.kind
                JOIN dbo.objects o WITH(HOLDLOCK) ON o.id=linked.object_id
                WHERE o.archived=0 AND linked.stage_of IS NULL AND ISNULL(linked.stage_rest,0)=0
                AND ISNULL(linked.locked,0)=0
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WITH(HOLDLOCK) WHERE a.contract_id=linked.id)
                AND (linked.base_contract_id IS NULL OR (@restore=0 AND linked.base_contract_id=wanted.source_id))
                """;
            var missing = batch.Select(link => link.GetProperty("id").GetInt64()).ToHashSet();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                if (!missing.Remove(SqlInteger.ReadInt64(reader, 0)))
                    throw new InvalidDataException("Неоднозначная связь производного КП.");
            if (reader.NextResult())
                throw new InvalidDataException("Неоднозначный результат проверки производных КП.");
            if (missing.Count != 0)
                throw new InvalidOperationException($"Производный документ ID {missing.Min()} изменён, удалён, заблокирован или связан с актами. Связь с исходным КП не будет перезаписана.");
        }
    }

    private static void RestoreKpSourceLinks(SqlConnection conn, SqlTransaction tx, JsonElement snapshot,
        IReadOnlyDictionary<long, long> restored)
    {
        foreach (var batch in KpSourceLinkBatches(snapshot))
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            var wanted = BindKpSourceLinks(cmd, batch, restored);
            cmd.CommandText = $"""
                UPDATE linked SET base_contract_id=wanted.source_id
                FROM dbo.contracts linked
                JOIN {wanted} ON wanted.id=linked.id AND wanted.object_id=linked.object_id AND wanted.kind=linked.kind
                JOIN dbo.contracts source ON source.id=wanted.source_id AND source.kind=N'kp'
                    AND source.object_id=linked.object_id
                WHERE linked.base_contract_id IS NULL
                """;
            if (SqlDmlCount.Execute(cmd) != batch.Length)
                throw new DBConcurrencyException("Связь производного документа изменилась или выбран другой объект для восстановления КП.");
        }
    }
}
