using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

internal enum PendingCellOutcome { Rejected, Confirmed, Uncertain }

// One transient presentation slot per cell. The token must be compared by
// identity, so a late reply cannot erase a later edit of the same value.
internal sealed class PendingCellDisplay
{
    internal sealed class Edit(string text, decimal? number, OrdinarySaleForecast? ordinarySale = null)
    {
        internal string Text { get; } = text;
        internal decimal? Number { get; } = number;
        internal OrdinarySaleForecast? OrdinarySale { get; } = ordinarySale;
    }

    private Edit? _edit;
    private PendingCellOutcome? _outcome;
    internal Edit? Current => _edit;
    internal bool OwnsPaint(Edit edit,bool confirmed) => ReferenceEquals(_edit,edit) &&
        (confirmed ? _outcome==PendingCellOutcome.Confirmed : _outcome is null);
    internal string? Text => _edit?.Text;
    // Keep the accepted raw input for recovery/receipt identity, but never
    // expose its derived money as an actual result of an unknown COMMIT.
    internal bool HasForecast => _edit is not null && _outcome != PendingCellOutcome.Uncertain;
    internal string? ForecastText => HasForecast ? Text : null;
    internal OrdinarySaleForecast? ForecastOrdinarySale => HasForecast ? _edit?.OrdinarySale : null;
    internal string Status => _edit is null ? "" : _outcome switch
    {
        PendingCellOutcome.Confirmed => "Записано: сверка",
        PendingCellOutcome.Uncertain => "Исход неизвестен",
        _ => "Сохраняется"
    };

    internal Edit Begin(string text, decimal? number = null, OrdinarySaleForecast? ordinarySale = null)
    {
        _outcome = null;
        return _edit = new Edit(text, number, ordinarySale);
    }

    internal bool Complete(Edit edit, PendingCellOutcome outcome)
    {
        if (!ReferenceEquals(edit, _edit)) return false;
        if (outcome == PendingCellOutcome.Rejected) return Clear();
        _outcome = outcome;
        return true;
    }

    internal bool Clear()
    {
        if (_edit is null) return false;
        _edit = null;
        _outcome = null;
        return true;
    }
}
