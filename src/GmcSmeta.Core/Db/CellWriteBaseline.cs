using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Evidence from the revision-fenced document read, never a freshly substituted
/// revision. Independent scalar cells may differ; structure and dependencies may not.
/// The object is immutable so queued input keeps its original comparison values.
/// </summary>
public sealed class CellWriteBaseline
{
    private static readonly HashSet<string> Cells =
        ["qty", "price", "purchase_price", "work_price", "name", "unit", "note"];
    internal UndoSnapshot Snapshot { get; }
    internal string Context { get; }
    public int ContractId => Snapshot.ContractId;

    // The full document image already belongs to this revision-fenced read.
    // Reuse it for history reconciliation, never as proof of a local write.
    public UndoSnapshot ReadbackSnapshot => Snapshot;
    public bool IsAgreementDocument => Snapshot.Rows("contract").Any(row =>
        Convert.ToString(row.GetValueOrDefault("kind"), CultureInfo.InvariantCulture) is "main" or "dop");

    internal CellWriteBaseline(UndoSnapshot snapshot, string context)
    {
        Snapshot = snapshot;
        Context = context;
    }

    internal static bool Supports(string field) => Cells.Contains(field);

    public static bool SupportsQueueContinuation(string field) =>
        field is "note" or "purchase_price" or "qty" or "price" or "work_price";

    // Separate from the narrow receipt projection: the expanded numeric paths
    // still require full readback and a live SQL dependency check.
    internal bool CanContinueQueue(long id, string field)
    {
        if (!SupportsQueueContinuation(field) || Snapshot.Rows("contract").Count != 1 ||
            Snapshot.Rows("contract")[0].GetValueOrDefault("stage_of") is not null ||
            Snapshot.Rows("stage_context").Count != 0 ||
            Position(Snapshot, id) is not { } row) return false;
        if (field is "note" or "purchase_price") return true;
        // Only ordinary top-level leaf positions. Missing keys cannot prove
        // that a quantity has no area parent or a price no linked source.
        if (!row.TryGetValue("parent_id", out var parent) || parent is not null ||
            !row.TryGetValue("stage_src", out var source) || source is not null ||
            Snapshot.Rows("positions").Any(p =>
                p.GetValueOrDefault("parent_id") is { } raw &&
                Convert.ToInt64(raw, CultureInfo.InvariantCulture) == id)) return false;
        return !Snapshot.Rows("act_lines").Any(line =>
            line.GetValueOrDefault("position_id") is { } raw &&
            Convert.ToInt64(raw, CultureInfo.InvariantCulture) == id);
    }

    /// <summary>Strict comparison of this document and its related context,
    /// independent of the database-wide revision. Used by commands whose
    /// dependencies are wider than a single editable cell.</summary>
    public bool MatchesDocument(CellWriteBaseline? now) =>
        now is not null && ContractId == now.ContractId &&
        Context == now.Context && SameFullSnapshot(Snapshot, now.Snapshot);

    /// <summary>
    /// Evidence for publishing a newer revision-fenced read after a confirmed local
    /// write: this is the transaction's committed image, <paramref name="writtenSince"/>
    /// the document before the first write of the same queue drain and <paramref name="now"/>
    /// the fenced read. A colleague's change is accepted only inside independent scalar
    /// cells (the scope rule of Conflict) and never on a cell this drain has written.
    /// </summary>
    public bool AcceptsIndependentReadback(UndoSnapshot? writtenSince, CellWriteBaseline? now)
    {
        if (writtenSince is null || now is null || writtenSince.ContractId != ContractId ||
            ContractId != now.ContractId || Context != now.Context ||
            !SameDependencies(Snapshot, now.Snapshot)) return false;
        var committed = Snapshot.Rows("positions");
        var fresh = now.Snapshot.Rows("positions");
        // A renamed/reclassified item is not independent of any cell of its row.
        for (var i = 0; i < committed.Count; i++)
            if (!SameCell(committed[i], fresh[i], "name") || !SameCell(committed[i], fresh[i], "unit") ||
                !Equals(committed[i].GetValueOrDefault("catalog_item_id"), fresh[i].GetValueOrDefault("catalog_item_id")))
                return false;
        // Only the cells this drain wrote must be intact; a colleague's own change
        // merged into an image before ours only makes the check stricter.
        foreach (var table in writtenSince.TableNames)
        {
            if (!Snapshot.TableNames.Contains(table)) return false;
            var original = writtenSince.Rows(table);
            var mine = Snapshot.Rows(table);
            var theirs = now.Snapshot.Rows(table);
            if (original.Count != mine.Count || mine.Count != theirs.Count) return false;
            for (var i = 0; i < mine.Count; i++)
            {
                if (!original[i].TryGetValue("id", out var first) ||
                    !SameDependencyValue(first, mine[i].GetValueOrDefault("id"))) return false;
                if (writtenSince.IsSqlReadback && Snapshot.IsSqlReadback && ReferenceEquals(original[i], mine[i]))
                    continue; // no changed field in this immutable transaction row
                foreach (var pair in mine[i])
                    if (!SameDependencyValue(original[i].GetValueOrDefault(pair.Key), pair.Value) &&
                        !SameDependencyValue(pair.Value, theirs[i].GetValueOrDefault(pair.Key))) return false;
            }
        }
        return true;
    }

    // Persistent evidence for quantity-only Excel Undo. Version the encoding;
    // a projection/schema change must fail closed rather than reinterpret
    // an older fingerprint. NUL separates JSON/integer text (JSON escapes NUL).
    internal string DocumentFingerprintV1()
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        void Add(string value)
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(value));
            hash.AppendData(new byte[] { 0 });
        }
        Add("GmcSmeta.DocumentFingerprint.v1");
        Add(ContractId.ToString(CultureInfo.InvariantCulture));
        Add(Context);
        Add(Snapshot.Canonical);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // This witness retains the original row, not a document-sized copy. It can
    // replace only the raw cost value during the ordinary exact traversal.
    internal sealed record ProcurementFactReceipt(CellWriteBaseline Original,
        Dictionary<string, object?> OriginalRow, SqlWriteValue ExpectedCost)
    {
        internal bool Matches(CellWriteBaseline? after) => after is not null &&
            Original.Context == after.Context && SameFullSnapshot(Original.Snapshot, after.Snapshot, this);
    }

    // Keep strict canonical JSON semantics (table/row/column order, exact
    // scalar representation and nulls), but do not allocate two document-sized
    // JSON strings under the shared revision lock.
    internal static bool SameFullSnapshot(UndoSnapshot before, UndoSnapshot now) =>
        SameFullSnapshot(before, now, null);

    private static bool SameFullSnapshot(UndoSnapshot before, UndoSnapshot now, ProcurementFactReceipt? factReceipt)
    {
        if (factReceipt is null && ReferenceEquals(before, now)) return true;
        if (before.ContractId != now.ContractId ||
            !before.TableNames.SequenceEqual(now.TableNames, StringComparer.Ordinal)) return false;
        var factVerified = false;
        foreach (var table in before.TableNames)
        {
            var left = before.Rows(table);
            var right = now.Rows(table);
            if (left.Count != right.Count) return false;
            if (factReceipt is not null && table == "procurement")
            {
                for (var i = 0; i < left.Count; i++)
                {
                    if (!ReferenceEquals(left[i], factReceipt.OriginalRow))
                    {
                        if (!SameCanonicalRow(left[i], right[i])) return false;
                        continue;
                    }
                    if (factVerified || !SameFactReceiptRow(left[i], right[i], factReceipt)) return false;
                    factVerified = true;
                }
                continue;
            }
            if (ReferenceEquals(left, right)) continue;
            if (left is GridSnapshotBuffer<Dictionary<string, object?>> leftPaged &&
                right is GridSnapshotBuffer<Dictionary<string, object?>> rightPaged)
            {
                if (!leftPaged.SameValues(rightPaged, SameCanonicalRow)) return false;
                continue;
            }
            for (var i = 0; i < left.Count; i++)
                if (!SameCanonicalRow(left[i], right[i])) return false;
        }
        return factReceipt is null || factVerified;
    }

    private static bool SameFactReceiptRow(Dictionary<string, object?> left, Dictionary<string, object?> right,
        ProcurementFactReceipt factReceipt)
    {
        if (!SameCanonicalKeys(left, right) ||
            !right.TryGetValue("cost_price", out var raw) || !factReceipt.ExpectedCost.MatchesNative(raw))
            return false;
        foreach (var pair in left)
            if (pair.Key != "cost_price" && !SameDependencyValue(pair.Value, right[pair.Key])) return false;
        return true;
    }

    internal static bool SameCanonicalRow(Dictionary<string, object?> left, Dictionary<string, object?> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (!SameCanonicalKeys(left, right)) return false;
        foreach (var pair in left)
            if (!SameDependencyValue(pair.Value, right[pair.Key])) return false;
        return true;
    }

    // Keep this a separate pass: a wrong column sequence must be rejected
    // before comparing (possibly malformed) scalar values. Concrete dictionary
    // enumerators avoid boxed KeyCollection enumerators for every native row.
    private static bool SameCanonicalKeys(Dictionary<string, object?> left, Dictionary<string, object?> right)
    {
        if (left.Count != right.Count) return false;
        var a = left.GetEnumerator();
        var b = right.GetEnumerator();
        while (a.MoveNext())
            if (!b.MoveNext() || !StringComparer.Ordinal.Equals(a.Current.Key, b.Current.Key))
                return false;
        return !b.MoveNext();
    }

    private static Dictionary<string, object?>? Position(UndoSnapshot snapshot, long id) =>
        snapshot.Rows("positions").FirstOrDefault(row =>
            Convert.ToInt64(row["id"], CultureInfo.InvariantCulture) == id);

    private static string Formula(Dictionary<string, object?> row, string field)
    {
        var text = Convert.ToString(row.GetValueOrDefault("formulas"), CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(text)) return "";
        // Invalid JSON fails closed; the caller must not guess at its meaning.
        return (JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Некорректные формулы."))
            [field]?.ToJsonString() ?? "";
    }

    private static string Cell(Dictionary<string, object?> row, string field) =>
        JsonSerializer.Serialize(new { Value = row.GetValueOrDefault(field), Formula = Formula(row, field) });

    // The usual SQL row has no formulas. Comparing its exact scalar JSON
    // value avoids allocating two serialized cell wrappers under meta.rev.
    // Unknown/nonempty formula maps retain the original comparison.
    private static bool SameCell(Dictionary<string, object?> before,
        Dictionary<string, object?> now, string field)
    {
        static bool EmptyMap(Dictionary<string, object?> row)
        {
            var text = Convert.ToString(row.GetValueOrDefault("formulas"), CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(text) || text == "{}";
        }
        var left = before.GetValueOrDefault(field);
        var right = now.GetValueOrDefault(field);
        static bool SqlScalar(object? value) => value is null or string or long or int or short or byte
            or bool or double or float or decimal or DateTime or Guid;
        return EmptyMap(before) && EmptyMap(now) && SqlScalar(left) && SqlScalar(right)
            ? SameDependencyValue(left, right)
            : Cell(before, field) == Cell(now, field);
    }

    private static string Display(Dictionary<string, object?> row, string field)
    {
        var formula = Formula(row, field);
        if (formula.Length > 0) return (JsonSerializer.Deserialize<string>(formula) ?? formula) +
            " (" + Convert.ToString(row.GetValueOrDefault(field), CultureInfo.CurrentCulture) + ")";
        return Convert.ToString(row.GetValueOrDefault(field), CultureInfo.CurrentCulture) ?? "(пусто)";
    }

    // Compare the same projection as the former canonical JSON, but one row
    // at a time. Avoid building two copies of the entire document while holding
    // the writer lock. Unknown columns and formulas still participate.
    private static bool SameDependencies(UndoSnapshot before, UndoSnapshot now)
    {
        if (before.TableNames.Count != now.TableNames.Count) return false;
        foreach (var key in before.TableNames)
        {
            if (!now.TableNames.Contains(key)) return false;
            var left = before.Rows(key);
            var right = now.Rows(key);
            if (left.Count != right.Count) return false;
            bool position = key == "positions";
            var sqlImages = before.IsSqlReadback && now.IsSqlReadback;
            if (sqlImages && !position && ReferenceEquals(left, right)) continue;
            for (var i = 0; i < left.Count; i++)
            {
                var old = left[i];
                var actual = right[i];
                if (sqlImages && ReferenceEquals(old, actual))
                {
                    // Shared SQL rows are unchanged, but malformed formulas
                    // must still be rejected even on a reference-equal row.
                    if (position && !SameOtherFormulas(old, actual)) return false;
                    continue;
                }
                int count = 0;
                foreach (var pair in old)
                {
                    if (position && IsEditableDependencyExclusion(pair.Key)) continue;
                    count++;
                    if (!actual.TryGetValue(pair.Key, out var value) ||
                        !SameDependencyValue(pair.Value, value)) return false;
                }
                foreach (var pair in actual)
                    if (!position || !IsEditableDependencyExclusion(pair.Key)) count--;
                if (count != 0) return false;
                if (position && !SameOtherFormulas(old, actual)) return false;
            }
        }
        return true;
    }

    private static bool IsEditableDependencyExclusion(string key) =>
        Cells.Contains(key) || key is "formulas" or "catalog_item_id";

    // SQL snapshots mostly contain scalar CLR values. Fast-path only exact
    // equal representations; retain JSON semantics for other values/types
    // (e.g. decimal scale or signed zero), not loose numeric conversion.
    private static bool SameDependencyValue(object? left, object? right)
    {
        if (left is null || right is null) return left is null && right is null;
        if (left.GetType() == right.GetType() && (left switch
            {
                string v => v == (string)right,
                long v => v == (long)right,
                int v => v == (int)right,
                short v => v == (short)right,
                byte v => v == (byte)right,
                bool v => v == (bool)right,
                double v => double.IsFinite(v) &&
                    BitConverter.DoubleToInt64Bits(v) == BitConverter.DoubleToInt64Bits((double)right),
                float v => float.IsFinite(v) &&
                    BitConverter.SingleToInt32Bits(v) == BitConverter.SingleToInt32Bits((float)right),
                DateTime v => v.ToBinary() == ((DateTime)right).ToBinary(),
                Guid v => v == (Guid)right,
                _ => false
            })) return true;
        return JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);
    }

    private static bool SameOtherFormulas(Dictionary<string, object?> before, Dictionary<string, object?> now)
    {
        var oldText = Convert.ToString(before.GetValueOrDefault("formulas"));
        var actualText = Convert.ToString(now.GetValueOrDefault("formulas"));
        // Unchanged JSON needs validation only once, not two projected
        // serializations. Malformed JSON still fails closed, even if identical.
        if (oldText == actualText)
        {
            if (!string.IsNullOrWhiteSpace(oldText) && oldText != "{}")
                _ = JsonNode.Parse(oldText) as JsonObject ?? throw new JsonException("Некорректные формулы.");
            return true;
        }
        static string OtherFormulas(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "[]";
            var formulas = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Некорректные формулы.");
            return JsonSerializer.Serialize(formulas.Where(pair => !Cells.Contains(pair.Key)).OrderBy(pair => pair.Key));
        }
        return OtherFormulas(oldText) == OtherFormulas(actualText);
    }

    internal string? Conflict(CellWriteBaseline now, long id, string field, string input) =>
        Conflict(now, id, field, input, out _);

    internal string? Conflict(CellWriteBaseline now, long id, string field, string input, out bool isolated)
    {
        isolated = false;
        if (ContractId != now.ContractId || !Supports(field)) return "Нет исходных данных для безопасного сравнения.";
        var before = Position(Snapshot, id);
        var current = Position(now.Snapshot, id);
        if (before is null || current is null) return "Позиция удалена или перенесена. Правка не записана.";
        if (!SameCell(before, current, field))
        {
            // A cell mismatch alone is insufficient: reject continuation if
            // the document, scope, identity or dependent data changed as well.
            isolated = CanContinueQueue(id, field) && now.CanContinueQueue(id, field) &&
                Context == now.Context && SameDependencies(Snapshot, now.Snapshot) &&
                SameCell(before, current, "name") &&
                SameCell(before, current, "unit") &&
                Equals(before.GetValueOrDefault("catalog_item_id"), current.GetValueOrDefault("catalog_item_id"));
            return $"Эту ячейку изменили. Исходное: «{Display(before, field)}». " +
                $"Сейчас на сервере: «{Display(current, field)}». Ваш ввод: «{input}». " +
                "Правка не записана. После обновления можно оставить серверное значение или ввести своё заново.";
        }
        // A renamed/reclassified item is not independent of its quantity or
        // price: name/unit also determine catalog identity and area rules.
        if (!SameCell(before, current, "name") || !SameCell(before, current, "unit") ||
            !Equals(before.GetValueOrDefault("catalog_item_id"), current.GetValueOrDefault("catalog_item_id")))
            return "Название или единицу измерения изменили. Обновите строку перед записью.";
        if (Context != now.Context || !SameDependencies(Snapshot, now.Snapshot))
            return "Изменились структура, блокировка или связанные расчёты документа. Правка не записана; сравните данные после обновления.";
        return null;
    }

    // Snapshot SQL orders positions by unique numeric id. Prove that shape
    // before omitting the two full id dictionaries on a singleton purchase.
    // Unusual/test snapshots keep the original dictionary-based checks.
    private static bool TryOrderedSingletonPurchase(UndoSnapshot before, UndoSnapshot now,
        long targetId, bool preserveGrouping, out string? problem)
    {
        problem = null;
        var left = before.Rows("positions");
        var right = now.Rows("positions");
        if (left.Count != right.Count) return false;
        long previous = 0;
        bool found = false;
        bool membershipChanged = false;
        static long? SqlId(Dictionary<string, object?> row) =>
            row.GetValueOrDefault("id") switch { long id => id, int id => id, _ => null };
        for (int i = 0; i < left.Count; i++)
        {
            var old = left[i];
            var actual = right[i];
            var id = SqlId(old);
            if (id is null || id.Value <= previous || id != SqlId(actual)) return false;
            previous = id.Value;
            found |= previous == targetId;
            if (preserveGrouping && !membershipChanged &&
                (!SameCell(old, actual, "name") || !SameCell(old, actual, "unit") ||
                    !Equals(old.GetValueOrDefault("catalog_item_id"), actual.GetValueOrDefault("catalog_item_id"))))
                membershipChanged = true;
        }
        if (!found) return false;
        // The target price and identity and the complete dependency scope
        // were already checked by Conflict before this method is called.
        if (membershipChanged)
            problem = "Мог измениться состав группы. Обновите сводную перед записью.";
        return true;
    }

    // Grouped material purchases have a fixed selection derived from names/units.
    // Validate the shared context once and every target before the first write.
    internal string? PurchaseConflict(CellWriteBaseline now,
        IReadOnlyList<(long PositionId, string Input)> edits, bool preserveGrouping = false)
    {
        if (edits.Count == 0) return "Не выбраны позиции.";
        var first = edits[0];
        var problem = Conflict(now, first.PositionId, "purchase_price", first.Input);
        if (problem is not null) return problem;
        if (edits.Count == 1 && TryOrderedSingletonPurchase(Snapshot, now.Snapshot,
            first.PositionId, preserveGrouping, out problem)) return problem;
        var originals = Snapshot.Rows("positions").ToDictionary(
            row => Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
        var current = now.Snapshot.Rows("positions").ToDictionary(
            row => Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
        foreach (var edit in edits)
        {
            if (!originals.TryGetValue(edit.PositionId, out var old) ||
                !current.TryGetValue(edit.PositionId, out var actual))
                return $"Позиция {edit.PositionId} удалена или перенесена. Группа не записана.";
            if (!SameCell(old, actual, "purchase_price"))
                return $"Позиция {edit.PositionId}: исходное «{Display(old, "purchase_price")}», " +
                    $"на сервере «{Display(actual, "purchase_price")}», ваш ввод «{edit.Input}». Группа не записана.";
            if (!SameCell(old, actual, "name") || !SameCell(old, actual, "unit") ||
                !Equals(old.GetValueOrDefault("catalog_item_id"), actual.GetValueOrDefault("catalog_item_id")))
                return "Изменилось наименование, единица или каталог позиции. Группа не записана.";
        }
        // A renamed row can enter or leave a displayed merged group. Do not
        // apply an old group selection when its membership may have changed.
        if ((edits.Count > 1 || preserveGrouping) && originals.Any(pair =>
                !current.TryGetValue(pair.Key, out var actual) ||
                !SameCell(pair.Value, actual, "name") ||
                !SameCell(pair.Value, actual, "unit") ||
                !Equals(pair.Value.GetValueOrDefault("catalog_item_id"), actual.GetValueOrDefault("catalog_item_id"))))
            return edits.Count > 1 ? "Мог измениться состав группы. Обновите материалы перед записью."
                : "Мог измениться состав группы. Обновите сводную перед записью.";
        return null;
    }

    // The conflict message alone is not proof that the whole purchase group
    // is independent. Check the full identity and dependency scope even if
    // the original diagnostic returned early at the first changed cell.
    internal bool CanContinuePurchaseQueue(CellWriteBaseline now,
        IReadOnlyList<(long PositionId, string Input)> edits)
    {
        if (!CanProjectReceipt("purchase_price") || !now.CanProjectReceipt("purchase_price")) return false;
        return PurchaseGroupingMatches(now, edits);
    }

    // Summary grouping may include a currently singleton row; a rename on a
    // different row can change its displayed membership as well.
    internal bool PurchaseGroupingMatches(CellWriteBaseline now,
        IReadOnlyList<(long PositionId, string Input)> edits)
    {
        if (ContractId != now.ContractId || Context != now.Context ||
            edits.Count == 0 || !SameDependencies(Snapshot, now.Snapshot)) return false;
        var originals = Snapshot.Rows("positions").ToDictionary(
            row => Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
        var current = now.Snapshot.Rows("positions").ToDictionary(
            row => Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
        return edits.All(edit => originals.ContainsKey(edit.PositionId) && current.ContainsKey(edit.PositionId)) &&
            originals.All(pair => current.TryGetValue(pair.Key, out var actual) &&
                SameCell(pair.Value, actual, "name") &&
                SameCell(pair.Value, actual, "unit") &&
                Equals(pair.Value.GetValueOrDefault("catalog_item_id"), actual.GetValueOrDefault("catalog_item_id")));
    }

    internal string? PurchaseConflict(CellWriteBaseline now,
        IReadOnlyList<(long PositionId, string Input)> edits, out bool isolated, bool preserveGrouping = false)
    {
        var problem = PurchaseConflict(now, edits, preserveGrouping);
        isolated = problem is not null && CanContinuePurchaseQueue(now, edits) &&
            edits.Any(edit => Cell(Position(Snapshot, edit.PositionId)!, "purchase_price") !=
                Cell(Position(now.Snapshot, edit.PositionId)!, "purchase_price"));
        return problem;
    }

    // These two fields have no numeric downstream recalculation. Other
    // numeric fields require the separate leaf proof in SQL and the snapshot.
    internal bool CanProjectReceipt(string field) =>
        (field is "note" or "purchase_price") &&
        Snapshot.Rows("contract").Count == 1 &&
        Snapshot.Rows("contract")[0].GetValueOrDefault("stage_of") is null &&
        Snapshot.Rows("stage_context").Count == 0;

    internal bool CanProjectLeafReceipt(long id, string field) =>
        (field is "qty" or "price" or "work_price") && CanContinueQueue(id, field);

    // 'this' is the actual before-image from the locked transaction, NOT the
    // client's potentially stale or hybrid queued baseline. Only the actual
    // SQL row read after the update may replace its old row.
    internal CellWriteBaseline? ProjectReceipt(long id, string field, Dictionary<string, object?> row,
        bool provenUnlinkedLeaf = false)
    {
        if (!(CanProjectReceipt(field) || (provenUnlinkedLeaf && CanProjectLeafReceipt(id, field))) ||
            Position(Snapshot, id) is not { } old ||
            !row.TryGetValue("id", out var rowId) || rowId is null ||
            Convert.ToInt64(rowId, CultureInfo.InvariantCulture) != id ||
            !old.Keys.SequenceEqual(row.Keys, StringComparer.Ordinal) || !old.ContainsKey(field))
            return null;
        if (!ReceiptRowMatches(old, row, field)) return null;

        var positions = Snapshot.Rows("positions");
        for (var index = 0; index < positions.Count; index++)
            if (ReferenceEquals(positions[index], old))
                return new CellWriteBaseline(Snapshot.ReplacePositionRows([(index, row)]), Context);
        return null;
    }

    private static bool ReceiptRowMatches(Dictionary<string, object?> old,
        Dictionary<string, object?> row, string field)
    {
        if (!old.Keys.SequenceEqual(row.Keys, StringComparer.Ordinal) || !old.ContainsKey(field)) return false;
        foreach (var pair in old)
        {
            if (pair.Key == field) continue;
            if (pair.Key == "formulas" && field is "qty" or "price" or "work_price" or "purchase_price")
            {
                if (!SameUntouchedReceiptFormulas(pair.Value, row[pair.Key], field)) return false;
                continue;
            }
            if (!SameDependencyValue(pair.Value, row[pair.Key])) return false;
        }
        return true;
    }

    // One projection for the complete batch, based on the actual locked
    // before-image. Never advance a client baseline with unverified rows.
    internal CellWriteBaseline? ProjectPurchaseReceipt(IReadOnlySet<long> ids,
        IReadOnlyList<Dictionary<string, object?>> rows)
    {
        if (!CanProjectReceipt("purchase_price") || ids.Count == 0 || ids.Count != rows.Count) return null;
        var replacements = new Dictionary<long, Dictionary<string, object?>>(ids.Count);
        foreach (var row in rows)
        {
            if (!row.TryGetValue("id", out var rawId) || rawId is null) return null;
            var id = Convert.ToInt64(rawId, CultureInfo.InvariantCulture);
            if (!ids.Contains(id) || !replacements.TryAdd(id, row)) return null;
        }
        var positions = Snapshot.Rows("positions");
        var changed = new List<(int Index, Dictionary<string, object?> Row)>(ids.Count);
        for (var i = 0; i < positions.Count; i++)
        {
            var old = positions[i];
            var id = Convert.ToInt64(old["id"], CultureInfo.InvariantCulture);
            if (!replacements.Remove(id, out var row)) continue;
            if (!ReceiptRowMatches(old, row, "purchase_price")) return null;
            changed.Add((i, row));
        }
        return replacements.Count == 0
            ? new CellWriteBaseline(Snapshot.ReplacePositionRows(changed), Context) : null;
    }

    private static bool SameUntouchedReceiptFormulas(object? before, object? after, string field)
    {
        try
        {
            static JsonObject Parse(object? value)
            {
                var text = Convert.ToString(value, CultureInfo.InvariantCulture);
                return string.IsNullOrWhiteSpace(text) ? new JsonObject() :
                    JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Invalid formula map.");
            }
            var left = Parse(before);
            var right = Parse(after);
            left.Remove(field);
            right.Remove(field);
            return left.ToJsonString() == right.ToJsonString();
        }
        catch (JsonException) { return false; }
    }

    public static bool SupportsProcurementInline(string field) =>
        field is "note" or "due_date" or "cost_price" or "stage" or "order_ref";

    // Source is not itself an inline command; stage may change it atomically.
    private static readonly string[] ProcurementInlineDependencies =
        ["supplier_id", "source", "stage", "cost_price"];

    private static bool ProcurementInlineVariable(string field) =>
        SupportsProcurementInline(field) || field == "source";

    private Dictionary<string, object?>? ProcurementRow(long positionId)
    {
        var rows = Snapshot.Rows("procurement").Where(row =>
            row.GetValueOrDefault("position_id") is { } raw &&
            Convert.ToInt64(raw, CultureInfo.InvariantCulture) == positionId).Take(2).ToArray();
        return rows.Length == 1 ? rows[0] : null;
    }

    internal bool CanCompareProcurementInline(long positionId, string field) =>
        SupportsProcurementInline(field) && Snapshot.Rows("contract").Count == 1 &&
        Snapshot.Rows("contract")[0].GetValueOrDefault("stage_of") is null &&
        Snapshot.Rows("stage_context").Count == 0 &&
        Position(Snapshot, positionId) is not null &&
        ProcurementRow(positionId) is { } row && row.GetValueOrDefault("id") is not null &&
        row.ContainsKey(field) &&
        (field is not ("stage" or "cost_price" or "order_ref") ||
            (ProcurementInlineDependencies.All(row.ContainsKey) &&
                row["stage"] is string && row["source"] is "shop" or "buy" &&
                row["cost_price"] is null or double)) &&
        (field != "order_ref" || row["order_ref"] is string);

    // All non-whitelisted fields (including quantities, suppliers, movement
    // history and procurement row creation/deletion) remain strict.
    // Stage/source/cost changes on OTHER rows may be independent, but the
    // selected row must retain its original dependency group.
    private bool SameProcurementInlineScope(CellWriteBaseline now)
    {
        if (ContractId != now.ContractId || Context != now.Context ||
            !Snapshot.TableNames.ToHashSet().SetEquals(now.Snapshot.TableNames)) return false;
        foreach (var table in Snapshot.TableNames)
        {
            var left = Snapshot.Rows(table);
            var right = now.Snapshot.Rows(table);
            if (left.Count != right.Count) return false;
            for (var i = 0; i < left.Count; i++)
            {
                var old = left[i];
                var actual = right[i];
                if (!old.Keys.ToHashSet().SetEquals(actual.Keys)) return false;
                foreach (var pair in old)
                    if (!(table == "procurement" && ProcurementInlineVariable(pair.Key)) &&
                        !SameDependencyValue(pair.Value, actual[pair.Key])) return false;
            }
        }
        return true;
    }

    internal string? ProcurementInlineConflict(CellWriteBaseline now, long positionId,
        string field, string input, out bool isolated)
    {
        isolated = false;
        if (!CanCompareProcurementInline(positionId, field) ||
            !now.CanCompareProcurementInline(positionId, field) || !SameProcurementInlineScope(now))
            return "Изменились состав или связанные данные закупок. Требуется сверка.";
        var originalRow = ProcurementRow(positionId)!;
        var currentRow = now.ProcurementRow(positionId)!;
        // A change of supplier/source/stage/cost on the selected row must
        // not be silently accepted by an edit entered against the old group.
        // For status, source is also an output; require its original value.
        // A changed reference with exactly its implicit stage transition
        // is still a known conflict of this one row, not a document failure.
        var orderStageConflict = field == "order_ref" &&
            !SameDependencyValue(originalRow[field], currentRow[field]) &&
            currentRow[field] is string currentOrder &&
            ProcurementOrderStage(positionId, currentOrder) is { } implicitStage &&
            Equals(currentRow.GetValueOrDefault("stage"), implicitStage);
        foreach (var dependency in ProcurementInlineDependencies)
            if (dependency != field && !(dependency == "stage" && orderStageConflict) &&
                (originalRow.ContainsKey(dependency) != currentRow.ContainsKey(dependency) ||
                 !SameDependencyValue(originalRow.GetValueOrDefault(dependency), currentRow.GetValueOrDefault(dependency))))
                return "Изменились поставщик, этап, источник или цена этой строки закупки. Требуется сверка.";
        if (field is "stage" or "order_ref" &&
            !SameDependencyValue(originalRow.GetValueOrDefault("due_date"), currentRow.GetValueOrDefault("due_date")))
            return "Изменился срок поставки этой строки. Требуется сверка этапа.";
        if (field is "stage" or "cost_price" &&
            !SameDependencyValue(originalRow.GetValueOrDefault("order_ref"), currentRow.GetValueOrDefault("order_ref")))
            return "Изменилась заявка этой строки. Требуется сверка.";
        var old = originalRow[field];
        var actual = currentRow[field];
        if (SameDependencyValue(old, actual)) return null;
        isolated = true;
        string DisplayValue(object? value) => value is DateTime date ? date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) :
            Convert.ToString(value, CultureInfo.CurrentCulture) ?? "(пусто)";
        return $"Ячейку закупки изменили. Исходное: «{DisplayValue(old)}». " +
            $"На сервере: «{DisplayValue(actual)}». Ваш ввод: «{input}». Правка не записана.";
    }

    internal string? ProcurementOrderStage(long positionId, string input) =>
        SqlServerProcurement.InlineChange.StageForOrder(input,
            Convert.ToString(ProcurementRow(positionId)?.GetValueOrDefault("stage"), CultureInfo.InvariantCulture) ?? "");

    // Copy only the acknowledged cell; the remaining pending input must not
    // inherit a colleague's values even when meta.rev has advanced.
    internal CellWriteBaseline WithProcurementInline(long positionId, string field, object? value)
    {
        if (!CanCompareProcurementInline(positionId, field))
            throw new InvalidOperationException("Нет исходной ячейки закупки.");
        var original = ProcurementRow(positionId)!;
        var tables = Snapshot.TableNames.ToDictionary(key => key, key => Snapshot.Rows(key).ToList());
        var rows = tables["procurement"];
        var index = rows.FindIndex(row => ReferenceEquals(row, original));
        var projected = new Dictionary<string, object?>(original) { [field] = value };
        if (field == "stage" && value is "shop_queued" or "shop_work")
            projected["source"] = "shop";
        if (field == "order_ref" && value is string order &&
            ProcurementOrderStage(positionId, order) is { } stage)
            projected["stage"] = stage;
        rows[index] = projected;
        return new CellWriteBaseline(new UndoSnapshot(ContractId, tables), Context);
    }

    // Advance only our cell. Replacing the whole baseline by `after` would
    // silently bless a colleague's value for an already queued edit to that cell.
    internal CellWriteBaseline Advance(CellWriteBaseline after, long id, string field) =>
        Advance(after, new HashSet<long> { id }, field);

    // Share an immutable receipt row only when advancing the original cell
    // values would leave its exact representation unchanged. Unlike CAS's
    // JSON comparison, this must not equate different CLR types or signed zero.
    private static bool SameAdvanceScalar(object? original, object? actual)
    {
        if (ReferenceEquals(original, actual)) return true;
        return original switch
        {
            string v => actual is string s && v == s,
            long v => actual is long n && v == n,
            int v => actual is int n && v == n,
            short v => actual is short n && v == n,
            byte v => actual is byte n && v == n,
            bool v => actual is bool n && v == n,
            double v => actual is double n &&
                BitConverter.DoubleToInt64Bits(v) == BitConverter.DoubleToInt64Bits(n),
            float v => actual is float n &&
                BitConverter.SingleToInt32Bits(v) == BitConverter.SingleToInt32Bits(n),
            _ => false
        };
    }

    private static bool CanShareAdvancedRow(Dictionary<string, object?> old,
        Dictionary<string, object?> actual, bool own, string field)
    {
        // The existing projection normalizes empty formula maps to "{}".
        // Any nonempty/unknown map, missing column or different scalar keeps
        // the original copy-and-merge path, including malformed JSON errors.
        if (actual.GetValueOrDefault("formulas") is not "{}") return false;
        var oldText = Convert.ToString(old.GetValueOrDefault("formulas"), CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(oldText) && oldText != "{}") return false;
        if ((!own || field is not ("name" or "unit")) &&
            (!actual.TryGetValue("catalog_item_id", out var catalog) ||
                !SameAdvanceScalar(old.GetValueOrDefault("catalog_item_id"), catalog))) return false;
        foreach (var cell in Cells)
        {
            if (own && cell == field) continue;
            if (!actual.TryGetValue(cell, out var value) ||
                !SameAdvanceScalar(old.GetValueOrDefault(cell), value)) return false;
        }
        return true;
    }

    // SQL position snapshots are ordered by unique id. Prove alignment
    // before omitting the dictionary; historical/reordered shapes keep the
    // original ID lookup and duplicate rejection.
    private static bool PositionsAligned(IReadOnlyList<Dictionary<string, object?>> before,
        IReadOnlyList<Dictionary<string, object?>> after)
    {
        if (before.Count != after.Count) return false;
        long previous = 0;
        for (var i = 0; i < before.Count; i++)
        {
            var id = Convert.ToInt64(before[i]["id"], CultureInfo.InvariantCulture);
            if (id <= previous || id != Convert.ToInt64(after[i]["id"], CultureInfo.InvariantCulture)) return false;
            previous = id;
        }
        return true;
    }

    internal CellWriteBaseline Advance(CellWriteBaseline after, IReadOnlySet<long> ids, string field)
    {
        if (after.ContractId != ContractId) throw new InvalidOperationException("Снимок другого договора.");
        var before = Snapshot.Rows("positions");
        if (!after.Snapshot.TableNames.Contains("positions")) throw new KeyNotFoundException("positions");
        var positions = after.Snapshot.Rows("positions");
        var aligned = PositionsAligned(before, positions);
        var originals = aligned ? null : before.ToDictionary(
            row => Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
        var changed = new List<(int Index, Dictionary<string, object?> Row)>();
        for (var i = 0; i < positions.Count; i++)
        {
            var actual = positions[i];
            var id = Convert.ToInt64(actual["id"], CultureInfo.InvariantCulture);
            var old = aligned ? before[i] : originals!.GetValueOrDefault(id);
            if (old is null)
            {
                changed.Add((i, actual));
                continue;
            }
            var own = ids.Contains(id);
            if (CanShareAdvancedRow(old, actual, own, field)) continue;
            // As with ProjectReceipt, snapshot rows are read-only by convention.
            // Copy before changing anything; the committed receipt stays intact.
            var row = new Dictionary<string, object?>(actual);
            if (!own || field is not ("name" or "unit"))
                row["catalog_item_id"] = old.GetValueOrDefault("catalog_item_id");
            var oldText = Convert.ToString(old.GetValueOrDefault("formulas"), CultureInfo.InvariantCulture);
            var currentText = Convert.ToString(row.GetValueOrDefault("formulas"));
            // No formulas is the common case for material prices. Preserve
            // the old normalization to "{}" without creating JSON objects.
            var oldEmpty = string.IsNullOrWhiteSpace(oldText) || oldText == "{}";
            var currentEmpty = string.IsNullOrWhiteSpace(currentText) || currentText == "{}";
            var currentFormulas = currentEmpty ? null : JsonNode.Parse((string)row["formulas"]!)!.AsObject();
            // The original implementation reparsed the old row for each of
            // seven cells while the database-wide write lock was held.
            var oldFormulas = oldEmpty ? null :
                (JsonNode.Parse(oldText!) as JsonObject ?? throw new JsonException("Некорректные формулы."));
            foreach (var cell in Cells)
            {
                if (own && cell == field) continue;
                row[cell] = old.GetValueOrDefault(cell);
                var formula = oldFormulas?[cell]?.ToJsonString() ?? "";
                if (formula.Length == 0) currentFormulas?.Remove(cell);
                else (currentFormulas ??= new JsonObject())[cell] = JsonNode.Parse(formula);
            }
            row["formulas"] = currentFormulas?.ToJsonString() ?? "{}";
            changed.Add((i, row));
        }
        return new CellWriteBaseline(after.Snapshot.ReplacePositionRows(changed, preserveSqlReadback: false), after.Context);
    }
}
