using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact complete bounded tree of an unsigned ordinary parent KP.
/// Same-parent order only; existing stage copies are not rewritten.</summary>
internal sealed class SqlSectionOrderOriginal
{
    // Section reorder already excludes concurrent structural mutations
    // through contract State/Structure/Membership and per-system Structure/
    // Identity. 480 * 2 + fixed identity scopes + executor reservations fits
    // the 1000-lock budget; the set-based CAS uses at most 1447 parameters.
    // Position reorder retains its independent, more expensive per-row plan.
    internal const int MaxSections = 480;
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

    // Use the authoritative displayed Snapshot, not a later read that could
    // silently adopt a peer's native ordering while retaining visible siblings.
    internal static SqlSectionOrderOriginal FromDisplayed(SqlTotalsArticleOriginal identity, EstimateDocument document)
    {
        if (!identity.Schema32Fixture || identity.ContractId != document.ContractId || document.Locked ||
            !identity.Locked.Equals(SqlWriteValue.From(false)) || document.NativeSectionOrders is not { } native ||
            native.Count is < 2 or > MaxSections)
            throw new SqlWriteDependencyException("Exact displayed section tree is unavailable.");
        var displayed = document.Rows.Where(r => r.IsSystem).ToArray();
        if (displayed.Length != native.Count)
            throw new SqlWriteDependencyException("Displayed section membership is incomplete.");
        var entries = displayed.Select(r => native.TryGetValue(r.SystemId, out var order) && order is int value
            ? new Entry(r.SystemId, r.ParentSystemId, value)
            : throw new SqlWriteDependencyException("Exact native section order is unavailable.")).ToArray();
        var original = new SqlSectionOrderOriginal(identity, entries);
        if (!MatchesDisplayedTree(original.Entries, displayed.Select(r => ((long)r.SystemId, (long?)r.ParentSystemId))))
            throw new SqlWriteDependencyException("Displayed section order does not match the SQL snapshot.");
        return original;
    }

    internal static void RequireTree(IReadOnlyList<Entry> entries, int maxEntries = MaxSections)
    {
        if (entries.Count < 2 || entries.Count > maxEntries || entries.Any(e => e.Id <= 0) ||
            entries.Select(e => e.Id).Distinct().Count() != entries.Count)
            throw new SqlWriteDependencyException($"Exact complete section tree of 2–{maxEntries} entries required.");
        var roots = entries.Where(e => e.ParentId is null).Select(e => e.Id).ToHashSet();
        if (entries.Any(e => e.ParentId is long parent && !roots.Contains(parent)))
            throw new SqlWriteDependencyException("Only a two-level section tree is admitted.");
    }

    // The WPF SortKey is a flattened display index, not the native SQL
    // order value. Compare exact membership/parents and sibling ordering,
    // then retain the native values for the command's transaction CAS.
    internal static bool MatchesDisplayedTree(IReadOnlyList<Entry> entries,
        IEnumerable<(long Id, long? ParentId)> displayed, int maxEntries = MaxSections)
    {
        RequireTree(entries, maxEntries);
        var children = entries.ToLookup(e => e.ParentId);
        var expected = children[null].OrderBy(e => e.Order).ThenBy(e => e.Id)
            .SelectMany(root => new[] { root }.Concat(children[root.Id].OrderBy(e => e.Order).ThenBy(e => e.Id)))
            .Select(e => (e.Id, e.ParentId));
        return expected.SequenceEqual(displayed.Take(maxEntries + 1));
    }

    internal static long[] RequirePermutation(IReadOnlyList<Entry> entries, IEnumerable<long> requested,
        int maxEntries = MaxSections)
    {
        RequireTree(entries, maxEntries);
        ArgumentNullException.ThrowIfNull(requested);
        var ids = requested.Take(maxEntries + 1).ToArray();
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

    // The existing legacy parent order/rename writes only the selected KP's
    // systems. Stage copies keep their names/order, allocations and money.
    // Admit that same operation in an ordinary parent group; keep the legal,
    // archived and foreign-link exclusions. Never pass this structural-only
    // identity to a financial or position writer.
    internal static readonly string OwnedIdentitySql = SqlPlainPositionRead.WithSchema32Eligibility(
        SqlTotalsArticleOriginal.OriginalSql.Replace(
            "AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id);",
            """
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id AND (
                  d.object_id<>c.object_id OR d.kind<>N'kp' OR d.company_id IS NOT NULL
                  OR d.agreement_id IS NOT NULL OR DATALENGTH(d.annex_number)<>0
                  OR d.base_contract_id IS NOT NULL OR d.form NOT IN (N'',N'kp')
                  OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=d.id)
                  OR EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),d.id) AND km.[value] IS NOT NULL)
                  OR EXISTS(SELECT 1 FROM dbo.contracts nested WHERE nested.stage_of=d.id OR nested.base_contract_id=d.id)))
              AND NOT EXISTS(SELECT 1 FROM dbo.acts a JOIN dbo.contracts d ON d.id=a.contract_id
                  WHERE d.id=c.id OR d.stage_of=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.systems root WHERE root.contract_id=c.id AND (
                  root.stage_sys_src IS NOT NULL
                  OR EXISTS(SELECT 1 FROM dbo.systems child WHERE child.parent_id=root.id AND child.contract_id<>c.id)
                  OR EXISTS(SELECT 1 FROM dbo.systems linked JOIN dbo.contracts d ON d.id=linked.contract_id
                      WHERE linked.stage_sys_src=root.id AND (d.stage_of IS NULL OR d.stage_of<>c.id))))
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                  WHERE sy.contract_id=c.id AND (p.stage_src IS NOT NULL
                  OR EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
                  OR EXISTS(SELECT 1 FROM dbo.positions linked JOIN dbo.systems dest ON dest.id=linked.system_id
                      JOIN dbo.contracts d ON d.id=dest.contract_id WHERE linked.stage_src=p.id
                      AND (d.stage_of IS NULL OR d.stage_of<>c.id OR dest.stage_sys_src IS NULL OR dest.stage_sys_src<>sy.id))))
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id
                  JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts d ON d.id=sy.contract_id
                  WHERE d.stage_of=c.id);
            """,StringComparison.Ordinal));

    internal static SqlTotalsArticleOriginal ReadOwnedIdentity(SqlConnection conn,SqlTransaction tx,long contractId,
        CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        using var cmd=new SqlCommand(OwnedIdentitySql,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlTotalsArticleOriginal.ReadCurrentResult(reader,contractId,token,true);
        if (!identity.Locked.Equals(SqlWriteValue.From(false)) || reader.NextResult())
            throw new SqlWriteDependencyException("Signed or ineligible section document.");
        return identity;
    }

    internal static SqlSectionOrderOriginal Read(SqlConnection conn,SqlTransaction tx,long contractId,
        CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        using var cmd=new SqlCommand(OwnedIdentitySql + "\n" + """
            SELECT TOP(@limit) sy.id,sy.parent_id,sy.[order] FROM dbo.systems sy
            WHERE sy.contract_id=@id AND sy.stage_sys_src IS NULL
            ORDER BY sy.id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=MaxSections+1;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlTotalsArticleOriginal.ReadCurrentResult(reader,contractId,token,true);
        if (!identity.Locked.Equals(SqlWriteValue.From(false)) || !reader.NextResult())
            throw new SqlWriteDependencyException("Signed or ineligible section tree.");
        var entries=new List<Entry>(MaxSections);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.IsDBNull(2)) throw new SqlWriteDependencyException("Exact native section order is unavailable.");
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
            // The currently admitted system writers (rename, order, system
            // SMR, position/act and stage structure) intersect the exclusive
            // contract barrier or system Structure/Identity above. No second
            // field lock per system is needed. Retain all native expectations
            // in the intent and complete transactional tree recheck; future
            // structural writers must respect these same domain fences.
            .Concat(intent.Expectations.Where(e=>e.Target.Entity!=SqlWriteEntity.System)
                .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))));
        if(scope.Requests.Count+2>SqlWriteScopeLocks.MaxRequests)
            throw new SqlWriteDependencyException("Complete reorder exceeds the transaction scope budget.");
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
        return SqlScopedOrderWrite.Apply(conn,tx,intent,SqlWriteEntity.System,original.ContractId,
            original.ContractId,original.Identity.ObjectId);
    }
}
