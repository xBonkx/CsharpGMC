using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal void MoveCurrentContract(DocRow doc, string? expectedRevision = null)
    {
        if (ScopedShellNonce is not null)
        {
            _ = RunOwnedLegalTransferAsync(doc);
            return; // Normal S-01 never falls back to the legacy transfer.
        }
        if(!SqlWritesEnabled||_sqlConnectionString is null||doc.Kind!="main") return;
        try
        {
            if (_objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent ||
                CaptureObjectMutation(parent) is not { } captured || !CanStartDocumentMutation(doc) ||
                !DocumentMatchesServer(doc, captured.Revision)) return;
            if (expectedRevision is not null && captured.Revision != expectedRevision)
                throw new InvalidOperationException("Документ изменился. Обновите смету.");
            var snapshot=SqlServerWorkspace.DescribeContractTransfer(captured.Connection,doc.Id);
            if (snapshot.Revision != captured.Revision)
                throw new InvalidOperationException("Документ изменился. Обновите список.");
            if(snapshot.SourceId!=doc.ObjectId)
                throw new InvalidOperationException("Карточка приложения изменилась. Обновите список.");
            var candidates=_objects.Where(o=>!o.Archived&&o.Id!=doc.ObjectId).OrderBy(o=>o.Name).ToList();
            if(candidates.Count==0) throw new InvalidOperationException("Нет другой действующей карточки.");
            var target = PickContractTransferDestination(doc, candidates,
                $"Из карточки «{snapshot.SourceName}». Документов к переносу: {snapshot.DocumentIds.Count}.",
                "Переносятся только выбранное приложение и связанные с ним ДС. Другие приложения останутся в прежней карточке. КС, сметы, вложения и идентификаторы переносятся вместе с документами, но состав общей КС-3 может измениться: он зависит от карточки и номера договора. При наличии связанных этапов или ведомостей выдачи перенос будет отклонён.",
                snapshot.LegalCaption);
            if(target is null || !ObjectMutationCurrent(parent, captured) || !DocumentLocallyCurrent(doc) ||
                !_objects.Any(o => Equals(o, target))) return;
            if (!CanStartDocumentMutation(doc))
                throw new InvalidOperationException("Сначала завершите открытое редактирование и сохранение документов.");
            foreach(var id in snapshot.DocumentIds)
            {
                var member = _docs.FirstOrDefault(d => d.Id == id);
                if (member is not null && (member.ObjectId != doc.ObjectId || !CanStartDocumentMutation(member)))
                    throw new InvalidOperationException("Сначала завершите открытое редактирование и сохранение документов.");
                // Unloaded members remain the native transfer snapshot's responsibility.
                if(id<=int.MaxValue&&_estimateCache.TryGetValue((int)id,out var cached)&&!cached.CanTransferDocument)
                    throw new InvalidOperationException("Сначала завершите открытое редактирование и сохранение документов.");
            }
            SqlServerWorkspace.TransferContract(captured.Connection,doc.Id,snapshot.SourceId,target.Id,snapshot.DocumentIds,snapshot.Revision);
            ReloadAndSelect(target.Id);
            // The revision changed; no obsolete cached view may be reused after transfer.
            OpenEstimate(doc.Id);
            StatusText.Text=$"Приложение перенесено в «{target.Name}».";
        }
        catch(Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this,ex.Message,"Перенос приложения",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    private ObjectRow? PickContractTransferDestination(DocRow doc, IReadOnlyList<ObjectRow> candidates,
        string source, string explanation, string legalCaption = "", string action = "Перенести")
    {
            var dialog=new Window{Owner=this,Title="Перенос приложения",Width=530,SizeToContent=SizeToContent.Height,
                ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            DynamicFormLayout.Apply(dialog);
            var panel=new StackPanel();
            panel.Children.Add(WorkspaceWindowUi.Heading(AgreementPresentation.FullAnnexTitle(doc)));
            panel.Children.Add(new TextBlock{Text=source,
                Margin=LayoutSpacing.Get("LayoutDialogActionRowGap"),TextWrapping=TextWrapping.Wrap});
            if(legalCaption.Length>0)
                panel.Children.Add(new TextBlock{Text="Юридический договор: "+legalCaption,TextWrapping=TextWrapping.Wrap,Margin=LayoutSpacing.Get("LayoutCompactSectionGap")});
            panel.Children.Add(DynamicFormLayout.Secondary("Карточка назначения", "LayoutFormGroupHeadingGap"));
            var picker=new ComboBox{ItemsSource=candidates,DisplayMemberPath="Name",SelectedIndex=-1};
            System.Windows.Automation.AutomationProperties.SetName(picker, "Карточка назначения");
            DynamicFormLayout.Field(picker);
            picker.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("SelectedItem.Name") { Source = picker, Converter = new NonBlankToolTipConverter() });
            panel.Children.Add(picker);
            panel.Children.Add(new TextBlock{Text=explanation,
                TextWrapping=TextWrapping.Wrap,Margin=LayoutSpacing.Get("LayoutDialogSummaryGap")});
            if(legalCaption.Length>0)
                panel.Children.Add(new TextBlock{Text="При самостоятельных договорах перенос разрешён только в карточку без юридических договоров. Реквизиты копируются, существующие договоры не подменяются. При наличии юридических файлов перенос отклоняется.",TextWrapping=TextWrapping.Wrap,Margin=LayoutSpacing.Get("LayoutDialogIntroGap")});
            var actions=new WrapPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=new Button{Content="Отмена",IsCancel=true,MinWidth=100};
            cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
            var confirm=new Button{Content=action,IsDefault=false,IsEnabled=false,MinWidth=110};
            picker.SelectionChanged+=(_,_)=>confirm.IsEnabled=picker.SelectedItem is ObjectRow;
            confirm.Click+=(_,_)=>{ if(picker.SelectedItem is ObjectRow) dialog.DialogResult=true; };
            DynamicFormLayout.StyleActions(confirm,cancel);
            actions.Children.Add(cancel);actions.Children.Add(confirm);
            dialog.Content=DynamicFormLayout.WithFooter(panel,actions);
            ModalFormKeyboard.Configure(dialog,picker,cancel,picker,cancel,confirm);
            return dialog.ShowDialog() == true ? picker.SelectedItem as ObjectRow : null;
    }
}
