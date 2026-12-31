using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

/// <summary>Строка окна «Закупки» — отображение строки закупки.</summary>
public sealed class ProcurementPreviewRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    internal SqlServerProcurement.BuyRow? SnapshotRow { get; set; }
    internal ProcurementPreviewRow CopyForFilter()
    {
        var copy = (ProcurementPreviewRow)MemberwiseClone();
        copy.PropertyChanged = null;
        return copy;
    }

    internal void ApplyInlinePreview(ProcurementPreviewRow next)
    {
        SnapshotRow = next.SnapshotRow;
        Supplier = next.Supplier;
        Stage = next.Stage;
        Source = next.Source;
        StatusLabel = next.StatusLabel;
        StatusCode = next.StatusCode;
        OrderRef = next.OrderRef;
        CostPrice = next.CostPrice;
        CostValue = next.CostValue;
        DueDate = next.DueDate;
        DueOn = next.DueOn;
        Note = next.Note;
        Flags = next.Flags;
        FlagItems = next.FlagItems;
        RowBackground = next.RowBackground;
        RemainingText = next.RemainingText;
        MarginText = next.MarginText;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
    public long PositionId { get; init; }
    public long SystemId { get; init; }
    public long? ParentSystemId { get; init; }
    internal SqlServerProcurement.BuyRowStructure SnapshotStructure { get; init; }
    public string SystemName { get; init; } = "";
    public string Source { get; set; } = "buy";
    public string StatusLabel { get; set; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public string Qty { get; init; } = "";
    public string Price { get; init; } = "";
    public string Received { get; init; } = "";
    public string Issued { get; init; } = "";
    public string Supplier { get; set; } = "";
    public string SupplierTooltip => Source == "shop"
        ? (string.IsNullOrWhiteSpace(Supplier) ? "Изготовление в нашем цеху" : Supplier + "\nИзготовление в нашем цеху")
        : Supplier;
    public string Stage { get; set; } = "";
    public string StageLabel
    {
        get
        {
            var label = SqlServerProcurement.StatusLabel(Stage);
            return string.IsNullOrWhiteSpace(label) ? Stage : label;
        }
    }
    public string StatusCode { get; set; } = "";
    public string OrderRef { get; set; } = "";
    public string InvoiceRef { get; set; } = "";
    public string CostPrice { get; set; } = "";
    public string DueDate { get; set; } = "";
    public string Replacement { get; set; } = "";
    public string Note { get; set; } = "";
    public string Flags { get; set; } = "";
    public IReadOnlyList<string> FlagItems { get; set; } = Array.Empty<string>();
    public string RowBackground { get; set; } = "White";
    public bool Work { get; init; }
    public bool OutOfKp { get; init; }
    public string BuyName { get; init; } = "";
    public decimal QuantityValue { get; init; }
    public decimal? CostValue { get; set; }
    public DateTime? LastIssueDate { get; init; }
    public int OriginalIndex { get; init; }
    public string GroupLabel { get; set; } = "";
    public string GroupTitle { get; set; } = "";
    public string GroupNumber { get; set; } = "";
    public string GroupDisplayNumber { get; set; } = "";
    public string GroupIdentity { get; set; } = "";
    public string GroupBackground => ParentSystemId is not null &&
        GroupIdentity.StartsWith("system:", StringComparison.Ordinal) ? "#E8F5FC" : "#F1F4F9";
    public string EstimateName { get; init; } = "";
    public string NameTooltip => (BuyName == EstimateName ? BuyName : BuyName + "\nВ смете: " + EstimateName) + (Flags.Length > 0 ? "\n⚠ " + Flags : "");
    public bool HasProblem => FlagItems.Count > 0;
    public bool HasBuyName => BuyName != EstimateName;
    public decimal ReceivedValue { get; init; }
    public decimal IssuedValue { get; init; }
    public DateTime? DueOn { get; set; }
    public string ExpectedCaption => ProcurementDisplay.ExpectedCaption(DueOn, DateTime.Today);
    public string ExpectedState => ProcurementDisplay.ExpectedState(DueOn, StatusCode, DateTime.Today);
    public ProcurementBadgeLook StatusBadge => ProcurementBadgePalette.Status(StatusCode);
    public ProcurementBadgeLook DueBadge => ProcurementBadgePalette.Due(ExpectedState);
    public string DueTooltip => ProcurementDisplay.ExpectedTooltip(DueOn, StatusCode, DateTime.Today);
    public string RowNumber { get; set; } = "";
    public bool IsSub { get; init; }
    public string StageChoice => string.IsNullOrEmpty(Stage) || Stage == "plan" ? "none" : Stage;
    public string RemainingText { get; set; } = "";
    public string IssueDateText => LastIssueDate?.ToString("dd.MM.yyyy") ?? "";
    public DateTime? PaidDate { get; init; }
    public string Responsible { get; init; } = "";
    public bool DirectToSite { get; init; }
    public string OrderCaption => ProcurementDisplay.OrderCaption(OrderRef, InvoiceRef, PaidDate);
    public string NoteCaption => ProcurementDisplay.NoteCaption(Note, Replacement);
    public string MarginText { get; set; } = "";
}

public sealed class ProcurementSystemFilterChoice
{
    public long Id { get; init; }
    public string Label { get; init; } = "";
    public bool IsSelected { get; set; }
}

public sealed record ProcurementSupplierFilterChoice(string Label, string? Key);

/// <summary>
/// «Закупки — контроль оборудования» (proc_view.py, ядро procurement.py): по строкам
/// КП — производный статус, поставщик, этап (заказано/счёт/оплачено/по факту…),
/// заявка/счёт, закупочная цена, срок, замена, примечание, пришло/выдано.
/// Движения (пришло/выдано/возвраты) — следующий блок.
/// </summary>
public partial class ProcurementPane : UserControl
{
    private readonly string _connectionString;
    private readonly int _contractId;
    private string _revision = "";
    private CellWriteBaseline? _buyWriteBaseline;
    private string _buyWriteBaselineRevision = "";
    private CellWriteBaseline? BuyBaselineAt(string revision) =>
        _buyWriteBaselineRevision == revision && _buyWriteBaseline?.ContractId == _contractId
            ? _buyWriteBaseline : null;
    // Mutable WPF bindings can change a row even before an edit is committed.
    // Only a full authoritative publication clears this conservative guard.
    private bool _buySnapshotMayReuse;
    private List<ProcurementPreviewRow> _allRows = new();
    private string _activeCategory = "all";
    private bool _categoryRefreshPending, _categoryDispatchQueued;
    private readonly HashSet<long> _selectedSystemIds = new();
    private bool _rebuildingScopeFilters;
    private bool _batchBusy;
    private int _historyLoadToken;
    private int _reloadGeneration;
    private int _attachmentGeneration;
    private bool _needsReloadAfterAttach = true;
    private string _historyRevision = "";
    private List<SqlServerProcurement.SystemChoice> _allSystems = new();
    private List<ProcurementSystemFilterChoice> _systemChoices = new();
    private bool _openOnly, _missingCost, _showMoney;
    private string _viewMode = "kp";
    private string _viewSort = "kp";
    public sealed record ViewChoice(string Code, string Label);
    public IReadOnlyList<ViewChoice> ViewModes { get; } =
        ProcurementViewPlanner.Modes.Select(m => new ViewChoice(m.Code, m.Label)).ToArray();
    public IReadOnlyList<ViewChoice> ViewSorts { get; } =
        ProcurementViewPlanner.Sorts.Select(m => new ViewChoice(m.Code, m.Label)).ToArray();

    public sealed record StageOption(string Code, string Label);
    public IReadOnlyList<StageOption> StageOptions { get; } =
        new[]
        {
            new StageOption("none", "Не заказано"),
            new StageOption("ordered", "Заказано"),
            new StageOption("shop_queued", "Заявка в цех"),
            new StageOption("shop_work", "В изготовлении (цех)"),
            new StageOption("invoice", "Счёт получен"),
            new StageOption("paid", "Оплачено"),
            new StageOption("fact", "По факту / монтажники"),
            new StageOption("skip", "Не заказываем"),
        };

    public ProcurementPane(string connectionString, int contractId, string title)
        : this(connectionString, contractId, title, null) { }

    private readonly SqlWriteFeedCursor? _scopedBuyLaunchCursor;
    private readonly Func<bool>? _legacyBuyAdmission;
    private bool LegacyBuyAdmissionCurrent => _scopedBuyNonce is null && (_legacyBuyAdmission?.Invoke() ?? true);
    private bool BuyReadAdmissionCurrent => _scopedBuyNonce is not null || LegacyBuyAdmissionCurrent;

    internal ProcurementPane(string connectionString, int contractId, string title, string? scopedNonce,
        SqlWriteFeedCursor? displayed = null, Func<bool>? legacyAdmission = null,
        int reportObjectId = 0, Func<SqlWriteFeedCursor?>? scopedReportOwner = null)
    {
        _legacyBuyAdmission = legacyAdmission;
        _buyReportObjectId = reportObjectId;
        _scopedBuyReportOwner = scopedReportOwner;
        if (scopedNonce is not null)
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, scopedNonce);
        _scopedBuyNonce = scopedNonce;
        _scopedBuyLaunchCursor = displayed;
        _connectionString = connectionString;
        _contractId = contractId;
        InitializeComponent();
        if (scopedNonce is not null)
        {
            System.Windows.Automation.AutomationProperties.SetName(MovementDeleteButton, "Отменить свой приход…");
            MovementDeleteButton.ToolTip = "Отменить свой последний подтверждённый приход…";
            ReplacementDetail.TextChanged += (_, _) => RequestOwnHistoryToolbarUpdate();
            ResponsibleDetail.TextChanged += (_, _) => RequestOwnHistoryToolbarUpdate();
            DirectDetail.Checked += (_, _) => RequestOwnHistoryToolbarUpdate();
            DirectDetail.Unchecked += (_, _) => RequestOwnHistoryToolbarUpdate();
        }
        BuyGrid.PreviewKeyDown += BuyGrid_OrderShortcut;

        Loaded += (_, _) => ResumeVisibleBuyReads();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) ResumeVisibleBuyReads();
            else SuspendBuyReads();
            RequestOwnHistoryToolbarUpdate();
        };
        Unloaded += (_, _) =>
        {
            CaptureUnfinishedBuyEditor();
            ++_attachmentGeneration;
            ++_reloadGeneration;
            SuspendBuyReads();
            ++_buyViewportGeneration;
            _revision = _historyRevision = "";
            _scopedBuySnapshot = null;
            _snapshotCanWrite = false;
            _buySnapshotMayReuse = false;
            _categoryDispatchQueued = false;
            _needsReloadAfterAttach = true;
        };
    }

    // Only the revision of the successfully applied screen snapshot can authorize a write.
    private bool _snapshotCanWrite;
    private bool CanStartReadOperation => LegacyBuyAdmissionCurrent && IsLoaded && IsVisible && IsEnabled && !_batchBusy && !_buyFilterPending &&
        !_needsReloadAfterAttach && _snapshotDay == DateTime.Today && !string.IsNullOrWhiteSpace(_revision);
    private bool CanStartOperation => CanStartReadOperation && _snapshotCanWrite;
    internal bool HasCacheActivity => _batchBusy || _pendingScopedBuy is not null ||
        BuyGrid is not null && GridEditInteraction.HasLayoutBlockingEdit(BuyGrid);

    // Closing must never commit a grid cell or dispatch an unknown write.
    // The operator can finish/cancel input in the still-live window, or use
    // the existing explicit journal reconciliation command.
    internal bool TryAllowStandaloneClose()
    {
        if (HasPendingScopedBuyOutcome)
        {
            SetStatus("Запись закупок ещё не сверена. Дождитесь завершения или используйте «Сверить запись закупок».");
            return false;
        }
        if (HasCacheActivity || _buyCellSession is not null || _buyEditSnapshot is not null ||
            HasUnsubmittedBuyDetails())
        {
            SetStatus("Завершите или отмените ввод и дождитесь сверки перед закрытием закупок.");
            return false;
        }
        return true;
    }

    private sealed class OperationLease : IDisposable
    {
        private readonly ProcurementPane _owner;
        private readonly int _attachment;
        private readonly int _generation;
        private readonly List<ProcurementPreviewRow> _rows;
        private readonly ProcurementPreviewRow[] _selection;
        private readonly object? _primary;
        private readonly bool _hadSelection;
        private bool _writeStarted;
        public string Revision { get; }
        public CellWriteBaseline? WriteBaseline { get; }
        public OperationLease(ProcurementPane owner, string revision)
        {
            _owner = owner;
            _attachment = owner._attachmentGeneration;
            _generation = owner._reloadGeneration;
            _rows = owner._allRows;
            _selection = GridSelectionScope.Rows(owner.BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
            _primary = GridSelectionScope.Primary(owner.BuyGrid);
            _hadSelection = GridSelectionScope.HasSelection(owner.BuyGrid);
            Revision = revision;
            WriteBaseline = owner.BuyBaselineAt(revision);
        }
        public bool IsCurrent() => !_writeStarted && _owner.LegacyBuyAdmissionCurrent && _owner.IsLoaded && _owner.IsVisible &&
            _owner._batchBusy && !_owner._needsReloadAfterAttach &&
            _owner._snapshotDay == DateTime.Today &&
            _attachment == _owner._attachmentGeneration && _generation == _owner._reloadGeneration &&
            ReferenceEquals(_rows, _owner._allRows) && _owner._revision == Revision &&
            ReferenceEquals(_primary, GridSelectionScope.Primary(_owner.BuyGrid)) &&
            _hadSelection == GridSelectionScope.HasSelection(_owner.BuyGrid) &&
            (!_hadSelection || _selection.Length > 0) &&
            GridSelectionScope.Rows(_owner.BuyGrid).Length == _selection.Length &&
            GridSelectionScope.Rows(_owner.BuyGrid).OfType<ProcurementPreviewRow>()
                .SequenceEqual(_selection, ReferenceEqualityComparer.Instance);

        public string BeginWrite()
        {
            if (!IsCurrent() || !_owner._snapshotCanWrite)
                throw new InvalidOperationException("Снимок закупок или право записи изменились. Запись не начата.");
            _writeStarted = true;
            // Never attach a returned/new revision to an old grid, even on failure.
            _owner._revision = "";
            _owner.CancelMovementHistory();
            return Revision;
        }
        public void Dispose()
        {
            _owner._batchBusy = false;
            _owner.IsEnabled = true;
            if (!_owner.IsLoaded) return;
            _owner.UpdateHistoryButtons();
            if (_owner._categoryRefreshPending) _owner.QueueCategoryRefresh(finishEdit: false);
            if (_owner._needsReloadAfterAttach && _attachment != _owner._attachmentGeneration)
                _ = _owner.TryReloadAsync();
        }
    }

    private OperationLease? TryBeginOperation(bool deferDisable = false, bool readOnly = false)
    {
        if (!(readOnly ? CanStartReadOperation : CanStartOperation))
        {
            if (_buyFilterPending) { SetStatus("Применяется фильтр закупок…"); return null; }
            if (!_batchBusy) SetStatus(CanStartReadOperation
                ? "Документ доступен только для чтения."
                : "Данные закупок не подтверждены. Нажмите «Обновить».");
            return null;
        }
        // Reserve synchronously, before a modal dialog or any await.
        _batchBusy = true;
        var lease = new OperationLease(this, _revision);
        if (!deferDisable) IsEnabled = false;
        return lease;
    }

    private async Task<bool> CheckPreviewRevisionAsync(OperationLease operation, string revision)
    {
        if (operation.IsCurrent() && revision == operation.Revision && revision.Length != 0) return true;
        _revision = "";
        SetStatus("Закупки изменены другим сотрудником. Данные перечитываются; повторите действие.");
        await TryReloadAsync(preserveStatus: true);
        return false;
    }

    private static ProcurementPreviewRow BuildBuyPreview(SqlServerProcurement.BuyRow row,
        string rowNumber, string groupNumber, int originalIndex)
    {
        string Q(decimal v) => ProcurementDisplay.Quantity(v);
        var buyName = string.IsNullOrWhiteSpace(row.PurchaseName) ? row.Name : row.PurchaseName;
        return new ProcurementPreviewRow
        {
            SnapshotRow = row,
            PositionId = row.PositionId,
            SystemId = row.SystemId,
            ParentSystemId = row.ParentSystemId,
            SnapshotStructure = row.Structure,
            SystemName = row.SystemName,
            Source = row.Source,
            StatusLabel = row.StatusLabel,
            StatusCode = row.Status,
            Name = (row.OutOfKp ? "«вне КП» " : "") + buyName,
            RowNumber = rowNumber,
            GroupNumber = groupNumber,
            IsSub = row.ParentPositionId is not null,
            PaidDate = row.PaidDate,
            EstimateName = row.Name,
            ReceivedValue = row.Received,
            IssuedValue = row.Issued,
            DueOn = row.DueDate,
            Responsible = row.Responsible,
            DirectToSite = row.DirectToSite,
            RemainingText = ProcurementDisplay.Remaining(row.Qty, row.Issued, row.Status, CultureInfo.GetCultureInfo("ru-RU")),
            MarginText = row.CostPrice is decimal cost && row.ParentPositionId is null && !row.OutOfKp && row.Price != 0m ? Money.Format((row.Price - cost) * row.Qty) : "",
            Unit = row.Unit,
            Qty = Q(row.Qty),
            Price = row.Price == 0m ? "—" : Money.Format(row.Price),
            Received = row.Received == 0m ? "" : Q(row.Received),
            Issued = row.Issued == 0m ? "" : Q(row.Issued),
            Supplier = row.Supplier ?? "",
            Stage = row.Stage,
            OrderRef = row.OrderRef,
            InvoiceRef = row.InvoiceRef,
            CostPrice = row.CostPrice is null ? "" : Num(row.CostPrice.Value),
            DueDate = row.DueDate is null ? "" : row.DueDate.Value.ToString("dd.MM.yyyy"),
            Replacement = row.Replacement,
            Note = row.Note,
            Flags = string.Join("; ", row.Flags),
            FlagItems = row.Flags,
            RowBackground = row.StatusBg,
            Work = row.Work,
            OutOfKp = row.OutOfKp,
            BuyName = buyName,
            QuantityValue = row.Qty,
            CostValue = row.CostPrice,
            LastIssueDate = row.LastIssueDate,
            OriginalIndex = originalIndex,
        };
    }

    private void RebuildScopeFilters()
    {
        // Python proc_view.py:load keeps the selected supplier and selected
        // system IDs across reload; choices come only from this contract.
        var previouslySelectedSupplier =
            (ProcurementSupplierFilter.SelectedItem as ProcurementSupplierFilterChoice)?.Key;
        _rebuildingScopeFilters = true;
        try
        {
            // Include empty parent systems: they are selectable in Python's SystemPicker.
            var systems = _allSystems.OrderBy(x => x.Order).ThenBy(x => x.Id).ToList();
            _selectedSystemIds.IntersectWith(systems.Select(row => row.Id));
            var duplicateNames = systems
                .GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _systemChoices = systems.Select(row => new ProcurementSystemFilterChoice
                {
                    Id = row.Id,
                    Label = duplicateNames.Contains(row.Name)
                        ? $"{row.Name} · #{row.Id}" : row.Name,
                    IsSelected = _selectedSystemIds.Contains(row.Id),
                }).ToList();
            RebuildVisibleSystemChoices();

            var suppliers = _allRows.Select(row => row.Supplier.Trim())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
            var choices = new List<ProcurementSupplierFilterChoice>
            {
                new("Все поставщики", null),
                new("(не указан)", ""),
            };
            choices.AddRange(suppliers.Select(name => new ProcurementSupplierFilterChoice(name, name)));
            if (ProcurementSupplierFilter.ItemsSource is not IEnumerable<ProcurementSupplierFilterChoice> existing ||
                !existing.SequenceEqual(choices) || ProcurementSupplierFilter.SelectedItem is null)
            {
                ProcurementSupplierFilter.ItemsSource = choices;
                ProcurementSupplierFilter.SelectedItem = choices.FirstOrDefault(choice =>
                    string.Equals(choice.Key, previouslySelectedSupplier, StringComparison.Ordinal))
                    ?? choices[0];
            }
        }
        finally
        {
            _rebuildingScopeFilters = false;
        }
        UpdateSystemFilterTitle();
    }

    private void RebuildVisibleSystemChoices()
    {
        if (ProcurementSystemItems is null) return;
        var query = ProcurementSystemSearch?.Text.Trim() ?? "";
        var visible = _systemChoices.Where(choice => query.Length == 0 ||
                choice.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (ProcurementSystemItems.ItemsSource is IEnumerable<ProcurementSystemFilterChoice> existing &&
            existing.Select(choice => (choice.Id, choice.Label, choice.IsSelected)).SequenceEqual(
                visible.Select(choice => (choice.Id, choice.Label, _selectedSystemIds.Contains(choice.Id)))))
            return;
        ProcurementSystemItems.ItemsSource = visible.Select(choice => new ProcurementSystemFilterChoice
        {
            Id = choice.Id, Label = choice.Label,
            IsSelected = _selectedSystemIds.Contains(choice.Id),
        }).ToList();
    }

    private void ProcurementSystemSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _rebuildingScopeFilters = true;
        try { RebuildVisibleSystemChoices(); }
        finally { _rebuildingScopeFilters = false; }
    }

    private void UpdateSystemFilterTitle()
    {
        var selected = _systemChoices.Where(choice => _selectedSystemIds.Contains(choice.Id))
            .Select(choice => choice.Label).ToList();
        ProcurementSystemToggle.Content = selected.Count switch
        {
            0 => "Все системы",
            1 => selected[0],
            2 => string.Join(", ", selected),
            _ => $"Систем: {selected.Count}",
        };
        ProcurementSystemToggle.Tag = selected.Count > 0 ? "filtered" : null;
        ProcurementSystemToggle.ToolTip = selected.Count == 0
            ? "Показать только выбранные системы (можно несколько)"
            : string.Join(", ", selected);
    }

    private void ProcurementSystem_CheckChanged(object sender, RoutedEventArgs e)
    {
        if (_rebuildingScopeFilters || sender is not CheckBox { Tag: long id } box)
            return;
        var changed = box.IsChecked == true
            ? _selectedSystemIds.Add(id) : _selectedSystemIds.Remove(id);
        if (!changed) return;
        UpdateSystemFilterTitle();
        RequestBuyFilter();
    }

    private void ProcurementSystemsClear_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSystemIds.Count == 0) return;
        _selectedSystemIds.Clear();
        _rebuildingScopeFilters = true;
        try { RebuildVisibleSystemChoices(); }
        finally { _rebuildingScopeFilters = false; }
        UpdateSystemFilterTitle();
        RequestBuyFilter();
    }

    private void ProcurementSupplier_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_rebuildingScopeFilters) RequestBuyFilter();
    }

    private void UpdateCategoryCounts()
    {
        // Python proc_view.py:_show_chips lists counts. These reflect the
        // loaded SQL rows and remain stable when another filter is selected.
        static void SetChip(RadioButton button, string label, int count) =>
            button.Content = count > 0 ? $"{label} · {count}" : label;

        var counts = ProcurementViewFilter.CountCategories(_allRows.Select(row =>
            (row.StatusCode, row.Work, (IReadOnlyList<string>)row.FlagItems, row.Source)));
        SetChip(ProcFilterAll, "Все", counts.All);
        SetChip(ProcFilterNone, "Не заказано", counts.None);
        SetChip(ProcFilterWork, "В работе", counts.Work);
        SetChip(ProcFilterLate, "Просрочено", counts.Late);
        SetChip(ProcFilterShop, "Цех", counts.Shop);
        SetChip(ProcFilterStock, "На складе", counts.Stock);
        ProcFilterIssued.Content = $"Выдано · {counts.Issued} из {counts.All}";
        SetChip(ProcFilterProblem, "Проблемы", counts.Problem);
        ProcFilterLate.Visibility = counts.Late > 0 || _activeCategory == "late" ? Visibility.Visible : Visibility.Collapsed;
        ProcFilterShop.Visibility = counts.Shop > 0 || _activeCategory == "shop" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ProcurementCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string category }) return;
        // Click also fires for an already checked radio. Keep the requested
        // category even while a cell commit temporarily prevents rebuilding.
        _activeCategory = category;
        _categoryRefreshPending = true;
        QueueCategoryRefresh(finishEdit: true);
    }

    private void BuyGrid_RowEditEnding(object sender, DataGridRowEditEndingEventArgs e)
    {
        if (_categoryRefreshPending) QueueCategoryRefresh(finishEdit: false);
    }

    private void QueueCategoryRefresh(bool finishEdit)
    {
        if (_categoryDispatchQueued) return;
        _categoryDispatchQueued = true;
        var attachment = _attachmentGeneration;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            _categoryDispatchQueued = false;
            if (!IsLoaded || attachment != _attachmentGeneration || !_categoryRefreshPending || _batchBusy) return;
            if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
            {
                if (!finishEdit) return;
                if (!BuyGrid.CommitEdit(DataGridEditingUnit.Cell, true))
                {
                    SetStatus("Завершите редактирование ячейки. Выбранный фильтр будет применён после сохранения.");
                    return;
                }
                // A real cell change starts an operation that owns row commit
                // and authoritative readback. Do not commit twice or replace its view.
                if (_batchBusy || GridEditInteraction.EditingCellContent(BuyGrid) is not null) return;
                if (!BuyGrid.CommitEdit(DataGridEditingUnit.Row, true))
                {
                    SetStatus("Завершите редактирование строки. Выбранный фильтр будет применён после сохранения.");
                    return;
                }
            }
            RequestBuyFilter();
        }));
    }

    private void ProcurementSelectGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CollectionViewGroup group }) return;
        // A group can contain thousands of positions. Publish history and
        // selection controls once, not for each individual SelectedItems event.
        _restoringBuySelection = true;
        try
        {
            if (!GridSelectionScope.SelectRows(BuyGrid, group.Items.OfType<ProcurementPreviewRow>())) return;
        }
        finally { _restoringBuySelection = false; }
        PublishBuySelection();
        SetStatus("");
    }

    private bool _buySelectionQueued;
    private bool _buySelectionNeedsResume;
    private long _buySelectionRequest;
    private long _scopedBuySelectionVersion;
    private ProcurementPreviewRow? _detailTarget;
    private (string Replacement, string Responsible, bool Direct)? _publishedBuyDetailInput;

    private (string Replacement, string Responsible, bool Direct) ReadBuyDetailInput() =>
        (ReplacementDetail.Text, ResponsibleDetail.Text, DirectDetail.IsChecked == true);

    private void BuyGrid_SelectionChanged(object sender, SelectedCellsChangedEventArgs e)
    {
        if (_scopedBuyNonce is not null) ++_scopedBuySelectionVersion;
        if (_restoringBuySelection || _buySelectionQueued) return;
        QueueBuySelection();
    }

    private void QueueBuySelection()
    {
        if (!IsLoaded || !IsVisible)
        {
            _buySelectionNeedsResume = true;
            return;
        }
        if (_buySelectionQueued) return;
        _buySelectionQueued = true;
        var request = ++_buySelectionRequest;
        var attachment = _attachmentGeneration;
        var visit = _controlExportVisibilityGeneration;
        // Reserve ownership before a synchronous button callback can reenter.
        if (SaveDetailButton is not null) SaveDetailButton.IsEnabled = false;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (_buySelectionQueued && request == _buySelectionRequest &&
                IsLoaded && IsVisible &&
                attachment == _attachmentGeneration && visit == _controlExportVisibilityGeneration)
                PublishBuySelection();
        }));
    }

    private void PublishBuySelection() => PublishBuySelectionCore(loadHistory: true);

    private void PublishBuySelectionCore(bool loadHistory)
    {
        if (_restoringBuySelection || ProcurementSelectionText is null || BuyGrid is null) return;
        _buySelectionQueued = false;
        _buySelectionNeedsResume = true;
        if (!IsLoaded || !IsVisible || !BuyReadAdmissionCurrent) return;
        var request = ++_buySelectionRequest;
        var attachment = _attachmentGeneration;
        var visit = _controlExportVisibilityGeneration;
        var reload = _reloadGeneration;
        var source = BuyGrid.ItemsSource;
        bool SelectionVisitCurrent() => request == _buySelectionRequest &&
            IsLoaded && IsVisible && BuyReadAdmissionCurrent &&
            attachment == _attachmentGeneration && visit == _controlExportVisibilityGeneration &&
            reload == _reloadGeneration && ReferenceEquals(source, BuyGrid.ItemsSource);

        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        var count = selected.Length;
        ProcurementSelectionText.Text = count > 0 ? $"Выделено: {count} →" : "Выделите строки →";
        if (!SelectionVisitCurrent()) return;
        ProcurementSelectionText.Tag = count > 0 ? "selected" : null;
        if (!SelectionVisitCurrent()) return;
        var canChangeSelection = _snapshotCanWrite && _buyCellSession is null && CurrentBuyingSelection(selected);
        if (ProcurementSupplierButton is not null) ProcurementSupplierButton.IsEnabled = canChangeSelection;
        if (!SelectionVisitCurrent()) return;
        if (ProcurementStatusButton is not null) ProcurementStatusButton.IsEnabled = canChangeSelection;
        if (!SelectionVisitCurrent()) return;
        UpdateScopedSupplierButton();
        if (!SelectionVisitCurrent()) return;
        // Loading is lazy. Rebinding other rows in a proved complete feed
        // must not clear the same selected row's already displayed history.
        var row = count == 1 ? selected[0] : null;
        var retainFeedHistory = row is not null && ReferenceEquals(row, _buyFeedRetainedHistoryRow) &&
            ReferenceEquals(row, _publishedMovementHistoryRow);
        if (!retainFeedHistory)
        {
            CancelMovementHistory();
            if (!SelectionVisitCurrent()) return;
            if (MovementEditButton is not null) MovementEditButton.IsEnabled = false;
            if (!SelectionVisitCurrent()) return;
            if (MovementDeleteButton is not null) MovementDeleteButton.IsEnabled = false;
            if (!SelectionVisitCurrent()) return;
            if (MovementHistoryGrid is not null) MovementHistoryGrid.ItemsSource = null;
            if (!SelectionVisitCurrent()) return;
        }
        if (MovementHistoryExpander is not null)
            MovementHistoryExpander.Header = row is null
                ? "Движение и замена — выберите одну позицию"
                : $"Движение и замена: {row.BuyName}";
        if (!SelectionVisitCurrent()) return;
        if (!retainFeedHistory && MovementDetailsText is not null)
            MovementDetailsText.Text = row is null
                ? "Выберите одну строку закупки для просмотра истории."
                : $"По КП: {row.Qty} {row.Unit} · пришло {row.Received} · выдано {row.Issued}";
        if (!SelectionVisitCurrent()) return;
        // A regroup/filter or selection coalescing can republish the same
        // live row. It does not authorize replacing an unsaved detail draft.
        var retainDetailInput = _scopedBuyNonce is not null && row is not null &&
            ReferenceEquals(row, _detailTarget) && HasUnsubmittedBuyDetails();
        if (!retainDetailInput)
        {
            _detailTarget = null;
            _publishedBuyDetailInput = null;
            if (ReplacementDetail is not null)
            {
                ReplacementDetail.Text = row?.Replacement ?? "";
                if (!SelectionVisitCurrent()) return;
                ResponsibleDetail.Text = row?.Responsible ?? "";
                if (!SelectionVisitCurrent()) return;
                DirectDetail.IsChecked = row?.DirectToSite ?? false;
                if (!SelectionVisitCurrent()) return;
                _detailTarget = row;
                _publishedBuyDetailInput = row is null ? null : ReadBuyDetailInput();
            }
        }
        if (ReplacementDetail is not null)
        {
            var canEditDetails = _scopedBuyNonce is null
                ? _snapshotCanWrite && _buyCellSession is null && row is not null && CurrentBuyingRow(row)
                : TryGetScopedBuyDetails(out _);
            ReplacementDetail.IsEnabled = canEditDetails;
            if (!SelectionVisitCurrent()) return;
            ResponsibleDetail.IsEnabled = canEditDetails;
            if (!SelectionVisitCurrent()) return;
            DirectDetail.IsEnabled = canEditDetails;
            if (!SelectionVisitCurrent()) return;
            SaveDetailButton.IsEnabled = canEditDetails;
            if (!SelectionVisitCurrent()) return;
        }
        _buySelectionNeedsResume = false;
        RequestOwnHistoryToolbarUpdate();
        if (loadHistory && !retainFeedHistory && MovementHistoryExpander?.IsExpanded == true && !_applyingBuySnapshot)
            _ = LoadSelectedMovementHistoryAsync();
    }

    private ProcurementPreviewRow? SelectedHistoryRow()
    {
        if (BuyGrid is null || GridSelectionScope.Rows(BuyGrid).Length != 1) return null;
        return GridSelectionScope.Primary(BuyGrid) as ProcurementPreviewRow;
    }

    private void MovementHistory_Expanded(object sender, RoutedEventArgs e) =>
        _ = LoadSelectedMovementHistoryAsync();

    private void MovementHistory_Collapsed(object sender, RoutedEventArgs e)
    {
        CancelMovementHistory();
        _historyNeedsResume = false;
        UpdateHistoryButtons();
    }

    private int _movementHistorySelectionVersion;

    private void MovementHistory_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ++_movementHistorySelectionVersion;
        UpdateHistoryButtons();
    }

    private void UpdateHistoryButtons()
    {
        if (MovementDeleteButton is null || MovementEditButton is null || MovementHistoryGrid is null) return;
        if (_scopedBuyNonce is not null)
        {
            MovementDeleteButton.IsEnabled = CanUndoSelectedReceipt(out _, out _, out var ownMovement);
            var back=ownMovement?.Kind=="back";
            System.Windows.Automation.AutomationProperties.SetName(MovementDeleteButton,back?"Отменить свой возврат…":"Отменить свой приход…");
            MovementDeleteButton.ToolTip=back?"Отменить свой последний подтверждённый возврат…":"Отменить свой последний подтверждённый приход…";
            MovementEditButton.IsEnabled = false;
            RequestOwnHistoryToolbarUpdate();
            return;
        }
        MovementDeleteButton.IsEnabled = CanStartOperation && _historyRevision == _revision &&
            MovementHistoryGrid.SelectedItem is SqlServerProcurement.MovementHistoryRow movement &&
            SelectedHistoryRow() is ProcurementPreviewRow row &&
            SqlServerProcurement.MovementDeletionError(movement, row.PositionId) is null;
        MovementEditButton.IsEnabled = MovementDeleteButton.IsEnabled;
    }

    private async void MovementDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null) { UndoSelectedReceipt(); return; }
        if (!CanStartOperation || _historyRevision != _revision || SelectedHistoryRow() is not ProcurementPreviewRow row ||
            MovementHistoryGrid.SelectedItem is not SqlServerProcurement.MovementHistoryRow movement)
            return;
        var error = SqlServerProcurement.MovementDeletionError(movement, row.PositionId);
        if (error is not null) { SetStatus(error); return; }
        using var operation = TryBeginOperation();
        if (operation is null) return;
        if (MessageBox.Show(Window.GetWindow(this),
                $"Удалить запись «{movement.KindLabel}» на {movement.Qty:0.###} {row.Unit}?\n" +
                $"Позиция: {row.EstimateName}\nДата: {movement.Date:dd.MM.yyyy}\n" +
                "Это изменит приход/выдачу и производный статус позиции. " +
                "Связанные с ведомостью движения удаляются только через ведомость.",
                "Удаление движения", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;

        MovementDeleteButton.IsEnabled = false;
        SetStatus("Удаление движения…");
        var positionId = row.PositionId;
        try
        {
            if (!CurrentHistoryTarget(row, movement, operation.Revision))
                throw new InvalidOperationException("Запись истории изменилась. Откройте её заново.");
            var revision = operation.BeginWrite();
            var result = await Task.Run(() => SqlServerProcurement.DeleteMovement(
                _connectionString, _contractId, positionId, movement.Id, revision, operation.WriteBaseline));

            if (!result.Saved)
            {
                SetStatus("Не удалено: " + result.Error);
                await TryReloadAsync(preserveStatus: true);
                return;
            }
            await RefreshCommittedBuyRowsAsync(new[] { positionId }, result.Revision,
                committedBaseline: result.CommittedDocumentBaseline);
            SetStatus("Движение удалено; остатки перечитаны из SQL Server.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Результат удаления не подтверждён: " + ex.Message + ". Проверьте историю перед повтором.");
            await TryReloadAsync(preserveStatus: true);
        }
        finally { UpdateHistoryButtons(); }
    }

    private IReadOnlyList<long> SelectedBuyingIds()
    {
        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        return CurrentBuyingSelection(selected)
            ? selected.Select(row => row.PositionId).Distinct().ToArray()
            : Array.Empty<long>();
    }

    private async Task ApplyBulkProcAsync(string? supplier, string? stage, string description, DateTime? due = null, bool clearDue = false)
    {
        using var operation = TryBeginOperation();
        if (operation is null) return;
        var ids = SelectedBuyingIds();
        if (ids.Count == 0)
        {
            SetStatus("Выделите строки или нажмите «Выделить группу».");
            return;
        }

        BuyGrid.IsReadOnly = true;
        SetStatus($"Сохранение {ids.Count} позиций…");
        string message;
        string? committedRevision = null;
        CellWriteBaseline? committedBaseline = null;
        try
        {
            var revision = operation.BeginWrite();
            var result = await Task.Run(() => SqlServerProcurement.SetProc(
                _connectionString, _contractId, ids, supplier, stage,
                null, null, null, due, null, null, null, revision, clearDueDate: clearDue,
                documentBaseline: operation.WriteBaseline));

            if (result.Saved)
            {
                committedRevision = result.Revision;
                committedBaseline = result.CommittedDocumentBaseline;
            }
            message = result.Saved
                ? $"{description} — {ids.Count} позиций сохранено одной SQL-транзакцией."
                : "Изменения не сохранены: " + result.Error;
        }
        catch (Exception ex)
        {
            _revision = "";
            message = "Ошибка пакетной операции: " + ex.Message;
        }
        finally { BuyGrid.IsReadOnly = !_snapshotCanWrite; }
        try
        {
            if (committedRevision is not null) await RefreshCommittedBuyRowsAsync(ids, committedRevision,
                committedBaseline: committedBaseline);
            else await ReloadAsync(preserveStatus: true);
        }
        catch (Exception ex) { message += " · Ошибка перечитывания: " + ex.Message; }
        SetStatus(message);
    }

    private async void ProcurementBulkSupplier_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null) { AssignScopedBuySupplier(); return; }
        if (!CanStartOperation) return;
        var current = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>()
            .Select(x => x.Supplier).Distinct(StringComparer.Ordinal).ToList();
        var initial = current.Count == 1 ? current[0] : "";
        var ids = SelectedBuyingIds().ToArray();
        var dialog = new PromptDialog("Поставщик для выделенных",
            "Поставщик для выделенных строк (пустое значение очищает):",
            initial, affectedRows: ids.Length) { Owner = Window.GetWindow(this) };
        var supplierNames = _allRows.Select(r => r.Supplier).ToArray();
        dialog.EnableSupplierCompletion(supplierNames, initialRows: 32, connectionString: _connectionString);
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        if (ids.Length == 0 || dialog.ShowDialog() != true) return;
        if (!CanStartOperation || _revision != revision || attachment != _attachmentGeneration ||
            generation != _reloadGeneration || !CurrentBuyingSelection(selected) ||
            !SelectedBuyingIds().SequenceEqual(ids))
        {
            SetStatus("Выбор или данные изменились. Повторите назначение поставщика.");
            return;
        }
        await ApplyBulkProcAsync(dialog.Value.Trim(), null, "Поставщик обновлён");
    }

    private void ProcurementFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, ProcurementSearchBox)) QueueBuySearch();
        else RequestBuyFilter();
    }

    public void RefreshFromSqlServer() => _ = RefreshBuyExplicitAsync();

    internal void RefreshOnTabReturn()
    {
        if (!IsLoaded || !IsVisible || _batchBusy || _ordinaryReloadCancellation is not null ||
            GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return;
        if (ResumeScopedBuyPending()) return;
        _ = TryReloadAsync(allowUnchanged: true, requiredReadback: false);
    }

    private async void ProcurementRefresh_Click(object sender, RoutedEventArgs e)
        => await RefreshBuyExplicitAsync();

    private async Task RefreshBuyExplicitAsync()
    {
        if (!IsLoaded || !IsVisible || _batchBusy || GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return;
        if (_pendingScopedBuy is not null)
        {
            await RecoverScopedBuyAsync();
            return;
        }
        try
        {
            if (await ReloadAsync(requiredReadback: false))
                SetStatus("Закупки обновлены из SQL Server.");
        }
        catch (Exception ex) { SetStatus("Ошибка обновления закупок: " + ex.Message); }
    }

    private static string Num(decimal v) => v.ToString("0.######", CultureInfo.CurrentCulture);

    private static string? Field(DataGridColumn column) => column.Header?.ToString() switch
    {
        "Поставщик" => "supplier",
        "Статус ▾" => "stage",
        "Заявка / счёт" => "order_ref",
        "Наша цена" => "cost_price",
        "Ожидаем" => "due_date",
        "Примечание / замена" => "note",
        _ => null,
    };

    private sealed record BuyEditSnapshot(ProcurementPreviewRow Row, DataGridColumn Column, string Field,
        string Revision, int Attachment, int Generation, string Text, decimal? Cost, DateTime? Due, string Stage,
        SqlProcurementFieldOriginal? ScopedOriginal = null, SqlServerProcurement.LinkedNoteOriginal? LinkedNote = null);
    private BuyEditSnapshot? _buyEditSnapshot;

    private void BuyGrid_PreparingCellForEdit(object sender, DataGridPreparingCellForEditEventArgs e)
    {
        _buyEditorElement = e.EditingElement;
        if (Field(e.Column) == "supplier")
        {
            if (_scopedBuyNonce is null)
            {
                var supplierNames = _allRows.Select(r => r.Supplier).ToArray();
                SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None, _connectionString);
            }
            else if (_scopedBuySnapshot is { } basis)
                SupplierCompletion.AttachDeferredNames(e.EditingElement, ScopedSupplierNames(basis), 32, CancellationToken.None);
        }
        GridEditInteraction.FocusTextEditor(BuyGrid, e);
    }

    private void BuyGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        // Collection and selection callbacks run synchronously during publication.
        // Do not admit a new editor against a partly rebound snapshot.
        if (_applyingBuySnapshot || _restoringBuySelection)
        {
            e.Cancel = true;
            return;
        }
        _buyEditSnapshot = null;
        _scopedBuyInlineEditorAfter = null;
        if (!(CanStartOperation || CanEditQueuedBuyCells || CanStartScopedBuyCell || CanStartLinkedNoteCell ||
            CanOpenDeferredScopedBuyInline) ||
            e.Row.Item is not ProcurementPreviewRow row || !CurrentBuyingRow(row) || row.SnapshotRow is null)
        { e.Cancel = true; return; }
        var field = Field(e.Column);
        if (field is null) { e.Cancel = true; return; }
        SqlProcurementFieldOriginal? scopedOriginal = null;
        SqlServerProcurement.LinkedNoteOriginal? linkedNote = null;
        if (_scopedBuyNonce is not null && !TryGetScopedBuyOriginal(row, field, out scopedOriginal, allowDeferredInline: true) &&
            !TryGetLinkedNoteOriginal(row, field, out linkedNote))
        {
            e.Cancel = true;
            SetStatus("S-01: эта строка или поле пока доступны только для чтения.");
            return;
        }
        if (scopedOriginal is not null && CanOpenDeferredScopedBuyInline)
            _scopedBuyInlineEditorAfter = _pendingScopedBuy?.Command;
        _buySnapshotMayReuse = false;
        var original = field switch
        {
            "supplier" => row.Supplier,
            "stage" => row.StageChoice,
            "order_ref" => row.OrderRef,
            "note" => row.Note,
            "cost_price" => row.CostPrice,
            "due_date" => row.DueDate,
            _ => ""
        };
        _buyEditSnapshot = new BuyEditSnapshot(row, e.Column, field, _revision,
            _attachmentGeneration, _reloadGeneration, scopedOriginal is null ? original.Trim() : original,
            row.CostValue, row.DueOn?.Date, row.Stage, scopedOriginal, linkedNote);
        RequestOwnHistoryToolbarUpdate();
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T matched) return matched;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var match = FindVisualChild<T>(VisualTreeHelper.GetChild(root, i));
            if (match is not null) return match;
        }
        return null;
    }

    private void BuyGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
        {
            _buyEditSnapshot = null;
            _buyEditorElement = null;
            _scopedBuyInlineEditorAfter = null;
            WakeScopedBuyAfterEditor();
            return;
        }
        if (e.Row.Item is not ProcurementPreviewRow row) return;
        var field = Field(e.Column);
        if (field is null) return;
        if (!(CanStartOperation || CanEditQueuedBuyCells || CanStartScopedBuyCell || CanStartLinkedNoteCell ||
                _scopedBuyInlineEditorAfter is not null) || _buyEditSnapshot is not { } original ||
            !ReferenceEquals(original.Row, row) || !ReferenceEquals(original.Column, e.Column) ||
            original.Field != field || original.Revision != _revision ||
            original.Attachment != _attachmentGeneration || original.Generation != _reloadGeneration ||
            !CurrentBuyingRow(row))
        {
            e.Cancel = true;
            SetStatus("Редактирование устарело. Отмените ввод и обновите закупки.");
            return;
        }

        // DataGridTemplateColumn uses ComboBox for stage codes, while other
        // editable columns use text. The SQL backend accepts stable codes.
        var rawInput = e.EditingElement switch
        {
            TextBox box => box.Text,
            ComboBox choice => choice.SelectedValue?.ToString(),
            ContentPresenter presenter => FindVisualChild<ComboBox>(presenter)?.SelectedValue?.ToString()
                ?? FindVisualChild<TextBox>(presenter)?.Text,
            _ => null,
        };
        if (rawInput is null) { e.Cancel = true; return; }
        var input = rawInput.Trim();

        // The owned route must not use the rounded decimal/string preview
        // as its SQL equality test. A no-op is the original visible input;
        // every explicit change is compared to the captured native value.
        if (_scopedBuyNonce is not null)
        {
            if (original.LinkedNote is { } linked)
            {
                if (!TryGetLinkedNoteOriginal(row, field, out var currentLink) || !ReferenceEquals(linked, currentLink))
                { e.Cancel = true; return; }
                try
                {
                    if (!TrySubmitLinkedNote(linked, rawInput)) { e.Cancel = true; return; }
                }
                catch (Exception ex)
                {
                    e.Cancel = true;
                    SetStatus("Неверная правка: " + ex.Message);
                    return;
                }
                _buyEditSnapshot = null;
                _buyEditorElement = null;
                return;
            }
            if (original.ScopedOriginal is not { } exact ||
                !TryGetScopedBuyOriginal(row, field, out var current, allowDeferredInline: true) || !ReferenceEquals(exact, current))
            { e.Cancel = true; return; }
            try
            {
                var sameInput = string.Equals(original.Text, rawInput, StringComparison.Ordinal) ||
                    field == "note" && string.Equals(original.Text.ReplaceLineEndings("\n"),
                        rawInput.ReplaceLineEndings("\n"), StringComparison.Ordinal);
                var changed = !sameInput && (exact.Field == SqlProcurementField.Supplier
                    ? !string.Equals(original.Text.Trim(), input, StringComparison.Ordinal)
                    : SqlProcurementFieldPolicy.HasChangedScreenInput(exact.Field, exact.Value,
                        original.Text, rawInput, _snapshotDay));
                if (changed && field == "stage" && !StageOptions.Any(s => s.Code == input))
                    throw new ArgumentException("Неизвестный этап закупки: " + input);
                if (changed && !(_scopedBuyInlineEditorAfter is { } predecessor
                    ? TryDeferScopedBuyInline(exact, rawInput, predecessor)
                    : TrySubmitScopedBuyCell(exact, rawInput)))
                { e.Cancel = true; return; }
            }
            catch (Exception ex)
            {
                e.Cancel = true;
                SetStatus("Неверная правка: " + ex.Message);
                return;
            }
            _buyEditSnapshot = null;
            _buyEditorElement = null;
            _scopedBuyInlineEditorAfter = null;
            WakeScopedBuyAfterEditor();
            return;
        }

        decimal? cost = null;
        DateTime? due = null;
        bool clearCost = field == "cost_price" && input.Length == 0;
        bool clearDue = field == "due_date" && input.Length == 0;
        if (field == "cost_price" && !clearCost)
        {
            if (!ProcurementDisplay.TryParseNumber(input, out var parsedCost))
            {
                SetStatus("Недопустимая закупочная цена: " + input);
                e.Cancel = true;
                return;
            }
            cost = parsedCost;
        }
        if (field == "due_date" && !clearDue)
        {
            if (!ProcurementDisplay.TryParseDue(input, DateTime.Today, out due))
            {
                SetStatus("Укажите дату: 25.11, 25.11.2026 или +7");
                e.Cancel = true;
                return;
            }
        }
        if (field == "stage" && !StageOptions.Any(s => s.Code == input))
        {
            SetStatus("Неизвестный этап закупки: " + input);
            e.Cancel = true;
            return;
        }

        // Compare normalized input with the captured original. All editors are
        // OneWay so only an accepted queue entry changes the displayed row.
        var unchanged = field switch
        {
            "cost_price" => cost == original.Cost,
            "due_date" => due?.Date == original.Due,
            _ => string.Equals(input, original.Text, StringComparison.Ordinal)
        };
        if (unchanged)
        {
            _buyEditSnapshot = null;
            _buyEditorElement = null;
            return;
        }
        var change = SqlServerProcurement.InlineChange.Create(row.PositionId, field, input,
            cost, due, original.Stage);
        if (!TryEnqueueBuyCell(row, change))
        {
            e.Cancel = true;
            return;
        }
        _buyEditSnapshot = null;
        _buyEditorElement = null;
    }

    private void BuyGrid_OrderShortcut(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.F4 ||
            System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None ||
            GridEditInteraction.IsEditorInput(e.OriginalSource as DependencyObject)) return;
        if (!BuyGrid.IsKeyboardFocusWithin) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        var target = ContextMenuTarget.KeyboardCell(BuyGrid);
        if (_scopedBuyNonce is not null)
        {
            if (!CanStartScopedBuyCell || GridEditInteraction.HasPendingEdit(BuyGrid) ||
                !target.IsValid || target.Item is not ProcurementPreviewRow scopedAnchor) return;
            var scopedSelection = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
            if (scopedSelection.Any(row => ReferenceEquals(row, scopedAnchor)))
                OpenScopedBuyOrder(scopedSelection);
            return;
        }
        if (!CanStartOperation) return;
        if (GridEditInteraction.HasActiveCellEditor(BuyGrid))
        {
            SetStatus("Завершите редактирование ячейки и повторите F4.");
            return;
        }
        if (!target.IsValid || target.Item is not ProcurementPreviewRow anchor) return;
        var selection = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        var ids = SelectedBuyingIds().ToArray();
        if (!selection.Any(row => ReferenceEquals(row, anchor)) || ids.Length == 0)
            return;
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        if (!GridEditInteraction.TryCommitEditor(BuyGrid) || !CanStartOperation ||
            revision != _revision || attachment != _attachmentGeneration || generation != _reloadGeneration ||
            !ReferenceEquals(anchor, BuyGrid.CurrentItem) || !ContextMenuTarget.KeyboardCell(BuyGrid).Equals(target) ||
            !CurrentBuyingSelection(selection) ||
            !SelectedBuyingIds().SequenceEqual(ids))
        {
            SetStatus("Выбор или данные изменились. Повторите F4 после сохранения.");
            return;
        }
        ProcurementOrder_Click(sender, e);
    }

    private void BuyGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        MovementMenu.Items.Clear();
        if (_scopedBuyNonce is not null)
        {
            e.Handled = true;
            if ((!CanStartScopedBuyCell && !ScopedBuyReportReady) || GridEditInteraction.HasPendingEdit(BuyGrid)) return;
            var target = ContextMenuTarget.SelectCellRow<ProcurementPreviewRow>(BuyGrid, e);
            if (target is null || !CurrentBuyingRow(target)) return;
            var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
            if (!selected.Contains(target, ReferenceEqualityComparer.Instance) ||
                !PopulateScopedBulkStatusMenu(MovementMenu, selected, includeSupplier: true)) return;
            MovementMenu.PlacementTarget = BuyGrid;
            MovementMenu.Placement = e.CursorLeft < 0 && e.CursorTop < 0
                ? System.Windows.Controls.Primitives.PlacementMode.Bottom
                : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            MovementMenu.IsOpen = true;
            return;
        }
        if (!CanStartOperation)
        {
            e.Handled = true;
            return;
        }
        var row = ContextMenuTarget.SelectCellRow<ProcurementPreviewRow>(BuyGrid, e);
        if (row is null || !CurrentBuyingRow(row))
        {
            e.Handled = true;
            return;
        }
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selection = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        if (!CurrentBuyingSelection(selection)) { e.Handled = true; return; }
        // The validated snapshot already contains exactly the current buying rows.
        // Avoid projecting the cell selection again just to collect its IDs.
        var ids = selection.Select(item => item.PositionId).Distinct().OrderBy(id => id).ToArray();
        bool CanExecute() => CanStartOperation && _revision == revision &&
            attachment == _attachmentGeneration && generation == _reloadGeneration &&
            CurrentBuyingRow(row) && CurrentBuyingSelection(selection) &&
            ids.Contains(row.PositionId) && SelectedBuyingIds().OrderBy(id => id).SequenceEqual(ids);
        void Add(string header, string kind, string? glyph = null, string defaultDocument = "")
        {
            var item = glyph is null ? new MenuItem { Header = header } : ContextMenuIcons.Create(header, glyph);
            item.Click += (_, _) =>
            {
                if (CanExecute()) _ = OpenMovementDialogAsync(row, kind, defaultDocument);
            };
            MovementMenu.Items.Add(item);
        }
        void AddAction(string header, RoutedEventHandler handler, string? glyph = null, string shortcut = "")
        {
            var item = glyph is null ? new MenuItem { Header = header, InputGestureText = shortcut } :
                ContextMenuIcons.Create(header, glyph, shortcut: shortcut);
            item.Click += (sender, args) => { if (CanExecute()) handler(sender, args); };
            MovementMenu.Items.Add(item);
        }
        AddAction("Поставщик для выделенных…", ProcurementBulkSupplier_Click, "Building");
        AddAction("Заявка поставщику…", ProcurementSupplierRequest_Click, "File");
        MovementMenu.Items.Add(new Separator());
        AddAction("Заказ / оплата…", ProcurementOrder_Click, "File", "F4");
        Add("Пришло на склад…", "in", "Download");
        Add("Выдано на объект (через ведомость)…", "out", "Upload");
        MovementMenu.Items.Add(new Separator());
        AddAction("Отдать в цех…", ProcurementToShop_Click, "Settings");
        Add("Изготовлено → на склад…", "in", defaultDocument: "из цеха");
        MovementMenu.Items.Add(new Separator());
        AddAction("Не заказываем", async (_, _) => await ApplyBulkProcAsync(null, "skip", "Статус обновлён"));
        AddAction("По факту / монтажники", async (_, _) => await ApplyBulkProcAsync(null, "fact", "Статус обновлён"));
        AddAction("Сбросить статус", async (_, _) => await ApplyBulkProcAsync(null, "", "Статус сброшен"));
        MovementMenu.Items.Add(new Separator());
        Add("Возврат с объекта…", "back");
        Add("Возврат поставщику…", "back_supplier");
        MovementMenu.PlacementTarget = BuyGrid;
        MovementMenu.Placement = e.CursorLeft < 0 && e.CursorTop < 0
            ? System.Windows.Controls.Primitives.PlacementMode.Bottom
            : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        e.Handled = true;
        MovementMenu.IsOpen = true;
    }

    private void SetStatus(string message)
    {
        if (IsLoaded)
        {
            var pending = _buyCellSession;
            FooterText.Text = pending is null ? message :
                $"Закупки · сохранено {pending.Confirmed}/{pending.Edits.Count}" +
                (string.IsNullOrEmpty(message) ? "" : " · " + message);
        }
    }
    // Legacy name-only import has been replaced with the strict sheet preview flow.
    private void ImportPlan_Click(object sender, RoutedEventArgs e) =>
        ProcurementImportSheet_Click(sender, e);

}
