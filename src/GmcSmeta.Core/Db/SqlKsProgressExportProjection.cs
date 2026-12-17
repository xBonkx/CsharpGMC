using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact inputs of the staged embedded KS workbook, not the editor or extra table.</summary>
internal static class SqlKsProgressExportProjection
{
    internal sealed record Snapshot(DocRow Document, ContractTotals Totals, SqlServerActs.SummaryData Summary);

    internal static SqlServerActs.ActInfo[] InWorkbookOrder(IEnumerable<SqlServerActs.ActInfo> acts) =>
        acts.OrderBy(act => act.Date).ThenBy(act => act.Id).ToArray();

    internal static Snapshot Read(SqlConnection conn, SqlTransaction tx, int contract, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var document = Workspace.ReadDocumentMetadata(conn, contract, token, tx);
        var (totals, rules) = Totals.ReadOneWithRules(conn, contract, token, tx, rehearsalSchema: 32);
        if (document is null || document.Id != contract || totals is null || totals.Id != contract)
            throw new SqlWriteDependencyException("Договор сводной КС недоступен.");
        // SummaryWithExtras already delegates to SummarySheet. The separate
        // "Вне сметы" pane is not written to this workbook.
        var summary = SqlServerActs.SummarySheet(conn, contract, token, snapshotRules: rules,
            snapshotForm: totals.Form, transaction: tx, rehearsalSchema: 32);
        return new(document, totals, summary);
    }

    private static bool SameOwner(DocRow before, DocRow after) =>
        before.Id == after.Id && before.ObjectId == after.ObjectId && before.Kind == after.Kind &&
        before.StageOf == after.StageOf && before.StageRest == after.StageRest &&
        before.BaseContractId == after.BaseContractId && before.CompanyId == after.CompanyId &&
        before.LegalIdentity == after.LegalIdentity && before.KpArchivedOn == after.KpArchivedOn &&
        before.Name == after.Name && before.Number == after.Number && before.Date == after.Date;

    private static (long Id, long Contract, string Number, DateTime Date, bool Signed, decimal Materials, decimal Smr, decimal Total)
        WorkbookAct(SqlServerActs.ActInfo act) =>
        (act.Id, act.ContractId, act.Number, act.Date, act.Signed, act.Materials, act.Smr, act.Total);

    internal static bool SameWorkbookInputs(DocRow document, ContractTotals totals, SqlServerActs.SummaryData rendered,
        IReadOnlyList<SqlServerActs.ActInfo> renderedActs, Snapshot fresh, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SameOwner(document, fresh.Document) ||
            (totals.Id, totals.Materials, totals.Smr, totals.Total) !=
                (fresh.Totals.Id, fresh.Totals.Materials, fresh.Totals.Smr, fresh.Totals.Total) ||
            !CostReadbackEquality.Ordered(rendered.Systems, fresh.Summary.Systems, token) ||
            rendered.Positions.Count != fresh.Summary.Positions.Count) return false;
        var currentActs = InWorkbookOrder(fresh.Summary.Acts);
        if (renderedActs.Count != currentActs.Length) return false;
        for (var i = 0; i < currentActs.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (WorkbookAct(renderedActs[i]) != WorkbookAct(currentActs[i])) return false;
        }
        for (var i = 0; i < rendered.Positions.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var before = rendered.Positions[i];
            var after = fresh.Summary.Positions[i];
            if (before != after with { PerAct = before.PerAct } ||
                !CostReadbackEquality.Mapping(before.PerAct, after.PerAct, token)) return false;
        }
        return true;
    }
}
