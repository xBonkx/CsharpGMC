using System.Data;
using GmcSmeta.Core.Domain;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // The existing ordinary section delete is permanent. Never offer an
    // inverse based on a snapshot that was taken only to prove a deletion.
    private sealed record SectionDeletion(SqlSectionCreateCommand.Original Basis,long Id,long[] Systems,
        long[] Positions,string SourceDigest,IReadOnlyList<SqlServerDatabase.SectionEntry> Remaining,SectionDeletionRetained? Retained)
    {
        internal long[] RetiredIds => [..Systems,..Positions];
    }
    private sealed record OwnCreation(SqlSectionCreateCommand Command,SqlWriteReceipt Receipt);
    private readonly OwnCreation? ownCreation;
    internal bool IsOwnSectionUndo => ownCreation is not null;
    internal long? RetiredOwnSection => IsOwnSectionUndo ? sectionDeletion!.Id : null;
    private readonly SectionDeletion? sectionDeletion;
    internal bool IsPermanentSectionDelete => sectionDeletion is not null;

    // The old irreversible delete was not a create-system capability.
    // The strict SQL owner proof still gates legal/base ownership and acts.
    internal static bool SupportsSectionDeletion(SqlSectionIdentity owner) =>
        owner is { Schema32Fixture:true,Locked:false,StageOf:null,Kind:"kp" or "main" or "dop",ContractId:>0,ObjectId:>0 } &&
        owner.ProtocolEpoch!=Guid.Empty;

    internal static long[]? SectionDeletionClosure(SqlSectionCreateCommand.Original basis,long id)
    {
        if(id<=0 || !SupportsSectionDeletion(basis.Identity) ||
            basis.Sections.Count is <1 or >SqlSectionOrderOriginal.MaxSections ||
            basis.Sections.Any(s=>s.Native is null || s.Native.StageSource.HasValue)) return null;
        var entries=basis.Sections.Select(s=>new SqlSectionOrderOriginal.Entry(s.Id,s.ParentId,s.Order)).ToArray();
        try { SqlSectionOrderOriginal.RequireTree(entries,SqlSectionOrderOriginal.MaxSections,minEntries:1); }
        catch(SqlWriteDependencyException) { return null; }
        if(!entries.Any(e=>e.Id==id)) return null;
        return entries.Where(e=>e.Id==id || e.ParentId==id).Select(e=>e.Id).ToArray();
    }

    private SqlEstimateIdentityCommand(SqlEstimateIdentityOriginal owner,SectionDeletion plan,Guid operation,Guid session,OwnCreation? creation)
    {
        ownCreation=creation; original=owner; sectionDeletion=plan; field="section_deletion"; selected=plan.Positions;
        selectedIds=selected.ToHashSet(); summaryParents=[]; before=after=new Dictionary<long,SqlEstimateIdentityOriginal.Row>();
        var target=new SqlWriteTarget(SqlWriteEntity.System,plan.Id,field);
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan.Basis.Sections.Select(
            s=>new {s.Id,s.ParentId,s.Order,s.Native}))));
        var dependencies=owner.Owner.Dependencies().Append(new SqlWriteExpectation(new(SqlWriteEntity.System,plan.Id,"section_deletion_tree"),
            SqlWriteValue.From(digest)));
        if(creation is not null)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.System,plan.Id,"section_creation_operation"),
                SqlWriteValue.From(creation.Receipt.OperationId.ToString("N"))));
        if(plan.Retained is {} retained)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,owner.Owner.ContractId,"section_deletion_retained"),
                SqlWriteValue.From(retained.Digest)));
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(plan.SourceDigest),SqlWriteValue.From("deleted"))],
            dependencies,Guid.NewGuid(),owner.Owner.ProtocolEpoch);
    }

    // An empty newly created section has a complete per-section membership
    // even when unrelated positions exceed the document-wide cell edit limit.
    // This witness is private to the inverse. Never publish it as a cell basis.
    internal static Task<SqlWritePreparedCommand> PrepareOwnSectionUndoAsync(string connection,string nonce,
        SqlEstimateIdentityOriginal? cells,SqlSectionCreateCommand.Original tree,long id,
        SqlRootPositionInsertCommand.Original? section,EstimateDocument displayed,SqlWriteFeedCursor shown,
        Guid session,SqlSectionCreateCommand creation,SqlWriteExecutionResult result)
    {
        if (nonce!=creation.FixtureNonce || creation.Before.Identity!=tree.Identity ||
            displayed.ContractId!=tree.Identity.ContractId || displayed.Locked) throw ResizeConflict();
        if (cells is null)
        {
            if (displayed.Positions<=EstimateDragPlan.MaxPositions ||
                displayed.NativePositionOrders?.Count!=displayed.Positions ||
                section is not { RequiresProtectedIdentity:true, Members.Count:0 } ||
                section.SystemId!=id || section.Identity!=tree.Identity ||
                !tree.Sections.Any(s=>s.Id==id && s.Name==section.Name && s.ParentId==section.ParentSystemId) ||
                displayed.NativePositionOrders.Values.Any(p=>p.SystemId==id) ||
                displayed.PositionsInOrder.Any(p=>p.SystemId==id)) throw ResizeConflict();
            // ReadResize independently checks the owner and every position
            // in the target range, then repeats the read under write locks.
            cells=new(nonce,tree.Identity,[]) { EstimateCells=true };
        }
        return PrepareSectionDeletionAsync(connection,cells,tree,id,shown,session,creation,result);
    }

    internal static Task<SqlWritePreparedCommand> PrepareSectionDeletionAsync(string connection,SqlEstimateIdentityOriginal owner,
        SqlSectionCreateCommand.Original basis,long id,SqlWriteFeedCursor shown,Guid session,
        SqlSectionCreateCommand? created=null,SqlWriteExecutionResult? result=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,owner.Nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) || owner.Owner!=basis.Identity ||
                owner.Owner.ProtocolEpoch!=shown.ProtocolEpoch || SectionDeletionClosure(basis,id) is not {} systems ||
                !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,ct) ||
                !SqlSectionCreateCommand.SameSections(SqlSectionCreateCommand.Read(conn,tx,owner.Owner.ContractId,ct,owner.Owner,
                    sectionDelete:true),basis))
                throw ResizeConflict();
            OwnCreation? own=null;
            if(created is not null)
            {
                if(result is null || created.FixtureNonce!=owner.Nonce || created.Before.Identity!=owner.Owner ||
                    basis.DeletionDependents.Count!=0 || created.Intent.ClientSessionId!=session) throw ResizeConflict();
                var receipt=SqlWriteReceipt.RequireConfirmed(session,created.Intent,result);
                if(created.ReadConfirmedSystem(conn,tx,owner.Owner,receipt,ct)!=id ||
                    systems.Length!=1 || owner.Rows.Values.Any(r=>r.System==id)) throw ResizeConflict();
                own=new(created,receipt);
            }
            var set=systems.ToHashSet();
            var ids=owner.Rows.Values.Where(r=>set.Contains(r.System)).Select(r=>r.Id).Order().ToArray();
            if(systems.Length+(long)ids.Length>SqlWriteGeneratedIds.MaxCount) throw ResizeConflict();
            var state=ReadResize(conn,tx,owner,systems,ids,[],ct,sectionDelete:true);
            if(!state.Orders.Keys.ToHashSet().SetEquals(ids) ||
                state.Tables[0].Any(r=>!MatchesResizeDisplayed(owner.Rows[Number(r)],r))) throw ResizeConflict();
            var retained=CaptureSectionDeletionPeers(conn,tx,owner,basis,systems,state.Ids,ct);
            var plan=new SectionDeletion(basis,id,systems,state.Ids,state.Digest,created?.Before.Sections??SqlServerDatabase.PlanSectionDeletion(basis.Sections,id),retained);
            var cmd=new SqlEstimateIdentityCommand(owner,plan,Guid.NewGuid(),session,own);
            return SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        },CancellationToken.None);

    internal Task<SqlWritePreparedCommand> PrepareSectionRedoAsync(string connection,Guid session,
        SqlWriteExecutionResult result,SqlSectionCreateCommand.Original current,SqlWriteFeedCursor shown,
        IReadOnlyDictionary<long,long> systems)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        if(ownCreation is not {} own || sectionDeletion is not {} plan || Intent.ClientSessionId!=session ||
            shown.ProtocolEpoch!=Intent.ProtocolEpoch) throw ResizeConflict();
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,Nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSectionCreateCommand.FixtureKind) ||
                SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),ct) is not {} payload ||
                receipt.GeneratedIdentity is {} sent && !sent.AsSpan().SequenceEqual(payload) ||
                SqlWriteGeneratedIds.Decode(payload,new SqlWriteGeneratedIds.RequestIdentity(Intent),Nonce,1,firstNamespaceCount:1)[0]!=plan.Id)
                throw ResizeConflict();
            SqlKpCopyUndoSql.RequireRemovedStageRows(conn,tx,original.Owner.ContractId,plan.Systems,[],ct);
            var redo=own.Command.Replay(current,plan.Id,systems);
            return SqlWriteExecutor.Prepare(redo.Intent,redo);
        },CancellationToken.None);
    }

    private SqlWriteScopePlan SectionDeleteScope() => new(original.Owner.IdentityScopes(exclusiveContract:true)
        .Concat(sectionDeletion!.Systems.Select(id=>new SqlWriteScopeRequest(
            new(SqlWriteEntity.System,id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive)))
        .Concat(SectionDeletionPeerScopes(sectionDeletion!)),false,financialSelection:true);

    private SqlWriteReceipt ApplySectionDelete(SqlConnection conn,SqlTransaction tx)
    {
        var plan=sectionDeletion!;
        var contract=original.Owner.ContractId;
        if(!SqlSectionCreateCommand.SameSections(SqlSectionCreateCommand.Read(conn,tx,contract,default,sectionDelete:true),plan.Basis) ||
            ReadResize(conn,tx,original,plan.Systems,plan.Positions,[],default,sectionDelete:true).Digest!=plan.SourceDigest)
            throw ResizeConflict();
        if(ownCreation is {} own && (plan.Systems.Length!=1 || plan.Positions.Length!=0 ||
            own.Command.ReadConfirmedSystem(conn,tx,original.Owner,own.Receipt,default)!=plan.Id)) throw ResizeConflict();
        RequireSectionDeletionPeers(conn,tx,plan,after:false,default);
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,contract,plan.Positions,plan.Systems,
            allowOwnedAreaOrigins:true,requireSchema:true,default);
        var terminal=SqlServerDatabase.DeleteScopedSection(conn,tx,plan.Basis,plan.Id,plan.Positions,Intent.OperationId,ownCreation?.Command.Before.Sections);
        var change=Intent.Changes.Single();
        var receipt=new SqlWriteReceipt(Intent,[new(change.Target,change.Expected,change.Desired)])
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(Intent,Nonce,plan.RetiredIds,firstNamespaceCount:plan.Systems.Length)};
        SqlWriteReceiptStore.Record(conn,tx,Intent,receipt);
        terminal();
        if(!SqlSectionCreateCommand.SameSections(SqlSectionCreateCommand.Read(conn,tx,contract,default,sectionDelete:true),
            plan.Basis with { Sections=plan.Remaining })) throw ResizeConflict();
        RequireSectionDeletionPeers(conn,tx,plan,after:true,default);
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,contract,plan.Positions,plan.Systems,
            allowOwnedAreaOrigins:false,requireSchema:true,default,verifyRetiredPositions:true);
        return receipt;
    }

    private IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadSectionDeletionReceipt(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        var plan=sectionDeletion!;
        var contract=original.Owner.ContractId;
        var retired=plan.RetiredIds;
        if(SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(retired.Length),token) is not { } payload ||
            !SqlWriteGeneratedIds.Decode(payload,new SqlWriteGeneratedIds.RequestIdentity(Intent),Nonce,retired.Length,
                firstNamespaceCount:plan.Systems.Length).SequenceEqual(retired) ||
            !SqlSectionCreateCommand.SameSections(SqlSectionCreateCommand.Read(conn,tx,contract,token,original.Owner,sectionDelete:true),
                plan.Basis with { Sections=plan.Remaining }))
            return null;
        SqlKpCopyUndoSql.RequireRemovedStageRows(conn,tx,contract,plan.Systems,plan.Positions,token);
        RequireSectionDeletionPeers(conn,tx,plan,after:true,token);
        return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
    }
}
