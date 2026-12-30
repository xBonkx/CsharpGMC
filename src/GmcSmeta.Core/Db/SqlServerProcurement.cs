using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using System.Threading;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Закупки (procurement.py): «актуальный» слой строк КП — поставщик, этап
/// (заказано/счёт/оплачено/по факту…), заявка/счёт, закупочная цена, срок,
/// замена, примечание; движения (пришло на склад / выдано / возвраты) и
/// производный статус. Статусы и их цвета — как в STATUS эталона.
/// </summary>
public static partial class SqlServerProcurement
{
    public const decimal Eps = 0.000001m;
    public const string ShopSupplier = "Цех";

    public static readonly (string Code, string Label, string Bg, string Fg)[] StatusTable =
    {
        ("none", "Не заказано", "#FFFFFF", "#B91C1C"),
        ("skip", "Не заказываем", "#F4F4F5", "#71717A"),
        ("zero", "0 по КП", "#F4F4F5", "#A1A1AA"),
        ("fact", "По факту", "#F1F5F9", "#475569"),
        ("ordered", "Заказано", "#EFF6FF", "#1D4ED8"),
        ("shop_queued", "Заявка в цех", "#EEF2FF", "#4338CA"),
        ("shop_work", "В изготовлении", "#FAE8FF", "#A21CAF"),
        ("invoice", "Счёт", "#FEF9C3", "#854D0E"),
        ("paid", "Оплачено", "#F3E8FF", "#7E22CE"),
        ("part_stock", "Пришло частично", "#FFEDD5", "#C2410C"),
        ("stock", "На складе", "#E0F2FE", "#0369A1"),
        ("part_issued", "Выдано частично", "#ECFCCB", "#4D7C0F"),
        ("issued", "Выдано", "#DCFCE7", "#15803D"),
    };

    public static string StatusLabel(string code) =>
        StatusTable.FirstOrDefault(s => s.Code == code).Label;

    /// <summary>Map user-facing Russian stage names in imported Excel to stable SQL codes.</summary>
    public static string NormalizeStage(string? stage)
    {
        var source = (stage ?? "").Trim();
        if (source.Length == 0) return "";
        var normalized = source.ToLowerInvariant().Replace('ё', 'е');
        foreach (var item in StatusTable)
        {
            if (string.Equals(item.Code, source, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Label.Replace('ё', 'е'), normalized, StringComparison.OrdinalIgnoreCase))
                return item.Code;
        }
        return normalized switch
        {
            "счет" => "invoice",
            "по факту / монтажники" or "по факту/монтажники" => "fact",
            "не заказываем / монтажники" => "skip",
            "—" or "-" => "none",
            _ => throw new ArgumentException("Неизвестный этап закупки: " + source),
        };
    }

    private static readonly HashSet<string> Waiting = new()
    { "none", "ordered", "invoice", "paid", "shop_queued", "shop_work", "part_stock" };

    /// <summary>Производный статус строки (procurement.status_of): количества первыми, затем этап.</summary>
    public static string StatusOf(decimal qty, decimal received, decimal issued, string stage)
    {
        if (qty <= Eps && received <= Eps && issued <= Eps)
            return stage == "skip" ? "skip" : "zero";
        if (issued > Eps)
            return issued >= qty - Eps ? "issued" : "part_issued";
        if (received > Eps)
            return received >= qty - Eps ? "stock" : "part_stock";
        return StatusTable.Any(s => s.Code == stage) ? stage : "none";
    }

    /// <summary>Строка «Закупок» — верхняя строка сметы с её закупочным слоем.</summary>
    public sealed record BuyRow(
        long PositionId, string SystemName, string Name, string Unit, decimal Qty, decimal Price,
        string Status, string StatusLabel, string StatusBg, string StatusFg,
        string? Supplier, string Stage, string OrderRef, string InvoiceRef,
        decimal? CostPrice, DateTime? DueDate, string Replacement, string Note,
        bool DirectToSite, decimal Received, decimal Issued, bool Work, bool OutOfKp,
        string[] Flags, string Source = "buy", long SystemId = 0, long? ParentSystemId = null,
        DateTime? LastIssueDate = null, string PurchaseName = "", DateTime? PaidDate = null,
        string Responsible = "", long? ParentPositionId = null,
        long? SystemOrder = null, long? PositionOrder = null)
    {
        // Native procurement membership is captured only by the owned full/delta readers.
        internal long? ProcurementId { get; init; }
        // Exact SQL FLOAT for reversible edits of extra root rows; the display quantity can be rounded.
        internal double? NativeExtraQuantity { get; init; }
        internal SqlSupplierRequestProof.NativeValues? RequestValues { get; init; }
        // Cheap scoped screen witness from the existing stock aggregation.
        // Not a typed prior receipt: the explicit subsequent arrival resolves
        // that immutable journal and any draft shipment exclusion only on click.
        internal bool SingleIndependentArrival { get; init; }
        internal bool TwoIndependentArrivals { get; init; }
        public BuyRowStructure Structure => new(PositionId, SystemId, ParentSystemId,
            ParentPositionId, SystemOrder, PositionOrder);
    }

    public readonly record struct BuyRowStructure(long PositionId, long SystemId,
        long? ParentSystemId, long? ParentPositionId, long? SystemOrder, long? PositionOrder);

    private static string[] FlagsOf(decimal qty, decimal received, decimal issued,
        string replacement, DateTime? dueDate, string dueState, bool outOfKp)
    {
        var flags = new List<string>();
        if (received > qty + Eps || issued > qty + Eps)
            flags.Add($"сверх КП: {Math.Max(received, issued) - qty:0.######}");
        if (received > Eps && issued > received + Eps)
            flags.Add("выдано больше, чем пришло");
        if (replacement.Length > 0) flags.Add("замена");
        if (dueState == "late" && dueDate is not null)
            flags.Add($"просрочена поставка (ждали к {dueDate.Value:dd.MM})");
        if (outOfKp) flags.Add("вне КП");
        return flags.ToArray();
    }

    /// <summary>
    /// One contract-scoped aggregation of movements for all buying rows.
    /// Unlike five correlated aggregates per position, the grouped input is read
    /// once and covers only the requested contract. Projection order is unchanged.
    /// </summary>
    public const int MaxIncrementalBuyRows = 256;

    public static string BuyRowsQuery() => BuyRowsQuery(0);

    public static string BuyRowsQuery(int positionCount) => BuyRowsQuery(positionCount, includeProcurementIdentity: false);

    internal static string BuyRowsQuery(int positionCount, bool includeProcurementIdentity,
        bool includeRequestEvidence = false, bool holdRequestLocks = false, bool includeReceiptCandidate = false)
    {
        if (positionCount < 0 || positionCount > MaxIncrementalBuyRows)
            throw new ArgumentOutOfRangeException(nameof(positionCount));
        var ids = string.Join(",", Enumerable.Range(0, positionCount).Select(i => $"@pos{i}"));
        var movementFilter = positionCount == 0 ? "" : " AND m.position_id IN (" + ids + ")";
        var positionFilter = positionCount == 0 ? "" : " AND p.id IN (" + ids + ")";
        if (includeRequestEvidence && !includeProcurementIdentity || holdRequestLocks && (!includeRequestEvidence || positionCount == 0) ||
            includeReceiptCandidate && (!includeProcurementIdentity || includeRequestEvidence))
            throw new ArgumentException("Exact separate scoped procurement projection required.");
        var hold = holdRequestLocks ? " WITH(HOLDLOCK)" : "";
        return
        "SELECT p.id, sy.name, p.name, p.unit, p.qty, p.price, p.out_of_kp, " +
        "ISNULL(mv.qty_in,0) - ISNULL(mv.qty_back_supplier,0) AS received, " +
        "ISNULL(mv.qty_out,0) - ISNULL(mv.qty_back,0) AS issued, " +
        "ISNULL(pr.stage,N''), ISNULL(pr.order_ref,N''), ISNULL(pr.invoice_ref,N''), pr.cost_price, " +
        "pr.due_date, ISNULL(pr.replacement,N''), ISNULL(pr.note,N''), " +
        "ISNULL(pr.direct_to_site,0), sup.name, ISNULL(pr.source,N'buy'), sy.id, sy.parent_id, " +
        "mv.last_issue_date, ISNULL(pr.buy_name,N''), pr.paid_date, ISNULL(pr.responsible,N''), p.parent_id, ISNULL(pp.name,N''), sy.[order], p.[order]" +
        (includeProcurementIdentity ? ", pr.id " : " ") +
        (includeRequestEvidence ? ", pr.supplier_id " : "") +
        (includeReceiptCandidate ? ", ISNULL(mv.independent_arrival_count,CONVERT(tinyint,0)) AS independent_arrival_count " : "") +
        "FROM dbo.positions p" + hold + " " +
        "JOIN dbo.systems sy" + hold + " ON sy.id=p.system_id " +
        "LEFT JOIN dbo.positions pp" + hold + " ON pp.id=p.parent_id " +
        "LEFT JOIN dbo.procurement pr" + hold + " ON pr.position_id=p.id " +
        "LEFT JOIN dbo.suppliers sup" + hold + " ON sup.id=pr.supplier_id " +
        "LEFT JOIN (" +
        " SELECT m.position_id, " +
        " SUM(CASE WHEN m.kind=N'in' THEN m.qty ELSE 0 END) AS qty_in, " +
        " SUM(CASE WHEN m.kind=N'back_supplier' THEN m.qty ELSE 0 END) AS qty_back_supplier, " +
        " SUM(CASE WHEN m.kind=N'out' THEN m.qty ELSE 0 END) AS qty_out, " +
        " SUM(CASE WHEN m.kind=N'back' THEN m.qty ELSE 0 END) AS qty_back, " +
        " MAX(CASE WHEN m.kind=N'out' THEN m.[date] END) AS last_issue_date " +
        (includeReceiptCandidate ? ", CONVERT(tinyint,CASE WHEN COUNT_BIG(*) IN(1,2) AND MIN(CASE WHEN m.shipment_id IS NULL" +
            " AND m.kind COLLATE Latin1_General_100_BIN2=N'in' AND DATALENGTH(m.kind)=DATALENGTH(N'in')" +
            " THEN 1 ELSE 0 END)=1 THEN COUNT_BIG(*) ELSE 0 END) AS independent_arrival_count " : "") +
        " FROM dbo.movements m" + hold + " " +
        " JOIN dbo.positions mp" + hold + " ON mp.id=m.position_id " +
        " JOIN dbo.systems ms" + hold + " ON ms.id=mp.system_id " +
        " WHERE ms.contract_id=@id" + movementFilter + " GROUP BY m.position_id" +
        ") mv ON mv.position_id=p.id " +
        "WHERE sy.contract_id=@id" + positionFilter + " ORDER BY sy.[order], sy.id, p.[order], p.id";
    }

    /// <summary>Read a bounded subset at exactly the committed revision. No SQL writes.</summary>
    public static IReadOnlyList<BuyRow>? ReadChangedBuyRows(string connectionString, int contractId,
        IReadOnlyList<long> positionIds, string committedRevision)
    {
        if (string.IsNullOrEmpty(committedRevision) || positionIds.Count == 0 ||
            positionIds.Count > MaxIncrementalBuyRows || positionIds.Any(id => id <= 0) ||
            positionIds.Distinct().Count() != positionIds.Count) return null;
        var day = DateTime.Today;
        using var conn = SqlServerDatabase.Open(connectionString);
        if (SqlServerDatabase.Revision(conn) != committedRevision) return null;
        var rows = new List<BuyRow>();
        using (var read = new SqlCommand(BuyRowsQuery(positionIds.Count), conn))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            for (var i = 0; i < positionIds.Count; i++)
                read.Parameters.Add($"@pos{i}", SqlDbType.BigInt).Value = positionIds[i];
            using var reader = read.ExecuteReader();
            while (reader.Read()) rows.Add(MapBuyRow(reader, day));
        }
        if (SqlServerDatabase.Revision(conn) != committedRevision ||
            !CanPublishBuyDelta(positionIds, rows.Select(row => row.PositionId).ToArray(), day, DateTime.Today)) return null;
        return rows;
    }

    // A provider returning duplicate/wrong IDs or a midnight rollover cannot authorize a sparse publication.
    public static bool CanPublishBuyDelta(IReadOnlyList<long> requested, IReadOnlyList<long> returned,
        DateTime capturedDay, DateTime currentDay) =>
        CanPublishBuyDeltaCore(requested, returned, capturedDay, currentDay, MaxIncrementalBuyRows);

    // A confirmed owned group may be larger than one physical SQL request.
    // Keep legacy/ordinary polling policy independent of this logical limit.
    internal static bool CanPublishOwnedBuyDelta(IReadOnlyList<long> requested, IReadOnlyList<long> returned,
        DateTime capturedDay, DateTime currentDay) =>
        CanPublishBuyDeltaCore(requested, returned, capturedDay, currentDay, SqlProcurementFieldCommand.MaxOwnedPositions);

    private static bool CanPublishBuyDeltaCore(IReadOnlyList<long> requested, IReadOnlyList<long> returned,
        DateTime capturedDay, DateTime currentDay, int limit)
    {
        if (capturedDay != currentDay || requested.Count == 0 || requested.Count > limit ||
            requested.Count != returned.Count || requested.Any(id => id <= 0)) return false;
        var ids = requested.ToHashSet();
        return ids.Count == requested.Count && returned.All(ids.Remove) && ids.Count == 0;
    }

    /// <summary>Строки «Закупок» документа с производными статусами и пометками.</summary>
    public static IReadOnlyList<BuyRow> BuyRows(string connectionString, int contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        using var read = new SqlCommand(BuyRowsQuery(), conn);
        read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var reader = read.ExecuteReader();
        return ReadBuyRows(reader, DateTime.Today);
    }

    /// <summary>All systems of a contract, including empty parents. Read-only for SystemPicker.</summary>
    public sealed record SystemChoice(long Id, long? ParentId, string Name, int Order);

    private const string DefaultExtraSystemNameSql = "name=N'Вне КП'";
    private const string SystemChoicesColumns = "SELECT id, parent_id, name, [order]";
    private const string SystemChoicesFrom = " FROM dbo.systems WHERE contract_id=@id ORDER BY [order],id";
    private const string SystemChoicesQuery = SystemChoicesColumns + SystemChoicesFrom;
    // Keep SQL's comparison (including its collation/padding) on the same
    // displayed Snapshot. The writer uses the lowest matching physical ID.
    private const string OwnedSystemChoicesQuery = SystemChoicesColumns + ", CONVERT(bit,CASE WHEN " +
        DefaultExtraSystemNameSql + " THEN 1 ELSE 0 END) AS is_default_extra" + SystemChoicesFrom;

    public static IReadOnlyList<SystemChoice> SystemChoices(string connectionString, int contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        using var cmd = new SqlCommand(SystemChoicesQuery, conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var reader = cmd.ExecuteReader();
        return ReadSystemChoices(reader, includeDefaultExtraSystem: false).Systems;
    }

    internal static IReadOnlyList<BuyRow> ReadBuyRows(IDataReader reader, DateTime today, CancellationToken token = default,
        bool includeReceiptCandidate = false)
    {
        var rows = new List<BuyRow>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            rows.Add(MapBuyRow(reader, today, includeReceiptCandidate));
        }
        return rows;
    }

    internal static (IReadOnlyList<SystemChoice> Systems, long? DefaultExtraSystemId) ReadSystemChoices(
        IDataReader reader, bool includeDefaultExtraSystem, CancellationToken token = default)
    {
        if (includeDefaultExtraSystem && (reader.FieldCount != 5 || reader.GetName(4) != "is_default_extra" ||
            reader.GetFieldType(4) != typeof(bool)))
            throw new InvalidDataException("Нет точного исходного раздела закупок.");
        var systems = new List<SystemChoice>();
        long? defaultExtraSystemId = null;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = SqlInteger.ReadInt64(reader, 0);
            if (includeDefaultExtraSystem && reader.GetBoolean(4) &&
                (defaultExtraSystemId is not long previous || id < previous))
                defaultExtraSystemId = id;
            systems.Add(new SystemChoice(
                id,
                reader.IsDBNull(1) ? null :
                    SqlInteger.ReadInt64(reader, 1),
                reader.IsDBNull(2) ? "" : reader.GetString(2),
                reader.IsDBNull(3) ? 0 : SqlInteger.ReadInt32(reader, 3)));
        }
        return (systems, defaultExtraSystemId);
    }

    public sealed record BuySnapshot(IReadOnlyList<BuyRow> Rows,
        IReadOnlyList<SystemChoice> Systems, string Revision, DateTime Day)
    {
        public bool CanWrite { get; init; }
        public CellWriteBaseline? WriteBaseline { get; init; }
        internal string? LinkedNoteNonce { get; init; }
        internal long? DefaultExtraSystemId { get; init; }
    }

    /// <summary>
    /// Read rows and all systems (including empty parents) in one batch on
    /// one guarded connection. The revision fence spans both result sets.
    /// No snapshot is returned if another writer changed the revision.
    /// </summary>
    public static BuySnapshot ReadBuySnapshot(string connectionString, int contractId) =>
        ReadBuySnapshotIfChanged(connectionString, contractId, "", null)
        ?? throw new InvalidOperationException("Не получен снимок закупок.");

    public static bool CanReuseBuySnapshot(string publishedRevision, string observedRevision,
        DateTime? publishedDay, DateTime today) =>
        !string.IsNullOrWhiteSpace(publishedRevision) &&
        string.Equals(publishedRevision, observedRevision, StringComparison.Ordinal) &&
        publishedDay == today;

    /// <summary>
    /// Null means the caller's published snapshot still matches the server
    /// and today's date. A miss reads the full snapshot on the same connection.
    /// Callers must never pass a write receipt or unconfirmed UI state.
    /// </summary>
    public static BuySnapshot? ReadBuySnapshotIfChanged(string connectionString, int contractId,
        string publishedRevision, DateTime? publishedDay, CancellationToken token = default,
        bool? publishedCanWrite = null, bool captureWriteBaseline = false)
    {
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => token.CanBeCanceled
            ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Revision(conn);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var revision = Revision();
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(revision))
                throw new InvalidOperationException("Данные изменились при чтении закупок. Обновите таблицу.");

            var day = DateTime.Today;
            if (attempt == 0 && CanReuseBuySnapshot(publishedRevision, revision, publishedDay, day) &&
                day == DateTime.Today)
            {
                if (publishedCanWrite is null) return null; // Legacy read-only callers.
                using var scope = new SqlCommand(BuyWriteScope, conn);
                scope.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                using var registration = SqlReadCancellation.Register(scope, token);
                bool observedCanWrite;
                using (var reader = SqlReadCancellation.ExecuteReader(scope, token))
                {
                    if (!reader.Read()) throw new InvalidOperationException("Документ закупок не найден.");
                    observedCanWrite = SqlFlag.Read(reader, 0) &&
                        SqlSchemaCompatibility.IsWritablePilot(conn.Database, conn.DataSource);
                }
                token.ThrowIfCancellationRequested();
                if (publishedCanWrite == observedCanWrite &&
                    CanReuseBuySnapshot(revision, Revision(), day, DateTime.Today)) return null;
            }

            var snapshot = ReadBuyProjection(conn, null, contractId, day, token);
            var canWrite = snapshot.CanWrite && SqlSchemaCompatibility.IsWritablePilot(conn.Database, conn.DataSource);
            var baseline = captureWriteBaseline && canWrite
                ? SqlServerDatabase.ReadCellWriteBaseline(conn, null, contractId, token) : null;
            if (captureWriteBaseline && canWrite && baseline is null)
                throw new InvalidOperationException("Не прочитан исходный снимок закупок.");
            var confirmed = Revision();
            token.ThrowIfCancellationRequested();
            // Retry read-only work once on the same connection. Never publish
            // a mixture of revisions or due-date flags from yesterday.
            if (!CanReuseBuySnapshot(revision, confirmed, day, DateTime.Today)) continue;
            return snapshot with { Revision = revision, CanWrite = canWrite, WriteBaseline = baseline };
        }
        throw new InvalidOperationException("Данные изменились при чтении закупок. Обновите таблицу.");
    }

    // A pin identifies the rows the operator chose, never their editable values.
    // Rebuild every native original from the same authoritative Snapshot as the visible list.
    internal sealed class BuyEditScope
    {
        private readonly Dictionary<long,(long Id,BuyRowStructure Structure,bool Extra)> rows = new();
        private BuyEditScope() { }
        internal static BuyEditScope? For(IEnumerable<BuyRow?> selected)
        {
            var scope = new BuyEditScope();
            foreach (var row in selected)
                if (scope.rows.Count == SqlNoteWriteBaseline.MaxRefreshPositions ||
                    row is not { PositionId: > 0, ProcurementId: > 0, Work: false } ||
                    !scope.rows.TryAdd(row.PositionId,(row.ProcurementId.Value,row.Structure,row.OutOfKp)))
                    return null;
            return scope.rows.Count == 0 ? null : scope;
        }
        internal IEnumerable<long> Ids => rows.Keys;
        internal IEnumerable<(long PositionId, long ProcurementId)> NativePairs =>
            rows.Select(item => (item.Key, item.Value.Id));
        internal bool Includes(long id,long procurement) => rows.TryGetValue(id,out var row) && row.Id == procurement;
        internal BuyEditScope? Retain(Func<long,long,bool> accept)
        {
            var next = new BuyEditScope();
            foreach (var item in rows)
                if (accept(item.Key,item.Value.Id)) next.rows.Add(item.Key,item.Value);
            return next.rows.Count == 0 ? null : next.rows.Count == rows.Count ? this : next;
        }
        internal BuyEditScope? OnScreen(IReadOnlyList<BuyRow> displayed)
        {
            var seen = new HashSet<long>();
            var matching = new HashSet<long>();
            foreach (var row in displayed)
                if (rows.TryGetValue(row.PositionId,out var expected))
                {
                    if (!seen.Add(row.PositionId)) return null;
                    if (!row.Work && row.ProcurementId == expected.Id && row.Structure == expected.Structure &&
                        row.OutOfKp == expected.Extra) matching.Add(row.PositionId);
                }
            return Retain((id,_) => matching.Contains(id));
        }
    }

    // Existing-row originals are requested only for native pairs seen in the
    // authoritative projection. Positions without procurement still go through
    // the separate linked-note admission below.
    internal sealed class BuyOriginalTargets
    {
        private readonly Dictionary<long, long> pairs = new();

        private BuyOriginalTargets(IEnumerable<(long PositionId, long ProcurementId)> requested)
        {
            var nativeIds = new HashSet<long>();
            foreach (var (position, procurement) in requested)
                if (position <= 0 || !nativeIds.Add(procurement) || !pairs.TryAdd(position, procurement))
                    throw new SqlWriteDependencyException("Некорректный состав существующих строк закупок.");
        }

        internal static BuyOriginalTargets FromScreen(IReadOnlyList<BuyRow> displayed, BuyEditScope? reviewedOnScreen = null) =>
            new(reviewedOnScreen is not null ? reviewedOnScreen.NativePairs :
                displayed.Count > SqlFeedSnapshot.MaxLargeRows ? [] :
                displayed.Where(row => !row.Work && row.ProcurementId is > 0)
                    .Select(row => (row.PositionId, row.ProcurementId!.Value)));
        internal IEnumerable<long> PositionIds => pairs.Keys;
        internal bool Includes(long position, long procurement) =>
            pairs.TryGetValue(position, out var expected) && expected == procurement;
    }

    internal sealed record ScopedBuySnapshot(BuySnapshot Snapshot, SqlWriteFeedCursor Cursor,
        ImmutableDictionary<(long PositionId, SqlProcurementField Field), SqlProcurementFieldOriginal> Originals,
        IReadOnlyList<SqlSupplierChoice>? Suppliers, int ContractId, bool WriteScope, bool ProjectionAdmitted)
    {
        internal (Guid OperationId, long? PositionId)? ConfirmedExtraCreation { get; init; }
        internal (Guid OperationId, bool NativeAbsent)? ConfirmedExtraDeletion { get; init; }
        internal OwnedFirstReceipt.Acknowledgement? ConfirmedFirstReceipt { get; init; }
        internal bool FirstReceiptRegistered { get; init; }
        // Set only by the explicit independent next-receipt capability probe
        // in the same full/refresh read (never inferred from FirstReceiptRegistered).
        internal bool NextReceiptRegistered { get; init; }
        internal bool ThirdReceiptRegistered { get; init; }
        internal bool HistoryLost { get; init; }
        internal BuyEditScope? ReviewedRows { get; init; }
        internal ImmutableDictionary<long, LinkedNoteOriginal> LinkedNoteOriginals { get; init; } =
            ImmutableDictionary<long, LinkedNoteOriginal>.Empty;
        internal Guid? ConfirmedLinkedNoteCreation { get; init; }

        // The visible rows and the native originals are the two parts of one
        // published snapshot. A later or incomplete selection must not supply
        // a new identity or a DATE/NULL for even one member of the group.
        internal bool TryCaptureDueDates(IReadOnlyList<BuyRow?> selected,
            out ImmutableArray<SqlProcurementFieldOriginal> originals)
        {
            originals = [];
            if (!WriteScope || Cursor.IsPartial ||
                selected.Count is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions) return false;
            const SqlProcurementField field = SqlProcurementField.DueDate;
            var found = ImmutableArray.CreateBuilder<SqlProcurementFieldOriginal>(selected.Count);
            var positions = new HashSet<long>();
            var procurements = new HashSet<long>();
            foreach (var row in selected)
            {
                if (row is not { PositionId: > 0, ProcurementId: > 0, Work: false } ||
                    !positions.Add(row.PositionId) || !procurements.Add(row.ProcurementId.Value) ||
                    !Originals.TryGetValue((row.PositionId, field), out var original) ||
                    original.PositionId != row.PositionId || original.ProcurementId != row.ProcurementId ||
                    original.Field != field || original.ContractId != ContractId ||
                    original.ProtocolEpoch != Cursor.ProtocolEpoch || original.Identity.SystemId != row.SystemId ||
                    !original.Value.MatchesNative(row.DueDate) ||
                    ReviewedRows is not null && !ReviewedRows.Includes(row.PositionId, row.ProcurementId.Value))
                    return false;
                found.Add(original);
            }
            originals = found.MoveToImmutable();
            return true;
        }
    }

    // All screen data and SQL-native editable originals originate in this
    // one read-only transaction. No legacy revision or complete undo image.
    internal static Task<ScopedBuySnapshot> ReadBuySnapshotOwnedSchema32Async(string cs, string nonce,
        int contractId, CancellationToken token = default, SqlWriteFeedCursor? displayed = null,
        SqlWriteFeedCursor? historyBasis = null, BuyEditScope? reviewedRows = null)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
            CaptureOwnedBuySnapshot(conn, tx, contractId, ct, displayed, historyBasis, reviewedRows), token);
    }

    private static ScopedBuySnapshot CaptureOwnedBuySnapshot(SqlConnection conn, SqlTransaction tx,
        int contractId, CancellationToken ct, SqlWriteFeedCursor? displayed = null,
        SqlWriteFeedCursor? historyBasis = null, BuyEditScope? reviewedRows = null)
    {
        var recoveryBasis = SqlFeedSnapshot.RequireRecoveryBasis(displayed, historyBasis);
        var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, recoveryBasis, out var minimum);
        var historyLost = SqlFeedSnapshot.CannotRetainHistory(cursor, displayed, minimum) ||
            SqlFeedSnapshot.CannotRetainHistory(cursor, historyBasis, minimum);
        var day = DateTime.Today;
        var snapshot = ReadBuyProjection(conn, tx, contractId, day, ct, includeProcurementIdentity: true);
        var originals = ImmutableDictionary.CreateBuilder<(long PositionId, SqlProcurementField Field), SqlProcurementFieldOriginal>();
        // Keep the full visible list, even if an adapter cannot edit its
        // linked/locked/extra rows. A large view never gets guessed originals.
        var overflow = snapshot.Rows.Count > SqlFeedSnapshot.MaxLargeRows;
        reviewedRows = snapshot.CanWrite && overflow ? reviewedRows?.OnScreen(snapshot.Rows) : null;
        var firstReceiptRegistered = false; bool nextReceiptRegistered = false; bool thirdReceiptRegistered = false;
        var nativeAdmitted = snapshot.CanWrite && (!overflow || reviewedRows is not null) &&
            SqlFeedSnapshot.ReadSchema32BuyAdmission(conn, tx, ct, out firstReceiptRegistered, out nextReceiptRegistered, out thirdReceiptRegistered);
        var projectionAdmitted = nativeAdmitted && !overflow; // not structural/bulk admission
        if (nativeAdmitted)
        {
            var targets = BuyOriginalTargets.FromScreen(snapshot.Rows, reviewedRows);
            var budget = new SqlFeedProjectionBudget();
            // This query projects all fields of each physical row once. Its
            // bound is rows, not individual narrow-feed field keys.
            foreach (var batch in targets.PositionIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            {
                ct.ThrowIfCancellationRequested();
                var eligible = SqlProcurementFeedProjection.CaptureEligibleOwned(conn, tx, contractId, batch, ct, budget);
                foreach (var original in eligible)
                {
                    if (original.ContractId != contractId || original.ProtocolEpoch != cursor.ProtocolEpoch ||
                        !targets.Includes(original.PositionId, original.ProcurementId) ||
                        !originals.TryAdd((original.PositionId, original.Field), original))
                        throw new SqlWriteDependencyException("Некорректный исходный снимок закупок.");
                }
            }
        }
        // A recovered receipt may still match A when unrelated selected B vanished.
        // Keep only proved physical identities. Explicit preparation also requires the
        // returned scope to be the very same object, so it never admits a partial choice.
        if (reviewedRows is not null)
        {
            var confirmed = reviewedRows.Retain((id,procurement) => originals.TryGetValue(
                (id, SqlProcurementField.Note), out var original) && original.ProcurementId == procurement);
            if (!ReferenceEquals(reviewedRows,confirmed))
            {
                var kept = confirmed?.Ids.ToHashSet() ?? [];
                foreach (var key in originals.Keys.Where(k => !kept.Contains(k.PositionId)).ToArray()) originals.Remove(key);
            }
            reviewedRows = confirmed;
        }
        var linkedNotes = projectionAdmitted && snapshot.LinkedNoteNonce is { } nonce
            ? ReadLinkedNoteOriginals(conn, tx, contractId, cursor, snapshot.Rows, nonce, ct)
            : ImmutableDictionary<long, LinkedNoteOriginal>.Empty;
        var suppliers = originals.Count == 0 ? null : SqlSupplierChoice.ReadDirectory(conn, tx, cursor.ProtocolEpoch, ct);
        ct.ThrowIfCancellationRequested();
        if (day != DateTime.Today)
            throw new SqlWriteDependencyException("Дата изменилась во время загрузки закупок.");
        return new ScopedBuySnapshot(snapshot with { CanWrite = originals.Count != 0 || linkedNotes.Count != 0, Rows = snapshot.Rows.ToImmutableList() },
            cursor, originals.ToImmutable(), suppliers, contractId, snapshot.CanWrite, projectionAdmitted)
            {
                HistoryLost = historyLost, LinkedNoteOriginals = linkedNotes, ReviewedRows = overflow ? reviewedRows : null,
                FirstReceiptRegistered = projectionAdmitted && firstReceiptRegistered, NextReceiptRegistered = projectionAdmitted && nextReceiptRegistered,
                ThirdReceiptRegistered = projectionAdmitted && thirdReceiptRegistered
            };
    }

    internal sealed record ScopedBuyDelta(IReadOnlyList<BuyRow> Rows,
        IReadOnlyList<SqlProcurementFieldOriginal> Originals, SqlWriteFeedCursor ObservedCursor,
        bool HistoryDiscontinuity = false);

    // Check exact displayed generation; do NOT advance the full-list feed
    // cursor after reading only our affected rows.
    internal static Task<ScopedBuyDelta?> ReadBuyDeltaOwnedSchema32Async(string cs, string nonce,
        int contractId, IReadOnlyList<long> positionIds, SqlWriteFeedCursor displayed, DateTime day,
        CancellationToken token = default, SqlWriteFeedCursor? historyBasis = null)
    {
        token.ThrowIfCancellationRequested();
        var count = positionIds.Count;
        if (contractId <= 0 || count is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions)
            throw new ArgumentException("Некорректная сверка строк закупок.");
        var ids = positionIds.Take(SqlProcurementFieldCommand.MaxOwnedPositions + 1).ToArray();
        if (ids.Length != count || !CanPublishOwnedBuyDelta(ids, ids, day, DateTime.Today))
            throw new ArgumentException("Некорректная сверка строк закупок.");
        return SqlFeedSnapshot.RunOwnedSchema32Async<ScopedBuyDelta?>(cs, nonce, (conn, tx, ct) =>
        {
            var current = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, null, out var minimum);
            // Distinguish an observed journal break from an ordinary sparse
            // projection miss. A subsequent full read must not revive the old history.
            if (!current.IsCompletedContinuationOf(displayed))
                return new ScopedBuyDelta([], [], current, HistoryDiscontinuity: true);
            // Same generation but expired history: require the normal full read
            // to settle the confirmed receipt without retaining an old Undo chain.
            if (SqlFeedSnapshot.CannotRetainHistory(current, displayed, minimum) ||
                SqlFeedSnapshot.CannotRetainHistory(current, historyBasis, minimum)) return null;
            if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.ProcurementAll, ct))
                return null;
            return ReadOwnedBuyDelta(conn, tx, contractId, ids, current, day, ct);
        }, token);
    }

    private static ScopedBuyDelta? ReadOwnedBuyDelta(SqlConnection conn, SqlTransaction tx,
        int contractId, long[] ids, SqlWriteFeedCursor current, DateTime day, CancellationToken ct)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var budget = new SqlFeedProjectionBudget();
        if (ids.Length <= MaxIncrementalBuyRows)
            return ReadOwnedBuyDeltaBatch(conn, tx, contractId, ids, current, day, ct, budget);
        var rows = new List<BuyRow>(ids.Length);
        var originals = new List<SqlProcurementFieldOriginal>();
        foreach (var batch in ids.Chunk(MaxIncrementalBuyRows))
        {
            ct.ThrowIfCancellationRequested();
            var delta = ReadOwnedBuyDeltaBatch(conn, tx, contractId, batch, current, day, ct, budget);
            if (delta is null) return null;
            rows.AddRange(delta.Rows);
            originals.AddRange(delta.Originals);
        }
        ct.ThrowIfCancellationRequested();
        // Each batch proved the exact disjoint subset and native originals;
        // never publish the accepted prefix when a later batch fails.
        return CanPublishOwnedBuyDelta(ids, rows.Select(row => row.PositionId).ToArray(), day, DateTime.Today)
            ? new ScopedBuyDelta(rows.AsReadOnly(), originals.AsReadOnly(), current) : null;
    }

    private static ScopedBuyDelta? ReadOwnedBuyDeltaBatch(SqlConnection conn, SqlTransaction tx,
        int contractId, long[] ids, SqlWriteFeedCursor current, DateTime day, CancellationToken ct,
        SqlFeedProjectionBudget budget)
    {
        IReadOnlyList<BuyRow> rows;
        using (var read = new SqlCommand(BuyRowsQuery(ids.Length, includeProcurementIdentity: true, includeReceiptCandidate: true), conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            for (var i = 0; i < ids.Length; i++)
                read.Parameters.Add($"@pos{i}", SqlDbType.BigInt).Value = ids[i];
            using var registration = SqlReadCancellation.Register(read, ct);
            using var reader = SqlReadCancellation.ExecuteReader(read, ct);
            var selected = new List<BuyRow>(ids.Length);
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (selected.Count == ids.Length || !HasReceiptCandidateColumn(reader) || reader.IsDBNull(30)) return null;
                try { ChargeBuyRowText(reader, budget); }
                catch (SqlWriteDependencyException) { return null; }
                selected.Add(MapBuyRow(reader, day, includeReceiptCandidate: true));
            }
            if (reader.NextResult()) return null;
            rows = selected.AsReadOnly();
        }
        if (!CanPublishBuyDelta(ids, rows.Select(row => row.PositionId).ToArray(), day, DateTime.Today))
            return null;
        IReadOnlyList<SqlProcurementFieldOriginal> originals;
        try { originals = SqlProcurementFeedProjection.CaptureEligibleOwned(conn, tx, contractId, ids, ct, budget); }
        catch (SqlWriteDependencyException) { return null; }
        var keys = originals.Select(o => (o.PositionId, SqlProcurementFeedProjection.ProjectionGroup(o.Field))).ToHashSet();
        var membership = rows.ToDictionary(row => row.PositionId, row => row.ProcurementId);
        if (originals.Count != keys.Count || originals.Any(o => o.ContractId != contractId ||
            o.ProtocolEpoch != current.ProtocolEpoch || !membership.TryGetValue(o.PositionId, out var procurement) ||
            procurement != o.ProcurementId) ||
            ids.Any(id => SqlProcurementFeedProjection.FieldGroups.Any(group => !keys.Contains((id, group)))))
            return null;
        ct.ThrowIfCancellationRequested();
        return day == DateTime.Today ? new ScopedBuyDelta(rows, originals, current) : null;
    }

    internal sealed record ScopedBuyRefresh(ScopedBuySnapshot Snapshot, ScopedBuyDelta? Delta)
    {
        // Set only by the complete, guard-covered feed path, never a full
        // fallback or sparse own-write acknowledgement.
        internal SqlWriteFeedCursor? CompleteWindowFrom { get; init; }

        internal bool CanRetainMovementHistory(long positionId, SqlWriteFeedCursor? historyCursor) =>
            positionId > 0 && CompleteWindowFrom is { } from && !Snapshot.HistoryLost &&
            Delta is { HistoryDiscontinuity: false } delta && ReferenceEquals(delta.ObservedCursor, Snapshot.Cursor) &&
            historyCursor is not null && historyCursor.IsCompletedContinuationOf(from) &&
            Snapshot.Cursor.IsCompletedContinuationOf(historyCursor) &&
            !delta.Rows.Any(row => row.PositionId == positionId);
    }

    // Ordinary clean tab return: one complete feed window, then at most the
    // affected rows. Unknown/structural events and expired cursors rebootstrap
    // in the SAME Snapshot. Never treat a sparse own ACK as a full feed cursor.
    internal static Task<ScopedBuyRefresh> RefreshBuySnapshotOwnedSchema32Async(string cs, string nonce,
        int contractId, ScopedBuySnapshot basis, SqlWriteFeedCursor observed, CancellationToken token)
    {
        if (contractId <= 0 || basis.ContractId != contractId)
            throw new ArgumentException("Снимок относится к другому договору.", nameof(contractId));
        if (!observed.IsCompletedContinuationOf(basis.Cursor))
            throw new SqlWriteDependencyException("Изменилось поколение исходного снимка закупок.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            // A full projection can recover a retention gap, but cannot
            // silently replace the last observed journal with another one.
            ScopedBuyRefresh Full(bool historyLost = false)
            {
                var snapshot = basis.ReviewedRows is null ? CaptureOwnedBuySnapshot(conn, tx, contractId, ct, observed, basis.Cursor) :
                    CaptureOwnedBuySnapshot(conn, tx, contractId, ct, observed, basis.Cursor, basis.ReviewedRows);
                return new(historyLost ? snapshot with { HistoryLost = true } : snapshot, null);
            }
            if (basis.Snapshot.Day != DateTime.Today)
                return Full();
            var page = SqlWriteNotificationFeed.ReadCompleteWindow(conn, tx, basis.Cursor, token: ct);
            if (!page.Cursor.IsCompletedContinuationOf(observed) ||
                !TryPlanOwnedBuyFeed(basis, page, out var ids, ct))
                return Full(page.RequiresResync && page.Reason != "CompleteWindowBudgetExceeded");
            // The database's updateability can change without a journal row.
            using (var scope = new SqlCommand(OwnedBuyWriteScope, conn, tx))
            {
                scope.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                using var registration = SqlReadCancellation.Register(scope, ct);
                bool scopeChanged;
                using (var reader = SqlReadCancellation.ExecuteReader(scope, ct))
                    scopeChanged = !reader.Read() || SqlFlag.Read(reader, 0) != basis.WriteScope ||
                        ReadLinkedNoteNonce(reader) != basis.Snapshot.LinkedNoteNonce || reader.Read() || reader.NextResult();
                if (scopeChanged) return Full();
            }
            var firstReceiptRegistered = false; bool nextReceiptRegistered = false; bool thirdReceiptRegistered = false;
            var admitted = basis.WriteScope && basis.Snapshot.Rows.Count <= SqlFeedSnapshot.MaxLargeRows &&
                SqlFeedSnapshot.ReadSchema32BuyAdmission(conn, tx, ct, out firstReceiptRegistered, out nextReceiptRegistered, out thirdReceiptRegistered);
            if (admitted != basis.ProjectionAdmitted ||
                (basis.ReviewedRows is not null
                    ? !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.ProcurementAll, ct)
                    : !admitted && !SqlFeedSnapshot.IsSchema32ReadAdmitted(conn, tx, ct)))
                return Full();
            var delta = ids.Length == 0 ? new ScopedBuyDelta([], [], page.Cursor) :
                ReadOwnedBuyDelta(conn, tx, contractId, ids, page.Cursor, basis.Snapshot.Day, ct);
            if (delta is null || basis.Snapshot.Day != DateTime.Today) return Full();
            // Complete window proves the untouched rows and directory remain
            // valid; advancing here is NOT the sparse own-write ACK path.
            var next = ids.Length == 0 ? basis : TryMergeOwnedBuyDelta(basis, delta);
            if (next is null) return Full();
            return new ScopedBuyRefresh(ReferenceEquals(next.Cursor, page.Cursor) && !next.HistoryLost &&
                next.FirstReceiptRegistered == firstReceiptRegistered && next.NextReceiptRegistered == nextReceiptRegistered &&
                next.ThirdReceiptRegistered == thirdReceiptRegistered ? next :
                next with { Cursor = page.Cursor, HistoryLost = false, FirstReceiptRegistered = firstReceiptRegistered,
                    NextReceiptRegistered = nextReceiptRegistered, ThirdReceiptRegistered = thirdReceiptRegistered }, delta)
                { CompleteWindowFrom = basis.Cursor };
        }, token);
    }

    internal static bool TryPlanOwnedBuyFeed(ScopedBuySnapshot basis, SqlWriteFeedPage page,
        out long[] ids, CancellationToken token = default)
    {
        ids = [];
        if (basis.Cursor.IsPartial || page.MoreInWindow || !page.HasValidContinuationFrom(basis.Cursor))
            return false;
        // Build exact membership only when a procurement field actually
        // changes. All rows (including read-only/work rows) were captured.
        Dictionary<long, long>? membership = null;
        var changed = new HashSet<long>();
        foreach (var notification in page.Notifications)
        {
            token.ThrowIfCancellationRequested();
            if (!page.ContainsNotificationAfter(basis.Cursor, notification)) return false;
            foreach (var target in notification.Targets)
            {
                token.ThrowIfCancellationRequested();
                if (SqlTrashForgetCommand.IsTrashOnlyTarget(target) ||
                    target.Entity == SqlWriteEntity.Position && target.Field == "note" ||
                    target.Entity == SqlWriteEntity.Contract && SqlTotalsArticleFeed.GroupFor(target.Field) != 0)
                    continue;
                if (target.Entity != SqlWriteEntity.Procurement || SqlProcurementFeedProjection.GroupFor(target.Field) == 0)
                    return false;
                if (membership is null)
                {
                    membership = new();
                    foreach (var row in basis.Snapshot.Rows)
                    {
                        token.ThrowIfCancellationRequested();
                        if (row.ProcurementId is long procurement &&
                            (procurement <= 0 || !membership.TryAdd(procurement, row.PositionId))) return false;
                    }
                    // Editable originals independently prove the native IDs.
                    foreach (var original in basis.Originals.Values)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!membership.TryGetValue(original.ProcurementId, out var position) ||
                            position != original.PositionId) return false;
                    }
                }
                // Known direct edits of other contracts cannot change this
                // exact membership. A structural target anywhere in the
                // window still invalidates the entire plan.
                if (!membership.TryGetValue(target.Id, out var id)) continue;
                if (!basis.Originals.ContainsKey((id, SqlProcurementField.Note))) return false;
                changed.Add(id);
                if (changed.Count > MaxIncrementalBuyRows) return false;
            }
        }
        ids = changed.OrderBy(id => id).ToArray();
        return true;
    }

    internal static ScopedBuySnapshot? TryMergeOwnedBuyDelta(ScopedBuySnapshot basis, ScopedBuyDelta delta)
    {
        if (delta.HistoryDiscontinuity || !delta.ObservedCursor.IsCompletedContinuationOf(basis.Cursor) ||
            basis.Snapshot.Day != DateTime.Today) return null;
        if (delta.Rows.Count > SqlProcurementFieldCommand.MaxOwnedPositions ||
            delta.Originals.Count != delta.Rows.Count * SqlProcurementFeedProjection.FieldGroups.Count) return null;
        if (delta.Rows.Count == 0) return basis;
        var changed = new Dictionary<long, BuyRow>(delta.Rows.Count);
        foreach (var row in delta.Rows)
            if (row.PositionId <= 0 || !changed.TryAdd(row.PositionId, row)) return null;
        // The fresh snapshot proves its own membership; the old snapshot must
        // independently prove that every changed original is still the same
        // owned row. A recreated procurement ID or changed owner needs a full
        // publication, not a patch of the old dictionary.
        var seen = new HashSet<(long, SqlProcurementField)>();
        foreach (var original in delta.Originals)
            if (!changed.TryGetValue(original.PositionId, out var updatedRow) ||
                updatedRow.ProcurementId != original.ProcurementId ||
                !seen.Add((original.PositionId, original.Field)) ||
                !basis.Originals.TryGetValue((original.PositionId, original.Field), out var old) ||
                !old.SameOwnership(original)) return null;
        var rows = (ImmutableList<BuyRow>)basis.Snapshot.Rows;
        var builder = rows.ToBuilder();
        var index = 0;
        foreach (var row in rows)
        {
            if (changed.Remove(row.PositionId, out var updated))
            {
                if (row.ProcurementId != updated.ProcurementId || row.Structure != updated.Structure ||
                    row.Work != updated.Work || row.OutOfKp != updated.OutOfKp) return null;
                builder[index] = updated;
            }
            if (changed.Count == 0) break;
            index++;
        }
        if (changed.Count != 0) return null;
        // Use the transient builder for multiple replacements while retaining
        // unchanged nodes. The original full-list cursor is retained.
        return basis with
        {
            Snapshot = basis.Snapshot with { Rows = builder.ToImmutable() },
            Originals = basis.Originals.SetItems(delta.Originals.Select(o =>
                new KeyValuePair<(long, SqlProcurementField), SqlProcurementFieldOriginal>((o.PositionId, o.Field), o)))
        };
    }

    private static BuySnapshot ReadBuyProjection(SqlConnection conn, SqlTransaction? tx,
        int contractId, DateTime day, CancellationToken token, bool includeProcurementIdentity = false)
    {
        IReadOnlyList<BuyRow> rows;
        IReadOnlyList<SystemChoice> systems;
        bool editable;
        string? linkedNoteNonce;
        long? defaultExtraSystemId;
        using (var cmd = new SqlCommand(BuyRowsQuery(0, includeProcurementIdentity, includeReceiptCandidate: includeProcurementIdentity) + ";\n" +
            (includeProcurementIdentity ? OwnedSystemChoicesQuery : SystemChoicesQuery) + ";\n" +
            (includeProcurementIdentity ? OwnedBuyWriteScope : BuyWriteScope), conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            rows = ReadBuyRows(reader, day, token, includeReceiptCandidate: includeProcurementIdentity);
            token.ThrowIfCancellationRequested();
            if (!reader.NextResult())
                throw new InvalidOperationException("Не получен список систем закупок.");
            (systems, defaultExtraSystemId) = ReadSystemChoices(reader, includeProcurementIdentity, token);
            token.ThrowIfCancellationRequested();
            if (!reader.NextResult() || !reader.Read())
                throw new InvalidOperationException("Документ закупок не найден.");
            editable = SqlFlag.Read(reader, 0);
            linkedNoteNonce = includeProcurementIdentity ? ReadLinkedNoteNonce(reader) : null;
            if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Неоднозначный снимок закупок.");
        }
        token.ThrowIfCancellationRequested();
        return new BuySnapshot(rows, systems, "", day)
        { CanWrite = editable, LinkedNoteNonce = linkedNoteNonce, DefaultExtraSystemId = defaultExtraSystemId };
    }

    private static string? ReadLinkedNoteNonce(IDataRecord reader)
    {
        if (reader.IsDBNull(1)) return null;
        var nonce = reader.GetString(1);
        return SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ? nonce :
            throw new InvalidDataException("Invalid linked procurement fixture owner.");
    }

    private const string BuyWriteScopeValue = "SELECT CASE WHEN c.locked=0 AND ISNULL(c.stage_rest,0)=0 " +
        "AND ISNULL(o.archived,0)=0 AND " +
        "CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))=N'READ_WRITE' " +
        "THEN 1 ELSE 0 END ";
    private const string BuyWriteScopeFrom = " FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id";
    private const string BuyWriteScope = BuyWriteScopeValue + BuyWriteScopeFrom;
    // Runtime admission proves its deployment, not synthetic LocalDB provenance.
    // Keep the ordinary scope's two-column shape, but do not compile a reference
    // to the fixture-only table or use that nonce to admit a runtime write.
    internal static string OwnedBuyWriteScopeFor(bool runtime) => BuyWriteScopeValue +
        (runtime ? ", CAST(NULL AS nvarchar(40))" : LinkedNoteAdmissionColumn) + BuyWriteScopeFrom;
    private static string OwnedBuyWriteScope => OwnedBuyWriteScopeFor(SqlRuntimeAdmission.Active);

    // Common text budget for the bounded owned BuyRows projection and
    // supplier-request proof. Include every string read by MapBuyRow.
    private static readonly int[] BuyRowTextOrdinals = [1,2,3,9,10,11,14,15,17,18,22,24,26];

    internal static void ChargeBuyRowText(IDataRecord reader, SqlFeedProjectionBudget budget)
    {
        foreach (var ordinal in BuyRowTextOrdinals) budget.Charge(reader, ordinal);
    }

    /// <summary>
    /// Decode the SQL Server BuyRows SELECT. Supplier is column 17,
    /// direct_to_site column 16 and note column 15. Additional read-only
    /// projection columns: source 18, system ID 19, parent system ID 20,
    /// last issue date 21. Legacy 18-column fixtures remain supported.
    /// </summary>
    public static BuyRow MapBuyRow(IDataRecord r, DateTime today) => MapBuyRow(r,today,includeReceiptCandidate: false);

    private static bool HasReceiptCandidateColumn(IDataRecord row) => row.FieldCount == 31 &&
        row.GetName(30) == "independent_arrival_count" && row.GetFieldType(30) == typeof(byte);

    internal static BuyRow MapBuyRow(IDataRecord r, DateTime today, bool includeReceiptCandidate)
    {
        if(includeReceiptCandidate && (!HasReceiptCandidateColumn(r) || r.IsDBNull(30) || r.GetByte(30)>2))
            throw new InvalidDataException("Missing scoped independent-arrival candidate.");
        var arrivalCount=includeReceiptCandidate ? r.GetByte(30) : (byte)0;
        string Text(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        decimal? Dec(int i) => r.IsDBNull(i) ? null :
            Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
        decimal Qty(int i) => Dec(i) ?? 0m;

        var qty = Qty(4);
        var received = Qty(7);
        var issued = Qty(8);
        var stage = Text(9);
        var replacement = Text(14);
        var dueDate = r.IsDBNull(13) ? (DateTime?)null :
            Convert.ToDateTime(r.GetValue(13), CultureInfo.InvariantCulture);
        var outOfKp = !r.IsDBNull(6) &&
            SqlFlag.Read(r, 6);
        var directToSite = !r.IsDBNull(16) &&
            SqlFlag.Read(r, 16);
        var supplier = r.IsDBNull(17) ? null : Text(17);
        var name = Text(2);
        var work = EstimateStatistics.IsWorkName(name) || (r.FieldCount > 26 && EstimateStatistics.IsWorkName(Text(26)));
        var status = StatusOf(qty, received, issued, stage);
        var meta = StatusTable.First(s => s.Code == status);
        var dueState = DueStateOf(status, dueDate, today);

        return new BuyRow(
            SqlInteger.ReadInt64(r, 0),
            Text(1), name, Text(3), qty, Qty(5),
            status, meta.Label, meta.Bg, meta.Fg,
            supplier, stage, Text(10), Text(11), Dec(12), dueDate,
            replacement, Text(15), directToSite,
            received, issued, work, outOfKp,
            FlagsOf(qty, received, issued, replacement, dueDate, dueState, outOfKp),
            r.FieldCount > 18 ? Text(18) : "buy",
            r.FieldCount > 19 ? SqlInteger.ReadInt64(r, 19) : 0,
            r.FieldCount > 20 && !r.IsDBNull(20)
                ? SqlInteger.ReadInt64(r, 20) : null,
            r.FieldCount > 21 && !r.IsDBNull(21)
                ? Convert.ToDateTime(r.GetValue(21), CultureInfo.InvariantCulture) : null,
            r.FieldCount > 22 ? Text(22) : "",
            r.FieldCount > 23 && !r.IsDBNull(23) ? Convert.ToDateTime(r.GetValue(23), CultureInfo.InvariantCulture) : null,
            r.FieldCount > 24 ? Text(24) : "",
            r.FieldCount > 25 && !r.IsDBNull(25) ? SqlInteger.ReadInt64(r, 25) : null,
            r.FieldCount > 27 && !r.IsDBNull(27) ? SqlInteger.ReadInt64(r, 27) : null,
            r.FieldCount > 28 && !r.IsDBNull(28) ? SqlInteger.ReadInt64(r, 28) : null)
        {
            ProcurementId = r.FieldCount > 29 && !r.IsDBNull(29) ? SqlInteger.ReadInt64(r, 29) : null,
            NativeExtraQuantity = r.FieldCount > 29 && outOfKp && r.IsDBNull(25) &&
                !r.IsDBNull(2) && !r.IsDBNull(3) && r.GetValue(4) is double nativeQty && double.IsFinite(nativeQty)
                ? nativeQty : null,
            SingleIndependentArrival = arrivalCount==1,
            TwoIndependentArrivals = arrivalCount==2,
            RequestValues = !includeReceiptCandidate && r.FieldCount > 30 ? new(
                SqlWriteValue.From(r.IsDBNull(4) ? null : r.GetValue(4)),
                SqlWriteValue.From(r.GetValue(7)), SqlWriteValue.From(r.GetValue(8)),
                r.IsDBNull(30) ? null : SqlInteger.ReadInt64(r, 30),
                SqlWriteValue.From(r.IsDBNull(12) ? null : r.GetValue(12))) : null
        };
    }

    /// <summary>
    /// A null supplier argument means "do not change", not "clear".
    /// An explicitly empty supplier name means "clear" (resolved ID = null).
    /// </summary>
    public static long? SupplierIdForUpdate(long? currentId, string? supplierInput, long? resolvedId) =>
        supplierInput is null ? currentId : resolvedId;

    public static decimal? CostPriceForUpdate(decimal? oldValue, decimal? input, bool clear) =>
        clear ? null : input ?? oldValue;

    public static DateTime? DueDateForUpdate(DateTime? oldValue, DateTime? input, bool clear) =>
        clear ? null : input ?? oldValue;

    /// <summary>Состояние срока поставки (procurement.due_state): late/soon/ok/done/none.</summary>
    private static string? DueStateOf(string status, DateTime? dueDate, DateTime today)
    {
        if (dueDate is null) return null;
        if (!Waiting.Contains(status)) return "done";
        var days = (dueDate.Value.Date - today.Date).Days;
        return days < 0 ? "late" : days <= 3 ? "soon" : "ok";
    }

    /// <summary>
    /// Пакетное обновление закупочного слоя строк (procurement.set_proc): поставщик
    /// (создаётся по имени), этап, заявка/счёт, закупочная цена, срок, замена,
    /// примечание, «прямо на объект». Журнал procurement/update по каждой строке.
    /// </summary>
    private sealed record ExistingProcurement(long Id, long? SupplierId, string Stage,
        string OrderRef, string InvoiceRef, double? CostPrice, DateTime? DueDate,
        string Replacement, string Note, bool Direct, string Source, DateTime? PaidDate,
        string Responsible);

    public static SqlServerDatabase.SaveResult SetProc(string connectionString, int contractId,
        IReadOnlyList<long> positionIds, string? supplier, string? stage, string? orderRef,
        string? invoiceRef, decimal? costPrice, DateTime? dueDate, string? replacement,
        string? note, bool? directToSite, string expectedRevision,
        bool clearCostPrice = false, bool clearDueDate = false,
        DateTime? paidDate = null, bool clearPaidDate = false, string? explicitSource = null,
        string? responsible = null, CellWriteBaseline? documentBaseline = null)
    {
        if (explicitSource is not null && explicitSource is not ("shop" or "buy"))
            return SqlServerDatabase.SaveResult.Fail("Неизвестный источник закупки.", expectedRevision);
        RequirePilotWrite(connectionString);
        if (contractId <= 0 || positionIds is null || positionIds.Count == 0 ||
            positionIds.Any(id => id <= 0) || positionIds.Distinct().Count() != positionIds.Count)
            return SqlServerDatabase.SaveResult.Fail("Не выбраны корректные уникальные позиции закупки.", expectedRevision);
        if (positionIds.Count > 2500)
            return SqlServerDatabase.SaveResult.Fail("За раз можно изменить не более 2500 позиций.", expectedRevision);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var revisionTrace = SqlRevisionTrace.Begin("procurement_setproc");
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        revisionTrace?.LockRequested();
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        revisionTrace?.LockReturned();
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? documentBefore;
        try { documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }

        // Validate every target and read the previous procurement values in one
        // bounded set per chunk, BEFORE creating a supplier or making any writes.
        // Keep the same serializable transaction and revision lock for all chunks.
        var targets = new Dictionary<long, (string Name, ExistingProcurement? Existing)>(positionIds.Count);
        foreach (var chunk in positionIds.Chunk(512))
        {
            var parameters = string.Join(",", Enumerable.Range(0, chunk.Length).Select(i => "@pos" + i));
            using var scope = new SqlCommand(
                "SELECT p.id,p.name,pr.id,pr.supplier_id,pr.stage,pr.order_ref,pr.invoice_ref,pr.cost_price,pr.due_date," +
                "pr.replacement,pr.note,pr.direct_to_site,pr.source,pr.paid_date,pr.responsible " +
                "FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=sy.contract_id " +
                "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
                "LEFT JOIN dbo.procurement pr WITH (UPDLOCK,HOLDLOCK) ON pr.position_id=p.id " +
                "WHERE p.id IN (" + parameters + ") AND sy.contract_id=@contract AND c.locked=0 " +
                "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx);
            scope.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            for (var i = 0; i < chunk.Length; i++)
                scope.Parameters.Add("@pos" + i, SqlDbType.BigInt).Value = chunk[i];
            using var r = scope.ExecuteReader();
            while (r.Read())
            {
                var id = SqlInteger.ReadInt64(r, 0);
                if (targets.ContainsKey(id))
                    return SqlServerDatabase.SaveResult.Fail("У позиции несколько записей закупки. Требуется сверка.", rev);
                var name = Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture) ?? "";
                string Text(int ordinal) => r.IsDBNull(ordinal) ? "" : r.GetString(ordinal);
                var existing = r.IsDBNull(2) ? null : new ExistingProcurement(
                    SqlInteger.ReadInt64(r, 2),
                    r.IsDBNull(3) ? (long?)null : SqlInteger.ReadInt64(r, 3),
                    Text(4), Text(5), Text(6),
                    r.IsDBNull(7) ? (double?)null : Convert.ToDouble(r.GetValue(7), CultureInfo.InvariantCulture),
                    r.IsDBNull(8) ? (DateTime?)null : Convert.ToDateTime(r.GetValue(8), CultureInfo.InvariantCulture),
                    Text(9), Text(10), !r.IsDBNull(11) && SqlFlag.Read(r, 11),
                    Text(12), r.IsDBNull(13) ? (DateTime?)null : Convert.ToDateTime(r.GetValue(13), CultureInfo.InvariantCulture),
                    Text(14));
                targets.Add(id, (name, existing));
            }
        }
        if (targets.Count != positionIds.Count || positionIds.Any(id => !targets.ContainsKey(id)))
            return SqlServerDatabase.SaveResult.Fail(
                "Часть позиций не принадлежит текущему договору. Изменения отменены.", rev);

        // A singleton Materials invoice edit already carries a document
        // baseline. Reuse it for an exact terminal receipt, not a new read.
        var invoiceFactOnly = positionIds.Count == 1 && (costPrice is not null || clearCostPrice) &&
            supplier is null && stage is null && orderRef is null && invoiceRef is null &&
            dueDate is null && !clearDueDate && replacement is null && note is null &&
            directToSite is null && paidDate is null && !clearPaidDate && explicitSource is null &&
            responsible is null;
        var expectedComponentFact = invoiceFactOnly && targets[positionIds[0]].Existing is { } existingFact
            ? ExpectedExistingComponentFact(documentBefore, positionIds[0], existingFact.Id,
                clearCostPrice ? null : (double?)costPrice)
            : null;

        long? supplierId = null;
        if (supplier is not null && supplier.Trim().Length > 0)
        {
            var clean = supplier.Trim();
            using (var find = new SqlCommand(
                "SELECT TOP(2) id FROM dbo.suppliers WITH (UPDLOCK,HOLDLOCK) WHERE name=@name ORDER BY id", conn, tx))
            {
                find.Parameters.AddWithValue("@name", clean);
                using var r = find.ExecuteReader();
                if (r.Read()) supplierId = SqlInteger.ReadInt64(r, 0);
                if (r.Read())
                    return SqlServerDatabase.SaveResult.Fail("Несколько поставщиков с таким именем. Требуется сверка справочника.", rev);
            }
            if (supplierId is null)
                using (var all = new SqlCommand("SELECT id,name FROM dbo.suppliers WITH (UPDLOCK,HOLDLOCK) ORDER BY id", conn, tx))
                    using (var r = all.ExecuteReader())
                        while (r.Read())
                            if (string.Equals(r.GetString(1), clean, StringComparison.OrdinalIgnoreCase))
                            {
                                if (supplierId is not null)
                                    return SqlServerDatabase.SaveResult.Fail("Несколько поставщиков с таким именем. Требуется сверка справочника.", rev);
                                supplierId = SqlInteger.ReadInt64(r, 0);
                            }
            if (supplierId is null)
                using (var create = new SqlCommand(
                    "INSERT dbo.suppliers (name) OUTPUT INSERTED.id VALUES (@name)", conn, tx))
                {
                    create.Parameters.AddWithValue("@name", clean);
                    supplierId = SqlInteger.RequireInt64(create.ExecuteScalar());
                }
        }

        var changedAny = false;
        // Existing rows update only explicitly changed fields, including
        // derived source. The raw stored cost is not a display-rounded value.
        // Keep individual statement/trigger semantics and audit order, but send
        // up to 64 position changes per network round trip. A failed command
        // or unexpected affected-row count rolls back the WHOLE transaction.
        var pending = new List<SqlBatchCommand>(128);
        void FlushWrites()
        {
            if (pending.Count == 0) return;
            if (SqlDmlCount.ExecuteBatch(conn, tx, pending).Any(count => count != 1))
                throw new DBConcurrencyException("Запись закупки изменилась во время пакетного сохранения.");
            pending.Clear();
        }
        foreach (var positionId in positionIds.Distinct())
        {
            var changes = new List<string>();
            var existing = targets[positionId].Existing;
            long? procurementId = null;
            var same = existing;
            if (same is not null)
            {
                procurementId = same.Id;
                var fields = new List<(string Column, SqlParameter Parameter)>();
                void Change(string column, SqlDbType type, object? value, string detail)
                {
                    fields.Add((column, new SqlParameter("@" + column, type) { Value = value ?? DBNull.Value }));
                    changes.Add(detail);
                }

                if (supplier is not null && same.SupplierId != supplierId)
                    Change("supplier_id", SqlDbType.BigInt, supplierId, $"поставщик → {supplier.Trim()}");
                if (stage is not null && same.Stage != stage)
                    Change("stage", SqlDbType.NVarChar, stage, $"stage → {stage}");
                if (orderRef is not null && same.OrderRef != orderRef)
                    Change("order_ref", SqlDbType.NVarChar, orderRef, $"order_ref → {orderRef}");
                if (invoiceRef is not null && same.InvoiceRef != invoiceRef)
                    Change("invoice_ref", SqlDbType.NVarChar, invoiceRef, $"invoice_ref → {invoiceRef}");

                // Compare exact stored doubles; a value rounded for display
                // would either miss a real edit or silently change an invoice.
                var updatedCost = clearCostPrice ? (double?)null :
                    costPrice is decimal enteredCost ? (double)enteredCost : same.CostPrice;
                if ((costPrice is not null || clearCostPrice) && same.CostPrice != updatedCost)
                    Change("cost_price", SqlDbType.Float, updatedCost, clearCostPrice ? "cost_price → пусто" :
                        $"cost_price → {costPrice!.Value.ToString(CultureInfo.InvariantCulture)}");
                var updatedDue = DueDateForUpdate(same.DueDate, dueDate?.Date, clearDueDate);
                if ((dueDate is not null || clearDueDate) && same.DueDate != updatedDue)
                    Change("due_date", SqlDbType.Date, updatedDue, clearDueDate ? "due_date → пусто" :
                        $"due_date → {dueDate!.Value:dd.MM.yyyy}");
                if (replacement is not null && same.Replacement != replacement)
                    Change("replacement", SqlDbType.NVarChar, replacement, "replacement");
                if (responsible is not null && same.Responsible != responsible)
                    Change("responsible", SqlDbType.NVarChar, responsible, "responsible");
                if (note is not null && same.Note != note)
                    Change("note", SqlDbType.NVarChar, note, "note");
                if (directToSite is not null && same.Direct != directToSite)
                    Change("direct_to_site", SqlDbType.Bit, directToSite.Value, $"direct_to_site → {directToSite.Value}");
                var updatedPaid = clearPaidDate ? (DateTime?)null : paidDate?.Date ?? same.PaidDate;
                if ((paidDate is not null || clearPaidDate) && same.PaidDate != updatedPaid)
                    Change("paid_date", SqlDbType.Date, updatedPaid, clearPaidDate ? "paid_date → пусто" :
                        $"paid_date → {paidDate:dd.MM.yyyy}");
                var source = explicitSource ?? (stage is "shop_queued" or "shop_work" ? "shop" :
                    supplier is not null && supplier.Trim().Length > 0
                    ? (supplier.Trim().StartsWith("цех", StringComparison.OrdinalIgnoreCase) ? "shop" : "buy") : same.Source);
                if (same.Source != source)
                    Change("source", SqlDbType.NVarChar, source, $"source → {source}");

                if (fields.Count == 0) continue;
                // Column names and parameter types originate only from the
                // fixed calls above; user input is always a bound value.
                var assignments = string.Join(",", fields.Select(field =>
                    $"[{field.Column}]={field.Parameter.ParameterName}"));
                var update = new SqlBatchCommand("UPDATE dbo.procurement SET " + assignments +
                    ",updated_at=SYSDATETIME(),updated_by=@user WHERE id=@id");
                foreach (var field in fields) update.Parameters.Add(field.Parameter);
                update.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
                update.Parameters.Add("@id", SqlDbType.BigInt).Value = procurementId.Value;
                pending.Add(update);
            }
            if (procurementId is null)
            {
                // Закупки ещё нет: создаём с переданными полями.
                // responsible/buy_name — NOT NULL без дефолта, как в эталоне (пустые строки).
                var create = new SqlBatchCommand(
                    "INSERT dbo.procurement (position_id,supplier_id,stage,order_ref,invoice_ref,cost_price," +
                    "due_date,replacement,note,direct_to_site,source,paid_date,responsible,buy_name," +
                    "updated_at,updated_by) " +
                    "VALUES (@id,@supplier,@stage,@order,@invoice,@cost,@due,@repl,@note,@direct,@source,@paid," +
                    "@responsible,(SELECT name FROM dbo.positions WHERE id=@id)," +
                    "SYSDATETIME(),@user)");
                create.Parameters.AddWithValue("@id", positionId);
                create.Parameters.AddWithValue("@supplier", supplierId is null ? DBNull.Value : supplierId.Value);
                create.Parameters.AddWithValue("@stage", stage ?? "");
                create.Parameters.AddWithValue("@order", orderRef ?? "");
                create.Parameters.AddWithValue("@invoice", invoiceRef ?? "");
                create.Parameters.Add("@cost", SqlDbType.Float).Value =
                    clearCostPrice || costPrice is null ? DBNull.Value : (object)(double)costPrice.Value;
                create.Parameters.Add("@due", SqlDbType.Date).Value =
                    clearDueDate || dueDate is null ? DBNull.Value : dueDate.Value.Date;
                create.Parameters.AddWithValue("@repl", replacement ?? "");
                create.Parameters.AddWithValue("@note", note ?? "");
                create.Parameters.AddWithValue("@responsible", responsible ?? "");
                create.Parameters.AddWithValue("@direct", directToSite is true ? 1 : 0);
                create.Parameters.AddWithValue("@source", explicitSource ?? (
                    stage is "shop_queued" or "shop_work" ||
                    supplier is not null && supplier.Trim().ToLowerInvariant().StartsWith("цех") ? "shop" : "buy"));
                create.Parameters.Add("@paid", SqlDbType.Date).Value =
                    clearPaidDate || paidDate is null ? DBNull.Value : paidDate.Value.Date;
                create.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
                pending.Add(create);
                changes.Add("создана запись закупки");
                if (supplier is not null && supplier.Trim().Length > 0)
                    changes.Add($"поставщик → {supplier.Trim()}");
                if (stage is not null && stage.Length > 0) changes.Add($"stage → {stage}");
            }
            if (changes.Count == 0) continue;
            changedAny = true;
            {
                var log = new SqlBatchCommand(
                    "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details) " +
                    "VALUES (@ts,@user,N'procurement',@id,N'update',@details)");
                log.Parameters.AddWithValue("@ts", DateTime.Now);
                log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
                log.Parameters.AddWithValue("@id", positionId);
                var positionName = targets[positionId].Name;
                var shortName = positionName[..Math.Min(60, positionName.Length)];
                log.Parameters.AddWithValue("@details", $"{shortName}: {string.Join("; ", changes)}");
                pending.Add(log);
            }
            if (pending.Count >= 128) FlushWrites();
        }
        FlushWrites();
        var updated = changedAny ? SqlServerDatabase.BumpPositionRevision(conn, tx) : rev;
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, updated, documentBefore);
        if (expectedComponentFact is not null &&
            !expectedComponentFact.Matches(receipt.CommittedDocumentBaseline))
            return SqlServerDatabase.SaveResult.Fail("Не подтверждён факт по счёту комплектующей. Изменения отменены.", rev);
        tx.Commit();
        revisionTrace?.CommitConfirmed();
        return receipt;
    }

    internal static CellWriteBaseline.ProcurementFactReceipt? ExpectedExistingComponentFact(CellWriteBaseline? before,
        long position, long procurement, double? requested)
    {
        if (before is null || !before.Snapshot.IsSqlReadback ||
            !before.CanCompareProcurementInline(position, "cost_price") ||
            before.Snapshot.Rows("contract")[0] is not { } owner ||
            owner.GetValueOrDefault("kind") is not "kp" ||
            owner.GetValueOrDefault("base_contract_id") is not null ||
            owner.GetValueOrDefault("agreement_id") is not null ||
            owner.GetValueOrDefault("company_id") is not null)
            return null;

        var positions = before.Snapshot.Rows("positions");
        var child = positions.FirstOrDefault(row => ComponentFactId(row, "id") == position);
        if (child is null || child.GetValueOrDefault("stage_src") is not null ||
            ComponentFactId(child, "parent_id") is not long parent || parent == position ||
            ComponentFactId(child, "system_id") is not long system ||
            !positions.Any(row => ComponentFactId(row, "id") == parent &&
                ComponentFactId(row, "system_id") == system &&
                row.GetValueOrDefault("parent_id") is null && row.GetValueOrDefault("stage_src") is null))
            return null;
        var row = ExistingComponentFactRow(before, position, procurement);
        if (row is null || !row.TryGetValue("cost_price", out var raw) || raw is not (null or double))
            return null;

        // Preserve the existing DML's numerical no-op, including the native
        // representation of a stored zero rather than writing it again.
        var expected = (double?)raw == requested ? raw : requested;
        return new(before, row, SqlWriteValue.From(expected));
    }

    private static Dictionary<string, object?>? ExistingComponentFactRow(CellWriteBaseline snapshot,
        long position, long procurement) =>
        snapshot.Snapshot.Rows("procurement").FirstOrDefault(row =>
            ComponentFactId(row, "id") == procurement && ComponentFactId(row, "position_id") == position);

    private static long? ComponentFactId(Dictionary<string, object?> row, string key) =>
        row.GetValueOrDefault(key) is (byte or short or int or long) and { } value && SqlInteger.RequireInt64(value) is > 0 and var id
            ? id : null;

    /// <summary>Движение по строке: пришло на склад / выдано / возвраты (procurement.add_movement).</summary>
    [Obsolete("Use AddMovements for receipts/returns or IssueViaListBatch for outgoing issues.")]
    public static SqlServerDatabase.SaveResult AddMovement(string connectionString, long positionId,
        string kind, decimal qty, DateTime? when, string doc, string note, string expectedRevision) =>
        SqlServerDatabase.SaveResult.Fail(
            "Старый метод движения отключён. Используйте пакетное движение или ведомость выдачи.", expectedRevision);


    /// <summary>Movement history for one position. Read-only, contract-scoped.</summary>
    public sealed record MovementHistoryRow(
        long Id, long PositionId, string Kind, string KindLabel, decimal Qty,
        DateTime? Date, string Document, string Note, string User, long? ShipmentId);

    public static string MovementKindLabel(string kind) => kind switch
    {
        "in" => "Пришло на склад",
        "out" => "Выдано на объект",
        "back" => "Возврат с объекта",
        "back_supplier" => "Возврат поставщику",
        _ => kind,
    };

    /// <summary>Reader mapping independent of SQL Server (offline regression fixtures).</summary>
    public static MovementHistoryRow MapMovement(IDataRecord r)
    {
        string ReadText(int i) => r.IsDBNull(i) ? "" : Convert.ToString(
            r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        var kind = ReadText(2);
        return new MovementHistoryRow(
            SqlInteger.ReadInt64(r, 0),
            SqlInteger.ReadInt64(r, 1),
            kind, MovementKindLabel(kind),
            Money.FromDouble(Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture)),
            r.IsDBNull(4) ? null : Convert.ToDateTime(r.GetValue(4), CultureInfo.InvariantCulture),
            ReadText(5), ReadText(6), ReadText(7),
            r.IsDBNull(8) ? null : SqlInteger.ReadInt64(r, 8));
    }

    public static IReadOnlyList<MovementHistoryRow> MovementsForPosition(
        string connectionString, int contractId, long positionId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return MovementsForPosition(conn, contractId, positionId);
    }

    public static IReadOnlyList<MovementHistoryRow> MovementsForPosition(
        SqlConnection conn, int contractId, long positionId, CancellationToken token = default,
        SqlTransaction? tx = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(MovementHistoryQuery, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@pos0", SqlDbType.BigInt).Value = positionId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadMovementHistory(reader, token);
    }

    private const string MovementHistoryQuery =
        "SELECT m.id,m.position_id,m.kind,m.qty,m.[date],ISNULL(m.doc,N'')," +
        "ISNULL(m.note,N''),ISNULL(m.[user],N''),m.shipment_id " +
        "FROM dbo.movements m " +
        "JOIN dbo.positions p ON p.id=m.position_id " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE sy.contract_id=@id AND m.position_id=@pos0 " +
        "ORDER BY m.[date] DESC,m.id DESC";

    private static IReadOnlyList<MovementHistoryRow> ReadMovementHistory(IDataReader reader, CancellationToken token)
    {
        var movements = new List<MovementHistoryRow>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            movements.Add(MapMovement(reader));
        }
        token.ThrowIfCancellationRequested();
        return movements;
    }

    internal static Task<(IReadOnlyList<MovementHistoryRow> Rows, SqlWriteFeedCursor Cursor)> ReadMovementHistoryOwnedSchema32Async(
        string cs, string nonce, int contractId, BuyRow displayed, SqlWriteFeedCursor cursor,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        if (contractId <= 0 || displayed.PositionId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var snapshotCursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, cursor);
            using var cmd = new SqlCommand(BuyRowsQuery(1) + ";\nIF @@ROWCOUNT = 1 " + MovementHistoryQuery, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            cmd.Parameters.Add("@pos0", SqlDbType.BigInt).Value = displayed.PositionId;
            using var registration = SqlReadCancellation.Register(cmd, ct);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, ct);
            var rows = ReadBuyRows(reader, DateTime.Today, ct);
            ct.ThrowIfCancellationRequested();
            if (rows.Count != 1 || rows[0].Structure != displayed.Structure ||
                rows[0].Name != displayed.Name || rows[0].Unit != displayed.Unit ||
                rows[0].Qty != displayed.Qty || rows[0].Received != displayed.Received ||
                rows[0].Issued != displayed.Issued || rows[0].LastIssueDate != displayed.LastIssueDate)
                throw new SqlWriteDependencyException("Позиция или остатки изменились. Обновите закупки.");
            if (!reader.NextResult())
                throw new InvalidDataException("Не получена история движений.");
            var movements = ReadMovementHistory(reader, ct);
            if (reader.NextResult())
                throw new InvalidDataException("Неоднозначная история движений.");
            ct.ThrowIfCancellationRequested();
            return (Rows: movements, Cursor: snapshotCursor);
        }, token);
    }

    /// <summary>Python proc_view.py:delete_movement never deletes shipment-backed issues.</summary>
    public static string? MovementDeletionError(MovementHistoryRow? movement, long positionId) =>
        IndependentMovementError(movement?.Id, movement?.PositionId, movement?.Kind, movement?.ShipmentId, positionId);

    private static string? IndependentMovementError(long? id, long? actualPositionId, string? kind,
        long? shipmentId, long positionId)
    {
        if (id is null or <= 0 || positionId <= 0 || actualPositionId != positionId)
            return "Движение не найдено в выбранной позиции.";
        if (shipmentId is not null)
            return "Эта выдача сделана по ведомости. Отмените её на вкладке «Выдача».";
        return kind is "in" or "out" or "back" or "back_supplier"
            ? null : "Неизвестный вид движения. Изменение запрещено.";
    }

    /// <summary>
    /// Delete a single independent movement using optimistic revision and row lock.
    /// Shipment-linked movements must be reversed through the shipment editor.
    /// </summary>
    public static SqlServerDatabase.SaveResult DeleteMovement(
        string connectionString, int contractId, long positionId,
        long movementId, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        RequirePilotWrite(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail(
            "Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? documentBefore;
        try { documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }

        var problem = ApplyIndependentMovementDeletion(conn, tx, contractId, positionId, movementId,
            out var movement, out var ledger);
        if (problem is not null) return SqlServerDatabase.SaveResult.Fail(problem, rev);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, updated, documentBefore);
        VerifyIndependentMovementDeletion(conn, tx, contractId, positionId, movementId, movement!);
        VerifyIndependentMovementLedger(conn, tx, positionId, movementId, ledger, editedQuantityBits: null);
        tx.Commit();
        return receipt;
    }

    private static string? ApplyIndependentMovementDeletion(SqlConnection conn, SqlTransaction tx,
        int contractId, long positionId, long movementId, out MovementMutationOriginal? movement,
        out IndependentMovementLedger? ledger, Action<long>? captureAudit = null)
    {
        ledger = null;
        movement = ReadMovementMutationOriginal(conn, tx, contractId, positionId, movementId, true, out var indexName);
        var blocker = IndependentMovementError(movement?.Id, movement?.PositionId, movement?.Kind,
            movement?.ShipmentId, positionId);
        if (blocker is not null) return blocker;
        if (movement is null) throw new InvalidDataException("Missing movement original.");
        ledger = CaptureIndependentMovementLedger(conn, tx, movement, indexName);
        var name = movement.PositionName ?? "";

        using (var delete = new SqlCommand(
            "DELETE FROM dbo.movements WHERE id=@mid AND position_id=@position " +
            "AND shipment_id IS NULL", conn, tx))
        {
            delete.Parameters.Add("@mid", SqlDbType.BigInt).Value = movementId;
            delete.Parameters.Add("@position", SqlDbType.BigInt).Value = positionId;
            if (SqlDmlCount.Execute(delete) != 1)
                return "Движение изменилось или удалено. Обновите закупки.";
        }
        using (var log = new SqlCommand(
            (captureAudit is null ? "" : "DECLARE @audit TABLE(id bigint NOT NULL,ts varbinary(32) NULL,object_id bigint NULL); ") +
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            (captureAudit is null ? "" : "OUTPUT INSERTED.id,CONVERT(varbinary(32),INSERTED.ts),INSERTED.object_id INTO @audit(id,ts,object_id) ") +
            "VALUES (@ts,@user,N'movement',@id,N'delete',@details,@contract)" +
            (captureAudit is null ? "" : """
            ; SELECT a.id FROM @audit a JOIN dbo.change_log l ON l.id=a.id
            WHERE NOT EXISTS(
                SELECT CONVERT(varbinary(32),l.ts),l.object_id,l.entity_id,l.contract_id,
                    CONVERT(varbinary(max),l.[user]),DATALENGTH(l.[user]),
                    CONVERT(varbinary(max),l.entity),DATALENGTH(l.entity),
                    CONVERT(varbinary(max),l.action),DATALENGTH(l.action),
                    CONVERT(varbinary(max),l.details),DATALENGTH(l.details)
                EXCEPT
                SELECT a.ts,a.object_id,@id,@contract,
                    CONVERT(varbinary(max),@user),DATALENGTH(@user),
                    CONVERT(varbinary(max),N'movement'),DATALENGTH(N'movement'),
                    CONVERT(varbinary(max),N'delete'),DATALENGTH(N'delete'),
                    CONVERT(varbinary(max),@details),DATALENGTH(@details));
            """), conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = movementId;
            log.Parameters.AddWithValue("@details",
                $"{name[..Math.Min(60,name.Length)]}: удалено движение " +
                $"{MovementKindLabel(movement.Kind)} {Money.FromDouble(movement.Quantity):0.######}" +
                (movement.Date is null ? "" : $" ({movement.Date.Value:dd.MM.yyyy})"));
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (captureAudit is null)
            {
                if (SqlDmlCount.Execute(log) != 1)
                    throw new DBConcurrencyException("Не удалось записать аудит удаления движения.");
            }
            else
            {
                using var reader=log.ExecuteReader();
                if(!reader.Read()) throw new DBConcurrencyException("Не подтверждён ID аудита отмены.");
                var id=SqlInteger.ReadInt64(reader,0);
                if(id<=0 || reader.Read() || reader.NextResult()) throw new DBConcurrencyException("Неоднозначный аудит отмены.");
                captureAudit(id);
            }
        }

        return null;
    }

    private static void VerifyIndependentMovementDeletion(SqlConnection conn, SqlTransaction tx,
        int contractId, long positionId, long movementId, MovementMutationOriginal movement)
    {
        // Preserve the original owner and global ID absence after the
        // deletion, audit, revision write and receipt, before COMMIT.
        using (var verify = new SqlCommand("""
            SELECT p.name,p.system_id,c.object_id,
                   p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty)
            FROM dbo.positions p WITH (HOLDLOCK)
            JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=p.system_id
            JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=sy.contract_id
            JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id
            WHERE p.id=@position AND sy.contract_id=@contract
              AND c.locked=0 AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0
              AND NOT EXISTS (SELECT 1 FROM dbo.movements WITH (HOLDLOCK) WHERE id=@mid);
            """, conn, tx))
        {
            verify.Parameters.Add("@mid", SqlDbType.BigInt).Value = movementId;
            verify.Parameters.Add("@position", SqlDbType.BigInt).Value = positionId;
            verify.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var reader = verify.ExecuteReader();
            bool MatchesPositionBasis()
            {
                var basis = ReadIndependentMovementBasis(reader, 3);
                return (basis.ParentId, basis.StageSource, basis.Outside,
                    basis.QuantityBytes is { } bytes ? BitConverter.ToInt64(bytes) : (long?)null) == movement.PositionBasis;
            }
            if (!reader.Read() ||
                !string.Equals(reader.IsDBNull(0) ? null : reader.GetString(0),
                    movement.PositionName, StringComparison.Ordinal) ||
                SqlInteger.ReadInt64(reader, 1) != movement.SystemId ||
                SqlInteger.ReadInt64(reader, 2) != movement.ObjectId || !MatchesPositionBasis() ||
                reader.Read() || reader.NextResult())
                throw new DBConcurrencyException("SQL не подтвердил удаление движения.");
        }
    }

    private static string PositionName(SqlConnection conn, SqlTransaction tx, long positionId)
    {
        using var cmd = new SqlCommand("SELECT name FROM dbo.positions WHERE id=@id", conn, tx);
        cmd.Parameters.AddWithValue("@id", positionId);
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    private static void RequirePilotWrite(string connectionString)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
    }
    /// <summary>Строка контрольной таблицы для импорта (procurement.RowPlan, упрощённо:
    /// колонки распознаются по заголовкам файла).</summary>
    public sealed record PlanRow(string Name, string Unit, string Supplier, string Stage,
        string OrderRef, string InvoiceRef, decimal? CostPrice, DateTime? DueDate,
        string Replacement, string Note);

    /// <summary>
    /// Legacy name+unit importer is intentionally disabled: it could silently
    /// match repeated equipment in different systems and overwrite manual prices.
    /// Use PreviewSheet and ApplySheet with explicit collision resolution instead.
    /// </summary>
    [Obsolete("Unsafe importer disabled; use PreviewSheet/ApplySheet.")]
    public static (int Applied, int Unmatched) ImportPlan(string connectionString, int contractId,
        IReadOnlyList<PlanRow> rows, bool overwrite, string expectedRevision) =>
        throw new NotSupportedException("Старый импорт по имени отключён: используйте безопасный предпросмотр ведомости.");

    /// <summary>Legacy object-only issue API is disabled. Contract-scoped issuance must use
    /// IssueViaListBatch; corrections to a fixed list use the shipment editor.</summary>
    [Obsolete("Use IssueViaListBatch or SqlServerShipments.SetQty.")]
    public static (long ShipmentId, decimal Remaining) IssueViaList(string connectionString,
        long objectId, long positionId, decimal delta, DateTime when, string recipient,
        string expectedRevision) =>
        throw new NotSupportedException("Старый метод выдачи отключён. Используйте ведомость или пакетную выдачу.");

}
