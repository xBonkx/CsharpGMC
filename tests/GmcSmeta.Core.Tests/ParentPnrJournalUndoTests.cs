using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ParentPnrJournalUndoTests
{
    private static SqlWriteValue N(object? value) => SqlWriteValue.From(value);

    private static SqlStageTargetCommand Command(SqlTotalsArticle article, Guid owner, string kind = "kp", bool hasActs = false)
    {
        const long full = 10;
        const long obj = 20;
        var epoch = Guid.NewGuid();
        var legal = new SqlSectionIdentity(full, obj, epoch, "", kind, null, null, kind == "dop" ? 9L : null, "",
            null, null, null, false, true);
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => N(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportAmount] = N(9d);
        values[(int)SqlTotalsArticle.PnrAmount] = N(7d);
        var ctor = typeof(SqlTotalsArticleOriginal).GetConstructors(
            BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var articles = (SqlTotalsArticleOriginal)ctor.Invoke(
            [full, obj, epoch, N(""), values, N(false), N("sum"), true, N(""),
                legal, hasActs, true, false, false]);
        var money = new SqlStageTargetCommand.NativeMoney(N("sum"), N(null), N(9d),
            [new(11, false, false, "", N(null), N("sum"), N(null), N(null), N(3d), N(null)),
             new(12, true, false, "", N(null), N("sum"), N(null), N(null), N(6d), N(0d))], false)
            { ParentPnr = N(7d) };
        var basis = new SqlStageTargetCommand.ParentArticleOriginal(articles, money, [],
            [new(full, 10m, "full"), new(11, 3m, "one"), new(12, 7m, "rest")], "original");
        return SqlStageTargetCommand.CreateParentArticleOwnedSchema32(Guid.NewGuid().ToString("N"),
            basis, articles, article, 20m, Guid.NewGuid(), owner);
    }

    private static SqlWriteExecutionResult Journal(SqlStageTargetCommand command) =>
        new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(change => new SqlWriteAppliedChange(
                change.Target, change.Expected, change.Desired))), alreadyRecorded: true);

    [Theory]
    [InlineData("kp", true)]
    [InlineData("main", true)]
    [InlineData("dop", false)]
    public void LegalParentArticlesKeepOwnNativeInverse(string kind, bool acts)
    {
        var owner = Guid.NewGuid();
        var command = Command(SqlTotalsArticle.PnrAmount, owner, kind, acts);
        var undo = command.CreateInverse(owner, Journal(command), Guid.NewGuid());
        Assert.All(command.Intent.Changes, change => {
            var inverse = undo.Intent.Changes.Single(c => c.Target == change.Target);
            Assert.Equal(change.Expected, inverse.Desired);
            Assert.Equal(change.Desired, inverse.Expected);
        });
    }

    [Fact]
    public void JournalOnlyParentPnrCanUndoAndRedoExactNativeSharesWithoutApply()
    {
        var owner = Guid.NewGuid();
        var command = Command(SqlTotalsArticle.PnrAmount, owner);
        var undo = command.CreateInverse(owner, Journal(command), Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.Count, undo.Intent.Changes.Count);
        Assert.Equal(N(null), undo.Intent.Changes.Single(c => c.Target.Id == 11).Desired);
        Assert.Equal(N(0d), undo.Intent.Changes.Single(c => c.Target.Id == 12).Desired);
        Assert.All(undo.Intent.Changes, c => Assert.Equal("pnr_amount", c.Target.Field));
        foreach (var change in command.Intent.Changes)
        {
            var inverse = undo.Intent.Changes.Single(c => c.Target == change.Target);
            Assert.Equal(change.Desired, inverse.Expected);
            Assert.Equal(change.Expected, inverse.Desired);
        }
        var redo = undo.CreateInverse(owner, Journal(undo), Guid.NewGuid());
        Assert.Equal(command.Intent.Changes, redo.Intent.Changes);
    }

    [Fact]
    public void RejectsUnconfirmedForeignOrOtherArticleJournalEvidence()
    {
        var owner = Guid.NewGuid();
        var pnr = Command(SqlTotalsArticle.PnrAmount, owner);
        var transport = Command(SqlTotalsArticle.TransportAmount, owner);
        Assert.Throws<InvalidOperationException>(() => pnr.CreateInverse(Guid.NewGuid(), Journal(pnr), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => pnr.CreateInverse(owner, Journal(transport), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => pnr.CreateInverse(owner,
            new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => transport.CreateInverse(owner, Journal(transport), Guid.NewGuid()));
    }
}
