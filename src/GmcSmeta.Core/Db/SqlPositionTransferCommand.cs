using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed class SqlPositionTransferCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_position_transfer";
    internal const int MaxTagRuleBytes = SqlWriteBinaryCodec.MaxTextLength * sizeof(char);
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

    // The writer obtains its plan only from the bounded native tree. The preview
    // consumes those very assignments, never the other way around.
    internal static SqlPositionTransferCommand FromDisplayedPlacement(string nonce,SqlSectionIdentity identity,
        EstimateDocument snapshot,Guid operation,Guid session,Guid group,IReadOnlyList<long> ids,long target,long? after,
        out EstimateDocument? preview,out bool moneyPending)
    {
        var original=SqlPositionTransferOriginal.FromDisplayed(identity,snapshot,(ids,target,after),out var plan);
        var command=FromNativePlan(nonce,original,operation,session,group,plan);
        preview=EstimateMovePreview.FromTransferAssignments(snapshot,plan,out moneyPending);
        return command;
    }

    internal static SqlPositionTransferCommand CreateOwnedSchema32(string nonce, SqlPositionTransferOriginal original,
        Guid operation, Guid session, Guid group, IReadOnlyList<long> ids, long target, long? after)
    {
        ArgumentNullException.ThrowIfNull(original);
        return FromNativePlan(nonce,original,operation,session,group,original.Plan(ids,target,after));
    }

    private static SqlPositionTransferCommand FromNativePlan(string nonce,SqlPositionTransferOriginal original,
        Guid operation,Guid session,Guid group,EstimateDragPlan.PositionsResult plan)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || group == Guid.Empty)
            throw new SqlWriteDependencyException("Exact owned transfer and atomic group required.");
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

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Position transfer requires terminal journal proof.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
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
            CREATE TABLE #scoped_transfer_peer(id bigint PRIMARY KEY, track_formula bit NOT NULL, formula_bytes varbinary(max) NULL,
                qty float NULL, price float NULL, purchase_price float NULL, work_price float NULL,
                work_sell float NULL, work_cost float NULL, area_manual_bytes varbinary(8) NULL);
            CREATE TABLE #scoped_transfer_preserved(id bigint PRIMARY KEY, source_row bigint NULL,
                catalog_id bigint NULL, formula_bytes varbinary(max) NULL,
                qty float NULL, price float NULL, purchase_price float NULL, work_price float NULL,
                work_sell float NULL, work_cost float NULL, area_manual_bytes varbinary(8) NULL);
            CREATE TABLE #scoped_transfer_contract(id bigint PRIMARY KEY, mode_bytes varbinary(16) NULL,
                vat_rate float NULL, smr_amount float NULL, smr_percent float NULL, transport_amount float NULL,
                pnr_amount float NULL, discount_percent float NULL,
                pnr_cost float NULL, transport_cost float NULL, consumables_cost float NULL, other_cost float NULL, reserve_cost float NULL,
                tag_id bigint NULL,
                tag_length bigint NULL, tag_rules varbinary(max) NULL);
            CREATE TABLE #scoped_transfer_system(id bigint PRIMARY KEY, smr_amount float NULL);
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
            -- Canonical Totals uses this contract's exact financial header and tag
            -- rules, all section SMR amounts, and qty/price/work_price on included
            -- roots. Also preserve the independently edited contract cost articles
            -- used by Cost Totals; they are collateral, not inverse targets.
            INSERT #scoped_transfer_contract(id,mode_bytes,vat_rate,smr_amount,smr_percent,transport_amount,pnr_amount,
                discount_percent,pnr_cost,transport_cost,consumables_cost,other_cost,reserve_cost,tag_id,tag_length,tag_rules)
            SELECT c.id,CONVERT(varbinary(16),c.smr_mode),c.vat_rate,c.smr_amount,c.smr_percent,
                c.transport_amount,c.pnr_amount,c.discount_percent,
                c.pnr_cost,c.transport_cost,c.consumables_cost,c.other_cost,c.reserve_cost,t.id,DATALENGTH(t.rules),
                CASE WHEN DATALENGTH(t.rules)<=@max_tag_rule_bytes THEN CONVERT(varbinary(max),t.rules) END
            FROM dbo.contracts c
            """ + "\n" + TotalsTagJoin + "\n" + """
            WHERE c.id=@contract;
            IF @@ROWCOUNT<>1 THROW 51007, 'Position transfer financial owner missing', 1;
            IF EXISTS (SELECT 1 FROM #scoped_transfer_contract WHERE tag_length>@max_tag_rule_bytes)
              THROW 51007, 'Position transfer financial tag rules exceed the native text budget', 1;
            INSERT #scoped_transfer_system(id,smr_amount)
            SELECT TOP(@section_count+1) s.id,s.smr_amount FROM dbo.systems s WHERE s.contract_id=@contract ORDER BY s.id;
            IF @@ROWCOUNT<>@section_count THROW 51007, 'Position transfer financial sections changed', 1;
            -- Keep formulas and native manual area only for stationary rows
            -- on either side. Other included roots still use the same staged
            -- IDs/budget for contract money without staging their manual area.
            INSERT #scoped_transfer_peer(id,track_formula,formula_bytes,qty,price,purchase_price,work_price,work_sell,work_cost,area_manual_bytes)
            SELECT p.id,CASE WHEN touched.system_id IS NULL THEN 0 ELSE 1 END,
                CASE WHEN touched.system_id IS NOT NULL THEN CONVERT(varbinary(max),p.formulas) END,
                p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,
                CASE WHEN touched.system_id IS NOT NULL THEN CONVERT(varbinary(8),p.area_manual) END
            FROM #scoped_transfer_input v JOIN dbo.positions p ON p.id=v.id
            LEFT JOIN (
                SELECT old_system AS system_id FROM #scoped_transfer_input WHERE old_system<>next_system
                UNION
                SELECT next_system FROM #scoped_transfer_input WHERE old_system<>next_system
            ) touched ON touched.system_id=v.old_system
            WHERE v.old_system=v.next_system AND v.old_order=v.next_order
              AND (touched.system_id IS NOT NULL OR (p.parent_id IS NULL AND (p.out_of_kp=0 OR p.out_of_kp IS NULL)));
            -- OUTPUT captures only the exact rows physically updated, before
            -- any AFTER trigger. It is not proof of their final values.
            DECLARE @affected int=(SELECT COUNT(*) FROM #scoped_transfer_input WHERE old_system<>next_system OR old_order<>next_order);
            UPDATE p SET system_id=v.next_system,[order]=v.next_order
            OUTPUT DELETED.id,DELETED.source_row,DELETED.catalog_item_id,CONVERT(varbinary(max),DELETED.formulas),
                DELETED.qty,DELETED.price,DELETED.purchase_price,DELETED.work_price,DELETED.work_sell,DELETED.work_cost,
                CONVERT(varbinary(8),DELETED.area_manual)
                INTO #scoped_transfer_preserved(id,source_row,catalog_id,formula_bytes,qty,price,purchase_price,work_price,work_sell,work_cost,area_manual_bytes)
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
            """, conn, tx))
        {
            update.Parameters.Add("@count", SqlDbType.Int).Value = original.Rows.Count;
            update.Parameters.Add("@section_count", SqlDbType.Int).Value = original.Sections.Count;
            update.Parameters.Add("@max_tag_rule_bytes", SqlDbType.Int).Value = MaxTagRuleBytes;
            update.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Identity.ContractId;
            update.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
            update.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
            update.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            update.Parameters.Add("@op", SqlDbType.NVarChar, 32).Value = intent.OperationId.ToString("N");
            update.ExecuteNonQuery();
        }
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        // Reuse the existing final read round trip, now after the provisional
        // journal INSERT. A mismatch rolls back both DML and the receipt.
        if (!original.Advance(receipt).SameScope(SqlPositionTransferOriginal.Read(conn, tx,
            original.Identity.ContractId, terminalTransfer: true)))
            throw new DBConcurrencyException("Exact native position transfer readback failed.");
        return receipt;
    }

    // TagRules matches the key ordinally, whereas SQL lookup can be
    // case-insensitive or padding-insensitive. Preserve the native indexed key
    // equality, then reject false matches. The rule key is shared independently
    // of this contract, so hold the point read through the caller's COMMIT.
    private const string TotalsTagJoin = """
        LEFT JOIN dbo.tags t WITH (HOLDLOCK) ON t.[key]=c.form AND DATALENGTH(t.[key])=DATALENGTH(c.form)
          AND CONVERT(varbinary(64),t.[key])=CONVERT(varbinary(64),c.form) AND DATALENGTH(c.form)>0
        """;

    // Consumed only as a trusted prefix of the scoped native readback.
    internal const string TerminalStateSql = """
            DECLARE @contract bigint=@id;
            """ + SqlPositionTransferGuard.ScopedFailureSql + """
            IF EXISTS (
                SELECT 1 FROM #scoped_transfer_contract original LEFT JOIN dbo.contracts c ON c.id=original.id
            """ + "\n" + TotalsTagJoin + "\n" + """
                WHERE c.id IS NULL OR EXISTS (
                    SELECT DATALENGTH(original.mode_bytes),original.mode_bytes,original.vat_rate,original.smr_amount,
                        original.smr_percent,original.transport_amount,original.pnr_amount,original.discount_percent,
                        original.pnr_cost,original.transport_cost,original.consumables_cost,original.other_cost,original.reserve_cost,
                        original.tag_id,original.tag_length,original.tag_rules
                    EXCEPT
                    SELECT DATALENGTH(c.smr_mode),CONVERT(varbinary(16),c.smr_mode),c.vat_rate,c.smr_amount,
                        c.smr_percent,c.transport_amount,c.pnr_amount,c.discount_percent,
                        c.pnr_cost,c.transport_cost,c.consumables_cost,c.other_cost,c.reserve_cost,
                        t.id,DATALENGTH(t.rules),
                        CASE WHEN DATALENGTH(t.rules)<=@max_tag_rule_bytes THEN CONVERT(varbinary(max),t.rules) END
                )
            ) THROW 51007, 'Position transfer changed contract financial inputs', 1;
            IF EXISTS (
                SELECT 1 FROM #scoped_transfer_system original
                LEFT JOIN dbo.systems s ON s.id=original.id AND s.contract_id=@contract
                WHERE s.id IS NULL OR EXISTS (SELECT original.smr_amount EXCEPT SELECT s.smr_amount)
            ) THROW 51007, 'Position transfer changed section financial inputs', 1;
            -- EXCEPT compares NULL as a value; byte length prevents padded
            -- binary equality from hiding a change to the original payload.
            IF EXISTS (
                SELECT 1 FROM #scoped_transfer_preserved original
                LEFT JOIN dbo.positions p ON p.id=original.id
                WHERE p.id IS NULL OR EXISTS (
                    SELECT original.source_row,original.catalog_id,DATALENGTH(original.formula_bytes),original.formula_bytes,
                        original.qty,original.price,original.purchase_price,original.work_price,original.work_sell,original.work_cost,original.area_manual_bytes
                    EXCEPT
                    SELECT p.source_row,p.catalog_item_id,DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas),
                        p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,CONVERT(varbinary(8),p.area_manual)
                )
            ) THROW 51007, 'Position transfer changed preserved row data', 1;
            IF EXISTS (
                SELECT 1 FROM #scoped_transfer_peer original
                LEFT JOIN dbo.positions p ON p.id=original.id
                WHERE p.id IS NULL OR EXISTS (
                    SELECT DATALENGTH(original.formula_bytes),original.formula_bytes,
                        original.qty,original.price,original.purchase_price,original.work_price,original.work_sell,original.work_cost,original.area_manual_bytes
                    EXCEPT
                    SELECT CASE WHEN original.track_formula=1 THEN DATALENGTH(p.formulas) END,
                        CASE WHEN original.track_formula=1 THEN CONVERT(varbinary(max),p.formulas) END,
                        p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,
                        CASE WHEN original.track_formula=1 THEN CONVERT(varbinary(8),p.area_manual) END
                )
            ) THROW 51007, 'Position transfer changed preserved peer data', 1;
            DROP TABLE #scoped_transfer_contract, #scoped_transfer_system, #scoped_transfer_preserved,
                #scoped_transfer_peer, #scoped_transfer_input;
            """;

}
