using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace GmcSmeta.Core.Tests;

[Collection("S01 process-wide diagnostic guard")]
public sealed class IdentityQuantityWriteTraceTests
{
    [Fact]
    public async Task ReusedWorkerAndOverlappingEditorsWriteToTheirOwnPerformanceOperation()
    {
        // StartupTrace reads its opt-in directory once. Do not initialize/reset
        // the test host's copy or change its trace destination.
        var context = new AssemblyLoadContext("isolated-startup-trace", isCollectible: true);
        var directory = Directory.CreateTempSubdirectory("gmc-identity-trace-");
        try
        {
            var key = "GMC_SMETA_STARTUP_TRACE_DIR";
            var saved = Environment.GetEnvironmentVariable(key);
            object first, second;
            try
            {
                Environment.SetEnvironmentVariable(key, directory.FullName);
                var core = context.LoadFromAssemblyPath(typeof(StartupTrace).Assembly.Location);
                var isolated = core.GetType(typeof(StartupTrace).FullName!, throwOnError: true)!;
                var create = isolated.GetMethod("NewCorrelatedOperation", BindingFlags.Static | BindingFlags.NonPublic)!;
                first = create.Invoke(null, null)!;
                second = create.Invoke(null, null)!;
            }
            finally { Environment.SetEnvironmentVariable(key, saved); }

            var measure = first.GetType().GetMethod("Phase", BindingFlags.Instance | BindingFlags.NonPublic)!;
            IDisposable Phase(object op, string name) => (IDisposable)measure.Invoke(op, [name])!;
            using (Phase(first, "identity_qty_input"))
            {
                using (Phase(second, "identity_qty_input"))
                    await Task.Run(() => { using var worker = Phase(first, "identity_qty_execute_prepared"); });
            }
            var file = Assert.Single(directory.GetFiles("performance-*.csv"));
            var events = File.ReadAllLines(file.FullName).Skip(1).Select(line => line.Split(',')).ToArray();
            Assert.Equal(6, events.Length);
            var firstSequence = events[0][2];
            Assert.True(long.Parse(firstSequence, CultureInfo.InvariantCulture) > 0);
            var secondSequence = events[1][2];
            Assert.NotEqual(firstSequence, secondSequence);
            Assert.Equal(new[] { "identity_qty_input_begin", "identity_qty_execute_prepared_begin",
                "identity_qty_execute_prepared_end", "identity_qty_input_end" },
                events.Where(x => x[2] == firstSequence).Select(x => x[3]));
            Assert.Equal(new[] { "identity_qty_input_begin", "identity_qty_input_end" },
                events.Where(x => x[2] == secondSequence).Select(x => x[3]));
            Assert.All(events.Where(x => x[3].EndsWith("_end", StringComparison.Ordinal)),
                row => Assert.True(double.Parse(row[6], CultureInfo.InvariantCulture) >= 0));
        }
        finally
        {
            context.Unload();
            foreach (var file in directory.GetFiles("performance-*.csv")) file.Delete();
            directory.Delete();
        }
    }

    [Fact]
    public void StaleOwnersExitBeforeTicketAndOnlyTheExactPreparedCommandIsTraced()
    {
        var identity = Read("EstimateView.IdentityCells.cs").Split("private async Task SubmitIdentityInputAsync(")[1];
        Ordered(identity, "identity_qty_owner_refused_entry", "identity_qty_prepare_await", "identity_qty_prepare_worker",
            "SqlEstimateIdentityCommand.Create(", "SqlWriteExecutor.Prepare(", "if (!Current())",
            "identity_qty_owner_refused_prepared", "throw new SqlWriteDependencyException", "IdentityQuantityTraces.Add(prepared, trace)",
            "await SubmitScopedCellAsync(prepared", "IdentityQuantityTraces.Remove(tracedCommand)");
        var scoped = Read("EstimateView.ScopedDiscount.cs");
        var worker = scoped.Split("private ContractCellSaveQueue GetOrCreateScopedQueue(")[1]
            .Split("private sealed record ScopedDispatchOutcome")[0];
        Ordered(worker, "IdentityQuantityTrace(submitted)", "identity_qty_execute_prepared", "SqlWriteExecutor.ExecutePrepared(connectionString, submitted)");
        var dispatch = scoped.Split("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(")[1]
            .Split("private bool VerifyScopedFinancialReadback")[0];
        Ordered(dispatch, "IdentityQuantityTrace(prepared)", "ownerBeforeAdmission?.Invoke() == false",
            "identity_qty_owner_refused_admission", "return new(null, false,", "OwnerRefused: true",
            "!ScopedQueueIntentCurrent(", "identity_qty_owner_refused_intent", "return new(null, false,",
            "_scopedOrder.Reserve()", "identity_qty_enqueue", "queue.EnqueueScoped(prepared, reservation)",
            "identity_qty_receipt_wait", "await completion", "RequiresScopedReconciliation", "identity_qty_receipt_unknown",
            "queue.SealScopedAndDrainAsync()", "if (unknown)", "identity_qty_reconcile", "SqlWriteExecutor.ReconcileOwnedSchema32(");
        Assert.DoesNotContain("ExecutePrepared(", dispatch);
        Assert.Single(dispatch.Split("queue.EnqueueScoped(").Skip(1));
    }

    private static void Ordered(string text, params string[] pieces)
    {
        var offset = 0;
        foreach (var piece in pieces)
        {
            var found = text.IndexOf(piece, offset, StringComparison.Ordinal);
            Assert.True(found >= 0, piece);
            offset = found + piece.Length;
        }
    }

    private static string Read(string name, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.App", name)));
}
