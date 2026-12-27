using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Coherent original for the existing SAFE metadata-only mode switch.
/// Preview is not an authorization; the exact evidence is checked again
/// inside the write transaction. Epoch marker is not a meta.rev dependency.</summary>
public sealed class SqlSmrModeOriginal
{
    internal SqlTotalsArticleOriginal Identity { get; }
    internal SqlTotalsArticleOriginal? OrdinaryDirectArticle { get; private init; }
    internal SqlServerSmrMode.ModeEvidence Evidence { get; }
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public SmrModeSwitchSnapshot Snapshot => Evidence.Snapshot;

    private readonly WeakReference<SqlTransaction>? writeRead;
    private SqlSmrModeOriginal(SqlTotalsArticleOriginal identity, SqlServerSmrMode.ModeEvidence evidence,
        SqlTransaction? writeRead = null)
    {
        Identity = identity; Evidence = evidence;
        if (writeRead is not null) this.writeRead = new(writeRead);
    }

    // Only the actual owned write preimage can supply a calculation to the
    // terminal decoder, never a displayed preview or detached inverse image.
    internal bool CanReuseTerminalRoots(SqlTransaction tx) =>
        writeRead is not null && writeRead.TryGetTarget(out var read) && ReferenceEquals(read,tx) &&
        tx.Connection is not null && tx.IsolationLevel==IsolationLevel.ReadCommitted &&
        Identity.Schema32Fixture && Identity.LegalOwner is {Kind:"kp",StageOf:null,CompanyId:null,AgreementId:null,BaseContractId:null,Locked:false} &&
        !Identity.StageGroup && !Identity.StageGroupAllocated && !Identity.StageHasTarget && !Identity.LegalHasActs &&
        Snapshot is {CurrentMode:"sum" or "pos",Locked:false,IsStageChild:false,StageMoney:false,
            HasActsOrPostedQuantities:false,HasLinkedSupplementaryAgreements:false,PricesThatWouldBeOverwritten:0,WorkPriceFormulasAtRisk:0} &&
        Snapshot.StoredSmrAmount==Snapshot.PositionSmrAmount && Evidence.CanonicalPositionSmr is decimal amount &&
        CanonicalMatches(Evidence.RawStored,amount) && Evidence.NativeRootProof is not null && Evidence.NativeRootMaterialProof is not null;

    internal static SqlSmrModeOriginal Read(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default, bool schema32Fixture = false, bool captureCollateral = false,
        SqlSmrModeOriginal? terminalRootSource = null,SqlSystemSmrTransferOriginal? snapshotTransferOwner=null)
    {
        var (identity, evidence, reusedOwner) = SqlServerSmrMode.ReadScopedEvidence(conn, tx, contractId, token, schema32Fixture,
            captureCollateral: captureCollateral, terminalRootSource: terminalRootSource,snapshotTransferOwner:snapshotTransferOwner);
        if (evidence.ObjectId != identity.ObjectId || !evidence.RawMode.Equals(identity.SmrMode) ||
            !evidence.RawStored.Equals(identity.Value(SqlTotalsArticle.SmrAmount)) ||
            !identity.Locked.Equals(SqlWriteValue.From(evidence.Snapshot.Locked)) ||
            evidence.RawMode.Value is not string)
            throw new SqlWriteDependencyException("Exact SMR identity or raw mode unavailable.");
        if(reusedOwner)StartupTrace.Mark("estimate_scoped_summary_work_smr_owner_reused");
        return new(identity, evidence, schema32Fixture && captureCollateral && tx.IsolationLevel==IsolationLevel.ReadCommitted ? tx : null)
        {
            // ReadScopedEvidence acquired this exact extended owner and mode
            // packet in THIS active transaction (including any verified transfer
            // reuse). No detached preview or write/terminal original can lend it.
            OrdinaryDirectArticle=schema32Fixture && !captureCollateral && terminalRootSource is null &&
                ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==IsolationLevel.Snapshot
                ? identity.DirectOrdinarySumFromMode(evidence) : null
        };
    }

    public static SqlSmrModeOriginal Capture(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return Read(conn, tx, contractId, token);
    }

    public static Task<SqlSmrModeOriginal> CaptureAsync(string connectionString, long contractId,
        CancellationToken token = default) =>
        SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => Capture(conn, tx, contractId, ct), token);

    internal static Task<SqlSmrModeOriginal> CaptureOwnedSchema32Async(string cs, string nonce, long contractId,
        CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
            (conn, tx, ct) => Read(conn, tx, contractId, ct, schema32Fixture: true), token);

    public SmrModeSwitchPlan Preview(string mode)
    {
        var plan = SmrModeSwitchPlanning.Build(Snapshot, mode);
        if (!plan.Allowed || plan.IsNoOp) return plan;
        if (Evidence.CanonicalPositionSmr is not decimal canonical ||
            !CanonicalMatches(Evidence.RawStored, canonical))
            return plan with { Allowed = false, RefusalReason = "Канонический расчёт СМР не совпадает с сохранённой суммой." };
        return plan;
    }

    internal static bool CanonicalMatches(SqlWriteValue rawStored, decimal canonical) =>
        (rawStored.Value is double stored ? Money.FromDouble(stored) : 0m) == canonical;

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach (var dependency in Identity.Dependencies([])) yield return dependency;
        SqlWriteExpectation Fact(string name, object value) =>
            new(new(SqlWriteEntity.Contract, ContractId, name), SqlWriteValue.From(value));
        yield return Fact("locked", Snapshot.Locked);
        yield return new(new(SqlWriteEntity.Contract, ContractId, "smr_amount"), Evidence.RawStored);
        yield return Fact("smr_position_sum", Snapshot.PositionSmrAmount);
        yield return Fact("smr_canonical_position_sum", Evidence.CanonicalPositionSmr!.Value);
        yield return Fact("smr_native_root_proof", Evidence.NativeRootProof ??
            throw new SqlWriteDependencyException("Exact native SMR root evidence unavailable."));
        yield return Fact("smr_reprice_count", Snapshot.PricesThatWouldBeOverwritten);
        yield return Fact("smr_formula_risk_count", Snapshot.WorkPriceFormulasAtRisk);
        yield return Fact("smr_stage_money", Snapshot.StageMoney);
        yield return Fact("smr_has_acts", Snapshot.HasActsOrPostedQuantities);
        yield return Fact("smr_has_linked_ds", Snapshot.HasLinkedSupplementaryAgreements);
    }

    internal bool SameEvidence(SqlSmrModeOriginal other) =>
        Identity.SameIdentity(other.Identity) &&
        (Evidence with { NativeCollateralProof = null, NativeRootMaterialProof = null }) == (other.Evidence with { NativeCollateralProof = null, NativeRootMaterialProof = null });

    internal bool SameCollateral(SqlSmrModeOriginal other) =>
        Evidence.NativeCollateralProof is { } proof &&
        string.Equals(proof, other.Evidence.NativeCollateralProof, StringComparison.Ordinal) &&
        Evidence.NativeRootMaterialProof is { } material &&
        string.Equals(material, other.Evidence.NativeRootMaterialProof, StringComparison.Ordinal);

    internal SqlSmrModeOriginal WithConfirmedMode(string mode) =>
        new(Identity, Evidence with { RawMode = SqlWriteValue.From(mode),
            Snapshot = Snapshot with { CurrentMode = mode } });
}

/// <summary>Conservative one-contract SAFE switch. All admitted row and
/// article writers share contract State/Structure/Membership scopes, which
/// this operation takes exclusively for the proof/commit. Other contracts
/// are not fenced by a global revision. No destructive conversions.</summary>
public sealed class SqlSmrModeCommand : ISqlWriteAdapter
{
    public const string CommandKind = "smr_mode_safe";
    public const string HistoryKind = "smr_mode_safe_history";
    internal const string FixtureKind = "fixture32_smr_mode_safe";
    internal string? FixtureNonce { get; }
    private readonly SqlSmrModeOriginal original;
    private readonly SqlWriteScopePlan scope;
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;

    internal bool MatchesReadbackOwner(SqlTotalsArticleOriginal observed) =>
        original.Identity.SameIdentity(observed);

    // A sum publication may expose the smaller direct article capability. Its
    // legal identity is intentionally absent; prove the actual extended mode
    // owner and exact article object from this same authoritative read instead.
    internal bool MatchesPublishedMode(SqlSmrModeOriginal mode, SqlTotalsArticleOriginal articles, SqlWriteAppliedChange change) =>
        MatchesReadbackOwner(mode.Identity) &&
        (ReferenceEquals(articles,mode.Identity) || ReferenceEquals(articles,mode.OrdinaryDirectArticle)) &&
        Intent.Changes is [var written] && change.Target==written.Target &&
        change.Before.Equals(written.Expected) && change.After.Equals(written.Desired) &&
        change.After.Equals(articles.SmrMode) && change.After.Equals(mode.Evidence.RawMode) &&
        change.After.Equals(SqlWriteValue.From(mode.Snapshot.CurrentMode));

    private SqlSmrModeCommand(SqlSmrModeOriginal original, SqlWriteIntent intent, string? fixtureNonce = null)
    {
        FixtureNonce = fixtureNonce;
        this.original = original;
        Intent = intent;
        scope = new(original.Identity.IdentityScopes(exclusiveContract: true)
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    public static SqlSmrModeCommand Create(SqlSmrModeOriginal original, Guid operationId, Guid session, string mode) =>
        CreateCore(original, operationId, session, mode, null);

    internal static SqlSmrModeCommand CreateOwnedSchema32(string nonce, SqlSmrModeOriginal original, Guid operationId,
        Guid session, string mode)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
        return CreateCore(original, operationId, session, mode, nonce);
    }

    private static SqlSmrModeCommand CreateCore(SqlSmrModeOriginal original, Guid operationId, Guid session, string mode,
        string? fixtureNonce)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Identity.Schema32Fixture != (fixtureNonce is not null))
            throw new ArgumentException("SMR original belongs to a different schema route.", nameof(original));
        var plan = original.Preview(mode);
        if (!plan.Allowed) throw new SqlWriteDependencyException(plan.RefusalReason ?? "Unsafe SMR mode switch.");
        return new(original, new(operationId, session, fixtureNonce is null ? CommandKind : FixtureKind,
            [new(new(SqlWriteEntity.Contract, original.ContractId, "smr_mode"),
                original.Evidence.RawMode, SqlWriteValue.From(mode))],
            original.Dependencies(), protocolEpoch: original.ProtocolEpoch), fixtureNonce);
    }

    public SqlSmrModeCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result).CreateInverse(operationId, FixtureNonce is null ? HistoryKind : FixtureKind);
        var current = original.WithConfirmedMode((string)Intent.Changes[0].Desired.Value!);
        if (!current.Preview((string)inverse.Changes[0].Desired.Value!).Allowed)
            throw new SqlWriteDependencyException("Confirmed mode switch does not have a safe inverse.");
        return new(current, inverse, FixtureNonce);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact prepared SMR intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    // Both changed modes and journaled no-ops must survive the last INSERT.
    // A nonjournaled no-op still performs no business DML or audit.
    internal bool RequiresTerminalProof => true;

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordTerminal: false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        return ApplyCore(conn, tx, intent, recordTerminal: true);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool recordTerminal)
    {
        RequireIntent(intent);
        var change = intent.Changes.Single();
        var current = SqlSmrModeOriginal.Read(conn, tx, original.ContractId, schema32Fixture: FixtureNonce is not null,
            captureCollateral: recordTerminal || !change.Expected.Equals(change.Desired));
        if (!original.SameEvidence(current))
            throw new SqlWriteDependencyException("Displayed SMR switch evidence changed; refresh preview.");
        var mode = (string)change.Desired.Value!;
        var plan = current.Preview(mode);
        if (!plan.Allowed) throw new SqlWriteDependencyException(plan.RefusalReason ?? "Unsafe SMR mode switch.");
        if (plan.IsNoOp && !recordTerminal) return new(intent, [new(change.Target, change.Expected, change.Expected)]);
        var retained = FixtureNonce is null ? null : SqlSystemSmrTransfer.ReadRetainedProof(conn, tx, current.Identity, null);
        var peers = FixtureNonce is null ? null : SqlSystemSmrTransfer.ReadPeerProof(conn, tx, current.Identity);
        var actual = plan.IsNoOp ? new SqlWriteAppliedChange(change.Target, change.Expected, change.Expected)
            : ApplyModeAndAudit(conn, tx, original.Identity, change,
            "SAFE metadata-only SMR: " + plan.CurrentMode + " → " + plan.TargetMode +
            "; work_price/work_sell/formulas/smr_amount untouched; op=" + intent.OperationId.ToString("N"));
        // Record only the exact OUTPUT receipt. It remains provisional until
        // the same bounded postimage reader proves the final business state.
        if (!actual.Before.Equals(change.Expected) || !actual.After.Equals(change.Desired))
            throw new SqlWriteDependencyException("SAFE SMR verification changed native mode or protected financial evidence.");
        var receipt = new SqlWriteReceipt(intent, [actual]);
        if (recordTerminal) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        // OUTPUT is pre-trigger. Reuse the same bounded original reader once
        // after mode UPDATE, audit and (on the executor route) journal INSERT.
        // Compare with the transaction-local preimage, not the older UI article
        // values, so unrelated committed article changes remain admissible.
        var final = SqlSmrModeOriginal.Read(conn, tx, original.ContractId, schema32Fixture: FixtureNonce is not null,
            captureCollateral: true, terminalRootSource: retained is not null && !plan.IsNoOp && current.CanReuseTerminalRoots(tx) ? current : null);
        if (!current.WithConfirmedMode(mode).SameEvidence(final) || !current.SameCollateral(final) ||
            current.Identity.TransportNote is not { } noteBefore || !noteBefore.Equals(final.Identity.TransportNote) ||
            SqlTotalsArticlePolicy.Articles.Any(article => !current.Identity.Value(article).Equals(final.Identity.Value(article))))
            throw new SqlWriteDependencyException("SAFE SMR verification changed native mode or protected financial evidence.");
        if (retained is not null && (retained != SqlSystemSmrTransfer.ReadRetainedProof(conn, tx, final.Identity, null) ||
            peers != SqlSystemSmrTransfer.ReadPeerProof(conn, tx, final.Identity)))
            throw new SqlWriteDependencyException("SAFE SMR changed retained native rows or acts after the journal.");
        return receipt;
    }

    // Shared scalar DML only: caller has already checked its own distinct
    // financial policy and owns the transaction. An unchanged mode can still
    // accompany a real system transfer; audit it without rewriting the mode.
    internal static SqlWriteAppliedChange ApplyModeAndAudit(SqlConnection conn, SqlTransaction tx,
        SqlTotalsArticleOriginal identity, SqlWriteChange change, string details)
    {
        if (change.Target != new SqlWriteTarget(SqlWriteEntity.Contract, identity.ContractId, "smr_mode") ||
            change.Expected.Value is not string old || old is not ("sum" or "pos" or "percent" or "systems") ||
            change.Desired.Value is not string mode || mode is not ("sum" or "pos" or "percent" or "systems"))
            throw new ArgumentException("Exact known SMR mode required.", nameof(change));
        var modeChanged = !change.Expected.Equals(change.Desired);
        const string update = """
            SET NOCOUNT ON;
            DECLARE @actual TABLE(before_mode nvarchar(8),after_mode nvarchar(8));
            UPDATE dbo.contracts SET smr_mode=@mode
                OUTPUT deleted.smr_mode,inserted.smr_mode INTO @actual
                WHERE id=@id AND object_id=@object AND locked=0 AND smr_mode=@old;
            IF @@ROWCOUNT<>1 THROW 51007,'SMR mode changed',1;
            """;
        const string audit = """
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                VALUES(@ts,@user,N'contract',@id,N'update',@details,@id,@object);
            IF @@ROWCOUNT<>1 THROW 51007,'SMR audit incomplete',1;
            """;
        using var cmd = new SqlCommand(modeChanged ? update + audit + "SELECT before_mode,after_mode FROM @actual;" : audit, conn, tx);
        if (modeChanged)
        {
            cmd.Parameters.Add("@mode", SqlDbType.NVarChar, 8).Value = mode;
            cmd.Parameters.Add("@old", SqlDbType.NVarChar, 8).Value = old;
        }
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = identity.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = identity.ObjectId;
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        if (!modeChanged)
        {
            cmd.ExecuteNonQuery();
            return new(change.Target, change.Expected, change.Expected);
        }
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidDataException("Missing SMR receipt.");
        var actual = new SqlWriteAppliedChange(change.Target, SqlWriteValue.From(r.GetString(0)), SqlWriteValue.From(r.GetString(1)));
        if (r.Read() || r.NextResult()) throw new InvalidDataException("Ambiguous SMR receipt.");
        return actual;
    }
}
