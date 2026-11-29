using System.Globalization;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Read-only preview. File metadata is untrusted; only the current
/// SQL snapshot authorizes a proposed change, never the workbook itself.</summary>
public static class SummaryRoundTripPlan
{
    public sealed record Document(SummaryRoundTrip.Identity Identity, string Title,
        bool Locked, bool Archived, bool IsStage, bool IsRest, bool MoneyFromStages,
        decimal? TransportCost, decimal TransportAmount);
    public sealed record Dependencies(bool Linked, bool HasChildren);
    public sealed record Snapshot(Document Document, CostSummaryData Summary,
        IReadOnlyDictionary<long, Dependencies> Dependencies, string Revision);
    public enum Status { Apply, AlreadyApplied, MissingOrMoved, IdentityChanged, Linked,
        HasChildren, WorkType, StageMoney, StaleValue, QuantityChanged }
    public sealed record Change(SummaryRoundTrip.Edit Edit, string Title, object? Current, Status Status);
    public sealed record Preview(SummaryRoundTrip.Identity Identity, string Revision,
        IReadOnlyList<Change> Changes)
    {
        public int ApplicableCount => Changes.Count(c => c.Status == Status.Apply);
    }

    public static bool SameDocument(SummaryRoundTrip.Identity a, SummaryRoundTrip.Identity b)
    {
        if (a.ContractId != b.ContractId || a.ObjectId != b.ObjectId ||
            a.ContractId <= 0 || a.ObjectId <= 0) return false;
        // Python and SQL may format the same fractional seconds differently.
        return DateTime.TryParse(a.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var first)
            && DateTime.TryParse(b.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var second)
            && first.Kind == second.Kind && first.Ticks == second.Ticks;
    }

    /// <summary>Preserve financial projections while using exact persisted editable inputs.
    /// Both sets must come from the same revision-fenced document.</summary>
    public static Snapshot CombineExportInputs(Snapshot raw, CostSummaryData financial)
    {
        var inputs = raw.Summary.Rows.ToDictionary(r => r.Id);
        if (financial.Rows.Select(r => r.Id).Distinct().Count() != financial.Rows.Count ||
            !inputs.Keys.ToHashSet().SetEquals(financial.Rows.Select(r => r.Id)))
            throw new System.Data.DBConcurrencyException("Состав сводной изменился.");
        var rows = financial.Rows.Select(row =>
        {
            var value = inputs[row.Id];
            if (row.SystemId != value.SystemId || row.Name.Trim() != value.Name.Trim() ||
                row.Unit.Trim() != value.Unit.Trim() || row.Supplier.Trim() != value.Supplier.Trim() ||
                row.Work != value.Work)
                throw new System.Data.DBConcurrencyException("Строка сводной изменилась.");
            return row with { Qty = value.Qty, UPrice = value.UPrice, Plan = value.Plan,
                UWcost = value.UWcost, UWsell = value.UWsell,
                UCost = row.Fact ? row.UCost : value.Plan };
        }).ToArray();
        return raw with { Summary = financial with { Rows = rows } };
    }

    public static Preview Build(Snapshot snapshot, SummaryRoundTrip.ReadResult file)
    {
        var doc = snapshot.Document;
        if (!SameDocument(doc.Identity, file.Document))
            throw new InvalidDataException("Файл выгружен из другого документа.");
        if (doc.Locked || doc.Archived || doc.IsStage || doc.IsRest)
            throw new InvalidOperationException("Документ закрыт для обратной загрузки.");
        if (string.IsNullOrWhiteSpace(snapshot.Revision))
            throw new InvalidOperationException("Нет подтверждённой ревизии сводной.");
        if (file.Edits.Count > SummaryRoundTrip.MaxRows * 8 ||
            file.Edits.Select(e => (e.PositionId, e.Field)).Distinct().Count() != file.Edits.Count)
            throw new InvalidDataException("Повторные или слишком многочисленные изменения.");
        var rows = snapshot.Summary.Rows.ToDictionary(r => r.Id);
        var systems = snapshot.Summary.Systems.ToDictionary(s => s.Id, s => s.Label);
        if (!rows.Keys.ToHashSet().SetEquals(snapshot.Dependencies.Keys))
            throw new InvalidOperationException("Неполный снимок зависимостей.");
        var names = file.Edits.Where(e => e.PositionId.HasValue && e.Field == "name")
            .ToDictionary(e => e.PositionId!.Value, e => e.New as string);
        var changes = new List<Change>();
        foreach (var edit in file.Edits)
        {
            ValidateEdit(edit);
            if (edit.PositionId is not long id)
            {
                object? current = edit.Field == "transport_cost" ? doc.TransportCost : doc.TransportAmount;
                var reason = edit.Field == "transport_amount" && doc.MoneyFromStages
                    ? Status.StageMoney : Status.Apply;
                changes.Add(new(edit, "Транспорт", current, Resolve(edit, current, reason)));
                continue;
            }
            if (!rows.TryGetValue(id, out var row) || row.SystemId != edit.SystemId)
            {
                changes.Add(new(edit, edit.OriginalName ?? "", null, Status.MissingOrMoved));
                continue;
            }
            var value = Current(row, edit.Field);
            var reasonRow = Status.Apply;
            var dep = snapshot.Dependencies[id];
            if (row.Name.Trim() != edit.OriginalName || row.Unit.Trim() != edit.OriginalUnit)
                reasonRow = Status.IdentityChanged;
            else if (dep.Linked && edit.Field is "name" or "unit" or "qty" or "price")
                reasonRow = Status.Linked;
            else if (dep.HasChildren && edit.Field == "qty")
                reasonRow = Status.HasChildren;
            else if (edit.Field == "price" && (row.Work ||
                names.TryGetValue(id, out var proposed) && EstimateStatistics.IsWorkName(proposed ?? row.Name)))
                reasonRow = Status.WorkType;
            else if (edit.Field == "name" && row.Work != EstimateStatistics.IsWorkName((string)edit.New!))
                reasonRow = Status.WorkType;
            changes.Add(new(edit, systems[row.SystemId] + " · " + row.Name, value,
                Resolve(edit, value, reasonRow)));
        }

        // A price derived from an edited total is valid only for the quantity
        // that will actually be present after the accepted changes.
        var quantities = changes.Where(c => c.Status == Status.Apply && c.Edit.Field == "qty")
            .ToDictionary(c => c.Edit.PositionId!.Value, c => (decimal)c.Edit.New!);
        for (var i = 0; i < changes.Count; i++)
        {
            var c = changes[i];
            if (c.Status != Status.Apply || c.Edit.QuantityBasis is not decimal basis ||
                c.Edit.PositionId is not long id) continue;
            var qty = quantities.TryGetValue(id, out var proposed) ? proposed : rows[id].Qty;
            if (!Equal(qty, basis)) changes[i] = c with { Status = Status.QuantityChanged };
        }
        return new Preview(doc.Identity, snapshot.Revision, changes.AsReadOnly());
    }

    /// <summary>Compare the complete confirmed preview, not just its applicable count.
    /// No write may begin until all changes have been reproduced under the revision lock.</summary>
    public static IReadOnlyList<SummaryRoundTrip.Edit> Confirm(Preview expected, Preview current)
    {
        if (!SameDocument(expected.Identity, current.Identity) ||
            string.IsNullOrWhiteSpace(expected.Revision) || expected.Revision != current.Revision ||
            !expected.Changes.SequenceEqual(current.Changes))
            throw new System.Data.DBConcurrencyException("Данные изменились после предпросмотра. Загрузите файл заново.");
        var edits = current.Changes.Where(c => c.Status == Status.Apply).Select(c => c.Edit).ToArray();
        if (edits.Length == 0) throw new InvalidOperationException("Нет изменений для загрузки.");
        return edits;
    }

    private static void ValidateEdit(SummaryRoundTrip.Edit edit)
    {
        var text = edit.Field is "name" or "unit" or "supplier";
        var transport = edit.Field is "transport_cost" or "transport_amount";
        if (transport ? edit.PositionId is not null || edit.SystemId is not null :
            edit.PositionId is not > 0 || edit.SystemId is not > 0 ||
            edit.OriginalName is null || edit.OriginalUnit is null ||
            edit.Field is not ("name" or "unit" or "supplier" or "qty" or "price" or "purchase_price" or "work_cost" or "work_sell"))
            throw new InvalidDataException("Недопустимый адрес изменения.");
        if (edit.QuantityBasis is not null && (edit.Field is not ("price" or "work_sell") ||
            edit.QuantityBasis <= 0 || edit.QuantityBasis > 1_000_000_000_000m))
            throw new InvalidDataException("Недопустимое количество для пересчёта цены.");
        foreach (var value in new[] { edit.Old, edit.New })
        {
            if (text)
            {
                var limit = edit.Field == "unit" ? 32 : edit.Field == "supplier" ? 255 : 32767;
                if (value is not string s || s.Length > limit || s != s.Trim() ||
                    edit.Field == "name" && s.Length == 0)
                    throw new InvalidDataException("Недопустимое текстовое изменение.");
            }
            else if (value is null ? edit.Field is "qty" or "price" or "transport_amount" :
                value is not decimal n || n < 0 || n > 1_000_000_000_000m)
                throw new InvalidDataException("Недопустимое числовое изменение.");
        }
    }

    private static object? Current(CostSummaryRow row, string field) => field switch
    {
        "name" => row.Name.Trim(), "unit" => row.Unit.Trim(), "supplier" => row.Supplier.Trim(),
        "qty" => row.Qty, "price" => row.UPrice, "purchase_price" => row.Plan,
        "work_cost" => row.UWcost, "work_sell" => row.UWsell,
        _ => throw new InvalidDataException("Неизвестное поле позиции.")
    };

    private static Status Resolve(SummaryRoundTrip.Edit edit, object? current, Status reason) =>
        Equal(current, edit.New) ? Status.AlreadyApplied :
        reason != Status.Apply ? reason :
        Equal(current, edit.Old) ? Status.Apply : Status.StaleValue;

    private static bool Equal(object? a, object? b) =>
        a is decimal x && b is decimal y
            ? Math.Abs(x - y) <= Math.Max(0.000000001m, Math.Max(Math.Abs(x), Math.Abs(y)) * 0.0000000000001m)
            : Equals(a, b);
}
