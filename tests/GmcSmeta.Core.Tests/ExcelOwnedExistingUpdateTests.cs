using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelOwnedExistingUpdateTests
{
    private static ExcelExistingUpdatePlan Plan()
    {
        ExcelExistingDbRow old = new(8, 3, null, "Section", "", "1", "Row", "шт",
            1, 12, 9, 1, "", "", 15, "{}", false, false, true);
        ExcelExistingSourceRow incoming = new(1, null, "Section", "", "1", "Row", "шт",
            3, 99, 98, 97, "Excel note", 19, 8);
        var plan = ExcelExistingUpdatePlan.Build(1, "origin", new string('A', 64), [old], [incoming], ["Section"]);
        Assert.Single(plan.Differences).Apply = true;
        return plan;
    }

    private static SqlServerExcelExistingUpdate.OwnedPreview Preview(ExcelExistingUpdatePlan plan,
        double nativeQuantity = 1) =>
        new(plan, new SqlSectionIdentity(1, 2, Guid.NewGuid(), "", "kp", null, null, null, "",
            null, null, null, false, true), new Dictionary<long, SqlServerExcelExistingUpdate.OwnedRow>
        {
            [8] = new(8, nativeQuantity, "{}", "sql-native")
        });

    [Fact]
    public void ApprovedChangeOwnsOnlyQuantityAndExactProvenance()
    {
        var plan = Plan();
        var command = SqlServerExcelExistingUpdate.OwnedExistingCommand.Create(
            Guid.NewGuid().ToString("N"), Preview(plan), plan, Guid.NewGuid(), Guid.NewGuid());
        var changes = command.Intent.Changes.ToDictionary(x => x.Target.Field);
        Assert.Equal(2, changes.Count);
        Assert.All(changes.Values, x => Assert.Equal(8L, x.Target.Id));
        Assert.Equal(SqlWriteValue.From(1d), changes["qty"].Expected);
        Assert.Equal(SqlWriteValue.From(3d), changes["qty"].Desired);
        Assert.Equal(SqlWriteValue.From("{}"), changes["extra_json"].Expected);
        Assert.NotEqual(changes["extra_json"].Expected, changes["extra_json"].Desired);
    }

    [Fact]
    public void RefusesPlanFromAnotherPreviewEvenIfItsDiffIsIdentical()
    {
        var frozen = Preview(Plan());
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerExcelExistingUpdate.OwnedExistingCommand.Create(
            Guid.NewGuid().ToString("N"), frozen, Plan(), Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void RefusesDivergenceBetweenNativeReadAndExcelProjection()
    {
        var plan = Plan();
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerExcelExistingUpdate.OwnedExistingCommand.Create(
            Guid.NewGuid().ToString("N"), Preview(plan, nativeQuantity: 2), plan, Guid.NewGuid(), Guid.NewGuid()));
    }
}
