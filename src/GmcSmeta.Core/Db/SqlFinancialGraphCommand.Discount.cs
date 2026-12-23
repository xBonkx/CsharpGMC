using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal static bool SupportsEstimatePriceDiscount(SqlFinancialGraphOriginal o)
    {
        if (!o.EstimateCells || o.Identity is not { Locked: false, Schema32Fixture: true } ||
            o.Graph.OwnerId != o.Identity.ContractId) return false;
        var contract = SqlWriteEntity.Contract;
        return o.Graph.Cells.TryGetValue(new(contract, o.Identity.ContractId, "object_id"), out var target) &&
            target.MatchesNative(o.Identity.ObjectId) &&
            o.Graph.Cells.ContainsKey(new(contract, o.Identity.ContractId, "smr_mode")) &&
            o.Graph.Cells.ContainsKey(new(contract, o.Identity.ContractId, "smr_amount")) &&
            o.Graph.Cells.ContainsKey(new(contract, o.Identity.ContractId, "name"));
    }

    internal string? PriceDiscountSmrMode { get; private init; }

    internal sealed class DiscountPriceDisplay(SqlFinancialGraphCommand command, EstimateDocument source, EstimateDocument money,
        IReadOnlyDictionary<int,decimal> prices, IReadOnlyDictionary<int,decimal> workPrices,
        IReadOnlyDictionary<int,(decimal Amount,string Note)>? sections)
    {
        internal SqlFinancialGraphCommand Command { get; } = command;
        internal EstimateDocument Source { get; } = source;
        internal EstimateDocument Money { get; } = money;
        internal IReadOnlyDictionary<int,decimal> Prices { get; } = prices;
        internal IReadOnlyDictionary<int,decimal> WorkPrices { get; } = workPrices;
        internal IReadOnlyDictionary<int,(decimal Amount,string Note)>? Sections { get; } = sections;
    }

    // Only the ordinary, entirely represented KP: no formulas, linked financial
    // graph or area. In pos mode the hidden fixed article is NOT the displayed SMR. Project prepared FLOATs, never reapply
    // the percentage or use the approximation displayed by the discount dialog.
    internal DiscountPriceDisplay? PreviewEstimatePriceDiscount(EstimateDocument source)
    {
        if (!SupportsEstimatePriceDiscount(original) || original.Identity is not
                { Kind: "kp", StageOf: null, AgreementId: null, BaseContractId: null } ||
            source.Locked || source.MoneyFromStages || source.RoundRows is null ||
            source.ContractId != original.Identity.ContractId || source.Totals.Id != source.ContractId ||
            source.Totals.Kind != "kp" || source.Totals.DiscountPercent != 0m) return null;
        var cells = original.Graph.Cells;
        if (cells.Keys.Any(k => k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine ||
                k.Entity == SqlWriteEntity.Contract && k.Id != source.ContractId)) return null;
        decimal? nextArticleSmr=null;
        Dictionary<int,(decimal Amount,string Note)>? systemChanges=null;
        if (PriceDiscountSmrMode is {} mode)
        {
            var owner=source.ContractId;
            bool Is(SqlWriteEntity entity,long id,string field,object? value) =>
                cells.TryGetValue(new(entity,id,field),out var n) && n.MatchesNative(value);
            bool Header(string field,decimal shown) => cells.TryGetValue(new(SqlWriteEntity.Contract,owner,field),out var n) &&
                TryAmount(n.Value,out var value) && value==shown;
            if (source.SmrMode!=mode || !Is(SqlWriteEntity.Contract,owner,"smr_mode",mode) ||
                !Is(SqlWriteEntity.Contract,owner,"locked",false) || !Is(SqlWriteEntity.Contract,owner,"stage_of",null) ||
                !Is(SqlWriteEntity.Contract,owner,"stage_rest",false) || !Is(SqlWriteEntity.Object,original.Identity.ObjectId,"archived",false) ||
                !Is(SqlWriteEntity.Contract,owner,"kind","kp") || !Is(SqlWriteEntity.Contract,owner,"form",source.Form) ||
                (mode=="sum" && !Header("smr_amount",source.Totals.Smr)) ||
                // The percentage is unchanged. Prove the reader's actual rate, not the current rounded SMR sum.
                (mode=="percent" && (source.RoundRows!=true || !Header("smr_percent",source.SmrPercent))) ||
                !Header("transport_amount",source.Totals.Transport) ||
                !Header("pnr_amount",source.Totals.Pnr) || source.Form!=source.Totals.Form || source.VatRate!=source.Totals.VatRate ||
                !SqlRootPositionInsertCommand.BatchMoneyBasis(source) ||
                !expected.Cells.TryGetValue(new(SqlWriteEntity.Contract,owner,"smr_amount"),out var next) ||
                !TryAmount(next.Value,out var exactSmr) ||
                source.Rows.Where(r=>r.IsSystem).Any(r=>!Is(SqlWriteEntity.System,r.SystemId,"stage_sys_src",null))) return null;
            if (mode=="sum") nextArticleSmr=exactSmr;
        }
        var nativeSystems = cells.Where(p => p.Key.Entity == SqlWriteEntity.System && p.Key.Field == "contract_id" &&
                p.Value.MatchesNative((long)source.ContractId)).Select(p => p.Key.Id).ToHashSet();
        if (!nativeSystems.SetEquals(source.Rows.Where(r => r.IsSystem).Select(r => (long)r.SystemId))) return null;
        if (PriceDiscountSmrMode=="systems")
        {
            if (source.RoundRows!=true) return null;
            var sections=source.Rows.Where(r=>r.IsSystem).ToArray();
            var facts = new Dictionary<int,(decimal Old,decimal Next,int? Parent)>();
            var children = new Dictionary<int,(decimal Old,decimal Next)>();
            decimal oldTotal=0m,nextTotal=0m;
            foreach (var r in sections)
            {
                var target=new SqlWriteTarget(SqlWriteEntity.System,r.SystemId,"smr_amount");
                if (!cells.TryGetValue(target,out var old) || !TryAmount(old.Value,out var own) || r.SystemSmrBasis!=(own,r.ParentSystemId) ||
                    !expected.Cells.TryGetValue(target,out var after) || !TryAmount(after.Value,out var next) ||
                    !facts.TryAdd(r.SystemId,(own,next,r.ParentSystemId))) return null;
                if (r.ParentSystemId is int parent)
                {
                    var previous=children.GetValueOrDefault(parent);
                    children[parent]=(previous.Old+own,previous.Next+next);
                }
                oldTotal+=own; nextTotal+=next;
            }
            if (Money.Round2(oldTotal)!=source.Totals.Smr) return null;
            systemChanges=[];
            foreach (var r in sections)
            {
                var f=facts[r.SystemId];
                if (f.Parent is int parent && (!facts.TryGetValue(parent,out var root) || root.Parent.HasValue)) return null;
                var hasChildren=children.TryGetValue(r.SystemId,out var group);
                if (r.Note!=EstimateReader.SystemSmrNote(f.Old,hasChildren ? group.Old : null)) return null;
                var nextNote=EstimateReader.SystemSmrNote(f.Next,hasChildren ? group.Next : null);
                if (f.Next!=f.Old || r.Note!=nextNote) systemChanges.Add(r.SystemId,(f.Next,nextNote));
            }
            nextArticleSmr=Money.Round2(nextTotal);
        }
        var ids = cells.Keys.Where(k => k.Entity == SqlWriteEntity.Position && k.Field == "system_id")
            .Select(k => k.Id).ToHashSet();
        var rows = new Dictionary<long, EstimateRow>();
        foreach (var row in source.Rows.Where(r => !r.IsSystem))
        {
            bool Match(string field, object? value) => cells.TryGetValue(new(SqlWriteEntity.Position, row.Id, field),
                out var native) && native.MatchesNative(value);
            if (!ids.Remove(row.Id) || !rows.TryAdd(row.Id, row) || row.IsSub || row.IsAreaSummary ||
                row.OutOfKp || row.ParentPositionId is not null || !EmptyFormula(row.Formulas) ||
                PriceDiscountSmrMode is not null && (!Match("stage_src",null) || !Match("name",row.Name)) ||
                PriceDiscountSmrMode=="pos" && (!cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"work_price"),out var work) ||
                    !TryAmount(work.Value,out var workAmount) || (work.Value is null ? (decimal?)null : workAmount)!=row.WorkPrice) ||
                !Match("parent_id", null) || !Match("out_of_kp", false) || !Match("system_id", (long)row.SystemId) ||
                !cells.TryGetValue(new(SqlWriteEntity.Position, row.Id, "formulas"), out var formula) ||
                formula.Value is not (null or string) || !EmptyFormula(formula.Value as string) ||
                !cells.TryGetValue(new(SqlWriteEntity.Position, row.Id, "qty"), out var qty) ||
                !TryAmount(qty.Value, out var quantity) || quantity != row.Qty ||
                !cells.TryGetValue(new(SqlWriteEntity.Position, row.Id, "price"), out var price) ||
                !TryAmount(price.Value, out var amount) || amount != row.Price ||
                PriceDiscountSmrMode is ("pos" or "percent" or "systems") && row.Amount!=Money.Amount(quantity,amount)) return null;
        }
        if (ids.Count != 0) return null;
        var prices = new Dictionary<int, decimal>();
        var workPrices = new Dictionary<int, decimal>();
        var edits = new List<EstimateEditPreview.Edit>();
        foreach (var change in Intent.Changes)
        {
            if (change.Expected.Equals(change.Desired)) continue;
            if (PriceDiscountSmrMode is ("sum" or "pos") && change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,source.ContractId,"smr_amount")) continue;
            if (systemChanges is not null && change.Target is { Entity:SqlWriteEntity.System,Field:"smr_amount" } &&
                nativeSystems.Contains(change.Target.Id)) continue;
            var field=change.Target.Field;
            if (change.Target.Entity!=SqlWriteEntity.Position || (field!="price" && !(field=="work_price" && PriceDiscountSmrMode=="pos")) ||
                !rows.TryGetValue(change.Target.Id, out var row) ||
                !TryAmount(change.Desired.Value, out var price) || !(field=="price" ? prices : workPrices).TryAdd(row.Id, price)) return null;
            edits.Add(new(row.Id, field, price.ToString(CultureInfo.InvariantCulture)));
        }
        if (edits.Count==0 && systemChanges is not {Count:>0} && (nextArticleSmr is null || nextArticleSmr==source.Totals.Smr)) return null;
        var money=PriceDiscountSmrMode is not null ? EstimateEditPreview.TrySmrPriceDiscount(source,edits,nextArticleSmr) :
            EstimateEditPreview.TryCreate(source,edits);
        if (money is not null && systemChanges is {Count:>0})
            money=money with {Rows=money.Rows.Select(r=>r.IsSystem && systemChanges.TryGetValue(r.SystemId,out var s)
                ? r with {SystemSmrBasis=(s.Amount,r.ParentSystemId),Note=s.Note} : r).ToArray()};
        return money is not null && (PriceDiscountSmrMode is null || money.PositionsInOrder.All(r=>
            (!prices.TryGetValue(r.Id,out var planned) || r.Price==planned) &&
            (!workPrices.TryGetValue(r.Id,out var work) || r.WorkPrice==work))) ? new(this,source,money,prices,workPrices,systemChanges) : null;

        static bool EmptyFormula(string? value) => string.IsNullOrWhiteSpace(value) || value.Trim() == "{}";
        static bool TryAmount(object? value, out decimal amount)
        {
            amount = 0m;
            if (value is null) return true;
            if (value is not double d || !double.IsFinite(d) || d < 0 || d > (double)NumberText.MaxNumber) return false;
            amount = Money.FromDouble(d);
            return true;
        }
    }

    internal static SqlFinancialGraphCommand CreateEstimatePriceDiscount(SqlFinancialGraphOriginal o,
        decimal percent, bool smr, bool wholeRubles, Guid operation, Guid session)
    {
        if (!SupportsEstimatePriceDiscount(o))
            throw new SqlWriteDependencyException("Скидка на расценки недоступна для этого документа.");
        if (percent == 0m || percent >= 100m)
            throw new ArgumentException("Скидка должна быть от 0 до 100%.", nameof(percent));
        var owner = o.Identity.ContractId;
        var objectId = o.Identity.ObjectId;
        var before = o.Graph;
        var k = (double)(1m - percent / 100m);
        var digits = wholeRubles ? 0 : 2;
        SqlWriteValue Cell(SqlWriteEntity entity, long id, string field) =>
            before.Cells.TryGetValue(new(entity, id, field), out var value)
                ? value : throw new SqlWriteDependencyException("Неполный финансовый граф сметы.");
        var positions = before.Cells.Keys
            .Where(key => key.Entity == SqlWriteEntity.Position && key.Field == "system_id")
            .Select(key => key.Id).Distinct().Order().ToArray();
        var systemIds = before.Cells.Keys
            .Where(key => key.Entity == SqlWriteEntity.System && key.Field == "contract_id" &&
                Equals(before.Cells[key].Value, owner))
            .Select(key => key.Id).Order().ToArray();
        bool Own(long position)
        {
            var system = Cell(SqlWriteEntity.Position, position, "system_id");
            return system.Value is long id && before.Cells.TryGetValue(
                new(SqlWriteEntity.System, id, "contract_id"), out var contract) &&
                Equals(contract.Value, owner);
        }
        bool TopLevel(long position) => Own(position) &&
            Cell(SqlWriteEntity.Position, position, "parent_id").Value is null &&
            Cell(SqlWriteEntity.Position, position, "out_of_kp").Value is false;
        var cells = before.Cells.ToDictionary(pair => pair.Key, pair => pair.Value);
        void Set(SqlWriteEntity entity, long id, string field, SqlWriteValue value) =>
            cells[new(entity, id, field)] = value;
        void ClearFormula(string field)
        {
            foreach (var position in positions)
            {
                if (!TopLevel(position)) continue;
                var current = cells[new(SqlWriteEntity.Position, position, "formulas")];
                var raw = current.Value;
                if (raw is not (null or string)) throw new SqlWriteDependencyException("Некорректные формулы строки сметы.");
                var json = raw as string ?? "";
                if (!json.Contains("\"" + field + "\"", StringComparison.Ordinal)) continue;
                string next;
                try
                {
                    if (JsonNode.Parse(json) is not JsonObject node || !node.Remove(field)) continue;
                    next = node.Count == 0 ? "" : node.ToJsonString();
                }
                catch (JsonException) { continue; }
                Set(SqlWriteEntity.Position, position, "formulas",
                    SqlWriteValue.From(next.Length == 0 ? null : next));
            }
        }

        foreach (var position in positions)
        {
            if (!TopLevel(position)) continue;
            var price = Cell(SqlWriteEntity.Position, position, "price");
            if (price.Value is not double value || value == 0d) continue;
            Set(SqlWriteEntity.Position, position, "price",
                SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, digits)));
        }
        ClearFormula("price");

        var modeValue = Cell(SqlWriteEntity.Contract, owner, "smr_mode").Value;
        var smrMode = modeValue switch
        {
            null => "sum",
            string text => text,
            _ => throw new SqlWriteDependencyException("Некорректный режим СМР документа.")
        };
        if (smr && smrMode == "pos")
        {
            foreach (var position in positions)
            {
                if (!TopLevel(position)) continue;
                var work = Cell(SqlWriteEntity.Position, position, "work_price");
                if (work.Value is not double value || value == 0d) continue;
                Set(SqlWriteEntity.Position, position, "work_price",
                    SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, digits)));
            }
            ClearFormula("work_price");
        }
        if (smr && smrMode == "systems")
        {
            foreach (var system in systemIds)
            {
                var amount = Cell(SqlWriteEntity.System, system, "smr_amount");
                if (amount.Value is not double value || value == 0d) continue;
                Set(SqlWriteEntity.System, system, "smr_amount",
                    SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, digits)));
            }
        }
        else if (smr && smrMode != "percent")
        {
            var amount = Cell(SqlWriteEntity.Contract, owner, "smr_amount");
            if (amount.Value is double value && value != 0d)
                Set(SqlWriteEntity.Contract, owner, "smr_amount",
                    SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, 2)));
        }

        var expected = new SqlLinkedFinancialGraph.Snapshot(owner, cells);
        SqlWriteChange[]? witnesses = null;
        if (SqlLinkedFinancialGraph.Changes(before, expected).Count == 0)
        {
            var target = new SqlWriteTarget(SqlWriteEntity.Contract, owner, "smr_mode");
            witnesses = [new(target, before.Cells[target], before.Cells[target])];
        }
        var title = Cell(SqlWriteEntity.Contract, owner, "name").Value switch
        {
            null => "",
            string text => text,
            _ => throw new SqlWriteDependencyException("Некорректное имя документа.")
        };
        void Guard(SqlConnection conn, SqlTransaction tx)
        {
            EstimateMutationScope.RequireDocument(conn, tx, owner, allowLocked: false);
            using var cmd = new SqlCommand(
                "SELECT discount_percent FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx);
            cmd.Parameters.Add("@id", System.Data.SqlDbType.BigInt).Value = owner;
            var raw = cmd.ExecuteScalar();
            if (raw is null or DBNull) throw new SqlWriteDependencyException("Документ не найден.");
            if (Convert.ToDouble(raw, CultureInfo.InvariantCulture) != 0d)
                throw new SqlWriteDependencyException("Сначала снимите итоговую скидку, чтобы не применить две скидки.");
        }
        return new(o, expected, operation, session,
            (conn, tx, _) => SqlEstimatePriceDiscount.ApplyCore(conn, tx, owner, objectId, title, smrMode,
                percent, smr, wholeRubles),
            externalGuard: Guard, witnesses: witnesses) {PriceDiscountSmrMode=smr && modeValue is ("sum" or "pos" or "percent" or "systems") &&
                o.Identity is { Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null } ? smrMode : null};
    }
}
