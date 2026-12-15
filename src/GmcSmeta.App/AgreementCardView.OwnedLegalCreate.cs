using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class AgreementCardView
{
    private sealed record PendingLegalCreation(SqlOwnedEmptyAgreementCreate Command);
    private readonly Guid _legalCreateSession=Guid.NewGuid();
    private readonly OrderedWriteGate _legalCreateOrder=new();
    private SqlOwnedEmptyAgreementCreate.Original? _ownedLegalCreateBasis;
    private PendingLegalCreation? _ownedLegalCreatePending;
    private SqlWriteExecutionResult? _ownedLegalCreateResult;
    private bool _ownedLegalCreateDraft;

    private bool OwnedLegalCreateUnresolved => _ownedLegalCreatePending is not null && _ownedLegalCreateResult is null;

    private void BeginOwnedLegalCreate()
    {
        if (_scopedNonce is null || _saving || _loadingCard || _pendingPdf is not null ||
            _ownedLegalCreatePending is not null || _ownedLegalCreateBasis is null || _snapshot is null) return;
        _ownedLegalCreateDraft=true;
        NewLegalButton.IsEnabled=false;
        AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=false;
        SaveButton.IsEnabled=true;
        StatusText.Text="Введите номер, дату и предмет первого договора.";
    }

    private async void RecoverLegalCreate_Click(object sender,RoutedEventArgs e)
    {
        if(_ownedLegalCreatePending is not null) await RunOwnedLegalCreateAsync();
    }

    private async Task RunOwnedLegalCreateAsync()
    {
        if(_scopedNonce is not { } nonce || _saving || _loadingCard || !IsLoaded || _pendingPdf is not null) return;
        var snapshot=_snapshot;
        _saving=true;
        NewLegalButton.IsEnabled=false;
        try
        {
            if(_ownedLegalCreatePending is { } pending)
            {
                await ResolveOwnedLegalCreationAsync(nonce,pending);
                return; // a recovery click is never a new DML attempt
            }
            if(!_ownedLegalCreateDraft || snapshot is null || _ownedLegalCreateBasis is not { } basis ||
                !ReferenceEquals(snapshot.OwnedLegalCreateBasis,basis) || basis.ObjectId!=_objectId ||
                snapshot.LegalCards.Count!=0 || snapshot.Documents.Count!=0) return;
            if(string.IsNullOrWhiteSpace(AgreementNumberBox.Text))
                throw new ArgumentException("Введите номер договора.");
            var input=ReadLegal(ReadPrint(snapshot.Print)) ??
                throw new SqlWriteDependencyException("Изменился исходный снимок карточки.");
            var command=new SqlOwnedEmptyAgreementCreate(nonce,basis,SqlServerAgreements.Validate(input),Guid.NewGuid(),_legalCreateSession);
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_legalCreateSession,basis.Epoch,
                c=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connection,c))));
            void RestoreUnsubmittedDraft()
            {
                _ownedLegalCreatePending=null;
                if(!IsLoaded || !ReferenceEquals(snapshot,_snapshot) ||
                    !ReferenceEquals(basis,_ownedLegalCreateBasis)) return;
                _ownedLegalCreateDraft=true;
                SaveButton.IsEnabled=true;
                AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=false;
            }
            _ownedLegalCreateDraft=false;
            SaveButton.IsEnabled=false;
            AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=true;
            pending=new PendingLegalCreation(command);
            _ownedLegalCreatePending=pending; // immutable intent retained before the worker can write
            ContractCellSaveQueue.Receipt ack;
            OrderedWriteGate.Ticket? reservation=null;
            try
            {
                reservation=_legalCreateOrder.Reserve();
                ack=await queue.EnqueueScoped(prepared,reservation);
            }
            catch
            {
                reservation?.DiscardIfUnused();
                if(reservation is null || !reservation.HasQueueAdmission) RestoreUnsubmittedDraft();
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            if(!ack.Saved && !ack.UnknownCommit && ack.ScopedResult is null)
            {
                RestoreUnsubmittedDraft();
                throw new InvalidOperationException(ack.Error??"Создание не отправлено.");
            }
            await ResolveOwnedLegalCreationAsync(nonce,pending,ack.UnknownCommit ? null : ack.ScopedResult);
        }
        catch(Exception ex)
        {
            StatusText.Text=OwnedLegalCreateUnresolved?
                "Исход записи неизвестен. Нажмите «Сверить создание…»; повторной записи не будет.":
                _ownedLegalCreateResult is not null?
                    "Создание подтверждено, но карточка не перечитана: "+ex.Message : ex.Message;
        }
        finally
        {
            _saving=false;
            NewLegalButton.IsEnabled=_ownedLegalCreatePending is null && !_ownedLegalCreateDraft && _ownedLegalCreateBasis is not null;
            RecoverLegalCreateButton.Visibility=_ownedLegalCreatePending is null?Visibility.Collapsed:Visibility.Visible;
            RecoverLegalCreateButton.IsEnabled=_ownedLegalCreatePending is not null;
        }
    }

    private async Task ResolveOwnedLegalCreationAsync(string nonce,PendingLegalCreation pending,
        SqlWriteExecutionResult? result=null)
    {
        var command=pending.Command;
        if(!ReferenceEquals(_ownedLegalCreatePending,pending)) return;
        result??=_ownedLegalCreateResult;
        var queriedJournal=result is not {HasConsistentEvidence:true} ||
            result.State==SqlWriteExecutionState.Unconfirmed ||
            result.State==SqlWriteExecutionState.ConfirmedApplied &&
                !SqlWriteReceipt.IsConfirmed(_legalCreateSession,command.Intent,result);
        if(queriedJournal)
            result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connection,nonce,command.Intent));
        if(!ReferenceEquals(_ownedLegalCreatePending,pending)) return;
        // A failed journal query does not prove that the earlier creation failed.
        if(result is {HasConsistentEvidence:true} &&
            (result.State==SqlWriteExecutionState.ConfirmedFenced ||
                !queriedJournal && result.State==SqlWriteExecutionState.Rejected))
        {
            _ownedLegalCreatePending=null;
            _ownedLegalCreateBasis=null;
            await LoadCard(null);
            StatusText.Text="Создание не записано. Проверьте карточку перед новой попыткой.";
            return;
        }
        if(result is null) throw new InvalidOperationException("Нужна точная квитанция создания.");
        _=SqlWriteReceipt.RequireConfirmed(_legalCreateSession,command.Intent,result);
        _ownedLegalCreateResult=result;
        if(await LoadCard(null, fresh =>
        {
            if(!ReferenceEquals(_ownedLegalCreatePending,pending) ||
                fresh.ScopedCursor is not { IsPartial:false } cursor || cursor.ProtocolEpoch!=command.Intent.ProtocolEpoch ||
                fresh.SelectedLegal is not { } legal || legal.ObjectId!=_objectId)
                throw new SqlWriteDependencyException("Созданный юридический договор не принадлежит карточке.");
        }, readScopedCard:()=>command.ReadConfirmedCardAsync(_connection,_legalCreateSession,result,_scopedLaunchCursor)))
        {
            _ownedLegalCreatePending=null;
            _ownedLegalCreateResult=null;
            StatusText.Text="Юридический договор создан и перечитан.";
        }
        else if(IsLoaded)
            StatusText.Text="Создание подтверждено, но карточка не перечитана. Повторите сверку.";
    }

}
