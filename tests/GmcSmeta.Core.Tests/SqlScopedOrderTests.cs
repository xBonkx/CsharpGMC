using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedOrderTests
{
    private static SqlSectionOrderOriginal.Entry[] Tree() =>
        [new(10,null,7),new(11,10,9),new(12,10,20),new(13,null,30)];

    [Fact]
    public void FullPermutationPreservesExistingParentAndChildren()
    {
        Assert.Equal(new long[]{13,10,12,11},SqlSectionOrderOriginal.RequirePermutation(Tree(),[13L,10L,12L,11L]));
        Assert.Throws<ArgumentException>(()=>SqlSectionOrderOriginal.RequirePermutation(Tree(),[13L,11L,10L,12L]));
        Assert.Throws<ArgumentException>(()=>SqlSectionOrderOriginal.RequirePermutation(Tree(),[10L,11L,12L]));
        Assert.Throws<ArgumentException>(()=>SqlSectionOrderOriginal.RequirePermutation(Tree(),[10L,11L,12L,12L]));
        Assert.Throws<ArgumentException>(()=>SqlSectionOrderOriginal.RequirePermutation(Tree(),[10L,11L,12L,99L]));
        var displayed = new (long Id, long? ParentId)[] { (10,null),(11,10),(12,10),(13,null) };
        Assert.True(SqlSectionOrderOriginal.MatchesDisplayedTree(Tree(), displayed));
        Assert.False(SqlSectionOrderOriginal.MatchesDisplayedTree(Tree(), displayed.Reverse()));
        Assert.False(SqlSectionOrderOriginal.MatchesDisplayedTree(Tree(), displayed.Take(3)));
        Assert.False(SqlSectionOrderOriginal.MatchesDisplayedTree(Tree(), displayed.Select(x=>x.Id==12 ? (x.Id,(long?)13) : x)));
        Assert.False(SqlSectionOrderOriginal.MatchesDisplayedTree(Tree().Select(x=>x.Id==11 ? x with { Order=21 } : x).ToArray(), displayed));
        // Renumbering native gaps without changing visible siblings is harmless
        // at capture, but the new exact order values are fenced by the command.
        Assert.True(SqlSectionOrderOriginal.MatchesDisplayedTree(Tree().Select(x=>x with { Order=x.Order+100 }).ToArray(), displayed));
    }

    [Fact]
    public void SiblingPlacementKeepsLinkedNativeParentsAndRefusesForeignAnchors()
    {
        var tree = Tree().Select(e => e with { StageSource = e.Id + 100 }).ToArray();
        Assert.Equal(new long[] { 13,10,11,12 },
            SqlSectionOrderOriginal.PlanSiblingPlacement(tree, 10, null, 13));
        Assert.Equal(new long[] { 10,12,11,13 },
            SqlSectionOrderOriginal.PlanSiblingPlacement(tree, 12, 10, null));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlSectionOrderOriginal.PlanSiblingPlacement(tree, 11, 13, null));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlSectionOrderOriginal.PlanSiblingPlacement(tree, 13, null, 11));
    }

    [Fact]
    public void LargeLinkedEstimatePreparesOnlyExactNativeSectionChanges()
    {
        const int contract = 42;
        var count = EstimateDragPlan.MaxPositions + 1;
        var identity = new SqlSectionIdentity(contract, 8, Guid.NewGuid(), "", "kp", 5, 6, null,
            "", "0000000000000001", "", null, false, true, StageOf: 41, ParentKind: "main");
        var first = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "First", "",
            0, 0, 0, null, false, "") { SystemId = 10 };
        var second = first with { SystemId = 13, SortKey = count + 1, Name = "Second" };
        var positions = Enumerable.Range(1, count).Select(i => first with
        { Kind = RowKind.Position, Id = i, SortKey = i }).ToArray();
        var rows = new[] { first }.Concat(positions).Append(second).ToArray();
        var document = new EstimateDocument(contract, "", "", "", "", "", 22, false, false,
            "", 2, count, rows, positions, new(contract, "kp", "", 22, 0, 0, 0, 0, 0, count))
        {
            PrintManualNumbering = true,
            NativeSectionOrders = new Dictionary<int, int?> { [10] = 7, [13] = 30 },
            NativeSectionSources = new Dictionary<int, long?> { [10] = 110, [13] = 113 }
        };
        Assert.Null(EstimateMovePreview.TryCreateSection(document, 13, null, null, false, out _));

        var original = SqlSectionOrderOriginal.FromDisplayed(identity, document);
        var order = SqlSectionOrderOriginal.PlanSiblingPlacement(original.Entries, 13, null, null);
        var command = SqlSectionOrderCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), order);
        Assert.Equal(new long[] { 13, 10 }, order);
        Assert.Equal(2, command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes, change =>
        {
            Assert.Equal(SqlWriteEntity.System, change.Target.Entity);
            Assert.Equal("order", change.Target.Field);
        });
    }

    [Fact]
    public void RefuseNestedOrForeignParentsAndBoundEnumeration()
    {
        Assert.Throws<SqlWriteDependencyException>(()=>SqlSectionOrderOriginal.RequireTree(
            [new(10,null,0),new(11,10,1),new(12,11,2)]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlSectionOrderOriginal.RequireTree(
            [new(10,null,0),new(11,99,1)]));
        var limit=SqlSectionOrderOriginal.MaxSections;
        Assert.Equal(GmcSmeta.Core.Domain.EstimateDragPlan.MaxPositions,limit);
        Assert.True(limit*4+64<SqlWriteBinaryCodec.MaxItems);
        Assert.True(limit>SqlScopedOrderWrite.InlineLimit);
        Assert.True(SqlScopedOrderWrite.InlineLimit*3+7<2100);
        var maximum=Enumerable.Range(1,limit).Select(id=>new SqlSectionOrderOriginal.Entry(id,null,id)).ToArray();
        SqlSectionOrderOriginal.RequireTree(maximum);
        Assert.Equal(maximum,SqlSectionOrderOriginal.CaptureBoundedTree(maximum.Reverse()));
        var capturedCount=0;
        IEnumerable<SqlSectionOrderOriginal.Entry> ExcessTree()
        {
            while(true) yield return new(++capturedCount,null,0);
        }
        Assert.Throws<SqlWriteDependencyException>(()=>SqlSectionOrderOriginal.CaptureBoundedTree(ExcessTree()));
        Assert.Equal(limit+1,capturedCount);
        Assert.True(SqlSectionOrderOriginal.MatchesDisplayedTree(maximum,maximum.Select(e=>(e.Id,e.ParentId))));
        Assert.Equal(maximum.Reverse().Select(e=>e.Id),
            SqlSectionOrderOriginal.RequirePermutation(maximum,maximum.Reverse().Select(e=>e.Id)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlSectionOrderOriginal.RequireTree(
            Enumerable.Range(1,limit+1).Select(id=>new SqlSectionOrderOriginal.Entry(id,null,id)).ToArray()));
        var count=0;
        IEnumerable<long> TooMany() { while(true) yield return ++count; }
        Assert.Throws<ArgumentException>(()=>SqlSectionOrderOriginal.RequirePermutation(Tree(),TooMany()));
        Assert.Equal(limit+1,count);
        // Both reorder adapters use bounded exact native trees and a fixed
        // parent fence, not one application lock per descendant.
        var positionLimit=SqlPositionOrderOriginal.MaxPositions;
        Assert.Equal(limit,positionLimit);
        Assert.True(positionLimit*5+64<SqlWriteBinaryCodec.MaxItems);
        var positions=maximum.Take(positionLimit).ToArray();
        SqlSectionOrderOriginal.RequireTree(positions,positionLimit);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlSectionOrderOriginal.RequireTree(
            Enumerable.Range(1,positionLimit+1).Select(id=>new SqlSectionOrderOriginal.Entry(id,null,id)).ToArray(),positionLimit));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlSectionOrderOriginal.RequirePermutation(
            Enumerable.Range(1,positionLimit+1).Select(id=>new SqlSectionOrderOriginal.Entry(id,null,id)).ToArray(),maximum.Select(e=>e.Id),positionLimit));
    }

    [Fact]
    public void SchemaEligibilityRewriteRequiresOneExactReviewedMarker()
    {
        const string marker="AND EXISTS(SELECT 1 FROM dbo.meta sv WHERE sv.[key]=N'schema_version' AND sv.[value]=N'28')";
        Assert.Throws<InvalidOperationException>(()=>SqlPlainPositionRead.WithSchema32Eligibility("SELECT 1"));
        Assert.Throws<InvalidOperationException>(()=>SqlPlainPositionRead.WithSchema32Eligibility(marker+" "+marker));
        var rewritten=SqlPlainPositionRead.WithSchema32Eligibility(marker);
        Assert.Contains("AGR10-expand-1",rewritten);
        Assert.Contains("c.agreement_id IS NULL",rewritten);
        Assert.DoesNotContain("[value]=N'28'",rewritten);
    }

    [Fact]
    public void KsChargeInputUsesSharedPolicyAndRefusesOrdinaryTarget()
    {
        Assert.Equal(12.5d,SqlActChargeOriginal.Prepare(12.5m).Value);
        Assert.Equal("smr_amount", SqlActChargeOriginal.Column(SqlActChargeField.Smr));
        foreach (var mode in new[] { "", "sum", "pos", "percent", "systems" })
        {
            Assert.Equal(mode is "sum" or "percent" or "systems",
                SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr, mode));
            Assert.True(SqlActChargeOriginal.SupportsMode(SqlActChargeField.Transport, mode));
            Assert.True(SqlActChargeOriginal.SupportsMode(SqlActChargeField.Pnr, mode));
            Assert.False(SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr, mode, true));
            Assert.False(SqlActChargeOriginal.SupportsMode(SqlActChargeField.Transport, mode, true));
            Assert.True(SqlActChargeOriginal.SupportsMode(SqlActChargeField.Pnr, mode, true));
        }
        var date=new DateTime(2026,12,15);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"01","D","","A",
            date,date,date,"systems","main",null,"",null,false);
        var negativeZero=BitConverter.Int64BitsToDouble(long.MinValue);
        Assert.True(scope.SameNative(scope with { }));
        Assert.False(scope.SameNative(scope with { ContractDiscount=negativeZero }));
        Assert.False(scope.SameNative(scope with { Discount=negativeZero }));
        Assert.False(scope.SameNative(scope with { SmrBySystem=true }));
        Assert.False(scope.SameNative(scope with { SectionJson="{}" }));
        Assert.False(scope.SameNative(scope with { SmrMode="sum" }));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlActChargeOriginal.Prepare(-1m));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlActChargeOriginal.Prepare(1_000_000_000_001m));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlActChargeOriginal.Column((SqlActChargeField)99));
        const string cs="Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        const string nonce="abcdef0123456789abcdef0123456789";
        Assert.Throws<InvalidOperationException>(() => { _ = SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,7,1,SqlActChargeField.Pnr); });
    }

    [Fact]
    public void BothReordersRefuseOrdinaryTargetBeforeNetwork()
    {
        const string cs="Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        const string nonce="abcdef0123456789abcdef0123456789";
        Assert.Throws<InvalidOperationException>(() => { _ = SqlSectionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,7); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlPositionOrderOriginal.CaptureOwnedSchema32Async(cs,nonce,7,1); });
    }
}
