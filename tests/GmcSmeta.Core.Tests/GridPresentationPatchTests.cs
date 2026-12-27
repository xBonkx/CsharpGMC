using GmcSmeta.App;
using System.Reflection;
using Xunit.Abstractions;

namespace GmcSmeta.Core.Tests;

public sealed class GridPresentationPatchTests(ITestOutputHelper output)
{
    private sealed class Row(string name, long[] members)
    {
        public string Name { get; set; } = name;
        public long[] Members { get; set; } = members;
        public string Display => Name.Length == 0 ? "" : Name;
    }

    private static readonly PropertyInfo[] Fields =
        [typeof(Row).GetProperty(nameof(Row.Name))!, typeof(Row).GetProperty(nameof(Row.Members))!,
         typeof(Row).GetProperty(nameof(Row.Display))!];

    [Fact]
    public void WarmPatchDoesNotAllocateSnapshotArrayPerRow()
    {
        var row = new Row("old", [1, 2]);
        var next = new Row("new", [1, 2]);
        Action<string> ignore = static _ => { };
        for (var i = 0; i < 5000; i++) GridPresentationPatch.Apply(row, next, Fields, ignore);

        var start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2500; i++) GridPresentationPatch.Apply(row, next, Fields, ignore);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        output.WriteLine($"Warm 2500-row value/reference patch: {allocated} bytes.");
        Assert.True(allocated <= 2048, $"Warm 2500-row value/reference patch allocated {allocated} bytes.");
    }

    [Fact]
    public void NestedPatchKeepsOuterSnapshotAndEqualMemberArray()
    {
        var memberIds = new long[] { 1, 2 };
        var outer = new Row("old", memberIds);
        var inner = new Row("inside", [4]);
        var outerEvents = new List<string>();
        var innerEvents = new List<string>();
        GridPresentationPatch.Apply(outer, new Row("new", [1, 2]), Fields, outerEvents.Add,
            () => GridPresentationPatch.Apply(inner, new Row("nested", [4, 5]), Fields, innerEvents.Add));

        Assert.Equal("new", outer.Name);
        Assert.Same(memberIds, outer.Members);
        Assert.Equal(["Name", "Display"], outerEvents);
        Assert.Equal(["Name", "Members", "Display"], innerEvents);
    }

    private sealed class PreviewRow(string backing, string? overlay = null)
    {
        private string _backing = backing;
        public string? Overlay { get; set; } = overlay;
        public int Sets { get; private set; }
        public string Backing => _backing;
        public string Color { get => Overlay ?? _backing; set { Sets++; _backing = value; } }
        public string Display => Color;
    }

    [Fact]
    public void ExplicitChangedCanonicalPropertySetsMaskedBackingOnceWithoutDuplicateDisplayNotification()
    {
        var property = typeof(PreviewRow).GetProperty(nameof(PreviewRow.Color))!;
        PropertyInfo[] fields = [property, typeof(PreviewRow).GetProperty(nameof(PreviewRow.Display))!];
        var live = new PreviewRow("White", "#FFF1A8");
        var next = new PreviewRow("#FFF1A8");
        var changes = new List<string>();
        Assert.Equal(next.Color, live.Color);
        GridPresentationPatch.Apply(live, next, fields, changes.Add, changedCanonicalProperty: property);
        Assert.Equal(1, live.Sets);
        Assert.Equal("#FFF1A8", live.Backing);
        Assert.Empty(changes);
        live.Overlay = null;
        Assert.Equal("#FFF1A8", live.Color);
        GridPresentationPatch.Apply(live, next, fields, changes.Add);
        Assert.Equal(1, live.Sets);
        Assert.Empty(changes);

        // The same explicit backing proof on an unmasked different value
        // neither performs a second setter nor repeats effective notification.
        GridPresentationPatch.Apply(live, new PreviewRow("White"), fields, changes.Add, changedCanonicalProperty: property);
        Assert.Equal(2, live.Sets);
        Assert.Equal("White", live.Backing);
        Assert.Equal(["Color", "Display"], changes);
    }

    [Fact]
    public void CallbackFailureDoesNotAffectNextPatch()
    {
        var live = new Row("before", [1]);
        var next = new Row("after", [1]);
        Assert.Throws<InvalidOperationException>(() =>
            GridPresentationPatch.Apply(live, next, Fields, static _ => { },
                () => throw new InvalidOperationException()));

        var changes = new List<string>();
        GridPresentationPatch.Apply(live, next, Fields, changes.Add);
        Assert.Equal(["Name", "Display"], changes);
    }
}
