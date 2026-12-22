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
        IReadOnlyList<KsWorkspaceProjection.Ks3Group>? Groups, TreeRows? Views,
        SqlKsGroupCommand.Original? Basis, SqlWriteFeedCursor? Cursor, bool Editable,
        IReadOnlySet<string>? EnabledKinds);

    private sealed record OpeningTree(SqlServerKsContractScope.Scope Scope, SqlWriteFeedCursor Cursor, object[] Rows);
    private long _openingTreeVisit;
    private void ClearOpeningTree()
    {
        ++_openingTreeVisit;
        OpeningTreeRows.Visibility = Visibility.Collapsed;
        OpeningTreeRows.ItemsSource = null;
    }

    internal sealed record TreeRows(Ks3GroupVm[] Groups, Dictionary<long,Ks2RowVm> ById)
    {
        internal static TreeRows Prepare(IReadOnlyList<KsWorkspaceProjection.Ks3Group> groups, CancellationToken token,
            int budget = 0, Action<object[]>? show = null)
        {
            // Insert into ById in displayed group/order, not in raw SQL order:
            // multi-selection operations enumerate this dictionary in tree order.
            var views = new Ks3GroupVm[groups.Count];
            var byId = new Dictionary<long,Ks2RowVm>();
            List<object>? prefix = budget > 0 && show is not null ? new() : null;
            void Append(object row)
            {
                prefix!.Add(row);
                if (prefix.Count < budget) return;
                show!(prefix.ToArray());
                prefix = null;
            }
            for (var i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                token.ThrowIfCancellationRequested();
                if (prefix is not null) Append(new Ks3GroupVm(group, [])); // header only; its amount/count are complete
                var rows = new Ks2RowVm[group.Acts.Count];
                for (var j = 0; j < rows.Length; j++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = rows[j] = new(group.Acts[j]);
                    byId.Add(row.Id, row);
                    if (prefix is not null) Append(row);
                }
                views[i] = new(group, rows);
            }
            if (prefix is { Count: > 0 }) show!(prefix.ToArray());
            return new(views, byId);
        }
    }

    // The embedded KS workspace owns the admitted launch floor; a standalone
    // overview has no external floor. Do not copy it into a second owner.
    internal Func<SqlWriteFeedCursor?>? OwnedLaunchCursor { get; set; }
    private bool CoversOwnedLaunch(SqlWriteFeedCursor? cursor) =>
        OwnedLaunchCursor is null || OwnedLaunchCursor() is { IsPartial:false } launch &&
            cursor?.IsCompletedContinuationOf(launch)==true;

    private static SqlWriteFeedCursor? RequiredOverviewCursor(SqlWriteFeedCursor? displayed,
        SqlWriteFeedCursor? observed, SqlWriteFeedCursor? launch)
    {
        var floor=observed??displayed;
        if(launch is null) return floor;
        if(launch.IsPartial) throw new SqlWriteDependencyException("Требуется полный исходный курсор КС.");
        if(floor is null || launch.IsCompletedContinuationOf(floor)) return launch;
        if(floor.IsCompletedContinuationOf(launch)) return floor;
        throw new SqlWriteDependencyException("Изменилось поколение рабочего пространства КС.");
    }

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
        _resumeIdleTreeSelection = null;
        _scopedOverviewPollTimer?.Stop();
        _scopedOverviewPollCancellation?.Cancel();
        if (_scopedOverviewMenu is { } menu)
        {
            _scopedOverviewMenu = null;
            menu.IsOpen = false;
        }
    }

    private bool CanPollScopedOverview(bool publishing = false) =>
        !_updatingSelection && CanUseScopedIdleOverview(publishing);

    // Deferred selection owns _updatingSelection while already inside its own layout loop.
    private bool CanUseScopedIdleOverview(bool publishing = false) =>
        _scopedNonce is not null && !_closed && IsLoaded && CanRead && IsEnabled &&
        Window.GetWindow(this) is { IsActive: true } && (publishing || !_loading) && !IsMutating &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
        CanNavigate?.Invoke() != false &&
        _scopedOverviewMenu is null && !_treeDragInProgress &&
        Mouse.LeftButton == MouseButtonState.Released;

    private async Task<OverviewLoad> ReadScopedOverviewAsync(string nonce,CancellationToken token,
        SqlKsGroupCommand.Original? previous=null,SqlWriteFeedCursor? observed=null,
        IReadOnlySet<string>? kinds=null,SqlWriteFeedCursor? requiredCursor=null,SqlWriteFeedCursor? retainedDisplayed=null,
        int budget=0, TaskCompletionSource<OpeningTree>? opening=null)
    {
        var scopeReady = opening is null ? null :
            new TaskCompletionSource<(SqlServerKsContractScope.Scope Scope, SqlWriteFeedCursor Cursor)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var capture=SqlKsGroupCommand.CaptureOverviewOwnedSchema32Async(
            _connectionString,nonce,_contractId,token,previous,observed,kinds,requiredCursor,retainedDisplayed,
            scopeReady is null ? null : (scope,cursor)=>scopeReady.TrySetResult((scope,cursor)));

        async Task<(IReadOnlyList<KsWorkspaceProjection.Ks3Group>? Groups, TreeRows? Views)> ProjectAsync()
        {
            if (scopeReady is not null) await Task.WhenAny(capture,scopeReady.Task).ConfigureAwait(false);
            SqlServerKsContractScope.Scope scope;
            Action<object[]>? publish=null;
            if (scopeReady?.Task.IsCompletedSuccessfully == true && !capture.IsFaulted && !capture.IsCanceled)
            {
                var ready=await scopeReady.Task.ConfigureAwait(false);
                scope=ready.Scope;
                publish=rows=>
                {
                    if (!capture.IsFaulted && !capture.IsCanceled && !token.IsCancellationRequested)
                        opening!.TrySetResult(new(scope,ready.Cursor,rows));
                };
            }
            else
            {
                var full=await capture.ConfigureAwait(false);
                if (full.ReusePublished) return (null,null);
                scope=full.Basis.Scope;
            }
            var groups=KsWorkspaceProjection.Build(scope.Acts);
            var views=TreeRows.Prepare(groups,token,budget,publish);
            return (groups,views);
        }

        var projection=ProjectAsync();
        await Task.WhenAll(capture,projection).ConfigureAwait(false);
        var owned=await capture.ConfigureAwait(false);
        var (groups,views)=await projection.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(owned.Basis.Scope,groups,views,owned.Basis,owned.Cursor,owned.Editable,owned.EnabledKinds);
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
        var launch=OwnedLaunchCursor?.Invoke();
        bool Current()=>!token.IsCancellationRequested && CanPollScopedOverview() &&
            version==_requestVersion && selection == _selectionVersion &&
            ReferenceEquals(scope,_scope) && ReferenceEquals(basis, _scopedBasis) &&
            ReferenceEquals(displayed,_scopedCursor) && ReferenceEquals(observed,_scopedOverviewFeedCursor) &&
            ReferenceEquals(launch,OwnedLaunchCursor?.Invoke());
        try
        {
            var required=RequiredOverviewCursor(displayed,observed,launch);
            // A newer workspace floor requires a new displayed basis, even
            // when the tree's older probe window itself is unchanged.
            var reuse=launch is null || displayed?.IsCompletedContinuationOf(launch)==true;
            var loaded=await ReadScopedOverviewAsync(_scopedNonce!,token,reuse ? basis : null,
                reuse ? observed??displayed : null,reuse ? _scopedOverviewFeedKinds : null,requiredCursor:required,
                retainedDisplayed:displayed);
            if (!Current()) return;
            if (loaded.Groups is null)
            {
                // Do not suspend a visible KS-3 report or rebuild the tree
                // for a proven empty/irrelevant window.
                if (loaded.Cursor is not { IsPartial: false } cursor ||
                    !cursor.IsCompletedContinuationOf(observed ?? displayed) ||
                    !ReferenceEquals(loaded.Basis, basis) || loaded.Editable != _scopedGroupEnabled)
                    throw new InvalidDataException("Неподтверждённое продолжение журнала КС-3.");
                _scopedOverviewFeedCursor=cursor;
                ResumeIdleTreeSelection();
                return;
            }
            await RefreshActsAsync(allowRevisionHit:false,prefetched: loaded,idleToken:token);
        }
        catch(Exception ex)
        {
            if (!Current()) return;
            _resumeIdleTreeSelection = null;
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
