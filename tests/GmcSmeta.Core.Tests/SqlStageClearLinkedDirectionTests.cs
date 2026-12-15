using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageClearLinkedDirectionTests
{
    [Fact]
    public void WholeClearReadsIncomingLinkedRowsAndSectionsThroughTerminalProof()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db",
            "SqlStageAllocationCommand.cs"));
        var projection = source[source.IndexOf("private static ClearMembership ReadClearMembership", StringComparison.Ordinal)
            ..source.IndexOf("private void RequireIntent", StringComparison.Ordinal)];
        Assert.Contains("JOIN stage_rows p ON p.id=linked.stage_src", projection);
        Assert.Contains("JOIN dbo.systems target ON target.id=linked.stage_sys_src", projection);
        Assert.Contains("WHERE target.contract_id=@stage", projection);
        Assert.Contains("SELECT TOP (@limit) kind,id,position_id,owner_id", projection);
        Assert.Contains("SqlWriteBinaryCodec.MaxItems + 1", projection);
        Assert.Contains("SELECT id,parent_id,stage_sys_src,[order] FROM dbo.systems", projection);
        Assert.Contains("sections.Add(new(id, OptionalId(1), OptionalId(2), SqlInteger.ReadInt32(reader, 3)));", projection);
        var apply = source[source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal)
            ..source.IndexOf("var receipt = new SqlWriteReceipt(intent, applied);", StringComparison.Ordinal)];
        var dml = apply.IndexOf("ApplyScopedAllocations", StringComparison.Ordinal);
        Assert.InRange(apply.IndexOf("ReadClearMembership", StringComparison.Ordinal), 0, dml - 1);
        Assert.True(apply.LastIndexOf("ReadClearMembership", StringComparison.Ordinal) > dml);
    }

    [Fact]
    public void WholeClearAndInverseRejectCollateralSectionReordering()
    {
        var retainedSection = new SqlStageAllocationCommand.ClearSection(40, null, 2, Order: 2);
        var independentEmptySection = new SqlStageAllocationCommand.ClearSection(41, 40, null, Order: 0);
        var removedPosition = new SqlStageAllocationCommand.ClearPosition(40, 40, null, 3, false);
        var before = new SqlStageAllocationCommand.ClearMembership([removedPosition], [retainedSection, independentEmptySection]);
        var cleared = before with { Positions = [] };
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(before, cleared, [40]));
        var reorderedSections = new[] { retainedSection, independentEmptySection with { Order = 1 } };
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(before,
            cleared with { Sections = reorderedSections }, [40]));
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(cleared, before, [], [40]));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(cleared,
            before with { Sections = reorderedSections }, [], [40]));
    }

    [Fact]
    public void SectionAndPositionIdNamespacesAreDistinct()
    {
        var retainedSection = new SqlStageAllocationCommand.ClearSection(40, null, 2);
        var removedPosition = new SqlStageAllocationCommand.ClearPosition(40, 40, null, 3, false);
        var sectionLink = new SqlStageAllocationCommand.ClearAuxLink(5, 80, 40, 4);
        var before = new SqlStageAllocationCommand.ClearMembership([removedPosition], [retainedSection])
            { Auxiliary = [sectionLink] };
        var after = before with { Positions = [] };
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(before, after, [40]));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(before, after with
            { Auxiliary = [sectionLink with { Id = 81 }] }, [40]));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(before, after with
            { Auxiliary = [sectionLink with { Owner = 18 }] }, [40]));
        var positionLink = new SqlStageAllocationCommand.ClearAuxLink(4, 80, 40, 3);
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(before with
            { Auxiliary = [positionLink] }, after with { Auxiliary = [positionLink] }, [40]));
    }
}
