using GmcSmeta.Core.Domain;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace GmcSmeta.App;

public partial class PtoWindow
{
    private bool Belongs(PtoPackage p)=>
        (!_scopeObjectId.HasValue || p.ObjectId==_scopeObjectId) &&
        (!_scopeContractId.HasValue || p.ContractId==_scopeContractId);
    private void RequirePackageListCurrent()
    {
        if(_packageWriteNeedsRefresh)
            throw new InvalidOperationException("Сначала обновите список комплектов и проверьте результат предыдущей операции.");
    }

    private async Task<PtoPackage?> SelectedAsync()
    {
        if(Packages.SelectedItem is not PtoPackageListProjection.Row selected)return null;
        var archive=_archive;
        var current=await Task.Run(()=>archive.Sql.Get(selected.Id,_scopeObjectId));
        if(!ReferenceEquals(archive,_archive) || !ReferenceEquals(Packages.SelectedItem,selected) ||
            current.Id!=selected.Id || current.Revision!=selected.Revision ||
            current.ObjectId!=selected.ObjectId || current.ContractId!=selected.ContractId || !Belongs(current))
        {
            await ReloadAfterArchiveChangeAsync();
            return null;
        }
        return current;
    }

    private async Task EditAsync(PtoPackage p)
    {
        // The editor can save or release a package. Do not reuse the list
        // until its authoritative post-dialog readback succeeds.
        _packageWriteNeedsRefresh=true;
        new PtoEditorWindow(_archive,p,_connection) { Owner=this }.ShowDialog();
        await ReloadAfterArchiveChangeAsync(p.Id);
    }

    private async void Create_Click(object sender,RoutedEventArgs e)=>await RunArchiveOperationAsync(async ()=>
    {
        RequirePackageListCurrent();
        // One contract query per picker, not one synchronous SQL read per object switch.
        var choices=await Task.Run(()=>
        {
            var availableObjects=_source.Objects(_scopeObjectId).ToArray();
            if(availableObjects.Length==0)throw new InvalidOperationException("Для ПТО отсутствуют доступные объекты.");
            return (Objects:availableObjects,Contracts:_source.Contracts(_scopeObjectId,_scopeContractId).ToLookup(c=>c.ObjectId));
        });
        var objects=choices.Objects;
        if(_scopeContractId is long cid)
        {
            var scopedObject=objects.Single();
            var scopedContract=choices.Contracts[scopedObject.Id].FirstOrDefault(c=>c.Id==cid) ??
                throw new InvalidOperationException("Договор больше не доступен в выбранном объекте.");
            await CreateForAsync(scopedObject,scopedContract);
            return;
        }
        var picker=new Window
        {
            Owner=this,Title="Создать комплект ПТО",Width=610,SizeToContent=SizeToContent.Height,MinHeight=285,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize
        };
        var panel=new StackPanel{Margin=LayoutSpacing.Get("LayoutComfortableDialogInset")};
        panel.Children.Add(new TextBlock{Text="Объект:",Margin=LayoutSpacing.Get("LayoutDialogListItemGap")});
        var objBox=new ComboBox{ItemsSource=objects,SelectedIndex=0,Margin=LayoutSpacing.Get("LayoutFormGroupSeparatorGap"),
            DisplayMemberPath="Name"};
        panel.Children.Add(objBox);
        panel.Children.Add(new TextBlock{Text="Источник объёмов (можно создать комплект без договора):",
            Margin=LayoutSpacing.Get("LayoutDialogListItemGap")});
        var contractBox=new ComboBox { Margin=LayoutSpacing.Get("LayoutDialogIntroGap") };
        panel.Children.Add(contractBox);
        void UpdateContracts()
        {
            if(objBox.SelectedItem is not PtoSqlSource.ObjectChoice choice)return;
            var items=new List<object>{"Без договора — самостоятельный комплект"};
            items.AddRange(choices.Contracts[choice.Id]);
            contractBox.ItemsSource=items;contractBox.SelectedIndex=0;
        }
        objBox.SelectionChanged+=(_,_)=>UpdateContracts();
        UpdateContracts();
        var create=new Button {Content="Создать",Padding=LayoutSpacing.Get("LayoutWideActionPadding"),
            HorizontalAlignment=HorizontalAlignment.Right};
        create.Click+=(_,_)=>picker.DialogResult=true;
        var cancel=ModalFormKeyboard.Cancel();
        panel.Children.Add(ModalFormKeyboard.Footer(create,cancel));
        picker.Content=panel;
        ModalFormKeyboard.Configure(picker,objBox,cancel,objBox,contractBox,create,cancel);
        if(picker.ShowDialog()!=true || objBox.SelectedItem is not PtoSqlSource.ObjectChoice obj)return;
        var contract=contractBox.SelectedItem as PtoContractContext;
        await CreateForAsync(obj,contract);
    });

    private async Task CreateForAsync(PtoSqlSource.ObjectChoice obj,PtoContractContext? contract)
    {
        if(_scopeObjectId.HasValue && obj.Id!=_scopeObjectId ||
            _scopeContractId.HasValue && contract?.Id!=_scopeContractId)
            throw new InvalidOperationException("Неверная привязка комплекта ПТО.");
        var archive=_archive;
        _packageWriteNeedsRefresh=true;
        var p=await Task.Run(()=>
        {
            // Snapshot revalidates the original picker identity and reads
            // object, legal context and quantities inside one revision fence.
            var (package,sourceRevision)=_source.SnapshotWithRevision(obj,contract,archive.Sql.ObjectProfile(obj.Id));
            package.Fields["number"]=PtoRules.NextNumber(archive.Sql.Packages(obj.Id),package);
            archive.Sql.Save(package,sourceRevision);
            return package;
        });
        await EditAsync(p);
    }

    private async void Edit_Click(object sender,RoutedEventArgs e)=>await RunArchiveOperationAsync(async ()=>
    {
        RequirePackageListCurrent();
        if(await SelectedAsync() is { } selected)await EditAsync(selected);
    });
    private void Packages_DoubleClick(object sender,MouseButtonEventArgs e)=>Edit_Click(sender,e);

    private async void Copy_Click(object sender,RoutedEventArgs e)=>await RunArchiveOperationAsync(async ()=>
    {
        RequirePackageListCurrent();
        if(await SelectedAsync() is not { } p)return;
        var archive=_archive;
        _packageWriteNeedsRefresh=true;
        var copy=await Task.Run(()=>archive.Sql.Copy(p.Id,p.Revision,p.ObjectId));
        await EditAsync(copy);
    });

    private async void Delete_Click(object sender,RoutedEventArgs e)=>await RunArchiveOperationAsync(async ()=>
    {
        RequirePackageListCurrent();
        if(await SelectedAsync() is not { } p)return;
        if(MessageBox.Show(this,"Удалить АОСР № "+PtoRules.Text(p,"number")+
            "? Ранее опубликованные комплекты и исходные файлы остаются в архиве.",
            "Удаление",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var archive=_archive;
        _packageWriteNeedsRefresh=true;
        await Task.Run(()=>archive.Sql.Delete(p));
        await ReloadAfterArchiveChangeAsync();
    });

    private async void Certificates_Click(object sender,RoutedEventArgs e)=>await RunArchiveOperationAsync(async ()=>
    {
        RequirePackageListCurrent();
        new PtoCertificatesWindow(_archive) {Owner=this}.ShowDialog();
        await ReloadAfterArchiveChangeAsync();
    });

    private async void ObjectCard_Click(object sender,RoutedEventArgs e)=>await RunArchiveOperationAsync(async ()=>
    {
        RequirePackageListCurrent();
        var hadSelection=SelectedId().HasValue;
        var selected=await SelectedAsync();
        if(hadSelection && selected is null)return;
        var archive=_archive;
        var profile=await Task.Run(()=>
        {
            var objects=_source.Objects();
            var candidate=selected is not null?objects.FirstOrDefault(x=>x.Id==selected.ObjectId):
                objects.FirstOrDefault(x=>_scopeObjectId is null || x.Id==_scopeObjectId);
            if(candidate is null)return (Object:(PtoSqlSource.ObjectChoice?)null,Profile:new Dictionary<string,string>(),Revision:0L);
            var (data,version)=archive.Sql.ReadObjectProfile(candidate.Id);
            return (Object:(PtoSqlSource.ObjectChoice?)candidate,Profile:data,Revision:version);
        });
        var obj=profile.Object;
        if(obj is null)return;
        var (current,revision)=(profile.Profile,profile.Revision);
        var dialog=new Window
        {
            Owner=this,Title="Карточка объекта — заготовка ПТО · "+obj.Name,
            Width=750,Height=650,WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        var panel=new DockPanel{Margin=LayoutSpacing.Get("LayoutSmallPickerInset")};
        var note=new TextBlock { Text="Общие реквизиты объекта берутся из SQL Server только для чтения. "+
            "Здесь редактируются исключительно ПТО-заготовки новых актов, старые снимки не изменяются.\n"+
            "Объект: "+obj.Name+" · Адрес: "+obj.Address+" · Заказчик: "+obj.Customer,
            TextWrapping=TextWrapping.Wrap,Margin=LayoutSpacing.Get("LayoutCompactSectionGap")};
        DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        var save=new Button{Content="Сохранить заготовку ПТО",Padding=LayoutSpacing.Get("LayoutPickerActionPadding"),
            HorizontalAlignment=HorizontalAlignment.Right,Margin=LayoutSpacing.Get("LayoutCompactFooterGap")};
        var cancel=ModalFormKeyboard.Cancel();
        var footer=ModalFormKeyboard.Footer(save,cancel);
        DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);
        var fields=new Dictionary<string,TextBox>();
        var stack=new StackPanel();
        foreach(var key in new[]{"designer","designer_rep","contractor_rep","control_rep",
            "worker_rep","project","standards","next_works","copies","handed_by"})
        {
            stack.Children.Add(new TextBlock{Text=PtoRules.Fields[key],Margin=LayoutSpacing.Get("LayoutReferenceFieldCaptionGap")});
            var edit=new TextBox{Text=current.GetValueOrDefault(key,""),AcceptsReturn=true,
                TextWrapping=TextWrapping.Wrap,MinHeight=35,MaxHeight=90,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            stack.Children.Add(edit);fields[key]=edit;
        }
        panel.Children.Add(new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var saving=false;
        dialog.Closing+=(_,e)=>{if(saving)e.Cancel=true;};
        save.Click+=async (_,_) =>
        {
            if(saving||!save.IsEnabled)return;
            foreach(var(key,value) in fields)current[key]=value.Text.Trim();
            saving=true;
            panel.IsEnabled=false;
            try
            {
                await Task.Run(()=>archive.Sql.SaveObjectProfile(obj.Id,current,revision));
                saving=false;
                dialog.DialogResult=true;
            }
            catch(Exception ex)
            {
                saving=false;
                panel.IsEnabled=true;
                save.IsEnabled=false;
                MessageBox.Show(dialog,ex.Message+"\nЗакройте карточку и проверьте сохранённые реквизиты.",
                    "Карточка ПТО",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        };
        dialog.Content=panel;
        ModalFormKeyboard.Configure(dialog,fields.Values.First(),cancel,
            fields.Values.Cast<Control>().Append(save).Append(cancel).ToArray());
        dialog.ShowDialog();
    });

    private async void Templates_Click(object sender,RoutedEventArgs e)=>await RunArchiveOperationAsync(async ()=>
    {
        var dialog=new OpenFileDialog{Title="Шаблон АОСР или реестра",
            Filter="Excel (*.xlsx)|*.xlsx"};
        if(dialog.ShowDialog(this)!=true)return;
        var kind=MessageBox.Show(this,
            "Какой оригинальный шаблон загружаете?\nДа — АОСР\nНет — Реестр\nОтмена — не импортировать",
            "Пользовательский шаблон",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
        if(kind==MessageBoxResult.Cancel)return;
        var archive=_archive;
        var path=dialog.FileName;
        var templateKind=kind==MessageBoxResult.Yes?"aosr":"registry";
        await Task.Run(()=>archive.StoreTemplate(templateKind,path));
        MessageBox.Show(this,"Шаблон проверен и сохранён. Оригинал не изменён.","ПТО");
    });
}
