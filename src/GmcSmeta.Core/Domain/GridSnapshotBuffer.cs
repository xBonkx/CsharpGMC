using System.Collections;

namespace GmcSmeta.Core.Domain;

/// <summary>Privately owned immutable positional storage. A detached editor
/// copies the page directory and each touched page at most once. Readers
/// never see an editor's writes, and successive snapshots do not form chains.</summary>
internal sealed class GridSnapshotBuffer<T> : IReadOnlyList<T>
{
    private const int PageSize = 256;
    private readonly T[][] _pages;
    private readonly int _pageLength;
    public int Count { get; }

    private GridSnapshotBuffer(T[][] pages, int pageLength, int count)
    {
        _pages = pages;
        _pageLength = pageLength;
        Count = count;
    }

    private static int ChoosePageLength(int count) =>
        count is >= 2500 and <= 100_000 ? PageSize : Math.Max(1, count);

    private static int PageCount(int count, int pageLength) =>
        count == 0 ? 0 : (count - 1) / pageLength + 1;

    internal static GridSnapshotBuffer<T> CopyFrom(IReadOnlyList<T> rows)
    {
        var count = rows.Count;
        var length = ChoosePageLength(count);
        if (count == 0) return new(Array.Empty<T[]>(), length, 0);
        if (length >= count) return new(new[] { rows.ToArray() }, length, count);
        var pages = new T[PageCount(count, length)][];
        for (var p = 0; p < pages.Length; p++)
        {
            var start = p * length;
            var page = new T[Math.Min(length, count - start)];
            for (var i = 0; i < page.Length; i++) page[i] = rows[start + i];
            pages[p] = page;
        }
        return new(pages, length, count);
    }

    // Only a freshly allocated array with no other owners may be handed in.
    // Useful when a cancellable projection already produced its detached array.
    internal static GridSnapshotBuffer<T> TakeArray(T[] rows)
    {
        var length = ChoosePageLength(rows.Length);
        if (rows.Length == 0) return new(Array.Empty<T[]>(), length, 0);
        if (length >= rows.Length) return new(new[] { rows }, length, rows.Length);
        var pages = new T[PageCount(rows.Length, length)][];
        for (var p = 0; p < pages.Length; p++)
        {
            var start = p * length;
            var page = new T[Math.Min(length, rows.Length - start)];
            Array.Copy(rows, start, page, 0, page.Length);
            pages[p] = page;
        }
        return new(pages, length, rows.Length);
    }

    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            return _pages[index / _pageLength][index % _pageLength];
        }
    }

    public IEnumerator<T> GetEnumerator()
    {
        foreach (var page in _pages)
            foreach (var value in page) yield return value;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Exact equality of immutable page contents. The comparer must be
    // reflexive for shared storage; only changed pages need row comparisons.
    internal bool SameValues(GridSnapshotBuffer<T> other, Func<T, T, bool> equal,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Count != other.Count) return false;
        if (ReferenceEquals(this, other)) return true;
        if (_pageLength != other._pageLength)
        {
            for (var i = 0; i < Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!equal(this[i], other[i])) return false;
            }
            return true;
        }
        for (var p = 0; p < _pages.Length; p++)
        {
            token.ThrowIfCancellationRequested();
            var left = _pages[p]; var right = other._pages[p];
            if (ReferenceEquals(left, right)) continue;
            for (var i = 0; i < left.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!equal(left[i], right[i])) return false;
            }
        }
        return true;
    }

    internal Editor Edit() => new(this);

    // Structural regression check: compare page identity, not elapsed time
    // or GC counters. Neither this method nor the editor exposes the arrays.
    internal int SharedPageCount(GridSnapshotBuffer<T> other)
    {
        if (_pageLength != other._pageLength || Count != other.Count) return 0;
        var shared = 0;
        for (var i = 0; i < _pages.Length; i++)
            if (ReferenceEquals(_pages[i], other._pages[i])) shared++;
        return shared;
    }

    internal sealed class Editor
    {
        private T[][]? _pages;
        private readonly bool[] _copied;
        private readonly int _pageLength, _count;

        internal Editor(GridSnapshotBuffer<T> source)
        {
            _pages = (T[][])source._pages.Clone();
            _copied = new bool[_pages.Length];
            _pageLength = source._pageLength;
            _count = source.Count;
        }

        private T[][] OpenPages() => _pages ?? throw new InvalidOperationException("Snapshot already published.");

        public T this[int index]
        {
            get
            {
                var pages = OpenPages();
                if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
                return pages[index / _pageLength][index % _pageLength];
            }
            set
            {
                var pages = OpenPages();
                if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
                var page = index / _pageLength;
                if (!_copied[page])
                {
                    pages[page] = (T[])pages[page].Clone();
                    _copied[page] = true;
                }
                pages[page][index % _pageLength] = value;
            }
        }

        internal GridSnapshotBuffer<T> Freeze()
        {
            var pages = OpenPages();
            _pages = null; // prohibit all later mutations, including a second Freeze
            return new(pages, _pageLength, _count);
        }
    }
}
