using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private ActCommandTarget? CaptureAdjustment(object sender)
    {
        if(_scopedReadNonce is not null)
            return ScopedAdjustmentCanSubmit ? CaptureReadCommand(sender) : null;
        if(!SqlSchemaCompatibility.Schema31WritesAllowed(_connectionString)||_signed||_contractLocked||
            _details?.SupportsAdjustment!=true||_totals is null||Current is null)return null;
        if(!GridEditInteraction.TryCommitEditor(ActGrid))
            return null;
        return CaptureMoreCommand(sender);
    }

    private async void ActDiscount_Click(object sender,RoutedEventArgs e)
    {
        var target=CaptureAdjustment(sender);
        if(target is null||Current is not { } current||_totals is not { } totals)return;
        var basis=_scopedInputs?.Adjustment;
        var gross=current.Materials+current.Smr+current.Transport+current.Pnr;
        var dialog=new ActDiscountDialog(gross,current.Total,totals.DiscountPercent,
            new DiscountPolicy.ActDiscount(current.DiscountOverride,current.ManualTotalCents,current.DiscountPercent))
            {Owner=Window.GetWindow(this)};
        if(dialog.ShowDialog()!=true||dialog.Result is not { } result)return;
        if(target.ScopedNonce is { } nonce)
        {
            if(basis is null || !ScopedAdjustmentCanSubmit || !IsCurrentReadCommand(target) ||
                !ReferenceEquals(basis,_scopedInputs?.Adjustment)) return;
            try
            {
                var command=SqlActAdjustmentCommand.Discount(nonce,basis,result.Mode,result.Value,Guid.NewGuid(),_scopedSession);
                await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),"Корректировка КС");
            }
            catch(Exception ex){SetStatus(ex.Message,true);}
            return;
        }
        await ApplyAdjustmentAsync(target,()=>SqlServerActs.SaveDiscount(target.ConnectionString,target.ActId,
            result.Mode,result.Value,target.Revision,target.ContractId),"Корректировка КС сохранена.");
    }

    private async void SectionAmounts_Click(object sender,RoutedEventArgs e)
    {
        var target=CaptureAdjustment(sender);
        if(target is null)return;
        try
        {
            if(target.ScopedNonce is { } nonce)
            {
                var basis=_scopedInputs?.Adjustment;
                if(basis is null) return;
                var loaded=await SqlActAdjustmentCommand.CaptureSectionsAsync(target.ConnectionString,nonce,
                    target.ContractId,target.ActId,target.ScopedCursor!);
                bool StillCurrent()=>ScopedAdjustmentCanSubmit && IsCurrentReadCommand(target) &&
                    ReferenceEquals(basis,_scopedInputs?.Adjustment);
                if(!StillCurrent() || loaded.Basis!=basis)
                    throw new InvalidOperationException("Акт изменился. Перечитайте КС.");
                var sectionLabels=_sheet?.Systems.ToDictionary(s=>s.SystemId,s=>s.Label)??new Dictionary<long,string>();
                var sectionDialog=new ActSectionAmountsDialog(loaded.Sections,sectionLabels,Current?.Smr??loaded.Sections.Smr)
                    {Owner=Window.GetWindow(this)};
                if(sectionDialog.ShowDialog()!=true || sectionDialog.Result is not { } amounts || !StillCurrent()) return;
                var command=SqlActAdjustmentCommand.Sections(nonce,loaded,amounts,Guid.NewGuid(),_scopedSession);
                await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),"СМР и транспорт по разделам");
                return;
            }
            var snapshot=await Task.Run(()=>SqlServerActs.ReadSections(target.ConnectionString,target.ActId));
            RequireCurrentActCommand(target);
            if(snapshot.ContractId!=target.ContractId||snapshot.ActId!=target.ActId||
                snapshot.Revision!=target.Revision||snapshot.Signed||snapshot.Locked||!snapshot.Supported)
                throw new InvalidOperationException("Акт изменился или недоступен для правки. Перечитайте КС.");
            var labels=_sheet?.Systems.ToDictionary(s=>s.SystemId,s=>s.Label)??new Dictionary<long,string>();
            var dialog=new ActSectionAmountsDialog(snapshot,labels,Current?.Smr??snapshot.Smr)
                {Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true||dialog.Result is not { } result)return;
            await ApplyAdjustmentAsync(target,()=>SqlServerActs.SaveSections(target.ConnectionString,target.ActId,
                result,target.Revision,target.ContractId),"СМР и транспорт по разделам сохранены.");
        }
        catch(Exception ex){SetStatus(ex.Message,true);}
    }

    private async Task ApplyAdjustmentAsync(ActCommandTarget target,
        Func<SqlServerDatabase.SaveResult> write,string message)
    {
        try
        {
            RequireCurrentActCommand(target);
            if (_signed || _contractLocked || _details?.SupportsAdjustment != true ||
                !SqlSchemaCompatibility.Schema31WritesAllowed(target.ConnectionString))
                throw new InvalidOperationException("Изменение КС недоступно. Перечитайте акт.");
        }
        catch(Exception ex){SetStatus(ex.Message,true);return;}
        try
        {
            var saved=await RunActWriteAsync(write);
            if(_connectionString!=target.ConnectionString||_contractId!=target.ContractId||_actId!=target.ActId)return;
            _revision=saved.Saved?saved.Revision:"";
            SetStatus(saved.Saved?message:saved.Error??"Не удалось сохранить.",!saved.Saved);
        }
        catch(Exception ex)
        {
            if(_connectionString!=target.ConnectionString||_contractId!=target.ContractId||_actId!=target.ActId)return;
            _revision="";
            SetStatus("Исход сохранения неизвестен. Перечитайте КС: "+ex.Message,true);
        }
        Reload();
    }
}
