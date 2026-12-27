using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One page-local, diagnostic-only notice; it owns neither the editor nor
    // the writer. Use the existing operation stamp without displacing another
    // command's status, and retire only this exact selected-cell explanation.
    private sealed record DerivedCostRefusal(DataGrid Grid, object Row, EstimateOperationStatus Stamp, Func<bool> Current);
    private DerivedCostRefusal? _derivedCostRefusal;

    private const string DerivedPurchaseRefusalMessage = "Плановую цену закупки составной позиции м² меняйте в «Смете» после завершения сохранения.";

    // This is a direction to an existing Estimate editor, not permission to
    // write. Keep it specific to the proved ordinary company area family.
    private bool DerivedPurchaseRoute(SqlEstimateIdentityOriginal native, SqlEstimateIdentityOriginal.Row root, long position,
        long system, string name, string unit) =>
        !_serverConflict && _doc is { Kind: "kp", CompanyId: > 0, Locked: false, IsStage: false, StageRest: false,
            IsKpArchived: false, BaseContractId: null, LegalIdentity.AgreementId: null } &&
        native.EstimateCells && native.Owner is { Kind: "kp", Locked: false, StageOf: null, BaseContractId: null, AgreementId: null } &&
        native.Owner.ContractId == _contractId && native.Owner.ObjectId == _objectId && native.Owner.CompanyId == _doc.CompanyId &&
        native.HasChildren(position) && root is { Parent: null, StageSource: null, SourceOwner: null, Outside: false } &&
        SqlEstimateIdentityOriginal.Summary(root) && root.Id == position && root.System == system &&
        root.Name.MatchesNative(name) && root.Unit.MatchesNative(unit);

    private void ExplainDerivedCostRefusal(object sender, DataGridBeginningEditEventArgs e)
    {
        if (!e.Cancel || sender is not DataGrid grid || !ReferenceEquals(grid, MaterialsGrid) ||
            ScopedMaterialsField(e.Column.Header?.ToString() ?? "") is not ("name" or "purchase_price") ||
            e.Row.Item is not MaterialsRow { IsGroup: false, IsSub: false, IsSystemHeader: false, IsWork: false,
                Source: { ParentId: null, IsAreaSummary: true, Work: false } source } row ||
            row.PositionId <= 0 || source.Id != row.PositionId ||
            !ReferenceEquals(grid.ItemContainerGenerator.ItemFromContainer(e.Row), row) ||
            !_materialsById.TryGetValue(row.PositionId, out var shown) || !ReferenceEquals(shown, source) ||
            _doc is not { Kind: "kp", Locked: false, IsStage: false, StageRest: false, IsKpArchived: false,
                BaseContractId: null, LegalIdentity.AgreementId: null } || _estimate is not { Locked: false } document ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not { IsPartial: false } parent ||
            !ReferenceEquals(_scopedIdentityCursor, parent) || _scopedEstimateIdentity is not { } native ||
            native.Nonce != nonce || native.Owner.ContractId != _contractId || native.Owner.ObjectId != _objectId ||
            native.Owner.CompanyId != _doc.CompanyId || native.Owner.ProtocolEpoch != parent.ProtocolEpoch ||
            !native.Rows.TryGetValue(row.PositionId, out var root) || !SqlEstimateIdentityOriginal.Summary(root) ||
            root.Parent is not null || root.StageSource is not null || root.SourceOwner is not null || root.Outside == true ||
            root.System != source.SystemId ||
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            (root.Name.Value as string ?? "") != row.Name || (root.Unit.Value as string ?? "") != row.Unit ||
            _scopedMaterialsCursor is not { IsPartial: false } cursor || !cursor.IsCompletedContinuationOf(parent) ||
            !ReferenceEquals(_materialsFeedBasis, cursor) || _materialsFeedObserved?.IsCompletedContinuationOf(cursor) != true ||
            _materialsData is not { } data || grid.ItemsSource is not { } collection) return;

        var field = ScopedMaterialsField(e.Column.Header?.ToString() ?? "");
        if (field == "name" ? !native.Supports(row.PositionId, "name") :
            row.HasFact || source is not { Fact: null, NativeProcurementId: > 0 } ||
            !DerivedPurchaseRoute(native, root, row.PositionId, source.SystemId, row.Name, row.Unit)) return;

        var column = e.Column;
        var visit = _materialsFeedVisit;
        var revision = _serverRevision;
        bool Current() => !_detached && _visibleEstimateMode == "materials" && _materialsMode == "kp" && MaterialsPanel.IsVisible &&
            grid.IsVisible && ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(grid.ItemsSource, collection) &&
            ReferenceEquals(grid.CurrentCell.Item, row) && ReferenceEquals(grid.CurrentCell.Column, column) &&
            ReferenceEquals(row.Source, source) && ReferenceEquals(document, _estimate) && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(native, _scopedEstimateIdentity) && ReferenceEquals(parent, _scopedCursor) &&
            ReferenceEquals(parent, _scopedIdentityCursor) && ReferenceEquals(cursor, _scopedMaterialsCursor) &&
            ReferenceEquals(cursor, _materialsFeedBasis) && nonce == _scopedReadNonce && visit == _materialsFeedVisit &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsProjection.IsPending &&
            !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            revision == _serverRevision && revision == _materialsRevision;
        if (!Current()) return;

        // These fields remain protected in the cost tab and the same native identity
        // has the estimate-side editor. This notice never changes edit admission.
        var message = field == "purchase_price" ? DerivedPurchaseRefusalMessage : "Название м² — в смете";
        ClearDerivedCostRefusal();
        if (!Current() || EstimateOperationNotice.Tag is not null || EstimateOperationNotice.Text.Length != 0) return;
        var stamp = new EstimateOperationStatus(EstimateOperationNotice, Current);
        _derivedCostRefusal = new(grid, row, stamp, Current);
        grid.CurrentCellChanged += DerivedCostRefusalCellChanged;
        grid.UnloadingRow += DerivedCostRefusalRowUnloading;
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(DerivedCostRefusalScrolled), true);
        grid.IsVisibleChanged += DerivedCostRefusalVisibilityChanged;
        grid.Unloaded += DerivedCostRefusalUnloaded;
        // Observe owner replacement only while a notice is actually displayed;
        // ordinary accepted inputs install no handlers or extra publication work.
        grid.LayoutUpdated += DerivedCostRefusalCellChanged;
        stamp.Show(message);
        if (!ReferenceEquals(EstimateOperationNotice.Tag, stamp)) ClearDerivedCostRefusal();
    }

    private void DerivedCostRefusalCellChanged(object? sender, EventArgs e)
    {
        if (_derivedCostRefusal is { } notice && (!notice.Current() ||
            !ReferenceEquals(EstimateOperationNotice.Tag, notice.Stamp))) ClearDerivedCostRefusal();
    }
    private void DerivedCostRefusalRowUnloading(object? sender, DataGridRowEventArgs e)
    {
        if (_derivedCostRefusal is { } notice && ReferenceEquals(e.Row.Item, notice.Row)) ClearDerivedCostRefusal();
    }
    private void DerivedCostRefusalScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || e.VerticalChange != 0) ClearDerivedCostRefusal();
    }
    private void DerivedCostRefusalVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is DataGrid { IsVisible: false }) ClearDerivedCostRefusal();
    }
    private void DerivedCostRefusalUnloaded(object sender, RoutedEventArgs e) => ClearDerivedCostRefusal();
    private void ClearDerivedCostRefusal()
    {
        if (_derivedCostRefusal is not { } notice) return;
        _derivedCostRefusal = null;
        var grid = notice.Grid;
        grid.CurrentCellChanged -= DerivedCostRefusalCellChanged;
        grid.UnloadingRow -= DerivedCostRefusalRowUnloading;
        grid.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(DerivedCostRefusalScrolled));
        grid.IsVisibleChanged -= DerivedCostRefusalVisibilityChanged;
        grid.Unloaded -= DerivedCostRefusalUnloaded;
        grid.LayoutUpdated -= DerivedCostRefusalCellChanged;
        notice.Stamp.Dispose();
    }
}
