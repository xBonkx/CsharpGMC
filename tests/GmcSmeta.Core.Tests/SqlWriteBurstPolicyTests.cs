using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteBurstPolicyTests
{
    private sealed class Adapter : ISqlWriteAdapter
    {
        public string Kind => "probe";
        internal int Preparations;
        internal bool BorrowPaletteBudget;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            Preparations++;
            return new(intent.Changes.Select(c => new SqlWriteScopeRequest(
                new(c.Target.Entity, c.Target.Id, SqlWriteScopeRole.Field, c.Target.Field), SqlWriteLockMode.Exclusive)), BorrowPaletteBudget);
        }
        public void Validate(SqlConnection c, SqlTransaction t, SqlWriteIntent intent) => throw new InvalidOperationException();
        public SqlWriteReceipt Apply(SqlConnection c, SqlTransaction t, SqlWriteIntent intent) => throw new InvalidOperationException();
    }

    private static SqlWritePreparedCommand Command(Guid session, Guid epoch, long id = 1, Adapter? adapter = null) =>
        SqlWriteExecutor.Prepare(new(Guid.NewGuid(), session, "probe",
            [new(new(SqlWriteEntity.Position, id, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
            protocolEpoch: epoch), adapter ?? new Adapter());

    [Fact]
    public void PreparationRetainsExactIntentAndAddsReservedScopesOnce()
    {
        var adapter = new Adapter();
        var command = Command(Guid.NewGuid(), Guid.NewGuid(), adapter: adapter);
        Assert.Equal(1, adapter.Preparations);
        Assert.Single(command.DomainScope.Requests);
        Assert.Equal(3, command.ExecutionScope.Requests.Count);
        Assert.Contains(command.ExecutionScope.Requests, r => r.Key == SqlWriteScopeKey.ForOperation(command.Intent.OperationId));
        Assert.Contains(command.ExecutionScope.Requests, r => r.Key == SqlWriteScopeKey.ForProtocol());
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.ExecutePrepared(
            "Server=localhost;Database=GmcSmetaProd;Integrated Security=True", command));
        Assert.Equal(1, adapter.Preparations);
    }

    [Fact]
    public void CompleteScopeBudgetIncludesReservedLocksBeforeDispatch()
    {
        SqlWriteIntent Intent(int count) => new(Guid.NewGuid(), Guid.NewGuid(), "probe",
            Enumerable.Range(1, count).Select(i => new SqlWriteChange(
                new(SqlWriteEntity.Position, i, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))),
            atomicGroupId: Guid.NewGuid(), protocolEpoch: Guid.NewGuid());
        var adapter = new Adapter();
        var maximum = SqlWriteExecutor.Prepare(Intent(SqlWriteScopeLocks.MaxDomainRequests), adapter);
        Assert.Equal(SqlWriteScopeLocks.MaxRequests, maximum.ExecutionScope.Requests.Count);
        Assert.Equal(SqlWriteScopeLocks.ReservedExecutorRequests,
            maximum.ExecutionScope.Requests.Count - maximum.DomainScope.Requests.Count);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlWriteExecutor.Prepare(Intent(SqlWriteScopeLocks.MaxDomainRequests + 1), adapter));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlWriteExecutor.Prepare(Intent(SqlWriteScopeLocks.MaxRequests + 1), adapter));
        Assert.Equal(3, adapter.Preparations);
        adapter.BorrowPaletteBudget = true;
        Assert.Throws<SqlWriteDependencyException>(() => SqlWriteExecutor.Prepare(Intent(1), adapter));
        Assert.Throws<SqlWriteDependencyException>(() => SqlWriteExecutor.Prepare(Intent(1500), adapter));
    }

    [Theory]
    [InlineData(SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlWriteExecutionState.ConfirmedFenced)]
    [InlineData(SqlWriteExecutionState.Rejected)]
    public void NonAppliedOrUnprovenOutcomeStopsEvenIndependentNextReservation(SqlWriteExecutionState state)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var policy = new SqlWriteBurstPolicy(session, epoch);
        var gate = new OrderedWriteGate();
        using var first = gate.Reserve();
        using var next = gate.Reserve();
        var command = Command(session, epoch);
        Assert.Equal(SqlWriteBurstDecision.Dispatch, policy.BeforeNext(command, first));
        // Even a synthetic isolated conflict cannot authorize an unreviewed adapter.
        var change = command.Intent.Changes[0];
        policy.Observe(command, new(state, conflict: new(change.Target, change.Expected,
            SqlWriteValue.From("foreign"), change.Desired, true)));
        Assert.False(policy.AcceptNewSubmissions);
        Assert.Equal(SqlWriteBurstDecision.StopForReconciliation, policy.BeforeNext(Command(session, epoch, 2), next));
    }

    [Theory]
    [InlineData("missing-receipt")]
    [InlineData("applied-conflict")]
    [InlineData("applied-error")]
    [InlineData("applied-sql-error")]
    public void MissingOrContradictoryReceiptCannotAdvanceHistoryOrReopenBurst(string fault)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var first = gate.Reserve();
        var policy = new SqlWriteBurstPolicy(session, epoch);
        var command = Command(session, epoch);
        Assert.Equal(SqlWriteBurstDecision.Dispatch, policy.BeforeNext(command, first));
        var change = command.Intent.Changes[0];
        var receipt = new SqlWriteReceipt(command.Intent,
            [new(change.Target, change.Expected, change.Desired)]);
        var result = fault switch
        {
            "missing-receipt" => new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied),
            "applied-conflict" => new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt,
                conflict: new(change.Target, change.Expected, SqlWriteValue.From("foreign"), change.Desired, true)),
            "applied-error" => new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt,
                errorType: "IOException"),
            "applied-sql-error" => new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt,
                sqlErrorNumber: 1205),
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.False(SqlWriteReceipt.IsConfirmed(session, command.Intent, result));
        Assert.Throws<InvalidOperationException>(() => SqlWriteUndoStep.FromConfirmed(session, command.Intent, result));
        policy.Observe(command, result);
        Assert.False(policy.AcceptNewSubmissions);
        using var next = gate.Reserve();
        Assert.Equal(SqlWriteBurstDecision.StopForReconciliation,
            policy.BeforeNext(Command(session, epoch, 2), next));
        // A genuine journal replay is still exact own confirmed evidence.
        var replay = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt, alreadyRecorded: true);
        Assert.True(SqlWriteReceipt.IsConfirmed(session, command.Intent, replay));
        Assert.NotNull(SqlWriteUndoStep.FromConfirmed(session, command.Intent, replay));
    }
}
