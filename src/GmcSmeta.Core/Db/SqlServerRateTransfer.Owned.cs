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

    // Keep clean-plan request fingerprints stable. Only rows with additional
    // procurement details or movement history carry a history witness.
    internal sealed record RetainedRatePlan(string ItemName,string? SupplierName,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        double? FactPrice=null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? HistoryProof=null);

    internal sealed record NativeRateRow(int Owner, long Id, double? WorkCost, double? WorkSell,
        double? PurchasePrice, double? Price, string? Formulas, long? ProcurementId, long? Supplier,
        DateTime? UpdatedAt, string? UpdatedBy, long System = 0, long? Parent = null, long? StageSource = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        bool? PlannedPurchaseEligible = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        RetainedRatePlan? RetainedPlan = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? PlanCreationForm = null,
        // A purchase preview captures the exact native qty even when no
        // procurement row exists. SQL NULL is a value, not missing evidence.
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        SqlWriteValue? PurchaseQuantityNative = null)
    {
        internal bool CanKeepPurchase => PlannedPurchaseEligible == true &&
            (ProcurementId is null ? Supplier is null && UpdatedAt is null && UpdatedBy is null && RetainedPlan is null :
             ProcurementId > 0 && UpdatedAt is not null && UpdatedBy is { Length: > 0 and <= 64 } &&
             RetainedPlan is { ItemName.Length: > 0 and <= 256 } plan &&
             (plan.HistoryProof is null or { Length: 64 }) &&
             (plan.FactPrice is not double fact || double.IsFinite(fact) && fact>=0d) &&
             (Supplier is null ? plan.SupplierName is null : Supplier > 0 && plan.SupplierName is { Length: > 0 and <= 256 }));

        internal bool CanCreatePurchase => CanKeepPurchase && ProcurementId is null && UpdatedAt is null && UpdatedBy is null &&
            PlanCreationForm is ("" or "kp");

        internal object? Value(string field) => field switch
        {
            "work_cost" => WorkCost, "work_sell" => WorkSell, "purchase_price" => PurchasePrice,
            "price" => Price, "formulas" => Formulas, "supplier_id" or "material_supplier_creation" => Supplier,
            "formula_price" or "formula_purchase_price" => SqlFormulaKeyEvidence.Read(SqlWriteValue.From(Formulas),field[8..]).Value,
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

    // Existing procurement keeps the complete canonical business tuple.
    // Fact is a separate native cell: clean-plan writers still require NULL,
    // while price-only transfer may retain its actual nonnegative FLOAT.
    private const string RetainedBuyPlanShape = """
          pr.id>0 AND pr.source COLLATE Latin1_General_100_BIN2=N'buy' AND DATALENGTH(pr.source)=DATALENGTH(N'buy')
          AND pr.stage COLLATE Latin1_General_100_BIN2=N'plan' AND DATALENGTH(pr.stage)=DATALENGTH(N'plan')
          AND DATALENGTH(pr.order_ref)=0 AND DATALENGTH(pr.invoice_ref)=0 AND pr.paid_date IS NULL AND pr.due_date IS NULL
          AND DATALENGTH(pr.responsible)=0 AND DATALENGTH(pr.replacement)=0
          AND pr.direct_to_site=0 AND DATALENGTH(pr.note)=0 AND pr.updated_at IS NOT NULL AND DATALENGTH(pr.updated_by) BETWEEN 2 AND 128
          AND DATALENGTH(pr.buy_name) BETWEEN 2 AND 512
          AND (pr.supplier_id IS NULL OR (sp.id=pr.supplier_id AND sp.id>0 AND DATALENGTH(sp.name) BETWEEN 2 AND 512))
          AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR (DATALENGTH(p.extra_json)=4 AND p.extra_json=N'{}'))
        """;
    internal const string RetainedBuyPlanTuple=RetainedBuyPlanShape+" AND pr.cost_price IS NULL";
    internal const string RetainedBuyPlanAmountTuple=RetainedBuyPlanShape+" AND (pr.cost_price IS NULL OR pr.cost_price>=0)";
    // A transfer requires the purchase label itself to match the position.
    // Identity-only edits do not rewrite that historical purchase label.
    internal const string RetainedBuyPlanNameEquality = "DATALENGTH(pr.buy_name)=DATALENGTH(p.name)" +
        " AND pr.buy_name COLLATE Latin1_General_100_BIN2=p.name COLLATE Latin1_General_100_BIN2";
    internal const string CanonicalRetainedBuyPlan = RetainedBuyPlanTuple + " AND " + RetainedBuyPlanNameEquality;
    private const string PurchaseLeafEligibility = """
        AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
        AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.positions allocated WHERE allocated.stage_src=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
        """;
    private const string NoPurchaseHistory = """
        AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
        """;
    internal const string PlannedPurchaseEligibility = "(pr.id IS NULL OR (" + CanonicalRetainedBuyPlan + ")) " + PurchaseLeafEligibility + " " + NoPurchaseHistory;

    // Creation (and deletion by own Undo) still requires an empty history.
    // An existing row stays attached to its position throughout the transfer.
    internal const string TransferPurchaseEligibility = "((pr.id IS NULL " + NoPurchaseHistory + ") OR (" + """
        pr.id>0 AND pr.updated_at IS NOT NULL AND DATALENGTH(pr.updated_by) BETWEEN 2 AND 128
        AND DATALENGTH(p.name) BETWEEN 2 AND 512
        AND (pr.cost_price IS NULL OR pr.cost_price>=0)
        AND (pr.supplier_id IS NULL OR (sp.id=pr.supplier_id AND sp.id>0 AND DATALENGTH(sp.name) BETWEEN 2 AND 512))
        AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR (DATALENGTH(p.extra_json)=4 AND p.extra_json=N'{}'))
        """ + ")) " + PurchaseLeafEligibility;

    // Same projection at preview, locked reread, terminal proof and recovery.
    // Supplier, timestamp, actor and native fact already have separate evidence.
    private const string HistoryProjection = ",CASE WHEN pr.id IS NULL OR (" + RetainedBuyPlanAmountTuple +
        " AND " + RetainedBuyPlanNameEquality + " " + NoPurchaseHistory + ") THEN NULL ELSE " + """
        CONVERT(varchar(64),HASHBYTES('SHA2_256',(
            SELECT pr.source,pr.stage,pr.order_ref,pr.invoice_ref,pr.paid_date,pr.due_date,
                pr.responsible,pr.replacement,pr.direct_to_site,pr.note,pr.buy_name,
                (SELECT m.id,m.kind,m.[date],CONVERT(binary(8),m.qty) AS qty,m.doc,m.shipment_id,m.note,m.[user],m.created_at
                 FROM dbo.movements m WHERE m.position_id=p.id ORDER BY m.id FOR JSON PATH,INCLUDE_NULL_VALUES) AS movements,
                (SELECT sl.id,sl.shipment_id,CONVERT(binary(8),sl.qty) AS qty,sl.note
                 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id ORDER BY sl.id FOR JSON PATH,INCLUDE_NULL_VALUES) AS shipments
            FOR JSON PATH,INCLUDE_NULL_VALUES)),2) END
        """;
    private const string PlanCreationShape="DATALENGTH(p.name) BETWEEN 2 AND 512 AND p.unit IS NOT NULL AND " +
        "(p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR (DATALENGTH(p.extra_json)=4 AND p.extra_json=N'{}'))";
    private static string? OrdinaryCreationForm(string? form)=>form is "" or "kp"?form:null;
    private const string PlanSupplierJoin = " LEFT JOIN dbo.suppliers sp ON sp.id=pr.supplier_id ";
    private const string PlanNames = ",CASE WHEN DATALENGTH(p.name) BETWEEN 2 AND 512 THEN p.name END," +
        "CASE WHEN DATALENGTH(sp.name) BETWEEN 2 AND 512 THEN sp.name END,pr.cost_price" + HistoryProjection;

    private static RetainedRatePlan? ReadRetainedPlan(System.Data.Common.DbDataReader reader, int names, bool eligible, long? procurement) =>
        !eligible || procurement is null ? null : new(reader.GetString(names),reader.IsDBNull(names+1) ? null : reader.GetString(names+1),
            reader.IsDBNull(names+2)?null:reader.GetDouble(names+2),
            reader.IsDBNull(names+3)?null:reader.GetString(names+3));

    internal readonly record struct ReviewedRateObjects(long Source, long Target)
    {
        internal bool Matches(long source, long target) => Source > 0 && Target > 0 && Source == source && Target == target;
    }

    // Owned price-only row reading deliberately omits directory names. A
    // purchase preview must use the exact names already captured in its
    // canonical native evidence; do not query the directory a second time.
    internal static TransferData WithNativeSupplierNames(TransferData data,IEnumerable<NativeRateRow> native)
    {
        var rows=native.ToDictionary(r=>r.Id);
        RateDocument Fill(RateDocument doc)=>doc with { Rows=doc.Rows.Select(row=>
            rows.TryGetValue(row.Id,out var r) && r.Owner==doc.Id && r.Supplier==row.SupplierId && r.RetainedPlan is { } plan
                ? row with { Supplier=plan.SupplierName??"" } : row).ToArray() };
        return new(Fill(data.Source),Fill(data.Target),data.ProtectedPrices);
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
        var pairProjection=purchase?pairSql.Replace("SELECT c.id,c.object_id,c.company_id",
            "SELECT c.id,c.object_id,c.company_id,CASE WHEN "+SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate+" THEN 1 ELSE 0 END,c.form",StringComparison.Ordinal):pairSql;
        var guardSql = (hold ? HoldRateTables(pairProjection) : pairProjection) +
            " AND " + OwnedOrdinaryRateDocumentPredicate(hold) + " ORDER BY c.id;";
        long sourceObject = 0, targetObject = 0;
        long? sourceCompany = null, targetCompany = null;
        var supplierTouchSlot=purchase;
        string? sourceCreationForm=null,targetCreationForm=null;
        using (var guard = new SqlCommand(guardSql, conn, tx))
        {
            AddPair(guard, sourceId, targetId);
            using var cancel = SqlReadCancellation.Register(guard, token);
            using var reader = SqlReadCancellation.ExecuteReader(guard, token);
            while (reader.Read())
            {
                if(purchase) supplierTouchSlot &= SqlFlag.Read(reader,3);
                var company = reader.IsDBNull(2) ? (long?)null : SqlInteger.ReadInt64(reader, 2);
                if (SqlInteger.ReadInt32(reader, 0) == sourceId)
                {
                    sourceObject = SqlInteger.ReadInt64(reader, 1);
                    sourceCompany = company;
                    if(purchase && company is null && !reader.IsDBNull(4)) sourceCreationForm=OrdinaryCreationForm(reader.GetString(4));
                }
                else
                {
                    targetObject = SqlInteger.ReadInt64(reader, 1);
                    targetCompany = company;
                    if(purchase && (company is null or >0) && !reader.IsDBNull(4)) targetCreationForm=OrdinaryCreationForm(reader.GetString(4));
                }
            }
        }
        if (sourceObject <= 0 || targetObject <= 0 ||
            !(owners?.Matches(sourceObject,targetObject) ?? (sourceObject == targetObject)))
            throw new SqlWriteDependencyException("Для переноса выберите обычные КП и доступное для записи КП-получатель.");

        var purchaseEvidence = purchase ? "CASE WHEN " + TransferPurchaseEligibility + " THEN 1 ELSE 0 END" : "NULL";
        var nativeSql = $"""
            SELECT TOP (@limit) sy.contract_id,p.id,p.work_cost,p.work_sell,p.purchase_price,p.price,
                p.formulas,pr.id,pr.supplier_id,pr.updated_at,pr.updated_by,p.system_id,p.parent_id,p.stage_src,
                CONVERT(bit,{purchaseEvidence}){(purchase ? PlanNames+", CASE WHEN "+PlanCreationShape+" THEN 1 ELSE 0 END,p.qty" : "")}
            FROM dbo.systems sy JOIN dbo.positions p ON p.system_id=sy.id
            LEFT JOIN dbo.procurement pr ON pr.position_id=p.id {(purchase ? PlanSupplierJoin : "")}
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
                var eligible = r.IsDBNull(14) ? (bool?)null : SqlFlag.Read(r,14);
                var owner=SqlInteger.ReadInt32(r,0);
                var creationForm=purchase && SqlFlag.Read(r,19)?owner==sourceId?sourceCreationForm:targetCreationForm:null;
                rows.Add(new(owner, SqlInteger.ReadInt64(r, 1), Number(2), Number(3), Number(4), Number(5),
                    Text(6), Id(7), Id(8), r.IsDBNull(9) ? null : r.GetDateTime(9), Text(10), SqlInteger.ReadInt64(r, 11), Id(12), Id(13),
                    eligible, ReadRetainedPlan(r,15,eligible == true,Id(7)),creationForm,purchase?SqlWriteValue.From(Number(20)):null));
            }
        }
        if (rows.Count > MaxReadRows || rows.Select(row => row.Id).Distinct().Count() != rows.Count)
            throw new SqlWriteDependencyException("Перенос требует полный набор строк и однозначную запись поставщика для каждой строки.");
        var preview = ReadTransfer(conn, tx, sourceId, targetId, materials, 32, token, hold, ownedSinglePrice: true);
        if(purchase) preview=WithNativeSupplierNames(preview,rows);
        return new(nonce, epoch, preview, materials, rows, sourceObject, targetObject, sourceCompany, targetCompany, owners,supplierTouchSlot);
    }
}
