using GmcSmeta.App;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryPinnedOwnerChecks
{
    internal static void Run()
    {
        var a = new Row { PositionId = 1, MemberIds = [1], Name = "A" };
        var b = new Row { PositionId = 2, MemberIds = [2], Name = "B" };
        var c = new Row { PositionId = 3, MemberIds = [3], Name = "C" };
        var total = new Row { Kind = "total", Name = "ИТОГО" };
        var original = new[] { a, b, c, total };
        var filtered = total with { Name = "ИТОГО (по фильтру)" };
        // One match, two different accepted edits on A, no pending edit on C.
        var order = SummaryRowSequence.PreviewOrder(original, [b with { }, filtered], out var unchanged)!;
        var pins = SummaryRowSequence.RetainBurstOwners(original, order, [1, 2, 1], true);
        if (unchanged || pins != 1 || order.Count != 4 || !ReferenceEquals(order[0], b) ||
            order[1] is not { Kind: "pending", MemberIds.Length: 0 } ||
            !ReferenceEquals(order[2], a) || !ReferenceEquals(order[3], filtered) ||
            original[0].Name != "A" || order.Any(row => ReferenceEquals(row, c)))
            throw new Exception("Retain only accepted nonmatching owners, outside the filtered total.");

        List<Row> stillMatched = [b, filtered];
        if (SummaryRowSequence.RetainBurstOwners(original, stillMatched, [2], false) != 0 ||
            stillMatched.Count != 2) throw new Exception("An unchanged owner needs no display-only row.");

        void Refuse(Row[] source, List<Row> result, long[] ids, bool allow)
        {
            var before = result.ToArray();
            if (SummaryRowSequence.RetainBurstOwners(source, result, ids, allow) is not null ||
                !before.SequenceEqual(result, ReferenceEqualityComparer.Instance))
                throw new Exception("Ambiguous, missing or replaced owners must not change the live order.");
        }
        Refuse(original, [b, filtered], [1], false);        // grouped or collapsed projection
        Refuse(original, [b, filtered], [4], true);         // never confirmed
        Refuse([a, a with { }, b], [b, filtered], [1], true);
        Refuse(original, [b with { }, filtered], [2], true); // same ID is not the same owner
        Refuse(original, [b with { MemberIds = [1, 2] }, filtered], [1], true);
        Refuse(original, [b, filtered, b], [1], true);

        // Viewport identity intentionally stays equal for several in-place
        // label/role changes; those changes must retire the write selector.
        var merged = new Row { Kind="pos", PositionId=0, SystemId=5, MemberIds=[1,2], Name="A", Unit="м", SupplierRaw="Завод" };
        var capture=EstimateView.SummaryEditSelector.Capture(merged);
        foreach (var changed in new[] {merged with {Name="B"}, merged with {Unit="шт"}, merged with {IsFact=true},
            merged with {HasKids=true}, merged with {IsWork=true}, merged with {SupplierMixed=true},
            merged with {SupplierRaw="Другой"}, merged with {IsIndented=true}})
            if (SummaryRowSequence.Identity(merged)!=SummaryRowSequence.Identity(changed) ||
                EstimateView.SummaryEditSelector.Capture(changed)==capture)
                throw new Exception("A display-only row key concealed a changed write selector.");
        if (EstimateView.SummaryEditSelector.Capture(merged with {IsOdd=true})!=capture)
            throw new Exception("Presentation-only striping retired an unrelated edit selector.");
    }
}
