using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ShipmentsPane
{
    private CancellationTokenSource? _ordinaryShipmentCancellation;
    // Unlike the worker read, synchronous WPF binding must unwind before another
    // scoped load can own the same controls (hide and show can both occur in a callback).
    private bool _bindingOrdinaryScopedShipment;
    private long _activeShipmentReadId;
    private long? _resumeShipmentId;
    // Keep write outcome and exact target on this pane, independently of the visible visit.
    private sealed record ShipmentReadback(long ShipmentId, string Message, bool Committed, bool MustMatchTarget = false);
    private ShipmentReadback? _shipmentReadback;
    private long _receiptVisibilityGeneration;

    private static string ShipmentReadbackFailure(ShipmentReadback? readback, Exception ex) => readback is null
        ? "Не удалось загрузить выдачу: " + ex.Message + " · Нажмите «Обновить»."
        : (readback.Committed ? "SQL-запись подтверждена" : "Результат операции не подтверждён") +
          ", но ведомость не перечитана: " + ex.Message + ". Обновите данные, не повторяйте запись.";
    private DispatcherTimer? _scopedShipmentTimer;
    private CancellationTokenSource? _scopedShipmentPoll;
    // Keep the last admitted full journal identity even if the projection is discarded.
    private SqlWriteFeedCursor? _scopedShipmentCursor;
    private readonly SemaphoreSlim _scopedShipmentReadGate = new(1, 1);

    // A realized editor can outlive keyboard focus or the collection edit flag.
    private bool HasShipmentGridEdit() => LinesGrid is not null &&
        GridEditInteraction.HasLayoutBlockingEdit(LinesGrid);

    private bool CanPublishShipmentPoll() => _scopedNonce is not null && ReadAdmissionCurrent &&
        IsLoaded && IsVisible && IsEnabled && !_building && !_quantityBusy && !_shipmentExportBusy &&
        Window.GetWindow(this) is { IsActive: true } && !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
        Mouse.LeftButton == MouseButtonState.Released && !HasHeaderDraft() &&
        _pendingScopedShipment is null && !HasShipmentGridEdit();

    private void StartScopedShipmentTimer()
    {
        if (_scopedNonce is null || !IsLoaded || !IsVisible) return;
        if (_scopedShipmentTimer is null)
        {
            _scopedShipmentTimer = new DispatcherTimer(DispatcherPriority.Background)
                { Interval = TimeSpan.FromSeconds(10) };
            _scopedShipmentTimer.Tick += async (_, _) => await PollScopedShipmentAsync();
        }
        _scopedShipmentTimer.Start();
    }

    private void StopScopedShipmentTimer()
    {
        _scopedShipmentTimer?.Stop();
        CancelScopedShipmentPoll();
    }

    private void CancelScopedShipmentPoll()
    {
        var cancellation = _scopedShipmentPoll;
        _scopedShipmentPoll = null;
        cancellation?.Cancel();
    }

    private async Task PollScopedShipmentAsync()
    {
        if (_scopedShipmentPoll is not null || _ordinaryShipmentCancellation is not null ||
            !CanPublishShipmentPoll() || _scopedNonce is not { } nonce) return;
        var generation = _loadGeneration;
        var attachment = _attachmentGeneration;
        var basis = _objectSnapshot;
        var view = LinesGrid.ItemsSource;
        var displayed = _scopedShipmentCursor;
        var selected = Current?.Id ?? 0;
        var selectionGeneration = _shipmentSelectionGeneration;
        var target = _resumeShipmentId ?? _shipmentId;
        using var cancellation = new CancellationTokenSource();
        _scopedShipmentPoll = cancellation;
        var token = cancellation.Token;
        bool SameVisit() => !token.IsCancellationRequested && generation == _loadGeneration &&
            attachment == _attachmentGeneration && IsLoaded && IsVisible && ReadAdmissionCurrent &&
            ReferenceEquals(basis, _objectSnapshot) && ReferenceEquals(displayed, _scopedShipmentCursor);
        bool CurrentPoll() => SameVisit() && ReferenceEquals(view, LinesGrid.ItemsSource) &&
            selectionGeneration == _shipmentSelectionGeneration && selected == (Current?.Id ?? 0) &&
            CanPublishShipmentPoll();
        var publishing = false;
        try
        {
            var snapshot = await ReadScopedShipmentAsync(nonce, target, displayed,
                _needsReloadAfterAttach ? null : basis, allowUnchanged: !_needsReloadAfterAttach && _shipmentSnapshotMayReuse && selected == target,
                token: token);
            if (!CurrentPoll()) return;
            // Capture selection only for a changed projection, at publication.
            var state = !snapshot.ReusePublished && snapshot.ShipmentId == _shipmentId &&
                HasPublishedShipment ? CaptureGridState() : null;
            if (!CurrentPoll()) return;
            publishing = true;
            _building = true;
            try { PublishShipmentSnapshot(snapshot, state, target, SameVisit); }
            finally
            {
                if (generation == _loadGeneration && attachment == _attachmentGeneration)
                    _building = false;
            }
        }
        catch (Exception ex)
        {
            // Once publication starts, selection/basis may have changed before
            // a binding exception. Do not mistake that for a superseded read.
            if (publishing ? !SameVisit() : !CurrentPoll()) return;
            // Keep the last admitted full journal identity, but revoke read admission.
            _needsReloadAfterAttach = true;
            _shipmentSnapshotMayReuse = false;
            ExportExcelButton.IsEnabled = ExportPdfButton.IsEnabled = false;
            SetStatus("Не удалось обновить выдачу: " + ex.Message + " · Нажмите «Обновить».");
        }
        finally
        {
            if (ReferenceEquals(_scopedShipmentPoll, cancellation)) _scopedShipmentPoll = null;
            RefreshScopedFixButton();
            // A hide/show during synchronous binding can encounter _building
            // on return. Retry once that bind has unwound; the SQL gate still
            // serializes the readers, even if cancellation was only cooperative.
            if (publishing && token.IsCancellationRequested) ResumeShipmentReadIfNeeded();
        }
    }

    private void CancelOrdinaryShipmentRead()
    {
        if (_quantityBusy || _ordinaryShipmentCancellation is not { } cancellation) return;
        _ordinaryShipmentCancellation = null;
        _resumeShipmentId = _activeShipmentReadId;
        _needsReloadAfterAttach = true;
        ++_loadGeneration;
        if (!_bindingOrdinaryScopedShipment)
        {
            _building = false;
            IsEnabled = ReadAdmissionCurrent;
        }
        cancellation.Cancel();
    }

    private void ResumeShipmentReadIfNeeded()
    {
        if (!IsLoaded || !IsVisible || !ReadAdmissionCurrent || _quantityBusy || _building || !_needsReloadAfterAttach ||
            HasShipmentGridEdit()) return;
        _ = ReloadAsync(requestedId: _resumeShipmentId, reuseObject: true, requiredReadback: false);
    }

    private sealed record ObjectSnapshot(string Revision, bool CanWrite,
        List<SqlServerShipments.ShipmentInfo> Shipments,
        List<SqlServerShipments.ShipmentDocument> Documents,
        List<SqlServerShipments.IssuableRow> Candidates,
        IReadOnlyDictionary<long, string> DocumentTitles, SqlWriteFeedCursor? Cursor = null,
        IReadOnlySet<string>? EnabledKinds = null, DateTime? Day = null, bool FixedHeaderRangesReady = false,
        bool DraftAdditionRangesReady = false, bool DraftQuantityRangesReady = false);

    private IReadOnlyList<SqlServerShipmentPrintData.NativeLine>? _scopedPublishedPrintLines;
    private sealed record ShipmentSnapshot(ObjectSnapshot Object, long ShipmentId,
        List<ShipmentPreviewRow> Rows, int LineCount, ShipmentSummaryCounts Counts, bool ReusePublished = false)
    {
        public IReadOnlyList<SqlServerShipmentPrintData.NativeLine>? PrintLines { get; init; }
        public ScopedFixState? FixState { get; init; }
    }

    // Only plain data leaves the worker. No WPF objects or control state is
    // read there; the displayed revision is assigned only after publishing.
    private ShipmentSnapshot? ReadSnapshot(long requestedId, long editingFixedId,
        ObjectSnapshot? cached, string reusableRevision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(_connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(_connectionString);
        SqlWriteClientAdmission.RequireLegacyWorkspace(conn, token);
        string Revision() => token.CanBeCanceled
            ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Revision(conn);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var revision = Revision();
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(revision))
                throw new InvalidOperationException("Отсутствует ревизия SQL Server.");
            // Null means the complete published view is still current, not
            // merely that the object-wide candidates can be reused.
            // Database writeability can change without a meta.rev increment.
            var canWrite = SqlServerShipments.CanWriteObject(conn, _objectId, token);
            var cacheMatches = cached is not null && cached.Revision == revision && cached.CanWrite == canWrite;
            if (attempt == 0 && cacheMatches && !string.IsNullOrWhiteSpace(reusableRevision) &&
                string.Equals(reusableRevision, revision, StringComparison.Ordinal) && Revision() == revision)
                return null;
            var obj = cacheMatches ? cached! : ReadObjectSnapshot(conn, revision, canWrite, token);
            var current = obj.Shipments.FirstOrDefault(s => s.Id == requestedId) ??
                obj.Shipments.LastOrDefault();
            var lines = current is null ? new List<SqlServerShipments.ShipmentLineRow>() :
                SqlServerShipments.LinesOf(conn, current.Id, token: token);
            var projection = BuildShipmentSnapshot(obj, current, lines, editingFixedId, token);
            var confirmed = Revision();
            token.ThrowIfCancellationRequested();
            if (confirmed == revision)
                return projection;
            cached = null; // retry once, including all object-level data
        }
        throw new InvalidOperationException("Данные выдачи изменились при чтении. Обновите ведомости.");
    }

    private SqlWriteFeedCursor RequireShipmentLiveCursor() =>
        _scopedLiveCursor?.Invoke() is { IsPartial: false } live ? live :
            throw new SqlWriteDependencyException("Нет полного текущего снимка выдачи S-01.");

    private async Task<ShipmentSnapshot> ReadScopedShipmentAsync(string nonce, long requestedId,
        SqlWriteFeedCursor? displayed, ObjectSnapshot? cached, bool allowUnchanged, CancellationToken token)
    {
        if (displayed is not { IsPartial: false })
            throw new SqlWriteDependencyException("Нет полного исходного снимка выдачи S-01.");
        var fixPending=_pendingScopedShipment is {Result:not null} pending&&
            SqlShipmentFixAdmission.IsKind(pending.Command.Intent.Kind)?pending:null;
        var fixHistory=new Dictionary<long,OwnScopedFix>(_ownScopedFixes);
        await _scopedShipmentReadGate.WaitAsync(token);
        try
        {
            // The modeless window has its own displayed cursor. The shell's
            // newer observation only constrains the next snapshot.
            var floor = _scopedLiveCursor is null ? displayed :
                SqlFeedSnapshot.RequireRecoveryBasis(displayed, RequireShipmentLiveCursor());
            return await Task.Run(() => ReadScopedSnapshot(nonce, requestedId, floor, cached, allowUnchanged, token,fixPending,fixHistory), token);
        }
        finally { _scopedShipmentReadGate.Release(); }
    }

    private ShipmentSnapshot ReadScopedSnapshot(string nonce, long requestedId, SqlWriteFeedCursor? displayed,
        ObjectSnapshot? cached, bool allowUnchanged, CancellationToken token,ScopedShipmentPending? fixPending,
        IReadOnlyDictionary<long,OwnScopedFix> fixHistory)
    {
        var data = SqlFeedSnapshot.RunOwnedSchema32OnWorker(_connectionString, nonce, (conn, tx, ct) =>
        {
            var day = DateTime.Today;
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                probeCursor: cached?.Day == day ? cached.Cursor : null, probeKinds: cached?.EnabledKinds);
            if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed))
                throw new SqlWriteDependencyException("Поколение журнала выдачи изменилось. Требуется заново открыть исходную сессию S-01.");
            // Reuse object-wide candidates only after proving the whole feed
            // window unchanged. Selected shipment lines still come from this tx.
            var reuse = cached is not null && checkpoint.Unchanged &&
                checkpoint.Cursor.IsCompletedContinuationOf(cached.Cursor);
            var obj = (reuse ? cached! : ReadObjectSnapshot(conn, "", false, ct, tx)) with
            { Cursor = checkpoint.Cursor, EnabledKinds = checkpoint.EnabledKinds, Day = day };
            if (!reuse && checkpoint.EnabledKinds.Contains(SqlServerShipments.OwnedShipmentHeader.FixtureKind) &&
                obj.Shipments.Any(sh=>sh.Fixed && sh.Lines is > 0 and <= SqlServerShipments.MaxOwnedFixedHeaderLines))
                obj=obj with { FixedHeaderRangesReady=SqlShipmentDraftRemovalRanges.ReviewedShape(conn,tx) };
            if (!reuse && checkpoint.EnabledKinds.Contains(SqlServerShipments.OwnedShipmentAddRows.FixtureKind) &&
                obj.Shipments.Any(sh=>!sh.Fixed && sh.Lines is >=0 and <SqlServerShipments.MaxOwnedDraftAdditionLines))
                obj=obj with { DraftAdditionRangesReady=SqlShipmentDraftAdditionRanges.RequiredAdaptersEnabled(conn,tx) &&
                    SqlShipmentDraftAdditionRanges.ReviewedShape(conn,tx) };
            if(!reuse && checkpoint.EnabledKinds.Contains(SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind) &&
                obj.Shipments.Any(sh=>!sh.Fixed && sh.Lines is >0 and <=SqlServerShipments.MaxOwnedDraftRemovalLines))
                obj=obj with { DraftQuantityRangesReady=SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx) &&
                    SqlShipmentDraftQuantityRanges.ReviewedShape(conn,tx) };
            var current = obj.Shipments.FirstOrDefault(s => s.Id == requestedId) ?? obj.Shipments.LastOrDefault();
            var unchanged = reuse && allowUnchanged && (current?.Id ?? 0) == requestedId;
            var printLines = unchanged ? null : new List<SqlServerShipmentPrintData.NativeLine>();
            var lines = unchanged ? null : current is null ? new List<SqlServerShipments.ShipmentLineRow>() :
                SqlServerShipments.LinesOf(conn, current.Id, positionIds: null, token: ct, transaction: tx,
                    printEvidence: printLines);
            var quantityRows=!unchanged && current is {Fixed:false} && obj.DraftQuantityRangesReady
                ? SqlServerShipments.ReadOwnedDraftQuantityCandidates(conn,tx,_objectId,current,ct) : null;
            var fixState=unchanged?null:ReadScopedFixState(conn,tx,ct,_objectId,obj,current,lines,printLines,fixPending,fixHistory);
            if (DateTime.Today != day)
                throw new InvalidOperationException("Дата изменилась во время загрузки ведомости.");
            return (Object: obj, Current: current, Lines: lines, PrintLines: printLines?.AsReadOnly(), QuantityRows:quantityRows,FixState:fixState);
        }, token);
        return data.Lines is null
            ? new ShipmentSnapshot(data.Object, requestedId, [], 0, default, ReusePublished: true)
            : BuildShipmentSnapshot(data.Object, data.Current, data.Lines, 0, token, data.QuantityRows) with { PrintLines = data.PrintLines,FixState=data.FixState };
    }

    private static ShipmentSnapshot BuildShipmentSnapshot(ObjectSnapshot obj,
        SqlServerShipments.ShipmentInfo? current, List<SqlServerShipments.ShipmentLineRow> lines,
        long editingFixedId, CancellationToken token,IReadOnlySet<long>? quantityRows=null)
    {
        var rows = new List<ShipmentPreviewRow>(current is null ? 0 : obj.Candidates.Count);
        var lineCount = 0;
        if (current is not null)
        {
            lineCount = lines.Count;
            var byId = lines.ToDictionary(l => l.PositionId);
            // Track only actual historical line IDs, not every candidate.
            var unmatched = byId.Keys.ToHashSet();
            var documentTitles = obj.DocumentTitles;
            var multipleDocs = obj.Documents.Count > 1;
            var editable = obj.CanWrite && (!current.Fixed || current.Id == editingFixedId);
            foreach (var row in obj.Candidates)
            {
                token.ThrowIfCancellationRequested();
                if (byId.TryGetValue(row.PositionId, out var line))
                    unmatched.Remove(row.PositionId);
                var label = row.SystemName + (multipleDocs && documentTitles.TryGetValue(row.ContractId, out var title)
                    ? $" · {title}" : "");
                rows.Add(BuildPreviewRow(row,line,current,editable,label,
                    line is not null && quantityRows?.Contains(row.PositionId)==true));
            }
            // Historical lines remain visible even if the current
            // issuable query no longer contains their positions.
            if (unmatched.Count > 0)
            {
                foreach (var line in lines.Where(l => unmatched.Contains(l.PositionId)))
                {
                    token.ThrowIfCancellationRequested();
                    rows.Add(new ShipmentPreviewRow
                    {
                        ContractId = line.ContractId, PositionId = line.PositionId, Name = line.Name, Unit = line.Unit,
                        SystemLabel = "Прочие строки ведомости", ByEstimate = Num(line.QtyByKp),
                        Qty = Num(line.Qty), IssuedTotal = Num(line.Issued - (current.Fixed ? line.Qty : 0m)),
                        InShipment = true, CanChange = false,
                    });
                }
            }
        }
        var counts = CountShipmentRows(rows, token);
        token.ThrowIfCancellationRequested();
        return new ShipmentSnapshot(obj, current?.Id ?? 0, rows, lineCount, counts);
    }

    private ObjectSnapshot ReadObjectSnapshot(Microsoft.Data.SqlClient.SqlConnection conn, string revision,
        bool canWrite, CancellationToken token, Microsoft.Data.SqlClient.SqlTransaction? transaction = null)
    {
        var shipments = SqlServerShipments.ShipmentsOf(conn, _objectId, token: token, transaction: transaction);
        // Avoid scanning the entire object when no shipment exists yet.
        var (documents, candidates) = shipments.Count == 0
            ? (new List<SqlServerShipments.ShipmentDocument>(), new List<SqlServerShipments.IssuableRow>())
            : SqlServerShipments.ReadObjectCandidates(conn, _objectId, token, transaction);
        token.ThrowIfCancellationRequested();
        return new ObjectSnapshot(revision, canWrite, shipments, documents, candidates,
            documents.ToDictionary(d => d.Id, d => d.Title));
    }

    private async Task ReloadAsync(bool preserveStatus = false, long? requestedId = null,
        bool reuseObject = false, bool allowUnchanged = false, bool requiredReadback = true, bool discardHeaderDraft = false)
    {
        if (!IsLoaded || _building || _bindingOrdinaryScopedShipment) return;
        if (!requiredReadback && (HasShipmentGridEdit() || _scopedNonce is not null && !discardHeaderDraft && HasHeaderDraft())) return;
        // Never finish a live cell to unblock a mandatory receipt. A completed
        // cell can leave an idle WPF row transaction; settle only that row.
        if (requiredReadback && HasShipmentGridEdit())
        {
            var pendingBefore = _shipmentReadback;
            var attachmentBefore = _attachmentGeneration;
            var loadBefore = _loadGeneration;
            var selectionBefore = _shipmentSelectionGeneration;
            if (_quantityEditSnapshot is not null || GridEditInteraction.EditingCellContent(LinesGrid) is not null ||
                !GridEditInteraction.FinishIdleRowEdit(LinesGrid) || HasShipmentGridEdit())
            {
                _needsReloadAfterAttach = true;
                SetStatus("Завершите редактирование строки и обновите ведомость. Не повторяйте подтверждённую запись.");
                return;
            }
            if (!IsLoaded || _building || attachmentBefore != _attachmentGeneration || loadBefore != _loadGeneration ||
                selectionBefore != _shipmentSelectionGeneration || !ReferenceEquals(pendingBefore, _shipmentReadback)) return;
        }
        CancelScopedShipmentPoll();
        if (!ReadAdmissionCurrent)
        {
            _objectSnapshot = null;
            _snapshotCanWrite = false;
            _revision = "";
            _shipmentSnapshotMayReuse = false;
            NewShipmentButton.IsEnabled = false;
            IsEnabled = false;
            SetStatus("Выдача пока не поддерживается в этом режиме.");
            return;
        }
        var readback = _shipmentReadback;
        var readbackSelectionGeneration = _shipmentSelectionGeneration;
        var receiptVisibility = _receiptVisibilityGeneration;
        bool ReceiptVisitCurrent() => readback is null || (IsVisible &&
            receiptVisibility == _receiptVisibilityGeneration && ReferenceEquals(readback, _shipmentReadback));
        var targetId = readback?.ShipmentId ?? requestedId ?? _resumeShipmentId ?? _shipmentId;
        if (!IsVisible && (!requiredReadback || readback is not null))
        {
            _resumeShipmentId = targetId;
            _needsReloadAfterAttach = true;
            return;
        }
        _resumeShipmentId = null;
        _activeShipmentReadId = targetId;
        // The default protects the existing post-write readback path.
        using var cancellation = requiredReadback ? null : new CancellationTokenSource();
        _ordinaryShipmentCancellation = cancellation;
        var token = cancellation?.Token ?? CancellationToken.None;
        var generation = ++_loadGeneration;
        var attachment = _attachmentGeneration;
        var previousMessage = FooterText.Text;
        var gridState = targetId == _shipmentId && HasPublishedShipment ? CaptureGridState() : null;
        var nonce = _scopedNonce;
        var displayed = _scopedShipmentCursor;
        var editingFixedId = _editingFixedId;
        var cached = readback is null && (reuseObject || allowUnchanged) ? _objectSnapshot : null;
        var reuseScoped = nonce is not null && allowUnchanged && _shipmentSnapshotMayReuse &&
            !_needsReloadAfterAttach && targetId == _shipmentId && (Current?.Id ?? 0) == targetId;
        var reusableRevision = nonce is null && allowUnchanged && CanReuseShipmentSnapshot(
            _objectSnapshot?.Revision, _revision, _revision, _shipmentId, targetId,
            !_shipmentSnapshotMayReuse || _needsReloadAfterAttach || _quantityBusy ||
            editingFixedId != 0 || (Current?.Id ?? 0) != _shipmentId || HasHeaderDraft() ||
            HasShipmentGridEdit())
            ? _revision : "";
        _shipmentSnapshotMayReuse = false;
        _revision = string.Empty;
        _building = true;
        IsEnabled = false;
        // Do not cancel a queued viewport restoration for a revision-only hit.
        if (reusableRevision.Length == 0) ++_viewportGeneration;
        SetStatus("Загрузка ведомости из SQL Server…");
        var bindingOrdinaryScopedShipment = false;
        var resumeOrdinarySelection = false;
        try
        {
            StartupTrace.Mark("shipment_load_begin");
            var snapshot = nonce is null
                ? await Task.Run(() => ReadSnapshot(targetId, editingFixedId, cached, reusableRevision, token), token)
                : await ReadScopedShipmentAsync(nonce, targetId, displayed, cached, reuseScoped, token);
            if (token.IsCancellationRequested || generation != _loadGeneration ||
                attachment != _attachmentGeneration || !IsLoaded ||
                !IsVisible && (!requiredReadback || readback is not null)) return;
            if (nonce is not null && !ReferenceEquals(displayed, _scopedShipmentCursor)) return;
            if (!ReceiptVisitCurrent()) return;
            if (HasShipmentGridEdit())
            {
                _needsReloadAfterAttach = true;
                SetStatus("Завершите редактирование строки и обновите ведомость.");
                return;
            }
            // Programmatic selection changes still raise events while controls are disabled.
            // Retain the receipt; only a fresh read of its target may settle it.
            if (readback is not null && readbackSelectionGeneration != _shipmentSelectionGeneration) return;
            if (!ReadAdmissionCurrent)
            {
                _snapshotCanWrite = false;
                _objectSnapshot = null;
                NewShipmentButton.IsEnabled = false;
                IsEnabled = false;
                SetStatus("Выдача пока не поддерживается в этом режиме.");
                return;
            }
            // SelectionChanged still advances the generation while the pane is disabled.
            // Retire that successful read before the binder can reselect its older target.
            if (nonce is not null && !requiredReadback && readback is null &&
                readbackSelectionGeneration != _shipmentSelectionGeneration)
            {
                _resumeShipmentId ??= Current?.Id ?? 0;
                _needsReloadAfterAttach = resumeOrdinarySelection = true;
                return;
            }
            if (snapshot is null)
            {
                if (!CanReuseShipmentSnapshot(_objectSnapshot?.Revision, reusableRevision,
                    reusableRevision, _shipmentId, targetId,
                    _needsReloadAfterAttach || _quantityBusy || _editingFixedId != 0 ||
                    (Current?.Id ?? 0) != _shipmentId || HasHeaderDraft() ||
                    HasShipmentGridEdit()))
                {
                    SetStatus("Данные ведомости требуют сверки. Нажмите «Обновить».");
                    return;
                }
                _revision = reusableRevision;
                _shipmentSnapshotMayReuse = true;
                FooterText.Text = previousMessage;
                StartupTrace.Mark("shipment_tab_revision_hit");
                return;
            }
            if (!snapshot.ReusePublished && reusableRevision.Length > 0) ++_viewportGeneration;
            bool CurrentVisitIdentity() => !token.IsCancellationRequested &&
                generation == _loadGeneration && attachment == _attachmentGeneration &&
                IsLoaded && (IsVisible || requiredReadback && readback is null && nonce is null) &&
                ReadAdmissionCurrent && ReceiptVisitCurrent() && !HasShipmentGridEdit();
            bool CurrentVisit() => CurrentVisitIdentity() &&
                ReferenceEquals(displayed, _scopedShipmentCursor);
            _bindingOrdinaryScopedShipment = bindingOrdinaryScopedShipment = nonce is not null && cancellation is not null;
            if (!PublishShipmentSnapshot(snapshot, gridState, targetId, CurrentVisit)) return;
            // A successful publication advances the displayed cursor. Settle only this
            // exact published snapshot, not any later visit or the retired old cursor.
            if (readback is not null && CurrentVisitIdentity() &&
                ReferenceEquals(snapshot.Object, _objectSnapshot) &&
                ReferenceEquals(snapshot.Object.Cursor, _scopedShipmentCursor) &&
                _shipmentId == snapshot.ShipmentId && (Current?.Id ?? 0) == snapshot.ShipmentId &&
                ReferenceEquals(_shipmentReadback, readback))
            {
                if (!readback.Committed)
                    SetStatus("Результат операции не подтверждён: " + readback.Message +
                        ". Проверьте данные и нажмите «Обновить», чтобы подтвердить сверку.");
                else if (readback.MustMatchTarget && snapshot.ShipmentId != readback.ShipmentId)
                {
                    _pendingScopedShipment = null;
                    SetStatus("SQL-запись подтверждена, но созданная ведомость не найдена. Обновите данные, не повторяйте запись.");
                }
                else if (_pendingScopedShipment is { Result: not null } scopedPending)
                {
                    var matched = VerifyScopedShipmentReadback(scopedPending, snapshot);
                    _pendingScopedShipment = null;
                    _shipmentReadback = null;
                    SetStatus(matched ? readback.Message :
                        "SQL-запись подтверждена, но обратное чтение не подтвердило изменения. Не повторяйте запись.");
                }
                else
                {
                    _shipmentReadback = null;
                    SetStatus(readback.Message);
                }
            }
            else if (snapshot.ReusePublished || (preserveStatus && !string.IsNullOrWhiteSpace(previousMessage)))
                FooterText.Text = previousMessage;
            StartupTrace.Mark("shipment_load_end");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded ||
                !ReceiptVisitCurrent()) return;
            bool ScopedFailureCurrent() => !token.IsCancellationRequested &&
                generation == _loadGeneration && attachment == _attachmentGeneration &&
                IsLoaded && IsVisible && ReadAdmissionCurrent && ReceiptVisitCurrent() &&
                ReferenceEquals(displayed, _scopedShipmentCursor);
            if (nonce is not null && !ScopedFailureCurrent()) return;
            _objectSnapshot = null;
            _snapshotCanWrite = false;
            _revision = "";
            _needsReloadAfterAttach = true;
            // A failed refresh must not clear a live editor or consume a receipt.
            if (HasShipmentGridEdit())
            {
                SetStatus(ShipmentReadbackFailure(readback, ex));
                return;
            }
            _bindingOrdinaryScopedShipment = bindingOrdinaryScopedShipment = nonce is not null && cancellation is not null;
            ClearShipment(ShipmentReadbackFailure(readback, ex), nonce is null ? null : ScopedFailureCurrent);
            if (nonce is not null && !ScopedFailureCurrent()) return;
            _shipmentId = targetId;
            NewShipmentButton.IsEnabled = false;
            StartupTrace.Mark("shipment_load_failed");
        }
        finally
        {
            if (ReferenceEquals(_ordinaryShipmentCancellation, cancellation)) _ordinaryShipmentCancellation = null;
            if (bindingOrdinaryScopedShipment) _bindingOrdinaryScopedShipment = false;
            if (generation == _loadGeneration || bindingOrdinaryScopedShipment)
            {
                _building = false;
                if (!_quantityBusy) IsEnabled = ReadAdmissionCurrent;
                RefreshScopedDraftAddButton();
            }
            if (resumeOrdinarySelection && generation == _loadGeneration &&
                attachment == _attachmentGeneration && _shipmentReadback is null)
                ResumeShipmentReadIfNeeded();
            if (bindingOrdinaryScopedShipment)
            {
                if (token.IsCancellationRequested) ResumeShipmentReadIfNeeded();
            }
        }
    }

    private bool PublishShipmentSnapshot(ShipmentSnapshot snapshot, GridState? gridState, long targetId,
        Func<bool>? scopedVisitCurrent)
    {
        bool CurrentVisit() => !HasShipmentGridEdit() && (scopedVisitCurrent?.Invoke() ?? true);
        void RequireCurrentSnapshot()
        {
            if (_scopedLiveCursor is not null &&
                snapshot.Object.Cursor?.IsCompletedContinuationOf(RequireShipmentLiveCursor()) != true)
                throw new SqlWriteDependencyException("Снимок выдачи устарел. Требуется сверка S-01.");
        }
        bool CurrentSnapshot()
        {
            if (!CurrentVisit()) return false;
            RequireCurrentSnapshot();
            return true;
        }
        if (!CurrentSnapshot()) return false;
        if (_scopedNonce is not null &&
            (snapshot.Object.Cursor is not { IsPartial: false } incoming ||
             !incoming.IsCompletedContinuationOf(_scopedShipmentCursor) ||
             snapshot.Object.Day != DateTime.Today))
            throw new SqlWriteDependencyException("Снимок выдачи устарел. Требуется сверка S-01.");

        if (!snapshot.ReusePublished)
        {
            // Invalidate the old read admission before binding a changed
            // projection. Advance revision/journal only after the bind succeeds.
            _needsReloadAfterAttach = true;
            _shipmentSnapshotMayReuse = false;
            ExportExcelButton.IsEnabled = ExportPdfButton.IsEnabled = false;
            if (!CurrentSnapshot()) return false;
            _snapshotCanWrite = snapshot.Object.CanWrite;
            if (_scopedNonce is null ? !_snapshotCanWrite :
                !ScopedKindEnabled(snapshot.Object, SqlServerShipments.OwnedShipmentHeader.FixtureKind))
                _editingFixedId = 0;
            _shipments = snapshot.Object.Shipments.ToList();
            if (!ShipmentCombo.Items.OfType<ShipmentItem>().Select(i => i.Info).SequenceEqual(_shipments))
            {
                ShipmentCombo.Items.Clear();
                foreach (var sh in _shipments)
                {
                    if (!CurrentSnapshot()) return false;
                    ShipmentCombo.Items.Add(new ShipmentItem(sh.Id, sh));
                }
            }
            if (!CurrentSnapshot()) return false;
            ShipmentCombo.SelectedIndex = _shipments.FindIndex(s => s.Id == snapshot.ShipmentId);
            if (!CurrentVisit()) return false;
        }
        var selectionGeneration = _shipmentSelectionGeneration;
        bool CurrentBind()
        {
            var current = CurrentVisit() && (scopedVisitCurrent is null ||
                (selectionGeneration == _shipmentSelectionGeneration && (Current?.Id ?? 0) == snapshot.ShipmentId));
            if (current) RequireCurrentSnapshot();
            return current;
        }
        if (!CurrentBind()) return false;
        if (!snapshot.ReusePublished)
        {
            if (Current is not null)
                ApplyShipment(snapshot, snapshot.ShipmentId == targetId ? gridState : null, CurrentBind);
            else
                ClearShipment(_scopedNonce is null || ScopedKindEnabled(snapshot.Object,
                    SqlServerShipments.OwnedShipmentCreate.FixtureKind)
                    ? "Ведомостей пока нет — создайте «+ Ведомость»."
                    : "Ведомостей пока нет. Создание в S-01 не допущено.", CurrentBind);
        }
        // WPF selection and binding can synchronously retire this visit.
        // Never admit the old projection or advance its journal in that case.
        if (!CurrentBind()) return false;
        NewShipmentButton.IsEnabled = _snapshotCanWrite;
        if (!CurrentBind()) return false;
        _objectSnapshot = snapshot.Object;
        if (_scopedNonce is not null) RefreshScopedShipmentPermissions();
        if (!snapshot.ReusePublished)
        {
            _scopedPublishedPrintLines = snapshot.PrintLines;
            _publishedScopedFix=snapshot.FixState;
        }
        if (snapshot.Object.Cursor is { } cursor) _scopedShipmentCursor = cursor;
        _revision = snapshot.Object.Revision;
        _shipmentSnapshotMayReuse = true;
        _needsReloadAfterAttach = false;
        _resumeShipmentId = null;
        return true;
    }
}
