using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Pure selection reconciliation across estimate projections.
/// Virtual group/header IDs can be reassigned; use semantic keys instead.</summary>
internal static class EstimateSelectionRestore
{
    private readonly record struct Key(int Kind, int Id, string Text);
    private static Key Identity(EditableEstimateRow row) =>
        row.IsGroup ? new(2, 0, row.GroupKey) :
        row.IsTypeHeader ? new(3, 0, row.TypeKey) :
        row.IsPendingInsert ? new(4, row.Id, "") :
        row.IsSystem ? new(1, row.Source.SystemId, "") :
        new(0, row.Id, "");

    internal sealed record Result(EditableEstimateRow[] Selected,
        EditableEstimateRow? Primary, EditableEstimateRow? Current,
        EditableEstimateRow? CurrentAnchor = null, EditableEstimateRow? TopAnchor = null);

    internal static Result Find(IReadOnlyList<EditableEstimateRow> next,
        IReadOnlyList<EditableEstimateRow> selected, EditableEstimateRow? primary,
        EditableEstimateRow? current, EditableEstimateRow? currentAnchor = null, EditableEstimateRow? topAnchor = null)
    {
        if (selected.Count == 0 && primary is null && current is null && currentAnchor is null && topAnchor is null)
            return new Result(Array.Empty<EditableEstimateRow>(), null, null);

        var wanted = selected.Select(Identity).ToHashSet();
        if (primary is not null) wanted.Add(Identity(primary));
        if (current is not null) wanted.Add(Identity(current));
        if (currentAnchor is not null) wanted.Add(Identity(currentAnchor));
        if (topAnchor is not null) wanted.Add(Identity(topAnchor));
        var found = GridRestoreIdentity.FindUnique(next, wanted, Identity);
        EditableEstimateRow? Map(EditableEstimateRow? row) =>
            row is null ? null : found.GetValueOrDefault(Identity(row));
        return new Result(selected.Select(Map).OfType<EditableEstimateRow>().ToArray(),
            Map(primary), Map(current), Map(currentAnchor), Map(topAnchor));
    }
}
