using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMixedCellCommandTests
{
    [Fact]
    public void EmptyAndUnidentifiedMixedGroupRejectedBeforeSql()
    {
        Assert.Throws<ArgumentException>(() => SqlMixedCellWriteCommand.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => SqlMixedCellWriteCommand.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty));
    }

    [Fact]
    public void AggregateInputBudgetStopsEnumerationAtFirstExcessCell()
    {
        var visited = 0;
        IEnumerable<SqlMixedCellWriteCommand.NoteEdit> Infinite()
        {
            while (true) { visited++; yield return null!; }
        }
        Assert.Throws<ArgumentException>(() => SqlMixedCellWriteCommand.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Infinite()));
        Assert.Equal(33, visited);
    }

    private static SqlWriteIntent Intent(string kind) => new(Guid.NewGuid(), Guid.NewGuid(), kind,
        [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
        atomicGroupId: Guid.NewGuid(), protocolEpoch: Guid.NewGuid());

    private sealed class UnreviewedAdapter(string kind) : ISqlWriteAdapter
    {
        public string Kind => kind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => throw new InvalidOperationException("Must not prepare.");
        public void Validate(SqlConnection c, SqlTransaction t, SqlWriteIntent intent) => throw new InvalidOperationException();
        public SqlWriteReceipt Apply(SqlConnection c, SqlTransaction t, SqlWriteIntent intent) => throw new InvalidOperationException();
    }

    [Theory]
    [InlineData(SqlMixedCellWriteCommand.CommandKind)]
    [InlineData(SqlMixedCellWriteCommand.HistoryKind)]
    [InlineData(SqlMixedCellWriteCommand.FixtureKind)]
    public void ReservedMixedKindsRejectUnreviewedAdapter(string kind)
    {
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(Intent(kind), new UnreviewedAdapter(kind)));
    }

    [Fact]
    public void ConstituentAdmissionUsesTypedParametersInSameCommand()
    {
        using var command = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(command, Intent(SqlMixedCellWriteCommand.CommandKind),
            ["position_notes", "position_purchase_price_key"]);
        Assert.Equal("position_notes", command.Parameters["@requiredKind0"].Value);
        Assert.Equal("position_purchase_price_key", command.Parameters["@requiredKind1"].Value);
        Assert.Contains("kind=@requiredKind0", command.CommandText);
        Assert.Contains("kind=@requiredKind1", command.CommandText);
        Assert.Contains("kind=@kind", command.CommandText);
        Assert.Equal(SqlMixedCellWriteCommand.CommandKind, command.Parameters["@kind"].Value);
    }

    [Fact]
    public void Schema32MixedAdmissionRequiresOnlyExactReviewedConstituentKinds()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var intent = Intent(SqlMixedCellWriteCommand.FixtureKind);
        using var missing = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolAdmission.AppendEnter(missing,intent,schema32FixtureNonce:nonce));
        using var legacy = new SqlCommand();
        Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.AppendEnter(legacy,intent,["position_notes"],nonce));
        using var nested = new SqlCommand();
        Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.AppendEnter(nested,intent,[SqlMixedCellWriteCommand.FixtureKind],nonce));
        using var numeric = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(numeric,intent,[SqlPurchasePriceKeyCommand.FixtureKind],nonce);
        Assert.Equal(SqlPurchasePriceKeyCommand.FixtureKind,numeric.Parameters["@requiredKind0"].Value);
        Assert.Contains("kind=@requiredKind0",numeric.CommandText);
        Assert.Contains("AGR10-expand-1",numeric.CommandText);
    }

    [Fact]
    public void UnchangedPartCanOnlyRetainGuardWithExplicitInternalAllowance()
    {
        var value = SqlWriteValue.From("same");
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "position_notes",
            [new(new(SqlWriteEntity.Position, 1, "note"), value, value)],
            atomicGroupId: Guid.NewGuid(), protocolEpoch: Guid.NewGuid());
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(intent, [new(intent.Changes[0].Target, value, value)]));
        Assert.Throws<InvalidOperationException>(() => SqlWriteUndoStep.FromConfirmed(intent.ClientSessionId, intent, result));
        var inverse = SqlWriteUndoStep.FromConfirmed(intent.ClientSessionId, intent, result, allowUnchanged: true)
            .CreateInverse(Guid.NewGuid(), "position_notes_history");
        Assert.Equal(intent.Changes[0], inverse.Changes[0]);
        Assert.Throws<InvalidOperationException>(() => SqlWriteUndoStep.FromConfirmed(Guid.NewGuid(), intent, result, allowUnchanged: true));
    }
}
