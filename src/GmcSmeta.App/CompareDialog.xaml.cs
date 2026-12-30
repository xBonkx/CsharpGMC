using System.Windows;
using ClosedXML.Excel;
using System.IO;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// «Сравнить документы» (compare_view.py): что изменилось между двумя КП — добавлено,
/// убрано, изменено; плитки итогов, экспорт таблицы в CSV (Excel открывает напрямую).
/// </summary>
public partial class CompareDialog : Window
{
    private readonly string _connectionString;
    private readonly int _currentId;
    private readonly string? _scopedNonce;
    private readonly int _objectId;
    private readonly bool _ordinaryOwnedKpOnly;
    private readonly DocRow? _applicationOrigin;
    private SqlWriteFeedCursor? _displayedCursor;
    private IReadOnlySet<string>? _displayedKinds;
    private readonly Func<SqlWriteFeedCursor?>? _scopedCursor;
    private readonly Func<int, int, bool>? _scopedSelectionCurrent;
    private readonly List<(int Id, string Title)> _docs = new();
    private CompareResult? _result;
    private CompareDisplaySnapshot? _display;
    private (int A, int B)? _displayedPair;
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _exportCancellation;
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private bool _exportBusy;
    private bool _publishingExport;
    private bool _initializing = true;
    private bool _closed;
    private long _requestGeneration;
    private long _renderGeneration;
    private bool _displayReady;
    private Func<bool>? _initialPublicationCurrent;

    public CompareDialog(string connectionString, int contractId, IReadOnlyList<(int Id, string Title)> docs)
        : this(connectionString, contractId, docs, null, 0, null, null, null) { }

    internal CompareDialog(string connectionString, int contractId, IReadOnlyList<(int Id, string Title)> docs,
        string? nonce, int objectId, SqlWriteFeedCursor? displayedCursor, Func<int, int, bool>? scopedSelectionCurrent,
        Func<SqlWriteFeedCursor?>? scopedCursor, bool ordinaryOwnedKpOnly = false, DocRow? applicationOrigin = null)
    {
        if (nonce is not null)
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
            if (objectId <= 0 || scopedSelectionCurrent is null || scopedCursor is null ||
                displayedCursor is not { IsPartial: false })
                throw new ArgumentException("Exact scoped comparison context required.");
        }
        _scopedNonce = nonce;
        _objectId = objectId;
        _ordinaryOwnedKpOnly = ordinaryOwnedKpOnly;
        _applicationOrigin = applicationOrigin;
        _displayedCursor = displayedCursor;
        _scopedSelectionCurrent = scopedSelectionCurrent;
        _scopedCursor = scopedCursor;
        _connectionString = connectionString;
        _currentId = contractId;
        _docs = docs.ToList();
        InitializeComponent();
        foreach (var (id, title) in _docs)
        {
            ComboA.Items.Add(new ComboItem(id, title));
            ComboB.Items.Add(new ComboItem(id, title));
        }
        var me = _docs.FindIndex(d => d.Id == contractId);
        ComboB.SelectedIndex = me;
        ComboA.SelectedIndex = me > 0 ? me - 1 : (_docs.Count > 1 ? 1 : 0);
        ExportButton.IsEnabled = false;
        InfoText.Text = "Загрузка сравнения…";
        _initializing = false;
        Loaded += async (_, _) => { ComboA.Focus(); await RefreshAsync(); };
        Activated += (_, _) => { if (_result is not null) RequireCurrentPresentation(); };
        Closing += (_, e) => { if (_publishingExport) e.Cancel = true; };
        Closed += (_, _) =>
        {
            _closed = true;
            _loadCancellation?.Cancel();
            _exportCancellation?.Cancel();
        };
    }

    private sealed record ComboItem(int Id, string Title)
    {
        public override string ToString() => Title;
    }

    private async void Swap_Click(object sender, RoutedEventArgs e)
    {
        if (_publishingExport) return;
        _initializing = true;
        try
        {
            (ComboA.SelectedIndex, ComboB.SelectedIndex) = (ComboB.SelectedIndex, ComboA.SelectedIndex);
        }
        finally { _initializing = false; }
        await RefreshAsync();
    }

    private async void Combo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing && !_publishingExport && IsLoaded) await RefreshAsync();
    }

    private void Refresh_Changed(object sender, RoutedEventArgs e)
    {
        // This is a presentation filter, not a new database comparison.
        if (!_initializing && _result is not null) ShowResult();
    }

    private async Task RefreshAsync()
    {
        if (_closed || _publishingExport) return;
        var generation = ++_requestGeneration;
        _displayReady = false;
        _initialPublicationCurrent = null;
        bool CurrentRequest() => !_closed && generation == _requestGeneration;
        _loadCancellation?.Cancel();
        _exportCancellation?.Cancel();
        if (!CurrentRequest()) return;
        _loadCancellation = null;
        _displayedPair = null;
        _displayedKinds = null;
        _result = null;
        _display = null;
        ExportButton.IsEnabled = false;
        if (!CurrentRequest()) return;
        CompareGrid.ItemsSource = null;
        if (!CurrentRequest()) return;
        TileMatValue.Text = "—";
        if (!CurrentRequest()) return;
        TileSmrValue.Text = "—";
        if (!CurrentRequest()) return;
        TileTotalValue.Text = "—";
        if (!CurrentRequest()) return;
        TileCountValue.Text = "—";
        if (!CurrentRequest()) return;
        if (ComboA.SelectedItem is not ComboItem a || ComboB.SelectedItem is not ComboItem b || a.Id == b.Id)
        {
            InfoText.Text = "Выберите два разных документа.";
            return;
        }

        if (_scopedSelectionCurrent?.Invoke(a.Id, b.Id) == false)
        {
            InfoText.Text = "Документы изменились или ещё сохраняются. Откройте сравнение заново.";
            return;
        }
        var displayed = _displayedCursor;
        if (_scopedNonce is not null)
        {
            var live = _scopedCursor?.Invoke();
            if (live?.IsCompletedContinuationOf(displayed) == true) displayed = live;
            else if (displayed?.IsCompletedContinuationOf(live) != true)
            {
                InfoText.Text = "Контекст сравнения изменился. Откройте окно заново.";
                return;
            }
        }
        InfoText.Text = "Загрузка сравнения…";
        if (!CurrentRequest() || ComboA.SelectedItem is not ComboItem currentA || currentA.Id != a.Id ||
            ComboB.SelectedItem is not ComboItem currentB || currentB.Id != b.Id) return;
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var snapshot = await Task.Run(async () =>
            {
                await _readGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var (result, cursor, kinds) = _scopedNonce is { } nonce
                        ? SqlServerCompare.CompareOwnedSchema32(_connectionString, nonce, _objectId,
                            a.Id, b.Id, displayed, token, _ordinaryOwnedKpOnly, _applicationOrigin)
                        : (SqlServerCompare.Compare(_connectionString, a.Id, b.Id, token), (SqlWriteFeedCursor?)null, (IReadOnlySet<string>?)null);
                    return (Result: result, Display: CompareDisplayProjection.Build(result, token), Cursor: cursor, Kinds: kinds);
                }
                finally { _readGate.Release(); }
            }, token);
            bool PublicationCurrent() => CurrentRequest() && !token.IsCancellationRequested &&
                ReferenceEquals(_loadCancellation, cancellation) &&
                PairCurrent(a.Id, b.Id) &&
                (_scopedNonce is null || snapshot.Kinds is not null && snapshot.Cursor?.IsCompletedContinuationOf(displayed) == true &&
                    snapshot.Cursor.IsCompletedContinuationOf(_scopedCursor?.Invoke()));
            if (!CurrentRequest() || token.IsCancellationRequested || !ReferenceEquals(_loadCancellation, cancellation)) return;
            if (!PublicationCurrent())
            {
                if (CurrentRequest()) InvalidateDisplayedScope(generation);
                return;
            }
            _initialPublicationCurrent = PublicationCurrent;
            _displayedCursor = snapshot.Cursor; // observed floor also constrains a reentrant refresh
            _displayedKinds = snapshot.Kinds;
            _result = snapshot.Result;
            _display = snapshot.Display;
            _displayedPair = (a.Id, b.Id);
            ShowResult();
            if (!CurrentRequest()) return;
            if (!PublicationCurrent() || !ReferenceEquals(_result, snapshot.Result))
            {
                InvalidateDisplayedScope(generation);
                return;
            }
            _displayReady = true;
            ExportButton.IsEnabled = !_exportBusy && _result is not null;
            if (CurrentRequest() && (!PublicationCurrent() || !ReferenceEquals(_result, snapshot.Result)))
                InvalidateDisplayedScope(generation);
        }
        catch (Exception ex)
        {
            if (!CurrentRequest() || token.IsCancellationRequested || !ReferenceEquals(_loadCancellation, cancellation)) return;
            InvalidateDisplayedScope(generation);
            if (CurrentRequest()) InfoText.Text = "Не удалось сравнить: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, cancellation))
            {
                _initialPublicationCurrent = null;
                _loadCancellation = null;
            }
        }
    }

    private bool PairCurrent(int aId, int bId) => !_closed && IsLoaded &&
        ComboA.SelectedItem is ComboItem a && a.Id == aId &&
        ComboB.SelectedItem is ComboItem b && b.Id == bId &&
        (_scopedNonce is null || _scopedSelectionCurrent?.Invoke(aId, bId) == true);

    private bool RequireCurrentDisplayedScope()
    {
        if (_displayedPair is { } pair && PairCurrent(pair.A, pair.B)) return true;
        InvalidateDisplayedScope(_requestGeneration);
        return false;
    }

    private bool RequireCurrentPresentation()
    {
        if (!RequireCurrentDisplayedScope()) return false;
        // An initial bind already checks its Snapshot. A later filter or
        // activation must not reuse it once the shell has seen a newer commit.
        if (_scopedNonce is null || !_displayReady) return true;
        var displayed = _displayedCursor;
        var live = _scopedCursor?.Invoke();
        if (displayed?.IsCompletedContinuationOf(live) == true) return true;
        if (!_publishingExport && live?.IsCompletedContinuationOf(displayed) == true)
            _ = RefreshAsync(); // clears the display synchronously before its first await
        else InvalidateDisplayedScope(_requestGeneration);
        return false;
    }

    private void InvalidateDisplayedScope(long generation)
    {
        bool Current() => !_closed && generation == _requestGeneration;
        if (!Current()) return;
        _displayReady = false;
        _displayedPair = null;
        _displayedKinds = null;
        _result = null;
        _display = null;
        ExportButton.IsEnabled = false;
        if (!Current()) return;
        CompareGrid.ItemsSource = null;
        if (!Current()) return;
        TileMatValue.Text = "—";
        if (!Current()) return;
        TileSmrValue.Text = "—";
        if (!Current()) return;
        TileTotalValue.Text = "—";
        if (!Current()) return;
        TileCountValue.Text = "—";
        if (Current()) InfoText.Text = "Контекст сравнения изменился. Откройте окно заново.";
    }

    private void ShowResult()
    {
        var request = _requestGeneration;
        var render = ++_renderGeneration;
        if (!RequireCurrentDisplayedScope() || _display is not { } display) return;
        var initial = _initialPublicationCurrent;
        bool Current() => request == _requestGeneration && render == _renderGeneration &&
            ReferenceEquals(_display, display) && RequireCurrentPresentation() && (initial?.Invoke() ?? true);
        if (!Current()) return;
        TileMatValue.Text = display.Materials;
        if (!Current()) return;
        TileSmrValue.Text = display.Smr;
        if (!Current()) return;
        TileTotalValue.Text = display.Total;
        if (!Current()) return;
        TileCountValue.Text = display.Count;
        if (!Current()) return;
        var rows = ShowSameCheck.IsChecked == true ? display.AllRows : display.ChangedRows;
        if (!ReferenceEquals(CompareGrid.ItemsSource, rows)) CompareGrid.ItemsSource = rows;
        if (!Current()) return;
        InfoText.Text = display.Info;
        _ = Current();
    }

    /// <summary>Export the captured comparison snapshot, not a later combo selection.</summary>
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _exportBusy || !_displayReady || _result is not { } res || !RequireCurrentDisplayedScope()) return;
        var cursor = _displayedCursor;
        var kinds = _displayedKinds;
        var pair = _displayedPair;
        var request = _requestGeneration;
        bool CurrentOwnedBasis() => _scopedNonce is null ||
            request == _requestGeneration && pair is { } selected && _displayedPair == pair &&
            PairCurrent(selected.A, selected.B) && ReferenceEquals(res, _result) &&
            cursor is { IsPartial: false } && ReferenceEquals(cursor, _displayedCursor) &&
            kinds is not null && ReferenceEquals(kinds, _displayedKinds);
        if (!CurrentOwnedBasis()) return;
        var path = ContractDocumentSave.Destination(this, "Сохранить в Excel",
            "Excel (*.xlsx)|*.xlsx", ".xlsx", XlsxExport.SanitizeFileName($"Сравнение — {res.TitleB}"));
        if (path is null || _closed || !_displayReady || !ReferenceEquals(res, _result) ||
            !RequireCurrentDisplayedScope() || !CurrentOwnedBasis()) return;
        _exportBusy = true;
        using var cancellation = new CancellationTokenSource();
        _exportCancellation = cancellation;
        var token = cancellation.Token;
        ExportFilePublication.PreparedExport? prepared = null;
        try
        {
            ExportButton.IsEnabled = false;
            if (_closed || token.IsCancellationRequested || !_displayReady || !ReferenceEquals(res, _result) ||
                !RequireCurrentDisplayedScope()) return;
            prepared = await Task.Run(() => ExportFilePublication.Stage(RequireComparisonXlsxPath(path, token),
                stream => RenderComparisonWorkbook(stream, res, token)), token);
            if (_closed || token.IsCancellationRequested || !_displayReady || !ReferenceEquals(res, _result) ||
                !RequireCurrentDisplayedScope()) return;
            if (!CurrentOwnedBasis()) return;
            SqlWriteFeedCursor? proved = null;
            if (_scopedNonce is { } nonce)
            {
                // Both documents and capability kinds were captured in one
                // Snapshot. A modal window need not observe peer commits
                // while the workbook is rendering; prove the staged bytes
                // from that exact basis before authorizing publication.
                if (pair is not { } selectedPair) return;
                proved = await SqlServerCompare.ProveOwnedExportAsync(_connectionString, nonce, _objectId,
                    selectedPair.A, selectedPair.B, res, cursor, kinds, token, _ordinaryOwnedKpOnly, _applicationOrigin);
                if (!CurrentOwnedBasis() || token.IsCancellationRequested ||
                    !_displayReady || !proved.IsCompletedContinuationOf(_scopedCursor?.Invoke())) return;
            }
            // Publication is the commit boundary. Keep the captured comparison
            // and window alive until the potentially slow UNC rename completes.
            _publishingExport = true;
            ComboA.IsEnabled = ComboB.IsEnabled = SwapButton.IsEnabled = false;
            if (_closed || token.IsCancellationRequested || !_displayReady || !ReferenceEquals(res, _result) ||
                !RequireCurrentDisplayedScope()) return;
            if (_scopedNonce is not null)
            {
                if (!CurrentOwnedBasis() || proved is null ||
                    !proved.IsCompletedContinuationOf(_scopedCursor?.Invoke())) return;
                prepared.Publish();
            }
            else await Task.Run(() => prepared.Publish());
            try
            {
                if (!_closed && _displayReady && ReferenceEquals(res, _result) && RequireCurrentDisplayedScope())
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
                    { UseShellExecute = true });
            }
            catch { /* Excel viewer is optional. */ }
        }
        catch (Exception ex)
        {
            if (!_closed && !token.IsCancellationRequested && _displayReady && ReferenceEquals(res, _result) && RequireCurrentDisplayedScope())
                MessageBox.Show(this, ex.Message, "Экспорт", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            try
            {
                if (prepared is not null) await Task.Run(prepared.Dispose);
            }
            finally
            {
                _publishingExport = false;
                _exportCancellation = null;
                _exportBusy = false;
                if (!_closed)
                {
                    ComboA.IsEnabled = ComboB.IsEnabled = SwapButton.IsEnabled = true;
                    if (!_closed) ExportButton.IsEnabled = _displayReady && _result is not null && RequireCurrentDisplayedScope();
                }
            }
        }
    }

    private static string RequireComparisonXlsxPath(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Keep the dialog's exact destination: do not rename a selected file
        // or publish an XLSX workbook under an unrelated extension.
        if (!string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите имя файла с расширением .xlsx. Сравнение не сохранено.");
        return path;
    }

    private static void RenderComparisonWorkbook(Stream stream, CompareResult res, CancellationToken token)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Лист1");
        FillComparisonSheet(sheet, res, token);
        token.ThrowIfCancellationRequested();
        sheet.Columns().AdjustToContents(1, Math.Min(sheet.LastRowUsed()?.RowNumber() ?? 1, 200));
        token.ThrowIfCancellationRequested();
        workbook.SaveAs(stream);
        token.ThrowIfCancellationRequested();
    }

    private static void FillComparisonSheet(IXLWorksheet sheet, CompareResult res, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        sheet.Cell(1, 1).Value = "Было: " + res.TitleA;
        sheet.Cell(2, 1).Value = "Стало: " + res.TitleB;
        sheet.Range(1, 1, 2, 1).Style.Font.Bold = true;
        XlsxExport.Header(sheet, 4, new[] { "Система", "Наименование", "Ед.", "Кол-во было", "Кол-во стало",
            "Цена было", "Цена стало", "Сумма было", "Сумма стало", "Разница", "Что", "Было в системе" });
        var row = 5;
        foreach (var r in res.Rows)
        {
            token.ThrowIfCancellationRequested();
            var word = r.Kind switch
            {
                "added" => "добавлено", "removed" => "убрано", "changed" => "изменено", _ => "",
            };
            sheet.Cell(row, 1).Value = r.Sys;
            sheet.Cell(row, 2).Value = r.Name;
            sheet.Cell(row, 3).Value = r.Unit;
            sheet.Cell(row, 4).Value = r.QtyA is null ? "" : (double)r.QtyA;
            sheet.Cell(row, 5).Value = r.QtyB is null ? "" : (double)r.QtyB;
            sheet.Cell(row, 6).Value = r.PriceA is null ? "" : (double)r.PriceA;
            sheet.Cell(row, 7).Value = r.PriceB is null ? "" : (double)r.PriceB;
            sheet.Cell(row, 8).Value = r.QtyA is null ? "" : (double)r.SumA;
            sheet.Cell(row, 9).Value = r.QtyB is null ? "" : (double)r.SumB;
            sheet.Cell(row, 10).Value = r.Diff == 0m ? "" : (double)r.Diff;
            sheet.Cell(row, 11).Value = word;
            // Keep the same proven system move that the comparison window
            // displays, without modifying the exported raw position name.
            sheet.Cell(row, 12).Value = r.Changed.Contains("sys") ? r.SysWas : "";
            row++;
        }
        if (row > 5) sheet.Range(5, 6, row - 1, 10).Style.NumberFormat.Format = "#,##0.00";
        row++;
        foreach (var (label, a, b) in new[] { ("Материалы", res.MatA, res.MatB),
            ("СМР", res.SmrA, res.SmrB), ("ИТОГО с НДС", res.TotalA, res.TotalB) })
        {
            sheet.Cell(row, 2).Value = label;
            sheet.Cell(row, 2).Style.Font.Bold = true;
            sheet.Cell(row, 8).Value = (double)a;
            sheet.Cell(row, 9).Value = (double)b;
            sheet.Cell(row, 10).Value = (double)(b - a);
            sheet.Range(row, 8, row, 10).Style.NumberFormat.Format = "#,##0.00";
            sheet.Range(row, 8, row, 10).Style.Font.Bold = true;
            row++;
        }
        sheet.SheetView.FreezeRows(4);
    }
}
