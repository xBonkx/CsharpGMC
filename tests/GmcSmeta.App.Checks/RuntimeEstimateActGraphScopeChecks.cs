using System.Data;
using System.Diagnostics;
using System.Reflection;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native supplementary proof to the actual WPF opening acceptance. No DML.
internal static class RuntimeEstimateActGraphScopeChecks
{
    private const string Database = "GmcSmetaPilot_Test_Dot_SummarySameSrcSnapshot_20261229A";
    private static readonly Guid DatabaseGuid = Guid.Parse("5fa4bc35-ec0e-4738-b7ea-2f3315f01185");
    private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static int Run()
    {
        try
        {
            Need(Environment.MachineName == "WIN-PJILKU9M5U1" && Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY") == "YES", "Exact own isolated fixture required");
            const string wire = "Server=localhost;Initial Catalog=" + Database + ";Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=10";
            var target = new SqlRuntimeInstallTarget(wire, "WIN-PJILKU9M5U1", Database, DatabaseGuid);
            using var conn = new SqlConnection(target.ConnectionString); conn.Open();
            using var tx = conn.BeginTransaction(IsolationLevel.Snapshot); target.RequireIdentity(conn, tx);
            long Journal() { using var cmd = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;", conn, tx); return (long)cmd.ExecuteScalar(); }
            var before = Journal(); Need(before == 12, "Exact reviewed journal required");
            // The old Estimate packet had precisely the same bounded position
            // statement, but used the canonical act scope. Pin that statement
            // rather than compare unrelated position-query plans.
            var positions = (string)typeof(SqlLinkedFinancialGraph).GetField("EstimatePositionGraph",
                BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
            var baselineSql = SqlLinkedFinancialGraph.BatchSql(positions);
            List<double> baselineTimes = [], candidateTimes = [];
            var count = 0;
            foreach (long owner in new long[] {13,27,10,33,5,20066})
            {
                SqlLinkedFinancialGraph.Snapshot Graph(string sql, string label)
                {
                    var clock = Stopwatch.StartNew();
                    using var cmd = new SqlCommand(sql, conn, tx); cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value = owner;
                    using var reader = cmd.ExecuteReader();
                    var graph = SqlLinkedFinancialGraph.Read(owner,reader,null,tx) ?? throw new InvalidOperationException("Graph not complete");
                    Console.WriteLine($"ACT_SCOPE doc={owner} route={label} cells={graph.Cells.Count} ms={clock.Elapsed.TotalMilliseconds:F3}");
                    return graph;
                }
                var canonical = Graph(SqlLinkedFinancialGraph.Sql,"canonical");
                var candidate = Graph(SqlLinkedFinancialGraph.EstimateCellSql,"estimate");
                Need(SqlLinkedFinancialGraph.Same(canonical,candidate), $"Native graph differs for {owner}");
                count += candidate.Cells.Count;
                for (int repeat=0; repeat<4; repeat++)
                {
                    foreach (var old in repeat%2==0 ? new[]{true,false} : new[]{false,true})
                    {
                        var watch=Stopwatch.StartNew();
                        var compared=Graph(old?baselineSql:SqlLinkedFinancialGraph.EstimateCellSql,old?"old_estimate":"new_estimate");
                        (old?baselineTimes:candidateTimes).Add(watch.Elapsed.TotalMilliseconds);
                        Need(SqlLinkedFinancialGraph.Same(canonical,compared),$"Repeated native graph differs for {owner}");
                    }
                }
            }
            Need(Journal() == before,"Native journal changed"); tx.Rollback();
            Console.WriteLine($"PASS ACT_SCOPE six complete native graphs cells={count} paired={baselineTimes.Count} old_total_ms={baselineTimes.Sum():F3} new_total_ms={candidateTimes.Sum():F3} J={before} unchanged"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
