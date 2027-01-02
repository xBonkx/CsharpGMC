using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.ComponentModel;
using System.Windows.Controls.Primitives;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;

/// <summary>Real WPF routed events and editors on synthetic rows; no SQL or physical input.</summary>
internal static class GridEditingChecks
{
    public sealed class Row { public string Value { get; set; } = "Исходное значение"; }

    internal static void RunSupplierChecks()
    {
        GridEditInteraction.Install();
        RunSupplierCompletion();
        RunSupplierPromptAndLateNames();
        RunProcurementOrderSupplierList();
        RunProcurementOrderSupplierPickerModes();
        RunProcurementExtraCostIntent();
        RunProcurementMovementVisibleDate();
        Console.WriteLine("PASS supplier completion checks");
    }

    private static void RunProcurementMovementVisibleDate()
    {
        var row=new ProcurementPreviewRow {PositionId=1,Name="Movement",BuyName="Movement",Unit="pc",Qty="1",QuantityValue=1m};
        var owner=new Window {Title="Detached procurement date check",Width=300,Height=180,ShowInTaskbar=false};
        var oldDate=new DateTime(2026,1,7);
        var exactDate=new DateTime(2026,4,3);
        var priorProfile=TableColumnMenu.TestProfileDirectory;
        var profile=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"GmcSmeta-movement-date-"+Guid.NewGuid().ToString("N"));
        TableColumnMenu.TestProfileDirectory=profile;
        try
        {
            owner.Show();
            foreach(var (text,expected) in new (string Text,DateTime? Expected)[]
                {("not-a-date",null),("",null),("03.04.2026",exactDate)})
            {
                var dialog=new ProcurementMovementDialog("in",[row]) {Owner=owner,ShowInTaskbar=false};
                var date=(DatePicker)typeof(ProcurementMovementDialog)
                    .GetField("_date",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(dialog)!;
                date.Language=System.Windows.Markup.XmlLanguage.GetLanguage("ru-RU");
                date.SelectedDate=oldDate;
                Exception? failure=null;
                bool warned=false, visibleDateCorrect=false;
                string phase="show dialog", warningText="";
                var warningTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                warningTimer.Tick+=(_,_)=>
                {
                    var warning=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&
                        ReferenceEquals(w.Owner,dialog));
                    if(warning is null)return;
                    warningText=string.Join(" | ",Descendants<TextBlock>(warning).Select(t=>t.Text));
                    phase="owned warning "+warning.Title+": "+warningText;
                    try
                    {
                        Require(!warned&&warning.Title=="Движение"&&Descendants<TextBlock>(warning).Any(t=>t.Text=="Укажите дату движения."),
                            "Movement validation showed an unexpected owned warning: "+warningText);
                        warned=true;
                        var dismiss=Descendants<Button>(warning).Single(b=>b.IsDefault);
                        dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        phase="warning dismissed";
                    }
                    catch(Exception ex){failure=ex;warning.DialogResult=false;}
                };
                dialog.Loaded+=(_,_)=>dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
                {
                    try
                    {
                        phase="initial visible date";
                        Require(dialog.MovementDate==oldDate,"Valid held movement must expose its initial visible date.");
                        var movementGrid=Descendants<DataGrid>(dialog).Single();
                        Require(movementGrid.Items.OfType<ProcurementMovementDialog.Line>().ToArray() is [var line]&&
                            line.PositionId==1&&line.Quantity==1m,"Synthetic movement lacks the real numeric planned quantity.");
                        date.ApplyTemplate();
                        var editor=Descendants<DatePickerTextBox>(date).Single();
                        Require(editor.Focus(),"Movement date input did not acquire keyboard focus.");
                        phase="typed date "+text;
                        editor.Text=text;
                        Require(date.Text==text&&date.SelectedDate==oldDate,"Test did not retain the old selected date beneath visible typed input.");
                        visibleDateCorrect=dialog.MovementDate==expected;
                        var conduct=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"Провести"));
                        phase="conduct "+text;
                        warningTimer.Start();
                        try{conduct.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                        finally{warningTimer.Stop();}
                        phase="conduct returned "+text;
                        if(failure is not null)throw new InvalidOperationException("Owned movement warning mismatch: "+warningText,failure);
                        if(expected is null)
                        {
                            Require(warned&&dialog.IsVisible&&dialog.DialogResult!=true&&dialog.Items.Count==0&&visibleDateCorrect,
                                "Invalid or blank visible movement date admitted the stale selected date.");
                            var cancel=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"Отмена"));
                            Require(cancel.IsCancel,"Actual movement Cancel is not a WPF cancel action.");
                            var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(cancel);
                            var invoke=peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                as System.Windows.Automation.Provider.IInvokeProvider;
                            Require(invoke is not null,"Actual Cancel has no invoke provider.");
                            phase="cancel requested "+text;
                            invoke!.Invoke();
                        }
                        else
                            Require(!dialog.IsVisible&&dialog.DialogResult==true&&!warned,
                                "Valid movement did not close with an accepted result: "+warningText);
                    }
                    catch(Exception ex)
                    {
                        failure=ex;
                        phase="failed "+phase+": "+ex.Message;
                        if(dialog.IsVisible)dialog.DialogResult=false;
                    }
                }));
                using var watchdog=new System.Threading.Timer(_=>
                {
                    Console.Error.WriteLine("Detached procurement movement date modal timed out at "+phase+"; no external prompt touched.");
                    Environment.Exit(1);
                },null,TimeSpan.FromSeconds(15),Timeout.InfiniteTimeSpan);
                var result=dialog.ShowDialog();
                if(failure is not null)throw new InvalidOperationException("Actual procurement movement date modal failed",failure);
                if(expected is null)
                    Require(result!=true&&warned&&dialog.Items.Count==0,"Invalid date or Cancel returned movement output.");
                else
                {
                    Require(result==true&&!warned&&visibleDateCorrect&&dialog.MovementDate==expected&&dialog.Items is [var item]&&
                        item.PositionId==1&&item.Quantity==1m,"Valid visible ru-RU date did not become the exact accepted movement date.");
                    date.SelectedDate=oldDate.AddDays(1);
                    Require(dialog.MovementDate==expected,"Closed movement date result followed a later picker change.");
                }
            }
            RunProcurementMovementAcceptedDetails(owner, row);
            Console.WriteLine("PASS actual procurement movement date: stale invalid/blank refused, exact ru-RU visible date frozen, Cancel no output (no SQL).");
        }
        finally
        {
            owner.Close();
            TableColumnMenu.TestProfileDirectory=priorProfile;
            if(System.IO.Directory.Exists(profile))System.IO.Directory.Delete(profile,recursive:true);
        }
    }

    private static void RunProcurementMovementAcceptedDetails(Window owner, ProcurementPreviewRow row)
    {
        foreach (var (name, cancelFirst, cancelAfter) in new[]
                 { ("accept", false, false), ("reaccept", true, false), ("cancel", true, true) })
        {
            var dialog = new ProcurementMovementDialog("out", [row]) { Owner = owner, ShowInTaskbar = false };
            T Field<T>(string field) where T : class => (T)typeof(ProcurementMovementDialog)
                .GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(dialog)!;
            var date = Field<DatePicker>("_date");
            var document = Field<TextBox>("_document");
            var note = Field<TextBox>("_note");
            var direct = Field<CheckBox>("_direct");
            var grid = Field<DataGrid>("_grid");
            date.Language = System.Windows.Markup.XmlLanguage.GetLanguage("ru-RU");
            var first = (Date: new DateTime(2026, 4, 3), Document: "Документ А", Note: "Получатель А", Direct: true);
            var second = (Date: new DateTime(2026, 4, 4), Document: "Документ Б", Note: "Получатель Б", Direct: false);
            var expected = first;
            var late = first;
            var acceptedClosings = 0;
            Exception? failure = null;
            string phase = "show dialog";

            void Draft((DateTime Date, string Document, string Note, bool Direct) value)
            {
                date.SelectedDate = value.Date;
                document.Text = "  " + value.Document + "  ";
                note.Text = "  " + value.Note + "  ";
                direct.IsChecked = value.Direct;
            }
            bool Matches((DateTime Date, string Document, string Note, bool Direct) value) =>
                dialog.MovementDate == value.Date && dialog.Document == value.Document &&
                dialog.Note == value.Note && dialog.DirectToSite == value.Direct;
            bool RawMatches((DateTime Date, string Document, string Note, bool Direct) value) =>
                date.SelectedDate?.Date == value.Date && document.Text.Trim() == value.Document &&
                note.Text.Trim() == value.Note && (direct.IsChecked == true) == value.Direct;
            bool ExactItems() => dialog.Items is [var item] && item.PositionId == row.PositionId && item.Quantity == 1m;

            dialog.Closing += (_, e) =>
            {
                if (dialog.DialogResult != true) return;
                acceptedClosings++;
                try
                {
                    Require(Matches(expected) && ExactItems(), "Movement accepted the wrong pre-closing detail.");
                    late = (expected.Date.AddDays(10), $"Поздний документ {acceptedClosings}",
                        $"Поздний получатель {acceptedClosings}", !expected.Direct);
                    Draft(late);
                    Require(RawMatches(late), "Closing did not actually change the visible movement controls.");
                    Require(Matches(expected) && ExactItems(),
                        "Movement accepted details followed a reentrant Closing mutation.");
                    if (cancelFirst && acceptedClosings == 1) e.Cancel = true;
                }
                catch (Exception ex) { failure = ex; e.Cancel = false; }
            };
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                try
                {
                    var conduct = Descendants<Button>(dialog).Single(b => Equals(b.Content, "Провести"));
                    var cancel = Descendants<Button>(dialog).Single(b => Equals(b.Content, "Отмена"));
                    phase = "real controls and keyboard contract";
                    Require(document.IsKeyboardFocused && date.TabIndex == 0 && document.TabIndex == 1 &&
                        note.TabIndex == 2 && grid.TabIndex == 3 && direct.TabIndex == 4 &&
                        conduct.TabIndex == 5 && cancel.TabIndex == 6 && !conduct.IsDefault && cancel.IsCancel,
                        "Movement modal focus, tab order, or default/cancel contract changed.");
                    Require(direct.IsVisible && direct.IsEnabled, "Real out movement did not expose direct-to-site.");
                    Require(grid.Items.OfType<ProcurementMovementDialog.Line>().ToArray() is [var line] &&
                        line.PositionId == row.PositionId && line.Quantity == 1m,
                        "Movement test did not mount the actual positive quantity row.");

                    phase = "first conduct";
                    Draft(first);
                    Require(Matches(first), "Held movement did not expose the initial visible details.");
                    conduct.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (failure is not null) throw new InvalidOperationException("Movement Closing failed", failure);
                    if (cancelFirst)
                    {
                        phase = "canceled Closing";
                        Require(acceptedClosings == 1 && dialog.IsVisible && dialog.DialogResult != true &&
                            dialog.Items.Count == 0 && RawMatches(late) && Matches(late),
                            "Canceled movement Closing kept a stale accepted result.");
                        if (cancelAfter)
                        {
                            phase = "real Cancel";
                            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(cancel);
                            var invoke = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                as System.Windows.Automation.Provider.IInvokeProvider;
                            Require(invoke is not null, "Movement Cancel has no actual invoke provider.");
                            invoke!.Invoke();
                            return;
                        }
                        phase = "second conduct";
                        expected = second;
                        Draft(second);
                        Require(Matches(second), "Canceled Closing did not admit the new visible draft.");
                        conduct.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (failure is not null) throw new InvalidOperationException("Movement second Closing failed", failure);
                    }
                    Require(!dialog.IsVisible && dialog.DialogResult == true, "Valid movement details did not close.");
                }
                catch (Exception ex)
                {
                    failure = ex;
                    if (dialog.IsVisible) dialog.DialogResult = false;
                }
            }));
            using var watchdog = new System.Threading.Timer(_ =>
            {
                Console.Error.WriteLine("Detached movement accepted details timed out at " + name + " / " + phase);
                Environment.Exit(1);
            }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
            var result = dialog.ShowDialog();
            if (failure is not null) throw new InvalidOperationException("Actual movement details modal failed: " + name, failure);
            if (cancelAfter)
                Require(result != true && acceptedClosings == 1 && dialog.Items.Count == 0 && Matches(late),
                    "Cancel after canceled Closing returned a movement draft.");
            else
                Require(result == true && acceptedClosings == (cancelFirst ? 2 : 1) &&
                    RawMatches(late) && Matches(expected) && ExactItems(),
                    "Closed movement result did not retain the exact last accepted details.");
        }
        Console.WriteLine("PASS actual procurement movement accepted details: real conduct/Closing, canceled close, reaccept and Cancel, focus/default/tab order (no SQL).");
    }

    private static void RunProcurementExtraCostIntent()
    {
        const string Save = "\u0421\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c";
        const string Cancel = "\u041e\u0442\u043c\u0435\u043d\u0430";
        const string WarningTitle = "\u0414\u043e\u043a\u0443\u043f\u043b\u0435\u043d\u043d\u043e\u0435";
        const string WarningText = "\u0417\u0430\u043a\u0443\u043f\u043e\u0447\u043d\u0430\u044f \u0446\u0435\u043d\u0430 \u0434\u043e\u043b\u0436\u043d\u0430 \u0431\u044b\u0442\u044c \u043d\u0435\u043e\u0442\u0440\u0438\u0446\u0430\u0442\u0435\u043b\u044c\u043d\u043e\u0439.";
        var owner = new Window {Title="Detached extra purchase cost intent", Width=300, Height=180, ShowInTaskbar=false};
        try
        {
            owner.Show();
            foreach(var (editing,cost,expected,expectedCost) in new (bool Editing,string Cost,bool Accepted,decimal? ExpectedCost)[]
                { (true,"1000000001",true,null), (true,"-1",true,null), (false,"-1",false,null),
                  (false,"1000000001",false,null), (false,"17.25",true,17.25m) })
            {
                var item = editing ? new ProcurementPreviewRow {PositionId=1, Name="Original", BuyName="Original", Unit="pc",
                    Qty="1", QuantityValue=1m, CostPrice=cost, OutOfKp=true} : null;
                var dialog = new ProcurementExtraDialog(item) {Owner=owner,ShowInTaskbar=false};
                TextBox Field(string name) => (TextBox)typeof(ProcurementExtraDialog)
                    .GetField(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(dialog)!;
                var price = Field("_cost");
                string phase = "show "+editing+" "+cost, warningText = "";
                Exception? failure = null;
                bool warned = false, closingChanged = false;
                var warningTimer = new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                warningTimer.Tick += (_,_) =>
                {
                    var warning = Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&ReferenceEquals(w.Owner,dialog));
                    if(warning is null)return;
                    warningText=string.Join(" | ",Descendants<TextBlock>(warning).Select(t=>t.Text));
                    phase="owned warning "+warning.Title+": "+warningText;
                    try
                    {
                        Require(!warned&&warning.Title==WarningTitle&&Descendants<TextBlock>(warning).Any(t=>t.Text==WarningText),
                            "Unexpected extra purchase warning: "+warningText);
                        warned=true;
                        Descendants<Button>(warning).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch(Exception ex){failure=ex;warning.DialogResult=false;}
                };
                dialog.Loaded+=(_,_)=>dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
                {
                    try
                    {
                        phase="edit visible fields";
                        Require(price.IsEnabled!=editing,"Price editor must only be available on create.");
                        Field("_name").Text="  Extra edited  ";
                        Field("_unit").Text=" pc ";
                        Field("_quantity").Text="2.123456";
                        Require(dialog.PositionName=="Extra edited"&&dialog.Unit=="pc",
                            "Before acceptance the getter must still expose the current trimmed input.");
                        if(editing)Require(price.Text==cost,"Original disabled price was not shown.");
                        else price.Text=cost;
                        if(expected)dialog.Closing+=(_,_) =>
                        {
                            Field("_name").Text="Later valid extra";
                            Field("_unit").Text="set";
                            Field("_quantity").Text="9";
                            price.Text="99";
                            closingChanged=Field("_name").Text=="Later valid extra"&&Field("_unit").Text=="set"&&
                                Field("_quantity").Text=="9"&&price.Text=="99";
                        };
                        var save=Descendants<Button>(dialog).Single(b=>Equals(b.Content,Save));
                        phase="save "+editing+" "+cost;
                        warningTimer.Start();
                        try{save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                        finally{warningTimer.Stop();}
                        if(failure is not null)throw new InvalidOperationException("Warning mismatch: "+warningText,failure);
                        if(expected)
                            Require(!dialog.IsVisible&&dialog.DialogResult==true&&!warned,"Expected acceptance: "+warningText);
                        else
                        {
                            Require(dialog.IsVisible&&dialog.DialogResult!=true&&warned&&dialog.Quantity==0m&&dialog.PurchaseCost is null,
                                "Invalid create price returned purchase intent or closed prematurely.");
                            var cancel=Descendants<Button>(dialog).Single(b=>Equals(b.Content,Cancel));
                            Require(cancel.IsCancel,"Actual extra purchase Cancel is not a WPF cancel action.");
                            var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(cancel);
                            var invoke=peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                as System.Windows.Automation.Provider.IInvokeProvider;
                            Require(invoke is not null,"Actual Cancel lacks invoke provider.");
                            phase="cancel after rejection";
                            invoke!.Invoke();
                        }
                    }
                    catch(Exception ex){failure=ex;phase="failed "+phase; if(dialog.IsVisible)dialog.DialogResult=false;}
                }));
                using var watchdog=new System.Threading.Timer(_=>
                {
                    Console.Error.WriteLine("Detached extra purchase cost modal timed out at "+phase+"; no external prompt touched.");
                    Environment.Exit(1);
                },null,TimeSpan.FromSeconds(15),Timeout.InfiniteTimeSpan);
                var result=dialog.ShowDialog();
                if(failure is not null)throw new InvalidOperationException("Extra purchase cost fixture failed at "+phase,failure);
                if(expected)
                    Require(result==true&&closingChanged&&dialog.PositionName=="Extra edited"&&dialog.Unit=="pc"&&dialog.Quantity==2.123456m&&
                        dialog.PurchaseCost==expectedCost&&!warned,"Extra purchase accepted result followed later controls or returned unsolicited cost.");
                else
                    Require(result!=true&&warned&&dialog.Quantity==0m&&dialog.PurchaseCost is null,"Cancel returned an invalid create intent.");
            }
            Console.WriteLine("PASS actual extra purchase cost intent: two disabled edit prices, invalid create rejected/Cancel, valid cost; all three accepted modes preserve exact trimmed identity, quantity and cost despite Closing input changes (no SQL).");
        }
        finally {owner.Close();}
    }

    private static void RunProcurementOrderSupplierPickerModes()
    {
        const string Choose = "\u0412\u044b\u0431\u0440\u0430\u0442\u044c\u2026";
        const string Create = "\u0421\u043e\u0437\u0434\u0430\u0442\u044c \u0438 \u043d\u0430\u0437\u043d\u0430\u0447\u0438\u0442\u044c";
        const string Clear = "\u041e\u0447\u0438\u0441\u0442\u0438\u0442\u044c \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0430";
        const string Find = "\u041d\u0430\u0439\u0442\u0438";
        const string Assign = "\u041d\u0430\u0437\u043d\u0430\u0447\u0438\u0442\u044c";
        const string Cancel = "\u041e\u0442\u043c\u0435\u043d\u0430";
        var owner = new Window { Title = "Detached order supplier check", Width = 300, Height = 180, ShowInTaskbar = false };
        var row = new ProcurementPreviewRow { PositionId = 1, Name = "Position", Unit = "pc", Qty = "1", QuantityValue = 1m,
            Supplier = "Original", Source = "buy" };
        var choice = new GmcSmeta.Core.Db.SqlSupplierChoice(42, "Existing supplier", Guid.NewGuid());
        Task<GmcSmeta.Core.Db.SqlSupplierChoice.DirectoryPage> Read(string _, long after, CancellationToken token)
            => Task.FromResult(new GmcSmeta.Core.Db.SqlSupplierChoice.DirectoryPage([choice], null));
        static Button ButtonNamed(Window window, string name) => Descendants<Button>(window).Single(b => Equals(b.Content, name));
        static void Click(Window window, string name) => ButtonNamed(window,name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void InvokeCancel(Window window)
        {
            var button = ButtonNamed(window, Cancel);
            Require(button.IsCancel, "Expected actual cancellation action.");
            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
            var invoke = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                as System.Windows.Automation.Provider.IInvokeProvider;
            Require(invoke is not null,"Actual Cancel lacks invoke provider.");
            invoke!.Invoke();
        }
        void DriveModal(Window modalOwner, string action, Action open)
        {
            Exception? failure = null;
            var phase = "open " + action;
            bool acted = false;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_,_) =>
            {
                var picker = Application.Current.Windows.OfType<ProcurementSupplierPickerDialog>()
                    .SingleOrDefault(w => w.IsVisible && ReferenceEquals(w.Owner, modalOwner));
                if (picker is null || acted) return;
                acted = true;
                timer.Stop();
                try
                {
                    picker.UpdateLayout();
                    phase = "check capability " + action;
                    Require(Descendants<Button>(picker).Any(b => Equals(b.Content, Create)) == (action == "create"),
                        "Order picker must not expose unsupported create; standalone picker must retain it.");
                    phase = "invoke " + action;
                    if (action == "assign")
                    {
                        Click(picker, Find);
                        var list = Descendants<ListBox>(picker).Single();
                        Require(list.Items.Count == 1, "Expected one exact supplied directory choice.");
                        list.SelectedIndex = 0;
                        Require(ButtonNamed(picker,Assign).IsEnabled, "Existing supplier assignment not enabled.");
                        Click(picker,Assign);
                    }
                    else if (action == "cancel") InvokeCancel(picker);
                    else if (action == "clear") Click(picker, Clear);
                    else Click(picker, Create);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    if (picker.IsVisible) picker.DialogResult = false;
                }
            };
            using var watchdog = new System.Threading.Timer(_ =>
            {
                Console.Error.WriteLine("Detached order supplier picker timed out at " + phase + "; no external prompt touched.");
                Environment.Exit(1);
            }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
            timer.Start();
            try { open(); }
            finally { timer.Stop(); }
            if (failure is not null) throw new InvalidOperationException("Actual picker modal failed at " + phase, failure);
            Require(acted, "Picker modal did not open: " + action);
        }
        ProcurementOrderDialog? order = null;
        try
        {
            owner.Show();
            order = new ProcurementOrderDialog([row], [], Read, () => true) { Owner = owner, ShowInTaskbar = false };
            order.Show();
            Program.PumpUntil(() => order.IsLoaded && order.IsVisible, "detached order supplier owner");
            order.UpdateLayout();
            Require(!order.ChangesOwnedSupplier && order.SelectedOwnedSupplier is null,"Original supplier should initially be retained.");
            DriveModal(order,"assign", () => Click(order,Choose));
            Require(order.ChangesOwnedSupplier && ReferenceEquals(order.SelectedOwnedSupplier,choice),"Existing exact supplier was not selected.");
            DriveModal(order,"cancel", () => Click(order,Choose));
            Require(order.ChangesOwnedSupplier && ReferenceEquals(order.SelectedOwnedSupplier,choice),"Cancel changed accepted existing supplier.");
            DriveModal(order,"clear", () => Click(order,Choose));
            Require(order.ChangesOwnedSupplier && order.SelectedOwnedSupplier is null,"Explicit clear no longer expresses its own intent.");
            var standalone = new ProcurementSupplierPickerDialog("New supplier name",Read,() => true) { Owner = owner };
            bool? result = null;
            DriveModal(owner,"create", () => result = standalone.ShowDialog());
            Require(result == true && standalone.RequestedName == "New supplier name" && standalone.Choice is null,
                "Standalone picker lost its supported creation-name result.");
            Console.WriteLine("PASS actual nested order supplier picker: unsupported create absent, exact assign/Cancel/explicit clear, standalone create name preserved (no SQL).");
        }
        finally
        {
            if (order?.IsVisible == true) order.Close();
            owner.Close();
        }
    }

    private static void RunProcurementOrderSupplierList()
    {
        var row = new ProcurementPreviewRow { PositionId = 1, Name = "Смета", Unit = "шт", Qty = "1", Supplier = "ООО" };
        var supplierField = typeof(ProcurementOrderDialog)
            .GetField("_supplier", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        ComboBox SupplierBox(ProcurementOrderDialog dialog) => (ComboBox)supplierField.GetValue(dialog)!;
        string[] Source(ComboBox box) => box.ItemsSource as string[]
            ?? throw new Exception("Order dialog must bind one supplier array.");
        void ExactItems(ComboBox box, IEnumerable<string> expected, string context)
        {
            var wanted = expected.ToArray();
            Require(Source(box).SequenceEqual(wanted) && box.Items.Cast<string>().SequenceEqual(wanted), context);
        }

        // Exercise the real order window, not just the list normalizer.
        var small = new ProcurementOrderDialog(new[] { row }, new[] { " Бета ", "Альфа", "альфа", "", "Beta" })
            { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            small.Show();
            small.UpdateLayout();
            var box = SupplierBox(small);
            ExactItems(box, new[] { " Бета ", "Альфа", "Beta" }.Order(StringComparer.CurrentCultureIgnoreCase),
                "Order dialog assigns distinct sorted suppliers as one ItemsSource");
            Require(small.IsLoaded && small.IsVisible && box.Text == row.Supplier,
                "The real order dialog keeps the existing supplier text");
        }
        finally { small.Close(); }

        var sourceChange = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ComboBox))!;
        foreach (var count in new[] { 100, 2501 })
        {
            var names = Enumerable.Range(0, count).Reverse().Select(i => $"Поставщик {i:0000}").ToArray();
            var noisy = count == 2501;
            var input = noisy
                ? new[] { names[0], "", names[0].ToLowerInvariant(), " \t" }.Concat(names.Skip(1)).ToArray()
                : names;
            // Three noisy entries occupy the initial input slice, not three
            // additional accepted names. Full normalization must keep the original spelling.
            var expectedPrefix = names.Take(noisy ? 29 : 32).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            var expectedFull = names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var large = new ProcurementOrderDialog(new[] { row }, input) { ShowActivated = false, ShowInTaskbar = false };
            var box = SupplierBox(large);
            var initial = Source(box);
            int replacements = 0;
            EventHandler onReplace = (_, _) => replacements++;
            sourceChange.AddValueChanged(box, onReplace);
            try
            {
                ExactItems(box, expectedPrefix, "The initial order suggestions are bounded, deduplicated and sorted");
                Require(box.Text == row.Supplier, "Initial order suggestions changed the existing supplier");
                large.Show();
                large.UpdateLayout();
                var openedMs = stopwatch.Elapsed.TotalMilliseconds;
                Require(large.IsLoaded && large.IsVisible && ReferenceEquals(initial, Source(box)),
                    "Real order opening must retain the bounded initial supplier array before dispatch");

                box.ApplyTemplate();
                var editor = box.Template.FindName("PART_EditableTextBox", box) as TextBox
                    ?? throw new Exception("Live order ComboBox lacks its editable text box.");
                var typed = $"Свободное имя {count}";
                editor.Text = typed;
                Require(box.Text == typed && large.Supplier == typed,
                    "Free supplier input in the loaded order editor must be accepted");

                Program.PumpUntil(() => Source(box).Length == count, "background order supplier list");
                var readyMs = stopwatch.Elapsed.TotalMilliseconds;
                ExactItems(box, expectedFull, "The complete supplier list must be exact and sorted");
                Require(replacements == 1 && !ReferenceEquals(initial, Source(box)),
                    "The live order ComboBox must replace its initial array once, not append individual items");
                Require(box.Text == typed && editor.Text == typed && large.Supplier == typed,
                    "Late supplier suggestions must not overwrite text typed in the live order dialog");

                Console.WriteLine($"PASS ORDER_SUPPLIERS {count}: opening={openedMs:F1}ms full={readyMs:F1}ms initial={expectedPrefix.Length} replacements={replacements} freeText=retained");
            }
            finally
            {
                sourceChange.RemoveValueChanged(box, onReplace);
                large.Close();
            }

            // Close a second actual window before processing the queued
            // async result; any late ItemsSource mutation will be observed.
            var closed = new ProcurementOrderDialog(new[] { row }, input)
                { ShowActivated = false, ShowInTaskbar = false };
            var closedBox = SupplierBox(closed);
            var closedInitial = Source(closedBox);
            var closedRaised = false;
            closed.Closed += (_, _) => closedRaised = true;
            int lateReplacements = 0;
            EventHandler onLateReplace = (_, _) => lateReplacements++;
            sourceChange.AddValueChanged(closedBox, onLateReplace);
            try
            {
                closed.Show();
                Require(closed.IsVisible && ReferenceEquals(closedInitial, Source(closedBox)),
                    "Early-close witness must have opened with only the initial array");
                closed.Close();
                Require(closedRaised && !closed.IsVisible, "The early-close window did not actually close");
                var observation = System.Diagnostics.Stopwatch.StartNew();
                Program.PumpUntil(() => observation.ElapsedMilliseconds >= 350, "observe late supplier callback after Close");
                Pump();
                Require(lateReplacements == 0 && ReferenceEquals(closedInitial, Source(closedBox)),
                    "A closed order dialog must not receive the background supplier list");
                ExactItems(closedBox, expectedPrefix, "Closed order suggestions must remain the original bounded list");
                Console.WriteLine($"PASS ORDER_SUPPLIERS_CLOSE {count}: observed={observation.ElapsedMilliseconds}ms lateReplacements={lateReplacements}");
            }
            finally
            {
                sourceChange.RemoveValueChanged(closedBox, onLateReplace);
                if (closed.IsVisible) closed.Close();
            }
        }
    }

    internal static void Run()
    {
        GridSortInteraction.Install();
        RunEntryChecks();
        RunSupplierPromptAndLateNames();
        RunSelectionAndSort();
        RunPasteOwnershipChecks();
    }

    internal static void RunPasteOwnershipChecks()
    {
        RunPreviewRangePaste();
        RunPasteAfterOwnershipChange();
    }

    internal static void RunEntryChecks()
    {
        GridEditInteraction.Install();
        RunRetargetAfterCommit();
        RunPassiveCellEntry();
        RunInteractiveChildEntry();
        RunSupplierCompletion();
        RunMaterialUnitPrices();
        RunSummaryKeyboardEditing();
        RunTypingAfterOwnershipChange();
        RunMouseEditAfterOwnershipChange();
        var row = new Row();
        var font = GmcSmeta.Core.Domain.EstimateVisualPolicy.TableFont(
            (double)Application.Current.FindResource("UiBodySize"), .95, 1.2);
        var editorStyle = (Style)Application.Current.FindResource("PythonGridEditor");
        var grid = new DataGrid { Name = "EstimateGrid", AutoGenerateColumns = false, CanUserAddRows = false,
            FontSize = font.Body, FontFamily = (FontFamily)Application.Current.FindResource("UiFontFamily") };
        grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(nameof(Row.Value)), Width = 240,
            EditingElementStyle = editorStyle });
        // Estimate Name/Price are template columns, unlike the default WPF
        // text column. Editing must focus their inner TextBox as well.
        var display = new FrameworkElementFactory(typeof(TextBlock));
        display.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Value)));
        var input = new FrameworkElementFactory(typeof(TextBox));
        input.SetValue(FrameworkElement.StyleProperty, editorStyle);
        input.SetBinding(TextBox.TextProperty, new Binding(nameof(Row.Value))
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus
        });
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Width = 240,
            CellTemplate = new DataTemplate { VisualTree = display },
            CellEditingTemplate = new DataTemplate { VisualTree = input }
        });
        grid.ItemsSource = new[] { row };
        bool delayTypedFocus=false;TextBox? delayedEditor=null;
        grid.PreparingCellForEdit += (_, e) =>
        {
            if(delayTypedFocus)
            {
                e.EditingElement.ApplyTemplate();
                delayedEditor=GridEditInteraction.FindTextEditor(e.EditingElement)??throw new InvalidOperationException("Delayed test editor unavailable");
                delayedEditor.IsEnabled=false;
            }
            GridEditInteraction.FocusTextEditor(grid,e);
        };
        var host = new Window { Content = grid, Width = 600, Height = 240, ShowInTaskbar = false, ShowActivated = false };
        host.Show();
        host.Activate();
        try
        {
            host.UpdateLayout();
            var cells = Descendants<DataGridCell>(grid).OrderBy(c => c.Column.DisplayIndex).ToArray();
            Require(cells.Length == 2, "Synthetic cells were not realized.");
            foreach (var cell in cells.Concat(cells.Take(1)))
            {
                grid.CurrentCell = new DataGridCellInfo(row, cell.Column);
                Require(cell.Focus(), "Synthetic cell did not acquire keyboard focus.");
                Click(cell, 2);
                Pump();
                Require(cell.IsEditing, "Second click did not open the current cell editor.");
                var editor = GridEditInteraction.FindTextEditor(cell)!;
                Require(editor is not null && editor.IsKeyboardFocusWithin,
                    "The visible editor did not own keyboard focus after edit activation.");
                Require(editor is not null && editor.SelectionLength == editor.Text.Length,
                    "Editor did not select the original text.");
                Require(editor is not null && Math.Abs(editor.FontSize - grid.FontSize) < .001 &&
                    editor.FontFamily.Source == grid.FontFamily.Source,
                    "Text and template editors must inherit table font at the same zoom.");
                editor!.Text = "Новый ввод";
                grid.CancelEdit();
                Pump();
                Require(row.Value == "Исходное значение", "Cancel changed the source row.");
            }
            var target = cells[0];
            grid.CurrentCell = new DataGridCellInfo(row, target.Column);
            target.Focus();
            grid.IsReadOnly = true;
            Click(target, 2);
            Require(!target.IsEditing, "Read-only grid entered edit.");
            grid.IsReadOnly = false;
            EventHandler<DataGridBeginningEditEventArgs> reject = (_, e) => e.Cancel = true;
            grid.BeginningEdit += reject;
            Click(target, 2);
            Require(!target.IsEditing, "Double-click bypassed BeginningEdit guard.");
            grid.BeginningEdit -= reject;
            Click(target, 2);
            Pump();
            GridEditInteraction.FindTextEditor(target)!.Text = "Сохранено";
            Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && row.Value == "Сохранено",
                "Native commit lost the entered text.");
            foreach (var cell in cells)
            {
                grid.CurrentCell = new DataGridCellInfo(row, cell.Column);
                Require(cell.Focus(), "KP cell focus");
                Click(cell, 1);
                var first = cell.Column is DataGridTemplateColumn ? "=" : "П";
                var phases=new List<(string Phase,double Milliseconds)>();
                TextCompositionEventArgs inputEvent;
                using(GridEditInteraction.ObserveInputPhases(grid,(phase,ms)=>phases.Add((phase,ms))))
                    inputEvent=TypeAtCell(cell,first);
                Require(phases.Count(p=>p.Phase=="typing_modifier_snapshot")==1,
                    "Text and template editors: the forwarded first symbol must not poll the keyboard again");
                Require(phases.Any(p=>p.Phase=="typing_native_begin")&&phases.Any(p=>p.Phase=="prepare_focus_total")&&
                    phases.Any(p=>p.Phase is "typing_focus_already" or "typing_focus")&&
                    phases.Any(p=>p.Phase=="typing_forward")&&phases.Any(p=>p.Phase=="typing_insert")&&
                    phases.All(p=>p.Milliseconds>=0),"Optional editor phase observer follows the actual first symbol");
                Require(phases.Count(p=>p.Phase=="prepare_focus_retry_deferred")==
                    phases.Count(p=>p.Phase=="prepare_focus_retry_suppressed") &&
                    phases.All(p=>p.Phase!="prepare_focus_retry_queued"),
                    "A successfully focused native typing gesture must not queue a redundant Loaded focus retry.");
                int observed=phases.Count;
                Require(inputEvent.Handled && cell.IsEditing, "KP one click + typing must start edit");
                var inputEditor = GridEditInteraction.FindTextEditor(cell)!;
                Pump();
                Require(inputEditor.IsKeyboardFocusWithin && inputEditor.Text == first &&
                    inputEditor.SelectionLength == 0, "KP first character must survive deferred focus");
                var next = first == "=" ? "2" : "р";
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, inputEditor, next));
                Pump();
                Require(inputEditor.Text == first + next, "KP next character appends without replacing the first");
                Require(phases.Count==observed,"Disposed optional observer must not record later typing or focus retry");
                Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && row.Value == first + next,
                    "KP native commit must preserve typed value");
                Pump();
            }
            // Simulate an editor which is not yet enabled during preparation.
            // Its synchronous typing bridge cannot deliver the first symbol;
            // the very same guarded Loaded fallback must remain scheduled.
            grid.CurrentCell = new DataGridCellInfo(row,cells[1].Column);
            Require(cells[1].Focus(),"Delayed template cell focus");
            delayTypedFocus=true;
            var delayedPhases=new List<string>();var original=row.Value;
            using(GridEditInteraction.ObserveInputPhases(grid,(phase,_)=>delayedPhases.Add(phase)))
            {
                TypeAtCell(cells[1],"7");
                Require(delayedEditor is not null && cells[1].IsEditing && !delayedEditor.IsEnabled &&
                    delayedPhases.Count(p=>p=="prepare_focus_retry_deferred")==1 &&
                    delayedPhases.Count(p=>p=="prepare_focus_retry_queued")==1 &&
                    !delayedPhases.Contains("prepare_focus_retry_suppressed"),
                    "A genuine synchronous focus failure must retain exactly one guarded Loaded callback.");
                delayTypedFocus=false;delayedEditor!.IsEnabled=true;
                Require(grid.IsKeyboardFocusWithin || cells[1].Focus(),"Delayed editor still belongs to the focused cell.");
                Pump();
                Require(delayedPhases.Count(p=>p=="prepare_focus_retry")==1 && delayedEditor.IsKeyboardFocusWithin &&
                    row.Value==original,"Genuine fallback must focus its original editor without inventing a submitted change.");
            }
            grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);Pump();
            grid.CurrentCell = new DataGridCellInfo(row, cells[1].Column);
            cells[1].Focus();
            grid.BeginningEdit += reject;
            TypeAtCell(cells[1], "Н");
            Require(!cells[1].IsEditing, "KP typing must respect BeginningEdit guard");
            grid.BeginningEdit -= reject;
            Console.WriteLine("Grid routed double-click, adjacent/repeated cells, cancel, commit, direct KP typing and edit guards passed (no SQL).");
        }
        finally { host.Close(); }
    }

    public sealed class PreviewRow
    {
        public string Name { get; set; } = "";
        public decimal Quantity { get; set; }
        public string Locked { get; set; } = "";
    }

    private static void RunPreviewRangePaste()
    {
        Require(PreviewGridPaste.TryParse("\"А\tБ\"\t\"строка\r\n2\"\r\n\"цитата \"\"да\"\"\"\t\"\"\r\n", out var parsed) &&
            parsed.Count == 2 && parsed[0][0] == "А\tБ" && parsed[0][1] == "строка\r\n2" &&
            parsed[1][0] == "цитата \"да\"" && parsed[1][1] == "", "Excel quoted TSV parsing");
        Require(!PreviewGridPaste.TryParse("a\tb\r\nc", out _) &&
            !PreviewGridPaste.TryParse("\"unterminated", out _), "Invalid TSV must be rejected");
        var rows = new[] { new PreviewRow { Name = "A", Quantity = 1 }, new PreviewRow { Name = "B", Quantity = 2 } };
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended };
        var name = new DataGridTextColumn { Binding = new Binding(nameof(PreviewRow.Name)) { Mode = BindingMode.TwoWay }, Width = 120 };
        var qty = new DataGridTextColumn { Binding = new Binding(nameof(PreviewRow.Quantity)) { Mode = BindingMode.TwoWay }, Width = 120 };
        var locked = new DataGridTextColumn { Binding = new Binding(nameof(PreviewRow.Locked)), IsReadOnly = true, Width = 120 };
        grid.Columns.Add(name); grid.Columns.Add(qty); grid.Columns.Add(locked); grid.ItemsSource = rows;
        var host = new Window { Content = grid, Width = 400, Height = 260, ShowInTaskbar = false };
        host.Show();
        try
        {
            host.UpdateLayout();
            grid.CurrentCell = new DataGridCellInfo(rows[0], name);
            string[] allow = [nameof(PreviewRow.Name), nameof(PreviewRow.Quantity)];
            Require(!PreviewGridPaste.TryApply<PreviewRow>(grid, "X\t3\r\nY\tbad", allow, out _) &&
                rows[0].Name == "A" && rows[0].Quantity == 1, "Invalid last cell must not change earlier fields");
            Require(!PreviewGridPaste.TryApply<PreviewRow>(grid, "X\t3\tlocked", allow, out _) &&
                rows[0].Name == "A", "Locked target must refuse whole rectangle");
            var remote = new PreviewRow { Quantity = 99 };
            var rowQuantityBinding = qty.Binding;
            qty.Binding = new Binding(nameof(PreviewRow.Quantity)) { Mode = BindingMode.TwoWay, Source = remote };
            Require(!PreviewGridPaste.TryApply<PreviewRow>(grid, "X\t3", allow, out _) &&
                rows[0].Name == "A" && rows[0].Quantity == 1 && remote.Quantity == 99,
                "A retargeted later cell must not change any preview or external row");
            qty.Binding = rowQuantityBinding;
            grid.CurrentCell = new DataGridCellInfo(rows[0], name);
            Require(PreviewGridPaste.TryApply<PreviewRow>(grid, "Z\t3,25\r\nY\t4", allow, out var error),
                "Valid preview paste: " + error);
            Require(rows[0].Name == "Z" && rows[0].Quantity == 3.25m && rows[1].Name == "Y" &&
                rows[1].Quantity == 4 && grid.SelectedCells.Count == 4, "Range content and selected cells");
            CollectionViewSource.GetDefaultView(rows).SortDescriptions.Add(new SortDescription(nameof(PreviewRow.Name), ListSortDirection.Ascending));
            Pump();
            grid.CurrentCell = new DataGridCellInfo(rows[1], name);
            Require(PreviewGridPaste.TryApply<PreviewRow>(grid, "ZZ\t5", allow, out error) &&
                rows[1].Name == "ZZ" && rows[1].Quantity == 5 && rows[0].Name == "Z" &&
                grid.SelectedCells.Contains(new DataGridCellInfo(rows[1], name)),
                "Paste must select affected identity after resort: " + error);
        }
        finally { host.Close(); }
    }

    private static void RunPasteAfterOwnershipChange()
    {
        var rows = new[] { new Row(), new Row() };
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = rows };
        var column = new DataGridTextColumn { Binding = new Binding(nameof(Row.Value)) };
        grid.Columns.Add(column);
        var host = new Window { Content = grid, Width = 350, Height = 200, ShowInTaskbar = false };
        host.Show();
        host.Activate();
        try
        {
            host.UpdateLayout();
            grid.CurrentCell = new DataGridCellInfo(rows[0], column);
            var cell = Descendants<DataGridCell>(grid).Single(x => ReferenceEquals(x.DataContext, rows[0]));
            Require(cell.Focus() && grid.BeginEdit(), "Paste target did not enter edit");
            var editor = GridEditInteraction.FindTextEditor(cell)!;
            Require(editor is not null && editor.Focus(), "Paste editor did not get focus");
            // BeginEdit builds the editor synchronously; WPF queues Loaded for
            // the new visual. A subsequent real input is routed to a mounted
            // editor. Never weaken the production ownership/Loaded checks.
            Program.PumpUntil(() => editor!.IsLoaded && editor.IsVisible && editor.IsKeyboardFocusWithin &&
                ReferenceEquals(GridEditInteraction.EditingCellContent(grid), editor), "mounted paste target");
            var redirected = false;
            var executed = 0;
            CommandManager.AddPreviewCanExecuteHandler(editor!, (_, e) =>
            {
                if (e.Command != ApplicationCommands.Paste) return;
                e.CanExecute = true;
                e.Handled = true;
                if (redirected)
                {
                    redirected = false;
                    grid.CurrentCell = new DataGridCellInfo(rows[1], column);
                }
            });
            CommandManager.AddPreviewExecutedHandler(editor!, (_, e) =>
            {
                if (e.Command != ApplicationCommands.Paste) return;
                executed++;
                e.Handled = true;
            });
            var consumed = GridEditInteraction.TryPasteInEditingCell(grid);
            Require(consumed && executed == 1,
                $"Unchanged target did not receive paste: consumed={consumed}, executed={executed}, " +
                $"loaded={editor!.IsLoaded}, focused={editor.IsKeyboardFocusWithin}, " +
                $"canPaste={ApplicationCommands.Paste.CanExecute(null, editor)}");
            redirected = true;
            Require(GridEditInteraction.TryPasteInEditingCell(grid) && executed == 1 &&
                    ReferenceEquals(grid.CurrentCell.Item, rows[1]),
                "A paste whose target changed in CanExecute must be consumed without writing");
        }
        finally { host.Close(); }
    }

    private static void RunPassiveCellEntry()
    {
        var rows = Enumerable.Range(0,2500).Select(_ => new Row()).ToArray();
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            ItemsSource = rows };
        grid.PreparingCellForEdit += (_,e) => GridEditInteraction.FocusTextEditor(grid,e);
        var column = new DataGridTextColumn { SortMemberPath = "cost", Binding = new Binding(nameof(Row.Value)) };
        grid.Columns.Add(column);
        var host = new Window { Content = grid, Width = 400, Height = 200, ShowInTaskbar = false };
        host.Show(); host.Activate();
        try
        {
            host.UpdateLayout();
            grid.ScrollIntoView(rows[^1],column);
            host.UpdateLayout();
            var cells = rows.TakeLast(2).Select(row => Descendants<DataGridCell>(grid).Single(c => ReferenceEquals(c.DataContext,row))).ToArray();
            foreach (var name in new[] { "EstimateGrid", "MaterialsGrid", "SummaryGrid", "TotalsGrid", "ActGrid" })
            {
                grid.Name = name;
                grid.CurrentCell = new DataGridCellInfo(rows[^2], column); cells[0].Focus();
                Click(cells[1], 1); Click(cells[1], 1);
                Require(cells[1].IsSelected && cells[1].IsKeyboardFocusWithin && !cells[1].IsEditing &&
                    ReferenceEquals(grid.CurrentCell.Item, rows[^1]) && !grid.BeginEdit(MouseClickArgs(1)),
                    name + ": initial and repeated single click select without edit");
                int mounted=0,byItem=0,modifierSnapshots=0;
                using(GridEditInteraction.ObserveInputPhases(grid,(phase,_) =>
                    { if(phase=="editor_lookup_mounted") mounted++; if(phase=="editor_lookup_by_item") byItem++;
                      if(phase=="typing_modifier_snapshot") modifierSnapshots++; }))
                {
                    Require(TypeAtCell(cells[1], "7").Handled && GridEditInteraction.FindTextEditor(cells[1])?.Text == "7",
                        name + ": the first digit starts the guarded editor without loss");
                    Require(modifierSnapshots==1,name + ": first digit and forwarded preview must read keyboard modifiers only once");
                    var editor=GridEditInteraction.FindTextEditor(cells[1])!;
                    TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor,"2"));
                    Require(editor.Text=="72" && modifierSnapshots==1,name + ": the next digit goes directly to the active editor");
                }
                Require(mounted>0 && byItem==0,name + ": first digit reuses only the realized row at the end of 2500 rows");
                grid.CancelEdit(DataGridEditingUnit.Row);
                Click(cells[1], 2);
                Require(cells[1].IsEditing, name + ": double click starts editing");
                grid.CancelEdit(DataGridEditingUnit.Row);
            }
        }
        finally { host.Close(); }
    }

    public sealed class InteractiveEntryRow
    {
        public bool Checked { get; set; }
        public string Choice { get; set; } = "Choice A";
    }

    private static void RunInteractiveChildEntry()
    {
        var row = new InteractiveEntryRow();
        var choices = new[] { "Choice A", "Choice B" };
        var grid = new DataGrid { Name = "EstimateGrid", AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { row } };
        var checkColumn = new DataGridCheckBoxColumn { Header = "Native check", Width = 100,
            Binding = new Binding(nameof(InteractiveEntryRow.Checked)) { Mode = BindingMode.TwoWay } };
        var choiceColumn = new DataGridComboBoxColumn { Header = "Native choice", Width = 150,
            ItemsSource = choices, SelectedItemBinding = new Binding(nameof(InteractiveEntryRow.Choice)) { Mode = BindingMode.TwoWay } };
        var content = new FrameworkElementFactory(typeof(StackPanel));
        content.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var buttonTemplate = new FrameworkElementFactory(typeof(Button));
        buttonTemplate.SetValue(ContentControl.ContentProperty, "Embedded button");
        content.AppendChild(buttonTemplate);
        var checkTemplate = new FrameworkElementFactory(typeof(CheckBox));
        checkTemplate.SetValue(ContentControl.ContentProperty, "Embedded check");
        content.AppendChild(checkTemplate);
        var choiceTemplate = new FrameworkElementFactory(typeof(ComboBox));
        choiceTemplate.SetValue(ItemsControl.ItemsSourceProperty, choices);
        choiceTemplate.SetValue(Selector.SelectedIndexProperty, 0);
        content.AppendChild(choiceTemplate);
        var childColumn = new DataGridTemplateColumn { Header = "Interactive children", Width = 420,
            CellTemplate = new DataTemplate { VisualTree = content } };
        grid.Columns.Add(checkColumn); grid.Columns.Add(choiceColumn); grid.Columns.Add(childColumn);
        int beginnings = 0;
        grid.BeginningEdit += (_, _) => beginnings++;
        var host = new Window { Content = grid, Width = 800, Height = 200, ShowInTaskbar = false };
        host.Show(); host.Activate();
        try
        {
            host.UpdateLayout(); Pump();
            DataGridCell Cell(DataGridColumn column) => Descendants<DataGridCell>(grid)
                .Single(c => c.Column == column && ReferenceEquals(c.DataContext, row));

            // The common PreviewCanExecute guard must not veto native choice columns.
            foreach (var column in new DataGridColumn[] { checkColumn, choiceColumn })
            {
                var cell = Cell(column);
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Require(cell.Focus() && !cell.IsEditing, "Native choice cell was not ready");
                var before = beginnings;
                Require(grid.BeginEdit(MouseClickArgs(1)) && beginnings == before + 1 && cell.IsEditing,
                    column.Header + ": native single-click edit was intercepted");
                cell.UpdateLayout(); Pump();
                Require(column == checkColumn ? Descendants<CheckBox>(cell).Any() : Descendants<ComboBox>(cell).Any(),
                    column.Header + ": actual native choice editor was not mounted");
                grid.CancelEdit(DataGridEditingUnit.Cell);
                grid.CancelEdit(DataGridEditingUnit.Row); Pump();
                Require(!cell.IsEditing, "Native choice editor did not retire");
            }

            var target = Cell(childColumn);
            var button = Descendants<Button>(target).Single();
            var check = Descendants<CheckBox>(target).Single();
            var combo = Descendants<ComboBox>(target).Single();
            var start = beginnings;
            var source = grid.ItemsSource;
            int invoked = 0, toggled = 0, selected = 0;
            button.Click += (_, _) => invoked++;
            check.Checked += (_, _) => toggled++;
            combo.SelectionChanged += (_, _) => selected++;

            foreach (var child in new Control[] { button, check, combo })
            {
                grid.CurrentCell = new DataGridCellInfo(row, childColumn);
                Require(child.Focus() && grid.IsKeyboardFocusWithin &&
                    ReferenceEquals(grid.CurrentCell.Item, row) && grid.CurrentCell.Column == childColumn,
                    "Actual embedded control must own focus in the current cell");
                int mouseObserved = 0, textObserved = 0;
                bool intercepted = false;
                MouseButtonEventHandler mouseWitness = (_, e) =>
                {
                    if (!ReferenceEquals(e.OriginalSource, child)) return;
                    mouseObserved++;
                    intercepted |= e.Handled;
                };
                TextCompositionEventHandler textWitness = (_, e) =>
                {
                    if (!ReferenceEquals(e.OriginalSource, child)) return;
                    textObserved++;
                    intercepted |= e.Handled;
                };
                grid.AddHandler(Mouse.PreviewMouseDownEvent, mouseWitness, handledEventsToo: true);
                grid.AddHandler(TextCompositionManager.PreviewTextInputEvent, textWitness, handledEventsToo: true);
                try
                {
                    // Observe the actual tunnel at the parent grid after its class handlers,
                    // before the child's own handlers. No physical input or direct private call.
                    child.RaiseEvent(MouseClickArgs(1));
                    child.RaiseEvent(MouseClickArgs(2));
                    child.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                        new TextComposition(InputManager.Current, child, "7"))
                        { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
                    Require(mouseObserved == 2 && textObserved == 1 && !intercepted,
                        child.GetType().Name + ": parent grid intercepted the interactive child's routed gesture");
                }
                finally
                {
                    grid.RemoveHandler(Mouse.PreviewMouseDownEvent, mouseWitness);
                    grid.RemoveHandler(TextCompositionManager.PreviewTextInputEvent, textWitness);
                }
                Require(beginnings == start && !target.IsEditing && ReferenceEquals(grid.ItemsSource, source) &&
                    ReferenceEquals(grid.CurrentCell.Item, row) && grid.CurrentCell.Column == childColumn,
                    child.GetType().Name + ": child gesture opened or retargeted the parent cell editor");
            }

            Require(invoked == 0 && toggled == 0 && selected == 0 && check.IsChecked == false &&
                Equals(combo.SelectedItem, choices[0]), "Preview-only child gestures unexpectedly changed control values");
            var buttonPeer = UIElementAutomationPeer.CreatePeerForElement(button);
            var invoke = buttonPeer?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(invoke is not null, "Embedded button has no native invoke provider");
            invoke!.Invoke(); Pump();
            Require(invoked == 1, "Embedded button action must fire exactly once");
            var checkPeer = UIElementAutomationPeer.CreatePeerForElement(check);
            var toggle = checkPeer?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
            Require(toggle is not null, "Embedded check has no native toggle provider");
            toggle!.Toggle(); Pump();
            Require(check.IsChecked == true && toggled == 1, "Embedded check action must toggle exactly once");

            var comboPeer = UIElementAutomationPeer.CreatePeerForElement(combo);
            var expand = comboPeer?.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
            Require(expand is not null, "Embedded choice has no native expand provider");
            expand!.Expand(); Pump(); host.UpdateLayout(); Pump();
            try
            {
                Require(combo.IsDropDownOpen, "Embedded choice did not open its native popup");
                var option = comboPeer!.GetChildren()?.SingleOrDefault(p => p.GetName() == choices[1] &&
                    p.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider);
                var select = option?.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
                Require(select is not null && !select.IsSelected, "Embedded choice option has no actual selection provider");
                select!.Select(); Pump();
                Require(Equals(combo.SelectedItem, choices[1]) && selected == 1, "Embedded choice must select exactly once");
            }
            finally
            {
                if (combo.IsDropDownOpen) expand.Collapse();
                Pump();
            }
            Require(beginnings == start && !target.IsEditing && !GridEditInteraction.HasPendingEdit(grid),
                "Interactive child actions must not create a parent edit");
            Console.WriteLine("PASS A1042 native choice columns and interactive Button/CheckBox/ComboBox routed gestures and actions (no SQL).");
        }
        finally { host.Close(); }
    }

    private static void RunTypingAfterOwnershipChange()
    {
        var first = new Row { Value = "Первая" };
        var next = new Row { Value = "Вторая" };
        var grid = new DataGrid { Name = "EstimateGrid", AutoGenerateColumns = false, CanUserAddRows = false,
            ItemsSource = new[] { first } };
        var column = new DataGridTextColumn { Binding = new Binding(nameof(Row.Value)) { Mode = BindingMode.TwoWay } };
        grid.Columns.Add(column);
        grid.PreparingCellForEdit+=(_,e)=>GridEditInteraction.FocusTextEditor(grid,e);
        var host = new Window { Content = grid, Width = 350, Height = 200, ShowInTaskbar = false };
        host.Show();
        host.Activate();
        try
        {
            host.UpdateLayout();
            grid.CurrentCell = new DataGridCellInfo(first, column);
            var cell = Descendants<DataGridCell>(grid).Single(x => ReferenceEquals(x.DataContext, first));
            Require(cell.Focus(), "Typing target did not acquire focus");
            TextBox? departedEditor = null;
            string? beforeFallback = null;
            grid.AddHandler(TextCompositionManager.PreviewTextInputEvent, new TextCompositionEventHandler((_, e) =>
            {
                if (e.OriginalSource is not TextBox editor || departedEditor is not null) return;
                departedEditor = editor;
                grid.CancelEdit(DataGridEditingUnit.Cell);
                grid.CancelEdit(DataGridEditingUnit.Row);
                grid.ItemsSource = new[] { next };
                grid.CurrentCell = new DataGridCellInfo(next, column);
                beforeFallback = editor.Text;
                // Leave the forwarded event unhandled: the bridge must
                // suppress its own fallback because the owner changed here.
            }));
            var phases=new List<string>();TextCompositionEventArgs input;
            using(GridEditInteraction.ObserveInputPhases(grid,(phase,_)=>phases.Add(phase)))
            {
                input=TypeAtCell(cell,"X");Pump();
            }
            Require(!phases.Contains("prepare_focus_retry_suppressed") &&
                phases.Count(p=>p=="prepare_focus_retry_deferred")<=phases.Count(p=>p=="prepare_focus_retry_queued"),
                "A departed owner must never be treated as a successful synchronous focus.");
            Require(input.Handled && departedEditor is not null && departedEditor.Text == beforeFallback &&
                    first.Value == "Первая" && next.Value == "Вторая" &&
                    ReferenceEquals(grid.CurrentCell.Item, next),
                "A first character must not reach a departed editor or its replacement");
        }
        finally { host.Close(); }
    }

    private static void RunMouseEditAfterOwnershipChange()
    {
        var before = new Row { Value = "До" };
        var target = new Row { Value = "Цель" };
        var grid = new DataGrid { Name = "SummaryGrid", AutoGenerateColumns = false, CanUserAddRows = false,
            ItemsSource = new[] { before, target } };
        var column = new DataGridTextColumn
        {
            SortMemberPath = "price",
            Binding = new Binding(nameof(Row.Value)) { Mode = BindingMode.TwoWay }
        };
        grid.Columns.Add(column);
        var host = new Window { Content = grid, Width = 350, Height = 200, ShowInTaskbar = false };
        host.Show();
        host.Activate();
        try
        {
            host.UpdateLayout();
            grid.CurrentCell = new DataGridCellInfo(before, column);
            var cells = Descendants<DataGridCell>(grid).ToArray();
            Require(cells.Single(c => ReferenceEquals(c.DataContext, before)).Focus(), "Initial cell was not focused");
            var targetCell = cells.Single(c => ReferenceEquals(c.DataContext, target));
            var changed = false;
            var attempts = 0;
            grid.BeginningEdit += (_, e) => { attempts++; e.Cancel = true; };
            grid.CurrentCellChanged += (_, _) =>
            {
                if (changed || !ReferenceEquals(grid.CurrentCell.Item, target)) return;
                changed = true;
                // Reuse the very same rows. The new list belongs to a different
                // published projection even if containers have not been regenerated.
                grid.ItemsSource = new[] { before, target };
            };
            var click = MouseClickArgs(2);
            targetCell.RaiseEvent(click);
            Require(changed && click.Handled && attempts == 0,
                "A click must not request edit after selecting a recycled row under a new projection");
        }
        finally { host.Close(); }
    }

    private static void RunRetargetAfterCommit()
    {
        var a = new Row { Value = "A" };
        var b = new Row { Value = "B" };
        var c = new Row { Value = "C" };
        var rows = new System.Collections.ObjectModel.ObservableCollection<Row>([a, b, c]);
        var grid = new DataGrid { Name = "MaterialsGrid", AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            ItemsSource = rows };
        var column = new DataGridTextColumn { Binding = new Binding(nameof(Row.Value)) { Mode = BindingMode.TwoWay } };
        grid.Columns.Add(column);
        var host = new Window { Content = grid, Width = 350, Height = 200, ShowInTaskbar = false,
            ShowActivated = false, Left = -10000, Top = -10000 };
        host.Show();
        try
        {
            host.UpdateLayout();
            var aCell = new DataGridCellInfo(a, column);
            var bCell = new DataGridCellInfo(b, column);
            void Begin()
            {
                grid.CurrentCell = aCell;
                grid.UnselectAllCells();
                grid.SelectedCells.Add(aCell);
                Require(grid.BeginEdit(), "Retarget test requires a real active editor");
            }
            // Ordinary commit and retarget must still accept the clicked cell.
            Begin();
            Require(GridSelectionScope.SelectSingleCell(grid, bCell) &&
                grid.SelectedCells.Count == 1 && ReferenceEquals(grid.SelectedCells[0].Item, b) &&
                ReferenceEquals(grid.CurrentCell.Item, b),
                "A normal successful cell/row commit must still retarget the selection");

            // The same list and A CurrentCell remain, but the original clicked
            // B moves while the active editor commits. The old selection
            // gesture must not clear the new projection and select its target.
            Begin();
            bool moved = false;
            grid.RowEditEnding += (_, e) =>
            {
                if (e.EditAction != DataGridEditAction.Commit || moved) return;
                moved = true;
                rows.Move(1, 2);
            };
            var retargeted = GridSelectionScope.SelectSingleCell(grid, bCell);
            Require(moved && ReferenceEquals(grid.ItemsSource, rows) && ReferenceEquals(rows[2], b),
                "Commit callback must change the same source while retaining target references");
            var keepsAnchor = ReferenceEquals(grid.CurrentCell.Item, a);
            var selectedB = grid.SelectedCells.Contains(new DataGridCellInfo(b, column));
            Require(!retargeted && keepsAnchor && !selectedB,
                $"Retarget must refuse after a same-source move during commit and keep the original anchor: " +
                $"retargeted={retargeted}, keepsAnchor={keepsAnchor}, selectedB={selectedB}");
            // A new gesture resolves the new view and must succeed immediately.
            Require(GridSelectionScope.SelectSingleCell(grid, new DataGridCellInfo(b, column)) &&
                grid.SelectedCells.Count == 1 && ReferenceEquals(grid.SelectedCells[0].Item, b) &&
                ReferenceEquals(grid.CurrentCell.Item, b),
                "A fresh selection after the move must not be blocked");
        }
        finally { host.Close(); }
    }

    private static void RunSelectionAndSort()
    {
        var rows = new[] { new Row { Value = "Б" }, new Row { Value = "А" }, new Row { Value = "В" } };
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader };
        // Продакшн-колонки биндят Mode=TwoWay; без него ClipboardContentBinding-вставка — no-op.
        var first = new DataGridTextColumn { Header = "A", Binding = new Binding(nameof(Row.Value)) { Mode = BindingMode.TwoWay }, SortMemberPath = nameof(Row.Value), Width = 120 };
        var second = new DataGridTextColumn { Header = "B", Binding = new Binding(nameof(Row.Value)), Width = 120 };
        grid.Columns.Add(first); grid.Columns.Add(second); grid.ItemsSource = rows;
        var host = new Window { Content = grid, Width = 400, Height = 260, ShowInTaskbar = false };
        host.Show();
        try
        {
            host.UpdateLayout();
            grid.SelectedCells.Clear();
            foreach (var row in rows.Take(2))
                foreach (var col in grid.Columns)
                    grid.SelectedCells.Add(new DataGridCellInfo(row, col));
            Require(grid.SelectedCells.Count == 4, "Rectangular cell selection must retain all four cells");
            // Clipboard content is generated by the actual column binding. Do not write to the user's clipboard.
            var copied = new List<string>();
            foreach (var row in rows.Take(2))
                foreach (var column in grid.Columns.OrderBy(c => c.DisplayIndex))
                {
                    Require(grid.SelectedCells.Contains(new DataGridCellInfo(row, column)), "Selected cell missing");
                    copied.Add(Convert.ToString(column.OnCopyingCellClipboardContent(row)) ?? "");
                }
            Require(copied.SequenceEqual(new[] { "Б", "Б", "А", "А" }), "Copy must reflect selected row/column values");
            var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
            view.SortDescriptions.Add(new SortDescription(nameof(Row.Value), ListSortDirection.Ascending));
            Pump();
            Require(ReferenceEquals(grid.Items[0], rows[1]) && ReferenceEquals(grid.Items[1], rows[0]),
                "Sorting must reorder the view, not mutate source values");
            Require(rows.Select(r => r.Value).SequenceEqual(new[] { "Б", "А", "В" }), "Sort mutated source rows");
            grid.SelectedCells.Clear();
            grid.CurrentCell = new DataGridCellInfo(rows[1], first);
            grid.SelectedCells.Add(grid.CurrentCell);
            Require(grid.SelectedCells.Count == 1 && ReferenceEquals(grid.CurrentCell.Item, rows[1]),
                "Current cell must preserve row identity after sorting");
            Require(!GridEditInteraction.TryPasteInEditingCell(grid),
                "A non-editing cell must not claim text-editor paste");
            var editableView = (IEditableCollectionView)view;
            view.SortDescriptions.Clear();
            first.SortDirection = null;
            var header = Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == first);
            var onClick = typeof(DataGridColumnHeader).GetMethod("OnClick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            void SortClick() => onClick.Invoke(header, null);
            SortClick();
            Pump();
            Require(first.SortDirection == ListSortDirection.Ascending && ReferenceEquals(grid.Items[0], rows[1]),
                $"First header click sorts ascending: direction={first.SortDirection}, order={string.Join(",", grid.Items.Cast<Row>().Select(row => row.Value))}");
            SortClick();
            Pump();
            Require(first.SortDirection == ListSortDirection.Descending && ReferenceEquals(grid.Items[0], rows[2]),
                "Second header click sorts descending");
            SortClick();
            Require(first.SortDirection == ListSortDirection.Descending && view.SortDescriptions.Count == 1,
                "Third header click defers the reset outside Sorting");
            editableView.EditItem(rows[0]);
            Require(editableView.IsEditingItem, "Open a collection edit before the queued reset");
            Pump();
            Require(editableView.IsEditingItem && first.SortDirection == ListSortDirection.Descending &&
                view.SortDescriptions.Count == 1,
                $"Deferred third click must leave a freshly opened edit alone: editing={editableView.IsEditingItem}, direction={first.SortDirection}, descriptors={view.SortDescriptions.Count}");
            editableView.CommitEdit();
            SortClick();
            grid.IsEnabled = false;
            Pump();
            Require(view.SortDescriptions.Count == 1 &&
                view.SortDescriptions[0].Direction == ListSortDirection.Descending,
                "Deferred reset must leave a disabled grid alone");
            grid.IsEnabled = true;
            Pump();
            SortClick();
            Pump();
            Require(first.SortDirection is null && view.SortDescriptions.Count == 0 &&
                grid.Items.Cast<Row>().SequenceEqual(rows), "Third header click restores source order");
            SortClick();
            Pump();
            SortClick();
            Pump();
            var direction = DependencyPropertyDescriptor.FromProperty(DataGridColumn.SortDirectionProperty, typeof(DataGridColumn))!;
            var restored = false;
            EventHandler restoreDuringIndicator = (_, _) =>
            {
                if (first.SortDirection is not null || restored) return;
                restored = true;
                view.SortDescriptions.Add(new SortDescription(nameof(Row.Value), ListSortDirection.Ascending));
                second.SortDirection = ListSortDirection.Ascending;
            };
            direction.AddValueChanged(first, restoreDuringIndicator);
            try
            {
                SortClick();
                Pump();
                Require(restored && second.SortDirection == ListSortDirection.Ascending &&
                    view.SortDescriptions.Count == 1 && view.SortDescriptions[0].Direction == ListSortDirection.Ascending &&
                    ReferenceEquals(grid.Items[0], rows[1]),
                    "Resetting the first indicator must preserve a new order and its indicator.");
            }
            finally { direction.RemoveValueChanged(first, restoreDuringIndicator); }
            view.SortDescriptions.Clear();
            second.SortDirection = null;
            Pump();
            Console.WriteLine("PASS WPF header sort: deferred reset, late edit and restored order.");

            // WPF column paste path: OnPastingCellClipboardContent routes through the internal
            // automation-value holder (BeginEdit -> deferred push -> CommitEdit). Verified on
            // .NET 10: the deferred push is reverted by the row edit commit, so this framework
            // call is a silent no-op here (value unchanged, no exception, edit state released).
            // The app's real paste contract — target write-back plus affected-identity selection —
            // is exercised by PreviewGridPaste.TryApply checks in RunPreviewRangePaste.
            first.OnPastingCellClipboardContent(rows[1], "Проверка");
            Pump();
            Require(!Descendants<DataGridCell>(grid).Any(c => c.IsEditing),
                "Paste attempt must not leave the grid in a stuck edit state");
            Require(rows[0].Value == "Б" && rows[2].Value == "В",
                $"Paste attempt must not leak into other rows; got [{rows[0].Value}][{rows[1].Value}][{rows[2].Value}]");
        }
        finally { host.Close(); }
    }

    private static void RunSummaryKeyboardEditing()
    {
        var panel = new EstimateSummaryPanel();
        var grid = (DataGrid)panel.FindName("SummaryGrid");
        TableColumnMenu.SetKey(grid, "");
        var row = new EstimateView.SummaryRow { Name = "Клапан", Unit = "шт", PositionId = 1,
            MemberIds = new long[] { 1 }, QtyRaw = "1", CostUnitRaw = "10", PriceUnitRaw = "20",
            WorkCostRaw = "2", WorkSellRaw = "3", SupplierRaw = "Прежний" };
        var transport = new EstimateView.SummaryRow { Kind = "extra", Name = "Транспорт", IsTransport = true };
        grid.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<EstimateView.SummaryRow> { row, transport };
        grid.EnableColumnVirtualization = false;
        foreach (var column in grid.Columns) column.Visibility = Visibility.Visible;
        var locked = false;
        grid.BeginningEdit += (_, e) =>
        {
            // The component's owner still controls whether the row is writable.
            if (e.Cancel) return;
            var item = (EstimateView.SummaryRow)e.Row.Item;
            e.Cancel = !GmcSmeta.Core.Domain.SummaryCommandPolicy.CanEdit(item.Kind, e.Column.SortMemberPath,
                item.IsTransport, item.IsWork, item.MemberIds.Length, item.PositionId, locked);
        };
        grid.PreparingCellForEdit += (_, e) => GridEditInteraction.FocusTextEditor(grid, e);
        string? saved = null;
        var cellCommits = 0;
        grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction != DataGridEditAction.Commit) return;
            cellCommits++;
            saved = GridEditInteraction.FindTextEditor(e.EditingElement)?.Text;
        };
        var host = new Window { Content = panel, Width = 1800, Height = 400, ShowInTaskbar = false, ShowActivated = false };
        host.Show(); host.Activate();
        try
        {
            foreach (var item in new[] { row, transport })
            foreach (var column in grid.Columns.Where(col => !col.IsReadOnly &&
                GmcSmeta.Core.Domain.SummaryCommandPolicy.CanEdit(item.Kind, col.SortMemberPath,
                    item.IsTransport, item.IsWork, item.MemberIds.Length, item.PositionId, false)))
            {
                column.Visibility = Visibility.Visible;
                grid.ScrollIntoView(item, column); host.UpdateLayout(); Pump();
                grid.CurrentCell = new DataGridCellInfo(item, column);
                var matches = Descendants<DataGridCell>(grid).Where(c => c.Column == column && ReferenceEquals(c.DataContext, item)).ToArray();
                if (matches.Length != 1) throw new Exception($"Summary cell not realized: {item.Kind}/{column.SortMemberPath}; visible={column.Visibility}; height={grid.ActualHeight}; rows={grid.Items.Count}; cells={Descendants<DataGridCell>(grid).Count()}");
                var cell = matches[0];
                cell.Focus();
                var text = column.SortMemberPath is "name" or "unit" or "supplier" ? "Текст" : "123,50";
                var input = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, cell, text))
                    { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
                cell.RaiseEvent(input); Pump();
                var editor = GridEditInteraction.FindTextEditor(cell)!;
                Require(input.Handled && cell.IsEditing && editor.Text == text && editor.IsKeyboardFocusWithin,
                    "Summary first keyboard input: " + column.SortMemberPath);
                editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), Environment.TickCount, Key.Enter)
                    { RoutedEvent = Keyboard.KeyDownEvent }); Pump();
                Require(!cell.IsEditing && saved == text, "Summary keyboard commit: " + column.SortMemberPath);
            }
            var name = grid.Columns.Single(c => c.SortMemberPath == "name");
            grid.ScrollIntoView(row, name); host.UpdateLayout(); Pump();
            grid.CurrentCell = new DataGridCellInfo(row, name);
            var nameCell = Descendants<DataGridCell>(grid).Single(c => c.Column == name && ReferenceEquals(c.DataContext, row));
            nameCell.Focus();
            Click(nameCell, 1); Pump();
            Require(!nameCell.IsEditing, "Summary name single click only selects.");
            // Explicitly exercise the native WPF fallback on a selected cell,
            // not just the shared preview handler.
            Require(!grid.BeginEdit(MouseClickArgs(1)) && !nameCell.IsEditing,
                "Native single-click must not open the name editor.");
            var firstName = TypeAtCell(nameCell, "Н");
            Require(firstName.Handled && nameCell.IsEditing, "Summary click and type must open name editor.");
            var directNameEditor = GridEditInteraction.FindTextEditor(nameCell)!;
            Pump();
            Require(directNameEditor.Text == "Н" && directNameEditor.SelectionLength == 0 &&
                directNameEditor.IsKeyboardFocusWithin, "Summary first character survives queued focus.");
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, directNameEditor, "о"));
            Pump();
            Require(directNameEditor.Text == "Но", "Summary second character appends.");
            var beforeCommit = cellCommits;
            Require(!GridEditInteraction.FinishIdleRowEdit(grid) && nameCell.IsEditing &&
                directNameEditor.Text == "Но" && cellCommits == beforeCommit,
                "Mandatory row settlement must not commit or discard a real editor.");
            Require(grid.CommitEdit(DataGridEditingUnit.Cell, true) && saved == "Но", "Summary typing commits through native event.");
            Require(cellCommits == beforeCommit + 1 &&
                GridEditInteraction.FinishIdleRowEdit(grid) && !GridEditInteraction.HasPendingEdit(grid) &&
                cellCommits == beforeCommit + 1 && saved == "Но",
                "Idle row settlement must release readback without another cell submission.");
            Pump();
            grid.CurrentCell = new DataGridCellInfo(row, name); nameCell.Focus();
            Click(nameCell, 2); Pump();
            var nameEditor = GridEditInteraction.FindTextEditor(nameCell);
            Require(nameCell.IsEditing && nameEditor is { IsKeyboardFocusWithin: true },
                "Double-click must open and focus the summary name editor.");
            nameEditor!.Text = "Новое наименование";
            Require(grid.CommitEdit(DataGridEditingUnit.Cell, true) && saved == "Новое наименование",
                "Summary name uses the original commit event.");
            GridEditInteraction.FinishIdleRowEdit(grid); Pump();
            grid.CurrentCell = new DataGridCellInfo(row, name); nameCell.Focus();
            locked = true;
            Click(nameCell, 2); Pump();
            Require(!nameCell.IsEditing, "Signed summary name must remain protected.");
            locked = false;
            var price = grid.Columns.Single(c => c.SortMemberPath == "m_uprice");
            grid.ScrollIntoView(row, price); host.UpdateLayout(); grid.CurrentCell = new DataGridCellInfo(row, price);
            var guarded = Descendants<DataGridCell>(grid).Single(c => c.Column == price && ReferenceEquals(c.DataContext, row));
            guarded.Focus();
            Click(guarded, 1); Pump();
            Require(!guarded.IsEditing && !grid.BeginEdit(MouseClickArgs(1)), "Summary price clicks only select.");
            Click(guarded, 2); Pump();
            Require(guarded.IsEditing, "Summary price double click opens the native editor.");
            grid.CancelEdit(DataGridEditingUnit.Cell);
            GridEditInteraction.FinishIdleRowEdit(grid); Pump();
            guarded.Focus(); locked = true;
            guarded.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, guarded, "999"))
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent }); Pump();
            Require(!guarded.IsEditing, "Keyboard entry retains signed-document guard");
            var source = (System.Collections.ObjectModel.ObservableCollection<EstimateView.SummaryRow>)grid.ItemsSource;
            var original = source[0]; var originalHash = original.GetHashCode(); var changed = new List<string?>();
            original.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            var resets = 0; source.CollectionChanged += (_, e) => { if(e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };
            SummaryRowSequence.Patch(source, new[] { original with { PriceUnitRaw = "900", PriceUnitText = "900,00" }, transport });
            Require(ReferenceEquals(source[0], original) && resets == 0 && original.GetHashCode() == originalHash,
                "Summary patches stable row and collection identities without Reset");
            Require(changed.Contains(nameof(row.PriceUnitText)) && !changed.Contains(nameof(row.SupplierRaw)), "Notify only changed presentation fields");
        }
        finally { host.Close(); }
    }

    private static void RunSupplierPromptAndLateNames()
    {
        var prompt = new PromptDialog("Поставщик", "Поставщик для 3 строк", "");
        prompt.ShowActivated = false;
        prompt.EnableSupplierCompletion(new[] { "123 Поставка" });
        prompt.Loaded += (_, _) => prompt.Dispatcher.BeginInvoke(new Action(() =>
        {
            var box = Descendants<TextBox>(prompt).Single(); box.Focus();
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, "123"));
            Require(box.Text == "123 Поставка" && box.SelectedText == " Поставка", "Bulk supplier prompt must complete suffix");
            var save = Descendants<Button>(prompt).Single(b => b.Content?.ToString() == "Сохранить");
            Require(save.IsDefault, "Enter accepts the supplier through the default Save button");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        Require(prompt.ShowDialog() == true && prompt.Value == "123 Поставка", "Bulk prompt returns completed supplier");
        var editor = new TextBox();
        var late = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        SupplierCompletion.AttachAsync(editor, Array.Empty<string>(), () => late.Task);
        var host = new Window { Content = editor, Width = 400, Height = 100, ShowInTaskbar = false, ShowActivated = false };
        host.Show(); host.Activate(); editor.Focus();
        try
        {
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, "Вент"));
            Require(editor.Text == "Вент", "Free input remains available before directory loads");
            late.SetResult(new[] { "ВентСнаб" });
            Program.PumpUntil(() => editor.Text == "ВентСнаб", "late shared supplier directory");
            Require(editor.SelectedText == "Снаб", "Late suggestions select only the suffix");
            var stale = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            SupplierCompletion.AttachAsync(editor, Array.Empty<string>(), () => stale.Task);
            SupplierCompletion.Attach(editor, new[] { "Другой" });
            editor.Text = "Новый"; editor.CaretIndex = editor.Text.Length;
            stale.SetResult(new[] { "Новый неправильный" }); Pump();
            Require(editor.Text == "Новый", "Recycled editor rejects previous supplier query");
            var gate = new ManualResetEventSlim(false);
            try
            {
                IEnumerable<string> Deferred()
                {
                    yield return "Вента";
                    yield return "ВентТорг";
                    gate.Wait();
                    yield return "Альфа";
                }
                SupplierCompletion.AttachDeferredNames(editor, Deferred(), 1, CancellationToken.None);
                editor.Text = ""; editor.CaretIndex = 0;
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, "В"));
                Require(editor.Text == "Вента", "Deferred hints expose initial rows immediately");
                gate.Set();
                Program.PumpUntil(() =>
                {
                    editor.Text = ""; editor.CaretIndex = 0;
                    TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, "А"));
                    return editor.Text == "Альфа";
                }, "deferred full supplier list");
                Require(editor.SelectedText == "льфа", "Deferred full hints complete only the suffix");
            }
            finally { gate.Set(); gate.Dispose(); }
        }
        finally { host.Close(); }
    }

    private static void RunMaterialUnitPrices()
    {
        var panel = new EstimateMaterialsPanel();
        var grid = panel.MaterialsGrid;
        var row = new EstimateView.MaterialsRow { PositionId = 1, Name = "Synthetic material", PriceRaw = "1350",
            CostRaw = "842", MarkupRaw = "60", Unit = "шт", QtyRaw = "1,5", QtyText = "1,5" };
        grid.ItemsSource = new[] { row };
        grid.PreparingCellForEdit += (_, e) => GridEditInteraction.FocusTextEditor(grid, e);
        var committed = new List<string>();
        grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit)
                committed.Add(GridEditInteraction.FindTextEditor(e.EditingElement)!.Text);
        };
        var host = new Window { Content = panel, Width = 1800, Height = 400, ShowInTaskbar = false, ShowActivated = false };
        host.Show(); host.Activate();
        try
        {
            foreach (var header in new[] { "Закуп за ед.", "Цена клиенту", "Наценка, %", "Ед.", "Кол-во" })
            {
                var column = grid.Columns.Single(c => c.Header?.ToString() == header);
                grid.ScrollIntoView(row, column); host.UpdateLayout(); Pump();
                var cell = Descendants<DataGridCell>(grid).Single(c => c.Column == column && ReferenceEquals(c.DataContext, row));
                Click(cell, 1); Pump();
                Require(cell.IsSelected && !cell.IsEditing && ReferenceEquals(grid.CurrentCell.Item, row) &&
                    grid.CurrentCell.Column == column, header + ": first click selects the real cell");
                Click(cell, 1); Pump();
                Require(!cell.IsEditing && !grid.BeginEdit(MouseClickArgs(1)), header + ": repeated single click only selects");
                var input = header == "Ед." ? "м²" : "842,50";
                Require(TypeAtCell(cell, input).Handled && cell.IsEditing, header + ": first input opens the editor");
                var editor = GridEditInteraction.FindTextEditor(cell)!;
                Pump();
                Require(editor.Text == input, header + ": first input must reach editor immediately");
                editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), Environment.TickCount, Key.Enter)
                    { RoutedEvent = Keyboard.KeyDownEvent }); Pump();
                Require(!cell.IsEditing && committed.LastOrDefault() == input, header + ": Enter commits value");
                var before = committed.Count;
                Click(cell, 2); Pump();
                editor = GridEditInteraction.FindTextEditor(cell)!; editor.Text = "999";
                editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent }); Pump();
                Require(!cell.IsEditing && committed.Count == before, header + ": Escape cancels price");
                EventHandler<DataGridBeginningEditEventArgs> reject = (_, e) => e.Cancel = true;
                grid.BeginningEdit += reject; Click(cell, 2); Pump();
                Require(!cell.IsEditing, header + ": double click respects lock/revision guard");
                grid.BeginningEdit -= reject;
                column.IsReadOnly = true; Click(cell, 2); Pump();
                Require(!cell.IsEditing, header + ": read-only column remains protected");
                if (header == "Ед.")
                {
                    grid.CurrentCell = new DataGridCellInfo(row, column);
                    Require(cell.Focus(), "Materials read-only cell did not acquire keyboard focus");
                    TypeAtCell(cell, "м");
                    Require(!cell.IsEditing, "Materials typing must respect the read-only column");
                }
                column.IsReadOnly = false;
                if (header == "Ед.")
                {
                    grid.CurrentCell = new DataGridCellInfo(row, column);
                    Require(cell.Focus(), "Materials cell did not acquire keyboard focus");
                    // Keyboard navigation selects the same idle cell as a single click.
                    var typed = TypeAtCell(cell, "м");
                    Require(typed.Handled && cell.IsEditing, "Materials keyboard input must open the current cell");
                    var keyboardEditor = GridEditInteraction.FindTextEditor(cell)!;
                    Pump();
                    Require(keyboardEditor.IsKeyboardFocusWithin && keyboardEditor.Text == "м" &&
                        keyboardEditor.SelectionLength == 0, "Materials first character was lost after deferred focus");
                    TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, keyboardEditor, "²"));
                    Pump();
                    Require(keyboardEditor.Text == "м²", "Materials second character must append to the first");
                    var beforeKeyboardCommit = committed.Count;
                    Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "Materials keyboard edit could not commit");
                    Require(committed.Count == beforeKeyboardCommit + 1 && committed.LastOrDefault() == "м²",
                        "Materials keyboard edit must commit the typed value exactly once");
                    Pump();
                }
            }
            var name = grid.Columns.Single(c => c.Header?.ToString() == "Наименование");
            grid.ScrollIntoView(row, name); host.UpdateLayout();
            var nameCell = Descendants<DataGridCell>(grid).Single(c => c.Column == name && ReferenceEquals(c.DataContext, row));
            Click(nameCell, 1); Pump();
            Require(!nameCell.IsEditing, "Other material columns keep their edit gesture");
        }
        finally { host.Close(); }
    }

    private static void RunSupplierCompletion()
    {
        var row = new Row();
        var grid = new DataGrid { AutoGenerateColumns = false, SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { row } };
        var column = new DataGridTextColumn { Header = "Поставщик", Binding = new Binding(nameof(Row.Value)) };
        grid.Columns.Add(column);
        grid.PreparingCellForEdit += (_, e) =>
        {
            SupplierCompletion.Attach(e.EditingElement, new[] { "ВентСнаб", "ВентТорг", "" });
            GridEditInteraction.FocusTextEditor(grid, e);
        };
        var host = new Window { Content = grid, Width = 600, Height = 240, ShowInTaskbar = false, ShowActivated = false };
        host.Show(); host.Activate();
        try
        {
            host.UpdateLayout();
            var cell = Descendants<DataGridCell>(grid).Single();
            grid.CurrentCell = new DataGridCellInfo(row, column); cell.Focus();
            Click(cell, 1); Pump();
            Require(!cell.IsEditing && !grid.BeginEdit(MouseClickArgs(1)), "Supplier single click only selects");
            var input = TypeAtCell(cell, "ВентС");
            var editor = GridEditInteraction.FindTextEditor(cell)!;
            Require(input.Handled && cell.IsEditing && editor.Text == "ВентСнаб" && editor.SelectedText == "наб", "Supplier inline suffix completion");
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), Environment.TickCount, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent };
            editor.RaiseEvent(key); Pump();
            Require(!cell.IsEditing && row.Value == "ВентСнаб", "Enter must commit completed supplier");
            Click(cell, 2); Pump();
            editor = GridEditInteraction.FindTextEditor(cell)!;
            editor.Text = "Новый поставщик";
            grid.CancelEdit(DataGridEditingUnit.Row); Pump();
            Require(row.Value == "ВентСнаб", "Escape/cancel must retain previous supplier");
            grid.IsReadOnly = true; Click(cell, 2);
            Require(!cell.IsEditing, "Double click must retain read-only guard");
        }
        finally { host.Close(); }
    }

    internal static TextCompositionEventArgs TypeAtCell(DataGridCell cell, string text)
    {
        var input = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, cell, text))
            { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
        cell.RaiseEvent(input);
        return input;
    }

    internal static void Click(UIElement source, int count)
    {
        var down = MouseClickArgs(count);
        source.RaiseEvent(down);
        if (!down.Handled)
        {
            // Complete the input pair: the native DataGridCell selects the row or,
            // when already focused and selected, requests BeginEdit(mouseArgs).
            down.RoutedEvent = Mouse.MouseDownEvent;
            source.RaiseEvent(down);
        }
        source.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.MouseUpEvent });
    }

    private static MouseButtonEventArgs MouseClickArgs(int count)
    {
        var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = Mouse.PreviewMouseDownEvent };
        // WPF normally fills this during physical input; keep the production routed handler unchanged.
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(e, count);
        return e;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
