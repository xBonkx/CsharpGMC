using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed class SqlPositionTransferCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_position_transfer";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly SqlPositionTransferOriginal original;
    private readonly SqlWriteScopePlan scope;

    private SqlPositionTransferCommand(string nonce, SqlPositionTransferOriginal original, SqlWriteIntent intent)
    {
        FixtureNonce = nonce; this.original = original; Intent = intent;
        // A cross-system move owns the full contract structure and membership.
        // Keep a constant fence count rather than locking each affected position.
        scope = new(original.Identity.IdentityScopes(exclusiveContract: true));
    }

    internal static SqlPositionTransferCommand CreateOwnedSchema32(string nonce, SqlPositionTransferOriginal original,
        Guid operation, Guid session, Guid group, IReadOnlyList<long> ids, long target, long? after)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!Guid.TryParseExact(nonce, "N", out _) || group == Guid.Empty)
            throw new SqlWriteDependencyException("Exact owned transfer and atomic group required.");
        var plan = original.Plan(ids, target, after);
        var next = plan.Assignments.ToDictionary(e => e.Id);
        if (!original.Rows.Any(e => e.SystemId != next[e.Id].SystemId))
            throw new SqlWriteDependencyException("Use the existing same-system order command.");
        var changes = original.Rows.SelectMany(e => new SqlWriteChange[] {
            new(new(SqlWriteEntity.Position,e.Id,"system_id"),SqlWriteValue.From(e.SystemId),SqlWriteValue.From(next[e.Id].SystemId)),
            new(new(SqlWriteEntity.Position,e.Id,"order"),SqlWriteValue.From(e.Order),SqlWriteValue.From(next[e.Id].Order)) });
        return new(nonce, original, new(operation, session, FixtureKind, changes,
            original.Dependencies(), group, original.Identity.ProtocolEpoch));
    }

    internal SqlPositionTransferCommand CreateInverse(Guid owner, SqlWriteExecutionResult result, Guid operation)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return new(FixtureNonce, original.Advance(receipt),
            SqlWriteUndoStep.FromConfirmed(owner, Intent, result).CreateInverse(operation, FixtureKind));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact position transfer intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(SqlConnection conn,
        SqlTransaction tx, CancellationToken token) =>
        CaptureReadbackValues(SqlPositionTransferOriginal.Read(conn, tx, original.Identity.ContractId, token));

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> CaptureReadbackValues(SqlPositionTransferOriginal current)
    {
        // This is publication evidence, not the classification of an earlier COMMIT.
        if (!original.MatchesReadbackScope(current))
            throw new SqlWriteDependencyException("Position transfer readback membership or parent changed.");
        var values = new Dictionary<SqlWriteTarget, SqlWriteValue>(current.Rows.Count * 2);
        foreach (var row in current.Rows)
        {
            values.Add(new(SqlWriteEntity.Position,row.Id,"system_id"),SqlWriteValue.From(row.SystemId));
            values.Add(new(SqlWriteEntity.Position,row.Id,"order"),SqlWriteValue.From(row.Order));
        }
        return values;
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (!original.SameScope(SqlPositionTransferOriginal.Read(conn, tx, original.Identity.ContractId)))
            throw new SqlWriteDependencyException("Position or section membership, parent or order changed.");
        var desired = intent.Changes.ToDictionary(c => c.Target, c => c.Desired);
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("old_system", typeof(long));
        table.Columns.Add("next_system", typeof(long));
        table.Columns.Add("old_order", typeof(int));
        table.Columns.Add("next_order", typeof(int));
        foreach (var row in original.Rows)
            table.Rows.Add(row.Id, row.SystemId, (long)desired[new(SqlWriteEntity.Position, row.Id, "system_id")].Value!,
                row.Order, (int)desired[new(SqlWriteEntity.Position, row.Id, "order")].Value!);
        using (var create = new SqlCommand("""
            CREATE TABLE #scoped_transfer_input(id bigint PRIMARY KEY,old_system bigint NOT NULL,
                next_system bigint NOT NULL,old_order int NOT NULL,next_order int NOT NULL);
            """, conn, tx)) create.ExecuteNonQuery();
        using (var copy = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)
            { DestinationTableName = "#scoped_transfer_input", BatchSize = 1000, BulkCopyTimeout = 60 })
        {
            foreach (DataColumn column in table.Columns) copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
            copy.WriteToServer(table);
        }
        using (var update = new SqlCommand("""
            SET NOCOUNT ON;
            IF (SELECT COUNT(*) FROM #scoped_transfer_input)<>@count
              THROW 51007, 'Position transfer staging incomplete', 1;
            IF EXISTS(SELECT 1 FROM #scoped_transfer_input v
                LEFT JOIN dbo.systems s WITH (UPDLOCK,HOLDLOCK) ON s.id=v.next_system
                WHERE s.id IS NULL OR s.contract_id<>@contract)
              THROW 51006, 'Position transfer destination changed', 1;
            """ + SqlPositionTransferGuard.ScopedFailureSql + """
            -- Protect stationary neighbors in the sections this move/inverse
            -- crosses. KP formulas are row-local; a transfer must not let its
            -- DML or audit trigger rewrite a neighbor's native expression
            -- or a native financial operand on either side of the transfer.
            -- Reuse the bounded staging and the existing contract fence.
            DECLARE @peer_formulas TABLE(id bigint PRIMARY KEY,formula_bytes varbinary(max) NULL,
                qty float NULL, price float NULL, purchase_price float NULL, work_price float NULL,
                work_sell float NULL, work_cost float NULL);
            INSERT @peer_formulas(id,formula_bytes,qty,price,purchase_price,work_price,work_sell,work_cost)
            SELECT p.id,CONVERT(varbinary(max),p.formulas),
                p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost
            FROM #scoped_transfer_input v JOIN dbo.positions p ON p.id=v.id
            JOIN (
                SELECT old_system AS system_id FROM #scoped_transfer_input WHERE old_system<>next_system
                UNION
                SELECT next_system FROM #scoped_transfer_input WHERE old_system<>next_system
            ) touched ON touched.system_id=v.old_system
            WHERE v.old_system=v.next_system AND v.old_order=v.next_order;
            -- OUTPUT captures only the exact rows physically updated, before
            -- any AFTER trigger. It is not proof of their final values.
            DECLARE @affected int=(SELECT COUNT(*) FROM #scoped_transfer_input WHERE old_system<>next_system OR old_order<>next_order);
            DECLARE @preserved TABLE(id bigint PRIMARY KEY, source_row bigint NULL,
                catalog_id bigint NULL, formula_bytes varbinary(max) NULL,
                qty float NULL, price float NULL, purchase_price float NULL, work_price float NULL,
                work_sell float NULL, work_cost float NULL);
            UPDATE p SET system_id=v.next_system,[order]=v.next_order
            OUTPUT DELETED.id,DELETED.source_row,DELETED.catalog_item_id,CONVERT(varbinary(max),DELETED.formulas),
                DELETED.qty,DELETED.price,DELETED.purchase_price,DELETED.work_price,DELETED.work_sell,DELETED.work_cost
                INTO @preserved(id,source_row,catalog_id,formula_bytes,qty,price,purchase_price,work_price,work_sell,work_cost)
            FROM dbo.positions p JOIN #scoped_transfer_input v ON v.id=p.id
            JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@contract AND p.system_id=v.old_system AND p.[order]=v.old_order
              AND (v.old_system<>v.next_system OR v.old_order<>v.next_order);
            IF @@ROWCOUNT<>@affected
              THROW 51007, 'Position transfer CAS incomplete', 1;
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
            SELECT @time,@user,N'position',id,N'move',CONCAT(old_system,N' -> ',next_system,N'; op=',@op),@contract,@object
            FROM #scoped_transfer_input WHERE old_system<>next_system OR old_order<>next_order;
            IF @@ROWCOUNT<>@affected
              THROW 51007, 'Position transfer audit incomplete', 1;
            """ + SqlPositionTransferGuard.ScopedFailureSql + """
            -- EXCEPT compares NULL as a value; byte length prevents padded
            -- binary equality from hiding a change to the original payload.
            IF EXISTS (
                SELECT 1 FROM @preserved original
                LEFT JOIN dbo.positions p ON p.id=original.id
                WHERE p.id IS NULL OR EXISTS (
                    SELECT original.source_row,original.catalog_id,DATALENGTH(original.formula_bytes),original.formula_bytes,
                        original.qty,original.price,original.purchase_price,original.work_price,original.work_sell,original.work_cost
                    EXCEPT
                    SELECT p.source_row,p.catalog_item_id,DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas),
                        p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost
                )
            ) THROW 51007, 'Position transfer changed preserved row data', 1;
            IF EXISTS (
                SELECT 1 FROM @peer_formulas original
                LEFT JOIN dbo.positions p ON p.id=original.id
                WHERE p.id IS NULL OR EXISTS (
                    SELECT DATALENGTH(original.formula_bytes),original.formula_bytes,
                        original.qty,original.price,original.purchase_price,original.work_price,original.work_sell,original.work_cost
                    EXCEPT
                    SELECT DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas),
                        p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost
                )
            ) THROW 51007, 'Position transfer changed preserved peer data', 1;
            """, conn, tx))
        {
            update.Parameters.Add("@count", SqlDbType.Int).Value = original.Rows.Count;
            update.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Identity.ContractId;
            update.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
            update.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
            update.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            update.Parameters.Add("@op", SqlDbType.NVarChar, 32).Value = intent.OperationId.ToString("N");
            update.ExecuteNonQuery();
        }
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        if (!original.Advance(receipt).SameScope(SqlPositionTransferOriginal.Read(conn, tx, original.Identity.ContractId)))
            throw new DBConcurrencyException("Exact native position transfer readback failed.");
        return receipt;
    }

}
