using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelExistingUpdate
{
    private const int ScopedPreviewLimit = 20_000;

    internal sealed record ScopedSpecificationPreview(IReadOnlyList<ExcelExistingDifference> Differences,
        string Summary, SqlWriteFeedCursor Cursor);

    internal static bool SupportsScopedSpecificationPreview(SqlSectionIdentity owner) =>
        owner is { Schema32Fixture: true, ContractId: > 0 and <= int.MaxValue, ObjectId: > 0, Kind: "kp",
            Locked: false, StageOf: null, AgreementId: null, BaseContractId: null };

    internal static string ScopedSpecificationRevision(SqlWriteFeedCursor cursor) =>
        "s01-preview:" + cursor.ProtocolEpoch.ToString("N") + "/" + cursor.Version.ToString(CultureInfo.InvariantCulture);

    internal static Task<ScopedSpecificationPreview> CompareOwnedSpecificationAsync(string connection, string nonce,
        SqlWriteFeedCursor displayed, SqlSectionIdentity expected, string file, string fingerprint,
        ExcelImportBlock block, CancellationToken token)
    {
        if (!SupportsScopedSpecificationPreview(expected) || expected.ProtocolEpoch != displayed.ProtocolEpoch ||
            displayed.IsPartial)
            throw new SqlWriteDependencyException("Для сравнения нужен подтверждённый снимок обычного КП без связей.");

        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            if (block.PositionCount is < 1 or > ScopedPreviewLimit)
                throw new SqlWriteDependencyException("Выберите непустой блок Excel до 20 000 строк.");
            // Keep the parsed workbook's physical version until comparison ends.
            using var workbook = System.IO.File.Open(file, System.IO.FileMode.Open,
                System.IO.FileAccess.Read, System.IO.FileShare.Read);
            if (!string.Equals(FileFingerprint(workbook, ct), fingerprint, StringComparison.OrdinalIgnoreCase))
                throw new SqlWriteDependencyException("Файл Excel изменился. Выберите его заново.");

            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var actual = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, expected.ContractId, ct);
            if (actual != expected)
                throw new SqlWriteDependencyException("Изменились реквизиты или принадлежность КП. Обновите КП.");
            GuardScopedSpecificationPreview(conn, tx, expected.ContractId, ct);
            var origin = ReadPreviewInTransaction(conn, tx, expected.ContractId, captureBaseline: false, token: ct);
            if (origin.ObjectId != expected.ObjectId || origin.Protected || origin.AreaMode.Length != 0)
                throw new SqlWriteDependencyException("Сравнение доступно для обычного КП без этапов и свёртки м².");

            // This identifier is deliberately only for the detached matcher.
            // No update plan or legacy revision leaves the read-only route.
            var source = ExcelExistingUpdatePlan.Flatten([block], ct);
            var plan = ExcelExistingUpdatePlan.Build(expected.ContractId,
                ScopedSpecificationRevision(cursor),
                fingerprint, origin.Projection.Rows, source, origin.Projection.InsertionSystems,
                token: ct, additionBlocker: origin.Projection.AdditionIssue,
                composition: new ExcelExistingComposition(expected.ContractId, origin.ObjectId, origin.AreaMode,
                    origin.Projection.NativeSections));
            var summary = string.Join("  |  ", plan.Differences.GroupBy(x => x.Kind).Select(g => $"{g.Key}: {g.Count()}"));
            return new ScopedSpecificationPreview(plan.Differences, summary, cursor);
        }, token);
    }

    private static void GuardScopedSpecificationPreview(SqlConnection conn, SqlTransaction tx, long id, CancellationToken token)
    {
        // The reused legacy matcher reads parent labels. Reject foreign
        // physical parents and oversized inputs before that projection.
        using var cmd = new SqlCommand("""
            SELECT CONVERT(bit, CASE WHEN
              NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@id AND m2_mode=N'')
              OR (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@id)>@limit
              OR (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                     WHERE s.contract_id=@id)>@limit
              OR EXISTS(SELECT 1 FROM dbo.systems s LEFT JOIN dbo.systems parent ON parent.id=s.parent_id
                  WHERE s.contract_id=@id AND s.parent_id IS NOT NULL AND (parent.id IS NULL OR parent.contract_id<>@id))
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                  LEFT JOIN dbo.positions parent ON parent.id=p.parent_id
                  LEFT JOIN dbo.systems parent_system ON parent_system.id=parent.system_id
                  WHERE s.contract_id=@id AND p.parent_id IS NOT NULL
                    AND (parent_system.id IS NULL OR parent_system.contract_id<>@id))
              THEN 0 ELSE 1 END);
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = ScopedPreviewLimit;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        if (SqlReadCancellation.Scalar(cmd, token) is not true)
            throw new SqlWriteDependencyException("КП слишком велико для сравнения, свёрнуто в м² или ссылается на другой документ.");
    }
}
