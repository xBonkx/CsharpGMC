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
            ? SqlScopedNoteOwner.OpenOwnedSchema32CellsAsync(cs, nonce, document, ids, SqlPositionFeedFields.All, new())
            : SqlScopedNoteOwner.OpenOwnedAsync(cs, nonce, document, ids, new());
        var left = Await(Open(), "left bootstrap");
        var right = Await(Open(), "right bootstrap");
        var leftEditors = left.DisplayedOriginals().ToDictionary(o => o.PositionId, o => new S1ScopedNoteEditor(left, o));
        var rightEditors = right.DisplayedOriginals().ToDictionary(o => o.PositionId, o => new S1ScopedNoteEditor(right, o));
        var leftNumbers = left.DisplayedNumericCells().ToDictionary(o => (o.PositionId,o.Field), o => new S1ScopedNoteEditor(left,o));
        var rightNumbers = right.DisplayedNumericCells().ToDictionary(o => (o.PositionId,o.Field), o => new S1ScopedNoteEditor(right,o));
        Task<SqlNoteFeedRefreshState?> Refresh(SqlScopedNoteOwner owner,
            Dictionary<long,S1ScopedNoteEditor> notes, Dictionary<(long,SqlPositionNumericField),S1ScopedNoteEditor> numbers) =>
            owner.RefreshCellsAsync(rows => { foreach (var note in rows) notes[note.PositionId].PublishObserved(note); },
                rows => { foreach (var number in rows) numbers[(number.PositionId,number.Field)].PublishObserved(number); });
        var panel = new StackPanel();
        foreach (var editor in leftEditors.Values.Concat(rightEditors.Values).Concat(leftNumbers.Values).Concat(rightNumbers.Values))
            panel.Children.Add(editor);
        var host = new Window { Content = new ScrollViewer { Content = panel }, Width = 500, Height = 480, ShowActivated = false, ShowInTaskbar = false };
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

            var leftState = Await(Refresh(left,leftEditors,leftNumbers), "left targeted catch-up");
            var rightState = Await(Refresh(right,rightEditors,rightNumbers), "right targeted catch-up");
            Check(leftState == SqlNoteFeedRefreshState.Ready && rightState == SqlNoteFeedRefreshState.Ready &&
                leftEditors[ids[1]].Input.Text == "right " + suffix && rightEditors[ids[0]].Input.Text == "left " + suffix,
                "Independent editors did not converge to committed notes.");

            if (schema == "32")
            {
                Check(leftNumbers.Count == 12 && rightNumbers.Count == 12, "All six fields per row required.");
                var qty = leftNumbers[(ids[0],SqlPositionNumericField.Quantity)];
                var price = rightNumbers[(ids[0],SqlPositionNumericField.SalePrice)];
                var initialQty = qty.Input.Text;
                Click(qty.EditButton);
                Click(price.EditButton);
                qty.Input.Text = "4*5";
                price.Input.Text = "6*7";
                Click(qty.SaveButton);
                Click(price.SaveButton);
                var ownQty = Receipt(qty,"own quantity formula");
                Check(ownQty.Published && ownQty.HasExactInverse && Receipt(price,"peer price formula").Published,
                    "Independent same-row numeric writes failed.");
                Check(Await(Refresh(left,leftEditors,leftNumbers),"same row numeric catch-up") == SqlNoteFeedRefreshState.Ready &&
                    leftNumbers[(ids[0],SqlPositionNumericField.SalePrice)].Input.Text == "6*7" &&
                    left.CanApplyInverse(ownQty), "Foreign formula invalidated own independent inverse.");
                Click(qty.HistoryButton);
                var numericUndo = Receipt(qty,"quantity undo");
                Check(numericUndo.Published && qty.Input.Text == initialQty &&
                    leftNumbers[(ids[0],SqlPositionNumericField.SalePrice)].Input.Text == "6*7",
                    "Numeric undo lost foreign formula.");
                Click(qty.HistoryButton);
                Check(Receipt(qty,"quantity redo").Published && qty.Input.Text == "4*5","Numeric redo lost exact formula.");
                Click(qty.EditButton);
                qty.Input.Text = "7*8";
                Click(qty.SaveButton);
                Check(Receipt(qty,"next own quantity from logical ACK").Published && qty.Input.Text == "7*8",
                    "Second numeric edit required stale map rebase.");
                // A direct planning scalar shares the same owner and FIFO.
                var work = leftNumbers[(ids[0],SqlPositionNumericField.WorkCost)];
                Click(work.EditButton);
                work.Input.Text = "25.5";
                Click(work.SaveButton);
                Check(Receipt(work,"planning scalar").Published,"Planning scalar failed.");
                Check(Await(Refresh(right,rightEditors,rightNumbers),"numeric peer convergence") == SqlNoteFeedRefreshState.Ready &&
                    rightNumbers[(ids[0],SqlPositionNumericField.Quantity)].Input.Text == "7*8" &&
                    rightNumbers[(ids[0],SqlPositionNumericField.WorkCost)].Input.Text == "25.5" &&
                    rightEditors[ids[0]].Input.Text == "left " + suffix,"Mixed owner convergence failed.");
                Console.WriteLine("PASS s1_schema32_wpf_numeric_same_row_formulas_history_and_planning");
            }

            // Freeze an editor original before a peer changes this same field.
            var peer = rightEditors[ids[0]];
            Click(a.EditButton);
            a.Input.Text = "  retained raw " + suffix + "  ";
            Click(peer.EditButton);
            peer.Input.Text = "peer wins " + suffix;
            Click(peer.SaveButton);
            Check(Receipt(peer, "peer receipt").Published, "Peer note was not confirmed.");
            var blocked = Await(Refresh(left,leftEditors,leftNumbers), "pending editor refresh");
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
            if (schema == "32")
            {
                // A second independent owner edits the price while the right
                // editor has unsaved formula text. Keep it through conflict.
                var active = rightNumbers[(ids[0],SqlPositionNumericField.SalePrice)];
                Click(active.EditButton);
                active.Input.Text = "  9*9  ";
                var ticket = verification.BeginNumericEdit(ids[0],SqlPositionNumericField.SalePrice);
                var saved = Await(verification.SaveNumericAsync(ticket,"8*8",_ => { }),"peer numeric save");
                Check(saved.Published, "Peer numeric write failed.");
                Check(Await(Refresh(right,rightEditors,rightNumbers),"numeric pending refresh") ==
                    SqlNoteFeedRefreshState.DeferredPendingInput && active.Input.Text == "  9*9  ",
                    "Numeric pending text replaced.");
                Click(active.SaveButton);
                var numericConflict = Receipt(active,"numeric same-cell conflict");
                Check(!numericConflict.Published && !numericConflict.UnknownCommit &&
                    right.Recovery().Single().Input.Input == "  9*9  " && right.RequiresNewBootstrap,
                    "Numeric conflict did not retain exact input.");
                var final = Await(Open(),"verify numeric peer");
                Check(final.DisplayedNumericCells().Single(o=>o.PositionId==ids[0] &&
                    o.Field==SqlPositionNumericField.SalePrice).InputText == "8*8",
                    "Conflicted numeric edit overwrote peer formula.");
                Wait(final.StopAsync(),"final verification drain");
                Console.WriteLine("PASS s1_schema32_wpf_numeric_pending_conflict_and_recovery");
            }
            Wait(verification.StopAsync(), "verification drain");

            Wait(left.StopAsync(), "left drain");
            Wait(right.StopAsync(), "right drain");
            Check(left.HasUnresolvedInput && left.Recovery().Single().Input.Input == recovery.Input.Input &&
                !left.CanEdit(ids[0]) && !right.CanEdit(ids[1]), "Detach discarded recovery or reopened closed owner.");
            Console.WriteLine(schema == "32"
                ? "PASS s1_schema32_wpf_note_owner_independent_conflict_pending_readback_and_detach"
                : "PASS s1_wpf_note_owner_independent_conflict_pending_readback_and_detach");
            if (schema == "32") CheckFinancial();

            void CheckFinancial()
            {
                Task<SqlScopedNoteOwner> OpenFinancial() => SqlScopedNoteOwner.OpenOwnedSchema32FinancialAsync(
                    cs,nonce,checked((int)document),ids,SqlPositionFeedFields.Numeric,new());
                var financial = Await(OpenFinancial(),"financial owner bootstrap");
                var other = Await(Open(),"financial peer bootstrap");
                var editors = financial.DisplayedNumericCells().ToDictionary(o=>(o.PositionId,o.Field),o=>new S1ScopedNoteEditor(financial,o));
                foreach(var editor in editors.Values) panel.Children.Add(editor);
                var qty = editors[(ids[0],SqlPositionNumericField.Quantity)];
                var source = financial.DisplayedFinancialSnapshot;
                Check(source.Summary.Rows.Any(r=>r.Id==ids[0]) && !financial.FinancialNeedsRefresh &&
                    editors.Count==12,"Financial bootstrap did not bind exact visible cells.");
                Task<SqlNoteFeedRefreshState?> Poll() => financial.RefreshFinancialAsync((next,cells)=>
                {
                    foreach(var cell in cells) editors[(cell.PositionId,cell.Field)].PublishObserved(cell);
                    Check(next.Summary.Rows.Any(r=>r.Id==ids[0]),"Financial root lost during publication.");
                });
                void Peer(SqlPositionNumericField field,string input)
                {
                    var edit=other.BeginNumericEdit(ids[0],field);
                    Check(Await(other.SaveNumericAsync(edit,input,_=>{}),"financial peer write").Published,
                        "Financial peer edit failed.");
                }
                Click(qty.EditButton);
                qty.Input.Text="10";
                Check(financial.FinancialNeedsRefresh,"Active financial input not marked pending.");
                Click(qty.SaveButton);
                Check(Receipt(qty,"financial own quantity").Published && financial.FinancialNeedsRefresh &&
                    ReferenceEquals(financial.DisplayedFinancialSnapshot,source),"Own ACK published unverified amounts.");
                Peer(SqlPositionNumericField.SalePrice,"5*11");
                Check(Await(Poll(),"financial coherent delta")==SqlNoteFeedRefreshState.Ready &&
                    !financial.FinancialNeedsRefresh && qty.Input.Text=="10" &&
                    editors[(ids[0],SqlPositionNumericField.SalePrice)].Input.Text=="5*11",
                    "Financial and editable publications did not converge.");
                var canonical=Await(OpenFinancial(),"canonical financial verification");
                var full=canonical.DisplayedFinancialSnapshot;
                var current=financial.DisplayedFinancialSnapshot;
                Check(current.Summary.Rows.SequenceEqual(full.Summary.Rows) &&
                    current.Summary.DocumentTotals==full.Summary.DocumentTotals &&
                    current.Totals.Lines.SequenceEqual(full.Totals.Lines),
                    "Published amounts differ from fresh canonical capture.");
                Wait(canonical.StopAsync(),"canonical owner drain");
                Console.WriteLine("PASS s1_schema32_wpf_financial_owner_coherent_amounts_and_selected_cells");

                // Formula-only peer change must be visible to editable cells
                // without replacing pending text or recomputing money.
                Check(Await(other.RefreshCellsAsync(_=>{},_=>{}),"financial peer catch-up")==SqlNoteFeedRefreshState.Ready,
                    "Peer did not obtain exact quantity original.");
                Click(qty.EditButton);
                qty.Input.Text="  3*4  ";
                Peer(SqlPositionNumericField.Quantity,"2*5");
                Check(Await(Poll(),"financial formula pending")==SqlNoteFeedRefreshState.DeferredPendingInput &&
                    qty.Input.Text=="  3*4  " && ReferenceEquals(financial.DisplayedFinancialSnapshot,current),
                    "Formula-only notification skipped pending financial editor.");
                Click(qty.CancelButton);
                Check(Await(Poll(),"financial formula catch-up")==SqlNoteFeedRefreshState.Ready &&
                    qty.Input.Text=="2*5" && !financial.FinancialNeedsRefresh &&
                    ReferenceEquals(financial.DisplayedFinancialSnapshot.Amounts,current.Amounts) &&
                    ReferenceEquals(financial.DisplayedFinancialSnapshot.Totals,current.Totals),
                    "Formula-only catch-up recalculated amounts or lost formula.");
                Wait(financial.StopAsync(),"financial owner drain");
                Wait(other.StopAsync(),"financial peer drain");
                Console.WriteLine("PASS s1_schema32_wpf_financial_formula_only_pending_and_amount_reuse");
            }
        }
        finally { host.Close(); }
    }
}
