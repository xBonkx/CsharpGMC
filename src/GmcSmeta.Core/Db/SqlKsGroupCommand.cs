using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Agreement-local KS-3 membership, order, deductions and opening net
/// correction. Reuse the existing business planners and SQL metadata/audit DML.
/// The exact original legal scope and metadata are checked before any write.</summary>
internal sealed class SqlKsGroupCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_ks_group";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    internal sealed record Original(Guid Epoch,long AgreementId,string AgreementVersion,
        SqlServerKsContractScope.Scope Scope,string? Ledger,string? Order,string? Initial,string Digest)
    {
        internal SqlActChargeCommand.LinkedInitialNativeGraph? LegalNativeGraph { get; init; }
    }
    private readonly Original original;
    private readonly SqlServerKsExplicitGroups.GroupPlan? group;
    internal IReadOnlyList<SqlServerActs.ActInfo>? PreparedOrder=>group is {Field:"ks3_act_order"} ? group.Members : null;
    // Passive display values only. No package, signature, executable IDs or writable scope.
    internal sealed record DraftRow(string Key,DateTime? Date,string[]? ActNumbers=null,
        Ks3Deductions? Deductions=null,decimal? Payable=null,decimal? SinceStart=null,decimal? YearNet=null);

    internal IReadOnlyList<DraftRow> PreparedDraft()
    {
        var source=original.Scope;
        if(correction is not null && firstKey is not null)
        {
            var report=KsGroupReport.Calculate(source with {InitialCosts=correction},firstKey);
            return [new(firstKey,report.Date,SinceStart:report.SinceStartNet,YearNet:report.YearNet)];
        }
        if(group?.Proposed is not { } next) return []; // Order already uses the bound tree view.
        if(group.Action=="ks3_deductions")
        {
            var key=KsWorkspaceProjection.GroupKey(group.Members[0]);
            var report=KsGroupReport.Calculate(next,key);
            return report.Deductions is { } d ? [new(key,report.Date,Deductions:d,Payable:d.Payable(report.PeriodGross))] : [];
        }
        // Exactly the same postimage and full-member ordering as a normal overview read,
        // including a saved permutation that is valid again after regrouping.
        if(original.Order is not null)
            next=next with {Acts=KsWorkspaceProjection.ApplyStoredOrder(next.Acts,SqlServerKsExplicitGroups.ParseOrder(original.Order))};
        var affected=group.Members.Select(a=>a.Id).ToHashSet();
        var oldKeys=group.Members.Select(KsWorkspaceProjection.GroupKey).ToHashSet();
        var rows=KsWorkspaceProjection.Build(next.Acts).Where(g=>oldKeys.Contains(g.Key) || g.Acts.Any(a=>affected.Contains(a.Id)))
            .Select(g=>new DraftRow(g.Key,g.Date,g.Acts.Select(a=>a.Number).ToArray())).ToList();
        var after=rows.Select(r=>r.Key).ToHashSet();
        rows.AddRange(oldKeys.Where(k=>!after.Contains(k))
            .Select(k=>new DraftRow(k,null)));
        return rows;
    }
    private sealed record Terminal(SqlWriteReceipt Receipt,SqlServerKsContractScope.Scope Scope,
        SqlActChargeCommand.LinkedInitialNativeGraph Graph);
    private volatile Terminal? _terminal;

    internal bool OwnsTerminal(Original displayed,Guid session,SqlWriteExecutionResult result) =>
        IsDirectAck(original,displayed,session,Intent,result,_terminal?.Receipt);
    internal static bool IsDirectAck(Original submitted,Original displayed,Guid session,SqlWriteIntent intent,
        SqlWriteExecutionResult result,SqlWriteReceipt? terminal) =>
        terminal is not null && ReferenceEquals(submitted,displayed) && !result.AlreadyRecorded &&
        SqlWriteReceipt.IsConfirmed(session,intent,result) && ReferenceEquals(result.Receipt,terminal);

    internal static bool SameStoredFields(SqlServerKsContractScope.GroupStorage expected,SqlServerKsContractScope.GroupStorage actual) =>
        expected.Ledger==actual.Ledger && expected.Order==actual.Order && expected.Initial==actual.Initial;

    internal static bool OnlyGroupWrite(SqlWriteFeedCursor basis,SqlWriteFeedPage page,SqlWriteReceipt own) =>
        !basis.IsPartial && !page.MoreInWindow && page.HasValidContinuationFrom(basis) &&
        page.Notifications is [var change] && page.ContainsNotificationAfter(basis,change) &&
        change.OperationId==own.OperationId && change.ClientSessionId==own.ClientSessionId &&
        change.RequestFingerprint==own.RequestFingerprint && change.Targets is [var notified] &&
        own.Changes is [var field] && notified==field.Target && !field.Before.Equals(field.After) &&
        notified.Entity==SqlWriteEntity.Agreement && notified.Field is "ks3_explicit" or "ks3_initial_net" or "ks3_act_order";

    internal Task<(Original Basis,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds)> ReadOwnOverviewAsync(
        string cs,string nonce,long document,Guid session,SqlWriteExecutionResult result,Original displayed,
        SqlWriteFeedCursor before,IReadOnlySet<string> kinds,SqlWriteFeedCursor? required,CancellationToken token) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var c=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,
                probeCursor:before,probeKinds:kinds,retainedDisplayed:before);
            if(required is not null && !c.Cursor.IsCompletedContinuationOf(required))
                throw new SqlWriteDependencyException("Изменилось поколение журнала КС-3.");
            if(nonce==FixtureNonce && document==original.Scope.SelectedDocumentId && before.ProtocolEpoch==original.Epoch &&
                OwnsTerminal(displayed,session,result) && _terminal is { } t && ReferenceEquals(t.Receipt,result.Receipt) &&
                !c.HistoryLost && c.EnabledKinds.SetEquals(kinds) && c.EnabledKinds.Contains(FixtureKind) &&
                c.Window is { } page && OnlyGroupWrite(before,page,t.Receipt) &&
                ReadIdentity(conn,tx,document,ct)==(original.Epoch,original.AgreementId,original.AgreementVersion) &&
                t.Scope.Storage is { } storage &&
                SameStoredFields(storage,SqlServerKsContractScope.ReadGroupStorage(conn,tx,original.AgreementId,ct)))
                return (Projection(original.Epoch,original.AgreementId,original.AgreementVersion,t.Scope,storage,t.Graph),
                    c.Cursor,c.EnabledKinds);
            // Any peer, insufficient history, disabled capability, replay or differing native value: same-Snapshot fallback.
            return (Read(conn,tx,document,ct),c.Cursor,c.EnabledKinds);
        },token);

    private readonly Ks3InitialCosts? correction;
    private readonly string? firstKey;
    private readonly string key;
    private readonly SqlWriteScopePlan scope;

    private SqlKsGroupCommand(string nonce,Original original,SqlServerKsExplicitGroups.GroupPlan? group,
        Ks3InitialCosts? correction,string? firstKey,Guid operation,Guid session)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) || (group is null)==(correction is null))
            throw new ArgumentException("Exact owned KS-3 operation required.");
        FixtureNonce=nonce; this.original=original; this.group=group; this.correction=correction; this.firstKey=firstKey;
        key=group?.Key ?? SqlServerKsInitialCosts.Key(original.AgreementId);
        var field=group?.Field ?? "ks3_initial_net";
        var before=field switch { "ks3_explicit"=>original.Ledger,"ks3_act_order"=>original.Order,
            "ks3_initial_net"=>original.Initial,_=>throw new InvalidOperationException("Unknown KS-3 field.") };
        var after=group is null ? SqlServerKsInitialCosts.SerializeCorrection(correction!) : group.Json;
        var target=new SqlWriteTarget(SqlWriteEntity.Agreement,original.AgreementId,field);
        Intent=new(operation,session,FixtureKind,[new(target,SqlWriteValue.From(before),SqlWriteValue.From(after))],
            [new(new(SqlWriteEntity.Agreement,original.AgreementId,"ks3_snapshot"),SqlWriteValue.From(original.Digest))],
            protocolEpoch:original.Epoch);
        var doc=original.Scope.Documents.Single(d=>d.Id==original.Scope.SelectedDocumentId);
        // The entire legal agreement is a real dependency of cumulative KS-3.
        // Lock only it and its documents, never another agreement or the DB.
        scope=new(new SqlWriteScopeRequest[]
        {
            new(new(SqlWriteEntity.Object,doc.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object,doc.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(target,SqlWriteLockMode.Exclusive)
        }.Concat(original.Scope.Documents.SelectMany(d=>new SqlWriteScopeRequest[]
        {
            new(new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)
        })));
    }

    private static (Guid Epoch,long AgreementId,string AgreementVersion) ReadIdentity(
        SqlConnection conn,SqlTransaction tx,long document,CancellationToken token=default)
    {
        using var cmd=new SqlCommand($"SELECT pm.epoch,g.id,{SqlSectionOrderOriginal.AgreementVersionHexSql} "+
            "FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id "+
            "JOIN dbo.agreements g ON g.id=c.agreement_id AND g.object_id=c.object_id "+
            "CROSS JOIN dbo.gmc_write_protocol pm WHERE c.id=@id AND c.kind IN (N'main',N'dop') "+
            "AND c.stage_rest=0 AND c.stage_of IS NULL AND o.archived=0 AND g.archived=0 "+
            "AND pm.id=1 AND pm.protocol_version=2 AND ("+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+")",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=document;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        Guid epoch; long agreement; string version;
        using(var reader=SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if(!reader.Read()) throw new SqlWriteDependencyException("Нет действующего юридического договора КС.");
            epoch=reader.GetGuid(0); agreement=SqlInteger.ReadInt64(reader,1); version=reader.GetString(2);
            if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначная принадлежность КС.");
        }
        return (epoch,agreement,version);
    }

    internal static Original Read(SqlConnection conn,SqlTransaction tx,long document,CancellationToken token=default,
        Action<SqlServerKsContractScope.Scope>? displayReady=null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,document,token);
        var (epoch,agreement,version)=ReadIdentity(conn,tx,document,token);
        var legal=SqlServerKsContractScope.Read(conn,document,32,token,tx,requireOverview:true);
        if(legal.LegalAgreementId!=agreement || legal.Storage is not { } storage)
            throw new SqlWriteDependencyException("Изменился договор КС.");
        displayReady?.Invoke(legal); // same exact legal overview; never a write basis
        var nativeGraph=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,legal,token:token);
        return Projection(epoch,agreement,version,legal,storage,nativeGraph);
    }

    private static Original Projection(Guid epoch,long agreement,string version,SqlServerKsContractScope.Scope legal,
        SqlServerKsContractScope.GroupStorage storage,SqlActChargeCommand.LinkedInitialNativeGraph nativeGraph)
    {
        var (ledger,order,initial)=storage;
        var digest=SqlActSignatureCommand.Digest(new { agreement,version,legal.SelectedDocumentId,
            legal.AgreementNumber,legal.Documents,legal.Acts,legal.Opening,legal.InitialCosts,
            Optional=legal.OptionalDeductionsActIds.OrderBy(x=>x),ledger,order,initial,OpeningStorage=storage.Opening,
            OptionalStorage=storage.OptionalDeductions,nativeGraph });
        return new(epoch,agreement,version,legal,ledger,order,initial,digest) { LegalNativeGraph=nativeGraph };
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long document,
        SqlWriteFeedCursor? displayed=null,CancellationToken token=default)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            return Read(conn,tx,document,ct);
        },token);


    internal static Task<(Original Basis,SqlWriteFeedCursor Cursor,bool Editable,IReadOnlySet<string> EnabledKinds,
        bool ReusePublished)> CaptureOverviewOwnedSchema32Async(
        string cs,string nonce,long document,CancellationToken token=default,
        Original? previous=null,SqlWriteFeedCursor? probeCursor=null,IReadOnlySet<string>? probeKinds=null,
        SqlWriteFeedCursor? requiredCursor=null,SqlWriteFeedCursor? retainedDisplayed=null,
        Action<SqlServerKsContractScope.Scope,SqlWriteFeedCursor>? displayReady=null)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var mayReuse=previous is not null && previous.Scope.SelectedDocumentId==document &&
                previous.Epoch==probeCursor?.ProtocolEpoch;
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,
                displayed:mayReuse ? null : requiredCursor,
                probeCursor:mayReuse ? probeCursor : null,probeKinds:probeKinds,retainedDisplayed:retainedDisplayed,
                canReuseWindow:mayReuse
                    ? page => SqlKsForeignFeed.CanReuse(conn,tx,document,previous!.AgreementId,probeCursor!,page,ct)
                    : null);
            // A forced read, expired probe, or capability change must not
            // replace the last accepted journal generation with another one.
            if(requiredCursor is not null && !checkpoint.Cursor.IsCompletedContinuationOf(requiredCursor))
                throw new SqlWriteDependencyException("Изменилось поколение журнала КС-3.");
            var basis=checkpoint.Unchanged ? previous! : Read(conn,tx,document,ct,
                displayReady is null ? null : scope=>displayReady(scope,checkpoint.Cursor));
            return (basis,checkpoint.Cursor,checkpoint.EnabledKinds.Contains(FixtureKind),
                checkpoint.EnabledKinds,checkpoint.Unchanged);
        },token);

    internal static SqlKsGroupCommand CreateOwnedSchema32(string nonce,Original original,
        SqlServerKsExplicitGroups.GroupOperation operation,string number,IReadOnlyCollection<long> ids,
        Guid operationId,Guid session,string? from=null,bool rename=false,DateTime? date=null,Ks3Deductions? deductions=null)
    {
        var plan=SqlServerKsExplicitGroups.Plan(original.Scope,operation,number,ids,from,rename,date,deductions,
            operation==SqlServerKsExplicitGroups.GroupOperation.Order ? SqlServerKsExplicitGroups.ParseOrder(original.Order) : null);
        return new(nonce,original,plan,null,null,operationId,session);
    }

    internal static SqlKsGroupCommand CorrectInitialOwnedSchema32(string nonce,Original original,string firstKey,
        decimal targetStart,decimal targetYear,Guid operation,Guid session)=>
        new(nonce,original,null,Ks3InitialCosts.FromTargets(original.Scope,firstKey,targetStart,targetYear),
            firstKey,operation,session);

    // A card reads a separate print Snapshot. An equal number or newer feed cursor alone
    // cannot identify the legal group whose saved fields are about to be edited.
    internal static bool MatchesDisplayedReport(SqlServerKsContractScope.Scope tree,
        KsWorkspaceProjection.Ks3Group group, SqlServerKsContractScope.Scope printed, KsGroupReport report) =>
        tree.LegalAgreementId is > 0 && tree.Storage is not null && printed.Storage is not null &&
        report.Key == group.Key && group.Acts.SequenceEqual(report.Acts) &&
        SqlServerKsContractScope.MatchesGroupWrite(tree, printed);

    // Verify the exact own metadata against the already captured overview.
    // This is readback, not COMMIT proof or permission to replay a write.
    internal bool MatchesReadback(Guid owner, SqlWriteExecutionResult result, Original current)
    {
        if (!SqlWriteReceipt.IsConfirmed(owner, Intent, result) ||
            current.Epoch != original.Epoch || current.AgreementId != original.AgreementId ||
            current.Scope.LegalAgreementId != original.AgreementId ||
            current.Scope.SelectedDocumentId != original.Scope.SelectedDocumentId)
            return false;
        // A coincidentally equal ledger on a moved document does not prove
        // the original legal owner. Do not compare unrelated act amounts,
        // captions or agreement row_version in this later Snapshot.
        var selected = original.Scope.Documents.Single(d => d.Id == original.Scope.SelectedDocumentId);
        var observed = current.Scope.Documents.SingleOrDefault(d => d.Id == selected.Id);
        if (observed is null || observed.ObjectId != selected.ObjectId ||
            observed.Kind != selected.Kind || observed.BaseContractId != selected.BaseContractId)
            return false;
        var change = result.Receipt!.Changes.Single();
        var value = change.Target.Field switch
        {
            "ks3_explicit" => current.Ledger,
            "ks3_act_order" => current.Order,
            "ks3_initial_net" => current.Initial,
            _ => throw new InvalidDataException("Unknown KS-3 receipt field.")
        };
        return change.After.Equals(SqlWriteValue.From(value));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact KS-3 intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,recordReceipt:false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,recordReceipt:true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool recordReceipt)
    {
        RequireIntent(intent);
        var document=original.Scope.SelectedDocumentId;
        var current=Read(conn,tx,document);
        if(current.Epoch!=original.Epoch || current.Digest!=original.Digest ||
            !SqlServerKsContractScope.MatchesGroupWrite(original.Scope,current.Scope))
            throw new SqlWriteDependencyException("Состав, порядок или суммы КС изменились. Обновите список.");
        var error=group is not null
            ? SqlServerKsExplicitGroups.ApplyPlan(conn,tx,current.AgreementId,document,group)
            : SqlServerKsInitialCosts.ApplyCorrection(conn,tx,current.AgreementId,document,current.Scope,firstKey!,correction!);
        if(error is not null) throw new SqlWriteDependencyException(error);
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        if(recordReceipt) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        // Keep one legal readback, now after both business audit and journal.
        // The metadata and signed projection must prove the provisional receipt.
        var after=SqlServerKsContractScope.Read(conn,document,32,transaction:tx,requireOverview:true);
        var storage=after.Storage ?? throw new InvalidDataException("Нет исходных данных КС-3 после записи.");
        var actual=SqlWriteValue.From(key==SqlServerKsExplicitGroups.Key(current.AgreementId) ? storage.Ledger :
            key==SqlServerKsExplicitGroups.OrderKey(current.AgreementId) ? storage.Order : storage.Initial);
        if(!change.Desired.Equals(actual) ||
            key!=SqlServerKsExplicitGroups.Key(current.AgreementId) && storage.Ledger!=current.Ledger ||
            key!=SqlServerKsExplicitGroups.OrderKey(current.AgreementId) && storage.Order!=current.Order ||
            key!=SqlServerKsInitialCosts.Key(current.AgreementId) && storage.Initial!=current.Initial)
            throw new InvalidDataException("Запись КС-3 не совпала с подтверждённым изменением.");
        if(group is { Field: "ks3_act_order" })
        {
            var expectedGroup=KsWorkspaceProjection.GroupKey(group.Members[0]);
            var projected=KsWorkspaceProjection.Build(after.Acts).SingleOrDefault(g=>g.Key==expectedGroup);
            if(projected is null || !projected.Acts.Select(a=>a.Id).SequenceEqual(group.Members.Select(a=>a.Id)))
                throw new InvalidDataException("Порядок КС-2 не подтверждён в итоговой проекции.");
        }
        // Metadata operations also preserve the admitted physical owner.
        var identityAfter=ReadIdentity(conn,tx,document);
        if(identityAfter!=(current.Epoch,current.AgreementId,current.AgreementVersion))
            throw new SqlWriteDependencyException("Изменился владелец КС-3.");
        if(current.LegalNativeGraph!=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,after))
            throw new SqlWriteDependencyException("Запись КС-3 изменила точных владельцев или строки КС-2.");
        KsExplicitGroups.RequireSignedHistoryUnchanged(current.Scope,after);
        static SqlServerActs.ActInfo Raw(SqlServerActs.ActInfo a)=>a with
        { ExplicitKs3Group=null,ExplicitKs3Date=null,PreviewKs3Group=null,Ks3OrderGroup=null,Ks3OrderIndex=null };
        if(after.LegalAgreementId!=current.AgreementId || after.AgreementNumber!=current.Scope.AgreementNumber ||
            after.Opening!=current.Scope.Opening ||
            !string.Equals(storage.Opening,current.Scope.Storage?.Opening,StringComparison.Ordinal) ||
            !string.Equals(storage.OptionalDeductions,current.Scope.Storage?.OptionalDeductions,StringComparison.Ordinal) ||
            !after.OptionalDeductionsActIds.SetEquals(current.Scope.OptionalDeductionsActIds) ||
            !current.Scope.Acts.Select(Raw).OrderBy(a=>a.Id).SequenceEqual(after.Acts.Select(Raw).OrderBy(a=>a.Id)) ||
            !current.Scope.Documents.SequenceEqual(after.Documents))
            throw new InvalidDataException("Изменились исходные КС-2 или документы при записи КС-3.");
        // This is the verified SQL postimage, never PreparedDraft(). It remains unusable until
        // COMMIT returns this very receipt and a later complete Snapshot proves the sole change.
        if(recordReceipt && current.LegalNativeGraph is { } exact)
            _terminal=new(receipt,after,exact);
        return receipt;
    }
}
