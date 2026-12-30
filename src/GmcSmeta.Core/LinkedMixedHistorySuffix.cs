namespace GmcSmeta.Core;

// History retention policy only: callers must prove each entry from its exact
// native command and confirmed own receipt. This does not certify an adapter,
// authorize an inverse, or replace the ordinary history/payload limits.
internal static class LinkedMixedHistorySuffix
{
    internal const int MaximumSteps = 39;
    internal const int MaximumTextSteps = 9;

    internal enum Kind { Numeric = 1, Text = 2 }

    internal readonly record struct Entry<TOwner>(TOwner Owner, Kind Category)
        where TOwner : notnull;

    internal static int Count<TStep, TOwner>(IReadOnlyList<TStep> history, TOwner currentOwner,
        Func<TStep, Entry<TOwner>?> certified) where TOwner : notnull
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(currentOwner);
        ArgumentNullException.ThrowIfNull(certified);

        int suffix = 0, numeric = 0, text = 0;
        for (int i = history.Count - 1; i >= 0 && suffix < MaximumSteps; --i)
        {
            if (certified(history[i]) is not { } entry ||
                !EqualityComparer<TOwner>.Default.Equals(entry.Owner, currentOwner))
                break;
            switch (entry.Category)
            {
                case Kind.Numeric:
                    ++numeric;
                    break;
                case Kind.Text:
                    if (text == MaximumTextSteps)
                        return numeric != 0 && text != 0 ? suffix : 0;
                    ++text;
                    break;
                default:
                    return numeric != 0 && text != 0 ? suffix : 0;
            }
            ++suffix;
        }

        // Preserve the established compact-numeric and ordinary histories:
        // only a contiguous suffix containing BOTH categories adds allowance.
        return numeric != 0 && text != 0 ? suffix : 0;
    }
}
