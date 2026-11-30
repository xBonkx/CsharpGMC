using System.Windows;
using System.Windows.Controls;
using System.Threading;
using System.IO;
using System.Diagnostics;
using Microsoft.Win32;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Actual full amount from every KS-2 in selected KS-3 group.</summary>
public partial class KsGroupReportWindow : UserControl, IDisposable
{
    private readonly string _connectionString;
    private readonly long _contractId;
    private readonly string _groupKey;
    private readonly string? _expectedRevision;
    private readonly long[]? _selectedActIds;
    private readonly long? _memberActId;
    private string DraftPrefix => _selectedActIds is null ? "" : "Черновик · ";
    private SqlServerKsPrintData.Package? _package;
    private bool _exportInProgress;
    private bool _closed;
    private readonly CancellationTokenSource _lifetime = new();
    public event EventHandler? CloseRequested;
    internal string? InitialExport { get; set; }
    internal string GroupKey => _groupKey;
    internal bool IsSavedGroup => _selectedActIds is null;
    internal long SourceDocumentId => _contractId;
    internal long? MemberActId => _memberActId;

    public KsGroupReportWindow(string connectionString, long contractId, string groupKey, string? expectedRevision = null,
        IReadOnlyList<long>? selectedActIds = null, long? memberActId = null)
    {
        _connectionString=connectionString;
        _contractId=contractId;
        _groupKey=groupKey;
        _expectedRevision=expectedRevision;
        _selectedActIds = selectedActIds?.ToArray();
        _memberActId = memberActId;
        InitializeComponent();
        TitleText.Text="КС-3 № " + groupKey;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        StatusText.Text="Чтение актов, строк КС и реквизитов из SQL Server…";
        try
        {
            var token = _lifetime.Token;
            var package=await Task.Run(() => _memberActId is long id
                ? SqlServerKsPrintData.ReadForAct(_connectionString, _contractId, id,
                    _expectedRevision ?? "", token, forceGroup: true)
                : _selectedActIds is null ? SqlServerKsPrintData.Read(
                _connectionString,_contractId,_groupKey, token, _expectedRevision)
                : SqlServerKsPrintData.ReadSelected(_connectionString, _contractId, _groupKey,
                    _selectedActIds, _expectedRevision, token), token);
            if (_closed || !IsLoaded) return;
            _package=package;
            var r=package.Report;
            TitleText.Text=DraftPrefix + "КС-3 № " + r.Key;
            SubtitleText.Text="Договор № " + r.AgreementNumber +
                " · " + r.Date.ToString("dd.MM.yyyy") + " · период " +
                r.PeriodFrom?.ToString("dd.MM.yyyy") + " — " +
                r.PeriodTo?.ToString("dd.MM.yyyy");
            CountText.Text=r.Acts.Count.ToString();
            PeriodText.Text=Money.Format(r.PeriodNet);
            YearAmountLabel.Text=r.GrossCumulative ? "С начала года с НДС (начальный остаток)" : "С начала года без НДС";
            StartAmountLabel.Text=r.GrossCumulative ? "С начала работ с НДС (начальный остаток)" : "С начала работ без НДС";
            YearText.Text=Money.Format(r.YearNet);
            StartText.Text=Money.Format(r.SinceStartNet);
            GrossText.Text=Money.Format(r.PeriodGross);
            VatText.Text="НДС за период: "+Money.Format(r.PeriodVat)+" ₽";
            ActGrid.ItemsSource=r.Acts;
            PreviousGrid.ItemsSource=r.Previous;
            StatusText.Text=$"Группа из {r.Acts.Count} КС-2, " +
                $"{package.Scope.Documents.Count} документ(ов) договора. " +
                $"Прочитано {package.Lines.Count} строк." +
                (_selectedActIds is null ? "" : " Предварительный состав: не сохранён в базе.");
            if (package.Scope.InitialCosts is { } initial)
            {
                var applied = initial.ForDate(r.Date);
                StatusText.Text += $" · Начальная корректировка без НДС: с начала работ +{Money.Format(applied.StartNet)} ₽; с начала года +{Money.Format(applied.YearNet)} ₽.";
            }
            ExcelButton.IsEnabled=true;
            VorButton.IsEnabled=true;
            PdfButton.IsEnabled=true;
            if (InitialExport == "excel") Excel_Click(this, new RoutedEventArgs());
            else if (InitialExport == "pdf") Pdf_Click(this, new RoutedEventArgs());
            InitialExport = null;
        }
        catch(Exception ex)
        {
            if (!_closed) StatusText.Text="Не удалось прочитать КС-3: "+ex.Message;
        }
    }

    private async void Excel_Click(object sender, RoutedEventArgs e)
    {
        if (_package is not { } p) return;
        await ExportFileAsync(DraftPrefix + "КС-2 и КС-3 №" + p.Report.Key, false,
            stream => SaveWorkbook(stream, () => KsCustomerForms.Create(p)));
    }

    private async void Pdf_Click(object sender, RoutedEventArgs e)
    {
        if (_package is not { } p) return;
        await ExportFileAsync(DraftPrefix + "КС-2 + КС-3 №" + p.Report.Key, true, stream =>
        {
            var pdf = KsPdfForms.Create(p);
            if (pdf.Length < 10 || pdf[0] != '%' || pdf[1] != 'P' || pdf[2] != 'D' || pdf[3] != 'F')
                throw new InvalidDataException("PDF не сформирован.");
            stream.Write(pdf);
        });
    }

    private async void Vor_Click(object sender, RoutedEventArgs e)
    {
        if (_package is not { } p) return;
        var act = ActGrid.SelectedItem as SqlServerActs.ActInfo
            ?? p.Report.Acts.FirstOrDefault();
        if (act is null) return;
        await ExportFileAsync("ВОР КС-2 №" + act.Number, false,
            stream => SaveWorkbook(stream, () => KsVorForms.Create(p, act.Id)));
    }

    private static void SaveWorkbook(Stream stream, Func<XLWorkbook> create)
    {
        using var workbook = create();
        if (workbook.Worksheets.Count == 0)
            throw new InvalidOperationException("В книге нет листов.");
        workbook.SaveAs(stream);
    }

    private void SetExportButtons(bool enabled)
    {
        ExcelButton.IsEnabled = enabled;
        PdfButton.IsEnabled = enabled;
        VorButton.IsEnabled = enabled;
    }

    // The preview package and selected act are captured on the UI thread.
    // Rendering never touches the visual tree or re-reads a different act.
    private async Task ExportFileAsync(string name, bool pdf, Action<Stream> render)
    {
        if (_closed || _exportInProgress) return;
        _exportInProgress = true;
        SetExportButtons(false);
        ExportFilePublication.PreparedExport? prepared = null;
        var token = _lifetime.Token;
        try
        {
            var invalid = Path.GetInvalidFileNameChars();
            var dialog = new SaveFileDialog
            {
                Title = pdf ? "Сохранить КС в PDF" : "Сохранить в Excel",
                Filter = pdf ? "PDF (*.pdf)|*.pdf" : "Excel (*.xlsx)|*.xlsx",
                FileName = string.Concat(name.Select(c => invalid.Contains(c) ? (pdf ? '_' : ' ') : c)).Trim()
            };
            var owner = Window.GetWindow(this);
            if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) != true || _closed) return;
            var destination = Path.GetFullPath(dialog.FileName);
            StatusText.Text = "Формирование файла…";
            var timer = Stopwatch.StartNew();
            prepared = await Task.Run(() => ExportFilePublication.Stage(destination, render), token);
            var renderMs = timer.ElapsedMilliseconds;
            if (_closed) return;

            // Commit point: until here an existing destination is untouched.
            timer.Restart();
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                prepared.Publish();
            }, token);
            Trace.WriteLine($"KS group export: render+stage={renderMs}ms; publish={timer.ElapsedMilliseconds}ms");
            if (_closed) return;
            StatusText.Text = "Сохранено: " + Path.GetFileName(destination);
            try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }); }
            catch { /* Viewer is optional. */ }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = "Ошибка экспорта: " + ex.Message;
            else Trace.WriteLine("KS group export failed after close: " + ex.GetType().Name);
        }
        finally
        {
            if (prepared is not null)
                await Task.Run(prepared.Dispose);
            _exportInProgress = false;
            if (!_closed) SetExportButtons(_package is not null);
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void Close_Click(object sender,RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
