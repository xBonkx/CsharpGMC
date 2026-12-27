using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    /// <summary>Reuse only immutable presentation collections of an exactly
    /// equal, revision-fenced SQL readback. The returned record is derived
    /// from observed, preserving its actual origin and document totals.</summary>
    public static CostSummaryData? TryReuseEqualReadback(CostSummaryData preview, CostSummaryData observed,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // Compare every scalar/record field, including SQL origin, document
        // totals and SMR, independently from collection identity.
        var equivalent = observed with
        {
            Systems = preview.Systems, Rows = preview.Rows, Extra = preview.Extra,
            Notes = preview.Notes, SystemParents = preview.SystemParents,
        };
        if (equivalent != preview ||
            !CostReadbackEquality.Ordered(preview.Systems, observed.Systems, token) ||
            !CostReadbackEquality.Ordered(preview.Rows, observed.Rows, token,static (before,after)=>before.SameNativeInputs(after)) ||
            !CostReadbackEquality.Ordered(preview.Extra, observed.Extra, token) ||
            !CostReadbackEquality.Ordered(preview.Notes, observed.Notes, token) ||
            !CostReadbackEquality.Mapping(preview.SystemParents, observed.SystemParents, token))
            return null;
        return equivalent;
    }

    // The admitted single transport scalar owns only the detached article image.
    // Preserve the completed exact row fold; never recalculate positions on Enter.
    internal static CostSummaryAmounts.Snapshot? PreviewOwnedTransport(CostSummaryAmounts.Snapshot baseline,
        long contract, SqlWriteValue cost, SqlWriteValue sell, SqlWriteChange change)
    {
        if (!baseline.Exact || contract <= 0 || change.Target.Entity != SqlWriteEntity.Contract || change.Target.Id != contract ||
            baseline.Data.DocumentTotals is { } totals && totals.Id != contract ||
            baseline.Data.Extra.Where(e => e.Kind == "trans").Take(2).ToArray() is not [var visible]) return null;
        bool isCost = change.Target.Field == SqlTotalsArticlePolicy.Column(SqlTotalsArticle.TransportCost);
        if (!isCost && change.Target.Field != SqlTotalsArticlePolicy.Column(SqlTotalsArticle.TransportAmount) ||
            !change.Expected.Equals(isCost ? cost : sell)) return null;
        static decimal? Amount(SqlWriteValue value) => value.Value switch
        {
            null => null,
            double raw when double.IsFinite(raw) => Money.FromDouble(raw),
            _ => throw new ArgumentException("Unexpected native transport operand.")
        };
        try
        {
            var beforeCost = Amount(cost); var beforeSell = Amount(sell) ?? 0m;
            if (visible.Cost != (beforeCost ?? 0m) || visible.Sell != beforeSell ||
                baseline.Data.DocumentTotals is { } document && document.Transport != beforeSell) return null;
            var desired = Amount(change.Desired);
            var next = PreviewCell(baseline.Data, [], isCost ? "t_cost" : "t_sell",
                desired?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
            if (next.Extra.Where(e => e.Kind == "trans").Take(2).ToArray() is not [var projected] ||
                projected.Cost != (isCost ? desired ?? 0m : beforeCost ?? 0m) || projected.Sell != (isCost ? beforeSell : desired ?? 0m)) return null;
            var notes = next.Notes.Where(n => n != CostArticleProjection.MissingTransportNote).ToList();
            if (CostArticleProjection.HasMissingTransportCost(isCost ? beforeSell : desired ?? 0m, isCost ? desired : beforeCost))
                notes.Add(CostArticleProjection.MissingTransportNote);
            if (!notes.SequenceEqual(next.Notes)) next = next with { Notes = notes };
            return CostSummaryAmounts.TryUpdateSnapshot(baseline, next, default);
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentException or InvalidOperationException)
        { return null; } // A display refusal is not a writer refusal.
    }

    public static CostSummaryData PreviewSmrMarkup(CostSummaryData data, IReadOnlySet<long> ids, decimal percent)
    {
        return MapSummaryPreview(data, ids, row =>
        {
            var cost = row.MarkupCostOverride ?? row.UWcost;
            if (cost is null or 0m) return row;
            var price = SqlServerCostOperations.PriceFromMarkup(cost.Value, percent);
            if (price < 0m || price > NumberText.MaxNumber)
                throw new ArgumentOutOfRangeException(nameof(percent), "Цена СМР вне допустимого диапазона.");
            return FinalizeRow(row with { MCost = row.ComponentCost, UWsell = price }, roundClientRows: data.RoundClientRows);
        });
    }

    /// <summary>Pending presentation only. SQL remains authoritative; use the same
    /// financial finalizer, actual invoice priority and component base as the reader.</summary>
    public static CostSummaryData PreviewCell(CostSummaryData data, IReadOnlyList<long> ids, string column, string text)
    {
        var trimmed = text.Trim();
        decimal? number = trimmed.Length == 0 ? null : NumberText.Parse(trimmed);
        if (column is "m_mcost" or "m_msell" or "t_cost" or "t_sell")
        {
            var index = -1;
            for (var i = 0; i < data.Extra.Count; i++)
                if (data.Extra[i].Kind == "trans") { index = i; break; }
            var old = index >= 0 ? data.Extra[index] : (Name: "Транспорт", Cost: 0m, Sell: 0m, Kind: "trans");
            var next = column is "m_mcost" or "t_cost"
                ? (old.Name, number ?? 0m, old.Sell, old.Kind)
                : (old.Name, old.Cost, number ?? 0m, old.Kind);
            // An absent transport article still follows the original add
            // semantics, including zero; only an existing exact no-op is reused.
            if (index >= 0 && next == old) return data;
            var extra = data.Extra.ToList();
            if (index >= 0) extra[index] = next; else extra.Add(next);
            return data with { Extra = extra };
        }
        var chosen = ids.ToHashSet();
        return MapSummaryPreview(data, chosen, previous =>
        {
            var raw = previous with { MCost = previous.ComponentCost };
            raw = column switch
            {
                "name" => raw with { Name = trimmed, Work = EstimateStatistics.IsWorkName(trimmed) },
                "unit" => raw with { Unit = trimmed },
                "supplier" => raw with { Supplier = trimmed },
                "qty" => raw with { Qty = number ?? throw new InvalidOperationException("Количество не может быть пустым.") },
                "m_ucost" => raw with { Plan = number, UCost = EffectiveUnitCost(raw.FactPrice, number) },
                "m_uprice" => raw with { UPrice = number ?? 0m },
                "w_ucost" => raw with { UWcost = number, MarkupCostOverride = null },
                "w_usell" => raw with { UWsell = number },
                _ => throw new InvalidOperationException("Неизвестное поле сводной.")
            };
            return FinalizeRow(raw, roundClientRows: data.RoundClientRows);
        });
    }

    // Display only: project all monetary native targets of each admitted visible position.
    // The SQL reader's finalizer owns rounding, component costs, and invoice-over-plan priority.
    internal static IReadOnlyDictionary<long, CostSummaryRow> PreparedMoneyRows(CostSummaryData data,
        IReadOnlyCollection<long> ids, IReadOnlyList<SqlWriteChange> changes, bool clearFamilies = false,
        Func<CostSummaryRow,CostSummaryRow,CostSummaryRow?>? confirmedReadback = null,
        Func<CostSummaryRow,bool>? matchesSource=null)
    {
        var selected = ids.ToHashSet();
        var numeric = changes.Where(c => c.Target.Entity == SqlWriteEntity.Position && selected.Contains(c.Target.Id) &&
            c.Target.Field is "qty" or "price" or "purchase_price" or "work_cost" or "work_sell").ToLookup(c => c.Target.Id);
        var found = new Dictionary<long, CostSummaryRow>();
        if (numeric.Count == 0) return found;
        var touched = changes.Where(c => c.Target.Entity == SqlWriteEntity.Position).Select(c => c.Target.Id).Distinct().Take(2).Count();
        void Project(CostSummaryRow original)
        {
            var physical=original;
            if(matchesSource?.Invoke(physical)==false)return;
            if (clearFamilies) original = original with { Kids = false, ComponentCost = 0m };
            if (original.Kids && touched != 1) return; // Cannot infer whether a folded child's cost changed.
            var row = original with { MCost = original.ComponentCost };
            try
            {
                foreach (var c in numeric[row.Id])
                {
                    if (!physical.MatchesNativeNumber(c.Target.Field,c.Expected) ||
                        c.Expected.Value is not (null or double) || c.Desired.Value is not (null or double) ||
                        c.Expected.Value is double a && !double.IsFinite(a) || c.Desired.Value is double b && !double.IsFinite(b)) return;
                    decimal? before = c.Expected.Value is double old ? Money.FromDouble(old) : null;
                    decimal? next = c.Desired.Value is double value ? Money.FromDouble(value) : null;
                    switch (c.Target.Field)
                    {
                        case "qty" when original.Qty == (before ?? 0m): row = row with { Qty = next ?? 0m }; break;
                        case "price" when original.UPrice == (before ?? 0m): row = row with { UPrice = next ?? 0m }; break;
                        case "purchase_price" when original.ProcurementIdentityKnown && original.Plan == before:
                            row = row with { Plan = next, UCost = EffectiveUnitCost(original.FactPrice, next) }; break;
                        case "work_cost" when original.UWcost == before:
                            row = row with { UWcost = next, MarkupCostOverride=NativeMarkupCostOverride(c.Desired.Value,next) }; break;
                        case "work_sell" when original.UWsell == before: row = row with { UWsell = next }; break;
                        default: return; // This displayed snapshot does not match the command's before-image.
                    }
                }
                var final=FinalizeRow(row, roundClientRows: data.RoundClientRows);
                if(confirmedReadback is not null)
                {
                    if(confirmedReadback(physical,final) is not {} confirmed) return;
                    final=confirmed;
                }
                found[row.Id] = final;
            }
            catch (OverflowException) { } // An unrepresentable preview must never veto or replay a write.
        }
        if (numeric.Count == 1)
        {
            if (CostRowPreview.TryGetUniqueById(data.Rows, numeric.First().Key, PreviewRowId, out var row) && row is not null) Project(row);
        }
        else
        {
            var seen = new HashSet<long>();
            foreach (var row in CostRowPreview.IndexedCandidatesOrAll(data.Rows, selected, PreviewRowId))
                if (numeric.Contains(row.Id))
                {
                    if (seen.Add(row.Id)) Project(row); else found.Remove(row.Id);
                }
        }
        return found;
    }

    // Two accepted commands can share a row, never a native field. Compute once
    // from their exact inputs, not by adding already-rounded monetary postimages.
    internal static IReadOnlyDictionary<long, CostSummaryRow>? ComposeSummaryPriceInputs(CostSummaryData data, long id,
        IEnumerable<IReadOnlyList<SqlWriteChange>> operations)
    {
        if (!CostRowPreview.TryGetUniqueById(data.Rows, id, PreviewRowId, out var original) ||
            original is not { ProcurementIdentityKnown: true, NativeProcurementId: null, FactPrice: null, Fact: false, Kids: false })
            return null;
        var inputs = new List<SqlWriteChange>(8);
        var fields = new HashSet<string>();
        foreach (var op in operations)
        {
            if (op.Count is < 1 or > 2 || op.Any(c => c.Target.Entity != SqlWriteEntity.Position || c.Target.Id != id)) return null;
            var scalar = op.FirstOrDefault(c => c.Target.Field is "price" or "purchase_price" or "work_cost" or "work_sell");
            if (scalar is null || !fields.Add(scalar.Target.Field)) return null;
            var keyed = scalar.Target.Field is "price" or "purchase_price";
            if (keyed ? op.Count != 2 || !op.Any(c => c.Target.Field == "formula_" + scalar.Target.Field &&
                    c.Expected.Value is null && c.Desired.Value is null) : op.Count != 1) return null;
            inputs.Add(scalar);
        }
        if (fields.Count < 2) return null;
        var rows = PreparedMoneyRows(data with { Rows = [original] }, [id], inputs);
        return rows.ContainsKey(id) ? rows : null;
    }

    // Group counterpart of the literal scalar composition. All edits own
    // exactly the same selector and distinct native fields. Evaluate each
    // physical row once from its frozen preimage, never sum rounded drafts.
    internal static IReadOnlyDictionary<long,CostSummaryRow>? ComposeSummaryPriceInputs(CostSummaryData data,
        IReadOnlyList<SqlPurchasePriceKeyCommand> writers)
    {
        if(writers.Count<2 || SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(writers) is not [var cohort])return null;
        var ids=cohort[0].PositionIds.ToHashSet();
        var plan=cohort.Any(w=>w.Field==SqlPositionNumericField.PurchasePrice);
        var rows=PreparedMoneyRows(data,ids,cohort.SelectMany(w=>w.Intent.Changes).ToArray(),matchesSource:r=>
            r is {Kids:false,ProcurementIdentityKnown:true,ComponentCost:0m} && (!plan || !r.Fact && r.FactPrice is null));
        return rows.Count==ids.Count?rows:null;
    }

    // Display evidence only. A work row has no supplier-picker witness. Its Summary
    // quantity comes from the plain-root query excluding purchases, children, stages and acts.
    private readonly record struct RenameLeaf(long System, long Object, string? Name, string? Unit, string? Form, long? Catalog);

    private static RenameLeaf? WorkRenameLeaf(SqlScopedNumericCell? quantity, long id, long contract, Guid? epoch)
    {
        if (quantity is not { Field: SqlPositionNumericField.Quantity, Identity: { Schema32Fixture: true,
            EstimateScalarOnly: false, ComponentNumeric: false, ParentId: null, StageSourceId: null,
            Form.Value: "" or "kp", Name.Value: string name, Unit.Value: string unit } n } ||
            n.PositionId != id || n.ContractId != contract || n.ProtocolEpoch != epoch ||
            !EstimateStatistics.IsWorkName(name) || n.CatalogId.Value is not (null or long) ||
            quantity.Value.Value is not (null or double)) return null;
        return new(n.SystemId, n.ObjectId, name, unit, (string)n.Form.Value, (long?)n.CatalogId.Value);
    }

    internal static bool MatchesSummaryWorkRenameSource(SqlEstimateIdentityOriginal native, SqlScopedNumericCell? quantity,
        long id, long system, string name, string unit) =>
        WorkRenameLeaf(quantity, id, native.Owner.ContractId, native.Owner.ProtocolEpoch) is { } leaf &&
        native.Owner is { CompanyId: null } && native.Owner.ObjectId == leaf.Object && native.Owner.Form == leaf.Form &&
        leaf.Name == name && leaf.Unit == unit && leaf.System == system && !native.HasChildren(id) &&
        SqlEstimateIdentityCommand.SupportsCostTabRootText(native, id, "name") &&
        native.Rows[id] is { } row && row.Name.MatchesNative(name) && row.Unit.MatchesNative(unit) &&
        row.System == system && row.Quantity.Equals(quantity!.Value) && row.Catalog.MatchesNative(leaf.Catalog);

    // The ordinary company graph already supplies the exact independent-root
    // proof, including absence of procurement, children, acts and movements.
    // This is the same proof as company quantity, but classification uses name.
    internal static bool MatchesSummaryCompanyRenameSource(SqlEstimateIdentityOriginal native,SqlFinancialGraphOriginal company,
        long id,long system,string name,string unit)
    {
        if (company.FixtureNonce!=native.Nonce || company.Identity!=native.Owner ||
            !SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(company,id) ||
            !SqlEstimateIdentityCommand.SupportsCostTabRootText(native,id,"name") || native.HasChildren(id) ||
            !native.Rows.TryGetValue(id,out var row) || row.System!=system ||
            !row.Name.MatchesNative(name) || !row.Unit.MatchesNative(unit) ||
            row.Quantity.Value is not (null or double)) return false;
        bool Same(string field,SqlWriteValue value)=>company.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var current) &&
            current.Equals(value);
        return Same("name",row.Name) && Same("unit",row.Unit) && Same("qty",row.Quantity) &&
            Same("system_id",SqlWriteValue.From(system));
    }

    // Only the prepared native value decides membership, never what was typed in the editor.
    internal static IReadOnlyDictionary<long, CostSummaryRow>? PreparedSummaryTextRows(CostSummaryData data,
        IReadOnlyList<SqlWriteChange> changes, SqlEstimateIdentityCommand? identity = null,
        SummarySupplierWitness? vacant = null, CancellationToken token = default, SqlScopedNumericCell? workQuantity = null,
        SqlFinancialGraphOriginal? company = null)
    {
        if (identity is { IsSummaryGroupText: true })
            return ReferenceEquals(identity.Intent.Changes, changes) ? identity.PreviewSummaryGroupText(data,token) : null;
        if (changes is not [{ Target: { Entity: SqlWriteEntity.Position, Field: "name" or "unit" } target } c] ||
            c.Expected.Value is not (null or string) || c.Desired.Value is not (null or string) ||
            !CostRowPreview.TryGetUniqueById(data.Rows, target.Id, PreviewRowId, out var row, token) || row is null)
            return null;
        var name = target.Field == "name";
        var value = (string?)c.Desired.Value ?? "";
        if ((name ? row.Name : row.Unit) != ((string?)c.Expected.Value ?? "")) return null;
        var work = name ? EstimateStatistics.IsWorkName(value) : row.Work;
        if (work != row.Work)
        {
            // Only the admitted ordinary cost-tab root writer owns this rename and catalog
            // assignment. SQL fences children, stage/act references and the catalog receipt.
            // Contractual Totals do not depend on this label; the Summary
            // sale column can switch its existing rounding policy.
            if (EstimateStatistics.IsWorkName(row.Name) != row.Work || identity is not { IsCostTabRootText: true } ||
                !ReferenceEquals(identity.Intent.Changes, changes) || row is not { ProcurementIdentityKnown: true } ||
                row.Fact!=row.FactPrice.HasValue || row.UCost!=EffectiveUnitCost(row.FactPrice,row.Plan) ||
                data.DocumentTotals is not { Kind: "kp" } totals ||
                data.Origin?.ContractId != totals.Id || totals.Smr != data.SmrContract) return null;
            if(identity.IsCostTabFamilyText)
                return identity.MatchesCostTabFamilyRenamePreview(data,row.Id)
                    ? new Dictionary<long,CostSummaryRow> { [row.Id]=Reclassify() } : null;
            if(row.NativeProcurementId is not null || row.Fact || row.FactPrice is not null ||
                row.Supplier.Length!=0 || row.Kids || row.ComponentCost!=0m) return null;
            if (identity.RequiresCompanyCostTabLeaf)
                return company is not null && totals.Id==company.Identity.ContractId && totals.Form==company.Identity.Form &&
                    identity.MatchesCompanyRenamePreview(company,row)
                    ? new Dictionary<long,CostSummaryRow> { [row.Id]=Reclassify() } : null;
            if(!identity.RequiresStandaloneCostTabLeaf) return null;
            RenameLeaf? leaf = !work ? WorkRenameLeaf(workQuantity, target.Id, totals.Id, identity.Intent.ProtocolEpoch) :
                vacant is { IsProcurementAbsent: true, NativeInvoiceFact: null, SupplierId: null,
                    SupplierName: null, Source.Length: 0, Form: "" or "kp" }
                    ? new(vacant.SystemId, vacant.ObjectId, vacant.PositionName, vacant.Unit, vacant.Form, vacant.CatalogId) : null;
            if (leaf is not { } before || row.SystemId != before.System || row.Name != before.Name ||
                row.Unit != before.Unit || totals.Form != before.Form ||
                !work && (!row.MatchesNativeNumber("qty",workQuantity!.Value) || row.Qty != (workQuantity.Value.Value is double q ? Money.FromDouble(q) : 0m))) return null;
            bool Witness(SqlWriteEntity entity, long id, string field, object? expected) =>
                identity.Intent.Expectations.Any(e => e.Target.Entity == entity && e.Target.Id == id &&
                    e.Target.Field == field && e.Expected.MatchesNative(expected));
            if (!Witness(SqlWriteEntity.Contract, totals.Id, "object_id", before.Object) ||
                !Witness(SqlWriteEntity.Contract, totals.Id, "form", before.Form) ||
                !Witness(SqlWriteEntity.Contract, totals.Id, "company_id", null) ||
                !Witness(SqlWriteEntity.Position, row.Id, "unit", before.Unit) ||
                !Witness(SqlWriteEntity.Position, row.Id, "system_id", before.System) ||
                !Witness(SqlWriteEntity.Position, row.Id, "catalog_item_id", before.Catalog)) return null;
        }
        return new Dictionary<long, CostSummaryRow> { [row.Id] = name ? Reclassify() : row with { Unit = value } };

        CostSummaryRow Reclassify()
        {
            var renamed=row with { Name=value,Work=work };
            // Only a switch between the two native rounding policies changes
            // money. Keep an already prepared native amount in all other cases.
            return work!=row.Work && data.RoundClientRows ?
                renamed with { MSell=SummaryRowSale(renamed,data.RoundClientRows) } : renamed;
        }
    }

    internal static IReadOnlyDictionary<long, CostSummaryRow>? PreparedSummarySupplierRows(CostSummaryData data,
        IReadOnlyList<SqlWriteChange> changes,
        IEnumerable<(long Position, long Procurement, long? Supplier, string? Before)> selected,
        long? supplier, string name, CancellationToken token = default, Func<CostSummaryRow,bool>? sourceMatches = null)
    {
        token.ThrowIfCancellationRequested();
        if (supplier is null ? name.Length != 0 : name.Length == 0) return null;
        var targets = new Dictionary<long, (long Position, long? Supplier, string? Before)>();
        foreach (var t in selected)
        {
            token.ThrowIfCancellationRequested();
            if (t.Procurement <= 0 || !targets.TryAdd(t.Procurement, (t.Position, t.Supplier, t.Before))) return null;
        }
        var positions = new Dictionary<long, string?>();
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            if (change.Target.Entity != SqlWriteEntity.Procurement || !targets.TryGetValue(change.Target.Id, out var t))
                return null;
            if (change.Target.Field == "source") continue; // not selected by the financial row reader
            if (change.Target.Field != "supplier_id" || !change.Expected.MatchesNative(t.Supplier) ||
                !change.Desired.MatchesNative(supplier) || !positions.TryAdd(t.Position, t.Before)) return null;
        }
        if (positions.Count == 0 || positions.Count != targets.Count) return null;
        return SelectSummaryPreviewRows(data, positions, (row, before) =>
            !row.Work && row.Supplier == (before ?? "") && sourceMatches?.Invoke(row) != false ? row with { Supplier = name } : null, token);
    }

    // Shared display evidence: each selected ID must resolve exactly once. The caller validates its native before-image.
    internal static IReadOnlyDictionary<long, CostSummaryRow>? SelectSummaryPreviewRows<T>(CostSummaryData data,
        IReadOnlyDictionary<long, T> selected, Func<CostSummaryRow, T, CostSummaryRow?> project, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new Dictionary<long, CostSummaryRow>(selected.Count);
        if (selected.Count == 1 || selected is Dictionary<long, T> map &&
            ReferenceEquals(map.Comparer, EqualityComparer<long>.Default) && CostRowPreview.HasMatchingIndex(data.Rows, PreviewRowId))
        {
            foreach (var (id, before) in selected)
                if (!CostRowPreview.TryGetUniqueById(data.Rows, id, PreviewRowId, out var row, token) ||
                    row is null || !Add(row, before)) return null;
        }
        else foreach (var row in data.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (selected.TryGetValue(row.Id, out var before) && !Add(row, before)) return null;
        }
        return result.Count == selected.Count ? result : null;

        bool Add(CostSummaryRow row, T before) => project(row, before) is { } image && result.TryAdd(row.Id, image);
    }

    // Aggregate display needs every changed financial input, not just the clicked row.
    // Unknown document/expense/structural changes must not be presented as a complete picture.
    internal static bool CompleteSummaryMoneyScope(IReadOnlyList<SqlWriteChange> changes,
        IReadOnlyDictionary<long, CostSummaryRow> images, out bool documentUnchanged)
    {
        documentUnchanged = true;
        foreach (var c in changes)
        {
            if (c.Expected.Equals(c.Desired)) continue;
            if (c.Target.Entity != SqlWriteEntity.Position || !images.ContainsKey(c.Target.Id)) return false;
            if (c.Target.Field is "formulas" or "formula_qty" or "formula_price" or "formula_purchase_price") continue;
            if (c.Target.Field is not ("qty" or "price" or "purchase_price" or "work_cost" or "work_sell")) return false;
            if (c.Target.Field is "qty" or "price") documentUnchanged = false;
        }
        return images.Count != 0;
    }

    internal static CostSummaryData? OverlaySummaryMoney(CostSummaryData data,
        IEnumerable<IReadOnlyDictionary<long, CostSummaryRow>> drafts, CostMissingPrice mask,
        out bool sameMissingMembers, CancellationToken token)
    {
        var images = new Dictionary<long, CostSummaryRow>();
        sameMissingMembers = false;
        foreach (var draft in drafts)
            foreach (var pair in draft)
            {
                token.ThrowIfCancellationRequested();
                if (pair.Key != pair.Value.Id || !images.TryAdd(pair.Key, pair.Value)) return null;
            }
        var same = true;
        var ids = images.Keys.ToHashSet();
        var ambiguous = false;
        var result = MapSummaryPreview(data, ids, row =>
        {
            token.ThrowIfCancellationRequested();
            if (!images.Remove(row.Id, out var next)) { ambiguous = true; return row; }
            same &= CostMissingPriceIndex.MatchesAny(row, mask) == CostMissingPriceIndex.MatchesAny(next, mask);
            return next;
        });
        sameMissingMembers = same;
        return !ambiguous && images.Count == 0 ? result : null;
    }

    // Only changed records are replaced. An unchanged projection keeps its
    // exact identity, so the UI can avoid rebuilding it while SQL still saves.
    internal static readonly Func<CostSummaryRow, long> PreviewRowId = static row => row.Id;

    private static CostSummaryData MapSummaryPreview(CostSummaryData data,
        IReadOnlySet<long> ids, Func<CostSummaryRow, CostSummaryRow> transform)
    {
        var next = CostRowPreview.MapSelectedById(data.Rows, ids, PreviewRowId, transform);
        return ReferenceEquals(next, data.Rows) ? data : data with { Rows = next };
    }
}
