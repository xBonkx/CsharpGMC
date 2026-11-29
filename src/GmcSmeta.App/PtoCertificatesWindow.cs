using System.IO;
using System.Data;
using System.Threading;
using GmcSmeta.Core.Db;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;
using Microsoft.Win32;

namespace GmcSmeta.App;

/// <summary>Reusable certificate library with explicit manual verification, no automatic "verified" flag.</summary>
public sealed class PtoCertificatesWindow : Window
{
    private readonly PtoArchive _archive;
    private readonly bool _pick;
    private readonly TextBox _search=new(){Margin=LayoutSpacing.Get("LayoutCompactSectionGap"),Padding=LayoutSpacing.Get("LayoutCompactInputPadding")};
    private readonly DataGrid _grid=new()
    {
        AutoGenerateColumns=false,IsReadOnly=true,MinRowHeight=27,AlternationCount=0,SelectionMode=DataGridSelectionMode.Single,Background=System.Windows.Media.Brushes.White,
        CanUserAddRows=false,CanUserDeleteRows=false,SelectionUnit=DataGridSelectionUnit.FullRow
    };
    private IReadOnlyList<PtoCertificateSearch.Row> _rows=Array.Empty<PtoCertificateSearch.Row>();
    private readonly DispatcherTimer _filterTimer=new(){Interval=TimeSpan.FromMilliseconds(150)};
    private readonly WrapPanel _actions=new(){Margin=LayoutSpacing.Get("LayoutCompactSectionGap")};
    private bool _busy,_closed,_ready;
    private CancellationTokenSource? _refreshCancellation;
    private Button? _refreshButton;
    public PtoCertificate? SelectedCertificate {get;private set;}

    public PtoCertificatesWindow(PtoArchive archive,bool pick=false)
    {
        _archive=archive;_pick=pick;
        Title=pick?"Выберите подтверждающий документ":"ПТО · Библиотека сертификатов";
        Width=1050;Height=650;MinWidth=680;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        DynamicFormLayout.Apply(this);
        _grid.SetResourceReference(FrameworkElement.StyleProperty, "DocumentTable");
        _grid.SetResourceReference(DataGrid.RowStyleProperty,"PythonTableRow");
        var panel=new DockPanel{Margin=LayoutSpacing.Get("LayoutSmallPickerInset")};
        var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        header.Children.Add(_actions);
        void Button(string caption,Func<Task> run,string? icon=null)
        {
            var b=new Button{Content=caption,Padding=LayoutSpacing.Get("LayoutToolbarPadding"),Margin=LayoutSpacing.Get("LayoutCompactToolbarItemGap")};
            b.SetResourceReference(FrameworkElement.StyleProperty, "PythonToolbarButton");
            if(icon is not null)b.SetResourceReference(ContentControl.ContentTemplateProperty, icon);
            b.Click+=async (_,_)=>await RunAsync(run);_actions.Children.Add(b);
            if(run==RefreshAsync)_refreshButton=b;
        }
        Button("Добавить PDF…",New);
        Button("Изменить карточку",Edit);
        Button("Открыть PDF",Open);
        if(pick)
        {
            var choose=new Button{Content="Добавить выбранный в акт",Padding=LayoutSpacing.Get("LayoutToolbarPadding"),Margin=LayoutSpacing.Get("LayoutCompactToolbarItemGap")};
            choose.SetResourceReference(FrameworkElement.StyleProperty,"PythonToolbarButton");
            choose.Click+=(_,_)=>{if(!_busy&&_ready)Choose();};
            _actions.Children.Add(choose);
        }
        Button("Обновить",RefreshAsync,"IconLabelRefresh");
        _search.Margin=LayoutSpacing.Get("LayoutNoInset");
        DynamicFormLayout.Field(_search);
        _search.SetResourceReference(FrameworkElement.StyleProperty,"PythonSearch");
        _search.Background=System.Windows.Media.Brushes.White;
        _search.BorderBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD0,0xD7,0xE2));
        _search.ToolTip="Поиск по производителю, номеру, материалу, виду документа";
        _search.TextChanged+=(_,_)=>QueueFilter();
        _filterTimer.Tick+=FilterTimer_Tick;
        header.Children.Add(PtoFormUi.WithPlaceholder(_search,"Продукция, материал, производитель, номер"));
        foreach(var(title,path,width) in new[]{
            ("Продукция","Product",260d),("Тип","Kind",150d),("Производитель","Manufacturer",180d),
            ("Номер","Number",110d),("Выдан","Issued",85d),("До","Expires",85d),
            ("Проверено","Verified",80d)})
        {
            bool center = path is "Issued" or "Expires" or "Verified" or "Number";
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header=title, SortMemberPath=path, Binding=path switch
                {
                    "Verified"=>new System.Windows.Data.Binding(path){Converter=PtoFormUi.VerifiedText},
                    "Expires"=>PtoFormUi.ExpiryBinding(),
                    _=>new System.Windows.Data.Binding(path)
                },
                Width=path == "Product" ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width),
                MinWidth=path == "Product" ? 190 : 36,
                ElementStyle=(Style)Application.Current.FindResource(center ? "CompactCostCenter" : "CompactCostText"),
                HeaderStyle=(Style)Application.Current.FindResource(center ? "KsQuantityHeader" : "KsTextHeader"),
            });
        }
        TableColumnMenu.SetProtect(_grid, "Продукция|Номер|До|Проверено");
        TableColumnMenu.SetKey(_grid, "pto-certificates");
        _grid.MouseDoubleClick+=async (_,e)=>
        {
            if(_busy||!_ready||e.ChangedButton!=MouseButton.Left||
                e.OriginalSource is not DependencyObject source||
                ItemsControl.ContainerFromElement(_grid,source) is not DataGridRow row||
                row.Item is not PtoCertificate clicked)return;
            _grid.SelectedItem=clicked;
            if(_pick)Choose();else await RunAsync(Edit);
        };
        ScrollViewer.SetIsDeferredScrollingEnabled(_grid,false);
        VirtualizingPanel.SetVirtualizationMode(_grid,VirtualizationMode.Recycling);
        panel.Children.Add(_grid);Content=panel;
        Loaded+=InitialLoad;
        Closing+=(_,e)=>{if(_busy&&_refreshCancellation is null)e.Cancel=true;};
        Closed+=(_,_)=>
        {
            _closed=true;
            _refreshCancellation?.Cancel();
            _filterTimer.Stop();
            _filterTimer.Tick-=FilterTimer_Tick;
        };
    }

    private async void InitialLoad(object sender,RoutedEventArgs e)
    {
        Loaded-=InitialLoad;
        await RunAsync(RefreshAsync);
    }

    private async Task RunAsync(Func<Task> act)
    {
        if(_busy||_closed||(!_ready&&act!=RefreshAsync))return;
        if(_ready&&_filterTimer.IsEnabled)
        {
            _filterTimer.Stop();
            ApplyFilter(Selected()?.Id);
        }
        _busy=true;_actions.IsEnabled=_grid.IsEnabled=_search.IsEnabled=false;
        _filterTimer.Stop();
        try{await act();}
        catch(Exception e)
        {
            if(e is PtoCommitUncertainException or DBConcurrencyException)InvalidateSnapshot();
            if(!_closed)MessageBox.Show(this,e.Message+(!_ready
                ?"\nОбновите библиотеку перед следующей операцией.":""),"Библиотека сертификатов",MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _busy=false;
            if(!_closed)
            {
                _actions.IsEnabled=true;_grid.IsEnabled=_search.IsEnabled=_ready;
                foreach(var button in _actions.Children.OfType<Button>())
                    button.IsEnabled=_ready||ReferenceEquals(button,_refreshButton);
            }
        }
    }

    private PtoCertificate? Selected()=>_grid.SelectedItem as PtoCertificate;
    private void InvalidateSnapshot()
    {
        _ready=false;
        _grid.ItemsSource=null;
        _rows=Array.Empty<PtoCertificateSearch.Row>();
    }

    private async Task RefreshAsync()
    {
        var selected=Selected()?.Id;
        InvalidateSnapshot();
        using var cancellation=new CancellationTokenSource();
        _refreshCancellation=cancellation;
        var token=cancellation.Token;
        try
        {
            var rows=await Task.Run(()=>PtoCertificateSearch.Build(_archive.Sql.Certificates(token:token)),token);
            if(_closed||token.IsCancellationRequested)return;
            _rows=rows;
            _ready=true;
            ApplyFilter(selected);
        }
        finally{_refreshCancellation=null;}
    }

    private async Task RefreshAfterWriteAsync()
    {
        try{await RefreshAsync();}
        catch(Exception e)
        {
            InvalidateSnapshot();
            if(!_closed)MessageBox.Show(this,"Изменения сохранены, но библиотека не обновилась.\n"+e.Message+
                "\nНажмите «Обновить», не повторяйте запись.","Библиотека сертификатов",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    private void QueueFilter()
    {
        if(_busy||_closed||!_ready)return;
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void FilterTimer_Tick(object? sender,EventArgs e)
    {
        _filterTimer.Stop();
        if(!_busy&&!_closed&&_ready)ApplyFilter(Selected()?.Id);
    }

    private void ApplyFilter(Guid? selected)
    {
        var visible=PtoCertificateSearch.Filter(_rows,_search.Text);
        _grid.ItemsSource=visible;
        _grid.SelectedItem=visible.FirstOrDefault(c=>c.Id==selected);
    }
    private async Task New()
    {
        var picker=new OpenFileDialog{Title="Добавить сертификат / декларацию / паспорт PDF",
            Filter="PDF (*.pdf)|*.pdf"};
        if(picker.ShowDialog(this)!=true)return;
        var cert=new PtoCertificate();
        if(!EditDialog(cert))return;
        var path=picker.FileName;
        await Task.Run(()=>_archive.ImportCertificate(path,cert));
        await RefreshAfterWriteAsync();
    }
    private async Task Edit()
    {
        if(Selected() is not { } current)return;
        // detached copy, so rejecting the dialog never changes the list or SQL snapshots.
        var data=System.Text.Json.JsonSerializer.Deserialize<PtoCertificate>(
            System.Text.Json.JsonSerializer.Serialize(current,PtoRules.Json),PtoRules.Json)!;
        data.Revision=current.Revision;
        if(!EditDialog(data))return;
        await Task.Run(()=>_archive.Sql.SaveCertificate(data));
        await RefreshAfterWriteAsync();
    }
    private bool EditDialog(PtoCertificate c)
    {
        var dlg=new Window {Owner=this,Title="Реквизиты документа о качестве",Width=720,Height=540,MinWidth=550,MinHeight=430,
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        WorkspaceWindowUi.ApplyChrome(dlg);
        var panel=new DockPanel{Margin=LayoutSpacing.Get("LayoutCompactDialogInset")};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            Margin=LayoutSpacing.Get("LayoutFormFooterGap")};
        var save=new Button{Content="Сохранить реквизиты",Padding=LayoutSpacing.Get("LayoutDialogActionPadding"),Margin=LayoutSpacing.Get("LayoutDialogActionGap")};
        save.SetResourceReference(FrameworkElement.StyleProperty,"PythonToolbarButton");
        var cancel=new Button{Content="Отмена",IsCancel=true,Padding=LayoutSpacing.Get("LayoutDialogActionPadding")};
        cancel.SetResourceReference(FrameworkElement.StyleProperty,"PythonToolbarButton");
        actions.Children.Add(save);actions.Children.Add(cancel);
        DockPanel.SetDock(actions,Dock.Bottom);panel.Children.Add(actions);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var stack=new StackPanel();
        scroll.Content=stack;panel.Children.Add(scroll);
        var types=new ComboBox{TabIndex=0,ItemsSource=PtoRules.QualityKinds,SelectedItem=c.Kind,MinHeight=32};
        PtoFormUi.AddRow(stack,"Тип документа",types,230);
        var fields=new Dictionary<string,TextBox>();
        foreach(var (key,label,value) in new[]{
            ("product","Продукция / оборудование",c.Product),
            ("manufacturer","Производитель",c.Manufacturer),("number","Номер",c.Number),
            ("issued","Дата выдачи ДД.ММ.ГГГГ",c.Issued),
            ("expires","Окончание действия ДД.ММ.ГГГГ",c.Expires),
            ("materials","Материалы / примечания для поиска",c.Materials)})
        {
            var edit=new TextBox{Text=value,TabIndex=fields.Count+1,Padding=LayoutSpacing.Get("LayoutCompactInputPadding"),
                TextWrapping=TextWrapping.Wrap,MinHeight=32};
            PtoFormUi.AddRow(stack,label,edit,230);fields[key]=edit;
        }
        var noExpiry=new CheckBox{Content="Срок действия отсутствует (проверено вручную)",
            IsChecked=c.NoExpiry,TabIndex=fields.Count+1,Margin=LayoutSpacing.Get("LayoutFormFieldCaptionGap")};
        var checkedBox=new CheckBox{Content="Реквизиты документа проверены мной вручную",
            IsChecked=c.Verified,TabIndex=fields.Count+2,Margin=LayoutSpacing.Get("LayoutCertificateVerificationGap")};
        stack.Children.Add(noExpiry);stack.Children.Add(checkedBox);
        foreach(var edit in fields.Values)edit.TextChanged+=(_,_)=>checkedBox.IsChecked=false;
        noExpiry.Checked+=(_,_)=>checkedBox.IsChecked=false;
        noExpiry.Unchecked+=(_,_)=>checkedBox.IsChecked=false;
        types.SelectionChanged+=(_,_)=>checkedBox.IsChecked=false;
        save.Click+=(_,_)=>
        {
            try
            {
                c.Kind=types.SelectedItem?.ToString()??"Сертификат";
                c.Product=fields["product"].Text.Trim();c.Manufacturer=fields["manufacturer"].Text.Trim();
                c.Number=fields["number"].Text.Trim();c.Issued=fields["issued"].Text.Trim();
                c.Expires=fields["expires"].Text.Trim();c.Materials=fields["materials"].Text.Trim();
                c.NoExpiry=noExpiry.IsChecked==true;c.Verified=checkedBox.IsChecked==true;
                var issued=PtoRules.Date(c.Issued);
                var expires=PtoRules.Date(c.Expires);
                if(expires.HasValue && issued.HasValue && expires<issued)
                    throw new ArgumentException("Дата окончания раньше даты выдачи.");
                dlg.DialogResult=true;
            }
            catch(Exception ex){MessageBox.Show(dlg,ex.Message,"Проверка дат");}
        };
        dlg.Content=panel;
        save.TabIndex=fields.Count+3;
        cancel.TabIndex=fields.Count+4;
        dlg.Loaded+=(_,_)=>types.Focus();
        return dlg.ShowDialog()==true;
    }
    private async Task Open()
    {
        if(Selected() is not { } current)return;
        var file=await Task.Run(()=>
        {
            var path=_archive.FilePath(current.RelativePath);
            if(!File.Exists(path) || !PtoArchive.Sha(path).Equals(current.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Исходный PDF отсутствует или SHA-256 не совпадает.");
            return path;
        });
        if(!_closed)Process.Start(new ProcessStartInfo(file){UseShellExecute=true});
    }
    private void Choose()
    {
        if(!_ready||_busy||Selected() is not { } current)return;
        // A pending search must not let Enter/double click pick a stale visible row.
        if(_filterTimer.IsEnabled){_filterTimer.Stop();ApplyFilter(current.Id);}
        if(Selected() is not { } confirmed)return;
        SelectedCertificate=confirmed;
        DialogResult=true;
    }
}
