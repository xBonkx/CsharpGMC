using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Complete small existing position tree in one ordinary KP section.
/// No move between systems, stage copy, extra or dependent act/stock rows.</summary>
internal sealed class SqlPositionOrderOriginal
{
    internal const int MaxPositions = 96;
    internal SqlTotalsArticleOriginal Identity { get; }
    internal long SystemId { get; }
    internal long? SystemParent { get; }
    internal IReadOnlyList<SqlSectionOrderOriginal.Entry> Entries { get; }
    internal long ContractId=>Identity.ContractId;
    internal Guid ProtocolEpoch=>Identity.ProtocolEpoch;

    private SqlPositionOrderOriginal(SqlTotalsArticleOriginal identity,long systemId,long? systemParent,
        IEnumerable<SqlSectionOrderOriginal.Entry> entries)
    {
        Identity=identity; SystemId=systemId; SystemParent=systemParent;
        Entries=Array.AsReadOnly(entries.OrderBy(e=>e.Id).ToArray());
        SqlSectionOrderOriginal.RequireTree(Entries,MaxPositions);
    }

    internal static Task<SqlPositionOrderOriginal> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,
        long systemId,CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contractId,systemId,ct),token);

    internal static SqlPositionOrderOriginal Read(SqlConnection conn,SqlTransaction tx,long contractId,long systemId,
        CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        if(systemId<=0) throw new ArgumentOutOfRangeException(nameof(systemId));
        using var cmd=new SqlCommand(SqlPlainPositionRead.WithSchema32Eligibility(SqlTotalsArticleOriginal.OriginalSql) + "\n" + """
            SELECT sy.parent_id FROM dbo.systems sy WHERE sy.id=@system AND sy.contract_id=@id AND sy.stage_sys_src IS NULL
              AND (sy.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.systems root
                  WHERE root.id=sy.parent_id AND root.contract_id=@id AND root.parent_id IS NULL AND root.stage_sys_src IS NULL))
              AND NOT EXISTS(SELECT 1 FROM dbo.systems linked WHERE linked.stage_sys_src=sy.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=@id);
            SELECT TOP(@limit) p.id,p.parent_id,p.[order] FROM dbo.positions p
            WHERE p.system_id=@system
              AND NOT EXISTS(SELECT 1 FROM dbo.positions bad WHERE bad.system_id=@system AND
                  (bad.stage_src IS NOT NULL OR bad.out_of_kp<>0 OR EXISTS(SELECT 1 FROM dbo.positions linked WHERE linked.stage_src=bad.id)
                  OR EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=bad.id AND child.system_id<>@system)
                  OR EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=bad.id)
                  OR EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=bad.id)
                  OR EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=bad.id)
                  OR EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=bad.id)))
            ORDER BY p.id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=systemId;
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=MaxPositions+1;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlTotalsArticleOriginal.ReadCurrentResult(reader,contractId,token,true);
        if(!identity.Locked.Equals(SqlWriteValue.From(false)) || !reader.NextResult() || !reader.Read())
            throw new SqlWriteDependencyException("Signed or ineligible section for position order.");
        var parent=reader.IsDBNull(0)?(long?)null:SqlInteger.ReadInt64(reader,0);
        if(reader.Read() || !reader.NextResult()) throw new SqlWriteDependencyException("Ambiguous section.");
        var entries=new List<SqlSectionOrderOriginal.Entry>(MaxPositions);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            entries.Add(new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt32(reader,2)));
            if(entries.Count>MaxPositions) throw new SqlWriteDependencyException("Position order exceeds bounded scope.");
        }
        if(reader.NextResult()) throw new InvalidDataException("Unexpected position order result.");
        token.ThrowIfCancellationRequested();
        return new(identity,systemId,parent,entries);
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach(var dependency in Identity.Dependencies([])) yield return dependency;
        yield return new(new(SqlWriteEntity.Contract,ContractId,"locked"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.System,SystemId,"contract_id"),SqlWriteValue.From(ContractId));
        yield return new(new(SqlWriteEntity.System,SystemId,"parent_id"),SqlWriteValue.From(SystemParent));
        yield return new(new(SqlWriteEntity.System,SystemId,"stage_sys_src"),SqlWriteValue.From(null));
        foreach(var entry in Entries)
        {
            yield return new(new(SqlWriteEntity.Position,entry.Id,"system_id"),SqlWriteValue.From(SystemId));
            yield return new(new(SqlWriteEntity.Position,entry.Id,"parent_id"),SqlWriteValue.From(entry.ParentId));
            yield return new(new(SqlWriteEntity.Position,entry.Id,"stage_src"),SqlWriteValue.From(null));
            yield return new(new(SqlWriteEntity.Position,entry.Id,"out_of_kp"),SqlWriteValue.From(false));
        }
    }

    internal bool SameScope(SqlPositionOrderOriginal other)=>Identity.SameIdentity(other.Identity) &&
        SystemId==other.SystemId && SystemParent==other.SystemParent && Entries.SequenceEqual(other.Entries);

    internal SqlPositionOrderOriginal Advance(SqlWriteReceipt receipt)
    {
        var orders=receipt.Changes.ToDictionary(c=>c.Target.Id,c=>Convert.ToInt32(c.After.Value));
        return new(Identity,SystemId,SystemParent,Entries.Select(e=>e with { Order=orders[e.Id] }));
    }
}

internal sealed class SqlPositionOrderCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_position_order";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlPositionOrderOriginal original;
    private readonly SqlWriteScopePlan scope;

    private SqlPositionOrderCommand(string nonce,SqlPositionOrderOriginal original,SqlWriteIntent intent)
    {
        FixtureNonce=nonce; this.original=original; Intent=intent;
        // Structure of one section, not the whole estimate. All future
        // membership writers must take these same system/position scopes.
        scope=new(original.Identity.IdentityScopes().Concat([
                new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)])
            .Concat(original.Entries.SelectMany(e=>new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Position,e.Id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Position,e.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Position,e.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)
            }))
            .Concat(intent.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
        if(scope.Requests.Count+2>SqlWriteScopeLocks.MaxRequests)
            throw new SqlWriteDependencyException("Complete reorder exceeds the transaction scope budget.");
    }

    internal static SqlPositionOrderCommand CreateOwnedSchema32(string nonce,SqlPositionOrderOriginal original,
        Guid operation,Guid session,Guid group,IEnumerable<long> requested)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || group==Guid.Empty || !original.Identity.Schema32Fixture)
            throw new InvalidOperationException("Exact owned reorder and group required.");
        var ids=SqlSectionOrderOriginal.RequirePermutation(original.Entries,requested,SqlPositionOrderOriginal.MaxPositions);
        var orders=ids.Select((id,index)=>(id,index)).ToDictionary(x=>x.id,x=>x.index);
        return new(nonce,original,new(operation,session,FixtureKind,
            original.Entries.Select(e=>new SqlWriteChange(new(SqlWriteEntity.Position,e.Id,"order"),
                SqlWriteValue.From(e.Order),SqlWriteValue.From(orders[e.Id]))),original.Dependencies(),group,original.ProtocolEpoch));
    }

    internal SqlPositionOrderCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original.Advance(receipt),
            SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact position order intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!original.SameScope(SqlPositionOrderOriginal.Read(conn,tx,original.ContractId,original.SystemId)))
            throw new SqlWriteDependencyException("Position membership, parent or order changed.");
        return SqlScopedOrderWrite.Apply(conn,tx,intent,SqlWriteEntity.Position,original.SystemId,
            original.ContractId,original.Identity.ObjectId);
    }
}
