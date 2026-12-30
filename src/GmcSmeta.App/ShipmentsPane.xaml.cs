using System.Collections.ObjectModel;
using System.Data;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Идентичность группы не зависит от совпадения названий систем и документов.</summary>
public sealed record ShipmentSystemGroup(long ContractId, long SystemId, string Label)
{
    public bool IsSubsystem { get; init; }
}

/// <summary>Ведомость в окне выдачи — отображение строки и её итогов.</summary>
public sealed class ShipmentPreviewRow
{
    public long ContractId { get; init; }
    public long SystemId { get; init; }
    public bool IsSub { get; init; }
    public bool IsSubsystem { get; init; }
    public long PositionId { get; init; }
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public string Qty { get; set; } = "";
    public string Price { get; init; } = "";
    public string IssuedTotal { get; init; } = "";
    public string SystemLabel { get; init; } = "";
    private ShipmentSystemGroup? _systemGroup;
    public ShipmentSystemGroup SystemGroup => _systemGroup ??=
        new(ContractId, SystemId, SystemLabel) { IsSubsystem = IsSubsystem };
    public string ByEstimate { get; init; } = "";
    public string StockText { get; init; } = "";
    public string LeftText { get; init; } = "";
    public bool InShipment { get; init; }
    public bool CanChange { get; init; }
    internal bool CanEditDraftQuantity { get; init; }
    public decimal Remaining { get; init; }
    public decimal Stock { get; init; }
    public decimal Suggested { get; init; }
    public decimal RecordedQty { get; init; }
    public SqlServerShipments.RowWriteEvidence? WriteEvidence { get; init; }
    public bool StockOverrun { get; init; }
    public bool Planned { get; init; }
    public bool FullyIssued { get; init; }
    public string QtyHint => CanEditDraftQuantity ? "Изменить количество существующей строки — двойной щелчок. Для удаления используйте «Убрать из ведомости»." :
        !CanChange ? "" : StockOverrun
        ? $"Выдаём больше, чем есть на складе (на складе {(string.IsNullOrEmpty(StockText) ? "0" : StockText)})"
        : InShipment ? "Поправить — двойной щелчок" : "Двойной щелчок — вписать, сколько выдаём";
}

/// <summary>
/// «Выдача на объект» (ship_view.py): ведомости объекта — создание, правка количеств,
/// фиксация (каждая строка становится движением «выдано на объект») и отмена.
/// Добавление строк — отметки строк объекта: со склада или остаток к выдаче.
/// </summary>
public partial class ShipmentsPane : UserControl
{
    private readonly string _connectionString;
    private readonly int _objectId;
    private string _revision = "";
    private long _shipmentId;
    private bool _building;
    private long _loadGeneration;
    private long _attachmentGeneration;
    private long _shipmentSelectionGeneration;
    private bool _needsReloadAfterAttach = true;
    private ObjectSnapshot? _objectSnapshot;
    private bool _shipmentSnapshotMayReuse;
    private bool _snapshotCanWrite;
    private bool _quantityBusy;
    private long _editingFixedId;
    private bool IsEditingFixed => Current is { Fixed: true } current && current.Id == _editingFixedId;
    private bool IsEditable => _snapshotCanWrite && (Current is { Fixed: false } || IsEditingFixed);
    private ObservableCollection<ShipmentPreviewRow> _rows = new();
    private Dictionary<long, int>? _shipmentRowIndex;
    private readonly GridGroupExpansion<(long Contract, long System)> _shipmentGroups = new();
    private int _viewportGeneration;
    private sealed record GridState(GridSelectionScope.CellState Selection, GridViewportOffsets Viewport);

    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindVisual<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private GridState CaptureGridState() => new(
        GridSelectionScope.CaptureState<ShipmentPreviewRow>(LinesGrid, row => row.PositionId),
        GridViewportOffsets.Capture(LinesGrid) ?? new GridViewportOffsets(0, 0));

    private void RestoreGridState(GridState state, ListCollectionView? expectedView = null, Func<bool>? scopedBindCurrent = null)
    {
        if (LinesGrid.ItemsSource is not ListCollectionView view ||
            expectedView is not null && !ReferenceEquals(expectedView, view)) return;
        var generation = ++_viewportGeneration;
        var attachment = _attachmentGeneration;
        var shipmentId = _shipmentId;
        var selectionGeneration = _shipmentSelectionGeneration;
        bool CurrentView() => IsLoaded && generation == _viewportGeneration &&
            attachment == _attachmentGeneration && shipmentId == _shipmentId &&
            ReferenceEquals(LinesGrid.ItemsSource, view) && ReadAdmissionCurrent &&
            (_scopedNonce is null || selectionGeneration == _shipmentSelectionGeneration) &&
            !HasShipmentGridEdit();
        if (!CurrentView()) return;
        var selection = state.Selection;
        // Enumerate only the visible view and only when a live identity is requested.
        GridSelectionScope.RestoreKeyedCellsAndCurrent(LinesGrid, view.OfType<ShipmentPreviewRow>(),
            selection.Cells, row => row.PositionId,
            selection.CurrentId is { } id && selection.Column is { } column ? (id, column) : null,
            isCurrent: () => (scopedBindCurrent?.Invoke() ?? true) && CurrentView());
        if (!(scopedBindCurrent?.Invoke() ?? true) || !CurrentView()) return;
        state.Viewport.RestoreDeferred(LinesGrid, CurrentView);
    }

    private void ApplyGroupState(Expander expander)
    {
        if (expander.DataContext is not CollectionViewGroup { Name: ShipmentSystemGroup group }) return;
        _shipmentGroups.Restore((group.ContractId, group.SystemId), expanded => expander.IsExpanded = expanded);
    }

    private void SystemGroup_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Expander expander) ApplyGroupState(expander);
    }

    private void SystemGroup_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Expander expander) ApplyGroupState(expander);
    }

    private void SystemGroup_ExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.OriginalSource) ||
            sender is not Expander { IsLoaded: true, DataContext: CollectionViewGroup { Name: ShipmentSystemGroup group } } expander)
            return;
        _shipmentGroups.Record((group.ContractId, group.SystemId), expander.IsExpanded);
    }

    private readonly Func<bool>? _legacyAdmission;
    private readonly string? _scopedNonce;
    private readonly Func<bool>? _scopedAdmission;
    private readonly Func<SqlWriteFeedCursor?>? _scopedLiveCursor;
    private bool LegacyAdmissionCurrent => _scopedNonce is null && (_legacyAdmission?.Invoke() ?? true);
    private bool ReadAdmissionCurrent => _scopedNonce is null ? LegacyAdmissionCurrent : _scopedAdmission?.Invoke() == true;
    private bool HasPublishedShipment => _scopedNonce is null ? _revision.Length > 0 : _objectSnapshot?.Cursor is { IsPartial: false };

    public ShipmentsPane(string connectionString, int objectId, string objectName,
        Func<bool>? legacyAdmission = null, string? scopedNonce = null, Func<bool>? scopedAdmission = null,
        SqlWriteFeedCursor? displayed = null, Func<SqlWriteFeedCursor?>? scopedLiveCursor = null)
    {
        _scopedShipmentCursor = displayed;
        if (scopedNonce is not null)
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, scopedNonce);
            ArgumentNullException.ThrowIfNull(scopedAdmission);
            if (displayed is not { IsPartial: false })
                throw new SqlWriteDependencyException("Нет полного исходного снимка выдачи S-01.");
        }
        _connectionString = connectionString;
        _objectId = objectId;
        _legacyAdmission = legacyAdmission;
        _scopedNonce = scopedNonce;
        _scopedAdmission = scopedAdmission;
        _scopedLiveCursor = scopedLiveCursor;
        InitializeComponent();
        if (_scopedNonce is not null)
        {
            AddRowsButton.IsEnabled=false;
            FixedCheck.IsEnabled=false;
            AddRowsButton.ToolTip="Добавить выделенные или все отфильтрованные позиции, отсутствующие в черновике (до 64): со склада или остаток, если склада нет.";
            LinesGrid.SelectedCellsChanged += (_,_)=>RefreshScopedDraftAddButton();
            NumberBox.TextChanged += (_,_)=>RefreshScopedDraftAddButton();
            RecipientBox.TextChanged += (_,_)=>RefreshScopedDraftAddButton();
            IssuedByBox.TextChanged += (_,_)=>RefreshScopedDraftAddButton();
            DateBox.SelectedDateChanged += (_,_)=>RefreshScopedDraftAddButton();
        }
        CaptionText.Text = $"Выдача на объект: {objectName}";
        Loaded += (_, _) =>
        {
            ResumeShipmentReadIfNeeded();
            StartScopedShipmentTimer();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                ResumeShipmentReadIfNeeded();
                StartScopedShipmentTimer();
            }
            else
            {
                ++_receiptVisibilityGeneration;
                if (_scopedNonce is not null) ++_viewportGeneration;
                StopScopedShipmentTimer();
                CancelOrdinaryShipmentRead();
            }
        };
        Unloaded += (_, _) =>
        {
            StopScopedShipmentTimer();
            ++_attachmentGeneration;
            CancelOrdinaryShipmentRead();
            ++_loadGeneration;
            ++_viewportGeneration;
            _revision = "";
            _objectSnapshot = null;
            _snapshotCanWrite = false;
            _shipmentSnapshotMayReuse = false;
            _needsReloadAfterAttach = true;
            _building = false;
        };
    }

    // Revision belongs to the displayed snapshot, never refresh it just before a write.
    private string ServerRevision() => _revision;
    private bool CanStartWrite => LegacyAdmissionCurrent && IsLoaded && IsVisible && IsEnabled && !_building && !_quantityBusy &&
        _shipmentReadback is null && !_needsReloadAfterAttach && !string.IsNullOrEmpty(_revision) && _snapshotCanWrite;
    private bool CanStartRead => ReadAdmissionCurrent && IsLoaded && IsVisible && IsEnabled && !_building && !_quantityBusy &&
        !_needsReloadAfterAttach && HasPublishedShipment;
    internal bool HasCacheActivity => _shipmentReadback is not null || _quantityBusy || _building || HasHeaderDraft() ||
        HasShipmentGridEdit() || _pendingScopedShipment is not null;

    public void RefreshFromSqlServer()
    {
        if (IsLoaded && !_quantityBusy && !_building && !HeaderDirty() &&
            !HasShipmentGridEdit())
        {
            _ = ReloadAsync(requiredReadback: false);
        }
    }

    internal void RefreshOnTabReturn()
    {
        if (IsLoaded && !_quantityBusy && !_building && !HasHeaderDraft() &&
            !HasShipmentGridEdit())
            _ = ReloadAsync(allowUnchanged: true, requiredReadback: false);
    }

    internal static bool CanReuseShipmentSnapshot(string? objectRevision, string displayedRevision,
        string observedRevision, long displayedId, long requestedId, bool requiresReadback) =>
        !requiresReadback && displayedId == requestedId &&
        !string.IsNullOrWhiteSpace(displayedRevision) &&
        string.Equals(objectRevision, displayedRevision, StringComparison.Ordinal) &&
        string.Equals(displayedRevision, observedRevision, StringComparison.Ordinal);

    private List<SqlServerShipments.ShipmentInfo> _shipments = new();

    private void ClearShipment(string message, Func<bool>? scopedBindCurrent = null)
    {
        bool CurrentBind() => scopedBindCurrent?.Invoke() ?? true;
        _shipmentId = _editingFixedId = 0;
        ++_viewportGeneration;
        LinesGrid.ItemsSource = null;
        if (!CurrentBind()) return;
        _rows.Clear();
        if (!CurrentBind()) return;
        _shipmentRowIndex = null;
        _publishedScopedFix=null;
        FixedCheck.IsChecked = false;
        FixedCheck.IsEnabled = RecipientBox.IsEnabled = IssuedByBox.IsEnabled = false;
        AddRowsButton.IsEnabled = StockRowsButton.IsEnabled = RemoveRowsButton.IsEnabled = DeleteShipmentButton.IsEnabled = false;
        DocumentFilter.Visibility = Visibility.Collapsed;
        SyncShipmentFilter(hasShipment: false, canBrowse: false);
        if (!CurrentBind()) return;
        QtyColumn.IsReadOnly = true;
        NumberBox.Text = RecipientBox.Text = IssuedByBox.Text = "";
        DateBox.SelectedDate = null;
        if (!CurrentBind()) return;
        NumberBox.IsEnabled = DateBox.IsEnabled = SaveHeaderButton.IsEnabled = false;
        EditFixedButton.Visibility = FinishFixedButton.Visibility = Visibility.Collapsed;
        ExportExcelButton.IsEnabled = ExportPdfButton.IsEnabled = false;
        LinesTile.Text = OverTile.Text = TotalTile.Text = "—";
        StockWarningText.Text = "";
        StockWarningText.Visibility = ShipmentHelpText.Visibility = Visibility.Collapsed;
        TotalTile.ToolTip = null;
        UpdateShipmentSteps(null, scopedBindCurrent);
        if (!CurrentBind()) return;
        SetStatus(message);
    }

    private sealed record ShipmentItem(long Id, SqlServerShipments.ShipmentInfo Info)
    {
        public string Title => $"№ {Info.Number}  ·  {Info.Date:dd.MM.yyyy}";
        public bool HasRecipient => !string.IsNullOrWhiteSpace(Info.Recipient);
        public string RecipientCaption => HasRecipient ? Info.Recipient : "кому — не указано";
        public string StateCaption => Info.Fixed ? "✓ Выдано" : "Готовится";
        public string LineCountCaption => ShipmentCardText.PositionCount(Info.Lines);
        public string Details => Title + "\n" + RecipientCaption + "\n" + StateCaption + " · " + LineCountCaption;
        public override string ToString() => Title + " · " + RecipientCaption + "\n" + StateCaption + " · " + LineCountCaption;
    }

    private SqlServerShipments.ShipmentInfo? Current =>
        ShipmentCombo.SelectedItem is ShipmentItem item ? item.Info : null;

    private void ApplyShipment(ShipmentSnapshot snapshot, GridState? gridState, Func<bool>? scopedBindCurrent = null)
    {
        bool CurrentBind() => scopedBindCurrent?.Invoke() ?? true;
        var current = Current;
        if (current is null || current.Id != snapshot.ShipmentId)
            throw new InvalidOperationException("Выбранная ведомость изменилась.");
        _shipmentId = current.Id;
        if (!current.Fixed || _editingFixedId != current.Id) _editingFixedId = 0;
        FixedCheck.IsChecked = current.Fixed;
        NumberBox.Text = current.Number;
        DateBox.SelectedDate = current.Date.Date;
        if (!CurrentBind()) return;
        RecipientBox.Text = current.Recipient;
        IssuedByBox.Text = current.IssuedBy;
        var editable = IsEditable;
        NumberBox.IsEnabled = DateBox.IsEnabled = SaveHeaderButton.IsEnabled = editable;
        EditFixedButton.Visibility = _snapshotCanWrite && current.Fixed && !IsEditingFixed ? Visibility.Visible : Visibility.Collapsed;
        FinishFixedButton.Visibility = IsEditingFixed ? Visibility.Visible : Visibility.Collapsed;
        ExportExcelButton.IsEnabled = ExportPdfButton.IsEnabled = current.Lines > 0;
        QtyColumn.IsReadOnly = !editable;
        RecipientBox.IsEnabled = editable;
        IssuedByBox.IsEnabled = editable;
        AddRowsButton.IsEnabled = editable;
        // Keep the menu available for a posted shipment so it can explain the restriction.
        DeleteShipmentButton.IsEnabled = _snapshotCanWrite;
        FixedCheck.IsEnabled = _snapshotCanWrite && !IsEditingFixed && (current.Fixed || current.Lines > 0);
        SyncShipmentFilter(hasShipment: true, canBrowse: CanBrowseShipmentRows);
        if (!CurrentBind()) return;
        StockRowsButton.IsEnabled = RemoveRowsButton.IsEnabled = editable;
        var documents = snapshot.Object.Documents;
        var documentId = (DocumentFilter.SelectedItem as SqlServerShipments.ShipmentDocument)?.Id ?? 0;
        var documentOptions = new List<SqlServerShipments.ShipmentDocument> { new(0, "Все документы объекта") };
        documentOptions.AddRange(documents);
        if (DocumentFilter.ItemsSource is not IEnumerable<SqlServerShipments.ShipmentDocument> existingDocuments ||
            !existingDocuments.SequenceEqual(documentOptions) || DocumentFilter.SelectedItem is null)
        {
            DocumentFilter.ItemsSource = documentOptions;
            if (!CurrentBind()) return;
            DocumentFilter.SelectedItem = documentOptions.FirstOrDefault(d => d.Id == documentId) ?? documentOptions[0];
        }
        if (!CurrentBind()) return;
        DocumentFilter.Visibility = CanBrowseShipmentRows && documents.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _rows = new ObservableCollection<ShipmentPreviewRow>(snapshot.Rows);
        _shipmentRowIndex = null;
        var view = new ListCollectionView(_rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ShipmentPreviewRow.SystemGroup)));
        view.Filter = RowVisible;
        LinesGrid.ItemsSource = view;
        if (!CurrentBind()) return;
        if (gridState is not null) RestoreGridState(gridState, view, scopedBindCurrent);
        if (!CurrentBind()) return;
        UpdateSummary(snapshot.LineCount, snapshot.Counts);
        if (!CurrentBind()) return;
        UpdateShipmentSteps(current, scopedBindCurrent);
        if (!CurrentBind()) return;
        FooterText.Text = _scopedNonce is not null ? (ScopedCanAddDraftRows(current,snapshot.Object)
            ? (ScopedCanEditDraftQuantity(current,snapshot.Object) && _rows.Any(row=>row.CanEditDraftQuantity)
                ? "S-01: добавляйте и убирайте выбранные строки; изменяйте количество существующих доступных строк. Без выделения добавляются позиции текущего фильтра."
                : "S-01: выберите строки для добавления или удаления. Без выделения добавляются позиции текущего фильтра.")
            : ScopedCanRemoveDraftRows(current, snapshot.Object)
            ? "S-01: из черновика можно убирать выбранные строки."
            : "S-01: доступны создание, удаление и изменение реквизитов ведомости.") :
            !_snapshotCanWrite ? "Объект или база доступны только для чтения." : IsEditingFixed
            ? "Изменяете выданную ведомость — правки сразу проводятся в закупках."
            : current.Fixed
            ? "Ведомость выдана. Нажмите «Изменить» для правок или снимите отметку для отмены выдачи."
            : "Заполните количества; «Ведомость выдана» проведёт движения по каждой строке.";
        if (_scopedNonce is not null)
            ApplyScopedShipmentPermissions(current, snapshot.Object);
    }

    private static ShipmentPreviewRow BuildPreviewRow(SqlServerShipments.IssuableRow row,
        SqlServerShipments.ShipmentLineRow? line, SqlServerShipments.ShipmentInfo current,
        bool editable, string systemLabel,bool draftQuantity=false)
    {
        var now = line?.Qty ?? 0m;
        var stock = Math.Max(0m, row.Received - row.Issued);
        var remaining = ShipmentQuantityPolicy.AvailableForChange(row.Qty, row.Issued, current.Fixed ? now : 0m);
        var before = row.Issued - (current.Fixed ? now : 0m);
        var left = row.Qty - row.Issued - (current.Fixed ? 0m : now);
        return new ShipmentPreviewRow
        {
            ContractId = row.ContractId,
            SystemId = row.SystemId,
            IsSub = row.IsSub,
            IsSubsystem = row.IsSubsystem,
            PositionId = row.PositionId,
            Name = row.Name + (row.OutOfKp ? "  [вне КП]" : ""),
            Unit = row.Unit,
            SystemLabel = systemLabel,
            ByEstimate = Num(row.Qty),
            Qty = now == 0m ? "" : Num(now),
            Price = Money.Format(row.Price),
            IssuedTotal = before > 0.000001m ? Num(before) : "",
            StockText = stock > 0m ? Num(stock) : "",
            LeftText = Math.Abs(left) <= 0.000001m ? "всё" : Num(left),
            InShipment = line is not null,
            CanChange = editable,
            CanEditDraftQuantity=draftQuantity && !row.IsSub && now>0.000001m && remaining>0.000001m,
            RecordedQty = now,
            WriteEvidence = new(row, line),
            StockOverrun = !current.Fixed && ShipmentQuantityPolicy.ExceedsStock(row.Received, row.Issued, now),
            Remaining = remaining,
            Stock = stock,
            Suggested = ShipmentQuantityPolicy.SuggestedFromStock(row.Qty, row.Issued, row.Received),
            Planned = row.Qty > 0.000001m,
            FullyIssued = row.Qty - row.Issued <= 0.000001m,
        };
    }

    private void UpdateSummary(int lineCount, ShipmentSummaryCounts? prepared = null)
    {
        var (over, planned, done) = prepared ?? CountShipmentRows(_rows);
        LinesTile.Text = ShipmentCardText.PositionCount(lineCount);
        OverTile.Text = over == 0 ? "нет" : ShipmentCardText.PositionCount(over);
        StockWarningText.Text = over == 0 ? "" :
            $"⚠ {ShipmentCardText.PositionCount(over)}: выдаём больше, чем есть на складе";
        StockWarningText.Visibility = over == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShipmentHelpText.Visibility = IsEditable ? Visibility.Visible : Visibility.Collapsed;
        TotalTile.Text = planned == 0 ? "нет позиций" :
            $"выдано {100m * done / planned:0}% · осталось {ShipmentCardText.PositionCount(planned - done)}";
        TotalTile.ToolTip = $"Выдано полностью {done} из {planned} позиций всех документов объекта";
    }

    private async Task<bool> TryApplyChangedRowsAsync(IReadOnlyList<long> positionIds, string committedRevision)
    {
        if (!LegacyAdmissionCurrent || !IsLoaded || !IsVisible || _needsReloadAfterAttach || positionIds.Count == 0 || positionIds.Count > SqlServerShipments.MaxIncrementalRows ||
            Current is not { } current || LinesGrid.ItemsSource is not ListCollectionView { IsEditingItem: false } view ||
            HasShipmentGridEdit()) return false;
        var attachment = _attachmentGeneration;
        var generation = _loadGeneration;
        var selection = _shipmentSelectionGeneration;
        var rows = _rows;
        bool CurrentProjection() => LegacyAdmissionCurrent && IsLoaded && IsVisible &&
            attachment == _attachmentGeneration && generation == _loadGeneration &&
            ReferenceEquals(rows, _rows) && ReferenceEquals(view, LinesGrid.ItemsSource) &&
            !HasShipmentGridEdit();
        var changes = await Task.Run(() => SqlServerShipments.ReadChangedRows(
            _connectionString, _objectId, current.Id, positionIds, committedRevision));
        if (!CurrentProjection() || selection != _shipmentSelectionGeneration || changes is null || !Equals(Current, current) ||
            (changes.Shipment with { Lines = current.Lines }) != current) return false;

        // Full readback/clear invalidates the index. Delta readback only
        // replaces existing positions without changing their indices.
        var indexById = _shipmentRowIndex ??= GridRowSequence.UniqueIndices(_rows, row => row.PositionId);
        if (indexById is null) return false;
        var byId = changes.Lines.ToDictionary(line => line.PositionId);
        var replacements = new List<(int Index, ShipmentPreviewRow Row)>();
        var expectedLines = current.Lines;
        foreach (var candidate in changes.Candidates)
        {
            if (!indexById.TryGetValue(candidate.PositionId, out var index)) return false;
            var old = _rows[index];
            if (old.SystemId != candidate.SystemId || old.ContractId != candidate.ContractId ||
                old.IsSubsystem != candidate.IsSubsystem) return false;
            byId.TryGetValue(candidate.PositionId, out var line);
            var replacement = BuildPreviewRow(candidate, line, changes.Shipment, IsEditable, old.SystemLabel);
            expectedLines += (replacement.InShipment ? 1 : 0) - (old.InShipment ? 1 : 0);
            replacements.Add((index, replacement));
        }
        var cardIndex = _shipments.FindIndex(item => item.Id == current.Id);
        if (replacements.Count != positionIds.Count || expectedLines != changes.Shipment.Lines || cardIndex < 0)
            return false;

        var state = CaptureGridState();
        if (!CurrentProjection() || selection != _shipmentSelectionGeneration || !Equals(Current, current)) return false;
        _building = true;
        try
        {
            foreach (var (index, row) in replacements)
            {
                if (!CurrentProjection()) return false;
                _rows[index] = row;
            }
            _shipments[cardIndex] = changes.Shipment;
            ShipmentCombo.Items[cardIndex] = new ShipmentItem(current.Id, changes.Shipment);
            if (!CurrentProjection()) return false;
            ShipmentCombo.SelectedIndex = cardIndex;
            if (!CurrentProjection() || !Equals(Current, changes.Shipment)) return false;
            ExportExcelButton.IsEnabled = ExportPdfButton.IsEnabled = changes.Shipment.Lines > 0;
            FixedCheck.IsEnabled = _snapshotCanWrite && !IsEditingFixed && (current.Fixed || changes.Shipment.Lines > 0);
            UpdateSummary(changes.Shipment.Lines);
            UpdateShipmentSteps(changes.Shipment);
            if (!CurrentProjection() || !Equals(Current, changes.Shipment)) return false;
            RestoreGridState(state, view, () => CurrentProjection() && Equals(Current, changes.Shipment));
            if (!CurrentProjection() || !Equals(Current, changes.Shipment)) return false;
            _objectSnapshot = null; // incremental writes invalidate object-wide stock/header cache
            _shipmentSnapshotMayReuse = false;
            _revision = changes.Revision;
            return true;
        }
        finally { if (generation == _loadGeneration && attachment == _attachmentGeneration) _building = false; }
    }

    private static string Num(decimal v) =>
        ShipmentQuantityPolicy.Format(v, CultureInfo.CurrentCulture);

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_quantityBusy || _building || HasShipmentGridEdit()) return;
        if (_scopedNonce is not null && _pendingScopedShipment is { } scopedPending)
        {
            await RecoverScopedShipmentPendingAsync(scopedPending);
            return;
        }
        var discardHeaderDraft = _scopedNonce is not null ? HasHeaderDraft() : HeaderDirty();
        if (discardHeaderDraft)
        {
            var selected = _shipmentSelectionGeneration;
            var basis = _objectSnapshot;
            if (!Ask("Обновление", "Отбросить несохранённые реквизиты?") ||
                selected != _shipmentSelectionGeneration || !ReferenceEquals(basis, _objectSnapshot) ||
                !IsLoaded || !IsVisible || _quantityBusy || _building) return;
        }
        var readback = _shipmentReadback;
        var attachment = _attachmentGeneration;
        var load = _loadGeneration + 1;
        await ReloadAsync(requiredReadback: false, discardHeaderDraft: discardHeaderDraft);
        bool CanConfirmReadback() => readback is { Committed: false } &&
            ReferenceEquals(_shipmentReadback, readback) && IsLoaded && IsVisible && LegacyAdmissionCurrent &&
            attachment == _attachmentGeneration && load == _loadGeneration &&
            !_building && !_needsReloadAfterAttach && !HasShipmentGridEdit() && !string.IsNullOrEmpty(_revision);
        if (CanConfirmReadback() &&
            Ask("Сверка ведомости", "Исход записи неизвестен. Вы проверили данные и хотите разблокировать запись?") &&
            CanConfirmReadback())
        {
            _shipmentReadback = null;
            SetStatus("Сверка подтверждена вручную. Исход предыдущей записи неизвестен.");
        }
    }

    private async void Shipment_Changed(object sender, SelectionChangedEventArgs e)
    {
        ++_shipmentSelectionGeneration;
        if (!IsLoaded || _building) return;
        if (_quantityBusy || HeaderDirty() ||
            HasShipmentGridEdit())
        {
            // A pending cell commit reserves the operation before Dispatcher.Yield.
            // WPF may still raise selection events in that interval.
            _building = true;
            try { ShipmentCombo.SelectedIndex = _shipments.FindIndex(s => s.Id == _shipmentId); }
            finally { _building = false; }
            if (!_quantityBusy) SetStatus("Сначала сохраните реквизиты или обновите ведомость с отменой правок.");
            return;
        }
        _editingFixedId = 0;
        await ReloadAsync(requestedId: Current?.Id ?? 0, reuseObject: true, requiredReadback: false);
    }

    private async void NewShipment_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null) { await CreateScopedShipmentAsync(); return; }
        if (!CanStartWrite || !RequireSavedHeader()) return;
        var revision = ServerRevision();
        var originalShipments = _shipments.ToArray();
        await RunOperationAsync(async () =>
        {
            var createdId = await Task.Run(() => SqlServerShipments.Create(
                _connectionString, _objectId, revision, originalShipments));
            return new OperationOutcome("Ведомость создана.", Committed: true, ShipmentId: createdId);
        });
    }

    private void ShipmentMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || Current is not { } current ||
            !(CanStartWrite || CanStartScopedWrite && ScopedKindEnabled(SqlServerShipments.OwnedShipmentDelete.FixtureKind))) return;
        var id = current.Id;
        var revision = ServerRevision();
        var attachment = _attachmentGeneration;
        var load = _loadGeneration;
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        var canDelete = !current.Fixed && !HeaderDirty();
        var delete = ContextMenuIcons.Create("Удалить ведомость…", "Trash", canDelete, danger: true);
        delete.ToolTip = current.Fixed
            ? "Ведомость уже выдана. Сначала снимите отметку «Ведомость выдана (фиксация)»."
            : !canDelete
                ? "Сначала сохраните реквизиты ведомости."
                : "Удалить текущую черновую ведомость после подтверждения.";
        ToolTipService.SetShowOnDisabled(delete, true);
        delete.Click += (_, _) =>
        {
            if ((CanStartWrite || CanStartScopedWrite && ScopedKindEnabled(
                    SqlServerShipments.OwnedShipmentDelete.FixtureKind)) &&
                Current is { Fixed: false } selected && selected.Id == id && ServerRevision() == revision &&
                attachment == _attachmentGeneration && load == _loadGeneration && Equals(selected, current))
                DeleteShipment_Click(sender, new RoutedEventArgs());
            else
                SetStatus("Ведомость или данные изменились. Откройте меню заново.");
        };
        menu.Items.Add(delete);
        menu.IsOpen = true;
    }

    private async void DeleteShipment_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null) { await DeleteScopedShipmentAsync(); return; }
        if (!CanStartWrite || !RequireSavedHeader() || Current is not { Fixed: false } current) return;
        var revision = ServerRevision();
        var scope = CaptureWholeShipmentScope(current);
        await WriteQuantityAsync(() => SqlServerShipments.DeleteList(
            _connectionString, current.Id, revision, _objectId, scope), "Ведомость удалена.",
            confirm: () => Ask("Удаление ведомости",
                $"Удалить черновик {SqlServerShipments.TitleOf(current.Number)} от {current.Date:dd.MM.yyyy}?\n" +
                $"Строк в ведомости: {current.Lines}. Смета и складские движения не изменятся.\n" +
                "Восстановление черновика не предусмотрено."));
    }

    // Compare with the loaded header, not a newly selected ListBox item.
    private bool HeaderDirty() => HasPublishedShipment && HasHeaderDraft();

    // Unloading invalidates the revision, but does not make unsaved text disposable.
    private bool HasHeaderDraft()
    {
        var loaded = _shipments.FirstOrDefault(s => s.Id == _shipmentId);
        return loaded is not null && (!loaded.Fixed || _editingFixedId == loaded.Id) &&
            (NumberBox.Text.Trim() != loaded.Number || DateBox.SelectedDate?.Date != loaded.Date.Date ||
             RecipientBox.Text.Trim() != loaded.Recipient || IssuedByBox.Text.Trim() != loaded.IssuedBy);
    }

    private bool RequireSavedHeader()
    {
        if (!HeaderDirty()) return true;
        SetStatus("Сначала сохраните реквизиты ведомости кнопкой «Сохранить реквизиты».");
        return false;
    }

    private void Header_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; SaveHeader_Click(sender, e); }
    }

    private async void SaveHeader_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null) { await SaveScopedHeaderAsync(); return; }
        if (!CanStartWrite || !IsEditable || Current is not { } current || !HeaderDirty()) return;
        var number = NumberBox.Text.Trim();
        var recipient = RecipientBox.Text.Trim();
        var issuedBy = IssuedByBox.Text.Trim();
        if (number.Length == 0 || DateBox.SelectedDate is not { } date)
        {
            SetStatus("Укажите номер и корректную дату ведомости.");
            return;
        }
        var revision = ServerRevision();
        var scope = current.Fixed ? CaptureWholeShipmentScope(current) :
            new SqlServerShipments.RowWriteScope(_objectId, current, Array.Empty<SqlServerShipments.RowWriteEvidence>());
        await WriteQuantityAsync(() => SqlServerShipments.SaveDetails(
            _connectionString, current.Id, number, date, recipient, issuedBy, current.Fixed, revision, _objectId, scope),
            "Реквизиты сохранены.");
    }

    private async void EditFixed_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null)
        {
            if (!CanStartScopedWrite || Current is not { Fixed: true } scopedFixed ||
                _objectSnapshot is not { } obj || !ScopedCanEditFixedHeader(scopedFixed,obj)) return;
            if (!Ask("Изменить выданную ведомость", "Изменения сразу отразятся в складских движениях. Продолжить?")) return;
            if (!CanStartScopedWrite || Current is not { } selected || !Equals(selected, scopedFixed)) return;
            _editingFixedId = scopedFixed.Id;
            _requestedRowFilter = 0;
            await ReloadAsync(reuseObject: true, requiredReadback: false);
            return;
        }
        if (!CanStartWrite || Current is not { Fixed: true } current) return;
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var generation = _loadGeneration;
        if (!Ask("Изменить выданную ведомость", "Изменения сразу отразятся в складских движениях. Продолжить?") ||
            !CanStartWrite || attachment != _attachmentGeneration || generation != _loadGeneration ||
            _revision != revision || !Equals(Current, current)) return;
        _editingFixedId = current.Id;
        _requestedRowFilter = 0;
        await ReloadAsync(reuseObject: true, requiredReadback: false);
    }

    private async void FinishFixed_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null)
        {
            if (!CanStartScopedWrite || !IsEditingFixed || !RequireSavedHeader()) return;
            _editingFixedId = 0;
            await ReloadAsync(reuseObject: true, requiredReadback: false);
            return;
        }
        if (!CanStartWrite || !IsEditingFixed || !RequireSavedHeader()) return;
        _editingFixedId = 0;
        await ReloadAsync(reuseObject: true, requiredReadback: false);
    }

    private bool Ask(string title, string message) =>
        MessageBox.Show(Window.GetWindow(this), message, title, MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void Fixed_Changed(object sender, RoutedEventArgs e)
    {
        if (_building || Current is not { } current) return;
        if (_scopedNonce is not null)
        {
            var requestedFix=FixedCheck.IsChecked==true;
            _building = true;
            try { FixedCheck.IsChecked = current.Fixed; }
            finally { _building = false; }
            if(requestedFix!=current.Fixed) await SetScopedFixedAsync(current,requestedFix);
            return;
        }
        var fix = FixedCheck.IsChecked == true;
        if (fix == current.Fixed) return;
        // Checkbox represents persisted state, including on cancellation or a failed write.
        _building = true;
        try { FixedCheck.IsChecked = current.Fixed; }
        finally { _building = false; }
        if (!CanStartWrite || IsEditingFixed || !RequireSavedHeader()) return;
        var revision = ServerRevision();
        var scope = CaptureWholeShipmentScope(current);
        if (fix)
        {
            if (current.Lines == 0)
            {
                SetStatus("Ведомость пустая — добавьте позиции перед выдачей.");
                return;
            }
            var over = _rows.Count(row => row.StockOverrun);
            var message = $"Выдать на объект {current.Lines} поз. " +
                $"({current.Date:dd.MM.yyyy})?\n\nПозиции спишутся со склада и отразятся в закупках.";
            if (over > 0) message += $"\n\nВнимание: {over} поз. — больше, чем есть на складе.";
            await WriteQuantityAsync(() => SqlServerShipments.Fix(
                _connectionString, current.Id, revision, _objectId, scope), "Ведомость проведена.",
                confirm: () => (!string.IsNullOrWhiteSpace(current.Recipient) ||
                    Ask("Кому выдаём?", "Получатель не указан. Всё равно выдать?")) &&
                    Ask("Выдать на объект", message));
        }
        else
            await WriteQuantityAsync(() => SqlServerShipments.Unfix(
                _connectionString, current.Id, revision, _objectId, scope), "Выдача отменена: позиции возвращены на склад.",
                confirm: () => Ask("Отменить выдачу", "Отменить выдачу по этой ведомости?\n\nПозиции вернутся на склад."));
    }

    private bool RowVisible(object item)
    {
        if (item is not ShipmentPreviewRow row) return false;
        var filter = EffectiveShipmentFilter;
        if (filter == 2 && !row.InShipment) return false;
        // Python: «В ведомости» всегда показывает строки всех документов объекта.
        if (filter != 2 && DocumentFilter.SelectedItem is SqlServerShipments.ShipmentDocument { Id: > 0 } document &&
            row.ContractId != document.Id) return false;
        if (filter == 1 && !row.InShipment && (row.Stock <= 0.000001m || row.Remaining <= 0.000001m)) return false;
        return ShipmentSearchMatches(row);
    }

    private void RowFilter_Changed(object sender, SelectionChangedEventArgs e) => RefreshRowFilter();
    private void RowSearch_Changed(object sender, TextChangedEventArgs e) => RefreshRowFilter();

    private void ClearShipmentSearch_Click(object sender, RoutedEventArgs e)
    {
        GridSearchDebounce.ClearAndFocus(RowSearch);
    }

    private void RefreshRowFilter()
    {
        if (!FilterOwnerCurrent) return;
        if (!_building && !_quantityBusy && !HasShipmentGridEdit() &&
            LinesGrid?.ItemsSource is ListCollectionView { IsEditingItem: false } view)
        {
            var state = CaptureGridState();
            view.Refresh();
            if (HasShipmentGridEdit() || !ReferenceEquals(LinesGrid.ItemsSource, view)) return;
            RestoreGridState(state, view);
            RefreshScopedDraftAddButton();
        }
    }

    // Select only visible rows of this exact group, then reuse the existing atomic
    // add/stock/remove actions. Never select another system with the same caption.
    private void SelectSystem_Click(object sender, RoutedEventArgs e)
    {
        if (_building || _quantityBusy || sender is not Button { DataContext: CollectionViewGroup group }) return;
        var rows = group.Items.OfType<ShipmentPreviewRow>().Where(RowVisible).ToList();
        if (rows.Count == 0) return;
        if (!GridSelectionScope.SelectRows(LinesGrid, rows)) return;
        SetStatus($"Выбрана система: {rows.Count} поз. Можно добавить или убрать выбранные строки.");
    }

    private async void AddRows_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null) { await AddScopedDraftRowsAsync(); return; }
        await AddVisibleRows(false);
    }
    private async void StockRows_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null) { await AddScopedDraftRowsAsync(onlyStock:true); return; }
        await AddVisibleRows(true);
    }

    private SqlServerShipments.RowWriteScope CaptureShipmentRowScope(
        SqlServerShipments.ShipmentInfo current, IEnumerable<ShipmentPreviewRow> rows) =>
        new(_objectId, current, rows.Select(row => row.WriteEvidence).OfType<SqlServerShipments.RowWriteEvidence>().ToArray());

    private async void RemoveRows_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null) { await RemoveScopedDraftRowsAsync(); return; }
        if (!CanStartWrite || !IsEditable || !RequireSavedHeader() || Current is not { } current) return;
        var selected = GridSelectionScope.Rows(LinesGrid).OfType<ShipmentPreviewRow>().ToArray();
        if (!CurrentShipmentSelection(selected) ||
            selected.Any(row => !row.InShipment || !row.CanChange))
        {
            SetStatus("Выделите только доступные строки текущей ведомости. Ничего не удалено.");
            return;
        }
        var ids = selected.Select(row => row.PositionId).Distinct().ToArray();
        if (ids.Length == 0)
        {
            SetStatus("Выделите строки, которые нужно убрать из ведомости.");
            return;
        }
        var revision = ServerRevision();
        var scope = CaptureShipmentRowScope(current, selected);
        await WriteQuantityAsync(() => SqlServerShipments.RemoveRowsBatch(
            _connectionString, current.Id, ids, revision, current.Fixed, _objectId, scope),
            $"Убрано {ids.Length} строк одной транзакцией.",
            confirm: () => Ask("Удаление строк",
                $"Убрать {ids.Length} поз. из ведомости {SqlServerShipments.TitleOf(current.Number)}?" +
                (current.Fixed ? "\nКоличество вернётся на склад, связанные движения изменятся." :
                    "\nСмета и складские движения не изменятся.")),
            changedPositions: ids, targetCurrent: () => CurrentShipmentSelection(selected));
    }

    private async Task AddVisibleRows(bool onlyStock)
    {
        if (!CanStartWrite || !IsEditable || !RequireSavedHeader() || Current is not { } current) return;
        var selected = GridSelectionScope.Rows(LinesGrid).OfType<ShipmentPreviewRow>().ToArray();
        if (GridSelectionScope.HasSelection(LinesGrid) && !CurrentShipmentSelection(selected))
        {
            SetStatus("Выбор изменился или содержит скрытые строки. Выделите позиции заново.");
            return;
        }
        // Do not enumerate/copy the entire view when the user selected rows.
        // Recheck the live predicate on the all-visible path as well, because
        // a search change may have been deferred during an active edit.
        IEnumerable<ShipmentPreviewRow> source = selected.Length > 0 ? selected :
            (LinesGrid.ItemsSource as ListCollectionView)?.OfType<ShipmentPreviewRow>().Where(RowVisible)
                ?? Enumerable.Empty<ShipmentPreviewRow>();
        var candidates = source.Where(r => r.CanChange && !r.InShipment).ToArray();
        var entries = candidates.Select(r => (PositionId: r.PositionId,
                Qty: onlyStock ? ShipmentQuantityPolicy.FromAvailableStock(r.Stock, r.Remaining) : r.Suggested))
            .Where(r => r.Qty > 0.000001m).ToList();
        if (entries.Count == 0)
        {
            SetStatus("Нет доступных позиций для добавления.");
            return;
        }
        var revision = ServerRevision();
        var entryIds = entries.Select(r => r.PositionId).ToHashSet();
        var scope = CaptureShipmentRowScope(current, candidates.Where(row => entryIds.Contains(row.PositionId)));
        await WriteQuantityAsync(() => SqlServerShipments.AddRowsBatch(
            _connectionString, current.Id, entries, revision, current.Fixed, _objectId, scope), $"Добавлено {entries.Count} строк одной транзакцией.",
            confirm: () => selected.Length > 0 || Ask("Добавление в ведомость",
                $"Добавить {entries.Count} позиций из всех отфильтрованных строк?"),
            changedPositions: entries.Select(entry => entry.PositionId).ToArray(),
            targetCurrent: () => selected.Length > 0 ? CurrentShipmentSelection(selected) :
                !GridSelectionScope.HasSelection(LinesGrid) && CurrentShipmentFilterEntries(onlyStock, entries));
    }

    private async void MarkRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox check || check.DataContext is not ShipmentPreviewRow row) return;
        // The checkbox reflects committed state only. Reload it on success or failure.
        check.IsChecked = row.InShipment;
        if (!CanStartWrite || !IsEditable || !RequireSavedHeader() || !row.CanChange ||
            !CurrentShipmentRow(row) || Current is not { } current) return;
        var qty = row.InShipment ? 0m : row.Suggested;
        if (!row.InShipment && qty <= 0.000001m)
        {
            SetStatus("По этой позиции всё уже выдано.");
            return;
        }
        var revision = ServerRevision();
        var scope = CaptureShipmentRowScope(current, new[] { row });
        await WriteQuantityAsync(() => SqlServerShipments.SetQty(
            _connectionString, current.Id, row.PositionId, qty, false, revision, current.Fixed, _objectId, scope),
            row.InShipment ? "Позиция убрана из ведомости." : "Позиция добавлена в ведомость.",
            changedPositions: new[] { row.PositionId }, targetCurrent: () => CurrentShipmentRow(row));
    }

    private sealed record QuantityEditSnapshot(ShipmentPreviewRow Row, long ShipmentId, string Revision,
        long Attachment, long Generation, long EditingFixedId, decimal RecordedQty);
    private QuantityEditSnapshot? _quantityEditSnapshot;

    private void LinesGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (_building || _quantityBusy) { e.Cancel = true; return; }
        _quantityEditSnapshot = null;
        if(_scopedNonce is not null){BeginScopedDraftQuantityEdit(e);return;}
        if (!CanStartWrite || !IsEditable || !RequireSavedHeader() ||
            !ReferenceEquals(e.Column, QtyColumn) || e.Row.Item is not ShipmentPreviewRow { CanChange: true } row ||
            !CurrentShipmentRow(row) || Current is not { } current)
        {
            e.Cancel = true;
            return;
        }
        _shipmentSnapshotMayReuse = false; // TwoWay input may survive even a cancelled edit.
        _quantityEditSnapshot = new(row, current.Id, _revision, _attachmentGeneration,
            _loadGeneration, _editingFixedId, row.RecordedQty);
    }

    private async void LinesGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) { _quantityEditSnapshot = null; _scopedQuantityEdit=null; return; }
        if(_scopedNonce is not null){await EndScopedDraftQuantityEditAsync(e);return;}
        if (_building || !CanStartWrite || !IsEditable || !RequireSavedHeader()) { e.Cancel = true; return; }
        if (e.Row.Item is not ShipmentPreviewRow { CanChange: true } row ||
            !CurrentShipmentRow(row) || Current is not { } current) { e.Cancel = true; return; }
        // Do not dispatch by a translated header ("Кол-во" was renamed).
        if (!ReferenceEquals(e.Column, QtyColumn) || e.EditingElement is not TextBox editor ||
            _quantityEditSnapshot is not { } original || !ReferenceEquals(original.Row, row) ||
            original.ShipmentId != current.Id || original.Revision != _revision ||
            original.Attachment != _attachmentGeneration || original.Generation != _loadGeneration ||
            original.EditingFixedId != _editingFixedId)
        {
            e.Cancel = true;
            SetStatus("Редактирование устарело. Отмените ввод и обновите ведомость.");
            return;
        }
        var input = editor.Text.Trim();
        if (!ShipmentQuantityPolicy.TryParseEdit(input, out var qty))
        {
            SetStatus("Количество: 0 для удаления или больше 0,000001, до 1 млрд, не более 6 знаков после запятой.");
            e.Cancel = true;
            return;
        }
        _quantityEditSnapshot = null;
        if (qty == original.RecordedQty) return;
        var revision = ServerRevision();
        var allowOver = ShipmentQuantityPolicy.ExceedsRemaining(row.Remaining, qty);
        // Reserve the operation synchronously, then let WPF finish the edit transaction.
        var scope = CaptureShipmentRowScope(current, new[] { row });
        await WriteQuantityAsync(() => SqlServerShipments.SetQty(
            _connectionString, current.Id, row.PositionId, qty, allowOver, revision, current.Fixed, _objectId, scope),
            "Количество сохранено.",
            confirm: () => !allowOver || Ask("Больше, чем по смете",
                $"По смете осталось выдать {Num(row.Remaining)}.\nВыдать {Num(qty)} — больше сметы?"),
            defer: true, changedPositions: new[] { row.PositionId }, targetCurrent: () => CurrentShipmentRow(row));
    }

    private sealed record OperationOutcome(string Message, bool Reload = true, bool Committed = false, long? ShipmentId = null);

    private bool CurrentShipmentSourceRow(ShipmentPreviewRow row) =>
        RowVisible(row) && GridRowSequence.ContainsIndexedReference(_rows,
            _shipmentRowIndex ??= GridRowSequence.UniqueIndices(_rows, item => item.PositionId),
            row, item => item.PositionId);

    private bool CurrentShipmentRow(ShipmentPreviewRow row) =>
        CurrentShipmentSourceRow(row) && GridSelectionScope.IsCurrentRow(LinesGrid, row);

    private bool CurrentShipmentSelection(IReadOnlyList<ShipmentPreviewRow> selected) =>
        selected.Count > 0 && GridSelectionScope.MatchesRows(LinesGrid, selected) &&
        selected.All(CurrentShipmentSourceRow);

    private bool CurrentShipmentFilterEntries(bool onlyStock, IReadOnlyList<(long PositionId, decimal Qty)> expected) =>
        LinesGrid.ItemsSource is ListCollectionView view &&
        view.OfType<ShipmentPreviewRow>().Where(row => RowVisible(row) && row.CanChange && !row.InShipment)
            .Select(row => (row.PositionId, Qty: onlyStock ? ShipmentQuantityPolicy.FromAvailableStock(row.Stock, row.Remaining) : row.Suggested))
            .Where(row => row.Qty > 0.000001m).SequenceEqual(expected);

    private Task WriteQuantityAsync(Func<SqlServerDatabase.SaveResult> write, string success,
        Func<bool>? confirm = null, bool defer = false, IReadOnlyList<long>? changedPositions = null,
        Func<bool>? targetCurrent = null)
    {
        if (Current is not { } captured || !CanStartWrite) return Task.CompletedTask;
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var load = _loadGeneration;
        var editingFixed = _editingFixedId;
        bool CurrentTarget() => LegacyAdmissionCurrent && IsLoaded && IsVisible && _quantityBusy && !_building && !_needsReloadAfterAttach &&
            attachment == _attachmentGeneration && load == _loadGeneration &&
            _shipmentId == captured.Id && Equals(Current, captured) &&
            _editingFixedId == editingFixed && _revision == revision && _snapshotCanWrite &&
            (targetCurrent is null || targetCurrent());
        return RunOperationAsync(async () =>
        {
            if (!CurrentTarget()) return new OperationOutcome("Ведомость или выбор изменились. Запись не начата.");
            if (confirm is not null && !confirm()) return new OperationOutcome("Операция отменена.");
            if (!CurrentTarget()) return new OperationOutcome("Ведомость или выбор изменились. Запись не начата.");
            var saved = await Task.Run(write);
            if (!saved.Saved) return new OperationOutcome("Ошибка: " + saved.Error);
            if (changedPositions is not null && !saved.MergedConcurrentChanges)
            {
                // Never retry a committed write just because a read or UI patch failed.
                try
                {
                    if (await TryApplyChangedRowsAsync(changedPositions, saved.Revision))
                        return new OperationOutcome(success, Reload: false, Committed: true);
                }
                catch (Exception) { /* safely reload the whole committed shipment below */ }
            }
            return new OperationOutcome(success, Committed: true);
        }, defer);
    }

    private async Task RunOperationAsync(Func<Task<OperationOutcome>> operation, bool defer = false)
    {
        if (!CanStartWrite) return;
        _quantityBusy = true;
        var attachment = _attachmentGeneration;
        var shipmentId = _shipmentId;
        var reload = true;
        try
        {
            if (defer)
            {
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                if (!LegacyAdmissionCurrent || !IsLoaded || !IsVisible || attachment != _attachmentGeneration) return;
                if (GridEditInteraction.EditingCellContent(LinesGrid) is not null ||
                    !LinesGrid.CommitEdit(DataGridEditingUnit.Row, true) || HasShipmentGridEdit())
                {
                    reload = false;
                    SetStatus("Завершите редактирование строки. В SQL ничего не записано.");
                    return;
                }
            }
            if (!LegacyAdmissionCurrent || !IsLoaded || !IsVisible || attachment != _attachmentGeneration) return;
            IsEnabled = false;
            SetStatus("Сохранение…");
            var outcome = await operation();
            reload = outcome.Reload;
            if (outcome.Committed && reload)
            {
                _shipmentReadback = new ShipmentReadback(outcome.ShipmentId ?? shipmentId, outcome.Message,
                    Committed: true, MustMatchTarget: outcome.ShipmentId.HasValue);
                SetStatus("SQL-запись подтверждена. Сверка ведомости…");
            }
            else
                SetStatus(outcome.Message);
        }
        catch (Exception ex)
        {
            _shipmentReadback = new ShipmentReadback(shipmentId, ex.Message, Committed: false);
            SetStatus("Результат операции не подтверждён: " + ex.Message + ". Не повторяйте до сверки.");
        }
        finally
        {
            var receiptVisibility = _receiptVisibilityGeneration;
            try
            {
                if (_shipmentReadback is not null)
                {
                    _revision = "";
                    _needsReloadAfterAttach = true;
                }
                if (IsLoaded && (reload || _needsReloadAfterAttach)) await ReloadAsync(preserveStatus: true);
            }
            catch (Exception ex)
            {
                _revision = "";
                _needsReloadAfterAttach = true;
                SetStatus(ShipmentReadbackFailure(_shipmentReadback, ex));
            }
            finally
            {
                _building = false;
                _quantityBusy = false;
                IsEnabled = LegacyAdmissionCurrent;
                // A reattach during the mandatory readback could not start a
                // clean read while the operation owned the pane.
                if (attachment != _attachmentGeneration) ResumeShipmentReadIfNeeded();
                else if (_shipmentReadback is not null && receiptVisibility != _receiptVisibilityGeneration)
                    ResumeShipmentReadIfNeeded();
            }
        }
    }

    private void SetStatus(string message)
    {
        if (IsLoaded && IsVisible) FooterText.Text = message;
    }
    /// <summary>Export the selected shipment exactly as recorded, not the grid's pending edits.</summary>
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartRead || !RequireSavedHeader()) return;
        await ExportShipmentAsync(pdf: false);
    }

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartRead || !RequireSavedHeader()) return;
        await ExportShipmentAsync(pdf: true);
    }

    private bool _shipmentExportBusy;
    private async Task ExportShipmentAsync(bool pdf)
    {
        if (_shipmentExportBusy || Current is not { } current) return;
        var revision = _revision;
        var nonce = _scopedNonce;
        var displayed = _objectSnapshot?.Cursor;
        var basis = _objectSnapshot;
        var visibleLines = _scopedPublishedPrintLines;
        if (nonce is not null && (displayed is not { IsPartial: false } || visibleLines is null ||
            visibleLines.Count != current.Lines || basis?.EnabledKinds is null)) return;
        var floor = displayed;
        SqlWriteFeedCursor? verified = null;
        var attachment = _attachmentGeneration;
        var load = _loadGeneration;
        var visit = _receiptVisibilityGeneration;
        var selection = _shipmentSelectionGeneration;
        SqlServerShipmentPrintData.Snapshot? rendered = null;
        const string prefix = "Выдача на объект: ";
        var caption = CaptionText.Text;
        var objectName = caption.StartsWith(prefix, StringComparison.Ordinal) ? caption[prefix.Length..] : caption;
        var name = "Ведомость № " + current.Number + " — " + caption.Replace(prefix, "");
        SqlServerShipmentPrintData.Snapshot ReadPrint()
        {
            if (nonce is not null)
                return rendered = SqlServerShipmentPrintData.ReadOwnedOnWorker(_connectionString, nonce, _objectId, current,
                    displayed!, floor!, objectName, visibleLines!, basis!.EnabledKinds!);
            using var conn = SqlServerDatabase.Open(_connectionString);
            SqlWriteClientAdmission.RequireLegacyWorkspace(conn);
            return SqlServerShipmentPrintData.Read(conn, _objectId, current.Id, revision);
        }

        async Task RequireFresh(System.Threading.CancellationToken token) =>
            verified = await SqlServerShipmentPrintData.RequireOwnedPrintCurrentAsync(_connectionString, nonce!,
                _objectId, current.Id, rendered, token);

        bool ExportFloorCurrent()
        {
            var live = _scopedLiveCursor is null ? _scopedShipmentCursor : _scopedLiveCursor();
            if (live is not { IsPartial: false }) return false;
            if (verified is not null) return verified.IsCompletedContinuationOf(live);
            if (rendered?.ReadCursor is { } reading)
                return reading.IsCompletedContinuationOf(live) || live.IsCompletedContinuationOf(reading);
            if (live.IsCompletedContinuationOf(floor)) floor = live;
            else if (floor?.IsCompletedContinuationOf(live) != true) return false;
            return true;
        }

        bool CurrentExport() => ReadAdmissionCurrent && IsLoaded && IsVisible &&
            attachment == _attachmentGeneration && load == _loadGeneration &&
            Equals(Current, current) &&
            (nonce is null || !_needsReloadAfterAttach && !_building &&
                visit == _receiptVisibilityGeneration && selection == _shipmentSelectionGeneration &&
                ReferenceEquals(basis, _objectSnapshot) && current.Id == _shipmentId &&
                ReferenceEquals(visibleLines, _scopedPublishedPrintLines) && CaptionText.Text == caption &&
                ReferenceEquals(displayed, _objectSnapshot?.Cursor) &&
                ReferenceEquals(displayed, _scopedShipmentCursor) && ExportFloorCurrent());

        _shipmentExportBusy = true;
        _scopedShipmentPoll?.Cancel();
        try
        {
            // The common staged file saver evaluates this on the UI thread
            // before/after the dialog and again before publishing the file.
            Func<bool>? publishGuard = nonce is null ? null : CurrentExport;
            var saved = pdf
                ? await ContractDocumentSave.PdfAsync(Window.GetWindow(this), name,
                    () => ShipmentPdfForms.Create(ReadPrint()), isCurrent: publishGuard,
                    requireFresh: nonce is null ? null : RequireFresh)
                : await ContractDocumentSave.XlsxAsync(Window.GetWindow(this), name,
                    () => ShipmentExcelForms.Create(ReadPrint()), default, isCurrent: publishGuard,
                    requireFresh: nonce is null ? null : RequireFresh);
            if (saved && CurrentExport())
                MarkShipmentExported(current.Id);
        }
        finally { _shipmentExportBusy = false; }
    }

}
