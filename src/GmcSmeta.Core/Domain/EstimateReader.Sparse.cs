using System.Data.Common;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Domain;

public static partial class EstimateReader
{
    // PERF-014: точечное авторитетное перечитывание после одиночных правок.
    // Whitelist только для ячеек SaveCell: позиционный уровень, без изменения
    // структуры (system_id/parent_id/order/num/out_of_kp не перезаписываются).
    // Остальные поля и любые структурные операции — полный reload.
    public static bool IsSparseReadbackSafe(string field) =>
        field is "qty" or "price" or "purchase_price" or "work_price"
            or "name" or "unit" or "note";

    // Те же колонки, что в полном BatchSql: свежая строка сравнима с полной
    // загрузкой по всем полям, включая formulas/area_manual/basis/extra_json.
    private const string SparsePositionFields =
        "SELECT p.id, p.system_id, p.parent_id, p.num, p.name, p.unit, p.qty, p.price, " +
        "p.purchase_price, p.out_of_kp, p.note, p.\"order\", p.work_price, " +
        "p.area_manual, p.basis, p.extra_json, p.formulas, p.cost_color";
    private const string SparsePositionFrom = " FROM positions p JOIN systems sy ON sy.id = p.system_id " +
        "WHERE sy.contract_id = @id AND p.id IN ({0}) ORDER BY p.\"order\", p.id";
    private const string SparsePositionsSql = SparsePositionFields + SparsePositionFrom;
    internal const string SparseNativeIdentitySql = SparsePositionFields + ",p.stage_src" +
        SqlEstimateIdentityOriginal.DisplayIdentitySuffix + SparsePositionFrom;

    private const int SparseChunkSize = 100;

    /// <summary>
    /// Офлайн-вариант для тестов и фиксаций: свежие строки изменённых позиций
    /// плюс авторитетные итоги документа. null — обязательный полный reload.
    /// </summary>
    public static EstimateDocument? ReadSparse(DbConnection conn, int contractId,
        EstimateDocument current, IReadOnlyCollection<long> positionIds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ids = NormalizeSparseIds(contractId, current, positionIds);
        if (ids is null) return null;
        var fresh = new Dictionary<int, PositionRow>(ids.Count);
        foreach (var chunk in ids.Chunk(SparseChunkSize))
        {
            using var cmd = CreateSparseCommand(conn, contractId, chunk);
            using var r = cmd.ExecuteReader();
            while (r.Read()) fresh[SqlInteger.ReadInt32(r, 0)] = ReadPositionCurrent(r);
        }
        TotalsContract? terms=null;SqlWriteValue? vat=null,discount=null;
        var totals=Totals.ReadOne(conn,contractId,(id,raw,rate)=>{if(id==contractId){vat=NativeTerm(raw);discount=NativeTerm(rate);}},t=>terms=t);
        if (totals is null || !MatchesSparseHeaderTerms(current,terms,vat,discount)) return null;
        return TryBuildSparse(current, fresh, totals, TagRules.Load(conn), ids.Count, token);
    }

    /// <summary>
    /// SQL Server: свежие строки изменённых позиций ограниченными
    /// запросами плюс авторитетные итоги через ReadOneWithRules. null — полный
    /// reload (структура сдвинулась, позиция исчезла или итоги недоступны).
    /// </summary>
    public static Task<EstimateDocument?> ReadSparseSqlAsync(SqlConnection conn, int contractId,
        EstimateDocument current, IReadOnlyCollection<long> positionIds, CancellationToken token = default,
        SqlTransaction? schema32Snapshot = null) => ReadSparseSqlAsync(conn,contractId,current,positionIds,token,schema32Snapshot,null);

    internal static async Task<EstimateDocument?> ReadSparseSqlAsync(SqlConnection conn, int contractId,
        EstimateDocument current, IReadOnlyCollection<long> positionIds, CancellationToken token,
        SqlTransaction? schema32Snapshot, OrdinarySalesRead? saleRead, Action<SqlEstimateIdentityOriginal.Row,SqlWriteValue>? identityReady = null)
    {
        if (saleRead?.In(schema32Snapshot) != true) saleRead = null;
        token.ThrowIfCancellationRequested();
        var ids = NormalizeSparseIds(contractId, current, positionIds);
        if (ids is null) return null;
        if (identityReady is not null)
        {
            if (ids.Count>SqlWriteQueueMode.MaxPendingCommands || schema32Snapshot is null || current.NativePositionOrders?.Count!=current.Positions) return null;
            SqlFeedSnapshot.RequireSnapshot(conn,schema32Snapshot);
        }
        var nativeRows=identityReady is null ? null : new Dictionary<long,(SqlEstimateIdentityOriginal.Row Identity,SqlWriteValue Sale)>(ids.Count);
        var identityBudget=identityReady is null ? null : new SqlFeedProjectionBudget();
        var fresh = new Dictionary<int, PositionRow>(ids.Count);
        // Same bounded SQL batch size as the stage/financial row readers.
        // 2,500 changed rows require five round trips, not twenty-five.
        foreach (var chunk in ids.Chunk(500))
        {
            using var cmd = CreateSparseCommand(conn, contractId, chunk, identityReady is not null);
            cmd.Transaction = schema32Snapshot;
            using var r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await r.ReadAsync(token).ConfigureAwait(false))
            {
                var p=ReadPositionCurrent(r,clipboard:identityReady is not null);
                if (nativeRows is not null)
                {
                    if (nativeRows.ContainsKey(p.Id) || !current.NativePositionOrders!.TryGetValue(p.Id,out var old) ||
                        old!=(p.SystemId,p.ParentId,p.OrderWasNull ? (int?)null : p.Order,p.StageSource,p.OutOfKpWasNull ? (bool?)null : p.OutOfKp)) return null;
                    SqlEstimateIdentityOriginal.Row? identity;
                    try { identity=SqlEstimateIdentityOriginal.ReadDisplayRow(r,identityBudget!); }
                    catch (SqlWriteDependencyException) { return null; }
                    if (identity is null) return null;
                    var nativeSale=SqlWriteValue.From(r.IsDBNull(7) ? null : r.GetValue(7)); // same native price as the display
                    nativeRows.Add(p.Id,(identity,nativeSale));
                }
                fresh[p.Id]=p;
            }
        }
        var document=WithSparseSqlTotals(conn,current,token,schema32Snapshot,
            (totals,rules) => TryBuildSparse(current,fresh,totals,rules,ids.Count,token,saleRead:saleRead),saleRead);
        if (document is not null && nativeRows is not null)
            foreach (var p in nativeRows.Values) identityReady!(p.Identity,p.Sale);
        return document;
    }

    private static SqlWriteValue NativeTerm(object? value)=>SqlWriteValue.From(value is DBNull ? null : value);

    // This is the ordinary cell/markup readback, not a header edit. Reuse
    // already decoded contract terms, including exact native VAT; the retained
    // header cannot otherwise be mixed with a new totals projection.
    private static bool MatchesSparseHeaderTerms(EstimateDocument current,TotalsContract? terms,SqlWriteValue? vat,SqlWriteValue? discount) =>
        terms is {} t && t.Id==current.ContractId && t.Kind==current.Totals.Kind && t.Form==current.Form &&
        t.VatRate==current.VatRate && current.NativeVatRate?.Equals(vat)==true && t.SmrMode==current.SmrMode &&
        t.SmrPercent==current.SmrPercent && (t.SmrMode!="sum" || t.SmrAmount==current.Totals.Smr) &&
        t.DiscountPercent==current.Totals.DiscountPercent && current.NativeDiscountRate?.Equals(discount)==true &&
        t.Pnr==current.Totals.Pnr && t.Transport==current.Totals.Transport;

    // Used also when sparse display had to fall back to a full native document:
    // do not then reuse its preceding graph across changed form/header terms.
    internal static bool SameFinancialReuseTerms(EstimateDocument before,EstimateDocument after) =>
        before.ContractId==after.ContractId && before.Totals.Kind==after.Totals.Kind && before.Form==after.Form &&
        before.FormRuleEvidence is not null && before.FormRuleEvidence==after.FormRuleEvidence &&
        before.RowRounding==after.RowRounding && before.RoundRows==after.RoundRows && before.VatTop==after.VatTop &&
        before.VatRate==after.VatRate && before.NativeVatRate?.Equals(after.NativeVatRate)==true &&
        before.NativeDiscountRate?.Equals(after.NativeDiscountRate)==true &&
        before.SmrMode==after.SmrMode && before.SmrPercent==after.SmrPercent && (!before.Locked && !after.Locked) &&
        !before.MoneyFromStages && !after.MoneyFromStages && (before.SmrMode!="sum" || before.Totals.Smr==after.Totals.Smr) &&
        before.Totals.DiscountPercent==after.Totals.DiscountPercent && before.Totals.Pnr==after.Totals.Pnr && before.Totals.Transport==after.Totals.Transport;

    private static EstimateDocument? WithSparseSqlTotals(SqlConnection conn, EstimateDocument current, CancellationToken token,
        SqlTransaction? snapshot, Func<ContractTotals,TagRules,EstimateDocument?> apply, OrdinarySalesRead? saleRead = null)
    {
        TotalsContract? terms=null;SqlWriteValue? vat=null,nativeDiscount=null;
        var (totals,rules)=Totals.ReadOneWithRules(conn,current.ContractId,token,snapshot,rehearsalSchema:snapshot is null ? null : 32,
            observedTerms:(id,raw,discount)=>
            {
                if(id==current.ContractId){vat=NativeTerm(raw);nativeDiscount=NativeTerm(discount);}
                if(saleRead?.In(snapshot)==true) saleRead.Terms(id,raw,discount);
            },observedContract:t=>terms=t);
        return totals is null || !MatchesSparseHeaderTerms(current,terms,vat,nativeDiscount) ? null : apply(totals,rules);
    }

    // Display data only. The command keeps its original mask and native readback;
    // neither this row nor its extra columns can grant another writable field.
    internal sealed class LiteralDisplayRow
    {
        // SqlPlainPositionRead.LiteralDisplayExtra; name/unit, prices, note and formula map
        // are the same columns that carried the native write witness, not a second SELECT.
        private static readonly PositionColumns Columns = new(19,1,20,21,3,4,12,13,11,22,6,23,14,24,25,26,15,27);
        private readonly PositionRow row;
        private readonly Totals.NativeClientValues? native;
        private readonly CostSummaryRow? financial;
        private readonly long contract, objectId;
        private readonly SqlPositionFeedFields mask;
        private readonly SqlTransaction? capture;
        internal LiteralDisplayRow(DbDataReader r, long contractId, long position, SqlTransaction? snapshot = null)
        {
            contract = contractId; capture = snapshot;
            if (r.FieldCount is not (28 or 29) || SqlInteger.ReadInt64(r,19) != position || !r.IsDBNull(20) ||
                (SqlPositionFeedFields)r.GetInt32(16) is not (SqlPositionFeedFields.SalePrice or SqlPositionFeedFields.Quantity))
                throw new InvalidDataException("Unexpected literal estimate row or owner.");
            mask = (SqlPositionFeedFields)r.GetInt32(16); objectId = SqlInteger.ReadInt64(r,2);
            row = ReadPositionCurrent(r,Columns,-1);
            native=Totals.NativeClientValues.Read(r.GetValue(Columns.Qty),r.GetValue(Columns.Price),r.GetValue(Columns.Work));
            if (r.FieldCount==29) financial=DecodeFinancialDisplay(r,row.Id,row.SystemId,row.Name,row.Unit,row.CostColor);
        }

        // Pure display decoder; transaction/receipt authority stays with TryFinancialReadback.
        internal static CostSummaryRow DecodeFinancialDisplay(DbDataReader r,int id,int system,string name,string unit,string color) =>
            r.FieldCount==29 ? SqlServerCostSummary.MapNativeSummaryPosition(id,system,name,unit,
                r.GetValue(Columns.Qty),r.GetValue(Columns.Price),r.GetValue(Columns.Purchase),r.GetValue(17),r.GetValue(18),null,
                "",color,Str(r,28),true,null) : throw new InvalidDataException("Missing mixed financial projection.");

        // The extra cost fields came from the exact strict plain-root reader,
        // never from a previous projected row. Only the same active Snapshot,
        // owner and addressed receipt mask may reuse this current row.
        internal bool TryFinancialReadback(SqlTransaction tx,long contractId,long objectOwner,long positionId,SqlPositionFeedFields fields,
            out CostSummaryRow summary,out Totals.ClientRow client)
        {
            summary=null!; client=default;
            if (!ReferenceEquals(capture,tx) || tx.Connection is null || contract!=contractId || objectId!=objectOwner ||
                row.Id!=positionId || row.OutOfKp || row.ParentId is not null || row.AreaManual.HasValue || Area.IsSummary(row.ExtraJson) ||
                mask!=fields || native is null || financial is null) return false;
            // The same strict literal SQL candidate rejects incoming child
            // and stage rows. This native empty set is not a displayed Kids flag.
            summary=financial.CaptureNativeComponents(NativeSummaryComponents.Empty);
            client=new(row.Id,row.SystemId,row.Qty,row.Price,row.WorkPrice ?? 0m) { Native=native };
            return true;
        }

        private bool Matches(EstimateDocument current,IReadOnlyCollection<long> ids) =>
            current.ContractId == contract && ids.Count == 1 && ids.Contains(row.Id);

        // A basis belongs to the exact rows/totals and completed journal boundary that
        // produced it. A full reload or a different sparse update publishes plain lists.
        private sealed class LiteralPositions(List<EstimateRow> positions, List<EstimateRow> rows,
            SqlSectionIdentity owner, SqlWriteFeedCursor cursor, Totals.ClientBasis basis)
            : System.Collections.ObjectModel.ReadOnlyCollection<EstimateRow>(positions)
        {
            internal Totals.ClientBasis? Current(EstimateDocument shown, SqlSectionIdentity actual, SqlWriteFeedCursor floor) =>
                owner == actual && floor.Version == cursor.Version && floor.IsCompletedContinuationOf(cursor) &&
                ReferenceEquals(rows,shown.Rows) && ReferenceEquals(basis.Document,shown.Totals) ? basis : null;
        }

        internal EstimateDocument? Complete(SqlConnection conn,SqlTransaction tx,EstimateDocument current,
            IReadOnlyCollection<long> ids,SqlSectionIdentity owner,SqlWriteFeedCursor floor,SqlWriteFeedPage page,CancellationToken token, OrdinarySalesRead? saleRead = null)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if (!ReferenceEquals(tx,capture) || !Matches(current,ids)) return null;
            // Caller verified the complete own-only receipt window AND native terminal cell.
            // Only an ordinary included root and a single changed literal may retain a sum.
            var field = mask == SqlPositionFeedFields.SalePrice ? "price" : "qty";
            if (owner is not { Schema32Fixture:true,Kind:"kp",StageOf:null,Locked:false,CompanyId:null,AgreementId:null,BaseContractId:null } ||
                owner.ObjectId != objectId || owner.ContractId != contract || owner.ProtocolEpoch != floor.ProtocolEpoch ||
                current.Locked || current.MoneyFromStages || row.OutOfKp || current.Form != owner.Form ||
                current.SmrMode is not ("sum" or "pos" or "percent") ||
                page.MoreInWindow || !page.HasValidContinuationFrom(floor) ||
                page.Notifications is not [{ Targets:[{ Entity:SqlWriteEntity.Position } target] }] ||
                target.Id != row.Id || target.Field != field || current.Totals.Positions > SqlFeedSnapshot.MaxLargeRows)
                return WithSparseSqlTotals(conn,current,token,tx,(totals,rules) => WithTotals(current,ids,totals,rules,token,saleRead),saleRead);

            return CompleteTotals(conn,tx,current,owner,floor,page.Cursor,token,saleRead);
        }

        // Separate entry for strict-Snapshot callers above and offline SQL arithmetic tests below.
        internal EstimateDocument? CompleteTotals(DbConnection conn,DbTransaction? tx,EstimateDocument current,
            SqlSectionIdentity owner,SqlWriteFeedCursor floor,SqlWriteFeedCursor next,CancellationToken token, OrdinarySalesRead? saleRead = null)
        {
            if (current.ContractId != contract || owner.ContractId != contract || owner.ObjectId != objectId ||
                !next.IsCompletedContinuationOf(floor) || owner.ProtocolEpoch != floor.ProtocolEpoch) return null;
            if (saleRead?.In(capture) != true || !ReferenceEquals(capture,tx)) saleRead = null;
            Totals.ClientBasis? advanced = null;
            ContractTotals? totals;
            TagRules? rules = null;
            TotalsContract? currentTerms=null;SqlWriteValue? vat=null,nativeDiscount=null;
            void ObserveTerms(int id,object? raw,object? discount)
            {
                if(id==current.ContractId){vat=NativeTerm(raw);nativeDiscount=NativeTerm(discount);}
                saleRead?.Terms(id,raw,discount);
            }
            if (current.PositionsInOrder is LiteralPositions held && held.Current(current,owner,floor) is { } basis)
            {
                // Always recheck the inexpensive rule/contract result sets. Never carry a stale
                // discount, VAT or SMR setting; systems mode needs separate section evidence.
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx; cmd.CommandText = Totals.OwnedContractTermsSql;
                var id = cmd.CreateParameter(); id.ParameterName = "@id"; id.Value = contract; cmd.Parameters.Add(id);
                using var cancel = SqlReadCancellation.Register(cmd,token);
                using var r = SqlReadCancellation.ExecuteReader(cmd,token);
                rules = TagRules.Read(r);
                if (!r.NextResult() || Totals.ReadOwnedContractTerms(r,ObserveTerms) is not { } terms ||
                    !MatchesSparseHeaderTerms(current,terms,vat,nativeDiscount) || !basis.MatchesTerms(terms,rules)) return null;
                currentTerms=terms;
                var fields = new Dictionary<long,SqlPositionFeedFields> { [row.Id] = mask };
                var observed = new Dictionary<long,Totals.ClientRow>
                    { [row.Id] = new(row.Id,row.SystemId,row.Qty,row.Price,row.WorkPrice ?? 0m) { Native=native } };
                if (!basis.MatchesChanges(fields,observed,token)) return null;
                advanced = basis.TryAdvance(fields,observed,token);
            }
            if (advanced is null)
            {
                // First eligible edit (or precision fallback): build the optional witness
                // during the canonical scan already needed, without a second positions query.
                var capture = new Totals.ClientCapture(requireNative:true);
                totals = Totals.ReadSqlBatch(conn,new ContractReadScope([current.ContractId]),out rules,
                    rehearsalSchema:32,token:token,transaction:tx,clientCapture:capture,observedTerms:ObserveTerms,observedContract:t=>currentTerms=t).SingleOrDefault();
                advanced = capture.Basis;
            }
            else totals = advanced.Document;
            if (totals is null || !MatchesSparseHeaderTerms(current,currentTerms,vat,nativeDiscount)) return null;
            return TryBuildSparse(current,new() { [row.Id] = row },totals,rules!,1,token,
                advanced is null ? null : (positions,rows) => new LiteralPositions(positions,rows,owner,next,advanced),saleRead: saleRead?.In(capture) == true ? saleRead : null);
        }

        internal EstimateDocument? WithTotals(EstimateDocument current,IReadOnlyCollection<long> ids, ContractTotals totals,
            TagRules rules,CancellationToken token = default, OrdinarySalesRead? saleRead = null) =>
            WithTotals([this],current,ids,totals,rules,token,saleRead);

        // A single canonical sparse row assembly with the already verified
        // totals, not one full contract recalculation for every addressed row.
        internal static EstimateDocument? WithTotals(IReadOnlyCollection<LiteralDisplayRow> rows,EstimateDocument current,
            IReadOnlyCollection<long> ids,ContractTotals totals,TagRules rules,CancellationToken token,OrdinarySalesRead? saleRead=null)
        {
            if (rows.Count is <1 or >2 || rows.Count!=ids.Count) return null;
            var first=rows.First();
            if (rows.Any(r=>r.contract!=current.ContractId || r.objectId!=first.objectId ||
                !ReferenceEquals(r.capture,first.capture)) || !rows.Select(r=>(long)r.row.Id).ToHashSet().SetEquals(ids)) return null;
            return TryBuildSparse(current,rows.ToDictionary(r=>r.row.Id,r=>r.row),totals,rules,ids.Count,token,
                saleRead:saleRead?.In(first.capture)==true ? saleRead : null);
        }

    }

    private static List<long>? NormalizeSparseIds(int contractId,
        EstimateDocument current, IReadOnlyCollection<long> positionIds)
    {
        if (current.ContractId != contractId || positionIds.Count == 0) return null;
        var ids = positionIds.Distinct().OrderBy(id => id).ToList();
        if (ids.Any(id => id is < 1 or > int.MaxValue)) return null;
        return ids;
    }

    private static DbCommand CreateSparseCommand(DbConnection conn, int contractId, long[] chunk, bool nativeIdentity = false)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = string.Format(nativeIdentity ? SparseNativeIdentitySql : SparsePositionsSql,
            string.Join(",", chunk.Select((_, i) => "@p" + i)));
        var contract = cmd.CreateParameter();
        contract.ParameterName = "@id";
        contract.Value = contractId;
        cmd.Parameters.Add(contract);
        for (var i = 0; i < chunk.Length; i++)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = "@p" + i;
            parameter.Value = chunk[i];
            cmd.Parameters.Add(parameter);
        }
        return cmd;
    }

    /// <summary>
    /// Свежие строки подставляются вместо локальных при полном совпадении
    /// структуры; нумерация, разделение и SortKey сохраняются. Итоги — только
    /// авторитетные (SQL), статистика и суммы разделов пересчитываются по тем
    /// же правилам, что в BuildDocument. Результат обязан совпадать с полным
    /// reload той же ревизии (тесты EstimateSparseReadbackTests).
    /// </summary>
    private static EstimateDocument? TryBuildSparse(EstimateDocument current,
        Dictionary<int, PositionRow> fresh, ContractTotals totals, TagRules rules,
        int expectedCount, CancellationToken token,
        Func<List<EstimateRow>,List<EstimateRow>,IReadOnlyList<EstimateRow>>? ownPositions = null, OrdinarySalesRead? saleRead = null)
    {
        token.ThrowIfCancellationRequested();
        if (fresh.Count != expectedCount) return null;
        var rounding=rules.RowRounding(current.Form);
        // A sparse publication retains untouched rows. Do not mix their old
        // rule provenance with a new decision, even when the effective bool agrees.
        if (current.FormRuleEvidence is null || current.FormRuleEvidence!=rules.ExactForm(current.Form) ||
            current.RowRounding != rounding || current.RoundRows != rounding.Effective || totals.Form!=current.Form ||
            totals.Id!=current.ContractId || totals.Kind!=current.Totals.Kind || totals.VatRate!=current.VatRate ||
            current.VatTop!=rules.Has(current.Form,"vat_top")) return null;
        var roundRows = rounding.Effective;
        if (saleRead is not null && rounding.Explicit is not false) saleRead = null;
        var rows = new List<EstimateRow>(current.Rows.Count);
        var replaced = 0;
        foreach (var row in current.Rows)
        {
            if (row.Kind == RowKind.Position && fresh.TryGetValue(row.Id, out var p))
            {
                // Сдвиг структуры не подставляется точечно — только полный reload.
                if (p.SystemId != row.SystemId || p.ParentId != row.ParentPositionId) return null;
                rows.Add(MakeRow(p, row.Level, row.SortKey, row.Num,saleRead:saleRead));
                replaced++;
            }
            else rows.Add(row);
        }
        if (replaced != fresh.Count) return null;

        // Суммы разделов: только верхние позиции без «вне КП», как в BuildDocument.
        var sumBySystem = new Dictionary<int, decimal>();
        var inOrder = new List<EstimateRow>(current.PositionsInOrder.Count);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != RowKind.Position) continue;
            inOrder.Add(row);
            if (row.ParentPositionId is null && !row.OutOfKp)
            {
                var amount = row.Qty * row.Price;
                sumBySystem[row.SystemId] = sumBySystem.GetValueOrDefault(row.SystemId) +
                    (roundRows ? Money.Round2(amount) : amount);
            }
        }
        // GroupMaterial: сумма раздела плюс суммы его прямых подсистем.
        var childSums = new Dictionary<int, decimal>();
        foreach (var row in rows)
            if (row.Kind == RowKind.System && row.ParentSystemId is int parentId)
                childSums[parentId] = childSums.GetValueOrDefault(parentId) +
                    sumBySystem.GetValueOrDefault(row.SystemId);
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (row.Kind != RowKind.System) continue;
            var amount = sumBySystem.GetValueOrDefault(row.SystemId) +
                childSums.GetValueOrDefault(row.SystemId);
            if (row.Amount != amount)
                rows[i] = row with { Amount = amount };
        }

        var statistics = new EstimateStatistics(totals.Materials, totals.Smr, 0m);

        token.ThrowIfCancellationRequested();

        return current with { Rows = rows, PositionsInOrder = ownPositions?.Invoke(inOrder,rows) ?? inOrder, Totals = totals, Statistics = statistics };
    }
}
