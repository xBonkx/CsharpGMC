using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Dedicated native body. Only call under the position-order Structure fence
// and exclusive contract State/Identity fences used by structural writers.
internal static class SqlScopedPositionIndentWrite
{
    internal static SqlWriteChange[] Plan(SqlPositionOrderOriginal original, long positionId, bool makeSub)
    {
        ArgumentNullException.ThrowIfNull(original);
        var plan = IndentHierarchyPlan.Build(original.Entries.Select(e =>
            new IndentHierarchyPlan.Row(e.Id,e.ParentId,e.Order,e.Outside != true)),positionId,makeSub);
        var native = plan.OrderedIds.Select((id,order)=>(id,order)).ToDictionary(x=>x.id,x=>x.order);
        return new[] { new SqlWriteChange(new(SqlWriteEntity.Position,positionId,"parent_id"),
                SqlWriteValue.From(plan.OldParentId),SqlWriteValue.From(plan.NewParentId)) }
            .Concat(original.Entries.Select(e=>new SqlWriteChange(new(SqlWriteEntity.Position,e.Id,"order"),
                SqlWriteValue.From(e.Order),SqlWriteValue.From(native[e.Id])))).ToArray();
    }

    internal static SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
        SqlPositionOrderOriginal original, bool? forwardMakesSub)
    {
        // Only reviewed callers pass null: an inverse intent derived from an exact confirmed receipt.
        var parent = intent.Changes.Single(c=>c.Target.Field=="parent_id");
        var order = intent.Changes.Where(c=>c.Target.Field=="order").ToArray();
        if(intent.Changes.Count!=order.Length+1) throw new SqlWriteDependencyException("Unexpected hierarchy target.");
        var rows=original.Entries.ToDictionary(e=>e.Id);
        if(parent.Target.Entity!=SqlWriteEntity.Position || !rows.TryGetValue(parent.Target.Id,out var moving) ||
            !parent.Expected.Equals(SqlWriteValue.From(moving.ParentId)) ||
            parent.Expected.Equals(parent.Desired) ||
            order.Length!=rows.Count || order.Any(c=>c.Target.Entity!=SqlWriteEntity.Position ||
                !rows.TryGetValue(c.Target.Id,out var e) || !c.Expected.Equals(SqlWriteValue.From(e.Order)) || c.Desired.Value is not int))
            throw new SqlWriteDependencyException("Exact native parent plus complete order required.");
        var desiredParent = parent.Desired.Value switch
        { null=> (long?)null, long id when id > 0=>id, _=>throw new SqlWriteDependencyException("Invalid native parent.") };
        if (desiredParent is long to && (to==moving.Id || !rows.TryGetValue(to,out var root) ||
            root.ParentId is not null || root.Outside==true || rows.Values.Any(e=>e.ParentId==moving.Id)))
            throw new SqlWriteDependencyException("Invalid position hierarchy.");
        if(forwardMakesSub is bool makeSub && !Plan(original,moving.Id,makeSub).ToHashSet().SetEquals(intent.Changes))
            throw new SqlWriteDependencyException("Displayed indent plan changed.");

        var normal = LockMembership(conn,tx,original,moving.Id,moving.ParentId,desiredParent);
        if (!original.SameScope(SqlPositionOrderOriginal.Read(conn,tx,original.ContractId,original.SystemId)))
            throw new SqlWriteDependencyException("Position membership, parent or order changed.");
        if (!normal.Contains(moving.Id) || moving.ParentId is long old && !normal.Contains(old) ||
            desiredParent is long next && !normal.Contains(next))
            throw new SqlWriteDependencyException("Area or protected position hierarchy cannot be changed.");
        using (var update = new SqlCommand("""
            UPDATE p SET parent_id=@next
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@contract AND p.system_id=@system AND p.id=@id
              AND (p.parent_id=@old OR (p.parent_id IS NULL AND @old IS NULL));
            """,conn,tx))
        {
            Bind(update);
            update.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.ContractId;
            if (SqlDmlCount.Execute(update)!=1) throw new DBConcurrencyException("Position parent CAS failed.");
        }
        var orderIntent=new SqlWriteIntent(intent.OperationId,intent.ClientSessionId,intent.Kind,order,
            atomicGroupId:intent.AtomicGroupId,protocolEpoch:intent.ProtocolEpoch);
        var ordered=SqlScopedOrderWrite.Apply(conn,tx,orderIntent,SqlWriteEntity.Position,original.SystemId,
            original.ContractId,original.Identity.ObjectId);
        SqlServerDatabase.LogPositionChanges(conn,tx,original.ContractId,original.Identity.ObjectId,"update",
            [(moving.Id, $"Вложенность: {moving.ParentId?.ToString(CultureInfo.InvariantCulture) ?? "—"} → " +
                $"{desiredParent?.ToString(CultureInfo.InvariantCulture) ?? "—"}")]);
        var desiredOrders = order.ToDictionary(c=>c.Target.Id,c=>(int)c.Desired.Value!);
        var current = SqlPositionOrderOriginal.Read(conn,tx,original.ContractId,original.SystemId);
        var after = original.Entries.Select(e=>e with
            { ParentId=e.Id==moving.Id?desiredParent:e.ParentId,Order=desiredOrders[e.Id] }).ToArray();
        if (!normal.SetEquals(LockMembership(conn,tx,original,moving.Id,moving.ParentId,desiredParent)))
            throw new DBConcurrencyException("Position eligibility changed during hierarchy update.");
        if(current.Identity!=original.Identity || current.SystemId!=original.SystemId ||
            current.SystemParent!=original.SystemParent || current.SystemStageSource!=original.SystemStageSource ||
            !current.Entries.SequenceEqual(after))
            throw new DBConcurrencyException("Exact position hierarchy readback failed.");
        return new SqlWriteReceipt(intent,ordered.Changes.Append(new SqlWriteAppliedChange(parent.Target,
            SqlWriteValue.From(moving.ParentId),SqlWriteValue.From(desiredParent))));

        void Bind(SqlCommand cmd)
        {
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=moving.Id;
            cmd.Parameters.Add("@old",SqlDbType.BigInt).Value=(object?)moving.ParentId??DBNull.Value;
            cmd.Parameters.Add("@next",SqlDbType.BigInt).Value=(object?)desiredParent??DBNull.Value;
            cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=original.SystemId;
        }
    }
    // Reuse the legacy physical membership predicate: include both all members
    // of the section and foreign rows attached to any member as components.
    // HOLDLOCK keeps the qualifying key ranges until this executor commits.
    private static HashSet<long> LockMembership(SqlConnection conn, SqlTransaction tx,
        SqlPositionOrderOriginal original,long movingId,long? oldParent,long? newParent)
    {
        using var guard = new SqlCommand("""
            IF EXISTS (SELECT 1 FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE stage_of=@doc)
                THROW 51006, 'Stage group is not admitted for hierarchy change', 1;
            SELECT TOP(@limit) p.id,p.system_id,p.out_of_kp,
                CASE WHEN p.id IN (@id,@old,@next) THEN p.extra_json END
            FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
            WHERE p.system_id=@sys OR p.parent_id IN (
                SELECT owner.id FROM dbo.positions owner WITH (UPDLOCK,HOLDLOCK)
                WHERE owner.system_id=@sys)
            ORDER BY p.id;
            IF EXISTS (SELECT 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
            WHERE
            ((p.id IN (@id,@old,@next) OR p.parent_id IN (@id,@old,@next)) AND (
                p.stage_src IS NOT NULL OR
                EXISTS(SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK) WHERE a.position_id=p.id) OR
                EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK) WHERE q.position_id=p.id) OR
                EXISTS(SELECT 1 FROM dbo.movements m WITH (HOLDLOCK) WHERE m.position_id=p.id) OR
                EXISTS(SELECT 1 FROM dbo.shipment_lines sh WITH (HOLDLOCK) WHERE sh.position_id=p.id)))
            OR p.stage_src IN (@id,@old,@next)
            OR (p.parent_id IN (@id,@old,@next) AND p.system_id<>@sys))
                THROW 51006, 'Linked position hierarchy cannot be changed', 1;
            """,conn,tx);
        guard.Parameters.Add("@id",SqlDbType.BigInt).Value=movingId;
        guard.Parameters.Add("@old",SqlDbType.BigInt).Value=(object?)oldParent??DBNull.Value;
        guard.Parameters.Add("@next",SqlDbType.BigInt).Value=(object?)newParent??DBNull.Value;
        guard.Parameters.Add("@doc",SqlDbType.BigInt).Value=original.ContractId;
        guard.Parameters.Add("@sys",SqlDbType.BigInt).Value=original.SystemId;
        guard.Parameters.Add("@limit",SqlDbType.Int).Value=original.Entries.Count+1;
        using var reader=guard.ExecuteReader();
        var normal=new HashSet<long>();
        var index=0;
        while(reader.Read())
        {
            var id=SqlInteger.ReadInt64(reader,0);
            if (index>=original.Entries.Count || original.Entries[index++].Id!=id ||
                SqlInteger.ReadInt64(reader,1)!=original.SystemId)
                throw new SqlWriteDependencyException("Complete hierarchy membership changed.");
            if ((id==movingId || id==oldParent || id==newParent) &&
                (reader.IsDBNull(2) || !SqlFlag.Read(reader,2)) &&
                !Area.IsSummary(reader.IsDBNull(3) ? "" : reader.GetString(3)))
                normal.Add(id);
        }
        if (index!=original.Entries.Count)
            throw new SqlWriteDependencyException("Complete hierarchy membership changed.");
        // Consume completion of the second, related-row predicate as well.
        // A SQL THROW there must abort both forward and inverse before the receipt.
        if (reader.NextResult())
            throw new InvalidDataException("Unexpected hierarchy proof result.");
        return normal;
    }

}
