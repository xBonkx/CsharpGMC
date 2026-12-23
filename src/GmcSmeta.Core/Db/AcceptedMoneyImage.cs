using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

// Immutable display delta. Never advance an editor original, cursor or receipt from this object.
internal sealed record AcceptedMoneyImage(EstimateDocument Basis, EstimateDocument Document,
    IReadOnlyDictionary<long, (EstimateRow Before, EstimateRow After)> Positions,
    IReadOnlyList<(EstimateRow Before, EstimateRow After)> Sections, SqlWriteChange[] Changes)
{
    private decimal?[]? ArticleValues { get; init; }
    internal bool HasArticles => ArticleValues is not null;

    // Fold the FIFO in native order. Repeated articles must consume the exact prior desired value.
    internal static AcceptedMoneyImage? FromArticles(EstimateDocument basis, SqlTotalsArticleOriginal original,
        IEnumerable<SqlWriteChange> changes, EstimateDocument? preparedHeader = null)
    {
        if (basis.Locked || basis.MoneyFromStages || original.ContractId != basis.ContractId || original.Locked.Value is not false ||
            !original.Schema32Fixture || original.StageGroup || original.LegalOwner is not null ||
            !original.Form.MatchesNative(basis.Form) || original.SmrMode.Value as string != basis.SmrMode) return null;
        var native = SqlTotalsArticlePolicy.Articles.Select(original.Value).ToArray();
        var values = new decimal?[native.Length];
        foreach (var article in SqlTotalsArticlePolicy.Articles)
            if (!Decode(native[(int)article], out values[(int)article])) return null;
        decimal V(SqlTotalsArticle a) => values[(int)a] ?? 0m;
        var before = basis.Totals;
        if (before.Pnr != V(SqlTotalsArticle.PnrAmount) || before.Transport != V(SqlTotalsArticle.TransportAmount)) return null;
        var smr = before.Smr;
        var inputs = changes.ToArray();
        if (inputs.Length == 0) return null;
        foreach (var c in inputs)
        {
            if (!SqlTotalsArticlePolicy.TryFind(c.Target.Field, out var a) || c.Target != original.Target(a) ||
                !native[(int)a].Equals(c.Expected) || a == SqlTotalsArticle.SmrPercent && preparedHeader is null ||
                a == SqlTotalsArticle.SmrAmount && (basis.SmrMode != "sum" || V(a) != smr) ||
                !Decode(c.Desired, out values[(int)a])) return null;
            native[(int)a] = c.Desired;
            if (a == SqlTotalsArticle.SmrAmount) smr = V(a);
        }
        var totals = preparedHeader?.Totals ?? Totals.WithClientArticles(before with { Smr = smr }, basis.VatTop,
            V(SqlTotalsArticle.TransportAmount), V(SqlTotalsArticle.PnrAmount));
        if (totals.Id != basis.ContractId || totals.Transport != V(SqlTotalsArticle.TransportAmount) ||
            totals.Pnr != V(SqlTotalsArticle.PnrAmount) || totals.Materials != before.Materials) return null;
        var doc = preparedHeader ?? basis with { Totals = totals, Statistics = EstimateReader.Statistics(totals) };
        return new(basis, doc, new Dictionary<long, (EstimateRow, EstimateRow)>(), [], inputs) { ArticleValues = values };
    }

    internal CostTotalsData TotalsView(CostTotalsData source, CostSummaryAmounts.Snapshot amounts)
    {
        var next = SqlServerCostTotals.ApplyFinancialAmounts(source, amounts.Amounts, Document.Totals, amounts.NoCost);
        return HasArticles ? next.WithClientLines(k => k switch
        {
            "pnr" => Document.Totals.Pnr, "trans" => Document.Totals.Transport, _ => null
        }) : next;
    }

    // A fixed-SMR discount is one graph write: material prices AND the contract article.
    // Only its own ready native projection can split the display. The generic FIFO reducer
    // remains position-only, and never accepts arbitrary contract changes or recalculates the total.
    internal static AcceptedMoneyImage? FromFixedDiscount(EstimateDocument basis,
        SqlFinancialGraphCommand command, SqlFinancialGraphCommand.DiscountPriceDisplay display, CancellationToken token)
    {
        if (!ReferenceEquals(command,display.Command) || !ReferenceEquals(basis,display.Source) ||
            command.PriceDiscountSmrMode != "sum" || basis is not { SmrMode:"sum",RoundRows:true } ||
            display.WorkPrices.Count != 0 || display.Prices.Count is 0 or > SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers ||
            command.Original.Identity.ContractId != basis.ContractId) return null;
        var priceChanges = new List<SqlWriteChange>(display.Prices.Count);
        var header = new SqlWriteTarget(SqlWriteEntity.Contract,basis.ContractId,"smr_amount");
        bool sawHeader=false;
        foreach (var c in command.Intent.Changes)
        {
            token.ThrowIfCancellationRequested();
            if (c.Expected.Equals(c.Desired)) continue;
            if (c.Target == header)
            {
                if (sawHeader || c.Expected.Value is not double || c.Desired.Value is not double ||
                    !Decode(c.Expected,out var old) || old != basis.Totals.Smr ||
                    !Decode(c.Desired,out var next) || next != display.Money.Totals.Smr) return null;
                sawHeader=true;
            }
            else if (c.Target is { Entity:SqlWriteEntity.Position,Field:"price",Id:>0 and <=int.MaxValue } &&
                display.Prices.TryGetValue((int)c.Target.Id,out var planned) && Decode(c.Desired,out var price) && price==planned)
                priceChanges.Add(c);
            else return null;
        }
        return sawHeader && priceChanges.Count==display.Prices.Count
            ? Create(basis,display.Money,[priceChanges],token) : null;
    }

    internal static AcceptedMoneyImage? Create(EstimateDocument basis, EstimateDocument image,
        IReadOnlyList<SqlWriteChange>[] operations, CancellationToken token)
    {
        if (basis.Locked || basis.MoneyFromStages || basis.ContractId != image.ContractId ||
            basis.Rows.Count != image.Rows.Count || operations.Length == 0) return null;
        var byTarget = new Dictionary<SqlWriteTarget, SqlWriteChange>();
        foreach (var operation in operations)
        {
            token.ThrowIfCancellationRequested();
            foreach (var c in operation)
            {
                if (c.Expected.Equals(c.Desired)) continue;
                if (c.Target.Entity != SqlWriteEntity.Position || c.Target.Id is <= 0 or > int.MaxValue) return null;
                if (c.Target.Field is "formula_qty" or "formula_price" or "formula_purchase_price" or "formula_work_price") continue;
                if (c.Target.Field is not ("qty" or "price" or "purchase_price" or "work_price")) return null;
                if (byTarget.TryGetValue(c.Target, out var previous))
                {
                    if (!previous.Desired.Equals(c.Expected)) return null;
                    byTarget[c.Target] = new(c.Target, previous.Expected, c.Desired);
                }
                else byTarget.Add(c.Target, c);
            }
        }
        if (byTarget.Count == 0) return null;
        var ids = byTarget.Keys.Select(k => k.Id).ToHashSet();
        var rows = new Dictionary<long, (EstimateRow, EstimateRow)>();
        var headers = new List<(EstimateRow, EstimateRow)>();
        for (int i = 0; i < basis.Rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var old = basis.Rows[i]; var next = image.Rows[i];
            if (old.IsSystem)
            {
                if (old == next) continue;
                if (old with { Amount = next.Amount } != next) return null;
                headers.Add((old, next));
                continue;
            }
            if (!ids.Contains(old.Id))
            {
                if (old != next) return null;
                continue;
            }
            if (old.OutOfKp || old.IsAreaSummary || old.IsSub && old.ParentPositionId is null ||
                old with { Qty = next.Qty, Price = next.Price, WorkPrice = next.WorkPrice, Amount = next.Amount } != next ||
                !Matches("qty", old.Qty, next.Qty) || !Matches("price", old.Price, next.Price) ||
                !Matches("work_price", old.WorkPrice, next.WorkPrice)) return null;
            if (byTarget.TryGetValue(new(SqlWriteEntity.Position, old.Id, "purchase_price"), out var plan))
            {
                if (!Decode(plan.Expected, out var before) || before != old.PurchasePrice ||
                    !Decode(plan.Desired, out var after)) return null;
                next = next with { PurchasePrice = after };
            }
            if (!rows.TryAdd(old.Id, (old, next))) return null;

            bool Matches(string field, decimal? before, decimal? after) =>
                !byTarget.TryGetValue(new(SqlWriteEntity.Position, old.Id, field), out var change)
                    ? before == after
                    : Decode(change.Expected, out var original) && Decode(change.Desired, out var desired) &&
                      (original ?? 0m) == (before ?? 0m) && (desired ?? 0m) == (after ?? 0m);
        }
        return rows.Count == ids.Count ? new(basis, image, rows, headers, byTarget.Values.ToArray()) : null;
    }

    private static bool Decode(SqlWriteValue value, out decimal? number)
    {
        number = null;
        if (value.Value is null) return true;
        if (value.Value is not double d || !double.IsFinite(d) || Math.Abs(d) > (double)NumberText.MaxNumber) return false;
        number = Money.FromDouble(d);
        return true;
    }

    internal CostMaterialsData? Materials(CostMaterialsData source, CancellationToken token)
    {
        if (source.Locked || source.TransportAmount != Basis.Totals.Transport) return null;
        if (ArticleValues is { } values)
            return source with { TransportAmount = Document.Totals.Transport, TransportCost = values[(int)SqlTotalsArticle.TransportCost] };
        var missing = Positions.Keys.ToHashSet();
        var valid = true;
        var rows = CostRowPreview.MapSelected(source.Positions, Positions.Keys.ToHashSet(), static p => p.Id, p =>
        {
            token.ThrowIfCancellationRequested();
            var (old, next) = Positions[p.Id];
            valid &= missing.Remove(p.Id) && p.SystemId == old.SystemId && p.ParentId == old.ParentPositionId &&
                p.Name == old.Name && p.Unit == old.Unit && !p.IsAreaSummary && !p.Work &&
                p.Qty == old.Qty && p.Price == old.Price && p.Plan == old.PurchasePrice;
            return p with { Qty = next.Qty, Price = next.Price, Plan = next.PurchasePrice };
        });
        return valid && missing.Count == 0 ? source with { Positions = rows } : null;
    }

    internal CostSummaryData? Summary(CostSummaryData source, CancellationToken token, CostMaterialsData? materials = null)
    {
        if (source.DocumentTotals != Basis.Totals || source.SmrContract != Basis.Totals.Smr) return null;
        if (ArticleValues is { } values)
        {
            var extras = source.Extra.Where(e => e.Kind is "works" or "mat").ToList();
            var notes = source.Notes.Where(n => n != CostArticleProjection.MissingTransportNote).ToList();
            CostArticleProjection.Append(extras, notes, values[(int)SqlTotalsArticle.PnrCost], Document.Totals.Pnr,
                values[(int)SqlTotalsArticle.TransportCost], Document.Totals.Transport,
                values[(int)SqlTotalsArticle.ConsumablesCost], values[(int)SqlTotalsArticle.OtherCost], values[(int)SqlTotalsArticle.ReserveCost]);
            return source with { Extra = extras, Notes = notes, DocumentTotals = Document.Totals,
                SmrContract = Document.Totals.Smr, Origin = null };
        }
        var children = Positions.Values.Where(p => p.Before.IsSub).Select(p => (long)p.Before.ParentPositionId!.Value).ToHashSet();
        var edits = Changes.Where(c => c.Target.Field != "work_price" && !Positions[c.Target.Id].Before.IsSub).ToArray();
        if (edits.Length != 0)
        {
            var ids = edits.Select(c => c.Target.Id).Distinct().ToArray();
            var rows = SqlServerCostSummary.PreparedMoneyRows(source, ids, edits);
            if (rows.Count != ids.Length || rows.Any(p => p.Value.Work || p.Value.SystemId != Positions[p.Key].Before.SystemId ||
                p.Value.Qty != Positions[p.Key].After.Qty || p.Value.UPrice != Positions[p.Key].After.Price) ||
                SqlServerCostSummary.OverlaySummaryMoney(source, [rows], CostMissingPrice.None, out _, token) is not { } next) return null;
            source = next;
        }
        if (children.Count > 0)
        {
            // Summary rounds after each component in SQL order. A subtotal delta would lose pennies.
            if (materials is null || Materials(materials, token) is not { } updated) return null;
            var leaves = updated.Positions.Where(p => p.ParentId is long parent && children.Contains(parent))
                .ToDictionary(p => p.Id);
            var expected = new SqlServerCostSummary.SummaryComponentCosts();
            var projected = new SqlServerCostSummary.SummaryComponentCosts();
            foreach (var member in source.PlanComponents)
            {
                token.ThrowIfCancellationRequested();
                if (!children.Contains(member.Parent)) continue;
                if (!leaves.Remove(member.Id, out var leaf) || leaf.ParentId != member.Parent || leaf.SystemId != member.System ||
                    leaf.NativeProcurementId != member.Procurement || leaf.Fact.HasValue != member.Fact) return null;
                if (leaf.UnitCost is not decimal cost) continue;
                expected.Add(member.Parent, Positions.TryGetValue(member.Id, out var pair) ? pair.Before.Qty : leaf.Qty, cost);
                projected.Add(member.Parent, leaf.Qty, cost);
            }
            if (leaves.Count != 0) return null;
            var affected = new Dictionary<long, CostSummaryRow>();
            foreach (var root in source.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (!children.Contains(root.Id)) continue;
                if (root.ComponentCost != (expected.For(root.Id) ?? 0m) ||
                    !affected.TryAdd(root.Id, projected.For(root.Id) is decimal cost
                        ? SqlServerCostSummary.FinalizeRow(root, cost, source.RoundClientRows) : root)) return null;
            }
            if (affected.Count != children.Count ||
                SqlServerCostSummary.OverlaySummaryMoney(source, [affected], CostMissingPrice.None, out _, token) is not { } withChildren) return null;
            source = withChildren;
        }
        return source with { DocumentTotals = Document.Totals, SmrContract = Document.Totals.Smr, Origin = null };
    }
}
