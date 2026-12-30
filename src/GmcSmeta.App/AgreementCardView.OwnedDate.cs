using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using DateCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlAgreementDateCommand;
using DateBasis=GmcSmeta.Core.Db.SqlServerWorkspace.AgreementDateEditBasis;

namespace GmcSmeta.App;

public partial class AgreementCardView
{
    private sealed record DateEditor(SqlServerWorkspace.AgreementCardSnapshot Snapshot,DateBasis Prepared);
    private sealed record DateHistory(DateCommand Command,SqlWriteExecutionResult Result,bool Redo);
    internal sealed record OwnedDateNavigation(int ObjectId,int MainId,int DopId,SqlWriteFeedCursor Floor);
    private OwnedDateNavigation? _dateNavigation;
    private DateEditor? _ownedDateEditor;
    private DateHistory? _dateUndo;
    private CancellationTokenSource? _ownedDateRead;

    private void InstallOwnedDateEditor()
    {
        // The existing textbox remains read-only until this *one* field has
        // a reviewed action-specific basis. No extra editor or startup scans.
        AgreementDateBox.PreviewMouseLeftButtonDown+=async (_,_)=>await PrepareOwnedDateEditorAsync();
        AgreementDateBox.PreviewKeyDown+=async (_,e)=>
        {
            if(!DateUiAdmitted || !AgreementDateBox.IsReadOnly ||
                e.Key is not (System.Windows.Input.Key.F2 or System.Windows.Input.Key.Enter)) return;
            e.Handled=true;
            await PrepareOwnedDateEditorAsync();
        };
        AgreementDateBox.TextChanged+=AddressEditor_Changed;
    }

    private void CancelOwnedDateRead()
    {
        var read=_ownedDateRead;
        _ownedDateRead=null;
        read?.Cancel();
        _ownedDateEditor=null;
    }

    private static bool DateUiAdmitted =>
        SqlWriteProtocolAdmission.IsFixture32Kind(DateCommand.FixtureKind);

    private bool CanEditOwnedDate(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlAgreementPdfRegisterCommand? resolvedPdf=null) =>
        DateUiAdmitted && _ownedDateEditor is { } edit && ReferenceEquals(edit.Snapshot,snapshot) &&
        CardSnapshotCurrent(_cardVisit,snapshot) && CanEditOwnedField(snapshot,edit.Prepared.Basis.ObjectId,
            edit.Prepared.Basis.AgreementId,resolvedPdf) && LegalSelectionCurrent(snapshot) &&
        ReferenceEquals(snapshot.ScopedCursor,_lastPublishedCardCursor) &&
        edit.Prepared.Cursor.IsCompletedContinuationOf(snapshot.ScopedCursor) &&
        edit.Prepared.Cursor.IsCompletedContinuationOf(_scopedShellFloor?.Invoke());

    private bool HasUnsavedOwnedDate(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        _scopedNonce is not null && _ownedDateEditor is { } edit && ReferenceEquals(edit.Snapshot,snapshot) &&
        snapshot.SelectedLegal is { } legal && !StringComparer.Ordinal.Equals(AgreementDateBox.Text,legal.Date);

    private bool DateUndoCurrent(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        _dateUndo is { } step && CanEditOwnedDate(snapshot) &&
        step.Command.CanUndo(_legalCreateSession,step.Result,_ownedDateEditor?.Prepared.Basis);

    private void PaintOwnedDateEditor()
    {
        if(_scopedNonce is null || _ownedLegalCreateDraft) return; // existing first-card draft
        AgreementDateBox.IsReadOnly=_saving || _loadingCard || _snapshot is not { } snapshot || !CanEditOwnedDate(snapshot);
        AgreementDateBox.ToolTip=DateUiAdmitted && AgreementDateBox.IsReadOnly && !_saving && !_loadingCard
            && _snapshot is {RequiresLegalSelection:false,SelectedLegal:not null}
            ? "Нажмите на поле даты или F2 для проверки возможности изменения." : null;
    }

    private async Task PrepareOwnedDateEditorAsync()
    {
        var visit=_cardVisit;
        if(!DateUiAdmitted || _scopedNonce is not { } nonce || _saving || _loadingCard || _ownedDateRead is not null ||
            _ownedLegalCreateDraft || _pendingPdf is not null || _ownedLegalCreatePending is not null ||
            _snapshot is not {RequiresLegalSelection:false,SelectedLegal:{ } legal,ScopedCursor:{IsPartial:false} shown} snapshot ||
            !CardSnapshotCurrent(visit,snapshot) || !LegalSelectionCurrent(snapshot) ||
            !ReferenceEquals(shown,_lastPublishedCardCursor) || snapshot.LegalCards.Count!=1 || snapshot.Documents.Count!=2 ||
            _scopedShellFloor?.Invoke() is not {IsPartial:false} floor) return;
        if(CanEditOwnedDate(snapshot)){PaintOwnedDateEditor();return;}
        if(HasUnsavedOwnedSubject(snapshot))
        {StatusText.Text="Сначала сохраните или отмените другие реквизиты.";return;}
        using var read=new CancellationTokenSource();
        _ownedDateRead=read;
        try
        {
            StatusText.Text="Проверяется возможность изменения даты…";
            var prepared=await SqlServerWorkspace.PrepareAgreementDateEditorAsync(
                _connection,nonce,_objectId,snapshot,floor,read.Token);
            // Do not rebind the card or overwrite anything typed while SQL ran.
            if(!ReferenceEquals(read,_ownedDateRead) || read.IsCancellationRequested || !CardSnapshotCurrent(visit,snapshot) ||
                _saving || _loadingCard || _ownedLegalCreatePending is not null || _pendingPdf is not null ||
                HasUnsavedOwnedSubject(snapshot) || !LegalSelectionCurrent(snapshot)) return;
            if(prepared is null || prepared.Basis.AgreementId!=legal.Id ||
                !prepared.Cursor.IsCompletedContinuationOf(_scopedShellFloor?.Invoke()))
            {StatusText.Text="Дата недоступна: не подтверждены состав или история договора.";return;}
            _ownedDateEditor=new(snapshot,prepared);
            if(!CanEditOwnedDate(snapshot)){_ownedDateEditor=null;return;}
            PaintOwnedDateEditor();
            if(CardSnapshotCurrent(visit,snapshot))
            {
                SaveButton.IsEnabled=CanSaveCard(snapshot);
                PaintAddressUndo();
                StatusText.Text="Введите дату договора и сохраните её отдельно от других реквизитов.";
            }
        }
        catch(OperationCanceledException) when(read.IsCancellationRequested) {}
        catch(Exception ex)
        {
            if(ReferenceEquals(read,_ownedDateRead)&&CardSnapshotCurrent(visit,snapshot)) StatusText.Text=ex.Message;
        }
        finally{if(ReferenceEquals(read,_ownedDateRead))_ownedDateRead=null;}
    }

    // Same acknowledged legal-card history, actual displayed row version and
    // current owner. If a peer superseded the terminal state, do not invent
    // an Undo/Redo step; the confirmed write itself remains final.
    private async Task FinishOwnedDateHistoryAsync(string nonce,DateCommand command,SqlWriteExecutionResult result,
        bool wasInverse,bool wasRedo,long visit)
    {
        _dateUndo=null;
        if(_snapshot is not {ScopedCursor:{IsPartial:false} floor,SelectedLegal:not null} snapshot ||
            !CardSnapshotCurrent(visit,snapshot)) return;
        if(_dateNavigation is { } navigation && floor.IsCompletedContinuationOf(navigation.Floor))
            _dateNavigation=navigation with { Floor=floor };
        try
        {
            var prepared=await SqlServerWorkspace.PrepareAgreementDateEditorAsync(
                _connection,nonce,_objectId,snapshot,floor);
            if(!CardSnapshotCurrent(visit,snapshot))return;
            if(prepared is not null && prepared.Cursor.IsCompletedContinuationOf(_scopedShellFloor?.Invoke()) &&
                prepared.Basis.AgreementId==snapshot.SelectedLegal.Id)
            {
                _ownedDateEditor=new(snapshot,prepared);
                if(CanEditOwnedDate(snapshot))
                {
                    SaveButton.IsEnabled=CanSaveCard(snapshot);
                    if(command.CanUndo(_legalCreateSession,result,prepared.Basis))
                        _dateUndo=new(command,result,wasInverse&&!wasRedo);
                }
            }
            if(CardSnapshotCurrent(visit,snapshot))
                StatusText.Text=_dateUndo is null
                    ?"Дата подтверждена. Показаны текущие реквизиты договора."
                    :wasInverse?(wasRedo?"Повтор даты подтверждён.":"Отмена даты подтверждена.")
                        :"Дата договора сохранена.";
        }
        catch(Exception ex)
        {
            if(CardSnapshotCurrent(visit,snapshot))
                StatusText.Text="Дата подтверждена. Собственная история не сверена: "+ex.Message;
        }
    }
}
