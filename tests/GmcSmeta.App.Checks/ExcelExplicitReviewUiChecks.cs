using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Genuine detached comparison/planner and real routed existing review controls.
// Never connects to SQL, opens a workbook or manufactures application evidence.
internal static class ExcelExplicitReviewUiChecks
{
    private static readonly Guid Epoch=Guid.NewGuid();
    private static readonly SqlWriteFeedCursor Cursor=new(Epoch,20,1,5);
    private static readonly SqlSectionIdentity Identity=new(42,8,Epoch,"","kp",51,null,null,"",null,"КП",null,false,true);
    private static readonly string Hash=new('a',64);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    private const string RootTitle="Подтверждение соответствия Excel → SQL",ChildTitle="Соответствие комплектующих",ConfirmTitle="Ручное соответствие";
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("EXCEL_EXPLICIT_REVIEW_UI: "+why);}
    private static T Field<T>(object value,string name)=>(T)value.GetType().GetField(name,Members)!.GetValue(value)!;
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T found)yield return found;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static Button ButtonNamed(Window window,string caption)=>Visuals<Button>(window).Single(b=>Equals(b.Content,caption));
    private static void Click(Button button)
    {Need(button.IsEnabled&&button.IsVisible,"unavailable actual button: "+button.Content);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static string Text(Window window)=>string.Join("\n",Visuals<TextBlock>(window).Select(t=>t.Text));
    private static ExcelExistingDbRow Old(long id,string source)=>new(id,7,null,"Раздел","","1","Ручная марка","м",2m,100m,20m,10m,"Примечание","",3,
        ExcelSourceIdentity.Initial("{\"keep\":{\"id\":12}}",source,2m),false,false,true);
    private static ExcelImportPosition Pos(string name,int row,string unit="м",decimal qty=2)=>new(){Name=name,Unit=unit,Number="1",Quantity=qty,SourceRow=row};
    private sealed record Fixture(ExcelImportResult Imported,ExcelImportBlock Block,ExcelExistingDbRow[] Native,
        ExcelExistingSourceRow[] Source,ExcelExistingUpdatePlan Plan,ExcelExistingUpdatePlan.ScopedMappingOffer? Offer);
    private static Fixture Make(ExcelImportBlock block,ExcelExistingDbRow[] native,ExcelExistingSectionIdentity[] sections)
    {
        var imported=new ExcelImportResult{FileName="synthetic-review-only.xlsx"};imported.Blocks.Add(block);
        var source=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        var plan=ExcelExistingUpdatePlan.Build(42,SqlServerExcelExistingUpdate.ScopedSpecificationRevision(Cursor),Hash,native,source,
            sections.Select(s=>s.Name).ToArray(),composition:new(42,8,"",sections));
        return new(imported,block,native,source,plan,plan.ScopedQuantityMapping(Identity,allowFamilyAppend:false));
    }
    private static Fixture DuplicateSectionRefusal()
    {
        var block=new ExcelImportBlock{Sheet="Два физических раздела",FirstRow=2,LastRow=6};
        var a=new ExcelImportSection{Name="П1"};var b=new ExcelImportSection{Name="п1"};
        a.Positions.Add(Pos("Клапан",3,qty:3));b.Positions.Add(Pos("клапан",5,qty:3));block.Sections.Add(a);block.Sections.Add(b);
        return Make(block,[Old(45,"Клапан") with {SystemId=71,SectionPath="П1"},Old(73,"клапан") with {SystemId=72,SectionPath="п1",SourceRow=7}],
            [new(71,null,"П1",null),new(72,null,"п1",null)]);
    }
    private static Fixture Families()
    {
        var independent=Old(1,"Труба");
        var parent=Old(11,"Группа") with {Name="Ручная группа",Quantity=7m,HasChildren=true,HasDependencies=true,OrdinaryFamilyChildCount=2,SourceRow=10};
        var twin=parent with {Id=21,SourceRow=20};
        var child=Old(12,"Крепёж") with {Name="Ручная деталь",Quantity=8m,ParentId=11,ParentName=parent.Name,HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=11};
        var duplicate=child with {Id=13,SourceRow=12};var other=child with {Id=22,ParentId=21,ParentName=twin.Name,SourceRow=21};var otherTwin=other with {Id=23,SourceRow=22};
        var block=new ExcelImportBlock{Sheet="Лист семей",FirstRow=2,LastRow=9};
        var section=new ExcelImportSection{Name=independent.SectionPath};block.Sections.Add(section);
        section.Positions.Add(Pos("Труба",3,qty:3));
        var first=Pos("Группа",4);first.Children.Add(Pos("Крепёж",5,qty:3));first.Children.Add(Pos("Крепёж",6,qty:3));
        var second=Pos("Группа",7);second.Children.Add(Pos("Крепёж",8,qty:3));second.Children.Add(Pos("Крепёж",9,qty:3));
        section.Positions.Add(first);section.Positions.Add(second);
        return Make(block,[independent,parent,child,duplicate,twin,other,otherTwin],[new(7,null,"Раздел",null)]);
    }
    private sealed record Preview(ExcelExistingUpdatePreviewWindow Window,SqlServerExcelExistingUpdate.ScopedSpecificationPreview Result,Func<int> Reads);
    private static Preview Open(Window owner,Fixture fixture)
    {
        var result=new SqlServerExcelExistingUpdate.ScopedSpecificationPreview(fixture.Plan.Differences,"Detached exact comparison",Cursor,null,
            "Запись недоступна: нет нативного подтверждения в этой проверке.",Mapping:fixture.Offer);
        int reads=0;
        var scope=new ExcelExistingUpdatePreviewWindow.ScopedComparison((block,token,choices)=>
        {
            token.ThrowIfCancellationRequested();Need(ReferenceEquals(block,fixture.Block)&&choices is null,"unexpected read/review beyond partial pair");
            reads++;return Task.FromResult(result);
        },cursor=>cursor is null||cursor==Cursor);
        var doc=new DocRow(42,8,"kp","КП","Synthetic review","Synthetic review","","",false,0,0,0,0);
        var window=new ExcelExistingUpdatePreviewWindow(owner,fixture.Imported,[doc],8,"",
            Path.Combine(Path.GetTempPath(),"s01-detached-review-only-"+Guid.NewGuid().ToString("N")+".xlsx"),Hash,scope);
        window.Show();window.UpdateLayout();Program.PumpUntil(()=>window.IsLoaded&&window.IsVisible,"actual Excel comparison window");
        Click(Field<Button>(window,"_compare"));
        Program.PumpUntil(()=>ReferenceEquals(Field<object?>(window,"_scopedResult"),result)&&!Field<bool>(window,"_busy"),"actual comparison publication");
        Need(reads==1&&window.Plan is null&&!Field<Button>(window,"_confirm").IsEnabled,"detached preview granted apply or legacy path");
        return new(window,result,()=>reads);
    }
    private static void SelectRoot(Preview preview,ExcelExistingSourceRow source)
    {
        var grid=Field<DataGrid>(preview.Window,"_grid");
        grid.SelectedItem=preview.Result.Differences.Single(r=>r.Source==source);
        Need(Field<Button>(preview.Window,"_resolve").IsEnabled&&!Field<Button>(preview.Window,"_confirm").IsEnabled,"actual explicit review unavailable or apply enabled");
    }
    private static void InspectState(Preview preview,int count)
    {
        Need(preview.Reads()==1&&ReferenceEquals(Field<object?>(preview.Window,"_scopedResult"),preview.Result)&&preview.Window.Plan is null&&
            preview.Window.ApprovedScopedRows is null&&Field<ExcelExistingUpdatePlan.ScopedMappingChoice[]>(preview.Window,"_mappingChoices").Length==count&&
            !Field<Button>(preview.Window,"_confirm").IsEnabled&&preview.Result.Differences.All(d=>!d.Apply),"review mutated preview, triggered a write path or changed checked rows");
    }
    private static void Review(Preview preview,Fixture fixture,ExcelExistingUpdatePlan.ScopedMappingRow row,bool yes,bool remainingOnly=false,bool cancelFamily=false)
    {
        Window? root=null,child=null;Exception? failure=null;int stage=0,completed=0;
        uint thread=GetCurrentThreadId();
        var target=row.Candidates.Single(c=>c.Id==(remainingOnly?11:21));
        var family=remainingOnly?null:row.FamilyReviewFor(target.Id);
        Need(remainingOnly||family is {Rows.Count:2},"genuine detached nested 1:1 family offer missing");
        var expectedSource=SqlServerExcelExistingUpdate.ReviewSourceText(fixture.Block,row.Source);
        var expectedTarget=SqlServerExcelExistingUpdate.ReviewNativeText(target);
        string[] familyLabels=remainingOnly?[]:family!.Rows.Select((r,i)=>SqlServerExcelExistingUpdate.ReviewSourceText(fixture.Block,r.Source)+" → "+
            SqlServerExcelExistingUpdate.ReviewNativeText(r.Candidates.Single(c=>c.Id==(i==0?23:22)))).ToArray();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        void Later(Action action)=>preview.Window.Dispatcher.BeginInvoke(DispatcherPriority.Background,action);
        timer.Tick+=(_,_)=>
        {
            try
            {
                if(stage==0)
                {
                    root=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,preview.Window)&&w.Title==RootTitle);
                    if(root is null)return;
                    var list=Visuals<ListBox>(root).Single();var accept=ButtonNamed(root,"Подтвердить выбор");
                    Need(list.SelectedIndex==-1&&!accept.IsEnabled&&Text(root).Contains(expectedSource,StringComparison.Ordinal),"root dialog lacked exact source or preselected a candidate");
                    var options=list.Items.Cast<object>().Select((o,index)=>(Text:o.ToString()??"",Index:index)).ToArray();
                    Need(options.Count(o=>o.Text.StartsWith("SQL ID ",StringComparison.Ordinal))==(remainingOnly?1:2)&&
                        options.Any(o=>o.Text.Contains(expectedTarget,StringComparison.Ordinal)),"wrong physical native option list");
                    if(remainingOnly)
                    {
                        Need(!options.Any(o=>o.Text.StartsWith("SQL ID 21 ",StringComparison.Ordinal)),"already explicitly pinned SQL ID offered to another root");
                        stage=4;Later(()=>Click(ButtonNamed(root,"Отмена")));return;
                    }
                    Need(options.Any(o=>o.Text.StartsWith("SQL ID 11 ",StringComparison.Ordinal)),"missing competing physical root");
                    list.SelectedIndex=options.Single(o=>o.Text.Contains(expectedTarget,StringComparison.Ordinal)).Index;
                    Need(accept.IsEnabled,"real root selection did not enable next review");
                    stage=1;Later(()=>Click(accept));return;
                }
                if(stage==1)
                {
                    child=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,root)&&w.Title==ChildTitle);
                    if(child is null)return;
                    var selectors=Visuals<ComboBox>(child).ToArray();var accept=ButtonNamed(child,"Подтвердить комплектующие");
                    Need(selectors.Length==2&&selectors.All(c=>c.SelectedIndex==-1)&&!accept.IsEnabled,"nested review preselected child or accepted incomplete family");
                    var cancel=ButtonNamed(child,"Отмена");
                    Need(selectors.Select(c=>c.TabIndex).SequenceEqual([0,1])&&accept.TabIndex==2&&cancel.TabIndex==3,
                        "component review keyboard order must follow the physical source rows, then explicit actions");
                    Need(selectors[0].IsKeyboardFocusWithin||ReferenceEquals(FocusManager.GetFocusedElement(child),selectors[0]),
                        "first unresolved component selector must receive initial focus");
                    Need(cancel.IsCancel&&!cancel.IsDefault&&!accept.IsDefault,"component review must cancel on Escape and never default to mapping");
                    for(int i=0;i<2;i++)
                    {
                        Need(Text(child).Contains(SqlServerExcelExistingUpdate.ReviewSourceText(fixture.Block,family!.Rows[i].Source),StringComparison.Ordinal),"missing exact child physical source");
                        var choices=selectors[i].Items.Cast<object>().Select((o,index)=>(Text:o.ToString()??"",Index:index)).ToArray();
                        Need(choices.Length==2&&choices.All(c=>c.Text.Contains("родитель SQL ID 21",StringComparison.Ordinal)),"incorrect native child parent/candidates");
                        selectors[i].SelectedIndex=choices.Single(o=>o.Text.StartsWith($"SQL ID {(i==0?23:22)} ",StringComparison.Ordinal)).Index;
                        Need(accept.IsEnabled==(i==1),"incomplete child mapping accepted or complete family refused");
                    }
                    Need(!accept.IsDefault,"complete mapping must still require an explicit action");
                    if(cancelFamily){stage=3;Later(()=>Click(cancel));return;}
                    stage=2;Later(()=>Click(accept));return;
                }
                if(stage==2 && root is not null)
                {
                    bool Validate(string text,bool defaultNo)
                    {
                        Need(defaultNo&&text.Contains(expectedSource,StringComparison.Ordinal)&&text.Contains(expectedTarget,StringComparison.Ordinal)&&
                            familyLabels.All(label=>text.Contains(label,StringComparison.Ordinal)),"final actual confirmation lost physical IDs/rows or default No");
                        stage=yes?4:3;return yes;
                    }
                    AnswerPrompt(root,thread,Validate);return;
                }
                if(stage==3&&root is {IsVisible:true})
                {stage=4;Later(()=>Click(ButtonNamed(root,"Отмена")));}
            }
            catch(Exception ex)
            {
                failure=ex;timer.Stop();
                if(root is not null)AnswerPrompt(root,thread,(_,_)=>false);
                if(child is {IsVisible:true})child.DialogResult=false;
                if(root is {IsVisible:true})root.DialogResult=false;
            }
        };
        using var watchdog=new System.Threading.Timer(_=>{if(Interlocked.CompareExchange(ref completed,1,0)==0)
            {Console.Error.WriteLine("EXCEL_EXPLICIT_REVIEW_UI timeout at stage "+stage+"; no external dialog will be dismissed");Environment.Exit(1);}},null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
        timer.Start();try{Click(Field<Button>(preview.Window,"_resolve"));Program.PumpUntil(()=>!Field<bool>(preview.Window,"_busy"),"explicit review returned");}
        finally{timer.Stop();Interlocked.Exchange(ref completed,1);}
        if(failure is not null)throw new InvalidOperationException("Actual review failed",failure);
        Need(stage==4,"actual review did not reach expected modal outcome");
    }
    private static void AnswerPrompt(Window owner,uint thread,Func<string,bool,bool> answer)
    {
        var themed=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,owner)&&w.Title==ConfirmTitle);
        if(themed is not null)
        {
            var buttons=Visuals<Button>(themed).ToArray();
            bool yes=answer(Text(themed),buttons.SingleOrDefault(b=>b.IsDefault)?.Content?.ToString()=="Нет");
            Click(buttons.Single(b=>Equals(b.Content,yes?"Да":"Нет")));return;
        }
        nint ownerHandle=new WindowInteropHelper(owner).Handle;Exception? failure=null;
        EnumThreadWindows(thread,(window,_)=>
        {
            var cls=new StringBuilder(32);GetClassName(window,cls,cls.Capacity);
            var title=new StringBuilder(256);GetWindowText(window,title,title.Capacity);
            if(!IsWindowVisible(window)||cls.ToString()!="#32770"||title.ToString()!=ConfirmTitle||GetWindow(window,4)!=ownerHandle)return true;
            var content=new StringBuilder();
            EnumChildWindows(window,(control,_)=>{var text=new StringBuilder(32768);GetWindowText(control,text,text.Capacity);content.AppendLine(text.ToString());return true;},0);
            bool yes=false;
            try{yes=answer(content.ToString(),(SendMessage(window,0x400,0,0).ToInt64()&0xffff)==7);}
            catch(Exception ex){failure=ex;}
            EndDialog(window,yes?6:7);return false;
        },0);
        if(failure is not null)throw new InvalidOperationException("Owned native confirmation failed",failure);
    }
    private delegate bool Visitor(nint window,nint state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread,Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window,Visitor visitor,nint state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window,uint message,nint wparam,nint lparam);
    [DllImport("user32.dll")] private static extern bool EndDialog(nint window,nint response);

    internal static int Run()
    {
        Window? owner=null;Preview? preview=null;
        try
        {
            owner=new Window{Title="S01 detached explicit review check",Width=300,Height=180,ShowInTaskbar=false};owner.Show();owner.UpdateLayout();
            var refused=DuplicateSectionRefusal();Need(refused.Offer is null&&refused.Plan.Differences.All(r=>r.Source is null||r.Kind==ExcelExistingChangeKind.Ambiguous),"duplicate normalized physical section incorrectly resolved");
            preview=Open(owner,refused);Need(Field<Button>(preview.Window,"_resolve").Visibility==Visibility.Collapsed,"duplicate native section must not offer guessed mapping");InspectState(preview,0);preview.Window.Close();preview=null;
            var fixture=Families();var offer=fixture.Offer??throw new InvalidOperationException("genuine scoped family review unavailable");
            Need(offer.Rows.Select(r=>r.Source.SourceRow).SequenceEqual([4,7])&&offer.Rows.All(r=>r.Candidates.Select(c=>c.Id).Order().SequenceEqual([11L,21L])),"unexpected detached parent candidate set");
            var nativeBefore=fixture.Native.ToArray();var sourceBefore=fixture.Source.ToArray();
            preview=Open(owner,fixture);var first=offer.Rows[0];var other=offer.Rows[1];
            SelectRoot(preview,first.Source);Review(preview,fixture,first,yes:false,cancelFamily:true);InspectState(preview,0);
            SelectRoot(preview,first.Source);Review(preview,fixture,first,yes:false);InspectState(preview,0);
            SelectRoot(preview,first.Source);Review(preview,fixture,first,yes:true);InspectState(preview,1);
            var choice=Field<ExcelExistingUpdatePlan.ScopedMappingChoice[]>(preview.Window,"_mappingChoices").Single();
            Need(choice.PlanId==offer.PlanId&&choice.Ordinal==first.Source.Ordinal&&choice.ExistingId==21&&
                choice.FamilyChoices is {Count:2} selected&&selected.Select(c=>c.ExistingId).SequenceEqual(new long?[]{23L,22L}),"actual root/child review did not preserve chosen native IDs");
            SelectRoot(preview,other.Source);Review(preview,fixture,other,yes:false,remainingOnly:true);InspectState(preview,1);
            Need(Field<ExcelExistingUpdatePlan.ScopedMappingChoice[]>(preview.Window,"_mappingChoices").Single()==choice&&
                fixture.Plan.Differences.All(r=>!r.Apply)&&fixture.Native.SequenceEqual(nativeBefore)&&
                ExcelExistingUpdatePlan.Flatten([fixture.Block]).SequenceEqual(sourceBefore),"declined remaining explicit pair changed original choice, source or native image or selected write");
            preview.Window.Close();preview=null;
            Console.WriteLine("EXCEL_EXPLICIT_REVIEW_UI_RESULT duplicate_sections_refused=true actual_root_and_nested_dialogs=true component_keyboard_order=true component_cancel_no_write=true default_no=true decline_no_write=true partial_explicit_parent=21 children=23,22 other_still_explicit=true apply_disabled=true sql_connections=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{preview?.Window.Close();owner?.Close();}
    }
}
