using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>End-to-end atomic paste: only synthetic GmcSmetaPilot_* data.</summary>
internal static class PilotAtomicNumericPasteCases
{
    private const int Rows = 2500;
    private const int Runs = 30;
    private const string Operation = "public_numeric_paste_2500";
    private sealed record PositionSnapshot(decimal? Price, string? Formulas, long JournalCount);
    private sealed record ActLineSnapshot(long PositionId, bool Signed, decimal? Price);

    public static void Run(PilotRunner p)
    {
        var ids = new List<long>();
        using (var conn = p.Conn())
        using (var cmd = new SqlCommand(
            "SELECT TOP (2500) id FROM dbo.positions WHERE system_id=@system " +
            "ORDER BY [order],id", conn))
        {
            cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = p.SmallSystem;
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetInt64(0));
        }
        PilotRunner.Check(ids.Count == 2500, "Synthetic batch fixture must contain 2500 positions");

        var head = p.Revision();
        var saved = MeasureAtomicPaste(p, ids, head);

        using (var conn = p.Conn())
        {
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.positions " +
                "WHERE system_id=@system AND price=777", ("@system", p.SmallSystem)) == 2500,
                "Not all 2500 prices persisted in the same COMMIT");
            PilotRunner.Check(PilotRunner.Double(conn,
                "SELECT price FROM dbo.act_lines WHERE position_id=@id " +
                "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=1)",
                ("@id", p.FirstPosition)) == 100,
                "Signed KS-2 price changed during batch");
            PilotRunner.Check(PilotRunner.Double(conn,
                "SELECT price FROM dbo.act_lines WHERE position_id=@id " +
                "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=0)",
                ("@id", p.FirstPosition)) == 777,
                "Unsigned KS-2 price was not synchronized");
        }

        var stale = SqlServerDatabase.SaveNumericPasteAtomic(
            p.PilotConnection, p.SmallContract, "price",
            [new NumericPasteEdit(ids[0], 123m)], head);
        PilotRunner.Check(!stale.Saved && p.Revision() == saved.Revision,
            "Stale revision was accepted after batch");

        var invalid = SqlServerDatabase.SaveNumericPasteAtomic(
            p.PilotConnection, p.SmallContract, "price",
            [new NumericPasteEdit(ids[0], 123m),
             new NumericPasteEdit(long.MaxValue, 123m)], saved.Revision);
        PilotRunner.Check(!invalid.Saved && p.Revision() == saved.Revision,
            "A missing row did not reject the entire batch");
        using (var conn = p.Conn())
            PilotRunner.Check(PilotRunner.Double(conn,
                "SELECT price FROM dbo.positions WHERE id=@id",
                ("@id", ids[0])) == 777,
                "Valid row was modified despite invalid batch target");

        // Same rollback guarantee for grouped cost edits, including the shared
        // single-cell writer's catalog/formula/act synchronization.
        var costBatch = SqlServerCostSummary.SaveSummaryCells(p.PilotConnection, (int)p.SmallContract,
            new[] { (ids[0], "888"), (long.MaxValue, "999") }, "price", saved.Revision);
        PilotRunner.Check(!costBatch.Saved && p.Revision() == saved.Revision,
            "Missing cost target did not reject the whole transaction");
        using (var conn = p.Conn())
            PilotRunner.Check(PilotRunner.Double(conn,
                "SELECT price FROM dbo.positions WHERE id=@id", ("@id", ids[0])) == 777,
                "Grouped cost edit partially committed");

        // Force a fault AFTER positions and unsigned act lines were updated.
        using (var conn = p.Conn())
            PilotRunner.Execute(conn,
                "CREATE TRIGGER dbo.pilot_fail_atomic_paste_log " +
                "ON dbo.change_log AFTER INSERT AS BEGIN " +
                "THROW 51042, 'synthetic atomic paste failure', 1; END");
        try
        {
            var threw = false;
            try
            {
                _ = SqlServerDatabase.SaveNumericPasteAtomic(
                    p.PilotConnection, p.SmallContract, "price",
                    [new NumericPasteEdit(ids[0], 888m),
                     new NumericPasteEdit(ids[1], 999m)], saved.Revision);
            }
            catch (SqlException) { threw = true; }
            PilotRunner.Check(threw, "Injected fault must abort atomic transaction");
        }
        finally
        {
            using var conn = p.Conn();
            PilotRunner.Execute(conn, "DROP TRIGGER IF EXISTS dbo.pilot_fail_atomic_paste_log");
        }
        using (var conn = p.Conn())
        {
            PilotRunner.Check(p.Revision() == saved.Revision,
                "Faulted transaction incorrectly bumped meta.rev");
            PilotRunner.Check(PilotRunner.Double(conn,
                "SELECT price FROM dbo.positions WHERE id=@id", ("@id", ids[0])) == 777 &&
                PilotRunner.Double(conn,
                "SELECT price FROM dbo.positions WHERE id=@id", ("@id", ids[1])) == 777,
                "Faulted transaction partially committed positions");
            PilotRunner.Check(PilotRunner.Double(conn,
                "SELECT price FROM dbo.act_lines WHERE position_id=@id " +
                "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=0)",
                ("@id", p.FirstPosition)) == 777,
                "Faulted transaction partially committed act line");
        }
    }

    // The existing scenario finishes at 777 so subsequent rollback/stale and
    // signed-line assertions retain exactly the same fixture state.
    private static NumericPasteResult MeasureAtomicPaste(PilotRunner p, List<long> ids, string initialRevision)
    {
        PilotRunner.Check(ids.Count == Rows && ids.Distinct().Count() == Rows,
            "Invalid atomic paste fixture");
        var independentCs = new SqlConnectionStringBuilder(p.PilotConnection) { Pooling = false }.ConnectionString;
        using var baseline = SqlServerDatabase.Open(independentCs);
        p.RequireOwned(baseline);
        var before = ReadPositions(baseline, p.SmallContract, p.SmallSystem);
        var beforeLines = ReadActLines(baseline, p.SmallContract, p.SmallSystem);
        PilotRunner.Check(before.Count == Rows && ids.All(before.ContainsKey) &&
            beforeLines.Values.Any(x => x.Signed) && beforeLines.Values.Any(x => !x.Signed) &&
            SqlServerDatabase.Revision(baseline) == initialRevision,
            "Incomplete or stale atomic paste fixture");
        var timings = new List<double>();
        var revision = initialRevision;
        NumericPasteResult? saved = null;
        for (var i = 0; i <= Runs; i++)
        {
            var value = i % 2 == 0 ? 777m : 778m;
            // Prepare input outside the measured API interval.
            var edits = ids.Select(id => new NumericPasteEdit(id, value)).ToArray();
            var started = Stopwatch.GetTimestamp();
            long? finished = null, readbackStarted = null, readbackFinished = null;
            bool acknowledged = false, verified = false;
            var phase = "save";
            try
            {
                saved = SqlServerDatabase.SaveNumericPasteAtomic(
                    p.PilotConnection, p.SmallContract, "price", edits, revision);
                finished = Stopwatch.GetTimestamp();
                acknowledged = saved.Saved;
                PilotRunner.Check(acknowledged && saved.Requested == Rows && saved.Changed == Rows &&
                    !string.IsNullOrWhiteSpace(saved.Revision) && saved.Revision != revision,
                    "2500-row atomic COMMIT or meta.rev failed");
                phase = "readback";
                readbackStarted = Stopwatch.GetTimestamp();
                Dictionary<long, PositionSnapshot> after;
                Dictionary<long, ActLineSnapshot> afterLines;
                using (var independent = SqlServerDatabase.Open(independentCs))
                {
                    p.RequireOwned(independent);
                    var readRevision = SqlServerDatabase.Revision(independent);
                    after = ReadPositions(independent, p.SmallContract, p.SmallSystem);
                    afterLines = ReadActLines(independent, p.SmallContract, p.SmallSystem);
                    verified = readRevision == saved.Revision &&
                        SqlServerDatabase.Revision(independent) == saved.Revision &&
                        before.Count == after.Count &&
                        before.All(pair => after.TryGetValue(pair.Key, out var current) &&
                            current.Price == value && current.JournalCount == pair.Value.JournalCount + 1 &&
                            OnlyPriceFormulaRemoved(pair.Value.Formulas, current.Formulas)) &&
                        beforeLines.Count == afterLines.Count &&
                        beforeLines.All(pair => afterLines.TryGetValue(pair.Key, out var current) &&
                            current.PositionId == pair.Value.PositionId && current.Signed == pair.Value.Signed &&
                            current.Price == (pair.Value.Signed ? pair.Value.Price : value));
                }
                readbackFinished = Stopwatch.GetTimestamp();
                PilotRunner.Check(verified, "Atomic paste exact rows, formulas, journal, signed/draft prices or revision mismatch");
                p.RecordWriteEvidence(Operation, i, i == 0 ? "WARMUP" : "OK", "complete",
                    started, finished.Value, readbackStarted, readbackFinished,
                    acknowledged, verified, "", Rows);
                before = after;
                beforeLines = afterLines;
                revision = saved.Revision;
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
                // No retry after an uncertain or rejected write.
                throw;
            }
        }
        p.MetricSamples(Operation, Rows, timings,
            "30 measured 2500-row price pastes after warmup; public API includes COMMIT acknowledgement; independent readback excluded");
        return saved!;
    }

    private static Dictionary<long, PositionSnapshot> ReadPositions(SqlConnection conn, long contract, long system)
    {
        using var cmd = new SqlCommand(
            "SELECT p.id,p.price,p.formulas,COALESCE(j.entries,0) FROM dbo.positions p " +
            "JOIN dbo.systems s ON s.id=p.system_id LEFT JOIN " +
            "(SELECT entity_id,COUNT_BIG(*) AS entries FROM dbo.change_log " +
            "WHERE entity=N'position' AND action=N'update' AND contract_id=@contract GROUP BY entity_id) j " +
            "ON j.entity_id=p.id WHERE s.contract_id=@contract AND s.id=@system", conn);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<long, PositionSnapshot>();
        while (reader.Read())
            result.Add(reader.GetInt64(0), new PositionSnapshot(
                reader.IsDBNull(1) ? null : Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3)));
        return result;
    }

    private static Dictionary<long, ActLineSnapshot> ReadActLines(SqlConnection conn, long contract, long system)
    {
        using var cmd = new SqlCommand(
            "SELECT al.id,al.position_id,a.signed,al.price FROM dbo.act_lines al " +
            "JOIN dbo.acts a ON a.id=al.act_id JOIN dbo.positions p ON p.id=al.position_id " +
            "WHERE a.contract_id=@contract AND p.system_id=@system", conn);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<long, ActLineSnapshot>();
        while (reader.Read())
            result.Add(reader.GetInt64(0), new ActLineSnapshot(reader.GetInt64(1),
                Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture),
                reader.IsDBNull(3) ? null : Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture)));
        return result;
    }

    private static bool OnlyPriceFormulaRemoved(string? before, string? after)
    {
        using var original = JsonDocument.Parse(string.IsNullOrWhiteSpace(before) ? "{}" : before);
        using var current = JsonDocument.Parse(string.IsNullOrWhiteSpace(after) ? "{}" : after);
        if (original.RootElement.ValueKind != JsonValueKind.Object ||
            current.RootElement.ValueKind != JsonValueKind.Object ||
            current.RootElement.TryGetProperty("price", out _))
            return false;
        var expected = original.RootElement.EnumerateObject().Where(p => p.Name != "price").ToArray();
        return current.RootElement.EnumerateObject().Count() == expected.Length &&
            expected.All(p => current.RootElement.TryGetProperty(p.Name, out var value) &&
                JsonElement.DeepEquals(p.Value, value));
    }
}
