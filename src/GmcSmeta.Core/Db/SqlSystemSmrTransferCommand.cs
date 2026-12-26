using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>Exact SMR system original for the existing transfer and owned
/// direct scalar route. Transfer captures only systems with eligible work_sell;
/// direct capture is one unsigned schema32 system, including verified legal
/// and stage owners, in the systems mode.</summary>
public sealed class SqlSystemSmrTransferOriginal
{
    internal SqlTotalsArticleOriginal Identity { get; }
    internal IReadOnlyList<SqlSystemSmrTransfer.Entry> Entries { get; }
    internal long? DirectSystemId { get; }
    internal string? UntargetedAmountProof { get; }
    internal string? SourceProof { get; }
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public int Systems => Entries.Count;
    public decimal Total => decimal.Round(Entries.Sum(e => e.Amount), 2);

    private readonly WeakReference<SqlTransaction>? snapshotRead;
    private SqlSystemSmrTransferOriginal(SqlTotalsArticleOriginal identity, IReadOnlyList<SqlSystemSmrTransfer.Entry> entries,
        long? directSystemId, string? untargetedAmountProof, string? sourceProof,SqlTransaction? snapshotRead=null)
    {
        Identity = identity;
        Entries = Array.AsReadOnly(entries.OrderBy(e => e.Id).ToArray());
        DirectSystemId = directSystemId;
        UntargetedAmountProof = untargetedAmountProof;
        SourceProof = sourceProof;
        if(snapshotRead is not null)this.snapshotRead=new(snapshotRead);
        if (directSystemId is not null && (Entries.Count != 1 || Entries[0].Id != directSystemId ||
            Entries[0].DirectName is null))
            throw new ArgumentException("Exact direct system original required.");
    }

    internal static SqlSystemSmrTransferOriginal Read(SqlConnection conn, SqlTransaction tx,
        long contractId, CancellationToken token = default, bool schema32Fixture = false, bool includeTransportNote = false,
        long? directSystemId = null, bool legalDirect = false, bool captureUntargetedAmounts = false,
        SqlSystemSmrTransferOriginal? verifiedAggregate = null,bool captureModeOwner=false,SqlSystemSmrTransferOriginal? readbackAggregate=null)
    {
        var (identity, entries, proof, source) = SqlSystemSmrTransfer.ReadScoped(conn, tx, contractId, token, schema32Fixture,
            includeTransportNote, directSystemId, legalDirect, captureUntargetedAmounts, verifiedAggregate, readbackAggregate);
        return new(identity, entries, directSystemId, proof, source,
            captureModeOwner && schema32Fixture && directSystemId is null && !legalDirect && !captureUntargetedAmounts && verifiedAggregate is null && readbackAggregate is null &&
            tx.IsolationLevel==System.Data.IsolationLevel.Snapshot ? tx : null);
    }

    // Both ordinary read-only SMR roles use SmrOwnerSql and the same native
    // decoder. A displayed transfer from another cut, any direct system or
    // write/terminal original cannot supply the mode reader's owner.
    internal SqlTotalsArticleOriginal? ModeOwnerIn(SqlConnection conn,SqlTransaction tx,long contractId) =>
        snapshotRead is not null && snapshotRead.TryGetTarget(out var read) && ReferenceEquals(read,tx) &&
        ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==System.Data.IsolationLevel.Snapshot &&
        ContractId==contractId && DirectSystemId is null && SourceProof is not null &&
        Identity is {Schema32Fixture:true,LegalOwner:{Kind:"kp",CompanyId:null,AgreementId:null,BaseContractId:null,
            StageOf:null,AnnexNumber:"",Locked:false},Locked.Value:false,SmrMode.Value:"sum" or "pos",
            StageGroup:false,StageGroupAllocated:false,StageHasTarget:false,LegalHasActs:false}
        ? Identity.WithoutTransportNoteForMode() : null;

    public static SqlSystemSmrTransferOriginal Capture(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return Read(conn, tx, contractId, token);
    }

    public static Task<SqlSystemSmrTransferOriginal> CaptureAsync(string connectionString, long contractId,
        CancellationToken token = default) =>
        SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => Capture(conn, tx, contractId, ct), token);

    internal static Task<SqlSystemSmrTransferOriginal> CaptureOwnedSchema32Async(string cs, string nonce, long contractId,
        CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
            (conn, tx, ct) => Read(conn, tx, contractId, ct, schema32Fixture: true), token);

    internal static bool SupportsDirectOwner(SqlSectionIdentity owner) =>
        owner.Schema32Fixture && !owner.Locked && (owner switch
        {
            { Kind: "kp", StageOf: null } => true,
            { Kind: "kp", StageOf: > 0, ParentKind: "kp" or "main" or "dop" } => true,
            { Kind: "main", StageOf: null, AgreementId: > 0, BaseContractId: null } => true,
            { Kind: "dop", StageOf: null, AgreementId: > 0, BaseContractId: > 0 } => true,
            _ => false
        });

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach (var dependency in Identity.Dependencies([])) yield return dependency;
        yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), Identity.Locked);
        if (DirectSystemId is long system)
        {
            var entry = Entries.Single();
            yield return new(new(SqlWriteEntity.Contract, ContractId, "smr_mode"), Identity.SmrMode);
            yield return new(new(SqlWriteEntity.System, system, "contract_id"), SqlWriteValue.From(ContractId));
            yield return new(new(SqlWriteEntity.System, system, "parent_id"), SqlWriteValue.From(entry.DirectParent));
            yield return new(new(SqlWriteEntity.System, system, "name"), entry.DirectName!);
            yield return new(new(SqlWriteEntity.System, system, "stage_sys_src"), SqlWriteValue.From(entry.DirectStageSource));
            yield break;
        }
        foreach (var entry in Entries)
            yield return new(new(SqlWriteEntity.System, entry.Id, "smr_transfer_amount"), SqlWriteValue.From(entry.Amount));
        if (SourceProof is not null)
            yield return new(new(SqlWriteEntity.Contract, ContractId, "smr_transfer_source"), SqlWriteValue.From(SourceProof));
    }

    private static bool OrdinaryTransferOwner(SqlTotalsArticleOriginal owner,string mode) =>
        owner is {Schema32Fixture:true,LegalOwner:{Kind:"kp",CompanyId:null,AgreementId:null,BaseContractId:null,
            StageOf:null,AnnexNumber:"",Locked:false},Locked.Value:false,
            StageGroup:false,StageGroupAllocated:false,StageHasTarget:false,LegalHasActs:false} && owner.SmrMode.MatchesNative(mode);

    internal static bool OrdinarySystemsOwner(SqlTotalsArticleOriginal owner) => OrdinaryTransferOwner(owner,"systems");
    internal bool OrdinaryDisplayAggregate(string mode) => mode is ("sum" or "systems") && DirectSystemId is null &&
        SourceProof is not null && Entries.Count>0 && OrdinaryTransferOwner(Identity,mode);
    internal bool OrdinarySystemsAggregate => OrdinaryDisplayAggregate("systems");

    // Independent company readback is a separate existing authority. It is
    // not the no-company owner and does not authorize quantity/plan writes.
    internal static bool CompanySystemsOwner(SqlTotalsArticleOriginal owner) =>
        SqlTotalsArticleCommand.CompanyClientReadback(owner) &&
        owner is {SmrMode.Value:"systems",LegalOwner:{Form:"" or "kp",AnnexNumber:""}};

    internal bool CompanySystemsAggregate => DirectSystemId is null && SourceProof is not null &&
        Entries.Count>0 && CompanySystemsOwner(Identity);

    internal bool ReadbackSystemsAggregate => OrdinarySystemsAggregate || CompanySystemsAggregate;
    internal bool MatchesReadbackSystemsOwner(SqlTotalsArticleOriginal current) =>
        Identity.SameIdentity(current) && (OrdinarySystemsAggregate && OrdinarySystemsOwner(current) ||
            CompanySystemsAggregate && CompanySystemsOwner(current));

    internal bool SameSource(SqlSystemSmrTransferOriginal other)
    {
        if (!Identity.SameIdentity(other.Identity) || DirectSystemId != other.DirectSystemId ||
            Entries.Count != other.Entries.Count || SourceProof != other.SourceProof) return false;
        for (var i = 0; i < Entries.Count; i++)
            if (Entries[i].Id != other.Entries[i].Id || Entries[i].Amount != other.Entries[i].Amount ||
                Entries[i].DirectParent != other.Entries[i].DirectParent || Entries[i].DirectStageSource != other.Entries[i].DirectStageSource ||
                !Equals(Entries[i].DirectName, other.Entries[i].DirectName))
                return false;
        if (DirectSystemId is not null && !Identity.SmrMode.Equals(other.Identity.SmrMode)) return false;
        return true;
    }
}

/// <summary>Shared native system SMR writer. Aggregate transfer owns mode
/// and calculated values with exclusive contract fences; owned direct edits
/// own only one system field. Both use the same executor, receipt and inverse.</summary>
public sealed class SqlSystemSmrTransferCommand : ISqlWriteAdapter
{
    public const string CommandKind = "smr_system_transfer";
    public const string HistoryKind = "smr_system_transfer_history";
    internal const string FixtureKind = "fixture32_smr_system_transfer";
    internal string? FixtureNonce { get; }
    private readonly SqlSystemSmrTransferOriginal original;
    private readonly SqlWriteScopePlan scope;
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;
    internal long? DirectSystemId => original.DirectSystemId;
    internal bool OwnsTransferDisplay(SqlSystemSmrTransferOriginal source) => ReferenceEquals(source,original);
    internal bool IsLegalDirect => DirectSystemId is not null && original.Identity.LegalOwner is { Kind: "main" or "dop" };

    private SqlSystemSmrTransferCommand(SqlSystemSmrTransferOriginal original, SqlWriteIntent intent, string? fixtureNonce = null)
    {
        FixtureNonce = fixtureNonce;
        this.original = original;
        Intent = intent;
        // A transfer owns the dependent aggregate; a direct scalar edit
        // retains the shared owner fences and only its exact system field.
        var identityScopes = original.Identity.IdentityScopes(exclusiveContract: DirectSystemId is null);
        if (IsLegalDirect && original.Identity.LegalOwner?.AgreementId is long agreement)
            // This legal write proves the base and selected-system aggregate;
            // two related writes cannot hold competing exact system locks.
            identityScopes = identityScopes.Append(new(new(SqlWriteEntity.Agreement, agreement,
                SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        scope = new(identityScopes
            .Concat(original.Entries.Select(e =>
                new SqlWriteScopeRequest(new(SqlWriteEntity.System, e.Id, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared)))
            .Concat(DirectSystemId is long system
                ? new[] { new SqlWriteScopeRequest(new(SqlWriteEntity.System, system, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared) }
                : Array.Empty<SqlWriteScopeRequest>())
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    public static SqlSystemSmrTransferCommand Create(SqlSystemSmrTransferOriginal original,
        Guid operationId, Guid session, Guid atomicGroupId) =>
        CreateCore(original, operationId, session, atomicGroupId, null);

    internal static SqlSystemSmrTransferCommand CreateOwnedSchema32(string nonce, SqlSystemSmrTransferOriginal original,
        Guid operationId, Guid session, Guid atomicGroupId)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
        return CreateCore(original, operationId, session, atomicGroupId, nonce);
    }

    private static SqlSystemSmrTransferCommand CreateCore(SqlSystemSmrTransferOriginal original,
        Guid operationId, Guid session, Guid atomicGroupId, string? fixtureNonce)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Identity.Schema32Fixture != (fixtureNonce is not null))
            throw new ArgumentException("SMR transfer original belongs to a different schema route.", nameof(original));
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        if (original.DirectSystemId is not null)
            throw new ArgumentException("Direct system originals cannot authorize an aggregate transfer.", nameof(original));
        if (original.Entries.Count == 0) throw new SqlWriteDependencyException("В «Сводной» нет рассчитанных цен СМР для переноса.");
        var noOp = original.Identity.SmrMode.Equals(SqlWriteValue.From("systems")) &&
            original.Entries.All(SqlSystemSmrTransfer.LegacyUnchanged);
        var changes = original.Entries.Select(e => new SqlWriteChange(
            new(SqlWriteEntity.System, e.Id, "smr_amount"), e.Original,
            noOp ? e.Original : SqlWriteValue.From((double)e.Amount)))
            .Append(new(new(SqlWriteEntity.Contract, original.ContractId, "smr_mode"),
                original.Identity.SmrMode, SqlWriteValue.From("systems")));
        return new(original, new(operationId, session, fixtureNonce is null ? CommandKind : FixtureKind,
            changes, original.Dependencies(), atomicGroupId, original.ProtocolEpoch), fixtureNonce);
    }

    // Use the existing admitted system-amount adapter, not a second writer,
    // queue or protocol kind. The one-target intent has no mode change.
    internal static SqlSystemSmrTransferCommand CreateOwnedDirect(string nonce, SqlSystemSmrTransferOriginal original,
        Guid operationId, Guid session, decimal? amount)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!Guid.TryParseExact(nonce, "N", out _) || !original.Identity.Schema32Fixture ||
            original.DirectSystemId is not long id || !original.Identity.Locked.Equals(SqlWriteValue.From(false)) ||
            !original.Identity.SmrMode.Equals(SqlWriteValue.From("systems")) ||
            (original.Identity.LegalOwner is { } legal &&
             !SqlSystemSmrTransferOriginal.SupportsDirectOwner(legal)))
            throw new SqlWriteDependencyException("Exact owned unsigned system-mode original required.");
        var change = new SqlWriteChange(new(SqlWriteEntity.System, id, "smr_amount"),
            original.Entries.Single().Original, SqlTotalsArticlePolicy.Prepare(amount));
        return new(original, new(operationId, session, FixtureKind, [change],
            original.Dependencies(), protocolEpoch: original.ProtocolEpoch), nonce);
    }

    public SqlSystemSmrTransferCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
        => new(original, SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result)
            .CreateInverse(operationId, FixtureNonce is null ? HistoryKind : FixtureKind), FixtureNonce);

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact prepared system transfer intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordReceipt: false);

    internal SqlWriteReceipt ApplyAndRecordDirect(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        if (DirectSystemId is null)
            throw new ArgumentException("Exact direct system amount required.");
        return ApplyCore(conn, tx, intent, recordReceipt: true);
    }

    internal SqlWriteReceipt ApplyAndRecordBulk(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        if (DirectSystemId is not null)
            throw new ArgumentException("Aggregate system transfer required.");
        return ApplyCore(conn, tx, intent, recordReceipt: true);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        bool recordReceipt)
    {
        RequireIntent(intent);
        var current = SqlSystemSmrTransferOriginal.Read(conn, tx, original.ContractId,
            schema32Fixture: FixtureNonce is not null, directSystemId: DirectSystemId, legalDirect: IsLegalDirect,
            captureUntargetedAmounts: DirectSystemId is null);
        var retained = FixtureNonce is null ? null : SqlSystemSmrTransfer.ReadRetainedProof(conn, tx, current.Identity, DirectSystemId);
        var peers = FixtureNonce is null ? null : SqlSystemSmrTransfer.ReadPeerProof(conn, tx, current.Identity);
        if (DirectSystemId is not null)
        {
            var directReceipt = ApplyDirect(conn, tx, intent, current, recordReceipt);
            RequirePreservation();
            return directReceipt;
        }
        if (!original.SameSource(current))
            throw new SqlWriteDependencyException("Calculated system SMR or membership changed; refresh preview.");
        var amounts = current.Entries.ToDictionary(e => e.Id, e => e.Original);
        var mode = intent.Changes.Single(c => c.Target.Entity == SqlWriteEntity.Contract);
        if (!current.Identity.SmrMode.Equals(mode.Expected))
            throw new SqlWriteConflictException(new(mode.Target, mode.Expected, current.Identity.SmrMode, mode.Desired, false));
        var writes = new List<SqlSystemSmrTransfer.Change>(amounts.Count);
        var actual = new List<SqlWriteAppliedChange>(intent.Changes.Count);
        foreach (var change in intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.System))
        {
            if (!amounts.TryGetValue(change.Target.Id, out var before))
                throw new SqlWriteDependencyException("Transfer system membership changed.");
            if (!before.Equals(change.Expected))
                throw new SqlWriteConflictException(new(change.Target, change.Expected, before, change.Desired, false));
            if (before.Equals(change.Desired)) actual.Add(new(change.Target, before, before));
            else writes.Add(new(change.Target.Id, before, change.Desired));
        }
        if (writes.Count != 0) actual.AddRange(SqlSystemSmrTransfer.Apply(conn, tx, original.ContractId, writes));
        var changed = writes.Count != 0 || !mode.Expected.Equals(mode.Desired);
        if (changed)
            actual.Add(SqlSmrModeCommand.ApplyModeAndAudit(conn, tx, current.Identity, mode,
                "SMR system transfer (" + original.Systems + "); " + intent.Kind +
                "; op=" + intent.OperationId.ToString("N")));
        else
            actual.Add(new(mode.Target, mode.Expected, mode.Expected));
        var receipt = new SqlWriteReceipt(intent, actual);
        if (recordReceipt)
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);

        // OUTPUT precedes AFTER triggers, including those on the receipt.
        // Reuse the changed write's verification after the last INSERT.
        // A journaled no-op must also prove that INSERT changed nothing.
        if (changed || recordReceipt)
        {
            // The owned aggregate's complete retained proof contains every
            // system membership and raw source operand. Verify it and the
            // independent KS/legal witness after the last write, before reusing
            // the unchanged calculated amounts. Read actual system values and
            // owner identity; legacy adapters retain their original full read.
            RequirePreservation();
            var final = SqlSystemSmrTransferOriginal.Read(conn, tx, original.ContractId,
                schema32Fixture: FixtureNonce is not null, captureUntargetedAmounts: true,
                verifiedAggregate: retained is not null ? current : null);
            if (current.UntargetedAmountProof is null ||
                !StringComparer.Ordinal.Equals(current.UntargetedAmountProof, final.UntargetedAmountProof))
                throw new SqlWriteDependencyException("SMR transfer verification changed an untargeted system amount or membership.");
            if (!current.SameSource(final) || !final.Identity.SmrMode.Equals(mode.Desired) ||
                SqlTotalsArticlePolicy.Articles.Any(article => !current.Identity.Value(article).Equals(final.Identity.Value(article))))
                throw new SqlWriteDependencyException("SMR transfer verification changed source, mode or unrelated articles.");
            var finalAmounts = final.Entries.ToDictionary(entry => entry.Id, entry => entry.Original);
            if (actual.Any(change => change.Target.Entity == SqlWriteEntity.System &&
                (!finalAmounts.TryGetValue(change.Target.Id, out var value) || !value.Equals(change.After))))
                throw new SqlWriteDependencyException("SMR transfer verification changed a selected system amount.");
        }
        else RequirePreservation();
        return receipt;

        void RequirePreservation()
        {
            if (retained is null) return;
            if (retained != SqlSystemSmrTransfer.ReadRetainedProof(conn, tx, current.Identity, DirectSystemId) ||
                peers != SqlSystemSmrTransfer.ReadPeerProof(conn, tx, current.Identity))
                throw new SqlWriteDependencyException("Связанные строки, КС или финансовые данные изменились при сохранении СМР.");
        }
    }

    private SqlWriteReceipt ApplyDirect(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        SqlSystemSmrTransferOriginal current, bool recordReceipt)
    {
        if (!original.SameSource(current))
            throw new SqlWriteDependencyException("System identity, mode or membership changed.");
        var change = intent.Changes.Single();
        var entry = current.Entries.Single();
        if (change.Target != new SqlWriteTarget(SqlWriteEntity.System, entry.Id, "smr_amount"))
            throw new ArgumentException("Exact direct system target required.");
        if (!entry.Original.Equals(change.Expected))
            throw new SqlWriteConflictException(new(change.Target, change.Expected, entry.Original, change.Desired, true));
        var unchanged = change.Expected.Equals(change.Desired);
        if (unchanged && !recordReceipt)
            return new(intent, [new(change.Target, entry.Original, entry.Original)]);
        IReadOnlyList<SqlWriteAppliedChange> actual;
        if (unchanged)
            actual = [new(change.Target, entry.Original, entry.Original)];
        else
        {
            actual = SqlSystemSmrTransfer.Apply(conn, tx, original.ContractId,
                [new(entry.Id, entry.Original, change.Desired)]);
            // The shared no-op mode audit writes only the audit record, never the
            // contract mode. It is not a second change in the system-only receipt.
            var mode = new SqlWriteChange(new(SqlWriteEntity.Contract, original.ContractId, "smr_mode"),
                current.Identity.SmrMode, current.Identity.SmrMode);
            _ = SqlSmrModeCommand.ApplyModeAndAudit(conn, tx, current.Identity, mode,
                "System SMR amount #" + entry.Id + "; op=" + intent.OperationId.ToString("N"));
        }
        var receipt = new SqlWriteReceipt(intent, actual);
        // Verify after the last INSERT (including journal triggers) and before
        // COMMIT. Changed writes reuse the existing post-audit read; a no-op
        // also needs terminal evidence if its operation receipt was recorded.
        if (recordReceipt)
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        var final = SqlSystemSmrTransferOriginal.Read(conn, tx, original.ContractId,
            schema32Fixture: true, directSystemId: DirectSystemId, legalDirect: IsLegalDirect);
        if (!current.SameSource(final) ||
            !final.Entries.Single().Original.Equals(change.Desired) ||
            current.Identity.TransportNote is not { } noteBefore ||
            !noteBefore.Equals(final.Identity.TransportNote) ||
            // Compare the actual transaction preimage, never the displayed
            // discount. A prior independent discount edit must remain valid.
            entry.DirectDiscount is not { } discountBefore ||
            !discountBefore.Equals(final.Entries.Single().DirectDiscount) ||
            // Metadata is collateral transaction evidence, not the displayed CAS.
            // A prior independent change to order/heading/source number is valid.
            entry.DirectSystemMetadata is not { } metadataBefore ||
            !metadataBefore.Equals(final.Entries.Single().DirectSystemMetadata) ||
            (IsLegalDirect && (entry.LegalFinancialCollateral is not { } legalMoney ||
                final.Entries.Single().LegalFinancialCollateral != legalMoney)) ||
            SqlTotalsArticlePolicy.Articles.Any(article =>
                !current.Identity.Value(article).Equals(final.Identity.Value(article))))
            throw new SqlWriteDependencyException("Direct system amount verification changed identity, amount or unrelated articles.");
        return receipt;
    }

    // Only the actual owned, confirmed aggregate receipt can retain its
    // calculated source amounts across Snapshots. The native source digest
    // and selected system postimages are still read in the new Snapshot.
    internal bool CanReuseConfirmedAggregate(string nonce,SqlWriteFeedCursor cursor,Guid session,SqlWriteReceipt receipt) =>
        FixtureNonce==nonce && original.ReadbackSystemsAggregate && session!=Guid.Empty &&
        !cursor.IsPartial && cursor.ProtocolEpoch==original.ProtocolEpoch && Intent.ProtocolEpoch==cursor.ProtocolEpoch &&
        Intent.ClientSessionId==session && receipt.ClientSessionId==session &&
        receipt.OperationId==Intent.OperationId && receipt.RequestFingerprint==Intent.RequestFingerprint &&
        receipt.GeneratedIdentity is null && Intent.AtomicGroupId is not null &&
        receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) &&
        receipt.Changes.Count==original.Entries.Count+1 &&
        receipt.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Contract,original.ContractId,"smr_mode") &&
            c.Before.MatchesNative("systems") && c.After.MatchesNative("systems"));

    internal SqlSystemSmrTransferOriginal? TryReadConfirmedAggregate(SqlConnection conn,SqlTransaction tx,long contractId,
        SqlWriteFeedCursor cursor,CancellationToken ct,SqlWriteReceipt receipt,string nonce,Guid session)
    {
        if(contractId!=original.ContractId || tx.IsolationLevel!=System.Data.IsolationLevel.Snapshot ||
            !CanReuseConfirmedAggregate(nonce,cursor,session,receipt))return null;
        try
        {
            var current=SqlSystemSmrTransferOriginal.Read(conn,tx,contractId,ct,schema32Fixture:true,readbackAggregate:original);
            var selected=current.Entries.ToDictionary(e=>new SqlWriteTarget(SqlWriteEntity.System,e.Id,"smr_amount"),e=>e.Original);
            if(original.SameSource(current) && receipt.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.System).All(
                c=>selected.TryGetValue(c.Target,out var value) && value.Equals(c.After)))return current;
        }
        catch(SqlWriteDependencyException) { /* source/owner drift uses the original complete reader */ }
        return null;
    }
    internal bool MatchesReadbackScope(SqlSystemSmrTransferOriginal current) =>
        original.SameSource(current);

    // Reuse the already confirmed transfer's exact targets and the existing
    // complete system terms packet. No new writer or amount calculation.
    // Complete legal, stage-child and linked direct readers remain authoritative.
    // The existing all-owner aggregate preservation also proves the ordinary
    // nonfixed linked parent when its native client model is retained.
    internal SqlFinancialGraphOriginal? AdvanceOwnSystemReadback(string nonce,SqlFinancialGraphOriginal retained,
        SqlSectionIdentity currentOwner,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        SqlWriteReceipt own,Guid session,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> structural,
        EstimateDocument fresh,Func<SqlLinkedFinancialGraph.Snapshot,bool> termsCurrent,
        SqlSystemSmrTransferOriginal? currentSystem=null,Func<IReadOnlySet<long>?>? companyQuantitiesCurrent=null)
    {
        var owner=retained.Identity;var graph=retained.Graph;
        bool company=owner.CompanyId is >0;
        var linkedModel=DirectSystemId is null && !company && graph.HasOtherContract &&
            retained.ClientStageMoney?.Owns(graph)==true ? retained.ClientStageMoney : null;
        bool linked=linkedModel is not null;
        IReadOnlyList<SqlWriteTarget>? leafSystemAmounts=null;
        if(linked && (currentSystem is null || !original.SameSource(currentSystem) || currentSystem.Identity.LegalOwner!=owner ||
            !original.Identity.StageGroup || original.Identity.StageGroupAllocated || original.Identity.StageHasTarget ||
            currentSystem.Identity.StageGroupAllocated || currentSystem.Identity.StageHasTarget || currentSystem.Identity.LegalHasActs ||
            original.SourceProof is null || currentSystem.SourceProof!=original.SourceProof ||
            currentSystem.Entries.Count+1!=structural.Count || currentSystem.Entries.Any(e=>!structural.TryGetValue(
                new(SqlWriteEntity.System,e.Id,"smr_amount"),out var value) || !e.Original.Equals(value))))return null;
        // The same native terminal adapter readback covers the company direct
        // and aggregate writers. Aggregate additionally owns the entire exact
        // calculated transfer source digest and every selected system amount.
        // Company quantity/plan authorization remains a fresh independent read.
        if(company && (currentSystem is null || !original.SameSource(currentSystem) || currentSystem.Identity.LegalOwner!=owner ||
            !SqlTotalsArticleCommand.CompanyClientReadback(original.Identity) ||
            !SqlTotalsArticleCommand.CompanyClientReadback(currentSystem.Identity) ||
            retained.IndependentCompanyQuantities is null || companyQuantitiesCurrent is null ||
            (DirectSystemId is long companySystem ? currentSystem.Entries is not [var nativeEntry] || nativeEntry.Id!=companySystem :
                original.SourceProof is null || currentSystem.SourceProof!=original.SourceProof ||
                currentSystem.Entries.Count+1!=structural.Count) ||
            currentSystem.Entries.Any(e=>!structural.TryGetValue(new(SqlWriteEntity.System,e.Id,"smr_amount"),out var value) ||
                !e.Original.Equals(value))))return null;
        if(FixtureNonce!=nonce || retained.FixtureNonce!=nonce || !retained.EstimateCells ||
            retained.SummaryLink is not null || retained.HistoricalSale is not null || retained.AddressedPurchases is not null ||
            (!company && retained.IndependentCompanyQuantities is not null) || owner!=currentOwner ||
            original.Identity.LegalOwner!=owner ||
            owner is not {Schema32Fixture:true,Kind:"kp",StageOf:null,Locked:false,CompanyId:null or >0,AgreementId:null,BaseContractId:null} ||
            original.Identity.StageGroupAllocated || original.Identity.LegalHasActs ||
            owner.ProtocolEpoch!=floor.ProtocolEpoch || Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
            graph.OwnerId!=owner.ContractId || !linked &&
                (leafSystemAmounts=SqlLinkedFinancialGraph.OwnUnlinkedSystemAmountTargets(graph,owner)) is null ||
            fresh.ContractId!=owner.ContractId || fresh.Form!=owner.Form || fresh.Locked ||
            fresh.MoneyFromStages || fresh.SmrMode is not ("systems" or "sum" or "pos" or "percent") || session==Guid.Empty ||
            Intent.ClientSessionId!=session || own.ClientSessionId!=session ||
            own.OperationId!=Intent.OperationId || own.RequestFingerprint!=Intent.RequestFingerprint ||
            own.GeneratedIdentity is not null || structural.Count!=own.Changes.Count ||
            !own.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) ||
            floor.IsPartial || page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(floor) ||
            page.Notifications is not [var notification] || !page.ContainsNotificationAfter(floor,notification) ||
            notification.OperationId!=own.OperationId || notification.ClientSessionId!=session ||
            notification.RequestFingerprint!=own.RequestFingerprint) return null;
        var changes=new List<SqlWriteChange>();
        foreach(var delta in own.Changes)
        {
            if(!graph.Cells.TryGetValue(delta.Target,out var before) || !before.Equals(delta.Before) ||
                !structural.TryGetValue(delta.Target,out var terminal) || !terminal.Equals(delta.After)) return null;
            if(delta.Target.Entity==SqlWriteEntity.System)
            {
                if(delta.Target.Field!="smr_amount" ||
                    !graph.Cells.TryGetValue(new(SqlWriteEntity.System,delta.Target.Id,"contract_id"),out var sectionOwner) ||
                    !sectionOwner.MatchesNative(owner.ContractId) ||
                    delta.Before.Value is not (null or double) || delta.After.Value is not (null or double))return null;
            }
            else if(DirectSystemId is not null || delta.Target!=new SqlWriteTarget(SqlWriteEntity.Contract,owner.ContractId,"smr_mode") ||
                !delta.After.MatchesNative(fresh.SmrMode) ||
                fresh.SmrMode!="systems" && !delta.Before.MatchesNative("systems"))return null;
            if(!delta.Before.Equals(delta.After))changes.Add(new(delta.Target,delta.Before,delta.After));
        }
        if(changes.Count==0 || !changes.Select(c=>c.Target).SequenceEqual(notification.Targets))return null;
        // The standalone guard above already excluded acts/linked owners and
        // collected the exact system targets. These receipt changes have no
        // sale/work effects to compute. Keep the same immutable graph cells,
        // not a full clone and a needless ActLine lookup for a bulk transfer.
        bool sparseSystems=!linked && changes.Count>2;
        var projected=changes.Count<=2 ? graph.ProjectCells(changes) :
            sparseSystems ? graph.ProjectSystemAmounts(changes) :
            SqlLinkedFinancialGraph.Project(graph,changes,false,false,[]);
        if(!projected.Cells.TryGetValue(new(SqlWriteEntity.Contract,owner.ContractId,"smr_mode"),out var mode) ||
            !mode.MatchesNative(fresh.SmrMode))return null;
        var systems=linked ? projected.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.System,Field:"smr_amount"} &&
            projected.Cells.GetValueOrDefault(new(SqlWriteEntity.System,p.Key.Id,"contract_id"))?.MatchesNative(owner.ContractId)==true)
            .Select(p=>p.Value).ToArray() : leafSystemAmounts!.Select(target=>projected.Cells[target]).ToArray();
        if(systems.Length!=fresh.Systems || systems.Any(value=>value.Value is not (null or double)))return null;
        var sum=systems.Sum(value=>value.Value is double amount ? Money.FromDouble(amount) : 0m);
        if(linked)
        {
            // Every own physical operand/order still agrees with the actual
            // document read. Related native positions were protected by the
            // aggregate's existing full pre/post-journal witness; unlike a
            // selected-system write, that witness spans the whole stage group.
            if(currentSystem is null || !MatchesInverseClientTotals(projected,currentSystem.Identity,fresh,sum,linkedModel) ||
                !termsCurrent(projected) || linkedModel!.AfterOwnSystemReadback(graph,projected,fresh) is not {} retainedModel)return null;
            return retained with {Graph=projected,ClientStageMoney=retainedModel};
        }
        if(fresh.SmrMode=="systems" ? fresh.Totals.Smr!=Totals.SmrForMode("systems",fresh.Totals.Materials,0m,sum,0m,0m) :
            DirectSystemId is not null || currentSystem is null || original.SourceProof is null || !original.SameSource(currentSystem) ||
            !currentSystem.Identity.SmrMode.MatchesNative(fresh.SmrMode) ||
            !MatchesInverseClientTotals(projected,currentSystem.Identity,fresh,sum))return null;
        if(!termsCurrent(projected))return null;
        if(!company)
        {
            if(sparseSystems)StartupTrace.Mark("system_smr_terminal_sparse_projection");
            return retained with {Graph=projected};
        }
        var freshQuantities=companyQuantitiesCurrent!();
        // The native graph alone cannot authorize company quantity/plan writes.
        // Match the exact same independent membership using its existing reader.
        if(freshQuantities is null || !retained.IndependentCompanyQuantities!.SetEquals(freshQuantities))return null;
        if(sparseSystems)StartupTrace.Mark("system_smr_terminal_sparse_projection");
        return retained with {Graph=projected,IndependentCompanyQuantities=freshQuantities};
    }

    // Undo of an aggregate transfer can restore a non-system SMR mode. The
    // already authoritative KP read supplies the actual native roots; compare
    // those raw operands to the retained graph and use the canonical ClientBasis
    // accumulator, including positional work and exact row-rounding proof.
    private static bool MatchesInverseClientTotals(SqlLinkedFinancialGraph.Snapshot graph,SqlTotalsArticleOriginal article,
        EstimateDocument fresh,decimal systemSum,LinkedStageClientMoney? linkedModel=null)
    {
        if(fresh.RoundRows is not bool round || graph.RowRounding(fresh.Form) is not {} rounding ||
            rounding.Rule==TagRules.RoundRowsRule.Malformed || rounding.Effective!=round || fresh.RowRounding!=rounding ||
            fresh.FormRuleEvidence is not {} evidence || fresh.Totals.Id!=graph.OwnerId || fresh.Totals.Kind!="kp" ||
            fresh.Totals.Form!=fresh.Form || fresh.Totals.Positions!=fresh.PositionsInOrder.Count ||
            fresh.NativePositionOrders is not {} nativeOwners || nativeOwners.Count!=fresh.PositionsInOrder.Count ||
            !graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,graph.OwnerId,"material_tag_id"),out var tag))return false;
        // The exact tag JSON from both authoritative native packets, not only
        // equal effective rounding. NULL tag is distinct from a missing row.
        if(tag.Value is null ? evidence.Present || evidence.Raw is not null :
            !evidence.Present || tag.Value is not long tagId ||
            graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Tag,tagId,"rules"))?.MatchesNative(evidence.Raw)!=true)return false;
        var enabled=new HashSet<string>(StringComparer.Ordinal);
        if(TagRules.ParseRoundRows(evidence.Raw,enabled)!=rounding || enabled.Contains("vat_top")!=fresh.VatTop)return false;
        decimal? Term(SqlTotalsArticle kind)
        {
            var value=article.Value(kind);
            return graph.Cells.TryGetValue(article.Target(kind),out var raw) && raw.Equals(value) && value.Value is (null or double)
                ? value.Value is double n?Money.FromDouble(n):0m : null;
        }
        if(Term(SqlTotalsArticle.SmrAmount) is not decimal smr || Term(SqlTotalsArticle.SmrPercent) is not decimal percent ||
            Term(SqlTotalsArticle.TransportAmount) is not decimal transport || Term(SqlTotalsArticle.PnrAmount) is not decimal pnr)return false;
        var ownerSystems=graph.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.System,Field:"contract_id"} &&
            p.Value.MatchesNative(graph.OwnerId)).Select(p=>p.Key.Id).ToHashSet();
        var ids=graph.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"system_id"} &&
            (linkedModel is null || p.Value.Value is long system && ownerSystems.Contains(system))).Select(p=>p.Key.Id).ToHashSet();
        if(ids.Count!=fresh.PositionsInOrder.Count)return false;
        var rows=new List<Totals.ClientRow>();
        foreach(var row in fresh.PositionsInOrder)
        {
            SqlWriteValue? Raw(string field)=>graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Position,row.Id,field));
            bool NativeId(string field,long? expected)=>Raw(field) is {} cell && (expected is null ? cell.Value is null :
                cell.Value is (byte or short or int or long) && SqlInteger.RequireInt64(cell.Value)==expected.Value);
            if(!ids.Remove(row.Id) || !nativeOwners.TryGetValue(row.Id,out var own) || own.SystemId!=row.SystemId ||
                own.ParentId!=row.ParentPositionId || own.StageSource is not null || linkedModel is not null && !linkedModel.MatchesOrder(row.Id,own.Order) ||
                !NativeId("system_id",own.SystemId) ||
                !NativeId("parent_id",own.ParentId) || Raw("out_of_kp")?.MatchesNative(own.Outside)!=true ||
                (own.Outside??false)!=row.OutOfKp || row.IsSub!=(own.ParentId is not null) ||
                Raw("stage_src")?.MatchesNative(null)!=true ||
                !graph.Cells.TryGetValue(new(SqlWriteEntity.System,row.SystemId,"contract_id"),out var sectionOwner) ||
                !sectionOwner.MatchesNative(graph.OwnerId) || Raw("qty") is not {} qty || Raw("price") is not {} price || Raw("work_price") is not {} work ||
                Totals.NativeClientValues.Read(qty.Value,price.Value,work.Value) is not {} native || row.NativeReadValues is not {} pair ||
                pair.QtyBits!=native.QtyBits || pair.PriceBits!=native.PriceBits || row.NativeWorkBits!=native.WorkBits)return false;
            if(row.ParentPositionId is not null || row.OutOfKp)continue;
            if(!native.MatchesSaleDisplay(row.Qty,row.Price) || (work.Value is double w?Money.FromDouble(w):0m)!=(row.WorkPrice??0m))return false;
            rows.Add(new(row.Id,row.SystemId,row.Qty,row.Price,row.WorkPrice??0m){Native=native});
        }
        var terms=new TotalsContract(fresh.ContractId,"kp",fresh.Form,fresh.VatRate,fresh.SmrMode,smr,percent,transport,pnr,fresh.Totals.DiscountPercent);
        return ids.Count==0 && Totals.ClientBasis.TryCreate(terms,round,fresh.VatTop,systemSum,fresh.Totals.Positions,rows,fresh.Totals) is not null;
    }
}
