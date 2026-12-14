using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ShipmentsPane
{
    private CancellationTokenSource? _ordinaryShipmentCancellation;
    private long _activeShipmentReadId;
    private long? _resumeShipmentId;

    private void CancelOrdinaryShipmentRead()
    {
        if (_quantityBusy || _ordinaryShipmentCancellation is not { } cancellation) return;
        _ordinaryShipmentCancellation = null;
        _resumeShipmentId = _activeShipmentReadId;
        _needsReloadAfterAttach = true;
        ++_loadGeneration;
        _building = false;
        IsEnabled = ReadAdmissionCurrent;
        cancellation.Cancel();
    }

    private void ResumeShipmentReadIfNeeded()
    {
        if (!IsLoaded || !IsVisible || _quantityBusy || _building || !_needsReloadAfterAttach) return;
        _ = ReloadAsync(requestedId: _resumeShipmentId, reuseObject: true, requiredReadback: false);
    }

    private sealed record ObjectSnapshot(string Revision, bool CanWrite,
        List<SqlServerShipments.ShipmentInfo> Shipments,
        List<SqlServerShipments.ShipmentDocument> Documents,
        List<SqlServerShipments.IssuableRow> Candidates,
        IReadOnlyDictionary<long, string> DocumentTitles, SqlWriteFeedCursor? Cursor = null,
        IReadOnlySet<string>? EnabledKinds = null, DateTime? Day = null);

    private sealed record ShipmentSnapshot(ObjectSnapshot Object, long ShipmentId,
        List<ShipmentPreviewRow> Rows, int LineCount, ShipmentSummaryCounts Counts);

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

    private ShipmentSnapshot ReadScopedSnapshot(string nonce, long requestedId, SqlWriteFeedCursor? displayed,
        ObjectSnapshot? cached, CancellationToken token)
    {
        var data = SqlFeedSnapshot.RunOwnedSchema32OnWorker(_connectionString, nonce, (conn, tx, ct) =>
        {
            var day = DateTime.Today;
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                probeCursor: cached?.Day == day ? cached.Cursor : null, probeKinds: cached?.EnabledKinds);
            if (displayed is not null)
                SqlWorkspaceStartupAdmission.RequireEpoch(displayed.ProtocolEpoch, checkpoint.Cursor.ProtocolEpoch);
            // Reuse object-wide candidates only after proving the whole feed
            // window unchanged. Selected shipment lines still come from this tx.
            var reuse = cached is not null && checkpoint.Unchanged &&
                (displayed is null || checkpoint.Cursor.IsCompletedContinuationOf(displayed));
            var obj = (reuse ? cached! : ReadObjectSnapshot(conn, "", false, ct, tx)) with
            { Cursor = checkpoint.Cursor, EnabledKinds = checkpoint.EnabledKinds, Day = day };
            var current = obj.Shipments.FirstOrDefault(s => s.Id == requestedId) ?? obj.Shipments.LastOrDefault();
            var lines = current is null ? new List<SqlServerShipments.ShipmentLineRow>() :
                SqlServerShipments.LinesOf(conn, current.Id, token: ct, transaction: tx);
            if (DateTime.Today != day)
                throw new InvalidOperationException("Дата изменилась во время загрузки ведомости.");
            return (Object: obj, Current: current, Lines: lines);
        }, token);
        return BuildShipmentSnapshot(data.Object, data.Current, data.Lines, 0, token);
    }

    private static ShipmentSnapshot BuildShipmentSnapshot(ObjectSnapshot obj,
        SqlServerShipments.ShipmentInfo? current, List<SqlServerShipments.ShipmentLineRow> lines,
        long editingFixedId, CancellationToken token)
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
                rows.Add(BuildPreviewRow(row, line, current, editable, label));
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
        var documents = shipments.Count == 0 ? new List<SqlServerShipments.ShipmentDocument>() :
            SqlServerShipments.DocumentsOf(conn, _objectId, token, transaction);
        var candidates = shipments.Count == 0 ? new List<SqlServerShipments.IssuableRow>() :
            SqlServerShipments.IssuableRows(conn, _objectId, token: token, transaction: transaction);
        token.ThrowIfCancellationRequested();
        return new ObjectSnapshot(revision, canWrite, shipments, documents, candidates,
            documents.ToDictionary(d => d.Id, d => d.Title));
    }

    private async Task ReloadAsync(bool preserveStatus = false, long? requestedId = null,
        bool reuseObject = false, bool allowUnchanged = false, bool requiredReadback = true)
    {
        if (!IsLoaded || _building) return;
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
        var targetId = requestedId ?? _resumeShipmentId ?? _shipmentId;
        if (!requiredReadback && !IsVisible)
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
        var previousMessage = FooterText.Text;
        var gridState = targetId == _shipmentId && HasPublishedShipment ? CaptureGridState() : null;
        var nonce = _scopedNonce;
        var displayed = _objectSnapshot?.Cursor;
        var editingFixedId = _editingFixedId;
        var cached = reuseObject || allowUnchanged ? _objectSnapshot : null;
        var reusableRevision = nonce is null && allowUnchanged && CanReuseShipmentSnapshot(
            _objectSnapshot?.Revision, _revision, _revision, _shipmentId, targetId,
            !_shipmentSnapshotMayReuse || _needsReloadAfterAttach || _quantityBusy ||
            editingFixedId != 0 || (Current?.Id ?? 0) != _shipmentId || HasHeaderDraft() ||
            LinesGrid.ItemsSource is ListCollectionView { IsEditingItem: true })
            ? _revision : "";
        _shipmentSnapshotMayReuse = false;
        _revision = string.Empty;
        _building = true;
        IsEnabled = false;
        // Do not cancel a queued viewport restoration for a revision-only hit.
        if (reusableRevision.Length == 0) ++_viewportGeneration;
        SetStatus("Загрузка ведомости из SQL Server…");
        try
        {
            StartupTrace.Mark("shipment_load_begin");
            var snapshot = await Task.Run(() => nonce is null
                ? ReadSnapshot(targetId, editingFixedId, cached, reusableRevision, token)
                : ReadScopedSnapshot(nonce, targetId, displayed, cached, token), token);
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            if (!ReadAdmissionCurrent)
            {
                _snapshotCanWrite = false;
                _objectSnapshot = null;
                NewShipmentButton.IsEnabled = false;
                IsEnabled = false;
                SetStatus("Выдача пока не поддерживается в этом режиме.");
                return;
            }
            if (snapshot is null)
            {
                if (!CanReuseShipmentSnapshot(_objectSnapshot?.Revision, reusableRevision,
                    reusableRevision, _shipmentId, targetId,
                    _needsReloadAfterAttach || _quantityBusy || _editingFixedId != 0 ||
                    (Current?.Id ?? 0) != _shipmentId || HasHeaderDraft() ||
                    LinesGrid.ItemsSource is ListCollectionView { IsEditingItem: true }))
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
            if (reusableRevision.Length > 0) ++_viewportGeneration;
            _snapshotCanWrite = snapshot.Object.CanWrite;
            if (!_snapshotCanWrite) _editingFixedId = 0;
            _shipments = snapshot.Object.Shipments.ToList();
            if (!ShipmentCombo.Items.OfType<ShipmentItem>().Select(i => i.Info).SequenceEqual(_shipments))
            {
                ShipmentCombo.Items.Clear();
                foreach (var sh in _shipments)
                    ShipmentCombo.Items.Add(new ShipmentItem(sh.Id, sh));
            }
            ShipmentCombo.SelectedIndex = _shipments.FindIndex(s => s.Id == snapshot.ShipmentId);
            if (Current is not null)
                ApplyShipment(snapshot, snapshot.ShipmentId == targetId ? gridState : null);
            else
                ClearShipment(nonce is null ? "Ведомостей пока нет — создайте «+ Ведомость»." :
                    "Ведомостей пока нет. Создание в S-01 ещё не подключено.");
            _objectSnapshot = snapshot.Object;
            _revision = snapshot.Object.Revision;
            _shipmentSnapshotMayReuse = true;
            _needsReloadAfterAttach = false;
            NewShipmentButton.IsEnabled = _snapshotCanWrite;
            if (preserveStatus && !string.IsNullOrWhiteSpace(previousMessage))
                FooterText.Text = previousMessage;
            StartupTrace.Mark("shipment_load_end");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            _objectSnapshot = null;
            _snapshotCanWrite = false;
            _revision = "";
            ClearShipment("Не удалось загрузить выдачу: " + ex.Message + " · Нажмите «Обновить».");
            // Retain requested ID for retry; never leave old rows under a new header.
            _shipmentId = targetId;
            NewShipmentButton.IsEnabled = false;
            StartupTrace.Mark("shipment_load_failed");
        }
        finally
        {
            if (ReferenceEquals(_ordinaryShipmentCancellation, cancellation)) _ordinaryShipmentCancellation = null;
            if (generation == _loadGeneration)
            {
                _building = false;
                if (!_quantityBusy) IsEnabled = ReadAdmissionCurrent;
            }
        }
    }

}
