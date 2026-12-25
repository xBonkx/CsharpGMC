using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading;
using System.IO;
using System.Diagnostics;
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
    private readonly Func<CancellationToken,Task<SqlServerKsPrintData.Package>>? _scopedRead;
    private readonly string? _scopedNonce;
    private readonly Func<SqlWriteFeedCursor>? _scopedReadFloor;
    private readonly long? _scopedExpectedAgreementId;
    private readonly bool _historyInspection;
    private long _visibilityGeneration;
    private bool _initialReadStarted;
    internal bool IsScopedReadOnly => _scopedRead is not null;
    internal Func<bool>? EmbeddedSourceCurrent { private get; set; }
    internal bool IsEmbeddedInstalled { get; set; }

    internal bool IsEmbeddedSourceCurrent(SqlWriteFeedCursor? parentFloor)
    {
        if (_closed) return false;
        if (_scopedReadFloor is null) return parentFloor is null && EmbeddedSourceCurrent?.Invoke() == true;
        if (parentFloor is null) return false;
        try { return _scopedReadFloor().IsCompletedContinuationOf(parentFloor); }
        catch (SqlWriteDependencyException) { return false; }
    }

    internal Func<SqlServerActs.ActInfo, IReadOnlyList<SqlServerKsPrintData.Line>, SqlWriteFeedCursor, bool>? OpenOwnedReadOnlyAct { get; set; }
    internal Func<SqlServerKsPrintData.Package, KsPreviousGroup, bool>? OpenOwnedPreviousGroup { get; set; }
    private string DraftPrefix => _selectedActIds is null ? "" : "Черновик · ";
    private SqlServerKsPrintData.Package? _package;
    private bool _exportInProgress;
    private bool _closed;
    private readonly CancellationTokenSource _lifetime = new();
    internal event EventHandler<SqlServerActs.ActInfo>? ActRequested;
    internal event EventHandler<Button>? GroupActionsRequested;
    internal event Action? OwnedGroupActionsChanged;
    internal Func<SqlServerKsPrintData.Package, Button?, bool>? TryOwnedGroupActions { private get; set; }
    internal void RefreshOwnedGroupActions() => UpdateCardCommands();
    internal bool CanLeaveForOwnedGroupMutation => IsScopedReadOnly && IsEmbeddedInstalled && IsSavedGroup &&
        !_historyInspection && !_closed && !_exportInProgress && IsLoaded && IsVisible;
    internal bool CanUseOwnedGroupActions => CanLeaveForOwnedGroupMutation &&
        _package is { } package && TryOwnedGroupActions?.Invoke(package, null) == true;
    internal string? ExpectedRevision => _expectedRevision;
    private SqlServerActs.ActInfo? _vorMenuAct;
    private long _actSelectionGeneration;
    private long _vorMenuSelectionGeneration;
    internal string? InitialExport { get; set; }
    internal string GroupKey => _groupKey;
    internal bool IsSavedGroup => _selectedActIds is null;
    internal long SourceDocumentId => _contractId;
    internal long? MemberActId => _memberActId;

    public KsGroupReportWindow(string connectionString, long contractId, string groupKey, string? expectedRevision = null,
        IReadOnlyList<long>? selectedActIds = null, long? memberActId = null)
        : this(connectionString,contractId,groupKey,expectedRevision,selectedActIds,memberActId,null) { }

    internal static KsGroupReportWindow CreateOwnedSchema32(string cs,string nonce,SqlWriteFeedCursor cursor,
        long contractId,string key,IReadOnlyList<long>? selectedActIds=null,SqlServerActs.ActInfo? member=null,
        Func<SqlWriteFeedCursor?>? liveCursor=null, long? expectedAgreementId=null,
        IReadOnlyList<SqlServerActs.ActInfo>? requiredHistory=null)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        ArgumentNullException.ThrowIfNull(cursor);
        if(cursor.IsPartial || contractId<=0 || string.IsNullOrWhiteSpace(key) ||
            member is not null && (selectedActIds is not null || member.ContractId!=contractId ||
                !string.Equals(KsWorkspaceProjection.GroupKey(member),key,StringComparison.Ordinal)))
            throw new ArgumentException("Exact scoped group target required.");
        var selected=selectedActIds?.ToArray();
        var history=requiredHistory?.ToArray();
        SqlWriteFeedCursor ReadFloor()
        {
            var live = liveCursor is null ? cursor : liveCursor();
            if (live is null)
                throw new SqlWriteDependencyException("Исходный список КС изменился. Откройте отчёт заново.");
            return SqlFeedSnapshot.RequireRecoveryBasis(cursor,live)!;
        }
        return new(cs,contractId,key,null,selected,member?.Id,async token=>
        {
            var floor = ReadFloor();
            var package = member is not null
                ? await SqlServerKsPrintData.ReadOwnedActAsync(cs,nonce,floor,contractId,member.Id,
                    member.Number,member.Date,single:false,token:token,forceGroup:true,expectedGroup:key)
                : await SqlServerKsPrintData.ReadOwnedGroupAsync(cs,nonce,floor,contractId,key,selected,token);
            if (expectedAgreementId is long agreement && package.Scope.LegalAgreementId != agreement)
                throw new SqlWriteDependencyException("Изменилась юридическая принадлежность КС-2. Откройте договор заново.");
            // ActInfo equality includes the signed flag of each exact member.
            if (history is not null && !package.Report.Acts.SequenceEqual(history))
                throw new SqlWriteDependencyException("Изменился состав предыдущей КС-3. Обновите список актов.");
            return package;
        },nonce,ReadFloor,expectedAgreementId,historyInspection:history is not null);
    }

    private KsGroupReportWindow(string connectionString,long contractId,string groupKey,string? expectedRevision,
        IReadOnlyList<long>? selectedActIds,long? memberActId,
        Func<CancellationToken,Task<SqlServerKsPrintData.Package>>? scopedRead,string? scopedNonce=null,
        Func<SqlWriteFeedCursor>? scopedReadFloor=null, long? scopedExpectedAgreementId=null, bool historyInspection=false)
    {
        _historyInspection=historyInspection;
        _scopedExpectedAgreementId=scopedExpectedAgreementId;
        _scopedRead=scopedRead;
        _scopedNonce=scopedNonce;
        _scopedReadFloor=scopedReadFloor;
        _connectionString=connectionString;
        _contractId=contractId;
        _groupKey=groupKey;
        _expectedRevision=expectedRevision;
        _selectedActIds = selectedActIds?.ToArray();
        _memberActId = memberActId;
        InitializeComponent();
        ContextMenuIcons.Set(ExcelButton, "Download");
        ContextMenuIcons.Set(PdfButton, "Download");
        ContextMenuIcons.Set(VorButton, "Download");
        TitleText.Text="КС-3 № " + groupKey;
        if (IsScopedReadOnly) SetInitialProjectionVisibility(Visibility.Hidden);
        Loaded += OnLoaded;
        IsVisibleChanged += (_, _) =>
        {
            ++_visibilityGeneration;
            if (IsScopedReadOnly && IsVisible) StartInitialRead();
            UpdateReportRequisitesCommand();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => StartInitialRead();

    private void StartInitialRead()
    {
        if (_closed || _initialReadStarted || !IsLoaded || IsScopedReadOnly && !IsVisible) return;
        _initialReadStarted = true;
        Loaded -= OnLoaded;
        _ = ReadInitialReportAsync();
    }

    private async Task ReadInitialReportAsync((SqlServerKsPrintData.Package Original, SqlWriteFeedCursor Floor)? afterSignerEdit = null)
    {
        var token = _lifetime.Token;
        var visit = _visibilityGeneration;
        bool CurrentView() => !_closed && IsLoaded && !token.IsCancellationRequested &&
            (!IsScopedReadOnly || IsVisible && visit == _visibilityGeneration);
        bool committed = false, staged = false;
        Exception? error = null;
        try
        {
            StatusText.Text="Чтение актов, строк КС и реквизитов из SQL Server…";
            if (!CurrentView()) return;
            var package=_scopedRead is not null ? await _scopedRead(token) :
                await Task.Run(() => _memberActId is long id
                ? SqlServerKsPrintData.ReadForAct(_connectionString, _contractId, id,
                    _expectedRevision ?? "", token, forceGroup: true)
                : _selectedActIds is null ? SqlServerKsPrintData.Read(
                _connectionString,_contractId,_groupKey, token, _expectedRevision)
                : SqlServerKsPrintData.ReadSelected(_connectionString, _contractId, _groupKey,
                    _selectedActIds, _expectedRevision, token), token);
            if (!CurrentView()) return;
            if (IsScopedReadOnly && (package.ReadCursor is not { IsPartial:false } || package.ReadKinds is null))
                throw new SqlWriteDependencyException("Нет полного снимка отчёта КС-3.");
            if (afterSignerEdit is { } edit &&
                !KsExportRequisitesAudit.CanRefreshOwnedSingleActAfterSignerEdit(edit.Original, package, edit.Floor))
                throw new SqlWriteDependencyException("Изменился исходный акт, договор или снимок. Откройте КС-3 заново.");
            bool CanContinue()
            {
                if (!CurrentView()) return false;
                if (IsScopedReadOnly && !package.ReadCursor!.IsCompletedContinuationOf(_scopedReadFloor!.Invoke()))
                    throw new SqlWriteDependencyException("Снимок КС-3 устарел. Откройте отчёт заново.");
                return CurrentView();
            }
            if (!CanContinue()) return;
            staged = true;
            var r=package.Report;
            TitleText.Text=DraftPrefix + "КС-3 № " + r.Key;
            SubtitleText.Text="Договор № " + r.AgreementNumber +
                " · " + r.Date.ToString("dd.MM.yyyy") + " · период " +
                r.PeriodFrom?.ToString("dd.MM.yyyy") + " — " +
                r.PeriodTo?.ToString("dd.MM.yyyy");
            CountText.Text=$"Состав КС-3 · {r.Acts.Count} КС-2";
            if (IsScopedReadOnly && !CanContinue()) return;
            PeriodText.Text=Money.Format(r.PeriodNet);
            YearAmountLabel.Text=r.GrossCumulative ? "С начала года с НДС (начальный остаток)" : "С начала года без НДС";
            StartAmountLabel.Text=r.GrossCumulative ? "С начала работ с НДС (начальный остаток)" : "С начала работ без НДС";
            YearText.Text=Money.Format(r.YearNet);
            StartText.Text=Money.Format(r.SinceStartNet);
            GrossText.Text=Money.Format(r.PeriodGross);
            VatText.Text=Money.Format(r.PeriodVat);
            NetTotalText.Text=Money.Format(r.PeriodNet);
            if (IsScopedReadOnly && !CanContinue()) return;
            var deductions = KsCustomerForms.EffectiveDeductions(package);
            ShowDeduction(AdvanceLabelCell, AdvanceValueCell, AdvanceText, deductions.Advance, deductions.Advance != 0m);
            ShowDeduction(WarrantyLabelCell, WarrantyValueCell, WarrantyText, deductions.Warranty, deductions.Warranty != 0m);
            ShowDeduction(PayableLabelCell, PayableValueCell, PayableText,
                deductions.Payable(r.PeriodGross), !deductions.IsEmpty);
            WorkTitleText.Text=string.IsNullOrWhiteSpace(package.Requisites.WorkTitle)
                ? "Выполненные работы" : package.Requisites.WorkTitle;
            if (IsScopedReadOnly && !CanContinue()) return;
            // The read package and owner floor have already been checked. Reveal
            // only these actual report rows; the package/commands remain unavailable
            // until both real collections complete and the same floor is rechecked.
            ActGrid.ItemsSource = null;
            if (!CanContinue()) return;
            PreviousGrid.ItemsSource = null;
            if (!CanContinue()) return;
            HistoryExpander.Header = $"Предыдущие КС-3 ({r.Previous.Count})";
            if (!SetInitialProjectionVisibility(Visibility.Visible, CanContinue)) return;
            ReportRowsPanel.UpdateLayout();
            if (!CanContinue()) return;
            var actsPaint = OpeningGridRows.BindReadOnly(ActGrid, r.Acts, CanContinue, ReportRowsPanel.ActualHeight);
            var previousPaint = OpeningGridRows.BindReadOnly(PreviousGrid, r.Previous, CanContinue, ReportRowsPanel.ActualHeight);
            await Task.WhenAll(actsPaint, previousPaint);
            var actsSource = await actsPaint;
            var previousSource = await previousPaint;
            if (actsSource is null || previousSource is null || !CanContinue()) return;
            if (r.Acts.Count == 1) ActGrid.SelectedItem = r.Acts[0];
            var status=$"Группа из {r.Acts.Count} КС-2, " +
                $"{package.Scope.Documents.Count} документ(ов) договора. " +
                $"Прочитано {package.Lines.Count} строк." +
                (_selectedActIds is null ? "" : " Предварительный состав: не сохранён в базе.");
            if (package.Scope.InitialCosts is { } initial)
            {
                var applied = initial.ForDate(r.Date);
                status += $" · Начальная корректировка без НДС: с начала работ +{Money.Format(applied.StartNet)} ₽; с начала года +{Money.Format(applied.YearNet)} ₽.";
            }
            bool CanPublish() => CanContinue() && ReferenceEquals(ActGrid.ItemsSource, actsSource) &&
                ReferenceEquals(PreviousGrid.ItemsSource, previousSource);
            if (IsScopedReadOnly && (!CanPublish() || !SetInitialProjectionVisibility(Visibility.Visible, CanPublish))) return;
            StatusText.Text = status;
            if (IsScopedReadOnly)
            {
                // The exact staged rows can configure buttons, but handlers cannot
                // use the package until all synchronous UI callbacks have returned.
                GroupActionsButton.IsEnabled = TryOwnedGroupActions?.Invoke(package, null) == true;
                if (!CanPublish()) return;
                if (!SetExportButtons(true, CanPublish, package) || !CanPublish()) return;
            }
            else if (!CanPublish()) return;
            _package=package;
            committed = true;
            if (!IsScopedReadOnly) SetExportButtons(true);
            UpdateCardCommands();
            if (InitialExport == "excel") Excel_Click(this, new RoutedEventArgs());
            else if (InitialExport == "pdf") Pdf_Click(this, new RoutedEventArgs());
            InitialExport = null;
        }
        catch(Exception ex)
        {
            if (IsScopedReadOnly && !committed) error = ex;
            else if (!_closed) StatusText.Text="Не удалось прочитать КС-3: "+ex.Message;
        }
        finally
        {
            // One initial publication per report instance. A rejected visit may
            // discard its staging but cannot clear any accepted package.
            if (IsScopedReadOnly && !committed && !_closed && _package is null)
            {
                InitialExport = null;
                bool OwnsStaging() => !_closed && _package is null;
                if (staged && SetInitialProjectionVisibility(Visibility.Hidden, OwnsStaging))
                {
                    ActGrid.ItemsSource = null;
                    if (OwnsStaging()) PreviousGrid.ItemsSource = null;
                    if (OwnsStaging()) GroupActionsButton.IsEnabled = false;
                    if (OwnsStaging()) SetExportButtons(false, OwnsStaging);
                    if (OwnsStaging()) TitleText.Text = "КС-3 № " + _groupKey;
                }
                if (OwnsStaging()) StatusText.Text = error is not null && CurrentView()
                    ? "Не удалось прочитать КС-3: " + error.Message
                    : "Просмотр КС-3 отменён. Откройте отчёт заново.";
            }
        }
    }

    private bool SetInitialProjectionVisibility(Visibility visibility, Func<bool>? canContinue = null)
    {
        if (canContinue?.Invoke() == false) return false;
        SubtitleText.Visibility = visibility;
        if (canContinue?.Invoke() == false) return false;
        AmountsPanel.Visibility = visibility;
        if (canContinue?.Invoke() == false) return false;
        ReportRowsPanel.Visibility = visibility;
        return canContinue?.Invoke() != false;
    }

    private static void ShowDeduction(Border label, Border value, TextBlock text, decimal amount, bool visible)
    {
        label.Visibility = value.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        text.Text = visible ? Money.Format(amount) : "";
    }

    private async void Excel_Click(object sender, RoutedEventArgs e)
    {
        if (_package is not { } p) return;
        await ExportFileAsync(DraftPrefix + "КС-2 и КС-3 №" + p.Report.Key, false,
            stream => SaveWorkbook(stream, () => KsCustomerForms.Create(p)), p);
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
        }, p);
    }

    private async void Vor_Click(object sender, RoutedEventArgs e)
    {
        if (_package is not { } p) return;
        var act = _vorMenuAct;
        if (act is null || !ReferenceEquals(act, ActGrid.SelectedItem) ||
            IsScopedReadOnly && _vorMenuSelectionGeneration != _actSelectionGeneration ||
            !p.Report.Acts.Any(a => a.Id == act.Id && a.ContractId == act.ContractId)) return;
        await ExportFileAsync("ВОР КС-2 №" + act.Number, false,
            stream => SaveWorkbook(stream, () => KsVorForms.Create(p, act.Id)), selectedAct: act);
    }

    private static void SaveWorkbook(Stream stream, Func<XLWorkbook> create)
    {
        using var workbook = create();
        if (workbook.Worksheets.Count == 0)
            throw new InvalidOperationException("В книге нет листов.");
        workbook.SaveAs(stream);
    }

    private bool SetExportButtons(bool enabled, Func<bool>? canContinue = null, SqlServerKsPrintData.Package? staged = null)
    {
        if (canContinue?.Invoke() == false) return false;
        PdfButton.IsEnabled = enabled;
        if (canContinue?.Invoke() == false) return false;
        ExcelButton.IsEnabled = enabled;
        if (canContinue?.Invoke() == false) return false;
        ExportButton.IsEnabled = enabled;
        if (canContinue?.Invoke() == false) return false;
        var vor = enabled && SelectedReportAct(staged) is not null;
        VorButton.IsEnabled = vor;
        return canContinue?.Invoke() != false && (staged is null ||
            PdfButton.IsEnabled == enabled && ExcelButton.IsEnabled == enabled && ExportButton.IsEnabled == enabled &&
            VorButton.IsEnabled == vor);
    }

    private SqlServerActs.ActInfo? SelectedReportAct(SqlServerKsPrintData.Package? staged = null) =>
        (_package ?? staged) is { } p && ActGrid.SelectedItem is SqlServerActs.ActInfo selected
            ? p.Report.Acts.SingleOrDefault(a => a.Id == selected.Id && a.ContractId == selected.ContractId) : null;

    private bool CanViewReportRequisites(SqlServerKsPrintData.Package package, Window? owner)
    {
        if (!IsScopedReadOnly || !IsSavedGroup || !IsEmbeddedInstalled || _closed || _exportInProgress ||
            !IsLoaded || !IsVisible || owner is not { IsLoaded: true, IsVisible: true } ||
            !ReferenceEquals(Window.GetWindow(this), owner) || !ReferenceEquals(_package, package) ||
            !string.Equals(package.Report.Key, _groupKey, StringComparison.Ordinal) ||
            package.Scope.SelectedDocumentId != _contractId || package.Scope.LegalAgreementId is not > 0 ||
            !package.Scope.Documents.Any(d => d.Id == _contractId && d.ObjectId > 0 &&
                d.ObjectId == package.Requisites.ObjectId) ||
            package.ReadCursor is not { IsPartial: false } cursor || package.ReadKinds is null)
            return false;
        try
        {
            return _scopedReadFloor?.Invoke() is { IsPartial: false } floor && cursor.IsCompletedContinuationOf(floor);
        }
        catch (SqlWriteDependencyException) { return false; }
    }

    internal bool CanViewPublishedReportRequisites =>
        _package is { } package && CanViewReportRequisites(package, Window.GetWindow(this));

    private void UpdateReportRequisitesCommand()
    {
        if (ViewReportRequisitesButton is not { } button) return;
        var available = IsScopedReadOnly && IsSavedGroup && !_closed && _package is not null;
        button.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        button.IsEnabled = available && CanViewPublishedReportRequisites;
    }

    private void ViewReportRequisites_Click(object sender, RoutedEventArgs e) => CaptureReportRequisites()?.Invoke();

    internal Action? CaptureReportRequisites()
    {
        var owner = Window.GetWindow(this);
        if (_package is not { } package || !CanViewReportRequisites(package, owner)) return null;
        var visit = _visibilityGeneration;
        return () =>
        {
            if (visit != _visibilityGeneration || !CanViewReportRequisites(package, owner)) return;
            var dialog = KsRequisitesWindow.FromReportSnapshot(package.Requisites);
            if (visit != _visibilityGeneration || !CanViewReportRequisites(package, owner))
            {
                dialog.Close();
                return;
            }
            dialog.Owner = owner;
            dialog.ShowDialog();
        };
    }

    private void UpdateCardCommands()
    {
        UpdateReportRequisitesCommand();
        if (GroupActionsButton is null) return;
        GroupActionsButton.IsEnabled = !_closed && !_exportInProgress && IsSavedGroup && _package is not null &&
            (IsScopedReadOnly ? CanUseOwnedGroupActions : !string.IsNullOrWhiteSpace(_expectedRevision));
        if (IsScopedReadOnly) OwnedGroupActionsChanged?.Invoke();
    }

    private void ActGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _actSelectionGeneration++;
        UpdateCardCommands();
    }

    private void ExportMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _exportInProgress || _package is null || ExportButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = ExportButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ExportMenu_Opened(object sender, RoutedEventArgs e)
    {
        _vorMenuAct = SelectedReportAct();
        _vorMenuSelectionGeneration = _actSelectionGeneration;
        SetExportButtons(!_closed && !_exportInProgress && _package is not null);
    }

    private void ActGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        // A header, scrollbar or empty space does not own an act.
        var cell = ItemsControl.ContainerFromElement(ActGrid, source) as DataGridRow;
        if (cell?.Item is SqlServerActs.ActInfo clicked) OpenReportMember(clicked, e);
    }

    private void ActGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsScopedReadOnly || !IsEmbeddedInstalled || !IsLoaded || !IsVisible ||
            e.Key != Key.Enter || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None ||
            e.OriginalSource is not DependencyObject source || GridEditInteraction.IsEditorInput(source) ||
            ItemsControl.ContainerFromElement(ActGrid, source) is not DataGridRow { Item: SqlServerActs.ActInfo focused } ||
            !ActGrid.CurrentCell.IsValid || !ReferenceEquals(ActGrid.CurrentCell.Item, focused))
            return;
        OpenReportMember(focused, e);
    }

    private void OpenReportMember(SqlServerActs.ActInfo clicked, RoutedEventArgs e)
    {
        if (_closed || _exportInProgress || !IsSavedGroup || _package is not { } package ||
            SelectedReportAct() is not { } act ||
            act.Id != clicked.Id || act.ContractId != clicked.ContractId ||
            !package.Report.Acts.Any(a => a.Id == clicked.Id && a.ContractId == clicked.ContractId))
            return;

        e.Handled = true;
        if (IsScopedReadOnly)
        {
            if ((package.ReadCursor is not { IsPartial:false } printCursor ||
                OpenOwnedReadOnlyAct?.Invoke(act, package.LinesFor(act.Id), printCursor) != true) && !_closed)
                StatusText.Text = "Не удалось открыть выбранную КС-2. Откройте КС-3 заново из актуального списка.";
            return; // no legacy navigation or mutations from an owned report
        }
        ActRequested?.Invoke(this, act);
    }

    private void GroupActions_Click(object sender, RoutedEventArgs e)
    {
        if (IsScopedReadOnly && _package is { } package)
        {
            if (TryOwnedGroupActions?.Invoke(package, GroupActionsButton) != true && !_closed)
                StatusText.Text = "Состав КС-3 изменился. Откройте её заново из дерева.";
            return;
        }
        if (!IsScopedReadOnly && !_closed && !_exportInProgress && IsSavedGroup && _package is not null)
            GroupActionsRequested?.Invoke(this, GroupActionsButton);
    }

    private void PreviousGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_closed || _exportInProgress || !IsSavedGroup || !IsEmbeddedInstalled || !IsLoaded || !IsVisible ||
            _package is not { } package || OpenOwnedPreviousGroup is not { } open ||
            e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(PreviousGrid, source) is not DataGridRow { Item: KsPreviousGroup previous } ||
            !package.Report.Previous.Any(row => ReferenceEquals(row, previous))) return;
        e.Handled = true;
        if (!open(package, previous) && !_closed)
            StatusText.Text = "Не удалось открыть предыдущую КС-3. Обновите список.";
    }

    private void History_Changed(object sender, RoutedEventArgs e)
    {
        if (HistoryRow is null || HistoryExpander?.Parent is not Grid grid) return;
        HistoryRow.Height = HistoryExpander.IsExpanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        grid.RowDefinitions[0].Height = new GridLength(2, GridUnitType.Star);
    }

    private void GroupHeaderBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) KsToolbarLayout.Arrange(GroupIdentityPanel, GroupActionsPanel, e.NewSize.Width, 520);
    }

    // The preview package and selected act are captured on the UI thread.
    // Rendering never touches the visual tree or re-reads a different act.
    private async Task ExportFileAsync(string name, bool pdf, Action<Stream> render,
        SqlServerKsPrintData.Package? printPackage = null, SqlServerActs.ActInfo? selectedAct = null)
    {
        if (_closed || _exportInProgress) return;
        var package = _package;
        if (package is null || printPackage is not null && !ReferenceEquals(package, printPackage)) return;
        var selectionGeneration = _actSelectionGeneration;
        var visit = _visibilityGeneration;
        _exportInProgress = true;
        SetExportButtons(false);
        UpdateCardCommands();
        ExportFilePublication.PreparedExport? prepared = null;
        var token = _lifetime.Token;
        bool IsCurrent() => !_closed && !token.IsCancellationRequested &&
            (!IsScopedReadOnly || IsLoaded && IsVisible && ReferenceEquals(package, _package) &&
                visit == _visibilityGeneration &&
                (selectedAct is null || selectionGeneration == _actSelectionGeneration &&
                    ReferenceEquals(selectedAct, ActGrid.SelectedItem)));
        try
        {
            if (!IsCurrent()) return;
            if (printPackage is not null)
            {
                SqlWriteFeedCursor? editorFloor = null;
                bool CurrentWarning() => IsCurrent() && IsLoaded && IsVisible &&
                    ReferenceEquals(printPackage, _package);
                SqlWriteFeedCursor? CurrentFillFloor()
                {
                    if (!CurrentWarning() || !IsEmbeddedInstalled) return null;
                    try { return _scopedReadFloor?.Invoke(); }
                    catch (SqlWriteDependencyException) { return null; }
                }

                var openOwnedFill = !_historyInspection && IsSavedGroup && IsEmbeddedInstalled &&
                    _scopedNonce is { } nonce && _scopedExpectedAgreementId is long agreement &&
                    printPackage.Report.Acts is [{ Signed: false }]
                    ? await KsExportRequisitesDialog.PrepareOwnedFillAsync(this, _connectionString, nonce,
                        _contractId, agreement, new[] { printPackage }, CurrentFillFloor, token,
                        afterEditor: floor => editorFloor = floor) : null;
                if (!IsCurrent()) return;
                if (!KsExportRequisitesDialog.Confirm(this, _connectionString, new[] { printPackage },
                    CurrentWarning, allowFill:!IsScopedReadOnly, openOwnedFill: openOwnedFill))
                {
                    if (editorFloor is { } floor && !_closed && ReferenceEquals(printPackage, _package))
                    {
                        // Retire only the package that opened this editor, even
                        // if the report became hidden before the modal closed.
                        var reloadHere = IsCurrent() && IsEmbeddedInstalled;
                        InitialExport = null;
                        _package = null;
                        SetInitialProjectionVisibility(Visibility.Hidden);
                        if (reloadHere && !_closed && IsLoaded && IsVisible && IsEmbeddedInstalled &&
                            visit == _visibilityGeneration)
                        {
                            await ReadInitialReportAsync((printPackage, floor));
                            if (!_closed && _package is not null && visit == _visibilityGeneration)
                                StatusText.Text = "Реквизиты перечитаны. Запустите экспорт ещё раз.";
                        }
                        else if (!_closed) StatusText.Text = "Экспорт отменён. Откройте КС-3 заново.";
                    }
                    else if (!_closed) StatusText.Text = "Экспорт отменён. После заполнения реквизитов повторите выгрузку.";
                    return;
                }
            }
            if (!IsCurrent()) return;
            var invalid = Path.GetInvalidFileNameChars();
            var owner = Window.GetWindow(this);
            var path = ContractDocumentSave.Destination(owner,
                pdf ? "Сохранить КС в PDF" : "Сохранить в Excel",
                pdf ? "PDF (*.pdf)|*.pdf" : "Excel (*.xlsx)|*.xlsx",
                pdf ? ".pdf" : ".xlsx",
                string.Concat(name.Select(c => invalid.Contains(c) ? (pdf ? '_' : ' ') : c)).Trim());
            if (path is null || !IsCurrent()) return;
            var destination = Path.GetFullPath(path);
            StatusText.Text = "Формирование файла…";
            var timer = Stopwatch.StartNew();
            prepared = await Task.Run(() => ExportFilePublication.Stage(destination, render), token);
            var renderMs = timer.ElapsedMilliseconds;
            if (!IsCurrent()) return;

            timer.Restart();
            if (IsScopedReadOnly)
            {
                if (!await prepared.PublishIfProvenAsync(IsCurrent,
                    ct => SqlServerKsPrintData.ProveOwnedGroupExportAsync(_connectionString,
                        _scopedNonce ?? throw new InvalidOperationException("Нет владельца отчёта КС."),
                        _contractId, _groupKey, _selectedActIds, _memberActId, package, ct),
                    proved => proved.IsCompletedContinuationOf(_scopedReadFloor!.Invoke()), token)) return;
            }
            else
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    prepared.Publish();
                }, token);
            Trace.WriteLine($"KS group export: render+stage={renderMs}ms; verify+publish={timer.ElapsedMilliseconds}ms");
            if (!IsCurrent()) return;
            StatusText.Text = "Сохранено: " + Path.GetFileName(destination);
            try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }); }
            catch { /* Viewer is optional. */ }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsCurrent()) StatusText.Text = "Ошибка экспорта: " + ex.Message;
            else Trace.WriteLine("KS group export failed after close: " + ex.GetType().Name);
        }
        finally
        {
            if (prepared is not null)
                await Task.Run(prepared.Dispose);
            _exportInProgress = false;
            if (!_closed) SetExportButtons(_package is not null);
            if (!_closed) UpdateCardCommands();
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        IsEmbeddedInstalled = false;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

}
