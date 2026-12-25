using System.Data;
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

    private SqlEstimateIdentityCommand(SqlEstimateIdentityOriginal owner,SectionDeletion plan,Guid operation,Guid session)
    {
        original=owner; sectionDeletion=plan; field="section_deletion"; selected=plan.Positions;
        selectedIds=selected.ToHashSet(); summaryParents=[]; before=after=new Dictionary<long,SqlEstimateIdentityOriginal.Row>();
        var target=new SqlWriteTarget(SqlWriteEntity.System,plan.Id,field);
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan.Basis.Sections.Select(
            s=>new {s.Id,s.ParentId,s.Order,s.Native}))));
        var dependencies=owner.Owner.Dependencies().Append(new SqlWriteExpectation(new(SqlWriteEntity.System,plan.Id,"section_deletion_tree"),
            SqlWriteValue.From(digest)));
        if(plan.Retained is {} retained)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,owner.Owner.ContractId,"section_deletion_retained"),
                SqlWriteValue.From(retained.Digest)));
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(plan.SourceDigest),SqlWriteValue.From("deleted"))],
            dependencies,Guid.NewGuid(),owner.Owner.ProtocolEpoch);
    }

    internal static Task<SqlWritePreparedCommand> PrepareSectionDeletionAsync(string connection,SqlEstimateIdentityOriginal owner,
        SqlSectionCreateCommand.Original basis,long id,SqlWriteFeedCursor shown,Guid session) =>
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
            var set=systems.ToHashSet();
            var ids=owner.Rows.Values.Where(r=>set.Contains(r.System)).Select(r=>r.Id).Order().ToArray();
            if(systems.Length+(long)ids.Length>SqlWriteGeneratedIds.MaxCount) throw ResizeConflict();
            var state=ReadResize(conn,tx,owner,systems,ids,[],ct,sectionDelete:true);
            if(!state.Orders.Keys.ToHashSet().SetEquals(ids) ||
                state.Tables[0].Any(r=>!MatchesResizeDisplayed(owner.Rows[Number(r)],r))) throw ResizeConflict();
            var retained=CaptureSectionDeletionPeers(conn,tx,owner,basis,systems,state.Ids,ct);
            var plan=new SectionDeletion(basis,id,systems,state.Ids,state.Digest,SqlServerDatabase.PlanSectionDeletion(basis.Sections,id),retained);
            var cmd=new SqlEstimateIdentityCommand(owner,plan,Guid.NewGuid(),session);
            return SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        },CancellationToken.None);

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
        RequireSectionDeletionPeers(conn,tx,plan,after:false,default);
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,contract,plan.Positions,plan.Systems,
            allowOwnedAreaOrigins:true,requireSchema:true,default);
        var terminal=SqlServerDatabase.DeleteScopedSection(conn,tx,plan.Basis,plan.Id,plan.Positions,Intent.OperationId);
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
        if(SqlWriteGeneratedIds.Read(conn,tx,Intent,retired.Length,token) is not { } payload ||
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
