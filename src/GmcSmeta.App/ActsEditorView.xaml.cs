using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

/// <summary>
/// Редактор акта КС-2 (ks_view.py): шапка в одну строку, панель действий, грид
/// строк с вводом «как в Excel», плитки итогов. Все записи — через транзакционные
/// методы SqlServerActs (SetQtyWithFormula / SetQuantitiesBatch / SaveDraft /
/// ToggleSigned / Create / Delete / AddExtraLine / UpdateExtraLine / DeleteExtraLine).
/// </summary>
public partial class ActsEditorView : UserControl
{
    private string _connectionString = "";
    private int _contractId;
    private string _title = "";
    private string _revision = "";
    private long _actId;
    private bool _building;
    private bool _loadingAct;
    private bool _loadFailed;
    private long _actLoadGeneration;
    private CancellationTokenSource? _actLoadCancellation;
    private string _actsRevision = "";
    private string _publishedActRevision = "";
    private long _publishedActId;
    private bool _tilesVisible = true;
    private List<SqlServerActs.ActInfo> _acts = new();
    private SqlServerActs.ActSheetData? _sheet;
    private SqlServerActs.ActDetails? _details;
    private ContractTotals? _totals;
    private bool _signed;
    private bool _contractLocked = true;
    private bool _isPosSmr;
    private bool _dsPerAct;
    private bool _roundRows;
    private bool _numManual;
    private bool _vatTop;
    private decimal _vatRate;
    private string _form = "";
    private bool _isContract;
    private TextBox? _qtyEditor;
    private int _moveAfter;
    private bool _inSave;
    private bool _signingAct;
    private bool _exportInProgress;
    private long _exportAttachmentGeneration;
    private int _pendingActWrites;
    private bool ActWritePending => _actCells is {Publishing:false} || _inSave || _signingAct || _pendingActWrites > 0;
    internal bool HasCacheActivity => HasWorkspaceActivity(includeGridEdit: true);
    private bool HasWorkspaceActivity(bool includeGridEdit) => ActWritePending || _loadingAct || _exportInProgress ||
        _scopedExtraQuantityPreparing || _scopedFormulaQuantityPreparation is not null ||
        (includeGridEdit && ActGrid is not null && GridEditInteraction.HasLayoutBlockingEdit(ActGrid)) ||
        ScopedChargeHasPendingInput() || _scopedPending is not null;
    internal bool CanNavigateWorkspace => !_building && !_actLoadRequired && !HasCacheActivity;
    // Only the explicit recovery path may read while an owned write or draft is unresolved.
    private bool ScopedActReadBlocked => _actCells is not null || _scopedExtraQuantityPreparing || _scopedFormulaQuantityPreparation is not null || _scopedReadNonce is not null &&
        (_scopedPending is not null || ScopedChargeHasPendingInput());

    /// <summary>Акт сменился или его итоги обновились (список актов слева перечитывает суммы).</summary>
    public event EventHandler? ActsChanged;
    /// <summary>«Акты» — свернуть список актов слева (владелец показывает/прячет панель).</summary>
    public event EventHandler<bool>? ListToggleChanged;
    public event EventHandler<string>? StatusRequested;

    public long SelectedActId => _resumeActId ?? (_loadingAct ? _activeReadActId : _actId);
    public IReadOnlyList<SqlServerActs.ActInfo> ActsSnapshot => _acts;
    internal string ActsSnapshotRevision => _actsRevision;
    public bool HasActs => _acts.Count > 0;
    internal bool CanCreateAct => IsLoaded && !_building && !_loadingAct && !_loadFailed &&
        !_actLoadRequired && !ActWritePending && !_contractLocked && _contractId > 0 &&
        !string.IsNullOrWhiteSpace(_revision);

    private readonly GridSearchDebounce? _actSearchDebounce;
    private bool _actSearchPending;
    private string _lastActSearchText = "";

    public ActsEditorView()
    {
        _readActCellSnapshot=PrefetchActCellsAsync;
        _reconcileScopedAct=ReconcileScopedActAsync;
        InitializeComponent();
        foreach(var kind in Enum.GetValues<ActChargeKind>())
        {
            var box=ChargeEditor(kind);
            box.GotKeyboardFocus+=(_,_)=>OpenOwnedChargeDraft(kind);
            box.TextChanged+=(_,_)=>TrackActDraft(_ownedChargeDrafts.GetValueOrDefault(kind),box);
        }
        _actSearchDebounce = GridSearchDebounce.Create(() => FilterRows(ActSearchActive),
            ActSearchActive, ActSearchBlocked);
        SearchBox.LostKeyboardFocus += (_, _) => _actSearchDebounce.FlushPending();
        ActGrid.IsVisibleChanged += (_, _) => UpdateActSearchVisibility();
        InitializeActMenuIcons();
        PreviewKeyDown += ScopedActHistoryKeyDown;
        ApplyTilesVisibility();
        Unloaded += (_,_) =>
        {
            _actSearchDebounce.Stop();
            PreserveRetiredActDrafts();
            _exportAttachmentGeneration++;
            _publishedActRevision = "";
            DetachQuantityEditor();
            StopScopedActPolling();
            CancelHiddenActRead();
        };
        Loaded += (_, _) =>
        {
            UpdateActReadVisibility();
            UpdateActSearchVisibility();
        };
        IsVisibleChanged += (_, _) => { SignalActCellInput(); UpdateActReadVisibility(); };
    }

    /// <summary>Bind the same editor to a document, whether hosted inline or in a legacy window.</summary>
    public void Bind(string connectionString, int contractId, string title, long? selectedActId = null)
        => _ = BindDocument(connectionString, contractId, title, selectedActId, exactAct: false);

    internal bool TryBindOverviewAct(string connectionString, int contractId, string title, long actId) =>
        TryStartOverviewActLoad(connectionString, contractId, title, actId, out _);

    internal bool TryStartOverviewActLoad(string connectionString, int contractId, string title, long actId, out Task load)
    {
        load = Task.CompletedTask;
        if (_scopedReadNonce is not null || contractId <= 0 || actId <= 0 || _building || _actLoadRequired || HasCacheActivity)
            return false;
        if (!TryCommitWorkspaceNavigation()) return false;
        load = BindDocument(connectionString, contractId, title, actId, exactAct: true);
        return true;
    }

    internal DataGrid? ActTabGrid => IsLoaded && IsVisible && ActGrid.IsVisible ? ActGrid : null;
    // Required readback / admitted input may continue while an embedded editor
    // is hidden. A linked group editor, however, would be removed by its host.
    internal bool HasActTabWriteBarrier => ActWritePending || _actLoadRequired || _scopedPending is not null ||
        _scopedExtraQuantityPreparing || _scopedFormulaQuantityPreparation is not null;

    internal bool TryCommitWorkspaceNavigation() => TryCommitWorkspaceNavigation(commitQuantity: false);

    internal bool TryCommitWorkspaceNavigation(bool commitQuantity)
    {
        // Only an explicit switch to Summary may submit the active quantity editor.
        // CellEditEnding validates/reserves the write. Never leave during its readback.
        if (_building || _actLoadRequired || HasWorkspaceActivity(includeGridEdit: !commitQuantity)) return false;
        if (_sheet is not null &&
            (!GridEditInteraction.TryCommitEditor(ActGrid))) return false;
        return CanNavigateWorkspace;
    }

    private Task BindDocument(string connectionString, int contractId, string title,
        long? selectedActId, bool exactAct, string? scopedReadNonce = null, bool scopedEditable = false,
        SqlWriteFeedCursor? scopedLaunchCursor = null, long? scopedAgreementId = null)
    {
        // A retained owned editor must never be rebound through a legacy route.
        if (_scopedReadNonce is not null && scopedReadNonce is null ||
            ActWritePending || _actLoadRequired || ScopedActReadBlocked)
            return Task.CompletedTask;
        RememberActViewport();
        var sameDocument = _contractId == contractId && _connectionString == connectionString &&
            _scopedReadNonce == scopedReadNonce && _scopedEditable == scopedEditable;
        // Keep the newest complete observation, even if a caller repeats an
        // older launch cursor while a previous rebind is still loading.
        static SqlWriteFeedCursor? Latest(SqlWriteFeedCursor? first, SqlWriteFeedCursor? second)
        {
            if (first is { IsPartial:true } || second is { IsPartial:true })
                throw new SqlWriteDependencyException("Требуется полный курсор КС-2.");
            if (first is null) return second;
            if (second is null || first.IsCompletedContinuationOf(second)) return first;
            if (second.IsCompletedContinuationOf(first)) return second;
            throw new SqlWriteDependencyException("Изменилось поколение журнала КС-2.");
        }
        var sameOwner = _contractId == contractId && _connectionString == connectionString &&
            _scopedReadNonce == scopedReadNonce && scopedReadNonce is not null;
        var prior = sameOwner
            ? Latest(Latest(_scopedActFeedCursor, ScopedReadCursor), _scopedActLaunchCursor) : null;
        _scopedActLaunchCursor = Latest(prior, scopedLaunchCursor);
        if(!sameDocument) ResetScopedActHistory();
        _scopedReadNonce = scopedReadNonce;
        _scopedEditable = scopedEditable;
        // The current editor's lawfully selected agreement survives same-owner rebinds and recovery.
        _scopedActAgreementId = scopedAgreementId ?? (sameOwner && scopedEditable ? _scopedActAgreementId : null);
        _scopedInputs = null;
        ScopedReadCursor = null;
        if (_connectionString != connectionString) ClearActViewports();
        _exactOverviewActId = exactAct ? selectedActId : null;
        if (!sameDocument)
        {
            _actExportCancellation?.Cancel();
            _actLoadCancellation?.Cancel();
            _actReadContext = null;
            _resumeActId = null;
            selectedActId ??= 0; // A pending ID from another document must never carry over.
            _actsRevision = "";
            _actId = 0;
            _acts = new();
            _sheet = null;
            _details = null;
            _totals = null;
        }
        _connectionString = connectionString;
        _contractId = contractId;
        _title = title;
        _contractLocked = true;
        _revision = "";
        UpdateScopedActPolling();
        return ReloadAsync(selectedActId, reuseList: sameDocument, requiredReadback: false);
    }

    public void SelectAct(long actId)
    {
        if (_contractId == 0 || _building || _actLoadRequired) return;
        if (actId == SelectedActId && (_loadingAct || _resumeActId.HasValue ||
            (_sheet is not null && (!string.IsNullOrEmpty(_revision) || ScopedReadCursor is not null)))) return;
        if (ActWritePending || _scopedPending is not null || ScopedChargeHasPendingInput() ||
            (!_loadingAct && !_resumeActId.HasValue && _sheet is not null &&
             (!GridEditInteraction.TryCommitEditor(ActGrid))) ||
            ActWritePending || ScopedActReadBlocked)
        {
            SetStatus("Завершите ввод и сохранение текущей КС-2 перед переключением.", true);
            SyncActSelector();
            ActsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        _revision = "";
        _ = ReloadAsync(actId, reuseList: true, requiredReadback: false);
    }

    private void SyncActSelector()
    {
        // The embedded workspace already owns selection. Do not populate a
        // hidden compatibility selector on every act readback.
        if (ActCombo.Visibility != Visibility.Visible) return;
        var previous = _building;
        _building = true;
        try
        {
            var choices = _acts.Select(a => new ActItem(a)).ToList();
            if (ActCombo.ItemsSource is not List<ActItem> existing || !existing.SequenceEqual(choices))
                ActCombo.ItemsSource = choices;
            ActCombo.SelectedItem = (ActCombo.ItemsSource as List<ActItem>)?.FirstOrDefault(a => a.Info.Id == _actId);
        }
        finally { _building = previous; }
    }

    // Prevent a selection change from redirecting a pending write to another act.
    private async Task<T> RunActWriteAsync<T>(Func<T> action)
    {
        if (_scopedReadNonce is not null || _contractLocked || !IsLoaded || _loadFailed || _loadingAct)
            throw new InvalidOperationException("Запись КС недоступна для текущего документа.");
        _pendingActWrites++;
        try { return await Task.Run(action); }
        finally { _pendingActWrites--; }
    }

    public void RefreshFromServer()
    {
        if (_contractId == 0 || _building || ActWritePending || _actLoadRequired) return;
        if (ScopedChargeHasPendingInput()) return;
        if (_scopedPending is { } pending)
        {
            ScopedWriteCompletion = RunScopedActWriteAsync(pending,reconcileOnly:true);
            return;
        }
        if (_sheet is not null && !GridEditInteraction.TryCommitEditor(ActGrid)) return;
        if (ActWritePending || ScopedActReadBlocked) return;
        _revision = string.Empty;
        _ = ReloadAsync(null, reuseList: false, requiredReadback: false);
    }

    internal static bool CanReuseActOnReturn(string published, string displayed, string listRevision,
        string observed, long publishedId, long selectedId, bool cleanReadOnly) =>
        KsReadRevisionPolicy.CanReuse(published, displayed, listRevision, observed,
            publishedId, selectedId, cleanReadOnly);

    // Drafts retain the existing full readback: charges and quantity bindings
    // can contain unsaved input. Only signed acts and a confirmed empty list
    // have no such mutable fields.
    private bool CleanReadOnlyAct => !_loadFailed && !ActWritePending && !_exportInProgress &&
        !GridEditInteraction.HasLayoutBlockingEdit(ActGrid) &&
        (_actId == 0 ? _acts.Count == 0 && _sheet is null :
            Current is { Signed: true } && _signed && _sheet is not null &&
            _details is not null && _totals is not null && SignedCheck.IsChecked == true);

    internal async void RefreshOnTabReturn()
    {
        if (_contractId == 0 || _building || _loadingAct || ActWritePending || ScopedActReadBlocked) return;
        // Passive refresh must not commit or discard an editor that survived focus loss.
        if (GridEditInteraction.HasLayoutBlockingEdit(ActGrid)) return;
        if (_resumeActId.HasValue)
        {
            ResumeActReadIfNeeded();
            return;
        }
        if (IsLoaded && !IsVisible)
        {
            _ = ReloadAsync(null, reuseList: false, requiredReadback: false);
            return;
        }
        if (_scopedReadNonce is not null)
        {
            await PollScopedActFromFeedAsync(); // never auto-replay or auto-reconcile a pending write
            return;
        }
        var revision = _revision;
        var actId = _actId;
        if (!IsLoaded || !CanReuseActOnReturn(_publishedActRevision, revision, _actsRevision,
            revision, _publishedActId, actId, CleanReadOnlyAct))
        {
            RefreshFromServer();
            return;
        }

        var generation = ++_actLoadGeneration;
        using var cancellation = new CancellationTokenSource();
        _actLoadCancellation = cancellation;
        _activeReadActId = actId;
        var token = cancellation.Token;
        var attachment = _exportAttachmentGeneration;
        var connectionString = _connectionString;
        var contractId = _contractId;
        _revision = "";
        _loadingAct = true;
        _building = true;
        // The signed checkbox, new-act command and selection must not run
        // during revalidation; existing write guards also reject empty revision.
        var enabled = IsEnabled;
        IsEnabled = false;
        var hit = false;
        try
        {
            var observed = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult();
                return SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
            }, token);
            if (token.IsCancellationRequested || generation != _actLoadGeneration || contractId != _contractId ||
                connectionString != _connectionString) return;
            hit = IsLoaded && IsVisible && attachment == _exportAttachmentGeneration &&
                CanReuseActOnReturn(_publishedActRevision, revision, _actsRevision,
                    observed, _publishedActId, _actId, CleanReadOnlyAct) && _actId == actId;
            if (hit)
            {
                _revision = revision;
                StartupTrace.Mark("act_tab_revision_hit");
            }
        }
        catch (Exception)
        {
            // A failed probe must not authorize writes. Fall back to the
            // established full loader and its error presentation.
        }
        finally
        {
            IsEnabled = enabled;
            if (ReferenceEquals(_actLoadCancellation, cancellation)) _actLoadCancellation = null;
            if (generation == _actLoadGeneration)
            {
                _loadingAct = false;
                _building = false;
                // A cancelled probe can return directly from the try block.
                // Resume here, even if its continuation never reaches the code below.
                if (token.IsCancellationRequested) ResumeActReadIfNeeded();
            }
        }
        if (generation != _actLoadGeneration || token.IsCancellationRequested || !IsLoaded || !IsVisible) return;
        if (!hit) await ReloadAsync(actId, reuseList: false, requiredReadback: false);
    }

    /// <summary>Показывать поле выбора акта (в отдельном окне без списка слева).</summary>
    public void ShowActSelector(bool show)
    {
        ActCombo.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) SyncActSelector();
    }

    /// <summary>Кнопка «Акты» нужна только когда список актов вообще есть.</summary>
    public void ShowListToggle(bool show) =>
        ListToggle.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    private string ServerRevision()
    {
        if (_loadingAct || _loadFailed || string.IsNullOrEmpty(_revision))
            throw new InvalidOperationException("Сначала перечитайте КС-2. Ревизия отображённого акта не подтверждена.");
        return _revision;
    }

    private sealed record ActCommandTarget(string ConnectionString, int ContractId, long ActId, string Revision,
        long ReadGeneration, long AttachmentGeneration, CellWriteBaseline? WriteBaseline = null,
        string? ScopedNonce = null, SqlWriteFeedCursor? ScopedCursor = null, string? ActNumber = null, DateTime ActDate = default);

    private ActCommandTarget? CaptureActCommand()
    {
        if (_scopedReadNonce is not null || !IsLoaded || _building || ActWritePending || _loadingAct || _loadFailed ||
            _actId <= 0 || string.IsNullOrEmpty(_revision)) return null;
        return new ActCommandTarget(_connectionString, _contractId, _actId, _revision,
            _actLoadGeneration, _exportAttachmentGeneration, ActBaselineAt(_revision));
    }

    private bool IsCurrentActCommand(ActCommandTarget target) =>
        target.ScopedNonce is null && _scopedReadNonce is null &&
        IsLoaded && !_building && !ActWritePending && !_loadingAct && !_loadFailed &&
        _connectionString == target.ConnectionString && _contractId == target.ContractId &&
        _actId == target.ActId && _revision == target.Revision &&
        KsReadRevisionPolicy.IsSameGeneration(target.ReadGeneration, target.AttachmentGeneration,
            _actLoadGeneration, _exportAttachmentGeneration);

    private void RequireCurrentActCommand(ActCommandTarget target)
    {
        if (!IsCurrentActCommand(target))
            throw new InvalidOperationException("Акт или данные изменились. Откройте команду заново.");
    }

    private void SetStatus(string message, bool error = false)
    {
        if (IsVisible && Window.GetWindow(this) is MainWindow main)
        {
            main.StatusText.Text = message;
            main.StatusText.Foreground = new SolidColorBrush(error
                ? Color.FromRgb(0xC5, 0x30, 0x30)
                : Color.FromRgb(0x64, 0x74, 0x8B));
        }
        StatusRequested?.Invoke(this, message);
    }

    private static bool Confirm(string title, string text) =>
        MessageBox.Show(Window.GetWindow(App.Current.MainWindow) ?? App.Current.MainWindow, text, title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    // ------------------------------------------------------------------ load

    public void Reload() => Reload(null);

    private void Reload(long? requestedActId) => _ = ReloadAsync(requestedActId, reuseList: false);

    private sealed record ActItem(SqlServerActs.ActInfo Info)
    {
        public override string ToString() =>
            $"КС-2 № {Info.Number} от {Info.Date:dd.MM.yyyy}" + (Info.Signed ? " — подписан" : "");
    }

    // Never consult ActCombo.SelectedItem here: it still holds the old act
    // when the left-hand list requests another ID, and it may be hidden.
    private SqlServerActs.ActInfo? Current => _acts.FirstOrDefault(a => a.Id == _actId);

    private bool ApplyActSnapshot(ActLoadSnapshot loaded, Func<bool> isCurrent)
    {
            _contractLocked = !loaded.ContractCanWrite || (loaded.Details?.ContractLocked ?? false) ||
                SqlSchemaCompatibility.IsPreviewDatabase(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_connectionString).InitialCatalog);
            WriteAccessHint.Visibility = loaded.ScopedCursor is null && _contractLocked
                ? Visibility.Visible : Visibility.Collapsed;
            WriteAccessText.Text = "КС открыта только для просмотра: запись недоступна для этого подключения или документа.";
            var current = Current;
            SyncActSelector();
            if (!isCurrent()) return false;
            if (current is null)
            {
                ShowActUnavailable(null);
                return isCurrent();
            }
            _sheet = loaded.Sheet ?? throw new InvalidOperationException("Нет строк КС-2.");
            _sharedExtraIds = loaded.SharedExtraIds;
            _details = loaded.Details;
            _totals = loaded.Totals;
            var rules = loaded.Rules ?? throw new InvalidOperationException("Нет настроек КС-2.");
            _form = _sheet.Form;
            _numManual = _sheet.NumManual;
            _dsPerAct = rules.Has(_form, "ds_per_act");
            _roundRows = rules.Has(_form, "round_rows");
            _vatTop = rules.Has(_form, "vat_top") || _form == "dns";
            _vatRate = _totals?.VatRate ?? 0m;
            _isPosSmr = _details?.SmrMode == "pos";
            _isContract = _totals is not null && _totals.Kind is "main" or "dop";
            _signed = current.Signed;

            ActCaption.Text = $"КС-2 № {current.Number}" +
                (current.Date == default ? "" : $" от {current.Date:dd.MM.yyyy}");
            var bits = new List<string>();
            if (!string.IsNullOrWhiteSpace(_title)) bits.Add(_title);
            if (current.PeriodFrom is not null || current.PeriodTo is not null)
                bits.Add($"период {(current.PeriodFrom is DateTime f ? f.ToString("dd.MM.yyyy") : "…")} – " +
                         $"{(current.PeriodTo is DateTime t ? t.ToString("dd.MM.yyyy") : "…")}");
            if (_dsPerAct && !string.IsNullOrEmpty(current.DsNo))
                bits.Add($"ДС № {current.DsNo}" + (string.IsNullOrEmpty(current.DsDate) ? "" : $" от {current.DsDate}"));
            ActSub.Text = string.Join("   ·   ", bits);
            ActSub.Visibility = bits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ActCaption.ToolTip = ActCaption.Text + (bits.Count > 0 ? "\n" + ActSub.Text : "") + "\nДвойной щелчок — свойства акта";

            // подписанный акт (или заблокированный договор) запрещает правки
            SignedCheck.IsChecked = _signed;
            SignedCheck.IsEnabled = !_contractLocked;
            PropsButton.IsEnabled = !_signed && !_contractLocked;
            ExtraMenuItem.IsEnabled = !_signed && !_contractLocked;
            DeleteActMenuItem.IsEnabled = !_signed && !_contractLocked;
            CloseVolumesButton.IsEnabled = !_signed && !_contractLocked;
            FillRestButton.IsEnabled = !_signed && !_contractLocked;
            ClearButton.IsEnabled = !_signed && !_contractLocked;
            IssuedMenuItem.IsEnabled = !_signed && !_contractLocked;
            var manualSections=!string.IsNullOrEmpty(_details?.SectionAmountsJson);
            SmrInput.IsEnabled = !_signed && !_contractLocked && !_isPosSmr && !manualSections;
            TrInput.IsEnabled = !_signed && !_contractLocked && !manualSections;
            PnrInput.IsEnabled = !_signed && !_contractLocked;
            SmrBySystemCheck.IsEnabled = _scopedReadNonce is null && !_signed && !_contractLocked && !manualSections;
            var adjustmentAvailable=SqlSchemaCompatibility.Schema31WritesAllowed(_connectionString)&&_details?.SupportsAdjustment==true;
            ActDiscountMenuItem.Visibility=SectionAmountsMenuItem.Visibility=adjustmentAvailable?Visibility.Visible:Visibility.Collapsed;
            ActDiscountMenuItem.IsEnabled=SectionAmountsMenuItem.IsEnabled=adjustmentAvailable&&!_signed&&!_contractLocked;
            RestAllMenuItem.IsEnabled=!_signed&&!_contractLocked&&!manualSections;

            if (!BuildGrid(isCurrent, loaded.PreparedRows)) return false;
            FillActFooter(loaded.PreparedFooter);
            if (!isCurrent()) return false;
            // The complete header, rows and totals are prepared before reveal.
            EmptyPanel.Visibility = Visibility.Collapsed;
            EditorRoot.Visibility = Visibility.Visible;
            SetStatus(loaded.ScopedCursor is null ? $"Открыта КС-2 № {current.Number}" :
                $"КС-2 № {current.Number} · S-01");
            return isCurrent();
    }

    private void ClearActSheetState()
    {
        PreserveRetiredActDrafts();
        _sheet = null;
        _indexedRefNumbers = null;
        _quantityReferenceIndex = null;
        _sharedExtraIds.Clear();
        _details = null;
        _totals = null;
        DetachQuantityEditor();
        _rows = null;
        _referenceHighlights = null;
        _moveAfter = 0;
    }

    private void ShowActUnavailable(string? error)
    {
        ClearActSheetState();
        ActGrid.ItemsSource = null;
        EditorRoot.Visibility = Visibility.Collapsed;
        EmptyPanel.Visibility = Visibility.Visible;
        EmptyTitle.Text = error is null ? "Актов по этому документу ещё нет" : "Не удалось открыть КС-2";
        EmptyDescription.Text = error ?? "Нажмите «Новый акт», отметьте, что сдаёте, впишите СМР — и сохраните КС-2 и КС-3.";
        RetryActButton.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RetryAct_Click(object sender, RoutedEventArgs e) => RefreshFromServer();

    // ------------------------------------------------------------------ grid

    private static string Qty(decimal v) => KsQuantityDisplay.Display(v);

    private decimal LineAmount(decimal qty, decimal price) => LineAmount(qty, price, _roundRows);

    private static decimal LineAmount(decimal qty, decimal price, bool roundRows) => decimal.Round(qty * price, 2,
        roundRows ? MidpointRounding.AwayFromZero : MidpointRounding.ToEven);

    private ObservableCollection<KsRowVm>? _rows;

    private void BuildGrid() => BuildGrid(null);

    internal static List<KsRowVm> PrepareActGridRows(SqlServerActs.ActSheetData? sheet,
        SqlServerActs.ActDetails? details, bool roundRows, CancellationToken token,
        int limit = 0, Action<KsRowVm[]>? opening = null)
    {
        // WPF observes only the completed collection; do not notify for each unpublished row.
        var items = new List<KsRowVm>();
        void Add(KsRowVm row)
        {
            items.Add(row);
            if (opening is not null && items.Count == limit)
                opening(items.ToArray());
        }
        if (sheet is not null)
        {
            token.ThrowIfCancellationRequested();
            var sections = ProjectActSections(sheet, details, details?.SmrMode == "pos", roundRows,
                out var positionsBySystem, token);
            foreach (var section in sections)
            {
                token.ThrowIfCancellationRequested();
                var back = section.IsSub ? "#E8F5FC" : "#F1F4F9";
                // A section label may format both allocations; all child tooltips share it.
                var sectionName = section.Name;
                Add(new KsRowVm
                {
                    IsSection = true, IsSub = section.IsSub, SystemId = section.SystemId,
                    Name = sectionName, InAct = section.InAct,
                    Amount = SectionAmountText(section), RowBack = back, NowCellBack = back,
                });
                if (section.Unallocated) continue;
                var sectionTip = sectionName.Length == 0 ? "" : "\nРаздел: " + sectionName;
                foreach (var position in positionsBySystem.For(section.SystemId, token))
                {
                    token.ThrowIfCancellationRequested();
                    Add(PositionRow(position, sheet, roundRows, sectionTip));
                }
            }
        }
        return items;
    }

    private bool BuildGrid(Func<bool>? isCurrent, ObservableCollection<KsRowVm>? prepared = null)
    {
        if (isCurrent is not null && (!isCurrent() || GridEditInteraction.HasLayoutBlockingEdit(ActGrid)))
            return false;
        DetachQuantityEditor();
        var items = prepared ?? new ObservableCollection<KsRowVm>(PrepareActGridRows(_sheet, _details, _roundRows, default));
        _rows = items;
        _referenceHighlights = null;
        // ItemsSource and Filter each raise synchronous WPF notifications.
        // Never filter the new owner's collection from an abandoned load.
        bool CurrentGrid() => isCurrent is null || isCurrent() &&
            ReferenceEquals(_rows, items) && ReferenceEquals(ActGrid.ItemsSource, items) &&
            !GridEditInteraction.HasLayoutBlockingEdit(ActGrid);
        if (!ReferenceEquals(ActGrid.ItemsSource, items)) ActGrid.ItemsSource = items;
        if (!CurrentGrid()) return false;
        FilterRows(isCurrent is null ? null : CurrentGrid);
        return CurrentGrid();
    }

    private static KsRowVm PositionRow(SqlServerActs.ActSheetRow p, SqlServerActs.ActSheetData sheet, bool roundRows, string sectionTip)
    {
        var name = p.Name;
        var tooltip = p.Name + sectionTip;
        if (p.OutOfKp)
        {
            name += "   ·   Вне сметы";
            tooltip += "\nВне сметы";
        }
        if (sheet.Form == "r4" && !string.IsNullOrEmpty(p.WorkCode))
        {
            name += "   ·   " + p.WorkCode;
            tooltip += "\nКод работ: " + p.WorkCode;
        }
        var now = p.LineQty;
        var displayed = ActQuantityFormulas.Display(p.LineFormula ?? "", sheet.RefDisplay);
        var left = p.OutOfKp ? 0m : p.QtyByKp - p.ClosedByOthers - now;
        var inAct = p.LineId is not null;
        var warn = p.TrackIssues && p.ClosedByOthers + now - p.Issued > 0.000001m;
        var amount = inAct ? LineAmount(now, p.LinePrice, roundRows) : 0m;
        var nowText = now != 0m || displayed.Length > 0 ? Qty(now) : "";
        return new KsRowVm
        {
            PositionId = p.PositionId,
            SystemId = p.SystemId,
            OutOfKp = p.OutOfKp,
            Num = p.NumText,
            Name = name,
            NameToolTip = tooltip,
            Unit = p.Unit,
            QtyByKp = p.OutOfKp ? "" : Qty(p.QtyByKp),
            Before = p.ClosedByOthers == 0m ? "" : Qty(p.ClosedByOthers),
            Now = nowText,
            NowValue = now,
            NowRaw = displayed.Length > 0 ? displayed : KsQuantityDisplay.Editor(now, nowText.Length != 0),
            NowToolTip = displayed,
            Left = p.OutOfKp ? "" : (Math.Abs(left) > 0.000000001m ? Qty(left) : "—"),
            LeftRaw = left,
            RestRaw = p.OutOfKp ? 0m : p.QtyByKp - p.ClosedByOthers,
            Issued = p.Issued == 0m ? "" : Qty(p.Issued),
            Price = Money.Format(inAct ? p.LinePrice : p.Price),
            Amount = inAct ? Money.Format(amount) : "",
            AmountRaw = amount,
            InAct = inAct,
            Warn = warn,
            OverLeft = left < -0.000000001m,
        };
    }

    private bool ActSearchActive() => IsLoaded && IsVisible && ActGrid.IsVisible &&
        _rows is not null && ReferenceEquals(ActGrid.ItemsSource, _rows);

    private bool ActSearchBlocked() => _building || _loadFailed || _actLoadRequired || HasCacheActivity;

    private void UpdateActSearchVisibility()
    {
        if (!ActSearchActive()) _actSearchDebounce?.Stop();
        else if (_actSearchPending) _actSearchDebounce?.Schedule(SearchBox.Text);
    }

    private readonly record struct ActFilterState(string Search, bool OnlyAct, bool OnlyRest, bool OnlyRestOutside, bool SameGroup)
    {
        internal bool Active => OnlyAct || OnlyRest || OnlyRestOutside || !string.IsNullOrWhiteSpace(Search);
    }

    private ActFilterState CaptureActFilter() => new(SearchBox.Text, OnlyActToggle.IsChecked == true,
        OnlyRestToggle.IsChecked == true, OnlyRestOutsideToggle.IsChecked == true, _actSameGroupEnabled);

    private void FilterRows(Func<bool>? isCurrent = null)
    {
        if (_rows is null || isCurrent?.Invoke() == false) return;
        var view = CollectionViewSource.GetDefaultView(ActGrid.ItemsSource);
        if (view is null) return;
        _actSearchDebounce?.Stop();
        _actSearchPending = false;
        if (ApplyActSameGroupView(view, isCurrent))
        {
            if (isCurrent?.Invoke() != false) UpdateSelectionQty();
            return;
        }
        // The source is already typed and ActGrid cannot add placeholder rows. On a
        // cold unfiltered bind, even assigning a pass-through filter forces a full refresh.
        if (_openingGrid is { Projection: { } staged, Source: not null } opening &&
            ReferenceEquals(opening.Sheet, _sheet) && ReferenceEquals(opening.Source, _rows) &&
            opening.PresentationCurrent?.Invoke() == true && ReferenceEquals(view.Filter, staged.Filter))
        {
            // Every exact canonical row has already joined this filtered source.
            // A second refresh would destroy the actual prefix selection/anchor.
            UpdateSelectionQty();
            return;
        }
        if (!CaptureActFilter().Active)
        {
            if (view.Filter is not null) view.Filter = null;
        }
        else view.Filter = BuildActRowFilter();
        if (isCurrent?.Invoke() == false) return;
        UpdateSelectionQty();
    }

    private Predicate<object> BuildActRowFilter()
    {
        var filter = CaptureActFilter();
        return BuildActRowFilter(_rows ?? new ObservableCollection<KsRowVm>(),
            _sheet?.Systems ?? Array.Empty<SqlServerActs.ActSheetSystem>(),
            GridSearchQuery.Words(filter.Search), filter.OnlyAct, filter.OnlyRest, filter.OnlyRestOutside);
    }

    internal static Predicate<object> BuildActRowFilter(IReadOnlyList<KsRowVm> rows,
        IReadOnlyList<SqlServerActs.ActSheetSystem> systems, string[] words, bool onlyAct, bool rest, bool restOutside,
        Action<int, KsRowVm>? onMatch = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (words.Length == 0 && !onlyAct && !rest && !restOutside) return o => o is KsRowVm;
        // A KS sheet is ordered for display, not necessarily in a parent's
        // preorder. Map its real section IDs to the shared search ordinals.
        var bySystem=systems.ToDictionary(s=>s.SystemId);
        var headers=new Dictionary<long,int>();
        for(var i=0;i<rows.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var row=rows[i];
            if(row.IsSection) headers.Add(row.SystemId,i);
        }
        var parents=new int[rows.Count];
        for(var i=0;i<rows.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var row=rows[i];
            var parent=row.IsSection ? bySystem.GetValueOrDefault(row.SystemId)?.ParentId ?? 0 : row.SystemId;
            parents[i]=parent>0 && headers.TryGetValue(parent,out var header) && header!=i ? header : -1;
        }
        var visible=GridSearchQuery.MatchHierarchy(rows, words, parents,
            r=>r.IsSection && bySystem.TryGetValue(r.SystemId,out var system) ? system.Label : r.Name,
            r=>r.IsSection ? !rest && !restOutside && (!onlyAct || r.InAct) :
                (!onlyAct || r.InAct) && (!rest || r.InAct || r.RestRaw > 0.000001m) &&
                (!restOutside || !r.InAct && r.RestRaw > 0.000001m), token);
        var matched = new HashSet<KsRowVm>();
        for (var i = 0; i < visible.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!visible[i]) continue;
            var row = rows[i];
            matched.Add(row);
            onMatch?.Invoke(i, row);
        }
        return o => o is KsRowVm r && matched.Contains(r);
    }

    private void AllPositions_Click(object sender, RoutedEventArgs e)
    {
        var building = _building;
        _building = true;
        try
        {
            OnlyActToggle.IsChecked = false;
            OnlyRestToggle.IsChecked = false;
            OnlyRestOutsideToggle.IsChecked = false;
        }
        finally { _building = building; }
        if (!building) ApplyActFilterChange();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_building || OnlyRestOutsideToggle is null) return;
        // The two existing toggles retain their independent behavior. The
        // outside-act view is a separate, mutually exclusive position mode.
        _building = true;
        try
        {
            if (ReferenceEquals(sender, OnlyRestOutsideToggle) && OnlyRestOutsideToggle.IsChecked == true)
            {
                OnlyActToggle.IsChecked = false;
                OnlyRestToggle.IsChecked = false;
            }
            else if ((ReferenceEquals(sender, OnlyActToggle) && OnlyActToggle.IsChecked == true) ||
                (ReferenceEquals(sender, OnlyRestToggle) && OnlyRestToggle.IsChecked == true))
                OnlyRestOutsideToggle.IsChecked = false;
        }
        finally { _building = false; }
        ApplyActFilterChange();
    }

    private void ApplyActFilterChange()
    {
        _actSearchPending = true;
        if (ActSearchActive() && !ActSearchBlocked()) FilterRows(ActSearchActive);
        else _actSearchDebounce?.Restart();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (SearchHint is not null)
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var query = SearchBox.Text;
        var previous = _lastActSearchText;
        _lastActSearchText = query;
        // Text alone didn't change the matches. Keep any already scheduled
        // filter change; its callback reads the current text and toggles.
        if (GridSearchQuery.EquivalentQueries(previous, query)) return;
        _actSearchPending = true;
        _actSearchDebounce?.Schedule(query);
    }

    private void ListToggle_Changed(object sender, RoutedEventArgs e) =>
        ListToggleChanged?.Invoke(this, ListToggle.IsChecked == true);

    private void ActHeaderBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) KsToolbarLayout.Arrange(ActIdentityPanel, ActActionsPanel, e.NewSize.Width, 620);
    }

    private void ActFilterBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) KsToolbarLayout.Arrange(ActPositionFilters, ActViewOptions, e.NewSize.Width, 830);
    }

    private void Tiles_Changed(object sender, RoutedEventArgs e)
    {
        _tilesVisible = TilesToggle.IsChecked == true;
        ApplyTilesVisibility();
    }

    private void ApplyTilesVisibility()
    {
        // IsChecked="True" в XAML поднимает Checked ещё до создания TotLine
        if (TilesPanel is null || TotLine is null) return;
        // One independent totals toggle; keep act identity and navigation visible.
        var showTiles = _tilesVisible;
        TilesPanel.Visibility = showTiles ? Visibility.Visible : Visibility.Collapsed;
        TotLine.Visibility = !showTiles && TotLine.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ActCaption_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) Props_Click(sender, new RoutedEventArgs());
    }

    // -------------------------------------------------------------- итоги акта

    private void TilesPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) LayoutActTiles(e.NewSize.Width);
    }

    private void LayoutActTiles(double width)
    {
        if (TilesPanel is null || width <= 0 || double.IsInfinity(width)) return;
        var visible = TilesPanel.Children.Cast<UIElement>().Count(card => card.Visibility == Visibility.Visible);
        // Prefer a single row as in Python. On a narrow window allow a second row
        // rather than clipping the money or extending the window horizontally.
        var columns = Math.Max(1, Math.Min(visible, (int)(width / 150)));
        if (TilesPanel.Columns != columns) TilesPanel.Columns = columns;
    }

    internal sealed record ActFooter(SqlServerActs.ActInfo Act, ContractTotals Totals,
        IReadOnlyList<SqlServerActs.ActInfo> Source, decimal OtherSmr, decimal OtherTransport, decimal OtherPnr,
        decimal SignedPercent, decimal Pending, decimal Left)
    {
        internal static ActFooter For(IReadOnlyList<SqlServerActs.ActInfo> acts, SqlServerActs.ActInfo current,
            ContractTotals totals, CancellationToken token = default)
        {
            decimal signed = 0m, pending = 0m, smr = 0m, transport = 0m, pnr = 0m;
            foreach (var act in acts)
            {
                token.ThrowIfCancellationRequested();
                if (act.Signed) signed += act.Total; else pending += act.Total;
                if (act.Id == current.Id) continue;
                smr += act.Smr;
                transport += act.Transport;
                pnr += act.Pnr;
            }
            var pct = totals.Total == 0m ? 0m : decimal.Round(signed / totals.Total * 100m, 0, MidpointRounding.ToEven);
            return new(current, totals, acts, smr, transport, pnr, pct, pending, totals.Total - signed - pending);
        }
    }

    private void FillTiles() => FillActFooter(null);

    private void FillActFooter(ActFooter? prepared)
    {
        var current = Current;
        var totals = _totals;
        if (current is null || totals is null) return;
        var footer = prepared is not null && ReferenceEquals(prepared.Source, _acts) && ReferenceEquals(prepared.Act, current) &&
            ReferenceEquals(prepared.Totals, totals) ? prepared : ActFooter.For(_acts, current, totals);
        MatValue.Text = Money.Format(current.Materials);
        SmrInput.Text = FormatChargeInput(current.Smr);
        var otherSmr = footer.OtherSmr;
        SmrHint.Text = (_isPosSmr ? "работа закрытых строк · " : "") +
                       $"по договору СМР {Money.Format(totals.Smr)}, останется {Money.Format(totals.Smr - otherSmr)}";
        var otherTr = footer.OtherTransport;
        TrTile.Visibility = totals.Transport != 0m || current.Transport != 0m
            ? Visibility.Visible : Visibility.Collapsed;
        TrInput.Text = FormatChargeInput(current.Transport);
        TrHint.Text = $"останется {Money.Format(totals.Transport - otherTr)}";
        var otherPnr = footer.OtherPnr;
        PnrTile.Visibility = totals.Pnr != 0m || current.Pnr != 0m
            ? Visibility.Visible : Visibility.Collapsed;
        LayoutActTiles(TilesPanel.ActualWidth);
        PnrInput.Text = FormatChargeInput(current.Pnr);
        PnrHint.Text = $"по договору {Money.Format(totals.Pnr)}, останется {Money.Format(totals.Pnr - otherPnr)}";
        if (_details is not null && SmrBySystemCheck.IsChecked != _details.SmrBySystem)
            SmrBySystemCheck.IsChecked = _details.SmrBySystem;
        TotalValue.Text = Money.Format(current.Total);
        var beforeDiscount = current.Materials + current.Smr + current.Transport + current.Pnr
            + (current.VatOnTop ? current.Vat + current.GrossAdjustmentCents / 100m : 0m);
        var adjustment = Money.Round2(beforeDiscount - current.Total);
        TotalValue.ToolTip = adjustment == 0m ? null :
            $"До скидки {Money.Format(beforeDiscount)} ₽; " +
            (adjustment > 0m ? "скидка " : "доплата ") + Money.Format(Math.Abs(adjustment)) + " ₽" +
            (current.ManualTotalCents >= 0 ? " · ручной итог" : "");
        TotalTaxLine.Text = _vatTop
            ? $"Без НДС {Money.Format(current.Ks3Net)} + НДС {FormatRate(_vatRate)}% {Money.Format(current.Vat)}"
            : $"В т.ч. НДС {FormatRate(_vatRate)}%: {Money.Format(current.Vat)}";

        // прогресс по договору (acts.contract_progress): «Сдано по КС» = только подписанные
        RenderActTotalsLine(footer);
    }

    private void RenderActTotalsLine(ActFooter footer, Func<bool>? stillOpening = null)
    {
        var current = footer.Act;
        var pct = footer.SignedPercent;
        var pending = footer.Pending;
        var left = footer.Left;
        TotLine.Inlines.Clear();
        if (stillOpening?.Invoke() == false) return;
        TotLine.Inlines.Add(
            $"Материалы в акте {Money.Format(current.Materials)}   ·   СМР {Money.Format(current.Smr)}   ·   ");
        if (stillOpening?.Invoke() == false) return;
        TotLine.Inlines.Add(new System.Windows.Documents.Run(
            $"ИТОГО по акту с НДС {Money.Format(current.Total)} ₽") { FontWeight = FontWeights.Bold });
        if (stillOpening?.Invoke() == false) return;
        TotLine.Inlines.Add($"   ·   подписано {pct:0}%" +
            (pending != 0m ? $", на сдаче {Money.Format(pending)}" : "") +
            $", остаток {Money.Format(left)}");
        if (stillOpening is null) ApplyTilesVisibility();
        else if (stillOpening()) TotLine.Visibility = Visibility.Visible;
    }

    private static string FormatRate(decimal rate) =>
        rate == decimal.Truncate(rate) ? rate.ToString("0") : rate.ToString("0.##", CultureInfo.CurrentCulture);

    // ------------------------------------------------------------ ввод объёма

    private void ActGrid_BeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is KsRowVm groupRow && ActSameGroupRowCollapsed(groupRow)) { e.Cancel = true; return; }
        if(_scopedReadNonce is not null)
        {
            e.Cancel = _scopedExtraQuantityPreparing || e.Row.Item is not KsRowVm scopedRow ||
                e.Column.Header?.ToString()!="В этом акте" || !CanOpenScopedQuantity(scopedRow);
            return;
        }
        if (_building || _loadingAct || _loadFailed || string.IsNullOrEmpty(_revision) ||
            (ActWritePending && !CanEditQueuedQuantity) || e.Row.Item is not KsRowVm row || e.Column.Header?.ToString() != "В этом акте"
            || _signed || _contractLocked || row.IsSection)
        {
            e.Cancel = true;
        }
    }

    private void ActGrid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if(e.EditingElement is ContentPresenter presenter) presenter.ApplyTemplate();
        if (GridEditInteraction.FindTextEditor(e.EditingElement) is not { } editor) return;
        PreserveActDraft(_ownedQuantityDraft);
        DetachQuantityEditor();
        _qtyEditor = editor;
        var row = (KsRowVm)e.Row.Item;
        var raw = OpenScopedQuantityLiteral(row) ?? row.NowRaw;
        editor.SetCurrentValue(TextBox.TextProperty,!raw.StartsWith('=') &&
            QuantityReferenceIndex().EditingReferences("="+raw).Count>0 ? "="+raw : raw);
        OpenOwnedQuantityDraft(editor,row,e);
        editor.TextChanged += QuantityEditor_TextChanged;
        editor.Unloaded += QuantityEditor_Unloaded;
        editor.ToolTip = "Начните с = и щёлкайте по ячейкам «В этом акте». Enter — сохранить, Esc — отменить.";
        editor.PreviewKeyDown -= QtyEditor_KeyDown;
        editor.PreviewKeyDown += QtyEditor_KeyDown;
        UpdateQuantityReferences();
        GridEditInteraction.FocusTextEditor(ActGrid,e);
    }

    private void QtyEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if(!ReferenceEquals(sender,_qtyEditor)) return;
        if (e.Key is Key.Down or Key.Up or Key.Enter or Key.Return)
        {
            _moveAfter = e.Key == Key.Up ? -1 : 1;
            e.Handled = true;
            ActGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }
    }

    private async void ActGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        using var inputTiming = GridEditInteraction.MeasureCellCommit(sender, e);
        if(GridEditInteraction.TryFinishAcceptedCellEdit(ActGrid,e))return;
        var endingBox=GridEditInteraction.FindTextEditor(e.EditingElement);
        var origin=_ownedQuantityOrigins.Original(e,endingBox);
        if(origin is {Committing:true}) { e.Cancel=true; return; }
        if(origin is not null && endingBox is not null && FinishAcceptedQuantityOrigin(origin,endingBox))return;
        if (e.EditAction == DataGridEditAction.Cancel)
        {
            if(endingBox is not null && ReferenceEquals(endingBox,_qtyEditor) &&
                ReferenceEquals(origin,_ownedQuantityDraft) && (origin is not null || !_ownedQuantityOrigins.Contains(endingBox)))
            {
                DetachQuantityEditor();
                _moveAfter=0;
            }
            else PreserveActDraft(origin);
            return;
        }
        if (_building)
        {
            if(IsOwnedQuantityOrigin(e)) { PreserveActDraft(origin); e.Cancel=true; }
            return;
        }
        if(_scopedReadNonce is not null || IsOwnedQuantityOrigin(e))
        {
            CommitScopedQuantity(e,origin);
            return;
        }
        if (ActWritePending && !CanEditQueuedQuantity) { e.Cancel = true; return; }
        if (e.Row.Item is not KsRowVm row || e.Column.Header?.ToString() != "В этом акте"
            || GridEditInteraction.FindTextEditor(e.EditingElement) is not { } editor) return;
        if (_signed || _contractLocked) return;
        var step = _moveAfter;
        _moveAfter = 0;
        GmcSmeta.Core.Domain.ActQuantityInput.Parsed input;
        try
        {
            input = ActQuantityInput.Parse(editor.Text, RefNumbers());
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, true);
            e.Cancel = true;
            return;
        }
        var queued = TryQueueQuantity(row, editor, input, step);
        if (queued != QueueQuantityResult.Fallback)
        {
            e.Cancel = queued == QueueQuantityResult.Rejected;
            return;
        }
        DetachQuantityEditor();
        await SaveQtyAsync(row.PositionId, input.Quantity, input.Formula, step,
            positionName: row.Name);
    }

    /// <summary>Сохранить объём (acts.set_qty) и обновить ОДНУ строку + итоги, не пересобирая грид.
    /// «Сверх КП» — подтверждение как в Python (_confirm_over).</summary>
    private async Task SaveQtyAsync(long positionId, decimal qty, string formula, int step,
        bool allowOver = false, string? positionName = null, ActCommandTarget? confirmedTarget = null)
    {
        var target = confirmedTarget ?? CaptureActCommand();
        if (target is null || !IsCurrentActCommand(target) || _signed || _contractLocked) return;
        var sheet = _sheet;
        bool SameTarget() => IsLoaded && _connectionString == target.ConnectionString &&
            _contractId == target.ContractId && _actId == target.ActId &&
            _revision == target.Revision && ReferenceEquals(sheet, _sheet) &&
            KsReadRevisionPolicy.IsSameGeneration(target.ReadGeneration, target.AttachmentGeneration,
                _actLoadGeneration, _exportAttachmentGeneration);
        var priorOrder = step == 0 ? Array.Empty<long>() : VisiblePositionOrder();
        var advance = false;
        _inSave = true;
        try
        {
            var saved = await RunActWriteAsync(() => SqlServerActs.SetQtyWithFormula(
                target.ConnectionString, target.ActId, positionId, qty, formula, target.Revision, allowOver,
                target.ContractId, documentBaseline: target.WriteBaseline));
            if (!SameTarget()) return;
            if (!saved.Saved)
            {
                if (!allowOver && (saved.Error ?? "").StartsWith("Сверх КП"))
                {
                    var remaining = RemainingOf(positionId);
                    if (Confirm("Больше, чем по смете",
                            $"{positionName ?? ""}\nПо смете осталось {Qty(Math.Max(0m, remaining))}. " +
                            $"Вписать {Qty(qty)}?"))
                    {
                        _inSave = false;
                        if (!SameTarget() || !IsCurrentActCommand(target) || _signed || _contractLocked)
                        {
                            SetStatus("Акт изменился. Повторите ввод объёма.", true);
                            return;
                        }
                        await SaveQtyAsync(positionId, qty, formula, step, allowOver: true,
                            positionName: positionName, confirmedTarget: target);
                        return;
                    }
                }
                SetStatus("Ошибка: " + saved.Error, true);
                _revision = "";
                return;
            }
            _revision = saved.Revision;
            RememberActWriteReceipt(saved);
            SetStatus(formula.Contains('@') ? "Формула объёма применена." : "Количество сохранено.");
            advance = await RefreshChangedRowsAsync(positionId) && step != 0;
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Ошибка: " + ex.Message, true);
        }
        finally
        {
            _inSave = false;
        }
        // BeginningEdit refuses concurrent writes. Advance only after the
        // readback and save guard have both finished.
        if (advance && IsLoaded && _contractId == target.ContractId && _actId == target.ActId &&
            _connectionString == target.ConnectionString &&
            KsReadRevisionPolicy.IsSameGeneration(target.ReadGeneration, target.AttachmentGeneration,
                _actLoadGeneration, _exportAttachmentGeneration))
            StepRow(positionId, step, priorOrder);
    }

    private decimal RemainingOf(long positionId)
    {
        var p = _sheet?.Positions.FirstOrDefault(x => x.PositionId == positionId);
        return p is null ? 0m : p.QtyByKp - p.ClosedByOthers;
    }

    /// <summary>Обновление одной строки (ks_view._refresh_rows): перечитать лист и поправить
    /// только изменившиеся ячейки, суммы разделов, плитки и список актов — без пересборки грида.</summary>
    private async Task<bool> RefreshChangedRowsAsync(long editedPositionId, SqlServerActs.ActSheetData? preview = null,
        Func<bool>? beginPublish = null)
    {
        var connectionString = _connectionString;
        var contractId = _contractId;
        var actId = _actId;
        var revision = _revision;
        var previousSheet = preview ?? _sheet;
        var receiptBaseline = ActBaselineAt(revision);
        ActLoadSnapshot loaded;
        IReadOnlyDictionary<long, SqlServerActs.ActSheetRow>? patch;
        try
        {
            (loaded, patch) = await Task.Run(() =>
            {
                var snapshot = ReadActSnapshot(connectionString, contractId, actId, null, "");
                var changes = snapshot.Sheet is null ? null :
                    KsActSheetProjection.QuantityPatch(previousSheet, snapshot.Sheet, editedPositionId);
                return (snapshot, changes);
            });
            if (loaded.ActId != actId ||
                (loaded.Revision != revision && receiptBaseline?.MatchesDocument(loaded.WriteBaseline) != true) ||
                loaded.Sheet is null || loaded.Details is null || loaded.Totals is null)
                throw new InvalidOperationException("Данные изменились после записи. Перечитайте КС-2.");
        }
        catch (Exception ex)
        {
            _revision = "";
            _actsRevision = "";
            SetStatus("Ошибка обновления строки: " + ex.Message, true);
            return false;
        }
        if (_actId != actId || _contractId != contractId || _connectionString != connectionString ||
            _revision != revision) return false;
        // A queue read can finish after a new local edit has started.
        // Leave that edit and its preview intact; the queue will read again.
        if (beginPublish is not null && !beginPublish()) return true;
        // A newer database revision is safe only when the committed document
        // snapshot still matches. Publish that coherent revision with the rows.
        _revision = loaded.Revision;
        _publishedActRevision = loaded.Revision;
        var sheet = loaded.Sheet!;
        _sheet = sheet;
        _acts = loaded.Acts;
        _actsRevision = loaded.Revision;
        _details = loaded.Details;
        _totals = loaded.Totals;
        _sharedExtraIds = loaded.SharedExtraIds;
        RememberReadContext(loaded);
        var sections = ProjectActSections(sheet);
        var existingSections = _rows?.Where(r => r.IsSection).ToArray();
        if (patch is null || _rows is null || existingSections is null ||
            !existingSections.Select(r => r.SystemId).SequenceEqual(sections.Select(r => r.SystemId)))
        {
            // A quantity change can add/remove an extra row or allocation header.
            // Never retain an obsolete row under a newly confirmed revision.
            PreserveQuantityViewport(BuildGrid);
        }
        else
        {
            var filterChanged = false;
            foreach (var vm in _rows)
            {
                if (vm.IsSection)
                    continue;
                if (!patch.TryGetValue(vm.PositionId, out var p))
                    continue;
                var displayed = ActQuantityFormulas.Display(p.LineFormula ?? "", RefNumbers());
                var left = p.OutOfKp ? 0m : p.QtyByKp - p.ClosedByOthers - p.LineQty;
                var inAct = p.LineId is not null;
                var amount = inAct ? LineAmount(p.LineQty, p.LinePrice) : 0m;
                var nowText = p.LineQty != 0m || displayed.Length > 0 ? Qty(p.LineQty) : "";
                filterChanged |= vm.InAct != inAct ||
                    (vm.RestRaw > 0.000001m) != (!p.OutOfKp && p.QtyByKp - p.ClosedByOthers > 0.000001m);
                vm.Before = p.ClosedByOthers == 0m ? "" : Qty(p.ClosedByOthers);
                vm.Now = nowText;
                vm.NowValue = p.LineQty;
                vm.NowRaw = displayed.Length > 0 ? displayed : KsQuantityDisplay.Editor(p.LineQty, nowText.Length != 0);
                vm.NowToolTip = displayed;
                vm.Left = p.OutOfKp ? "" : (Math.Abs(left) > 0.000000001m ? Qty(left) : "—");
                vm.LeftRaw = left;
                vm.RestRaw = p.OutOfKp ? 0m : p.QtyByKp - p.ClosedByOthers;
                vm.Issued = p.Issued == 0m ? "" : Qty(p.Issued);
                vm.Price = Money.Format(inAct ? p.LinePrice : p.Price);
                vm.Amount = inAct ? Money.Format(amount) : "";
                vm.AmountRaw = amount;
                RefreshActSameGroupQuantity(vm);
                vm.InAct = inAct;
                vm.Warn = p.TrackIssues && p.ClosedByOthers + p.LineQty - p.Issued > 0.000001m;
                vm.OverLeft = left < -0.000000001m;
            }
            for (var i = 0; i < sections.Count; i++)
            {
                var vm = existingSections[i];
                var section = sections[i];
                filterChanged |= vm.Name != section.Name || vm.InAct != section.InAct;
                vm.Name = section.Name;
                vm.InAct = section.InAct;
                vm.Amount = SectionAmountText(section);
            }
            // Preview already updates InAct and names, so comparing only
            // server values against the preview can miss a membership change.
            // Do not refresh the collection if the visible membership is unchanged.
            if (beginPublish is not null || filterChanged)
                RefreshQuantityFilterIfNeeded();
        }
        FillTiles();
        UpdateSelectionQty();
        ActsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool _actSelectionQtyQueued;

    private void UpdateSelectionQty()
    {
        _actSelectionQtyQueued = false;
        if (_rows is null || _building || ActGrid is null || SelectionQty is null) return;
        var selected = ActSelectedRows().Where(r => !r.IsSection).ToList();
        if (selected is null || selected.Count == 0)
        {
            SelectionQty.Text = "";
            SelectionQty.ToolTip = null;
            SelectionQty.Visibility = Visibility.Collapsed;
            return;
        }
        var text = KsSelectionQuantity.Describe(selected.Select(r => (r.Unit, r.NowValue)),
            CultureInfo.CurrentCulture);
        SelectionQty.Text = text;
        SelectionQty.ToolTip = string.IsNullOrWhiteSpace(text) ? null : text;
        SelectionQty.Visibility = Visibility.Visible;
    }

    private void ActGrid_SelectionChanged(object sender, SelectedCellsChangedEventArgs e)
    {
        if (!_building) PruneActSameGroupSelection();
        if (_actSelectionQtyQueued || _building) return;
        _actSelectionQtyQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (_actSelectionQtyQueued && IsLoaded) UpdateSelectionQty();
            else _actSelectionQtyQueued = false;
        }));
    }

    // Owned loads revoke the legacy write flag even when the exact S-01 adapter is admitted.
    private bool CanOpenExtraEdit(KsRowVm row) => !row.IsSection && !ActSameGroupRowCollapsed(row) && row.OutOfKp && row.InAct &&
        (_scopedReadNonce is null ? !_signed && !_contractLocked : ScopedExtraEditRowAvailable(row));

    private void ActGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _sheet is not { } sheet) return;
        var hit = ContextMenuTarget.MouseCellAt(ActGrid, e.GetPosition(ActGrid));
        if (hit.Column?.Header?.ToString() is not ("Наименование" or "Цена") || hit.Item is not KsRowVm row) return;
        var source = ActGrid.ItemsSource;
        bool RowCurrent() => ReferenceEquals(_sheet, sheet) &&
            ReferenceEquals(ActGrid.ItemsSource, source) &&
            ReferenceEquals(ActGrid.CurrentCell.Item, row) &&
            ReferenceEquals(ActGrid.CurrentCell.Column, hit.Column) &&
            GridSelectionScope.ContainsCell(ActGrid, hit) && CanOpenExtraEdit(row);
        if (!RowCurrent()) return;
        e.Handled = true;
        EditExtraDialog(row.PositionId, RowCurrent);
    }

    // -------------------------------------------------------------- контекстное меню

    private void ActGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_openingGrid is not null) { e.Handled = true; return; }
        if (_actSearchPending)
        {
            // Applying the query can move a different row under this click.
            e.Handled = true;
            _actSearchDebounce?.FlushPending();
            return;
        }
        var hit = ContextMenuTarget.SelectCellRow<KsRowVm>(ActGrid, e);
        if (_actId == 0 || _sheet is null || hit is null || _loadingAct || _loadFailed || ActSameGroupRowCollapsed(hit))
        {
            e.Handled = true;
            return;
        }
        var menu = new ContextMenu();
        var menuTarget = _scopedReadNonce is null ? CaptureActCommand() : CaptureScopedReadTarget();
        if (menuTarget is null || !IsVisible) { e.Handled = true; return; }
        var menuActId = _actId;
        var menuContractId = _contractId;
        var menuConnection = _connectionString;
        var menuSheet = _sheet;
        var menuRevision = _revision;
        var menuRows = ActSelectedRows().ToArray();
        bool CanRead() => IsVisible && IsCurrentReadCommand(menuTarget) && IsLoaded && !_loadingAct && !_loadFailed &&
            !_building && !ActWritePending && _actId == menuActId &&
            _contractId == menuContractId && _connectionString == menuConnection &&
            ReferenceEquals(_sheet, menuSheet) &&
            (menuTarget.ScopedNonce is not null || !string.IsNullOrWhiteSpace(menuRevision) && _revision == menuRevision) &&
            ActSelectedRows().SequenceEqual(menuRows);
        bool CanExecute() => menuTarget.ScopedNonce is null && CanRead() && !_signed && !_contractLocked;
        bool CanExtra() => CanRead() && CanOpenExtraEdit(hit);
        bool CanExtraDelete() => menuTarget.ScopedNonce is not null && CanRead() &&
            (!RequiresPayableDeletion && ScopedExtraRowAvailable(hit) ||
                menuRows is [var selected] && ReferenceEquals(selected,hit) && CanDeleteSavedEmptyExtra(hit));
        var rest = ContextMenuIcons.Create("Закрыть выделенное", "Check");
        bool CanFill(Func<List<KsBatchPosition>>? resolve = null) =>
            menuTarget.ScopedNonce is null ? CanExecute() && menuRows.Length > 0 :
            CanRead() && CanFillScopedSelection(menuRows, resolve);
        rest.Click += (_, _) => { if (CanFill()) FillRest_Click(sender, new RoutedEventArgs()); };
        var clear = ContextMenuIcons.Create("Убрать выделенное", "X", danger: true);
        bool CanClear(Func<List<KsBatchPosition>>? resolve = null) =>
            CanExecute() || menuTarget.ScopedNonce is not null &&
            CanRead() && CanClearScopedSelection(menuRows, resolve);
        clear.Click += (_, _) => { if (CanClear()) ClearSelected_Click(sender, new RoutedEventArgs()); };
        // One exact selection projection during this synchronous opening only.
        // Clicks above always recompute from the current guarded sheet.
        List<KsBatchPosition>? openingStates = null;
        List<KsBatchPosition> ResolveOpeningStates() => openingStates ??= SelectedPositionStates(menuRows);
        rest.IsEnabled = CanFill(ResolveOpeningStates);
        clear.IsEnabled = CanClear(ResolveOpeningStates) && menuRows.Length>0;
        openingStates = null; // no retained opening projection on the menu
        menu.Items.Add(rest);
        menu.Items.Add(clear);

        // Python ks_view._row_menu: ссылки хранят ID позиций, а не номер строки.
        var refs = RefNumbers();
        if (!hit.IsSection && refs.ContainsKey(hit.PositionId))
        {
            void AddCopy(string header, string value)
            {
                var item = new MenuItem { Header = header };
                item.Click += (_, _) =>
                {
                    if (!CanRead()) return;
                    try { Clipboard.SetText(value); }
                    catch (System.Runtime.InteropServices.ExternalException ex)
                    { SetStatus("Не удалось скопировать: " + ex.Message, true); }
                };
                menu.Items.Add(item);
            }
            AddCopy("Скопировать ссылку на объём", $"@{hit.PositionId}");
            var selectedRefs = ActSelectedRows()
                .Where(row => !row.IsSection && refs.ContainsKey(row.PositionId))
                .Select(row => row.PositionId).Distinct().ToArray();
            if (selectedRefs.Length > 1)
                AddCopy("Скопировать формулу суммы объёмов",
                    "=" + string.Join("+", selectedRefs.Select(id => $"@{id}")));
        }

        var showExtraDelete = menuTarget.ScopedNonce is not null;
        if ((CanExtra() || showExtraDelete) && !hit.IsSection && hit.OutOfKp && hit.InAct)
        {
            menu.Items.Add(new Separator());
            if(CanExtra())
            {
                var edit = new MenuItem { Header = "Изменить позицию вне сметы…" };
                edit.Click += (_, _) =>
                {
                    if (CanExtra() && _rows?.Contains(hit) == true)
                        EditExtraDialog(hit.PositionId, CanExtra);
                };
                menu.Items.Add(edit);
                AddExtraMoveCommands(menu, hit, menuActId, menuRevision, CanExtra);
            }
            if(showExtraDelete)
            {
                var remove=ContextMenuIcons.Create("Удалить доппозицию","X",danger:true);
                remove.IsEnabled=CanExtraDelete();
                if(!remove.IsEnabled)
                {
                    ToolTipService.SetShowOnDisabled(remove,true);
                    remove.ToolTip=_signed ? "Подписанный акт защищён от изменения." :
                        _details?.ContractLocked==true ? "Договор заблокирован." :
                        _scopedInputs?.ExtraDeletionEnabled!=true
                            ? "Не удалось подтвердить состав строк и сумм для удаления."
                            : "Завершите ввод или обновите КС-2.";
                }
                remove.Click+=async (_,_)=>await DeleteScopedExtraAsync(hit,menuTarget,CanExtraDelete);
                menu.Items.Add(remove);
            }
        }
        menu.PlacementTarget = ActGrid;
        menu.Placement = e.CursorLeft < 0 && e.CursorTop < 0
            ? System.Windows.Controls.Primitives.PlacementMode.Bottom
            : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    // -------------------------------------------------------------- заполнение акта

    private List<KsBatchPosition> SelectedPositionStates(IEnumerable<KsRowVm>? selection=null)
    {
        if (_sheet is null || _rows is null) return new List<KsBatchPosition>();
        static KsBatchSelectionRow Row(KsRowVm vm) => new(vm.IsSection, vm.SystemId, vm.PositionId);
        return KsBatchSelection.ResolveSheet(_sheet, _rows.Select(Row),
            (selection??ActSelectedRows())
                .Where(row=>!ActSameGroupRowCollapsed(row)).Select(Row));
    }

    private bool CanFillScopedSelection(IEnumerable<KsRowVm> rows, Func<List<KsBatchPosition>>? resolve = null)
    {
        if (!ScopedCanSubmit || ScopedChargeHasPendingInput()) return false;
        var edits = KsBatchQuantities.FillRemaining(resolve?.Invoke() ?? SelectedPositionStates(rows));
        return edits.Count > 0 && edits.All(edit => _scopedInputs!.Quantities.ContainsKey(edit.PositionId));
    }

    /// <summary>«Закрыть выделенное» (acts.fill mode=rest): вписать весь остаток выделенных строк.</summary>
    private async void FillRest_Click(object sender, RoutedEventArgs e)
    {
        if(_scopedReadNonce is not null)
        {
            if(CaptureReadCommand(sender,selectionRequired:true) is not { } scopedTarget) return;
            var scopedSelection=ActSelectedRows().ToArray();
            await SaveScopedBatchAsync(scopedTarget,KsBatchQuantities.FillRemaining(SelectedPositionStates(scopedSelection)),scopedSelection);
            return;
        }
        var current = Current;
        var target = CaptureMoreCommand(sender, selectionRequired: true);
        var sheet = _sheet;
        var selection = ActSelectedRows().ToArray();
        if (current is null || current.Signed || target is null || sheet is null || _contractLocked) return;
        if (selection.Length == 0)
        {
            SetStatus("Выделите строки или систему", true);
            return;
        }
        if (!GridEditInteraction.TryCommitEditor(ActGrid) || !IsCurrentActCommand(target) ||
            !ReferenceEquals(sheet, _sheet) ||
            !ActSelectedRows().SequenceEqual(selection))
        {
            SetStatus("Выбор или данные изменились. Повторите команду.", true);
            return;
        }
        var states = SelectedPositionStates();
        if (states.Count == 0)
        {
            SetStatus("Выделите строки или систему", true);
            return;
        }
        var edits = KsBatchQuantities.FillRemaining(states);
        if (edits.Count == 0)
        {
            var over = states.Count(s => !s.OutOfKp &&
                s.ClosedByOthers + s.LineQty > s.QtyByKp + 0.000001m);
            var linked = states.Count(s => s.Linked);
            var extras = states.Count(s => s.OutOfKp);
            ShowActBatchWarning("Закрыть выделенное не удалось: нет объёмов для автоматического заполнения." +
                (over > 0 ? $"\nПозиций с превышением сметы: {over}." : "") +
                (linked > 0 ? $"\nПозиций со связанными формулами: {linked}." : "") +
                (extras > 0 ? $"\nПозиций вне сметы: {extras}." : "") +
                "\nПроверьте остатки и при необходимости введите объём вручную.");
            return;
        }
        await SaveBatchAsync(edits, $"В акт вписано строк: {edits.Count}", target);
    }

    /// <summary>«Убрать выделенное» (acts.clear): удалить выделенные строки из акта.</summary>
    private async void ClearSelected_Click(object sender, RoutedEventArgs e)
    {
        if(_scopedReadNonce is not null)
        {
            if(CaptureReadCommand(sender,selectionRequired:true) is not { } scopedTarget) return;
            var scopedSelection=ActSelectedRows().ToArray();
            if(scopedSelection is [var empty] && _sheet is { } emptySheet && CanDeleteSavedEmptyExtra(empty))
            {
                bool SameEmptySelection()=>IsCurrentReadCommand(scopedTarget) && ReferenceEquals(_sheet,emptySheet) &&
                    CanDeleteSavedEmptyExtra(empty) && ActSelectedRows().SequenceEqual(scopedSelection);
                await DeleteScopedExtraAsync(empty,scopedTarget,SameEmptySelection);
                return;
            }
            var scopedStates=SelectedPositionStates(scopedSelection);
            var scopedEdits=KsBatchQuantities.Clear(scopedStates);
            var extraIds=scopedStates.Where(row=>row.OutOfKp && row.LineQty!=0m).Select(row=>row.PositionId).ToHashSet();
            if(!CanClearScopedSelection(scopedSelection)) return;
            if(!RequiresPayableDeletion && scopedEdits.Count==1 && extraIds.Contains(scopedEdits[0].PositionId) &&
                _rows?.FirstOrDefault(r=>!r.IsSection && r.PositionId==scopedEdits[0].PositionId)
                is { OutOfKp:true,InAct:true } extra && _sheet is { } scopedSheet)
            {
                bool SameSelection()=>IsCurrentReadCommand(scopedTarget) && ReferenceEquals(_sheet,scopedSheet) &&
                    ActSelectedRows().SequenceEqual(scopedSelection);
                try
                {
                    if(!ScopedExtraRowAvailable(extra) || !SameSelection() ||
                        !GridEditInteraction.TryCommitEditor(ActGrid) || !SameSelection() ||
                        !ScopedExtraRowAvailable(extra)) return;
                    var basis=await ReadScopedExtraAsync(scopedTarget,scopedSheet,extra.SystemId,extra.PositionId,
                        captureFormulaEffects:true);
                    if(!SameSelection() || !ScopedExtraRowAvailable(extra) ||
                        !Confirm("Удаление строк из КС-2","Убрать из КС-2 позицию «"+extra.Name+"»?") ||
                        !SameSelection() || !ScopedExtraRowAvailable(extra) ||
                        GridEditInteraction.HasPendingEdit(ActGrid)) return;
                    await SubmitScopedExtraAsync(SqlActExtraCommand.SetQuantity(scopedTarget.ScopedNonce!,basis,
                        extra.PositionId,0m,Guid.NewGuid(),_scopedSession),"Удаление доппозиции: "+extra.Name);
                }
                catch(Exception ex) { ShowActBatchWarning(ex.Message); }
                return;
            }
            if(extraIds.Count!=0)
            {
                if(_sheet is { } mixedSheet)
                    await ClearScopedMixedAsync(scopedTarget,mixedSheet,scopedSelection,scopedEdits);
                return;
            }
            await SaveScopedBatchAsync(scopedTarget,scopedEdits,scopedSelection);
            return;
        }
        var target = CaptureMoreCommand(sender, selectionRequired: true);
        var sheet = _sheet;
        var current = Current;
        var selection = ActSelectedRows().ToArray();
        if (target is null || sheet is null || current is null || current.Signed || _contractLocked) return;
        bool CurrentSelection() => IsCurrentActCommand(target) && ReferenceEquals(sheet, _sheet) &&
            Equals(Current, current) && !_signed && !_contractLocked &&
            ActSelectedRows().SequenceEqual(selection);
        if (!GridEditInteraction.TryCommitEditor(ActGrid) || !CurrentSelection())
        {
            SetStatus("Сначала завершите сохранение текущего акта.", true);
            return;
        }
        var states = SelectedPositionStates();
        var edits = KsBatchQuantities.Clear(states);
        if (edits.Count == 0)
        {
            SetStatus("В выделенных строках нет объёмов");
            return;
        }
        var extras = states.Count(s => s.OutOfKp && s.LineQty != 0m);
        // Ordinary quantity clearing remains the same quick operation. An extra
        // line can remove its orphan position entirely, so confirm that scope.
        if (extras > 0 && !Confirm("Удаление строк из КС-2",
                $"Убрать {edits.Count} строк из КС-2 № {current.Number} от {current.Date:dd.MM.yyyy}? " +
                $"В том числе вне сметы: {extras}. Позиции без других ссылок будут удалены; " +
                "остальные сохранятся для связанных документов."))
            return;
        if (!CurrentSelection())
        {
            SetStatus("Акт или выделение изменились. Повторите команду.", true);
            return;
        }
        await SaveBatchAsync(edits, $"Убрано строк: {edits.Count}", target);
    }

    /// <summary>«Сдать то, что выдано на объект» (acts.fill mode=issued).</summary>
    private async void FillIssued_Click(object sender, RoutedEventArgs e)
    {
        if(_scopedReadNonce is not null)
        {
            await FillScopedIssuedAsync(sender);
            return;
        }
        var target = CaptureMoreCommand(sender, selectionRequired: true);
        if (target is null || _signed || _contractLocked) return;
        var current = Current;
        if (current is null || current.Signed) return;
        var states = SelectedPositionStates();
        if (states.Count == 0)
        {
            SetStatus("Выделите строки или систему", true);
            return;
        }
        var issued = _sheet?.Positions.ToDictionary(p => p.PositionId, p => p.Issued)
                     ?? new Dictionary<long, decimal>();
        var edits = KsBatchQuantities.FillIssued(states, issued);
        if (edits.Count == 0)
        {
            SetStatus("Нечего добавлять: всё уже сдано или не выдано");
            return;
        }
        await SaveBatchAsync(edits, $"В акт вписано строк: {edits.Count}", target);
    }

    /// <summary>«Сдать весь остаток по договору (закрыть на 100 %)…» (acts.fill_all_rest).</summary>
    private async void FillAllRest_Click(object sender, RoutedEventArgs e)
    {
        if(_scopedReadNonce is not null)
        {
            if(CaptureReadCommand(sender) is null) return;
            await FillScopedAllRestAsync();
            return;
        }
        var target = CaptureMoreCommand(sender);
        if (target is null || !string.IsNullOrEmpty(_details?.SectionAmountsJson)) return;
        var sheet = _sheet;
        var current = Current;
        var totals = _totals;
        if (ActWritePending || _building || current is null || current.Signed || _contractLocked ||
            totals is null || _sheet is null || string.IsNullOrEmpty(_revision)) return;
        var revision = _revision;
        var actId = current.Id;
        var contractId = _contractId;
        var plan = KsClosePlan.AllRemaining(_sheet.Positions);
        var edits = plan.Edits;
        var restSum = plan.Amount;
        if (!Confirm("Сдать весь остаток",
                $"Вписать в КС-2 №{current.Number} несданный остаток по договору?\n\n" +
                $"Строк с остатком: {edits.Count}, примерно {Money.Format(restSum)} ₽ по ценам сметы " +
                "(+ СМР, транспорт и ПНР, если остались)." +
                (plan.HasLinked ? "\nСтроки со ссылками пересчитаются по своим формулам." : "")))
            return;
        if (!IsCurrentActCommand(target) || !ReferenceEquals(sheet, _sheet) || _signed || _contractLocked ||
            !string.IsNullOrEmpty(_details?.SectionAmountsJson) || _actId != actId ||
            _contractId != contractId || _revision != revision)
        {
            SetStatus("Данные или выбранная КС изменились. Повторите операцию.", true);
            return;
        }
        var (smr, tr, pnr) = KsClosePlan.RemainingCharges(totals.Smr, totals.Transport, totals.Pnr,
            _acts.Where(a => a.Id != current.Id).Select(a => (a.Smr, a.Transport, a.Pnr)), _isPosSmr);
        await SaveBatchAndChargesAsync(edits, smr, tr, pnr,
            $"Остатки вписаны в акт: строк {edits.Count}", target);
    }

    /// <summary>«Закрыть разделы…» — галочки по системам, весь остаток раздела в акт.</summary>
    private async void CloseSections_Click(object sender, RoutedEventArgs e)
    {
        if(_scopedReadNonce is not null)
        {
            if(CaptureReadCommand(sender) is not { } scopedTarget || !ScopedCanSubmit ||
                _sheet is not { } scopedSheet || Current is not { } scopedAct) return;
            var scopedPlan=KsClosePlan.Sections(scopedSheet.Systems,scopedSheet.Positions);
            var chosen=KsCloseSectionsDialog.Show(this,scopedAct.Number,scopedPlan.Options);
            if(chosen is null || !ScopedCanSubmit || !IsCurrentReadCommand(scopedTarget) ||
                !ReferenceEquals(_sheet,scopedSheet)) return;
            await SaveScopedBatchAsync(scopedTarget,scopedPlan.EditsFor(chosen));
            return;
        }
        var target = CaptureMoreCommand(sender);
        var current = Current;
        var sheet = _sheet;
        if (target is null || current is null || current.Signed || _contractLocked || sheet is null) return;
        var plan = KsClosePlan.Sections(sheet.Systems, sheet.Positions);
        var chosenTops = KsCloseSectionsDialog.Show(this, current.Number,
            plan.Options);
        if (chosenTops is null) return;
        if (chosenTops.Count == 0) return;
        if (!IsCurrentActCommand(target) || !ReferenceEquals(sheet, _sheet) || _signed || _contractLocked)
        {
            SetStatus("Данные или выбранная КС изменились. Повторите операцию.", true);
            return;
        }
        var edits = plan.EditsFor(chosenTops);
        if (edits.Count == 0)
        {
            SetStatus("Нечего добавлять: всё уже сдано или не выдано");
            return;
        }
        await SaveBatchAsync(edits, $"Закрыто разделов: {chosenTops.Count}, вписано строк: {edits.Count}", target);
    }

    private void ShowActBatchWarning(string reason)
    {
        SetStatus(reason.Replace("\n", " "), true);
        if (IsLoaded && IsVisible)
            MessageBox.Show(Window.GetWindow(this), reason, "КС-2 · заполнение объёмов",
                MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async Task ReportActBatchFailureAsync(ActCommandTarget target, string reason)
    {
        bool SameAct() => IsLoaded && _actId == target.ActId && _contractId == target.ContractId &&
            _connectionString == target.ConnectionString;
        if (!SameAct()) return;
        _revision = "";
        ShowActBatchWarning(reason);
        if (!SameAct()) return;
        await ReloadActAfterSave();
        if (SameAct()) SetStatus(reason.Replace("\n", " "), true);
    }

    /// <summary>Пакет объёмов одной транзакцией (acts.apply_quantities).</summary>
    private async Task SaveBatchAsync(List<(long PositionId, decimal Qty)> edits, string doneMessage,
        ActCommandTarget? confirmedTarget = null)
    {
        var target = confirmedTarget ?? CaptureActCommand();
        if (target is null || !IsCurrentActCommand(target) || edits.Count == 0 || _signed || _contractLocked) return;
        SetStatus($"Сохранение {edits.Count} строк…");
        try
        {
            var saved = await RunActWriteAsync(() => SqlServerActs.SetQuantitiesBatch(
                target.ConnectionString, target.ActId, edits, target.Revision, target.ContractId, target.WriteBaseline));
            if (!saved.Saved)
            {
                await ReportActBatchFailureAsync(target, "Объёмы не изменены.\n" +
                    (saved.Error ?? "Сервер отклонил операцию."));
                return;
            }
            _revision = saved.Revision;
            SetStatus(doneMessage);
            await ReloadActAfterSave();
        }
        catch (Exception ex)
        {
            await ReportActBatchFailureAsync(target, "Сохранение не подтверждено: " + ex.Message +
                "\nПроверьте данные после сверки перед повтором.");
        }
    }

    /// <summary>Пакет объёмов + суммы СМР/транспорта/ПНР одной операцией (fill_all_rest).</summary>
    private async Task SaveBatchAndChargesAsync(List<(long PositionId, decimal Qty)> edits,
        decimal? smr, decimal tr, decimal pnr, string doneMessage, ActCommandTarget target)
    {
        if (!IsCurrentActCommand(target) || _signed || _contractLocked) return;
        var revision = target.Revision;
        var actId = target.ActId;
        var contractId = target.ContractId;
        var connectionString = target.ConnectionString;
        var charges = new SqlServerActs.ActBatchCharges(smr, tr, pnr);
        SetStatus("Сохранение объёмов и сумм одной транзакцией…");
        try
        {
            var saved = await RunActWriteAsync(() => SqlServerActs.SetQuantitiesAndChargesBatch(
                connectionString, contractId, actId, edits, charges, revision, target.WriteBaseline));
            if (!saved.Saved)
            {
                await ReportActBatchFailureAsync(target, "Объёмы и суммы не изменены.\n" +
                    (saved.Error ?? "Сервер отклонил операцию."));
                return;
            }
            _revision = saved.Revision;
            SetStatus(doneMessage);
            await ReloadActAfterSave();
        }
        catch (Exception ex)
        {
            await ReportActBatchFailureAsync(target, "Сохранение не подтверждено: " + ex.Message +
                "\nПроверьте данные после сверки перед повтором.");
        }
    }

    /// <summary>После пакетных правок перечитать акт и пересобрать строки/плитки/список.</summary>
    private async Task ReloadActAfterSave()
    {
        // Structural or batch writes can change charges, extra ownership and
        // revisions. Publish a full coherent snapshot, not just lines.
        var actId = _actId;
        var contractId = _contractId;
        var connectionString = _connectionString;
        var generation = _actLoadGeneration + 1;
        var filterState = CaptureActFilter();
        static long Identity(KsRowVm row) => row.IsSection ? -row.SystemId : row.PositionId;
        var state = GridSelectionScope.CaptureState<KsRowVm>(ActGrid, Identity);
        var selectedCells = state.Cells.Where(cell => cell.Id != 0).ToArray();
        await ReloadAsync(actId, reuseList: false);
        var source = _rows;
        var sheet = _sheet;
        bool CurrentView() => IsLoaded && ActGrid.IsVisible && generation == _actLoadGeneration &&
            _actId == actId && _publishedActId == actId && _contractId == contractId &&
            _connectionString == connectionString && !_loadFailed && !string.IsNullOrEmpty(_revision) &&
            _publishedActRevision == _revision && source is not null && ReferenceEquals(_rows, source) &&
            ReferenceEquals(ActGrid.ItemsSource, source) && ReferenceEquals(_sheet, sheet) &&
            CaptureActFilter() == filterState &&
            !GridEditInteraction.HasPendingEdit(ActGrid) && GridEditInteraction.EditingCellContent(ActGrid) is null;
        if (selectedCells.Length == 0 || !CurrentView()) return;
        var restored = GridSelectionScope.RestoreKeyedCellsAndCurrent(ActGrid,
            ActGrid.Items.OfType<KsRowVm>().Where(row => !ActSameGroupRowCollapsed(row)), selectedCells, Identity,
            state.CurrentId is { } id && id != 0 && state.Column is { } column ? (id, column) : null,
            isCurrent: CurrentView);
        if (restored is not null && CurrentView()) ActGrid.ScrollIntoView(restored);
    }

    // -------------------------------------------------------------- подписан / удаление / новый

    private async void DeleteAct_Click(object sender, RoutedEventArgs e)
    {
        if(_scopedReadNonce is not null)
        {
            await DeleteScopedActAsync(sender);
            return;
        }
        var target = CaptureMoreCommand(sender);
        if (target is null) return;
        if (ActWritePending || !GridEditInteraction.TryCommitEditor(ActGrid) || !IsCurrentActCommand(target))
        { SetStatus("Сначала завершите сохранение текущего акта.", true); return; }
        var sheet = _sheet;
        var current = Current;
        if (target is null || current is null || sheet is null) return;
        if (current.Signed || _contractLocked)
        {
            MessageBox.Show(Window.GetWindow(this), "Акт подписан или договор заблокирован. Удаление недоступно.",
                "Удаление", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SqlServerKsContractScope.Scope? deletionScope = null;
        if (target.WriteBaseline?.IsAgreementDocument == true)
        {
            try
            {
                deletionScope = await Task.Run(() => ReadOverviewForAct(target));
                if (!IsCurrentActCommand(target) || !ReferenceEquals(sheet, _sheet) ||
                    !Equals(Current, current) || _contractLocked || current.Signed) return;
            }
            catch (Exception ex)
            {
                if (IsCurrentActCommand(target)) SetStatus("Не удалось проверить состав КС: " + ex.Message, true);
                return;
            }
        }
        if (!StyledMessageBox.ConfirmDelete(Window.GetWindow(this), "Удаление КС-2",
                $"Удалить КС-2 № {current.Number} от {current.Date:dd.MM.yyyy}?\n\n" +
                "Объёмы вернутся в остаток. Позиции вне сметы без других ссылок будут удалены.\n\n" +
                "Если акт входит в черновую КС-3, он будет исключён из её состава. Остальные акты сохранятся.\n\n" +
                "Восстановление акта не предусмотрено."))
            return;
        try
        {
            RequireCurrentActCommand(target);
            if (!ReferenceEquals(sheet, _sheet) || !Equals(Current, current) || _contractLocked || current.Signed)
                throw new InvalidOperationException("Снимок акта изменился. Повторите команду.");
            var saved = await RunActWriteAsync(() => SqlServerActs.Delete(
                target.ConnectionString, target.ActId, target.Revision, target.ContractId, removeFromDraftGroup: true,
                documentBaseline: target.WriteBaseline, originalScope: deletionScope));
            if (_actId != target.ActId || _contractId != target.ContractId ||
                _connectionString != target.ConnectionString || !IsLoaded) return;
            if (!saved.Saved)
            {
                var reason = saved.Error ?? "Сервер отклонил удаление.";
                _revision = "";
                await ReloadAsync(target.ActId, reuseList: false, requiredReadback: true);
                SetStatus("Ошибка удаления: " + reason, true);
                if (IsLoaded && IsVisible)
                    MessageBox.Show(Window.GetWindow(this), reason, "Не удалось удалить КС-2",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _revision = saved.Revision;
            _actId = 0;
            SetStatus("Акт удалён");
            Reload();
        }
        catch (Exception ex)
        {
            if (_actId == target.ActId && _contractId == target.ContractId &&
                _connectionString == target.ConnectionString)
            {
                _revision = "";
                var reason = "Удаление не подтверждено: " + ex.Message + ". Проверьте список актов перед повтором.";
                if (IsLoaded) await ReloadAsync(null, reuseList: false, requiredReadback: true);
                SetStatus(reason, true);
                if (IsLoaded && IsVisible)
                    MessageBox.Show(Window.GetWindow(this), reason, "Удаление КС-2",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private async void Signed_Changed(object sender, RoutedEventArgs e)
    {
        if (_building) return;
        var signed = SignedCheck.IsChecked == true;
        if (signed == _signed) return;
        if(_scopedReadNonce is not null)
        {
            await ChangeScopedSignatureAsync(signed);
            return;
        }
        if (ActWritePending)
        {
            RevertSignedCheck();
            SetStatus("Дождитесь завершения сохранения объёмов КС-2.", true);
            return;
        }
        var target = CaptureActCommand();
        var sheet = _sheet;
        if (target is null || sheet is null || _contractLocked) { RevertSignedCheck(); return; }
        var actId = target.ActId;
        bool SameAct() => _actId == actId && _contractId == target.ContractId &&
            _connectionString == target.ConnectionString;
        bool CurrentSigningTarget() => SameAct() && IsLoaded && !_loadingAct && !_loadFailed &&
            !_building && !_contractLocked && !_inSave && ReferenceEquals(sheet, _sheet) &&
            _revision == target.Revision && KsReadRevisionPolicy.IsSameGeneration(
                target.ReadGeneration, target.AttachmentGeneration, _actLoadGeneration, _exportAttachmentGeneration);
        _signingAct = true;
        SignedCheck.IsEnabled = false;
        try
        {
            // A failed/invalid edit must not be bypassed by signing the last
            // successfully saved server value.
            if (!GridEditInteraction.TryCommitEditor(ActGrid))
            {
                SetStatus("Не удалось завершить ввод в ячейке. Исправьте значение перед подписанием.", true);
                return;
            }
            if (_inSave)
            {
                SetStatus("Дождитесь завершения записи объёмов КС-2.", true);
                return;
            }
            var expectedRevision = target.Revision;
            if (!CurrentSigningTarget()) return;
            if (signed)
            {
                // Audit fresh SQL data, not stale/optimistic WPF text.
                var audit = await ReadPreSignAuditAsync(actId, target.ContractId, expectedRevision, target.WriteBaseline);
                if (!CurrentSigningTarget()) return;
                if (!string.Equals(audit.Revision, expectedRevision, StringComparison.Ordinal))
                {
                    _revision = "";
                    SetStatus("КС-2 изменилась на сервере. Обновите акт перед подписанием.", true);
                    return;
                }
                if (!Confirm("Проверка перед подписанием КС-2",
                        audit.Report.Format() +
                        "\n\nОтметить этот акт как подписанный и заблокировать его редактирование?"))
                    return;
            }
            else if (!Confirm("Акт подписан", "Снять отметку «Подписан» и разрешить изменения?"))
                return;

            if (!CurrentSigningTarget()) return;
            var saved = await RunActWriteAsync(() => SqlServerActs.ToggleSigned(
                target.ConnectionString, actId, signed, expectedRevision, target.ContractId, target.WriteBaseline));
            if (!SameAct() || !IsLoaded) return;
            if (!saved.Saved)
            {
                _revision = "";
                SetStatus("Не удалось изменить статус КС-2: " + saved.Error, true);
                return;
            }
            _revision = saved.Revision;
            SetStatus(signed ? "Акт отмечен как подписанный" : "Акт снова можно менять");
        }
        catch (Exception ex)
        {
            if (SameAct())
            {
                _revision = "";
                SetStatus("Не удалось завершить проверку/подпись КС-2: " + ex.Message, true);
            }
        }
        finally
        {
            _signingAct = false;
            SignedCheck.IsEnabled = !_contractLocked;
            if (SameAct() && IsLoaded)
            {
                // An in-flight cell save owns its own reload; never race it.
                if (_inSave) RevertSignedCheck();
                else Reload();
            }
        }
    }

    private void Act_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_building || ActCombo.SelectedItem is not ActItem item) return;
        SelectAct(item.Info.Id);
    }

    // -------------------------------------------------------------- СМР / транспорт / ПНР

    private void SmrInput_Commit(object sender, RoutedEventArgs e) => QueueCharge(ActChargeKind.Smr);
    private void TrInput_Commit(object sender, RoutedEventArgs e) => QueueCharge(ActChargeKind.Transport);
    private void PnrInput_Commit(object sender, RoutedEventArgs e) => QueueCharge(ActChargeKind.Pnr);

    private enum ActChargeKind { Smr, Transport, Pnr }

    private async void SmrBySystem_Changed(object sender, RoutedEventArgs e)
    {
        if (_building || _details is not { } details) return;
        var value = SmrBySystemCheck.IsChecked == true;
        if (value == details.SmrBySystem) return;
        if (_scopedReadNonce is not null)
        {
            var scopedTarget = CaptureScopedReadTarget();
            var basis = _scopedInputs?.Adjustment;
            if (scopedTarget?.ScopedNonce is not { } nonce || basis is null || !CanToggleScopedSmrBySystem ||
                !ScopedAdjustmentCanSubmit || !IsCurrentReadCommand(scopedTarget) ||
                !ReferenceEquals(basis, _scopedInputs?.Adjustment))
            {
                SmrBySystemCheck.IsChecked = details.SmrBySystem;
                SetStatus("СМР по системам не сохранено. Завершите ввод или обновите КС-2.", true);
                return;
            }
            try
            {
                var command = SqlActAdjustmentCommand.BySystem(nonce, basis, value, Guid.NewGuid(), _scopedSession);
                await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent, command),
                    "СМР по системам: " + (value ? "включено" : "выключено"));
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(_details, details) && scopedTarget.ActId == _actId &&
                    scopedTarget.AttachmentGeneration == _exportAttachmentGeneration)
                {
                    SmrBySystemCheck.IsChecked = details.SmrBySystem;
                    SetStatus(ex.Message, true);
                }
            }
            return;
        }

        var target = CaptureActCommand();
        var current = Current;
        if (target is null || current is null || current.Signed || _contractLocked ||
            !string.IsNullOrEmpty(details.SectionAmountsJson)) return;
        try
        {
            var edit = new SqlServerActs.ActDraftEdit(_details.Number, _details.Date, _details.PeriodFrom,
                _details.PeriodTo, _details.Smr, _details.Transport, _details.Pnr, value,
                _details.DsNo, _details.DsDate, _details.DsExtra);
            if (!IsCurrentActCommand(target) || _signed || _contractLocked) return;
            var saved = await RunActWriteAsync(() => SqlServerActs.SaveDraft(
                target.ConnectionString, target.ActId, edit, target.Revision, target.ContractId, target.WriteBaseline));
            if (_connectionString != target.ConnectionString || _contractId != target.ContractId || _actId != target.ActId) return;
            if (!saved.Saved)
            {
                SetStatus("Ошибка: " + saved.Error, true);
                _revision = "";
                Reload();
                return;
            }
            _revision = saved.Revision;
            SetStatus("СМР по системам: " + (value ? "включено" : "выключено"));
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Исход сохранения неизвестен: " + ex.Message, true);
        }
        Reload();
    }

    private void TileInput_KeyDown(object sender, KeyEventArgs e) =>
        GridEditInteraction.AdvanceTextFieldOnEnter(sender, e);

    // -------------------------------------------------------------- позиции вне сметы


    private sealed record ComboPair(long Id, string Label)
    {
        public override string ToString() => Label;
    }

    private bool _openingExtraEdit;

    /// <summary>«Изменить позицию вне сметы…» (acts.update_extra_line): общие с другими
    /// актами строки клонируются, подписанные документы не меняются.</summary>
    private async void EditExtraDialog(long positionId, Func<bool>? menuCurrent = null)
    {
        if (_openingExtraEdit) return;
        _openingExtraEdit = true;
        try { await EditExtraDialogCoreAsync(positionId, menuCurrent); }
        finally { _openingExtraEdit = false; }
    }

    private async Task EditExtraDialogCoreAsync(long positionId, Func<bool>? menuCurrent)
    {
        var target = _scopedReadNonce is null ? CaptureActCommand() : CaptureScopedReadTarget();
        if (target is null || Current is not { Signed:false } || _sheet is not { } displayed ||
            _rows is not { } rows || Window.GetWindow(this) is not { IsLoaded:true } owner ||
            rows.FirstOrDefault(candidate => !candidate.IsSection && candidate.PositionId == positionId) is not { } row) return;
        var line = displayed.Positions.FirstOrDefault(p => p.PositionId == positionId);
        if (line is null || !line.OutOfKp || line.SystemId != row.SystemId) return;
        bool CurrentExtra() => IsVisible && owner.IsLoaded && ReferenceEquals(Window.GetWindow(this), owner) &&
            IsCurrentReadCommand(target) && ReferenceEquals(displayed, _sheet) &&
            ReferenceEquals(ActGrid.ItemsSource, rows) && rows.Contains(row) &&
            CanOpenExtraEdit(row) && menuCurrent?.Invoke() != false;
        if (!CurrentExtra()) return;

        SqlActExtraCommand.Original? scopedBasis=null;
        if(target.ScopedNonce is not null)
        {
            try { scopedBasis=await ReadScopedExtraAsync(target,displayed,line.SystemId,protectedEditTarget:positionId); }
            catch(Exception ex) { if (CurrentExtra()) SetStatus("Доппозиция: "+ex.Message,true); return; }
            if (!CurrentExtra()) return;
        }
        var dialog = new Window
        {
            Title = "Изменить позицию вне сметы",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
        };
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutPreviewInset") };
        panel.Children.Add(new TextBlock
        {
            Text = "Наименование, единица и цена строки этого акта. Строка, общая с другими актами, " +
                   "получит свою копию — подписанные акты не изменятся.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
        });
        var nameBox = new TextBox { Text = line.Name, Margin = LayoutSpacing.Get("LayoutFormLabelFieldGap") };
        var unitBox = new TextBox { Text = line.Unit, MaxWidth = 120, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = LayoutSpacing.Get("LayoutFormLabelFieldGap") };
        var priceBox = new TextBox { Text = line.LinePrice.ToString("0.######", CultureInfo.CurrentCulture),
            Margin = LayoutSpacing.Get("LayoutFormLabelFieldGap") };
        var displayedPriceText=priceBox.Text;
        panel.Children.Add(new TextBlock { Text = "Наименование", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(nameBox);
        panel.Children.Add(new TextBlock { Text = "Единица", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(unitBox);
        panel.Children.Add(new TextBlock { Text = "Цена за единицу, ₽", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(priceBox);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = LayoutSpacing.Get("LayoutDialogLargeFooterGap"),
        };
        var ok = new Button
        {
            Content = "Сохранить",
            Style = (Style)FindResource("PythonToolbarPrimary"),
            Padding = LayoutSpacing.Get("LayoutActActionPadding"),
        };
        var cancel = new Button { Content = "Отмена", Style = (Style)FindResource("PythonToolbarButton"),
            Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap") };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        (string Name, string Unit, decimal Price, bool PreservePrice)? edit = null;
        cancel.IsCancel = true;
        ModalFormKeyboard.Configure(dialog, nameBox, cancel, nameBox, unitBox, priceBox, ok, cancel);
        ok.Click += (_, _) =>
        {
            try
            {
                if (nameBox.Text.Trim().Length == 0)
                    throw new InvalidOperationException("Впишите наименование позиции");
                if (unitBox.Text.Trim().Length == 0 || unitBox.Text.Trim().Length > 32)
                    throw new InvalidOperationException("Единица измерения должна содержать от 1 до 32 символов");
                var price = NumberText.Parse(priceBox.Text)
                    ?? throw new InvalidOperationException("Введите неотрицательную цену");
                if (price < 0m || price > 1000000000000m)
                    throw new InvalidOperationException("Цена вне допустимого диапазона");
                if (!CurrentExtra())
                    throw new InvalidOperationException("Выбор или состояние акта изменились. Откройте команду снова.");
                edit = (nameBox.Text.Trim(), unitBox.Text.Trim(), price,
                    string.Equals(priceBox.Text,displayedPriceText,StringComparison.Ordinal));
                dialog.DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(dialog, ex.Message, "Позиция вне сметы", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        if (dialog.ShowDialog() != true || edit is not { } values) return;
        if (!CurrentExtra() || !GridEditInteraction.TryCommitEditor(ActGrid) || !CurrentExtra())
        {
            SetStatus("Выбор или данные изменились. Откройте команду заново.", true);
            return;
        }
        if(target.ScopedNonce is not null)
        {
            try
            {
                if(scopedBasis is null) return;
                await SubmitScopedExtraAsync(SqlActExtraCommand.Edit(target.ScopedNonce,scopedBasis,positionId,
                    values.Name,values.Unit,values.Price,Guid.NewGuid(),_scopedSession,
                    preservePrice:values.PreservePrice),values.Name);
            }
            catch(Exception ex) { SetStatus("Доппозиция: "+ex.Message,true); }
            return;
        }
        bool SameAct() => _actId == target.ActId && _contractId == target.ContractId &&
            _connectionString == target.ConnectionString;
        _revision = "";
        SetStatus("Сохранение позиции вне сметы…");
        long savedId;
        try
        {
            savedId = await RunActWriteAsync(() => SqlServerActs.UpdateExtraLine(
                target.ConnectionString, target.ActId, positionId,
                values.Name, values.Unit, values.Price, target.Revision, target.ContractId, target.WriteBaseline));
        }
        catch (Exception ex)
        {
            if (!SameAct()) return;
            SetStatus("Результат сохранения не подтверждён: " + ex.Message +
                ". Проверьте перечитанные данные перед повтором.", true);
            await ReloadAsync(target.ActId, reuseList: false);
            return;
        }
        if (!SameAct()) return;
        await ReloadAsync(target.ActId, reuseList: false);
        if (!SameAct() || _loadFailed || string.IsNullOrWhiteSpace(_revision)) return;
        if (_rows?.FirstOrDefault(candidate => !candidate.IsSection && candidate.PositionId == savedId && candidate.InAct) is { } restored)
        {
            GridSelectionScope.SelectRows(ActGrid, new[] { restored });
            ActGrid.ScrollIntoView(restored);
            SetStatus("Позиция вне сметы изменена");
        }
        else SetStatus("Запись подтверждена SQL, но строка не найдена в текущем представлении.", true);
    }

    // -------------------------------------------------------------- свойства акта

    /// <summary>«Свойства акта…»: номер, даты, период; ДС — у договора (ds_per_act).</summary>
    private bool _openingActProperties;

    private async void Props_Click(object sender, RoutedEventArgs e)
    {
        if (_openingActProperties) return;
        // The owned binding intentionally disables legacy writes via
        // _contractLocked. Its own exact properties capability is the gate.
        if(_scopedReadNonce is not null)
        {
            await OpenScopedPropertiesAsync();
            return;
        }
        if (_actId == 0 || _signed || _contractLocked)
        {
            if (_signed) SetStatus("Акт подписан — сначала снимите отметку «Подписан»", true);
            return;
        }
        var target = CaptureActCommand();
        var details = _details;
        if (target is null || details is null) return;
        _openingActProperties = true;
        try
        {
            SqlServerKsContractScope.Scope? scope = null;
            if (_isContract)
            {
                SetStatus("Загрузка списка КС-3…");
                scope = await Task.Run(() => ReadOverviewForAct(target));
                if (!IsCurrentActCommand(target) || !IsVisible)
                {
                    SetStatus("Акт или данные изменились. Обновите КС и откройте свойства заново.", true);
                    return;
                }
            }
            var result = KsActPropertiesDialog.Show(this, details, _isContract && _dsPerAct, scope);
            if (result is { } accepted)
                await SavePropsAsync(target, accepted.Edit, accepted.Message, scope);
        }
        catch (Exception ex)
        {
            if (IsCurrentActCommand(target)) SetStatus("Не удалось открыть свойства акта: " + ex.Message, true);
        }
        finally { _openingActProperties = false; }
    }

    private async Task OpenScopedPropertiesAsync(Func<bool>? workspaceCurrent = null)
    {
        if (_openingActProperties || workspaceCurrent?.Invoke() == false) return;
        var target=CaptureScopedReadTarget();
        var native=_scopedInputs?.Properties;
        var details=_details;
        if(!ScopedPropertiesCanSubmit || target is null || native is null || details is null) return;
        _openingActProperties=true;
        try
        {
            SetStatus("Загрузка списка КС-3…");
            var basis=await SqlActPropertiesCommand.CaptureOwnedSchema32Async(target.ConnectionString,
                target.ScopedNonce!,target.ContractId,target.ActId,target.ScopedCursor,displayedNative:native);
            bool StillCurrent()=>workspaceCurrent?.Invoke() != false && ScopedPropertiesCanSubmit && IsCurrentReadCommand(target) &&
                ReferenceEquals(native,_scopedInputs?.Properties) && ReferenceEquals(details,_details);
            if(!StillCurrent() || basis.Native!=native)
            {
                if (workspaceCurrent?.Invoke() != false) SetStatus("Свойства КС изменились. Обновите акт.",true);
                return;
            }
            var accepted=KsActPropertiesDialog.Show(this,details,_isContract && _dsPerAct,basis.Scope);
            if(accepted is not { } result || !StillCurrent()) return;
            var command=await Task.Run(()=>SqlActPropertiesCommand.CreateOwnedSchema32(
                target.ScopedNonce!,basis,result.Edit,Guid.NewGuid(),_scopedSession));
            if(!StillCurrent()) return;
            await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),
                "Свойства КС-2 № "+result.Edit.Number+
                (result.Message.Length>0 ? " · "+result.Message : ""));
        }
        catch(Exception ex) { if (workspaceCurrent?.Invoke() != false) SetStatus("Свойства КС-2: "+ex.Message,true); }
        finally { _openingActProperties=false; }
    }

    private async Task SavePropsAsync(ActCommandTarget target, SqlServerActs.ActDraftEdit edit, string message,
        SqlServerKsContractScope.Scope? originalGroupScope)
    {
        if (!IsCurrentActCommand(target) || _signed || _contractLocked)
        {
            ReportFailure("Акт или данные изменились. Откройте свойства заново.");
            return;
        }
        bool SameAct() => _connectionString == target.ConnectionString && _contractId == target.ContractId &&
            _actId == target.ActId && IsLoaded;
        void ReportFailure(string text)
        {
            SetStatus(text, true);
            if (IsLoaded && IsVisible)
                MessageBox.Show(Window.GetWindow(this), text, "Свойства КС-2", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        SetStatus("Сохранение свойств акта…");
        try
        {
            var saved = await RunActWriteAsync(() => SqlServerActs.SaveDraft(
                target.ConnectionString, target.ActId, edit, originalGroupScope?.Revision ?? target.Revision,
                target.ContractId, target.WriteBaseline, originalGroupScope));
            if (!SameAct()) return;
            if (!saved.Saved)
            {
                _revision = "";
                await ReloadAsync(target.ActId, reuseList: false);
                if (SameAct()) ReportFailure("Не сохранено: " + saved.Error);
                return;
            }
            _revision = saved.Revision;
            await ReloadAsync(target.ActId, reuseList: false);
            if (!SameAct()) return;
            if (_loadFailed || _details is not { } actual || actual.Id != target.ActId ||
                actual.Date.Date != edit.Date.Date || actual.PeriodFrom.Date != edit.PeriodFrom.Date ||
                actual.PeriodTo.Date != edit.PeriodTo.Date || actual.Number != edit.Number)
            {
                ReportFailure("Запись подтверждена SQL, но новые реквизиты не удалось сверить. Обновите КС.");
                return;
            }
            SetStatus(message.Length > 0 ? message : "Свойства акта сохранены");
        }
        catch (Exception ex)
        {
            if (!SameAct()) return;
            _revision = "";
            ReportFailure("Исход сохранения неизвестен: " + ex.Message + " Обновите КС перед новой правкой.");
        }
    }

    // -------------------------------------------------------------- меню «Ещё»

    private void InitializeActMenuIcons()
    {
        ContextMenuIcons.Set(ExportActMenuItem, "Download");
        ContextMenuIcons.Set(FillRestButton, "Check");
        ContextMenuIcons.Set(CloseSectionsMenuItem, "Layers");
        ContextMenuIcons.Set(ClearButton, "X", danger: true);
        ContextMenuIcons.Set(PreSignMenuItem, "Alert");
        ContextMenuIcons.Set(VorMenuItem, "Download");
        ContextMenuIcons.Set(ExportAllMenuItem, "Download");
        ContextMenuIcons.Set(ExtraMenuItem, "Plus");
        ContextMenuIcons.Set(DeleteActMenuItem, "Trash", danger: true);
        ContextMenuIcons.Set(ActDiscountMenuItem, "Edit");
        ContextMenuIcons.Set(SectionAmountsMenuItem, "Layers");
        ContextMenuIcons.Set(IssuedMenuItem, "Upload");
        ContextMenuIcons.Set(RestAllMenuItem, "Check");
    }

    // Re-evaluate on every popup opening, including keyboard and right-click.
    private void ActMoreMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (_actSearchPending && sender is ContextMenu menuWithPendingSearch &&
            ReferenceEquals(menuWithPendingSearch, CloseVolumesButton.ContextMenu))
        {
            menuWithPendingSearch.IsOpen = false;
            _actSearchDebounce?.FlushPending();
            return;
        }
        var current = Current;
        var target = CaptureActCommand();
        var ready = IsVisible && target is not null && current is not null && _sheet is not null;
        var snapshot = ready && target is not null && _sheet is not null
            ? new ActMoreSnapshot(target, _sheet, ActSelectedRows().ToArray()) : null;
        if (sender is ContextMenu menu)
            foreach (var item in menu.Items.OfType<MenuItem>()) item.Tag = snapshot;
        var hasSelection = snapshot is { Selection.Length: > 0 };
        var unsigned = ready && current is { Signed: false };
        var editable = unsigned && !_contractLocked;
        var manualSections = !string.IsNullOrEmpty(_details?.SectionAmountsJson);
        var scopedExport=CaptureScopedReadTarget();
        var exportReady=ready || IsVisible && scopedExport is not null && _sheet is not null;
        if(scopedExport is not null && _sheet is not null)
        {
            var scopedSnapshot=new ActMoreSnapshot(scopedExport,_sheet,
                ActSelectedRows().ToArray());
            DeleteActMenuItem.Tag=PreSignMenuItem.Tag=ExportActMenuItem.Tag=VorMenuItem.Tag=ExportAllMenuItem.Tag=scopedSnapshot;
            FillRestButton.Tag=ClearButton.Tag=CloseSectionsMenuItem.Tag=RestAllMenuItem.Tag=scopedSnapshot;
            IssuedMenuItem.Tag=scopedSnapshot;
            ActDiscountMenuItem.Tag=SectionAmountsMenuItem.Tag=ExtraMenuItem.Tag=scopedSnapshot;
        }
        PreSignMenuItem.IsEnabled = exportReady && !_exportInProgress;
        ExportActMenuItem.IsEnabled = exportReady && !_exportInProgress;
        VorMenuItem.IsEnabled = ExportAllMenuItem.IsEnabled = exportReady && !_exportInProgress;
        DeleteActMenuItem.IsEnabled = editable || ScopedDeleteCanSubmit && scopedExport is not null;
        ToolTipService.SetShowOnDisabled(DeleteActMenuItem, true);
        DeleteActMenuItem.ToolTip = DeleteActMenuItem.IsEnabled ? null :
            _scopedReadNonce is not null ? ScopedDeleteUnavailableReason() :
            "КС-2 подписана, заблокирована или ещё не загружена.";
        ExtraMenuItem.IsEnabled = editable || ScopedExtraCanSubmit && scopedExport is not null;
        IssuedMenuItem.IsEnabled = editable || scopedExport is not null && CanFillScopedIssued() &&
            ReferenceEquals(sender,CloseVolumesButton.ContextMenu) &&
            SelectedPositionStates().Any(s=>!s.OutOfKp && !s.Linked);
        var scopedBatch = ScopedCanSubmit && _scopedInputs?.Quantities.Count>0 && !ScopedChargeHasPendingInput();
        CloseSectionsMenuItem.IsEnabled = editable || scopedBatch;
        FillRestButton.IsEnabled = editable && hasSelection ||
            scopedExport is not null && CanFillScopedSelection(ActSelectedRows());
        ClearButton.IsEnabled=_scopedReadNonce is null ? FillRestButton.IsEnabled :
            CanClearScopedSelection(ActSelectedRows().ToArray());
        RestAllMenuItem.IsEnabled = editable && !manualSections && _totals is not null ||
            scopedBatch && _scopedInputs?.FullRest is not null;
        var adjustmentAvailable = ActDiscountMenuItem.Visibility == Visibility.Visible &&
            _details?.SupportsAdjustment == true;
        ActDiscountMenuItem.IsEnabled = SectionAmountsMenuItem.IsEnabled =
            editable && adjustmentAvailable && _totals is not null ||
            ScopedAdjustmentCanSubmit && scopedExport is not null;
    }

    private void HeaderMore_Click(object sender, RoutedEventArgs e) => OpenMenu(sender);

    private static void OpenMenu(object sender)
    {
        if (sender is Button button && button.ContextMenu is not null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }
    }
}
