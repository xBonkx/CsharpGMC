using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ColumnOrderPolicyTests
{
    [Fact]
    public void FixedSlotsSurviveDragAndRestore()
    {
        string[] defaults = ["number", "name", "mode", "qty", "price", "basis"];
        var fixedIds = new HashSet<string> { "number", "mode", "basis" };
        Assert.Equal(new[] { "number", "price", "mode", "qty", "name", "basis" },
            ColumnOrderPolicy.Normalize(defaults, ["basis", "price", "mode", "qty", "name", "number"], fixedIds));
    }

    [Fact]
    public void UnknownDuplicateAndAbsentIdsDoNotDisplaceNewColumns()
    {
        string[] defaults = ["number", "name", "qty", "new", "basis"];
        Assert.Equal(new[] { "number", "qty", "name", "new", "basis" },
            ColumnOrderPolicy.Normalize(defaults, ["old", "qty", "qty", "basis"], new HashSet<string> { "number", "basis" }));
    }

    [Fact]
    public void ResetAndAllFixedKeepDefaultOrder()
    {
        string[] defaults = ["a", "b", "c"];
        Assert.Equal(defaults, ColumnOrderPolicy.Normalize(defaults, [], new HashSet<string> { "a" }));
        Assert.Equal(defaults, ColumnOrderPolicy.Normalize(defaults, ["c", "b", "a"], defaults.ToHashSet()));
        Assert.Empty(ColumnOrderPolicy.Normalize([], ["stale"], new HashSet<string>()));
    }

    [Fact]
    public void StageColumnsCanMoveAcrossBaseColumnsAndSurviveRebuild()
    {
        string[] defaults = ["number", "name", "qty", "price", "basis", "stage:41", "stage:0"];
        string[] chosen = ["stage:0", "price", "stage:41", "number", "name", "qty", "basis"];
        var movable = new HashSet<string>();
        Assert.Equal(chosen, ColumnOrderPolicy.Normalize(defaults, chosen, movable));
        Assert.Equal(new[] { "stage:0", "price", "number", "name", "qty", "basis", "stage:42" },
            ColumnOrderPolicy.Normalize(
                ["number", "name", "qty", "price", "basis", "stage:42", "stage:0"], chosen, movable));
        Assert.Equal(defaults, ColumnOrderPolicy.Normalize(defaults, [], movable));
    }

    [Fact]
    public void MissingProgressPriceIsInsertedBeforeExistingRemainderWithoutOverridingSavedChoice()
    {
        string[] old=["Num#0","Name#0","Left#0","LeftSum#0","Issued#0"];
        string[] expected=["Num#0","Name#0","Left#0","Price#0","LeftSum#0","Issued#0"];
        Assert.Equal(expected,ColumnOrderPolicy.InsertMissingBefore(old,"Price#0","LeftSum#0"));
        Assert.Equal(expected,ColumnOrderPolicy.Normalize(expected,
            ColumnOrderPolicy.InsertMissingBefore(old,"Price#0","LeftSum#0"),new HashSet<string>{"Num#0"}));
        string[] custom=["Num#0","LeftSum#0","Issued#0","Name#0","Left#0"];
        Assert.Equal(new[]{"Num#0","Price#0","LeftSum#0","Issued#0","Name#0","Left#0"},
            ColumnOrderPolicy.InsertMissingBefore(custom,"Price#0","LeftSum#0"));
        string[] chosen=[..old,"Price#0"];
        Assert.Equal(chosen,ColumnOrderPolicy.InsertMissingBefore(chosen,"Price#0","LeftSum#0"));
        Assert.Empty(ColumnOrderPolicy.InsertMissingBefore([],"Price#0","LeftSum#0"));
        Assert.Equal(new[]{"Num#0"},ColumnOrderPolicy.InsertMissingBefore(["Num#0"],"Price#0","LeftSum#0"));
    }

    [Fact]
    public void DuplicateDefaultIdsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => ColumnOrderPolicy.Normalize(["a", "a"], [], new HashSet<string>()));
    }
}
