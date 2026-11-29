using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// All connections and write targets are derived from the runner's nonce-owned
// database. These are SQL integration checks, not interactive WPF/network tests.
internal static class PilotConcurrencyReadCases
{
    internal static void ThreeClients(PilotRunner p)
    {
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var ids = new[]
        {
            p.FirstPosition,
            PilotRunner.Long(conn, "SELECT MIN(id) FROM dbo.positions WHERE system_id=@id", ("@id", p.LargeSystem)),
            PilotRunner.Long(conn, "SELECT MAX(id) FROM dbo.positions WHERE system_id=@id", ("@id", p.LargeSystem))
        };
        PilotRunner.Check(ids.All(id => id > 0) && ids.Distinct().Count() == 3,
            "Three distinct synthetic positions required");
        var before = ids.Select(id => Note(conn, id)).ToArray();
        var revision = p.Revision();
        var markers = Enumerable.Range(0, ids.Length)
            .Select(i => "pilot-three-client-" + p.Token + "-" + i).ToArray();
        using var ready = new CountdownEvent(ids.Length);
        using var start = new ManualResetEventSlim(false);
        var elapsed = new double[ids.Length];
        // LongRunning gives each logical client a dedicated worker so the
        // barrier itself does not depend on thread pool injection.
        var workers = ids.Select((id, i) => Task.Factory.StartNew(() =>
        {
            ready.Signal();
            start.Wait();
            var watch = Stopwatch.StartNew();
            try
            {
                return SqlServerDatabase.SaveCell(p.PilotConnection, id, "note", markers[i], revision);
            }
            finally { elapsed[i] = watch.Elapsed.TotalMilliseconds; }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        var allReady = ready.Wait(TimeSpan.FromSeconds(15));
        start.Set();
        // Drain all commands before proceeding or disposing the owned fixture.
        // Provider command/login timeout bounds the existing synchronous calls.
        Task.WaitAll(workers);
        PilotRunner.Check(allReady, "Three client workers did not reach start barrier");
        var results = workers.Select(task => task.Result).ToArray();
        var winners = Enumerable.Range(0, results.Length).Where(i => results[i].Saved).ToArray();
        PilotRunner.Check(winners.Length == 1, "Exactly one global-revision writer must commit");
        var winner = winners[0];
        var after = p.Revision();
        PilotRunner.Check(after != revision && after == results[winner].Revision,
            "Winning revision must match independent readback");
        for (var i = 0; i < ids.Length; i++)
        {
            PilotRunner.Check(Note(conn, ids[i]) == (i == winner ? markers[i] : before[i]),
                "Rejected client modified a position, or winner was not persisted");
            if (i != winner)
                PilotRunner.Check(!results[i].Saved && results[i].Revision == after,
                    "Rejected client did not receive committed revision");
            p.MetricOne("three_client_save_" + (i == winner ? "winner" : "stale"), 1,
                elapsed[i], "Client elapsed time includes login, lock wait and command work; not isolated lock duration");
        }
        // Do not automatically retry any rejected or ambiguous write.
        // A subsequent read obtains the committed state explicitly.
        using var readback = p.Conn();
        PilotRunner.Check(SqlServerDatabase.Revision(readback) == after &&
            Note(readback, ids[winner]) == markers[winner], "Fresh connection did not see winning write");
    }

    internal static void GlobalRevision(PilotRunner p)
    {
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var small = checked((int)p.SmallContract);
        var snapshot = SqlServerProcurement.ReadBuySnapshot(p.PilotConnection, small);
        PilotRunner.Check(snapshot.Rows.Count > 0, "Empty procurement fixture");
        PilotRunner.Check(SqlServerProcurement.ReadBuySnapshotIfChanged(p.PilotConnection, small,
            snapshot.Revision, snapshot.Day) is null, "Stable snapshot did not reuse revision");
        var other = PilotRunner.Long(conn,
            "SELECT MIN(id) FROM dbo.positions WHERE system_id=@id", ("@id", p.LargeSystem));
        PilotRunner.Check(other > 0 && other != p.FirstPosition, "Other-document position missing");
        var marker = "pilot-other-document-" + p.Token;
        var saved = SqlServerDatabase.SaveCell(p.PilotConnection, other, "note", marker, snapshot.Revision);
        PilotRunner.Check(saved.Saved && saved.Revision != snapshot.Revision, "Other-document write failed");
        var refreshed = SqlServerProcurement.ReadBuySnapshotIfChanged(p.PilotConnection, small,
            snapshot.Revision, snapshot.Day);
        PilotRunner.Check(refreshed is not null && refreshed.Revision == saved.Revision,
            "Global revision did not invalidate unrelated snapshot");
        PilotRunner.Check(refreshed!.Rows.Count == snapshot.Rows.Count &&
            refreshed.Rows.Select(r => (r.PositionId, r.Qty, r.Price, r.Received, r.Issued, r.Status))
                .SequenceEqual(snapshot.Rows.Select(r => (r.PositionId, r.Qty, r.Price, r.Received, r.Issued, r.Status))),
            "Unrelated document write changed procurement quantities, prices or status");
        PilotRunner.Check(Note(conn, other) == marker, "Other-document write not persisted");
    }

    internal static void CancelBlockedRevision(PilotRunner p)
    {
        const int runs = 30;
        var samples = new List<double>();
        for (var i = 0; i <= runs; i++)
            CancelBlockedRevisionOnce(p, i, samples);
        p.MetricSamples("blocked_revision_cancel", 1, samples,
            "30 verified cancellation requests through provider while SQL lock remains held; warmup, observation and recovery excluded");
    }

    private static void CancelBlockedRevisionOnce(PilotRunner p, int iteration, List<double> samples)
    {
        using var blocker = p.Conn();
        p.RequireOwned(blocker);
        var original = SqlServerDatabase.Revision(blocker);
        // Force lock-based reads even on a server with RCSI enabled. Session-only
        // setting on a separate test connection; no database isolation changes.
        // RevisionAsync does not accept a transaction; use a session setting on
        // an independent nonpooled connection instead of changing its public API.
        var connectionString = new SqlConnectionStringBuilder(p.PilotConnection) { Pooling = false }.ConnectionString;
        using var cancellable = SqlServerDatabase.Open(connectionString);
        p.RequireOwned(cancellable);
        PilotRunner.Execute(cancellable, "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ");
        using var tx = blocker.BeginTransaction(IsolationLevel.Serializable);
        using (var locked = new SqlCommand(
            "SELECT [value] FROM dbo.meta WITH (XLOCK,HOLDLOCK) WHERE [key]=N'rev'", blocker, tx))
            PilotRunner.Check(Convert.ToString(locked.ExecuteScalar()) == original, "Could not hold revision row");
        using var cancel = new CancellationTokenSource();
        var pending = SqlServerDatabase.RevisionAsync(cancellable, cancel.Token);
        bool cancelled = false;
        long? requested = null, completed = null;
        try
        {
            PilotRunner.Check(!pending.Wait(TimeSpan.FromMilliseconds(250)),
                "Revision read was not blocked by held lock");
            // Independently observe the blocked session without reading SQL text or parameters.
            // SQL Server permissions may prevent DMV visibility; report separately, never invent a wait.
            if (iteration == 0)
            using (var observer = p.Conn())
            using (var request = new SqlCommand("SELECT wait_type,wait_time,blocking_session_id FROM sys.dm_exec_requests WHERE session_id=@id", observer))
            {
                request.Parameters.Add("@id", SqlDbType.Int).Value = cancellable.ServerProcessId;
                try
                {
                    using var waiting = request.ExecuteReader();
                    if (waiting.Read() && !waiting.IsDBNull(0) && waiting.GetString(0).StartsWith("LCK_M_", StringComparison.Ordinal) &&
                        Convert.ToInt32(waiting.GetValue(2)) == blocker.ServerProcessId)
                        p.MetricOne("blocked_revision_server_wait", 1, Convert.ToInt32(waiting.GetValue(1)),
                            "Observed lock wait before cancellation; one sample, not total lock time");
                    else p.Skip("blocked-revision-dmv-visibility", "Expected lock wait not visible; cancellation still checked independently");
                }
                catch (SqlException) { p.Skip("blocked-revision-dmv-visibility", "DMV unavailable; no wait measurement claimed"); }
            }
            requested = Stopwatch.GetTimestamp();
            cancel.Cancel();
            // The command must finish while the blocking transaction still holds its lock.
            try
            {
                _ = pending.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (SqlException ex) when (cancel.IsCancellationRequested && ex.Number == 0)
            {
                // SqlClient can surface an attention/cancel as SQL error 0.
                // Timeout (-2) and other provider failures are NOT cancellation proof.
                cancelled = true;
            }
            completed = Stopwatch.GetTimestamp();
            PilotRunner.Check(cancelled, "Blocked revision read returned data instead of cancellation");
        }
        finally
        {
            cancel.Cancel();
            tx.Rollback();
            // Always drain the pending read before disposing its connection.
            try { pending.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            catch (SqlException) { }
        }
        var readbackStarted = Stopwatch.GetTimestamp();
        using var fresh = SqlServerDatabase.Open(connectionString);
        p.RequireOwned(fresh);
        var verified = SqlServerDatabase.Revision(fresh) == original;
        var readbackFinished = Stopwatch.GetTimestamp();
        PilotRunner.Check(verified,
            "Read cancellation changed revision or prevented fresh connection");
        p.RecordWriteEvidence("blocked_revision_cancel", iteration, iteration == 0 ? "WARMUP" : "OK",
            "cancelled_read", requested!.Value, completed!.Value, readbackStarted, readbackFinished,
            false, verified, "");
        if (iteration > 0) samples.Add((completed.Value - requested.Value) * 1000d / Stopwatch.Frequency);
    }

    internal static void PreCancelledReads(PilotRunner p)
    {
        using var conn = p.Conn();
        var before = SqlServerDatabase.Revision(conn);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var token = cts.Token;
        RequireCancelled(() => SqlServerDatabase.OpenAsync(p.PilotConnection, token).GetAwaiter().GetResult().Dispose());
        RequireCancelled(() => _ = SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult());
        RequireCancelled(() => _ = SqlServerStages.FullOfAsync(conn, p.SmallContract, token).GetAwaiter().GetResult());
        RequireCancelled(() => _ = SqlServerStages.ReadStageDistribution(conn, p.SmallContract, token));
        RequireCancelled(() => _ = SqlServerProcurement.ReadBuySnapshotIfChanged(p.PilotConnection,
            checked((int)p.SmallContract), "", null, token));
        PilotRunner.Check(SqlServerDatabase.Revision(conn) == before,
            "Pre-cancelled reads changed database revision");
    }

    // Real provider timeout, read-only on a separate nonce-owned connection.
    internal static void CommandTimeoutAndRecovery(PilotRunner p)
    {
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var original = SqlServerDatabase.Revision(conn);
        using var cmd = new SqlCommand("WAITFOR DELAY '00:00:05'; SELECT 1;", conn)
        {
            CommandTimeout = 1
        };
        bool timedOut = false;
        var watch = Stopwatch.StartNew();
        try { _ = cmd.ExecuteScalar(); }
        catch (SqlException ex) when (ex.Number == -2) { timedOut = true; }
        PilotRunner.Check(timedOut, "Expected provider command timeout");
        p.MetricOne("controlled_sql_command_timeout", 1, watch.Elapsed.TotalMilliseconds,
            "Read-only WAITFOR on owned fixture; provider timeout, not a physical network drop");
        using var fresh = p.Conn();
        p.RequireOwned(fresh);
        PilotRunner.Check(SqlServerDatabase.Revision(fresh) == original,
            "Command timeout changed revision or prevented fresh read");
    }

    // Private loopback endpoint, not SQL Server. Never send real credentials.
    internal static void UnavailableTransportAndRecovery(PilotRunner p)
    {
        using var originalConnection = p.Conn();
        p.RequireOwned(originalConnection);
        var original = SqlServerDatabase.Revision(originalConnection);
        ProbeTransport(p, drop: false);
        ProbeTransport(p, drop: true);
        using var fresh = p.Conn();
        p.RequireOwned(fresh);
        PilotRunner.Check(SqlServerDatabase.Revision(fresh) == original,
            "Failed transport probe changed revision or prevented fresh read");
    }

    private static void ProbeTransport(PilotRunner p, bool drop)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var stop = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var peer = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(stop.Token);
            if (drop)
                client.Client.LingerState = new LingerOption(true, 0);
            else
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        });
        var dummy = new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:127.0.0.1,{port}",
            InitialCatalog = "GmcSmetaPilot_OfflineProbe",
            UserID = "offline-probe",
            Password = "dummy-not-a-real-credential",
            Pooling = false,
            ConnectRetryCount = 0
        };
        bool failed = false;
        var watch = Stopwatch.StartNew();
        try
        {
            using var unexpected = SqlServerDatabase.OpenAsync(dummy.ConnectionString, deadline.Token)
                .GetAwaiter().GetResult();
        }
        catch (SqlException) { failed = true; }
        finally
        {
            stop.Cancel();
            // Cancel accept/delay and join the peer. No accepted connection means no proof.
            try { peer.GetAwaiter().GetResult(); }
            finally { listener.Stop(); }
        }
        PilotRunner.Check(failed, "Guarded open did not fail against the controlled loopback peer");
        p.MetricOne(drop ? "controlled_prelogin_reset" : "controlled_prelogin_timeout", 1,
            watch.Elapsed.TotalMilliseconds,
            "Private loopback pre-login fault with dummy credentials; no production connection or COMMIT");
    }

    private static void RequireCancelled(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("A pre-cancelled read did not throw cancellation");
    }

    private static string Note(SqlConnection conn, long id) =>
        PilotRunner.Text(conn, "SELECT note FROM dbo.positions WHERE id=@id", ("@id", id));
}
