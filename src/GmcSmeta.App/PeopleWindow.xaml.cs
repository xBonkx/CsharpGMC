using System.Data;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Win32;

namespace GmcSmeta.App;

/// <summary>Python PeopleDialog dual-mode parity. The menu owner only calls the public constructor.</summary>
public partial class PeopleView : UserControl
{
    private SqlServerPeopleAccess _db = null!;
    private CancellationTokenSource? _initialCancellation;
    private CancellationTokenSource? _reloadCancellation;
    private bool _closed;
    private readonly long? _objectId;
    private AccessSite? _site;
    private List<AccessCompany> _companies = new();
    private List<PeoplePerson> _people = new();
    private List<PeopleCar> _cars = new();
    private Dictionary<long, string> _peopleSearch = new();
    private Dictionary<long, string> _carSearch = new();
    private List<HistoryOption> _history = new();
    private readonly HashSet<long> _checkedPeople = new();
    private readonly HashSet<long> _checkedCars = new();
    private string _revision = "";
    private bool _loading;
    private bool _defaultsApplied;
    private bool _registrationUncertain;
    private bool _operationBusy;
    private bool _checkUpdateQueued;
    private bool IsAccess => _objectId.HasValue;

    private sealed record HistoryOption(AccessHistory History, string Label);
    internal string Title => IsAccess ? "Список на допуск" : "Люди и автомобили";
    private Window OwnerWindow => Window.GetWindow(this) ?? throw new InvalidOperationException("Справочник не открыт.");
    internal event Action? CloseRequested;
    private readonly Func<bool>? _legacyAdmission;
    internal bool LegacyAdmissionCurrent => !_closed && _legacyAdmission?.Invoke() == true;
    internal bool HasPendingMutation => _operationBusy || _inlinePending || ScopedHasPending;
    internal bool CanRestart => !_operationBusy && !_inlinePending && !_loading && !ScopedHasPending &&
        !HasTextEditor(PeopleGrid) && !HasTextEditor(CarsGrid);

    private static bool HasTextEditor(DataGrid grid) =>
        grid.CurrentCell.IsValid && grid.CurrentCell.Column.GetCellContent(grid.CurrentCell.Item) is TextBox;

    public PeopleView(string connectionString, long? objectId = null, Func<bool>? legacyAdmission = null)
        : this(connectionString, objectId, legacyAdmission, null, null, null, null) { }

    internal PeopleView(string connectionString, long? objectId, Func<bool>? legacyAdmission,
        string? ownedSchema32Nonce, SqlWriteFeedCursor? displayed = null,
        Func<SqlWriteFeedCursor?>? liveScopedCursor = null, Func<bool>? scopedAdmission = null,
        SqlAccessListIssueCommand.Snapshot? initialAccess = null)
    {
        _loading = true;
        InitializeComponent();
        _objectId = objectId;
        if (ownedSchema32Nonce is not null)
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, ownedSchema32Nonce);
            if (displayed is not { IsPartial: false } || IsAccess &&
                (initialAccess is not { ListIssueReady: true } || initialAccess.Site.Id != objectId ||
                 !initialAccess.Cursor.IsCompletedContinuationOf(displayed)))
                throw new SqlWriteDependencyException("Нет полного исходного снимка справочника S-01.");
        }
        _scopedNonce = ownedSchema32Nonce;
        _initialScopedAccess = initialAccess;
        _scopedAdmission = scopedAdmission;
        _liveScopedCursor = liveScopedCursor;
        _displayedScopedCursor = displayed;
        _scopedConnectionString = connectionString;
        if (ownedSchema32Nonce is not null)
        {
            PreviewKeyDown += Scoped_PreviewKeyDown;
            if (IsAccess) CompanyBox.SelectionChanged += (_, _) =>
            {
                if (!_loading && !_operationBusy && CompanyBox.SelectedItem is AccessCompany)
                    _scopedCompanyNeedsReview = false;
                UpdateScopedAccessControls();
            };
        }
        _legacyAdmission = legacyAdmission ?? (ownedSchema32Nonce is not null ? () => false : () =>
            Window.GetWindow(this) is { } owner && MainWindow.LegacyServiceAdmissionCurrent(owner, connectionString));
        TitleText.Text = Title;
        SubtitleText.Text = IsAccess ?
            "Отметьте людей и автомобили для выбранного объекта. История каждого объекта независима." :
            "Общая база для всех объектов. Неактивные остаются в ранее выданных списках.";
        if (IsAccess)
        {
            HistoryPanel.Visibility = Visibility.Visible;
            AccessOptions.Visibility = Visibility.Visible;
            OrdersButton.Visibility = Visibility.Visible;
            ExportButton.Visibility = Visibility.Visible;
            PeopleAll.Visibility = PeopleNone.Visibility = Visibility.Visible;
            CarsAll.Visibility = CarsNone.Visibility = Visibility.Visible;
        }
        else
        {
            PeopleSelectedColumn.Visibility = Visibility.Collapsed;
            CarsSelectedColumn.Visibility = Visibility.Collapsed;
        }
        // No editing/export before the initial authoritative directory is available.
        var content = (UIElement)Content;
        content.IsEnabled = false;
        HintText.Text = "Загрузка справочника…";
        Loaded += async (_, _) =>
        {
            if (IsScoped) await ScopedDirectoryVisibilityChangedAsync(content);
            else await InitializeAsync(connectionString, content);
        };
        IsVisibleChanged += async (_, _) => await ScopedDirectoryVisibilityChangedAsync(content);
        Unloaded += async (_, _) => await ScopedDirectoryVisibilityChangedAsync(content);
    }

    internal bool TryLeave()
    {
        if (_operationBusy || _inlinePending) return false;
        if (IsScoped) return !ScopedHasPending && !HasTextEditor(PeopleGrid) && !HasTextEditor(CarsGrid);
        if (!LegacyAdmissionCurrent) return !HasTextEditor(PeopleGrid) && !HasTextEditor(CarsGrid);
        return _loading || (CommitChecks() && !_inlinePending);
    }

    internal void CloseView()
    {
        if (_closed) return;
        _closed = true;
        _initialCancellation?.Cancel();
        _reloadCancellation?.Cancel();
    }

    private async Task InitializeAsync(string connectionString, UIElement content)
    {
        if (_closed || !_loading || _initialCancellation is not null) return;
        if (!LegacyAdmissionCurrent) { _loading = false; HintText.Text = "Допуск изменился. Откройте справочник заново."; return; }
        using var cancellation = new CancellationTokenSource();
        _initialCancellation = cancellation;
        var token = cancellation.Token;
        var showInactive = ShowInactive.IsChecked == true;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var db = new SqlServerPeopleAccess(connectionString, token);
                token.ThrowIfCancellationRequested();
                var data = db.ReadInitialSnapshot(_objectId, showInactive, token);
                token.ThrowIfCancellationRequested();
                return (Db: db, Site: data.Site, Companies: data.Companies.ToList(),
                    History: data.History, Directory: data.Directory);
            }, token);
            if (_closed || token.IsCancellationRequested) return;
            if (!LegacyAdmissionCurrent) { _loading = false; HintText.Text = "Допуск изменился. Откройте справочник заново."; return; }
            HintText.Text = "Двойной щелчок или F2 — редактировать ячейку; Enter — сохранить, Esc — отменить.";
            _db = snapshot.Db;
            _site = snapshot.Site;
            if (_site is not null)
            {
                SubtitleText.Text = _site.Name + " · " + SubtitleText.Text;
                IntroBox.Text = PeopleRules.DefaultIntro(_site);
                _companies = snapshot.Companies;
                CompanyBox.ItemsSource = _companies;
                CompanyBox.SelectedItem = _companies.FirstOrDefault(x =>
                    x.Name.Contains("ГМЦ", StringComparison.OrdinalIgnoreCase)) ?? _companies.FirstOrDefault();
                ApplyHistory(snapshot.History);
            }
            ApplyDirectory(snapshot.Directory.People, snapshot.Directory.Cars, snapshot.Directory.Revision, null, null);
            content.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (_closed || token.IsCancellationRequested) return;
            _revision = "";
            MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            CloseRequested?.Invoke();
        }
        finally
        {
            _initialCancellation = null;
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_closed || _loading || _operationBusy || !LegacyAdmissionCurrent) return;
        if (_inlinePending) return;
        if (string.IsNullOrWhiteSpace(_revision))
        {
            HintText.Text = "Нет актуальной ревизии справочника. Измените фильтр или откройте окно заново.";
            return;
        }
        if (!CommitChecks())
        {
            HintText.Text = "Завершите редактирование списка.";
            return;
        }
        if (_inlinePending || !LegacyAdmissionCurrent) return; // Cell commit may have queued a directory write.
        RememberChecks();
        _operationBusy = true;
        var content = (UIElement)Content;
        content.IsEnabled = false;
        try { await action(); }
        catch (DBConcurrencyException)
        {
            try
            {
                await ReloadMutationAsync();
                MessageBox.Show(OwnerWindow, _registrationUncertain
                    ? "Файл списка уже создан. Проверьте запись журнала; не повторяйте экспорт."
                    : "Данные изменились в другом окне. Справочник перечитан; повторите действие.",
                    "Конфликт изменений", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(OwnerWindow, ex.Message, "Люди и автомобили", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operationBusy = false;
            if (!_closed) content.IsEnabled = true;
            if (_registrationUncertain)
                HintText.Text = "Файл создан, но запись в журнал не подтверждена. Повторный экспорт не выполняйте.";
            else if (string.IsNullOrWhiteSpace(_revision))
                HintText.Text = "Нет актуальной ревизии. Проверьте данные и обновите справочник перед следующим действием.";
        }
    }

    private bool CommitChecks() =>
        GridEditInteraction.TryCommitEditor(PeopleGrid) &&
        GridEditInteraction.TryCommitEditor(CarsGrid);

    private void RememberChecks()
    {
        if (!IsAccess || _loading) return;
        foreach (var row in _people)
            if (row.Selected) _checkedPeople.Add(row.Id); else _checkedPeople.Remove(row.Id);
        foreach (var row in _cars)
            if (row.Selected) _checkedCars.Add(row.Id); else _checkedCars.Remove(row.Id);
    }

    // Only the captured revision reaches SQL. No stale writes after an uncertain result.
    private async Task<T> MutateAsync<T>(Func<string,T> mutation)
    {
        if (_closed || !LegacyAdmissionCurrent || string.IsNullOrWhiteSpace(_revision))
            throw new InvalidOperationException("Допуск к записи справочника или исходная ревизия больше не актуальны. Откройте справочник заново.");
        var revision = _revision;
        _revision = "";
        return await Task.Run(() => mutation(revision));
    }

    private async Task ReloadMutationAsync(long? personId = null, long? carId = null)
    {
        var selectedP = personId ?? (PeopleGrid.SelectedItem as PeoplePerson)?.Id;
        var selectedC = carId ?? (CarsGrid.SelectedItem as PeopleCar)?.Id;
        var showInactive = ShowInactive.IsChecked == true;
        _revision = "";
        var data = await Task.Run(() => _db.Load(showInactive));
        if (!_closed) ApplyDirectory(data.People, data.Cars, data.Revision, selectedP, selectedC);
    }

    // Read-only refreshes may be cancelled; mutation readback is guarded until completion.
    private async Task ReloadReadOnlyAsync(AccessHistory? history = null)
    {
        if (_closed || _loading || _operationBusy || _reloadCancellation is not null || _inlinePending) return;
        if (!LegacyAdmissionCurrent || _db is null || !CommitChecks() || _inlinePending) return;
        RememberChecks();
        var selectedP = (PeopleGrid.SelectedItem as PeoplePerson)?.Id;
        var selectedC = (CarsGrid.SelectedItem as PeopleCar)?.Id;
        var showInactive = ShowInactive.IsChecked == true;
        var content = (UIElement)Content;
        using var cancellation = new CancellationTokenSource();
        _reloadCancellation = cancellation;
        var token = cancellation.Token;
        _revision = "";
        _loading = true;
        content.IsEnabled = false;
        HintText.Text = "Обновление справочника…";
        try
        {
            var data = await Task.Run(() => _db.Load(showInactive, token), token);
            if (_closed || token.IsCancellationRequested) return;
            if (!LegacyAdmissionCurrent) return;
            HintText.Text = _registrationUncertain
                ? "Файл создан, но запись в журнал не подтверждена. Повторный экспорт не выполняйте."
                : "Двойной щелчок или F2 — редактировать ячейку; Enter — сохранить, Esc — отменить.";
            if (history is not null) RestoreHistory(history);
            ApplyDirectory(data.People, data.Cars, data.Revision, selectedP, selectedC);
        }
        catch (Exception ex)
        {
            if (_closed || token.IsCancellationRequested) return;
            _revision = "";
            HintText.Text = "Не удалось обновить справочник. Сохранение заблокировано; измените фильтр или откройте окно заново.";
            MessageBox.Show(OwnerWindow, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _reloadCancellation = null;
            _loading = false;
            if (!_closed) content.IsEnabled = true;
        }
    }

    private bool ApplyDirectory(IReadOnlyList<PeoplePerson> people, IReadOnlyList<PeopleCar> cars,
        string revision, long? selectedP, long? selectedC, Func<bool>? publicationCurrent = null)
    {
        if (publicationCurrent?.Invoke() == false) return false;
        if (string.IsNullOrWhiteSpace(revision))
            throw new DBConcurrencyException("Справочник получен без ревизии. Повторите загрузку.");
        _people = people.ToList();
        _cars = cars.ToList();
        // Text fields are immutable until the next authoritative directory readback.
        _peopleSearch = _people.ToDictionary(p => p.Id, p => p.Fio + " " + p.Post + " " + p.Birth + " " + p.Note);
        _carSearch = _cars.ToDictionary(c => c.Id, c => c.Model + " " + c.Plate + " " + c.Note);
        _revision = revision;
        if (IsAccess)
        {
            // Python first-ever access list selects all active employees/vehicles.
            if (_history.Count == 0 && !_defaultsApplied)
            {
                foreach (var p in _people.Where(p => p.Active)) _checkedPeople.Add(p.Id);
                foreach (var car in _cars.Where(c => c.Active)) _checkedCars.Add(car.Id);
                _defaultsApplied = true;
            }
            foreach (var p in _people) p.Selected = _checkedPeople.Contains(p.Id);
            foreach (var c in _cars) c.Selected = _checkedCars.Contains(c.Id);
        }
        _loading = true;
        try
        {
            PeopleGrid.ItemsSource = _people;
            if (publicationCurrent?.Invoke() == false) return false;
            CarsGrid.ItemsSource = _cars;
            if (publicationCurrent?.Invoke() == false) return false;
            PeopleGrid.SelectedItem = _people.FirstOrDefault(x => x.Id == selectedP);
            if (publicationCurrent?.Invoke() == false) return false;
            CarsGrid.SelectedItem = _cars.FirstOrDefault(x => x.Id == selectedC);
            if (publicationCurrent?.Invoke() == false) return false;
        }
        finally { _loading = false; }
        ApplyFilter(publicationCurrent);
        return publicationCurrent?.Invoke() != false;
    }
    private void ApplyFilter(Func<bool>? publicationCurrent = null)
    {
        if (publicationCurrent?.Invoke() == false) return;
        var query = PeopleRules.Clean(SearchBox.Text);
        foreach (var (view, person) in new[] { (CollectionViewSource.GetDefaultView(PeopleGrid.ItemsSource), true),
            (CollectionViewSource.GetDefaultView(CarsGrid.ItemsSource), false) })
        {
            if (view is null) continue;
            view.Filter = row => person
                ? row is PeoplePerson p && _peopleSearch.TryGetValue(p.Id, out var personText) &&
                    personText.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                : row is PeopleCar c && _carSearch.TryGetValue(c.Id, out var carText) &&
                    carText.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            if (publicationCurrent?.Invoke() == false) return;
        }
        UpdateCounts();
    }
    private void UpdateCounts()
    {
        if (_loading) return;
        var selectedPeople = IsAccess ? _people.Count(x => x.Selected) : 0;
        var selectedCars = IsAccess ? _cars.Count(x => x.Selected) : 0;
        PeopleCount.Text = IsAccess
            ? $"в списке {selectedPeople} из {_people.Count}"
            : $"работают {_people.Count(x => x.Active)}, показано {PeopleGrid.Items.Count}";
        CarsCount.Text = IsAccess
            ? $"в списке {selectedCars} из {_cars.Count}"
            : $"{_cars.Count} авто";
        if (IsAccess)
            ExportButton.Content = $"Сформировать список (Excel) — {selectedPeople} чел., " +
                $"{selectedCars} авто";
        if (IsScopedAccess) UpdateScopedAccessControls();
    }
    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_loading && !_operationBusy && !_inlinePending && PeopleGrid is not null &&
            (IsScoped || LegacyAdmissionCurrent) && CommitChecks() && !_inlinePending) ApplyFilter();
    }
    private async void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || PeopleGrid is null) return;
        if (IsScoped) await ReloadScopedDirectoryAsync();
        else await ReloadReadOnlyAsync();
    }
    private void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateCounts();
        if (ReferenceEquals(sender, CarsGrid) || ReferenceEquals(sender, PeopleGrid)) UpdateScopedControls();
    }
    private void People_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IsScoped) return;
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Up or Key.Down)) return;
        Move(true, e.Key == Key.Up ? -1 : +1);
        e.Handled = true;
    }
    private void Cars_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Up or Key.Down)) return;
        if (IsScoped) return;
        Move(false, e.Key == Key.Up ? -1 : +1);
        e.Handled = true;
    }
    private void CheckCell_Changed(object sender, EventArgs e)
    {
        if (_loading || _operationBusy || !IsAccess || _checkUpdateQueued) return;
        _checkUpdateQueued = true;
        // Coalesce notifications from multiple realized checkboxes.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _checkUpdateQueued = false;
            if (!_closed && !_loading && !_operationBusy && IsAccess)
            {
                RememberChecks();
                UpdateCounts();
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }
    private PeoplePerson? SelectedPerson() => PeopleGrid.SelectedItem as PeoplePerson;
    private PeopleCar? SelectedCar() => CarsGrid.SelectedItem as PeopleCar;

    private PeoplePerson? PromptNewPerson()
    {
        var values = EditFields("Добавить человека", new (string, string)[]
        {
            ("ФИО", ""), ("Должность", "монтажник вент.систем"), ("Дата рождения", ""),
            ("Примечание", ""), ("ФИО — кого (пусто = автоматически)", ""),
            ("Должность — кого (пусто = автоматически)", "")
        });
        return values is null ? null : new PeoplePerson(0, values[0], values[1], values[2], values[3],
            values[4], values[5], true, 0);
    }
    private async void PersonAdd_Click(object sender, RoutedEventArgs e)
    {
        if (IsScoped) { await CreateScopedPersonAsync(); return; }
        await RunAsync(async () =>
        {
            if (PromptNewPerson() is not { } row) return;
            var result = await MutateAsync(revision => _db.SavePerson(row, revision));
            if (IsAccess) _checkedPeople.Add(result.Id);
            await ReloadMutationAsync(personId: result.Id);
        });
    }
    private PeopleCar? PromptNewCar()
    {
        var values = EditFields("Добавить автомобиль", new (string, string)[]
        { ("Марка / модель", ""), ("Госномер", ""), ("Примечание", "") });
        return values is null ? null : new PeopleCar(0, values[0], values[1], values[2], true, 0);
    }

    private async void CarAdd_Click(object sender, RoutedEventArgs e)
    {
        if (IsScoped) { await CreateScopedCarAsync(); return; }
        await RunAsync(async () =>
        {
            if (PromptNewCar() is not { } row) return;
            var result = await MutateAsync(revision => _db.SaveCar(row, revision));
            if (IsAccess) _checkedCars.Add(result.Id);
            await ReloadMutationAsync(carId: result.Id);
        });
    }
    private (long Id, bool Active, string Name)[] SelectedEntries(bool person) =>
        person ? PeopleGrid.SelectedItems.OfType<PeoplePerson>()
            .Select(p => (p.Id, p.Active, p.Fio)).ToArray() :
            CarsGrid.SelectedItems.OfType<PeopleCar>()
            .Select(c => (c.Id, c.Active, c.Model + " " + c.Plate)).ToArray();

    private bool IsMenuSnapshot(bool person, (long Id, bool Active, string Name)[] entries, string revision) =>
        !_closed && !_loading && !_inlinePending &&
        PeopleEntrySelection.Matches(entries, SelectedEntries(person), revision, _revision);

    private void People_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        OpenEntryMenu(true, e);
    private void Cars_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        OpenEntryMenu(false, e);

    private void OpenEntryMenu(bool person, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (_closed || _loading || _operationBusy || _inlinePending || string.IsNullOrWhiteSpace(_revision)) return;
        // Optional employee active route requires its admitted snapshot; no legacy fallback.
        if (IsScoped && (_pendingCarActive is not null || _scopedBasis is null || person && !_scopedBasis.PersonActiveReady)) return;
        var grid = person ? PeopleGrid : CarsGrid;
        if (person ? ContextMenuTarget.SelectRow<PeoplePerson>(grid, e) is null :
            ContextMenuTarget.SelectRow<PeopleCar>(grid, e) is null) return;
        var entries = SelectedEntries(person);
        if (entries.Length == 0 || IsScoped && !CanChangeScopedActive(person)) return;
        var revision = _revision;
        var menu = new ContextMenu();
        void Add(string title, string glyph, Action action, bool enabled = true, bool danger = false)
        {
            var item = ContextMenuIcons.Create(title, glyph, enabled, danger: danger);
            item.Click += (_, _) =>
            {
                if (!_operationBusy && IsMenuSnapshot(person, entries, revision)) action();
                else MessageBox.Show(OwnerWindow, "Выбор изменился. Откройте меню снова.", Title);
            };
            menu.Items.Add(item);
        }
        Add("Не работает у нас (скрыть из новых списков)", "X",
            () => ChangeActive(person, entries, false, revision),
            entries.Any(p => p.Active));
        if (ShowInactive.IsChecked == true)
            Add("Снова работает", "Check",
                () => ChangeActive(person, entries, true, revision),
                entries.Any(p => !p.Active));
        if (!IsScoped)
        {
            menu.Items.Add(new Separator());
            Add("Удалить из базы…", "Trash", () => DeleteEntries(person, entries, revision), danger: true);
        }
        ContextMenuTarget.OpenRowMenu(grid, e, menu);
    }

    private async void ChangeActive(bool person, (long Id, bool Active, string Name)[] entries,
        bool active, string revision)
    {
        if (IsScoped)
        {
            await ChangeActiveScopedAsync(person, entries, active, revision);
            return;
        }
        await RunAsync(async () =>
        {
            if (!IsMenuSnapshot(person, entries, revision)) return;
            var ids = PeopleEntrySelection.ChangedIds(entries, active);
            if (ids.Length == 0) return;
            await MutateAsync(expected => _db.SetActiveBatch(person, ids, active, expected));
            if (!active)
            {
                var checkedIds = person ? _checkedPeople : _checkedCars;
                foreach (var id in ids) checkedIds.Remove(id);
            }
            await ReloadMutationAsync();
        });
    }

    private void ToggleSelectedActive(bool person)
    {
        var entries = SelectedEntries(person);
        if (entries.Length == 0) return;
        // Mixed selection: hide active entries, never toggle each independently.
        var active = entries.All(p => !p.Active);
        ChangeActive(person, entries, active, _revision);
    }
    private void PersonActive_Click(object sender, RoutedEventArgs e) => ToggleSelectedActive(true);
    private void CarActive_Click(object sender, RoutedEventArgs e) => ToggleSelectedActive(false);
    private void PersonDelete_Click(object sender, RoutedEventArgs e) =>
        DeleteEntries(true, SelectedEntries(true), _revision);
    private void CarDelete_Click(object sender, RoutedEventArgs e) =>
        DeleteEntries(false, SelectedEntries(false), _revision);

    private async void DeleteEntries(bool person, (long Id, bool Active, string Name)[] entries,
        string revision)
    {
        if(IsScoped) { await DeleteScopedDirectoryAsync(person,entries,revision); return; }
        await RunAsync(async () =>
        {
            if (entries.Length == 0 || string.IsNullOrWhiteSpace(revision)) return;
            var ids = entries.Select(p => p.Id).OrderBy(id => id).ToArray();
            if (!IsMenuSnapshot(person, entries, revision)) return;
            var names = string.Join(", ", entries.Take(5).Select(p => p.Name)) +
                (entries.Length > 5 ? "…" : "");
            if (MessageBox.Show(OwnerWindow, $"Удалить из общей базы ({entries.Length}): {names}?\n\n" +
                    "Записи, связанные с ранее сформированными списками и приказами, будут отключены, а не удалены. " +
                    "Если сотрудник просто ушёл, лучше выбрать «Не работает у нас».",
                    "Удаление из базы", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes ||
                !IsMenuSnapshot(person, entries, revision)) return;
            var result = await MutateAsync(expected => _db.DeleteOrDeactivateBatch(person, ids, expected));
            var checkedIds = person ? _checkedPeople : _checkedCars;
            foreach (var id in ids) checkedIds.Remove(id);
            await ReloadMutationAsync();
            MessageBox.Show(OwnerWindow, $"Удалено: {result.Deleted}. Отключено (есть история): {result.Deactivated}.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }
    private async void Move(bool person, int delta)
    {
        if(IsScoped) { await MoveScopedDirectoryAsync(person,delta); return; }
        await RunAsync(async () =>
        {
            var selected = person ? SelectedPerson()?.Id : SelectedCar()?.Id;
            if (selected is null) return;
            var loaded = person ? _people.Select(p => p.Id).ToArray() : _cars.Select(c => c.Id).ToArray();
            if(PeopleEntrySelection.MoveOne(loaded,selected.Value,delta) is not { } ids) return;
            await MutateAsync(revision => _db.Reorder(person, ids, revision));
            await ReloadMutationAsync();
        });
    }
    private void PersonUp_Click(object sender, RoutedEventArgs e) => Move(true, -1);
    private void PersonDown_Click(object sender, RoutedEventArgs e) => Move(true, +1);
    private void CarUp_Click(object sender, RoutedEventArgs e) => Move(false, -1);
    private void CarDown_Click(object sender, RoutedEventArgs e) => Move(false, +1);
    private void CheckAll(bool people, bool selected)
    {
        if (_loading || _operationBusy || _inlinePending || IsScopedAccess && !CanEditScopedAccessDraft() ||
            !CommitChecks() || _inlinePending) return;
        if (people)
            foreach (var p in _people.Where(p => IsVisible(PeopleGrid, p))) p.Selected = selected;
        else
            foreach (var c in _cars.Where(c => IsVisible(CarsGrid, c))) c.Selected = selected;
        RememberChecks();
        (people ? PeopleGrid : CarsGrid).Items.Refresh();
        UpdateCounts();
    }
    private static bool IsVisible(DataGrid grid, object row) =>
        CollectionViewSource.GetDefaultView(grid.ItemsSource)?.Filter?.Invoke(row) ?? true;
    private void PeopleAll_Click(object sender, RoutedEventArgs e) => CheckAll(true, true);
    private void PeopleNone_Click(object sender, RoutedEventArgs e) => CheckAll(true, false);
    private void CarsAll_Click(object sender, RoutedEventArgs e) => CheckAll(false, true);
    private void CarsNone_Click(object sender, RoutedEventArgs e) => CheckAll(false, false);

    private string[]? EditFields(string title, IReadOnlyList<(string Label, string Value)> fields)
    {
        var dialog = new Window
        {
            Title = title, Owner = OwnerWindow, Width = 660, SizeToContent = SizeToContent.Height,
            MinWidth = 340, ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = System.Windows.Media.Brushes.White
        };
        DynamicFormLayout.Apply(dialog);
        var root = new StackPanel();
        var boxes = new List<TextBox>();
        foreach (var (label, value) in fields)
        {
            var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
            caption.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogListItemGap");
            root.Children.Add(caption);
            var box = new TextBox { Text = value, TabIndex = boxes.Count };
            DynamicFormLayout.Field(box);
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            box.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            root.Children.Add(box);
            boxes.Add(box);
        }
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Сохранить", TabIndex = boxes.Count };
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = boxes.Count + 1 };
        DynamicFormLayout.StyleActions(ok, cancel);
        ok.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        ok.Click += (_, _) => dialog.DialogResult = true;
        cancel.Click += (_, _) => dialog.DialogResult = false;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        dialog.Content = DynamicFormLayout.WithFooter(root, buttons);
        dialog.Loaded += (_, _) =>
        {
            if (boxes.Count > 0) { boxes[0].Focus(); boxes[0].SelectAll(); }
            else cancel.Focus();
        };
        if (dialog.ShowDialog() != true) return null;
        return boxes.Select(x => PeopleRules.Clean(x.Text)).ToArray();
    }

    private async void Import_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var picker = new OpenFileDialog { Filter = "Excel (*.xlsx;*.xlsm)|*.xlsx;*.xlsm" };
        if (picker.ShowDialog(OwnerWindow) != true) return;
        if (_closed || !LegacyAdmissionCurrent) return;
        var path = picker.FileName;
        var detected = await Task.Run(() => PeopleDocuments.ReadImport(path));
        if (_closed || !LegacyAdmissionCurrent) return;
        var review = new PeopleImportPreviewWindow(picker.FileName, detected) { Owner = OwnerWindow };
        if (review.ShowDialog() != true) return;
        var preview = review.Preview;
        var resultImport = await MutateAsync(revision => _db.Import(preview, revision));
        // One authoritative readback; apply imported checkmarks locally below.
        if (_closed || !LegacyAdmissionCurrent) return;
        await ReloadMutationAsync();
        if (_closed || !LegacyAdmissionCurrent) return;
        HintText.Text = $"Импорт: новых {resultImport.NewPeople} чел., {resultImport.NewCars} авто; " +
            $"существующих {resultImport.ExistingPeople} чел., {resultImport.ExistingCars} авто.";
        if (IsAccess)
        {
            // The refreshed directory can already contain a peer's edits.
            // Select only the confirmed physical IDs, not matching names.
            var importedPeople = resultImport.PeopleIds.ToHashSet();
            var importedCars = resultImport.CarIds.ToHashSet();
            _checkedPeople.Clear(); _checkedCars.Clear();
            foreach (var p in _people.Where(p => p.Active && importedPeople.Contains(p.Id)))
                _checkedPeople.Add(p.Id);
            foreach (var c in _cars.Where(c => c.Active && importedCars.Contains(c.Id)))
                _checkedCars.Add(c.Id);
            if (_checkedPeople.Count != importedPeople.Count || _checkedCars.Count != importedCars.Count)
                HintText.Text += " Часть импортированных записей уже недоступна для отметки.";
            foreach (var p in _people) p.Selected = _checkedPeople.Contains(p.Id);
            foreach (var c in _cars) c.Selected = _checkedCars.Contains(c.Id);
            PeopleGrid.Items.Refresh();
            CarsGrid.Items.Refresh();
            UpdateCounts();
        }
    });

    private async Task RefreshHistoryAsync(long registeredId)
    {
        if (!IsAccess) return;
        var id = _objectId!.Value;
        var history = await Task.Run(() => _db.History(id, "list"));
        if (_closed || !LegacyAdmissionCurrent) return;
        if (!history.Any(h => h.Id == registeredId))
            throw new DBConcurrencyException("Созданный список отсутствует в обновлённой истории.");
        ApplyHistory(history, registeredId);
    }

    private void ApplyHistory(IReadOnlyList<AccessHistory> history, long? registeredId = null)
    {
        _history = history.Select(h => new HistoryOption(h, $"{h.CreatedAt:dd.MM.yyyy HH:mm} · {h.User}")).ToList();
        var wasLoading = _loading;
        _loading = true;
        try
        {
            HistoryBox.ItemsSource = _history;
            if (registeredId.HasValue)
            {
                // A concurrent export may precede ours in the list. Keep the current
                // draft/checkmarks, and select exactly the registered export receipt.
                HistoryBox.SelectedItem = _history.FirstOrDefault(h => h.History.Id == registeredId.Value);
            }
            else if (_history.Count > 0)
            {
                HistoryBox.SelectedIndex = 0;
                RestoreHistory(_history[0].History);
            }
        }
        finally { _loading = wasLoading; }
    }
    private void RestoreHistory(AccessHistory history) => _ = RestoreHistoryData(history.Data);

    private bool RestoreHistoryData(string data)
    {
        if (string.IsNullOrWhiteSpace(data)) return false;
        try
        {
            var pdata = new HashSet<long>(); var cdata = new HashSet<long>();
            using var json = JsonDocument.Parse(data);
            var root = json.RootElement;
            if (root.TryGetProperty("People", out var pp) || root.TryGetProperty("people", out pp))
                if (pp.ValueKind == JsonValueKind.Array)
                    foreach (var p in pp.EnumerateArray())
                        if ((p.TryGetProperty("Id", out var pid) || p.TryGetProperty("id", out pid)) &&
                            pid.TryGetInt64(out var id)) pdata.Add(id);
            if (root.TryGetProperty("Cars", out var cc) || root.TryGetProperty("cars", out cc))
                if (cc.ValueKind == JsonValueKind.Array)
                    foreach (var car in cc.EnumerateArray())
                        if ((car.TryGetProperty("Id", out var cid) || car.TryGetProperty("id", out cid)) &&
                            cid.TryGetInt64(out var id)) cdata.Add(id);
            _checkedPeople.Clear(); _checkedCars.Clear();
            _checkedPeople.UnionWith(pdata); _checkedCars.UnionWith(cdata);
            if ((root.TryGetProperty("Intro", out var intro) || root.TryGetProperty("intro", out intro)) &&
                intro.ValueKind == JsonValueKind.String)
                IntroBox.Text = intro.GetString() ?? IntroBox.Text;
            if (root.TryGetProperty("CompanyId", out var company))
            {
                // A saved explicit null means no company, not an omitted legacy field.
                if (company.ValueKind == JsonValueKind.Null)
                {
                    CompanyBox.SelectedItem = null;
                }
                else if (company.ValueKind == JsonValueKind.Number && company.TryGetInt64(out var companyId))
                {
                    CompanyBox.SelectedItem = _companies.FirstOrDefault(x => x.Id == companyId);
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            HintText.Text = "Запись истории содержит повреждённый JSON. Старый файл сохранён; текущие галочки не изменены.";
            return false;
        }
    }
    private async void History_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (IsScoped)
        {
            if (IsScopedAccess && HistoryBox.SelectedItem is SqlServerPeopleAccess.Issue issue)
                await RestoreScopedAccessSelectionAsync(issue);
            return;
        }
        if (HistoryBox.SelectedItem is HistoryOption option) await ReloadReadOnlyAsync(option.History);
    }
    private async void OpenHistory_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (HistoryBox.SelectedItem is not HistoryOption option) return;
        await OpenHistoryFileAsync(option.History.File,
            () => !_closed && LegacyAdmissionCurrent && ReferenceEquals(HistoryBox.SelectedItem, option),
            path => Task.Run(() => File.Exists(path)),
            path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));
    });

    // A disconnected share can outlive the displayed history or its admission.
    // Never open the former selection or report its missing-file error after that.
    internal static async Task OpenHistoryFileAsync(string path, Func<bool> isCurrent,
        Func<string, Task<bool>> probe, Action<string> open)
    {
        if (!isCurrent()) return;
        bool exists;
        try { exists = await probe(path); }
        catch when (!isCurrent()) { return; }
        if (!isCurrent()) return;
        if (!exists)
            throw new FileNotFoundException("Файл ранее созданного списка не найден. История осталась в SQL Server.");
        open(path);
    }

    private async void Orders_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (!_objectId.HasValue) return;
        if (!LegacyAdmissionCurrent) return;
        var child = new OrdersWindow(_db, _objectId.Value, () => !_closed && LegacyAdmissionCurrent) { Owner = OwnerWindow };
        child.ShowDialog();
        if (_closed || !LegacyAdmissionCurrent) return;
        _revision = "";
        var id = _objectId.Value;
        _site = await Task.Run(() => _db.Site(id));
        await ReloadMutationAsync(); // orders update meta.rev; avoid stale revision for the next list.
    });
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (IsScoped)
        {
            if (IsScopedAccess) await ExportScopedAccessAsync();
            return;
        }
        await ExportLegacyAccessAsync();
    }

    private Task ExportLegacyAccessAsync() => RunAsync(async () =>
    {
        if (_site is null || _objectId is null || _registrationUncertain) return;
        var revision = _revision;
        if (string.IsNullOrWhiteSpace(revision))
            throw new InvalidOperationException("Сначала обновите справочник.");
        RememberChecks();
        var people = _people.Where(p => p.Selected)
            .Select(p => new AccessPerson(p.Id, p.Fio, p.Post, p.Birth)).ToArray();
        var cars = _cars.Where(c => c.Selected)
            .Select(c => new AccessCar(c.Id, c.Model, c.Plate)).ToArray();
        if (people.Length == 0) { MessageBox.Show(OwnerWindow, "Отметьте хотя бы одного человека."); return; }
        var company = CompanyBox.SelectedItem as AccessCompany;
        var letterhead = AccessListLetterhead.ForCompany(company);
        var req = letterhead.Requisites;
        var signer = letterhead.Signer;
        var site = _site;
        var objectId = _objectId.Value;
        var showInactive = ShowInactive.IsChecked == true;
        var companies = _companies.ToArray();
        var intro = IntroBox.Text;
        var initialFolder = await Task.Run(() => GmcSmeta.Core.AppConfig.InitialObjectExportDirectory(site.Folder));
        var picker = new SaveFileDialog
        {
            Title = "Сохранить список на допуск",
            Filter = "Excel (*.xlsx)|*.xlsx", DefaultExt = ".xlsx",
            FileName = PeopleRules.SafeFileName("Список людей " + _site.Name +
                " " + DateTime.Today.ToString("dd.MM.yyyy")) + ".xlsx",
            InitialDirectory = initialFolder
        };
        if (picker.ShowDialog(OwnerWindow) != true) return;
        if (_closed || !LegacyAdmissionCurrent || _revision != revision)
            throw new InvalidOperationException("Исходный справочник больше не актуален. Откройте его заново.");
        var path = picker.FileName;
        var operation = Guid.NewGuid();
        var snapshot = new AccessSnapshot(people, cars, intro, req, company?.Id,
            company?.Name ?? "", signer, operation);
        var payload = await Task.Run(() =>
        {
            var json = JsonSerializer.Serialize(snapshot);
            if (File.Exists(path))
                throw new IOException("Файл уже существует. Выберите другое имя — перезапись не допускается.");
            if (_db.Load(showInactive).Revision != revision ||
                _db.Site(objectId) != site || !_db.Companies().SequenceEqual(companies))
                throw new InvalidOperationException("Справочник, объект или реквизиты изменились. Перезапустите окно.");
            // No history record if XLSX was not successfully saved.
            PeopleDocuments.ExportAccessList(path, company, req, intro, people, cars, signer);
            return json;
        });
        long registeredId;
        try
        {
            var registered = await MutateAsync(expected => _db.RegisterExport(objectId, "list", path,
                payload, operation, expected));
            registeredId = registered.Id;
            _revision = registered.Revision;
        }
        catch (Exception)
        {
            // Recover only from a committed exact receipt; never repeat DML or remove the file.
            _revision = "";
            long? recoveredId = null;
            try
            {
                recoveredId = await Task.Run(() =>
                    _db.FindRegisteredExport(objectId, "list", path, payload, operation));
            }
            catch { /* An unreadable or conflicting receipt is still uncertain. */ }
            if (!recoveredId.HasValue)
            {
                _registrationUncertain = true;
                ExportButton.IsEnabled = false;
                HintText.Text = "Файл создан, но запись в журнал не подтверждена. Повторный экспорт не выполняйте.";
                throw;
            }
            registeredId = recoveredId.Value;
        }
        if (_closed || !LegacyAdmissionCurrent) return;
        HintText.Text = "Список создан и зарегистрирован в SQL Server.";
        try { await RefreshHistoryAsync(registeredId); }
        catch (Exception ex)
        {
            HintText.Text = "Список зарегистрирован. Не удалось обновить историю.";
            MessageBox.Show(OwnerWindow, "Файл сохранён: " + path + "\n" + ex.Message,
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (!_closed && LegacyAdmissionCurrent)
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    });
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
