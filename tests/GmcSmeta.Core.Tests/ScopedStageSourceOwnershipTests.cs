namespace GmcSmeta.Core.Tests;

public sealed class ScopedStageSourceOwnershipTests
{
    [Fact]
    public void InPlaceQuantityAndFormulaCheckSectionTopologyBeforeDmlAndBeforeReceipt()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var witness = source.IndexOf("var inPlaceSections = inputs.Where(x => x.Inline && !Removes(x)", StringComparison.Ordinal);
        var dml = source.IndexOf("SqlServerStages.ApplyScopedAllocations(", StringComparison.Ordinal);
        var preDml = source.LastIndexOf("Evidence(current, current.Rows[i]", dml, StringComparison.Ordinal);
        var postDml = source.IndexOf("InPlaceSectionEvidence(current, before, input) != InPlaceSectionEvidence(after, saved, input)", dml, StringComparison.Ordinal);
        var receipt = source.IndexOf("var receipt = new SqlWriteReceipt", dml, StringComparison.Ordinal);
        Assert.True(witness >= 0 && preDml > witness && dml > preDml && postDml > dml && receipt > postDml);
        Assert.Contains("inPlaceSections.Length == 0 ? SqlActSignatureCommand.Digest(existing)", source[witness..preDml]);
    }

    [Fact]
    public void SameQuantityWithChangedDisplayedFormulaIsRejectedBeforeQueueing()
    {
        const string relative="src/GmcSmeta.App/EstimateView.ScopedStages.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var scoped=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("string.Equals(n.RawFormulas ?? \"\", row.Formulas, StringComparison.Ordinal)", scoped);
        var capture = scoped.IndexOf("var original = await SqlStageAllocationCommand.CaptureOwnedSchema32Async(", StringComparison.Ordinal);
        var exact = scoped.IndexOf("!MatchesFrozenStageSource(edit, original)", capture, StringComparison.Ordinal);
        var enqueue = scoped.IndexOf("await DispatchScopedEstimateAsync(prepared, connection, nonce, epoch)", exact, StringComparison.Ordinal);
        Assert.True(capture >= 0 && exact > capture && enqueue > exact);
    }
}
