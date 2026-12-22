using System.Windows;
using System.Windows.Input;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static readonly RoutedCommand MaterialsCatalogCommand=new();
    private SqlWriteFeedCursor? _catalogIndexCursor;
    private bool _materialsCatalogPreparing;
    private bool CatalogFillReady => !_materialsCatalogPreparing && CatalogOwnerReady;
    private bool CatalogOwnerReady => !MaterialsLocked && ScopedMaterialsRequestReady &&
        _scopedMaterialsCursor is { } cursor && ReferenceEquals(cursor,_catalogIndexCursor) &&
        FinancialBasisCurrent(_scopedMaterialsFinancial,cursor) &&
        _materialsFeedObserved?.IsCompletedContinuationOf(cursor)==true &&
        _materialsFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind)==true;

    // Avoid adding a metadata round trip to the visible opening or to the common
    // Materials reader. A late probe can authorize only this exact publication.
    private async Task ProbeMaterialsCatalogAsync(ScopedMaterialsSnapshot displayed)
    {
        _catalogIndexCursor=null;
        if (MaterialsView is { } panel)
            panel.MaterialsCatalogButton.ToolTip="Заполнение доступно в обычном неподписанном КП после загрузки Материалов.";
        if (_scopedReadNonce is not { } nonce || displayed.Financial is not { } basis || displayed.Cursor.IsPartial ||
            !displayed.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind) ||
            !SqlFinancialGraphCommand.SupportsCatalogPurchase(basis.Original)) return;
        var connection=_sqlConnectionString;
        bool Current()=>!_detached && ReferenceEquals(displayed.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(basis,_scopedMaterialsFinancial) && nonce==_scopedReadNonce && connection==_sqlConnectionString;
        try
        {
            var ready=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(c,tx,ct)=>
                SqlCatalogPurchaseSource.CanSeek(c,tx,ct),default);
            if (!Current()) return;
            if (ready) _catalogIndexCursor=displayed.Cursor;
            if (MaterialsView is { } view)
                view.MaterialsCatalogButton.ToolTip=ready
                    ? "Заполнить пустые закупочные цены из справочника. Нули и заданные цены сохранятся."
                    : "Не подтверждены индексы справочника. Администратору нужно проверить подготовку базы S-01.";
        }
        catch (Exception)
        {
            if (Current() && MaterialsView is { } view)
                view.MaterialsCatalogButton.ToolTip="Не удалось проверить справочник. Обновите Материалы.";
        }
        finally { CommandManager.InvalidateRequerySuggested(); }
    }

    private async Task FillMaterialsCatalogAsync()
    {
        if (!CatalogFillReady || _scopedReadNonce is not { } nonce || _scopedMaterialsFinancial is not { } basis ||
            _scopedMaterialsCursor is not { } cursor || Window.GetWindow(this) is not MainWindow shell) return;
        var visit=_materialsFeedVisit; var connection=_sqlConnectionString;
        var contract=_contractId; var owner=_objectId; var session=_scopedSession; var estimate=_estimate; var data=_materialsData;
        var estimateCursor=_scopedCursor; var revision=_serverRevision; var generation=_materialsLoadVersion;
        // SubmitScopedEstimateAsync owns one pending write BEFORE it rechecks the
        // handoff. Test identity and publication here, not the idle-start condition.
        bool BeforeAdmission()=>!_detached && IsLoaded && IsVisible && IsEnabled && !_serverConflict &&
            _visibleEstimateMode=="materials" && !_materialsBusy && !_materialsLoading && !HasGridEdit(MaterialsGrid) &&
            generation==_materialsLoadVersion && revision==_serverRevision && revision==_materialsRevision &&
            _materialsFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind)==true && ReferenceEquals(cursor,_catalogIndexCursor) &&
            ReferenceEquals(estimateCursor,_scopedCursor) && !MaterialsLocked &&
            visit==_materialsFeedVisit && contract==_contractId && owner==_objectId &&
            session==_scopedSession && connection==_sqlConnectionString && nonce==_scopedReadNonce &&
            ReferenceEquals(estimate,_estimate) && ReferenceEquals(data,_materialsData) &&
            ReferenceEquals(cursor,_scopedMaterialsCursor) && ReferenceEquals(basis,_scopedMaterialsFinancial) &&
            shell.IsCurrentEstimatePage(contract,owner,this);
        _materialsCatalogPreparing=true;
        try
        {
            var prepared=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(c,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,ct,displayed:cursor);
                if (!checkpoint.Cursor.IsCompletedContinuationOf(cursor) || !checkpoint.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind))
                    throw new SqlWriteDependencyException("Опубликованный снимок Материалов устарел.");
                var graph=SqlFinancialGraphOriginal.Capture(c,tx,contract,nonce);
                if (graph.Identity!=basis.Original.Identity || !SqlLinkedFinancialGraph.Same(graph.Graph,basis.Original.Graph))
                    throw new SqlWriteDependencyException("Материалы изменились. Обновите таблицу перед заполнением.");
                var source=SqlCatalogPurchaseSource.Read(c,tx,contract,null,ct);
                var command=SqlFinancialGraphCommand.CreateCatalogPurchase(graph,source,Guid.NewGuid(),session);
                return command is null ? null : SqlWriteExecutor.Prepare(command.Intent,command);
            },default);
            if (!BeforeAdmission() || !CatalogOwnerReady) return;
            if (prepared is null) { SetStatus("В справочнике нет закупочных цен для пустых строк.",false); return; }
            var ids=prepared.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Field=="purchase_price").Select(c=>c.Target.Id).ToArray();
            if (MessageBox.Show(shell,$"Заполнить пустые закупочные цены в {ids.Length} поз.? Уже заданные цены, включая ноль, останутся прежними.",
                "Закуп из справочника",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes || !BeforeAdmission() || !CatalogOwnerReady) return;
            await SubmitMaterialsMenuEditAsync(prepared,ids,"Закуп из справочника","purchase_price","Из справочника",ownerBeforeAdmission:BeforeAdmission);
        }
        catch (Exception ex)
        {
            if (!_detached && visit==_materialsFeedVisit && ReferenceEquals(cursor,_scopedMaterialsCursor))
            {
                _catalogIndexCursor=null;
                SetStatus("Закуп не заполнен: "+ex.Message+" Обновите Материалы.",true);
            }
        }
        finally { _materialsCatalogPreparing=false; CommandManager.InvalidateRequerySuggested(); }
    }
}
