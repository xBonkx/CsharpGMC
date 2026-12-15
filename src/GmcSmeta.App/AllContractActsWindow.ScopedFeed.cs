using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private sealed record OverviewLoad(SqlServerKsContractScope.Scope Scope,
        IReadOnlyList<KsWorkspaceProjection.Ks3Group>? Groups, Dictionary<long,Ks2RowVm>? Views,
        SqlKsGroupCommand.Original? Basis, SqlWriteFeedCursor? Cursor, bool Editable,
        IReadOnlySet<string>? EnabledKinds);

    private SqlWriteFeedCursor? _scopedOverviewFeedCursor;
    private IReadOnlySet<string>? _scopedOverviewFeedKinds;
    private DispatcherTimer? _scopedOverviewPollTimer;
    private CancellationTokenSource? _scopedOverviewPollCancellation;
    private ContextMenu? _scopedOverviewMenu;
    private bool _treeDragInProgress;

    private void OpenOverviewMenu(ContextMenu menu)
    {
        if (_scopedNonce is not null)
        {
            _scopedOverviewMenu = menu;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(_scopedOverviewMenu, menu)) _scopedOverviewMenu = null;
            };
            // Cancel an already running idle observation, not a mandatory readback.
            _scopedOverviewPollCancellation?.Cancel();
        }
        menu.IsOpen = true;
    }

    private void StartScopedOverviewPolling()
    {
        if (_scopedNonce is null || _closed || !IsLoaded || !CanRead) return;
        if (_scopedOverviewPollTimer is null)
        {
            _scopedOverviewPollTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(10)
            };
            _scopedOverviewPollTimer.Tick += async (_, _) => await PollScopedOverviewAsync();
        }
        _scopedOverviewPollTimer.Start();
    }

    private void StopScopedOverviewPolling()
    {
        _scopedOverviewPollTimer?.Stop();
        _scopedOverviewPollCancellation?.Cancel();
        if (_scopedOverviewMenu is { } menu)
        {
            _scopedOverviewMenu = null;
            menu.IsOpen = false;
        }
    }

    private bool CanPollScopedOverview() =>
        _scopedNonce is not null && !_closed && IsLoaded && CanRead && IsEnabled &&
        Window.GetWindow(this) is { IsActive: true } && !_loading && !IsMutating &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
        !_updatingSelection && CanNavigate?.Invoke() != false &&
        _scopedOverviewMenu is null && !_treeDragInProgress &&
        Mouse.LeftButton == MouseButtonState.Released;

    private async Task<OverviewLoad> ReadScopedOverviewAsync(string nonce,CancellationToken token,
        SqlKsGroupCommand.Original? previous=null,SqlWriteFeedCursor? observed=null,
        IReadOnlySet<string>? kinds=null,SqlWriteFeedCursor? requiredCursor=null)
    {
        var owned=await SqlKsGroupCommand.CaptureOverviewOwnedSchema32Async(
            _connectionString,nonce,_contractId,token,previous,observed,kinds,requiredCursor).ConfigureAwait(false);
        var scope=owned.Basis.Scope;
        if (owned.ReusePublished)
            return new(scope,null,null,owned.Basis,owned.Cursor,owned.Editable,owned.EnabledKinds);
        // Grouping and view-model construction are part of the read worker,
        // not part of acquiring the live tree/report publication gate.
        var groups=KsWorkspaceProjection.Build(scope.Acts);
        var views=scope.Acts.ToDictionary(a=>a.Id,a=>new Ks2RowVm(a));
        token.ThrowIfCancellationRequested();
        return new(scope,groups,views,owned.Basis,owned.Cursor,owned.Editable,owned.EnabledKinds);
    }

    private async Task PollScopedOverviewAsync()
    {
        if (_scopedOverviewPollCancellation is not null || !CanPollScopedOverview()) return;
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(_readLifetime.Token);
        _scopedOverviewPollCancellation=cancellation;
        var token=cancellation.Token;
        var version=_requestVersion;
        var selection=_selectionVersion;
        var scope=_scope;
        var basis=_scopedBasis;
        var displayed=_scopedCursor;
        var observed=_scopedOverviewFeedCursor;
        bool Current()=>!token.IsCancellationRequested && CanPollScopedOverview() &&
            version==_requestVersion && selection == _selectionVersion &&
            ReferenceEquals(scope,_scope) && ReferenceEquals(basis, _scopedBasis) &&
            ReferenceEquals(displayed,_scopedCursor) && ReferenceEquals(observed,_scopedOverviewFeedCursor);
        try
        {
            var loaded=await ReadScopedOverviewAsync(_scopedNonce!,token,basis,
                observed??displayed,_scopedOverviewFeedKinds,requiredCursor:observed??displayed);
            if (!Current()) return;
            if (loaded.Groups is null)
            {
                // Do not suspend a visible KS-3 report or rebuild the tree
                // for a proven empty/irrelevant window.
                if (loaded.Cursor is not { IsPartial: false } cursor ||
                    !cursor.IsCompletedContinuationOf(observed ?? displayed) ||
                    !ReferenceEquals(loaded.Basis, basis) || (loaded.Editable && !OwnedNavigationOnly) != _scopedGroupEnabled)
                    throw new InvalidDataException("Неподтверждённое продолжение журнала КС-3.");
                _scopedOverviewFeedCursor=cursor;
                return;
            }
            await RefreshActsAsync(allowRevisionHit:false,prefetched: loaded);
        }
        catch(Exception ex)
        {
            if (!Current()) return;
            _scopedBasis=null;
            _scopedCursor=null;
            _scopedGroupEnabled=false;
            // Revoke admission without forgetting the last accepted journal.
            _scopedOverviewFeedKinds=null;
            OverviewStatus.Text="Не удалось проверить изменения КС-3: "+ex.Message;
            CloseGroupReport(); // the retained report is no longer authorized by a current scope
            if (!_closed) UpdateSelectedButtons();
        }
        finally
        {
            if (ReferenceEquals(_scopedOverviewPollCancellation,cancellation))
                _scopedOverviewPollCancellation=null;
            if (!_closed && !_loading && !IsMutating && _refreshRequested && CanRead)
                ReplayRefreshRequest();
        }
    }
}
