using System.Data;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class ProcurementRequestPlanner
{
    public enum ReportKind { Supplier, Shop, Control }

    public sealed record ReportSnapshot(DocumentInfo Document,
        IReadOnlyList<SqlServerProcurement.BuyRow> Rows,
        IReadOnlySet<long> Children, string Number,
        IReadOnlyDictionary<long, string> IssueDates, string Revision)
    {
        internal OwnedRequestOriginals? RequestBasis { get; init; }
        internal SqlWriteFeedCursor? ReadCursor { get; init; }
        internal IReadOnlySet<string>? ReadKinds { get; init; }
    }

    internal sealed record OwnedRequestOriginals(int ContractId, SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<(long PositionId, SqlProcurementField Field), SqlProcurementFieldOriginal> Originals);

    private const string IssueDatesQuery =
        "SELECT m.position_id,m.qty,m.[date] FROM dbo.movements m " +
        "JOIN dbo.positions p ON p.id=m.position_id " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE sy.contract_id=@id AND m.kind=N'out' " +
        "ORDER BY m.position_id,m.[date],m.id";

    public static string ReportQuery(ReportKind kind) =>
        DocumentInfoQuery + ";\n" + SqlServerProcurement.BuyRowsQuery() + (kind switch
        {
            ReportKind.Supplier => ";\n" + RequestNumberQuery,
            ReportKind.Shop => "",
            ReportKind.Control => ";\n" + IssueDatesQuery,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });

    public static IReadOnlySet<long> ChildPositionIds(IEnumerable<SqlServerProcurement.BuyRow> rows) =>
        rows.Where(row => row.ParentPositionId.HasValue).Select(row => row.PositionId).ToHashSet();

    /// <summary>One guarded connection, one report data batch, revision fence
    /// on both sides. No write or reservation of the suggested request number.</summary>
    public static ReportSnapshot ReadReport(string connectionString, int contractId,
        ReportKind kind, string? expectedRevision = null, CancellationToken token = default,
        CellWriteBaseline? documentBaseline = null)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        token.ThrowIfCancellationRequested();
        var query = ReportQuery(kind);
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => token.CanBeCanceled
            ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Revision(conn);
        var revision = Revision();
        if (string.IsNullOrWhiteSpace(revision) ||
            (documentBaseline is not null && documentBaseline.ContractId != contractId))
            throw new InvalidOperationException("Закупки изменились. Обновите таблицу.");
        if (expectedRevision is not null && revision != expectedRevision)
        {
            // Report read is not a write authorization: accept a foreign
            // revision only when the original document is still identical.
            var current = documentBaseline is null ? null :
                SqlServerDatabase.ReadCellWriteBaseline(conn, null, contractId, token);
            if (documentBaseline?.MatchesDocument(current) != true || Revision() != revision)
                throw new InvalidOperationException("Данные этой сметы изменились. Обновите закупки.");
        }

        var day = DateTime.Today;
        var report = ReadReportProjection(conn, null, contractId, kind, query, day, token, revision);
        token.ThrowIfCancellationRequested();
        if (Revision() != revision || DateTime.Today != day)
            throw new InvalidOperationException("Данные изменились во время подготовки отчёта. Повторите выгрузку.");
        token.ThrowIfCancellationRequested();
        return report;
    }

    // Reports are read-only, including the supplier Excel preview.
    // Its separate order-status mutation uses the original native proof.
    // Empty Revision never authorizes legacy DML.
    internal static ReportSnapshot ReadOwnedReportOnWorker(string connectionString, string nonce,
        int contractId, ReportKind kind, SqlWriteFeedCursor displayed, CancellationToken token = default,
        bool captureRequestOriginals = false)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (kind is not (ReportKind.Control or ReportKind.Shop or ReportKind.Supplier) || displayed.IsPartial)
            throw new ArgumentException("A read-only report and complete displayed cursor are required.");
        if (captureRequestOriginals && kind != ReportKind.Supplier)
            throw new ArgumentException("Only a supplier request has markable originals.");
        token.ThrowIfCancellationRequested();
        var day = DateTime.Today;
        var query = kind == ReportKind.Supplier
            ? DocumentInfoQuery + ";\n" + SqlServerProcurement.BuyRowsQuery(0,
                includeProcurementIdentity:true,includeRequestEvidence:true) + ";\n" + RequestNumberQuery
            : ReportQuery(kind);
        var report = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var snapshot = ReadReportProjection(conn, tx, contractId, kind, query, day, ct, "");
            // Only the two reports that use deferred file publication need
            // this witness; the supplier request keeps its original path.
            if (kind is ReportKind.Control or ReportKind.Shop)
                return snapshot with { ReadCursor = cursor,
                    ReadKinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct) };
            return !captureRequestOriginals ? snapshot :
                snapshot with { RequestBasis = CaptureRequestBasis(conn, tx, contractId, cursor, snapshot, ct) };
        }, token);
        if (DateTime.Today != day)
            throw new InvalidOperationException("Дата изменилась во время подготовки отчёта. Повторите выгрузку.");
        return report;
    }

    // Rendering may outlive the paused UI poll. Use the actual report
    // Snapshot cursor and manifest, not the older displayed owner cursor.
    internal static async Task RequireOwnedReportCurrentAsync(string connectionString, string nonce,
        SqlWriteFeedCursor? cursor, IReadOnlySet<string>? kinds, CancellationToken token = default)
    {
        if (cursor is not { IsPartial: false } || kinds is null)
            throw new SqlWriteDependencyException("Нет полного снимка отчёта закупок.");
        var checkpoint = await SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
            SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                probeCursor: cursor, probeKinds: kinds), token).ConfigureAwait(false);
        if (!checkpoint.Unchanged || checkpoint.HistoryLost)
            throw new SqlWriteDependencyException("Данные закупок изменились. Обновите закупки и повторите выгрузку.");
    }

    // Materials has no procurement editor originals. Capture only the two
    // relevant fields before showing the Excel dialog, in the same Snapshot.
    // Large/unsupported groups remain printable without a markable baseline.
    private static OwnedRequestOriginals CaptureRequestBasis(SqlConnection conn, SqlTransaction tx,
        int contractId, SqlWriteFeedCursor cursor, ReportSnapshot report, CancellationToken token)
    {
        const SqlPositionFeedFields fields = SqlPositionFeedFields.OrderRef | SqlPositionFeedFields.Supplier;
        var originals = ImmutableDictionary.CreateBuilder<(long, SqlProcurementField), SqlProcurementFieldOriginal>();
        if (report.Rows.Count <= SqlFeedSnapshot.MaxLargeRows &&
            SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, token))
        {
            var ids = RequestCandidateIds(report);
            var budget = new SqlFeedProjectionBudget();
            foreach (var batch in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                foreach (var original in SqlProcurementFeedProjection.CaptureEligibleOwned(
                    conn, tx, contractId, batch, token, budget, fields))
                    if (original.ContractId != contractId || original.ProtocolEpoch != cursor.ProtocolEpoch ||
                        !originals.TryAdd((original.PositionId, original.Field), original))
                        throw new SqlWriteDependencyException("Некорректные исходные данные заявки.");
        }
        token.ThrowIfCancellationRequested();
        return new(contractId, cursor, originals.ToImmutable());
    }

    internal static long[] RequestCandidateIds(ReportSnapshot report)
    {
        // Count every row that the existing planner can select, even if a
        // later identity check refuses that row. Never shrink an oversized group.
        var candidates = report.Rows.Where(r => !r.Work && !r.OutOfKp &&
            !report.Children.Contains(r.PositionId) && !string.IsNullOrWhiteSpace(r.Supplier));
        return candidates.GroupBy(r => r.Supplier!, StringComparer.Ordinal).SelectMany(group =>
            group.Count() <= SqlProcurementFieldCommand.MaxOwnedPositions ? group :
                group.Count(r => r.Status == "none") <= SqlProcurementFieldCommand.MaxOwnedPositions
                    ? group.Where(r => r.Status == "none") : Enumerable.Empty<SqlServerProcurement.BuyRow>())
            .Where(r => r.PositionId > 0 && r.ProcurementId is > 0 && r.Qty > 0)
            .Select(r => r.PositionId).Distinct().ToArray();
    }

    private static ReportSnapshot ReadReportProjection(SqlConnection conn, SqlTransaction? transaction,
        int contractId, ReportKind kind, string query, DateTime day, CancellationToken token, string revision)
    {
        DocumentInfo document;
        IReadOnlyList<SqlServerProcurement.BuyRow> rows;
        var number = "";
        IReadOnlyDictionary<long, string> issues = new Dictionary<long, string>();
        using (var cmd = new SqlCommand(query, conn, transaction))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            document = ReadDocumentInfo(reader);
            if (reader.Read()) throw new InvalidOperationException("Получено несколько карточек договора.");
            NextResult(reader, token);
            rows = SqlServerProcurement.ReadBuyRows(reader, day, token);
            if (kind == ReportKind.Supplier)
            {
                NextResult(reader, token);
                number = ReadNextNumber(reader, token);
            }
            else if (kind == ReportKind.Control)
            {
                NextResult(reader, token);
                issues = ReadIssueDates(reader, token);
            }
            // Finish the exact report batch before accepting the projection.
            // A late provider error or unexpected result must not become a file/marking baseline.
            token.ThrowIfCancellationRequested();
            if (reader.NextResult()) throw new InvalidOperationException("Получены лишние данные отчёта закупок.");
        }

        token.ThrowIfCancellationRequested();
        return new ReportSnapshot(document, rows,
            kind == ReportKind.Supplier ? ChildPositionIds(rows) : new HashSet<long>(),
            number, issues, revision);
    }

    private static void NextResult(IDataReader reader, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!reader.NextResult())
            throw new InvalidOperationException("Не получен полный пакет данных закупок.");
    }

    public static IReadOnlyDictionary<long, string> ReadIssueDates(IDataReader reader, CancellationToken token = default)
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var issues = new Dictionary<long, StringBuilder>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            var qty = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            if (!issues.TryGetValue(id, out var parts))
                issues[id] = parts = new StringBuilder();
            else
                parts.Append(", ");
            parts.Append(ru, $"{qty:0.######} (");
            if (reader.IsDBNull(2))
                parts.Append("б/д");
            else
                parts.Append(ru, $"{reader.GetDateTime(2):dd.MM.yy}");
            parts.Append(')');
        }
        token.ThrowIfCancellationRequested();
        var result = new Dictionary<long, string>(issues.Count);
        foreach (var (id, parts) in issues)
        {
            token.ThrowIfCancellationRequested();
            result.Add(id, parts.ToString());
        }
        return result;
    }
}
