using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // This command is a document-wide supplier request, not a write of the
    // selected material cell. Selection only suggests the initial supplier.
    private bool ScopedMaterialsRequestReady => _estimate is { } estimate &&
        ScopedEstimateReady(estimate) && _visibleEstimateMode == "materials" &&
        !_materialsBusy && !_materialsLoading && !_materialsSearchDirty &&
        !_materialsViewProjection.IsPending && !_materialsProjection.IsPending &&
        !_materialsSearchProjection.IsPending && _costTabSavingMode is null &&
        !HasGridEdit(MaterialsGrid) && _materialsData is not null &&
        _materialsRevision.Length != 0 && _materialsRevision == _serverRevision &&
        _scopedMaterialsCursor is { IsPartial: false } displayed &&
        _scopedCursor is { IsPartial: false } owner &&
        displayed.IsCompletedContinuationOf(owner);

    private async Task OpenScopedMaterialsRequestAsync(string? componentSupplier = null, Func<bool>? componentOwner = null)
    {
        if (!ScopedMaterialsRequestReady || _estimate is not { } estimate ||
            _scopedReadNonce is not { } nonce || _scopedMaterialsCursor is not { } displayed ||
            _scopedCursor is not { } owner || MaterialsGrid is not { } grid)
        {
            SetStatus("Обновите материалы перед формированием заявки S-01.", true);
            return;
        }
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var revision = _materialsRevision;
        var visit = _materialsFeedVisit;
        var version = _materialsLoadVersion;
        var data = _materialsData;
        var window = Window.GetWindow(this);
        SqlWriteFeedCursor? CurrentFloor() => ProcurementRequestPlanner.CompleteReportFloor(
            ProcurementRequestPlanner.CompleteReportFloor(displayed, _materialsFeedObserved ?? _scopedMaterialsCursor),
            _scopedFeedCursor ?? _scopedCursor);
        if (window is not { IsLoaded: true } || CurrentFloor() is not { } floor) return;
        var supplier = componentSupplier ?? ((GridSelectionScope.ContainsCell(grid, grid.CurrentCell)
            ? grid.CurrentCell.Item : null) as MaterialsRow)?.Supplier ?? "";

        // The modal dispatcher can process reloads and tab switches.
        // Never authorize marking against a replacement view or cursor.
        bool OwnerCurrent() => ReferenceEquals(estimate, _estimate) && !_detached && IsLoaded && IsVisible &&
            IsEnabled && MaterialsPanel.IsVisible && _visibleEstimateMode == "materials" &&
            !_materialsLoading && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending &&
            _costTabSavingMode is null && !HasGridEdit(MaterialsGrid) &&
            revision == _materialsRevision && revision == _serverRevision &&
            contract == _contractId && connection == _sqlConnectionString && nonce == _scopedReadNonce &&
            visit == _materialsFeedVisit && version == _materialsLoadVersion &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(displayed, _scopedMaterialsCursor) &&
            ReferenceEquals(data, _materialsData) && componentOwner?.Invoke() != false &&
            ReferenceEquals(window, Window.GetWindow(this)) && window.IsLoaded &&
            CurrentFloor()?.IsCompletedContinuationOf(floor) == true;
        bool Current() => ScopedEstimateReady(estimate) && OwnerCurrent();

        _materialsBusy = true;
        var viewSession = _scopedSession;
        bool SamePage() => !_detached && IsLoaded && IsVisible && MaterialsPanel.IsVisible &&
            _visibleEstimateMode == "materials" && _materialsFeedVisit == visit && _contractId == contract &&
            _scopedSession == viewSession && _scopedReadNonce == nonce && _sqlConnectionString == connection &&
            ReferenceEquals(window, Window.GetWindow(this));
        SavedMaterialsRequest? result = null;
        try
        {
            SetStatus("Готовится заявка поставщику…", false);
            var snapshot = await Task.Run(() => ProcurementRequestPlanner.ReadOwnedReportOnWorker(
                connection, nonce, contract, ProcurementRequestPlanner.ReportKind.Supplier, floor,
                captureRequestOriginals: true));
            if (!Current() ||
                !ProcurementRequestPlanner.SupplierWorkbookOwnerCurrent(snapshot, _objectId, CurrentFloor())) return;
            var dialog = new ProcurementRequestDialog(snapshot.Document, snapshot.Rows, snapshot.Children,
                snapshot.Number, supplier)
            {
                Owner = window,
                ScopedPublication = new(connection, nonce, snapshot, Current, CurrentFloor),
                PrepareMarking = (selectedSupplier, onlyNew, marked, number) =>
                {
                    if (!Current() || estimate.Locked || snapshot.RequestBasis is not { } basis ||
                        basis.ContractId != contract || !basis.Cursor.IsCompletedContinuationOf(displayed))
                        throw new SqlWriteDependencyException("Изменился контекст заявки или документ заблокирован.");
                    var session = _scopedSession;
                    return Task.Run(() =>
                    {
                        var rows = ProcurementRequestPlanner.RequireMarkedRequestRows(snapshot, selectedSupplier, onlyNew, marked);
                        var command = SqlProcurementFieldCommand.CreateOwnedSupplierRequest(nonce, basis, rows,
                            Guid.NewGuid(), session, Guid.NewGuid(), number);
                        return SqlWriteExecutor.Prepare(command.Intent, command);
                    });
                }
            };
            if (!Current()) return;
            if (componentSupplier is not null && !string.Equals(dialog.Supplier, componentSupplier, StringComparison.Ordinal))
            {
                SetStatus("Для поставщика комплектующей нет строк заявки в этом КП.", true);
                return;
            }
            if (dialog.ShowDialog() != true || !dialog.FileSaved) return;
            if (!SamePage()) return; // the file is real, but this page no longer owns the notice
            result = BeginSavedMaterialsRequest(dialog.RequestNumber, SamePage);
            SetStatus("Excel сохранён.", false);
            if (dialog.MarkedIds.Count == 0)
            {
                result.WithoutMark();
                return;
            }
            if (!Current() || estimate.Locked || dialog.PreparedMarking is not { } prepared ||
                prepared.Adapter is not SqlProcurementFieldCommand command)
                throw new SqlWriteDependencyException("Изменился контекст заявки или документ заблокирован.");
            if (command.Intent.Changes.All(c => c.Expected.Equals(c.Desired)))
            {
                result.AlreadyMarked();
                return;
            }

            // Reuse the estimate owner's FIFO, journal reconciliation, recovery,
            // readback and history. No detached procurement owner or legacy save.
            _materialsBusy = false;
            await SubmitScopedEstimateAsync(prepared,
                "Excel сохранён; отметка заявки", "order_ref", dialog.RequestNumber,
                recoveryPositions: command.PositionIds.ToArray(),
                ownerBeforeAdmission: () => !estimate.Locked && OwnerCurrent(),
                displayAccepted: result.Admitted, cellOutcome: result.Observe, writeSettled: result.Settled);
        }
        catch (Exception ex)
        {
            result?.Interrupted();
            if (SamePage())
                SetStatus((result is not null ? "Excel сохранён. " : "Ошибка заявки: ") + ex.Message, true);
        }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }
    // The exported file and the write are distinct facts. This stamp is display-only:
    // it has no admission, history, file deletion or SQL retry path.
    private EstimateOperationStatus? _materialsRequestStamp;

    internal SavedMaterialsRequest BeginSavedMaterialsRequest(string number, Func<bool> owns)
    {
        ClearMaterialsRequestNotice();
        _materialsRequestStamp = new(EstimateOperationNotice, owns);
        MaterialsPanel.IsVisibleChanged += RequestPanelVisibilityChanged;
        Unloaded += RequestPageUnloaded;
        _materialsRequestStamp.Show("Excel сохранён");
        return new(_materialsRequestStamp, number);
    }

    private void RequestPanelVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (!MaterialsPanel.IsVisible) ClearMaterialsRequestNotice();
    }
    private void RequestPageUnloaded(object sender, RoutedEventArgs args) => ClearMaterialsRequestNotice();
    private void ClearMaterialsRequestNotice()
    {
        MaterialsPanel.IsVisibleChanged -= RequestPanelVisibilityChanged;
        Unloaded -= RequestPageUnloaded;
        _materialsRequestStamp?.Dispose();
        _materialsRequestStamp = null;
    }

    internal sealed class SavedMaterialsRequest(EstimateOperationStatus stamp, string number)
    {
        private bool admitted, settled;
        private void Show(string state) => stamp.Show("Excel сохранён · " + state);
        internal void WithoutMark() => Show("без отметки в SQL");
        internal void AlreadyMarked() => Show($"№{number} уже указан");
        internal void Admitted() { admitted = true; Show($"№{number}: ждём SQL"); }
        internal void Observe(PendingCellOutcome outcome)
        {
            if (!settled && outcome == PendingCellOutcome.Uncertain) Show($"№{number}: идёт сверка SQL");
        }
        internal void Settled(PendingCellOutcome outcome)
        {
            settled = true;
            Show(outcome switch
            {
                PendingCellOutcome.Confirmed => $"№{number}: SQL подтвердил",
                PendingCellOutcome.Rejected when admitted => $"№{number}: отметка отклонена",
                PendingCellOutcome.Rejected => $"№{number}: отметка не отправлена",
                _ => $"№{number}: исход SQL неизвестен"
            });
        }
        internal void Interrupted()
        {
            if (!settled) Settled(admitted ? PendingCellOutcome.Uncertain : PendingCellOutcome.Rejected);
        }
    }
}
