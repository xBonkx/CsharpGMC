using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Строка сводной (acts.summary_rows): раздел или позиция с объёмами по актам.</summary>
public sealed class KsSummaryVm
{
    public bool IsTop { get; init; }
    public bool IsSub { get; init; }
    public string Num { get; init; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public string Qty { get; init; } = "";
    public string Done { get; init; } = "";
    public string Left { get; init; } = "";
    public string Price { get; init; } = "";
    public decimal PriceRaw { get; init; }
    public decimal LeftSumRaw { get; init; }
    public string LeftSum { get; init; } = "";
    public string Issued { get; init; } = "";
    public bool FullyClosed { get; init; }
    public long PositionId { get; init; }
    public decimal LeftRaw { get; init; }
    public IReadOnlyDictionary<long, decimal> PerAct { get; init; } =
        new Dictionary<long, decimal>();
}

/// <summary>Строка «Вне подписанной сметы» (acts.extra_rows) или её итоги.</summary>
public sealed class KsExtraVm
{
    public string System { get; init; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public string SignedQty { get; init; } = "";
    public string DraftQty { get; init; } = "";
    public string Price { get; init; } = "";
    public string Amount { get; init; } = "";
    public string ActStatus { get; init; } = "";
    public bool Bold { get; init; }
    public bool Muted { get; init; }
    public bool IsChild { get; init; }
}

public sealed class KsActValueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not IReadOnlyDictionary<long, decimal> source ||
            parameter is not long actId || !source.TryGetValue(actId, out var quantity) ||
            quantity == 0m) return "";
        return KsQuantityDisplay.Display(quantity);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Вкладка договора «КС-2 / КС-3» (ks_view.py): слева список актов документа,
/// справа редактор акта; второй режим — «Сводная по выполнению» с разделом
/// «Вне подписанной сметы» и плитками прогресса договора. Запись идёт только
/// через редактор (ActsEditorView), дублирующего пути записи нет.
/// </summary>
public partial class ContractActsWorkspace : UserControl
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly KsActValueConverter _qtyConverter = new();
    private readonly EstimateUiSettings _uiSettings = EstimateUiSettings.Load();
    private string _connectionString = "";
    private string _title = "";
    private int _contractId;
    private int _summaryVersion;
    private string _summaryRevision = "";
    private CancellationTokenSource? _summaryCancellation;
    private bool _bound;
    private bool _applyingTreeLayout;
    private AllContractActsWindow? _allActs;
    internal bool HasCacheActivity => _creatingAct || _treeCommandPending || EmbeddedEditor.HasCacheActivity || _allActs?.IsBusy == true ||
        EditorGroupHost.Content is ActsEditorView { HasCacheActivity: true } ||
        _summaryCancellation is not null || _summaryExportCancellation is not null;
    internal ActsEditorView? ActiveActTabEditor => EditorGroupHost.Content is ActsEditorView { IsVisible: true } linked
        ? linked : EmbeddedEditor.IsVisible ? EmbeddedEditor : null;
    internal bool HasDetachedActTabWrite => EditorGroupHost.Content is ActsEditorView { HasActTabWriteBarrier: true };
    private IReadOnlyList<SqlServerActs.ExtraRow> _extras = Array.Empty<SqlServerActs.ExtraRow>();
    private ContractTotals? _totals;
    private List<SqlServerActs.ActInfo> _summaryActs = new();
    private SqlServerActs.SummaryData? _summary;
    private List<KsSummaryVm>? _summaryAllRows;
    private List<KsSummaryVm>? _summaryRestRows;
    private Dictionary<long, KsSummaryVm> _summaryPositionViews = new();
    private (long Id, string Number)[] _summaryColumnKeys = Array.Empty<(long, string)>();

    public ContractActsWorkspace()
    {
        InitializeComponent();
        EmbeddedEditor.ActsChanged += Editor_ActsChanged;
        EmbeddedEditor.GroupReportRequested += (_, report) => ShowEditorGroupReport(report);
        EditorGroupHost.IsVisibleChanged += (_, _) => SettingsButton.IsEnabled = CanOpenSettings;
        // On a cached return an unchanged SQL feed need not start a full read
        // or announce a new state. Recheck when ActsPage visibility settles.
        ActsPage.IsVisibleChanged += (_, _) => SettingsButton.IsEnabled = CanOpenSettings;
        SummaryPage.IsVisibleChanged += (_, _) => { if (!SummaryPage.IsVisible) ResetSummarySelection(); };
        Unloaded += (_, _) => { SuspendEditorGroupReport(); _allActs?.CancelOverviewRead(); InvalidateSummary(); UpdateOwnedProgressPolling(); };
        Loaded += (_, _) => { EnsureAllActs(); ResumeSummaryIfNeeded(); UpdateOwnedProgressPolling(); };
        IsVisibleChanged += (_, _) =>
        {
            // A cached contract tab can be collapsed without being unloaded.
            if (!IsVisible)
            {
                SuspendEditorGroupReport();
                _allActs?.CancelOverviewRead();
                CancelSummaryRead();
            }
            else
            {
                EnsureAllActs();
                _allActs?.RequestRefresh();
                ResumeSummaryIfNeeded();
            }
            SettingsButton.IsEnabled = CanOpenSettings;
            UpdateOwnedProgressPolling();
        };
    }

    public void Bind(string connectionString, int contractId, string title)
    {
        if (_ownedKs2Nonce is not null) return; // an admitted owner must never fall back to legacy
        if (_bound && _contractId == contractId && _connectionString == connectionString)
        {
            if (_creatingAct || _treeCommandPending) return;
            if (EditorGroupHost.Content is null && _pendingGroupSelection is null)
                EmbeddedEditor.RefreshOnTabReturn();
            EnsureAllActs();
            _allActs?.RequestRefresh();
            // The progress view may still be selected when returning from
            // another contract tab. Revalidate it independently of the editor.
            if (SummaryPage.Visibility == Visibility.Visible && IsLoaded)
                _ = RefreshSummaryAsync();
            return;
        }
        ClearPendingGroup();
        CloseEditorGroupReport(refresh: false);
        CloseAllActs();
        InvalidateSummary();
        _bound = true;
        _connectionString = connectionString;
        _contractId = contractId;
        _title = title;
        NewActButton.IsEnabled = false;
        ActSourceCombo.ItemsSource = null;
        SummarySourceText.Text = "Сводная: " + title;
        EmbeddedEditor.Bind(_connectionString, contractId, title);
        EmbeddedEditor.ShowActSelector(false);
        EmbeddedEditor.ShowListToggle(false);
        ListToggleApply(_uiSettings.KsListOpen, save: false);
        ShowMode("acts");
        EnsureAllActs();
    }

    private void Editor_ActsChanged(object? sender, EventArgs e) => RefreshTreeFromEditor();

    private void WorkspaceTreeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_applyingTreeLayout && LeftColumn is not null)
            ListToggleApply(WorkspaceTreeToggle.IsChecked == true);
    }

    private void ListToggleApply(bool open, bool save = true)
    {
        _applyingTreeLayout = true;
        try
        {
            ApplyTreeViewportWidth(open);
            LeftBox.Visibility = TreeSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceTreeToggle.IsChecked = open;
        }
        finally { _applyingTreeLayout = false; }
        if (save)
        {
            _uiSettings.KsListOpen = open;
            _uiSettings.Save();
        }
    }

    private void TreeSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (e.Canceled || !_uiSettings.KsListOpen || !LeftBox.IsVisible) return;
        var width = LeftColumn.Width.Value;
        if (!double.IsFinite(width)) return;
        _uiSettings.KsTreeWidth = Math.Clamp(width, 180, 600);
        ApplyTreeViewportWidth(open: true);
        _uiSettings.Save();
    }

    private void ModeBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) KsToolbarLayout.Arrange(ModeOptionsPanel, WorkspaceActionsPanel, e.NewSize.Width, 780);
    }

    private void ApplyModeBarLayout()
    {
        if (ModeOptionsPanel is null || WorkspaceTreeToggle is null || CreateActPanel is null || EditorGroupHost is null) return;
        var acts = ActsPage.Visibility == Visibility.Visible;
        ModeOptionsPanel.Visibility = Visibility.Visible;
        SettingsButton.Visibility = _ownedKs2Nonce is null || acts ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.ToolTip = _ownedKs2Nonce is null
            ? "Настройки договора: реквизиты и начальные стоимости" : "Реквизиты для КС и начальные стоимости КС-3";
        WorkspaceTreeToggle.Visibility = acts ? Visibility.Visible : Visibility.Collapsed;
        // Both bindings use this panel; UpdateTreeCommandState gates the exact creation target.
        CreateActPanel.Visibility = acts ? Visibility.Visible : Visibility.Collapsed;
    }



    private void RefreshTreeFromEditor()
    {
        if (!_bound) return;
        UpdateTreeCommandState();
        if (_creatingAct || _treeCommandPending) return; // preserve the captured scope until editor load/write begins
        if (EditorGroupHost.Content is null && _pendingGroupSelection is null)
            _allActs?.SyncEditorSelection(EmbeddedEditor.SelectedActId);
        _allActs?.UpdateSelectedButtons();
        _allActs?.RequestRefresh(EmbeddedEditor.ActsSnapshotRevision);
        TryRestorePendingGroup();
    }

    private void UpdateTreeCommandState()
    {
        if (NewActButton is null || ActSourceCombo is null || RightHost is null) return;
        var ready = _bound && !_creatingAct && !_treeCommandPending && _allActs is { IsBusy: false } &&
            EmbeddedEditor.CanNavigateWorkspace;
        ActSourceCombo.IsEnabled = ready && ActSourceCombo.Items.Count > 0;
        NewActButton.IsEnabled = ready && ActSourceCombo.SelectedItem is SqlServerKsContractScope.Document source &&
            (_ownedKs2Nonce is null || EditorGroupHost.Content is null || CanCreateActFromSavedGroup) &&
            EmbeddedEditor.CanOfferCreateActFor(source.Id, CanCreateActFromSavedGroup) &&
            _allActs?.CaptureCreationTarget(source.Id) is not null;
        RightHost.IsEnabled = !_creatingAct && !_treeCommandPending && _allActs?.IsMutating != true;
        if (SettingsButton is not null) SettingsButton.IsEnabled = CanOpenSettings;
    }

    private void Requisites_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentSettingsTarget(sender) is not { } target ||
            !EmbeddedEditor.TryCommitWorkspaceNavigation()) return;
        if (!ReferenceEquals(CurrentSettingsTarget(sender), target)) return;
        if (target.Report is not null)
        {
            target.ViewReportRequisites?.Invoke();
            return;
        }

        KsRequisitesWindow dlg;
        if (target.ScopedNonce is { } nonce)
        {
            if (target.PrintScope is not { } print || target.Overview is not { } overview) return;
            SqlWriteFeedCursor? CurrentFloor() => IsCurrentSettingsBinding(target) &&
                overview.CaptureOwnedPrintRequisitesTarget(target.Document) is { } current &&
                current.ObjectId == print.ObjectId && current.AgreementId == print.AgreementId &&
                current.Cursor.IsCompletedContinuationOf(print.Cursor) ? current.Cursor : null;
            if (CurrentFloor() is null) return;
            dlg = new KsRequisitesWindow(target.Connection, target.Document, nonce, print, CurrentFloor);
        }
        else
        {
            bool LegacyTargetCurrent() => _ownedKs2Nonce is null && _bound && IsLoaded && IsVisible &&
                target.Connection == _connectionString && target.Document == _contractId &&
                ReferenceEquals(target.Overview, _allActs);
            dlg = new KsRequisitesWindow(target.Connection, target.Document, LegacyTargetCurrent);
        }
        dlg.Owner = target.Owner;
        dlg.ShowDialog();
    }

    private void EnsureAllActs()
    {
        if (!_bound || !IsLoaded || !IsVisible || _allActs is not null) return;
        if (_ownedKs2Nonce is { } ownedNonce)
        {
            EnsureOwnedKs3(ownedNonce);
            return;
        }
        var overview = new AllContractActsWindow(_connectionString, _contractId, _title);
        overview.CanReadOverview = () => ReferenceEquals(_allActs, overview) && !_creatingAct && !_treeCommandPending && IsLoaded && IsVisible && ActsPage.IsVisible;
        overview.CanNavigate = () => ReferenceEquals(_allActs, overview) && IsVisible &&
            ActsPage.IsVisible && !_creatingAct && !_treeCommandPending && EmbeddedEditor.CanNavigateWorkspace;
        overview.CanMutate = EmbeddedEditor.TryCommitWorkspaceNavigation;
        overview.ActRequested += (_, act) =>
        {
            if (!ReferenceEquals(_allActs, overview) || !IsVisible || !EmbeddedEditor.CanNavigateWorkspace)
            {
                SyncVisibleDocumentSelection(overview);
                return;
            }
            var sourceId = checked((int)act.ContractId);
            if (!EmbeddedEditor.TryBindOverviewAct(_connectionString, sourceId, act.SourceName, act.Id))
            {
                SyncVisibleDocumentSelection(overview);
                return;
            }
            ClearPendingGroup();
            CloseEditorGroupReport(refresh: false);
            ActSourceCombo.SelectedValue = act.ContractId;
            NewActButton.IsEnabled = false;
        };
        overview.ActCommandRequested += (_, command) => _ = ExecuteTreeActCommandAsync(overview, command);
        overview.ReportRequested += (_, group) => ShowEditorGroupReport(group);
        overview.ReportRefreshStarting += (_, _) =>
        {
            if (!ReferenceEquals(_allActs, overview)) return;
            _pendingGroupSnapshotReady = false;
            SuspendEditorGroupReport();
        };
        overview.OverviewReadCompleted += (_, success) =>
        {
            if (!ReferenceEquals(_allActs, overview)) return;
            RefreshCreationSources(overview);
            if (_pendingGroupSelection is null) return;
            if (!success) { AbandonPendingGroup(); return; }
            _pendingGroupSnapshotReady = true;
            TryRestorePendingGroup();
        };
        overview.ReportInvalidated += (_, _) =>
        {
            if (!ReferenceEquals(_allActs, overview)) return;
            ClearPendingGroup();
            CloseEditorGroupReport(refresh: false);
            overview.SyncEditorSelection(EmbeddedEditor.SelectedActId);
        };
        overview.StateChanged += (_, _) =>
        {
            if (ReferenceEquals(_allActs, overview)) UpdateTreeCommandState();
        };
        overview.MutationCompleted += (_, _) =>
        {
            if (!ReferenceEquals(_allActs, overview) || !IsLoaded || !IsVisible || !ActsPage.IsVisible)
            {
                overview.DiscardMutationResult();
                return;
            }
            // Readback has finished and the mutation flag is released. Open the
            // confirmed destination instead of resetting to the old editor ID.
            if (overview.TryOpenMutationResult()) return;
            if (EditorGroupHost.Content is null)
            {
                overview.SyncEditorSelection(EmbeddedEditor.SelectedActId);
                EmbeddedEditor.RefreshOnTabReturn();
            }
        };
        _allActs = overview;
        overview.SyncEditorSelection(EmbeddedEditor.SelectedActId);
        AllActsHost.Content = overview;
        UpdateTreeCommandState();
    }

    private void CloseAllActs()
    {
        if (_allActs is not { } overview) return;
        _allActs = null;
        overview.Dispose();
        AllActsHost.Content = null;
        UpdateTreeCommandState();
    }

    // ------------------------------------------------------------------ режимы

    private void ActsMode_Checked(object sender, RoutedEventArgs e)
    {
        if (ActsPage is null) return;
        ShowMode("acts");
    }

    private void ProgressMode_Checked(object sender, RoutedEventArgs e)
    {
        if (ActsPage is null) return;
        ShowMode("progress");
    }

    private void ShowMode(string mode)
    {
        var progress = mode == "progress";
        if (progress && _ownedKs2Nonce is not null)
        {
            if (_allActs?.IsMutating == true || !EmbeddedEditor.TryCommitWorkspaceNavigation(commitQuantity: true) ||
                EmbeddedEditor.ScopedReadCursor is not { IsPartial: false } cursor ||
                (_ownedProgressEpoch is Guid expected && expected != cursor.ProtocolEpoch))
            {
                ActsMode.IsChecked = true;
                return;
            }
            _ownedProgressEpoch = cursor.ProtocolEpoch;
        }
        if (progress)
        {
            SuspendEditorGroupReport();
            _allActs?.CancelOverviewRead();
        }
        ActsPage.Visibility = progress ? Visibility.Collapsed : Visibility.Visible;
        SummaryPage.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        SummaryBarPanel.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        ApplyModeBarLayout();
        UpdateTreeCommandState();
        UpdateOwnedProgressPolling();
        if (progress && _bound && IsLoaded) _ = RefreshSummaryAsync();
        else if (!progress)
        {
            CancelSummaryRead();
            EnsureAllActs();
            _allActs?.RequestRefresh();
        }
    }

    // ------------------------------------------------------------------ сводная

    private void ResumeSummaryIfNeeded()
    {
        if (_bound && IsLoaded && IsVisible && SummaryPage.Visibility == Visibility.Visible &&
            _summaryCancellation is null)
            _ = RefreshSummaryAsync();
    }

    private void CancelSummaryRead()
    {
        _summaryExportCancellation?.Cancel();
        var cancelledVisit = ++_summaryVersion;
        var cancellation = _summaryCancellation;
        if (cancellation is not null && _ownedProgressBinding is { } binding && ReferenceEquals(cancellation, binding.Request))
        {
            // A synchronous binding callback may hide the page. Clear that
            // partial attempt only after its old UI phase has fully unwound.
            var readOwner = _readProgressExportOwner;
            binding.ClearWhenUnwound = () => cancelledVisit == _summaryVersion && _summaryCancellation is null &&
                _ownedProgressCursor is null && ReferenceEquals(readOwner, _readProgressExportOwner);
        }
        _summaryCancellation = null;
        cancellation?.Cancel();
    }

    private void InvalidateSummary()
    {
        CancelSummaryRead();
        ClearSummarySnapshot();
    }

    private bool ClearSummarySnapshot(Func<bool>? canContinue = null)
    {
        if (canContinue?.Invoke() == false) return false;
        _summaryRevision = "";
        _ownedProgressCursor = null;
        _ownedProgressKinds = null;
        _summary = null;
        _totals = null;
        _extras = Array.Empty<SqlServerActs.ExtraRow>();
        _summaryActs.Clear();
        _summaryAllRows = null;
        _summaryRestRows = null;
        _summaryPositionViews.Clear();
        if (SummaryGrid is not null) SummaryGrid.ItemsSource = null;
        if (canContinue?.Invoke() == false) return false;
        if (ExtraGrid is not null) ExtraGrid.ItemsSource = null;
        if (canContinue?.Invoke() == false) return false;
        if (ExtraBox is not null) ExtraBox.Visibility = Visibility.Collapsed;
        if (canContinue?.Invoke() == false) return false;
        ClearSummaryPresentation();
        return canContinue?.Invoke() != false;
    }

    private async Task RefreshSummaryAsync()
    {
        if (!_bound || !IsLoaded || !IsVisible || SummaryPage.Visibility != Visibility.Visible ||
            _summaryCancellation is not null) return;
        if (_ownedKs2Nonce is { } nonce)
        {
            await RefreshOwnedProgressAsync(nonce);
            return;
        }
        var knownRevision = _summary is null ? "" : _summaryRevision;
        _summaryExportCancellation?.Cancel();
        var version = ++_summaryVersion;
        using var cancellation = new CancellationTokenSource();
        _summaryCancellation = cancellation;
        var token = cancellation.Token;
        var connectionString = _connectionString;
        var contractId = _contractId;
        var cached = EmbeddedEditor.CaptureReadContext(connectionString, contractId);
        try
        {
            var (summary, extras, totals, revision) = await Task.Run(async () =>
            {
                using var conn = await SqlServerDatabase.OpenAsync(connectionString, token).ConfigureAwait(false);
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    var before = await SqlWriteClientAdmission.ReadLegacyRevisionAsync(conn, token).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(before) && before == knownRevision)
                        return (Sheet: (SqlServerActs.SummaryData?)null, Extra: (IReadOnlyList<SqlServerActs.ExtraRow>?)null,
                            Totals: (ContractTotals?)null, Revision: before);
                    var common = cached is not null && cached.Revision == before &&
                        !string.IsNullOrWhiteSpace(before) ? cached : null;
                    ContractTotals? totals;
                    TagRules? rules;
                    if (common is { Totals: not null, Rules: not null })
                        (totals, rules) = (common.Totals, common.Rules);
                    else (totals, rules) = Totals.ReadOneWithRules(conn, contractId, token);
                    var (sheet, extra) = SqlServerActs.SummaryWithExtras(conn, contractId, token,
                        common?.Acts, rules, totals?.Form);
                    var after = await SqlWriteClientAdmission.ReadLegacyRevisionAsync(conn, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (!string.IsNullOrEmpty(before) && before == after)
                        return (Sheet: (SqlServerActs.SummaryData?)sheet, Extra: (IReadOnlyList<SqlServerActs.ExtraRow>?)extra, Totals: totals, Revision: before);
                }
                throw new InvalidOperationException("Данные КС изменились во время чтения. Повторите загрузку.");
            }, token);
            if (token.IsCancellationRequested || version != _summaryVersion || !IsLoaded || !IsVisible ||
                contractId != _contractId ||
                connectionString != _connectionString || SummaryPage.Visibility != Visibility.Visible) return;
            if (summary is null)
            {
                StartupTrace.Mark("ks_progress_revision_hit");
                return;
            }
            PublishProgress(summary, extras!, totals, revision);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Navigation cancelled an independent read, not an act write.
        }
        catch (Exception ex)
        {
            if (version != _summaryVersion || !IsLoaded || !IsVisible) return;
            InvalidateSummary();
            MessageBox.Show(Window.GetWindow(this), "Ошибка сводной: " + ex.Message,
                "Сводная по выполнению", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (ReferenceEquals(_summaryCancellation, cancellation)) _summaryCancellation = null;
        }
    }

    private bool PublishProgress(SqlServerActs.SummaryData summary,
        IReadOnlyList<SqlServerActs.ExtraRow> extras, ContractTotals? totals, string revision, Func<bool>? canContinue = null, PreparedProgressRows? prepared = null)
    {
        if (!ClearSummarySnapshot(canContinue)) return false;
        _summary = summary;
        _extras = extras;
        _totals = totals;
        _summaryRevision = revision;
        if (prepared is not null)
        {
            _summaryPositionViews = prepared.Positions;
            if (prepared.OnlyRest) _summaryRestRows = prepared.Rows;
            else _summaryAllRows = prepared.Rows;
        }
        _summaryActs = summary.Acts.ToList();
        BuildSummaryColumns();
        if (canContinue?.Invoke() == false) return false;
        FillSummaryTiles();
        if (canContinue?.Invoke() == false) return false;
        ApplySummaryFilter();
        if (canContinue?.Invoke() == false) return false;
        BuildExtra();
        return canContinue?.Invoke() != false;
    }

    private void BuildSummaryColumns()
    {
        var ordered = _summaryActs.OrderBy(a => a.Date).ThenBy(a => a.Id).ToArray();
        var keys = ordered.Select(a => (a.Id, a.Number)).ToArray();
        if (SummaryGrid.Columns.Count == keys.Length + 9 && _summaryColumnKeys.SequenceEqual(keys))
        {
            // A mode change while the snapshot is being loaded must still
            // select the correct layout when the same columns are reused.
            ApplySummaryColumnProfile();
            return;
        }

        while (SummaryGrid.Columns.Count > 4)
            SummaryGrid.Columns.RemoveAt(4);
        foreach (var act in ordered)
        {
            // заголовок столбца — только номер акта (дата — в заголовке листа сводной)
            var column = new DataGridTextColumn
            {
                Header = "№ " + act.Number,
                Binding = new Binding(nameof(KsSummaryVm.PerAct))
                {
                    Converter = _qtyConverter,
                    ConverterParameter = act.Id,
                },
                Width = new DataGridLength(110),
                IsReadOnly = true,
                ElementStyle = (Style)FindResource("KsSummaryCenter"),
                HeaderStyle = (Style)FindResource("KsQuantityHeader"),
            };
            TableColumnMenu.SetStableId(column, "act-" + act.Id.ToString(CultureInfo.InvariantCulture));
            TableColumnMenu.SetFitDisplayPath(column, nameof(KsSummaryVm.PerAct));
            SummaryGrid.Columns.Add(column);
        }
        AddTextColumn("Сдано всего", nameof(KsSummaryVm.Done), 78);
        AddTextColumn("Остаток", nameof(KsSummaryVm.Left), 68);
        AddTextColumn("Цена за ед., ₽", nameof(KsSummaryVm.Price), 100, right: true, sortProperty: nameof(KsSummaryVm.PriceRaw));
        AddTextColumn("Σ Остаток, ₽", nameof(KsSummaryVm.LeftSum), 110, right: true, sortProperty: nameof(KsSummaryVm.LeftSumRaw));
        AddTextColumn("Выдано на объект", nameof(KsSummaryVm.Issued), 84);
        _summaryColumnKeys = keys;
        ApplySummaryColumnProfile();
    }

    private void AddTextColumn(string header, string property, double width, bool right = false, string? sortProperty = null)
    {
        var column = new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(property),
            SortMemberPath = sortProperty ?? property,
            Width = new DataGridLength(width),
            IsReadOnly = true,
            ElementStyle = (Style)FindResource(right ? "KsSummaryMoney" : "KsSummaryCenter"),
            HeaderStyle = (Style)FindResource(right ? "KsMoneyHeader" : "KsQuantityHeader"),
        };
        // The stored profile used the binding path (e.g. LeftSum), not the
        // caption. Keep it when the money sort path becomes numeric.
        TableColumnMenu.SetStableId(column, property);
        TableColumnMenu.SetFitDisplayPath(column, property);
        SummaryGrid.Columns.Add(column);
    }

    private static string QtyText(decimal v) => KsQuantityDisplay.Display(v);

    private sealed record PreparedProgressRows(bool OnlyRest, List<KsSummaryVm> Rows, Dictionary<long, KsSummaryVm> Positions);

    private static PreparedProgressRows PrepareProgressRows(SqlServerActs.SummaryData summary, bool onlyRest, CancellationToken token)
    {
        var positions = new Dictionary<long, KsSummaryVm>();
        return new(onlyRest, BuildSummaryRows(summary, onlyRest, positions, token), positions);
    }

    private List<KsSummaryVm> BuildSummaryRows(bool onlyRest) =>
        _summary is { } summary ? BuildSummaryRows(summary, onlyRest, _summaryPositionViews, default) : new();

    private static List<KsSummaryVm> BuildSummaryRows(SqlServerActs.SummaryData summary, bool onlyRest,
        Dictionary<long, KsSummaryVm> byId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<KsSummaryVm>();
        // One indexed projection for the current filter, preserving section order.
        foreach (var (system, sectionHeader, positions) in KsWorkspaceProjection.VisibleSummaryGroups(summary, onlyRest))
        {
            if (sectionHeader)
            {
                rows.Add(new KsSummaryVm { IsTop = true, Name = system.Name });
                continue;
            }
            rows.Add(new KsSummaryVm
            {
                IsTop = !system.IsSub,
                IsSub = system.IsSub,
                Name = (system.IsSub ? "      ↳  " : "") + system.Name,
            });
            foreach (var p in positions)
            {
                token.ThrowIfCancellationRequested();
                if (!byId.TryGetValue(p.PositionId, out var item))
                {
                    item = new KsSummaryVm
                    {
                        PositionId = p.PositionId,
                        Num = p.NumText,
                        Name = p.Name,
                        Unit = p.Unit,
                        Qty = QtyText(p.QtyByKp),
                        Done = p.Done == 0m ? "" : QtyText(p.Done),
                        Left = Math.Abs(p.Left) > 0.000000001m ? QtyText(p.Left) : "—",
                        Price = Money.Format(p.Price),
                        PriceRaw = p.Price,
                        LeftSumRaw = p.LeftSum,
                        LeftSum = Math.Abs(p.LeftSum) > 0.005m ? Money.Format(p.LeftSum) : "",
                        Issued = p.Issued == 0m ? "" : QtyText(p.Issued),
                        FullyClosed = Math.Abs(p.Left) <= 0.000001m,
                        LeftRaw = p.Left,
                        PerAct = p.PerAct,
                    };
                    byId.Add(p.PositionId, item);
                }
                rows.Add(item);
            }
        }
        return rows;
    }

    private void ApplySummaryFilter()
    {
        if (SummaryGrid is null || _summary is null) return;
        var rows = SummaryRestOnly.IsChecked == true
            ? (_summaryRestRows ??= BuildSummaryRows(true))
            : (_summaryAllRows ??= BuildSummaryRows(false));
        if (!ReferenceEquals(SummaryGrid.ItemsSource, rows))
        {
            var owner = _summary;
            SummaryGrid.ItemsSource = rows;
            if (ReferenceEquals(owner, _summary) && ReferenceEquals(SummaryGrid.ItemsSource, rows))
                ResetSummarySelection();
        }
    }

    private void SummaryRest_Changed(object sender, RoutedEventArgs e) => ApplySummaryFilter();

    private void FillSummaryTiles()
    {
        var totals = _totals;
        var acts = _summaryActs;
        if (totals is null) return;
        // прогресс по договору (acts.contract_progress): «Сдано» = только подписанные
        var matClosed = acts.Sum(a => a.Materials);
        var smrClosed = acts.Sum(a => a.Smr);
        var signed = acts.Where(a => a.Signed).Sum(a => a.Total);
        var pending = acts.Where(a => !a.Signed).Sum(a => a.Total);
        var total = totals.Total;
        decimal Pct(decimal part, decimal whole) =>
            whole == 0m ? 0m : decimal.Round(part / whole * 100m, 0, MidpointRounding.ToEven);
        SumMatValue.Text = $"{Money.Format(matClosed)}  ·  {Pct(matClosed, totals.Materials):0}%";
        SumSmrValue.Text = $"{Money.Format(smrClosed)}  ·  {Pct(smrClosed, totals.Smr):0}%";
        SumTotalValue.Text = $"{Money.Format(signed)}  ·  {Pct(signed, total):0}%";
        SumTotalCaption.Text = "Всего сдано";
        SumPendingValue.Text = Money.Format(pending);
        var drafts = acts.Where(a => !a.Signed)
            .Select(a => $"КС-2 №{a.Number}: {Money.Format(a.Total)} ₽").ToList();
        SumPendingValue.ToolTip = drafts.Count > 0 ? string.Join("\n", drafts) : "Нет неподписанных актов";

        // суммы вне сметы показываются отдельно, плитки договора — только по смете
        var extraSigned = decimal.Round(_extras.Sum(r => r.SignedSum), 2);
        var extraDraft = decimal.Round(_extras.Sum(r => r.DraftSum), 2);
        var contractSigned = decimal.Round(signed - extraSigned, 2);
        var contractLeft = decimal.Round(total - contractSigned - pending, 2);
        SumTotalCaption.Text = "Сдано по смете";
        SumTotalValue.Text = $"{Money.Format(contractSigned)}  ·  " +
            $"{(total == 0m ? 0m : decimal.Round(contractSigned / total * 100m, 0, MidpointRounding.ToEven)):0}%";
        SumLeftValue.Text = Money.Format(contractLeft);
        SumExtraCaption.Text = "Вне сметы (подписано)";
        SumExtraValue.Text = Money.Format(extraSigned);
        SumExtraValue.ToolTip = $"Черновики: {Money.Format(extraDraft)}";
        SumAllValue.Text = Money.Format(signed);
        SumAllValue.ToolTip = $"По смете {Money.Format(contractSigned)} + вне сметы {Money.Format(extraSigned)}; " +
            $"черновики {Money.Format(pending)}";
        ExtrasTilesPanel.Visibility = _extras.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildExtra()
    {
        var rows = new List<KsExtraVm>();
        var extras = _extras;
        foreach (var r in extras)
        {
            var price = r.Price is decimal p ? Money.Format(p)
                : (r.Lines.Count > 0 ? "разные" : "");
            rows.Add(new KsExtraVm
            {
                System = r.System,
                Name = r.Name,
                Unit = r.Unit,
                SignedQty = r.SignedQty == 0m ? "" : QtyText(r.SignedQty),
                DraftQty = r.DraftQty == 0m ? "" : QtyText(r.DraftQty),
                Price = price,
                Amount = Money.Format(r.Amount),
                ActStatus = string.Join(", ", r.Acts),
            });
            if (r.Lines.Count > 1)
            {
                foreach (var line in r.Lines)
                    rows.Add(new KsExtraVm
                    {
                        Unit = r.Unit,
                        SignedQty = line.Signed && line.Qty != 0m ? QtyText(line.Qty) : "",
                        DraftQty = !line.Signed && line.Qty != 0m ? QtyText(line.Qty) : "",
                        Price = Money.Format(line.Price),
                        Amount = Money.Format(line.Amount),
                        ActStatus = line.Act,
                        Muted = !line.Signed,
                        IsChild = true,
                    });
            }
        }
        var totals = _totals;
        if (rows.Count > 0 && totals is not null)
        {
            var signedSum = decimal.Round(extras.Sum(r => r.SignedSum), 2);
            var draftSum = decimal.Round(extras.Sum(r => r.DraftSum), 2);
            var signed = _summaryActs.Where(a => a.Signed).Sum(a => a.Total);
            var pending = _summaryActs.Where(a => !a.Signed).Sum(a => a.Total);
            rows.Add(new KsExtraVm
            {
                Name = "Итого вне сметы",
                Amount = Money.Format(decimal.Round(signedSum + draftSum, 2)),
                ActStatus = $"подписано {Money.Format(signedSum)} · черновики {Money.Format(draftSum)}",
                Bold = true,
            });
            rows.Add(new KsExtraVm
            {
                Name = "Всего с учётом вне сметы",
                Amount = Money.Format(signed),
                ActStatus = $"черновики {Money.Format(pending)}",
                Bold = true,
            });
        }
        ExtraBox.Header = $"Вне подписанной сметы ({extras.Count})";
        ExtraBox.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExtraGrid.ItemsSource = rows;
    }


}
