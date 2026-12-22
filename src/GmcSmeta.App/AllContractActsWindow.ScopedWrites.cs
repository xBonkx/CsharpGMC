using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private readonly string? _scopedNonce;
    private SqlKsGroupCommand.Original? _scopedBasis;
    private SqlWriteFeedCursor? _scopedCursor;
    private bool _scopedGroupEnabled;
    private readonly Guid _groupSession=Guid.NewGuid();
    private readonly OrderedWriteGate _groupOrder=new();
    private SqlWritePreparedCommand? _pendingScopedGroup;
    private (SqlKsGroupCommand Command, SqlWriteExecutionResult Result, SqlWriteFeedCursor? Cursor)? _confirmedGroupReadback;
    private Window? _groupWriteOwner;
    private IDisposable? _groupAncestorCloseGuard;
    private bool HasUnsettledScopedGroup => _pendingScopedGroup is not null || _confirmedGroupReadback is not null;
    internal SqlWriteFeedCursor? ScopedOverviewCursor=>_scopedCursor;

    private bool HasGroupWriteSnapshot(SqlServerKsContractScope.Scope scope)=>
        _scopedNonce is null ? !string.IsNullOrWhiteSpace(scope.Revision) :
        _scopedGroupEnabled && _scopedBasis is { } basis && ReferenceEquals(scope,basis.Scope) &&
        _scopedCursor is { IsPartial:false } displayed && displayed.ProtocolEpoch==basis.Epoch && CoversOwnedLaunch(displayed) &&
        (_scopedOverviewFeedCursor is null || _scopedOverviewFeedCursor.IsCompletedContinuationOf(displayed)) &&
        _pendingScopedGroup is null && _confirmedGroupReadback is null;

    private static string? GroupDraftText(SqlKsGroupCommand command)
    {
        static string Detail(SqlKsGroupCommand.DraftRow r)
        {
            var title=$"КС-3 № {r.Key}";
            if(r.Date is not DateTime date) return title+": группы больше нет в новом составе";
            var prefix=title+" от "+date.ToString("dd.MM.yyyy")+": ";
            if(r.Deductions is { } d && r.Payable is decimal payable)
                return prefix+$"аванс {Money.Format(d.Advance)} ₽; гарантия {Money.Format(d.Warranty)} ₽; к оплате {Money.Format(payable)} ₽";
            if(r.SinceStart is decimal start && r.YearNet is decimal year)
                return prefix+$"с начала работ {Money.Format(start)} ₽; за {date.Year} год {Money.Format(year)} ₽ (без НДС)";
            return prefix+"КС-2 № "+string.Join(", ",r.ActNumbers!);
        }
        var rows=command.PreparedDraft();
        return rows.Count==0 ? null : "Черновик · "+string.Join(Environment.NewLine,rows.Select(Detail));
    }

    private Action? ShowGroupDraft(SqlServerKsContractScope.Scope scope,Window owner,string text)
    {
        bool Current()=>_mutating && !_closed && IsVisible && ReferenceEquals(Window.GetWindow(this),owner) &&
            ReferenceEquals(scope,_scope);
        if(!Current()) return null;
        var panel=new ScrollViewer {MaxHeight=104,Focusable=false,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            Content=new TextBlock {Text=text,TextWrapping=TextWrapping.Wrap,IsHitTestVisible=false,Focusable=false}};
        void Clear()
        {
            StateChanged-=Check;
            IsVisibleChanged-=VisibilityChanged;
            Unloaded-=UnloadedDraft;
            TreeActionsPanel.Children.Remove(panel);
        }
        void Check(object? sender,EventArgs e) { if(!Current()) Clear(); }
        void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)=>Check(sender,EventArgs.Empty);
        void UnloadedDraft(object sender,RoutedEventArgs e)=>Clear();
        TreeActionsPanel.Children.Add(panel);
        StateChanged+=Check;
        IsVisibleChanged+=VisibilityChanged;
        Unloaded+=UnloadedDraft;
        return Clear;
    }

    // Existing tree mutation gate serializes dialogs and readback. Dispatch
    // through the common scoped FIFO; no new SQL worker or automatic replay.
    private async Task RunGroupWriteAsync(SqlServerKsContractScope.Scope scope,
        Func<SqlServerDatabase.SaveResult> legacy,Func<SqlKsGroupCommand.Original,SqlKsGroupCommand> build,
        Action<SqlKsGroupCommand>? present=null)
    {
        if(_scopedNonce is not { } nonce)
        {
            if(_closed || !IsLoaded || !CanRead || !_mutating ||
                !ReferenceEquals(scope,_scope) || !HasGroupWriteSnapshot(scope))
                throw new InvalidOperationException("Снимок КС-3 изменился.");
            var result=await Task.Run(legacy);
            if(!result.Saved) throw new InvalidOperationException(result.Error);
            return;
        }
        if(_closed || !IsLoaded || !_mutating || !ReferenceEquals(scope,_scope) || !HasGroupWriteSnapshot(scope) ||
            _scopedBasis is not { } basis || _scopedCursor is not { } displayed ||
            Window.GetWindow(this) is not { } owner)
            throw new InvalidOperationException("Снимок или окно КС-3 изменились.");
        var observed=_scopedOverviewFeedCursor;
        _groupWriteOwner=owner;
        _groupAncestorCloseGuard=ReferenceWindowOperation.ProtectAncestorClose(owner,ProtectGroupWrite,includeWindow:true);
        Action? dismissDraft=null;
        try
        {
            var (command,prepared,draft)=await Task.Run(()=>
            {
                var built=build(basis);
                var write=SqlWriteExecutor.Prepare(built.Intent,built);
                string? draftText=null;
                try { draftText=GroupDraftText(built); }
                catch(Exception) { /* Display failure must not change validation or the write. */ }
                return (built,write,draftText);
            });
            // Preparation can yield to navigation. Never dispatch against a detached
            // tree or a different window, basis or journal generation.
            if(_closed || !IsLoaded || !CanRead || !_mutating || !ReferenceEquals(Window.GetWindow(this),owner) ||
                !ReferenceEquals(scope,_scope) || !ReferenceEquals(basis,_scopedBasis) ||
                !ReferenceEquals(displayed,_scopedCursor) || !ReferenceEquals(observed,_scopedOverviewFeedCursor) ||
                !HasGroupWriteSnapshot(scope) || prepared.Intent.ClientSessionId!=_groupSession ||
                prepared.Intent.ProtocolEpoch!=displayed.ProtocolEpoch)
                throw new InvalidOperationException("Снимок или окно КС-3 изменились.");
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_groupSession,basis.Epoch,
                c=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString,c))));
            SqlWriteExecutionResult? result=null;
            string? failure=null;
            OrderedWriteGate.Ticket? reservation=null;
            _pendingScopedGroup=prepared;
            try
            {
                reservation=_groupOrder.Reserve();
                var receipt=queue.EnqueueScoped(prepared,reservation);
                if(reservation.HasQueueAdmission && (!receipt.IsCompleted ||
                    receipt.IsCompletedSuccessfully && receipt.Result.Saved))
                    try
                    {
                        if(draft is not null) dismissDraft=ShowGroupDraft(scope,owner,draft);
                        present?.Invoke(command);
                    }
                    catch(Exception) { /* Optional display cannot lose an admitted receipt. */ }
                var ack=await receipt;
                result=ack.ScopedResult;
                failure=ack.Error;
                if(ack.RequiresScopedReconciliation(_groupSession,command.Intent)) result=null;
                else if(!ack.Saved && result is null)
                {
                    // The fresh FIFO explicitly refused dispatch: no possible COMMIT.
                    // Do not open a second SQL transaction merely to fence unsent input.
                    _pendingScopedGroup=null;
                    throw new InvalidOperationException(failure ?? "Операция КС-3 не отправлена.");
                }
            }
            catch
            {
                // A failed reserve/pre-admission cannot be an unknown COMMIT.
                // Release only an unused ticket; a transferred one belongs to
                // the common queue until it drains.
                reservation?.DiscardIfUnused();
                if(reservation is null || !reservation.HasQueueAdmission)
                    _pendingScopedGroup=null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            var queriedJournal=!SqlWriteReceipt.IsConfirmed(_groupSession,command.Intent,result) &&
                !SqlWriteReceipt.IsConfirmedNonApplication(_groupSession,command.Intent,result,journalOnly:false);
            if(queriedJournal)
                result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString,nonce,command.Intent));
            if(SqlWriteReceipt.IsConfirmed(_groupSession,command.Intent,result))
            {
                RememberConfirmedGroup(command,result);
                return;
            }
            // A rejected journal query does not prove that the earlier COMMIT failed.
            // Retain the pending owner/Closing guard until exact terminal evidence.
            if(SqlWriteReceipt.IsConfirmedNonApplication(_groupSession,command.Intent,result,journalOnly:queriedJournal))
                _pendingScopedGroup=null;
            throw new InvalidOperationException(failure ?? "Операция КС-3 не подтверждена.");
        }
        finally
        {
            if(_confirmedGroupReadback is null) dismissDraft?.Invoke(); // refused or uncertain: no speculative values
            ReleaseGroupWriteOwner();
        }
    }

    // Capture only an ACK from this exact displayed writer before leaving the dispatcher.
    private Func<SqlWriteFeedCursor?,CancellationToken,Task<OverviewLoad>>? OwnGroupReadback(SqlWriteFeedCursor? displayed)
    {
        if(!_mutating || _scopedNonce is not { } nonce || _confirmedGroupReadback is not { } own ||
            own.Cursor is not {IsPartial:false} before || !ReferenceEquals(before,displayed) ||
            _scopedBasis is not { } basis || !ReferenceEquals(basis.Scope,_scope) ||
            _scopedOverviewFeedKinds is not { } kinds || !own.Command.OwnsTerminal(basis,_groupSession,own.Result)) return null;
        return async (floor,token)=>
        {
            var read=await own.Command.ReadOwnOverviewAsync(_connectionString,nonce,_contractId,_groupSession,own.Result,
                basis,before,kinds,floor,token).ConfigureAwait(false);
            var groups=KsWorkspaceProjection.Build(read.Basis.Scope.Acts);
            var views=TreeRows.Prepare(groups,token);
            token.ThrowIfCancellationRequested();
            return new(read.Basis.Scope,groups,views,read.Basis,read.Cursor,read.Kinds.Contains(SqlKsGroupCommand.FixtureKind),read.Kinds);
        };
    }

    private void RememberConfirmedGroup(SqlKsGroupCommand command, SqlWriteExecutionResult result)
    {
        // Retain the acknowledged intent independently of the pending COMMIT.
        // Refresh retries only the read; never reconcile or execute it again.
        _confirmedGroupReadback=(command,result,_scopedCursor);
        _pendingScopedGroup=null;
    }

    private string? CompleteConfirmedGroupReadback(SqlKsGroupCommand.Original? basis, SqlWriteFeedCursor? cursor)
    {
        if(_confirmedGroupReadback is not { } pending) return null;
        var matches=basis is not null && cursor?.IsCompletedContinuationOf(pending.Cursor)==true &&
            pending.Command.MatchesReadback(_groupSession,pending.Result,basis);
        _confirmedGroupReadback=null;
        ReleaseGroupWriteOwner();
        if(matches) return "Запись КС-3 подтверждена; данные обновлены.";
        // Publish the current authoritative tree, but never navigate to the
        // assumed result of an older write if a peer or a restore superseded it.
        _mutationResult=null;
        return "Запись КС-3 подтверждена, но текущие данные отличаются. Не повторяйте операцию.";
    }

    private void ProtectGroupWrite(object? sender,CancelEventArgs e)
    {
        if(!IsMutating) return;
        e.Cancel=true;
        OverviewStatus.Text=_confirmedGroupReadback is not null
            ? "SQL подтвердил КС-3. Сначала завершите сверку списка, не повторяйте операцию."
            : "Сначала подтвердите операцию КС-3.";
    }

    private void ReleaseGroupWriteOwner()
    {
        if(HasUnsettledScopedGroup) return;
        _groupAncestorCloseGuard?.Dispose();
        _groupAncestorCloseGuard=null;
        _groupWriteOwner=null;
    }

    private async Task RecoverScopedGroupAsync()
    {
        if(_pendingScopedGroup is not { } pending || _scopedNonce is not { } nonce || _mutating || _loading) return;
        _mutating=_loading=true;
        UpdateSelectedButtons();
        string? status=null;
        var previousBasis=_scopedBasis;
        try
        {
            var result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString,nonce,pending.Intent));
            // A closed window or a replaced pending operation must not consume
            // this recovery result.
            if(_closed || !ReferenceEquals(_pendingScopedGroup,pending)) return;
            if(SqlWriteReceipt.IsConfirmed(_groupSession,pending.Intent,result))
            {
                RememberConfirmedGroup((SqlKsGroupCommand)pending.Adapter,result);
            }
            else if(SqlWriteReceipt.IsConfirmedNonApplication(_groupSession,pending.Intent,result,journalOnly:true))
            {
                _pendingScopedGroup=null;
                status="Операция не была записана. Обновлён список КС.";
            }
        }
        catch(Exception ex) { status="Не удалось сверить журнал: "+ex.Message; }
        finally
        {
            ReleaseGroupWriteOwner();
            await FinishGroupMutationAsync();
            // A confirmed journal outcome is not proof of a successful UI readback.
            // Preserve the load error rather than advertising a refreshed list.
            if(!_closed && status is not null && (_pendingScopedGroup is not null ||
                _scopedBasis is not null && !ReferenceEquals(previousBasis,_scopedBasis)))
                OverviewStatus.Text=status;
        }
    }
}
