namespace GmcSmeta.Core.Domain;

/// <summary>Pure estimate editor decisions; WPF captures current state and owns dispatch,
/// the existing SQL writer owns all transactions, revision checks and Undo.</summary>
public static class EstimateEditorPolicy
{
    public static bool CellAllowed(string? field, bool virtualRow, bool system, bool sub, bool group,
        bool areaSummary, bool locked, bool positionSmr, bool basisAllowed, bool conflict, int pendingWrites)
    {
        if (field is "basis" or "area_manual")
            return !virtualRow && !system && !locked && !conflict && pendingWrites == 0 &&
                (field != "basis" || basisAllowed) && (field != "area_manual" || !areaSummary);
        if (group)
            return field is ("name" or "unit" or "price" or "purchase_price" or "work_price") &&
                (field != "work_price" || positionSmr) && (!locked || field == "purchase_price") && !conflict;
        return !conflict && !virtualRow && !system && field is not null &&
            !(sub && field is ("price" or "work_price")) &&
            (field != "work_price" || positionSmr) && (!locked || field == "purchase_price");
    }

    public static bool IsMixedPricePlaceholder(bool group, string field, string input) =>
        group && input == "разные" && field is ("price" or "purchase_price" or "work_price");

    public enum CloseAction { Allow, Wait, ConfirmWithoutReplay }

    public static CloseAction CloseDisposition(int pendingWrites, int queued, bool blocked,
        bool awaitingReadback, bool saveError, bool conflict) =>
        pendingWrites > 0 || queued > 0 ? CloseAction.Wait :
        blocked || awaitingReadback || saveError || conflict ? CloseAction.ConfirmWithoutReplay : CloseAction.Allow;

    public static bool NeedsReloadOnDetach(bool existing, bool refreshing, bool activeRead, bool timerPending) =>
        existing || refreshing || activeRead || timerPending;

    public static string? CostReadOnAttach(string mode, bool hasEstimate, bool unsettledWrites,
        bool summaryBusy, bool materialsBusy, bool totalsBusy)
    {
        if (!hasEstimate || unsettledWrites) return null;
        return mode switch
        {
            "summary" when !summaryBusy => mode,
            "materials" when !materialsBusy => mode,
            "totals" when !totalsBusy => mode,
            _ => null
        };
    }
}
