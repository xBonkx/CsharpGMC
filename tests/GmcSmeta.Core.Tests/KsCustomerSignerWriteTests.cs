using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsCustomerSignerWriteTests
{
    [Fact]
    public void ConfirmedRequisitesHaveAnIndependentCustomerSignerWriter()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GmcSmeta.slnx"))) dir=dir.Parent;
        Assert.NotNull(dir);
        var db = Path.Combine(dir.FullName, "src", "GmcSmeta.Core", "Db");
        Assert.Contains("SignerEditable", File.ReadAllText(Path.Combine(db, "SqlServerKsRequisites.cs")));
        var command = File.ReadAllText(Path.Combine(db, "SqlKsCustomerSignerCommand.cs"));
        var mutation = command.IndexOf("UPDATE dbo.agreements SET cust_name=@desired", StringComparison.Ordinal);
        Assert.True(mutation >= 0);
        Assert.DoesNotContain("UPDATE dbo.objects", command);
        Assert.DoesNotContain("UPDATE dbo.contracts", command);
        Assert.Contains("peer.agreement_id=a.id AND peer.id<>c.id", command);
        Assert.Contains("act.contract_id=c.id AND (act.signed IS NULL OR act.signed<>0)", command);
        Assert.Contains("WITH(FORCESEEK,HOLDLOCK)", command);
        Assert.Contains("row_version=@oldVersion", command);
        var journal = command.IndexOf("SqlWriteReceiptStore.Record", mutation);
        var readback = command.IndexOf("var after = Current()", journal);
        var witness = command.IndexOf("witnessed = after.Basis", readback);
        Assert.True(journal > mutation && readback > journal && witness > readback);
    }

    private static readonly Guid Epoch = Guid.NewGuid(), Session = Guid.NewGuid();
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static SqlKsCustomerSignerCommand.Basis Draft(string name = "Петров П. П. ") =>
        new(Epoch, 23, 7, 9, "5", "", "000000000000001A", name);

    [Fact]
    public void IntentPreservesNativeTextAndOwnsOnlyTheExactAgreementField()
    {
        var before = Draft();
        var cmd = Assert.IsType<SqlKsCustomerSignerCommand>(
            SqlKsCustomerSignerCommand.Create(Nonce, before, "", Guid.NewGuid(), Session));
        var change = Assert.Single(cmd.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Agreement, 9, "cust_name"), change.Target);
        Assert.Equal("Петров П. П. ", change.Expected.Value);
        Assert.Equal("", change.Desired.Value);
        Assert.Equal(Epoch, cmd.Intent.ProtocolEpoch);
        Assert.Equal(SqlKsCustomerSignerCommand.FixtureKind, cmd.Intent.Kind);
        Assert.Contains(cmd.PrepareScope(cmd.Intent).Requests,
            r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Agreement, 9, SqlWriteScopeRole.Membership) && r.Mode == SqlWriteLockMode.Exclusive);
        var other = SqlKsCustomerSignerCommand.Create(Nonce, before, "Иванов", Guid.NewGuid(), Session)!;
        Assert.Throws<ArgumentException>(() => cmd.PrepareScope(other.Intent));
        Assert.Null(SqlKsCustomerSignerCommand.Create(Nonce, before, before.CustomerName, Guid.NewGuid(), Session));
        Assert.Throws<ArgumentException>(() =>
            SqlKsCustomerSignerCommand.Create(Nonce, before, new string('я', 256), Guid.NewGuid(), Session));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlKsCustomerSignerCommand.Create(Nonce, before with { AgreementId = 0 }, "Иванов", Guid.NewGuid(), Session));
    }

    [Fact]
    public void PostimageProofDetectsSameNamePeerWritesAndAbsentWitness()
    {
        var terminal = Draft("Петров") with { LegalVersion = "000000000000001B" };
        Assert.True(SqlKsCustomerSignerCommand.WitnessMatches(terminal, terminal));
        Assert.False(SqlKsCustomerSignerCommand.WitnessMatches(terminal, terminal with { LegalVersion = "000000000000001C" }));
        Assert.False(SqlKsCustomerSignerCommand.WitnessMatches(terminal, terminal with { AgreementId = 10 }));
        Assert.False(SqlKsCustomerSignerCommand.WitnessMatches(terminal, terminal with { Epoch = Guid.NewGuid() }));
        Assert.False(SqlKsCustomerSignerCommand.WitnessMatches(terminal, terminal with { CustomerName = "Петров " }));
        Assert.False(SqlKsCustomerSignerCommand.WitnessMatches(terminal, null));
        Assert.False(SqlKsCustomerSignerCommand.WitnessMatches(null, terminal));

        var cmd = SqlKsCustomerSignerCommand.Create(Nonce, Draft(), "Петров", Guid.NewGuid(), Session)!;
        var change = Assert.Single(cmd.Intent.Changes);
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, [new(change.Target, change.Expected, change.Desired)]));
        Assert.False(cmd.MatchesReadback(Session, result, terminal));
        Assert.Throws<InvalidOperationException>(() => cmd.CreateInverse(Session, result, Guid.NewGuid()));
    }
}
