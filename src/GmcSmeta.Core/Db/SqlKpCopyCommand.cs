using System.Data;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using PublishedCopy = GmcSmeta.Core.Db.SqlEmptyKpCreateCommand.PublishedResult;
using Company = GmcSmeta.Core.Db.SqlServerWorkspace.NativeCompany;
using Contract = GmcSmeta.Core.Db.SqlServerWorkspace.NewContractData;

namespace GmcSmeta.Core.Db;

/// <summary>Copy a standalone KP, verified regular stage or stage remainder inside its owner. No legacy save
/// or generic inverse. The optional kind must be explicitly installed.</summary>
internal sealed partial class SqlKpCopyCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_kp_copy";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // The creation path seeks the physical source and destination, the
    // destination object's membership and the new KP's incoming legal/stage
    // edges. Undo has a different, stricter proof for deleting the whole graph.
    internal static void RequireActivationPrerequisites(SqlConnection conn, SqlTransaction tx)
    {
        var ranges = SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
        [
            ("contracts","id",127,true), ("objects","id",127,true), ("companies","id",127,true),
            ("systems","id",127,true), ("positions","id",127,true), ("meta","key",231,true),
            ("contracts","object_id",127,false), ("contracts","base_contract_id",127,false),
            ("contracts","stage_of",127,false), ("agreement_migration_links","document_id",127,false),
            ("systems","contract_id",127,false), ("positions","system_id",127,false)
        ], minimumNvarcharBytes:128);
        using var probe = new SqlCommand(ranges, conn, tx) { CommandTimeout = 5 };
        var missing = probe.ExecuteScalar();
        if (missing is not null)
            throw new SqlWriteDependencyException(missing is string key
                ? $"Не подтверждён пригодный ведущий индекс {key}; манифест не изменён."
                : "Не подтверждены нативные индексы копирования КП; манифест не изменён.");
    }

    internal sealed record Basis(SqlKpCopySourceSnapshot.Evidence Source, SqlEmptyKpCreateCommand.Basis Destination,
        DocRow SourceDocument)
    {
        internal long ObjectId => Source.ObjectId;
        internal long SourceId => Source.SourceId;
        internal long? SourceCompanyId => SourceDocument.CompanyId;
        internal string Name => Destination.Name;
        internal IReadOnlyList<CompanyInfo> Companies => Destination.Companies;
        internal SqlWriteFeedCursor Cursor => Source.Cursor;
    }

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Basis basis;
    private readonly Contract desired;
    private readonly Company? selectedCompany;
    private readonly long nextOrder;

    internal static Task<Basis> CaptureAsync(string connection, string nonce, long objectId, long sourceId,
        SqlWriteFeedCursor displayed, CancellationToken token = default, int? expectedFullId = null, bool regularStage = false, long? agreementId = null)
    {
        if (objectId is <= 0 or > int.MaxValue || sourceId is <= 0 or > int.MaxValue || displayed.IsPartial)
            throw Changed();
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            if (!cursor.IsCompletedContinuationOf(displayed) ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct)) throw Changed();
            var enabled = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct);
            if (!enabled.Contains(FixtureKind))
                throw new SqlWriteDependencyException("Копирование ещё не включено для этой тестовой базы.");
            var document = Workspace.ReadDocumentMetadata(conn, (int)sourceId, ct, tx);
            var annex = agreementId.HasValue ? AnnexIdentity(document) ?? throw Changed() : null;
            if (annex?.Agreement != agreementId) throw Changed();
            var source = SqlKpCopySourceSnapshot.CaptureWithinSnapshot(conn, tx, nonce, objectId, sourceId, cursor, ct, expectedFullId, regularStage, annex);
            // CopyContractInTransaction inherits the source document form, not the
            // folder's default. Still fence the exact folder form with its membership.
            var destination = SqlEmptyKpCreateCommand.Read(conn, tx, objectId, cursor, locked: false, ct, allowTaggedFolder: true);
            destination = SqlEmptyKpCreateCommand.CaptureAgreement(conn, tx, destination, enabled, agreementId, ct);
            if (!MatchesSource(document, source) ||
                !destination.Members.Any(m => m.Id == sourceId && m.CompanyId == document!.CompanyId) ||
                destination.Members.Count >= SqlEmptyKpCreateCommand.MaxMembers) throw Changed();
            return new Basis(source, destination with { NativeCompanies = SqlServerWorkspace.ReadNativeCompanies(conn, tx, ct) },
                document!);
        }, token);
    }

    internal SqlKpCopyCommand(string nonce, Basis original, Contract input, Guid operation, Guid owner)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || original.Source.Nonce != nonce ||
            original.Cursor.IsPartial || original.ObjectId is <= 0 or > int.MaxValue ||
            original.SourceId is <= 0 or > int.MaxValue || !MatchesSource(original.SourceDocument, original.Source) ||
            original.Destination.ObjectId != original.ObjectId || original.Destination.Cursor != original.Cursor ||
            original.Destination.Members.Count >= SqlEmptyKpCreateCommand.MaxMembers ||
            !original.Destination.Members.Any(m => m.Id == original.SourceId && m.CompanyId == original.SourceCompanyId) ||
            input.BaseContractId.HasValue || original.Source.Annex?.Agreement != original.Destination.Agreement?.Target.Id ||
            (original.Source.Annex is null
                ? input.Kind != "kp" || input.AgreementId.HasValue || !string.IsNullOrEmpty(input.AnnexNumber)
                : input.Kind != "main" || !original.Destination.LegalMembers.Contains(original.SourceId)))
            throw Changed();
        FixtureNonce = nonce;
        basis = original with { Destination = original.Destination with
            { Members = Array.AsReadOnly(original.Destination.Members.ToArray()), LegalMembers = original.Destination.LegalMembers.ToArray() } };
        desired = SqlServerWorkspace.ValidateContract(input);
        selectedCompany = desired.CompanyId is long selected
            ? original.Destination.NativeCompanies.SingleOrDefault(c => c.Display.Id == selected)
            : null; // Existing copy falls back to the source organization and native VAT.
        if (desired.CompanyId.HasValue && selectedCompany is not { VatBits: not null } ||
            selectedCompany?.Vat is double vat && !double.IsFinite(vat))
            throw Changed();
        SqlEmptyKpCreateCommand.ValidateAgreement(basis.Destination, desired, selectedCompany);
        nextOrder = checked((basis.Destination.Members.Max(m => m.Order) ?? 0L) + 1);
        if (nextOrder is <= 0 or > int.MaxValue) throw Changed();
        foreach (var value in new[] { desired.Name, desired.Number, desired.Date, basis.Name,
                     basis.Destination.Form, selectedCompany?.Display.Name })
            if (value is not null) _ = StrictUtf8.GetByteCount(value);
        var target = new SqlWriteTarget(SqlWriteEntity.Object, basis.ObjectId, "kp_copy");
        var sourceDigest = basis.Source.NativeDigest;
        if (basis.Destination.Agreement is { } legal)
            sourceDigest = SqlActSignatureCommand.Digest(new { sourceDigest, basis.Source.Annex, legal.Native, basis.Destination.LegalMembers });
        Intent = new(operation, owner, FixtureKind,
            [new(target, SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
            [
                new(new(SqlWriteEntity.Contract, basis.SourceId, "kp_copy_source"), SqlWriteValue.From(sourceDigest)),
                new(new(SqlWriteEntity.Object, basis.ObjectId, "kp_copy_destination"), SqlWriteValue.From(
                    SqlActSignatureCommand.Digest(new { basis.Name, basis.Destination.Form, basis.Destination.Members,
                        Desired = desired, SelectedVat = selectedCompany?.VatBits, SelectedName = selectedCompany?.Display.Name })))
            ], protocolEpoch: basis.Cursor.ProtocolEpoch);
    }

    internal Basis IndependentReceiptBasis => basis;
    internal bool IsOrdinaryIndependentReceiptCopy => inverse is null && basis.Destination.Agreement is null &&
        basis.SourceDocument is { Kind:"kp",StageOf:null,BaseContractId:null,Locked:false,IsKpArchived:false,
            LegalIdentity:{AgreementId:null,AnnexNumber:""} };

    // Same typed map and target validation as native shell publication, with
    // no extra navigation projection in the financial owner's full Snapshot.
    internal long? ReadConfirmedTargetInSnapshot(SqlConnection conn,SqlTransaction tx,Guid owner,
        SqlWriteExecutionResult result,SqlWriteFeedCursor cursor,CancellationToken token)
    {
        if (inverse is not null) throw new InvalidOperationException("The own Undo uses its own receipt.");
        var ack=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        if (!cursor.IsCompletedContinuationOf(basis.Cursor)) throw Changed();
        var stored=SqlKpCopyReceiptMap.ReadStored(conn,tx,Intent,token);
        if(ack.GeneratedIdentity is { } known && !known.AsSpan().SequenceEqual(stored))throw Changed();
        var id=SqlKpCopyReceiptMap.Decode(stored,Intent,FixtureNonce,basis.SourceId).TargetId;
        return HasExpectedTarget(conn,tx,basis.ObjectId,id,beforeCommit:false,token,desired)?id:null;
    }

    internal bool OwnsIntent(SqlWriteIntent intent) => ReferenceEquals(Intent, intent);

    internal bool OwnsExecutionPlan(SqlWriteScopePlan plan) =>
        !plan.IsFinancialSelection && !plan.IsEstimateColorSelection &&
        PrepareScope(Intent).WithExecutorPrefix(Intent.OperationId).Requests.SequenceEqual(plan.Requests);

    private void RequireExact(SqlWriteIntent intent)
    {
        if (!OwnsIntent(intent)) throw new ArgumentException("Expected exact owned KP copy intent.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        if (inverse is not null) return UndoScope(inverse.Map.TargetId);
        List<SqlWriteScopeRequest> requests = [
            new(new(SqlWriteEntity.Object, basis.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, basis.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, basis.SourceId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, basis.SourceId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, basis.SourceId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, basis.SourceId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared)
        ];
        if (basis.Source.FullId is int full)
        {
            requests.Add(new(new(SqlWriteEntity.Contract, full, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Shared));
            if(basis.Source.RegularStage)
                foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership})
                    requests.Add(new(new(SqlWriteEntity.Contract,full,role),SqlWriteLockMode.Shared));
        }
        SqlEmptyKpCreateCommand.AddAgreementScopes(requests, desired);
        return new(requests);
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        if (inverse is not null) return; // the terminal route proves the inverse immediately before DML
        if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default) ||
            !SqlEmptyKpCreateCommand.MatchesMembership(basis.Destination, ReadMembership(conn, tx)))
            throw Changed();
        SqlKpCopySourceSnapshot.RequireUnchanged(conn, tx, FixtureNonce, basis.Source);
        SqlEmptyKpCreateCommand.RequireSelectedCompany(conn, tx, selectedCompany);
        SqlEmptyKpCreateCommand.RequireAgreement(conn, tx, basis.Destination, null);
    }

    private SqlEmptyKpCreateCommand.Basis ReadMembership(SqlConnection conn, SqlTransaction tx) =>
        SqlEmptyKpCreateCommand.Read(conn, tx, basis.ObjectId, basis.Cursor, locked: true, default, allowTaggedFolder: true);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("KP copy requires the exact protected post-journal execution.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        if (inverse is not null) return ApplyUndo(conn,tx,intent,inverse);
        SqlWriteReceipt? receipt = null;
        SqlServerWorkspace.CopyContractInTransaction(conn, tx, basis.SourceId, desired, withPositions: true, id =>
        {
            SqlKpCopyReceiptMap maps;
            using (StartupTrace.LiveMeasure("s01_sql_kp_copy_generated_map_before_journal"))
                maps = SqlKpCopyDestinationProof.CaptureWithProof(conn,tx,basis.ObjectId,basis.SourceId,id);
            var payload = maps.Encode(Intent, FixtureNonce);
            var target = Intent.Changes.Single();
            receipt = new SqlWriteReceipt(Intent, [new(target.Target, target.Expected, target.Desired)])
                { GeneratedIdentity = payload };
            SqlWriteReceiptStore.RecordKpCopy(conn, tx, this, receipt);

            // Source may be changed by this transaction's own triggers, before
            // the graph INSERT or after the journal. Both phases must agree.
            using (StartupTrace.LiveMeasure("s01_sql_kp_copy_source_after_journal"))
                SqlKpCopySourceSnapshot.RequireUnchanged(conn, tx, FixtureNonce, basis.Source);
            using (StartupTrace.LiveMeasure("s01_sql_kp_copy_owner_receipt_after_journal"))
            {
                SqlEmptyKpCreateCommand.RequireSelectedCompany(conn, tx, selectedCompany);
                SqlEmptyKpCreateCommand.RequireAgreement(conn, tx, basis.Destination, id);
                var companyId = desired.CompanyId ?? basis.SourceCompanyId;
                if (!HasExpectedTarget(conn, tx, basis.ObjectId, id, beforeCommit: true, default, desired) ||
                    !SqlEmptyKpCreateCommand.MatchesMembership(basis.Destination, ReadMembership(conn, tx),
                        new(id, nextOrder, companyId)) ||
                    !payload.AsSpan().SequenceEqual(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), payload.Length, default)))
                    throw Changed();
            }
            using (StartupTrace.LiveMeasure("s01_sql_kp_copy_generated_map_after_journal"))
                if (!payload.AsSpan().SequenceEqual(SqlKpCopyDestinationProof
                    .CaptureWithProof(conn,tx,basis.ObjectId,basis.SourceId,id,maps).Encode(Intent, FixtureNonce)))
                    throw Changed();
        }, verifiedOrder: nextOrder, beforeStructure: () =>
        {
            using var timing=StartupTrace.LiveMeasure("s01_sql_kp_copy_source_before_structure");
            SqlKpCopySourceSnapshot.RequireUnchanged(conn, tx, FixtureNonce, basis.Source);
        });
        // Existing header, graph and amount postimages run after the callback.
        return receipt ?? throw Changed();
    }


    internal Task<PublishedCopy> ReadConfirmedAsync(string connection, Guid owner,
        SqlWriteExecutionResult result)
    {
        if (inverse is not null) throw new InvalidOperationException("The own Undo uses its own receipt.");
        var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async<PublishedCopy>(connection, FixtureNonce,
            (conn, tx, token) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, basis.Cursor);
                if (!cursor.IsCompletedContinuationOf(basis.Cursor)) throw Changed();
                var stored = SqlKpCopyReceiptMap.ReadStored(conn, tx, Intent, token);
                if (ack.GeneratedIdentity is { } known && !known.AsSpan().SequenceEqual(stored)) throw Changed();
                var map = SqlKpCopyReceiptMap.Decode(stored, Intent, FixtureNonce, basis.SourceId);
                var id = map.TargetId;
                if (!HasExpectedTarget(conn, tx, basis.ObjectId, id, beforeCommit: false, token, desired))
                    return new(id, true, cursor);
                using var timing=StartupTrace.LiveMeasure("s01_sql_kp_copy_confirm_navigation");
                var navigation = Workspace.ReadScopedObjectNavigation(conn, tx, (int)basis.ObjectId, (int)id, cursor, token);
                // The exact receipt and current navigation suffice to publish the copy.
                // Optional Undo eligibility has its own read-only path.
                return new(id, false, cursor, navigation);
            }, default);
    }

    // Native stage_no NULL differs from the display value zero. Recheck
    // this same narrow identity both after the provisional journal and during
    // publication. Later edits to ordinary positions or amounts should not
    // block viewing; reset-field parity belongs only to the initial write.
    private static bool HasExpectedTarget(SqlConnection conn, SqlTransaction tx, long objectId, long id,
        bool beforeCommit, CancellationToken token, Contract? contract = null)
    {
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel != (beforeCommit ? IsolationLevel.Serializable : IsolationLevel.Snapshot))
            throw Changed();
        using var cmd = new SqlCommand("""
            SELECT CONVERT(bit, CASE WHEN EXISTS(
                SELECT 1 FROM dbo.contracts c WITH (FORCESEEK)
                JOIN dbo.objects o WITH (FORCESEEK) ON o.id=c.object_id
                WHERE c.id=@target AND o.id=@object AND o.archived=0
                    AND ((@agreement IS NULL AND c.kind COLLATE Latin1_General_100_BIN2=N'kp' AND DATALENGTH(c.kind)=DATALENGTH(N'kp')
                        AND c.agreement_id IS NULL AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0)
                        AND c.kp_phase COLLATE Latin1_General_100_BIN2=N'volumes' AND DATALENGTH(c.kp_phase)=DATALENGTH(N'volumes'))
                      OR (c.kind=N'main' AND c.agreement_id=@agreement AND c.company_id=@company AND DATALENGTH(c.kp_phase)=0
                        AND CONVERT(varbinary(max),c.annex_number)=CONVERT(varbinary(max),@annex)
                        AND EXISTS(SELECT 1 FROM dbo.agreements a WHERE a.id=@agreement AND a.object_id=o.id AND a.company_id=@company AND a.archived=0)))
                    AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_rest=0 AND c.stage_sum IS NULL
                    AND c.base_contract_id IS NULL AND c.locked=0
                    -- A migration-era agreement edge still makes the KP non-standalone.
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WITH (FORCESEEK) WHERE ml.document_id=c.id)
                    AND NOT
            """ + "\n" + SqlServerWorkspace.KpArchiveExistsInSnapshotSql +
            (beforeCommit ? " AND c.declared_material IS NULL AND c.declared_total IS NULL AND c.pnr_cost IS NULL" +
                " AND c.consumables_cost IS NULL AND c.other_cost IS NULL AND c.reserve_cost IS NULL" +
                " AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)" +
                // A journal trigger could attach an existing DS or stage to the new ID. Its
                // order, company and the target's own header would still match. Fail before
                // commit, not on normal publication of an already committed, later-used KP.
                " AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WITH(FORCESEEK) WHERE d.base_contract_id=c.id)" +
                " AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WITH(FORCESEEK) WHERE d.stage_of=c.id)" : "") +
            ") THEN 1 ELSE 0 END);", conn, tx);
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = (object?)contract?.AgreementId ?? DBNull.Value;
        cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = (object?)contract?.CompanyId ?? DBNull.Value;
        cmd.Parameters.Add("@annex", SqlDbType.NVarChar, 200).Value = (object?)contract?.AnnexNumber ?? DBNull.Value;
        cmd.Parameters.Add("@target", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
    }

    internal static bool IsRemainderSource(DocRow? document) =>
        document is { Kind: "kp", StageOf: > 0, StageRest: true, StageNo: > 0, Locked: true,
            BaseContractId: null, IsKpArchived: false, LegalIdentity: { AgreementId: null, AnnexNumber: "" } }
        && document.StageOf != document.Id;

    internal static bool IsRegularStageSource(DocRow? document) =>
        document is { Kind:"kp", StageOf:>0, StageRest:false, StageNo:>0,
            BaseContractId:null, IsKpArchived:false, LegalIdentity:{ AgreementId:null, AnnexNumber:"" } } &&
        document.StageOf!=document.Id;

    internal static SqlKpCopySourceSnapshot.AnnexSource? AnnexIdentity(DocRow? document) =>
        document is { IsStage: false, StageRest: false, StageNo: 0, CompanyId: > 0,
            LegalIdentity: { ActiveCard: true, AgreementId: > 0 } legal } &&
        document.CompanyId == legal.CompanyId &&
        document is ({ Kind: "main", BaseContractId: null } or { Kind: "dop", BaseContractId: > 0 })
            ? new(legal.AgreementId.Value, document.CompanyId.Value, legal.AnnexNumber, document.BaseContractId) : null;

    private static bool MatchesSource(DocRow? document, SqlKpCopySourceSnapshot.Evidence source) =>
        source.Annex is { } annex ? source.FullId is null && !source.RegularStage && AnnexIdentity(document) == annex &&
            document!.Id == source.SourceId && document.ObjectId == source.ObjectId :
        source.FullId is int full
            ? (source.RegularStage ? IsRegularStageSource(document) : IsRemainderSource(document)) &&
                document!.StageOf == full && document.Id == source.SourceId && document.ObjectId == source.ObjectId
            : !source.RegularStage && IsStandalone(document, source.ObjectId, source.SourceId);

    private static bool IsStandalone(DocRow? document, long objectId, long id) =>
        document is { Kind: "kp", IsStage: false, StageRest: false, StageNo: 0, BaseContractId: null, IsKpArchived: false,
                LegalIdentity: { AgreementId: null, AnnexNumber: "" } } &&
        document.Id == id && document.ObjectId == objectId;

    private static SqlWriteDependencyException Changed() =>
        new("Не подтверждены источник, состав объекта или результат копирования КП.");
}
