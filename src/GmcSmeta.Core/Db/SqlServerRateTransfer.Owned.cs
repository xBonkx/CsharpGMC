using System.Data;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    private static string ColumnOfRate(int field) => field switch
    {
        RateFields.WorkCost => "work_cost", RateFields.WorkSell => "work_sell",
        RateFields.PurchasePrice => "purchase_price", RateFields.Price => "price",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private static string ResetRateFormulas(string? original, IEnumerable<int> fields)
    {
        try
        {
            var node = string.IsNullOrWhiteSpace(original) ? new JsonObject() :
                JsonNode.Parse(original) as JsonObject ?? throw new FormatException("Некорректный JSON формул.");
            foreach (var field in fields) node.Remove(ColumnOfRate(field));
            return node.ToJsonString();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException)
        {
            throw new InvalidOperationException("Нельзя безопасно обновить формулы позиции: " + ex.Message);
        }
    }

    private const int MaxReadRows = 5000;

    private static TagRules ReadOwnedRules(SqlConnection conn, SqlTransaction tx, int sourceId, int targetId)
    {
        using var cmd = new SqlCommand(HoldRateTables("""
            SELECT t.[key], t.rules FROM dbo.tags t
            WHERE t.[key] IN (SELECT c.form FROM dbo.contracts c WHERE c.id IN (@source,@target))
            """), conn, tx);
        AddPair(cmd, sourceId, targetId);
        using var reader = cmd.ExecuteReader();
        return TagRules.Read(reader);
    }

    private static void AddPair(SqlCommand cmd, int sourceId, int targetId)
    {
        cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceId;
        cmd.Parameters.Add("@target", SqlDbType.BigInt).Value = targetId;
    }

    internal sealed record NativeRateRow(int Owner, long Id, double? WorkCost, double? WorkSell,
        double? PurchasePrice, double? Price, string? Formulas, long? ProcurementId, long? Supplier,
        DateTime? UpdatedAt, string? UpdatedBy, long System = 0, long? Parent = null, long? StageSource = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        bool? PlannedPurchaseEligible = null)
    {
        internal object? Value(string field) => field switch
        {
            "work_cost" => WorkCost, "work_sell" => WorkSell, "purchase_price" => PurchasePrice,
            "price" => Price, "formulas" => Formulas, "supplier_id" => Supplier,
            "updated_at" => UpdatedAt, "updated_by" => UpdatedBy,
            _ => throw new InvalidOperationException("Unknown rate field.")
        };
    }

    // The chooser and the authoritative pair use exactly the same document
    // shape. A company on an ordinary KP is allowed; it is native evidence.
    internal static string OwnedOrdinaryRateDocumentPredicate(bool hold)
    {
        var predicate =
            "c.kind=N'kp' AND c.kind COLLATE Latin1_General_100_BIN2=N'kp' AND DATALENGTH(c.kind)=DATALENGTH(N'kp')" +
            " AND c.stage_of IS NULL AND c.stage_rest=0 AND o.archived=0" +
            " AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND DATALENGTH(c.annex_number)=0" +
            " AND NOT " + SqlServerWorkspace.KpArchiveExistsInSnapshotSql +
            " AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links AS map WHERE map.document_id=c.id)";
        return hold ? HoldRateTables(predicate) : predicate;
    }

    internal static bool IsOwnedOrdinaryRateKp(DocRow doc) => doc is
    {
        Id: > 0, ObjectId: > 0, Kind: "kp", IsStage: false, StageRest: false,
        IsKpArchived: false, BaseContractId: null,
        LegalIdentity: { AgreementId: null, ActiveCard: false, AnnexNumber: "" }
    };

    // These are the same exclusions as a plain planned purchase write. Purchase
    // mode copies the price only where the old transfer has no supplier to move.
    private const string PlannedPurchaseEligibility = """
        pr.id IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
        """;

    internal readonly record struct ReviewedRateObjects(long Source, long Target)
    {
        internal bool Matches(long source, long target) => Source > 0 && Target > 0 && Source == source && Target == target;
    }

    internal static Task<OwnedOriginal> CaptureOwnedAsync(string connectionString, string nonce,
        int sourceId, int targetId, bool includeMaterials, CancellationToken token = default,
        SqlWriteFeedCursor? displayed = null, long? requiredObjectId = null, bool purchase = false, long? requiredSourceObjectId = null)
    {
        RequireDistinctDocuments(sourceId, targetId);
        if (requiredSourceObjectId.HasValue && !requiredObjectId.HasValue)
            throw new SqlWriteDependencyException("Для переноса между объектами необходимы оба выбранных владельца.");
        ReviewedRateObjects? owners = requiredObjectId is long target ? new(requiredSourceObjectId ?? target, target) : null;
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            var epoch = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed).ProtocolEpoch;
            RequireOwnedRateIndexedRanges(conn, tx, ct, purchase);
            return ReadOwned(conn, tx, nonce, epoch, sourceId, targetId, includeMaterials, ct, owners, purchase);
        }, token);
    }

    private static OwnedOriginal ReadOwned(SqlConnection conn, SqlTransaction tx, string nonce, Guid epoch,
        int sourceId, int targetId, bool materials, CancellationToken token, ReviewedRateObjects? owners, bool purchase)
    {
        var hold = tx.IsolationLevel != IsolationLevel.Snapshot;
        const string pairSql = """
            SELECT c.id,c.object_id,c.company_id FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
            WHERE c.id IN (@source,@target) AND (c.id<>@target OR ISNULL(c.locked,0)=0)
            """;
        var guardSql = (hold ? HoldRateTables(pairSql) : pairSql) +
            " AND " + OwnedOrdinaryRateDocumentPredicate(hold) + " ORDER BY c.id;";
        long sourceObject = 0, targetObject = 0;
        long? sourceCompany = null, targetCompany = null;
        using (var guard = new SqlCommand(guardSql, conn, tx))
        {
            AddPair(guard, sourceId, targetId);
            using var cancel = SqlReadCancellation.Register(guard, token);
            using var reader = SqlReadCancellation.ExecuteReader(guard, token);
            while (reader.Read())
            {
                var company = reader.IsDBNull(2) ? (long?)null : SqlInteger.ReadInt64(reader, 2);
                if (SqlInteger.ReadInt32(reader, 0) == sourceId)
                {
                    sourceObject = SqlInteger.ReadInt64(reader, 1);
                    sourceCompany = company;
                }
                else
                {
                    targetObject = SqlInteger.ReadInt64(reader, 1);
                    targetCompany = company;
                }
            }
        }
        if (sourceObject <= 0 || targetObject <= 0 ||
            !(owners?.Matches(sourceObject,targetObject) ?? (sourceObject == targetObject)))
            throw new SqlWriteDependencyException("Для переноса выберите обычные КП и доступное для записи КП-получатель.");

        var purchaseEvidence = purchase ? "CASE WHEN " + PlannedPurchaseEligibility + " THEN 1 ELSE 0 END" : "NULL";
        var nativeSql = $"""
            SELECT TOP (@limit) sy.contract_id,p.id,p.work_cost,p.work_sell,p.purchase_price,p.price,
                p.formulas,pr.id,pr.supplier_id,pr.updated_at,pr.updated_by,p.system_id,p.parent_id,p.stage_src,
                CONVERT(bit,{purchaseEvidence})
            FROM dbo.systems sy JOIN dbo.positions p ON p.system_id=sy.id
            LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
            WHERE sy.contract_id IN (@source,@target) ORDER BY sy.contract_id,p.id
            """;
        var rows = new List<NativeRateRow>();
        using (var cmd = new SqlCommand(hold ? HoldRateTables(nativeSql) : nativeSql, conn, tx))
        {
            AddPair(cmd, sourceId, targetId);
            cmd.Parameters.Add("@limit", SqlDbType.Int).Value = MaxReadRows + 1;
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                double? Number(int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
                long? Id(int i) => r.IsDBNull(i) ? null : SqlInteger.ReadInt64(r, i);
                string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
                rows.Add(new(SqlInteger.ReadInt32(r, 0), SqlInteger.ReadInt64(r, 1), Number(2), Number(3), Number(4), Number(5),
                    Text(6), Id(7), Id(8), r.IsDBNull(9) ? null : r.GetDateTime(9), Text(10), SqlInteger.ReadInt64(r, 11), Id(12), Id(13),
                    r.IsDBNull(14) ? null : SqlFlag.Read(r, 14)));
            }
        }
        if (rows.Count > MaxReadRows || rows.Select(row => row.Id).Distinct().Count() != rows.Count)
            throw new SqlWriteDependencyException("Перенос требует полный набор строк и однозначную запись поставщика для каждой строки.");
        var preview = ReadTransfer(conn, tx, sourceId, targetId, materials, 32, token, hold, ownedSinglePrice: true);
        return new(nonce, epoch, preview, materials, rows, sourceObject, targetObject, sourceCompany, targetCompany, owners);
    }
}
