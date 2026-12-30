using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private string? _ownedKs2Nonce;
    private SqlWriteFeedCursor? _ownedKs2LaunchCursor;
    private Window? _ownedKs2Host;
    private IDisposable? _ownedKs2AncestorCloseGuard;
    private DispatcherTimer? _ownedProgressTimer;
    private SqlWriteFeedCursor? _ownedProgressCursor;
    // Observation survives an invalidated/failed UI publication; it is not export admission.
    private SqlWriteFeedCursor? _ownedProgressObserved;
    private IReadOnlySet<string>? _ownedProgressKinds;
    private Guid? _ownedProgressEpoch;
    private readonly SemaphoreSlim _ownedProgressReadGate = new(1, 1);
    private sealed class ProgressBindingAttempt(CancellationTokenSource request)
    {
        public CancellationTokenSource Request { get; } = request;
        public Func<bool>? ClearWhenUnwound { get; set; }
    }
    private ProgressBindingAttempt? _ownedProgressBinding;

    private bool OwnedProgressVisible => _ownedKs2Nonce is not null && _bound && IsLoaded &&
        IsVisible && SummaryPage.Visibility == Visibility.Visible;

    private void UpdateOwnedProgressPolling()
    {
        if (!OwnedProgressVisible)
        {
            _ownedProgressTimer?.Stop();
            return;
        }
        if (_ownedProgressTimer is null)
        {
            _ownedProgressTimer = new DispatcherTimer(DispatcherPriority.Background)
                { Interval = TimeSpan.FromSeconds(10) };
            _ownedProgressTimer.Tick += async (_, _) =>
            {
                if (OwnedProgressVisible && Window.GetWindow(this) is { IsActive: true } &&
                    !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
                    Mouse.LeftButton == MouseButtonState.Released && !SummaryGrid.IsMouseCaptureWithin &&
                    _summaryExportCancellation is null)
                    await RefreshSummaryAsync();
            };
        }
        _ownedProgressTimer.Start();
    }

    private async Task RefreshOwnedProgressAsync(string nonce)
    {
        if (!OwnedProgressVisible || _summaryCancellation is not null ||
            _summaryExportCancellation is not null || nonce != _ownedKs2Nonce) return;
        var connection = _connectionString;
        var contract = _contractId;
        var displayed = _ownedProgressCursor;
        var observed = _ownedProgressObserved;
        var launch = _ownedKs2LaunchCursor;
        var editor = EmbeddedEditor.ScopedReadCursor;
        var kinds = _ownedProgressKinds;
        var epoch = _ownedProgressEpoch;
        var previous = _summary;
        var readOwner = _readProgressExportOwner;
        var window = Window.GetWindow(this);
        var parent = readOwner?.Invoke();
        if (window is not { IsLoaded: true } || parent is null || parent.Document.Id != contract ||
            !CoversProgressFloor(launch, parent.Cursor, recheck: true)) return;
        var version = ++_summaryVersion;
        using var cancellation = new CancellationTokenSource();
        _summaryCancellation = cancellation;
        var token = cancellation.Token;
        bool SameVisit() => !token.IsCancellationRequested && version == _summaryVersion &&
            ReferenceEquals(cancellation, _summaryCancellation) && OwnedProgressVisible &&
            nonce == _ownedKs2Nonce && connection == _connectionString && contract == _contractId &&
            ReferenceEquals(readOwner, _readProgressExportOwner) && ReferenceEquals(window, Window.GetWindow(this));
        bool SameRequest() => SameVisit() && ReferenceEquals(launch, _ownedKs2LaunchCursor) &&
            ReferenceEquals(editor, EmbeddedEditor.ScopedReadCursor);
        SqlWriteFeedCursor? CurrentParentFloor()
        {
            var live = readOwner?.Invoke();
            return live is not null && ReferenceEquals(parent.Document, live.Document) && live.Title == parent.Title &&
                live.Cursor.IsCompletedContinuationOf(parent.Cursor) ? live.Cursor : null;
        }
        bool ReachesLiveParent(SqlWriteFeedCursor cursor) => cursor.IsCompletedContinuationOf(CurrentParentFloor());
        bool Current() => SameRequest() && ReferenceEquals(previous, _summary) &&
            ReferenceEquals(displayed, _ownedProgressCursor) &&
            ReferenceEquals(observed, _ownedProgressObserved);
        var publishing = false;
        try
        {
            await _ownedProgressReadGate.WaitAsync(token);
            (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint,
                SqlServerActs.SummaryData? Summary, IReadOnlyList<SqlServerActs.ExtraRow>? Extras,
                ContractTotals? Totals) result;
            try
            {
                // The parent can advance while this reader waits for the
                // existing gate. Pin its newest compatible floor on Dispatcher.
                if (!Current() || CurrentParentFloor() is not { } requiredFloor) return;
                result = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
                {
                    var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                        probeCursor: previous is not null ? displayed : null, probeKinds: kinds);
                    if (epoch is Guid expected)
                        SqlWorkspaceStartupAdmission.RequireEpoch(expected, checkpoint.Cursor.ProtocolEpoch);
                    var cursor = checkpoint.Cursor;
                    if (!cursor.IsCompletedContinuationOf(requiredFloor) ||
                        launch is null || !cursor.IsCompletedContinuationOf(launch) ||
                        displayed is not null && !cursor.IsCompletedContinuationOf(displayed) ||
                        observed is not null && !cursor.IsCompletedContinuationOf(observed) ||
                        editor is not null && !cursor.IsCompletedContinuationOf(editor))
                        throw new SqlWriteDependencyException("Изменилось поколение журнала сводной КС-2.");
                    if (checkpoint.Unchanged)
                        return (Checkpoint: checkpoint, Summary: (SqlServerActs.SummaryData?)null,
                            Extras: (IReadOnlyList<SqlServerActs.ExtraRow>?)null, Totals: (ContractTotals?)null);
                    var (totals, rules) = Totals.ReadOneWithRules(conn, contract, ct, tx, rehearsalSchema: 32);
                    if (totals is null || totals.Id != contract)
                        throw new SqlWriteDependencyException("Договор сводной недоступен.");
                    var (summary, extras) = SqlServerActs.SummaryWithExtras(conn, contract, ct,
                        snapshotRules: rules, snapshotForm: totals.Form, transaction: tx, rehearsalSchema: 32);
                    return (Checkpoint: checkpoint, Summary: (SqlServerActs.SummaryData?)summary,
                        Extras: (IReadOnlyList<SqlServerActs.ExtraRow>?)extras, Totals: (ContractTotals?)totals);
                }, token);
            }
            finally { _ownedProgressReadGate.Release(); }
            bool UiReady() => window.IsActive && Mouse.LeftButton == MouseButtonState.Released &&
                !SummaryGrid.IsMouseCaptureWithin && !System.Windows.Interop.ComponentDispatcher.IsThreadModal;
            if (!Current() || !ReachesLiveParent(result.Checkpoint.Cursor) || !UiReady()) return;
            PreparedProgressRows? prepared = null;
            if (result.Summary is { } sheet)
            {
                var onlyRest = SummaryRestOnly.IsChecked == true;
                prepared = await Task.Run(() => PrepareProgressRows(sheet, onlyRest, token), token);
                if (!Current() || !ReachesLiveParent(result.Checkpoint.Cursor) || !UiReady()) return;
            }
            publishing = true;
            _ownedProgressObserved = result.Checkpoint.Cursor;
            bool CanContinuePublication() => SameRequest() && UiReady() &&
                ReferenceEquals(_ownedProgressObserved, result.Checkpoint.Cursor) && ReachesLiveParent(result.Checkpoint.Cursor);
            void DiscardOwnPartialTable()
            {
                // A failed bind can have exposed only some of its own rows.
                // A replacement visit (including A→B→A) belongs to its new request.
                if (result.Summary is not null && SameVisit() &&
                    ReferenceEquals(_ownedProgressObserved, result.Checkpoint.Cursor))
                    ClearSummarySnapshot(SameVisit);
            }
            var bound = true;
            if (result.Summary is { } summary)
            {
                _ownedProgressBinding = new(cancellation);
                bound = PublishProgress(summary, result.Extras!, result.Totals, "", CanContinuePublication, prepared);
            }
            if (!bound || !CanContinuePublication())
            {
                DiscardOwnPartialTable();
                return;
            }
            SummarySourceText.Text = "Сводная: " + _title;
            // The final synchronous UI callback can also move the parent floor.
            if (!CanContinuePublication())
            {
                DiscardOwnPartialTable();
                return;
            }
            _ownedProgressCursor = result.Checkpoint.Cursor;
            _ownedProgressKinds = result.Checkpoint.EnabledKinds;
            _ownedProgressEpoch = result.Checkpoint.Cursor.ProtocolEpoch;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // PublishProgress clears the old references before binding. A failed
            // bind is still this request, not a stale result that can be ignored.
            if (publishing ? !SameVisit() : !Current()) return;
            _ownedProgressCursor = null;
            _ownedProgressKinds = null;
            if (CurrentParentFloor() is null) return;
            SummarySourceText.Text = "Сводная: ошибка чтения — " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_summaryCancellation, cancellation)) _summaryCancellation = null;
            if (_ownedProgressBinding is { } binding && ReferenceEquals(binding.Request, cancellation))
            {
                _ownedProgressBinding = null;
                if (binding.ClearWhenUnwound is { } clear) ClearSummarySnapshot(clear);
            }
        }
    }

    internal sealed record OwnedDraftTarget(int ContractId,long AgreementId,long ActId,SqlWriteFeedCursor Cursor);

    // This is the explicitly admitted owned schema32 mode only. It must not
    // mount the legacy overview, settings, or progress readers alongside KS2.
    internal void BindOwnedKs2(string connection, string nonce, int contractId, string title,
        SqlWriteFeedCursor launchCursor, Func<ProgressExportBinding?> readProgressExportOwner,
        OwnedDraftTarget? draft=null)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection, nonce);
        ArgumentNullException.ThrowIfNull(launchCursor);
        if (launchCursor.IsPartial || contractId <= 0) throw new ArgumentException("Требуется исходный снимок договора КС-2.");
        if (draft is not null && (draft.ContractId!=contractId || draft.AgreementId<=0 || draft.ActId<=0 ||
            !launchCursor.IsCompletedContinuationOf(draft.Cursor)))
            throw new SqlWriteDependencyException("Изменился исходный владелец КС-2.");
        if (_bound)
        {
            if (_ownedKs2Nonce != nonce || _contractId != contractId || _connectionString != connection ||
                _ownedKs2LaunchCursor is not { } prior ||
                !prior.IsCompletedContinuationOf(launchCursor) && !launchCursor.IsCompletedContinuationOf(prior))
                throw new InvalidOperationException("Контекст КС-2 изменился. Откройте договор заново.");
            if(draft is not null)
            {
                // The exact destination may be cached, including its own
                // history. Retire only a clean report/previous passive read.
                if(_creatingAct || _treeCommandPending || _allActs?.IsMutating==true || HasDetachedActTabWrite)
                    throw new SqlWriteDependencyException("Завершите текущую команду КС-2.");
                var visit=++_groupPresentationVersion;
                ClearPendingGroup();
                CloseEditorGroupReport(visit,refresh:false);
                var floor=launchCursor.IsCompletedContinuationOf(prior)?launchCursor:prior;
                if(visit!=_groupPresentationVersion || EditorGroupHost.Content is not null ||
                    !EmbeddedEditor.TryStartOwnedTreeDraft(connection,nonce,contractId,title,draft.ActId,draft.AgreementId,floor,
                        supersedeCleanRead:true))
                    throw new SqlWriteDependencyException("Не удалось открыть выбранную КС-2. Повторите выбор акта.");
                ActSourceCombo.SelectedValue=(long)contractId;
            }
            if (launchCursor.Version > prior.Version)
            {
                // The host can own a command before the editor reserves its FIFO ticket.
                // Do not change the command's launch floor during that interval.
                if (_creatingAct || _treeCommandPending || _allActs?.IsMutating == true)
                    throw new InvalidOperationException("Завершите текущую команду КС перед обновлением договора.");
                // Both consumers must admit the same owner generation before
                // the host advances its floor. A busy editor keeps its input.
                if(draft is null)EmbeddedEditor.AdmitOwnedWorkspaceLaunch(connection, nonce, contractId, title, launchCursor);
                _ownedKs2LaunchCursor = launchCursor;
                // The tree consumes this same launch floor; a prior displayed
                // legal scope must not authorize navigation after rebinding.
                _allActs?.RequestRefresh();
                if (_ownedProgressCursor is not { } current || !current.IsCompletedContinuationOf(launchCursor))
                {
                    CancelSummaryRead();
                    _ownedProgressCursor = null;
                    _ownedProgressKinds = null;
                }
            }
            _readProgressExportOwner = readProgressExportOwner;
            if (ActsPage.IsVisible)
            { if(draft is null)EmbeddedEditor.RefreshOnTabReturn(); }
            else ResumeSummaryIfNeeded();
            return;
        }

        _ownedKs2Nonce = nonce;
        _ownedKs2LaunchCursor = launchCursor;
        _readProgressExportOwner = readProgressExportOwner;
        _bound = true;
        _connectionString = connection;
        _contractId = contractId;
        _title = title;
        ModeBarPanel.Visibility = Visibility.Visible;
        SummarySourceText.Text = "Сводная: " + title;
        ListToggleApply(_uiSettings.KsListOpen, save: false);
        ShowMode("acts");
        EmbeddedEditor.ShowActSelector(true);
        EmbeddedEditor.ShowListToggle(false);
        Loaded += (_, _) => AttachOwnedKs2CloseGuard();
        Unloaded += (_, _) => ReleaseOwnedKs2CloseGuardIfSettled();
        EmbeddedEditor.ActsChanged += (_, _) =>
        {
            if (!IsLoaded) ReleaseOwnedKs2CloseGuardIfSettled();
        };
        AttachOwnedKs2CloseGuard();

        // The editor obtains its own authoritative Snapshot and verified
        // cursor before exposing writes; no revision is synthesized here.
        _ = EmbeddedEditor.BindOwnedSchema32EditableAsync(connection, nonce, contractId, title, draft?.ActId??0,
            launchCursor,draft?.AgreementId);
    }

    private void EnsureOwnedKs3(string nonce)
    {
        var overview = AllContractActsWindow.CreateOwnedSchema32(_connectionString, nonce, _contractId, _title);
        overview.OwnedLaunchCursor = () => _ownedKs2LaunchCursor;
        overview.CanReadOverview = () => ReferenceEquals(_allActs, overview) && IsLoaded && IsVisible &&
            ActsPage.IsVisible && !_creatingAct && !_treeCommandPending;
        overview.CanNavigate = () => ReferenceEquals(_allActs, overview) && IsLoaded && IsVisible &&
            ActsPage.IsVisible && !_creatingAct && !_treeCommandPending && EmbeddedEditor.CanNavigateWorkspace;
        // Linked KS-2 controls and draft/exporting reports are not write owners.
        // The overview's own verified legal snapshot and capability gate remain mandatory.
        bool CurrentGroupHost() => overview.CanNavigate() && _ownedKs2Nonce == nonce &&
            (EditorGroupHost.Content is null || EditorGroupHost.Content is KsGroupReportWindow report &&
                ReferenceEquals(report, _publishedGroupReport) && report.CanLeaveForOwnedGroupMutation);
        overview.CanMutate = () =>
            CurrentGroupHost() && EmbeddedEditor.TryCommitWorkspaceNavigation() && CurrentGroupHost();
        overview.IsGroupHostReleased = () => CurrentGroupHost() && EditorGroupHost.Content is null;
        overview.ReportInvalidated += (_, _) =>
        {
            if (!ReferenceEquals(_allActs, overview)) return;
            ClearPendingGroup();
            CloseEditorGroupReport(refresh: false);
        };
        overview.MutationCompleted += (_, _) =>
        {
            if (!ReferenceEquals(_allActs, overview) || !IsLoaded || !IsVisible || !ActsPage.IsVisible)
            {
                overview.DiscardMutationResult();
                return;
            }
            if (!overview.TryOpenMutationResult() && EditorGroupHost.Content is null)
                EmbeddedEditor.RefreshOnTabReturn();
        };
        overview.OverviewReadCompleted += (_, _) =>
        {
            if (ReferenceEquals(_allActs, overview)) RefreshCreationSources(overview);
        };
        overview.StateChanged += (_, _) =>
        {
            if (!ReferenceEquals(_allActs, overview)) return;
            UpdateTreeCommandState();
            _publishedGroupReport?.RefreshOwnedGroupActions();
        };
        overview.OpenOwnedReadOnlyAct = target => OpenOwnedLinkedKs2(overview, target);
        overview.ExecuteOwnedTreeAct = command => ExecuteOwnedTreeActCommandAsync(overview, command);
        overview.ReportRequested += (_, report) =>
        {
            var launch = _ownedKs2LaunchCursor;
            bool CurrentHost() => ReferenceEquals(_allActs, overview) && IsLoaded && IsVisible &&
                ActsPage.IsVisible && _ownedKs2Nonce == nonce && ReferenceEquals(launch,_ownedKs2LaunchCursor);
            var cursor = overview.ScopedOverviewCursor;
            if (!CurrentHost() || !report.IsScopedReadOnly || cursor is null ||
                launch is null || !cursor.IsCompletedContinuationOf(launch) ||
                !EmbeddedEditor.TryCommitWorkspaceNavigation() || !CurrentHost() ||
                !ReferenceEquals(cursor, overview.ScopedOverviewCursor))
            {
                report.Dispose();
                return;
            }

            ShowEditorGroupReport(report);
        };
        _allActs = overview;
        AllActsHost.Content = overview;
    }

    private bool OpenOwnedLinkedKs2(AllContractActsWindow overview, AllContractActsWindow.OwnedReadOnlyActTarget target)
    {
        if (_ownedKs2LaunchCursor is not { IsPartial: false } launchFloor || target.Cursor.IsPartial)
            return false;
        // A proven unchanged tree can retain an earlier published cursor.
        // Keep its exact member, but read at least the newer admitted floor.
        var targetFloor = target.ReadFloor ?? target.Cursor;
        if (!targetFloor.IsCompletedContinuationOf(target.Cursor)) return false;
        var readFloor = targetFloor.IsCompletedContinuationOf(launchFloor) ? targetFloor
            : launchFloor.IsCompletedContinuationOf(targetFloor) ? launchFloor : null;
        if (readFloor is null) return false;

        bool StaleTarget() => !ReferenceEquals(_allActs, overview) || !IsLoaded || !IsVisible ||
            !ActsPage.IsVisible ||
            target.Nonce != _ownedKs2Nonce || target.Connection != _connectionString ||
            target.OverviewDocumentId != _contractId || target.Act.Id <= 0 || target.Act.ContractId <= 0 ||
            target.Act.ContractId > int.MaxValue ||
            !ReferenceEquals(launchFloor, _ownedKs2LaunchCursor) ||
            !ReferenceEquals(target.Cursor, overview.ScopedOverviewCursor);
        if (StaleTarget() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || StaleTarget()) return false;
        var visit = ++_groupPresentationVersion;
        ClearPendingGroup();
        CloseEditorGroupReport(visit, refresh: false);
        if (StaleTarget() || visit != _groupPresentationVersion || EditorGroupHost.Content is not null) return false;
        // A direct click on this document's draft belongs to the existing editable editor.
        // Linked/report visits retain the prior independent report/member proof.
        if (target.FromTree && target.ReportLines is null && target.Act.ContractId == _contractId && !target.Act.Signed)
        {
            if (_creatingAct || _treeCommandPending || overview.IsBusy) return false;
            return EmbeddedEditor.TryStartOwnedTreeDraft(target.Connection, target.Nonce,
                target.OverviewDocumentId, _title, target.Act.Id, target.AgreementId, readFloor) &&
                !StaleTarget() && visit == _groupPresentationVersion && EditorGroupHost.Content is null;
        }
        if(target.FromTree && target.ReportLines is null && target.Act.ContractId!=_contractId && !target.Act.Signed)
        {
            // An unsigned sibling belongs to its own editable document, not
            // to a second writer in the currently open agreement host.
            if(_creatingAct || _treeCommandPending || overview.IsBusy)return false;
            return Window.GetWindow(this) is MainWindow shell && shell.TryNavigateToOwnedKs2Draft(target,readFloor,
                () => !StaleTarget() && visit==_groupPresentationVersion && EditorGroupHost.Content is null);
        }
        var editor = new ActsEditorView();
        editor.ShowActSelector(false);
        editor.ShowListToggle(false);
        var window = Window.GetWindow(this);
        bool StillInstalled() => visit == _groupPresentationVersion && !StaleTarget() &&
            ReferenceEquals(EditorGroupHost.Content, editor) && ReferenceEquals(window, Window.GetWindow(this));
        // SuspendEditorGroupReport advances this visit on hide/unload, even
        // when a cached tab returns before this deferred Loaded event.
        RoutedEventHandler? load = null;
        load = async (_, _) =>
        {
            editor.Loaded -= load;
            if (!StillInstalled() || !editor.IsVisible)
            {
                if (visit == _groupPresentationVersion && ReferenceEquals(EditorGroupHost.Content, editor))
                    CloseEditorGroupReport(visit, refresh: false);
                return;
            }
            try
            {
                await editor.BindOwnedLinkedSchema32ReadOnlyAsync(target.Connection, target.Nonce,
                    target.OverviewDocumentId, target.AgreementId, target.Act, readFloor, target.ReportLines);
            }
            catch (Exception ex)
            {
                if (StillInstalled())
                    MessageBox.Show(window!, ex.Message, "Не удалось открыть КС-2",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        editor.Loaded += load;
        editor.Unloaded += (_, _) => editor.Loaded -= load;
        var installed = false;
        try
        {
            EditorGroupHost.Content = editor;
            if (!StillInstalled()) return false;
            EmbeddedEditor.Visibility = Visibility.Collapsed;
            if (!StillInstalled()) return false;
            EditorGroupHost.Visibility = Visibility.Visible;
            if (!StillInstalled()) return false;
            overview.SyncEditorSelection(target.Act.Id);
            if (!StillInstalled()) return false;
            ApplyModeBarLayout();
            installed = StillInstalled();
            return installed;
        }
        finally
        {
            if (!installed)
            {
                editor.Loaded -= load;
                if (visit == _groupPresentationVersion && ReferenceEquals(EditorGroupHost.Content, editor))
                    CloseEditorGroupReport(visit, refresh: false);
            }
        }
    }

    private void AttachOwnedKs2CloseGuard()
    {
        var host = Window.GetWindow(this);
        if (host is null || ReferenceEquals(host, _ownedKs2Host)) return;
        DetachOwnedKs2CloseGuard();
        _ownedKs2Host = host;
        _ownedKs2AncestorCloseGuard = ReferenceWindowOperation.ProtectAncestorClose(host, GuardOwnedKs2Close,
            includeWindow: true);
        host.Closed += OwnedKs2HostClosed;
    }

    // Navigation can unload a cached editor while its SQL outcome is still
    // pending. Keep the original window protected until that owner settles.
    private bool HasPendingOwnedWorkspaceOutcome =>
        _creatingAct || _treeCommandPending || _allActs?.IsMutating == true || EmbeddedEditor.HasPendingOwnedKs2Outcome ||
        EditorGroupHost.Content is ActsEditorView { HasPendingOwnedKs2Outcome:true };

    private void ReleaseOwnedKs2CloseGuardIfSettled()
    {
        if (!HasPendingOwnedWorkspaceOutcome) DetachOwnedKs2CloseGuard();
    }

    private void OwnedKs2HostClosed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _ownedKs2Host)) DetachOwnedKs2CloseGuard();
    }

    private void DetachOwnedKs2CloseGuard()
    {
        if (_ownedKs2Host is { } host)
            host.Closed -= OwnedKs2HostClosed;
        _ownedKs2AncestorCloseGuard?.Dispose();
        _ownedKs2AncestorCloseGuard = null;
        _ownedKs2Host = null;
    }

    private void GuardOwnedKs2Close(object? sender, CancelEventArgs args)
    {
        if (!HasPendingOwnedWorkspaceOutcome)
        {
            if (!IsLoaded) ReleaseOwnedKs2CloseGuardIfSettled();
            return;
        }
        args.Cancel = true;
        EmbeddedEditor.ReportPendingOwnedKs2Close(_creatingAct || _treeCommandPending || _allActs?.IsMutating == true);
    }
}

public partial class ActsEditorView
{
    internal void AdmitOwnedWorkspaceLaunch(string connection, string nonce, int contractId, string title,
        SqlWriteFeedCursor launchCursor)
    {
        if (launchCursor.IsPartial || !_scopedEditable || _scopedReadNonce != nonce ||
            _connectionString != connection || _contractId != contractId || _ownedLinkedAct is not null)
            throw new SqlWriteDependencyException("Изменился владелец рабочего пространства КС-2.");

        // A newer displayed snapshot already proves the incoming floor. Do
        // not reset a valid editor, its undo or an in-flight save needlessly.
        if (ScopedReadCursor is { IsPartial:false } displayed && displayed.IsCompletedContinuationOf(launchCursor))
            return;

        // A tab return can arrive with a newer KP checkpoint while the same
        // admitted write/readback is waiting for its attachment. Refusing that
        // radio would prevent the writer from ever finishing. Advance only the
        // compatible read floor; neither the pending intent nor its receipt,
        // history/checkpoint or editor attachment is replaced here.
        if (ActWritePending || _scopedPending is not null || _actLoadRequired)
        {
            var basis=SqlFeedSnapshot.RequireRecoveryBasis(_scopedActLaunchCursor,_scopedActFeedCursor);
            basis=SqlFeedSnapshot.RequireRecoveryBasis(_scopedHistoryCursor,basis);
            basis=SqlFeedSnapshot.RequireRecoveryBasis(_scopedPending?.Cursor,basis);
            _=SqlFeedSnapshot.RequireRecoveryBasis(launchCursor,basis);
            if(_scopedActLaunchCursor is null || launchCursor.IsCompletedContinuationOf(_scopedActLaunchCursor))
                _scopedActLaunchCursor=launchCursor;
            return;
        }

        if (!TryCommitWorkspaceNavigation())
            throw new InvalidOperationException("Завершите ввод и сверку КС-2 перед обновлением договора.");

        // The existing binder preserves the latest complete observation,
        // revokes stale admission and reloads the exact selected act (or
        // defers that read while hidden). No legacy writer or replay.
        _ = BindOwnedSchema32EditableAsync(connection, nonce, contractId, title, SelectedActId, launchCursor);
    }

    internal bool HasPendingOwnedKs2Outcome =>
        _scopedReadNonce is not null && (ActWritePending || _scopedPending is not null || _actLoadRequired ||
            ScopedChargeHasPendingInput() || GridEditInteraction.HasPendingEdit(ActGrid));

    internal void ReportPendingOwnedKs2Close(bool workspaceCommandPending = false) =>
        SetStatus(workspaceCommandPending || ActWritePending || _scopedPending is not null || _actLoadRequired
            ? "Сначала завершите команду и сверку записи КС-2."
            : "Сначала завершите или отмените ввод в КС-2.", true);
}
