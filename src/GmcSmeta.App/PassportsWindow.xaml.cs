using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Win32;

namespace GmcSmeta.App;

public partial class PassportsWindow : Window
{
    private SqlServerPassports _sql = null!;
    private readonly string _connectionString;
    private CancellationTokenSource? _initialReadCancellation;
    private bool _ready, _busy, _closed, _exportUncertain, _writeBlocked, _closeApproved;
    private readonly long _objectId;
    private readonly string _objectName;
    private readonly string _objectAddress;
    private readonly List<VentPassport> _rows = new();
    private ObservableCollection<VentParameterRow> _parameters = new();
    private ObservableCollection<VentFlowPoint> _points = new();
    private List<VentEquipment> _equipment = VentPassports.NewEquipment();
    private List<VentEquipmentTemplate> _catalogue = new();
    private int _current = -1, _sectionIndex;
    private bool _loading;
    private string _root = "";

    private static readonly string SettingsPath = Path.Combine(
        GmcSmeta.Core.Demo.DemoMode.ApplicationData,
        "GMC-Smeta-Next", "passports.settings.json");

    public sealed class PassportListRow
    {
        public Guid Id { get; init; }
        public string System { get; init; } = "";
        public string Purpose { get; init; } = "";
        public int PointsCount { get; init; }
        public string MeasurementStatus { get; init; } = "";
    }

    public sealed class VentParameterRow
    {
        public string Parameter { get; set; } = "";
        public string Project { get; set; } = "";
        public string Actual { get; set; } = "";
    }

    public PassportsWindow(string connectionString, long objectId, string objectName, string address)
    {
        _loading = true;
        InitializeComponent();
        _objectId = objectId;
        _objectName = objectName;
        _objectAddress = address;
        _connectionString = connectionString;
        Title = "Паспорта вентиляции · " + objectName;
        ArchiveLabel.Text = "Подключение к SQL Server…";
        SectionCombo.ItemsSource = VentPassports.Sections
            .Select((section, i) => $"Е.1.{i + 1} · {section.Title}").ToArray();
        SectionCombo.SelectedIndex = 0;
        SetControls();
        Loaded += InitializeAsync;
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                await SaveAsync();
            }
            else if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private async void InitializeAsync(object sender, RoutedEventArgs e)
    {
        Loaded -= InitializeAsync;
        // Initial read may be abandoned by closing the window. No passport is
        // created until the live UI has received the successful result.
        using var cancellation = new CancellationTokenSource();
        _initialReadCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var data = await Task.Run(() =>
            {
                var sql = new SqlServerPassports(_connectionString);
                token.ThrowIfCancellationRequested();
                return (Sql: sql, Rows: sql.List(_objectId, token), Catalogue: sql.Catalogue(token), Root: LoadRoot());
            }, token);
            if (_closed) return;
            token.ThrowIfCancellationRequested();
            _sql = data.Sql;
            _root = data.Root;
            _rows.AddRange(data.Rows);
            SetCatalogue(data.Catalogue);
            RefreshList();
            _loading = false;
            _ready = true;
            SetControls();
            ArchiveLabel.Text = "Архив PDF (рекомендуется общий сетевой каталог): " + _root;
            if (_rows.Count == 0) await AddNewAsync();
            else SelectPassport(0);
        }
        catch (Exception ex)
        {
            if (_closed) return;
            _ready = false;
            SetControls();
            ArchiveLabel.Text = "Не удалось загрузить паспорта. Откройте окно заново: " + ex.Message;
        }
        finally { _initialReadCancellation = null; }
    }

    private void SetControls()
    {
        HeaderActions.IsEnabled = WorkspaceGrid.IsEnabled = _ready && !_busy;
        EditorTabs.IsEnabled = _current >= 0;
        SaveButton.IsEnabled = _ready && !_busy && !_writeBlocked;
        ExportSelectedButton.IsEnabled = ExportAllButton.IsEnabled = _ready && !_busy && !_exportUncertain && !_writeBlocked;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SetControls();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _initialReadCancellation?.Cancel();
        base.OnClosed(e);
    }

    private static string LoadRoot()
    {
        var env = Environment.GetEnvironmentVariable("GMC_SMETA_PASSPORTS_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) return GmcSmeta.Core.Demo.DemoMode.ProfilePath(Path.GetFullPath(env));
        try
        {
            var settingsPath = GmcSmeta.Core.Demo.DemoMode.ProfilePath(SettingsPath);
            if (File.Exists(settingsPath))
            {
                using var settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
                var value = settings.RootElement.GetProperty("root").GetString();
                if (!string.IsNullOrWhiteSpace(value)) return GmcSmeta.Core.Demo.DemoMode.ProfilePath(Path.GetFullPath(value));
            }
        }
        catch (Exception) { /* A corrupted local UI setting cannot modify passport data. */ }
        return Path.Combine(GmcSmeta.Core.Demo.DemoMode.LocalData,
            "GMC-Smeta-Next", "Passports");
    }

    private void SetCatalogue(IReadOnlyList<VentEquipmentTemplate> catalogue)
    {
        _catalogue = catalogue.ToList();
        var selected = CatalogueBox.SelectedItem as string;
        CatalogueBox.ItemsSource = _catalogue.Select(x => x.Key).ToArray();
        if (selected is not null) CatalogueBox.SelectedItem = selected;
    }

    private void RefreshList(IReadOnlySet<Guid>? selection = null)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var selectedId = _current >= 0 && _current < _rows.Count ? _rows[_current].Id : Guid.Empty;
            var selected = selection ?? PassportList.SelectedItems.OfType<PassportListRow>().Select(x => x.Id).ToHashSet();
            var summaries = new List<PassportListRow>(_rows.Count);
            foreach (var p in _rows)
            {
                bool done;
                try { done = !VentPassports.IsDraft(p); }
                catch (ArgumentException) { done = false; }
                summaries.Add(new PassportListRow
                {
                    Id = p.Id, System = p.System,
                    Purpose = string.IsNullOrWhiteSpace(p.Purpose)
                        ? VentPassports.DetectPurpose(p.System) : p.Purpose,
                    PointsCount = p.Points.Count,
                    MeasurementStatus = done ? "Заполнены" : "Не заполнены"
                });
            }
            PassportList.ItemsSource = summaries;
            if (selectedId != Guid.Empty)
            {
                var index = summaries.FindIndex(x => x.Id == selectedId);
                if (index >= 0) PassportList.SelectedIndex = index;
                foreach (var summary in summaries)
                    if (summary.Id != selectedId && selected.Contains(summary.Id)) PassportList.SelectedItems.Add(summary);
            }
        }
        finally { _loading = wasLoading; }
    }

    private void LoadPassport(int index)
    {
        if (index < 0 || index >= _rows.Count) return;
        _loading = true;
        try
        {
            _current = index;
            var p = _rows[index];
            SystemBox.Text = p.System;
            PurposeBox.Text = p.Purpose;
            ObjectBox.Text = p.Object;
            AddressBox.Text = p.Address;
            OrganizationBox.Text = p.Organization;
            ZoneBox.Text = p.Zone;
            LocationBox.Text = p.Location;
            DateBox.Text = p.Date;
            FilterCheck.IsChecked = p.Filter;
            _equipment = VentPassports.DeepCopyEquipment(p.Equipment);
            _points = new ObservableCollection<VentFlowPoint>(
                p.Points.Select(x => new VentFlowPoint
                {
                    Section = x.Section, Room = x.Room, Project = x.Project, Actual = x.Actual
                }));
            PointsGrid.ItemsSource = _points;
            _sectionIndex = Math.Max(0, SectionCombo.SelectedIndex);
            ShowSection();
            if (_sectionIndex != 0) UpdateTotals();
            EditorTabs.IsEnabled = true;
        }
        finally { _loading = false; }
    }

    private void CollectSection()
    {
        if (_sectionIndex < 0 || _sectionIndex >= _equipment.Count || _sectionIndex == 6) return;
        if (!EquipmentGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !EquipmentGrid.CommitEdit(DataGridEditingUnit.Row, true))
            throw new InvalidOperationException("Завершите редактирование оборудования.");
        var spec = VentPassports.Sections[_sectionIndex].Parameters;
        var item = _equipment[_sectionIndex];
        var rows = _parameters.ToList();
        if (rows.Count != spec.Length) return;
        item.Project = rows.Select(r => r.Project ?? "").ToList();
        item.Actual = rows.Select(r => r.Actual ?? "").ToList();
        item.Notes = EquipmentNotes.Text;
        if (_sectionIndex == 0)
        {
            item.Project[3] = ""; // E.1.1 fan flow always belongs to E.2, never to a catalog.
            item.Actual[3] = "";
        }
    }

    private void ShowSection()
    {
        if (_sectionIndex < 0 || _sectionIndex >= VentPassports.Sections.Length) return;
        var section = _equipment[_sectionIndex];
        var names = VentPassports.Sections[_sectionIndex].Parameters;
        _parameters = new ObservableCollection<VentParameterRow>(
            names.Select((name, i) => new VentParameterRow
            {
                Parameter = name, Project = section.Project[i], Actual = section.Actual[i]
            }));
        EquipmentGrid.ItemsSource = _parameters;
        EquipmentGrid.IsReadOnly = _sectionIndex == 6;
        EquipmentNotes.Text = section.Notes;
        EquipmentNotes.IsEnabled = _sectionIndex is not (6 or 7);
        if (_sectionIndex == 0) UpdateTotals();
    }

    private void Collect()
    {
        if (_current < 0 || _current >= _rows.Count) return;
        CollectSection();
        if (!PointsGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !PointsGrid.CommitEdit(DataGridEditingUnit.Row, true))
            throw new InvalidOperationException("Завершите редактирование измерений.");
        var p = _rows[_current];
        p.System = SystemBox.Text.Trim();
        p.Purpose = PurposeBox.Text.Trim();
        p.Object = ObjectBox.Text;
        p.Address = AddressBox.Text;
        p.Organization = OrganizationBox.Text;
        p.Zone = ZoneBox.Text;
        p.Location = LocationBox.Text;
        p.Date = DateBox.Text;
        p.Filter = FilterCheck.IsChecked == true;
        p.Equipment = VentPassports.DeepCopyEquipment(_equipment);
        p.Points = _points.Where(x => new[] { x.Section, x.Room, x.Project, x.Actual }
                .Any(s => !string.IsNullOrWhiteSpace(s)))
            .Select(x => new VentFlowPoint
            {
                Section = x.Section.Trim(), Room = x.Room.Trim(),
                Project = x.Project.Trim(), Actual = x.Actual.Trim()
            }).ToList();
        VentPassports.Validate(p);
    }

    private void System_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var suggested = VentPassports.DetectPurpose(SystemBox.Text);
        if (suggested.Length > 0) PurposeBox.Text = suggested;
    }

    private void Section_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _current < 0) return;
        try { CollectSection(); }
        catch (InvalidOperationException ex)
        {
            _loading = true;
            try { SectionCombo.SelectedIndex = _sectionIndex; }
            finally { _loading = false; }
            MessageBox.Show(this, ex.Message, "Оборудование");
            return;
        }
        _sectionIndex = SectionCombo.SelectedIndex;
        ShowSection();
    }

    private void Equipment_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (_sectionIndex == 6 || (_sectionIndex == 0 &&
            _parameters.IndexOf((VentParameterRow)e.Row.Item) == 3))
            e.Cancel = true;
    }

    private void Catalogue_Click(object sender, RoutedEventArgs e)
    {
        if (_current < 0 || CatalogueBox.SelectedItem is not string key) return;
        var catalog = _catalogue.FirstOrDefault(c => c.Key == key);
        if (catalog is null) return;
        try { CollectSection(); }
        catch (InvalidOperationException ex) { MessageBox.Show(this, ex.Message, "Оборудование"); return; }
        var data = _rows[_current];
        VentPassports.ApplyTemplate(data, catalog);
        _equipment = VentPassports.DeepCopyEquipment(data.Equipment);
        FilterCheck.IsChecked = data.Filter;
        ShowSection();
        UpdateTotals();
    }

    private void UpdateTotals()
    {
        if (_loading && _current == -1) return;
        try
        {
            var points = _points.Where(x => new[] { x.Section, x.Room, x.Project, x.Actual }
                .Any(s => !string.IsNullOrWhiteSpace(s))).ToArray();
            var (project, actual) = VentPassports.Totals(points);
            TotalsLabel.Text = "Итого: проект " + (VentPassports.Format(project) is { Length: > 0 } pr ? pr : "—") +
                               " · факт " + (VentPassports.Format(actual) is { Length: > 0 } ac ? ac : "—") +
                               (actual is null ? " · ЧЕРНОВИК" : "");
            if (_sectionIndex == 0 && _parameters.Count > 3)
            {
                _parameters[3].Project = VentPassports.Format(project);
                _parameters[3].Actual = VentPassports.Format(actual);
                EquipmentGrid.Items.Refresh();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            TotalsLabel.Text = "Проверьте числа в столбцах расходов. Фактический итог не вычислен.";
            if (_sectionIndex == 0 && _parameters.Count > 3)
            {
                _parameters[3].Project = "";
                _parameters[3].Actual = "";
                EquipmentGrid.Items.Refresh();
            }
        }
    }

    private void AddPoint_Click(object sender, RoutedEventArgs e)
    {
        _points.Add(new VentFlowPoint());
        PointsGrid.SelectedIndex = _points.Count - 1;
    }

    private void DeletePoint_Click(object sender, RoutedEventArgs e)
    {
        if (PointsGrid.SelectedItem is VentFlowPoint point)
        {
            _points.Remove(point);
            UpdateTotals();
        }
    }

    private void Points_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(UpdateTotals), DispatcherPriority.Background);
    }

    private void Points_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (!Clipboard.ContainsText()) return;
        e.Handled = true;
        if (!PointsGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !PointsGrid.CommitEdit(DataGridEditingUnit.Row, true))
        {
            MessageBox.Show(this, "Завершите редактирование измерений.", "Вставка");
            return;
        }
        var content = Clipboard.GetText().Replace("\r\n", "\n").TrimEnd('\r', '\n');
        var startRow = Math.Max(0, PointsGrid.Items.IndexOf(PointsGrid.CurrentCell.Item));
        var startColumn = Math.Max(0, PointsGrid.CurrentCell.Column?.DisplayIndex ?? 0);
        foreach (var (line, lineIndex) in content.Split('\n').Select((s, i) => (s, i)))
        {
            var rowIndex = startRow + lineIndex;
            while (_points.Count <= rowIndex) _points.Add(new VentFlowPoint());
            var row = _points[rowIndex];
            foreach (var (value, offset) in line.Split('\t').Select((s, i) => (s, i)))
            {
                switch (startColumn + offset)
                {
                    case 0: row.Section = value; break;
                    case 1: row.Room = value; break;
                    case 2: row.Project = value; break;
                    case 3: row.Actual = value; break;
                }
            }
        }
        PointsGrid.Items.Refresh();
        UpdateTotals();
    }

    private async void Root_Click(object sender, RoutedEventArgs e) => await RunWriteAsync(async () =>
    {
        await SaveCurrentCoreAsync();
        var dlg = new OpenFolderDialog { Title = "Общий каталог PDF паспортов" };
        if (dlg.ShowDialog(this) != true) return;
        var root = GmcSmeta.Core.Demo.DemoMode.ProfilePath(Path.GetFullPath(dlg.FolderName));
        var previousRoot = _root;
        await Task.Run(() =>
        {
            // Root is a global user setting, not a per-object setting.
            // Include exports of deleted passports and other objects.
            if (!string.Equals(root, previousRoot, StringComparison.OrdinalIgnoreCase) &&
                _sql.HasAnyExports())
                throw new InvalidOperationException(
                    "Экспортированные PDF уже привязаны к предыдущему архиву. " +
                    "Переключение каталога без согласованного переноса файлов запрещено.");
            GmcSmeta.Core.Demo.DemoMode.EnsureProfileDirectory(root);
            GmcSmeta.Core.Demo.DemoMode.EnsureProfileDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(GmcSmeta.Core.Demo.DemoMode.ProfilePath(SettingsPath), JsonSerializer.Serialize(new { root }));
        });
        _root = root;
        ArchiveLabel.Text = "Архив PDF (рекомендуется общий сетевой каталог): " + root;
    }, "Архив паспортов");

    private static void OpenPath(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private async void History_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _busy || _current < 0) return;
        var id = _rows[_current].Id;
        var root = _root;
        SetBusy(true);
        try
        {
            var entries = await Task.Run(() => _sql.Exports(_objectId, id));
            if (entries.Count == 0)
            {
                MessageBox.Show(this, "Ранее созданных PDF для паспорта нет.", "Архив");
                return;
            }
            var picker = new Window
            {
                Owner = this, Title = "Архив выпусков", Width = 710, Height = 370,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var list = new ListBox
            {
                ItemsSource = entries.Select(x => $"{x.RelativePath}  ·  " +
                    (x.Draft ? "ЧЕРНОВИК" : "Заполнено") + $" · {x.Pages} стр.").ToArray(),
                Margin = LayoutSpacing.Get("LayoutSmallPickerInset")
            };
            var dock = new DockPanel();
            var close = ModalFormKeyboard.Cancel("Закрыть");
            DockPanel.SetDock(close, Dock.Bottom); dock.Children.Add(close); dock.Children.Add(list);
            picker.Content = dock;
            ModalFormKeyboard.Configure(picker, list, close, list, close);
            bool opening = false, pickerClosed = false;
            picker.Closed += (_, _) => pickerClosed = true;
            list.MouseDoubleClick += async (_, e) =>
            {
                if (opening || pickerClosed || e.ChangedButton != MouseButton.Left ||
                    e.OriginalSource is not DependencyObject source ||
                    ItemsControl.ContainerFromElement(list, source) is not ListBoxItem item) return;
                var index = list.ItemContainerGenerator.IndexFromContainer(item);
                if (index < 0 || index >= entries.Count) return;
                var selected = entries[index];
                opening = true;
                list.IsEnabled = false;
                try
                {
                    var file = await Task.Run(() =>
                    {
                        var path = PdfFilePath(root, selected.RelativePath);
                        using var stream = File.OpenRead(path);
                        var digest = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                        if (!digest.Equals(selected.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Контрольная сумма архивного PDF не совпадает.");
                        return path;
                    });
                    if (!pickerClosed) OpenPath(file);
                }
                catch (Exception ex)
                {
                    if (!pickerClosed) MessageBox.Show(picker, ex.Message, "Архив паспортов");
                }
                finally
                {
                    opening = false;
                    if (!pickerClosed) list.IsEnabled = true;
                }
            };
            picker.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Архив паспортов"); }
        finally { SetBusy(false); }
    }

    private static string PdfFilePath(string root, string relative)
    {
        var parts = relative.Split('/');
        if (parts.Length < 3 || parts[0] != "passports" ||
            parts.Any(x => x is "" or "." or "..") || relative.Contains('\\') ||
            relative.Contains(':') || Path.IsPathRooted(relative))
            throw new InvalidDataException("Недопустимый путь архива паспортов.");
        var basePath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(basePath,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PDF вне каталога архива.");
        return GmcSmeta.Core.Demo.DemoMode.ProfilePath(path);
    }

    private async Task ExportAsync(IReadOnlyList<VentPassport> selected)
    {
        if (!_ready || _busy || _exportUncertain) return;
        if (selected.Count == 0) { MessageBox.Show(this, "Выберите паспорта.", "PDF"); return; }
        await RunWriteAsync(async () =>
        {
            await SaveCurrentCoreAsync();
            var root = _root;
            // The editor is disabled until all rendering and registrations finish.
            var result = await Task.Run(() => ExportCore(selected, root));
            _exportUncertain = result.Uncertain;
            MessageBox.Show(this, $"Создано PDF: {result.Count}" +
                (result.Errors.Count == 0 ? "" : "\n" + string.Join("\n", result.Errors)) +
                (result.Uncertain ? "\nПовторный экспорт заблокирован. Сверьте архив и SQL перед повторным открытием." : ""),
                "Паспорта — экспорт", MessageBoxButton.OK,
                result.Errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }, "Паспорта — экспорт");
    }

    private (int Count, List<string> Errors, bool Uncertain) ExportCore(
        IReadOnlyList<VentPassport> selected, string root)
    {
        var errors = new List<string>();
        var count = 0;
        var uncertain = false;
        foreach (var p in selected)
        {
            try
            {
                // The selected passport snapshot is guarded by expected revision
                // when the generated PDF is registered.
                var result = VentPassportPdf.Create(p);
                var relative = $"passports/{_objectId}/{Sanitize(p.System)}-{p.Id:N}-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}.pdf";
                var path = PdfFilePath(root, relative);
                GmcSmeta.Core.Demo.DemoMode.EnsureProfileDirectory(Path.GetDirectoryName(path)!);
                var temp = GmcSmeta.Core.Demo.DemoMode.ProfilePath(path + ".tmp-" + Guid.NewGuid().ToString("N"));
                var published = false;
                var ownsTemporary = false;
                try
                {
                    using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        ownsTemporary = true;
                        fs.Write(result.Bytes);
                        fs.Flush(true);
                    }
                    GmcSmeta.Core.Demo.DemoMode.ProfilePath(temp);
                    GmcSmeta.Core.Demo.DemoMode.ProfilePath(path);
                    File.Move(temp, path, overwrite: false);
                    published = true;
                    var digest = Convert.ToHexString(SHA256.HashData(result.Bytes)).ToLowerInvariant();
                    _sql.RegisterExport(_objectId, new SqlServerPassports.ExportInfo(
                        p.Id, relative, digest, result.Draft, result.Pages), p.Revision);
                    count++;
                }
                catch (PassportExportCommitUncertainException ex)
                {
                    throw new PassportExportCommitUncertainException(ex.Message + "\n" + path, ex);
                }
                catch
                {
                    if (published && File.Exists(path)) File.Delete(GmcSmeta.Core.Demo.DemoMode.ProfilePath(path));
                    throw;
                }
                finally
                {
                    if (ownsTemporary)
                    {
                        try { File.Delete(GmcSmeta.Core.Demo.DemoMode.ProfilePath(temp)); }
                        catch { /* Do not hide the registration outcome. */ }
                    }
                }
            }
            catch (PassportExportCommitUncertainException ex)
            {
                errors.Add(p.System + ": " + ex.Message);
                uncertain = true;
                break; // do not continue the batch after an unknown registration
            }
            catch (Exception ex) { errors.Add(p.System + ": " + ex.Message); }
        }
        return (count, errors, uncertain);
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*".ToCharArray()).ToHashSet();
        var safe = new string((value ?? "").Select(x => invalid.Contains(x) || char.IsControl(x) ? '_' : x).ToArray())
            .Trim('.', ' ');
        if (safe.Length > 80) safe = safe[..80];
        return safe.Length > 0 ? safe : "Без обозначения";
    }

    private async void ExportSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = PassportList.SelectedItems.OfType<PassportListRow>().Select(x => x.Id).ToHashSet();
        if (selected.Count == 0 && _current >= 0) selected.Add(_rows[_current].Id);
        await ExportAsync(_rows.Where(x => selected.Contains(x.Id)).ToArray());
    }

    private async void ExportAll_Click(object sender, RoutedEventArgs e) => await ExportAsync(_rows.ToArray());
    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
