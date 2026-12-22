using System.Globalization;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

// The workbook supplies suggestions, never a writer, a member list or a baseline.
// These originals all come from the displayed owned Snapshot. The writer compares
// the same originals again in its own transaction before it changes anything.
internal static class SqlSummaryPriceExchange
{
    internal const int MaxRows = 2048;
    internal sealed record Row(long Id, long System, string Section, string Name, string Unit, decimal? Price);
    internal sealed record Source(long Contract, long Object, string Form, string Owner, string Graph, Row[] Rows);
    internal static string PriceText(decimal n) => n.ToString("0.######", CultureInfo.InvariantCulture);

    internal static Source? Capture(SqlFinancialGraphOriginal original, CostSummaryData data,
        SqlWriteFeedCursor cursor, string server, string database)
    {
        if (original.Identity is not { Kind: "kp", Locked: false, StageOf: null, CompanyId: null,
                BaseContractId: null, AgreementId: null, Schema32Fixture: true, Form: "" or "kp" } owner ||
            owner.ContractId <= 0 || owner.ObjectId <= 0 || original.Graph.OwnerId != owner.ContractId ||
            cursor.IsPartial || cursor.ProtocolEpoch != owner.ProtocolEpoch ||
            data.Rows.Count is 0 or > MaxRows || server.Length == 0 || database.Length == 0) return null;
        var cells = original.Graph.Cells;
        if (cells.Keys.Any(k => k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine ||
                k.Entity == SqlWriteEntity.Contract && k.Id != owner.ContractId)) return null;
        bool Is(SqlWriteEntity entity, long id, string field, object? value) =>
            cells.TryGetValue(new(entity, id, field), out var x) && x.MatchesNative(value);
        if (!Is(SqlWriteEntity.Contract, owner.ContractId, "object_id", owner.ObjectId) ||
            !Is(SqlWriteEntity.Contract, owner.ContractId, "form", owner.Form) ||
            !Is(SqlWriteEntity.Contract, owner.ContractId, "locked", false)) return null;
        var parents = cells.Where(p => p.Key.Entity == SqlWriteEntity.Position && p.Key.Field == "parent_id" &&
            p.Value.Value is long).Select(p => (long)p.Value.Value!).ToHashSet();
        var rows = new List<Row>();
        var seen = new HashSet<long>();
        foreach (var r in data.Rows)
        {
            if (r.Id <= 0 || r.SystemId <= 0 || !seen.Add(r.Id) || r.Work != EstimateStatistics.IsWorkName(r.Name)) return null;
            if (r.Work || r.Kids || parents.Contains(r.Id) || string.IsNullOrWhiteSpace(r.Name)) continue;
            bool P(string field, object? v) => Is(SqlWriteEntity.Position, r.Id, field, v);
            if (!P("system_id", r.SystemId) || !P("name", r.Name) ||
                !(P("unit", r.Unit) || r.Unit.Length == 0 && P("unit", null))) return null;
            if (!P("parent_id", null) || !P("stage_src", null) || !P("out_of_kp", false) ||
                !cells.TryGetValue(new(SqlWriteEntity.System,r.SystemId,"name"), out var section) ||
                section.Value is not string label ||
                !SqlFinancialGraphCommand.TryGetEditorEvidence(original,r.Id,"price",out var native,out var formula) ||
                formula.Value is not null) continue;
            decimal? price = null;
            if (native.Value is not null)
            {
                if (native.Value is not double amount || !double.IsFinite(amount) ||
                    amount < 0 || amount > (double)NumberText.MaxNumber) continue;
                price = Money.FromDouble(amount);
                if (BitConverter.DoubleToInt64Bits((double)price.Value) != BitConverter.DoubleToInt64Bits(amount))
                    continue; // never reconstruct an original from a rounded display
            }
            if ((price ?? 0m) != r.UPrice) return null;
            rows.Add(new(r.Id,r.SystemId,label,r.Name,r.Unit,price));
        }
        if (rows.Count == 0) return null;
        var scope = SqlWriteFingerprint.ComputeEvidence(w =>
        {
            w.Write("s01-summary-price-1"); w.Write(server); w.Write(database); w.Write(original.FixtureNonce);
            w.Write(owner.ProtocolEpoch.ToString("N")); w.Write(cursor.TrackingStartVersion); w.Write(cursor.JournalTableObjectId);
            foreach (var d in owner.Dependencies()) { SqlWriteBinaryCodec.Target(w,d.Target); SqlWriteBinaryCodec.Scalar(w,d.Expected); }
        });
        return new(owner.ContractId,owner.ObjectId,owner.Form,scope,SqlLinkedFinancialGraph.Digest(original.Graph),
            rows.OrderBy(r => r.Id).ToArray());
    }
}
