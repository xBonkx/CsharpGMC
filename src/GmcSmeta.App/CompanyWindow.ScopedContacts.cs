using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public sealed partial class CompanyWindow
{
    private readonly Guid _contactSession=Guid.NewGuid();
    private readonly OrderedWriteGate _contactOrder=new();
    private bool _contactCapability;
    private Button? _contactSave,_contactUndoButton,_contactRefresh;
    private TextBlock? _contactHint;
    private sealed record ContactAttempt(SqlCompanyContactCommand Command,bool Undo,SqlWriteExecutionResult? Ack=null);
    private ContactAttempt? _pendingContact,_contactUndo;

    private StackPanel OwnedContactFooter(Button save,Button refresh,Button close,TextBlock hint)
    {
        _contactSave=save;
        _contactRefresh=refresh;
        _contactHint=hint;
        _contactUndoButton=WorkspaceWindowUi.Button("Отменить правку контактов",async (_,_)=>await SaveOwnedContactsAsync(true));
        save.IsEnabled=_contactUndoButton.IsEnabled=false;
        return WorkspaceWindowUi.Buttons(save,_contactUndoButton,refresh,close);
    }

    private SqlCompanyContactCommand.Basis? SelectedContactBasis()
    {
        if(_ownedCompanies is not { } owned || !_contactCapability || _pendingContact is not null ||
            !OwnedCompanyOwnerCurrent(owned) || _companiesCursor is not { } cursor ||
            _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry { NativeContacts: { } native } entry ||
            entry.Id!=_editingId || native.Id!=entry.Id) return null;
        return new(owned.Nonce,cursor,native);
    }

    private void UpdateContactActions()
    {
        if(_contactSave is null || _contactUndoButton is null || _contactRefresh is null || _contactHint is null ||
            !_fields.TryGetValue("Phone",out var phone) || !_fields.TryGetValue("Email",out var email)) return;
        var basis=SelectedContactBasis();
        var editable=basis is not null;
        phone.IsReadOnly=email.IsReadOnly=!editable;
        _contactSave.IsEnabled=editable && _dirty;
        _contactUndoButton.IsEnabled=editable && !_dirty && _contactUndo is { Ack: not null } own && own.Command.Matches(basis!);
        _list.IsEnabled=_pendingContact is null;
        _contactRefresh.Content=_pendingContact is null?"Обновить":"Сверить запись…";
        _contactHint.Text=_pendingContact is not null
            ? "Исход записи требует сверки. Нажмите «Сверить запись…»: повторной отправки не будет."
            : editable ? "Телефон и E-mail можно изменить. Остальные реквизиты остаются без изменений."
            : "Только просмотр: точный исходный снимок контактов недоступен.";
    }

    private async Task SaveOwnedContactsAsync(bool undo)
    {
        using var operation=_operation.TryEnter(this);
        if(operation is null || SelectedContactBasis() is not { } basis || _closed) return;
        if(!undo && (_fields["Phone"].Text.Length>255 || _fields["Email"].Text.Length>255))
        {
            WorkspaceWindowUi.Error(this,new ArgumentException("Контакт не должен превышать 255 символов."),"Контакты организации");
            return;
        }
        try
        {
            SqlCompanyContactCommand? command;
            if(undo)
            {
                if(_dirty || _contactUndo is not { Ack: { } ack } own) return;
                command=own.Command.Inverse(_contactSession,ack,basis);
            }
            else
                command=SqlCompanyContactCommand.FromEditor(basis,_fields["Phone"].Text,_fields["Email"].Text,
                    Guid.NewGuid(),_contactSession);
            if(command is null) { _dirty=false; return; }
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            if(_ownedCompanies is not { } owned || !OwnedCompanyOwnerCurrent(owned) || !ReferenceEquals(_companiesCursor,basis.Cursor) ||
                _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry entry || !ReferenceEquals(entry.NativeContacts,basis.Item))
                throw new SqlWriteDependencyException("Изменился исходный снимок контактов.");
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_contactSession,basis.Cursor.ProtocolEpoch,
                c=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString,c))));
            var ticket=_contactOrder.Reserve();
            var attempt=new ContactAttempt(command,undo);
            _pendingContact=attempt;
            string? refusal=null;
            UpdateContactActions();
            try
            {
                if(!OwnedCompanyOwnerCurrent(owned)) throw new SqlWriteDependencyException("Изменился владелец справочника.");
                var result=await queue.EnqueueScoped(prepared,ticket);
                if(!ReferenceEquals(_pendingContact,attempt)) return;
                if(!result.RequiresScopedReconciliation(_contactSession,command.Intent))
                {
                    if(!result.Saved) { _pendingContact=null; refusal=result.Error??"Запись отклонена."; }
                    else _pendingContact=attempt with { Ack=result.ScopedResult };
                }
            }
            catch
            {
                ticket.DiscardIfUnused();
                if(!ticket.HasQueueAdmission) _pendingContact=null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            if(refusal is not null)
            {
                _dirty=false;
                _contactUndo=null;
                await LoadOwnedCompaniesAsync(owned,default);
                if(!_closed) WorkspaceWindowUi.Error(this,new SqlWriteDependencyException(refusal),"Контакты организации");
                return;
            }
            if(_pendingContact is { } pending) await ResolveOwnedContactAsync(pending,default);
        }
        catch(Exception ex)
        {
            if(_pendingContact is null) _contactCapability=false; // require a new authoritative basis after refusal
            if(!_closed) WorkspaceWindowUi.Error(this,ex,"Контакты организации");
        }
        finally { UpdateContactActions(); }
    }

    private async Task ResolveOwnedContactAsync(ContactAttempt pending,CancellationToken token)
    {
        if(_ownedCompanies is not { } owned || !ReferenceEquals(pending,_pendingContact) || !OwnedCompanyOwnerCurrent(owned))
            throw new SqlWriteDependencyException("Изменился владелец операции контактов.");
        var command=pending.Command;
        var ack=pending.Ack??await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString,owned.Nonce,command.Intent));
        if(!ReferenceEquals(pending,_pendingContact) || !OwnedCompanyOwnerCurrent(owned)) return;
        if(SqlWriteReceipt.IsConfirmedNonApplication(_contactSession,command.Intent,ack,journalOnly:true))
        {
            _pendingContact=null;
            _contactUndo=null;
            _dirty=false;
            await LoadOwnedCompaniesAsync(owned,token);
            if(!_closed) WorkspaceWindowUi.Error(this,new SqlWriteDependencyException("Запись не выполнена. Данные обновлены."),"Контакты организации");
            return;
        }
        SqlWriteReceipt.RequireConfirmed(_contactSession,command.Intent,ack);
        // Keep the receipt on a failed readback; Refresh only reconciles this operation.
        _pendingContact=pending=pending with { Ack=ack };
        var fresh=await ReadOwnedCompaniesCurrentAsync(owned,token,verifyReceipt:true);
        if(!ReferenceEquals(pending,_pendingContact) || !fresh.Cursor.IsCompletedContinuationOf(command.Original.Cursor))
            throw new SqlWriteDependencyException("Запись подтверждена SQL; повторите только сверку списка.");
        var displayed=fresh.Rows.SingleOrDefault(x=>x.Id==command.Original.Item.Id);
        if(displayed is not null && displayed.NativeContacts is null)
            throw new SqlWriteDependencyException("Запись подтверждена SQL; точные контакты недоступны. Повторите только сверку.");
        var row=displayed?.NativeContacts;
        var matches=row is not null && command.Matches(new(owned.Nonce,fresh.Cursor,row));
        _editingId=command.Original.Item.Id;
        PublishOwnedCompanies(owned,fresh);
        if(!ReferenceEquals(pending,_pendingContact) || !OwnedCompanyOwnerCurrent(owned) ||
            !ReferenceEquals(_companies,fresh.Rows) || !ReferenceEquals(_companiesCursor,fresh.Cursor))
            throw new SqlWriteDependencyException("Запись подтверждена SQL; список ещё не сверен.");
        _pendingContact=null;
        _contactUndo=matches&&!pending.Undo?pending:null;
        if(!matches) throw new SqlWriteDependencyException("Запись подтверждена журналом, но текущие контакты уже отличаются.");
    }
}
