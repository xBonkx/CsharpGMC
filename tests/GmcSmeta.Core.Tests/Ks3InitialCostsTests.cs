using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class Ks3InitialCostsTests
{
    private static SqlServerKsContractScope.Scope Scope()
    {
        SqlServerActs.ActInfo Act(long id, string number, DateTime date, decimal net, long doc) =>
            new(id, number, date, date.AddDays(-7), date, false, 5, net * 1.22m, doc,
                Ks3Net: net, Vat: net * .22m, VatRate: 22m);
        return new(1, "Д", Array.Empty<SqlServerKsContractScope.Document>(), new[]
        {
            Act(1, "3", new DateTime(2026, 1, 16), 1_488_622.88m, 1),
            Act(2, "3", new DateTime(2026, 1, 16), 614_515.41m, 2),
            Act(3, "4", new DateTime(2026, 4, 20), 100_000m, 1),
            Act(4, "5", new DateTime(2027, 1, 10), 200_000m, 1)
        });
    }

    [Fact]
    public void InitialTargetsCarryToNextGroupsWithoutChangingPeriodOrActs()
    {
        var source = Scope();
        var costs = Ks3InitialCosts.FromTargets(source, "3", 10_414_687.49m, 2_103_138.29m);
        Assert.Equal(8_311_549.20m, costs.StartNet);
        Assert.Equal(0m, costs.YearNet);
        var json = System.Text.Json.JsonSerializer.Serialize(costs);
        var corrected = source with { InitialCosts = System.Text.Json.JsonSerializer.Deserialize<Ks3InitialCosts>(json) };
        var first = KsGroupReport.Calculate(corrected, "3");
        Assert.Equal(10_414_687.49m, first.SinceStartNet);
        Assert.Equal(2_103_138.29m, first.YearNet);
        Assert.Equal(2_103_138.29m, first.PeriodNet);
        var second = KsGroupReport.Calculate(corrected, "4");
        Assert.Equal(10_514_687.49m, second.SinceStartNet);
        Assert.Equal(2_203_138.29m, second.YearNet);
        Assert.Equal(100_000m, second.PeriodNet);
        Assert.Equal(KsGroupReport.Calculate(source, "4").PeriodGross, second.PeriodGross);
        Assert.Same(source.Acts, corrected.Acts);
        Assert.Equal(8_311_549.20m, KsGroupReport.CalculateSingle(corrected, 3).SinceStartNet -
            KsGroupReport.CalculateSingle(source, 3).SinceStartNet);

        // A later readback must still belong to the same legal owner,
        // without treating independent peer amounts as a failed COMMIT.
        var legal = source with
        {
            LegalAgreementId = 9,
            Documents =
            [
                new(1, 7, "main", "Д", "Договор", null, "", 22m, ""),
                new(2, 7, "dop", "1", "ДС", 1, "", 22m, "")
            ]
        };
        var original = new SqlKsGroupCommand.Original(Guid.NewGuid(), 9, "before", legal, null, null, null, "digest");
        var session = Guid.NewGuid();
        var command = SqlKsGroupCommand.CorrectInitialOwnedSchema32(Guid.NewGuid().ToString("N"),
            original, "3", 10_414_687.49m, 2_103_138.29m, Guid.NewGuid(), session);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        var observed = original with
        {
            Initial = (string?)receipt.Changes.Single().After.Value,
            AgreementVersion = "peer",
            Scope = legal with { Acts = legal.Acts.SkipLast(1).ToArray() }
        };
        Assert.True(command.MatchesReadback(session, ack, observed));
        Assert.False(command.MatchesReadback(Guid.NewGuid(), ack, observed));
        Assert.False(command.MatchesReadback(session, ack, observed with { Initial = null }));
        Assert.False(command.MatchesReadback(session, ack, observed with
            { Scope = observed.Scope with { LegalAgreementId = 10 } }));
        Assert.False(command.MatchesReadback(session, ack, observed with
            { Scope = observed.Scope with { Documents = [legal.Documents[0] with { ObjectId = 8 }, legal.Documents[1]] } }));
        Assert.False(command.MatchesReadback(session, ack, observed with
            { Scope = observed.Scope with { Documents = [legal.Documents[0] with { Kind = "dop", BaseContractId = 2 }, legal.Documents[1]] } }));
        Assert.False(command.MatchesReadback(session, ack, observed with
            { Scope = observed.Scope with { Documents = [legal.Documents[1]] } }));
    }

    [Fact]
    public void AnnualCorrectionDoesNotCarryIntoNextYearAndResetReturnsToBaseline()
    {
        var source = Scope();
        var costs = Ks3InitialCosts.FromTargets(source, "3", 10_414_687.49m, 2_153_138.29m);
        var corrected = source with { InitialCosts = costs };
        Assert.Equal(2_253_138.29m, KsGroupReport.Calculate(corrected, "4").YearNet);
        var next = KsGroupReport.Calculate(corrected, "5");
        Assert.Equal(200_000m, next.YearNet);
        Assert.Equal(10_714_687.49m, next.SinceStartNet);
        var reset = Ks3InitialCosts.FromTargets(corrected, "3", 2_103_138.29m, 2_103_138.29m);
        Assert.Equal(0m, reset.StartNet);
        Assert.Equal(0m, reset.YearNet);
    }

    [Fact]
    public void RejectsSignedHistoryWrongAnchorInvalidAmountsAndImportedGrossOpening()
    {
        var source = Scope();
        Assert.Throws<InvalidOperationException>(() => Ks3InitialCosts.FromTargets(source, "4", 10_000_000m, 3_000_000m));
        Assert.Throws<InvalidOperationException>(() => Ks3InitialCosts.FromTargets(source, "3", 1m, 1m));
        Assert.Throws<InvalidOperationException>(() => Ks3InitialCosts.FromTargets(source, "3", 3_000_000m, 4_000_000m));
        Assert.Throws<InvalidOperationException>(() => Ks3InitialCosts.FromTargets(source with
        { Acts = source.Acts.Select(a => a.Id == 4 ? a with { Signed = true } : a).ToArray() }, "3", 10_000_000m, 3_000_000m));
        Assert.Throws<InvalidOperationException>(() => Ks3InitialCosts.FromTargets(source with
        { Opening = new Ks3OpeningBalance(new DateTime(2025, 12, 31), 10m) }, "3", 10_000_000m, 3_000_000m));
    }
}
