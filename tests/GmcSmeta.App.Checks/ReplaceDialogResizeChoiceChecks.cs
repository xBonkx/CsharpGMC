using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

// The actual shared WPF clipboard-replace dialog, tested with detached
// incoming rows. No clipboard access, database, file or writer.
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
    private static void AcceptedSnapshot(int oldCount, int incomingCount, bool changeMode)
    {
        var old = Enumerable.Range(1, oldCount).Select(i => Row("OLD", i)).ToArray();
        var incoming = Enumerable.Range(1, incomingCount)
            .Select(i => new ReplaceDialog.ReplaceRowData("NEW-" + i, "unit-" + i,
                i + 2, 10.25m + i, null, true)).ToArray();
        var dialog = new ReplaceDialog(old, incoming, []) { ShowInTaskbar = false, ShowActivated = true };
        bool exercised = false, closingChanged = false;
        Exception? failure = null;
        IReadOnlyList<ReplaceDialog.ReplaceField>? acceptedPreview = null;
        decimal factor = 1.25m;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (!dialog.IsLoaded || !dialog.IsVisible) return;
            timer.Stop();
            try
            {
                var accept = Named<Button>(dialog, "AcceptButton");
                var name = Named<CheckBox>(dialog, "TakeName");
                var unit = Named<CheckBox>(dialog, "TakeUnit");
                var qty = Named<CheckBox>(dialog, "TakeQty");
                var markupMode = Named<RadioButton>(dialog, "ModeMarkup");
                var priceMode = Named<RadioButton>(dialog, "ModePrice");
                var markup = Named<TextBox>(dialog, "MarkupBox");
                markupMode.IsChecked = true;
                markup.Text = "not-a-number";
                Need(!accept.IsEnabled, "invalid draft markup admitted before acceptance");
                markup.Text = GmcSmeta.Core.Money.EditorText(factor);
                name.IsChecked = unit.IsChecked = qty.IsChecked = true;
                Need(accept.IsEnabled, "valid exact markup did not restore acceptance");
                acceptedPreview = dialog.ComputeResult().ToArray();
                var expected = incoming.Select(r => new ReplaceDialog.ReplaceField(r.Name, r.Unit, r.Qty,
                    decimal.Round(r.Price * factor, 2, MidpointRounding.AwayFromZero), r.Price)).ToArray();
                Need(acceptedPreview.SequenceEqual(expected), "reviewed markup/name/unit/quantity payload unexpected");
                dialog.Closing += (_, _) =>
                {
                    if (changeMode)
                    {
                        name.IsChecked = unit.IsChecked = qty.IsChecked = false;
                        priceMode.IsChecked = true;
                    }
                    else markup.Text = "not-a-number";
                    closingChanged = true;
                };
                exercised = true;
                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; if (dialog.IsVisible) dialog.DialogResult = false; }
        };
        timer.Start();
        bool? result;
        try { result = dialog.ShowDialog(); }
        finally { timer.Stop(); }
        if (failure is not null) throw failure;
        Need(exercised && closingChanged && result == true && acceptedPreview is not null,
            "actual Accept and Closing mutation were not exercised");
        var frozen = dialog.ComputeResult();
        Need(frozen.SequenceEqual(acceptedPreview!), "accepted replacement result followed later controls");
        Need(frozen is IList<ReplaceDialog.ReplaceField> { IsReadOnly: true },
            "accepted replacement result is not a read-only list");
        Need(ReferenceEquals(frozen, dialog.ComputeResult()) && ReplaceDialog.LastMarkup == factor &&
            ReplaceDialog.LastPriceMode == "markup", "accepted result or remembered choice was recomputed after closing");
        Console.WriteLine($"REPLACE_ACCEPT_SNAPSHOT case={oldCount}->{incomingCount} closing_change_mode={changeMode} accepted_payload_frozen=true no_writer=true");
    }

    private static void CanceledClosingReleasesSnapshot()
    {
        var old = new[] { Row("OLD", 1) };
        var incoming = new[] { new ReplaceDialog.ReplaceRowData("NEW", "unit", 3m, 20m, null, true) };
        var dialog = new ReplaceDialog(old, incoming, []) { ShowInTaskbar = false, ShowActivated = true };
        bool exercised = false, canceledClosing = false;
        Exception? failure = null;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (!dialog.IsLoaded || !dialog.IsVisible) return;
            timer.Stop();
            try
            {
                var accept = Named<Button>(dialog, "AcceptButton");
                var name = Named<CheckBox>(dialog, "TakeName");
                var markupMode = Named<RadioButton>(dialog, "ModeMarkup");
                var markup = Named<TextBox>(dialog, "MarkupBox");
                markupMode.IsChecked = true;
                markup.Text = GmcSmeta.Core.Money.EditorText(1.25m);
                name.IsChecked = true;
                Need(accept.IsEnabled && dialog.ComputeResult()[0].Name == "NEW", "first draft not accepted");
                dialog.Closing += (_, e) =>
                {
                    if (canceledClosing) return;
                    e.Cancel = true;
                    canceledClosing = true;
                    name.IsChecked = false;
                };
                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(canceledClosing && dialog.IsVisible && dialog.DialogResult != true &&
                    dialog.ComputeResult()[0].Name is null, "canceled Closing kept stale accepted snapshot");
                exercised = true;
                ActualCancel(dialog);
            }
            catch (Exception ex) { failure = ex; if (dialog.IsVisible) dialog.DialogResult = false; }
        };
        timer.Start();
        bool? result;
        try { result = dialog.ShowDialog(); }
        finally { timer.Stop(); }
        if (failure is not null) throw failure;
        Need(exercised && result != true, "actual Cancel after canceled Closing failed");
        Console.WriteLine("REPLACE_ACCEPT_SNAPSHOT canceled_closing_released=true actual_cancel=true no_writer=true");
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
            if (requireFixed)
            {
                AcceptedSnapshot(2, 2, changeMode: true);
                AcceptedSnapshot(1, 2, changeMode: false);
                CanceledClosingReleasesSnapshot();
                Console.WriteLine("REPLACE_ACCEPT_SNAPSHOT_RESULT 3/3 actual accepted equal/resize, Closing changes cannot alter result; canceled Closing returns to live draft and actual Cancel, no SQL");
            }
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
