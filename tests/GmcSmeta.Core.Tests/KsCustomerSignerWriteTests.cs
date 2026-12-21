using System.Reflection;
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
        var mutation = command.IndexOf("UPDATE dbo.agreements SET {column}=@desired", StringComparison.Ordinal);
        Assert.True(mutation >= 0);
        Assert.Contains("DATALENGTH({column})=DATALENGTH(@original)", command);
        Assert.Contains("CONVERT(varbinary(4000),{column})=CONVERT(varbinary(4000),@original)", command);
        Assert.Contains("expectedLegalValues[nativeOrdinal] = change.Desired", command);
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

    [Theory]
    [InlineData(true, "cust_post", "Директор ")]
    [InlineData(false, "cust_org", "ООО Пример ")]
    public void PrintedFieldClearsAndReversesOnlyItsExactNativeValue(bool position, string column, string native)
    {
        var before = Draft() with { Position = new("Директор ", 255), Organization = new("ООО Пример ", 2000) };
        var field = position ? SqlKsCustomerSignerCommand.Field.Position : SqlKsCustomerSignerCommand.Field.Organization;
        var cmd = SqlKsCustomerSignerCommand.Create(Nonce, before, "", Guid.NewGuid(), Session, field)!;
        var change = Assert.Single(cmd.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Agreement, 9, column), change.Target);
        Assert.Equal(native, change.Expected.Value);
        Assert.Equal("", change.Desired.Value);
        Assert.Null(SqlKsCustomerSignerCommand.Create(Nonce, before, native, Guid.NewGuid(), Session, field));

        // Stand in for the adapter's terminal SQL readback; never use a same-text peer rowversion as the inverse basis.
        var terminal = before.With(field, "") with { LegalVersion = "000000000000001B" };
        typeof(SqlKsCustomerSignerCommand).GetField("witnessed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(cmd, terminal);
        var receipt = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, [new(change.Target, change.Expected, change.Desired)]));
        Assert.True(cmd.MatchesReadback(Session, receipt, terminal));
        Assert.False(cmd.MatchesReadback(Session, receipt, terminal with { LegalVersion = "000000000000001C" }));
        Assert.False(cmd.MatchesReadback(Session, receipt, terminal with { CustomerName = "Коллега" }));
        Assert.Throws<InvalidOperationException>(() => cmd.CreateInverse(Guid.NewGuid(), receipt, Guid.NewGuid()));
        var undo = Assert.Single(cmd.CreateInverse(Session, receipt, Guid.NewGuid()).Intent.Changes);
        Assert.Equal(change.Target, undo.Target);
        Assert.Equal("", undo.Expected.Value);
        Assert.Equal(native, undo.Desired.Value);
    }

    [Fact]
    public void MissingOrUnreviewedFieldsAndOversizedInputCannotUseTheSignerAdapter()
    {
        var before = Draft() with { Position = new("Директор", 255) };
        Assert.Throws<SqlWriteDependencyException>(() => SqlKsCustomerSignerCommand.Create(Nonce, before,
            "ООО А", Guid.NewGuid(), Session, SqlKsCustomerSignerCommand.Field.Organization));
        Assert.Throws<ArgumentException>(() => SqlKsCustomerSignerCommand.Create(Nonce, before,
            new string('я', 256), Guid.NewGuid(), Session, SqlKsCustomerSignerCommand.Field.Position));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlKsCustomerSignerCommand.Create(Nonce, before,
            "?", Guid.NewGuid(), Session, (SqlKsCustomerSignerCommand.Field)42));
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
