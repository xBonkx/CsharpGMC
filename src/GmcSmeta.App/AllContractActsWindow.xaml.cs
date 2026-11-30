using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public sealed record Ks2RowVm(SqlServerActs.ActInfo Info)
{
    public long Id => Info.Id;
    public string Title => "КС-2 № " + Info.Number;
    public string Source => Info.SourceName;
    public string TreeLabel => $"{Title} · {Source}";
    public string Caption => $"{Info.SourceName} · {Info.Date:dd.MM.yyyy} · {Money.Format(Info.Total)} ₽";
    public string Date => Info.Date.ToString("dd.MM.yyyy");
    public string Period => $"{Info.PeriodFrom:dd.MM.yyyy} — {Info.PeriodTo:dd.MM.yyyy}";
    public int Count => Info.Lines;
    public string Amount => Money.Format(Info.Total);
    public string Status => Info.Signed ? "Подписан" : "Черновик";
    public string Details => $"{Date} · {Amount} ₽ · {Status}";
    public bool CanMark => !Info.Signed;
    public bool Marked { get; set; }
    public System.Windows.Media.Brush Fore => Info.Signed
        ? CellRenderBrushes.Signed : CellRenderBrushes.Text;
}

public sealed record Ks3GroupVm(KsWorkspaceProjection.Ks3Group Info, IReadOnlyList<Ks2RowVm> Acts)
{
    public string Title => Info.Title;
    public string Amount => Money.Format(Info.Total) + " ₽";
    public string Caption => $"{Title} · {Acts.Count} КС-2 · {Amount}";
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
    private KsOverviewSearchIndex _searchIndex = new(Array.Empty<KsWorkspaceProjection.Ks3Group>());
    private Dictionary<long, Ks2RowVm> _rowViews = new();
    private Dictionary<long, Ks2RowVm> _visibleRows = new();
    private IReadOnlyList<KsWorkspaceProjection.Ks3Group>? _visibleGroups;
    private int _requestVersion;
    private bool _initialized;
    private bool _updatingSelection;
    private bool _closed;
    private bool _loading;
    private readonly CancellationTokenSource _readLifetime = new();
    private CancellationTokenSource? _readCancellation;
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
    internal bool IsBusy => _loading || _mutating;
    internal bool IsMutating => _mutating;
    private bool CanUseTree => !_closed && !_loading && !_mutating &&
        _scope is not null && CanNavigate?.Invoke() == true;

    public AllContractActsWindow(string connectionString, int contractId, string title)
    {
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
            else if (!CanRead) CancelOverviewRead();
        };
        Unloaded += (_, _) =>
        {
            if (!_mutating) _readCancellation?.Cancel();
        };
    }

    public void Dispose()
    {
        if (_closed) return;
        CloseGroupReport();
        _closed = true;
        _requestVersion++;
        _readLifetime.Cancel();
        _readLifetime.Dispose();
    }

    internal void CancelOverviewRead()
    {
        if (!_mutating) _readCancellation?.Cancel();
    }

    internal void RequestRefresh(string? revision = null, bool force = false)
    {
        if (!_initialized || _closed || !IsLoaded || !CanRead) return;
        if (!force && !string.IsNullOrEmpty(revision) && _scope?.Revision == revision) return;
        if (_loading || _mutating)
        {
            // Loaded/visibility notifications can arrive in the same dispatch.
            // An active, uncancelled read already covers a plain refresh.
            if (force || !string.IsNullOrEmpty(revision) || _readCancellation?.IsCancellationRequested == true)
                _refreshRequested = true;
            _forceRefreshRequested |= force;
            return;
        }
        force |= _forceRefreshRequested;
        _forceRefreshRequested = false;
        _refreshRequested = false;
        _ = RefreshActsAsync(allowRevisionHit: !force);
    }

    private bool TryBeginGroupMutation()
    {
        if (!CanUseTree || CanMutate?.Invoke() != true || !CanUseTree) return false;
        _mutationResult = null;
        CloseGroupReport();
        _mutating = _loading = true;
        UpdateSelectedButtons();
        return true;
    }

    private async Task FinishGroupMutationAsync()
    {
        _loading = false;
        _refreshRequested = false; // the mandatory readback supersedes earlier refresh requests
        _forceRefreshRequested = false;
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

    private async Task RefreshActsAsync(bool allowRevisionHit = true)
    {
        if (!_initialized || _closed || _loading) return;
        var version = ++_requestVersion;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_readLifetime.Token);
        _readCancellation = cancellation;
        var token = cancellation.Token;
        _loading = true;
        var cachedScope = allowRevisionHit && !_mutating ? _scope : null;
        ReportRefreshStarting?.Invoke(this, EventArgs.Empty);
        UpdateSelectedButtons();
        bool? completed = null;
        OverviewStatus.Text = "Загружаю акты из SQL Server…";
        try
        {
            var (scope, groups, search, views, signed, draft) = await Task.Run(() =>
            {
                if (cachedScope is not null && !string.IsNullOrWhiteSpace(cachedScope.Revision))
                {
                    using var conn = SqlServerDatabase.OpenAsync(_connectionString, token).GetAwaiter().GetResult();
                    var observed = SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    if (KsReadRevisionPolicy.IsStable(cachedScope.Revision, observed))
                        return (cachedScope, (IReadOnlyList<KsWorkspaceProjection.Ks3Group>?)null,
                            (KsOverviewSearchIndex?)null, (Dictionary<long, Ks2RowVm>?)null, 0m, 0m);
                }
                var snapshot = SqlServerKsContractScope.ReadOverview(_connectionString, _contractId, token);
                var grouped = KsWorkspaceProjection.Build(snapshot.Acts);
                var index = new KsOverviewSearchIndex(grouped);
                var rows = snapshot.Acts.ToDictionary(a => a.Id, a => new Ks2RowVm(a));
                decimal signedAmount = 0m, draftAmount = 0m;
                foreach (var act in snapshot.Acts)
                {
                    token.ThrowIfCancellationRequested();
                    if (act.Signed) signedAmount += act.Total;
                    else draftAmount += act.Total;
                }
                return (snapshot, (IReadOnlyList<KsWorkspaceProjection.Ks3Group>?)grouped,
                    (KsOverviewSearchIndex?)index, (Dictionary<long, Ks2RowVm>?)rows, signedAmount, draftAmount);
            }, token);
            if (token.IsCancellationRequested || _closed || version != _requestVersion) return;
            if (ReferenceEquals(scope, cachedScope) && groups is null)
            {
                // The exact scoped snapshot and all existing view models remain valid.
                OverviewStatus.Text = _acts.Count == 0 ? "Актов по договору и ДС пока нет."
                    : $"{_acts.Count} КС-2 · {_groups.Count} КС-3 по договору и ДС";
                StartupTrace.Mark("ks_tree_revision_hit");
                completed = true;
                return;
            }
            _scope = scope;
            var acts = scope.Acts;
            _acts = acts;
            _groups = groups!;
            _searchIndex = search!;
            _rowViews = views!;
            _visibleGroups = null;
            ScopeTitle.Text = "Договор № " + scope.AgreementNumber +
                " · документов: " + scope.Documents.Count;
            ScopeTitle.ToolTip = $"{acts.Count} КС-2 · подписано {Money.Format(signed)} ₽ · " +
                $"черновики {Money.Format(draft)} ₽ · всего {Money.Format(signed + draft)} ₽";
            ApplyActsFilter();
            OverviewStatus.Text = acts.Count == 0
                ? "Актов по договору и ДС пока нет."
                : $"{acts.Count} КС-2 · {_groups.Count} КС-3 по договору и ДС";
            completed = true;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Ordinary hidden reads are cancelled; the authoritative old tree remains
            // until the next visible refresh. Group write readback is not cancelled.
        }
        catch (Exception ex)
        {
            if (!_closed && version == _requestVersion)
            {
                // A failed refresh can indicate a changed legal mapping. Never
                // keep showing the previous scope as if it were still valid.
                _scope = null;
                _acts = Array.Empty<SqlServerActs.ActInfo>();
                _groups = Array.Empty<KsWorkspaceProjection.Ks3Group>();
                _searchIndex = new KsOverviewSearchIndex(_groups);
                _rowViews.Clear();
                _visibleGroups = null;
                _selectedActId = 0;
                _selectedGroupKey = "";
                ScopeTitle.Text = "";
                _groupSelected = false;
                _markedIds.Clear();
                ScopeTitle.ToolTip = null;
                ApplyActsFilter();
                OverviewStatus.Text = "Ошибка чтения актов: " + ex.Message;
                completed = false;
            }
        }
        finally
        {
            if (ReferenceEquals(_readCancellation, cancellation)) _readCancellation = null;
            if (!_closed && version == _requestVersion)
            {
                _loading = false;
                UpdateSelectedButtons();
                if (!_mutating && _refreshRequested)
                {
                    ReplayRefreshRequest();
                }
                else if (completed is bool success)
                    OverviewReadCompleted?.Invoke(this, success);
            }
        }
    }

    private void ApplyActsFilter()
    {
        // SelectedIndex=0 in XAML fires SelectionChanged during InitializeComponent,
        // before ActsTree has been created.
        if (!_initialized || _closed || _updatingSelection) return;
        bool? signed = ActsStatusFilter.SelectedIndex switch { 1 => false, 2 => true, _ => null };
        var groups = _searchIndex.Filter(ActsSearch.Text, signed);
        // A different search string may still yield precisely the same rows.
        // Keep the existing tree, scroll and selection in that case.
        if (_visibleGroups is not null && SameVisibleGroups(_visibleGroups, groups)) return;
        var viewModels = groups.Select(g => new Ks3GroupVm(g,
            g.Acts.Select(a => _rowViews[a.Id]).ToList())).ToList();
        var rows = viewModels.SelectMany(g => g.Acts).ToList();
        _visibleRows = rows.ToDictionary(r => r.Id);
        _visibleGroups = groups;
        _markedIds.IntersectWith(rows.Where(r => r.CanMark).Select(r => r.Id));
        foreach (var row in _rowViews.Values) row.Marked = _markedIds.Contains(row.Id);
        CaptureExpansion();
        _updatingSelection = true;
        try { ActsTree.ItemsSource = viewModels; }
        finally { _updatingSelection = false; }
        QueueTreeSelection(restoreExpansion: true);
        UpdateSelectedButtons();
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

    private void ActsSearch_Changed(object sender, TextChangedEventArgs e) => ApplyActsFilter();
    private void ActsStatusFilter_Changed(object sender, SelectionChangedEventArgs e) => ApplyActsFilter();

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
            selected.All(r => !r.Info.Signed) && _scope?.LegalAgreementId is not null;
        MergePreviewButton.Content = selected.Length >= 2
            ? $"Объединить ({selected.Length})"
            : "Объединить КС-2…";
        TreePanel.IsEnabled = !_loading && !_mutating;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenSelected(SqlServerActs.ActInfo act)
    {
        if (!CanUseTree || _scope is null || !_visibleRows.ContainsKey(act.Id)) return;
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

    private bool OpenGroupKs3(string key, string? export = null, long? sourceDocumentId = null, long? memberActId = null)
    {
        if (!CanUseTree || _scope is null || string.IsNullOrWhiteSpace(key) ||
            !_groups.Any(g => g.Key == key) || ReportRequested is not { } open) return false;
        KsGroupReportWindow? report = null;
        try
        {
            report = new KsGroupReportWindow(_connectionString, sourceDocumentId ?? _contractId, key, _scope.Revision,
                memberActId: memberActId);
            report.InitialExport = export;
            SetSelectedGroup(key);
            QueueTreeSelection();
            open(this, report);
            return true;
        }
        catch (Exception ex)
        {
            report?.Dispose();
            System.Diagnostics.Trace.TraceError("Open KS-3: {0}", ex);
            OverviewStatus.Text = "Не удалось открыть КС-3: " + ex.Message;
            return false;
        }
    }

    private async void MergePreview_Click(object sender, RoutedEventArgs e)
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
        try
        {
            _ = scope.ExplicitGroups.Merge(scope, ids, groupNumber);
            if (string.IsNullOrWhiteSpace(scope.Revision))
                throw new InvalidOperationException("Обновите список КС.");
            if (!TryBeginGroupMutation()) return;
            OverviewStatus.Text = "Сохраняю состав КС-3…";
            var result = await Task.Run(() => SqlServerKsExplicitGroups.Save(
                _connectionString, _contractId, ids, groupNumber, scope.Revision));
            if (!result.Saved) throw new InvalidOperationException(result.Error);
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
            if (_mutating) await FinishGroupMutationAsync();
        }
    }

    private async void DissolveSelectedGroup(KsWorkspaceProjection.Ks3Group group)
    {
        if (!CanUseTree || _scope is not { Revision: { } revision } scope ||
            group.Acts.Any(a => a.Signed || a.ExplicitKs3Group != group.Key)) return;
        var ids = group.Acts.Select(a => a.Id).ToArray();
        if (MessageBox.Show(Window.GetWindow(this), $"Разъединить КС-3 № {group.Key}? Номера КС-2 сохранятся.",
                "КС-3", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes ||
            !ReferenceEquals(scope, _scope) || !CanUseTree || _selectedGroupKey != group.Key) return;
        try
        {
            if (!TryBeginGroupMutation()) return;
            var result = await Task.Run(() => SqlServerKsExplicitGroups.Dissolve(
                _connectionString, _contractId, ids, group.Key, revision));
            if (!result.Saved) throw new InvalidOperationException(result.Error);
            RememberActMutationResult(scope, group.Acts[0]);
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(Window.GetWindow(this), "Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (_mutating) await FinishGroupMutationAsync();
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RequestRefresh(force: true);
}
