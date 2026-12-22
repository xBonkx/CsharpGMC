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
    internal sealed record Source(long Contract, long Object, string Form, string Owner, string Graph, Row[] Rows)
    {
        internal SqlTotalsArticleOriginal? Transport { get; init; }
    }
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
        var scope = OwnerStamp("s01-summary-price-1",server,database,original.FixtureNonce,cursor,
            owner.Dependencies());
        return new(owner.ContractId,owner.ObjectId,owner.Form,scope,SqlLinkedFinancialGraph.Digest(original.Graph),
            rows.OrderBy(r => r.Id).ToArray());
    }

    private static string OwnerStamp(string family,string server,string database,string nonce,
        SqlWriteFeedCursor cursor,IEnumerable<SqlWriteExpectation> dependencies) =>
        SqlWriteFingerprint.ComputeEvidence(w =>
        {
            w.Write(family); w.Write(server); w.Write(database); w.Write(nonce);
            w.Write(cursor.ProtocolEpoch.ToString("N")); w.Write(cursor.TrackingStartVersion); w.Write(cursor.JournalTableObjectId);
            foreach (var d in dependencies) { SqlWriteBinaryCodec.Target(w,d.Target); SqlWriteBinaryCodec.Scalar(w,d.Expected); }
        });

    private static readonly SqlTotalsArticle[] TransportFields = [SqlTotalsArticle.TransportCost, SqlTotalsArticle.TransportAmount];

    internal static Source? CaptureTransport(SqlTotalsArticleOriginal original,CostSummaryData data,
        SqlWriteFeedCursor cursor,string server,string database,string nonce)
    {
        if (!original.Schema32Fixture || original.StageGroup || original.LegalOwner is not null ||
            original.Locked.Value is not false || original.TransportNote is not { } note ||
            note.Value is not (null or string) || note.Value is string text && text.Length > 8000 ||
            original.ProtocolEpoch != cursor.ProtocolEpoch || cursor.IsPartial || original.Form.Value is not ("" or "kp") ||
            !Guid.TryParseExact(nonce,"N",out _) || server.Length == 0 || database.Length == 0) return null;
        original.RequireEditable(TransportFields);
        var extra = data.Extra.Where(row => row.Kind=="trans").Take(2).ToArray();
        if (extra.Length != 1) return null;
        var rows = new List<Row>();
        foreach (var article in TransportFields)
        {
            // Column F of the ordinary exchange accepts finite, nonnegative six-place decimals.
            var raw = original.Value(article).Value;
            if (raw is not null && (raw is not double number || !double.IsFinite(number) || number<0 ||
                number>(double)NumberText.MaxNumber)) return null;
            decimal? price = raw is double d ? Money.FromDouble(d) : null;
            if (raw is double v && BitConverter.DoubleToInt64Bits((double)price!.Value)!=BitConverter.DoubleToInt64Bits(v)) return null;
            var shown = article==SqlTotalsArticle.TransportCost ? extra[0].Cost : extra[0].Sell;
            if (shown != (price ?? 0m)) return null;
            rows.Add(new((long)article,original.ContractId,"Транспорт",
                article==SqlTotalsArticle.TransportCost ? "Закуп" : "Клиенту","₽",price));
        }
        var owner=OwnerStamp("s01-summary-transport-1",server,database,nonce,cursor,original.Dependencies(TransportFields));
        var witness=SqlWriteFingerprint.ComputeEvidence(w =>
        {
            foreach (var article in TransportFields) SqlWriteBinaryCodec.Scalar(w,original.Value(article));
            SqlWriteBinaryCodec.Scalar(w,note);
        });
        return new(original.ContractId,original.ObjectId,(string)original.Form.Value,owner,witness,rows.ToArray()) { Transport=original };
    }

    internal static SqlTotalsArticleCommand TransportCommand(Source s,IReadOnlyDictionary<long,string> changes,
        string nonce,Guid session)
    {
        if (s.Transport is not { } original || changes.Count is <1 or >2 ||
            changes.Keys.Any(key => !TransportFields.Any(field => (long)field==key)))
            throw new InvalidDataException("Состав изменённых транспортных сумм не подтверждён.");
        decimal? Desired(SqlTotalsArticle field) => changes.TryGetValue((long)field,out var input)
            ? decimal.Parse(input,CultureInfo.InvariantCulture) : s.Rows.Single(r=>r.Id==(long)field).Price;
        var cost=Desired(SqlTotalsArticle.TransportCost);
        var sale=Desired(SqlTotalsArticle.TransportAmount);
        var cmd=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,original,Guid.NewGuid(),session,cost,sale??0m,"",[],Guid.NewGuid(),
            preserveCalculationNote:!changes.ContainsKey((long)SqlTotalsArticle.TransportCost));
        // In the calculator a displayed 0 can mean "keep SQL NULL". An explicit
        // edited cell must instead be representable exactly or the WHOLE book is refused.
        foreach (var field in TransportFields)
        {
            var c=cmd.Intent.Changes.Single(c=>c.Target==original.Target(field));
            var desired=Desired(field);
            if (!c.Expected.Equals(original.Value(field)) || !c.Desired.MatchesNative(desired is decimal n ? (object)(double)n : null))
                throw new SqlWriteDependencyException("Введённая сумма не соответствует нативному значению транспорта. Ничего не загружено.");
        }
        return cmd;
    }
}
