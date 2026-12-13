using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    /// <summary>Call inside the same revision fence as the estimate read.</summary>
    public static CellWriteBaseline? ReadCellWriteBaseline(SqlConnection conn, SqlTransaction? tx,
        int contractId, CancellationToken token = default)
    {
        // Undo deliberately omits object metadata, fixed issuance and downstream
        // source links. They must still invalidate a stale cell write. These are
        // comparison evidence only; no new schema or revision owner is introduced.
        const string sql = """
            SELECT
              (SELECT o.* FROM dbo.objects o JOIN dbo.contracts c ON c.object_id=o.id
               WHERE c.id=@id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT t.* FROM dbo.tags t JOIN dbo.contracts c ON c.form=t.[key]
               WHERE c.id=@id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT co.* FROM dbo.companies co JOIN dbo.contracts c ON c.company_id=co.id
               WHERE c.id=@id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT su.id,su.name FROM dbo.suppliers su WHERE EXISTS
               (SELECT 1 FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND pr.supplier_id=su.id)
               ORDER BY su.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT c.* FROM dbo.contracts c WHERE c.stage_of=@id OR c.base_contract_id=@id
               ORDER BY c.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT s.* FROM dbo.systems s JOIN dbo.contracts c ON c.id=s.contract_id
               WHERE c.stage_of=@id ORDER BY s.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
               JOIN dbo.contracts c ON c.id=s.contract_id WHERE c.stage_of=@id
               ORDER BY p.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT a.* FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
               WHERE c.stage_of=@id OR c.base_contract_id=@id
               ORDER BY a.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT al.* FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
               JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.stage_of=@id OR c.base_contract_id=@id
               ORDER BY al.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT al.*,a.contract_id AS owner_contract,a.signed AS owner_signed
               FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
               JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems s ON s.id=p.system_id
               WHERE s.contract_id=@id AND a.contract_id<>@id ORDER BY al.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT m.* FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id
               JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND m.shipment_id IS NOT NULL
               ORDER BY m.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT sl.*,sh.fixed FROM dbo.shipment_lines sl JOIN dbo.shipments sh ON sh.id=sl.shipment_id
               JOIN dbo.positions p ON p.id=sl.position_id JOIN dbo.systems s ON s.id=p.system_id
               WHERE s.contract_id=@id ORDER BY sl.id FOR JSON PATH, INCLUDE_NULL_VALUES),
              (SELECT [key],[value] FROM dbo.meta
               WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@id)
               FOR JSON PATH, INCLUDE_NULL_VALUES)
            """;
        var snapshot = SqlServerUndo.SnapshotWithContext(conn, tx, contractId, sql, token, out var context);
        if (snapshot is null) return null;
        return new CellWriteBaseline(snapshot, context ??
            throw new DBConcurrencyException("Не прочитан контекст сохранения."));
    }

    /// <summary>
    /// The caller's image was read under the revision fence at <paramref name="imageRevision"/>.
    /// Every writer holds meta.rev until COMMIT and changes it inside that transaction, so while
    /// the locked revision is still <paramref name="imageRevision"/> nothing was committed since
    /// that read: the image equals a read under the writer lock. Any doubt returns null.
    /// </summary>
    internal static CellWriteBaseline? FreshImage(CellWriteBaseline? image, string? imageRevision,
        int contractId, string? lockedRevision) =>
        image is not null && image.Snapshot.IsSqlReadback && image.ContractId == contractId && !string.IsNullOrEmpty(imageRevision) &&
        string.Equals(imageRevision, lockedRevision, StringComparison.Ordinal) ? image : null;

    // For commands that may change several dependent fields, compare the
    // complete original document under the same lock as the actual write.
    // `current` is the caller's image fenced at `currentRevision`; the caller proves that
    // revision is still the locked one, so the image equals a read under the lock.
    internal static CellWriteBaseline? RequireDocumentBaseline(SqlConnection conn, SqlTransaction tx,
        int contractId, string expectedRevision, string currentRevision, CellWriteBaseline? baseline,
        CellWriteBaseline? current = null)
    {
        if (baseline is null)
        {
            if (expectedRevision != currentRevision)
                throw new DBConcurrencyException("Данные изменились. Обновите документ.");
            return null;
        }
        if (baseline.ContractId != contractId)
            throw new DBConcurrencyException("Исходный снимок относится к другому документу.");
        var now = current is not null && current.ContractId == contractId
            ? current : ReadCellWriteBaseline(conn, tx, contractId);
        if (!baseline.MatchesDocument(now))
            throw new DBConcurrencyException("Изменились данные именно этой сметы. Обновите документ.");
        return now;
    }

    internal static SaveResult DocumentWriteReceipt(SqlConnection conn, SqlTransaction tx,
        int contractId, string expectedRevision, string revisionBefore, string committedRevision,
        CellWriteBaseline? before)
    {
        if (before is null) return new SaveResult(true, null, committedRevision);
        var after = ReadCellWriteBaseline(conn, tx, contractId)
            ?? throw new DBConcurrencyException("Не прочитан результат изменения документа.");
        return new SaveResult(true, null, committedRevision)
        {
            CellBefore = before.Snapshot, CellAfter = after.Snapshot,
            CellBaseline = after, CommittedDocumentBaseline = after,
            MergedConcurrentChanges = expectedRevision != revisionBefore
        };
    }

    // Only call from a proven no-business-DML branch after RequireDocumentBaseline
    // (or MoveDocumentBaseline). The transaction still owns its revision fence.
    // Never use revision equality alone to infer that a general writer did nothing.
    internal static SaveResult UnchangedDocumentWriteReceipt(int contractId, string expectedRevision,
        string revision, CellWriteBaseline? before)
    {
        if (before is null) return new SaveResult(true, null, revision);
        if (before.ContractId != contractId || !before.Snapshot.IsSqlReadback)
            throw new DBConcurrencyException("Нет подтверждённого исходного снимка документа.");
        return new SaveResult(true, null, revision)
        {
            CellBefore = before.Snapshot, CellAfter = before.Snapshot,
            CellBaseline = before, CommittedDocumentBaseline = before,
            MergedConcurrentChanges = expectedRevision != revision
        };
    }

    // The pre-write full snapshot is still required by the existing conflict
    // checks. For an audited single-row writer only, replace the second full
    // SQL read with the actual updated row and preserve that snapshot's context.
    internal static CellWriteBaseline ReadCellReceiptBaseline(SqlConnection conn, SqlTransaction tx,
        CellWriteBaseline before, long positionId, string field)
    {
        var leaf = before.CanProjectLeafReceipt(positionId, field);
        if (before.CanProjectReceipt(field) || leaf)
        {
            var row = SqlServerUndo.ReadIsolatedCellReceiptRow(conn, tx, before.ContractId, positionId, leaf);
            if (row is not null && before.ProjectReceipt(positionId, field, row, provenUnlinkedLeaf: leaf) is { } projected)
                return projected;
        }
        // Unknown/unsupported scope or unexpected row shape: never guess.
        return ReadCellWriteBaseline(conn, tx, before.ContractId)
            ?? throw new DBConcurrencyException("Не прочитан результат изменения документа.");
    }

    // Cost-tab purchase batches share the same audited field and metadata
    // guard. A single bounded read replaces the full after-image only when
    // every requested row is present and all untouched fields match.
    internal static CellWriteBaseline? ReadPurchaseReceiptBaseline(SqlConnection conn, SqlTransaction tx,
        CellWriteBaseline before, IReadOnlySet<long> ids)
    {
        if (before.CanProjectReceipt("purchase_price"))
        {
            var rows = SqlServerUndo.ReadPurchaseReceiptRows(conn, tx, before.ContractId, ids);
            if (rows is not null && before.ProjectPurchaseReceipt(ids, rows) is { } projected)
                return projected;
        }
        return ReadCellWriteBaseline(conn, tx, before.ContractId);
    }

    // All checks use the same serializable transaction as the proposed write.
    // A snapshot alone cannot establish the absence of cross-document links or
    // nonstandard schema side effects. Keep the original receipt optimization
    // separate and fail closed on missing SQL metadata.
    internal static bool QueueCellScopeIsIndependent(SqlConnection conn, SqlTransaction tx,
        CellWriteBaseline before, long positionId, string field)
    {
        if (!before.CanContinueQueue(positionId, field)) return false;
        // The metadata and leaf tests share one SQL request rather than
        // reading a row and then issuing a second dependency query.
        return SqlServerUndo.ReadIsolatedCellReceiptRow(conn, tx, before.ContractId, positionId,
            requireUnlinkedLeaf: field is "qty" or "price" or "work_price") is not null;
    }

    internal static SaveResult? CheckCellBaseline(SqlConnection conn, SqlTransaction tx,
        CellWriteBaseline baseline, long positionId, long? contractId, string field, string input,
        string revision, out CellWriteBaseline? now, bool afterIsolatedConflict = false,
        CellWriteBaseline? current = null)
    {
        now = null;
        if (contractId != baseline.ContractId)
            return SaveResult.Fail("Исходный снимок относится к другому документу.", revision);
        // The caller proves with the locked revision that its fenced image is still current.
        now = current is not null && current.ContractId == baseline.ContractId
            ? current : ReadCellWriteBaseline(conn, tx, baseline.ContractId);
        var isolated = false;
        var problem = now is null ? "Документ удалён." : baseline.Conflict(now, positionId, field, input, out isolated);
        // Check the live scope both for the first conflicting cell and for
        // each later candidate before its writer can run.
        if (isolated)
            isolated = now is not null && QueueCellScopeIsIndependent(conn, tx, now, positionId, field);
        if (problem is not null)
            return SaveResult.Fail(problem, revision) with { IsolatedCellConflict = isolated };
        if (afterIsolatedConflict && (now is null || !baseline.CanContinueQueue(positionId, field) ||
            !QueueCellScopeIsIndependent(conn, tx, now, positionId, field)))
            return SaveResult.Fail("Правка не отправлена: у строки есть зависимые операции. Требуется сверка.", revision);
        return null;
    }
}
