using System.Windows;
using System.Windows.Threading;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // «Материалы» в виде «как в КП» повторяют опубликованную смету: те же системы и позиции в
    // том же порядке. Вкладка готовится один раз в фоне, пока открыта смета: тот же owned
    // Snapshot и та же проекция строк, что при явном открытии, публикуются в скрытую вкладку и
    // один раз раскладываются. Клик затем лишь проверяет журнал (PollScopedMaterialsAsync).
    private bool _materialsPrewarmScheduled;

    private void ScheduleMaterialsPrewarm()
    {
        // Вызывается из хвоста публикации, пока чтение сметы ещё считается активным:
        // здесь — только устойчивые признаки, условие «смета осела» — при простое.
        if (_materialsPrewarmScheduled || !_isKp || _detached || _scopedReadNonce is null) return;
        _materialsPrewarmScheduled = true;
        _ = Dispatcher.InvokeAsync(() =>
        {
            _materialsPrewarmScheduled = false;
            if (CanPrewarmMaterials) _ = LoadMaterialsAsync(prewarm: true);
        }, DispatcherPriority.ApplicationIdle);
    }

    // Только осевшая опубликованная смета простого КП в scoped-режиме: без правок, записи,
    // конфликта, чтения или перезагрузки. Ввод и действия пользователя всегда важнее подготовки.
    private bool CanPrewarmMaterials =>
        _isKp && !_detached && IsLoaded && IsVisible && _scopedReadNonce is not null &&
        _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible &&
        _scopedCursor is { IsPartial: false } && !_inlineStagesOn &&
        !_materialsLoading && !_materialsBusy && _costTabSavingMode is null &&
        !_reloadTimer.IsEnabled && !_refreshing && !_reloadAfterAttach && !_serverConflict &&
        Volatile.Read(ref _pendingWrites) == 0 && !_saveAwaitingReadback && !_cellSaveQueue.Blocked &&
        CanReadSettledEstimate && !HasCellRecovery && !HasActiveCostGridEdit() &&
        !MaterialsPreparedCurrent;

    // Показанные строки и исходники записи относятся к текущей ревизии и курсору владельца.
    // The first visible visit may adopt its own prewarm. A foreground read,
    // a hidden tab or a later visit must still match its original visit exactly.
    internal static bool MaterialsLoadVisitMatches(int startedVisit, int currentVisit,
        bool prewarm, bool materialsVisible) =>
        startedVisit == currentVisit ||
        prewarm && materialsVisible && currentVisit == unchecked(startedVisit + 1);

    private bool MaterialsPreparedCurrent =>
        !_materialsLoading && _materialsData is not null && _materialsRevision.Length != 0 &&
        _materialsRevision == _serverRevision && MaterialsGrid?.ItemsSource is not null &&
        _scopedMaterialsCursor is { IsPartial: false } shown && _scopedCursor is { IsPartial: false } owner &&
        shown.IsCompletedContinuationOf(owner);

    // Realize the hidden tab once while the estimate is idle. The later click only switches
    // Visibility; no panel, container, template or measure work remains on the click.
    private void LayoutPreparedMaterials()
    {
        var panel = MaterialsPanel;
        if (!IsLoaded || !IsVisible || !EstimateTablePanel.IsVisible || panel.Visibility != Visibility.Collapsed) return;
        panel.Visibility = Visibility.Hidden;
        panel.UpdateLayout();
    }
}
