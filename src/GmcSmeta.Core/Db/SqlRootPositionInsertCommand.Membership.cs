using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    private static IReadOnlyList<SqlSectionOrderOriginal.Entry> Members(Original source) => source.Members ?? [];

    // The WPF display groups children under their root; native order can interleave families.
    // Reuse the insertion slot already chosen by the writer, rather than guessing from the click.
    internal long? RootBeforeInsertion => RootBeforeOrder(original,insertionOrder);
    internal static long? RootBeforeOrder(Original section,int insertionOrder) => Members(section).Where(e => e.ParentId is null && e.Order < insertionOrder)
        .MaxBy(e => (e.Order, e.Id))?.Id;

    private static int PlanPlacement(IReadOnlyList<SqlSectionOrderOriginal.Entry> members,long? after,long? parent)
    {
        SqlSectionOrderOriginal.RequireTree(members,SqlPositionOrderOriginal.MaxPositions,minEntries:0);
        var plan=SqlServerDatabase.PlanAddPosition(members.OrderBy(e=>e.Order).ThenBy(e=>e.Id)
            .Select(e=>(e.Id,e.ParentId,e.Order,e.Outside==true)).ToList(),after,parent);
        if(plan.Error is not null) throw new SqlWriteDependencyException(plan.Error);
        return plan.Order;
    }

    // Display-only placement before preparing the protected intent on a
    // worker. The actual command and the SQL writer still prove the same slot.
    internal static long? PreviewBlankRootBefore(Original section,long? after) =>
        RootBeforeOrder(section,PlanPlacement(Members(section),after,null));

    private static bool SameOwner(Original current,Original expected) =>
        (current with { Members=null })==(expected with { Members=null });

    private static bool SameOriginal(Original current,Original expected) =>
        SameOwner(current,expected) && Members(current).SequenceEqual(Members(expected));

    private int ShiftedOrder(SqlSectionOrderOriginal.Entry entry) =>
        entry.Order>=insertionOrder?checked(entry.Order+(batch?.Length??1)):entry.Order;

    private static SqlWriteReceipt ExactReceipt(SqlWriteIntent intent,byte[]? generatedIdentity=null) =>
        new(intent,intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)))
        { GeneratedIdentity=generatedIdentity };

    // The opening identity reader and the insertion reader check the *same*
    // exact generated-identity slot. Retain its result only in this active
    // owned Snapshot; a writer or a later Snapshot always reads it afresh.
    internal sealed class OpeningSlotProof
    {
        private readonly SqlTransaction transaction;
        internal bool Installed { get; }
        private OpeningSlotProof(SqlTransaction tx,bool installed) { transaction=tx; Installed=installed; }
        internal static OpeningSlotProof Capture(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            return new(tx,SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token));
        }
        internal bool? In(SqlConnection conn,SqlTransaction tx) =>
            ReferenceEquals(transaction,tx) && ReferenceEquals(tx.Connection,conn) &&
            tx.IsolationLevel==System.Data.IsolationLevel.Snapshot ? Installed : null;
    }

    internal static IReadOnlyDictionary<long,Original> ReadDisplayedSections(SqlConnection conn,SqlTransaction tx,
        EstimateDocument document,CancellationToken token) =>
        ReadDisplayedSections(conn,tx,document,token,null,null,out _);

    internal static IReadOnlyDictionary<long,Original> ReadDisplayedSections(SqlConnection conn,SqlTransaction tx,
        EstimateDocument document,CancellationToken token,SqlSectionIdentity? expectedEmptyOwner,
        OpeningSlotProof? openingSlot,out Original? firstSection)
    {
        if(document.NativePositionOrders is not { } native || native.Count!=document.Positions ||
            document.PositionsInOrder.Count!=document.Positions)
            throw new SqlWriteDependencyException("Complete native position snapshot required for insertion.");
        var originals=ReadSections(conn,tx,document.ContractId,null,false,token,out var empty,openingSlot);
        var headers=document.Rows.Where(row=>row.IsSystem).ToDictionary(row=>(long)row.SystemId);
        var displayed=document.Rows.Where(row=>!row.IsSystem).ToLookup(row=>(long)row.SystemId);
        var bySystem=native.ToLookup(pair=>(long)pair.Value.SystemId);
        var result=new Dictionary<long,Original>();
        foreach(var (id,owner) in originals)
        {
            token.ThrowIfCancellationRequested();
            if(!headers.TryGetValue(id,out var section) || section.Name!=owner.Name ||
                section.ParentSystemId!=owner.ParentSystemId)
                throw new SqlWriteDependencyException("Section identity differs from the displayed snapshot.");
            var members=bySystem[id].Select(pair=>pair.Value.Order is int order
                ? new SqlSectionOrderOriginal.Entry(pair.Key,pair.Value.ParentId,order,pair.Value.StageSource,pair.Value.Outside)
                : throw new SqlWriteDependencyException("Exact insertion order is missing.")).OrderBy(row=>row.Id).ToArray();
            if(!SqlSectionOrderOriginal.MatchesDisplayedTree(members,
                displayed[id].Select(row=>((long)row.Id,(long?)row.ParentPositionId)),SqlPositionOrderOriginal.MaxPositions,minEntries:0))
                throw new SqlWriteDependencyException("Displayed insertion membership or order changed.");
            result.Add(id,owner with { Members=Array.AsReadOnly(members) });
        }
        // A complete visible empty tree alone is not evidence that the actual
        // independent native section range was empty. Consume the empty-owner
        // result from the very same strict ReadSections call.
        firstSection=expectedEmptyOwner is null ? null : MatchDisplayedFirstSection(document,expectedEmptyOwner,empty);
        return result;
    }

    private static void ReadMembers(SqlDataReader reader,Dictionary<long,Original> originals,CancellationToken token)
    {
        var members=new List<SqlSectionOrderOriginal.Entry>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(members.Count==SqlPositionOrderOriginal.MaxPositions)
                throw new SqlWriteDependencyException("Insertion membership exceeds its bound or lacks native order.");
            members.Add(ReadNativeMember(reader));
        }
        if(originals.Count!=1)
        {
            if(members.Count!=0) throw new SqlWriteDependencyException("Position owner changed.");
            return;
        }
        SqlSectionOrderOriginal.RequireTree(members,SqlPositionOrderOriginal.MaxPositions,minEntries:0);
        var pair=originals.Single();
        originals[pair.Key]=pair.Value with { Members=members.Count==0?null:Array.AsReadOnly(members.ToArray()) };
    }

    internal static SqlSectionOrderOriginal.Entry ReadNativeMember(SqlDataReader reader)
    {
        if(reader.IsDBNull(2))
            throw new SqlWriteDependencyException("Insertion membership exceeds its bound or lacks native order.");
        return new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1),
            SqlInteger.ReadInt32(reader,2),reader.IsDBNull(3)?null:SqlInteger.ReadInt64(reader,3),
            reader.IsDBNull(4)?null:SqlFlag.Read(reader,4));
    }

    internal static Original? ReadDisplayedFirstSection(SqlConnection conn,SqlTransaction tx,EstimateDocument document,
        SqlSectionIdentity expected,CancellationToken token)
    {
        if(!IsDisplayedEmpty(document,expected)) return null;
        return MatchDisplayedFirstSection(document,expected,ReadEmptyContract(conn,tx,document.ContractId,token));
    }

    private static bool IsDisplayedEmpty(EstimateDocument document,SqlSectionIdentity expected) =>
        document.ContractId==expected.ContractId && !document.Locked && document.Systems==0 &&
        document.Positions==0 && document.Rows.Count==0 && document.NativePositionOrders is { Count:0 } &&
        // ReadSections selects only eligible systems. Check the complete native
        // section map as well, so an excluded/hidden section is not an empty KP.
        document.NativeSectionOrders is { Count:0 };

    internal static Original? MatchDisplayedFirstSection(EstimateDocument document,SqlSectionIdentity expected,Original? empty) =>
        IsDisplayedEmpty(document,expected) && empty is {SystemId:0,ParentSystemId:null,RequiresProtectedIdentity:true} &&
        Members(empty).Count==0 && empty.Identity==expected ? empty : null;

    // Auto-open only the created SQL row that the published projection actually
    // represents. The SQL receipt remains the authority for commit and Undo.
    internal bool MatchesCreatedPositionProjection(EstimateDocument document,long createdId)
    {
        if(CreatesFirstSection)
        {
            if(RemovesRoot || createdId is <=0 or >int.MaxValue ||
                document.ContractId!=original.Identity.ContractId || document.Locked ||
                document.Systems!=1 || document.Positions!=FirstSectionCount ||
                document.NativePositionOrders is not { } createdOrders)
                return false;
            var sections=document.Rows.Where(row=>row.IsSystem).ToArray();
            if(sections.Length!=1 || sections[0].Name!=SqlServerDatabase.FirstSectionName ||
                sections[0].ParentSystemId is not null)
                return false;
            var sectionId=sections[0].SystemId;
            var rows=document.Rows.Where(row=>!row.IsSystem && row.SystemId==sectionId).ToArray();
            if(rows.Length!=FirstSectionCount || !rows.Any(row=>row.Id==createdId &&
                !row.IsAreaSummary && row.ParentPositionId is null && !row.OutOfKp))
                return false;
            return createdOrders.TryGetValue((int)createdId,out var native) &&
                native.SystemId==sectionId && native.ParentId is null && native.Order==0;
        }
        return !RemovesRoot && createdId is >0 and <=int.MaxValue && document.ContractId==original.Identity.ContractId &&
            !Members(original).Any(entry=>entry.Id==createdId) &&
            document.NativePositionOrders is { } orders && orders.TryGetValue((int)createdId,out var nativeRow) &&
            nativeRow.SystemId==original.SystemId && nativeRow.ParentId==parentPositionId && nativeRow.Order==insertionOrder &&
            nativeRow.StageSource is null && nativeRow.Outside==false &&
            document.PositionsInOrder.Any(row=>row.Id==createdId && !row.IsSystem && !row.IsAreaSummary &&
                row.SystemId==original.SystemId && row.ParentPositionId==parentPositionId && !row.OutOfKp);
    }

    // Bind the next local blank request only to the exact committed predecessor.
    // The local draft ID, current selection and next unused SQL ID are never evidence.
    internal long ConfirmBlankInsertForContinuation(Guid session, SqlWriteExecutionResult result, Original published)
    {
        if (reverse is not null || CreatesFirstSection || catalog is not null || clipboard is not null || batch is not null ||
            parentPositionId is not null || !original.RequiresProtectedIdentity || !SameOwner(published,original) ||
            SqlWriteReceipt.RequireConfirmed(session,Intent,result).GeneratedIdentity is not { } payload)
            throw new SqlWriteDependencyException("Продолжение вставки: нет подтверждённого идентификатора или изменился раздел.");
        var id = SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,1)[0];
        if (id is <=0 or >int.MaxValue || Members(original).Any(m => m.Id == id) ||
            !Members(published).SequenceEqual(InsertedMembers([id])))
            throw new SqlWriteDependencyException("Продолжение вставки: состав или порядок строк раздела изменился.");
        return id;
    }

    private void RequireInsertedTree(SqlConnection conn,SqlTransaction tx,long created,CancellationToken token) =>
        RequireInsertedTree(conn,tx,[created],token);

    private void RequireInsertedTree(SqlConnection conn,SqlTransaction tx,IReadOnlyList<long> created,CancellationToken token)
    {
        var current=Read(conn,tx,original.Identity.ContractId,original.SystemId,expectEmpty:false,token:token);
        if(!SameOwner(current,original) || !Members(current).SequenceEqual(InsertedMembers(created)))
            throw new SqlWriteDependencyException("Inserted position or surrounding native hierarchy changed.");
    }

    private IEnumerable<SqlSectionOrderOriginal.Entry> InsertedMembers(IReadOnlyList<long> created) =>
        Members(original).Select(entry=>entry with { Order=ShiftedOrder(entry) })
            .Concat(created.Select((id,i)=>new SqlSectionOrderOriginal.Entry(id,ExpectedClipboardParent(created,i),insertionOrder+i,null,false))).OrderBy(entry=>entry.Id);

    private void ApplyExactOrders(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        var orders=intent.Changes.Where(change=>change.Target.Entity==SqlWriteEntity.Position).ToArray();
        if(orders.Length==0) return;
        var orderIntent=new SqlWriteIntent(intent.OperationId,intent.ClientSessionId,intent.Kind,orders,
            atomicGroupId:intent.AtomicGroupId,protocolEpoch:intent.ProtocolEpoch);
        _=SqlScopedOrderWrite.Apply(conn,tx,orderIntent,SqlWriteEntity.Position,original.SystemId,
            original.Identity.ContractId,original.Identity.ObjectId);
    }

    private const string MemberHierarchyGuardSql = """

        IF EXISTS(SELECT 1 FROM dbo.positions child JOIN dbo.positions root ON root.id=child.parent_id
            WHERE (child.system_id=@system AND root.system_id<>@system)
               OR (root.system_id=@system AND child.system_id<>@system))
          THROW 51006, 'Foreign position hierarchy cannot be inserted into', 1;
        """;
    internal const string NativeMemberColumns = "id,parent_id,[order],stage_src,out_of_kp";
    private const string MemberReadSql = "\nSELECT TOP(@membersLimit) " + NativeMemberColumns +
        " FROM dbo.positions WHERE system_id=@system ORDER BY id;";
}
