using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerActs
{
    /// <summary>
    /// Acts of a document with FULL gross totals matching Python Act.total:
    /// material lines, SMR, transport, PNR, VAT-on-top and adjustment.
    /// Uses sequential readers, including inside an existing transaction.
    /// No per-act round trips, retained material line lists or nested DataReaders.
    /// </summary>
    public static List<ActInfo> ActsOf(SqlConnection conn, long contractId, SqlTransaction? transaction = null,
        CancellationToken token = default, Dictionary<long, decimal>? positionTotals = null)
    {
        token.ThrowIfCancellationRequested();
        return ActsOfVersion(conn,contractId,transaction,SqlSchemaCompatibility.HasPreviewColumns(conn)?31:28,token,
            positionTotals);
    }

    // Internal explicit-version projection for isolated migration finance snapshots.
    // The normal application still uses the existing guarded Open and name policy.
    internal static List<ActInfo> ActsOfVersion(SqlConnection conn,long contractId,
        SqlTransaction? transaction,int schemaVersion, CancellationToken token = default,
        Dictionary<long, decimal>? positionTotals = null,SqlKsReadModel.OpeningTags? openingTags=null) =>
        ReadActsOfVersion(conn, new[] { contractId }, transaction, schemaVersion, token,
            positionTotals: positionTotals,openingTags:openingTags);

    // A selected act is already known when opening the review. Collect only OTHER acts'
    // quantities while reading the financial rows, as the standalone WHERE a.id != @exclude
    // does. Do not subtract selected quantities: that can change the decimal scale in proof.
    internal static (ActInfo Act, ActSheetData Sheet) ReadReviewSheet(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId, CancellationToken token, string missingAct)
    {
        var closed = tx.IsolationLevel == IsolationLevel.Snapshot ? new Dictionary<long, decimal>() : null;
        var acts = ReadActsOfVersion(conn, [contractId], tx, 32, token,
            positionTotals: closed, excludeAct: actId);
        var act = acts.SingleOrDefault(a => a.Id == actId) ?? throw new SqlWriteDependencyException(missingAct);
        return (act, ActSheetCore(conn, actId, contractId, token, null, null, tx, null, closed).Sheet);
    }

    internal static void AddActPositionQuantity(Dictionary<long, decimal> totals, long? excludeAct,
        long actId, long positionId, double qtyRaw)
    {
        if (actId != excludeAct)
            totals[positionId] = totals.GetValueOrDefault(positionId) + Money.FromDouble(qtyRaw);
    }

    // Keep multi-document reads bounded and stream material totals per act.
    // No arbitrary cross-object
    // selection: the caller supplies the IDs resolved by the legal scope.
    internal const int ActDocumentBatchSize = 32;

    internal static List<ActInfo> ActsOfDocuments(SqlConnection conn,
        IReadOnlyList<long> contractIds, int? rehearsalSchema, CancellationToken token, SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        if (contractIds.Count == 0) return new();
        if (contractIds.Any(id => id <= 0) || contractIds.Distinct().Count() != contractIds.Count)
            throw new ArgumentException("Недопустимый список документов КС.");
        var schema = rehearsalSchema ?? (SqlSchemaCompatibility.HasPreviewColumns(conn) ? 31 : 28);
        var result = new List<ActInfo>();
        // In a Snapshot all batches see exactly the same rule rows. Read them
        // only once; retain the existing per-batch behavior for legacy reads.
        var rules = transaction?.IsolationLevel == IsolationLevel.Snapshot
            ? ReadActRules(conn, transaction, token) : null;
        foreach (var batch in contractIds.Chunk(ActDocumentBatchSize))
        {
            token.ThrowIfCancellationRequested();
            result.AddRange(ReadActsOfVersion(conn, batch, transaction, schema, token, rules));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private const string ActRulesQuery = "SELECT [key],rules FROM dbo.tags";
    // Totals historically resolves unqualified tags. Only the exact same
    // physical object can lend its actual rows; include the proof in this
    // existing result set (no control query or additional result set).
    internal const string OpeningActRulesQuery = "SELECT [key],rules,CONVERT(bit,CASE WHEN OBJECT_ID(N'tags')=OBJECT_ID(N'dbo.tags') AND OBJECT_ID(N'dbo.tags') IS NOT NULL THEN 1 ELSE 0 END) AS same_tags FROM dbo.tags";

    private static Dictionary<string, string> ReadActRules(SqlConnection conn, SqlTransaction? transaction,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var rules = new SqlCommand(ActRulesQuery, conn, transaction);
        using var cancellation = SqlReadCancellation.Register(rules, token);
        using var reader = SqlReadCancellation.ExecuteReader(rules, token);
        return ReadActRules(reader, token);
    }

    internal static Dictionary<string, string> ReadActRules(DbDataReader reader, CancellationToken token,
        bool followedByHeaders = false,SqlKsReadModel.OpeningTagRows? openingRows=null)
    {
        token.ThrowIfCancellationRequested();
        var ruleJson = new Dictionary<string, string>(StringComparer.Ordinal);
        bool identityShape=openingRows is not null && reader.FieldCount==3 && reader.GetName(2)=="same_tags";
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var key=reader.IsDBNull(0)?null:reader.GetString(0);
            var raw=key is null && openingRows is null || reader.IsDBNull(1)?null:reader.GetString(1);
            if(key is not null)ruleJson[key]=raw??"";
            openingRows?.Observe(key,raw,identityShape && !reader.IsDBNull(2) && reader.GetBoolean(2));
        }
        token.ThrowIfCancellationRequested();
        if (followedByHeaders)
        {
            var hasHeaders = reader.NextResult();
            token.ThrowIfCancellationRequested();
            if (!hasHeaders) throw new InvalidOperationException("Не получены заголовки актов КС.");
        }
        openingRows?.Finish();
        return ruleJson;
    }

    private static List<ActInfo> ReadActsOfVersion(SqlConnection conn, IReadOnlyList<long> contractIds,
        SqlTransaction? transaction, int schemaVersion, CancellationToken token,
        Dictionary<string, string>? ruleJson = null, Dictionary<long, decimal>? positionTotals = null, long? excludeAct = null,
        SqlKsReadModel.OpeningTags? openingTags=null)
    {
        token.ThrowIfCancellationRequested();
        var openingRows=openingTags?.Begin(conn,transaction,contractIds,schemaVersion);
        if (contractIds.Count is < 1 or > ActDocumentBatchSize)
            throw new ArgumentOutOfRangeException(nameof(contractIds));
        var names = contractIds.Count == 1 ? new[] { "@id" } :
            contractIds.Select((_, i) => "@id" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var predicate = names.Length == 1 ? "=@id" : " IN (" + string.Join(",", names) + ")";
        void Bind(SqlCommand command)
        {
            for (var i = 0; i < names.Length; i++)
                command.Parameters.Add(names[i], SqlDbType.BigInt).Value = contractIds[i];
        }
        var batched = transaction?.IsolationLevel == IsolationLevel.Snapshot;
        if (!batched) ruleJson ??= ReadActRules(conn, transaction, token);

        _ = SqlMigrationPlan.Script(schemaVersion,schemaVersion);
        var raw = new List<(long Id, string Number, DateTime Date, DateTime? Start, DateTime? End,
            bool Signed, decimal Smr, decimal Transport, decimal Pnr, bool Exact,
            long Adjustment, decimal VatRate, string Form, string DsNo, string DsDate,
            decimal Discount, bool Override, long ManualTotal, string SectionJson, bool BySystem, string DsExtra, long ContractId)>();
        var materialQuery = positionTotals is null
            ? "SELECT al.act_id,al.qty,al.price FROM dbo.act_lines al " +
              "JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id" + predicate
            : "SELECT al.act_id,al.position_id,al.qty,al.price FROM dbo.act_lines al " +
              "JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id" + predicate;
        var headerQuery =
            "SELECT a.id,a.number,a.[date],a.period_from,a.period_to,a.signed," +
            "ISNULL(a.smr_amount,0),ISNULL(a.transport_amount,0),ISNULL(a.pnr_amount,0)," +
            "ISNULL(a.rows_exact,0),ISNULL(a.gross_adjustment_cents,0)," +
            "ISNULL(c.vat_rate,0),ISNULL(c.form,N''),ISNULL(a.ds_no,N''),ISNULL(a.ds_date,N'')" +
            (schemaVersion>=29?",a.discount_percent":",CAST(0 AS float)")+
            (schemaVersion>=31?",a.discount_override,a.manual_total_cents":",CAST(0 AS bit),CAST(-1 AS bigint)")+
            (schemaVersion>=30?",a.section_amounts_json":",CAST(N'' AS nvarchar(max))")+
            ",a.smr_by_system,ISNULL(a.ds_extra,N''),a.contract_id " +
            "FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id " +
            "WHERE a.contract_id" + predicate + " ORDER BY a.[date],a.id";

        var materials = new Dictionary<long, KsFinancialPolicy.MaterialAccumulator>();
        var formRules = new Dictionary<string, (bool RoundRows, bool VatTop)>(StringComparer.Ordinal);
        // A single-document Snapshot needs rules, headers and material lines. Multi-document
        // batches already share rules, while legacy readers retain their separate SELECTs.
        var query = batched ? headerQuery + "; " + materialQuery : headerQuery;
        if (ruleJson is null) query = (openingRows is null?ActRulesQuery:OpeningActRulesQuery) + "; " + query;
        using (var cmd = new SqlCommand(query, conn, transaction))
        {
            Bind(cmd);
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            if(ruleJson is null)
            {
                if(openingRows is not null)StartupTrace.Mark("ks_open_native_tag_resultset");
                ruleJson=ReadActRules(r,token,followedByHeaders:true,openingRows:openingRows);
            }
            decimal D(int k) => r.IsDBNull(k) ? 0m :
                Money.FromDouble(Convert.ToDouble(r.GetValue(k), CultureInfo.InvariantCulture));
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                raw.Add((
                    SqlInteger.ReadInt64(r, 0),
                    r.IsDBNull(1) ? "" : Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                    r.IsDBNull(2) ? DateTime.Today : Convert.ToDateTime(r.GetValue(2), CultureInfo.InvariantCulture),
                    r.IsDBNull(3) ? null : Convert.ToDateTime(r.GetValue(3), CultureInfo.InvariantCulture),
                    r.IsDBNull(4) ? null : Convert.ToDateTime(r.GetValue(4), CultureInfo.InvariantCulture),
                    !r.IsDBNull(5) && SqlFlag.Read(r, 5),
                    D(6), D(7), D(8),
                    !r.IsDBNull(9) && SqlFlag.Read(r, 9),
                    r.IsDBNull(10) ? 0L : SqlInteger.ReadInt64(r, 10),
                    D(11), r.IsDBNull(12) ? "" : r.GetString(12),
                    r.IsDBNull(13) ? "" : r.GetString(13), r.IsDBNull(14) ? "" : r.GetString(14),
                    DiscountPolicy.ReadPercent(r,15),
                    !r.IsDBNull(16)&&SqlFlag.Read(r, 16),
                    !r.IsDBNull(17)?SqlInteger.ReadInt64(r, 17):-1L,
                    !r.IsDBNull(18)?r.GetString(18):"",
                    !r.IsDBNull(19)&&SqlFlag.Read(r, 19),
                    r.GetString(20), SqlInteger.ReadInt64(r, 21)));
            }
            token.ThrowIfCancellationRequested();
            materials.EnsureCapacity(raw.Count);
            foreach (var a in raw)
            {
                token.ThrowIfCancellationRequested();
                if (!formRules.TryGetValue(a.Form, out var rules))
                {
                    // Evaluate only forms actually used by this batch; retain
                    // the existing JSON boolean/duplicate-property semantics.
                    var json = ruleJson.GetValueOrDefault(a.Form);
                    rules = (KsFinancialPolicy.HasRule(json, "round_rows"),
                        KsFinancialPolicy.HasRule(json, "vat_top"));
                    formRules.Add(a.Form, rules);
                }
                materials.Add(a.Id, new(a.Exact, rules.RoundRows));
            }
            if (batched)
            {
                var hasMaterials = r.NextResult();
                token.ThrowIfCancellationRequested();
                if (!hasMaterials)
                    throw new InvalidOperationException("Не получены строки актов КС.");
                ReadMaterials(r);
                // Consume the batch boundary before returning a projection.
                var hasMore = r.NextResult();
                token.ThrowIfCancellationRequested();
                if (hasMore)
                    throw new InvalidOperationException("Получен лишний набор строк КС.");
            }
        }

        if (!batched)
        {
            using var command = new SqlCommand(materialQuery, conn, transaction);
            Bind(command);
            using var cancellation = SqlReadCancellation.Register(command, token);
            using var r = SqlReadCancellation.ExecuteReader(command, token);
            ReadMaterials(r);
        }

        // Keep totals per act, not material rows per act. Both paths use the
        // same reader and exact decimal conversions.
        void ReadMaterials(DbDataReader r)
        {
            var collectPositions = positionTotals is not null;
            var qtyOrdinal = collectPositions ? 2 : 1;
            var priceOrdinal = qtyOrdinal + 1;
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = SqlInteger.ReadInt64(r, 0);
                var positionId = collectPositions ? SqlInteger.ReadInt64(r, 1) : 0L;
                var qtyRaw = r.IsDBNull(qtyOrdinal) ? 0d :
                    Convert.ToDouble(r.GetValue(qtyOrdinal), CultureInfo.InvariantCulture);
                var qty = r.IsDBNull(qtyOrdinal) ? 0m : KsFinancialPolicy.NativeDecimal(qtyRaw);
                var price = r.IsDBNull(priceOrdinal) ? 0m : KsFinancialPolicy.NativeDecimal(
                    Convert.ToDouble(r.GetValue(priceOrdinal), CultureInfo.InvariantCulture));
                if (positionTotals is not null)
                    AddActPositionQuantity(positionTotals, excludeAct, id, positionId, qtyRaw);
                if (materials.TryGetValue(id, out var accumulator))
                {
                    accumulator.Add(qty, price);
                    materials[id] = accumulator;
                }
            }
        }

        var acts = new List<ActInfo>(raw.Count);
        foreach (var a in raw)
        {
            token.ThrowIfCancellationRequested();
            var material = materials[a.Id];
            var rules = formRules[a.Form];
            var vatTop = rules.VatTop || a.Form == "dns";
            var sum = KsFinancialPolicy.Calculate(material.Total, a.Smr, a.Transport, a.Pnr,
                a.VatRate, vatTop, a.Adjustment, a.Discount, a.ManualTotal);
            acts.Add(new ActInfo(a.Id, a.Number, a.Date, a.Start, a.End,
                a.Signed, material.Count, sum.Gross,
                a.ContractId, "", sum.Ks3Net, sum.Vat, sum.Materials,
                sum.Smr, sum.Transport, sum.Pnr, a.VatRate, vatTop, a.Adjustment,
                a.Exact, rules.RoundRows,
                a.DsNo, a.DsDate, a.Discount, a.Override, a.ManualTotal, a.SectionJson, a.BySystem) { DsExtra = a.DsExtra });
        }
        token.ThrowIfCancellationRequested();
        openingTags?.Complete();
        return acts;
    }
}
