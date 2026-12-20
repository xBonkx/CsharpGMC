using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Сравнение двух документов на SQL Server (ui/compare_view → compare.py).</summary>
public static class SqlServerCompare
{
    public static CompareResult Compare(string connectionString, int idA, int idB,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => SqlReadCancellation.Revision(conn, token);
        var revision = Revision();
        if (string.IsNullOrWhiteSpace(revision))
            throw new InvalidOperationException("Не удалось прочитать ревизию документов.");
        var a = token.CanBeCanceled
            ? EstimateReader.LoadSqlAsync(conn, idA, token).GetAwaiter().GetResult()
            : EstimateReader.Load(conn, idA);
        token.ThrowIfCancellationRequested();
        var b = token.CanBeCanceled
            ? EstimateReader.LoadSqlAsync(conn, idB, token).GetAwaiter().GetResult()
            : EstimateReader.Load(conn, idB);
        token.ThrowIfCancellationRequested();
        if (revision != Revision())
            throw new InvalidOperationException("Документы изменились при сравнении. Повторите загрузку.");
        var result = DocumentCompare.CompareDocuments(a, b, token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static bool IsOrdinaryKp(DocRow row) => row is
    {
        Id: > 0, ObjectId: > 0, Kind: "kp", IsStage: false, StageRest: false,
        IsKpArchived: false, BaseContractId: null,
        LegalIdentity: { AgreementId: null, ActiveCard: false, AnnexNumber: "" }
    };

    internal static bool IsOwnedApplication(DocRow row) =>
        row is { Id: > 0, ObjectId: > 0, IsStage: false, StageRest: false,
            LegalIdentity: { AgreementId: > 0, ActiveCard: true } } &&
        (row is { Kind: "main", BaseContractId: null } ||
         row is { Kind: "dop", BaseContractId: > 0 } && row.BaseContractId != row.Id);

    internal static bool IsOwnedComparisonCandidate(DocRow origin, DocRow candidate) =>
        origin.ObjectId == candidate.ObjectId &&
        (IsOrdinaryKp(origin) ? IsOrdinaryKp(candidate) :
            IsOwnedApplication(origin) && (IsOrdinaryKp(candidate) ||
                IsOwnedApplication(candidate) && origin.LegalIdentity!.AgreementId == candidate.LegalIdentity!.AgreementId));

    // Called on the dialog's existing read worker. Both documents are
    // resolved inside a single admitted Snapshot; comparison itself is CPU
    // work and must not extend the SQL transaction's lifetime.
    internal static (CompareResult Result, SqlWriteFeedCursor Cursor, IReadOnlySet<string> Kinds) CompareOwnedSchema32(string connectionString, string nonce,
        int objectId, int idA, int idB, SqlWriteFeedCursor? displayed, CancellationToken token,
        bool ordinaryKpOnly = false, DocRow? applicationOrigin = null)
    {
        RequirePair(objectId, idA, idB, ordinaryKpOnly, applicationOrigin);
        var documents = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var kinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct);
            var pair = ReadOwnedPair(conn, tx, objectId, idA, idB, ct, ordinaryKpOnly, applicationOrigin);
            return (Pair: pair, Cursor: cursor, Kinds: kinds);
        }, token);
        var result = DocumentCompare.CompareDocuments(documents.Pair.A, documents.Pair.B, token);
        token.ThrowIfCancellationRequested();
        return (result, documents.Cursor, documents.Kinds);
    }

    internal static Task<SqlWriteFeedCursor> ProveOwnedExportAsync(string connectionString, string nonce,
        int objectId, int idA, int idB, CompareResult rendered, SqlWriteFeedCursor? cursor,
        IReadOnlySet<string>? kinds, CancellationToken token, bool ordinaryKpOnly = false, DocRow? applicationOrigin = null)
    {
        RequirePair(objectId, idA, idB, ordinaryKpOnly, applicationOrigin);
        return SqlKpExportProjection.VerifyAsync(connectionString, nonce, cursor, kinds,
            (conn, tx, ct) => ReadOwnedPair(conn, tx, objectId, idA, idB, ct, ordinaryKpOnly, applicationOrigin),
            pair => SqlKpExportProjection.SameComparison(rendered,
                DocumentCompare.CompareDocuments(pair.A, pair.B, token)), token);
    }

    private sealed record OwnedPair(EstimateDocument A, EstimateDocument B);

    private static void RequirePair(int objectId, int idA, int idB, bool ordinaryKpOnly, DocRow? applicationOrigin)
    {
        if (objectId <= 0 || idA <= 0 || idB <= 0 || idA == idB ||
            applicationOrigin is not null && (!ordinaryKpOnly ||
                applicationOrigin.ObjectId != objectId || !IsOwnedApplication(applicationOrigin)))
            throw new ArgumentException("Two distinct documents of the displayed object are required.");
    }

    private static OwnedPair ReadOwnedPair(SqlConnection conn, SqlTransaction tx, int objectId,
        int idA, int idB, CancellationToken ct, bool ordinaryKpOnly, DocRow? applicationOrigin)
    {
        // Do not compare a document moved to another object since the
        // dialog's selection was populated. No global revision check.
        var sql = "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE object_id=@object AND id IN (@a,@b)";
        if (applicationOrigin is not null)
            sql = "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE object_id=@object AND id IN (@a,@b,@origin)" +
                ApplicationOwnedPairFilter;
        else if (ordinaryKpOnly) sql += OrdinaryOwnedPairFilter;
        var count = applicationOrigin is not null && applicationOrigin.Id != idA && applicationOrigin.Id != idB ? 3L : 2L;
        using (var command = new SqlCommand(sql, conn, tx))
        {
            command.Parameters.Add("@object", System.Data.SqlDbType.Int).Value = objectId;
            command.Parameters.Add("@a", System.Data.SqlDbType.Int).Value = idA;
            command.Parameters.Add("@b", System.Data.SqlDbType.Int).Value = idB;
            if (applicationOrigin is not null)
                command.Parameters.Add("@origin", System.Data.SqlDbType.Int).Value = applicationOrigin.Id;
            using var cancel = SqlReadCancellation.Register(command, ct);
            if (!Equals(command.ExecuteScalarAsync(ct).GetAwaiter().GetResult(), count))
                throw new InvalidOperationException("Состав документов изменился. Откройте сравнение заново.");
        }
        if (applicationOrigin is { } origin)
        {
            // These metadata reads share the same authoritative Snapshot as
            // both estimates. Never adopt a cached navigation/legal identity.
            DocRow Read(int id) => Workspace.ReadDocumentMetadata(conn, id, ct, tx)
                ?? throw new InvalidOperationException("Состав документов изменился. Откройте сравнение заново.");
            var left = Read(idA);
            var right = Read(idB);
            var current = origin.Id == idA ? left : origin.Id == idB ? right : Read(origin.Id);
            if (!IsOwnedApplication(current) || origin.ObjectId != current.ObjectId ||
                origin.Kind != current.Kind || origin.BaseContractId != current.BaseContractId ||
                origin.LegalIdentity != current.LegalIdentity ||
                !IsOwnedComparisonCandidate(current, left) || !IsOwnedComparisonCandidate(current, right))
                throw new InvalidOperationException("Документ или принадлежность к договору изменились. Откройте сравнение заново.");
        }
        var a = EstimateReader.LoadSqlAsync(conn, idA, ct, tx, includeDiscount: true).GetAwaiter().GetResult();
        var b = EstimateReader.LoadSqlAsync(conn, idB, ct, tx, includeDiscount: true).GetAwaiter().GetResult();
        return new(a, b);
    }

    internal const string ApplicationOwnedPairFilter = """

        AND stage_of IS NULL AND stage_rest=0
        AND EXISTS(SELECT 1 FROM dbo.objects o WHERE o.id=@object AND o.archived=0)
        AND NOT EXISTS(SELECT 1 FROM dbo.meta m
            WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),contracts.id) AND m.[value] IS NOT NULL)
        AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=contracts.id)
        """;

    // Same physical Snapshot as both estimates and the feed cursor. Unlinked
    // allowances are explicit: neither archived nor remapped documents enter.
    internal const string OrdinaryOwnedPairFilter = """

        AND kind COLLATE Latin1_General_100_BIN2=N'kp' AND DATALENGTH(kind)=DATALENGTH(N'kp')
        AND stage_of IS NULL AND stage_rest=0 AND base_contract_id IS NULL
        AND agreement_id IS NULL AND DATALENGTH(annex_number)=0
        AND EXISTS(SELECT 1 FROM dbo.objects o WHERE o.id=@object AND o.archived=0)
        AND NOT EXISTS(SELECT 1 FROM dbo.meta m
            WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),contracts.id) AND m.[value] IS NOT NULL)
        AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=contracts.id)
        """;
}
