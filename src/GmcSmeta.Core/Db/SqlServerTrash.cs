using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// «Корзина» SQL Server — перенос trash.py: перед удалением объекта или документа его
/// строки целиком (JSON-снимок) копируются в dbo.trash: документы, разделы, позиции
/// с комплектующими, закупки и движения, акты КС-2 и их строки, выдача, СМР-затраты,
/// файлы, спецификации; для объекта — сам объект, допуски и ведомости.
/// Двоичные данные, кроме служебной версии строки договора, блокируют удаление.
/// Восстановление со сменой id —
/// в SqlServerTrashRestore (partial этого же класса).
/// </summary>
public static partial class SqlServerTrash
{
    public const int Days = 30;

    /// <summary>Полная копия объекта перед удалением (trash.keep_object). Возвращает id записи корзины.</summary>
    public static long KeepObject(SqlConnection conn, SqlTransaction tx, long objectId) =>
        KeepObject(conn, tx, objectId, null);

    internal static long KeepObject(SqlConnection conn, SqlTransaction tx, long objectId, string? reviewedSnapshot)
    {
        var dump = BuildObjectDump(conn, tx, objectId, out var currentSnapshot);
        if (reviewedSnapshot is not null && reviewedSnapshot != currentSnapshot)
            throw new DBConcurrencyException("Содержимое или реквизиты папки изменились после подтверждения. Удаление отменено.");
        // The labels must describe the very same native row as the stored payload.
        var header = ((List<Dictionary<string, object?>>)dump["objects"]!).Single();
        var name = header["name"] as string ?? "";
        return Store(conn, tx, "object", name, name, dump).Id;
    }

    internal static IReadOnlyList<string> ValidateObjectDeletion(SqlConnection conn, SqlTransaction tx, long objectId,
        out string reviewedSnapshot) => DescribeValidatedRows(BuildObjectDump(conn, tx, objectId, out reviewedSnapshot));

    private static Dictionary<string, object?> BuildObjectDump(SqlConnection conn, SqlTransaction tx, long objectId,
        out string reviewedSnapshot) => BuildObjectDump(conn,tx,objectId,out reviewedSnapshot,out _,protectedEmpty:false);

    private static Dictionary<string, object?> BuildObjectDump(SqlConnection conn, SqlTransaction tx, long objectId,
        out string reviewedSnapshot, out EmptyFolderRestoreProof? emptyProof, bool protectedEmpty)
    {
        SqlServerWorkspace.RequireDeletionScope(conn, tx, objectId, wholeObject: true);
        var contractIds = IdList(conn, tx,
            "SELECT id FROM dbo.contracts WHERE object_id=@id ORDER BY [order],id", objectId);
        var dump = DumpContracts(conn, tx, contractIds);
        // Python: строки по позициям своей копии, затем дополняем строками по ведомостям объекта.
        var shipmentLines = (List<Dictionary<string, object?>>)dump["shipment_lines"]!;
        var have = shipmentLines.Select(r => SqlInteger.RequireInt64(r["id"])).ToHashSet();
        var shipments = DumpRows(conn, tx, "shipments", [objectId], "object_id");
        var shipmentIds = shipments.Select(row => RequiredId(row, "id")).ToArray();
        var extra = DumpRows(conn, tx, "shipment_lines", shipmentIds, "shipment_id");
        shipmentLines.AddRange(extra.Where(r => !have.Contains(SqlInteger.RequireInt64(r["id"]))));
        if (SqlServerAgreements.Enabled(conn, tx))
        {
            var cards = DumpRows(conn, tx, "agreements", new List<long> { objectId }, "object_id");
            var legalIds = cards.Select(row => RequiredId(row, "id")).ToArray();
            foreach (var card in cards) card.Remove("row_version");
            dump["agreements"] = cards;
            dump["agreement_files"] = DumpRows(conn, tx, "agreement_files", legalIds, "agreement_id");
        }
        dump[SavedFolderMode.Section] = SavedFolderMode.Read(conn, tx, objectId, forInsert: protectedEmpty && tx.IsolationLevel==IsolationLevel.ReadCommitted).Snapshot();
        dump["objects"] = DumpRows(conn, tx, "objects", new List<long> { objectId }, "id");
        dump["access_lists"] = DumpRows(conn, tx, "access_lists", new List<long> { objectId }, "object_id");
        dump["shipments"] = shipments;
        // Связи за пределами копии (mssql-ветка trash.keep_object): metal_entries.object_id
        // обнуляется при удалении — restore возвращает ссылку по этим парам.
        dump["metal_links"] = DumpLinkRows(conn, tx, "metal_entries", "object_id", objectId);

        // Fail closed BEFORE the caller deletes rows in its transaction: only a
        // lossless, independently restorable open snapshot may enter the trash.
        var snapshot = JsonSerializer.SerializeToElement(dump, JsonOptions);
        TrashRestoreSafety.ValidateSnapshot(snapshot, "object");
        emptyProof = EmptyFolderRestoreProof.FromSnapshot(conn, tx, snapshot);
        if (emptyProof is { } empty)
        {
            // Validate the JSON against the actual row (including SQL NULL,
            // dates and UTF-16 text) before it becomes the copy in the trash.
            empty.RequireSourceHeader((List<Dictionary<string, object?>>)dump["objects"]!);
        }
        RequireNoExternalDependencies(conn, tx, snapshot);
        // A position, folder header or legal card can change without changing the list of document IDs.
        // Both confirmation and Store must refer to the same validated trash payload.
        reviewedSnapshot = protectedEmpty ? NativeTrashPayloadDigest(snapshot.GetRawText()) : SqlActSignatureCommand.Digest(snapshot);
        return dump;
    }

    /// <summary>Полная копия документа перед удалением (trash.keep_contract). Возвращает id записи корзины.</summary>
    public static long KeepContract(SqlConnection conn, SqlTransaction tx, long contractId, bool allowStage = false,
        long? expectedObjectId = null, string? confirmedDiscard = null) =>
        KeepContractCore(conn, tx, contractId, allowStage, expectedObjectId, confirmedDiscard, null).Id;

    internal static (long Id, string Payload, IReadOnlyList<ContractDeleteSourceLink> SourceLinks)
        KeepContractWithPayload(SqlConnection conn, SqlTransaction tx, long contractId, long? expectedObjectId,
            string? confirmedDiscard) =>
        KeepContractCore(conn, tx, contractId, false, expectedObjectId, confirmedDiscard, null, captureSourceLinks: true);

    internal static void RequireLifecyclePair(SqlConnection conn, SqlTransaction tx, bool locked,
        string moveKind, string restoreKind, CancellationToken token)
    {
        if (!SqlWriteProtocolAdmission.IsFixture32Kind(moveKind) ||
            !SqlWriteProtocolAdmission.IsFixture32Kind(restoreKind) ||
            !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token))
            throw new SqlWriteDependencyException("Перенос и восстановление документа должны быть допущены вместе.");
        var hint = locked ? " WITH(HOLDLOCK)" : "";
        using var cmd = new SqlCommand($"""
            SELECT COUNT_BIG(DISTINCT kind COLLATE Latin1_General_100_BIN2) FROM dbo.gmc_write_adapters{hint}
            WHERE protocol_version=2 AND enabled=1 AND
              ((kind COLLATE Latin1_General_100_BIN2=@move AND DATALENGTH(kind)=DATALENGTH(@move)) OR
               (kind COLLATE Latin1_General_100_BIN2=@restore AND DATALENGTH(kind)=DATALENGTH(@restore)));
            """, conn, tx);
        cmd.Parameters.Add("@move", SqlDbType.NVarChar, 64).Value = moveKind;
        cmd.Parameters.Add("@restore", SqlDbType.NVarChar, 64).Value = restoreKind;
        if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd, token)) != 2)
            throw new SqlWriteDependencyException("На этом подключении нельзя безопасно перенести и восстановить документ.");
    }

    internal sealed record StageDeletionProof(string Digest, int Systems, int Positions)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? EmptyRestSource { get; init; }
    }

    internal static StageDeletionProof CaptureEmptyRestDeletionProof(SqlConnection conn, SqlTransaction tx, long restId, string source) =>
        StageProof(BuildContractDump(conn, tx, restId, allowStage: true, expectedObjectId: null,
            allowStageAgreement: true, emptyRestSource: source)) with { EmptyRestSource = source };

    internal static void RequireRetiredRestExternalLinksAbsent(SqlConnection conn, SqlTransaction tx, long oldId) =>
        _ = RequireNoExternalDependencies(conn, tx, JsonSerializer.SerializeToElement(new { contracts = new[] { new { id = oldId } } }));

    // Compare every persisted native value (including the original lock
    // timestamp). Only the root ID may change under trash remapping.
    internal static void RequireRestoredEmptyRestHeader(SqlConnection conn, SqlTransaction tx,
        long restoredId, long oldId, StageDeletionProof expected)
    {
        if (restoredId == oldId || expected.EmptyRestSource is null)
            throw new InvalidDataException("Нет исходного снимка пустого остатка.");
        var dump = BuildContractDump(conn, tx, restoredId, true, null,
            allowStageAgreement: true, emptyRestSource: expected.EmptyRestSource);
        var row = ((List<Dictionary<string, object?>>)dump["contracts"]!).Single();
        if (RequiredId(row, "id") != restoredId) throw new InvalidDataException("Неверный ID остатка.");
        row["id"] = oldId;
        if (StageProof(dump).Digest != expected.Digest)
            throw new SqlWriteDependencyException("Восстановленная запись остатка отличается от удалённой.");
    }

    internal static StageDeletionProof CaptureStageDeletionProof(SqlConnection conn, SqlTransaction tx, long stageId) =>
        StageProof(BuildContractDump(conn, tx, stageId, allowStage: true, expectedObjectId: null,
            checkExternal: false, allowStageAgreement: true));

    internal static long KeepStageContract(SqlConnection conn, SqlTransaction tx, long stageId, StageDeletionProof expected) =>
        KeepContractCore(conn, tx, stageId, true, null, null, expected).Id;

    private static StageDeletionProof StageProof(Dictionary<string, object?> dump) =>
        new(SqlActSignatureCommand.Digest(dump),
            ((List<Dictionary<string, object?>>)dump["systems"]!).Count,
            ((List<Dictionary<string, object?>>)dump["positions"]!).Count);

    private static (long Id, string Payload, IReadOnlyList<ContractDeleteSourceLink> SourceLinks)
        KeepContractCore(SqlConnection conn, SqlTransaction tx, long contractId, bool allowStage,
            long? expectedObjectId, string? confirmedDiscard, StageDeletionProof? stageProof, bool captureSourceLinks = false)
    {
        string title, objectName;
        using (var cmd = new SqlCommand(
            "SELECT c.kind,c.number,c.[date],c.name,o.name FROM dbo.contracts c " +
            "JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Документ не найден.");
            string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            title = Documents.ContractTitleText(Text(0), Text(1), Text(2), Text(3));
            objectName = Text(4);
        }

        Dictionary<string, object?> dump;
        if (confirmedDiscard is null)
            dump = BuildContractDump(conn, tx, contractId, allowStage, expectedObjectId,
                allowStageAgreement: stageProof is not null, emptyRestSource: stageProof?.EmptyRestSource);
        else
        {
            if (allowStage || expectedObjectId is null)
                throw new InvalidOperationException("Подтверждённое удаление доступно только отдельному КП.");
            var preview = BuildContractDiscardPreview(conn, tx, contractId, expectedObjectId.Value);
            if (preview.Token != confirmedDiscard)
                throw new InvalidOperationException("Состав удаляемых данных изменился. Повторите проверку.");
            dump = preview.Dump;
        }
        // Use the links from the exact validated dump going into Store,
        // never a second query after its INSERT (which can fire triggers).
        var sourceLinks = captureSourceLinks ? CaptureContractDeleteSourceLinks(dump) : [];
        var stored = Store(conn, tx, "contract", title, objectName, dump, stageProof);
        return (stored.Id, stored.Payload, sourceLinks);
    }

    internal static IReadOnlyList<string> ValidateContractDeletion(SqlConnection conn, SqlTransaction tx, long contractId, long objectId) =>
        DescribeValidatedRows(BuildContractDump(conn, tx, contractId, allowStage: false, expectedObjectId: objectId));

    // Only validated, restorable data may be offered for deletion. These counts
    // are taken from the very snapshot preflight checked, not a second query.
    private static IReadOnlyList<string> DescribeValidatedRows(Dictionary<string, object?> dump)
    {
        int Count(string key) => dump.TryGetValue(key, out var value) &&
            value is List<Dictionary<string, object?>> rows ? rows.Count : 0;
        return WorkspaceDeletePresentation.SnapshotDetails(Count("agreements"),
            Count("systems"), Count("positions")).Concat(Count("kp_source_links") == 0 ? Array.Empty<string>() :
                new[] { $"производные документы: {Count("kp_source_links")}; они сохранятся, связь с исходным КП вернётся при восстановлении из корзины" }).ToArray();
    }

    private static Dictionary<string, object?> BuildContractDump(SqlConnection conn, SqlTransaction tx,
        long contractId, bool allowStage, long? expectedObjectId, bool checkExternal = true,
        bool allowStageAgreement = false, string? emptyRestSource = null, bool populatedCapture = false,
        bool procurementCapture = false, bool legacyAreaCapture = false, bool batchOrdinaryDeletionScope = false, bool procurementReduction = false)
    {
        if (batchOrdinaryDeletionScope && (allowStage || expectedObjectId is not > 0 || !populatedCapture ||
            procurementCapture || legacyAreaCapture || allowStageAgreement || emptyRestSource is not null))
            throw new SqlWriteDependencyException("Ordinary populated deletion scope requires a standalone document.");
        if (!allowStage)
            using (StartupTrace.MeasureOrdinaryKpTrashDetail("payload_deletion_scope"))
                SqlServerWorkspace.RequireDeletionScope(conn, tx, contractId, wholeObject: false,
                    expectedObjectId: expectedObjectId, typedDependency: populatedCapture, batchOrdinaryPopulated:batchOrdinaryDeletionScope);
        using var dumpTiming=StartupTrace.MeasureOrdinaryKpTrashDetail("payload_dump_tables");
        var dump = DumpContracts(conn, tx, new List<long> { contractId });
        dumpTiming?.Dispose();
        if (emptyRestSource is not null) dump.Add(TrashRestoreSafety.EmptyRestMarker, emptyRestSource);
        // Do not allow irreversible loss that the current restore cannot recover.
        using var validationTiming=StartupTrace.MeasureOrdinaryKpTrashDetail("payload_validate_snapshot");
        var snapshot = JsonSerializer.SerializeToElement(dump, JsonOptions);
        if (emptyRestSource is not null) TrashRestoreSafety.ValidateEmptyRestSnapshot(snapshot, emptyRestSource);
        else if (populatedCapture) TrashRestoreSafety.ValidatePopulatedKpCapture(snapshot, procurementCapture,
            legacyArea:legacyAreaCapture);
        else TrashRestoreSafety.ValidateSnapshot(snapshot, "contract", allowStage, allowStageAgreement);
        validationTiming?.Dispose();
        if (!allowStage)
            using (StartupTrace.MeasureOrdinaryKpTrashDetail("payload_remap_metadata"))
                if (!(procurementCapture || procurementReduction) || LegacyAreaTrashProof.CaptureCopied(snapshot,contractId) is null)
                    RequireRestorableKpPositionMetadata(snapshot);
        using (StartupTrace.MeasureOrdinaryKpTrashDetail("payload_source_links"))
            ValidateCurrentKpSourceLinks(conn, tx, snapshot, restoring: false);
        if (checkExternal)
            using (StartupTrace.MeasureOrdinaryKpTrashDetail("payload_external_dependencies"))
                RequireNoExternalDependencies(conn, tx, snapshot);
        return dump;
    }

    /// <summary>Дата, когда запись корзины будет удалена (trash.days_left).</summary>
    public static DateTime ExpiresAt(DateTime deletedAt) => deletedAt.AddDays(Days);

    // ---------------------------------------------------------------- внутреннее

    /// <summary>Снимок документов целиком — общий для объекта и одного документа (trash._dump_contracts).</summary>
    private static Dictionary<string, object?> DumpContracts(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<long> contractIds)
    {
        var dump = new Dictionary<string, object?>();
        using var treeTiming=StartupTrace.MeasureOrdinaryKpTrashDetail("payload_dump_tree");
        dump["contracts"] = DumpRows(conn, tx, "contracts", contractIds, "id");
        var systems = DumpRows(conn, tx, "systems", contractIds, "contract_id");
        dump["systems"] = systems;
        var systemIds = systems.Select(row => RequiredId(row, "id")).ToArray();
        var positions = DumpRows(conn, tx, "positions", systemIds, "system_id");
        dump["positions"] = positions;
        var positionIds = positions.Select(row => RequiredId(row, "id")).ToArray();
        treeTiming?.Dispose();
        using var dependentTiming=StartupTrace.MeasureOrdinaryKpTrashDetail("payload_dump_dependents");
        dump["procurement"] = DumpRows(conn, tx, "procurement", positionIds, "position_id");
        dump["movements"] = DumpRows(conn, tx, "movements", positionIds, "position_id");
        var acts = DumpRows(conn, tx, "acts", contractIds, "contract_id");
        dump["acts"] = acts;
        var actIds = acts.Select(row => RequiredId(row, "id")).ToArray();
        dump["act_lines"] = DumpRows(conn, tx, "act_lines", actIds, "act_id");
        dump["shipment_lines"] = DumpRows(conn, tx, "shipment_lines", positionIds, "position_id");
        dump["smr_costs"] = DumpRows(conn, tx, "smr_costs", contractIds, "contract_id");
        dump["attachments"] = DumpRows(conn, tx, "attachments", contractIds, "contract_id");
        dump["spec_revisions"] = DumpRows(conn, tx, "spec_revisions", contractIds, "contract_id");
        // mssql-ветка trash._dump_contracts: держатели ссылок за пределами копии. Удаление
        // обнуляет base_contract_id и price_history.contract_id — restore возвращает их по парам.
        dump["contract_links"] = DumpRows(conn, tx, "contracts", contractIds, "base_contract_id")
            .Where(r => !contractIds.Contains(SqlInteger.RequireInt64(r["id"])))
            .Select(r => new Dictionary<string, object?>
            {
                ["id"] = r["id"],
                ["base_contract_id"] = r["base_contract_id"],
            }).ToList();
        CaptureKpSourceLinks(conn, tx, contractIds, dump);
        dump["price_links"] = DumpRows(conn, tx, "price_history", contractIds, "contract_id")
            .Select(r => new Dictionary<string, object?>
            {
                ["id"] = r["id"],
                ["contract_id"] = r["contract_id"],
            }).ToList();
        return dump;
    }

    /// <summary>Записать снимок в корзину (trash._store): число позиций и пользователь — как в Python.</summary>
    private static (long Id, string Payload) Store(SqlConnection conn, SqlTransaction tx, string kind, string title,
        string objectName, Dictionary<string, object?> dump, StageDeletionProof? stageProof = null)
    {
        var payload = JsonSerializer.Serialize(dump, JsonOptions);
        var positions = ((List<Dictionary<string, object?>>)dump["positions"]!).Count;
        if (stageProof is not null)
        {
            using var source = new StringReader(payload);
            if (stageProof.Systems != ((List<Dictionary<string, object?>>)dump["systems"]!).Count ||
                stageProof.Positions != positions || stageProof.Digest != DigestPayload(source))
                throw new SqlWriteDependencyException("Состав удаляемого этапа изменился после подтверждения.");

        }
        using var cmd = new SqlCommand(
            """
            DECLARE @created TABLE(id bigint NOT NULL, deleted_at datetime2(7) NOT NULL);
            INSERT dbo.trash (kind,title,object_name,[rows],deleted_at,deleted_by,data)
            OUTPUT INSERTED.id,INSERTED.deleted_at INTO @created VALUES (@kind,@title,@object,@rows,@at,@by,@data);
            SELECT c.id AS id FROM dbo.trash t JOIN @created c ON c.id=t.id
            WHERE t.[rows]=@rows AND t.deleted_at=c.deleted_at
                AND DATALENGTH(t.kind)=DATALENGTH(@kind) AND CONVERT(varbinary(max),t.kind)=CONVERT(varbinary(max),@kind)
                AND DATALENGTH(t.title)=DATALENGTH(@title) AND CONVERT(varbinary(max),t.title)=CONVERT(varbinary(max),@title)
                AND DATALENGTH(t.object_name)=DATALENGTH(@object) AND CONVERT(varbinary(max),t.object_name)=CONVERT(varbinary(max),@object)
                AND DATALENGTH(t.deleted_by)=DATALENGTH(@by) AND CONVERT(varbinary(max),t.deleted_by)=CONVERT(varbinary(max),@by)
                AND DATALENGTH(t.data)=DATALENGTH(@data) AND CONVERT(varbinary(max),t.data)=CONVERT(varbinary(max),@data);
            """, conn, tx);
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = kind;
        cmd.Parameters.Add("@title", SqlDbType.NVarChar, -1).Value = title;
        cmd.Parameters.Add("@object", SqlDbType.NVarChar, -1).Value = objectName;
        cmd.Parameters.Add("@rows", SqlDbType.BigInt).Value = positions;
        cmd.Parameters.Add("@at", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@by", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
        cmd.Parameters.Add("@data", SqlDbType.NVarChar, -1).Value = payload;
        using var r = cmd.ExecuteReader();
        if (r.FieldCount != 1 || r.GetName(0) != "id" || r.GetFieldType(0) != typeof(long) ||
            !r.Read() || r.IsDBNull(0))
            throw new DBConcurrencyException("Не подтверждена сохранённая запись корзины.");
        var id = r.GetInt64(0);
        if (id <= 0 || r.Read() || r.NextResult())
            throw new DBConcurrencyException("Неоднозначный результат сохранения в корзину.");
        return (id, payload);
    }

    // Keep the existing SHA-256 of exact UTF-8 JSON bytes. A stateful writer
    // preserves surrogate pairs across reader chunks without allocating a
    // second full payload or a full UTF-8 byte array.
    internal static string DigestPayload(TextReader source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true))
        {
            var buffer = new char[4096];
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                writer.Write(buffer, 0, count);
            }
        }
        token.ThrowIfCancellationRequested();
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Все колонки строк таблицы, подходящих по ключу, по возрастанию id (как trash._rows).</summary>
    private static List<Dictionary<string, object?>> DumpRows(SqlConnection conn, SqlTransaction tx,
        string table, IReadOnlyList<long> ids, string column)
    {
        var rows = new List<Dictionary<string, object?>>();
        if (ids.Count == 0) return rows;
        // В списке только внутренние id — без параметров, как в SQLite-переносе.
        var list = string.Join(", ", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        using var cmd = new SqlCommand(
            $"SELECT * FROM dbo.[{table}] WHERE [{column}] IN ({list}) ORDER BY id", conn, tx);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < r.FieldCount; i++)
            {
                var value = r.IsDBNull(i) ? null : r.GetValue(i);
                var name = r.GetName(i);
                if (TrashRestoreSafety.ShouldStoreColumn(table, name, value))
                    row[name] = value;
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Пары (id, колонка-ссылка) для relink-таблиц за пределами копии.</summary>
    private static List<Dictionary<string, object?>> DumpLinkRows(SqlConnection conn, SqlTransaction tx,
        string table, string column, long id)
    {
        var rows = new List<Dictionary<string, object?>>();
        using var cmd = new SqlCommand(
            $"SELECT id, [{column}] FROM dbo.[{table}] WHERE [{column}]=@id ORDER BY id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var r = cmd.ExecuteReader();
        while (r.Read())
            rows.Add(new Dictionary<string, object?>
            {
                ["id"] = SqlInteger.ReadInt64(r, 0),
                [column] = r.IsDBNull(1) ? null : SqlInteger.ReadInt64(r, 1),
            });
        return rows;
    }

    private static List<long> IdList(SqlConnection conn, SqlTransaction tx, string sql, long id)
    {
        var result = new List<long>();
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result.Add(SqlInteger.ReadInt64(r, 0));
        return result;
    }
}
