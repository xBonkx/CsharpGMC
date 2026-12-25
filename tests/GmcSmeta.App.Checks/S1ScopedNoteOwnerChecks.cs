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
            if(schema=="32")
            {
                var ksDocument=int.Parse(Env("KS_DOCUMENT"),System.Globalization.CultureInfo.InvariantCulture);
                var acts=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                    (conn,tx,ct)=>SqlServerActs.ActsOfVersion(conn,ksDocument,tx,32,ct),default),"KS expected list");
                var selected=acts.Single(a=>a.Number=="1");
                var view=new ActsEditorView();
                var ksHost=new Window { Content=view, Width=1000,Height=650,ShowActivated=false,ShowInTaskbar=false };
                ksHost.Show();
                try
                {
                    view.ShowActSelector(true);
                    Wait(view.BindOwnedSchema32ReadOnlyAsync(cs,nonce,ksDocument,"S-01 KS",selected.Id),"actual KS scoped load");
                    Check(view.ScopedReadCursor is not null && view.SelectedActId==selected.Id &&
                        view.ActsSnapshot.SequenceEqual(acts) && !view.CanCreateAct &&
                        string.IsNullOrEmpty(view.ActsSnapshotRevision) &&
                        view.FindName("ActGrid") is DataGrid { Items.Count: >0 } &&
                        view.FindName("SignedCheck") is CheckBox { IsEnabled:false } &&
                        view.FindName("PnrInput") is TextBox { IsEnabled:false },
                        "Actual KS view did not publish coherent read-only scoped data.");
                    // Reuse the actual KS-3 control and its existing export
                    // commands; no legacy group mutation is enabled.
                    using(var report=KsGroupReportWindow.CreateOwnedSchema32(cs,nonce,view.ScopedReadCursor!,
                        ksDocument,GmcSmeta.Core.Domain.KsWorkspaceProjection.GroupKey(selected),member:selected))
                    {
                        var reportHost=new Window { Content=report,Width=900,Height=600,ShowActivated=false,ShowInTaskbar=false };
                        reportHost.Show();
                        try
                        {
                            Program.PumpUntil(()=>report.FindName("ActGrid") is DataGrid { Items.Count:>0 } &&
                                report.FindName("ExportButton") is Button { IsEnabled:true },"actual scoped KS-3 group");
                            Check(report.IsScopedReadOnly && report.FindName("GroupActionsButton") is Button { IsEnabled:false } &&
                                ((DataGrid)report.FindName("ActGrid")).Items.OfType<SqlServerActs.ActInfo>().Any(a=>a.Id==selected.Id),
                                "Scoped group report used a legacy command or wrong act.");
                        }
                        finally { reportHost.Close(); }
                    }
                    view.SelectAct(acts.Single(a=>a.Number=="0").Id);
                    Program.PumpUntil(()=>view.ScopedReadCursor is not null,"actual KS scoped navigation");
                    Check(view.SelectedActId==acts.Single(a=>a.Number=="0").Id &&
                        string.IsNullOrEmpty(view.ActsSnapshotRevision),"Scoped navigation used a legacy revision.");
                    Console.WriteLine("PASS s1_schema32_wpf_actual_ks_editor_scoped_read_only_binding");

                    Wait(view.BindOwnedSchema32EditableAsync(cs,nonce,ksDocument,"S-01 KS",selected.Id),"actual KS scoped editable load");
                    var pnr=(TextBox)view.FindName("PnrInput");
                    var grid=(DataGrid)view.FindName("ActGrid");
                    Check(pnr.IsEnabled && !view.CanCreateAct && view.CanOfferCreateActFor(ksDocument) &&
                        view.FindName("SignedCheck") is CheckBox { IsEnabled:true } &&
                        view.FindName("PropsButton") is Button { IsEnabled:true } &&
                        string.IsNullOrEmpty(view.ActsSnapshotRevision),"Scoped write binding exposed legacy actions.");
                    var oldPnr=view.ActsSnapshot.Single(a=>a.Id==selected.Id).Pnr;
                    Check(pnr.Focus(),"Actual KS charge editor did not own keyboard focus.");
                    pnr.Text=(oldPnr+1m).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    pnr.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                    Wait(view.ScopedWriteCompletion ?? throw new InvalidOperationException("PNR did not submit through real editor."),"actual KS charge save");
                    Check(view.ActsSnapshot.Single(a=>a.Id==selected.Id).Pnr==oldPnr+1m &&
                        view.ScopedReadCursor is not null,"Actual KS charge was not confirmed.");
                    Wait(view.ApplyScopedHistoryAsync(false),"actual KS charge undo");
                    Check(view.ActsSnapshot.Single(a=>a.Id==selected.Id).Pnr==oldPnr,"Actual KS charge undo failed.");
                    Wait(view.ApplyScopedHistoryAsync(true),"actual KS charge redo");
                    Check(view.ActsSnapshot.Single(a=>a.Id==selected.Id).Pnr==oldPnr+1m,"Actual KS charge redo failed.");
                    Wait(view.ApplyScopedHistoryAsync(false),"restore KS charge");

                    // Commit via the existing DataGrid cell edit event, not a
                    // synthetic SQL editor or a test-only mutation method.
                    var row=grid.Items.OfType<KsRowVm>().Single(r=>!r.IsSection && r.InAct);
                    var oldQty=row.NowValue;
                    var column=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));
                    grid.ScrollIntoView(row,column);
                    grid.UpdateLayout();
                    grid.CurrentCell=new DataGridCellInfo(row,column);
                    grid.Focus();
                    Check(grid.BeginEdit(),"Actual KS quantity cell refused eligible edit.");
                    var box=column.GetCellContent(row) as TextBox ??
                        throw new InvalidOperationException("Actual quantity editor missing.");
                    box.Text=(oldQty+0.125m).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Check(grid.CommitEdit(DataGridEditingUnit.Row,true),"Actual quantity cell failed to commit.");
                    Wait(view.ScopedWriteCompletion ?? throw new InvalidOperationException("Quantity did not submit through grid."),"actual KS quantity save");
                    Check(grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==row.PositionId&&!r.IsSection).NowValue==oldQty+0.125m,
                        "Actual quantity display did not converge.");
                    Wait(view.ApplyScopedHistoryAsync(false),"actual KS quantity undo");
                    Check(grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==row.PositionId&&!r.IsSection).NowValue==oldQty,
                        "Actual quantity undo failed.");
                    // Same real cell handler supports ordinary absence and deletion.
                    var missing=grid.Items.OfType<KsRowVm>().Single(r=>!r.IsSection && r.Name=="S1 ordinary missing KS line");
                    grid.ScrollIntoView(missing,column);
                    grid.UpdateLayout();
                    grid.CurrentCell=new DataGridCellInfo(missing,column);
                    Check(grid.BeginEdit(),"Missing ordinary KS row refused insertion.");
                    var insertBox=column.GetCellContent(missing) as TextBox ??
                        throw new InvalidOperationException("Insertion editor missing.");
                    insertBox.Text="2";
                    Check(grid.CommitEdit(DataGridEditingUnit.Row,true),"Ordinary KS insertion failed to submit.");
                    Wait(view.ScopedWriteCompletion!,"actual KS insert");
                    Check(grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==missing.PositionId&&!r.IsSection).InAct,
                        "Inserted ordinary line not published.");
                    Wait(view.ApplyScopedHistoryAsync(false),"actual KS insertion undo");
                    Check(!grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==missing.PositionId&&!r.IsSection).InAct,
                        "Insertion undo did not remove the ordinary line.");
                    var formulaRow=grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==missing.PositionId&&!r.IsSection);
                    grid.ScrollIntoView(formulaRow,column);
                    grid.UpdateLayout();
                    grid.CurrentCell=new DataGridCellInfo(formulaRow,column);
                    Check(grid.BeginEdit(),"Actual KS formula editor unavailable.");
                    var formulaBox=column.GetCellContent(formulaRow) as TextBox ??
                        throw new InvalidOperationException("Actual formula editor missing.");
                    formulaBox.Text="=@"+row.PositionId.ToString(System.Globalization.CultureInfo.InvariantCulture)+"*2";
                    Check(grid.CommitEdit(DataGridEditingUnit.Row,true),"Formula did not submit.");
                    Wait(view.ScopedWriteCompletion!,"actual KS linked formula");
                    Check(grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==formulaRow.PositionId&&!r.IsSection).NowValue==oldQty*2,
                        "Actual linked formula amount was not published.");
                    Wait(view.ApplyScopedHistoryAsync(false),"actual KS formula undo");
                    Check(!grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==formulaRow.PositionId&&!r.IsSection).InAct,
                        "Actual formula undo did not restore absence.");
                    view.SelectAct(acts.Single(a=>a.Number=="0").Id);
                    Program.PumpUntil(()=>view.ScopedReadCursor is not null,"signed scoped navigation");
                    Check(!pnr.IsEnabled && !view.CanCreateAct &&
                        view.FindName("SignedCheck") is CheckBox { IsEnabled:true, IsChecked:true },
                        "Signed act must permit only explicit reopening, not cell or create operations.");
                    // The preceding formula undo left a redo entry. Going
                    // through a signed act and back must not restore its history.
                    view.SelectAct(selected.Id);
                    Program.PumpUntil(()=>view.ScopedReadCursor is not null && view.SelectedActId==selected.Id,
                        "return to original scoped act");
                    Check(!grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==formulaRow.PositionId&&!r.IsSection).InAct,
                        "Returning to the original act changed an absent formula row.");
                    Wait(view.ApplyScopedHistoryAsync(true),"redo after changing act");
                    Check(!grid.Items.OfType<KsRowVm>().Single(r=>r.PositionId==formulaRow.PositionId&&!r.IsSection).InAct,
                        "Redo crossed an act-history boundary.");
                    Console.WriteLine("PASS s1_schema32_wpf_actual_ks_editor_scoped_charge_quantity_history");
                }
                finally { ksHost.Close(); }
                // Exercise the real tree binding and existing confirmed
                // reassign handler on the separate linked legal fixture.
                var linkedDoc=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                {
                    using var cmd=new Microsoft.Data.SqlClient.SqlCommand(
                        "SELECT id FROM dbo.contracts WHERE name=N'S1 linked KS main'",conn,tx);
                    return checked((int)SqlInteger.RequireInt64(cmd.ExecuteScalar()));
                },default),"linked KS overview source");
                using(var overview=AllContractActsWindow.CreateOwnedSchema32(cs,nonce,linkedDoc,"S-01 КС-3"))
                {
                    overview.CanNavigate=()=>true;
                    overview.CanMutate=()=>true;
                    var treeHost=new Window { Content=overview,Width=500,Height=650,ShowActivated=false,ShowInTaskbar=false };
                    treeHost.Show();
                    try
                    {
                        Program.PumpUntil(()=>overview.ScopedOverviewCursor is not null && !overview.IsBusy,
                            "actual scoped KS tree");
                        var before=Await(SqlKsGroupCommand.CaptureOwnedSchema32Async(cs,nonce,linkedDoc),"linked KS tree basis");
                        var group=GmcSmeta.Core.Domain.KsWorkspaceProjection.Build(before.Scope.Acts).Single(g=>g.Key=="1");
                        var memberIds=group.Acts.Select(a=>a.Id).ToArray();
                        Wait(overview.ReassignAsync("1","99",memberIds,true,group.Date),"actual scoped KS tree rename");
                        var after=Await(SqlKsGroupCommand.CaptureOwnedSchema32Async(cs,nonce,linkedDoc),"linked KS tree readback");
                        Check(after.Scope.ExplicitGroups.Groups.Single(g=>g.Number=="99").Members.Select(m=>m.ActId)
                            .ToHashSet().SetEquals(memberIds) && overview.ScopedOverviewCursor is not null && !overview.IsBusy,
                            "Actual scoped tree did not save or publish the confirmed group.");
                        Wait(overview.ReassignAsync("99","1",memberIds,true,group.Date),"actual scoped KS tree restore");
                        var restored=Await(SqlKsGroupCommand.CaptureOwnedSchema32Async(cs,nonce,linkedDoc),"linked KS tree restore readback");
                        Check(restored.Scope.ExplicitGroups.Groups.Single(g=>g.Number=="1").Members.Select(m=>m.ActId)
                            .ToHashSet().SetEquals(memberIds) && !overview.IsBusy,"Actual scoped tree restore failed.");
                        Console.WriteLine("PASS s1_schema32_wpf_actual_ks_tree_scoped_group_write");
                    }
                    finally { treeHost.Close(); }
                }
            }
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

            var refusedLive = false;
            try { left.AcknowledgeRecovery([recovery]); }
            catch (InvalidOperationException) { refusedLive = true; }
            Check(refusedLive && left.HasUnresolvedInput, "Live recovery acknowledgement dropped protected input.");
            Wait(left.StopAsync(), "left drain");
            Wait(right.StopAsync(), "right drain");
            Check(left.HasUnresolvedInput && left.Recovery().Single().Input.Input == recovery.Input.Input &&
                !left.CanEdit(ids[0]) && !right.CanEdit(ids[1]), "Detach discarded recovery or reopened closed owner.");
            var refusedIncomplete = false;
            try { left.AcknowledgeRecovery([]); }
            catch (InvalidOperationException) { refusedIncomplete = true; }
            Check(refusedIncomplete && left.HasUnresolvedInput, "Incomplete recovery acknowledgement dropped input.");
            left.AcknowledgeRecovery([recovery]);
            Check(!left.HasUnresolvedInput && left.Recovery().Count == 0 && !left.CanEdit(ids[0]),
                "Exact recovery handoff did not release input or reopened the old owner.");
            var replacement = Await(Open(), "replacement after recovery handoff");
            Check(Equals(replacement.DisplayedOriginals().Single(o=>o.PositionId==ids[0]).OriginalNote.Value,
                "peer wins " + suffix) && replacement.CanEdit(ids[0]), "Recovery handoff replayed input or blocked the new owner.");
            Wait(replacement.StopAsync(), "replacement drain");
            Console.WriteLine(schema == "32"
                ? "PASS s1_schema32_wpf_note_owner_independent_conflict_pending_readback_and_detach"
                : "PASS s1_wpf_note_owner_independent_conflict_pending_readback_and_detach");
            if (schema == "32")
            {
                CheckPlainGroups();
                CheckFinancial();
                CheckProcurement();
            }

            void CheckPlainGroups()
            {
                var groupOwner=Await(Open(),"plain group bootstrap");
                var other=Await(Open(),"plain group peer bootstrap");
                var shownNumbers=groupOwner.DisplayedNumericCells().ToDictionary(o=>(o.PositionId,o.Field),o=>new S1ScopedNoteEditor(groupOwner,o));
                var shownNotes=groupOwner.DisplayedOriginals().ToDictionary(o=>o.PositionId,o=>new S1ScopedNoteEditor(groupOwner,o));
                foreach(var editor in shownNumbers.Values.Concat(shownNotes.Values)) panel.Children.Add(editor);
                void Numbers(IReadOnlyList<SqlScopedNumericCell> numbers)
                {
                    foreach(var number in numbers) shownNumbers[(number.PositionId,number.Field)].PublishObserved(number);
                }
                void Notes(IReadOnlyList<SqlNoteWriteBaseline> notes)
                {
                    foreach(var note in notes) shownNotes[note.PositionId].PublishObserved(note);
                }
                var field=SqlPositionNumericField.PurchasePrice;
                var before=ids.ToDictionary(id=>id,id=>shownNumbers[(id,field)].Input.Text);
                var edits=groupOwner.BeginNumericGroupEdit(ids,field);
                var peerEdit=other.BeginNumericEdit(ids[0],SqlPositionNumericField.SalePrice);
                Check(Await(other.SaveNumericAsync(peerEdit,"8*9",_=>{}),"independent price formula").Published,
                    "Peer formula edit failed.");
                var calls=0;
                void PublishGroup(IReadOnlyList<SqlScopedNumericCell> numbers)
                {
                    Check(numbers.Count==2,"Plain group partial publication.");
                    var refused=false;
                    try { _=groupOwner.BeginEdit(ids[0]); }
                    catch(InvalidOperationException) { refused=true; }
                    Check(refused,"Reentrant input admitted during group publication.");
                    calls++;
                    Numbers(numbers);
                }
                var group=Await(groupOwner.SaveNumericGroupAsync(edits,"2*13",PublishGroup),"numeric group save");
                Check(group.Published && group.HasExactInverse && calls==1 &&
                    Await(groupOwner.RefreshCellsAsync(Notes,Numbers),"plain group readback")==SqlNoteFeedRefreshState.Ready &&
                    shownNumbers[(ids[0],SqlPositionNumericField.SalePrice)].Input.Text=="8*9" &&
                    groupOwner.CanApplyInverse(group),"Numeric group lost peer formula or exact history.");
                var inverse=Await(groupOwner.ApplyNumericGroupInverseAsync(group,PublishGroup),"numeric group undo");
                Check(inverse.Published && calls==2 && ids.All(id=>shownNumbers[(id,field)].Input.Text==before[id]) &&
                    shownNumbers[(ids[0],SqlPositionNumericField.SalePrice)].Input.Text=="8*9",
                    "Numeric group inverse changed another formula.");
                var redo=Await(groupOwner.ApplyNumericGroupInverseAsync(inverse,PublishGroup),"numeric group redo");
                Check(redo.Published && calls==3 && ids.All(id=>shownNumbers[(id,field)].Input.Text=="2*13"),
                    "Numeric group redo failed.");
                var next = groupOwner.BeginNumericEdit(ids[0],field);
                var ownSingle = Await(groupOwner.SaveNumericAsync(next,"2*14",original=>
                    shownNumbers[(original.PositionId,original.Field)].PublishObserved(original)), "numeric group member replaced");
                Check(ownSingle.Published && groupOwner.CanApplyInverse(ownSingle) && !groupOwner.CanApplyInverse(redo) &&
                    shownNumbers[(ids[1],field)].Input.Text=="2*13", "A member edit left an invalid group inverse or touched the other member.");
                Console.WriteLine("PASS s1_schema32_wpf_numeric_atomic_group_history_preserves_foreign_formula");

                var selection = new (long PositionId, SqlPositionNumericField? Field)[] { (ids[0],null),(ids[1],field) };
                var mixedBeforeNote=shownNotes[ids[0]].Input.Text;
                var mixedBeforeNumber=shownNumbers[(ids[1],field)].Input.Text;
                var mixedInputs=new Dictionary<long,string> { [ids[0]]="  mixed note  ",[ids[1]]="3*19" };
                var mixedEdits=groupOwner.BeginMixedGroupEdit(selection);
                var mixedCalls=0;
                void Mixed(IReadOnlyList<SqlNoteWriteBaseline> notes,IReadOnlyList<SqlScopedNumericCell> numbers)
                {
                    Check(notes.Count==1 && numbers.Count==1 && notes[0].PositionId==ids[0] &&
                        numbers[0].PositionId==ids[1],"Mixed group partial or incorrect publication.");
                    mixedCalls++;
                    Notes(notes); Numbers(numbers);
                }
                var mixed=Await(groupOwner.SaveMixedGroupAsync(mixedEdits,mixedInputs,Mixed),"mixed group save");
                Check(mixed.Published && mixed.HasExactInverse && mixedCalls==1 && groupOwner.CanApplyInverse(mixed) &&
                    mixed.Result?.Receipt?.Changes.Count==3 &&
                    shownNotes[ids[0]].Input.Text=="mixed note" && shownNumbers[(ids[1],field)].Input.Text=="3*19",
                    "Mixed group did not publish one exact receipt.");
                var mixedUndo=Await(groupOwner.ApplyMixedGroupInverseAsync(mixed,Mixed),"mixed group undo");
                Check(mixedUndo.Published && mixedCalls==2 && shownNotes[ids[0]].Input.Text==mixedBeforeNote &&
                    shownNumbers[(ids[1],field)].Input.Text==mixedBeforeNumber &&
                    shownNumbers[(ids[0],SqlPositionNumericField.SalePrice)].Input.Text=="8*9",
                    "Mixed inverse changed peer evidence or failed to restore both members.");
                var mixedRedo=Await(groupOwner.ApplyMixedGroupInverseAsync(mixedUndo,Mixed),"mixed group redo");
                Check(mixedRedo.Published && mixedCalls==3 && groupOwner.CanApplyInverse(mixedRedo),
                    "Mixed redo did not retain exact whole-group history.");
                var mixedCancel=groupOwner.BeginMixedGroupEdit(selection);
                groupOwner.CancelGroupEdit(mixedCancel);
                Check(groupOwner.CanApplyInverse(mixedRedo),"Cancelling mixed editor consumed history.");
                var firstBefore=shownNotes[ids[0]].Input.Text;
                edits=groupOwner.BeginNoteGroupEdit(ids);
                var peerNote=other.BeginEdit(ids[1]);
                Check(Await(other.SaveAsync(peerNote,"peer group note",_=>{}),"peer group note").Published,
                    "Peer note failed.");
                Check(Await(groupOwner.RefreshCellsAsync(Notes,Numbers),"note group pending")==SqlNoteFeedRefreshState.DeferredPendingInput,
                    "Pending group advanced past a conflicting note.");
                var rejected=Await(groupOwner.SaveNoteGroupAsync(edits,"  retained notes  ",_=>throw new InvalidOperationException("Partial publication.")),
                    "note group conflict");
                Check(!rejected.Published && !rejected.UnknownCommit && groupOwner.Recovery().Single().Input.Input=="  retained notes  ",
                    "Note group recovery lost exact input.");
                var verifier=Await(Open(),"note group authoritative verification");
                Check((string?)verifier.DisplayedOriginals().Single(o=>o.PositionId==ids[0]).OriginalNote.Value==firstBefore &&
                    (string?)verifier.DisplayedOriginals().Single(o=>o.PositionId==ids[1]).OriginalNote.Value=="peer group note",
                    "Note group partially applied or overwrote peer.");
                Wait(verifier.StopAsync(),"plain group verifier drain");
                Wait(groupOwner.StopAsync(),"plain group drain");
                Wait(other.StopAsync(),"plain group peer drain");
                Console.WriteLine("PASS s1_schema32_wpf_note_atomic_group_conflict_preserves_raw_input");

                var mixedOwner=Await(Open(),"mixed conflict owner");
                var mixedPeer=Await(Open(),"mixed conflict peer");
                var exactNote=mixedOwner.DisplayedOriginals().Single(o=>o.PositionId==ids[0]).OriginalNote;
                var held=mixedOwner.BeginMixedGroupEdit(selection);
                var peerNumber=mixedPeer.BeginNumericEdit(ids[1],field);
                Check(Await(mixedPeer.SaveNumericAsync(peerNumber,"7*11",_=>{}),"mixed peer number").Published,
                    "Mixed peer number failed.");
                var failed=Await(mixedOwner.SaveMixedGroupAsync(held,mixedInputs,(_,_)=>throw new InvalidOperationException("Partial publication.")),
                    "mixed conflict");
                var retained=mixedOwner.Recovery().Single();
                var raw=System.Text.Json.JsonSerializer.Deserialize<Dictionary<long,string>>(retained.Input.Input)!;
                Check(!failed.Published && !failed.UnknownCommit && retained.Input.Field=="mixed_existing_cells" &&
                    raw.Count==mixedInputs.Count && mixedInputs.All(kv=>raw[kv.Key]==kv.Value),
                    "Mixed conflict lost exact per-cell input.");
                var mixedVerifier=Await(Open(),"mixed conflict authoritative verification");
                Check(mixedVerifier.DisplayedOriginals().Single(o=>o.PositionId==ids[0]).OriginalNote.Equals(exactNote) &&
                    Equals(mixedVerifier.DisplayedNumericCells().Single(o=>o.PositionId==ids[1] && o.Field==field).Value.Value,77d),
                    "Mixed rejection partially applied or overwrote peer.");
                Wait(mixedVerifier.StopAsync(),"mixed verifier drain");
                Wait(mixedOwner.StopAsync(),"mixed conflict drain");
                mixedOwner.AcknowledgeRecovery([retained]);
                Wait(mixedPeer.StopAsync(),"mixed peer drain");
                Console.WriteLine("PASS s1_schema32_wpf_mixed_group_publication_history_and_recovery");
            }

            void CheckProcurement()
            {
                var procurementIds=Env("PROC_ROWS").Split(',').Select(s=>long.Parse(s,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var supplierId=long.Parse(Env("SUPPLIER"),System.Globalization.CultureInfo.InvariantCulture);
                Check(procurementIds.Length==2 && procurementIds.Distinct().Count()==2,"Exact procurement rows required.");
                Task<SqlScopedNoteOwner> OpenProcurement()=>SqlScopedNoteOwner.OpenOwnedSchema32ProcurementAsync(
                    cs,nonce,document,procurementIds,SqlPositionFeedFields.ProcurementAll,new());
                var buyer=Await(OpenProcurement(),"procurement bootstrap");
                var colleague=Await(OpenProcurement(),"procurement peer bootstrap");
                var choice=Await(SqlSupplierChoice.CaptureOwnedSchema32Async(cs,nonce,supplierId),"owned supplier selection");
                var cells=buyer.DisplayedProcurementCells().ToDictionary(o=>(o.PositionId,o.Field),o=>new S1ScopedNoteEditor(buyer,o,[choice]));
                foreach(var editor in cells.Values) panel.Children.Add(editor);
                Check(cells.Count==14 && buyer.DisplayedOriginals().Count==0 && buyer.DisplayedNumericCells().Count==0,
                    "Procurement projection was confused with position fields.");
                var id=procurementIds[0];
                var order=cells[(id,SqlProcurementField.OrderRef)];
                var stage=cells[(id,SqlProcurementField.Stage)];
                var supplier=cells[(id,SqlProcurementField.Supplier)];
                var note=cells[(id,SqlProcurementField.Note)];
                var priorOrder=order.Input.Text;
                var priorStage=stage.Input.Text;
                var priorSupplier=supplier.Input.Text;
                void Publish(IReadOnlyList<SqlProcurementFieldOriginal> originals)
                {
                    foreach(var original in originals) cells[(original.PositionId,original.Field)].PublishObserved(original);
                }
                Task<SqlNoteFeedRefreshState?> Poll()=>buyer.RefreshProcurementAsync(Publish);
                void Update() { foreach(var editor in cells.Values) editor.UpdateControls(); }
                void Peer(long position,SqlProcurementField field,string input)
                {
                    var edit=colleague.BeginProcurementEdit(position,field);
                    Check(Await(colleague.SaveProcurementAsync(edit,input,new DateTime(2026,12,14),_=>{}),"peer procurement save").Published,
                        "Peer procurement edit failed.");
                }
                Click(order.EditButton);
                order.Input.Text="S1-ORDER-UI";
                Check(!buyer.CanEditProcurement(id,SqlProcurementField.Stage) &&
                    buyer.CanEditProcurement(id,SqlProcurementField.Note),"Overlapping companions not protected or unrelated note blocked.");
                Peer(id,SqlProcurementField.Note,"foreign procurement note");
                Click(order.SaveButton);
                var ownOrder=Receipt(order,"order + stage");
                Check(ownOrder.Published && ownOrder.HasExactInverse &&
                    !buyer.CanEditProcurement(id,SqlProcurementField.Stage),"Stage was not held stale after order ACK.");
                Check(Await(Poll(),"procurement order companion readback")==SqlNoteFeedRefreshState.Ready &&
                    stage.Input.Text=="ordered" && note.Input.Text=="foreign procurement note" &&
                    buyer.CanApplyInverse(ownOrder),"Companion readback lost exact own history or peer note.");
                Update();
                Click(order.HistoryButton);
                Check(Receipt(order,"procurement order undo").Published,"Order inverse failed.");
                Check(Await(Poll(),"procurement undo companion")==SqlNoteFeedRefreshState.Ready &&
                    stage.Input.Text==priorStage && order.Input.Text==priorOrder && note.Input.Text=="foreign procurement note",
                    "Order inverse lost stage or independent note.");
                Update();

                Click(supplier.EditButton);
                supplier.SelectSupplier(choice.Id);
                Click(supplier.SaveButton);
                var supplierAck=Receipt(supplier,"supplier + source");
                Check(supplierAck.Published && supplierAck.HasExactInverse && supplier.Input.Text==choice.Name &&
                    buyer.DisplayedProcurementCells().Single(o=>o.PositionId==id && o.Field==SqlProcurementField.Supplier).Companion?.Value as string=="shop",
                    "Exact supplier/source ACK mismatch.");
                Check(Await(Poll(),"supplier companion readback")==SqlNoteFeedRefreshState.Ready,"Supplier readback refused.");
                Update();
                Click(supplier.HistoryButton);
                Check(Receipt(supplier,"supplier inverse").Published &&
                    Await(Poll(),"supplier inverse readback")==SqlNoteFeedRefreshState.Ready &&
                    supplier.Input.Text==priorSupplier,"Supplier inverse lost exact original.");
                Update();
                Console.WriteLine("PASS s1_schema32_wpf_procurement_independent_inputs_companions_and_supplier_history");

                // A homogeneous group is admitted only once by the same
                // owner. Its callback is one indivisible publication.
                var oldInvoices=buyer.DisplayedProcurementCells().Where(o=>o.Field==SqlProcurementField.InvoiceRef)
                    .ToDictionary(o=>o.PositionId,o=>o.InputText);
                var edits=buyer.BeginProcurementGroupEdit(procurementIds,SqlProcurementField.InvoiceRef);
                // Neither a single member nor a fabricated partial selection
                // can escape the protected group before the actual submission.
                void Refuse(Action action)
                {
                    try { action(); } catch(InvalidOperationException) { return; } catch(ArgumentException) { return; }
                    throw new InvalidOperationException("Partial protected group accepted.");
                }
                Refuse(()=>buyer.SaveProcurementAsync(edits[0],"partial",new DateTime(2026,12,14),_=>{}));
                Refuse(()=>buyer.CancelEdit(edits[0]));
                Refuse(()=>buyer.SaveProcurementGroupAsync([edits[0]],"partial",new DateTime(2026,12,14),_=>{}));
                Check(buyer.HasActiveEditor && !buyer.HasUnresolvedInput,"Partial group changed queue state.");
                buyer.CancelProcurementGroupEdit(edits);
                Check(!buyer.HasActiveEditor && procurementIds.All(row=>buyer.CanEditProcurement(row,SqlProcurementField.InvoiceRef)),
                    "Complete group cancel did not release all protection.");
                edits=buyer.BeginProcurementGroupEdit(procurementIds,SqlProcurementField.InvoiceRef);
                var published=0;
                void PublishGroup(IReadOnlyList<SqlProcurementFieldOriginal> originals)
                {
                    Check(originals.Count==2,"Group published a partial result.");
                    published++;
                    Publish(originals);
                }
                var group=Await(buyer.SaveProcurementGroupAsync(edits,"S1-GROUP-UI",new DateTime(2026,12,14),PublishGroup),"group save");
                Check(group.Published && group.HasExactInverse && published==1 && buyer.CanApplyInverse(group),
                    "One confirmed group history required.");
                var undone=Await(buyer.ApplyProcurementGroupInverseAsync(group,PublishGroup),"group undo");
                Check(undone.Published && published==2 && !buyer.CanApplyInverse(group) &&
                    procurementIds.All(row=>cells[(row,SqlProcurementField.InvoiceRef)].Input.Text==oldInvoices[row]),
                    "Atomic group inverse did not restore all originals.");
                var redo=Await(buyer.ApplyProcurementGroupInverseAsync(undone,PublishGroup),"group redo");
                Check(redo.Published && published==3 && procurementIds.All(row=>cells[(row,SqlProcurementField.InvoiceRef)].Input.Text=="S1-GROUP-UI"),
                    "Atomic group redo failed.");

                // The same protected owner and outer composite receipt also handle
                // different existing procurement fields, without a second writer.
                var mixedSelection = new[] { (procurementIds[0],SqlProcurementField.InvoiceRef),
                    (procurementIds[1],SqlProcurementField.Note) };
                var mixedBefore = mixedSelection.ToDictionary(k=>k.Item1,k=>cells[k].Input.Text);
                var mixedInputs = new Dictionary<long,string> { [procurementIds[0]]="S1-MIXED-INVOICE",
                    [procurementIds[1]]="S1-MIXED-NOTE" };
                var mixedEdits=buyer.BeginMixedProcurementGroupEdit(mixedSelection);
                Refuse(()=>buyer.SaveMixedProcurementGroupAsync([mixedEdits[0]],mixedInputs,new DateTime(2026,12,14),_=>{}));
                Refuse(()=>buyer.BeginMixedProcurementGroupEdit([(procurementIds[0],SqlProcurementField.Supplier),
                    (procurementIds[1],SqlProcurementField.Note)]));
                var mixedPublished=0;
                void PublishMixedProcurement(IReadOnlyList<SqlProcurementFieldOriginal> originals)
                {
                    Check(originals.Count==2,"Mixed procurement published partially.");
                    mixedPublished++;
                    Publish(originals);
                }
                var mixed=Await(buyer.SaveMixedProcurementGroupAsync(mixedEdits,mixedInputs,new DateTime(2026,12,14),
                    PublishMixedProcurement),"mixed procurement save");
                Check(mixed.Published && mixed.HasExactInverse && mixedPublished==1 && buyer.CanApplyInverse(mixed) &&
                    mixedSelection.All(k=>cells[k].Input.Text==mixedInputs[k.Item1]),"Mixed procurement ACK mismatch.");
                Refuse(()=>buyer.ApplyMixedGroupInverseAsync(mixed,(_,_)=>{}));
                var mixedUndo=Await(buyer.ApplyMixedProcurementGroupInverseAsync(mixed,PublishMixedProcurement),"mixed procurement undo");
                Check(mixedUndo.Published && mixedPublished==2 && !buyer.CanApplyInverse(mixed) &&
                    mixedSelection.All(k=>cells[k].Input.Text==mixedBefore[k.Item1]),"Mixed procurement undo lost original.");
                var mixedRedo=Await(buyer.ApplyMixedProcurementGroupInverseAsync(mixedUndo,PublishMixedProcurement),"mixed procurement redo");
                Check(mixedRedo.Published && mixedPublished==3 && mixedSelection.All(k=>cells[k].Input.Text==mixedInputs[k.Item1]),
                    "Mixed procurement redo failed.");
                var mixedRestore=Await(buyer.ApplyMixedProcurementGroupInverseAsync(mixedRedo,PublishMixedProcurement),"mixed procurement restore");
                Check(mixedRestore.Published && mixedPublished==4 && mixedSelection.All(k=>cells[k].Input.Text==mixedBefore[k.Item1]),
                    "Mixed procurement final restore failed.");
                Console.WriteLine("PASS s1_schema32_wpf_procurement_mixed_group_history");

                Check(Await(colleague.RefreshProcurementAsync(_=>{}),"peer group catch-up")==SqlNoteFeedRefreshState.Ready,
                    "Peer did not obtain group originals.");
                edits=buyer.BeginProcurementGroupEdit(procurementIds,SqlProcurementField.InvoiceRef);
                Peer(procurementIds[1],SqlProcurementField.InvoiceRef,"peer invoice");
                Check(Await(Poll(),"group pending refresh")==SqlNoteFeedRefreshState.DeferredPendingInput,
                    "Pending group input not protected.");
                var failed=Await(buyer.SaveProcurementGroupAsync(edits,"  retained group  ",new DateTime(2026,12,14),PublishGroup),"group conflict");
                var recovery=buyer.Recovery().Single();
                Check(!failed.Published && !failed.UnknownCommit && published==3 &&
                    recovery.Input.Input=="  retained group  " && recovery.Input.PositionIds.OrderBy(x=>x).SequenceEqual(procurementIds.OrderBy(x=>x)) &&
                    recovery.Intent.OperationId==failed.Intent.OperationId,"Group conflict lost raw input or published a partial group.");
                var verifier=Await(OpenProcurement(),"verify group rollback");
                var invoices=verifier.DisplayedProcurementCells().Where(o=>o.Field==SqlProcurementField.InvoiceRef).ToDictionary(o=>o.PositionId,o=>o.InputText);
                Check(invoices[procurementIds[0]]=="S1-GROUP-UI" && invoices[procurementIds[1]]=="peer invoice",
                    "Group conflict overwrote peer or partially wrote first row.");
                Wait(verifier.StopAsync(),"procurement verification drain");
                Wait(buyer.StopAsync(),"procurement owner drain");
                Wait(colleague.StopAsync(),"procurement peer drain");
                Check(buyer.Recovery().Single().Input.Input=="  retained group  ","Detach lost group recovery.");
                Console.WriteLine("PASS s1_schema32_wpf_procurement_atomic_group_history_and_conflict_recovery");
            }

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
