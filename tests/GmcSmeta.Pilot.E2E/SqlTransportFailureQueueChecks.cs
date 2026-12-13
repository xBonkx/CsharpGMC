using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Real provider failures on a fresh nonce-owned LocalDB, through the existing FIFO.
/// KILL is restricted to the currently live, nonpooled executor connection, never a discovered session.</summary>
internal static class SqlTransportFailureQueueChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid nonce, int contract, long row)
    {
        var builder = new SqlConnectionStringBuilder(cs) { Pooling = false, ConnectRetryCount = 0 };
        if (!Regex.IsMatch(builder.DataSource, @"\A\(localdb\)\\GmcSqlConcur_[0-9a-f]{8}\z", RegexOptions.IgnoreCase) ||
            builder.InitialCatalog != "GmcSmetaPilot_SqlConcur_" + nonce.ToString("N")[..12] || !builder.IntegratedSecurity)
            throw Fail("Transport fault endpoint is not the exact owned fixture.");
        var workerCs = builder.ConnectionString;
        using var control = new SqlConnection(workerCs);
        control.Open();
        using (var proof = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", control))
        {
            proof.Parameters.AddWithValue("@token", nonce.ToString("N"));
            if (!Equals(proof.ExecuteScalar(), 1L)) throw Fail("Transport fault fixture provenance mismatch.");
        }
        long Count(string sql, long id)
        {
            using var query = new SqlCommand(sql, control);
            query.Parameters.AddWithValue("@id", id);
            return Convert.ToInt64(query.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        long Audits(long id) => Count("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id=@id AND action=N'update'", id);
        long Journal(Guid operation)
        {
            using var query = new SqlCommand("SELECT ISNULL(MAX(CONVERT(int,outcome)),0) FROM dbo.gmc_write_operations WHERE operation_id=@operation", control);
            query.Parameters.AddWithValue("@operation", operation);
            return Convert.ToInt64(query.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        var passed = new List<string>();
        foreach (var (fault, offset) in new[] { ("connection_killed", 2200), ("command_timeout", 2210) })
        {
            var originals = SqlNoteWriteBaseline.ReadOriginals(workerCs, Enumerable.Range(0, 3).Select(i => ((long)contract, row + offset + i))).ToArray();
            var adapter = new FaultAfterDml(new SqlNoteWriteAdapter(originals[1]), control, fault);
            var commands = originals.Select((original, i) => SqlWriteExecutor.Prepare(
                original.CreateIntent(Guid.NewGuid(), nonce, fault + " " + i), i == 1 ? adapter : new SqlNoteWriteAdapter(original))).ToArray();
            var auditBefore = originals.Select(o => Audits(o.PositionId)).ToArray();
            var dispatched = new List<Guid>();
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(nonce, epoch, command =>
            {
                dispatched.Add(command.Intent.OperationId);
                return Task.FromResult(SqlWriteExecutor.ExecutePrepared(workerCs, command));
            }));
            var gate = new OrderedWriteGate();
            using var hold = gate.Reserve();
            var pending = commands.Select(command => queue.EnqueueScoped(command, gate.Reserve())).ToArray();
            hold.Dispose();
            var receipts = Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
            queue.WhenIdleAsync().GetAwaiter().GetResult();
            var expected = fault == "connection_killed" ? SqlWriteExecutionState.Unconfirmed : SqlWriteExecutionState.Rejected;
            if (!adapter.Injected || adapter.ApplyCount != 1 || !receipts[0].Saved || receipts[1].Saved || receipts[2].Saved ||
                receipts[1].ScopedResult?.State != expected || receipts[1].UnknownCommit != (expected == SqlWriteExecutionState.Unconfirmed) ||
                receipts[2].ScopedResult is not null || !queue.Blocked || queue.PendingCount != 0 ||
                !dispatched.SequenceEqual(commands.Take(2).Select(c => c.Intent.OperationId)) ||
                receipts.Where((receipt, i) => !ReferenceEquals(receipt.ScopedIntent, commands[i].Intent)).Any() ||
                (fault == "command_timeout" && receipts[1].ScopedResult?.SqlErrorNumber != -2))
                throw Fail(fault + ": real provider failure lost FIFO stop/input/result evidence.");
            // Readback waits for the server rollback. The failed UPDATE and its audit must both be absent.
            for (var i = 0; i < originals.Length; i++)
            {
                var current = SqlNoteWriteBaseline.ReadOriginal(workerCs, contract, originals[i].PositionId);
                var expectedNote = i == 0 ? commands[i].Intent.Changes[0].Desired : originals[i].OriginalNote;
                if (!current.OriginalNote.Equals(expectedNote) || Audits(originals[i].PositionId) != auditBefore[i] + (i == 0 ? 1 : 0) ||
                    Journal(commands[i].Intent.OperationId) != (i == 0 ? 1 : 0))
                    throw Fail(fault + ": failed transaction left a mutation/audit/journal or sent the trailing input.");
            }
            if (expected == SqlWriteExecutionState.Unconfirmed)
            {
                try { queue.ResumeAfterReadback(); throw Fail("Readback reopened a queue with a disconnected COMMIT."); }
                catch (InvalidOperationException) { }
            }
            var uncertain = commands[1];
            if (SqlWriteExecutor.Reconcile(workerCs, uncertain.Intent).State != SqlWriteExecutionState.ConfirmedFenced ||
                SqlWriteExecutor.ExecutePrepared(workerCs, uncertain).State != SqlWriteExecutionState.ConfirmedFenced ||
                Journal(uncertain.Intent.OperationId) != 2 || adapter.ApplyCount != 1)
                throw Fail(fault + ": reconciliation/late attempt replayed the rolled-back mutation.");
            var fresh = SqlNoteWriteBaseline.ReadOriginal(workerCs, contract, originals[1].PositionId);
            var newIntent = fresh.CreateIntent(Guid.NewGuid(), nonce, "explicit new input after " + fault);
            if (SqlWriteExecutor.Execute(workerCs, newIntent, new SqlNoteWriteAdapter(fresh)).State != SqlWriteExecutionState.ConfirmedApplied ||
                Audits(fresh.PositionId) != auditBefore[1] + 1 || !SqlNoteWriteBaseline.ReadOriginal(workerCs, contract, fresh.PositionId).OriginalNote.Equals(newIntent.Changes[0].Desired))
                throw Fail(fault + ": a fresh explicit operation could not recover after the terminal fence.");
            var name = "actual_fifo_real_" + fault + "_after_dml_rolls_back_fences_and_preserves_input";
            passed.Add(name); Console.WriteLine("PASS " + name);
        }
        return passed.ToArray();
    }

    private sealed class FaultAfterDml(ISqlWriteAdapter inner, SqlConnection control, string fault) : ISqlWriteAdapter
    {
        public string Kind => inner.Kind;
        internal int ApplyCount { get; private set; }
        internal bool Injected { get; private set; }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => inner.PrepareScope(intent);
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => inner.Validate(connection, transaction, intent);
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            ApplyCount++;
            var receipt = inner.Apply(connection, transaction, intent);
            if (fault == "connection_killed")
            {
                // This exact connection is open and remains owned by the executor throughout KILL.
                // Its SPID cannot be recycled before this synchronous injection finishes.
                using var identity = new SqlCommand("SELECT CONVERT(int,@@SPID)", connection, transaction);
                var spid = (int)identity.ExecuteScalar()!;
                if (spid <= 0 || ReferenceEquals(connection, control)) throw Fail("Invalid live worker session.");
                using var kill = new SqlCommand("KILL " + spid.ToString(CultureInfo.InvariantCulture), control);
                kill.ExecuteNonQuery();
                Injected = true;
                return receipt; // The executor itself attempts COMMIT over the severed connection.
            }
            using var delay = new SqlCommand("WAITFOR DELAY '00:00:05'", connection, transaction) { CommandTimeout = 1 };
            Injected = true;
            delay.ExecuteNonQuery(); // Real SqlClient attention/timeout; executor owns rollback.
            throw Fail("Provider timeout did not occur.");
        }
    }

    private static Exception Fail(string message)
    {
        Console.Error.WriteLine("ASSERT " + message);
        return new Exception(message);
    }
}
