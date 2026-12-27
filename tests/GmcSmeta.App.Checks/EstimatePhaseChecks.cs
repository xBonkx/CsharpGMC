using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class EstimatePhaseChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1")
            throw new InvalidOperationException("Separate desktop required");
        var rows = Enumerable.Range(1, 2501).Select(id => new EstimateRow(RowKind.Position, 1, id, id,
            false, id.ToString(), "Узел " + id, "шт", 2, 10, 20, 5, false, "") { SystemId = 7 }).ToArray();
        var doc = new EstimateDocument(41, "КП", "КП", "", "", "", 0, false, false, "", 1,
            rows.Length, rows, rows, new(41, "kp", "", 0, 50020, 0, 50020, 50020, 0, rows.Length));
        using var h = new ScopedEnterHarness(doc);
        var label = (TextBlock)h.Page.FindName("PhaseButtonText");
        var button = (Button)h.Page.FindName("PhaseButton");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var preview = typeof(EstimateView).GetMethod("PreviewKpPhaseAsync", flags)!;
        var refresh = typeof(EstimateView).GetMethod("UpdatePhaseButton", flags)!;
        foreach (var (phase, number) in new[] { ("volumes","1"), ("prices","2"), ("review","3"),
            ("ready","4"), ("sent","5"), ("","?") })
        {
            var owner = doc with { KpPhase = phase == "" ? "sent" : "" };
            h.Set("_estimate", owner);
            refresh.Invoke(h.Page, null);
            var prior = label.Text;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<Task> hold = () => gate.Task;
            var task = (Task)preview.Invoke(h.Page, [owner, phase, hold])!;
            if (task.IsCompleted || !label.Text.StartsWith(number + " · ") || button.IsEnabled ||
                !ReferenceEquals(h.Get("_estimate"), owner)) throw new Exception("Late or destructive preview");
            refresh.Invoke(h.Page, null);
            if (!label.Text.StartsWith(number + " · ")) throw new Exception("Refresh erased preview");
            gate.SetException(new InvalidOperationException("fixture refusal"));
            ScopedEnterHarness.Wait(() => task.IsCompleted, "phase rollback");
            if (task.Exception?.InnerException?.Message != "fixture refusal" || label.Text != prior || !button.IsEnabled)
                throw new Exception("Rejected phase retained");
            Func<Task> confirm = () => { h.Set("_estimate", owner with { KpPhase = phase }); return Task.CompletedTask; };
            var accepted = (Task)preview.Invoke(h.Page, [owner, phase, confirm])!;
            if (!accepted.IsCompletedSuccessfully || !label.Text.StartsWith(number + " · ") || !button.IsEnabled)
                throw new Exception("Confirmed phase lost");
        }
        Console.WriteLine("PASS 2501 rows, phase 1-5 and clear, held write, refresh, rejection and confirmation");
    }
}
