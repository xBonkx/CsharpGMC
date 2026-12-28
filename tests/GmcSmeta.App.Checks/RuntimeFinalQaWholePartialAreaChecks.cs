using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaAreaChecks
{
    // A1768, an untouched ordinary native KP. Real whole collapse, ordinary
    // LRU eviction and reopen, then the actual selected-row context route.
    // The full typed receipt/image checks in Read are shared with A1967/A1970.
    private static int RunWholePartial(EstimateView page,string cs,string nonce)
    {
        const string wholeCaption="Свернуть в м² — одной группой на всё КП", rowCaption="Развернуть эту строку м² обратно";
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        object? M(string name)=>F(page,name);
        var session=(Guid)M("_scopedSession")!;
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            M("_materialsPrewarmScheduled") is false&&M("_scopedPublishedArea") is {} pub&&
            ReferenceEquals(F(pub,"Displayed"),M("_estimate"))&&ReferenceEquals(F(pub,"Cursor"),M("_scopedCursor"))&&Equals(F(pub,"Nonce"),nonce);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        Button More()=>Named<Button>(page,"MoreActionsButton");Button Undo()=>Named<Button>(page,"UndoButton");Button Redo()=>Named<Button>(page,"RedoButton");
        DataGrid Grid()=>Named<DataGrid>(page,"EstimateGrid");
        void WaitFor(string label,Func<bool> ready)
        {
            try{Program.PumpUntil(()=>Failed()||ready(),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"WHOLE_PARTIAL_WAIT {label} idle={Idle()} recovery={page.HasCellRecovery} status=<{Named<TextBlock>(main,"StatusText").Text}> scope=<{F(M("_scopedPublishedArea"),"ScopeRefusal")}>");}
            Need(!Failed()&&ready(),label+" failed; no replay");
        }
        WaitFor("actual initial whole-area publication",Idle);
        var baseline=Read(cs,nonce,ordinary:true);
        var initial=baseline.Original??throw new InvalidOperationException("native initial area original absent");
        var original=initial.WholeVariant??throw new InvalidOperationException("genuine new whole section not offered");
        var oldRows=baseline.Inspection.Image.Snapshot.Rows("positions").ToDictionary(Id);
        var oldSystems=baseline.Inspection.Image.Snapshot.Rows("systems").ToDictionary(Id);
        var all=Enumerable.Range(0,original.Groups.Count).ToHashSet();
        var children=original.Groups.SelectMany(g=>g.Rows).ToDictionary(r=>r.Id);
        Need(baseline.Journal==0&&oldRows.Count==Positions&&oldSystems.Count==Systems&&baseline.OtherCounts[0]==53&&
            baseline.Inspection.Image.Snapshot.Rows("contract").Single()["m2_mode"] is ""&&original is {Whole:true,RectangularOnly:false,ExistingWholeSystemId:null,NewWholeSystemOrder:not null}&&
            original.Groups.Count>=2&&children.Count==6&&new long[]{71150,71156,71157,71163,71168}.All(children.ContainsKey)&&
            oldSystems.Values.All(s=>!Equals(s["name"],Area.AllSystems))&&History().Length==0&&History(false).Length==0&&
            F(M("_scopedPublishedArea"),"Original") is SqlAreaBySystemCommand.Original {WholeVariant:{ } shownWhole}&&shownWhole.Identity==original.Identity&&
            SqlAreaBySystemCommand.Original.MatchesImage(shownWhole.Image,original.Image)&&shownWhole.Groups.SelectMany(g=>g.Rows).SequenceEqual(original.Groups.SelectMany(g=>g.Rows)),
            "pristine native whole-area fixture or at least two genuine families missing");
        Console.WriteLine($"WHOLE_PARTIAL_BASIS groups={original.Groups.Count} children={children.Count} original_sections={Systems} group_members={string.Join(";",original.Groups.Select(g=>g.Key+":"+string.Join(",",g.Rows.Select(r=>r.Id))))}");
        var visitors=new (int Id,int Owner)[]{(30073,10020),(20070,10020),(39,13)};
        Need(visitors.Length==EstimateCachePolicy.MaxViews&&main.RetentionContains(page),"fresh fixture cannot evict this ordinary view via normal navigation");
        var seen=new HashSet<Guid>();
        // Each live step requires the durable native image/readback; additionally
        // verify every expanded child, every surviving family and visible DTO.
        (long Section,Dictionary<int,long> Groups) Frame(long journal,HashSet<int> expanded,
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null)
        {
            var complete=expanded.SetEquals(all);var now=Read(cs,nonce,ordinary:complete,step);
            var rows=now.Inspection.Image.Snapshot.Rows("positions").ToDictionary(Id);var sections=now.Inspection.Image.Snapshot.Rows("systems").ToDictionary(Id);
            var newSections=sections.Keys.Except(oldSystems.Keys).ToArray();var summaryIds=rows.Keys.Except(oldRows.Keys).ToHashSet();
            Need(now.Journal==journal&&now.Kinds.SetEquals(baseline.Kinds)&&now.OtherCounts.SequenceEqual(baseline.OtherCounts)&&Current()&&
                M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(now.Cursor)&&
                M("_estimate") is EstimateDocument display&&display.ContractId==Document&&display.Totals==now.Document.Totals&&display.Rows.Count==now.Document.Rows.Count,
                "native whole-area publication failed");
            var shown=((EstimateDocument)M("_estimate")!).Rows.ToDictionary(RowKey);
            Need(now.Document.Rows.All(r=>shown.TryGetValue(RowKey(r),out var actual)&&SameShown(actual,r))&&
                shown.Values.Where(r=>r.IsAreaSummary).Select(r=>(long)r.Id).ToHashSet().SetEquals(summaryIds)&&
                Grid().Items.OfType<EditableEstimateRow>().Where(r=>r.IsAreaSummary).Select(r=>(long)r.Id).ToHashSet().SetEquals(summaryIds),
                "native whole-area rows/mounted summaries differ");
            bool SameNative(Dictionary<string,object?> before,Dictionary<string,object?> after)=>before.Count==after.Count&&
                before.All(p=>after.TryGetValue(p.Key,out var value)&&SqlWriteValue.From(p.Value).MatchesNative(value));
            Need(oldSystems.All(p=>sections.TryGetValue(p.Key,out var row)&&SameNative(p.Value,row))&&oldRows.Keys.All(rows.ContainsKey)&&
                oldRows.Where(p=>!children.ContainsKey(p.Key)).All(p=>SameNative(p.Value,rows[p.Key])),"foreign section or non-area row changed");
            if(complete)
            {
                Need(newSections.Length==0&&summaryIds.Count==0&&rows.Count==Positions&&sections.Count==Systems&&
                    SqlAreaBySystemCommand.Original.MatchesImage(baseline.Inspection.Image,now.Inspection.Image)&&baseline.Document.Totals==now.Document.Totals,
                    "full original native rows/sections not exactly restored");
                Console.WriteLine($"WHOLE_PARTIAL_FRAME journal={journal} exact_native_original=true groups=0 sections={Systems} positions={Positions}");return(0,new());
            }
            Need(newSections is [var created]&&Equals(sections[created]["name"],Area.AllSystems)&&sections.Count==Systems+1&&
                rows.Count==Positions+all.Count-expanded.Count&&summaryIds.Count==all.Count-expanded.Count&&
                Equals(now.Inspection.Image.Snapshot.Rows("contract").Single()["m2_mode"],original.Mode),"whole section or summary count incorrect");
            long section=newSections.Single();var remaining=new Dictionary<int,long>();
            foreach(var groupIndex in all)
            {
                var group=original.Groups[groupIndex];
                if(expanded.Contains(groupIndex))
                {
                    Need(group.Rows.All(r=>SameNative(oldRows[r.Id],rows[r.Id])),"expanded child raw home values not restored");continue;
                }
                var parents=group.Rows.Select(r=>Convert.ToInt64(rows[r.Id]["parent_id"])).Distinct().ToArray();
                Need(parents is [var id]&&summaryIds.Contains(id)&&Convert.ToInt64(rows[id]["system_id"])==section&&
                    group.Rows.All(r=>Convert.ToInt64(rows[r.Id]["system_id"])==section),"remaining selected family not owned by exact generated section");
                remaining.Add(groupIndex,parents.Single());
            }
            Need(remaining.Values.ToHashSet().SetEquals(summaryIds),"one generated summary is missing exact family membership");
            Console.WriteLine($"WHOLE_PARTIAL_FRAME journal={journal} expanded={expanded.Count} remaining={remaining.Count} section={section} summaries={string.Join(",",remaining.Values)} native_rows={rows.Count}");
            return(section,remaining);
        }
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Settle(bool onUndo,bool expansion,int undos,int redos)
        {
            bool Done()=>Idle()&&History().Length==undos&&History(false).Length==redos&&History(onUndo) is {Length:>0} candidates&&
                candidates[^1].Command.Adapter is SqlAreaBySystemCommand {WholeContract:true,RectangularOnly:false} c&&c.IsExpansion==expansion&&
                !seen.Contains(candidates[^1].Command.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,candidates[^1].Command.Intent,candidates[^1].Result)&&
                Equals(F(M("_scopedPublishedArea"),onUndo?"CanUndo":"CanRedo"),candidates[^1].Command.Intent.OperationId)&&(onUndo?Undo().IsEnabled:Redo().IsEnabled);
            WaitFor("actual whole-area own history/native publication",Done);var hit=History(onUndo)[^1];Need(seen.Add(hit.Command.Intent.OperationId),"receipt operation reused");return hit;
        }
        MenuItem DocumentMenu(string caption)
        {
            Need(Idle(),"whole area page not idle");var more=More();var menu=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
            var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,caption));Need(menu.IsOpen&&ReferenceEquals(menu.PlacementTarget,more)&&item.IsEnabled,$"actual document menu refused {caption}: {item.ToolTip}");return item;
        }
        DataGrid? watch=null;ContextMenu? opened=null;int opens=0;
        EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>
        {if(watch is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watch)){opened=menu;opens++;}}));
        MenuItem RowMenu(long summary)
        {
            var grid=Grid();var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsAreaSummary&&r.Id==summary);var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible);
            main.Activate();grid.ScrollIntoView(row,col);grid.UpdateLayout();var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("actual exact selected summary cell not realized");
            GridEditingChecks.Click(cell,1);Need(!cell.IsEditing&&grid.SelectedItems.Count==1&&ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentCell.Item,row)&&
                ContextMenuTarget.KeyboardCell(grid) is {IsValid:true} target&&ReferenceEquals(target.Item,row),"selected actual area summary or focus unavailable");
            watch=grid;opened=null;var prior=opens;
            try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
                cell.RaiseEvent(args);Need(args.Handled,"actual context route not handled");Program.PumpUntil(()=>opened is {IsOpen:true},"actual area row menu");
                Need(opens==prior+1&&opened is {IsOpen:true}&&ReferenceEquals(opened.PlacementTarget,grid),"wrong actual selected row popup");
                var item=opened!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,rowCaption));Need(item.IsEnabled&&ReferenceEquals(grid.SelectedItem,row),"actual selected-row expand unavailable: "+item.ToolTip);return item;
            }
            finally{if(opened is not null)opened.IsOpen=false;opened=null;watch=null;cell.Focus();}
        }
        void Confirm(string mode,bool yes,long? summary=null)
        {
            Need(Idle(),"actual whole area not idle for prompt");var item=summary.HasValue?RowMenu(summary.Value):DocumentMenu(mode);bool seenPrompt=false;
            CostTabToolbarChecks.OpenModal<Window>(()=>Click(item),dialog=>
            {
                var body=Body(dialog);Need(!seenPrompt&&dialog.GetType()==typeof(Window)&&ReferenceEquals(dialog.Owner,main)&&
                    (mode==wholeCaption?dialog.Title=="Сворачивание в м²"&&body.Contains("на всё КП",StringComparison.Ordinal)&&body.Contains($"{children.Count} строк в {all.Count} группах.",StringComparison.Ordinal):
                    dialog.Title=="Развернуть м²"&&body.Contains(summary.HasValue?"Развернуть только выбранную строку м²? Остальные группы и цены не изменятся.":"Развернуть все оставшиеся группы м² по исходному снимку?",StringComparison.Ordinal)),"wrong exact area confirmation");
                var no=Choice(dialog,"Нет");var accept=Choice(dialog,"Да");Need(no.IsDefault&&!accept.IsDefault,"area prompt must default No");seenPrompt=true;Click(yes?accept:no);
            });Need(seenPrompt,"actual exact owned prompt absent");
        }
        using(var attempt=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(attempt,new{Database,DatabaseGuid,Deployment,Epoch,Document,ObjectId,StartedUtc=DateTime.UtcNow});
        Frame(0,all);Confirm(wholeCaption,false);WaitFor("whole cancel",Idle);Frame(0,all);
        Confirm(wholeCaption,true);var collapse=Settle(true,false,1,0);var first=Frame(1,[],collapse);
        var oldPage=page;var oldSession=session;var checkpoint=(SqlWriteFeedCursor)M("_scopedCursor")!;var host=Named<ContentControl>(main,"PageHost");
        void Close()
        {
            main.RetentionClose();Program.PumpUntil(()=>host.Content is null&&main.RetentionCacheState() is {Settled:true,OverBudget:false},"ordinary clean cache detachment");
        }
        void Visit(int id,int owner)
        {
            main.RetentionOpen(id);Program.PumpUntil(()=>host.Content is EstimateView view&&view.IsLoaded&&view.IsEnabled&&main.IsCurrentEstimatePage(id,owner,view)&&
                view.ScopedNonce==nonce&&view.ScopedCursor is {} read&&read.IsSameCompletedCheckpoint(checkpoint)&&view.CanTransferDocument,"ordinary native visit "+id);
        }
        Close();foreach(var v in visitors){Visit(v.Id,v.Owner);Close();}Need(!main.RetentionContains(oldPage),"ordinary cache did not evict prior owner");
        Visit(Document,ObjectId);page=(EstimateView)host.Content;session=(Guid)M("_scopedSession")!;WaitFor("actual reopened whole snapshot",Idle);
        Need(!ReferenceEquals(page,oldPage)&&session!=oldSession&&History().Length==0&&History(false).Length==0&&!Undo().IsEnabled&&!Redo().IsEnabled&&
            F(M("_scopedPublishedArea"),"Reopened") is SqlAreaBySystemCommand.ReopenedSource reopened&&reopened.CanExpand(session,null)&&!reopened.CanExpand(oldSession,null)&&
            first.Groups.Values.All(id=>reopened.CanExpand(session,id)),"reopened page acquired foreign Undo or lost selected expansion");
        var again=Frame(1,[],collapse);Need(again.Section==first.Section&&again.Groups.OrderBy(p=>p.Key).SequenceEqual(first.Groups.OrderBy(p=>p.Key)),"whole native reopen changed original generated IDs");
        int selected=first.Groups.Keys.Min();var one=new HashSet<int>{selected};var sibling=first.Groups.Where(x=>x.Key!=selected).ToArray();
        Confirm(rowCaption,false,first.Groups[selected]);WaitFor("selected row cancel",Idle);Frame(1,[],collapse);
        Confirm(rowCaption,true,first.Groups[selected]);var partial=Settle(true,true,1,0);var left=Frame(2,one,partial);
        Need(left.Section==first.Section&&sibling.All(p=>left.Groups.TryGetValue(p.Key,out var id)&&id==p.Value),"partial expansion retired a sibling or generated section");
        Click(Undo());var partialUndo=Settle(false,false,0,1);var renewed=Frame(3,[],partialUndo);
        Need(renewed.Section==first.Section&&renewed.Groups[selected]!=first.Groups[selected]&&sibling.All(p=>renewed.Groups.TryGetValue(p.Key,out var id)&&id==p.Value),"selected own Undo did not create only its fresh summary");
        Click(Redo());var partialRedo=Settle(true,true,1,0);left=Frame(4,one,partialRedo);
        Need(left.Section==first.Section&&sibling.All(p=>left.Groups.TryGetValue(p.Key,out var id)&&id==p.Value),"selected own Redo changed remaining group");
        Confirm(Expand,true);var rest=Settle(true,true,2,0);Frame(5,all,rest);
        Click(Undo());var restUndo=Settle(false,false,1,1);var remainders=Frame(6,one,restUndo);
        Need(remainders.Section!=first.Section&&!remainders.Groups.Values.Intersect(first.Groups.Values).Any()&&!remainders.Groups.Values.Contains(renewed.Groups[selected]),"own remaining Undo reused a retired section or summary");
        Click(Redo());var restRedo=Settle(true,true,2,0);Frame(7,all,restRedo);Need(seen.Count==7,"whole-area distinct receipt count differs");
        Console.WriteLine($"WHOLE_PARTIAL_RESULT actual_whole=true actual_reopen=true distinct_sessions=true foreign_undo=false selected_context_cancel=true selected_expand=true selected_undo_redo=true all_remaining_expand=true remaining_undo_redo=true native_raw_restored=true journal=7 original_section={first.Section} new_section={remainders.Section} groups={all.Count} children={children.Count} old_session={oldSession} reopen_session={session}");return 0;
    }
}
