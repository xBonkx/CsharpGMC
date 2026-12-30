using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

// Actual detached modal, no database, no workbook, no external UI prompts.
internal static class MetalReceiveDialogChecks
{
    private sealed record Scenario(string Name,bool Paid,string Area,string Pieces,string? Warning,
        decimal? ExpectedArea=null,decimal? ExpectedPieces=null);

    internal static void Run()
    {
        const string place="Склад";
        const string invalidRemainder="Площадь или число бухт не соответствуют остатку партии.";
        Scenario[] cases=
        [
            new("fractional pieces",true,"2","1,5","Количество бухт должно быть целым неотрицательным числом."),
            new("unpaid",false,"2","1","Сначала отметьте оплату партии."),
            new("area overflow",true,"7","2",invalidRemainder),
            new("pieces overflow",true,"5","4",invalidRemainder),
            new("final mismatch",true,"6","2",invalidRemainder),
            new("partial exact decimal",true,"2,1254","1",null,2.1254m,1m),
            new("final exact",true,"6","3",null,6m,3m)
        ];
        var owner=new Window {Title="Detached metal receipt check",Width=300,Height=180,ShowInTaskbar=false};
        try
        {
            owner.Show();
            foreach(var scenario in cases)
            {
                // Native area is stored in thousandths of m² (1000 units per m²).
                // The paid lot has 6 m² / 3 coils left; unpaid has no supplier stock.
                var lot=new MetalLotView(12,21,"Coil","Synthetic supplier","QA-12",10000,4,scenario.Paid,
                    scenario.Paid?4000:0,scenario.Paid?1:0,new DateTime(2026,1,7,0,0,0,DateTimeKind.Utc));
                var dialog=new MetalReceiveDialog(lot){Owner=owner,ShowInTaskbar=false};
                Exception? failure=null;
                string phase="show",warningText="";
                bool warned=false;
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_)=>
                {
                    var warning=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&ReferenceEquals(w.Owner,dialog));
                    if(warning is null)return;
                    var content=Walk<TextBlock>(warning).Select(t=>t.Text).ToArray();
                    warningText=string.Join(" | ",content);
                    phase="owned warning "+warningText;
                    try
                    {
                        Need(!warned&&warning.Title==dialog.Title&&scenario.Warning is not null&&content.Contains(scenario.Warning),
                            "Unexpected own receipt warning: "+warningText);
                        warned=true;
                        Walk<Button>(warning).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch(Exception ex){failure=ex;warning.DialogResult=false;}
                };
                dialog.Loaded+=(_,_)=>dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
                {
                    try
                    {
                        phase="edit";
                        var area=Walk<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="Площадь, м²");
                        var pieces=Walk<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="Бухты, шт.");
                        var destination=Walk<ComboBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="Место получения");
                        Need(area.Text==MetalWarehouseRules.SqmText(lot.AtSupplier)&&
                            pieces.Text==lot.PiecesAtSupplier.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            "Displayed balance did not match the shown lot snapshot.");
                        destination.SelectedItem=place;area.Text=scenario.Area;pieces.Text=scenario.Pieces;
                        Need(Equals(destination.SelectedItem,place)&&area.Text==scenario.Area&&pieces.Text==scenario.Pieces&&dialog.Result is null,
                            "Receipt test is not editing the intended exact dialog fields.");
                        phase="conduct";
                        timer.Start();
                        try{Walk<Button>(dialog).Single(b=>Equals(b.Content,"Получить")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                        finally{timer.Stop();}
                        phase="conduct returned";
                        if(failure is not null)throw new InvalidOperationException("Owned receipt warning mismatch: "+warningText,failure);
                        if(scenario.Warning is not null)
                        {
                            Need(warned&&dialog.IsVisible&&dialog.DialogResult!=true&&dialog.Result is null&&
                                area.Text==scenario.Area&&pieces.Text==scenario.Pieces&&Equals(destination.SelectedItem,place),
                                "Invalid receipt retired its modal or lost draft/result state.");
                            var cancel=Walk<Button>(dialog).Single(b=>Equals(b.Content,"Отмена"));
                            Need(cancel.IsCancel,"Receipt Cancel is not a WPF cancel action.");
                            var invoke=new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                            Need(invoke is not null,"Receipt Cancel has no actual invoke provider.");
                            phase="cancel requested";
                            invoke!.Invoke();
                        }
                        else
                            Need(!dialog.IsVisible&&dialog.DialogResult==true&&!warned&&dialog.Result is not null,
                                "Valid receipt did not close with accepted result: "+warningText);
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
                    Console.Error.WriteLine("Detached metal receipt timed out: "+scenario.Name+" at "+phase+"; no external prompt touched.");
                    Environment.Exit(1);
                },null,TimeSpan.FromSeconds(15),Timeout.InfiniteTimeSpan);
                var result=dialog.ShowDialog();
                if(failure is not null)throw new InvalidOperationException("Metal receipt "+scenario.Name,failure);
                if(scenario.Warning is not null)
                    Need(result!=true&&warned&&dialog.Result is null,"Invalid receipt Cancel returned a result.");
                else
                    Need(result==true&&!warned&&dialog.Result is {} accepted&&accepted.Area==scenario.ExpectedArea&&
                        accepted.Pieces==scenario.ExpectedPieces&&accepted.Place==place,"Receipt result lost exact original decimal inputs or place.");
                Console.WriteLine("PASS detached MetalReceiveDialog: "+scenario.Name);
            }
            Console.WriteLine("Metal receipt modal 7/7: invalid draft retained and actually cancelled, exact partial/final accepted (no SQL).");
        }
        finally { owner.Close(); }
    }

    private static IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T found)yield return found;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    private static void Need(bool condition,string message)
    { if(!condition)throw new InvalidOperationException(message); }
}
