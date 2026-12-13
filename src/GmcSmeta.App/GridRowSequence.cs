namespace GmcSmeta.App;

/// <summary>Exact sequence identity, not display equality or stable IDs.</summary>
internal static class GridRowSequence
{
    internal static bool SameReferences<T>(IList<T> current, IReadOnlyList<T> next) where T : class
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < next.Count; i++)
            if (!ReferenceEquals(current[i], next[i])) return false;
        return true;
    }
}
