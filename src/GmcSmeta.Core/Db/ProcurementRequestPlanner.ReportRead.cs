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
        internal ExportReportOwner? ExportOwner { get; init; }
        internal IReadOnlyList<NativeReportIssue>? NativeIssues { get; init; }
    }

    internal sealed record ExportReportOwner(int ContractId, long ObjectId, long? CompanyId, ReportKind Kind, DateTime Day);
    internal sealed record NativeReportIssue(long PositionId, long MovementId, SqlWriteValue Quantity, SqlWriteValue Date);

    internal sealed record OwnedRequestOriginals(int ContractId, SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<(long PositionId, SqlProcurementField Field), SqlProcurementFieldOriginal> Originals);

    private const string IssueDatesSelect = "SELECT m.position_id,m.qty,m.[date]";
    private const string IssueDatesFrom =
        " FROM dbo.movements m " +
        "JOIN dbo.positions p ON p.id=m.position_id " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE sy.contract_id=@id AND m.kind=N'out' " +
        "ORDER BY m.position_id,m.[date],m.id";

    public static string ReportQuery(ReportKind kind) =>
        DocumentInfoQuery + ";\n" + SqlServerProcurement.BuyRowsQuery() + (kind switch
        {
            ReportKind.Supplier => ";\n" + RequestNumberQuery,
            ReportKind.Shop => "",
            ReportKind.Control => ";\n" + IssueDatesSelect + IssueDatesFrom,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });

    // Existing report result sets; raw scalars and physical identities ride
    // in the same data command for staged scoped exports.
    private static string OwnedExportQuery(ReportKind kind, bool readSupplierNumber = true) =>
        DocumentInfoSelect + ",c.object_id,c.company_id" + DocumentInfoFrom + ";\n" +
        SqlServerProcurement.BuyRowsQuery(0, includeProcurementIdentity: true, includeRequestEvidence: true) +
        (kind switch
        {
            ReportKind.Control => ";\n" + IssueDatesSelect + ",m.id" + IssueDatesFrom,
            ReportKind.Supplier when readSupplierNumber => ";\n" + RequestNumberQuery,
            _ => ""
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
        var query = OwnedExportQuery(kind);
        var report = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var snapshot = ReadReportProjection(conn, tx, contractId, kind, query, day, ct, "", captureExport: true) with
            { ReadCursor = cursor, ReadKinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct) };
            // File publication and the optional write keep separate evidence.
            // Preserve the existing supplier mark basis unchanged.
            return !captureRequestOriginals ? snapshot :
                snapshot with { RequestBasis = CaptureRequestBasis(conn, tx, contractId, cursor, snapshot, ct) };
        }, token);
        if (DateTime.Today != day)
            throw new InvalidOperationException("Дата изменилась во время подготовки отчёта. Повторите выгрузку.");
        return report;
    }

    internal static SqlWriteFeedCursor? CompleteReportFloor(SqlWriteFeedCursor? observed, SqlWriteFeedCursor? owner)
    {
        if (observed is not { IsPartial: false } || owner is not { IsPartial: false }) return null;
        if (owner.IsCompletedContinuationOf(observed)) return owner;
        return observed.IsCompletedContinuationOf(owner) ? observed : null;
    }

    internal static void RequireShownReportRows(ReportSnapshot report, long objectId,
        IReadOnlyList<SqlServerProcurement.BuyRow> shown, IReadOnlySet<long>? selected)
    {
        if (report.ExportOwner is not { } owner || owner.ObjectId != objectId ||
            !SameExportRows(owner.Kind, shown, report.Rows, selected, requireNative: false))
            throw new SqlWriteDependencyException("Данные показанных закупок изменились. Обновите таблицу.");
    }

    // The branch with no relevant feed changes keeps its old cheap path.
    // When changes exist, repeat only the old report data batch, inside the
    // same final Snapshot as the existing bounded history and manifest proof.
    internal static Task<SqlWriteFeedCursor> VerifyOwnedReportAsync(string connectionString, string nonce,
        ReportSnapshot? report, IReadOnlySet<long>? selected, CancellationToken token = default)
    {
        if (report?.ExportOwner is not { } owner || owner.Day != DateTime.Today ||
            owner.Kind is not (ReportKind.Control or ReportKind.Shop) ||
            owner.Kind == ReportKind.Shop && selected is null)
            throw new SqlWriteDependencyException("Нет полного снимка отчёта закупок.");
        return SqlKpExportProjection.VerifyAsync(connectionString, nonce, report.ReadCursor, report.ReadKinds,
            (conn, tx, ct) => ReadReportProjection(conn, tx, owner.ContractId, owner.Kind,
                OwnedExportQuery(owner.Kind), owner.Day, ct, "", captureExport: true),
            fresh => SameExportProjection(report, fresh, selected), token);
    }

    internal static bool SameExportProjection(ReportSnapshot expected, ReportSnapshot fresh, IReadOnlySet<long>? selected)
    {
        if (expected.ExportOwner is not { } owner || owner != fresh.ExportOwner ||
            expected.Document != fresh.Document ||
            !SameExportRows(owner.Kind, expected.Rows, fresh.Rows, selected, requireNative: true)) return false;
        if (owner.Kind == ReportKind.Shop) return true;
        if (owner.Kind != ReportKind.Control || expected.NativeIssues is null || fresh.NativeIssues is null) return false;
        var ids = expected.Rows.Where(row => !row.Work).Select(row => row.PositionId).ToHashSet();
        return expected.NativeIssues.Where(issue => ids.Contains(issue.PositionId))
            .SequenceEqual(fresh.NativeIssues.Where(issue => ids.Contains(issue.PositionId)));
    }

    private static bool SameExportRows(ReportKind kind, IReadOnlyList<SqlServerProcurement.BuyRow> expected,
        IReadOnlyList<SqlServerProcurement.BuyRow> fresh, IReadOnlySet<long>? selected, bool requireNative)
    {
        IEnumerable<SqlServerProcurement.BuyRow> Project(IReadOnlyList<SqlServerProcurement.BuyRow> rows) =>
            kind == ReportKind.Shop ? SelectShopRows(rows, selected!) : rows.Where(row => !row.Work);
        if (kind == ReportKind.Shop && selected is null || kind is not (ReportKind.Control or ReportKind.Shop)) return false;
        using var left = Project(expected).GetEnumerator();
        using var right = Project(fresh).GetEnumerator();
        while (left.MoveNext())
        {
            if (!right.MoveNext()) return false;
            var a = left.Current;
            var b = right.Current;
            if (a.Structure != b.Structure || a.ProcurementId != b.ProcurementId || a.SystemName != b.SystemName ||
                a.Name != b.Name || a.Unit != b.Unit || a.Qty != b.Qty ||
                a.Replacement != b.Replacement || a.Note != b.Note) return false;
            // SqlWriteValue's exact equality checks provider type and FLOAT bits.
            if (requireNative && (a.RequestValues is null || b.RequestValues is null ||
                !a.RequestValues.Qty.Equals(b.RequestValues.Qty))) return false;
            if (kind == ReportKind.Shop) continue; // existing selector already proved which shop rows print
            if (a.OutOfKp != b.OutOfKp || a.Supplier != b.Supplier || a.Status != b.Status ||
                a.StatusLabel != b.StatusLabel || a.StatusBg != b.StatusBg || a.OrderRef != b.OrderRef ||
                a.InvoiceRef != b.InvoiceRef || a.DueDate != b.DueDate || a.Received != b.Received || a.Issued != b.Issued)
                return false;
            if (requireNative && (a.RequestValues!.SupplierId != b.RequestValues!.SupplierId ||
                !a.RequestValues.Received.Equals(b.RequestValues.Received) || !a.RequestValues.Issued.Equals(b.RequestValues.Issued)))
                return false;
        }
        return !right.MoveNext();
    }

    internal sealed record SupplierWorkbookOptions(string Supplier, bool OnlyNew, bool Merge, bool WithPrices,
        bool UseSuggestedNumber);

    internal static bool SupplierWorkbookOwnerCurrent(ReportSnapshot report, long objectId, SqlWriteFeedCursor? floor) =>
        report.ExportOwner is { Kind: ReportKind.Supplier } owner && owner.ObjectId == objectId &&
        owner.Day == DateTime.Today && report.ReadKinds is not null &&
        report.ReadCursor?.IsCompletedContinuationOf(floor) == true;

    internal static Task<SqlWriteFeedCursor> VerifyOwnedSupplierWorkbookAsync(string connection, string nonce,
        ReportSnapshot report, SupplierWorkbookOptions options, CancellationToken token)
    {
        if (report.ExportOwner is not { Kind: ReportKind.Supplier } owner || owner.Day != DateTime.Today ||
            string.IsNullOrWhiteSpace(options.Supplier))
            throw new SqlWriteDependencyException("Нет полного снимка заявки поставщику.");
        // A manually entered number does not depend on the global suggestion.
        // Do not read that result for an explicit value, nor reserve a number here.
        return SqlKpExportProjection.VerifyAsync(connection, nonce, report.ReadCursor, report.ReadKinds,
            (conn, tx, ct) => ReadReportProjection(conn, tx, owner.ContractId, ReportKind.Supplier,
                OwnedExportQuery(ReportKind.Supplier, options.UseSuggestedNumber), owner.Day, ct, "",
                captureExport: true, readSupplierNumber: options.UseSuggestedNumber),
            fresh => SameSupplierWorkbookInputs(report, fresh, options, token), token);
    }

    internal static bool SameSupplierWorkbookInputs(ReportSnapshot expected, ReportSnapshot fresh,
        SupplierWorkbookOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected.ExportOwner is not { Kind: ReportKind.Supplier } owner || owner != fresh.ExportOwner ||
            expected.Document != fresh.Document || options.UseSuggestedNumber && expected.Number != fresh.Number) return false;

        var original = CreateRows(expected.Rows, expected.Children, options.Supplier, options.OnlyNew, options.Merge);
        var current = CreateRows(fresh.Rows, fresh.Children, options.Supplier, options.OnlyNew, options.Merge);
        if (original.Count == 0 || current.Count != original.Count) return false;
        var ids = new HashSet<long>();
        for (var i = 0; i < original.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var a = original[i];
            var b = current[i];
            if (a.Name != b.Name || a.Unit != b.Unit || a.Quantity != b.Quantity || a.Note != b.Note ||
                options.WithPrices && a.UnitPrice != b.UnitPrice ||
                !a.PositionIds.SequenceEqual(b.PositionIds) || !a.Systems.SequenceEqual(b.Systems, StringComparer.Ordinal) ||
                a.PositionIds.Any(id => !ids.Add(id))) return false;
        }

        // The editable paper copy is frozen separately by the dialog. Even
        // identical merged numbers cannot disguise replacement native rows.
        using var left = expected.Rows.Where(row => ids.Contains(row.PositionId)).GetEnumerator();
        using var right = fresh.Rows.Where(row => ids.Contains(row.PositionId)).GetEnumerator();
        while (left.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            if (!right.MoveNext()) return false;
            var a = left.Current;
            var b = right.Current;
            if (a.Structure != b.Structure || a.ProcurementId != b.ProcurementId || a.Name != b.Name ||
                a.Unit != b.Unit || a.Note != b.Note || a.SystemName != b.SystemName ||
                a.RequestValues is not { } native || b.RequestValues is not { } other ||
                native.SupplierId != other.SupplierId || !native.Qty.Equals(other.Qty) ||
                options.WithPrices && !native.Cost.Equals(other.Cost) ||
                options.OnlyNew && (!native.Received.Equals(other.Received) || !native.Issued.Equals(other.Issued))) return false;
        }
        return !right.MoveNext();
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
        int contractId, ReportKind kind, string query, DateTime day, CancellationToken token, string revision,
        bool captureExport = false, bool readSupplierNumber = true)
    {
        DocumentInfo document;
        ExportReportOwner? owner = null;
        var nativeIssues = captureExport && kind == ReportKind.Control ? new List<NativeReportIssue>() : null;
        IReadOnlyList<SqlServerProcurement.BuyRow> rows;
        var number = "";
        IReadOnlyDictionary<long, string> issues = new Dictionary<long, string>();
        using (var cmd = new SqlCommand(query, conn, transaction))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            document = ReadDocumentInfo(reader);
            if (captureExport)
                owner = new(contractId, SqlInteger.ReadInt64(reader, 5),
                    reader.IsDBNull(6) ? null : SqlInteger.ReadInt64(reader, 6), kind, day);
            if (reader.Read()) throw new InvalidOperationException("Получено несколько карточек договора.");
            NextResult(reader, token);
            rows = SqlServerProcurement.ReadBuyRows(reader, day, token);
            if (kind == ReportKind.Supplier && readSupplierNumber)
            {
                NextResult(reader, token);
                number = ReadNextNumber(reader, token);
            }
            else if (kind == ReportKind.Control)
            {
                NextResult(reader, token);
                issues = ReadIssueDates(reader, token, nativeIssues);
            }
            // Finish the exact report batch before accepting the projection.
            // A late provider error or unexpected result must not become a file/marking baseline.
            token.ThrowIfCancellationRequested();
            if (reader.NextResult()) throw new InvalidOperationException("Получены лишние данные отчёта закупок.");
        }

        token.ThrowIfCancellationRequested();
        return new ReportSnapshot(document, rows,
            kind == ReportKind.Supplier ? ChildPositionIds(rows) : new HashSet<long>(),
            number, issues, revision) { ExportOwner = owner, NativeIssues = nativeIssues };
    }

    private static void NextResult(IDataReader reader, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!reader.NextResult())
            throw new InvalidOperationException("Не получен полный пакет данных закупок.");
    }

    public static IReadOnlyDictionary<long, string> ReadIssueDates(IDataReader reader, CancellationToken token = default) =>
        ReadIssueDates(reader, token, null);

    private static IReadOnlyDictionary<long, string> ReadIssueDates(IDataReader reader, CancellationToken token,
        List<NativeReportIssue>? nativeIssues)
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var issues = new Dictionary<long, StringBuilder>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            var rawQty = reader.GetValue(1);
            var qty = Convert.ToDecimal(rawQty, CultureInfo.InvariantCulture);
            nativeIssues?.Add(new(id, SqlInteger.ReadInt64(reader, 3), SqlWriteValue.From(rawQty),
                SqlWriteValue.From(reader.IsDBNull(2) ? null : reader.GetValue(2))));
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
