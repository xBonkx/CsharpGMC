using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Independent readback on the runner-owned synthetic fixture. No business
// mutation except the public transactional SetWorkPrice API.
internal static class PilotBatchWriteEvidence
{
    private const int Rows = 120;
    private const int Runs = 30;
    private const string Operation = "public_set_work_price_batch";
    private sealed record PositionSnapshot(decimal? Price, string? Formulas, long JournalCount);

    internal static void Run(PilotRunner p)
    {
        using var conn = p.Conn();
        p.RequireOwned(conn);
        // Existing fixture preparation, not a production mode change.
        PilotRunner.Execute(conn, "UPDATE dbo.contracts SET smr_mode=N'pos' WHERE id=@id",
            ("@id", p.LargeContract));
        var ids = new List<long>();
        using (var cmd = new SqlCommand(
            "SELECT TOP (120) id FROM dbo.positions WHERE system_id=@id AND parent_id IS NULL ORDER BY id", conn))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = p.LargeSystem;
            using var r = cmd.ExecuteReader();
            while (r.Read()) ids.Add(r.GetInt64(0));
        }
        PilotRunner.Check(ids.Count == Rows && ids.Distinct().Count() == Rows, "Invalid batch fixture");
        var selected = ids.ToHashSet();
        var independentCs = new SqlConnectionStringBuilder(p.PilotConnection) { Pooling = false }.ConnectionString;
        var timings = new List<double>();
        var before = Snapshot(conn, p.LargeContract);
        PilotRunner.Check(before.Count > Rows && selected.All(before.ContainsKey),
            "Need selected and unselected rows in the same contract");
        for (var i = 0; i <= Runs; i++)
        {
            var revision = p.Revision();
            PilotRunner.Check(!string.IsNullOrWhiteSpace(revision), "Missing batch revision");
            // Alternate prices and preserve the original scenario's final 48.
            var value = i % 2 == 0 ? 48m : 49m;
            var started = Stopwatch.GetTimestamp();
            long? finished = null, readbackStarted = null, readbackFinished = null;
            bool acknowledged = false, verified = false;
            var phase = "save";
            try
            {
                var result = SqlServerDatabase.SetWorkPrice(p.PilotConnection, p.LargeContract,
                    ids, value, revision);
                finished = Stopwatch.GetTimestamp();
                acknowledged = result.Updated == Rows;
                PilotRunner.Check(acknowledged && !string.IsNullOrWhiteSpace(result.Revision) &&
                    result.Revision != revision, "Batch count or revision mismatch");
                phase = "readback";
                readbackStarted = Stopwatch.GetTimestamp();
                Dictionary<long, PositionSnapshot> after;
                using (var independent = SqlServerDatabase.Open(independentCs))
                {
                    p.RequireOwned(independent);
                    after = Snapshot(independent, p.LargeContract);
                    verified = SqlServerDatabase.Revision(independent) == result.Revision &&
                        before.Count == after.Count && before.All(pair =>
                            after.TryGetValue(pair.Key, out var current) &&
                            (selected.Contains(pair.Key)
                                ? current.Price == value && current.JournalCount == pair.Value.JournalCount + 1 &&
                                  OnlyWorkPriceFormulaRemoved(pair.Value.Formulas, current.Formulas)
                                : current == pair.Value));
                }
                readbackFinished = Stopwatch.GetTimestamp();
                PilotRunner.Check(verified, "Batch readback, formula, journal or unaffected row mismatch");
                p.RecordWriteEvidence(Operation, i, i == 0 ? "WARMUP" : "OK", "complete",
                    started, finished.Value, readbackStarted, readbackFinished, acknowledged, verified, "", Rows);
                before = after;
                if (i > 0) timings.Add((finished.Value - started) * 1000d / Stopwatch.Frequency);
            }
            catch (Exception ex)
            {
                var stopped = Stopwatch.GetTimestamp();
                var status = ex is OperationCanceledException ? "CANCELLED" :
                    ex is TimeoutException or SqlException { Number: -2 } ? "TIMEOUT" : "FAIL";
                p.RecordWriteEvidence(Operation, i, status, phase, started, finished ?? stopped,
                    readbackStarted, readbackStarted is null ? null : readbackFinished ?? stopped,
                    acknowledged, verified, ex.GetType().Name, Rows);
                // Never replay a batch after a failed/ambiguous acknowledgement.
                throw;
            }
        }
        p.MetricSamples(Operation, Rows, timings,
            "30 measured 120-row transactional batches after warmup; API return includes COMMIT acknowledgement, revision lookup and independent readback excluded");
    }

    private static Dictionary<long, PositionSnapshot> Snapshot(SqlConnection conn, long contract)
    {
        using var cmd = new SqlCommand(
            "SELECT p.id,p.work_price,p.formulas,COALESCE(j.entries,0) FROM dbo.positions p " +
            "JOIN dbo.systems s ON s.id=p.system_id LEFT JOIN " +
            "(SELECT entity_id,COUNT_BIG(*) AS entries FROM dbo.change_log " +
            "WHERE entity=N'position' AND action=N'update' AND contract_id=@id GROUP BY entity_id) j " +
            "ON j.entity_id=p.id WHERE s.contract_id=@id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<long, PositionSnapshot>();
        while (reader.Read())
            result.Add(reader.GetInt64(0), new PositionSnapshot(
                reader.IsDBNull(1) ? null : Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3)));
        return result;
    }

    private static bool OnlyWorkPriceFormulaRemoved(string? before, string? after)
    {
        using var original = JsonDocument.Parse(string.IsNullOrWhiteSpace(before) ? "{}" : before);
        using var current = JsonDocument.Parse(string.IsNullOrWhiteSpace(after) ? "{}" : after);
        if (original.RootElement.ValueKind != JsonValueKind.Object ||
            current.RootElement.ValueKind != JsonValueKind.Object ||
            current.RootElement.TryGetProperty("work_price", out _))
            return false;
        // DeepEquals preserves semantic JSON values, not serializer whitespace.
        var expected = original.RootElement.EnumerateObject()
            .Where(p => p.Name != "work_price").ToArray();
        return current.RootElement.EnumerateObject().Count() == expected.Length &&
            expected.All(p => current.RootElement.TryGetProperty(p.Name, out var value) &&
                JsonElement.DeepEquals(p.Value, value));
    }
}
