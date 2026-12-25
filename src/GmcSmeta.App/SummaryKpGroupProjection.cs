using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App;

/// <summary>Detached templates for one exact group of immutable financial rows.
/// Never publish template instances or their mutable member arrays to WPF.
/// A subsequent group uses the same financial order, not rounded display text.</summary>
internal sealed class SummaryKpGroupProjection
{
    private readonly CostSummaryRow[] _members;
    private readonly string _title;
    private readonly HashSet<string> _marks;
    private readonly IReadOnlyList<Row> _templates;
    // Private membership captured with the existing live-template clone.
    // A reused WPF header may be bound once to a successor template, but
    // repeated independent edits never compare/copy its whole member array.
    private sealed record MountedMembership(long[] TemplateMembers,long[] LiveMembers);
    private static readonly ConditionalWeakTable<Row,MountedMembership> mountedHeaders=new();
    internal SummaryGroupAccumulator Amounts { get; }
    internal CostSummaryGroupDelta? Delta { get; }
    internal int TemplateCount => _templates.Count;

    internal SummaryKpGroupProjection(CostSummaryRow[] members, string title,
        HashSet<string> marks, SummaryGroupAccumulator amounts, IReadOnlyList<Row> templates,CostSummaryGroupDelta? delta=null)
    {
        _members = members;
        _title = title;
        _marks = new HashSet<string>(marks, StringComparer.Ordinal);
        Amounts = amounts;
        Delta=delta;
        _templates = templates;
    }

    internal CostSummaryGroupDelta? CaptureMountedDelta(Row header)
    {
        var template=_templates[0];
        if(Delta is not {} delta || !header.IsSystemHeader || header.SupplierGroupKey is not null ||
            header.SystemId!=template.SystemId || header.Name!=template.Name || header.SupplierRaw!=template.SupplierRaw ||
            header.SupplierMixed!=template.SupplierMixed || header.QtyText!=template.QtyText ||
            header.MemberIds.Length!=delta.Count)return null;
        if(mountedHeaders.TryGetValue(header,out var mounted) &&
            ReferenceEquals(mounted.TemplateMembers,template.MemberIds) &&
            ReferenceEquals(mounted.LiveMembers,header.MemberIds))return delta;
        // A preserved header can survive publication of a new exact native
        // group. Rebind its membership once, never on a successor's keypress.
        if(!header.MemberIds.AsSpan().SequenceEqual(template.MemberIds))return null;
        mountedHeaders.Remove(header);
        mountedHeaders.Add(header,new(template.MemberIds,header.MemberIds));
        return delta;
    }

    internal bool Matches(IEnumerable<CostSummaryRow> members, string title, bool collapsed,
        HashSet<string> marks, System.Threading.CancellationToken token)
    {
        // An expanded template set can serve either view. A cold folded header
        // has no child templates and must still be expanded from native rows once.
        if (_title != title || (!collapsed && _templates.Count == 1) || !_marks.SetEquals(marks)) return false;
        if (members.TryGetNonEnumeratedCount(out var count) && count != _members.Length) return false;
        var i = 0;
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            if (i == _members.Length || !ReferenceEquals(_members[i++], member)) return false;
        }
        return i == _members.Length;
    }

    // A previously folded, exactly retained group has its authoritative
    // header and financial basis already. Format only its formerly hidden
    // details, sharing the immutable members and the same aggregate.
    internal SummaryKpGroupProjection Expand(Func<CostSummaryRow, Row> format, CancellationToken token)
    {
        if (_templates.Count > 1) return this;
        var templates = new List<Row>(_members.Length + 1) { _templates[0] with { CollapseMark = "▾" } };
        foreach (var member in _members)
        {
            token.ThrowIfCancellationRequested();
            templates.Add(format(member));
        }
        token.ThrowIfCancellationRequested();
        return new(_members, _title, _marks, Amounts, templates,Delta);
    }

    // A changed system header must be recalculated from all its members.
    // Unchanged position templates, however, depend only on the exact row
    // and mark choices, not on the other positions or the system total.
    internal bool CanReusePositionTemplates(HashSet<string> marks) =>
        _templates.Count > 1 && _marks.SetEquals(marks);

    // KP order is stable when a text/missing filter hides or reveals rows. Walk
    // both sequences once, reusing only exact native references, never position IDs.
    // On unrelated replacement/reorder a miss simply formats the actual next row.
    internal Row? ReusePositionTemplate(CostSummaryRow member, int remaining, ref int prior, CancellationToken token)
    {
        while (prior + 1 < _templates.Count)
        {
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(_members[prior], member)) return _templates[++prior]; // first template is the header
            var oldRemaining = _members.Length - prior;
            if (oldRemaining < remaining) return null; // a row may have entered the filter
            prior++;
            if (oldRemaining == remaining) return null; // same slot, new native row
        }
        return null;
    }

    // Diagnostic for structural tests; never exposes mutable templates.
    internal int SharedPositionTemplateCount(SummaryKpGroupProjection previous)
    {
        var before = previous._templates.Skip(1).ToHashSet(ReferenceEqualityComparer.Instance);
        return _templates.Skip(1).Count(before.Contains);
    }

    internal static Row LiveRow(Row template, bool folded, ref int stripe, bool keepTemplate)
    {
        var odd = template.IsPositionRow && stripe++ % 2 == 1;
        if (!keepTemplate)
        {
            // An uncached large section has just one live row; do not clone it.
            template.IsOdd = odd;
            if (folded) template.CollapseMark = "▸";
            return template;
        }
        var live=template with { MemberIds = template.MemberIds.ToArray(), IsOdd = odd,
            CollapseMark = folded ? "▸" : template.CollapseMark };
        if(template.IsSystemHeader)mountedHeaders.Add(live,new(template.MemberIds,live.MemberIds));
        return live;
    }

    internal void AppendRows(List<Row> rows, bool collapsed, ref int stripe, System.Threading.CancellationToken token,
        Action<Row>? opening = null)
    {
        var count = collapsed ? 1 : _templates.Count;
        for (var i = 0; i < count; i++)
        {
            var template = _templates[i];
            token.ThrowIfCancellationRequested();
            // The first row is the system header; only visible positions
            // participate in the alternating stripes, even after filtering.
            var row = LiveRow(template, i == 0 && collapsed, ref stripe, keepTemplate: true);
            rows.Add(row);
            opening?.Invoke(row);
        }
    }
}
