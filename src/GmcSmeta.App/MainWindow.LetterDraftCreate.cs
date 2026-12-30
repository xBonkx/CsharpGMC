using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private sealed record LetterCreationOffer(long ObjectId,long Document,Func<SqlServerLetters.DraftCreateOwner?> Owner);
    private sealed record PendingLetterCreation(string Connection,SqlServerLetters.DraftCreateCommand Command,
        SqlWriteExecutionResult? Ack=null);
    // Keep an ambiguous operation when the modal list closes. Reopening offers reconciliation, never resubmission.
    private PendingLetterCreation? _pendingLetterCreation;
    private bool _readingOrSavingLetterCreation;

    private bool IsPendingLetterCreation(string connection,string nonce,LetterCreationOffer offer)=>
        _pendingLetterCreation is {} p && p.Connection==connection && p.Command.FixtureNonce==nonce &&
        p.Command.ForDocument(offer.ObjectId,offer.Document);

    private async Task<(SqlServerLetters.DraftBasis? Draft,string Message)> CreateScopedLetterAsync(
        Window window,string connection,string nonce,SqlWriteFeedCursor floor,LetterCreationOffer offer,
        Func<bool> current,CancellationToken token)
    {
        if(!current())return (null,"Выбранный документ изменился.");
        if(_pendingLetterCreation is null)
        {
            if(offer.Owner() is not {} owner)return (null,"Создание письма недоступно для этого документа.");
            var cmd=await SqlServerLetters.PrepareFirstDraftAsync(connection,nonce,floor,owner,_shellTrashSession,
                Guid.NewGuid(),Guid.NewGuid(),DateTime.Today,token);
            if(cmd is null || !current() || !cmd.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                return (null,"Документ или допуск изменился. Откройте список заново.");
            if(MessageBox.Show(window,$"Создать черновик письма № {cmd.Number} для выбранного документа?",
                "Новое письмо",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return (null,"Создание отменено.");
            if(!current() || _pendingLetterCreation is not null)return (null,"Выбранный документ изменился.");
            var prepared=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_shellTrashSession,cmd.Intent.ProtocolEpoch!.Value,
                posted=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection,posted))));
            var pending=new PendingLetterCreation(connection,cmd);
            _pendingLetterCreation=pending;
            OrderedWriteGate.Ticket? ticket=null;
            try
            {
                ticket=_shellTrashOrder.Reserve();
                var ack=await queue.EnqueueScoped(prepared,ticket);
                if(!ack.RequiresScopedReconciliation(_shellTrashSession,cmd.Intent))
                {
                    if(!ack.Saved)
                    {
                        _pendingLetterCreation=null;
                        return(null,"Создание отклонено. Откройте список заново.");
                    }
                    _pendingLetterCreation=pending with {Ack=ack.ScopedResult};
                }
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if(ticket is null || !ticket.HasQueueAdmission)_pendingLetterCreation=null;
                throw;
            }
            finally{await queue.SealScopedAndDrainAsync();}
        }
        if(!IsPendingLetterCreation(connection,nonce,offer) || !current())
            return (null,"Откройте исходный документ для сверки создания.");
        var saved=_pendingLetterCreation!;
        var command=saved.Command;
        var result=saved.Ack??await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(connection,nonce,command.Intent),token);
        if(SqlWriteReceipt.IsConfirmedNonApplication(_shellTrashSession,command.Intent,result,journalOnly:true))
        {
            _pendingLetterCreation=null;
            return(null,"Черновик не создан.");
        }
        if(!SqlWriteReceipt.IsConfirmed(_shellTrashSession,command.Intent,result))
            return(null,"Исход пока не подтверждён. Сверьте создание без повторной записи.");
        _pendingLetterCreation=saved with {Ack=result};
        try
        {
            var basis=await command.ReadConfirmedAsync(connection,result,_shellTrashSession,token);
            _pendingLetterCreation=null;
            return (basis,$"Создан черновик № {basis.Header.Number}.");
        }
        catch(SqlWriteDependencyException)
        {
            _pendingLetterCreation=null;
            return (null,"Письмо создано, но его состояние уже изменилось. Откройте список заново.");
        }
    }
}
