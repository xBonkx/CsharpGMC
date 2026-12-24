using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Domain;

public static partial class EstimateReader
{
    // Do not store this pair in EstimateRow: a projected 'with' row is not a native SQL read.
    private sealed record NativeSale(double Qty, double Price);

    internal sealed class OrdinarySalesRead(SqlTransaction transaction)
    {
        private List<(EstimateRow Row, double Qty, double Price)>? candidates;
        private int? exactZeroTaxes;
        internal void Terms(int id,object? vat,object? discount) => exactZeroTaxes =
            ZeroTerms(vat,discount) ? id : null;
        // Missing/SQL NULL and even a tiny FLOAT lost in Money.FromDouble are not zero-rate evidence.
        internal static bool ZeroTerms(object? vat,object? discount) => vat is double v && v == 0d && discount is double d && d == 0d;
        internal bool In(SqlTransaction? tx) => ReferenceEquals(transaction, tx);

        internal void Observe(EstimateRow row, double qty, double price)
        {
            if (row is { IsSystem:false, IsSub:false, OutOfKp:false, IsAreaSummary:false, AreaManual:null } &&
                (string.IsNullOrWhiteSpace(row.Formulas) || row.Formulas.Trim() == "{}") &&
                !EstimateStatistics.IsWorkName(row.Name))
                (candidates ??= new()).Add((row,qty,price));
        }

        // Capture at the end of the SAME owned Snapshot; neither the transaction nor the
        // working set is retained by the published DTO. A projected graph is not a native read.
        internal OrdinarySalePublication<EstimateRow>? Complete(SqlTransaction tx, EstimateDocument document, DocRow owner,
            SqlFinancialGraphOriginal financial, SqlWriteFeedCursor cursor, CancellationToken token)
        {
            if (candidates is null || exactZeroTaxes != document.ContractId || !In(tx) || cursor.IsPartial || financial.Identity.ProtocolEpoch != cursor.ProtocolEpoch ||
                owner is not { Kind:"kp", Locked:false, IsKpArchived:false, IsStage:false, StageRest:false, CompanyId:null, BaseContractId:null } ||
                owner.Id != document.ContractId || owner.ObjectId != financial.Identity.ObjectId ||
                financial.Identity.ContractId != owner.Id || financial.Identity.Form != document.Form ||
                document is not { Locked:false, MoneyFromStages:false, RoundRows:false, VatTop:false, VatRate:0m } ||
                document.RowRounding is not { Explicit:false } ||
                document.Totals is not { DiscountPercent:0m, DiscountAmount:0m, VatRate:0m } ||
                SqlLinkedFinancialGraph.OrdinarySaleSource(tx,financial) is not { } source) return null;
            return Freeze(document,cursor,candidates,
                (row,qty,price) => source.Capture(tx,row.SystemId,row.Id,qty,price),token);
        }

        internal static OrdinarySalePublication<EstimateRow> Freeze(EstimateDocument document, SqlWriteFeedCursor cursor,
            IEnumerable<(EstimateRow Row,double Qty,double Price)> candidates,
            Func<EstimateRow,double,double,OrdinarySaleEvidence?> capture, CancellationToken token)
        {
            IEnumerable<(EstimateRow Row,OrdinarySaleEvidence Evidence)> Exact()
            {
                foreach (var (row,qty,price) in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    if (row.SortKey < 0 || row.SortKey >= document.Rows.Count || !ReferenceEquals(row,document.Rows[row.SortKey]) ||
                        capture(row,qty,price) is not { } evidence || !evidence.MatchesRaw(document.ContractId,row.SystemId,row.Id,qty,price))
                        continue;
                    yield return (row,evidence);
                }
            }
            return new(document,cursor,Exact());
        }
    }
}
