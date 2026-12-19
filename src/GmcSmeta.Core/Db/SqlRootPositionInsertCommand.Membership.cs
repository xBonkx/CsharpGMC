using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    private static IReadOnlyList<SqlSectionOrderOriginal.Entry> Members(Original source) => source.Members ?? [];

    private static bool SameOwner(Original current,Original expected)
    {
        if(current.FirstSection || expected.FirstSection)
        {
            // The first-section original is expressed with the synthetic
            // SystemId 0 and empty name; the generated section image is
            // proved by its exact native readback instead of an ID guess.
            return current.FirstSection && expected.FirstSection &&
                (current with { SystemId=0, Name="", ParentSystemId=null, Members=null }) ==
                (expected with { SystemId=0, Name="", ParentSystemId=null, Members=null });
        }
        return (current with { Members=null })==(expected with { Members=null });
    }

    private static bool SameOriginal(Original current,Original expected) =>
        SameOwner(current,expected) && Members(current).SequenceEqual(Members(expected));

    private int ShiftedOrder(SqlSectionOrderOriginal.Entry entry) =>
        entry.Order>=insertionOrder?checked(entry.Order+1):entry.Order;

    private static SqlWriteReceipt ExactReceipt(SqlWriteIntent intent,byte[]? generatedIdentity=null) =>
        new(intent,intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)))
        { GeneratedIdentity=generatedIdentity };

    internal static IReadOnlyDictionary<long,Original> ReadDisplayedSections(SqlConnection conn,SqlTransaction tx,
        EstimateDocument document,CancellationToken token)
    {
        if(document.NativePositionOrders is not { } native || native.Count!=document.Positions ||
            document.PositionsInOrder.Count!=document.Positions)
            throw new SqlWriteDependencyException("Complete native position snapshot required for insertion.");
        var originals=ReadSections(conn,tx,document.ContractId,null,false,token);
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
            // The displayed empty estimate has no section row: its exact member
            // image is the absence of sections itself.
            if(document.Rows.Count==0 && members.Length==0) result.Add(id,owner with { FirstSection=true,Members=null });
            else result.Add(id,owner with { Members=Array.AsReadOnly(members) });
        }
        return result;
    }

    private static void ReadMembers(SqlDataReader reader,Dictionary<long,Original> originals,CancellationToken token)
    {
        var members=new List<SqlSectionOrderOriginal.Entry>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(members.Count==SqlPositionOrderOriginal.MaxPositions || reader.IsDBNull(2))
                throw new SqlWriteDependencyException("Insertion membership exceeds its bound or lacks native order.");
            members.Add(new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1),
                SqlInteger.ReadInt32(reader,2),reader.IsDBNull(3)?null:SqlInteger.ReadInt64(reader,3),
                reader.IsDBNull(4)?null:SqlFlag.Read(reader,4)));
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

    // Auto-open only the created SQL row that the published projection actually
    // represents. The SQL receipt remains the authority for commit and Undo.
    // A first-section row lives in the section generated by this same operation.
    internal bool MatchesCreatedPositionProjection(EstimateDocument document,long createdId)
    {
        var system=original.SystemId;
        return !RemovesRoot && createdId is >0 and <=int.MaxValue && document.ContractId==original.Identity.ContractId &&
            !Members(original).Any(entry=>entry.Id==createdId) &&
            document.NativePositionOrders is { } orders && orders.TryGetValue((int)createdId,out var native) &&
            (original.FirstSection ? native.SystemId>0 : native.SystemId==system) && native.ParentId==parentPositionId && native.Order==insertionOrder &&
            native.StageSource is null && native.Outside==false &&
            document.PositionsInOrder.Any(row=>row.Id==createdId && !row.IsSystem && !row.IsAreaSummary &&
                (original.FirstSection ? row.SystemId==native.SystemId : row.SystemId==system) && row.ParentPositionId==parentPositionId && !row.OutOfKp);
    }

    // The generated section belongs to the confirmed receipt; the inserted
    // tree is verified against that exact native system, never a guess.
    internal void RequireInsertedFirstSection(EstimateDocument document,long sectionId)
    {
        if(!original.FirstSection || sectionId is <=0 or >int.MaxValue || RemovesRoot ||
            !document.Rows.Any(row=>row.IsSystem && row.SystemId==sectionId && row.ParentSystemId is null &&
                row.Name==SqlServerDatabase.FirstSectionName))
            throw new SqlWriteDependencyException("Created first section is missing from the confirmed document.");
    }

    private void RequireInsertedTree(SqlConnection conn,SqlTransaction tx,long system,long created,CancellationToken token)
    {
        var current=original.FirstSection?ReadAfterFirstInsert(conn,tx,system,token)
            :Read(conn,tx,original.Identity.ContractId,original.SystemId,expectEmpty:false,token:token);
        var expected=Members(original).Select(entry=>entry with { Order=ShiftedOrder(entry) })
            .Append(new(created,parentPositionId,insertionOrder,null,false)).OrderBy(entry=>entry.Id);
        if(!SameOwner(current,original) || !Members(current).SequenceEqual(expected))
            throw new SqlWriteDependencyException("Inserted position or surrounding native hierarchy changed.");
    }

    private void RestoreOriginalOrders(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        var orders=intent.Changes.Where(change=>change.Target.Entity==SqlWriteEntity.Position).ToArray();
        if(orders.Length==0) return;
        var inverse=new SqlWriteIntent(intent.OperationId,intent.ClientSessionId,intent.Kind,orders,
            atomicGroupId:intent.AtomicGroupId,protocolEpoch:intent.ProtocolEpoch);
        _=SqlScopedOrderWrite.Apply(conn,tx,inverse,SqlWriteEntity.Position,original.SystemId,
            original.Identity.ContractId,original.Identity.ObjectId);
    }

    private const string MemberReadSql = """

        IF EXISTS(SELECT 1 FROM dbo.positions child JOIN dbo.positions root ON root.id=child.parent_id
            WHERE (child.system_id=@system AND root.system_id<>@system)
               OR (root.system_id=@system AND child.system_id<>@system))
          THROW 51006, 'Foreign position hierarchy cannot be inserted into', 1;
        SELECT TOP(@membersLimit) id,parent_id,[order],stage_src,out_of_kp
        FROM dbo.positions WHERE system_id=@system ORDER BY id;
        """;
}
