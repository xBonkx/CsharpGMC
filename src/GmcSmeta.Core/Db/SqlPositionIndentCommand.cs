using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed class SqlPositionIndentCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_position_indent";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly SqlPositionOrderOriginal original;
    private readonly SqlWriteScopePlan scope;
    private readonly bool? forwardMakesSub;

    private SqlPositionIndentCommand(string nonce,SqlPositionOrderOriginal original,
        SqlWriteIntent intent,bool? forwardMakesSub)
    {
        FixtureNonce=nonce; this.original=original; Intent=intent; this.forwardMakesSub=forwardMakesSub;
        scope=new(original.Identity.IdentityScopes(exclusiveContract:true).Concat([
            new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)])
            .Concat(intent.Expectations.Where(e=>e.Target.Entity!=SqlWriteEntity.Position)
                .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))));
        if(scope.Requests.Count+2>SqlWriteScopeLocks.MaxRequests)
            throw new SqlWriteDependencyException("Complete indent exceeds transaction scope budget.");
    }

    // Legal ownership and signed-document restrictions are proved by the
    // existing structural reader. Direct stages still cannot change hierarchy.
    internal static bool SupportsOwner(SqlSectionIdentity identity) =>
        identity.Schema32Fixture && !identity.Locked && identity.StageOf is null &&
        (identity.Kind == "kp" ||
         (identity.Kind is "main" or "dop") && identity.AgreementId is not null);

    internal static SqlPositionIndentCommand CreateOwnedSchema32(string nonce,SqlPositionOrderOriginal original,
        Guid operation,Guid session,Guid group,long id,bool makeSub)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || group==Guid.Empty || !SupportsOwner(original.Identity) ||
            original.SystemStageSource is not null || original.Entries.Any(e=>e.StageSource is not null))
            throw new SqlWriteDependencyException("Only an eligible non-stage document may change hierarchy.");
        return new(nonce,original,new(operation,session,FixtureKind,
            SqlScopedPositionIndentWrite.Plan(original,id,makeSub),original.Dependencies(),group,original.ProtocolEpoch),makeSub);
    }

    internal SqlPositionIndentCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original.AdvanceHierarchy(receipt),
            SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind),null);
    }

    internal bool MatchesReadbackScope(SqlPositionOrderOriginal current) =>
        original.MatchesReadbackScope(current, Intent.Changes.Single(c=>c.Target.Field=="parent_id"));

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint)
            throw new ArgumentException("Exact position indent intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return SqlScopedPositionIndentWrite.Apply(conn,tx,intent,original,forwardMakesSub);
    }
}
