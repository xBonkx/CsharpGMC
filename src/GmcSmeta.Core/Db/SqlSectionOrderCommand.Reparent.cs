using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlSectionOrderCommand
{
    internal static SqlSectionOrderCommand CreateSubsectionMoveOwnedSchema32(string nonce,
        SqlSectionOrderOriginal original, Guid operation, Guid session, Guid group,
        long subsection, long parent, long? after, IReadOnlyList<SqlSectionOrderOriginal.Entry> displayedMembers)
    {
        RequireReparentIdentity(original);
        if (!Guid.TryParseExact(nonce, "N", out _) || group == Guid.Empty ||
            !original.Entries.Any(e => e.Id == parent && e.ParentId is null))
            throw new SqlWriteDependencyException("Exact owned subsection destination required.");
        var plan = EstimateDragPlan.PlaceSubsection(original.Entries.Select(e =>
            new EstimateDragPlan.Section(e.Id, e.ParentId, e.Order, "")).ToArray(), subsection, parent, after);
        var moving = original.Entries.Single(e => e.Id == subsection);
        if (moving.ParentId is null || moving.ParentId == parent)
            throw new SqlWriteDependencyException("A subsection must change its existing parent.");
        var orders = plan.Assignments.ToDictionary(e => e.Id, e => e.Order);
        var changes = original.Entries.Select(e => new SqlWriteChange(new(SqlWriteEntity.System, e.Id, "order"),
            SqlWriteValue.From(e.Order), SqlWriteValue.From(orders[e.Id])))
            .Append(new(new(SqlWriteEntity.System, subsection, "parent_id"),
                SqlWriteValue.From(moving.ParentId), SqlWriteValue.From(parent)));
        var members = SqlSectionOrderOriginal.CaptureBoundedTree(displayedMembers, SqlPositionOrderOriginal.MaxPositions, minEntries: 0);
        var witness = new SqlWriteExpectation(new(SqlWriteEntity.System, subsection, "reparent_members"),
            SqlWriteValue.From(SqlActSignatureCommand.Digest(members)));
        return new(nonce, original, new(operation, session, FixtureKind, changes,
            original.Dependencies().Append(witness), group, original.ProtocolEpoch));
    }

    // The mouse gesture is KP-only. Linked KP uses the same exact structural
    // identity and agreement fences; the shared physical dependency guard
    // still rejects any stage, act, procurement or issue dependency.
    internal static bool SupportsReparentOwner(SqlSectionIdentity identity) =>
        identity.Schema32Fixture && !identity.Locked && identity.Kind == "kp" && identity.StageOf is null;

    private static void RequireReparentIdentity(SqlSectionOrderOriginal source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!SupportsReparentOwner(source.Identity) || source.Entries.Any(e => e.StageSource is not null))
            throw new SqlWriteDependencyException("Linked section ownership is not admitted for reparenting.");
    }

    private SqlWriteReceipt ApplyReparent(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireReparentIdentity(original);
        // R39's live-label permission must not grant financial reparenting.
        if (SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, original.ContractId) != original.Identity)
            throw new SqlWriteDependencyException("Section reparent owner changed.");
        var parent = intent.Changes.Single(c => c.Target.Field == "parent_id");
        var orders = intent.Changes.Where(c => c.Target.Field == "order").ToArray();
        var moving = original.Entries.SingleOrDefault(e => e.Id == parent.Target.Id);
        if (parent.Target.Entity != SqlWriteEntity.System || moving?.ParentId is not long oldParent ||
            !parent.Expected.Equals(SqlWriteValue.From(oldParent)) ||
            parent.Desired.Value is not long newParent || newParent == oldParent ||
            !original.Entries.Any(e => e.Id == newParent && e.ParentId is null) ||
            intent.Changes.Count != orders.Length + 1 || orders.Length != original.Entries.Count)
            throw new SqlWriteDependencyException("Exact subsection parent and complete order required.");
        var byId = original.Entries.ToDictionary(e => e.Id);
        if (orders.Any(c => c.Target.Entity != SqlWriteEntity.System ||
            !byId.TryGetValue(c.Target.Id, out var e) || !c.Expected.Equals(SqlWriteValue.From(e.Order)) ||
            c.Desired.Value is not int))
            throw new SqlWriteDependencyException("Exact native section orders required.");
        // Validate the entire projected tree, including the inverse's original native order values.
        var next = orders.ToDictionary(c => c.Target.Id, c => (int)c.Desired.Value!);
        var projected = original.Entries.Select(e => e with
            { ParentId = e.Id == moving.Id ? newParent : e.ParentId, Order = next[e.Id] }).ToArray();
        SqlSectionOrderOriginal.RequireTree(projected);
        RequireNoReparentLinks(conn, tx, moving.Id);
        RequireReparentMembership(conn, tx, moving.Id);
        using (var update = new SqlCommand("""
            UPDATE dbo.systems SET parent_id=@next
            WHERE id=@id AND contract_id=@contract AND parent_id=@old;
            """, conn, tx))
        {
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = moving.Id;
            update.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.ContractId;
            update.Parameters.Add("@old", SqlDbType.BigInt).Value = oldParent;
            update.Parameters.Add("@next", SqlDbType.BigInt).Value = newParent;
            if (SqlDmlCount.Execute(update) != 1) throw new DBConcurrencyException("Section parent CAS failed.");
        }
        var orderIntent = new SqlWriteIntent(intent.OperationId, intent.ClientSessionId, intent.Kind, orders,
            atomicGroupId: intent.AtomicGroupId, protocolEpoch: intent.ProtocolEpoch);
        var ordered = SqlScopedOrderWrite.Apply(conn, tx, orderIntent, SqlWriteEntity.System,
            original.ContractId, original.ContractId, original.Identity.ObjectId);
        using (var audit = new SqlCommand("""
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
            VALUES(@time,@user,N'system',@id,N'move',CONCAT(@old,N' -> ',@next,N'; op=',@op),@contract,@object);
            """, conn, tx))
        {
            audit.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
            audit.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            audit.Parameters.Add("@id", SqlDbType.BigInt).Value = moving.Id;
            audit.Parameters.Add("@old", SqlDbType.BigInt).Value = oldParent;
            audit.Parameters.Add("@next", SqlDbType.BigInt).Value = newParent;
            audit.Parameters.Add("@op", SqlDbType.NVarChar, 32).Value = intent.OperationId.ToString("N");
            audit.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.ContractId;
            audit.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
            if (SqlDmlCount.Execute(audit) != 1) throw new DBConcurrencyException("Section move audit failed.");
        }
        RequireNoReparentLinks(conn, tx, moving.Id);
        var current = SqlSectionOrderOriginal.Read(conn, tx, original.ContractId);
        if (current.Identity != original.Identity || !current.Entries.SequenceEqual(projected))
            throw new DBConcurrencyException("Exact section hierarchy readback failed.");
        return new(intent, ordered.Changes.Append(new(parent.Target, parent.Expected, parent.Desired)));
    }

    private void RequireReparentMembership(SqlConnection conn, SqlTransaction tx, long subsection)
    {
        using var cmd = new SqlCommand("""
            SELECT TOP(@limit) id,parent_id,[order],stage_src,out_of_kp FROM dbo.positions WITH (UPDLOCK,HOLDLOCK)
            WHERE system_id=@section ORDER BY id;
            """, conn, tx);
        cmd.Parameters.Add("@section", SqlDbType.BigInt).Value = subsection;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = SqlPositionOrderOriginal.MaxPositions + 1;
        using var reader = cmd.ExecuteReader();
        var rows = SqlPositionOrderOriginal.ReadMembers(reader, default);
        var target = new SqlWriteTarget(SqlWriteEntity.System, subsection, "reparent_members");
        var expected = Intent.Expectations.Single(e => e.Target == target).Expected;
        if (reader.NextResult() || !expected.Equals(SqlWriteValue.From(SqlActSignatureCommand.Digest(rows))))
            throw new SqlWriteDependencyException("Состав подраздела изменился. Обновите смету.");
    }

    private void RequireNoReparentLinks(SqlConnection conn, SqlTransaction tx, long subsection)
    {
        if (SqlSectionReparentGuard.HasProtectedLinks(conn, tx, original.ContractId, subsection))
            throw new SqlWriteDependencyException("Подраздел связан с этапами, КС, закупками или выдачами. Перенос отменён.");
    }
}
