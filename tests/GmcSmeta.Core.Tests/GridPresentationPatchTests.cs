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
