using System.ComponentModel;
using System.Reflection;
using System.Windows.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _totalsProjectionScheduled;
    private CellWriteBaseline? _totalsCellBaseline;
    private string _totalsCellBaselineRevision = "";

    private Task TotalsCommitAsync(string key, string column, string field, decimal? value, string input)
    {
        if (!TotalsSnapshotReady || _costTotalsData is not { } data) return Task.CompletedTask;
        return QueueCostTabEdit("totals", "Итоги", _totalEdits, data,
            snapshot => snapshot.PreviewLine(key, column, value),
            (connection, contract, revision) => RequireCostTabSaved(
                SqlServerCostTotals.SaveTotalsField(connection, contract, field, value, revision)),
            _cellRecovery.BeginContract(_contractId, field, input, "Итоги"),
            PublishTotalsCellProjection, revision => _totalsRevision = revision,
            (conn, contract) => SqlServerCostTotals.SummaryAndTotals(conn, contract).Totals,
            (connection, contract, revision, baseline) => new CostTabScopedReceipt(
                SqlServerCostTotals.SaveTotalsField(connection, contract, field, value, revision, baseline)));
    }

    private void PublishTotalsCellProjection(CostTotalsData data)
    {
        _costTotalsData = data;
        _totalsSourceSummary = null;
        if (_totalsProjectionScheduled) return;
        _totalsProjectionScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            _totalsProjectionScheduled = false;
            if (!_detached) TotalsShow(preserveRows: true);
        }));
    }

    public sealed partial class TotalsRow
    {
        private static readonly PropertyInfo[] PresentationProperties =
            typeof(TotalsRow).GetProperties().Where(property => property.SetMethod is not null).ToArray();

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void ApplyPresentation(TotalsRow next)
        {
            foreach (var property in PresentationProperties)
            {
                var value = property.GetValue(next);
                if (Equals(property.GetValue(this), value)) continue;
                property.SetValue(this, value);
                PropertyChanged?.Invoke(this, new(property.Name));
            }
        }
    }
}
