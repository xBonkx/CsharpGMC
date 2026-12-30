using System.Windows;
using GmcSmeta.Core.Db;
using DateCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlAgreementDateCommand;

namespace GmcSmeta.App;

public partial class AgreementCardView
{
    private sealed record PendingLegalCreation(SqlOwnedEmptyAgreementCreate? Command, SqlOwnedAgreementSubjectCommand? Subject,
        SqlWriteFeedCursor? SubjectFloor = null)
    {
        internal SqlKsCustomerSignerCommand? Signer { get; init; }
        internal SqlAgreementCompanyCommand? Company { get; init; }
        internal DateCommand? Date { get; init; }
        internal bool IsField => Subject is not null || Signer is not null || Company is not null || Date is not null;
        internal bool IsAddressUndo { get; init; }
        internal bool DateWasRedo { get; init; }
        internal SqlWriteIntent Intent => Command?.Intent ?? Subject?.Intent ?? Company?.Intent ?? Date?.Intent ?? Signer!.Intent;
        internal Task<SqlServerWorkspace.AgreementCardSnapshot> ReadConfirmedCardAsync(string cs, Guid owner,
            SqlWriteExecutionResult result, SqlWriteFeedCursor? cursor) =>
            Command!.ReadConfirmedCardAsync(cs,owner,result,cursor);
    }
    private readonly Guid _legalCreateSession=Guid.NewGuid();
    private readonly OrderedWriteGate _legalCreateOrder=new();
    private SqlOwnedEmptyAgreementCreate.Original? _ownedLegalCreateBasis;
    private PendingLegalCreation? _ownedLegalCreatePending;
    private SqlWriteExecutionResult? _ownedLegalCreateResult;
    private bool _ownedLegalCreateDraft;
    private (SqlOwnedAgreementSubjectCommand Command,SqlWriteExecutionResult Result)? _addressUndo;
    private (SqlKsCustomerSignerCommand Command,SqlWriteExecutionResult Result)? _signerUndo;
    private bool SignerUndoCurrent(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        _signerUndo is { } step && CanEditCardSigner(snapshot,step.Command.SelectedField) &&
        step.Command.MatchesCardReadback(_legalCreateSession,step.Result,snapshot.OwnedSigner,snapshot.OwnedAddressBasis);
    private bool AddressUndoCurrent(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        _addressUndo is { } step && CanEditOwnedAddress(snapshot) &&
        step.Command.CanUndoAddress(_legalCreateSession,step.Result,snapshot.OwnedAddressBasis);
    private (SqlAgreementCompanyCommand Command, SqlWriteExecutionResult Result)? _companyUndo;
    private bool CompanyChanged(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        snapshot.OwnedCompany is { } basis && LegalCompanySelector.SelectedItem is SqlServerAgreements.Company selected &&
        selected.Id != basis.Value.Id;
    private bool CompanyUndoCurrent(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        _companyUndo is { } step && CanEditCompany(snapshot) &&
        step.Command.CanUndo(_legalCreateSession,step.Result,snapshot.OwnedCompany);

    private void PaintAddressUndo()
    {
        if(UndoAddressButton is null) return;
        var current=_snapshot;
        var signer=current is not null && SignerUndoCurrent(current);
        var company=current is not null && CompanyUndoCurrent(current);
        var date=current is not null && DateUndoCurrent(current);
        UndoAddressButton.Content=date ? (_dateUndo!.Redo ? "Повторить изменение даты" : "Отменить изменение даты") :
            company ? "Отменить смену подрядчика" : signer ? $"Отменить: {_signerUndo!.Value.Command.FieldLabel}" : "Отменить правку адреса";
        UndoAddressButton.Visibility=!_saving && !_loadingCard && Fields.IsEnabled && current is not null &&
            (date || company || signer || AddressUndoCurrent(current)) && !HasUnsavedOwnedSubject(current) ? Visibility.Visible : Visibility.Collapsed;
    }
    private void AddressEditor_Changed(object sender,System.Windows.Controls.TextChangedEventArgs e) => PaintAddressUndo();
    private async void UndoAddress_Click(object sender,RoutedEventArgs e)
    {
        if (_snapshot is not { } snapshot || !(DateUndoCurrent(snapshot) || AddressUndoCurrent(snapshot) || SignerUndoCurrent(snapshot) || CompanyUndoCurrent(snapshot)) || HasUnsavedOwnedSubject(snapshot) || _saving || _loadingCard) return;
        await RunOwnedLegalCreateAsync(undoAddress:true);
    }

    private bool OwnedLegalCreateUnresolved => _ownedLegalCreatePending is not null && _ownedLegalCreateResult is null;

    // A first legal agreement is a draft only for the exact accepted empty
    // object/card. Its owner is required even before a native command exists.
    private bool CanCreateOwnedLegal(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        _scopedNonce is not null && CardSnapshotCurrent(_cardVisit,snapshot) &&
        _pendingPdf is null && _ownedLegalCreatePending is null &&
        snapshot is { LegalEnabled:true, RequiresLegalSelection:false, SelectedLegal:null, ScopedCursor: { IsPartial:false } cursor } &&
        _ownedLegalCreateBasis is { } basis && ReferenceEquals(snapshot.OwnedLegalCreateBasis,basis) &&
        basis.ObjectId==_objectId && basis.Epoch==cursor.ProtocolEpoch &&
        snapshot.LegalCards.Count==0 && snapshot.Documents.Count==0 && LegalSelectionCurrent(snapshot);

    private void FreezeUnsubmittedLegalDraft()
    {
        AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=true;
        SaveButton.IsEnabled=false;
    }

    private void BeginOwnedLegalCreate()
    {
        var visit = _cardVisit;
        if (_saving || _loadingCard || _snapshot is not { } snapshot || !CanCreateOwnedLegal(snapshot)) return;
        bool Current() => CardSnapshotCurrent(visit,snapshot) && CanCreateOwnedLegal(snapshot);
        void Refuse()
        {
            if (!CardSnapshotCurrent(visit,snapshot)) return;
            _ownedLegalCreateDraft=false;
            FreezeUnsubmittedLegalDraft();
        }
        _ownedLegalCreateDraft=true;
        NewLegalButton.IsEnabled=false;
        if (!Current()) { Refuse(); return; }
        AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=false;
        if (!Current()) { Refuse(); return; }
        SaveButton.IsEnabled=true;
        if (!Current()) { Refuse(); return; }
        StatusText.Text="Введите номер, дату и предмет первого договора.";
    }

    private async void RecoverLegalCreate_Click(object sender,RoutedEventArgs e)
    {
        if(_ownedLegalCreatePending is not null) await RunOwnedLegalCreateAsync();
    }

    private async Task RunOwnedLegalCreateAsync(bool undoAddress=false)
    {
        var visit = _cardVisit;
        if(!CardVisitCurrent(visit) || _scopedNonce is not { } nonce || _saving || _loadingCard || _pendingPdf is not null) return;
        if(_ownedDateRead is not null) CancelOwnedDateRead();
        var snapshot=_snapshot;
        _saving=true;
        try
        {
            NewLegalButton.IsEnabled=false;
            if(!CardVisitCurrent(visit)) return;
            if(_ownedLegalCreatePending is { } pending)
            {
                await ResolveOwnedLegalCreationAsync(nonce,pending,visit);
                return; // a recovery click is never a new DML attempt
            }
            if(snapshot is null || !CardSnapshotCurrent(visit,snapshot)) return;
            var creating = _ownedLegalCreateDraft;
            var basis = _ownedLegalCreateBasis;
            ISqlWriteAdapter adapter;
            PendingLegalCreation attempt;
            Guid epoch;
            var signerChanges=ChangedSignerEditors(snapshot);
            if(creating)
            {
                if(basis is null || !CanCreateOwnedLegal(snapshot))
                {
                    FreezeUnsubmittedLegalDraft();
                    StatusText.Text="Карточка изменилась. Обновите реквизиты до сохранения.";
                    return;
                }
                if(string.IsNullOrWhiteSpace(AgreementNumberBox.Text))
                    throw new ArgumentException("Введите номер договора.");
                var input=ReadLegal(ReadPrint(snapshot.Print)) ??
                    throw new SqlWriteDependencyException("Изменился исходный снимок карточки.");
                var creation=new SqlOwnedEmptyAgreementCreate(nonce,basis,SqlServerAgreements.Validate(input),Guid.NewGuid(),_legalCreateSession);
                adapter=creation;
                attempt=new(creation,null);
                epoch=basis.Epoch;
            }
            else if (undoAddress ? DateUndoCurrent(snapshot) : HasUnsavedOwnedDate(snapshot))
            {
                if (!SaveButton.IsEnabled || !CanEditOwnedDate(snapshot) || _ownedDateEditor is not { } editor)
                {
                    StatusText.Text="Основание даты изменилось. Откройте карточку заново.";
                    return;
                }
                if (HasOtherOwnedCardChanges(snapshot) || undoAddress && HasUnsavedOwnedDate(snapshot))
                    throw new InvalidOperationException("Сохраните дату договора отдельно от остальных реквизитов.");
                // A spelling change of the same DATE isn't a native write.
                if (!undoAddress && SqlWriteValue.From(editor.Prepared.Basis.Date).MatchesNative(SqlServerAgreements.Date(AgreementDateBox.Text)))
                {
                    AgreementDateBox.Text=snapshot.SelectedLegal!.Date;
                    return;
                }
                var date=undoAddress
                    ? _dateUndo!.Command.Inverse(_legalCreateSession,_dateUndo.Result,editor.Prepared.Basis)
                    : new DateCommand(nonce,editor.Prepared.Basis,AgreementDateBox.Text,_legalCreateSession);
                adapter=date;
                attempt=new(null,null,editor.Prepared.Cursor)
                {Date=date,IsAddressUndo=undoAddress,DateWasRedo=undoAddress&&_dateUndo!.Redo};
                epoch=editor.Prepared.Basis.Epoch;
            }
            else if (undoAddress ? CompanyUndoCurrent(snapshot) : CompanyChanged(snapshot))
            {
                if (!SaveButton.IsEnabled || !CanEditCompany(snapshot) || snapshot.OwnedCompany is not { } companyBasis ||
                    snapshot.ScopedCursor is not { IsPartial:false } companyFloor || companyFloor.ProtocolEpoch != companyBasis.Epoch ||
                    !ReferenceEquals(companyFloor,_lastPublishedCardCursor)) return;
                if (signerChanges.Length != 0 || LegalSubjectBox.Text != snapshot.SelectedLegal!.Subject ||
                    LegalCustomerAddressBox.Text != snapshot.SelectedLegal.CustomerAddress || undoAddress && HasUnsavedOwnedSubject(snapshot))
                    throw new InvalidOperationException("Сохраните смену подрядчика отдельно от остальных реквизитов.");
                var editCompany = undoAddress
                    ? _companyUndo!.Value.Command.Inverse(_legalCreateSession,_companyUndo.Value.Result,companyBasis)
                    : new SqlAgreementCompanyCommand(nonce, companyBasis,
                        (SqlServerAgreements.Company)LegalCompanySelector.SelectedItem, _legalCreateSession);
                adapter=editCompany;
                attempt=new(null,null,companyFloor) { Company=editCompany, IsAddressUndo=undoAddress };
                epoch=companyBasis.Epoch;
            }
            else if (undoAddress ? SignerUndoCurrent(snapshot) : signerChanges.Length!=0)
            {
                if (!SaveButton.IsEnabled || snapshot.ScopedCursor is not {IsPartial:false} floor ||
                    snapshot.OwnedAddressBasis is not {} legalGuard || snapshot.OwnedSigner is not {} native ||
                    floor.ProtocolEpoch!=native.Epoch || !ReferenceEquals(floor,_lastPublishedCardCursor) ||
                    undoAddress && HasUnsavedOwnedSubject(snapshot)) return;
                if (signerChanges.Length>1 || LegalSubjectBox.Text!=snapshot.SelectedLegal!.Subject || LegalCustomerAddressBox.Text!=legalGuard.Subject)
                    throw new InvalidOperationException("Сохраните одно поле за раз: верните остальные изменённые значения.");
                if (!undoAddress && (signerChanges[0].Box.IsReadOnly || !CanEditCardSigner(snapshot,signerChanges[0].Field))) return;
                var edit=undoAddress ? _signerUndo!.Value.Command.CreateInverse(_legalCreateSession,_signerUndo.Value.Result,Guid.NewGuid()) :
                    SqlKsCustomerSignerCommand.CreateCardSigner(nonce,native,legalGuard,signerChanges[0].Field,signerChanges[0].Box.Text,Guid.NewGuid(),_legalCreateSession);
                adapter=edit;
                attempt=new(null,null,floor){Signer=edit,IsAddressUndo=undoAddress};
                epoch=native.Epoch;
            }
            else
            {
                var address=CanEditOwnedAddress(snapshot) && !LegalCustomerAddressBox.IsReadOnly &&
                    snapshot.OwnedAddressBasis!.Subject!=LegalCustomerAddressBox.Text;
                var editSubject=CanEditOwnedSubject(snapshot) && !LegalSubjectBox.IsReadOnly &&
                    snapshot.OwnedSubjectBasis!.Subject!=LegalSubjectBox.Text;
                if(address && editSubject) throw new InvalidOperationException("Сохраните одно поле за раз: верните прежнее значение предмета или адреса.");
                var subject=address || undoAddress ? snapshot.OwnedAddressBasis : snapshot.OwnedSubjectBasis;
                if (!SaveButton.IsEnabled || subject is null || !undoAddress && !address && !editSubject ||
                    undoAddress && (!AddressUndoCurrent(snapshot) || HasUnsavedOwnedSubject(snapshot)) ||
                    snapshot.SelectedLegal?.Id!=subject.AgreementId || subject.ObjectId!=_objectId ||
                    snapshot.ScopedCursor is not { IsPartial:false } subjectFloor || subjectFloor.ProtocolEpoch!=subject.Epoch) return;
                var subjectEdit=undoAddress ? _addressUndo!.Value.Command.UndoAddress(_legalCreateSession,_addressUndo.Value.Result,subject) :
                    new SqlOwnedAgreementSubjectCommand(nonce,subject,address?LegalCustomerAddressBox.Text:LegalSubjectBox.Text,Guid.NewGuid(),_legalCreateSession);
                adapter=subjectEdit;
                attempt=new(null,subjectEdit,subjectFloor) { IsAddressUndo=undoAddress };
                epoch=subject.Epoch;
            }
            var command=attempt;
            var prepared=SqlWriteExecutor.Prepare(command.Intent,adapter);
            void RestoreUnsubmittedDraft()
            {
                _ownedLegalCreatePending=null;
                if(!CardSnapshotCurrent(visit,snapshot)) return;
                _ownedLegalCreateDraft=creating;
                var editableDraft=creating && CanCreateOwnedLegal(snapshot);
                AgreementNumberBox.IsReadOnly=!editableDraft;
                AgreementDateBox.IsReadOnly=!editableDraft && !CanEditOwnedDate(snapshot);
                LegalSubjectBox.IsReadOnly=creating ? !editableDraft : !CanEditOwnedSubject(snapshot);
                LegalCustomerAddressBox.IsReadOnly=creating || !CanEditOwnedAddress(snapshot);
                if (!PaintSignerEditors(creating?null:snapshot,()=>CardSnapshotCurrent(visit,snapshot))) return;
                if(!CardSnapshotCurrent(visit,snapshot)) { _ownedLegalCreateDraft=false; return; }
                SaveButton.IsEnabled=creating ? CanCreateOwnedLegal(snapshot) : CanSaveCard(snapshot);
                if (creating && CardSnapshotCurrent(visit,snapshot) && !CanCreateOwnedLegal(snapshot))
                    FreezeUnsubmittedLegalDraft();
            }
            _ownedLegalCreateDraft=false;
            SaveButton.IsEnabled=false;
            UndoAddressButton.Visibility=Visibility.Collapsed;
            LegalCustomerAddressBox.IsReadOnly=true;
            if (!PaintSignerEditors(null,()=>CardSnapshotCurrent(visit,snapshot))) return;
            AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=true;
            if(!CardSnapshotCurrent(visit,snapshot) || !ReferenceEquals(basis,_ownedLegalCreateBasis)) return;
            bool SignerInputCurrent(SqlKsCustomerSignerCommand chosen)
            {
                if (!CanEditCardSigner(snapshot,chosen.SelectedField) || !ReferenceEquals(attempt.SubjectFloor,_lastPublishedCardCursor)) return false;
                if (undoAddress) return SignerUndoCurrent(snapshot) && !HasUnsavedOwnedSubject(snapshot);
                return ChangedSignerEditors(snapshot) is [var edit] && edit.Field==chosen.SelectedField &&
                    edit.Box.Text==(string?)chosen.Intent.Changes.Single().Desired.Value &&
                    LegalSubjectBox.Text==snapshot.SelectedLegal!.Subject && LegalCustomerAddressBox.Text==snapshot.OwnedAddressBasis!.Subject;
            }
            bool DateInputCurrent(DateCommand chosen)
            {
                if(!CanEditOwnedDate(snapshot) || !ReferenceEquals(attempt.SubjectFloor,_ownedDateEditor?.Prepared.Cursor)) return false;
                if(undoAddress) return DateUndoCurrent(snapshot) && !HasUnsavedOwnedSubject(snapshot);
                if(!HasUnsavedOwnedDate(snapshot) || HasOtherOwnedCardChanges(snapshot)) return false;
                try{return chosen.Intent.Changes.Single().Desired.MatchesNative(SqlServerAgreements.Date(AgreementDateBox.Text));}
                catch(ArgumentException){return false;}
            }
            if(attempt.Date is { } dateAttempt && !DateInputCurrent(dateAttempt) ||
                attempt.Company is not null && (!CanEditCompany(snapshot) || !ReferenceEquals(attempt.SubjectFloor,_lastPublishedCardCursor) ||
                (undoAddress ? !CompanyUndoCurrent(snapshot) || HasUnsavedOwnedSubject(snapshot) :
                    ChangedSignerEditors(snapshot).Length != 0 || LegalSubjectBox.Text != snapshot.SelectedLegal!.Subject ||
                    LegalCustomerAddressBox.Text != snapshot.SelectedLegal.CustomerAddress ||
                    !Equals(LegalCompanySelector.SelectedValue,attempt.Company.Intent.Changes.Single(c=>c.Target.Field=="company_id").Desired.Value))) ||
                attempt.Command is not null && !CanCreateOwnedLegal(snapshot) ||
                attempt.Subject is { } subjectAttempt &&
                    !(subjectAttempt.IsAddress ? CanEditOwnedAddress(snapshot) : CanEditOwnedSubject(snapshot)) ||
                attempt.Signer is { } chosen && !SignerInputCurrent(chosen))
            {
                RestoreUnsubmittedDraft();
                StatusText.Text="Карточка изменилась. Обновите реквизиты до сохранения.";
                return;
            }
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_legalCreateSession,epoch,
                c=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connection,c))));
            pending=attempt;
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
            var unknown=ack.RequiresScopedReconciliation(_legalCreateSession,command.Intent);
            if(!unknown && !ack.Saved && ack.ScopedResult is null)
            {
                RestoreUnsubmittedDraft();
                throw new InvalidOperationException(ack.Error??"Создание не отправлено.");
            }
            await ResolveOwnedLegalCreationAsync(nonce,pending,visit,unknown ? null : ack.ScopedResult);
        }
        catch(Exception ex)
        {
            if(CardVisitCurrent(visit)) StatusText.Text=OwnedLegalCreateUnresolved?
                "Исход записи неизвестен. Нажмите кнопку сверки; повторной записи не будет.":
                _ownedLegalCreateResult is not null?
                    "Запись подтверждена, но карточка не перечитана: "+ex.Message : ex.Message;
        }
        finally
        {
            _saving=false;
            if(CardVisitCurrent(visit))
                NewLegalButton.IsEnabled=!_ownedLegalCreateDraft && _snapshot is { } createCard && CanCreateOwnedLegal(createCard);
            // Recovery controls reflect retained state, not the superseded visit.
            if(CardVisitCurrent(_cardVisit))
            {
                PaintOwnedDateEditor();
                PaintAddressUndo();
                RecoverLegalCreateButton.Visibility=_ownedLegalCreatePending is null?Visibility.Collapsed:Visibility.Visible;
                RecoverLegalCreateButton.IsEnabled=_ownedLegalCreatePending is not null;
                RecoverLegalCreateButton.Content=_ownedLegalCreatePending?.IsField==true
                    ? "Сверить сохранение…" : "Сверить создание…";
            }
        }
    }

    private async Task ResolveOwnedLegalCreationAsync(string nonce,PendingLegalCreation pending,long visit,
        SqlWriteExecutionResult? result=null)
    {
        var command=pending;
        if(!ReferenceEquals(_ownedLegalCreatePending,pending)) return;
        result??=_ownedLegalCreateResult;
        var queriedJournal=!SqlWriteReceipt.IsConfirmed(_legalCreateSession,command.Intent,result) &&
            !SqlWriteReceipt.IsConfirmedNonApplication(_legalCreateSession,command.Intent,result,journalOnly:false);
        if(queriedJournal)
            result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connection,nonce,command.Intent));
        if(!ReferenceEquals(_ownedLegalCreatePending,pending)) return;
        // A failed journal query does not prove that the earlier creation failed.
        if(SqlWriteReceipt.IsConfirmedNonApplication(_legalCreateSession,command.Intent,result,journalOnly:queriedJournal))
        {
            _ownedLegalCreatePending=null;
            _ownedLegalCreateBasis=null;
            _ownedLegalCreateResult=null;
            if(!CardVisitCurrent(visit)) return;
            _dateUndo=null;
            if((pending.Subject is { IsAddress:true } || pending.Signer is not null || pending.Company is not null || pending.Date is not null) && pending.SubjectFloor is { } deniedFloor)
            {
                _addressUndo=null; _signerUndo=null; _companyUndo=null;
                var id=pending.Intent.Changes.Select(c=>c.Target.Id).Distinct().Single();
                var loaded=await LoadCard(id,readScopedCard:()=>SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(
                    _connection,nonce,_objectId,id,displayed:deniedFloor));
                if(CardVisitCurrent(visit)) StatusText.Text=loaded ? "Изменение не сохранено. Показаны данные из базы." :
                    "Изменение не сохранено; карточку нужно перечитать.";
                return;
            }
            if(pending.Subject is not null)
            {
                StatusText.Text="Предмет не сохранён. Введённый текст оставлен на экране. Откройте карточку заново.";
                return;
            }
            await LoadCard(null);
            if(CardVisitCurrent(visit)) StatusText.Text="Создание не записано. Проверьте карточку перед новой попыткой.";
            return;
        }
        if(result is null) throw new InvalidOperationException("Нужна точная квитанция создания.");
        _=SqlWriteReceipt.RequireConfirmed(_legalCreateSession,command.Intent,result);
        _ownedLegalCreateResult=result; // retain confirmed result even if the visit has changed
        if(!CardVisitCurrent(visit)) return;
        if(pending.IsField)
        {
            var legalId=command.Intent.Changes.Select(c=>c.Target.Id).Distinct().Single();
            // Reuse the complete cursor of the actual editor, not the older modal launch.
            // Never publish the submitted string over a later peer edit.
            var floor=pending.SubjectFloor ??
                throw new SqlWriteDependencyException("Нет исходного снимка подтверждённого предмета договора.");
            // A confirmed receipt remains final even if the card since vanished.
            // A durable DATE ACK needs one canonical owner navigation refresh
            // even if the subsequent card readback fails. No submitted value
            // is published and no acknowledged write is ever replayed.
            if(pending.Date is { } dateChange)
                _dateNavigation=new(_objectId,dateChange.MainId,dateChange.DopId,floor);
            _ownedLegalCreatePending=null;
            _ownedLegalCreateResult=null;
            if(await LoadCard(legalId, fresh =>
            {
                if(fresh.ScopedCursor?.IsCompletedContinuationOf(floor)!=true ||
                    fresh.SelectedLegal is not { } legal || legal.Id!=legalId || legal.ObjectId!=_objectId)
                    throw new SqlWriteDependencyException("Изменился владелец или снимок подтверждённой карточки.");
            }, readScopedCard:()=>SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(
                _connection,nonce,_objectId,legalId,displayed:floor)) && CardVisitCurrent(visit))
            {
                _signerUndo=null;
                _companyUndo=null;
                _dateUndo=null;
                if(pending.Date is { } date)
                {
                    _addressUndo=null;
                    await FinishOwnedDateHistoryAsync(nonce,date,result,pending.IsAddressUndo,pending.DateWasRedo,visit);
                }
                else if(pending.Company is { } company)
                {
                    _addressUndo=null;
                    if(!pending.IsAddressUndo && company.CanUndo(_legalCreateSession,result,_snapshot?.OwnedCompany))
                        _companyUndo=(company,result);
                    StatusText.Text=pending.IsAddressUndo ? "Отмена подтверждена. Показаны актуальные реквизиты." :
                        _companyUndo is not null ? "Подрядчик договора сохранён." : "Запись подтверждена. Показана текущая версия договора.";
                }
                else if(pending.Signer is { } signer)
                {
                    _addressUndo=null;
                    if(!pending.IsAddressUndo && signer.MatchesCardReadback(_legalCreateSession,result,_snapshot?.OwnedSigner,
                        _snapshot?.OwnedAddressBasis)) _signerUndo=(signer,result);
                    StatusText.Text=pending.IsAddressUndo ? "Отмена подтверждена. Показаны актуальные реквизиты." :
                        _signerUndo is not null ? $"Сохранено поле «{signer.FieldLabel}»." : "Запись подтверждена. Показана текущая версия карточки.";
                }
                else if(pending.Subject is { IsAddress:true })
                {
                    _addressUndo=!pending.IsAddressUndo && pending.Subject.CanUndoAddress(_legalCreateSession,result,_snapshot?.OwnedAddressBasis) ? (pending.Subject,result) : null;
                    StatusText.Text=pending.IsAddressUndo ? "Отмена подтверждена. Показан актуальный адрес." :
                        _addressUndo is not null ? "Адрес заказчика сохранён." : "Запись адреса подтверждена. Показана текущая версия карточки.";
                }
                else StatusText.Text="Предмет договора сохранён. Показаны актуальные реквизиты.";
            }
            else if(CardVisitCurrent(visit))
                StatusText.Text="Запись подтверждена, но карточка не перечитана. Откройте её заново.";
            return;
        }
        if(await LoadCard(null, fresh =>
        {
            if(!ReferenceEquals(_ownedLegalCreatePending,pending) ||
                fresh.ScopedCursor is not { IsPartial:false } cursor || cursor.ProtocolEpoch!=command.Intent.ProtocolEpoch ||
                fresh.SelectedLegal is not { } legal || legal.ObjectId!=_objectId)
                throw new SqlWriteDependencyException("Созданный юридический договор не принадлежит карточке.");
        }, readScopedCard:()=>command.ReadConfirmedCardAsync(_connection,_legalCreateSession,result,_scopedLaunchCursor)) &&
            CardVisitCurrent(visit) && ReferenceEquals(_ownedLegalCreatePending,pending))
        {
            _ownedLegalCreatePending=null;
            _ownedLegalCreateResult=null;
            StatusText.Text="Юридический договор создан и перечитан.";
        }
        else if(CardVisitCurrent(visit))
            StatusText.Text="Создание подтверждено, но карточка не перечитана. Повторите сверку.";
    }

}
