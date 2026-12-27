using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

// The actual shared WPF clipboard-replace dialog, tested with detached
// incoming rows. No clipboard access, database, file, writer or Accept click.
internal static class ReplaceDialogResizeChoiceChecks
{
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("REPLACE_RESIZE_CHOICE: "+why);
    }
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static IToggleProvider ToggleProvider(CheckBox box)=>
        (IToggleProvider)(new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)??
            throw new InvalidOperationException("Actual checkbox has no toggle provider"));
    private static ReplaceDialog.ReplaceRowData Row(string prefix,int i)=>
        new(prefix+"-name-"+i,prefix+"-unit-"+i,i+2,0m,null,false);
    private static ReplacePreviewRow[] Preview(ReplaceDialog dialog)=>Named<DataGrid>(dialog,"PreviewGrid").Items.OfType<ReplacePreviewRow>().ToArray();
    private static void ResizePayload(ReplaceDialog dialog,IReadOnlyList<ReplaceDialog.ReplaceRowData> incoming,int oldCount)
    {
        var choices=dialog.ComputeResult();var preview=Preview(dialog);
        Need(choices.Count==incoming.Count&&preview.Length==Math.Max(oldCount,incoming.Count),"wrong resize writer/preview row counts");
        for(var i=0;i<incoming.Count;i++)
        {
            var actual=choices[i];var expected=incoming[i];var shown=preview[i];
            Need(actual.Name==expected.Name&&actual.Unit==expected.Unit&&actual.Qty==expected.Qty&&
                actual.Price is null&&actual.PurchasePrice is null&&shown.NewName==expected.Name&&shown.NewUnit==expected.Unit,
                "resize mandatory incoming name/unit/qty or preview changed");
        }
        if(oldCount>incoming.Count)
            Need(preview.Skip(incoming.Count).All(row=>row.NewName=="\u0423\u0434\u0430\u043b\u0435\u043d\u043e"&&row.NewUnit==""&&row.NewQty==""&&row.NewPrice==""),
                "removed old tail changed resize preview semantics");
    }
    private static void ActualCancel(ReplaceDialog dialog)
    {
        var cancel=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog).Single(b=>b.IsCancel);
        Need(cancel.IsEnabled&&cancel.IsVisible,"actual Cancel button unavailable");
        ((IInvokeProvider)new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private static void Modal(int oldCount,int incomingCount,bool requireFixed)
    {
        var old=Enumerable.Range(1,oldCount).Select(i=>Row("OLD",i)).ToArray();
        var incoming=Enumerable.Range(1,incomingCount).Select(i=>Row("NEW",i)).ToArray();
        var dialog=new ReplaceDialog(old,incoming,[]){ShowInTaskbar=false,ShowActivated=true};
        bool checkedActual=false;Exception? failure=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            if(!dialog.IsLoaded||!dialog.IsVisible)return;
            timer.Stop();
            try
            {
                var name=Named<CheckBox>(dialog,"TakeName");var unit=Named<CheckBox>(dialog,"TakeUnit");
                var qty=Named<CheckBox>(dialog,"TakeQty");
                var accept=Named<Button>(dialog,"AcceptButton");
                Need(name.IsVisible&&unit.IsVisible&&qty.IsVisible&&accept.IsEnabled&&dialog.SameCount==(oldCount==incomingCount),
                    "actual dialog controls not ready");
                if(oldCount!=incomingCount)
                {
                    Need(name.IsChecked==true&&unit.IsChecked==true&&qty.IsChecked==true&&!qty.IsEnabled,
                        "actual resize mandatory checkbox initial values differ");
                    Need(name.IsEnabled==!requireFixed&&unit.IsEnabled==!requireFixed,
                        "resize name/unit availability differs from expected baseline/fixed");
                    ResizePayload(dialog,incoming,oldCount);
                    if(!requireFixed)
                    {
                        // Actual Toggle provider uses the mounted checkbox
                        // control and its existing Checked/Unchecked route.
                        ToggleProvider(name).Toggle();ToggleProvider(unit).Toggle();
                        Need(name.IsChecked==false&&unit.IsChecked==false,"baseline user toggles were not admitted");
                        ResizePayload(dialog,incoming,oldCount); // visible choices ignored by mandatory resize payload
                    }
                    else
                    {
                        foreach(var box in new[]{name,unit,qty})
                        {
                            var refused=false;
                            try{ToggleProvider(box).Toggle();}
                            catch(ElementNotEnabledException){refused=true;}
                            Need(refused&&box.IsChecked==true,"disabled mandatory checkbox admitted a user toggle");
                        }
                        ResizePayload(dialog,incoming,oldCount);
                        Need(!name.IsKeyboardFocused&&!unit.IsKeyboardFocused&&!qty.IsKeyboardFocused,
                            "disabled mandatory choice received initial keyboard focus");
                    }
                    Console.WriteLine($"REPLACE_RESIZE_CHOICE case={oldCount}->{incomingCount} actual_name_unit_enabled={name.IsEnabled&&unit.IsEnabled} actual_user_toggles_ignored={!requireFixed} forced_checked={name.IsChecked==true&&unit.IsChecked==true} incoming_payload_exact=true preview_exact=true no_writer=true");
                }
                else
                {
                    Need(name.IsEnabled&&unit.IsEnabled&&qty.IsEnabled&&name.IsChecked==true&&unit.IsChecked==true,
                        "equal row count lost existing optional fields");
                    ToggleProvider(name).Toggle();ToggleProvider(unit).Toggle();
                    Need(name.IsChecked==false&&unit.IsChecked==false,"equal count optional checkbox not user-toggleable");
                    var choices=dialog.ComputeResult();var preview=Preview(dialog);
                    Need(choices.Count==incoming.Length&&preview.Length==incoming.Length&&
                        choices.All(c=>c.Name is null&&c.Unit is null)&&
                        preview.Select(r=>r.NewName).SequenceEqual(old.Select(r=>r.Name))&&
                        preview.Select(r=>r.NewUnit).SequenceEqual(old.Select(r=>r.Unit)),
                        "equal-count unselect did not retain original name/unit payload");
                    ToggleProvider(name).Toggle();ToggleProvider(unit).Toggle();
                    Need(dialog.ComputeResult().Select(c=>c.Name).SequenceEqual(incoming.Select(r=>r.Name))&&
                        dialog.ComputeResult().Select(c=>c.Unit).SequenceEqual(incoming.Select(r=>r.Unit)),
                        "equal-count reselect did not restore incoming payload");
                    Console.WriteLine("REPLACE_RESIZE_CHOICE case=equal actual_optional_toggles=true old_fields_retained=true reselect_incoming=true no_writer=true");
                }
                checkedActual=true;ActualCancel(dialog);
            }
            catch(Exception ex){failure=ex;dialog.Close();}
        };
        timer.Start();
        bool? result;
        try{result=dialog.ShowDialog();}
        finally{timer.Stop();}
        if(failure is not null)throw failure;
        Need(checkedActual&&result!=true&&!dialog.IsVisible,"actual Cancel did not close the tested modal without Accept");
    }
    internal static int Run(bool requireFixed)
    {
        Application? app=null;
        var oldPrice=ReplaceDialog.LastPriceMode;var oldMarkup=ReplaceDialog.LastMarkup;var oldQty=ReplaceDialog.LastReplaceQty;
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1","isolated test desktop required");
            app=Program.CreateApplication();GridEditInteraction.Install();
            ReplaceDialog.LastPriceMode="none";ReplaceDialog.LastReplaceQty=false;
            using var timeout=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("REPLACE_RESIZE_CHOICE timeout in isolated modal check");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(75),Timeout.InfiniteTimeSpan);
            Modal(2,1,requireFixed);Modal(1,2,requireFixed);Modal(2,2,requireFixed);
            Console.WriteLine($"REPLACE_RESIZE_CHOICE_RESULT mode={(requireFixed?"fixed":"baseline")} actual_modals=3 resize_choices_correct={requireFixed} shrink_and_grow=true equal_count_optional=true actual_cancel_3=true clipboard_file_sql_writer=false");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            ReplaceDialog.LastPriceMode=oldPrice;ReplaceDialog.LastMarkup=oldMarkup;ReplaceDialog.LastReplaceQty=oldQty;
            app?.Shutdown();
        }
    }
}
