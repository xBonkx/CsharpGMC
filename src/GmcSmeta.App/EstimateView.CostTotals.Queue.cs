using System.ComponentModel;
using System.Reflection;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly GridProjectionSlot _totalsProjection = new();
    private CellWriteBaseline? _totalsCellBaseline;
    private string _totalsCellBaselineRevision = "";

    private Task TotalsCommitAsync(string key, string column, string field, decimal? value, string input)
    {
        if (!TotalsSnapshotReady || _costTotalsData is not { } data) return Task.CompletedTask;
        if (_scopedReadNonce is not null)
            return ApplyScopedArticleAsync(_scopedTotalsGridOriginal, field, value, "Итоги", input);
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
        _totalsProjection.Schedule(Dispatcher, () =>
        {
            if (!_detached) TotalsShow(preserveRows: true);
        });
    }

    public sealed partial class TotalsRow
    {
        private static readonly PropertyInfo[] PresentationProperties =
            typeof(TotalsRow).GetProperties();

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void ApplyPresentation(TotalsRow next)
        {
            GridPresentationPatch.Apply(this, next, PresentationProperties,
                property => PropertyChanged?.Invoke(this, new(property)));
        }
    }
}
