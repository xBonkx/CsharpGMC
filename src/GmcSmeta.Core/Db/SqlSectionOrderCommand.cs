using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact complete bounded tree of an unsigned unlinked KP, with no
/// stage or act references. Names and monetary values are not order originals.</summary>
internal sealed class SqlSectionOrderOriginal
{
    internal const int MaxSections = 32;
    internal sealed record Entry(long Id, long? ParentId, int Order);
    internal SqlTotalsArticleOriginal Identity { get; }
    internal IReadOnlyList<Entry> Entries { get; }
    internal long ContractId => Identity.ContractId;
    internal Guid ProtocolEpoch => Identity.ProtocolEpoch;

    private SqlSectionOrderOriginal(SqlTotalsArticleOriginal identity, IEnumerable<Entry> entries)
    {
        Identity = identity;
        Entries = Array.AsReadOnly(entries.OrderBy(e => e.Id).ToArray());
        RequireTree(Entries);
    }

    internal static void RequireTree(IReadOnlyList<Entry> entries)
    {
        if (entries.Count is < 2 or > MaxSections || entries.Any(e => e.Id <= 0) ||
            entries.Select(e => e.Id).Distinct().Count() != entries.Count)
            throw new SqlWriteDependencyException("Exact complete section tree of 2–32 entries required.");
        var roots = entries.Where(e => e.ParentId is null).Select(e => e.Id).ToHashSet();
        if (entries.Any(e => e.ParentId is long parent && !roots.Contains(parent)))
            throw new SqlWriteDependencyException("Only a two-level section tree is admitted.");
    }

    internal static long[] RequirePermutation(IReadOnlyList<Entry> entries, IEnumerable<long> requested)
    {
        RequireTree(entries);
        ArgumentNullException.ThrowIfNull(requested);
        var ids = requested.Take(MaxSections + 1).ToArray();
        if (ids.Length != entries.Count || ids.Distinct().Count() != ids.Length ||
            !ids.ToHashSet().SetEquals(entries.Select(e => e.Id)))
            throw new ArgumentException("Reorder must include every existing section exactly once.", nameof(requested));
        var byId = entries.ToDictionary(e => e.Id);
        long? root = null;
        foreach (var id in ids)
        {
            if (byId[id].ParentId is null) root = id;
            else if (byId[id].ParentId != root)
                throw new ArgumentException("Subsections must stay together after their existing root.", nameof(requested));
        }
        return ids;
    }

    internal static Task<SqlSectionOrderOriginal> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,
        CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contractId,ct),token);

    internal static SqlSectionOrderOriginal Read(SqlConnection conn,SqlTransaction tx,long contractId,
        CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        using var cmd=new SqlCommand(SqlPlainPositionRead.WithSchema32Eligibility(SqlTotalsArticleOriginal.OriginalSql) + "\n" + """
            SELECT TOP(33) sy.id,sy.parent_id,sy.[order] FROM dbo.systems sy
            WHERE sy.contract_id=@id AND sy.stage_sys_src IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.systems bad WHERE bad.contract_id=@id AND bad.stage_sys_src IS NOT NULL)
              AND NOT EXISTS(SELECT 1 FROM dbo.systems linked JOIN dbo.systems src ON linked.stage_sys_src=src.id WHERE src.contract_id=@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.systems child JOIN dbo.systems root ON child.parent_id=root.id
                  WHERE root.contract_id=@id AND child.contract_id<>@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id
                  JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                  WHERE s.contract_id=@id AND (p.stage_src IS NOT NULL OR EXISTS(
                      SELECT 1 FROM dbo.positions linked WHERE linked.stage_src=p.id)))
            ORDER BY sy.id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlTotalsArticleOriginal.ReadCurrentResult(reader,contractId,token,true);
        if (!identity.Locked.Equals(SqlWriteValue.From(false)) || !reader.NextResult())
            throw new SqlWriteDependencyException("Signed or ineligible section tree.");
        var entries=new List<Entry>(MaxSections);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            entries.Add(new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt32(reader,2)));
            if(entries.Count>MaxSections) throw new SqlWriteDependencyException("Section tree exceeds bounded reorder scope.");
        }
        if(reader.NextResult()) throw new InvalidDataException("Unexpected section tree result.");
        token.ThrowIfCancellationRequested();
        return new(identity,entries);
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach(var dependency in Identity.Dependencies([])) yield return dependency;
        yield return new(new(SqlWriteEntity.Contract,ContractId,"locked"),SqlWriteValue.From(false));
        foreach(var entry in Entries)
        {
            yield return new(new(SqlWriteEntity.System,entry.Id,"contract_id"),SqlWriteValue.From(ContractId));
            yield return new(new(SqlWriteEntity.System,entry.Id,"parent_id"),SqlWriteValue.From(entry.ParentId));
            yield return new(new(SqlWriteEntity.System,entry.Id,"stage_sys_src"),SqlWriteValue.From(null));
        }
    }

    internal bool SameScope(SqlSectionOrderOriginal other) => Identity.SameIdentity(other.Identity) &&
        Entries.SequenceEqual(other.Entries);

    internal SqlSectionOrderOriginal Advance(SqlWriteReceipt receipt)
    {
        var orders=receipt.Changes.ToDictionary(c=>c.Target.Id,c=>checked(Convert.ToInt32(c.After.Value)));
        return new(Identity,Entries.Select(e=>e with { Order=orders[e.Id] }));
    }
}

/// <summary>One atomic reorder of the exact full tree, with complete original
/// membership/order proof under the common contract-local structure barrier.
/// Only owned synthetic schema32; no insert, delete, reparent or legacy route.</summary>
internal sealed class SqlSectionOrderCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_section_order";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlSectionOrderOriginal original;
    private readonly SqlWriteScopePlan scope;

    private SqlSectionOrderCommand(string nonce,SqlSectionOrderOriginal original,SqlWriteIntent intent)
    {
        FixtureNonce=nonce; this.original=original; Intent=intent;
        scope=new(original.Identity.IdentityScopes().Select(s=>
            s.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,original.Identity.ObjectId,SqlWriteScopeRole.State)
                ? s : s with { Mode=SqlWriteLockMode.Exclusive })
            .Concat(original.Entries.SelectMany(e=>new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.System,e.Id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.System,e.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)
            }))
            .Concat(intent.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
    }

    internal static SqlSectionOrderCommand CreateOwnedSchema32(string nonce,SqlSectionOrderOriginal original,
        Guid operation,Guid session,Guid group,IEnumerable<long> requested)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || group==Guid.Empty || !original.Identity.Schema32Fixture)
            throw new InvalidOperationException("Exact owned reorder and group required.");
        var ids=SqlSectionOrderOriginal.RequirePermutation(original.Entries,requested);
        var orders=ids.Select((id,index)=>(id,index)).ToDictionary(x=>x.id,x=>x.index);
        return new(nonce,original,new(operation,session,FixtureKind,
            original.Entries.Select(e=>new SqlWriteChange(new(SqlWriteEntity.System,e.Id,"order"),
                SqlWriteValue.From(e.Order),SqlWriteValue.From(orders[e.Id]))),original.Dependencies(),group,original.ProtocolEpoch));
    }

    internal SqlSectionOrderCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original.Advance(receipt),
            SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact section order intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current=SqlSectionOrderOriginal.Read(conn,tx,original.ContractId);
        if(!original.SameScope(current)) throw new SqlWriteDependencyException("Section membership, parent or order changed.");
        var changed=intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
        if(changed.Length==0) return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Expected)));
        using var cmd=new SqlCommand { Connection=conn,Transaction=tx };
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        cmd.Parameters.Add("@op",SqlDbType.NVarChar,32).Value=intent.OperationId.ToString("N");
        var values=new string[changed.Length];
        for(var i=0;i<changed.Length;i++)
        {
            var c=changed[i];
            values[i]=$"(@id{i},@old{i},@next{i})";
            cmd.Parameters.Add($"@id{i}",SqlDbType.BigInt).Value=c.Target.Id;
            cmd.Parameters.Add($"@old{i}",SqlDbType.Int).Value=Convert.ToInt32(c.Expected.Value);
            cmd.Parameters.Add($"@next{i}",SqlDbType.Int).Value=Convert.ToInt32(c.Desired.Value);
        }
        cmd.CommandText="SET NOCOUNT ON; DECLARE @v TABLE(id bigint PRIMARY KEY,old_order int,next_order int); INSERT @v VALUES " +
            string.Join(",",values) + ";" + """
            DECLARE @actual TABLE(id bigint PRIMARY KEY,before_order int,after_order int);
            UPDATE sy SET [order]=v.next_order OUTPUT inserted.id,deleted.[order],inserted.[order] INTO @actual
            FROM dbo.systems sy JOIN @v v ON sy.id=v.id
            WHERE sy.contract_id=@contract AND sy.[order]=v.old_order;
            IF @@ROWCOUNT<>(SELECT COUNT(*) FROM @v) THROW 51007,'Section order CAS incomplete',1;
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
            SELECT @time,@user,N'system',id,N'reorder',CONCAT(before_order,N' -> ',after_order,N'; op=',@op),@contract,@object FROM @actual;
            IF @@ROWCOUNT<>(SELECT COUNT(*) FROM @v) THROW 51007,'Section order audit incomplete',1;
            SELECT id,before_order,after_order FROM @actual ORDER BY id;
            """;
        var actual=new List<SqlWriteAppliedChange>(intent.Changes.Count);
        using(var reader=cmd.ExecuteReader())
        {
            while(reader.Read())
                actual.Add(new(new(SqlWriteEntity.System,SqlInteger.ReadInt64(reader,0),"order"),
                    SqlWriteValue.From(SqlInteger.ReadInt32(reader,1)),SqlWriteValue.From(SqlInteger.ReadInt32(reader,2))));
            if(reader.NextResult() || actual.Count!=changed.Length) throw new InvalidDataException("Incomplete section reorder receipt.");
        }
        actual.AddRange(intent.Changes.Where(c=>c.Expected.Equals(c.Desired)).Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Expected)));
        return new(intent,actual);
    }
}
