using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool HasScopedCatalogInsertCapability =>
        _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true &&
        _scopedPositionInsertOriginals?.Values.Any(section => section.RequiresProtectedIdentity) == true;

    private async Task OpenScopedCatalogFromEstimateAsync()
    {
        if (!CanOpenScopedCatalogFromEstimate() || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial:false } displayed || Window.GetWindow(this) is not MainWindow shell)
        {
            SetStatus(ScopedCatalogInsertUnavailable,true);
            return;
        }

        var connection=_sqlConnectionString;
        var visit=_scopedEstimateVisit;
        var contract=_contractId;
        var objectId=_objectId;
        var document=_doc;
        var estimate=_estimate;
        var session=_scopedSession;
        var anchor=EstimateGrid.SelectedItem as EditableEstimateRow;
        var source=anchor?.Source;
        var originals=_scopedPositionInsertOriginals;
        SqlRootPositionInsertCommand.Original? section=null;
        if (anchor is { IsVirtual:false } && (anchor.IsSystem || anchor is { IsSub:false, IsAreaSummary:false } && !anchor.Source.OutOfKp) &&
            CanStartScopedPositionInsert(anchor) && originals?.TryGetValue(anchor.Source.SystemId,out var candidate)==true &&
            candidate.RequiresProtectedIdentity)
            section=candidate;
        long? after=anchor is { IsSystem:false } ? anchor.Id : null;

        bool Current() => CanOpenScopedCatalogFromEstimate() && ReferenceEquals(Window.GetWindow(this),shell) &&
            visit==_scopedEstimateVisit && nonce==_scopedReadNonce && connection==_sqlConnectionString &&
            contract==_contractId && objectId==_objectId && ReferenceEquals(document,_doc) &&
            _scopedCursor is { IsPartial:false } live && live.IsCompletedContinuationOf(displayed);
        bool SameInsertOwner() => Current() && section is not null && anchor is not null &&
            ReferenceEquals(estimate,_estimate) && ReferenceEquals(originals,_scopedPositionInsertOriginals) &&
            ReferenceEquals(source,anchor.Source) && session==_scopedSession && _scopedStructureIdentity==section.Identity &&
            ReferenceEquals(EstimateGrid.SelectedItem,anchor) && ReferenceEquals(EstimateGrid.CurrentItem,anchor) &&
            EstimateGrid.SelectedItems.Count==1 && CommandSelectionCurrent([anchor]);
        bool BeforeAdmission() => SameInsertOwner() && IsEnabled && IsVisible &&
            !_serverConflict && _publishedEstimateRevision==_serverRevision &&
            !_inlineStagesOn && EstimateWriteStateCurrent() && ScopedOrderViewReady &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind)==true;
        if (!Current()) return;

        try
        {
            var canPick=section is not null && SameInsertOwner();
            var catalog=new CatalogWindow(connection,nonce,canPick ? SameInsertOwner : Current,displayed,
                () => (canPick ? SameInsertOwner() : Current()) ? _scopedCursor : null,
                readOnlyHint:canPick ? "Выберите одну позицию и количество. Цены будут проверены перед вставкой." :
                    "Только просмотр. Для вставки выберите обычную строку или раздел с защищённым сохранением.",
                pickOneForEstimate:canPick)
            {
                Owner=shell,
                Title=canPick ? "Добавить из справочника" : "Из справочника — просмотр"
            };
            if (catalog.ShowDialog()!=true || catalog.EstimatePick is not { } choice || section is null ||
                !SameInsertOwner() || !CanStartScopedPositionInsert(anchor)) return;

            // This is the exact ID returned by the scoped page, not a match
            // by visible text. Show native values before the deliberate write.
            var pick=await SqlRootPositionInsertCommand.CaptureCatalogPickAsync(connection,nonce,section,choice.Item.Id,choice.Cursor);
            if (!SameInsertOwner() || !CanStartScopedPositionInsert(anchor)) return;
            if (!string.Equals(pick.Name,choice.Item.Name,StringComparison.Ordinal) ||
                !string.Equals(pick.Unit,choice.Item.Unit,StringComparison.Ordinal) ||
                Convert.ToDecimal(pick.Price.Value)!=choice.Item.Price ||
                Convert.ToDecimal(pick.PurchasePrice.Value)!=choice.Item.PurchasePrice)
                throw new SqlWriteDependencyException("Позиция или цены изменились. Откройте справочник снова.");

            var prepared=await Task.Run(() =>
            {
                var command=SqlRootPositionInsertCommand.CreateOwnedCatalogRoot(nonce,section,pick,choice.Quantity,
                    Guid.NewGuid(),session,after);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            if (!SameInsertOwner() || !CanStartScopedPositionInsert(anchor)) return;
            var price=Money.Format(Convert.ToDecimal(pick.Price.Value));
            var purchase=pick.PurchasePrice.Value is null ? "не указана" : Money.Format(Convert.ToDecimal(pick.PurchasePrice.Value));
            if (MessageBox.Show(shell,$"Добавить «{pick.Name}», {choice.Quantity:G} {pick.Unit}?\nЦена: {price}. Закупка: {purchase}.",
                "Из справочника",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return;
            if (!SameInsertOwner() || !CanStartScopedPositionInsert(anchor)) return;
            await SubmitScopedEstimateAsync(prepared,"Добавление из справочника","root_position_creation",pick.Name,
                ownerBeforeAdmission:BeforeAdmission);
        }
        catch (Exception ex) { if (Current()) SetStatus(ex.Message,true); }
    }
}
