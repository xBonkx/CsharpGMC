namespace GmcSmeta.Core.Domain;

/// <summary>Keep matched rows and the same earlier lower-depth headers that
/// the former reverse scan selected. Ordinary rows never become ancestors.</summary>
public static class StageFilterAncestors
{
    public static bool[] Mark(int count, Func<int, int> depthOf,
        Func<int, bool> isHeader, Func<int, bool> matches)
    {
        var keep = new bool[count];
        var headers = new List<(int Index, int Depth)>();
        for (int i = 0; i < count; i++)
        {
            var depth = depthOf(i);
            // Find the last preceding eligible header with smaller depth.
            // Header stack is strictly increasing in depth. Non-headers do
            // not prune it: this also preserves the old irregular-depth rule.
            int lo = 0, hi = headers.Count;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (headers[mid].Depth < depth) lo = mid + 1;
                else hi = mid;
            }

            if (matches(i))
            {
                keep[i] = true;
                // The lower-depth stack prefix is exactly the parent chain.
                // A kept header already propagated to its own eligible ancestors.
                var ancestorDepth = depth;
                for (int j = lo - 1; ancestorDepth > 0 && j >= 0; j--)
                {
                    var parent = headers[j];
                    if (keep[parent.Index]) break;
                    keep[parent.Index] = true;
                    ancestorDepth = parent.Depth;
                }
            }
            if (isHeader(i))
            {
                if (lo < headers.Count) headers.RemoveRange(lo, headers.Count - lo);
                headers.Add((i, depth));
            }
        }
        return keep;
    }
}
