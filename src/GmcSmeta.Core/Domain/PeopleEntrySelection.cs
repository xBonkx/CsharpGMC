namespace GmcSmeta.Core.Domain;

/// <summary>Value snapshot shared by directory menu and toolbar commands.</summary>
public static class PeopleEntrySelection
{
    public static bool Matches(
        IReadOnlyCollection<(long Id, bool Active, string Name)> captured,
        IReadOnlyCollection<(long Id, bool Active, string Name)> current,
        string revision, string currentRevision) =>
        !string.IsNullOrWhiteSpace(revision) &&
        string.Equals(revision, currentRevision, StringComparison.Ordinal) &&
        captured.Count > 0 && captured.Count == current.Count &&
        captured.All(x => x.Id > 0) &&
        captured.Select(x => x.Id).Distinct().Count() == captured.Count &&
        captured.OrderBy(x => x.Id).SequenceEqual(current.OrderBy(x => x.Id));

    public static long[] ChangedIds(
        IEnumerable<(long Id, bool Active, string Name)> captured, bool active) =>
        captured.Where(x => x.Active != active).Select(x => x.Id).ToArray();
    // Extended selection still moves only the SelectedItem anchor. The old
    // toolbar swaps one neighbor in the loaded directory, not filtered rows
    // or an invented multi-selection block.
    public static long[]? MoveOne(IReadOnlyList<long> source,long selected,int delta)
    {
        if(delta is not (-1 or 1) || selected<=0 || source.Any(id=>id<=0) || source.Distinct().Count()!=source.Count)
            return null;
        var ids=source.ToArray();
        var i=Array.IndexOf(ids,selected); var j=i+delta;
        if(i<0||j<0||j>=ids.Length)return null;
        (ids[i],ids[j])=(ids[j],ids[i]);
        return ids;
    }
}
