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
    public event EventHandler? BackRequested;
    public event EventHandler<long>? LocalActRequested;
    internal bool IsBusy => _loading;

    public AllContractActsWindow(string connectionString, int contractId, string title)
    {
        _connectionString = connectionString;
        _contractId = contractId;
        _title = title;
        InitializeComponent();
        _initialized = true;
        Loaded += (_, _) => _ = RefreshActsAsync();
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

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (!_loading) BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshActsAsync()
    {
        if (!_initialized || _closed || _loading) return;
        CloseGroupReport();
        var version = ++_requestVersion;
        var token = _readLifetime.Token;
        _loading = true;
        UpdateSelectedButtons();
        OverviewStatus.Text = "Загружаю акты из SQL Server…";
        try
        {
            var (scope, groups, search, views, signed, draft) = await Task.Run(() =>
            {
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
                return (snapshot, grouped, index, rows, signedAmount, draftAmount);
            }, token);
            if (token.IsCancellationRequested || _closed || version != _requestVersion) return;
            _scope = scope;
            var acts = scope.Acts;
            _acts = acts;
            _groups = groups;
            _searchIndex = search;
            _rowViews = views;
            _visibleGroups = null;
            ScopeTitle.Text = "Договор № " + scope.AgreementNumber +
                " · документов: " + scope.Documents.Count;
            TotalActsText.Text = acts.Count.ToString(Ru);
            SignedAmountText.Text = Money.Format(signed);
            DraftAmountText.Text = Money.Format(draft);
            ActsAmountText.Text = Money.Format(signed + draft);
            ApplyActsFilter();
            OverviewStatus.Text = acts.Count == 0
                ? "Актов по договору и ДС пока нет."
                : $"{acts.Count} КС-2 · {_groups.Count} КС-3 по договору и ДС";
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
                TotalActsText.Text = SignedAmountText.Text = DraftAmountText.Text = ActsAmountText.Text = "—";
                ApplyActsFilter();
                OverviewStatus.Text = "Ошибка чтения актов: " + ex.Message;
            }
        }
        finally
        {
            if (!_closed && version == _requestVersion)
            {
                _loading = false;
                UpdateSelectedButtons();
            }
        }
    }

    private void ApplyActsFilter()
    {
        // SelectedIndex=0 in XAML fires SelectionChanged during InitializeComponent,
        // before ActsTree and ActListGrid have been created.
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
        var selectedIds = ActListGrid.SelectedItems.OfType<Ks2RowVm>().Select(r => r.Id).ToHashSet();
        var selected = _visibleRows.GetValueOrDefault(_selectedActId);
        _updatingSelection = true;
        try
        {
            ActsTree.ItemsSource = viewModels;
            ActListGrid.ItemsSource = rows;
            ActListGrid.SelectedItem = selected;
            foreach (var row in rows.Where(row => selectedIds.Contains(row.Id)))
                if (!ActListGrid.SelectedItems.Contains(row)) ActListGrid.SelectedItems.Add(row);
            SetSelectedAct((ActListGrid.SelectedItem as Ks2RowVm)?.Info);
        }
        finally { _updatingSelection = false; }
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
    }

    private void ActsTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!_initialized || _updatingSelection || _closed) return;
        var row = e.NewValue switch
        {
            Ks2RowVm act => act,
            Ks3GroupVm group => group.Acts.FirstOrDefault(),
            _ => null,
        };
        _updatingSelection = true;
        try
        {
            var visible = row is null ? null : _visibleRows.GetValueOrDefault(row.Id);
            ActListGrid.SelectedItem = visible;
            SetSelectedAct(visible?.Info);
        }
        finally { _updatingSelection = false; }
        UpdateSelectedButtons();
    }

    private void ActListGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _updatingSelection || _closed) return;
        SetSelectedAct((ActListGrid.SelectedItem as Ks2RowVm)?.Info);
        UpdateSelectedButtons();
    }

    private void UpdateSelectedButtons()
    {
        if (!_initialized || _closed) return;
        var selected = ActListGrid.SelectedItems.OfType<Ks2RowVm>().ToArray();
        MergePreviewButton.IsEnabled = !_loading && _scope is not null && selected.Length >= 2 &&
            selected.All(r => !r.Info.Signed) && _scope.LegalAgreementId is not null;
        MergePreviewButton.Content = selected.Length >= 2
            ? $"Объединить ({selected.Length}) · {Money.Format(selected.Sum(r => r.Info.Total))} ₽"
            : "Объединить выбранные КС-2…";
        var group = _groups.SingleOrDefault(g => g.Key == _selectedGroupKey);
        DissolveGroupButton.IsEnabled = !_loading && _scope is not null && selected.Length == 1 &&
            group is not null && group.Acts.All(a => !a.Signed && a.ExplicitKs3Group == group.Key);
        OpenSelectedButton.IsEnabled = !_loading && _scope is not null && selected.Length == 1 && _selectedActId != 0 &&
            _visibleRows.ContainsKey(_selectedActId);
        OpenKs3Button.IsEnabled = OpenSelectedButton.IsEnabled && _scope is not null &&
            !string.IsNullOrWhiteSpace(_selectedGroupKey) &&
            _groups.Any(g => g.Key == _selectedGroupKey);
    }

    private void ActsTree_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = TreeItemAt(e.OriginalSource);
        if (item?.DataContext is Ks3GroupVm group)
        {
            e.Handled = true;
            OpenGroupKs3(group.Info.Key);
        }
        else if (item?.DataContext is Ks2RowVm)
        {
            CloseGroupReport();
            OpenSelected();
        }
    }

    private void ActListGrid_DoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void OpenSelected_Click(object sender, RoutedEventArgs e) => OpenSelected();

    private void OpenSelected()
    {
        if (_loading || _scope is null || ActListGrid.SelectedItems.Count != 1) return;
        var act = _visibleRows.GetValueOrDefault(_selectedActId)?.Info;
        if (act is null) return;
        if (act.ContractId == _contractId && LocalActRequested is not null)
        {
            LocalActRequested.Invoke(this, act.Id);
            return;
        }
        try
        {
            var window = new ActsWindow(_connectionString, checked((int)act.ContractId), act.SourceName, act.Id)
            { Owner = Window.GetWindow(this) };
            window.ShowDialog();
            _ = RefreshActsAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Open KS-2 {0}: {1}", act.Id, ex);
            OverviewStatus.Text = "Не удалось открыть КС-2: " + ex.Message;
        }
    }

    private void OpenKs3_Click(object sender, RoutedEventArgs e) => OpenGroupKs3();

    private void OpenGroupKs3() => OpenGroupKs3(_selectedGroupKey);

    private void OpenGroupKs3(string key, string? export = null)
    {
        if (_loading || _scope is null || string.IsNullOrWhiteSpace(key) ||
            !_groups.Any(g => g.Key == key)) return;
        try
        {
            CloseGroupReport();
            var report = new KsGroupReportWindow(_connectionString, _contractId, key, _scope.Revision);
            report.CloseRequested += (_, _) => CloseGroupReport();
            report.InitialExport = export;
            GroupReportHost.Content = report;
            OverviewPanel.Visibility = Visibility.Collapsed;
            GroupReportHost.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Open KS-3: {0}", ex);
            OverviewStatus.Text = "Не удалось открыть КС-3: " + ex.Message;
        }
    }

    private async void MergePreview_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _scope is not { } scope) return;
        var selected = ActListGrid.SelectedItems.OfType<Ks2RowVm>().ToArray();
        if (selected.Length < 2) return;
        var ids = selected.Select(r => r.Id).ToArray();
        var owner = Window.GetWindow(this);
        var dialog = new KsSelectedGroupDialog(selected) { Owner = owner };
        if (dialog.ShowDialog() != true || !ReferenceEquals(scope, _scope) ||
            !ActListGrid.SelectedItems.OfType<Ks2RowVm>().Select(r => r.Id).ToHashSet().SetEquals(ids)) return;
        var groupNumber = dialog.GroupNumber; // capture WPF input before entering the worker
        try
        {
            _ = scope.ExplicitGroups.Merge(scope, ids, groupNumber);
            if (string.IsNullOrWhiteSpace(scope.Revision))
                throw new InvalidOperationException("Обновите список КС.");
            _loading = true;
            UpdateSelectedButtons();
            OverviewStatus.Text = "Сохраняю состав КС-3…";
            var result = await Task.Run(() => SqlServerKsExplicitGroups.Save(
                _connectionString, _contractId, ids, groupNumber, scope.Revision));
            if (!result.Saved) throw new InvalidOperationException(result.Error);
            _selectedActId = ids[0];
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(Window.GetWindow(this),
                "Сохранение не подтверждено. Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _loading = false;
            if (!_closed) await RefreshActsAsync();
        }
    }

    private void DissolveGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _scope is null || ActListGrid.SelectedItems.Count != 1) return;
        var group = _groups.SingleOrDefault(g => g.Key == _selectedGroupKey);
        if (group is not null) DissolveSelectedGroup(group);
    }

    private async void DissolveSelectedGroup(KsWorkspaceProjection.Ks3Group group)
    {
        if (_loading || _scope is not { Revision: { } revision } scope ||
            group.Acts.Any(a => a.Signed || a.ExplicitKs3Group != group.Key)) return;
        var ids = group.Acts.Select(a => a.Id).ToArray();
        if (MessageBox.Show(Window.GetWindow(this), $"Разъединить КС-3 № {group.Key}? Номера КС-2 сохранятся.",
                "КС-3", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes ||
            !ReferenceEquals(scope, _scope) || _loading || _selectedGroupKey != group.Key) return;
        try
        {
            _loading = true;
            UpdateSelectedButtons();
            var result = await Task.Run(() => SqlServerKsExplicitGroups.Dissolve(
                _connectionString, _contractId, ids, group.Key, revision));
            if (!result.Saved) throw new InvalidOperationException(result.Error);
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(Window.GetWindow(this), "Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _loading = false;
            if (!_closed) await RefreshActsAsync();
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshActsAsync();
}
