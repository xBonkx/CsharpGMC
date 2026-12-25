using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public sealed record Ks2RowVm(SqlServerActs.ActInfo Info) : System.ComponentModel.INotifyPropertyChanged
{
    public long Id => Info.Id;
    public string Title => "КС-2 № " + Info.Number;
    public string Source => Info.SourceName;
    public string TreeLabel => $"{Title} · {Source}";
    public string Caption => $"{TreeLabel} · {Details}";
    public string Date => Info.Date.ToString("dd.MM.yyyy");
    public string Period => $"{Info.PeriodFrom:dd.MM.yyyy} — {Info.PeriodTo:dd.MM.yyyy}";
    public int Count => Info.Lines;
    public string Amount => Money.Format(Info.Total);
    public string Status => Info.Signed ? "Подписан" : "Черновик";
    public string Details => $"{Date} · {Amount} ₽ · {Status}";
    public bool CanMark => !Info.Signed;
    private bool _marked;
    public bool Marked
    {
        get => _marked;
        set
        {
            if (_marked == value) return;
            _marked = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Marked)));
        }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public System.Windows.Media.Brush Fore => Info.Signed
        ? CellRenderBrushes.Signed : CellRenderBrushes.Text;
}

public sealed record Ks3GroupVm(KsWorkspaceProjection.Ks3Group Info, IReadOnlyList<Ks2RowVm> Acts)
{
    public string Title => Info.Title;
    public string Amount => Money.Format(Info.Total) + " ₽";
    public string Caption => $"{Title} · {Info.Count} КС-2 · {Amount}";
}

/// <summary>
/// «Все КС договора» (ks_view.b_contract_acts → contract_acts_requested): общий
/// список актов всех приложений и ДС одного договора, группы КС-3 (ks3_key),
/// суммы и статусы. Открытие акта — окно КС-2 этого документа.
/// </summary>
public partial class AllContractActsWindow : UserControl, IDisposable
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly string _connectionString;
    private readonly int _contractId;
    private readonly string _title;
    private long _selectedActId;
    private string _selectedGroupKey = "";
    private bool _groupSelected;
    private readonly HashSet<long> _markedIds = new();
    private readonly Dictionary<string, bool> _expansion = new(StringComparer.Ordinal);
    private int _selectionVersion;
    private bool _refreshRequested;
    private bool _forceRefreshRequested;
    private bool _mutating;
    private SqlServerKsContractScope.Scope? _scope;
    private IReadOnlyList<SqlServerActs.ActInfo> _acts = Array.Empty<SqlServerActs.ActInfo>();
    private IReadOnlyList<KsWorkspaceProjection.Ks3Group> _groups =
        Array.Empty<KsWorkspaceProjection.Ks3Group>();
    private TreeRows _treeRows = new([], new());
    private Dictionary<long, Ks2RowVm> _visibleRows = new();
    private IReadOnlyList<KsWorkspaceProjection.Ks3Group>? _visibleGroups;
    private int _requestVersion;
    private bool _initialized;
    private bool _updatingSelection;
    private bool _closed;
    private bool _loading;
    private readonly CancellationTokenSource _readLifetime = new();
    private CancellationTokenSource? _readCancellation;
    private SqlWriteFeedCursor? _readingLaunchCursor;
    internal event EventHandler<SqlServerActs.ActInfo>? ActRequested;
    internal event EventHandler<TreeActCommand>? ActCommandRequested;
    internal event EventHandler<KsGroupReportWindow>? ReportRequested;
    internal event EventHandler? ReportInvalidated;
    internal event EventHandler? ReportRefreshStarting;
    internal event EventHandler<bool>? OverviewReadCompleted;
    internal event EventHandler? StateChanged;
    internal event EventHandler? MutationCompleted;
    internal Func<bool>? CanReadOverview { get; set; }
    private bool CanRead => CanReadOverview?.Invoke() ?? IsVisible;
    internal Func<bool>? CanNavigate { get; set; }
    internal Func<bool>? CanMutate { get; set; }
    internal bool IsBusy => _loading || IsMutating;
    internal bool IsMutating => _mutating || HasUnsettledScopedGroup;
    private bool CanUseTree => !_closed && !_loading && !IsMutating && _confirmedGroupReadback is null &&
        _scope is not null && (_scopedNonce is null ||
            _scopedCursor is { IsPartial:false } && ReferenceEquals(_scope,_scopedBasis?.Scope) &&
            CoversOwnedLaunch(_scopedCursor)) &&
        CanNavigate?.Invoke() == true;

    public AllContractActsWindow(string connectionString, int contractId, string title)
        : this(connectionString,contractId,title,null) { }

    internal static AllContractActsWindow CreateOwnedSchema32(string cs,string nonce,int contractId,string title)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        return new(cs,contractId,title,nonce);
    }

    private AllContractActsWindow(string connectionString,int contractId,string title,string? scopedNonce)
    {
        _scopedNonce=scopedNonce;
        _connectionString = connectionString;
        _contractId = contractId;
        _title = title;
        InitializeComponent();
        _initialized = true;
        Loaded += (_, _) => RequestRefresh();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                QueueTreeSelection(restoreExpansion: true);
                // The workspace owns refresh on tab/mode return, even while the
                // tree is collapsed. Expanding it alone needs no new SQL read.
                if (CanReadOverview is null || _scope is null || _readCancellation?.IsCancellationRequested == true)
                    RequestRefresh();
            }
            else { ClearOpeningTree(); if (!CanRead) CancelOverviewRead(); }
        };

        Unloaded += (_, _) =>
        {
            ClearOpeningTree();
            StopScopedOverviewPolling();
            if (!_mutating) _readCancellation?.Cancel();
        };
    }

    public void Dispose()
    {
        if (_closed || _scopedNonce is not null && IsMutating) return;

        CloseGroupReport();
        _closed = true;
        ClearOpeningTree();
        StopScopedOverviewPolling();
        _requestVersion++;
        _readLifetime.Cancel();
        _readLifetime.Dispose();
    }


    internal void CancelOverviewRead()
    {
        ClearOpeningTree();
        StopScopedOverviewPolling();
        if (!_mutating) _readCancellation?.Cancel();
    }

    internal void RequestRefresh(string? revision = null, bool force = false)
    {

        if (!_initialized || _closed || !IsLoaded || !CanRead) return;
        StartScopedOverviewPolling();
        if (_loading && !ReferenceEquals(_readingLaunchCursor, OwnedLaunchCursor?.Invoke())) ClearOpeningTree();
        if (!force && _scopedNonce is not null && OwnedLaunchCursor is not null)
        {
            // Loaded, visibility and host refresh can all fire before the first
            // cursor is published. Only another floor (or explicit refresh) needs a replay.
            force = !_mutating && _loading && _readCancellation is { IsCancellationRequested:false } &&
                _readingLaunchCursor is { IsPartial:false } active
                ? !ReferenceEquals(active, OwnedLaunchCursor())
                : !CoversOwnedLaunch(_scopedCursor);
        }
        if(_pendingScopedGroup is not null && !_mutating && !_loading)
        {
            if(force) _=RecoverScopedGroupAsync();
            return;
        }

        if (!force && !string.IsNullOrEmpty(revision) && _scope?.Revision == revision) return;
        if (_scopedOverviewPollCancellation is not null && !_loading && !_mutating)
        {
            _refreshRequested = true;
            _forceRefreshRequested |= force;
            _scopedOverviewPollCancellation.Cancel();
            return;
        }
        if (_loading || _mutating)
        {
            // Loaded/visibility notifications can arrive in the same dispatch.
            // An active, uncancelled read already covers a plain refresh.
            if (force || !string.IsNullOrEmpty(revision) || _readCancellation?.IsCancellationRequested == true)
                _refreshRequested = true;
            _forceRefreshRequested |= force;
            return;
        }
        force |= _forceRefreshRequested || _confirmedGroupReadback is not null;
        _forceRefreshRequested = false;

        _refreshRequested = false;
        if (!force && _scopedNonce is not null && _scope is not null)
        {
            _ = PollScopedOverviewAsync();
            return;
        }
        _ = RefreshActsAsync(allowRevisionHit: !force);
    }

    internal Func<bool>? IsGroupHostReleased { private get; set; }
    private bool TryBeginGroupMutation(Func<bool>? cardCurrent = null)
    {
        if (!CanUseTree || _scope is not { } scope || !HasGroupWriteSnapshot(scope) ||
            CanMutate?.Invoke() != true || !CanUseTree || !ReferenceEquals(scope,_scope) || cardCurrent?.Invoke() == false) return false;
        _mutationResult = null;
        CloseGroupReport();
        if (_scopedNonce is not null && (!CanUseTree || IsGroupHostReleased?.Invoke() != true || !ReferenceEquals(scope,_scope) ||
            !HasGroupWriteSnapshot(scope))) return false;
        _mutating = _loading = true;
        UpdateSelectedButtons();
        return true;
    }

    private async Task FinishGroupMutationAsync()
    {
        _loading = false;
        _refreshRequested = false; // the mandatory readback supersedes earlier refresh requests
        _forceRefreshRequested = false;
        if(_pendingScopedGroup is not null)
        {
            _mutating=false;
            OverviewStatus.Text="SQL не подтвердил операцию КС-3. Нажмите «Сверить сохранение», без повтора записи.";
            UpdateSelectedButtons();
            return;
        }
        try { if (!_closed) await RefreshActsAsync(allowRevisionHit: false); }
        finally
        {
            _mutating = false;
            if (!_closed)
            {
                UpdateSelectedButtons();
                MutationCompleted?.Invoke(this, EventArgs.Empty);
                if (_refreshRequested) ReplayRefreshRequest();
            }
        }
    }

    private void ReplayRefreshRequest()
    {
        // If the host is hidden, retain the force flag until its next refresh.
        _refreshRequested = false;
        RequestRefresh(force: _forceRefreshRequested);
    }


    private async Task RefreshActsAsync(bool allowRevisionHit = true, OverviewLoad? prefetched = null,
        CancellationToken idleToken = default)
    {
        if (!_initialized || _closed || _loading) return;
        if (prefetched is null) _scopedOverviewPollCancellation?.Cancel();
        else if (idleToken.IsCancellationRequested || !CanPollScopedOverview() || prefetched.Groups is null) return;
        var version = ++_requestVersion;
        _resumeIdleTreeSelection = null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_readLifetime.Token);
        _readCancellation = cancellation;
        var token = cancellation.Token;
        _loading = true;
        var cachedScope = allowRevisionHit && !_mutating ? _scope : null;
        var displayedCursor = _scopedCursor;
        var observedCursor = _scopedOverviewFeedCursor;
        var launchCursor = OwnedLaunchCursor?.Invoke();
        _readingLaunchCursor = prefetched is null ? launchCursor : null;
        SqlWriteFeedCursor? acceptedCursor = null;
        bool? completed = null;
        CheckedTreeOpening? retainedOpening = null;
        var incompleteOwnedBind = false;
        // A prefetched idle result keeps the editor/focus/menu gate through synchronous UI callbacks.
        // Our own _loading flag is not an edit; explicit and mandatory reads keep their original gate.
        var ownGroupRead=prefetched is null ? OwnGroupReadback(displayedCursor) : null;
        bool CanPublishIdle() => !idleToken.IsCancellationRequested && CanPollScopedOverview(publishing: true);
        bool RequestCurrent() => !(token.IsCancellationRequested || _closed || version != _requestVersion) &&
            ReferenceEquals(_readCancellation, cancellation) &&
            ReferenceEquals(launchCursor, OwnedLaunchCursor?.Invoke()) &&
            (prefetched is null || CanPublishIdle());
        try
        {
            ReportRefreshStarting?.Invoke(this, EventArgs.Empty);
            if (!RequestCurrent()) return;
            UpdateSelectedButtons();
            if (!RequestCurrent()) return;
            OverviewStatus.Text = "Загружаю акты из SQL Server…";
            if (!RequestCurrent()) return;
            var requiredCursor = RequiredOverviewCursor(displayedCursor,observedCursor,launchCursor);
            var openingVisit = _openingTreeVisit;
            var selection = _selectionVersion;
            bool MayPreview() => prefetched is null && RequestCurrent() &&
                openingVisit == _openingTreeVisit && selection == _selectionVersion && IsLoaded && IsVisible && ActsTree.IsVisible &&
                CanRead && !IsMutating && _confirmedGroupReadback is null && !_updatingSelection &&
                _scope is null && _scopedBasis is null && _acts.Count == 0 && _groups.Count == 0 &&
                _selectedActId == 0 && !_groupSelected && _expansion.Count == 0 && _markedIds.Count == 0 &&
                ReferenceEquals(displayedCursor,_scopedCursor) && ReferenceEquals(observedCursor,_scopedOverviewFeedCursor);
            var opening = _scopedNonce is not null && MayPreview()
                ? new TaskCompletionSource<OpeningTree>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            var read = prefetched is not null ? Task.FromResult(prefetched) : Task.Run(async () =>
            {
                if(ownGroupRead is not null) return await ownGroupRead(requiredCursor,token).ConfigureAwait(false);
                if(_scopedNonce is { } nonce)
                    return await ReadScopedOverviewAsync(nonce,token,requiredCursor:requiredCursor,opening:opening).ConfigureAwait(false);
                if (cachedScope is not null && !string.IsNullOrWhiteSpace(cachedScope.Revision))
                {
                    using var conn = SqlServerDatabase.OpenAsync(_connectionString, token).GetAwaiter().GetResult();
                    var observed = await SqlWriteClientAdmission.ReadLegacyRevisionAsync(conn, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (KsReadRevisionPolicy.IsStable(cachedScope.Revision, observed))

                        return new OverviewLoad(cachedScope,null,null,null,null,false,null);
                }
                var snapshot = SqlServerKsContractScope.ReadOverview(_connectionString, _contractId, token);
                var grouped = KsWorkspaceProjection.Build(snapshot.Acts);
                var rows = TreeRows.Prepare(grouped, token);
                token.ThrowIfCancellationRequested();

                return new OverviewLoad(snapshot,grouped,rows,null,null,false,null);
            }, token);
            if (opening is not null)
            {
                await Task.WhenAny(opening.Task,read);
                if (opening.Task.IsCompletedSuccessfully && MayPreview())
                {
                    var view=await opening.Task;
                    if (view.Scope.SelectedDocumentId == _contractId && view.Cursor is { IsPartial:false } firstCursor &&
                        (requiredCursor is null || firstCursor.IsCompletedContinuationOf(requiredCursor)))
                    {
                        var paint = OfferOpeningTreeAsync(view, () => MayPreview() && !read.IsFaulted && !read.IsCanceled &&
                            (!read.IsCompletedSuccessfully || ReferenceEquals(read.Result.Scope, view.Scope) &&
                                ReferenceEquals(read.Result.Cursor, view.Cursor) && ReferenceEquals(read.Result.Views, view.Views)), token);
                        // A visual callback cannot abandon the native Snapshot worker.
                        await Task.WhenAll(read, paint);
                    }
                }
            }
            var loaded=await read;
            if (!RequestCurrent()) return;
            // The legacy read has already verified the full revision. Its exact
            // tree also uses the actual staged collection once the data are ready.
            if (_scopedNonce is null && MayPreview() && loaded.Views is { } legacyViews &&
                loaded.Scope.SelectedDocumentId == _contractId)
                await OfferOpeningTreeAsync(new(loaded.Scope, null, legacyViews), MayPreview, token);
            if (!RequestCurrent()) return;
            var (scope,groups,views,basis,cursor,editable,kinds) = loaded;
            if (_openingTree is { Complete: true } held && MountedOpeningTree &&
                ReferenceEquals(held.Image.Scope, scope) && ReferenceEquals(held.Image.Cursor, cursor) &&
                ReferenceEquals(held.Image.Views, views))
            {
                retainedOpening = held;
                views = held.Display;
            }
            else ClearOpeningTree();
            if (_scopedNonce is not null)
            {
                if (cursor is not { IsPartial:false } next ||
                    displayedCursor is not null && !next.IsCompletedContinuationOf(displayedCursor) ||
                    observedCursor is not null && !next.IsCompletedContinuationOf(observedCursor) ||
                    launchCursor is not null && !next.IsCompletedContinuationOf(launchCursor) ||
                    !ReferenceEquals(displayedCursor,_scopedCursor) ||
                    !ReferenceEquals(observedCursor,_scopedOverviewFeedCursor))
                    throw new SqlWriteDependencyException("Изменилось поколение журнала КС-3. Откройте рабочее пространство заново.");
                acceptedCursor = next;
            }
            if (ReferenceEquals(scope, cachedScope) && groups is null)
            {
                // The exact scoped snapshot and all existing view models remain valid.
                OverviewStatus.Text = _acts.Count == 0 ? "Актов по договору и ДС пока нет."
                    : $"{_acts.Count} КС-2 · {_groups.Count} КС-3 по договору и ДС";
                StartupTrace.Mark("ks_tree_revision_hit");
                if (!RequestCurrent()) return;
                completed = true;
                return;
            }
            if (_scopedNonce is not null)
            {
                // Rebinding can synchronously re-enter the host. Do not make
                // either the old or the new basis writable until it completes.
                incompleteOwnedBind = true;
                _scope = null;
                _scopedBasis=null; _scopedCursor=null; _scopedGroupEnabled=false;
                _scopedOverviewFeedCursor=observedCursor ?? displayedCursor;
                _scopedOverviewFeedKinds=null;
            }
            else _scope = scope;
            var acts = scope.Acts;
            _acts = acts;
            _groups = groups!;
            _treeRows = views!;
            _visibleGroups = null;
            if (prefetched is null) PublishTreeRows();
            else PublishTreeRows(RequestCurrent);
            if (!RequestCurrent() || incompleteOwnedBind && !ReferenceEquals(_visibleGroups, _groups)) return;
            _scope = scope;
            _scopedBasis=basis; _scopedCursor=cursor; _scopedGroupEnabled=editable;
            _scopedOverviewFeedCursor=cursor; _scopedOverviewFeedKinds=kinds;
            if (retainedOpening is not null)
                retainedOpening.Retain = ReferenceEquals(_openingTree, retainedOpening) &&
                    ReferenceEquals(ActsTree.ItemsSource, retainedOpening.Groups) && ReferenceEquals(_treeRows, retainedOpening.Display);
            incompleteOwnedBind = false;
            OverviewStatus.Text = CompleteConfirmedGroupReadback(basis,cursor) ?? (acts.Count == 0
                ? "Актов по договору и ДС пока нет."
                : $"{acts.Count} КС-2 · {_groups.Count} КС-3 по договору и ДС");
            if (!RequestCurrent()) return;
            completed = true;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Ordinary hidden reads are cancelled. An incomplete owned rebind
            // stays revoked until the next full refresh. Group write readback is not cancelled.
        }
        catch (Exception ex)
        {
            if (RequestCurrent())
            {
                // A failed refresh can indicate a changed legal mapping. Never
                // keep showing the previous scope as if it were still valid.
                _scope = null;

                _scopedBasis=null; _scopedCursor=null; _scopedGroupEnabled=false;
                _scopedOverviewFeedCursor=acceptedCursor ?? observedCursor ?? displayedCursor;
                _scopedOverviewFeedKinds=null;
                _acts = Array.Empty<SqlServerActs.ActInfo>();
                _groups = Array.Empty<KsWorkspaceProjection.Ks3Group>();
                _treeRows = new([], new());
                _visibleGroups = null;
                _selectedActId = 0;
                _selectedGroupKey = "";
                _groupSelected = false;
                _markedIds.Clear();
                if (prefetched is null) PublishTreeRows();
                else PublishTreeRows(RequestCurrent);
                if (!RequestCurrent()) return;
                incompleteOwnedBind = false;
                OverviewStatus.Text = (_confirmedGroupReadback is not null
                    ? "Запись КС-3 подтверждена SQL. Обновите список, не повторяйте операцию: "
                    : "Ошибка чтения актов: ") + ex.Message;
                completed = false;
            }
        }
        finally
        {
            if (ReferenceEquals(_readCancellation, cancellation))
            {
                ClearOpeningTree();
                _readCancellation = null;
                _readingLaunchCursor = null;
            }
            if (!_closed && version == _requestVersion)
            {
                if (incompleteOwnedBind)
                {
                    // A suspended idle bind is recovered by the next admitted poll, not a
                    // forced read that could run over the input which just blocked publication.
                    if (prefetched is null)
                    {
                        _refreshRequested = true;
                        _forceRefreshRequested = true;
                    }
                }
                _loading = false;
                UpdateSelectedButtons();
                if (!_closed && version == _requestVersion)
                {
                    if (!_mutating && _refreshRequested)
                        ReplayRefreshRequest();
                    else if (completed is bool success && !token.IsCancellationRequested &&
                        ReferenceEquals(launchCursor, OwnedLaunchCursor?.Invoke()) &&
                        (prefetched is null || CanPublishIdle()))
                    {
                        OverviewReadCompleted?.Invoke(this, success);
                        if (success && retainedOpening is { Retain: true, Requested: { } requested } held &&
                            version == _requestVersion && CanUseTree && ReferenceEquals(held.Display, _treeRows) &&
                            ReferenceEquals(ActsTree.ItemsSource, held.Groups) && ReferenceEquals(ActsTree.SelectedItem, requested))
                            NavigateTreeNode(requested);
                    }
                }
            }
        }
    }

    private void PublishTreeRows(Func<bool>? publicationCurrent = null)
    {
        if (!_initialized || _closed || _updatingSelection) return;
        // The tree always displays the full legal-agreement snapshot.
        var groups = _groups;
        if (_visibleGroups is not null && SameVisibleGroups(_visibleGroups, groups)) return;
        var visibleRows = _treeRows.ById;
        // A fresh prepared tree starts unmarked. Restore today's selection;
        // the usual empty selection must not scan the whole agreement on the UI.
        void PruneMarks() => _markedIds.RemoveWhere(id => !visibleRows.TryGetValue(id, out var row) || !row.CanMark);
        if (publicationCurrent is null) PruneMarks();
        foreach (var id in _markedIds.ToArray())
        {
            if (!visibleRows.TryGetValue(id, out var row) || !row.CanMark) continue;
            if (publicationCurrent?.Invoke() == false) return;
            row.Marked = true;
        }
        CaptureExpansion();
        if (publicationCurrent?.Invoke() == false) return;
        _visibleRows = visibleRows;
        _visibleGroups = groups;
        var keepOpening = _openingTree is { Complete: true } opening && MountedOpeningTree &&
            ReferenceEquals(opening.Display, _treeRows);
        if (!keepOpening)
        {
            _updatingSelection = true;
            try { ActsTree.ItemsSource = _treeRows.Groups; }
            finally { _updatingSelection = false; }
        }
        if (publicationCurrent?.Invoke() == false) return;
        if (publicationCurrent is null && !keepOpening) QueueTreeSelection(restoreExpansion: true);
        UpdateSelectedButtons();
        if (publicationCurrent?.Invoke() == true)
        {
            PruneMarks();
            QueueTreeSelection(restoreExpansion: true, idleRefresh: true);
        }
    }

    private static bool SameVisibleGroups(IReadOnlyList<KsWorkspaceProjection.Ks3Group> a,
        IReadOnlyList<KsWorkspaceProjection.Ks3Group> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i]) &&
                (a[i].Key != b[i].Key || !a[i].Acts.SequenceEqual(b[i].Acts))) return false;
        return true;
    }

    private void SetSelectedAct(SqlServerActs.ActInfo? act)
    {
        _selectedActId = act?.Id ?? 0;
        _selectedGroupKey = act is null ? "" : KsWorkspaceProjection.GroupKey(act);
        _groupSelected = false;
    }

    private void SetSelectedGroup(string key)
    {
        _selectedActId = 0;
        _selectedGroupKey = key;
        _groupSelected = true;
    }

    private void ActsTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!_initialized || _updatingSelection || _closed || e.NewValue is null) return;
        if (MountedOpeningTree)
        {
            if (Mouse.LeftButton != MouseButtonState.Pressed) NavigateTreeNode(e.NewValue);
            return;
        }
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            if (_ignoreMouseSelection) { QueueTreeSelection(); return; }
            if (_clickNode is not null) return; // distinguish click from drag on mouse-up
        }
        _clickNode = null;
        NavigateTreeNode(e.NewValue);
    }

    private void NavigateTreeNode(object node)
    {
        if (_openingTree is { } opening && MountedOpeningTree)
        {
            if (ReferenceEquals(ActsTree.SelectedItem, node)) opening.Requested = node;
            return;
        }
        _resumeIdleTreeSelection = null;
        ++_selectionVersion;
        if (!CanUseTree) { QueueTreeSelection(); return; }
        switch (node)
        {
            case Ks2RowVm act when _visibleRows.TryGetValue(act.Id, out var current) &&
                ReferenceEquals(act, current):
                if (_groupSelected || _selectedActId != act.Id) OpenSelected(act.Info);
                break;
            case Ks3GroupVm group:
                if (!_groupSelected || _selectedGroupKey != group.Info.Key)
                    OpenGroupKs3(group.Info.Key);
                break;
        }
        UpdateSelectedButtons();
    }

    internal void UpdateSelectedButtons()
    {
        if (!_initialized || _closed) return;
        var selected = MarkedActs();
        MergePreviewButton.IsEnabled = CanUseTree && selected.Length >= 2 &&
            selected.All(r => !r.Info.Signed) && _scope is { LegalAgreementId:not null } scope &&
            HasGroupWriteSnapshot(scope);
        MergePreviewButton.Content = selected.Length >= 2
            ? $"Объединить ({selected.Length})"
            : "Объединить КС-2…";
        MergePreviewButton.Visibility = selected.Length >= 2 ? Visibility.Visible : Visibility.Collapsed;
        TreePanel.IsEnabled = !IsMutating && _confirmedGroupReadback is null && (!_loading || MountedOpeningTree);
        RecoverGroupButton.Visibility=HasUnsettledScopedGroup ? Visibility.Visible : Visibility.Collapsed;
        RecoverGroupButton.IsEnabled=HasUnsettledScopedGroup && !_loading && !_mutating;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenSelected(SqlServerActs.ActInfo act)
    {
        if (!CanUseTree || _scope is null || !_visibleRows.ContainsKey(act.Id)) return;
        if (_scopedNonce is not null)
        {
            if (!TryOpenOwnedAct(act)) QueueTreeSelection();
            return; // never use the legacy ActRequested in an owned context
        }
        if (ActRequested is not { } open) return;
        try
        {
            if (!_scope.Documents.Any(document => document.Id == act.ContractId))
                throw new InvalidOperationException("КС-2 больше не относится к открытому договору.");
            SetSelectedAct(act);
            open(this, act);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Open KS-2 {0}: {1}", act.Id, ex);
            OverviewStatus.Text = "Не удалось открыть КС-2: " + ex.Message;
        }
    }

    private bool OpenGroupKs3(string key, string? export = null, long? sourceDocumentId = null, long? memberActId = null,
        IReadOnlyList<SqlServerActs.ActInfo>? requiredHistory = null)
    {
        if (!CanUseTree || _scope is not { } scope || string.IsNullOrWhiteSpace(key) ||
            !_groups.Any(g => g.Key == key) || ReportRequested is not { } open) return false;
        KsGroupReportWindow? report = null;
        try
        {
            if(_scopedNonce is { } nonce)
            {
                if(_scopedCursor is not { } cursor) return false;
                var member=memberActId is long id ? _scope.Acts.SingleOrDefault(a=>a.Id==id) : null;
                if(memberActId.HasValue && member is null) return false;
                SqlWriteFeedCursor? CurrentReportFloor()
                {
                    if (_closed || !ReferenceEquals(cursor,_scopedCursor)) return null;
                    var launch = OwnedLaunchCursor?.Invoke();
                    return OwnedLaunchCursor is not null && launch is null ? null :
                        RequiredOverviewCursor(cursor,_scopedOverviewFeedCursor,launch);
                }
                report=KsGroupReportWindow.CreateOwnedSchema32(_connectionString,nonce,cursor,
                    sourceDocumentId??_contractId,key,member:member,liveCursor:CurrentReportFloor,
                    expectedAgreementId:scope.LegalAgreementId, requiredHistory:requiredHistory);
                // Only a saved card opened by this tree delegates actions back to the tree.
                // Recheck the accepted package, launch floor and membership on menu activation too.
                SqlServerKsPrintData.Package? checkedPackage = null;
                bool sameGroup = false;
                if (requiredHistory is null) report.TryOwnedGroupActions = (package, anchor) =>
                {
                    var group = _groups.SingleOrDefault(g => g.Key == key);
                    if (group is null || !ReferenceEquals(scope, _scope)) return false;
                    if (!ReferenceEquals(package, checkedPackage))
                    {
                        sameGroup = SqlKsGroupCommand.MatchesDisplayedReport(scope, group, package.Scope, package.Report);
                        checkedPackage = package;
                    }
                    bool Current() => sameGroup && report.CanLeaveForOwnedGroupMutation &&
                        CanUseTree && ReferenceEquals(scope, _scope) && ReferenceEquals(cursor, _scopedCursor) &&
                        _selectedGroupKey == key && HasGroupWriteSnapshot(scope) &&
                        package.Scope.SelectedDocumentId == report.SourceDocumentId &&
                        package.ReadKinds?.Contains(SqlKsGroupCommand.FixtureKind) == true &&
                        package.ReadCursor is { } printed && printed.IsCompletedContinuationOf(cursor) &&
                        (_scopedOverviewFeedCursor is null || printed.IsCompletedContinuationOf(_scopedOverviewFeedCursor)) &&
                        CoversOwnedLaunch(printed);
                    if (!Current()) return false;
                    if (anchor is not null) ShowGroupActionsMenu(group!, anchor, false, Current);
                    return true;
                };
                report.OpenOwnedPreviousGroup = (package, previous) => CanUseTree && ReferenceEquals(scope, _scope) &&
                    scope.LegalAgreementId is > 0 && package.Report.Key == _selectedGroupKey &&
                    ReferenceEquals(cursor, _scopedCursor) && CoversOwnedLaunch(package.ReadCursor) &&
                    package.ReadCursor?.IsCompletedContinuationOf(_scopedOverviewFeedCursor ?? cursor) == true &&
                    SqlServerKsContractScope.MatchesGroupWrite(scope, package.Scope) &&
                    _groups.SingleOrDefault(g => g.Key == previous.Key &&
                        (g.Signed || g.Date == previous.Date && g.Total == previous.Gross)) is { } history &&
                    OpenGroupKs3(history.Key, sourceDocumentId:report.SourceDocumentId, requiredHistory:history.Acts);
                report.OpenOwnedReadOnlyAct = (requested, lines, printCursor) => TryOpenOwnedAct(requested, cursor, key, lines, printCursor);
            }
            else
            {
                report = new KsGroupReportWindow(_connectionString, sourceDocumentId ?? _contractId, key, scope.Revision,
                    memberActId: memberActId);
                report.EmbeddedSourceCurrent = () => CanUseTree && ReferenceEquals(scope, _scope) && _selectedGroupKey == key;
            }
            report.InitialExport = export;
            SetSelectedGroup(key);
            QueueTreeSelection();
            open(this, report);
            // Both hosts mount inline. Event delivery alone does not prove that the
            // exact report survived an edit, a rebind or a second selection.
            return report.IsEmbeddedInstalled;
        }
        catch (Exception ex)
        {
            report?.Dispose();
            System.Diagnostics.Trace.TraceError("Open KS-3: {0}", ex);
            OverviewStatus.Text = "Не удалось открыть КС-3: " + ex.Message;
            return false;
        }
    }

    private async void MergePreview_Click(object sender, RoutedEventArgs e) => await MergeMarkedAsync();

    private async Task MergeMarkedAsync(Func<bool>? cardCurrent = null)
    {
        if (!CanUseTree || _scope is not { } scope) return;
        var selected = MarkedActs();
        if (selected.Length < 2) return;
        var ids = selected.Select(r => r.Id).ToArray();
        var owner = Window.GetWindow(this);
        var dialog = new KsSelectedGroupDialog(selected) { Owner = owner };
        if (dialog.ShowDialog() != true || !CanUseTree || !ReferenceEquals(scope, _scope) ||
            !MarkedActs().Select(r => r.Id).ToHashSet().SetEquals(ids)) return;
        var groupNumber = dialog.GroupNumber; // capture WPF input before entering the worker
        var began = false;
        try
        {
            _ = scope.ExplicitGroups.Merge(scope, ids, groupNumber);
            if (!HasGroupWriteSnapshot(scope))
                throw new InvalidOperationException("Обновите список КС.");
            if (!(began = TryBeginGroupMutation(cardCurrent))) return;
            OverviewStatus.Text = "Сохраняю состав КС-3…";
            await RunGroupWriteAsync(scope,()=>SqlServerKsExplicitGroups.Save(
                _connectionString, _contractId, ids, groupNumber, scope.Revision!, scope),
                basis=>SqlKsGroupCommand.CreateOwnedSchema32(_scopedNonce!,basis,
                    SqlServerKsExplicitGroups.GroupOperation.Merge,groupNumber,ids,Guid.NewGuid(),_groupSession));
            _markedIds.Clear();
            RememberGroupMutationResult(scope, groupNumber, ids);
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(Window.GetWindow(this),
                "Сохранение не подтверждено. Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (began) await FinishGroupMutationAsync();
        }
    }

    private async void DissolveSelectedGroup(KsWorkspaceProjection.Ks3Group group, Func<bool>? cardCurrent = null)
    {
        if (!CanUseTree || _scope is not { } scope || !HasGroupWriteSnapshot(scope) ||
            group.Acts.Any(a => a.Signed || a.ExplicitKs3Group != group.Key)) return;
        var ids = group.Acts.Select(a => a.Id).ToArray();
        if (MessageBox.Show(Window.GetWindow(this), $"Разъединить КС-3 № {group.Key}? Номера КС-2 сохранятся.",
                "КС-3", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes ||
            !ReferenceEquals(scope, _scope) || !CanUseTree || _selectedGroupKey != group.Key) return;
        var began = false;
        try
        {
            if (!(began = TryBeginGroupMutation(cardCurrent))) return;
            await RunGroupWriteAsync(scope,()=>SqlServerKsExplicitGroups.Dissolve(
                _connectionString,_contractId,ids,group.Key,scope.Revision!,scope),
                basis=>SqlKsGroupCommand.CreateOwnedSchema32(_scopedNonce!,basis,
                    SqlServerKsExplicitGroups.GroupOperation.Dissolve,group.Key,ids,Guid.NewGuid(),_groupSession));
            RememberActMutationResult(scope, group.Acts[0]);
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(Window.GetWindow(this), "Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (began) await FinishGroupMutationAsync();
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RequestRefresh(force: true);
}
