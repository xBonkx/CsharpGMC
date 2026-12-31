using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

/// <summary>Строка предпросмотра переноса расценок (rate_transfer_dialog.PreviewModel).</summary>
public sealed class RatePreviewRow(TransferRow row) : INotifyPropertyChanged
{
    internal TransferRow Row { get; } = row;
    private bool _included;
    public bool Included { get => _included; set { _included = value; Changed(); IncludedChanged?.Invoke(this, value); } }
    public event Action<RatePreviewRow, bool>? IncludedChanged;
    public string SourceLabel { get; init; } = "";
    public string TargetLabel { get; init; } = "";
    public string CurrentPrice { get; init; } = "";
    public string SourcePrice { get; init; } = "";
    public string ResultText { get; init; } = "";
    public bool NeedsReview { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// «Скопировать расценки» — цены работ/материалов из другого КП в текущее
/// (rate_transfer_dialog.py): источник, совпадения, ручной выбор конфликтов,
/// предпросмотр с защитой цен актов/этапов и подтверждением нулевых цен.
/// </summary>
public partial class RateTransferDialog : Window
{
    private readonly int _targetId;
    private readonly string _connectionString;
    private readonly string _expectedRevision;
    private readonly Func<bool> _canApply;
    private readonly Func<Func<SqlServerRateTransfer.Receipt>, Task<SqlServerRateTransfer.Receipt>>? _execute;
    internal sealed record OwnedSession(Guid Session, Func<bool> Ready, Func<int, bool> SourceCurrent,
        Func<int, bool, bool, Task<SqlServerRateTransfer.OwnedOriginal>> Capture,
        Func<SqlServerRateTransfer.OwnedCommand, Task> Submit);
    private readonly OwnedSession? _owned;
    private SqlServerRateTransfer.OwnedOriginal? _ownedOriginal;
    private int _previewGeneration;
    private bool _applying;
    public bool WriteAttempted { get; private set; }
    private readonly List<(int Id, int ObjectId, string Title)> _docs = new();
    private TransferData? _data;
    private List<TransferRow> _rows = new();
    private readonly Dictionary<int, int> _manual = new();
    private readonly HashSet<int> _excluded = new();
    private readonly HashSet<int> _allowZero = new();
    private int[] _fields = RateFields.Work;

    /// <summary>Итог переноса: перенесённых цен, позиций, СМР работ после переноса.</summary>
    public SqlServerRateTransfer.Receipt? ResultData { get; private set; }

    public RateTransferDialog(string connectionString, int targetId, string targetTitle,
        string expectedRevision, Func<bool> canApply,
        Func<Func<SqlServerRateTransfer.Receipt>, Task<SqlServerRateTransfer.Receipt>> execute)
    {
        _connectionString = connectionString;
        _targetId = targetId;
        _expectedRevision = expectedRevision;
        _canApply = canApply;
        _execute = execute;
        Initialize(targetTitle, loadLegacy: true);
    }

    internal RateTransferDialog(int targetId, int targetObject, string targetTitle,
        IReadOnlyList<(int Id, int ObjectId, string Title)> sources, OwnedSession owned)
    {
        _targetId = targetId;
        _targetObject = targetObject;
        _connectionString = "";
        _expectedRevision = "";
        _canApply = owned.Ready;
        _owned = owned;
        _docs.AddRange(sources.Where(source => source.ObjectId > 0 && source.Id != targetId)
            .Select(s => (s.Id, s.ObjectId, $"Объект №{s.ObjectId} · КП №{s.Id} · {s.Title}")));
        Initialize(targetTitle, loadLegacy: false);
    }

    private void Initialize(string targetTitle, bool loadLegacy)
    {
        InitializeComponent();
        Closing += (_, args) => { if (_applying) args.Cancel = true; };
        TargetText.Text = "В: " + targetTitle;
        if (_owned is not null)
        {
            AllObjects.Visibility = _docs.Any(d => d.ObjectId != _targetObject) ? Visibility.Visible : Visibility.Collapsed;
            MaterialsCheck.Content = "Закупочные цены и поставщики";
            PreviewGrid.SelectionMode = DataGridSelectionMode.Extended;
            SmrCheck.IsChecked = false;
            SmrCheck.Content = "Вместо цены клиента: расценки СМР";
            OverwriteCheck.Content = "Предлагать замену цены клиента";
            ApplyButton.Content = "Скопировать цену выбранных строк";
        }
        if (loadLegacy) LoadDocs();
        FillSources();
        Loaded += (_, _) =>
        {
            KeepSuppliersCheck.Visibility = _owned is not null && MaterialsCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SourceSearch.Focus();
        };
    }

    private void LoadDocs()
    {
        try
        {
            var targetObject = 0;
            using (var conn = SqlServerDatabase.Open(_connectionString))
            {
                using (var read = new SqlCommand(
                    "SELECT object_id FROM dbo.contracts WHERE id=@id", conn))
                {
                    read.Parameters.AddWithValue("@id", _targetId);
                    targetObject = checked((int)SqlInteger.RequireInt64(read.ExecuteScalar() ?? 0L));
                }
                using var read2 = conn.CreateCommand();
                read2.CommandText =
                    "SELECT c.id, c.object_id, o.name, c.number, c.[date], c.name FROM dbo.contracts c " +
                    "JOIN dbo.objects o ON o.id=c.object_id WHERE c.kind=N'kp' AND c.id != @id " +
                    "ORDER BY o.name, c.[date] DESC, c.id DESC";
                read2.Parameters.AddWithValue("@id", _targetId);
                using var r = read2.ExecuteReader();
                while (r.Read())
                    _docs.Add((SqlInteger.ReadInt32(r, 0),
                        SqlInteger.ReadInt32(r, 1),
                        $"{r.GetValue(2)} · {Documents.ContractTitleText("kp", ToString2(r, 3), ToString2(r, 4), ToString2(r, 5))}"));
            }
            _targetObject = targetObject;
        }
        catch (Exception ex)
        {
            InfoText.Text = "Не удалось прочитать список КП: " + ex.Message;
        }
    }

    private static string ToString2(SqlDataReader r, int i) =>
        r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i)) ?? "";

    private int _targetObject;

    private void FillSources()
    {
        var keep = (SourceCombo.SelectedItem as ComboItem)?.Id;
        var words = GridSearchQuery.Words(SourceSearch.Text);
        SourceCombo.Items.Clear();
        SourceCombo.Items.Add(new ComboItem(null, "Выберите КП-источник"));
        foreach (var (id, objId, title) in _docs)
        {
            if ((AllObjects.IsChecked == true || objId == _targetObject) && GridSearchQuery.MatchesAll(words, title))
                SourceCombo.Items.Add(new ComboItem(id, title));
        }
        var index = SourceCombo.Items.OfType<ComboItem>().ToList()
            .FindIndex(x => x.Id is not null && x.Id == keep);
        SourceCombo.SelectedIndex = index > 0 ? index : 0;
        Invalidate();
    }

    private void Invalidate()
    {
        ++_previewGeneration;
        _data = null;
        _ownedOriginal = null;
        _revision = "";
        _manual.Clear();
        _excluded.Clear();
        _allowZero.Clear();
        _fields = _owned is not null ? OwnedRateFields() : (SmrCheck.IsChecked == true ? RateFields.Work : Array.Empty<int>())
            .Concat(MaterialsCheck.IsChecked == true ? RateFields.Material : Array.Empty<int>())
            .ToArray();
        CheckButton.IsEnabled = (SourceCombo.SelectedItem as ComboItem)?.Id is not null && _fields.Length > 0;
        RefreshRows();
    }

    private void Source_Changed(object sender, RoutedEventArgs e)
    {
        // Selection changes invalidate the preview only. Rebuilding this ComboBox
        // here re-enters SelectionChanged on Clear/SelectedIndex until stack overflow.
        if (IsInitialized) Invalidate();
    }

    private void SourceFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) FillSources();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) FillSources();
    }

    private bool OwnedPurchaseMode => _owned is not null && _fields is [RateFields.PurchasePrice];
    private bool PreservePurchaseSuppliers => OwnedPurchaseMode && KeepSuppliersCheck.IsChecked == true;

    private int[] OwnedRateFields() => MaterialsCheck.IsChecked == true ? [RateFields.PurchasePrice] :
        SmrCheck.IsChecked == true ? RateFields.Work : [RateFields.Price];

    private void Invalidate_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (_owned is not null && (ReferenceEquals(sender, OverwriteCheck) || ReferenceEquals(sender, KeepSuppliersCheck) ||
            ReferenceEquals(sender, SmrCheck) || ReferenceEquals(sender, MaterialsCheck)))
        {
            if (SmrCheck.IsChecked == true && MaterialsCheck.IsChecked == true)
            {
                (ReferenceEquals(sender, SmrCheck) ? MaterialsCheck : SmrCheck).IsChecked = false;
                return; // the other checkbox's event owns the final mode
            }
            var purchase = MaterialsCheck.IsChecked == true;
            KeepSuppliersCheck.Visibility = purchase ? Visibility.Visible : Visibility.Collapsed;
            var work = SmrCheck.IsChecked == true;
            OverwriteCheck.Content = purchase ? "Предлагать замену закупочной цены" :
                work ? "Предлагать замену расценок СМР" : "Предлагать замену цены клиента";
            ApplyButton.Content = purchase ? "Скопировать закупочную цену выбранных строк" :
                work ? "Скопировать расценки выбранных строк" : "Скопировать цену выбранных строк";
            if (purchase != OwnedPurchaseMode)
            {
                Invalidate(); // stock/link absence belongs to a separately captured preview
                return;
            }
            ++_previewGeneration;
            _fields = OwnedRateFields();
            _allowZero.Clear();
            RefreshRows(); // Matching only: reuse the same native source and destination snapshot.
        }
        else Invalidate();
    }

    private void Refresh_Changed(object sender, RoutedEventArgs e) => RefreshRows();

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_applying) return;
        Invalidate();
        if (!CheckButton.IsEnabled) return;
        var sourceId = (SourceCombo.SelectedItem as ComboItem)?.Id;
        if (sourceId is null) return;
        if (_owned is not null)
        {
            await CheckOwnedAsync(sourceId.Value);
            return;
        }
        try
        {
            using var conn = SqlServerDatabase.Open(_connectionString);
            var revision = SqlServerDatabase.Revision(conn);
            if (string.IsNullOrWhiteSpace(revision) || revision != _expectedRevision || !_canApply())
                throw new InvalidOperationException("Документ изменился. Закройте диалог и обновите смету.");
            var data = SqlServerRateTransfer.ReadTransfer(_connectionString, sourceId.Value, _targetId,
                MaterialsCheck.IsChecked == true);
            if (string.IsNullOrWhiteSpace(revision) || revision != SqlServerDatabase.Revision(conn))
                throw new InvalidOperationException("Данные изменились при проверке. Повторите предпросмотр.");
            _data = data;
            _revision = revision;
        }
        catch (InvalidOperationException error)
        {
            InfoText.Text = error.Message;
            return;
        }
        catch (Exception)
        {
            InfoText.Text = "Не удалось прочитать КП. Повторите проверку.";
            return;
        }
        RefreshRows();
    }

    private async Task CheckOwnedAsync(int sourceId)
    {
        if (_owned is not { } owned || !owned.Ready() || !owned.SourceCurrent(sourceId))
        {
            InfoText.Text = "Документ изменился. Закройте диалог и обновите смету.";
            return;
        }
        var fields = _fields.ToArray();
        const bool materials = true; // enables the native price protection reader
        var purchase = OwnedPurchaseMode;
        var generation = _previewGeneration;
        var source = _docs.SingleOrDefault(doc => doc.Id == sourceId);
        if (source.Id != sourceId || source.ObjectId <= 0)
        {
            InfoText.Text = "Источник отсутствует в списке. Обновите список КП.";
            return;
        }
        _applying = true;
        IsEnabled = false;
        try
        {
            var original = await owned.Capture(sourceId, materials, purchase);
            if (!owned.Ready() || !owned.SourceCurrent(sourceId) ||
                generation != _previewGeneration || (SourceCombo.SelectedItem as ComboItem)?.Id != sourceId ||
                !_fields.SequenceEqual(fields) || original.Data.Source.Id != sourceId || original.SourceObject != source.ObjectId ||
                original.Data.Target.Id != _targetId || original.TargetObject != _targetObject)
                throw new SqlWriteDependencyException("Изменился источник или получатель. Повторите предпросмотр.");
            _ownedOriginal = original;
            _data = original.Data;
            RefreshRows();
        }
        catch (SqlWriteDependencyException ex) { InfoText.Text = ex.Message; }
        catch (InvalidOperationException ex) { InfoText.Text = ex.Message; }
        catch (Exception) { InfoText.Text = "Не удалось прочитать КП. Повторите проверку."; }
        finally { _applying = false; IsEnabled = true; }
    }

    private const string OwnedPairUnavailableText = "Не подтверждена обычная строка или цена. Проверьте вложенность, этап и формулу.";

    private bool OwnedPairUnavailable(TransferRow? row) =>
        _ownedOriginal is { } original && row is { Target: { } target } &&
        (!original.HasOwnedOrdinaryRatePair(row.Source.Id, target.Id) ||
            OwnedPurchaseMode && (!original.HasOwnedPurchaseRatePair(row.Source.Id, target.Id) ||
                original.NeedsSupplierSwitch(row.Source.Id,target.Id) && row.SupplierChange is null &&
                    (!PreservePurchaseSuppliers || row.HasChanges) &&
                    !original.KeepsReviewedSupplier(row, OverwriteCheck.IsChecked == true, PreservePurchaseSuppliers) ||
                row.Changes.Length==0 && row.SupplierChange is not null && !original.HasOwnedSupplierOnlyPair(row.Source.Id,target.Id)) ||
            _fields is [RateFields.Price] && !original.HasOwnedCustomerPriceFormulaPair(row.Source.Id,target.Id));

    private void RefreshRows(int? keepSource = null)
    {
        var allRows = _data is null
            ? new List<TransferRow>()
            : RateTransfer.MakePreview(_data, _fields, OverwriteCheck.IsChecked == true,
                _manual, _owned is null ? _excluded : null, _allowZero, includeSuppliers: !PreservePurchaseSuppliers);
        _rows = allRows;
        bool NeedsReview(TransferRow row) => !_excluded.Contains(row.Source.Id) &&
            (OwnedPairUnavailable(row) || RateTransfer.NeedsReview(row.Status) || row.ZeroReview);
        var shown = OnlyReviewCheck.IsChecked == true
            ? allRows.Where(row => NeedsReview(row) ||
                _owned is not null && _manual.ContainsKey(row.Source.Id) && !_excluded.Contains(row.Source.Id)).ToList()
            : allRows;
        var items = new ObservableCollection<RatePreviewRow>();
        foreach (var row in shown)
        {
            var sourceId = row.Source.Id;
            var item = new RatePreviewRow(row)
            {
                Included = !_excluded.Contains(sourceId),
                SourceLabel = row.Source.SystemLabel + "\n" + row.Source.Name,
                TargetLabel = row.Target is null ? "—" : row.Target.SystemLabel + "\n" + row.Target.Name,
                CurrentPrice = row.Target is null ? "—" : Prices(row.Target, _fields),
                SourcePrice = Prices(row.Source, _fields),
                ResultText = _excluded.Contains(sourceId) ? "Исключено" :
                    OwnedPairUnavailable(row) && OwnedPurchaseMode ? "Проверьте формулу, поставщика и связи позиции с этапами, комплектующими или актами. Для новой закупки нужна позиция без движений и выдач." :
                    OwnedPairUnavailable(row) ? OwnedPairUnavailableText : row.Status,
                NeedsReview = NeedsReview(row),
            };
            item.IncludedChanged += (_, included) =>
            {
                if (included) _excluded.Remove(sourceId);
                else _excluded.Add(sourceId);
                RefreshRows();
            };
            items.Add(item);
        }
        PreviewGrid.ItemsSource = items;
        if (keepSource is int selected)
            PreviewGrid.SelectedItem = items.FirstOrDefault(item => item.Row.Source.Id == selected);
        var count = _rows.Where(r => !OwnedPairUnavailable(r)).Sum(r => r.Changes.Length);
        ApplyButton.IsEnabled = _rows.Any(r => r.HasChanges);
        if (_data is null)
            InfoText.Text = _owned is not null && SourceCombo.Items.Count == 1
                ? _docs.Count == 0 ? "Других обычных КП для переноса не найдено."
                    : AllObjects.Visibility == Visibility.Visible && AllObjects.IsChecked != true
                        ? "Выберите «Все объекты» или очистите поиск." : "Нет подходящих КП. Очистите поиск."
                : "Выберите источник и проверьте совпадения.";
        else
        {
            var all = _rows;
            var offered = _owned is null
                ? $"К переносу цен: {count}, поставщиков: {_rows.Count(r => r.SupplierChange is not null)}"
                : $"Подходящих строк: {all.Count(r => r.HasChanges && !_excluded.Contains(r.Source.Id) && !OwnedPairUnavailable(r))}. Выделите строки с Ctrl или Shift, сохранятся только они. Копируются значения, не формулы.";
            InfoText.Text =
                $"Точных совпадений: {all.Count(r => r.Exact)} · {offered} · " +
                $"Уже с ценами: {all.Count(r => r.Status == "Уже есть расценки")} · " +
                $"Не найдено: {all.Count(r => r.Status == "Не найдено")} · " +
                $"На проверку: {all.Count(NeedsReview)}";
        }
        UpdateReviewActions();
    }

    private string PurchaseSupplier(RateRow row)
    {
        if (_ownedOriginal is { } reviewed && reviewed.Rows.TryGetValue(row.Id,out var native) && native.Supplier is long id)
            return native.RetainedPlan?.SupplierName is { } name ? $"{name} (№{id})" : $"№{id} (не подтверждён)";
        return string.IsNullOrWhiteSpace(row.Supplier) ? "—" : row.Supplier;
    }

    private string Prices(RateRow row, int[] fields) =>
        string.Join("\n", fields.Select(f =>
            $"{RateFields.Short[f]}: {(row.Rate(f) is { } v ? Money.Format(v) : "—")}"))
        + (fields.Contains(RateFields.PurchasePrice) ? "\nПоставщик: " + PurchaseSupplier(row) : "");

    private sealed record ComboItem(int? Id, string Title)
    {
        public override string ToString() => Title;
    }

    private void Choose_Click(object sender, RoutedEventArgs e) => ChoosePosition();

    private void Zero_Click(object sender, RoutedEventArgs e)
    {
        if (_owned is not null && PreviewGrid.SelectedItems.Count > 1)
        {
            if (!SelectedZerosReady()) return;
            var approved = OwnedSelection().Select(r => r.Source.Id).ToHashSet();
            _allowZero.UnionWith(approved); // Preview only; Apply still confirms the replacement.
            RefreshRows();
            _restoringRateSelection = true;
            try
            {
                foreach (var item in PreviewGrid.Items.OfType<RatePreviewRow>().Where(i => approved.Contains(i.Row.Source.Id)))
                    PreviewGrid.SelectedItems.Add(item);
            }
            finally { _restoringRateSelection = false; UpdateReviewActions(); }
            return;
        }
        var row = SelectedRow();
        if (row is { } selected && selected.ZeroReview && !OwnedPairUnavailable(selected) &&
            (_owned is null || OwnedTargetReviewed(selected)))
        {
            _allowZero.Add(selected.Source.Id);
            RefreshRows(_owned is not null ? selected.Source.Id : null);
        }
    }

    // A sorted DataGrid displays a different order than MakePreview.
    private TransferRow? SelectedRow() => (PreviewGrid.SelectedItem as RatePreviewRow)?.Row;

    private bool OwnedTargetReviewed(TransferRow? row) =>
        row is { Target: { } target } && (row.Exact ||
            _manual.TryGetValue(row.Source.Id, out var picked) && picked == target.Id);

    private TransferRow[] OwnedSelection() => PreviewGrid.SelectedItems.OfType<RatePreviewRow>().Select(item => item.Row).ToArray();

    private bool SelectedZerosReady() =>
        _ownedOriginal is not null && PreviewGrid.SelectedItems.Count > 1 &&
        PreviewGrid.SelectedItems.Cast<object>().All(item => item is RatePreviewRow i && i.Row.ZeroReview &&
            !_excluded.Contains(i.Row.Source.Id) && !OwnedPairUnavailable(i.Row) && OwnedTargetReviewed(i.Row));

    private bool OwnedRowReady(TransferRow row) =>
        !_excluded.Contains(row.Source.Id) && !OwnedPairUnavailable(row) && OwnedTargetReviewed(row) &&
        (row.Changes.Length>0 || OwnedPurchaseMode && row.SupplierChange is not null);

    private bool _restoringRateSelection;
    private void PreviewSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_restoringRateSelection) UpdateReviewActions();
    }

    private void UpdateReviewActions()
    {
        if (ChooseButton is null || ZeroButton is null) return;
        var row = SelectedRow();
        var canReview = _data is not null && row is not null && !_excluded.Contains(row.Source.Id) &&
            (_owned is null || PreviewGrid.SelectedItems.Count == 1);
        ChooseButton.IsEnabled = canReview && (_owned is null ||
            _ownedOriginal?.HasOwnedOrdinaryRateDonor(row!.Source.Id) == true);
        var pairUnavailable = OwnedPairUnavailable(row);
        ZeroButton.IsEnabled = canReview && !pairUnavailable && row!.ZeroReview &&
            (_owned is null || OwnedTargetReviewed(row));
        if (_owned is not null && PreviewGrid.SelectedItems.Count > 1)
            ZeroButton.IsEnabled = SelectedZerosReady();
        ZeroButton.Content = _owned is not null && PreviewGrid.SelectedItems.Count > 1
            ? "Заполнить выбранные нулевые цены" : "Заполнить нулевую цену";
        if (_owned is not null && _data is not null)
            ApplyButton.IsEnabled = PreviewGrid.SelectedItems.Count > 0 &&
                PreviewGrid.SelectedItems.OfType<RatePreviewRow>().All(item => OwnedRowReady(item.Row));
        else if (_owned is not null)
            ApplyButton.IsEnabled = false;
    }

    /// <summary>Ручной выбор: среди совместимых строк сметы — по поиску, с сохранением пары.</summary>
    private void ChoosePosition()
    {
        var row = SelectedRow();
        if (row is null || _excluded.Contains(row.Source.Id) || _data is not { } frozen) return;
        var original = _ownedOriginal;
        var generation = _previewGeneration;
        bool OwnerCurrent() => _owned is not { } owned ||
            original is not null && owned.Ready() && owned.SourceCurrent(frozen.Source.Id) &&
            generation == _previewGeneration && ReferenceEquals(frozen, _data) &&
            ReferenceEquals(original, _ownedOriginal) && ReferenceEquals(row, SelectedRow());
        if (!OwnerCurrent()) return;
        var candidates = frozen.Target.Rows
            .Where(r => RateTransfer.Compatible(row.Source, r) &&
                (_owned is null || (OwnedPurchaseMode ? original!.HasOwnedPurchaseRatePair(row.Source.Id, r.Id) :
                    original!.HasOwnedOrdinaryRatePair(row.Source.Id, r.Id) &&
                    (_fields is not [RateFields.Price] || original.HasOwnedCustomerPriceFormulaPair(row.Source.Id,r.Id)))))
            .OrderBy(r => r.Key != row.Source.Key)
            .ThenBy(r => string.Join('›', r.System) != string.Join('›', row.Source.System))
            .ThenBy(r => string.Join('›', r.System))
            .ThenBy(r => r.Name)
            .ToList();
        if (_owned is not null && candidates.Count == 0)
        {
            InfoText.Text = "В выбранном КП нет обычной строки с такой единицей измерения.";
            return;
        }
        var dialog = new Window
        {
            Title = "Выбрать позицию в смете",
            Width = 680, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
        };
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutPreviewInset") };
        panel.Children.Add(new TextBlock
        {
            Text = $"Из: {row.Source.SystemLabel} · {row.Source.Name}",
            TextWrapping = TextWrapping.Wrap,
            Margin = LayoutSpacing.Get("LayoutCompactSectionGap"),
        });
        var search = new TextBox { Margin = LayoutSpacing.Get("LayoutCompactSectionGap") };
        var choice = new ComboBox();
        var ok = new Button { Content = "Выбрать", IsEnabled = false, Padding = LayoutSpacing.Get("LayoutWideToolbarPadding") };
        panel.Children.Add(search);
        panel.Children.Add(choice);
        var cancel = ModalFormKeyboard.Cancel();
        panel.Children.Add(ModalFormKeyboard.Footer(ok, cancel));
        dialog.Content = panel;
        ModalFormKeyboard.Configure(dialog, search, cancel, search, choice, ok, cancel);

        void Fill()
        {
            var words = GridSearchQuery.Words(search.Text);
            choice.Items.Clear();
            choice.Items.Add(new ComboItem(null, "Выберите строку"));
            foreach (var item in candidates)
            {
                var number = item.Num.Length > 0 ? $"№ {item.Num} · " : "";
                var title = $"{item.SystemLabel} · {number}{item.Name} · {item.Qty:0.###} {item.Unit}";
                if (item.Basis.Length > 0) title += $" · {item.Basis}";
                if (GridSearchQuery.MatchesAll(words, title))
                    choice.Items.Add(new ComboItem(item.Id, title));
            }
            ok.IsEnabled = (choice.SelectedItem as ComboItem)?.Id is not null;
        }
        void Apply(object? s, SelectionChangedEventArgs args) => ok.IsEnabled = (choice.SelectedItem as ComboItem)?.Id is not null;
        search.TextChanged += (_, _) => Fill();
        choice.SelectionChanged += Apply;
        // Capture the exact recipient before DialogResult starts Closing,
        // which may reenter the selection controls.
        int? confirmedId = null;
        ok.Click += (_, _) =>
        {
            if ((choice.SelectedItem as ComboItem)?.Id is not int selectedId) return;
            confirmedId = selectedId;
            dialog.DialogResult = true;
        };
        Fill();
        if (dialog.ShowDialog() != true || confirmedId is not int id ||
            !OwnerCurrent() || !candidates.Any(r => r.Id == id)) return;
        if (_owned is not null)
        {
            // A new target invalidates this donor’s zero-price approval, not the
            // independent pairs already reviewed in the same preview.
            _allowZero.Remove(row.Source.Id);
            ++_previewGeneration;
        }
        _manual[row.Source.Id] = id;
        RefreshRows(_owned is not null ? row.Source.Id : null);
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_applying || (_owned is not null && (WriteAttempted || !ApplyButton.IsEnabled)) || _data is not { } data ||
            (_owned is null ? string.IsNullOrWhiteSpace(_revision) : _ownedOriginal is null)) return;
        if (_owned is { } owned)
        {
            if (_ownedOriginal is { } reviewed)
            {
                if (PreviewGrid.SelectedItems.Count > 1) await ApplyOwnedBatchAsync(owned, reviewed);
                else await ApplyOwnedSelectionAsync(owned, reviewed);
            }
            return;
        }
        var revision = _revision;
        var replace = OverwriteCheck.IsChecked == true || _allowZero.Count > 0;
        if (replace && MessageBox.Show(this,
                "Заполненные цены, отмеченные в предпросмотре, будут заменены. Продолжить?",
                "Подтвердить замену цен", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!ReferenceEquals(_data, data) || _revision != revision) return;
        if (revision != _expectedRevision || !_canApply())
        {
            Invalidate();
            InfoText.Text = "Документ изменился. Закройте диалог и обновите смету.";
            return;
        }
        // Freeze the exact reviewed inputs before leaving the dispatcher.
        var fields = _fields.ToArray();
        var overwrite = OverwriteCheck.IsChecked == true;
        var manual = new Dictionary<int, int>(_manual);
        var excluded = new HashSet<int>(_excluded);
        var allowZero = new HashSet<int>(_allowZero);
        _applying = true;
        IsEnabled = false;
        Exception? failure = null;
        try
        {
            WriteAttempted = true;
            ResultData = await _execute!(() => SqlServerRateTransfer.ApplyTransferWithReceipt(
                _connectionString, data, fields, overwrite, manual, excluded, allowZero, revision));
        }
        catch (Exception error) { failure = error; }
        finally
        {
            _applying = false;
            IsEnabled = true;
        }
        if (failure is not null)
        {
            MessageBox.Show(this, "Перенос не подтверждён: " + failure.Message +
                "\nПроверьте смету перед повтором.", "Перенос расценок",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            DialogResult = false;
            return;
        }
        DialogResult = true;
    }

    private static string CrossObjectCaption(SqlServerRateTransfer.OwnedOriginal reviewed) =>
        $"Объект №{reviewed.SourceObject}, КП №{reviewed.Data.Source.Id}: {reviewed.Data.Source.Title}\n" +
        $"→ Объект №{reviewed.TargetObject}, КП №{reviewed.Data.Target.Id}: {reviewed.Data.Target.Title}\n";

    private async Task ApplyOwnedSelectionAsync(OwnedSession owned,
        SqlServerRateTransfer.OwnedOriginal reviewed)
    {
        var sourceId = reviewed.Data.Source.Id;
        if (!owned.Ready() || !owned.SourceCurrent(sourceId) ||
            SelectedRow() is not { Target: { } target } row || !OwnedRowReady(row)) return;
        var generation = _previewGeneration;
        var manual = new Dictionary<int, int>(_manual);
        var overwrite = OverwriteCheck.IsChecked == true;
        var work = SmrCheck.IsChecked == true;
        var purchase = OwnedPurchaseMode;
        var preserveSuppliers = PreservePurchaseSuppliers;
        var native = reviewed.Rows[target.Id];
        var replacing = row.Changes.Any(c => c.Field switch
        {
            RateFields.WorkCost => native.WorkCost is not null,
            RateFields.WorkSell => native.WorkSell is not null,
            RateFields.PurchasePrice => native.PurchasePrice is not null,
            _ => native.Price is not null
        });
        var replaceFilled = replacing && overwrite && (work || purchase || native.Price != 0d);
        var replaceZero = !work && !purchase && native.Price == 0d && (overwrite || _allowZero.Contains(row.Source.Id));
        var keepsSupplier = purchase && reviewed.KeepsReviewedSupplier(row, overwrite, preserveSuppliers);
        if (replacing || row.SupplierChange is not null || keepsSupplier || !row.Exact || reviewed.SourceObject != reviewed.TargetObject)
        {
            if (replacing && !replaceFilled && !replaceZero) return;
            var culture = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
            string Format(decimal? number) => number?.ToString("0.######", culture) ?? "пусто";
            var values = string.Join("\n", row.Changes.Select(c =>
                $"{RateFields.Short[c.Field]}: {Format(target.Rate(c.Field))} → {Format(c.Amount)}"));
            if(row.SupplierChange is { } supplierChange) values+=$"\nПоставщик: {(target.Supplier.Length==0?"пусто":target.Supplier)} → {supplierChange}";
            if (keepsSupplier) values += $"\nЦена от {PurchaseSupplier(row.Source)}. Поставщик останется: {PurchaseSupplier(target)}.";
            var prompt = row.Changes.Length==0 && row.SupplierChange is not null
                ? "Перенести только поставщика? Цена останется без изменений."
                : !row.Exact || !replacing ? "Скопировать только в выбранную строку?" :
                work ? "Заменить расценки только этой строки?" : "Заменить только эту цену?";
            if (row.Changes.Any(c=>reviewed.HasTargetRateFormula(target.Id,c.Field)))
                prompt="Формула цены получателя будет заменена числом.\n"+prompt;
            if (MessageBox.Show(this,
                    (reviewed.SourceObject != reviewed.TargetObject ? CrossObjectCaption(reviewed) : "") +
                    $"Из: {row.Source.SystemLabel} · {row.Source.Name}\nВ: {target.SystemLabel} · {target.Name}\n{values}\n{prompt}",
                    "Подтвердить перенос", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        if (!owned.Ready() || !owned.SourceCurrent(sourceId) || generation != _previewGeneration ||
            !ReferenceEquals(_ownedOriginal, reviewed) || !ReferenceEquals(SelectedRow(), row))
        {
            InfoText.Text = "Предпросмотр изменился. Повторите проверку.";
            return;
        }
        await SubmitOwnedAsync(owned, reviewed, generation, row, () => purchase
            ? reviewed.PreparePurchaseRates([new(row.Source.Id, target.Id, row.Changes, row.SupplierChange)], overwrite,
                Guid.NewGuid(), owned.Session, manual, preserveSuppliers)
            : work
            ? reviewed.PrepareSingleWorkRates(row.Source.Id, target.Id, row.Changes, replaceFilled,
                Guid.NewGuid(), owned.Session, manualChoice: manual)
            : reviewed.PrepareSingleCustomerPrice(row.Source.Id, target.Id, replaceZero,
                Guid.NewGuid(), owned.Session, replaceConfirmed: replaceFilled, reviewed: row.Changes, manualChoice: manual));
    }

    private async Task ApplyOwnedBatchAsync(OwnedSession owned, SqlServerRateTransfer.OwnedOriginal reviewed)
    {
        var selection = OwnedSelection();
        var generation = _previewGeneration;
        var sourceId = reviewed.Data.Source.Id;
        var work = SmrCheck.IsChecked == true;
        var purchase = OwnedPurchaseMode;
        var overwrite = OverwriteCheck.IsChecked == true;
        var preserveSuppliers = PreservePurchaseSuppliers;
        var manual = new Dictionary<int, int>(_manual);
        if (selection.Length < 2 || selection.Length != PreviewGrid.SelectedItems.Count ||
            !owned.Ready() || !owned.SourceCurrent(sourceId) ||
            selection.Any(row => !OwnedRowReady(row))) return;
        bool SelectionCurrent() => OwnedSelection().SequenceEqual(selection, ReferenceEqualityComparer.Instance);
        var zero = new HashSet<int>();
        var replaced = 0;
        var chosen = new List<SqlServerRateTransfer.OwnedOriginal.RateSelection>(selection.Length);
        foreach (var row in selection)
        {
            var target = row.Target!;
            var native = reviewed.Rows[target.Id];
            foreach (var (field, _) in row.Changes)
            {
                double? previous = field switch
                {
                    RateFields.WorkCost => native.WorkCost,
                    RateFields.WorkSell => native.WorkSell,
                    RateFields.PurchasePrice => native.PurchasePrice,
                    _ => native.Price
                };
                if (previous is null) continue;
                if (field == RateFields.Price && previous == 0d)
                {
                    if (!overwrite && !_allowZero.Contains(row.Source.Id)) return;
                    zero.Add(row.Source.Id);
                }
                else if (!overwrite) return;
                replaced++;
            }
            chosen.Add(new(row.Source.Id, target.Id, row.Changes,row.SupplierChange));
        }
        var values = selection.Sum(row => row.Changes.Length);
        var supplierChanges=selection.Count(row=>row.SupplierChange is not null);
        var keptSuppliers = purchase ? selection.Count(row => reviewed.KeepsReviewedSupplier(row, overwrite, preserveSuppliers)) : 0;
        var formulas=selection.Sum(row=>row.Changes.Count(c=>reviewed.HasTargetRateFormula(row.Target!.Id,c.Field)));
        if (MessageBox.Show(this,
                (reviewed.SourceObject != reviewed.TargetObject ? CrossObjectCaption(reviewed) :
                    $"Из: {reviewed.Data.Source.Title}\nВ: {reviewed.Data.Target.Title}\n") +
                $"Выделено строк: {chosen.Count}. Цен: {values}, из них замен: {replaced}.\n" +
                (formulas==0 ? "" : $"Формул получателя, заменяемых числом: {formulas}.\n") +
                (supplierChanges==0 ? "" : $"Поставщики в {supplierChanges} закупках будут назначены или заменены на указанных в источнике (см. предпросмотр).\n") +
                (keptSuppliers == 0 ? "" : $"Цен от другого поставщика: {keptSuppliers}. Назначенные поставщики этих строк останутся прежними.\n") +
                "Перенести весь выделенный набор одной операцией?",
                "Подтвердить перенос расценок", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!owned.Ready() || !owned.SourceCurrent(sourceId) || generation != _previewGeneration ||
            !ReferenceEquals(_ownedOriginal, reviewed) || !SelectionCurrent())
        {
            InfoText.Text = "Предпросмотр или выделение изменились. Повторите проверку.";
            return;
        }
        await SubmitOwnedAsync(owned, reviewed, generation, selection[0], () => purchase
            ? reviewed.PreparePurchaseRates(chosen, overwrite, Guid.NewGuid(), owned.Session, manual, preserveSuppliers)
            : reviewed.PrepareBatch(chosen, work, zero, overwrite, Guid.NewGuid(), owned.Session, manual),
            SelectionCurrent);
    }

    private async Task SubmitOwnedAsync(OwnedSession owned, SqlServerRateTransfer.OwnedOriginal reviewed,
        int generation, TransferRow row, Func<SqlServerRateTransfer.OwnedCommand> prepare, Func<bool>? selectionCurrent = null)
    {
        _applying = true;
        IsEnabled = false;
        Exception? failure = null;
        try
        {
            // Frozen inputs are used only on the worker. Before asking the
            // common owner to reserve FIFO, confirm it is still this preview.
            var command = await Task.Run(prepare);
            if (!owned.Ready() || !owned.SourceCurrent(reviewed.Data.Source.Id) ||
                generation != _previewGeneration || !ReferenceEquals(_ownedOriginal, reviewed) ||
                !(selectionCurrent?.Invoke() ?? ReferenceEquals(SelectedRow(), row)))
            {
                InfoText.Text = "Изменились КП или предпросмотр. Перенос не отправлен.";
                return;
            }
            WriteAttempted = true;
            await owned.Submit(command);
            // The queue owner, not this modal, displays saved/rejected/unknown
            // and controls the authoritative readback and history.
        }
        catch (Exception ex)
        {
            if (!WriteAttempted) { InfoText.Text = ex.Message; return; }
            failure = ex;
        }
        finally { _applying = false; IsEnabled = true; }
        if (failure is not null)
        {
            MessageBox.Show(this, failure.Message, "Перенос расценок",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        // Never allow this reviewed request to be sent again after a writer
        // handoff. Recovery uses the existing operation ID in the estimate.
        DialogResult = false;
    }

    private string _revision = "";

 }
