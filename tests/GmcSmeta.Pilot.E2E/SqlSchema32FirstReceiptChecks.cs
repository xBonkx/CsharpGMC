using System.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerProcurement.OwnedFirstReceipt;

/// <summary>Disposable nonce-owned SQL fixture only. No restored/runtime databases.</summary>
internal static class SqlSchema32FirstReceiptChecks
{
    internal static bool Enabled =>
        Environment.GetEnvironmentVariable("GMC_S01_PROCUREMENT_FIRST_RECEIPT_FIXTURE") == "1";

    internal sealed record Seed(int Contract, long Position, long RacePosition, long DraftShipment);
    private sealed record Movement(long Id, string Kind, DateTime? Date, long QuantityBits,
        string Doc, string Note, long? Shipment);
    private sealed record Stock(Movement[] Movements, long AuditCount, long ShipmentLines);

    internal static Seed SeedBeforeGuards(SqlConnection conn, SqlTransaction tx, string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        using var sql = new SqlCommand("""
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                archived,form,works_start)
                VALUES(N'S1 first receipt object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by)
                VALUES(@obj,N'kp',N'S1 first receipt KP',N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,
                N'',N'',0,N'',N'',0,N'',0,N'');
            DECLARE @contract bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@contract,N'S1 first receipt section',0,N'',N'');
            DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                VALUES(@system,N'S1 zinc duct',10,20,0,0);
            DECLARE @position bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                VALUES(@system,N'S1 zinc pipe',15,30,0,1);
            DECLARE @race bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.procurement(position_id,source,stage) VALUES(@position,N'buy',N'plan'),(@race,N'buy',N'plan');
            INSERT dbo.shipments(object_id,number,fixed) VALUES(@obj,N'S1 draft shipment',0);
            SELECT @contract,@position,@race,CONVERT(bigint,SCOPE_IDENTITY());
            """, conn, tx);
        using var read = sql.ExecuteReader();
        Check(read.Read(), "Missing synthetic first receipt seeds.");
        var seed = new Seed(checked((int)SqlInteger.ReadInt64(read, 0)), SqlInteger.ReadInt64(read, 1),
            SqlInteger.ReadInt64(read, 2), SqlInteger.ReadInt64(read, 3));
        Check(!read.Read() && !read.NextResult(), "Ambiguous synthetic first receipt seeds.");
        return seed;
    }

    internal static string[] Run(string cs, string nonce, Seed seed)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var fixture = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using (var sql = new SqlCommand("""
            UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE enabled=0 AND kind IN (@first,@fields);
            SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1 AND kind IN (@first,@fields);
            """, fixture))
        {
            sql.Parameters.Add("@first", SqlDbType.NVarChar, 64).Value = Command.FixtureKind;
            sql.Parameters.Add("@fields", SqlDbType.NVarChar, 64).Value = SqlProcurementFieldCommand.FixtureKind;
            Check(Equals(sql.ExecuteScalar(), 2), "Missing first receipt or procurement feed fixture kind.");
        }

        const string document = "S1 receipt 01", note = "Приход 1";
        var date = new DateTime(2026, 1, 16);
        const decimal quantity = 2.25m;
        var owner = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var revision = SqlServerDatabase.Revision(fixture);
        var original = Wait(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs, nonce, seed.Contract));
        Check(original.ContractId == seed.Contract && original.WriteScope && !original.HistoryLost &&
            !original.Cursor.IsPartial, "First receipt requires the actual writable procurement view.");
        foreach (var id in new[] { seed.Position, seed.RacePosition })
        {
            Check(original.Snapshot.Rows.Single(r => r.PositionId == id) is
                { Received: 0m, Issued: 0m, Work:false, ProcurementId: > 0 } &&
                original.Originals.ContainsKey((id, SqlProcurementField.Note)),
                "First receipt fixture did not publish the exact selected procurement row.");
            var empty = ReadStock(id);
            Check(empty is { Movements.Length: 0, AuditCount: 0, ShipmentLines: 0 },
                "First receipt fixture must have completely empty stock and audit history.");
        }

        Command Prepare(long id, Guid ownerSession, decimal amount = quantity, string doc = document) =>
            Wait(SqlServerProcurement.PrepareFirstReceiptAsync(cs, nonce, original, original.Cursor,
                new SqlServerProcurement.MovementInput(id, amount), date, doc, note, ownerSession));
        SqlWriteExecutionResult Execute(Command command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        T Snapshot<T>(Func<SqlConnection, SqlTransaction, CancellationToken, T> action) =>
            Wait(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, action, default));

        Stock ReadStock(long id) => Snapshot((conn, tx, ct) =>
        {
            using var sql = new SqlCommand("""
                SELECT id,kind,[date],qty,doc,note,shipment_id FROM dbo.movements WHERE position_id=@id ORDER BY id;
                SELECT COUNT_BIG(*) FROM dbo.change_log
                    WHERE entity=N'movement' AND entity_id=@id AND contract_id=@contract;
                SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE position_id=@id;
                """, conn, tx);
            sql.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            sql.Parameters.Add("@contract", SqlDbType.BigInt).Value = seed.Contract;
            using var rows = SqlReadCancellation.ExecuteReader(sql, ct);
            var movements = new List<Movement>();
            while (rows.Read())
                movements.Add(new(SqlInteger.ReadInt64(rows, 0), rows.GetString(1), rows.IsDBNull(2) ? null : rows.GetDateTime(2),
                    BitConverter.DoubleToInt64Bits(rows.GetDouble(3)), rows.GetString(4), rows.GetString(5),
                    rows.IsDBNull(6) ? null : SqlInteger.ReadInt64(rows, 6)));
            long Count()
            {
                Check(rows.NextResult() && rows.Read(), "Missing stock evidence count.");
                var result = SqlInteger.ReadInt64(rows, 0);
                Check(!rows.Read(), "Ambiguous stock evidence count.");
                return result;
            }
            return new Stock(movements.ToArray(), Count(), Count());
        });

        var blockedByDraft = Prepare(seed.Position, owner, quantity, "draft inhibits first receipt");
        CheckShipmentFence(cs, nonce, seed, blockedByDraft);
        Check(ReadStock(seed.Position) is { AuditCount: 0, ShipmentLines: 0, Movements.Length: 0 },
            "Rollback-only shipment dependency test propagated a first receipt or left a draft line.");

        var first = Prepare(seed.Position, owner);
        var competingFirst = Prepare(seed.Position, peer, 9m, "unapplied second receipt");
        var packet = SqlWriteExecutor.Prepare(first.Intent, first);
        var dispatches = 0;
        var gate = new OrderedWriteGate();
        // SQL really commits. Simulate only the lost ACK between transport and
        // client FIFO without changing production SQL, DML, adapter or receipt.
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(owner, original.Cursor.ProtocolEpoch, prepared =>
        {
            Interlocked.Increment(ref dispatches);
            var result = SqlWriteExecutor.ExecutePrepared(cs, prepared);
            return Task.FromResult(SqlWriteReceipt.IsConfirmed(owner, first.Intent, result)
                ? new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed, errorType: "LostFirstReceiptAck")
                : result);
        }));
        var lost = Wait(queue.EnqueueScoped(packet, gate.Reserve()));
        Check(!lost.Saved && lost.UnknownCommit && queue.Blocked && dispatches == 1,
            "The indeterminate first receipt was not retained by the real client FIFO.");
        var blockedReplay = Wait(queue.EnqueueScoped(packet, gate.Reserve()));
        Check(!blockedReplay.Saved && dispatches == 1, "The stopped FIFO resent the first receipt before reconciliation.");
        Wait(queue.SealScopedAndDrainAsync());
        var reconciled = SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, first.Intent);
        Check(SqlWriteReceipt.IsConfirmed(owner, first.Intent, reconciled) && reconciled.AlreadyRecorded,
            "Lost first receipt was not located under its exact operation identity.");
        var proof = Wait(first.ConfirmAsync(cs, reconciled, original.Cursor));
        var stored = ReadStock(seed.Position);
        var native = stored.Movements.Single();
        Check(proof.MatchesCurrent && proof.MovementId == native.Id && native is
            { Kind: "in", Doc: document, Note: note, Shipment: null } && native.Date == date &&
            native.QuantityBits == BitConverter.DoubleToInt64Bits((double)quantity) &&
            stored is { AuditCount: 1, ShipmentLines: 0 },
            "Receipt did not confirm the one exact native movement and audit.");
        var reopened = Wait(SqlServerProcurement.ReadOwnedFirstReceiptAsync(cs, nonce, seed.Contract,
            first, reconciled, displayed: original.Cursor, historyBasis: proof.Cursor));
        Check(first.MatchesReadback(reopened, owner, reconciled) &&
            reopened.Snapshot.Rows.Single(r => r.PositionId == seed.Position).Received == quantity,
            "The normal procurement readback did not publish the reconciled quantity.");

        var replay = Execute(first);
        Check(SqlWriteReceipt.IsConfirmed(owner, first.Intent, replay) && replay.AlreadyRecorded &&
            Wait(first.ConfirmAsync(cs, replay, proof.Cursor)).MovementId == native.Id &&
            ReadStock(seed.Position) is { AuditCount: 1, Movements.Length: 1 },
            "Retry duplicated or re-identified a committed first receipt.");
        Check(SqlWriteReceipt.IsConfirmedNonApplication(peer, competingFirst.Intent, Execute(competingFirst), journalOnly:false) &&
            ReadStock(seed.Position) is { AuditCount: 1, Movements.Length: 1 },
            "A distinct operation based on the same initial stock appended a second receipt.");

        var foreignRefused = false;
        try { _ = first.CreateInverse(peer, reconciled, proof, Guid.NewGuid()); }
        catch (InvalidOperationException) { foreignRefused = true; }
        Check(foreignRefused, "A foreign session obtained an inverse for the receipt.");

        CheckShipmentFence(cs, nonce, seed, first.CreateInverse(owner, reconciled, proof, Guid.NewGuid()));
        var survivor = ReadStock(seed.Position);
        Check(survivor is { AuditCount: 1, ShipmentLines: 0 } && survivor.Movements.SequenceEqual(stored.Movements),
            "Rollback-only shipment dependency test removed the original receipt or leaked its draft.");
        var undo = first.CreateInverse(owner, reconciled, proof, Guid.NewGuid());
        var undone = Execute(undo);
        var undoProof = Wait(undo.ConfirmAsync(cs, undone, proof.Cursor));
        Check(SqlWriteReceipt.IsConfirmed(owner, undo.Intent, undone) && undoProof.MatchesCurrent &&
            ReadStock(seed.Position) is { Movements.Length: 0, ShipmentLines: 0 },
            "Own Undo did not restore exact absence on stock with no shipment dependencies.");

        var afterUndo = Wait(SqlServerProcurement.ReadOwnedFirstReceiptAsync(cs, nonce, seed.Contract,
            undo, undone, displayed: reopened.Cursor, historyBasis: undoProof.Cursor));
        Check(undo.MatchesReadback(afterUndo, owner, undone) &&
            afterUndo.Snapshot.Rows.Single(r => r.PositionId == seed.Position).Received == 0m &&
            !Wait(first.ConfirmAsync(cs, reconciled, afterUndo.Cursor)).MatchesCurrent,
            "An old receipt was allowed to resurrect the already undone display.");

        var raceA = Prepare(seed.RacePosition, owner, 3m, "race A");
        var raceB = Prepare(seed.RacePosition, peer, 4m, "race B");
        using var barrier = new Barrier(2);
        Task<SqlWriteExecutionResult> RunPeer(Command command) => Task.Run(() =>
        {
            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Both synthetic receipt clients must start together.");
            return Execute(command);
        });
        var race = Wait(Task.WhenAll(RunPeer(raceA), RunPeer(raceB)));
        var aWon = SqlWriteReceipt.IsConfirmed(owner, raceA.Intent, race[0]);
        var bWon = SqlWriteReceipt.IsConfirmed(peer, raceB.Intent, race[1]);
        var winner = aWon ? raceA : raceB;
        var loser = aWon ? raceB : raceA;
        Check(aWon != bWon && SqlWriteReceipt.IsConfirmedNonApplication(loser.Intent.ClientSessionId,
            loser.Intent, race[aWon ? 1 : 0], journalOnly:false), "Concurrent first receipts did not settle to exactly one winner.");
        var wonProof = Wait(winner.ConfirmAsync(cs, race[aWon ? 0 : 1], undoProof.Cursor));
        var wonStock = ReadStock(seed.RacePosition);
        Check(wonProof.MatchesCurrent && wonStock is { AuditCount: 1, ShipmentLines: 0 } &&
            wonStock.Movements is [var won] && won.Id == wonProof.MovementId &&
            won.Doc == (aWon ? "race A" : "race B") && SqlServerDatabase.Revision(fixture) == revision,
            "Concurrent first receipt got the wrong native identity, audit or advanced global meta.rev.");
        return [
            "s1_schema32_first_receipt_exact_native_stock_and_audit",
            "s1_schema32_first_receipt_lost_ack_journal_and_no_duplicate",
            "s1_schema32_first_receipt_concurrent_first_writer_wins",
            "s1_schema32_first_receipt_and_own_undo_reject_changed_shipment_boundary"
        ];
    }

    private static void CheckShipmentFence(string cs, string nonce, Seed seed, Command command)
    {
        // Rollback-only fixture fault under the actual write transaction and
        // admission. The shipment line is added after command preparation; no
        // server guards are disabled or terminal receipts fabricated.
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Check(SqlWritePreparation.Read(conn, tx, prepared.ExecutionScope, prepared.Intent,
            admitMissing:true, schema32FixtureNonce:nonce).State == SqlWriteJournalState.NotRecorded,
            "Missing admitted first receipt intent for shipment boundary test.");
        using var insert = new SqlCommand("""
            INSERT dbo.shipment_lines(shipment_id,position_id,qty) VALUES(@shipment,@position,1);
            """, conn, tx);
        insert.Parameters.Add("@shipment", SqlDbType.BigInt).Value = seed.DraftShipment;
        insert.Parameters.Add("@position", SqlDbType.BigInt).Value = seed.Position;
        insert.ExecuteNonQuery();
        try
        {
            command.Validate(conn, tx, command.Intent);
            _ = command.ApplyAndRecord(conn, tx, command.Intent);
            throw new InvalidOperationException("Receipt action accepted a newly reserved draft shipment line.");
        }
        catch (SqlWriteDependencyException ex) when (ex.Message.Contains("ведомост", StringComparison.OrdinalIgnoreCase)) { }
        finally { tx.Rollback(); }
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, command.Intent).State == SqlWriteExecutionState.ConfirmedFenced,
            "A refused shipment-dependency action left a durable success receipt.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static T Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
    private static void Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
}
