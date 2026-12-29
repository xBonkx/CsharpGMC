using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _emptyDopSession=Guid.NewGuid();
    private bool _emptyDopBusy, _emptyDopClosingInstalled;
    private PendingEmptyDop? _emptyDopPending;
    private sealed record PendingEmptyDop(DocumentFileRoute Route,ObjectRow Folder,DocRow Parent,
        long Generation,object Server,SqlEmptyDopCreateCommand Command,SqlWriteExecutionResult? Confirmed=null);

    internal bool CanOfferOwnedEmptyDop(DocRow doc) =>
        ScopedShellNonce is not null && ScopedShellCursor is { IsPartial:false } &&
        CurrentMode==NavigationMode.Contracts &&
        (_emptyDopPending is not null || SqlEmptyDopCreateCommand.SupportsParent(doc) &&
            _objects.Any(o=>o.Id==doc.ObjectId && !o.Archived) && CanStartDocumentMutation(doc));

    private void ShowContractActions(ObjectRow folder, string nonce, Button button, NewContractCardItem tile)
    {
        if (ObjectTotals.DataContext is not ObjectDocuments documents) return;
        bool Current() => button.IsLoaded && nonce == ScopedShellNonce && CanOpenOwnedObjectLegalCard(folder) &&
            ReferenceEquals(button.DataContext, tile) && ReferenceEquals(tile, _objectCardItems.LastOrDefault()) &&
            ReferenceEquals(ObjectTotals.DataContext, documents);
        if (!Current()) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var agreements = documents.Cards.Select(c => c.Document.LegalIdentity)
            .OfType<DocumentLegalIdentity>().Where(c => c is { ActiveCard: true, AgreementId: > 0, CompanyId: > 0 })
            .DistinctBy(c => c.AgreementId).ToArray();
        foreach (var legal in agreements)
        {
            var annex = new MenuItem { Header = agreements.Length == 1 ? "Новое приложение…" :
                $"Новое приложение к договору № {legal.Number} от {legal.Date} (#{legal.AgreementId})…" };
            annex.Click += (_, _) =>
            {
                if (Current()) _ = RunOwnedEmptyKpAsync(folder, nonce, agreementId: legal.AgreementId);
            };
            menu.Items.Add(annex);
        }
        var copies = new MenuItem { Header = "Создать копию сметы…" };
        foreach (var source in documents.Cards.Select(c => c.Document))
        {
            if (SqlKpCopyCommand.AnnexIdentity(source) is not { } identity) continue;
            var option = new MenuItem { Header = source.Title + " · " + source.Name + " (#" + source.Id + ")" };
            option.Click += (_, _) =>
            {
                if (Current() && DocumentLocallyCurrent(source))
                    _ = RunOwnedEmptyKpAsync(folder, nonce, agreementId: identity.Agreement, copyFrom: source);
                else StatusText.Text = "Источник изменился. Обновите карточку (F5).";
            };
            copies.Items.Add(option);
        }
        if (copies.Items.Count > 0) menu.Items.Add(copies);
        var dop = ContextMenuIcons.Create("Создать допсоглашение…", "FilePlus", true);
        foreach (var card in documents.Cards)
        {
            var parent = card.Document;
            bool ParentCurrent() => Current() && SqlEmptyDopCreateCommand.SupportsParent(parent) &&
                CanOfferOwnedEmptyDop(parent) && DocumentLocallyCurrent(parent);
            if (!ParentCurrent()) continue;
            var option = new MenuItem { Header = AgreementPresentation.FullAnnexTitle(parent) + " · " + parent.Name + " (#" + parent.Id + ")" };
            option.Click += (_, _) =>
            {
                if (ParentCurrent()) _ = RunOwnedEmptyDopAsync(parent, nonce, cardCurrent: ParentCurrent);
                else StatusText.Text = "Основание изменилось. Обновите карточку (F5).";
            };
            dop.Items.Add(option);
        }
        dop.IsEnabled = dop.Items.Count > 0;
        if (!dop.IsEnabled) dop.Header = "Нет доступных оснований для ДС";
        menu.Items.Add(dop);
        var excel = new MenuItem { Header = "Добавить из Excel…", IsEnabled = CanOpenExcelImport };
        excel.Click += async (_, _) =>
        {
            if (Current() && CanOpenExcelImport) await ImportExcelForObjectAsync(folder.Id, Current);
        };
        menu.Items.Add(excel);
        menu.IsOpen = true;
    }

    private void ReportEmptyDop(string message,bool show=true)
    {
        if(_startupClosed) return;
        StatusText.Text="Новое ДС: "+message;
        if(show) MessageBox.Show(this,message,"Новое допсоглашение",MessageBoxButton.OK,MessageBoxImage.Information);
    }

    private void EmptyDopClosing(object? sender,CancelEventArgs args)
    {
        if(args.Cancel || !_emptyDopBusy && _emptyDopPending is null) return;
        args.Cancel=true;
        if(_emptyDopBusy) return;
        var pending=_emptyDopPending!;
        if(!EmptyDopShellCurrent(pending))
        {
            ReportEmptyDop("Для сверки ДС вернитесь в исходное подключение.");
            return;
        }
        _=RunOwnedEmptyDopAsync(pending.Parent,pending.Route.Nonce!,closeRecovery:true);
    }

    private bool EmptyDopShellCurrent(PendingEmptyDop pending) =>
        !_startupClosed && pending.Route.Connection==_sqlConnectionString &&
        pending.Route.Nonce==ScopedShellNonce && ReferenceEquals(pending.Server,_serverConn) &&
        ScopedShellCursor?.IsCompletedContinuationOf(pending.Route.Cursor)==true;

    private bool EmptyDopViewCurrent(DocumentFileRoute route,long generation,object server) =>
        ReferenceEquals(server,_serverConn) && DocumentFileRouteCurrent(route) &&
        _navigationDataGeneration==generation && CurrentMode==NavigationMode.Contracts &&
        !_objectCardTransitionPending &&
        (PageHost.Content is not EstimateView editor || editor.CanTransferDocument);

    private async Task RunOwnedEmptyDopAsync(DocRow doc,string nonce,bool closeRecovery=false,
        Func<bool>? cardCurrent=null)
    {
        if(_startupClosed || _emptyDopBusy || _serverConn is not { } server ||
            _sqlConnectionString is not { } connection || nonce!=ScopedShellNonce) return;
        if(!_emptyDopClosingInstalled)
        {
            Closing+=EmptyDopClosing;
            _emptyDopClosingInstalled=true;
        }
        _emptyDopBusy=true;
        try
        {
            if(_emptyDopPending is { } previous)
            {
                var sameParent=previous.Parent.Id==doc.Id && previous.Parent.ObjectId==doc.ObjectId;
                await ResolveEmptyDopAsync(previous,!closeRecovery && sameParent);
                if(!closeRecovery && !sameParent && _emptyDopPending is null)
                    ReportEmptyDop("Прежняя операция сверена. Для нового основания откройте команду снова.");
                return; // A recovery click never opens a form or repeats INSERT.
            }
            if(closeRecovery) return;
            if(!CanLeaveScopedEstimate() || !CanOfferOwnedEmptyDop(doc) ||
                _objects.FirstOrDefault(o=>o.Id==doc.ObjectId && !o.Archived) is not { } folder ||
                CaptureDocumentFileRoute(connection) is not { Nonce:not null, Cursor:{ } displayed } route)
                throw new SqlWriteDependencyException("Завершите сохранение и откройте обычное основное приложение.");
            var generation=_navigationDataGeneration;
            bool OriginalCurrent()=>EmptyDopViewCurrent(route,generation,server) &&
                _objects.Any(o=>ReferenceEquals(o,folder)) && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc) &&
                cardCurrent?.Invoke() != false;
            if(!OriginalCurrent()) throw new SqlWriteDependencyException("Основание изменилось. Обновите список.");
            var basis=await SqlEmptyDopCreateCommand.CaptureAsync(connection,nonce,doc,displayed);
            if(!OriginalCurrent() || !basis.Folder.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
                basis.Folder.ObjectId!=folder.Id || basis.Folder.Name!=folder.Name ||
                !Equals(DocumentMetadata(doc),DocumentMetadata(basis.Main.Document)))
                throw new SqlWriteDependencyException("Основание ДС изменилось. Откройте создание заново.");

            var company=basis.Card.Company;
            var dialog=new ContractDialog(folder.Name,[(doc.Id,AgreementPresentation.FullAnnexTitle(doc),"main")],
                [company],[new ObjectTag("","— обычный")],kind: "dop", baseId: doc.Id,
                defaultCompany:company.Id,allowCopy: false, allowExcelImport: false,
                baseCompanies:new Dictionary<long,long?>{[doc.Id]=doc.CompanyId}) { Owner=this };
            dialog.KindCombo.IsEnabled=false;
            dialog.BaseCombo.IsEnabled=false;
            dialog.CompanyCombo.IsEnabled=false;
            if(dialog.ShowDialog()!=true) return;
            if(dialog.ImportExcelRequested ||
                dialog.Result is not { Kind:"dop", CopyFrom:null, AgreementId:null, AnnexNumber:"" } value ||
                value.BaseContractId != doc.Id || value.CompanyId!=company.Id ||
                !OriginalCurrent() || !basis.Folder.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Не подтверждены прежнее основание или реквизиты нового ДС.");
            var input=new SqlServerWorkspace.NewContractData("dop",value.Number,value.Date,value.Name,value.CompanyId,doc.Id);
            var command=new SqlEmptyDopCreateCommand(nonce,basis,input,Guid.NewGuid(),_emptyDopSession);
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_emptyDopSession,basis.Folder.Cursor.ProtocolEpoch,
                submitted=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection,submitted))));
            var pending=new PendingEmptyDop(route,folder,doc,generation,server,command);
            OrderedWriteGate.Ticket? ticket=null;
            ContractCellSaveQueue.Receipt ack;
            _emptyDopPending=pending;
            try
            {
                ticket=_shellTrashOrder.Reserve();
                ack=await queue.EnqueueScoped(prepared,ticket);
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if(ticket is null || !ticket.HasQueueAdmission) _emptyDopPending=null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            var unknown=ack.RequiresScopedReconciliation(_emptyDopSession,command.Intent);
            if(!unknown && !ack.Saved)
            {
                _emptyDopPending=null;
                throw new SqlWriteDependencyException(ack.Error??"Запись ДС отклонена.");
            }
            if(!unknown) _emptyDopPending=pending with { Confirmed=ack.ScopedResult };
            await ResolveEmptyDopAsync(_emptyDopPending!);
        }
        catch(Exception ex)
        {
            LogError(ex);
            var reason=ex is Microsoft.Data.SqlClient.SqlException { Number:8622 }
                ? "SQL не смог адресно прочитать основание ДС (8622). Проверьте индексы для S‑01."
                : ex.Message;
            ReportEmptyDop(_emptyDopPending is null ? reason :
                "Откройте «Создать допсоглашение» для сверки без повторной записи. "+reason,show:!closeRecovery);
        }
        finally { _emptyDopBusy=false; }
    }

    private async Task ResolveEmptyDopAsync(PendingEmptyDop pending,bool allowOpen=true)
    {
        if(!EmptyDopShellCurrent(pending)) throw new SqlWriteDependencyException("Вернитесь в исходное подключение ДС.");
        var route=pending.Route;
        var intent=pending.Command.Intent;
        var result=pending.Confirmed??await Task.Run(()=>
            SqlWriteExecutor.ReconcileOwnedSchema32(route.Connection,route.Nonce!,intent));
        // Do not settle or publish a recovery result into another shell state.
        if(!EmptyDopShellCurrent(pending)) throw new SqlWriteDependencyException("Изменилось подключение ДС.");
        if(SqlWriteReceipt.IsConfirmedNonApplication(_emptyDopSession,intent,result,journalOnly:true))
        {
            _emptyDopPending=null;
            ReportEmptyDop("ДС не создано. Для новой попытки снова откройте команду.",show:allowOpen);
            return;
        }
        _=SqlWriteReceipt.RequireConfirmed(_emptyDopSession,intent,result);
        _emptyDopPending=pending with { Confirmed=result };
        if(!EmptyDopShellCurrent(pending)) throw new SqlWriteDependencyException("Изменилось подключение ДС.");
        var read=await pending.Command.ReadConfirmedAsync(route.Connection,_emptyDopSession,result);
        _emptyDopPending=null;
        if(!allowOpen) return;

        if(!EmptyDopViewCurrent(route,pending.Generation,pending.Server) ||
            !read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) || read.Superseded ||
            read.Navigation is not { } fresh || fresh.Object.Id!=pending.Folder.Id || fresh.Object.Archived ||
            fresh.RestoredDocumentId!=read.Id ||
            fresh.Documents.SingleOrDefault(d=>d.Id==read.Id && d.ObjectId==fresh.Object.Id) is not
                { Kind:"dop", IsStage:false, StageRest:false, BaseContractId:>0 } target ||
            target.BaseContractId!=pending.Parent.Id)
        {
            ReportEmptyDop("ДС создано, но открытая карточка или её данные изменились. Обновите список (F5).");
            return;
        }
        PublishScopedObjectRows(fresh);
        RefreshNavigation();
        if(EmptyDopViewCurrent(route,pending.Generation+1,pending.Server) &&
            read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
            _objects.Any(o=>ReferenceEquals(o,fresh.Object)) && _docs.Any(d=>ReferenceEquals(d,target)))
            OpenEstimate(target.Id);
        else ReportEmptyDop("ДС создано, но открытая карточка изменилась. Обновите список (F5).");
    }
}
