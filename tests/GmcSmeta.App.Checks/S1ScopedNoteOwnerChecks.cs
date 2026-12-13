using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

/// <summary>Explicit isolated WPF check, not the regular EstimateView.
/// Existing protocol fixture must already be installed by the owned runner.</summary>
internal static class S1ScopedNoteOwnerChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_S1_WPF_OWNED") != "1")
            throw new InvalidOperationException("Explicit owned WPF fixture opt-in required.");
        string Env(string key) => Environment.GetEnvironmentVariable("GMC_S1_WPF_" + key)
            ?? throw new InvalidOperationException("Missing owned fixture argument.");
        var schema = Environment.GetEnvironmentVariable("GMC_S1_WPF_SCHEMA") ?? "28";
        if (schema is not ("28" or "32")) throw new InvalidOperationException("Unknown owned WPF schema route.");
        var cs = Env("CS");
        var nonce = Env("NONCE");
        var document = long.Parse(Env("DOCUMENT"), System.Globalization.CultureInfo.InvariantCulture);
        var ids = Env("ROWS").Split(',').Select(s => long.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (ids.Length != 2 || ids.Distinct().Count() != 2) throw new InvalidOperationException("Two distinct fixture rows required.");

        T Await<T>(Task<T> task, string label)
        {
            Program.PumpUntil(() => task.IsCompleted, label);
            return task.GetAwaiter().GetResult();
        }
        void Wait(Task task, string label)
        {
            Program.PumpUntil(() => task.IsCompleted, label);
            task.GetAwaiter().GetResult();
        }
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        static void Click(Button button)
        {
            Check(button.IsEnabled, "Expected an enabled editor action.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        SqlScopedNoteOwner.SaveOutcome Receipt(S1ScopedNoteEditor editor, string label)
        {
            var task = editor.LastSave ?? throw new InvalidOperationException("Editor did not submit.");
            var result = Await(task, label);
            Program.PumpUntil(() => !editor.IsSaving, label + " UI settlement");
            return result;
        }

        // Two independent owner sessions with coherent initial projections.
        Task<SqlScopedNoteOwner> Open() => schema == "32"
            ? SqlScopedNoteOwner.OpenOwnedSchema32Async(cs, nonce, document, ids, new())
            : SqlScopedNoteOwner.OpenOwnedAsync(cs, nonce, document, ids, new());
        var left = Await(Open(), "left bootstrap");
        var right = Await(Open(), "right bootstrap");
        var leftEditors = left.DisplayedOriginals().ToDictionary(o => o.PositionId, o => new S1ScopedNoteEditor(left, o));
        var rightEditors = right.DisplayedOriginals().ToDictionary(o => o.PositionId, o => new S1ScopedNoteEditor(right, o));
        var panel = new StackPanel();
        foreach (var editor in leftEditors.Values.Concat(rightEditors.Values)) panel.Children.Add(editor);
        var host = new Window { Content = panel, Width = 500, Height = 480, ShowActivated = false, ShowInTaskbar = false };
        host.Show();
        try
        {
            var a = leftEditors[ids[0]];
            var b = rightEditors[ids[1]];
            var initial = a.Input.Text;
            var suffix = Guid.NewGuid().ToString("N");
            Click(a.EditButton);
            Click(b.EditButton);
            a.Input.Text = "left " + suffix;
            b.Input.Text = "right " + suffix;
            Click(a.SaveButton);
            Click(b.SaveButton);
            var first = Receipt(a, "left own receipt");
            var second = Receipt(b, "right independent receipt");
            Check(first.Published && second.Published && first.HasExactInverse && second.HasExactInverse,
                "Independent WPF notes failed or exact local inverse missing.");
            Check(a.Input.Text == "left " + suffix && b.Input.Text == "right " + suffix, "Own ACK publication mismatch.");
            Check(!right.CanApplyInverse(first), "Foreign owner accepted another session's history.");
            Click(a.HistoryButton);
            var undo = Receipt(a, "left own undo");
            Check(undo.Published && undo.HasExactInverse && a.Input.Text == initial &&
                b.Input.Text == "right " + suffix && !left.CanApplyInverse(first),
                "Own undo lost independent input or left consumed history reusable.");
            Click(a.HistoryButton);
            var redo = Receipt(a, "left own redo");
            Check(redo.Published && redo.HasExactInverse && a.Input.Text == "left " + suffix &&
                b.Input.Text == "right " + suffix && !left.CanApplyInverse(undo),
                "Own redo did not restore exact confirmed note.");

            var leftState = Await(left.RefreshAsync(notes =>
            {
                foreach (var note in notes) leftEditors[note.PositionId].PublishObserved(note);
            }), "left targeted catch-up");
            var rightState = Await(right.RefreshAsync(notes =>
            {
                foreach (var note in notes) rightEditors[note.PositionId].PublishObserved(note);
            }), "right targeted catch-up");
            Check(leftState == SqlNoteFeedRefreshState.Ready && rightState == SqlNoteFeedRefreshState.Ready &&
                leftEditors[ids[1]].Input.Text == "right " + suffix && rightEditors[ids[0]].Input.Text == "left " + suffix,
                "Independent editors did not converge to committed notes.");

            // Freeze an editor original before a peer changes this same field.
            var peer = rightEditors[ids[0]];
            Click(a.EditButton);
            a.Input.Text = "  retained raw " + suffix + "  ";
            Click(peer.EditButton);
            peer.Input.Text = "peer wins " + suffix;
            Click(peer.SaveButton);
            Check(Receipt(peer, "peer receipt").Published, "Peer note was not confirmed.");
            var blocked = Await(left.RefreshAsync(notes =>
            {
                foreach (var note in notes) leftEditors[note.PositionId].PublishObserved(note);
            }), "pending editor refresh");
            Check(blocked == SqlNoteFeedRefreshState.DeferredPendingInput && a.Input.Text == "  retained raw " + suffix + "  ",
                "Background read replaced pending editor text.");

            Click(a.SaveButton);
            var conflict = Receipt(a, "same-field conflict");
            var recovery = left.Recovery().Single();
            Check(!conflict.Published && !conflict.UnknownCommit && left.RequiresNewBootstrap &&
                recovery.Input.Input == "  retained raw " + suffix + "  " &&
                recovery.Intent.OperationId == conflict.Intent.OperationId &&
                a.Input.Text == recovery.Input.Input, "Conflict lost original text or exact identity.");
            // A fresh admitted owner verifies authoritative SQL on either
            // route, with no ordinary schema28 read fallback on schema32.
            var verification = Await(Open(), "verify peer SQL value");
            Check(Equals(verification.DisplayedOriginals().Single(o=>o.PositionId==ids[0]).OriginalNote.Value,
                "peer wins " + suffix), "Conflicted note overwrote peer SQL value.");
            Wait(verification.StopAsync(), "verification drain");

            Wait(left.StopAsync(), "left drain");
            Wait(right.StopAsync(), "right drain");
            Check(left.HasUnresolvedInput && left.Recovery().Single().Input.Input == recovery.Input.Input &&
                !left.CanEdit(ids[0]) && !right.CanEdit(ids[1]), "Detach discarded recovery or reopened closed owner.");
            Console.WriteLine(schema == "32"
                ? "PASS s1_schema32_wpf_note_owner_independent_conflict_pending_readback_and_detach"
                : "PASS s1_wpf_note_owner_independent_conflict_pending_readback_and_detach");
        }
        finally { host.Close(); }
    }
}
