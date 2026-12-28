using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public sealed partial class CompanyWindow
{
    private readonly Guid _contactSession=Guid.NewGuid();
    private readonly OrderedWriteGate _contactOrder=new();
    private bool _contactCapability,_createCapability,_deleteCapability,_metadataCapability,_creatingCompany;
    private Button? _newCompanyButton,_deleteCompanyButton,_chooseCompanyLogo,_clearCompanyLogo;
    private Button? _contactSave,_contactUndoButton,_contactRedoButton,_contactRefresh;
    private TextBlock? _contactHint;
    private sealed record ContactAttempt(ISqlWriteAdapter Adapter,SqlWriteIntent Intent,SqlWriteFeedCursor Cursor,
        bool Undo,SqlWriteExecutionResult? Ack=null)
    {
        internal SqlCompanyContactCommand? Command=>Adapter as SqlCompanyContactCommand;
        internal SqlCompanyCreateCommand? Creation=>Adapter as SqlCompanyCreateCommand;
        internal SqlCompanyDeleteCommand? Deletion=>Adapter as SqlCompanyDeleteCommand;
        internal SqlCompanyMetadataCommand? Metadata=>Adapter as SqlCompanyMetadataCommand;
    }
    private ContactAttempt? _pendingContact,_contactUndo,_contactRedo;

    private StackPanel OwnedContactFooter(Button save,Button refresh,Button close,TextBlock hint)
    {
        _contactSave=save;
        _contactRefresh=refresh;
        _contactHint=hint;
        _contactUndoButton=WorkspaceWindowUi.Button("Отменить правку контактов",async (_,_)=>await SaveOwnedContactsAsync(true));
        _contactRedoButton=WorkspaceWindowUi.Button("Вернуть правку контактов",async (_,_)=>await SaveOwnedContactsAsync(false,redo:true));
        save.IsEnabled=_contactUndoButton.IsEnabled=_contactRedoButton.IsEnabled=false;
        return WorkspaceWindowUi.Buttons(save,_contactUndoButton,_contactRedoButton,refresh,close);
    }

    private SqlCompanyContactCommand.Basis? SelectedContactBasis()=>!_contactCapability?null:SelectedCompanyBasis();

    private SqlCompanyContactCommand.Basis? SelectedDeletionBasis()=>
        !_deleteCapability || _dirty ||
        _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry { Uses:0,AgreementUses:0 }
            ?null:SelectedCompanyBasis();

    private SqlCompanyContactCommand.Basis? SelectedMetadataBasis()=>
        !_metadataCapability || _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry { Uses:0,AgreementUses:0,
            NativeContacts: { Form: not null } }?null:SelectedCompanyBasis();

    private bool CanEditCompanyLogo()=>CanEditNewCompany() || SelectedMetadataBasis() is not null;

    private bool CanClearLogo()=>_logo is not null && (_ownedCompanies is null || CanEditCompanyLogo());

    private SqlCompanyContactCommand.Basis? SelectedCompanyBasis()
    {
        if(_ownedCompanies is not { } owned || _pendingContact is not null ||
            !OwnedCompanyOwnerCurrent(owned) || _companiesCursor is not { } cursor ||
            _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry { NativeContacts: { } native } entry ||
            entry.Id!=_editingId || native.Id!=entry.Id) return null;
        return new(owned.Nonce,cursor,native);
    }

    private bool CanStartCompanyCreation()=>_createCapability && _pendingContact is null &&
        _ownedCompanies is { } owned && OwnedCompanyOwnerCurrent(owned);

    private bool CanEditNewCompany()=>CanStartCompanyCreation() && _creatingCompany &&
        _editingId==0 && _list.SelectedItem is null;

    private void UpdateContactActions()
    {
        if(_contactSave is null || _contactUndoButton is null || _contactRedoButton is null || _contactRefresh is null || _contactHint is null ||
            !_fields.TryGetValue("Phone",out var phone) || !_fields.TryGetValue("Email",out var email)) return;
        var basis=SelectedContactBasis();
        var editable=basis is not null;
        var creating=CanEditNewCompany();
        var metadata=SelectedMetadataBasis() is not null;
        foreach(var field in _fields.Values) field.IsReadOnly=!(creating||metadata);
        phone.IsReadOnly=email.IsReadOnly=!(editable||creating||metadata);
        if(_newCompanyButton is not null) _newCompanyButton.IsEnabled=CanStartCompanyCreation()&&!_dirty;
        if(_deleteCompanyButton is not null) _deleteCompanyButton.IsEnabled=SelectedDeletionBasis() is not null;
        if(_chooseCompanyLogo is not null) _chooseCompanyLogo.IsEnabled=creating||metadata;
        if(_clearCompanyLogo is not null) _clearCompanyLogo.IsEnabled=CanClearLogo();
        _contactSave.IsEnabled=(editable||creating||metadata) && _dirty;
        bool CanApplyHistory(ContactAttempt? own)=>editable && !_dirty &&
            own is { Ack: { } ack, Command: { } command } &&
            SqlWriteReceipt.IsConfirmed(_contactSession,own.Intent,ack) && command.Matches(basis!);
        _contactUndoButton.IsEnabled=CanApplyHistory(_contactUndo);
        _contactRedoButton.IsEnabled=CanApplyHistory(_contactRedo);
        _list.IsEnabled=_pendingContact is null;
        _contactRefresh.Content=_pendingContact is null?"Обновить":"Сверить запись…";
        _contactHint.Text=_pendingContact is not null
            ? "Исход записи требует сверки. Нажмите «Сверить запись…»: повторной отправки не будет."
            : creating ? "Заполните реквизиты новой организации."
            : metadata ? "Неиспользуемая организация: можно изменить реквизиты."
            : editable ? "Телефон и E-mail можно изменить. Остальные реквизиты остаются без изменений."
            : "Только просмотр: точный исходный снимок контактов недоступен.";
    }

    private async Task SaveOwnedContactsAsync(bool undo,bool delete=false,bool redo=false)
    {
        var history=undo||redo;
        if(undo&&redo || delete&&history) return;
        using var operation=_operation.TryEnter(this);
        if(operation is null || _closed || _ownedCompanies is not { } owned ||
            !OwnedCompanyOwnerCurrent(owned) || _companiesCursor is not { } cursor) return;
        var metadataBasis=!history&&!delete?SelectedMetadataBasis():null;
        var basis=delete?SelectedDeletionBasis():metadataBasis??SelectedContactBasis();
        var creating=!history && !delete && CanEditNewCompany();
        if(!creating && basis is null) return;
        try
        {
            ContactAttempt attempt;
            if(delete)
            {
                if(history || basis is null || _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry item ||
                    !ConfirmCompanyDeletion(item)) return;
                // The explicit dialog may pump events. Check the same native
                // row and cursor again before submitting the irreversible write.
                var current=SelectedDeletionBasis();
                if(current is null || !ReferenceEquals(current.Cursor,basis.Cursor) ||
                    !ReferenceEquals(current.Item,basis.Item) || !ReferenceEquals(_list.SelectedItem,item)) return;
                var deletion=new SqlCompanyDeleteCommand(basis,Guid.NewGuid(),_contactSession);
                attempt=new(deletion,deletion.Intent,cursor,false);
            }
            else if(creating)
            {
                if(CaptureCompanyEditor(null) is not { } input) return;
                SqlCompanyCreateCommand creation;
                try { creation=new(owned.Nonce,cursor,input,Guid.NewGuid(),_contactSession); }
                catch(ArgumentException ex)
                {
                    WorkspaceWindowUi.Error(this,ex,"Новая организация");
                    return; // Stay in the editor for an invalid input; nothing was submitted.
                }
                if(!CanEditNewCompany() || !ReferenceEquals(_companiesCursor,cursor))
                    throw new SqlWriteDependencyException("Изменилась форма новой организации.");
                attempt=new(creation,creation.Intent,cursor,false);
            }
            else if(metadataBasis is not null)
            {
                if(_list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry entry ||
                    CaptureCompanyEditor(entry,preserveDisplayedName:true) is not { } input) return;
                SqlCompanyMetadataCommand? metadata;
                try { metadata=SqlCompanyMetadataCommand.FromEditor(metadataBasis,input,Guid.NewGuid(),_contactSession); }
                catch(ArgumentException ex)
                {
                    WorkspaceWindowUi.Error(this,ex,"Реквизиты организации");
                    return;
                }
                if(metadata is null) { _dirty=false; return; }
                var current=SelectedMetadataBasis();
                if(current is null || !ReferenceEquals(current.Cursor,metadataBasis.Cursor) ||
                    !ReferenceEquals(current.Item,metadataBasis.Item) || !ReferenceEquals(_list.SelectedItem,entry))
                    throw new SqlWriteDependencyException("Изменился исходный снимок организации.");
                if(metadata.Desired.OwnerDigest==metadataBasis.Item.OwnerDigest && SelectedContactBasis() is { } contactBasis)
                {
                    // Contact-only changes keep the independent field CAS and
                    // own Undo even on an unused organization.
                    var contact=SqlCompanyContactCommand.FromEditor(contactBasis,input.Phone,input.Email,Guid.NewGuid(),_contactSession);
                    if(contact is null) { _dirty=false; return; }
                    attempt=new(contact,contact.Intent,cursor,false);
                }
                else attempt=new(metadata,metadata.Intent,cursor,false);
            }
            else
            {
                if(!history && (_fields["Phone"].Text.Length>255 || _fields["Email"].Text.Length>255))
                    throw new ArgumentException("Контакт не должен превышать 255 символов.");
                SqlCompanyContactCommand? command;
                if(history)
                {
                    var previous=undo?_contactUndo:_contactRedo;
                    if(_dirty || previous is not { Ack: { } ack,Command: { } own }) return;
                    // Redo is precisely the inverse of the last own confirmed
                    // Undo, never a replay of the original operation.
                    command=own.Inverse(_contactSession,ack,basis!);
                }
                else
                    command=SqlCompanyContactCommand.FromEditor(basis!,_fields["Phone"].Text,_fields["Email"].Text,
                        Guid.NewGuid(),_contactSession);
                if(command is null) { _dirty=false; return; }
                if(!OwnedCompanyOwnerCurrent(owned) || !ReferenceEquals(_companiesCursor,basis!.Cursor) ||
                    _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry entry || !ReferenceEquals(entry.NativeContacts,basis.Item))
                    throw new SqlWriteDependencyException("Изменился исходный снимок контактов.");
                attempt=new(command,command.Intent,cursor,undo);
            }
            var prepared=SqlWriteExecutor.Prepare(attempt.Intent,attempt.Adapter);
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_contactSession,cursor.ProtocolEpoch,
                c=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString,c))));
            var ticket=_contactOrder.Reserve();
            _pendingContact=attempt;
            string? refusal=null;
            UpdateContactActions();
            try
            {
                if(!OwnedCompanyOwnerCurrent(owned)) throw new SqlWriteDependencyException("Изменился владелец справочника.");
                var result=await queue.EnqueueScoped(prepared,ticket);
                if(!ReferenceEquals(_pendingContact,attempt)) return;
                if(!result.RequiresScopedReconciliation(_contactSession,attempt.Intent))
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
                _contactUndo=_contactRedo=null;
                await LoadOwnedCompaniesAsync(owned,default);
                if(!_closed) WorkspaceWindowUi.Error(this,new SqlWriteDependencyException(refusal),"Контакты организации");
                return;
            }
            if(_pendingContact is { } pending) await ResolveOwnedContactAsync(pending,default);
        }
        catch(Exception ex)
        {
            if(_pendingContact is null) { _contactCapability=false; _createCapability=false; _deleteCapability=false; _metadataCapability=false; } // require a new authoritative basis after refusal
            if(!_closed) WorkspaceWindowUi.Error(this,ex,"Контакты организации");
        }
        finally { UpdateContactActions(); }
    }

    private async Task ResolveOwnedContactAsync(ContactAttempt pending,CancellationToken token)
    {
        if(_ownedCompanies is not { } owned || !ReferenceEquals(pending,_pendingContact) || !OwnedCompanyOwnerCurrent(owned))
            throw new SqlWriteDependencyException("Изменился владелец операции контактов.");
        var ack=pending.Ack??await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString,owned.Nonce,pending.Intent));
        if(!ReferenceEquals(pending,_pendingContact) || !OwnedCompanyOwnerCurrent(owned)) return;
        if(SqlWriteReceipt.IsConfirmedNonApplication(_contactSession,pending.Intent,ack,journalOnly:true))
        {
            _pendingContact=null;
            _contactUndo=_contactRedo=null;
            _dirty=false;
            await LoadOwnedCompaniesAsync(owned,token);
            if(!_closed) WorkspaceWindowUi.Error(this,new SqlWriteDependencyException("Запись не выполнена. Данные обновлены."),"Контакты организации");
            return;
        }
        var receipt=SqlWriteReceipt.RequireConfirmed(_contactSession,pending.Intent,ack);
        // Keep the receipt on a failed readback; Refresh only reconciles this operation.
        _pendingContact=pending=pending with { Ack=ack };
        var fresh=await ReadOwnedCompaniesCurrentAsync(owned,token,verifyReceipt:true,pending.Creation,receipt);
        if(!ReferenceEquals(pending,_pendingContact) || !fresh.Cursor.IsCompletedContinuationOf(pending.Cursor))
            throw new SqlWriteDependencyException("Запись подтверждена SQL; повторите только сверку списка.");
        bool matches;
        if(pending.Command is { } command)
        {
            var displayed=fresh.Rows.SingleOrDefault(x=>x.Id==command.Original.Item.Id);
            if(displayed is not null && displayed.NativeContacts is null)
                throw new SqlWriteDependencyException("Запись подтверждена SQL; точные контакты недоступны. Повторите только сверку.");
            var row=displayed?.NativeContacts;
            matches=row is not null && command.Matches(new(owned.Nonce,fresh.Cursor,row));
            _editingId=command.Original.Item.Id;
        }
        else if(pending.Metadata is { } metadata)
        {
            var displayed=fresh.Rows.SingleOrDefault(x=>x.Id==metadata.Original.Item.Id);
            if(displayed is not null && displayed.NativeContacts is null)
                throw new SqlWriteDependencyException("Запись подтверждена SQL; точные реквизиты недоступны. Повторите только сверку.");
            matches=displayed?.NativeContacts is { } row && metadata.Matches(new(owned.Nonce,fresh.Cursor,row));
            _editingId=metadata.Original.Item.Id;
        }
        else if(pending.Deletion is { } deletion)
        {
            matches=!fresh.Rows.Any(x=>x.Id==deletion.Original.Item.Id);
            _editingId=matches?0:deletion.Original.Item.Id;
        }
        else
        {
            _editingId=fresh.CreatedId??throw new InvalidDataException("Не подтверждён ID новой организации.");
            matches=fresh.Rows.Any(x=>x.Id==_editingId);
        }
        PublishOwnedCompanies(owned,fresh);
        if(!ReferenceEquals(pending,_pendingContact) || !OwnedCompanyOwnerCurrent(owned) ||
            !ReferenceEquals(_companies,fresh.Rows) || !ReferenceEquals(_companiesCursor,fresh.Cursor))
            throw new SqlWriteDependencyException("Запись подтверждена SQL; список ещё не сверен.");
        _pendingContact=null;
        var own=matches&&pending.Command is not null?pending:null;
        _contactUndo=pending.Undo?null:own;
        _contactRedo=pending.Undo?own:null;
        if(!matches) throw new SqlWriteDependencyException("Запись подтверждена журналом, но текущие данные организации уже отличаются.");
    }
}
