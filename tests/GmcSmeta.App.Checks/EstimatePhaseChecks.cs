using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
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
        ((HashSet<string>)h.Get("_scopedFeedKinds")!).Add(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind);
        var label = (TextBlock)h.Page.FindName("PhaseButtonText");
        var button = (Button)h.Page.FindName("PhaseButton");
        // The preview owns the local value. The routed command also requires a real MainWindow.
        bool PhaseReady() => button.ReadLocalValue(Button.IsEnabledProperty) is true;
        var export = (Button)h.Page.FindName("ExportButton");
        export.ApplyTemplate();
        var chrome = (Border)export.Template.FindName("PrimaryChrome", export);
        void CheckExport()
        {
            // This isolated host has no MainWindow. Requery must keep export blocked and blue.
            if (export.Command is not System.Windows.Input.RoutedCommand command ||
                command.CanExecute(export.CommandParameter, export) || export.IsEnabled ||
                chrome.Background != export.Background)
                throw new Exception("Unavailable KP export must keep its primary background during a phase change.");
        }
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
            CheckExport();
            if (task.IsCompleted || !label.Text.StartsWith(number + " · ") || PhaseReady() || button.IsEnabled ||
                !ReferenceEquals(h.Get("_estimate"), owner)) throw new Exception("Late or destructive preview");
            refresh.Invoke(h.Page, null);
            if (!label.Text.StartsWith(number + " · ")) throw new Exception("Refresh erased preview");
            gate.SetException(new InvalidOperationException("fixture refusal"));
            ScopedEnterHarness.Wait(() => task.IsCompleted, "phase rollback");
            if (task.Exception?.InnerException?.Message != "fixture refusal" || label.Text != prior || !PhaseReady())
                throw new Exception("Rejected phase retained");
            CheckExport();
            Func<Task> confirm = () => { h.Set("_estimate", owner with { KpPhase = phase }); return Task.CompletedTask; };
            var accepted = (Task)preview.Invoke(h.Page, [owner, phase, confirm])!;
            if (!accepted.IsCompletedSuccessfully || !label.Text.StartsWith(number + " · ") || !PhaseReady())
                throw new Exception("Confirmed phase lost");
            CheckExport();
        }
        Console.WriteLine("PASS 2501 rows, phase 1-5 and clear, held write, refresh, rejection and confirmation");
        CheckNamePreview(h, doc);
    }

    // The WPF title and tooltip are the real controls; only the backend continuation
    // is held. Assert before that continuation starts, not after a fake committed model.
    private static void CheckNamePreview(ScopedEnterHarness h, EstimateDocument document)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var preview = typeof(EstimateView).GetMethod("PreviewKpNameAsync", flags)!;
        var publish = typeof(EstimateView).GetMethod("PublishDocumentTitle", flags)!;
        var title = (TextBlock)h.Page.FindName("TitleText");
        var metadata = (DocRow)h.Get("_doc")!;
        string Caption(string name) => AgreementPresentation.FormatDocumentTitle("КП", "42", "26.12.2026", name);
        var original = metadata with { Number = "42", Date = "26.12.2026", Name = "До правки", Title = Caption("До правки") };
        var owner = document with { Title = original.Title };
        void Paint(EstimateDocument snapshot, DocRow doc) => publish.Invoke(h.Page,
            [snapshot, doc, null, EstimateVisualPolicy.HeaderText(snapshot.Title, snapshot.AnnexDisplayTitle,
                snapshot.ObjectName, snapshot.KindTitle, snapshot.Company)]);
        void Adopt(EstimateDocument snapshot, DocRow doc)
        {
            h.Set("_estimate", snapshot); h.Set("_doc", doc);
            Paint(snapshot, doc);
        }
        Adopt(owner, original);
        var suffix = ((string)title.ToolTip)[original.Title.Length..];
        void Exact(string caption, EstimateDocument snap, DocRow doc)
        {
            if (title.Text != caption || !Equals(title.ToolTip, caption + suffix) ||
                !ReferenceEquals(h.Get("_estimate"), snap) || !ReferenceEquals(h.Get("_doc"), doc))
                throw new Exception("Title or tooltip changed late, stale, or mutated the authoritative owner");
        }
        Task Start(EstimateDocument snap, DocRow doc, string next,
            TaskCompletionSource gate, Action<Action<PendingCellOutcome>> observe)
        {
            Task Hold(Action<PendingCellOutcome> settle)
            {
                Exact(Caption(next), snap, doc);
                observe(settle);
                return gate.Task;
            }
            var task = (Task)preview.Invoke(h.Page, [snap, doc, next, (Func<Action<PendingCellOutcome>, Task>)Hold])!;
            if (task.IsCompleted) throw new Exception("Title preview did not await held backend");
            Exact(Caption(next), snap, doc);
            Paint(snap, doc);
            Exact(Caption(next), snap, doc);
            return task;
        }
        // Synchronous optimistic paint precedes backend admission; a refusal/unknown
        // must retire only that paint before drain while preserving the original model.
        foreach (var outcome in new[]{PendingCellOutcome.Rejected, PendingCellOutcome.Uncertain})
        {
            Action<PendingCellOutcome>? settle = null;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var task = Start(owner, original, "Черновик", gate, callback => settle = callback);
            settle!(outcome);
            if (task.IsCompleted) throw new Exception("Backend hold ended before the refusal paint");
            Exact(original.Title, owner, original);
            var peer = original with { Name = "Правка другого сотрудника", Title = Caption("Правка другого сотрудника") };
            var fresh = owner with { Title = peer.Title };
            Adopt(fresh, peer);
            gate.SetResult();
            ScopedEnterHarness.Wait(() => task.IsCompletedSuccessfully, "title refusal settles");
            Exact(peer.Title, fresh, peer); // late settlement cannot restore a retired old owner
            Adopt(owner, original);
        }
        // A failure in preparation (no FIFO ticket) also removes the forecast.
        var prepare = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = Start(owner, original, "Черновик", prepare, _ => { });
        prepare.SetException(new InvalidOperationException("fixture preparation refused"));
        ScopedEnterHarness.Wait(() => failed.IsCompleted, "title preparation rollback");
        if (failed.Exception?.InnerException?.Message != "fixture preparation refused") throw new Exception("Expected preparation refusal");
        Exact(original.Title, owner, original);
        // A confirmed receipt retains the accepted title until current native publication.
        Action<PendingCellOutcome>? confirmed = null;
        var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Start(owner, original, "После правки", commit, callback => confirmed = callback);
        confirmed!(PendingCellOutcome.Confirmed);
        Exact(Caption("После правки"), owner, original);
        var next = original with { Name = "После правки", Title = Caption("После правки") };
        var readback = owner with { Title = next.Title };
        Adopt(readback, next);
        commit.SetResult();
        ScopedEnterHarness.Wait(() => pending.IsCompletedSuccessfully, "title authoritative readback");
        Exact(next.Title, readback, next);
        // Signed and linked documents cannot enter this ordinary display helper.
        foreach (var denied in new[]{original with { Locked = true }, original with { LegalIdentity = new(7, true, "", "", null, "") }})
        {
            Adopt(owner, denied);
            bool called = false;
            try
            {
                preview.Invoke(h.Page, [owner, denied, "Не менять", (Func<Action<PendingCellOutcome>,Task>)(_ => { called = true; return Task.CompletedTask; })]);
                throw new Exception("Nonordinary title preview admitted");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is SqlWriteDependencyException) { }
            if (called) throw new Exception("Denied title reached backend");
            Exact(original.Title, owner, denied);
        }
        Console.WriteLine("PASS KP header title and tooltip: before ACK, same owner, held SQL continuation, prepare/refusal/unknown rollback, current native confirmation, signed/linked refusal");
    }
}
