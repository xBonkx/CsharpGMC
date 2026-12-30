using System.Threading;
using System.Collections.ObjectModel;
using System.Data;
using Microsoft.Data.SqlClient;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private sealed record ActLoadSnapshot(
        List<SqlServerActs.ActInfo> Acts, long ActId, string Revision,
        SqlServerActs.ActSheetData? Sheet, SqlServerActs.ActDetails? Details,
        ContractTotals? Totals, TagRules? Rules, HashSet<long> SharedExtraIds, bool ContractCanWrite,
        CellWriteBaseline? WriteBaseline = null, SqlWriteFeedCursor? ScopedCursor = null,
        ScopedActInputs? ScopedInputs = null,bool ScopedCreationEnabled=false,
        IReadOnlySet<string>? EnabledKinds=null,bool ReusePublished=false,bool FeedHistoryLost=false,
        (string? Key, DateTime? Date)? LinkedGroup = null, bool LinkedReportLinesConfirmed = false,
        bool? ConfirmedTargetsMatch = null, long? ScopedAgreementId = null,
        ObservableCollection<KsRowVm>? PreparedRows = null, ActFooter? PreparedFooter = null);

    // Explicit isolated binding. Never fabricate a legacy revision
    // from a feed watermark: legacy commands remain unavailable.
    private string? _scopedReadNonce;
    private SqlWriteFeedCursor? _scopedActLaunchCursor;
    private long? _scopedActAgreementId;
    internal SqlWriteFeedCursor? ScopedReadCursor { get; private set; }

    internal Task BindOwnedSchema32ReadOnlyAsync(string connectionString, string nonce,
        int contractId, string title, long actId)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
        if (contractId <= 0 || actId <= 0) throw new ArgumentOutOfRangeException(nameof(actId));
        return BindDocument(connectionString, contractId, title, actId, exactAct: true, scopedReadNonce: nonce);
    }

    internal Task BindOwnedSchema32EditableAsync(string connectionString, string nonce,
        int contractId, string title, long actId, SqlWriteFeedCursor? launchCursor = null, long? expectedAgreementId = null)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
        if (launchCursor is { IsPartial:true }) throw new ArgumentException("Требуется полный исходный курсор КС-2.");
        if (contractId <= 0 || actId < 0) throw new ArgumentOutOfRangeException(nameof(actId));
        return BindDocument(connectionString, contractId, title, actId, exactAct: actId>0,
            scopedReadNonce: nonce, scopedEditable: true, scopedLaunchCursor: launchCursor,
            scopedAgreementId: expectedAgreementId);
    }

    internal bool TryStartOwnedTreeDraft(string connection, string nonce, int contractId, string title,
        long actId, long agreementId, SqlWriteFeedCursor readFloor,bool supersedeCleanRead=false)
    {
        bool OwnsEditor() => IsLoaded && IsVisible && _scopedEditable && _ownedLinkedAct is null &&
            _connectionString == connection && _scopedReadNonce == nonce && _contractId == contractId;
        // Destination navigation may supersede only an ordinary passive read
        // of the same editor. Never replace a write/readback or active input.
        bool CanOpen()=>(!supersedeCleanRead || _scopedHistoryReadback is null) &&
            (CanNavigateWorkspace || supersedeCleanRead && _loadingAct && !_building &&
                !_actLoadRequired && !ActWritePending && !_exportInProgress && !ScopedActReadBlocked &&
                !GridEditInteraction.HasLayoutBlockingEdit(ActGrid));
        if (actId <= 0 || agreementId <= 0 || readFloor.IsPartial || !OwnsEditor() || !CanOpen() ||
            _scopedActAgreementId is long existing && existing != agreementId) return false;

        // ReloadAsync claims its exact ID and generation before yielding. A refused,
        // re-entrant or superseded bind must not move the overview highlight.
        var generation = _actLoadGeneration + 1;
        _ = BindOwnedSchema32EditableAsync(connection, nonce, contractId, title, actId, readFloor, agreementId);
        return OwnsEditor() && _actLoadGeneration == generation && SelectedActId == actId &&
            _scopedActAgreementId == agreementId && _scopedActLaunchCursor?.IsCompletedContinuationOf(readFloor) == true &&
            (_loadingAct || !_loadFailed && _publishedActId == actId &&
                ScopedReadCursor?.IsCompletedContinuationOf(readFloor) == true);
    }

    private sealed record OwnedLinkedAct(string Connection, string Nonce, int OverviewDocumentId,
        long AgreementId, int SourceDocumentId, SqlServerActs.ActInfo ExpectedAct,
        (string? Key, DateTime? Date) ExpectedGroup, SqlWriteFeedCursor Cursor,
        IReadOnlyList<SqlServerKsPrintData.Line>? ExpectedReportLines)
    {
        public long ActId => ExpectedAct.Id;
    }
    private OwnedLinkedAct? _ownedLinkedAct;

    internal Task BindOwnedLinkedSchema32ReadOnlyAsync(string connection, string nonce,
        int overviewDocumentId, long agreementId, SqlServerActs.ActInfo expectedAct, SqlWriteFeedCursor expectedCursor,
        IReadOnlyList<SqlServerKsPrintData.Line>? expectedReportLines = null)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection, nonce);
        ArgumentNullException.ThrowIfNull(expectedAct);
        ArgumentNullException.ThrowIfNull(expectedCursor);
        if (overviewDocumentId <= 0 || agreementId <= 0 || expectedAct.ContractId is <= 0 or > int.MaxValue ||
            expectedAct.Id <= 0 || expectedCursor.IsPartial || _contractId != 0 || _ownedLinkedAct is not null)
            throw new InvalidOperationException("Нужен новый редактор и точный снимок связанного КС-2.");
        var sourceDocumentId = checked((int)expectedAct.ContractId);
        // Both readers use the same native financial projection. Only the
        // legal overview adds the source label and group/view annotations.
        var nativeAct = expectedAct with
        {
            SourceName = "", PreviewKs3Group = null, ExplicitKs3Group = null,
            ExplicitKs3Date = null, Ks3OrderGroup = null, Ks3OrderIndex = null
        };
        _ownedLinkedAct = new(connection, nonce, overviewDocumentId, agreementId, sourceDocumentId, nativeAct,
            (expectedAct.ExplicitKs3Group, expectedAct.ExplicitKs3Date), expectedCursor, expectedReportLines);
        return BindDocument(connection, sourceDocumentId, expectedAct.SourceName, expectedAct.Id,
            exactAct: true, scopedReadNonce: nonce);
    }

    internal sealed record ActReadContext(string ConnectionString, int ContractId, string Revision,
        IReadOnlyList<SqlServerActs.ActInfo> Acts, ContractTotals? Totals, TagRules? Rules);

    private ActReadContext? _actReadContext;
    private CellWriteBaseline? _actWriteBaseline;
    private string _actWriteBaselineRevision = "";

    private CellWriteBaseline? ActBaselineAt(string revision) =>
        _actWriteBaselineRevision == revision && _actWriteBaseline?.ContractId == _contractId
            ? _actWriteBaseline : null;

    private void RememberActWriteReceipt(SqlServerDatabase.SaveResult receipt)
    {
        _actWriteBaseline = receipt.CellBaseline;
        _actWriteBaselineRevision = receipt.Revision;
    }
    private long? _exactOverviewActId;

    internal ActReadContext? CaptureReadContext(string connectionString, int contractId) =>
        _actReadContext is { } cached && cached.ConnectionString == connectionString &&
        cached.ContractId == contractId && !string.IsNullOrWhiteSpace(cached.Revision) ? cached : null;

    private void RememberReadContext(ActLoadSnapshot snapshot)
    {
        // This cache is only consumable by the legacy revision reader.
        _actReadContext = snapshot.ScopedCursor is not null ? null : new(_connectionString, _contractId, snapshot.Revision,
            Array.AsReadOnly(snapshot.Acts.ToArray()), snapshot.Totals, snapshot.Rules);
        _actWriteBaseline = snapshot.WriteBaseline;
        _actWriteBaselineRevision = snapshot.Revision;
    }

    private static SqlServerKsContractScope.Scope ReadOverviewForAct(ActCommandTarget target)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var scope = SqlServerKsContractScope.ReadOverview(target.ConnectionString, target.ContractId);
            if (scope.Revision == target.Revision) return scope;
            if (target.WriteBaseline is null) break;
            using var conn = SqlServerDatabase.Open(target.ConnectionString);
            if (SqlWriteClientAdmission.ReadLegacyRevision(conn) != scope.Revision) continue;
            var current = SqlServerDatabase.ReadCellWriteBaseline(conn, null, target.ContractId);
            if (SqlWriteClientAdmission.ReadLegacyRevision(conn) != scope.Revision) continue;
            if (target.WriteBaseline.MatchesDocument(current)) return scope;
            break;
        }
        throw new InvalidOperationException("Изменился договор акта. Обновите КС и откройте свойства заново.");
    }

    private static ActLoadSnapshot ReadActSnapshot(string connectionString, int contractId,
        long requestedId, List<SqlServerActs.ActInfo>? cachedActs, string cachedRevision,
        CancellationToken token = default, ActReadContext? cachedContext = null,
        bool exactRequested = false)
    {
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var before = Revision();
            // Read document access even when there are no acts yet. The same revision fence covers it.
            var contractCanWrite = ReadContractWriteAccess(conn, contractId, token);
            Dictionary<long, decimal>? positionTotals = null;
            List<SqlServerActs.ActInfo> FreshActs()
            {
                positionTotals = new Dictionary<long, decimal>();
                return SqlServerActs.ActsOf(conn, contractId, token: token, positionTotals: positionTotals);
            }
            var acts = cachedActs is not null && KsReadRevisionPolicy.IsStable(cachedRevision, before)
                ? cachedActs : FreshActs();
            var id = ResolveRequestedAct(acts, requestedId, exactRequested);
            ContractTotals? totals = null;
            TagRules? rules = null;
            if (id != 0)
            {
                if (cachedContext is { Totals: not null, Rules: not null } common &&
                    KsReadRevisionPolicy.CanUseCachedContext(common.ConnectionString, common.ContractId,
                        common.Revision, connectionString, contractId, before))
                {
                    totals = common.Totals;
                    rules = common.Rules;
                }
                else (totals, rules) = Totals.ReadOneWithRules(conn, contractId, token);
            }
            var (sheet, details, sharedExtras) = ReadActProjection(conn, contractId, id, totals, rules, token,
                positionTotals: positionTotals);
            var writeBaseline = contractCanWrite
                ? SqlServerDatabase.ReadCellWriteBaseline(conn, null, contractId, token) : null;
            var after = Revision();
            token.ThrowIfCancellationRequested();
            if (KsReadRevisionPolicy.IsStable(before, after))
                return new ActLoadSnapshot(acts, id, after, sheet, details, totals, rules, sharedExtras, contractCanWrite, writeBaseline);
            cachedActs = null; // A concurrent change invalidates the cached list too.
            cachedContext = null;
        }
        throw new InvalidOperationException("КС-2 изменилась во время чтения. Повторите загрузку.");
    }

    private static long ResolveRequestedAct(List<SqlServerActs.ActInfo> acts, long requestedId, bool exactRequested)
    {
        // Explicit selection must never open a different act after deletion.
        if (exactRequested && !acts.Any(a => a.Id == requestedId))
            throw new InvalidOperationException("Выбранная КС-2 больше недоступна. Обновите список актов.");
        return KsWorkspaceProjection.ResolveActId(acts, requestedId);
    }

    private static (SqlServerActs.ActSheetData? Sheet, SqlServerActs.ActDetails? Details, HashSet<long> SharedExtras)
        ReadActProjection(SqlConnection conn, int contractId, long id, ContractTotals? totals, TagRules? rules,
            CancellationToken token, SqlTransaction? transaction = null, int? rehearsalSchema = null,
            IReadOnlyDictionary<long, decimal>? positionTotals = null)
    {
        if(id==0) return (null,null,new());
        (SqlServerActs.ActSheetData Sheet, SqlServerActs.ActDetails Details) Separate()
        {
            var details=SqlServerActs.ReadDetails(conn,id,token,transaction,rehearsalSchema,
                expectedContractId:rehearsalSchema==32 ? contractId : null);
            if(details.ContractId!=contractId) throw new InvalidOperationException("Акт относится к другому договору.");
            var sheet=SqlServerActs.ActSheet(conn,id,contractId,token,rules,totals?.Form,transaction,positionTotals);
            return (sheet,details);
        }
        var data = rehearsalSchema==32 && transaction is not null && positionTotals is not null &&
            rules is not null && totals is not null
            ? SqlServerActs.ReadExactSheet(conn,transaction,id,contractId,rules,totals.Form,positionTotals,token)
            : Separate();
        var shared=HasExtraInNumberedSheet(data.Sheet)
            ? ReadSharedExtras(conn,id,token,transaction) : new HashSet<long>();
        return (data.Sheet,data.Details,shared);
    }

    // Only the freshly numbered ActSheet: RefNumbers has one key for each distinct
    // ordinary position ID, none for extras. Equal counts prove all rows ordinary.
    // A smaller map may also mean duplicate IDs: retain the exact row predicate.
    internal static bool HasExtraInNumberedSheet(SqlServerActs.ActSheetData sheet) =>
        sheet.RefNumbers.Count != sheet.Positions.Count && sheet.Positions.Any(row => row.OutOfKp);

    // Prefix rendering has no write admission. The read-only and signed
    // sheets can use it too, but the native sheet, detail and exactly one
    // listed act must agree on their owner and signature state.
    internal static (SqlServerActs.ActInfo? Selected, bool CheckedOwner) ReadOpeningActMember(
        int contractId, long actId, SqlServerActs.ActSheetData? sheet, SqlServerActs.ActDetails? details,
        IReadOnlyList<SqlServerActs.ActInfo> acts, bool schema32, bool requireSelection, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var checkedSheet = actId > 0 && (!schema32 || sheet?.NativeOwner == ((long)contractId, actId)) &&
            details is { } detail && detail.Id == actId && detail.ContractId == contractId;
        // A linked first visit must prove the selected member even when no
        // prefix can be offered. That failure and the ordinary fallback differ.
        if (!checkedSheet && !requireSelection) return default;
        SqlServerActs.ActInfo? selected = null;
        foreach (var act in acts)
        {
            token.ThrowIfCancellationRequested();
            if (act.Id != actId) continue;
            if (selected is not null) return default;
            selected = act;
        }
        token.ThrowIfCancellationRequested();
        return (selected, checkedSheet && selected is not null &&
            selected.ContractId == contractId && selected.Signed == details!.Signed);
    }

    private static Task<ActLoadSnapshot> ReadOwnedActSnapshotAsync(string cs,string nonce,int contractId,
        long requestedId,bool exactRequested,bool editable,CancellationToken token,SqlWriteFeedCursor? displayed=null,
        SqlWriteFeedCursor? probeCursor=null,IReadOnlySet<string>? probeKinds=null,OwnedLinkedAct? linked=null,
        SqlWriteFeedCursor? ownerCursor=null,SqlWriteFeedCursor? requiredDisplayed=null,
        SqlWriteFeedCursor? launchCursor=null, bool requireLinkedReportProof=false,
        ScopedConfirmedAct? confirmedReadback=null, long? expectedAgreementId=null,
        Action<CrashOrigin>? readPhase=null)
    {
        readPhase?.Invoke(CrashOrigin.Ks2ReadOwner);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var recoveryBasis = SqlFeedSnapshot.RequireRecoveryBasis(displayed, ownerCursor ?? probeCursor);
            recoveryBasis = SqlFeedSnapshot.RequireRecoveryBasis(requiredDisplayed, recoveryBasis);
            recoveryBasis = SqlFeedSnapshot.RequireRecoveryBasis(launchCursor, recoveryBasis);
            var mayReuse = displayed is null && probeCursor is not null &&
                ReferenceEquals(probeCursor, recoveryBasis) && probeKinds is not null;
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,
                displayed: mayReuse ? null : recoveryBasis,
                probeCursor: mayReuse ? probeCursor : null, probeKinds: mayReuse ? probeKinds : null,
                retainedDisplayed: requiredDisplayed,
                canReuseWindow: mayReuse && linked is null && confirmedReadback is null
                    ? page => SqlKsForeignFeed.CanReuse(conn,tx,contractId,expectedAgreementId,probeCursor!,page,ct)
                    : null);
            var cursor=checkpoint.Cursor;
            // A full reread may recover expired feed history, but must not
            // silently attach an existing editor to a different generation.
            if (cursor.IsPartial || ownerCursor is not null && !cursor.IsCompletedContinuationOf(ownerCursor) ||
                requiredDisplayed is not null && !cursor.IsCompletedContinuationOf(requiredDisplayed) ||
                launchCursor is not null && !cursor.IsCompletedContinuationOf(launchCursor))
                throw new SqlWriteDependencyException("Изменилось поколение журнала КС-2. Откройте рабочее пространство заново.");
            // The direct tree draft still belongs to the selected legal agreement.
            // Check even the unchanged-feed path, in the same Snapshot as exact act and originals.
            if (expectedAgreementId is long agreement &&
                (!editable || SqlServerKsExplicitGroups.AgreementId(conn,tx,contractId,ct)!=agreement))
                throw new SqlWriteDependencyException("Изменилась юридическая принадлежность КС-2. Откройте договор заново.");
            (string? Key, DateTime? Date)? linkedGroup = null;
            var linkedReportLinesConfirmed = false;
            if (linked is { } target)
            {
                if (editable || !exactRequested || contractId != target.SourceDocumentId || requestedId != target.ActId ||
                    cs != target.Connection || nonce != target.Nonce || !cursor.IsCompletedContinuationOf(target.Cursor))
                    throw new SqlWriteDependencyException("Изменился исходный снимок связанного КС-2.");
                if (!checkpoint.Unchanged)
                {
                    var scope = SqlServerKsContractScope.Read(conn, target.OverviewDocumentId, 32, ct, tx,
                        requireOverview: true, membershipOnly: true);
                    if (scope.LegalAgreementId != target.AgreementId ||
                        !scope.Documents.Any(d => d.Id == target.SourceDocumentId) ||
                        scope.Acts.SingleOrDefault(a => a.ContractId == target.SourceDocumentId && a.Id == target.ActId)
                            is not { } member)
                        throw new SqlWriteDependencyException("КС-2 больше не относится к открытому договору.");
                    // A present (null, null) means the selected member has no
                    // persisted assignment; absence of evidence is different.
                    linkedGroup = (member.ExplicitKs3Group, member.ExplicitKs3Date);
                    if (requireLinkedReportProof && target.ExpectedReportLines is { } reportLines)
                        SqlServerKsPrintData.RequireLinkedReportLines(conn,tx,contractId,target.ActId,reportLines,ct);
                }
            }
            if(checkpoint.Unchanged)
                return new ActLoadSnapshot(new(),requestedId,"",null,null,null,null,new(),false,
                    ScopedCursor:cursor,EnabledKinds:checkpoint.EnabledKinds,ReusePublished:true,
                    ScopedAgreementId:expectedAgreementId);
            readPhase?.Invoke(CrashOrigin.Ks2ReadActList);
            var positionTotals=new Dictionary<long,decimal>();
            var openingTags=new SqlKsReadModel.OpeningTags(conn,tx,contractId);
            var acts=SqlServerActs.ActsOfVersion(conn,contractId,tx,32,ct,positionTotals,openingTags:openingTags);
            var id=ResolveRequestedAct(acts,requestedId,exactRequested);
            readPhase?.Invoke(CrashOrigin.Ks2ReadTotals);
            ContractTotals? totals; TagRules rules;
            if(openingTags.TakeForTotals(conn,tx,contractId) is {} knownRules)
            {
                totals=Totals.ReadSqlBatch(conn,new ContractReadScope(new[]{contractId}),out rules,
                    rehearsalSchema:32,token:ct,transaction:tx,knownSnapshotRules:knownRules).SingleOrDefault();
                GmcSmeta.Core.StartupTrace.Mark("ks_open_totals_tags_reused");
            }
            else
            {
                (totals,rules)=Totals.ReadOneWithRules(conn,contractId,ct,tx,32);
                GmcSmeta.Core.StartupTrace.Mark("ks_open_totals_tags_fallback");
            }
            if(totals is null) throw new InvalidOperationException("Договор КС не найден.");
            readPhase?.Invoke(CrashOrigin.Ks2ReadSheet);
            var (sheet,details,shared)=ReadActProjection(conn,contractId,id,totals,rules,ct,tx,32,positionTotals);
            if (requireLinkedReportProof && linked?.ExpectedReportLines is { } displayedLines)
            {
                if (sheet is null || !SqlServerKsPrintData.SameLinkedReportSheet(displayedLines,sheet.Positions,ct))
                    throw new SqlWriteDependencyException("Строки КС-3 не совпадают с листом КС-2. Откройте КС-3 заново.");
                linkedReportLinesConfirmed = true;
            }
            // The common native read model also carries a reviewed legal
            // membership across the blank-number act and creation readers.
            var readModel=editable ? new SqlKsReadModel(conn,tx,contractId,acts) : null;
            var inputs=readModel is not null && sheet is not null && details is { ContractLocked:false }
                ? ReadScopedActInputs(conn,tx,contractId,id,sheet,details,totals,acts,ct,checkpoint.EnabledKinds,readModel,readPhase) : null;
            readPhase?.Invoke(CrashOrigin.Ks2ReadCreation);
            var create=editable && SqlActLifecycleCommand.IsCreationAdmitted(conn,tx,contractId,ct,readModel);
            // The immutable receipt is historical COMMIT evidence; compare
            // its actual targets against the same authoritative Snapshot.
            bool Matches(ScopedConfirmedAct own) => cursor.IsCompletedContinuationOf(own.Pending.Cursor) &&
                own.Pending.ContractId==contractId && (own.CreatedActId<=0 || own.CreatedActId==id) &&
                SqlActReceiptReadback.Matches(conn,tx,contractId,own.Pending.ActId,
                    own.Pending.Command,own.Receipt,own.CreatedActId,own.CreatedPositionId,ct,inputs?.Quantities,inputs?.Charges.Values,
                    inputs?.FormulaGraph,inputs?.Properties,inputs?.Adjustment,inputs?.Signature??inputs?.Deletion);
            readPhase?.Invoke(CrashOrigin.Ks2ReadReceipt);
            bool? confirmedTargetsMatch=confirmedReadback is { } proof ? Matches(proof) && proof.Earlier.All(Matches) : null;
            // The context menu and toolbar share this exact native image.
            // Prepare once on the existing worker; a different sheet/readback
            // cannot borrow its index. Keep all write admission checks separate.
            readPhase?.Invoke(CrashOrigin.Ks2PrepareInput);
            if (inputs is not null && sheet is not null && sheet.NativeOwner == ((long)contractId,id) &&
                KsBatchSelection.PrepareSheet(sheet, ct) && details?.SmrMode!="pos" &&
                inputs.Quantities.Values.FirstOrDefault() is {} direct && PlainActCellHeader(direct.Header) &&
                acts.FirstOrDefault(a=>a.Id==id) is {RowsExact:true,Signed:false} exact)
                KsQuantityPreview.PrepareExactMaterials(exact,sheet,ct);
            return new ActLoadSnapshot(acts,id,"",sheet,details,totals,rules,shared,false,
                ScopedCursor:cursor,ScopedInputs:inputs,ScopedCreationEnabled:create,
                EnabledKinds:checkpoint.EnabledKinds,FeedHistoryLost:checkpoint.HistoryLost,LinkedGroup:linkedGroup,
                LinkedReportLinesConfirmed:linkedReportLinesConfirmed,ConfirmedTargetsMatch:confirmedTargetsMatch,
                ScopedAgreementId:expectedAgreementId);
        },token);
    }

    private static bool ReadContractWriteAccess(SqlConnection conn, int contractId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Match the normal SQL mutation policy; preview and write-test databases are not ordinary writable targets.
        if (!SqlSchemaCompatibility.IsWritablePilot(conn.Database, conn.DataSource)) return false;
        using var cmd = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.contracts c " +
            "JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id " +
            "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 " +
            "AND CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))=N'READ_WRITE'", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        var result = token.CanBeCanceled ? cmd.ExecuteScalarAsync(token).GetAwaiter().GetResult() : cmd.ExecuteScalar();
        token.ThrowIfCancellationRequested();
        return SqlInteger.RequireInt64(result) == 1L;
    }

    // Only ordinary reads can be cancelled by navigation. The default protects
    // existing post-write callers, including recovery after an uncertain result.
    private bool _actLoadRequired;
    private long _activeReadActId;
    private long? _resumeActId;
    private TaskCompletionSource<bool>? _confirmedActAttachmentWait;

    private async Task<bool> WaitForConfirmedActAttachmentAsync(Window owner, Func<bool> sameOwner)
    {
        while (sameOwner())
        {
            if (Window.GetWindow(this) is { } host && !ReferenceEquals(host, owner))
                return false;
            if (IsLoaded && IsVisible && owner.IsLoaded && ReferenceEquals(Window.GetWindow(this), owner)) return true;
            var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _confirmedActAttachmentWait = wait;
            var ownerClosed = false;
            void OwnerClosed(object? sender, EventArgs args)
            {
                ownerClosed = true;
                wait.TrySetResult(false);
            }
            owner.Closed += OwnerClosed;
            try
            {
                // A Loaded notification can already have queued the
                // continuation when the owner closes on the same Dispatcher.
                if (!await wait.Task || ownerClosed) return false;
            }
            finally
            {
                owner.Closed -= OwnerClosed;
                _confirmedActAttachmentWait = null;
            }
        }
        return false;
    }

    private void UpdateActReadVisibility()
    {
        UpdateScopedActPolling();
        if (IsLoaded) _confirmedActAttachmentWait?.TrySetResult(true);
        if (!IsLoaded || !IsVisible)
        {
            ClearOpeningActRows();
            _actExportCancellation?.Cancel();
            CancelHiddenActRead();
        }
        else ResumeActReadIfNeeded();
    }

    private void CancelHiddenActRead()
    {
        if (_actLoadRequired || ActWritePending || _actLoadCancellation is not { } cancellation ||
            cancellation.IsCancellationRequested) return;
        _resumeActId = _activeReadActId;
        cancellation.Cancel();
    }

    private void ResumeActReadIfNeeded()
    {
        if (!IsLoaded || !IsVisible || _loadingAct || _building || ActWritePending ||
            ScopedActReadBlocked || _resumeActId is not long id) return;
        _ = ReloadAsync(id, reuseList: true, requiredReadback: false);
    }

    private void BeginActLoadingPresentation()
    {
        // Never expose commands for retained old rows while the revision is
        // unconfirmed. Keep the surrounding list available for another selection.
        ClearOpeningActRows();
        var retain = _sheet is not null && EditorRoot.Visibility == Visibility.Visible;
        var wasBuilding = _building;
        _building = true;
        try
        {
            EditorRoot.IsEnabled = false;
            EmptyPanel.Visibility = Visibility.Collapsed;
            if (!retain) EditorRoot.Visibility = Visibility.Collapsed;
            ActLoadingPanel.VerticalAlignment = retain ? VerticalAlignment.Top : VerticalAlignment.Center;
            ActLoadingPanel.Visibility = Visibility.Visible;
        }
        finally { _building = wasBuilding; }
        SetStatus("Загрузка КС-2 из SQL Server…");
    }

    private void EndActLoadingPresentation()
    {
        ClearOpeningActRows();
        ActLoadingPanel.Visibility = Visibility.Collapsed;
        EditorRoot.IsEnabled = true;
    }

    private async Task<bool?> ReloadAsync(long? requestedActId, bool reuseList, bool requiredReadback = true,
        ActLoadSnapshot? prefetched = null, ScopedConfirmedAct? confirmedReadback = null)
    {
        if (_contractId == 0 || ActWritePending || _actLoadRequired ||
            (!requiredReadback && ScopedActReadBlocked)) return null;
        if (prefetched is null) _scopedActPollCancellation?.Cancel();
        else if (confirmedReadback is null && !CanPollScopedAct() || prefetched.ReusePublished) return null;
        var requested = requestedActId ?? SelectedActId;
        var historyReadback = ScopedHistoryReadbackFor(requested);
        RememberActViewport();
        _actExportCancellation?.Cancel();
        if (!requiredReadback && IsLoaded && !IsVisible)
        {
            CancelHiddenActRead();
            _resumeActId = requested;
            _revision = "";
            _publishedActRevision = "";
            BeginActLoadingPresentation();
            return null;
        }
        _resumeActId = null;
        _actLoadRequired = requiredReadback;
        _activeReadActId = requested;
        var generation = ++_actLoadGeneration;
        using var cancellation = new CancellationTokenSource();
        var previous = _actLoadCancellation;
        _actLoadCancellation = cancellation;
        previous?.Cancel();
        var token = requiredReadback ? CancellationToken.None : cancellation.Token;
        var connectionString = _connectionString;
        var contractId = _contractId;
        var cachedActs = reuseList && _scopedReadNonce is null ? _acts.ToList() : null;
        var cachedRevision = _actsRevision;
        var cachedContext = reuseList ? CaptureReadContext(connectionString, contractId) : null;
        var exactRequested = _exactOverviewActId == requested || (_scopedReadNonce is not null && requested > 0);
        var scopedNonce = _scopedReadNonce;
        var readPhase = scopedNonce is null ? CrashOrigin.Ks2ReadLegacy : CrashOrigin.Ks2ReadOwner;
        var scopedEditable = _scopedEditable;
        var ownerCursor = _scopedActFeedCursor ?? ScopedReadCursor ?? _scopedActLaunchCursor;
        var observedCursor = _scopedActFeedCursor;
        // A failed read or a same-owner rebind revokes edit admission, not
        // the retention basis of the still-owned local history.
        var publishedCursor = ScopedReadCursor ?? _scopedHistoryCursor;
        var launchCursor = _scopedActLaunchCursor;
        var expectedAgreementId = _scopedActAgreementId;
        SqlWriteFeedCursor? acceptedCursor = null;
        bool? publishedTargetsMatch = null;
        var linked = _ownedLinkedAct;
        bool SameLoadOwner() => !(contractId != _contractId ||
            connectionString != _connectionString || scopedNonce != _scopedReadNonce ||
            scopedEditable != _scopedEditable || expectedAgreementId != _scopedActAgreementId ||
            !ReferenceEquals(linked, _ownedLinkedAct));
        var attachment = _exportAttachmentGeneration;
        var readbackActId = _actId;
        bool LogicalLoadCurrent() => !(token.IsCancellationRequested || generation != _actLoadGeneration) && SameLoadOwner();
        bool ConfirmedAttachmentCurrent() => confirmedReadback is null ||
            attachment == _exportAttachmentGeneration && IsLoaded && IsVisible &&
            ReferenceEquals(confirmedReadback.Pending.Owner, Window.GetWindow(this));
        bool LoadOwnerCurrent() => LogicalLoadCurrent() && ConfirmedAttachmentCurrent();
        bool SameReadbackSelection() => LogicalLoadCurrent() && _actId == readbackActId;
        bool RetryAttachmentOnly()
        {
            if (confirmedReadback is null || !SameReadbackSelection() || ConfirmedAttachmentCurrent())
                return false;
            prefetched=null; // verify again on the new attachment, never republish an old prepared image.
            if (ScopedReadCursor is { } current)
            {
                // Publication reached the cursor before a synchronous hook
                // detached the view. Carry that valid observation into the
                // new read, but revoke admission while waiting.
                ownerCursor = observedCursor = publishedCursor = current;
                ScopedReadCursor = null;
            }
            return true;
        }
        // The parent tab may observe a newer compatible checkpoint on return.
        // A mandatory read retains the same receipt and owner, and can adopt
        // only that read floor. A normal/cross-owner reload still fails closed.
        bool AdoptRequiredLaunchAdvance()
        {
            if (ReferenceEquals(launchCursor,_scopedActLaunchCursor)) return false;
            if (!requiredReadback || scopedNonce is null || _scopedActLaunchCursor is not {IsPartial:false} live ||
                launchCursor is not null && !live.IsCompletedContinuationOf(launchCursor))
                throw new SqlWriteDependencyException("Изменилось поколение журнала КС-2. Откройте рабочее пространство заново.");
            launchCursor=live;
            return true;
        }
        bool CoversLaunch(ActLoadSnapshot snapshot) => launchCursor is null ||
            snapshot.ScopedCursor?.IsCompletedContinuationOf(launchCursor)==true;
        bool RetryAdvancedWorkspaceFloor(ActLoadSnapshot snapshot)
        {
            if (!AdoptRequiredLaunchAdvance() || CoversLaunch(snapshot)) return false;
            prefetched=null;
            // A synchronous binding callback may already have exposed its
            // cursor. Revoke admission and carry only that completed observation.
            if (ScopedReadCursor is { } current)
            {
                ownerCursor = observedCursor = publishedCursor = current;
                ScopedReadCursor = null;
                _scopedInputs=null;
            }
            return true;
        }
        ScopedReadCursor = null;
        _scopedInputs = null;
        _scopedCreationEnabled=false;
        _loadingAct = true;
        _contractLocked = true;
        _loadFailed = false;
        _publishedActRevision = "";
        _revision = "";
        // Keep the published act ID and rows together until the next coherent
        // snapshot arrives. The loading banner is separate from the empty state.
        BeginActLoadingPresentation();

        try
        {
        ReadAttached:
            ActLoadSnapshot loaded;
            do
            {
                if (!LogicalLoadCurrent()) return null;
                if (confirmedReadback is { } confirmed)
                {
                    if (!ConfirmedAttachmentCurrent()) prefetched=null;
                    if (!await WaitForConfirmedActAttachmentAsync(confirmed.Pending.Owner, SameReadbackSelection) ||
                        !SameReadbackSelection())
                        return null;
                    attachment = _exportAttachmentGeneration;
                }
                if (requiredReadback)
                {
                    AdoptRequiredLaunchAdvance();
                    if (prefetched is not null && !CoversLaunch(prefetched)) prefetched=null;
                }
                try
                {
                    // The ordinary receipt prefetch is the same complete
                    // native read. Reuse its reader after a simple attachment
                    // change only if its exact owner and both captured cursor
                    // floors cover the original readback obligations.
                    var ordinaryReadback=confirmedReadback is { Pending.OrdinaryHistoryReadback:true } own &&
                        own.Pending.ActId==requested && linked is null && publishedCursor is not null &&
                        own.Pending.Cursor.IsCompletedContinuationOf(publishedCursor) && publishedCursor.IsCompletedContinuationOf(own.Pending.Cursor) &&
                        (ownerCursor is null || (_scopedActFeedCursor??own.Pending.Cursor).IsCompletedContinuationOf(ownerCursor));
                    readPhase = ordinaryReadback ? CrashOrigin.Ks2ReadReceipt :
                        scopedNonce is null ? CrashOrigin.Ks2ReadLegacy : CrashOrigin.Ks2ReadOwner;
                    loaded = prefetched ?? (ordinaryReadback
                        ? await _readActCellSnapshot(confirmedReadback!.Pending,confirmedReadback!,token)
                        : scopedNonce is null
                        ? await Task.Run(() => ReadActSnapshot(connectionString, contractId,
                            requested, cachedActs, cachedRevision, token, cachedContext, exactRequested), token)
                        : await ReadOwnedActSnapshotAsync(connectionString,scopedNonce,contractId,requested,exactRequested,scopedEditable,token,displayed:ownerCursor,linked:linked,
                            requiredDisplayed:publishedCursor,launchCursor:launchCursor,
                            requireLinkedReportProof:linked?.ExpectedReportLines is not null && _publishedActId == 0,
                            confirmedReadback:confirmedReadback ?? historyReadback,
                            expectedAgreementId: expectedAgreementId, readPhase: phase => readPhase = phase));
                }
                catch (Exception ex) when (ex is not SqlWriteDependencyException &&
                    LogicalLoadCurrent() && !ConfirmedAttachmentCurrent())
                {
                    // Ignore only a read that lost its visual attachment.
                    // Retry the same receipt, never the write, on reattachment.
                    continue;
                }
                if (!LogicalLoadCurrent()) return null;
                if (requiredReadback && RetryAdvancedWorkspaceFloor(loaded)) continue;
                if (ConfirmedAttachmentCurrent()) break;
            } while (true);
            if (!LoadOwnerCurrent()) return null;
            if (scopedNonce is not null && loaded.ScopedAgreementId != expectedAgreementId)
                throw new SqlWriteDependencyException("Не подтверждена юридическая принадлежность КС-2.");
            if (scopedNonce is not null && (loaded.ScopedCursor is not { IsPartial:false } next ||
                ownerCursor is not null && !next.IsCompletedContinuationOf(ownerCursor) ||
                publishedCursor is not null && !next.IsCompletedContinuationOf(publishedCursor) ||
                launchCursor is not null && !next.IsCompletedContinuationOf(launchCursor) ||
                !ReferenceEquals(observedCursor, _scopedActFeedCursor) ||
                !ReferenceEquals(launchCursor, _scopedActLaunchCursor)))
                throw new SqlWriteDependencyException("Изменилось поколение журнала КС-2. Откройте рабочее пространство заново.");
            // The immutable act list and sheet belong to the same SQL Snapshot,
            // including when the feed prefetched it. Check the original on
            // first publication (and its retries), not on later refreshes.
            readPhase = CrashOrigin.Ks2PrepareRows;
            var mayCheckOpening = loaded.PreparedRows is null && loaded.Sheet is not null && loaded.Rules is not null &&
                !loaded.FeedHistoryLost && confirmedReadback is null && historyReadback is null &&
                (linked is null || !scopedEditable && _publishedActId == 0) &&
                // Legacy ReadActSnapshot returns only after its complete revision fence.
                (scopedNonce is not null || !string.IsNullOrEmpty(loaded.Revision));
            var requireLinkedMember = linked is not null && _publishedActId == 0;
            var openingMember = requireLinkedMember || mayCheckOpening
                ? ReadOpeningActMember(contractId, loaded.ActId, loaded.Sheet, loaded.Details, loaded.Acts,
                    schema32: scopedNonce is not null, requireSelection: requireLinkedMember, token: token)
                : default;
            if (linked is not null && _publishedActId == 0)
            {
                if (loaded.ActId != linked.ExpectedAct.Id ||
                    openingMember.Selected != linked.ExpectedAct ||
                    loaded.LinkedGroup != linked.ExpectedGroup ||
                    linked.ExpectedReportLines is not null && !loaded.LinkedReportLinesConfirmed)
                    throw new SqlWriteDependencyException("КС-2 изменилась после выбора. Откройте её заново из актуального списка.");
            }
            if (loaded.PreparedRows is null && loaded.Sheet is { } sheet && loaded.Rules is { } rules)
            {
                // The full native SQL read (including rights, selection and linked report)
                // already finished. Only presentation may proceed in parallel with formatting.
                // A linked view can offer its prefix only on the first read-only
                // publication, after the exact member/group/report proof above.
                var checkedOpening = mayCheckOpening && openingMember.CheckedOwner;
                var filterState = CaptureActFilter();
                var words = GridSearchQuery.Words(filterState.Search);
                _actViewports.TryGetValue(new ViewportKey(connectionString, contractId, loaded.ActId), out var saved);
                var sameSavedFilter = saved is not null && saved.Filter == filterState;
                var sort = sameSavedFilter ? saved!.Sort : ActGrid.Items.SortDescriptions.ToArray();
                var culture = ActGrid.Items.Culture;
                var savedTop = sameSavedFilter ? saved!.TopAnchor?.Row : null;
                var projected = words.Length != 0 || filterState.OnlyAct || filterState.OnlyRest || filterState.OnlyRestOutside ||
                    sort.Length != 0 || savedTop is not null;
                // Once the newly selected act's exact snapshot is available,
                // retire the previous disabled act before offering its first rows.
                // Idle refresh and mandatory readback keep their existing atomic route.
                if (checkedOpening && !requiredReadback && prefetched is null && _sheet is not null &&
                    loaded.ActId != _publishedActId && LoadOwnerCurrent() && IsLoaded && IsVisible &&
                    !GridEditInteraction.HasLayoutBlockingEdit(ActGrid))
                {
                    var wasBuilding = _building;
                    _building = true;
                    try { ClearActSheetState(); }
                    finally { _building = wasBuilding; }
                    if (!LoadOwnerCurrent()) return null;
                    EditorRoot.Visibility = Visibility.Collapsed;
                }
                bool SameVisit() => LoadOwnerCurrent() && IsLoaded && IsVisible && _sheet is null &&
                    _loadingAct && attachment == _exportAttachmentGeneration &&
                    ReferenceEquals(observedCursor, _scopedActFeedCursor) && ReferenceEquals(launchCursor, _scopedActLaunchCursor);
                bool SameFilter() => CaptureActFilter() == filterState;
                bool MayShowPrefix() => !filterState.SameGroup && checkedOpening && SameVisit() && (_openingGrid is not null || !EditorRoot.IsEnabled) &&
                    SameFilter() && !GridEditInteraction.HasLayoutBlockingEdit(ActGrid);
                var limit = MayShowPrefix() ? EstimateRowViewIndex.OpeningViewportRowBudget(ActualHeight, chrome: 0,
                    rowHeight: OpeningGridRows.RowHeightBound(ActGrid)) : 0;
                // No retained foreign collection may receive this snapshot. Only
                // a cold exact owner can replace an old disabled source here.
                if (limit > 0 && ActGrid.ItemsSource is not null) ActGrid.ItemsSource = null;
                var prefix = !projected && limit > 0 && (long)sheet.Positions.Count + sheet.Systems.Count > limit
                    ? new TaskCompletionSource<KsRowVm[]>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
                var roundRows = rules.Has(sheet.Form, "round_rows");
                var details = loaded.Details;
                // Both consumers use the full native act list and contract totals from
                // this SQL Snapshot, not the partially formatted row collection. The
                // linked member/group/report proof remains mandatory; an ordinary
                // unsigned scoped editor may show the same read-only line before admission.
                var ordinaryUnsignedOpening = linked is null && scopedNonce is not null && scopedEditable &&
                    loaded.ScopedCursor is { IsPartial:false } && details is { Signed:false, ContractLocked:false };
                var openingActs = loaded.Acts;
                var openingTotals = loaded.Totals;
                var openingAct = openingMember.Selected;
                ActFooter? openingFooter = null;
                var preparation = Task.Run<IReadOnlyList<KsRowVm>>(() =>
                {
                    if (limit > 0 && (linked is not null || ordinaryUnsignedOpening) &&
                        checkedOpening && openingAct is not null && openingTotals?.Id == contractId)
                        openingFooter = ActFooter.For(openingActs, openingAct, openingTotals, token);
                    var all = PrepareActGridRows(sheet, details, roundRows, token, limit,
                        prefix is null ? null : rows => prefix.TrySetResult(rows));
                    return prefix is null && !projected ? new ObservableCollection<KsRowVm>(all) : all;
                }, token);
                ObservableCollection<KsRowVm>? mounted = null;
                if (prefix is not null)
                {
                    await Task.WhenAny(prefix.Task, preparation);
                    if (prefix.Task.IsCompletedSuccessfully && MayShowPrefix())
                    {
                        var paint = OfferActGridAsync(generation, sheet, loaded.ScopedCursor!, await prefix.Task,
                            MayShowPrefix, SameVisit, () => preparation, loaded.Revision, loaded.ActId, linkedFooter: openingFooter);
                        await Task.WhenAll(paint, preparation);
                        mounted = await paint;
                    }
                }
                var formatted = await preparation;
                if (projected && limit > 0 && MayShowPrefix())
                {
                    var view = await Task.Run(() => PrepareOpeningActView(formatted, sheet, words, filterState.OnlyAct, filterState.OnlyRest,
                        filterState.OnlyRestOutside, sort, culture, limit, savedTop, token), token);
                    if (MayShowPrefix())
                        mounted = await OfferActGridAsync(generation, sheet, loaded.ScopedCursor, formatted,
                            MayShowPrefix, SameVisit, () => preparation, loaded.Revision, loaded.ActId, view, SameFilter, openingFooter);
                }
                loaded = loaded with { PreparedFooter = openingFooter, PreparedRows = mounted ?? formatted as ObservableCollection<KsRowVm> ??
                    await Task.Run(() => new ObservableCollection<KsRowVm>(formatted), token) };
                if (RetryAttachmentOnly()) goto ReadAttached;
                if (RetryAdvancedWorkspaceFloor(loaded)) goto ReadAttached;
                if (!LoadOwnerCurrent()) return null;
                if (!ReferenceEquals(observedCursor, _scopedActFeedCursor) || !ReferenceEquals(launchCursor, _scopedActLaunchCursor))
                    throw new SqlWriteDependencyException("Изменилось поколение журнала КС-2. Откройте рабочее пространство заново.");
            }
            // Keep the accepted SQL observation even if clearing history or binding the UI fails.
            readPhase = CrashOrigin.Ks2Publish;
            acceptedCursor = loaded.ScopedCursor;
            _building = true;
            ClearActSheetState();
            if (RetryAttachmentOnly()) goto ReadAttached;
            if (RetryAdvancedWorkspaceFloor(loaded)) goto ReadAttached;
            if (!LoadOwnerCurrent()) return null;
            _acts = loaded.Acts;

            if(scopedNonce is not null && (_scopedHistoryReadback is not null && historyReadback is null ||
                loaded.FeedHistoryLost || _scopedHistoryActId!=loaded.ActId ||
                loaded.ScopedCursor?.IsCompletedContinuationOf(_scopedHistoryCursor)!=true ||
                _scopedActFeedCursor is not null && !loaded.ScopedCursor!.IsCompletedContinuationOf(_scopedActFeedCursor)))
                ResetScopedActHistory();
            _actId = readbackActId = loaded.ActId;
            _exactOverviewActId = null;
            var applied = ApplyActSnapshot(loaded, LoadOwnerCurrent);
            if (RetryAttachmentOnly()) goto ReadAttached;
            if (RetryAdvancedWorkspaceFloor(loaded)) goto ReadAttached;
            if (!LoadOwnerCurrent() || !applied) return null;
            _actsRevision = loaded.Revision;
            _revision = loaded.Revision;
            ScopedReadCursor = loaded.ScopedCursor;
            _scopedHistoryCursor = loaded.ScopedCursor;
            _scopedActFeedCursor = loaded.ScopedCursor;
            _scopedActFeedKinds = loaded.EnabledKinds;
            _scopedHistoryActId = loaded.ActId;
            _scopedInputs = loaded.ScopedInputs;
            _scopedCreationEnabled=loaded.ScopedCreationEnabled;
            if((confirmedReadback ?? historyReadback) is not null && loaded.ConfirmedTargetsMatch!=true)
            {
                _scopedUndo.Clear(); _scopedRedo.Clear();
            }
            ApplyScopedInputAccess();
            if (RetryAttachmentOnly()) goto ReadAttached;
            if (RetryAdvancedWorkspaceFloor(loaded)) goto ReadAttached;
            if (!LoadOwnerCurrent()) return null;
            RememberReadContext(loaded);
            _publishedActId = loaded.ActId;
            _publishedActRevision = loaded.Revision;
            var keptOpeningView = CompleteOpeningActRows(generation, _sheet, ScopedReadCursor, _rows, loaded.Revision);
            EndActLoadingPresentation();
            if (RetryAttachmentOnly()) goto ReadAttached;
            if (RetryAdvancedWorkspaceFloor(loaded)) goto ReadAttached;
            if (!LoadOwnerCurrent()) return null;
            if (!keptOpeningView) RestoreActViewport(generation);
            if (RetryAttachmentOnly()) goto ReadAttached;
            if (RetryAdvancedWorkspaceFloor(loaded)) goto ReadAttached;
            if (!LoadOwnerCurrent()) return null;
            publishedTargetsMatch = loaded.ConfirmedTargetsMatch;
            if (historyReadback is not null && ReferenceEquals(_scopedHistoryReadback, historyReadback))
            {
                if (!ReferenceEquals(historyReadback.Pending.Owner, Window.GetWindow(this)))
                {
                    _scopedUndo.Clear(); _scopedRedo.Clear();
                }
                _scopedHistoryReadback = null;
                if (confirmedReadback is null && publishedTargetsMatch==false)
                    SetStatus("Запись подтверждена SQL, но значения уже изменены. История КС-2 сброшена.",true);
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // A newer selection or navigation owns the UI. No write was cancelled.
        }
        catch (Exception ex)
        {
            if (confirmedReadback is { } confirmed && RetryAttachmentOnly())
            {
                // A proven epoch/dependency failure must not trigger another
                // read. Deliver it only when its original window is back.
                if (!await WaitForConfirmedActAttachmentAsync(confirmed.Pending.Owner, SameReadbackSelection) ||
                    !SameReadbackSelection())
                    return null;
                attachment = _exportAttachmentGeneration;
            }
            if (!LoadOwnerCurrent()) return null;
            _building = true;
            _revision = "";
            _actsRevision = "";
            _loadFailed = true;
            if (ex is not SqlWriteDependencyException) App.RecordKsReadFailure(readPhase, ex);
            _contractLocked = true;
            _actReadContext = null;
            ScopedReadCursor = null;
            if (scopedNonce is not null)
                _scopedActFeedCursor = acceptedCursor ?? observedCursor;
            _scopedInputs = null;
            _scopedCreationEnabled = false;
            _actId = requested; // Retry the requested act, not the retained old one.
            ShowActUnavailable(ex.Message);
            if (!LoadOwnerCurrent()) return null;
            EndActLoadingPresentation();
            if (!LoadOwnerCurrent()) return null;
            SetStatus("Ошибка чтения акта: " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_actLoadCancellation, cancellation))
            {
                _actLoadCancellation = null;
                _actLoadRequired = false;
            }
            if (generation == _actLoadGeneration)
            {
                ClearOpeningActRows();
                _loadingAct = false;
                _building = false;
                if (LoadOwnerCurrent())
                {
                    UpdateSelectionQty();
                    if (LoadOwnerCurrent()) ActsChanged?.Invoke(this, EventArgs.Empty);
                }
                if (generation == _actLoadGeneration && SameLoadOwner()) ResumeActReadIfNeeded();
            }
        }
        return LoadOwnerCurrent() ? publishedTargetsMatch : null;
    }
}
