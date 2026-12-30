using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_area_by_system";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal bool RectangularOnly => original.RectangularOnly;
    internal bool WholeContract => original.Whole;
    private bool CreatesWhole => original.NewWholeSystemOrder.HasValue;
    private int GeneratedCount => original.Groups.Count+(CreatesWhole?1:0);
    private readonly Original original;
    private readonly CellWriteBaseline before;
    private readonly Inverse? inverse;
    private readonly Inverse? renewalSource;
    private readonly int? onlyGroup;
    private readonly int[] previouslyExpanded;
    private readonly long[]? recollapseIds;
    private readonly ProtectedOriginal protectedOriginal;
    internal bool IsExpansion => inverse is not null;
    // A selected-group Redo owns only that physical group's local inverse.
    // The durable V2 marker can independently authenticate a surviving sibling.
    internal bool IsPartialOwnRecollapse => inverse is null && onlyGroup.HasValue;

    private sealed record Inverse(SqlWriteGeneratedIds.RequestIdentity Source, long[] Ids);

    private SqlAreaBySystemCommand(string nonce, Original original, Guid operation, Guid owner, Inverse? inverse,
        int? onlyGroup = null, long[]? recollapseIds = null, int[]? previouslyExpanded = null, Inverse? renewalSource = null,
        ProtectedOriginal? retainedOriginal = null)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))
            throw new ArgumentException("Требуется привязка к S-01.", nameof(nonce));
        FixtureNonce = nonce;
        this.original = original;
        this.inverse = inverse;
        this.renewalSource = renewalSource;
        this.onlyGroup = onlyGroup;
        this.recollapseIds = recollapseIds;
        this.previouslyExpanded = previouslyExpanded ?? [];
        before = inverse is not null ? original.ProjectExpanded(inverse.Ids, this.previouslyExpanded) :
            recollapseIds is not null && onlyGroup.HasValue
                ? original.ProjectExpanded(recollapseIds, ExpandedThroughThisGroup()) : original.Image;
        var targetSection=original.ExistingWholeSystemId ?? (CreatesWhole ? (inverse??renewalSource)?.Ids[^1] : null);
        var beforeFingerprint=before.DocumentFingerprintV1();
        protectedOriginal=retainedOriginal??ProtectedOriginal.Capture(original,beforeFingerprint,GeneratedCount);
        var sourceOperation=(CreatesWhole || original.SourceMarker is not null) ?
            (inverse??renewalSource)?.Source.OperationId : null;
        Intent=BuildIntent(original,operation,owner,inverse is not null,onlyGroup,targetSection,beforeFingerprint,
            protectedOriginal.Digest,sourceOperation);
        if (original.Principal is not null && inverse is null)
        {
            // A re-collapse may allocate a fresh section and fresh summaries.
            // Retain the immutable V2 original; renew only the addressed locator.
            var key=AreaLocator.From(Intent,protectedOriginal.PayloadSize(GeneratedCount));
            if(original.SourceMarker is not null)
                key=key with { BeforeHash=beforeFingerprint, Group=onlyGroup, Section=targetSection, Prior=sourceOperation };
            this.original=original.WithMarker(key.ToString());
        }
    }

    private static SqlWriteIntent BuildIntent(Original original,Guid operation,Guid owner,bool expands,
        int? onlyGroup,long? targetSection,string beforeFingerprint,string originalDigest,Guid? sourceOperation)
    {
        var target=new SqlWriteTarget(SqlWriteEntity.Contract,original.Identity.ContractId,onlyGroup.HasValue?"m2_group":"m2_mode");
        var marker=onlyGroup is int group ?
            FormattableString.Invariant($"{group}/{targetSection??original.Groups[group].OriginalSystemId}/{original.Groups[group].Key}") :
            original.Mode;
        var empty=onlyGroup.HasValue?null:"";
        var dependencies=original.Identity.Dependencies().Append(new(
            new(SqlWriteEntity.Contract,original.Identity.ContractId,"m2_document_image"),SqlWriteValue.From(beforeFingerprint))).Append(new(
            new(SqlWriteEntity.Contract,original.Identity.ContractId,"m2_native_preimage"),SqlWriteValue.From(originalDigest)));
        if(original.Principal is {} principal)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"m2_owner_sid"),SqlWriteValue.From(principal)));
        if(original.NewWholeSystemOrder.HasValue)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"m2_new_section_order"),SqlWriteValue.From(original.NewWholeSystemOrder)));
        if(sourceOperation.HasValue)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"m2_source_operation"),SqlWriteValue.From(sourceOperation.Value)));
        return new(operation,owner,FixtureKind,
            [new(target,SqlWriteValue.From(expands?marker:empty),SqlWriteValue.From(expands?empty:marker))],
            dependencies,protocolEpoch:original.Identity.ProtocolEpoch);
    }

    internal static SqlAreaBySystemCommand Prepare(string nonce, Original original, Guid operation, Guid owner) =>
        new(nonce, original, operation, owner, null);

    private int[] ExpandedThroughThisGroup() => [.. previouslyExpanded, onlyGroup!.Value];

    private int[] AffectedGroups() => onlyGroup is int selected ? [selected] :
        Enumerable.Range(0, original.Groups.Count).Except(previouslyExpanded).ToArray();

    // Before undoing an expansion (or after applying it) every group in
    // this set is back at its original home. Only the last one removes the section.
    private int[] ExpansionResult() => onlyGroup.HasValue ? ExpandedThroughThisGroup() :
        Enumerable.Range(0, original.Groups.Count).ToArray();

    private bool ExpandsLastGroup => onlyGroup is null || previouslyExpanded.Length + 1 == original.Groups.Count;

    private Inverse HistoryIds(SqlWriteExecutionResult result, Guid owner)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        if (inverse is not null && !CreatesWhole) return inverse;
        var ids = ReadOwnIds(receipt.GeneratedIdentity, new(Intent));
        if (inverse is not null && !ids.SequenceEqual(inverse.Ids) || !RenewalMatches(ids))
            throw new SqlWriteDependencyException("Нет защищённых ID собственной операции м².");
        return new(new(Intent), ids);
    }

    private bool RenewalMatches(long[] ids)
    {
        if (renewalSource is null) return true;
        var prior = renewalSource.Ids;
        if (ExpandsLastGroup ? ids[^1] == prior[^1] : ids[^1] != prior[^1]) return false;
        var affected = AffectedGroups().ToHashSet();
        var retired = prior[..^1].ToHashSet();
        return Enumerable.Range(0,original.Groups.Count)
            .All(i => affected.Contains(i) ? !retired.Contains(ids[i]) : ids[i] == prior[i]);
    }

    internal bool HasOwnUnexpandedGroups(SqlWriteExecutionResult result, Guid owner)
    {
        if (removal is not null) return false;
        _ = HistoryIds(result,owner);
        return inverse is null || onlyGroup.HasValue && previouslyExpanded.Length + 1 < original.Groups.Count;
    }

    internal bool HasOwnSummary(SqlWriteExecutionResult result, Guid owner, long summaryId)
    {
        if (removal is not null) return false;
        if (inverse is not null && onlyGroup is null) return false;
        var ids = HistoryIds(result,owner).Ids;
        var index = Array.IndexOf(ids, summaryId,0,original.Groups.Count);
        return index >= 0 && !previouslyExpanded.Contains(index) &&
            (inverse is not null ? index != onlyGroup : onlyGroup is not int one || index == one);
    }

    internal SqlAreaBySystemCommand PrepareOwnExpand(SqlWriteExecutionResult result, Guid operation, Guid owner,
        long? summaryId = null)
    {
        if (removal is not null || inverse is not null && (onlyGroup is null ||
            (summaryId is null && previouslyExpanded.Length + 1 == original.Groups.Count)))
            throw new InvalidOperationException("Нет оставшихся сводных строк из собственной подтверждённой свёртки.");
        if (operation == Intent.OperationId || operation == inverse?.Source.OperationId)
            throw new ArgumentException("Для отмены нужен новый ID операции.", nameof(operation));
        var source = HistoryIds(result,owner);
        var expanded = inverse is not null ? ExpandedThroughThisGroup() : previouslyExpanded;
        var group = inverse is not null ? null : onlyGroup;
        if (summaryId is long selected)
        {
            var index = Array.IndexOf(source.Ids, selected,0,original.Groups.Count);
            if (index < 0 || expanded.Contains(index) || (inverse is null && group is int single && single != index))
                throw new SqlWriteDependencyException("Выбранная строка м² не принадлежит подтверждённой свёртке.");
            if (original.Groups.Count > 1) group = index;
        }
        return new(FixtureNonce, original, operation, owner, source, group, previouslyExpanded: expanded,
            retainedOriginal: protectedOriginal);
    }

    internal SqlAreaBySystemCommand PrepareOwnRedo(SqlWriteExecutionResult result, Guid operation, Guid owner)
    {
        if (inverse is null) throw new InvalidOperationException("Сначала требуется подтверждённое разворачивание.");
        if (operation == Intent.OperationId || operation == inverse.Source.OperationId)
            throw new ArgumentException("Для повтора нужен новый ID операции.", nameof(operation));
        var acknowledged = HistoryIds(result, owner);
        // Recreate only if the exact original preimage still matches. New ID
        // values become the next protected receipt, not a restored old guess.
        return new(FixtureNonce, original, operation, owner, null, onlyGroup,
            onlyGroup.HasValue || previouslyExpanded.Length != 0 ? inverse.Ids : null, previouslyExpanded,
            renewalSource: CreatesWhole ? acknowledged : null, retainedOriginal: protectedOriginal);
    }

    // Existing journal resolution returns the generic receipt without its
    // generated evidence. Recover from the immutable slot, never run DML again.
    internal SqlWriteExecutionResult AttachCommittedIds(SqlConnection conn, SqlTransaction tx,
        SqlWriteExecutionResult confirmed, CancellationToken token)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, confirmed);
        if (inverse is not null && !CreatesWhole) return confirmed;
        var evidence = SqlWriteGeneratedIds.ReadPayload(conn, tx, Intent, protectedOriginal.PayloadSize(GeneratedCount), token);
        _ = ReadOwnIds(evidence, new(Intent));
        if (receipt.GeneratedIdentity is { } emitted && !emitted.AsSpan().SequenceEqual(evidence))
            throw new SqlWriteDependencyException("Изменились подтверждённые ID м².");
        var withIds = new SqlWriteReceipt(Intent, receipt.Changes) { GeneratedIdentity = evidence };
        return new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, withIds, confirmed.AlreadyRecorded);
    }

    private long[] ReadOwnIds(byte[]? artifact, SqlWriteGeneratedIds.RequestIdentity source)
    {
        var ids = protectedOriginal.Decode(artifact ?? throw new InvalidDataException("Нет защищённых ID свёртки м²."),
            source, FixtureNonce, GeneratedCount, CreatesWhole);
        return CreatesWhole ? [..ids.Skip(1),ids[0]] : ids;
    }

    internal byte[] EncodeProtectedIds(IReadOnlyList<long> wireIds) =>
        protectedOriginal.Encode(Intent, FixtureNonce, wireIds, GeneratedCount, CreatesWhole);

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var scopes = original.Identity.IdentityScopes();
        if (CreatesWhole) scopes = scopes.Append(new(new(SqlWriteEntity.Contract,original.Identity.ContractId,SqlWriteScopeRole.Aggregate),
            SqlWriteLockMode.Exclusive));
        return new(scopes);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(Intent, intent))
            throw new ArgumentException("Требуется точная команда м².", nameof(intent));
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default))
            throw new SqlWriteDependencyException("В этой базе нет защищённого журнала состава м².");
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Свёртка м² требует точного терминального журнала состава.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        protectedOriginal.RequireNativeRows(original);
        RequireCurrent(conn, tx, before);
        if (removal is not null) return ApplyRemoval(conn,tx,removal);
        byte[]? created = null;
        long[] logicalIds;
        long? ownedSystem = null;
        long[]? removedPositions=null;
        long[] removedSystems=[];
        if (CreatesWhole && !Original.SupportsWholeCreation(conn,tx,default))
            throw new SqlWriteDependencyException("Не подтверждена схема связей для собственного служебного раздела м².");
        if (renewalSource is not null)
        {
            RequireStored(conn,tx,renewalSource,default);
            VerifyWholeEdges(conn,tx,renewalSource.Ids,ExpansionResult(),default);
        }
        var affected = AffectedGroups();
        CellWriteBaseline expected;
        if (inverse is null)
        {
            var ids = new List<long>();
            if (CreatesWhole)
            {
                if (renewalSource is not null && !ExpandsLastGroup)
                    ownedSystem = renewalSource.Ids[^1]; // A collapsed sibling still owns this section.
                else
                {
                    ownedSystem=SqlServerDatabase.FindOrCreateAreaSystem(conn,tx,original.Identity.ContractId,
                        requireNewOrder:original.NewWholeSystemOrder);
                    SqlServerDatabase.RequireAreaTargetEdges(conn,tx,ownedSystem.Value,empty:true);
                }
            }
            var result = SqlServerDatabase.CollapseAreaInTransaction(conn, tx, original.Identity.ContractId,
                wholeContract: WholeContract, "", original.Identity.ObjectId, original.Title,
                rectangularOnly: original.RectangularOnly, onCreatedSummary: ids.Add,
                onlySourceIds: recollapseIds is null ? null :
                    affected.SelectMany(index => original.Groups[index].Rows).Select(row => row.Id).ToHashSet(),
                existingWholeSystemId: original.ExistingWholeSystemId ?? ownedSystem, areaSource:original.SourceMarker);
            var rowCount = affected.Sum(index => original.Groups[index].Rows.Count);
            if (!result.Saved || result.ModeChanged != ExpandsLastGroup || result.Groups != affected.Length ||
                result.Rows != rowCount || ids.Count != affected.Length)
                throw new SqlWriteDependencyException("Изменился исходный состав свёртки м².");
            var replacements = ids;
            if (recollapseIds is not null)
            {
                ids = recollapseIds.Take(original.Groups.Count).ToList();
                for (var index = 0; index < affected.Length; index++) ids[affected[index]] = replacements[index];
            }
            logicalIds = ownedSystem is long system ? [..ids,system] : ids.ToArray();
            if (!RenewalMatches(logicalIds))
                throw new SqlWriteDependencyException("Изменились защищённые ID развёрнутых или оставшихся групп м².");
            expected = original.ProjectExpanded(logicalIds, previouslyExpanded);
            if (recollapseIds is not null)
            {
                var byId = expected.Snapshot.Rows("positions").ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
                foreach (var id in replacements)
                {
                    var projected = byId[id];
                    SqlServerDatabase.RestoreOwnAreaSummaryOrder(conn, tx, id,
                        SqlInteger.RequireInt64(projected["system_id"]), checked((int)SqlInteger.RequireInt64(projected["order"])));
                }
            }
            if(recollapseIds is not null && original.SourceMarker is { } renewed)
            {
                var untouched=Enumerable.Range(0,original.Groups.Count)
                    .Except(affected).Except(previouslyExpanded).ToArray();
                SqlServerDatabase.RefreshOwnAreaLocators(conn,tx,logicalIds,untouched,original,renewed);
            }
            created = EncodeProtectedIds(ownedSystem is long made ? [made,..ids] : ids);
        }
        else
        {
            RequireStored(conn,tx,inverse,default);
            logicalIds = inverse.Ids;
            if (CreatesWhole)
            {
                ownedSystem = logicalIds[^1];
                VerifyWholeEdges(conn,tx,logicalIds,previouslyExpanded,default);
                created = EncodeProtectedIds([ownedSystem.Value,..logicalIds[..^1]]);
            }
            var expanded = ExpansionResult();
            var clearMode = expanded.Length == original.Groups.Count;
            removedPositions=affected.Select(i=>logicalIds[i]).ToArray();
            if(clearMode && ownedSystem.HasValue) removedSystems=[ownedSystem.Value];
            SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,original.Identity.ContractId,removedPositions,removedSystems,
                allowOwnedAreaOrigins:false,requireSchema:!CreatesWhole,token:default);
            SqlServerDatabase.ExpandOwnAreaBySystemInTransaction(conn, tx, original, logicalIds, affected,
                clearMode, protectedOriginal.RequireMetadata, removeOwnedSystem:clearMode ? ownedSystem : null);
            expected = clearMode ? original.Image : original.ProjectExpanded(logicalIds,expanded);
        }

        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(x =>
            new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = created };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        RequireCurrent(conn, tx, expected);
        if(removedPositions is not null) SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,original.Identity.ContractId,removedPositions,removedSystems,
            allowOwnedAreaOrigins:false,requireSchema:!CreatesWhole,token:default,verifyRetiredPositions:!CreatesWhole);
        if (ownedSystem.HasValue)
        {
            if (!Original.SupportsWholeCreation(conn,tx,default))
                throw new SqlWriteDependencyException("Изменилась схема служебного раздела м².");
            VerifyPostEdges(conn,tx,logicalIds,default);
        }
        if (created is not null)
        {
            var stored = SqlWriteGeneratedIds.ReadPayload(conn, tx, intent, protectedOriginal.PayloadSize(GeneratedCount), default);
            if (stored is null || !stored.AsSpan().SequenceEqual(created))
                throw new SqlWriteDependencyException("Журнал не подтвердил точные ID м².");
        }
        return receipt;
    }

    private void RequireStored(SqlConnection conn,SqlTransaction tx,Inverse inverse,CancellationToken token)
    {
        var length = protectedOriginal.PayloadSize(inverse.Ids.Length);
        var payload = SqlWriteGeneratedIds.ReadPayload(conn, tx, inverse.Source, length, token);
        if (!ReadOwnIds(payload, inverse.Source).SequenceEqual(inverse.Ids))
            throw new SqlWriteDependencyException("Состав собственной свёртки м² не подтверждён журналом.");
    }

    // Explicit Expand can use an older step still held by this same local
    // session. Re-read its exact operation locator; never search by section name,
    // a visible summary ID or another user's journal session.
    internal void RequireStoredExpansionSource(SqlConnection conn,SqlTransaction tx,
        SqlWriteExecutionResult result,Guid owner,CancellationToken token) =>
        RequireStored(conn,tx,HistoryIds(result,owner),token);

    internal void RequireReadbackEdges(SqlConnection conn, SqlTransaction tx, SqlWriteExecutionResult result, CancellationToken token)
    {
        if (!CreatesWhole) return;
        if (!Original.SupportsWholeCreation(conn,tx,token))
            throw new SqlWriteDependencyException("Не подтверждена схема собственного раздела м².");
        var ids = HistoryIds(result,Intent.ClientSessionId).Ids;
        VerifyPostEdges(conn,tx,ids,token);
    }

    private static void VerifyWholeEdges(SqlConnection conn, SqlTransaction tx, long[] ids, int[] expanded, CancellationToken token)
    {
        var removedSystem = expanded.Length == ids.Length-1;
        SqlServerDatabase.RequireAreaTargetEdges(conn,tx,ids[^1],empty:removedSystem,
            removedSummaries:expanded.Length == 0 ? null : expanded.Select(i => ids[i]).ToArray(),
            removedSystem:removedSystem,token:token);
    }

    private void VerifyPostEdges(SqlConnection conn, SqlTransaction tx, long[] ids, CancellationToken token)
    {
        if (removal is not null)
        {
            if(!HasRemovalModule(conn,tx,token) || ids[0]!=removal.Summary || ids[1]!=removal.Section)
                throw new SqlWriteDependencyException("Не подтверждено восстановление собственной группы м².");
            CheckRemovalEdges(conn,tx,removal,deleted:!restoring,token);
            return;
        }
        var expanded = IsExpansion ? ExpansionResult() : previouslyExpanded;
        if (renewalSource is null)
        {
            VerifyWholeEdges(conn,tx,ids,expanded,token);
            return;
        }
        // Also fence retired identities that have been replaced in the new
        // receipt. If the section survived, one set of seeks covers both sets.
        var old = renewalSource.Ids;
        var retired = AffectedGroups().Select(i=>old[i]);
        if (old[^1] == ids[^1])
        {
            var absent = expanded.Select(i=>ids[i]).Concat(retired).ToArray();
            SqlServerDatabase.RequireAreaTargetEdges(conn,tx,ids[^1],empty:false,removedSummaries:absent,token:token);
            return;
        }
        VerifyWholeEdges(conn,tx,ids,expanded,token);
        SqlServerDatabase.RequireAreaTargetEdges(conn,tx,old[^1],empty:true,
            removedSummaries:retired.ToArray(),removedSystem:true,token:token);
    }

    private void RequireCurrent(SqlConnection conn, SqlTransaction tx, CellWriteBaseline expected)
    {
        var current = Original.ReadOwned(conn, tx, original.Identity.ContractId, default);
        if (current.Identity != original.Identity || original.Principal is { } principal && current.Principal!=principal ||
            !Original.MatchesImage(expected, current.Image))
            throw new SqlWriteDependencyException("КП или состав м² изменились. Обновите смету.");
    }

    internal bool MatchesReadback(Inspection observed, SqlWriteExecutionResult confirmed)
    {
        if (observed.Identity != original.Identity || original.Principal is { } principal && observed.Principal!=principal ||
            !SqlWriteReceipt.IsConfirmed(Intent.ClientSessionId, Intent, confirmed)) return false;
        if (removal is not null)
            return HistoryIds(confirmed,Intent.ClientSessionId).Ids.SequenceEqual(new[]{removal.Summary,removal.Section}) &&
                Original.MatchesImage(RemovalImage(removal,deleted:!restoring),observed.Image);
        if (CreatesWhole && inverse is not null &&
            !ReadOwnIds(confirmed.Receipt!.GeneratedIdentity,new(Intent)).SequenceEqual(inverse.Ids)) return false;
        if (inverse is not null) return Original.MatchesImage(
            onlyGroup.HasValue ? original.ProjectExpanded(inverse.Ids, ExpandedThroughThisGroup()) : original.Image, observed.Image);
        var ids=ReadOwnIds(confirmed.Receipt!.GeneratedIdentity, new(Intent));
        return RenewalMatches(ids) && Original.MatchesImage(original.ProjectExpanded(ids,previouslyExpanded),observed.Image);
    }
}
