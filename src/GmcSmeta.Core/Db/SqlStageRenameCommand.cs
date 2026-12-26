using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Stage rename, independent of quantities and sibling names.
/// Uses the existing stage-name policy and DML, with exact owned evidence.
/// Stage financial targets are a separate operation with parent aggregates.</summary>
internal sealed class SqlStageRenameCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_stage_rename";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Original(Guid Epoch, long ObjectId, long FullId, long StageId,
        string ParentName, string Name, long? AgreementId, string? AgreementVersion, long? CompanyId)
    {
        internal bool OwnsDocument(long documentId) => documentId == FullId || documentId == StageId;

        internal bool MatchesDisplayedChild(DocRow stage) =>
            stage is { Kind: "kp", StageRest: false, Locked: false, IsKpArchived: false, BaseContractId: null,
                LegalIdentity: { } legal } &&
            stage.Id == StageId && stage.StageOf == FullId && stage.ObjectId == ObjectId &&
            stage.Name == Name && stage.CompanyId == CompanyId && legal.AgreementId == AgreementId &&
            (AgreementId is null || legal.ActiveCard);
    }
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;

    private SqlStageRenameCommand(string nonce, Original original, SqlWriteIntent intent)
    {
        FixtureNonce = nonce;
        this.original = original;
        Intent = intent;
        scope = new(IdentityScopes(original, rename: true).Concat(intent.Expectations.Select(e =>
            SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    internal static IEnumerable<SqlWriteScopeRequest> IdentityScopes(Original original, bool rename = false)
    {
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared)
        };
        if (original.AgreementId is long agreement)
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                requests.Add(new(new(SqlWriteEntity.Agreement, agreement, role), SqlWriteLockMode.Shared));
        foreach (var id in new[] { original.FullId, original.StageId })
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity,
                SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
                requests.Add(new(new(SqlWriteEntity.Contract, id, role),
                    rename && id == original.StageId && role == SqlWriteScopeRole.Identity
                        ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared));
        return requests;
    }

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        CancellationToken token = default, bool protectLifecycleKeys = false)
        => ReadIdentity(conn, tx, fullId, stageId, token, protectLifecycleKeys, emptyRest: false);

    internal static Original ReadEmptyRestIdentity(SqlConnection conn, SqlTransaction tx, long fullId, long restId,
        CancellationToken token) => ReadIdentity(conn, tx, fullId, restId, token,
            tx.IsolationLevel == IsolationLevel.ReadCommitted, emptyRest: true);

    private static Original ReadIdentity(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        CancellationToken token, bool protectLifecycleKeys, bool emptyRest)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, fullId, token);
        if (stageId <= 0 || fullId == stageId) throw new ArgumentOutOfRangeException(nameof(stageId));
        if (protectLifecycleKeys && tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("The stage lifecycle key fence requires a write transaction.");
        // The schema review requires unfiltered unique meta.key and migration document_id.
        // On writes retain only the selected keys/ranges, including absent markers, through COMMIT.
        var lifecycleHint = protectLifecycleKeys ? " WITH (HOLDLOCK,FORCESEEK)" : "";
        using var cmd = new SqlCommand($$"""
            SELECT pm.epoch,f.object_id,f.name,s.name,f.agreement_id,
                   {{SqlSectionOrderOriginal.AgreementVersionHexSql}},f.company_id
            FROM dbo.contracts s
            JOIN dbo.contracts f ON f.id=s.stage_of AND f.object_id=s.object_id
            JOIN dbo.objects o ON o.id=f.object_id
            LEFT JOIN dbo.agreements g ON g.id=f.agreement_id AND g.object_id=f.object_id
            CROSS JOIN dbo.gmc_write_protocol pm
            WHERE s.id=@stage AND f.id=@full AND pm.id=1 AND pm.protocol_version=2
              AND f.kind=N'kp' AND s.kind=N'kp' AND f.stage_of IS NULL
              AND f.stage_rest=0 AND {{(emptyRest ? "s.stage_rest=1 AND s.locked=1" : "s.stage_rest=0 AND s.locked=0")}} AND s.stage_sum IS NULL
              AND f.locked=0 AND o.archived=0
              AND f.base_contract_id IS NULL AND s.base_contract_id IS NULL
              AND (f.agreement_id=s.agreement_id OR (f.agreement_id IS NULL AND s.agreement_id IS NULL))
              AND (f.company_id=s.company_id OR (f.company_id IS NULL AND s.company_id IS NULL))
              AND (f.agreement_id IS NULL OR (g.id IS NOT NULL AND g.archived=0))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml{{lifecycleHint}}
                  WHERE ml.document_id IN (@full,@stage)
                  AND (f.agreement_id IS NULL OR ml.agreement_id<>f.agreement_id))
              AND NOT EXISTS(SELECT 1 FROM dbo.meta m{{lifecycleHint}} WHERE m.[key] IN
                 (N'gmc_kp_archived:'+CONVERT(nvarchar(32),@full),
                  N'gmc_kp_archived:'+CONVERT(nvarchar(32),@stage)) AND m.[value] IS NOT NULL)
              AND (
            """ + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ");", conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(2) || reader.IsDBNull(3))
            throw new SqlWriteDependencyException("Этап или полное КП недоступны для переименования.");
        var result = new Original(reader.GetGuid(0), SqlInteger.ReadInt64(reader, 1), fullId, stageId,
            reader.GetString(2), reader.GetString(3),
            reader.IsDBNull(4) ? null : SqlInteger.ReadInt64(reader, 4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : SqlInteger.ReadInt64(reader, 6));
        if (result.Name.Length > 255 || result.ParentName.Length > 255 ||
            (result.AgreementId is null) != (result.AgreementVersion is null) ||
            reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный исходный снимок этапа.");
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long fullId, long stageId,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
        (conn, tx, ct) => Read(conn, tx, fullId, stageId, ct), token);

    internal static SqlStageRenameCommand CreateOwnedSchema32(string nonce, Original original, string text,
        Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned fixture nonce required.", nameof(nonce));
        var name = StageMutationPolicy.ComposeName(original.ParentName, text);
        if (name.Length > 255) throw new ArgumentException("Название этапа слишком длинное.", nameof(text));
        return new(nonce, original, new(operation, session, FixtureKind,
            [new(new(SqlWriteEntity.Contract, original.StageId, "name"),
                SqlWriteValue.From(original.Name), SqlWriteValue.From(name))],
            [
                new(new(SqlWriteEntity.Contract, original.StageId, "stage_of"), SqlWriteValue.From(original.FullId)),
                new(new(SqlWriteEntity.Contract, original.FullId, "name"), SqlWriteValue.From(original.ParentName)),
                new(new(SqlWriteEntity.Contract, original.StageId, "stage_sum"), SqlWriteValue.From(null)),
                new(new(SqlWriteEntity.Contract, original.StageId, "locked"), SqlWriteValue.From(false)),
                new(new(SqlWriteEntity.Contract, original.FullId, "locked"), SqlWriteValue.From(false)),
                new(new(SqlWriteEntity.Contract, original.StageId, "agreement_id"), SqlWriteValue.From(original.AgreementId)),
                new(new(SqlWriteEntity.Contract, original.FullId, "agreement_id"), SqlWriteValue.From(original.AgreementId)),
                new(new(SqlWriteEntity.Contract, original.StageId, "object_id"), SqlWriteValue.From(original.ObjectId)),
                new(new(SqlWriteEntity.Contract, original.FullId, "object_id"), SqlWriteValue.From(original.ObjectId)),
                new(new(SqlWriteEntity.Contract, original.StageId, "company_id"), SqlWriteValue.From(original.CompanyId)),
                new(new(SqlWriteEntity.Contract, original.FullId, "company_id"), SqlWriteValue.From(original.CompanyId)),
                .. (original.AgreementId is long agreement
                    ? new SqlWriteExpectation[] { new(new(SqlWriteEntity.Agreement, agreement, "row_version"),
                        SqlWriteValue.From(original.AgreementVersion)) }
                    : Array.Empty<SqlWriteExpectation>())
            ], protocolEpoch: original.Epoch));
    }

    internal SqlStageRenameCommand CreateInverse(Guid owner, SqlWriteExecutionResult result, Guid operation)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(owner, Intent, result).CreateInverse(operation, FixtureKind);
        return new(FixtureNonce, original with { Name = (string)Intent.Changes[0].Desired.Value! }, inverse);
    }

    // Later authoritative readback must still belong to the exact original
    // object/agreement. A peer may change an unrelated parent name or legal
    // row version; those are not receipt targets.
    internal string ReadReceiptName(SqlConnection conn, SqlTransaction tx, long documentId, CancellationToken token)
    {
        // Either the full-KP stage panel or this exact child can publish the
        // receipt. Both must re-read the same original full/child pair.
        if (!original.OwnsDocument(documentId))
            throw new SqlWriteDependencyException("Изменился исходный владелец этапа.");
        var current=Read(conn,tx,original.FullId,original.StageId,token);
        if(current.Epoch!=original.Epoch || current.ObjectId!=original.ObjectId ||
            current.AgreementId!=original.AgreementId || current.CompanyId!=original.CompanyId)
            throw new SqlWriteDependencyException("Изменилась принадлежность переименованного этапа.");
        return current.Name;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact stage rename intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current = Read(conn, tx, original.FullId, original.StageId, protectLifecycleKeys: true);
        if (current with { Name = original.Name } != original)
            throw new SqlWriteDependencyException("Принадлежность этапа или название полного КП изменились.");
        var change = intent.Changes.Single();
        var before = SqlWriteValue.From(current.Name);
        if (!change.Expected.Equals(before))
            throw new SqlWriteConflictException(new(change.Target, change.Expected, before, change.Desired, false));
        if (change.Expected.Equals(change.Desired)) return new(intent, [new(change.Target, before, before)]);
        SqlServerStages.WriteStageName(conn, tx, original.FullId, original.StageId,
            (string)change.Desired.Value!, expectedName: original.Name);
        var after = ReadExactRenamedStage(conn, tx);
        return new(intent, [new(change.Target, before, SqlWriteValue.From(after.Name))]);
    }

    internal void VerifyTerminalRename(SqlConnection conn, SqlTransaction tx) =>
        ReadExactRenamedStage(conn, tx);

    private Original ReadExactRenamedStage(SqlConnection conn, SqlTransaction tx)
    {
        var after = Read(conn, tx, original.FullId, original.StageId);
        if (after != (original with { Name = (string)Intent.Changes[0].Desired.Value! }))
            throw new InvalidDataException("Переименование этапа не подтверждено.");
        return after;
    }
}
