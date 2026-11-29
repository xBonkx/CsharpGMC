using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Fault timing on the runner-owned synthetic database only. An OK sample
// means the expected fault/reconciliation was verified, not a successful write.
internal static class PilotFaultWriteEvidence
{
    private const int Runs = 30;

    private static string FreshConnectionString(PilotRunner p) =>
        new SqlConnectionStringBuilder(p.PilotConnection) { Pooling = false }.ConnectionString;

    internal static void Rollback(PilotRunner p)
    {
        const string operation = "public_save_cell_rollback";
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var independentCs = FreshConnectionString(p);
        var oldRevision = p.Revision();
        var oldPrice = PilotRunner.Double(conn,
            "SELECT price FROM dbo.positions WHERE id=@id", ("@id", p.FirstPosition));
        var oldLines = ReadUnsignedPrices(conn, p.FirstPosition);
        PilotRunner.Check(oldLines.Length > 0, "Rollback fixture must contain unsigned act lines");
        var logs = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.change_log");
        var timings = new List<double>();
        // Create the fault once on the owned database, outside timed samples.
        PilotRunner.Execute(conn, "CREATE TRIGGER dbo.pilot_fail_log " +
            "ON dbo.change_log AFTER INSERT AS BEGIN " +
            "THROW 51031, 'Pilot fault after row and act-line updates', 1; END");
        try
        {
            for (var i = 0; i <= Runs; i++)
            {
                Measure(p, operation, i, "rolled_back", "SqlException:51031", () =>
                {
                    bool interrupted = false;
                    try
                    {
                        _ = SqlServerDatabase.SaveCell(p.PilotConnection, p.FirstPosition,
                            "price", (oldPrice + 1).ToString("R", CultureInfo.InvariantCulture), oldRevision);
                    }
                    catch (SqlException ex) when (ex.Errors.Cast<SqlError>().Any(x => x.Number == 51031))
                    { interrupted = true; }
                    PilotRunner.Check(interrupted, "Expected injected rollback error not observed");
                }, () =>
                {
                    using var fresh = SqlServerDatabase.Open(independentCs);
                    p.RequireOwned(fresh);
                    return SqlServerDatabase.Revision(fresh) == oldRevision &&
                        PilotRunner.Double(fresh, "SELECT price FROM dbo.positions WHERE id=@id",
                            ("@id", p.FirstPosition)) == oldPrice &&
                        ReadUnsignedPrices(fresh, p.FirstPosition).SequenceEqual(oldLines) &&
                        PilotRunner.Long(fresh, "SELECT COUNT_BIG(*) FROM dbo.change_log") == logs;
                }, timings);
            }
        }
        finally { PilotRunner.Execute(conn, "DROP TRIGGER IF EXISTS dbo.pilot_fail_log"); }
        p.MetricSamples(operation, 1, timings,
            "30 verified expected SQL rollback errors after warmup; independent readback excluded");
    }

    internal static void UnknownCommit(PilotRunner p)
    {
        const string operation = "public_save_cell_lost_ack_simulation";
        var independentCs = FreshConnectionString(p);
        var timings = new List<double>();
        for (var i = 0; i <= Runs; i++)
        {
            var before = p.Revision();
            var marker = "lost-ack-" + Guid.NewGuid().ToString("N");
            // Discard the real API result. This is a simulation, NOT a TCP drop
            // or actual ambiguous provider outcome. Never replay a write.
            Measure(p, operation, i, "reconciled_simulation", "", () =>
            {
                _ = SqlServerDatabase.SaveCell(p.PilotConnection, p.FirstPosition,
                    "note", marker, before);
            }, () =>
            {
                using var fresh = SqlServerDatabase.Open(independentCs);
                p.RequireOwned(fresh);
                return PilotRunner.Text(fresh, "SELECT note FROM dbo.positions WHERE id=@id",
                    ("@id", p.FirstPosition)) == marker &&
                    SqlServerDatabase.Revision(fresh) != before &&
                    PilotRunner.Long(fresh,
                        "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' " +
                        "AND entity_id=@id AND details LIKE @marker",
                        ("@id", p.FirstPosition), ("@marker", "%" + marker + "%")) == 1;
            }, timings);
            // Existing fresh-process test verifies the final unique marker.
            p.ReopenMarker = marker;
        }
        p.MetricSamples(operation, 1, timings,
            "30 lost-ack simulations after warmup; real API return, not physical network loss; readback excluded");
    }

    private static double?[] ReadUnsignedPrices(SqlConnection conn, long position)
    {
        using var cmd = new SqlCommand(
            "SELECT price FROM dbo.act_lines WHERE position_id=@id " +
            "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=0) ORDER BY id", conn);
        cmd.Parameters.AddWithValue("@id", position);
        using var reader = cmd.ExecuteReader();
        var values = new List<double?>();
        while (reader.Read())
            values.Add(reader.IsDBNull(0) ? null : Convert.ToDouble(reader.GetValue(0), CultureInfo.InvariantCulture));
        return values.ToArray();
    }

    private static void Measure(PilotRunner p, string operation, int iteration,
        string expectedPhase, string expectedError, Action action, Func<bool> readback,
        List<double> timings)
    {
        var started = Stopwatch.GetTimestamp();
        long? finished = null, readbackStarted = null, readbackFinished = null;
        bool verified = false;
        try
        {
            action();
            finished = Stopwatch.GetTimestamp();
            readbackStarted = Stopwatch.GetTimestamp();
            verified = readback();
            readbackFinished = Stopwatch.GetTimestamp();
            PilotRunner.Check(verified, "Fault recovery readback mismatch");
            p.RecordWriteEvidence(operation, iteration, iteration == 0 ? "WARMUP" : "OK",
                expectedPhase, started, finished.Value, readbackStarted, readbackFinished,
                false, verified, expectedError);
            if (iteration > 0)
                timings.Add((finished.Value - started) * 1000d / Stopwatch.Frequency);
        }
        catch (Exception ex)
        {
            var stopped = Stopwatch.GetTimestamp();
            var status = ex is OperationCanceledException ? "CANCELLED" :
                ex is TimeoutException or SqlException { Number: -2 } ? "TIMEOUT" : "FAIL";
            p.RecordWriteEvidence(operation, iteration, status,
                finished is null ? "fault_action" : "readback", started, finished ?? stopped,
                readbackStarted, readbackStarted is null ? null : readbackFinished ?? stopped,
                false, verified, ex.GetType().Name);
            throw;
        }
    }
}
