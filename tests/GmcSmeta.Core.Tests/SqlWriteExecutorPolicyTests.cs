using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteExecutorPolicyTests
{
    private static SqlWriteIntent Intent(Guid? epoch) => new(Guid.NewGuid(), Guid.NewGuid(), "policy_probe",
        [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))], protocolEpoch: epoch);

    [Fact]
    public void ExecuteAndReconcileRequireEpochBeforeAnyConnection()
    {
        var adapter = new PolicyAdapter();
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Execute("invalid", Intent(null), adapter));
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Reconcile("invalid", Intent(null)));
        Assert.Equal(0, adapter.Preparations);
    }

    [Fact]
    public void WrongAdapterCannotPrepareOrDispatchTheCommand()
    {
        var adapter = new PolicyAdapter { Kind = "other" };
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Execute("invalid", Intent(Guid.NewGuid()), adapter));
        Assert.Equal(0, adapter.Preparations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DomainAdapterCannotBorrowReservedGlobalOrOtherOperationScopes(bool protocol)
    {
        var adapter = new PolicyAdapter { Reserved = protocol ? SqlWriteScopeKey.ForProtocol() : SqlWriteScopeKey.ForOperation(Guid.NewGuid()) };
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Execute("invalid", Intent(Guid.NewGuid()), adapter));
        Assert.Equal(1, adapter.Preparations);
    }

    [Fact]
    public void ExistingNonPilotAdmissionStillRejectsBeforeNetwork()
    {
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.Execute(
            "Server=localhost;Database=GmcSmetaProd;Integrated Security=True", Intent(Guid.NewGuid()), new PolicyAdapter()));
    }

    [Theory]
    [InlineData(false, false, false, true, SqlWriteExecutionState.Rejected, false)]
    [InlineData(false, true, false, true, SqlWriteExecutionState.Unconfirmed, false)]
    [InlineData(true, false, false, true, SqlWriteExecutionState.Unconfirmed, false)]
    [InlineData(true, true, false, true, SqlWriteExecutionState.Unconfirmed, false)]
    [InlineData(false, false, true, false, SqlWriteExecutionState.Unconfirmed, true)]
    [InlineData(false, true, true, false, SqlWriteExecutionState.Unconfirmed, true)]
    [InlineData(true, false, true, false, SqlWriteExecutionState.Unconfirmed, true)]
    [InlineData(true, true, true, false, SqlWriteExecutionState.Unconfirmed, true)]
    [InlineData(false, false, false, false, SqlWriteExecutionState.Unconfirmed, true)]
    [InlineData(false, true, false, false, SqlWriteExecutionState.Unconfirmed, true)]
    [InlineData(true, false, false, false, SqlWriteExecutionState.Unconfirmed, true)]
    [InlineData(true, true, false, false, SqlWriteExecutionState.Unconfirmed, true)]
    public void FailureClassificationRetiresOnlyUncertainTransactions(bool reconciling, bool priorOutcomeUnknown,
        bool commitStarted, bool rollbackConfirmed, SqlWriteExecutionState expectedState, bool expectedRetirement)
    {
        var result = SqlWriteExecutor.ClassifyFailure(reconciling, priorOutcomeUnknown, commitStarted, rollbackConfirmed);
        Assert.Equal(expectedState, result.State);
        Assert.Equal(expectedRetirement, result.RetireConnection);
    }

    [Fact]
    public void FailingCleanupDiagnosticsCannotEscapeTheExecutor()
    {
        const string message = "SqlWriteExecutorPolicyTests injected cleanup diagnostic fault";
        using var listener = new FailingCleanupListener(message);
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            SqlWriteExecutor.TraceCleanupFailure(message);
#if TRACE
            Assert.True(listener.Observed);
#endif
        }
        finally { System.Diagnostics.Trace.Listeners.Remove(listener); }
    }

    private sealed class FailingCleanupListener(string expected) : System.Diagnostics.TraceListener
    {
        internal bool Observed { get; private set; }
        public override void Write(string? message)
        {
            // Do not interfere with other tests' diagnostics.
            if (message?.Contains(expected, StringComparison.Ordinal) != true) return;
            Observed = true;
            throw new IOException("Injected diagnostic listener failure.");
        }
        public override void WriteLine(string? message) => Write(message);
    }

    private sealed class PolicyAdapter : ISqlWriteAdapter
    {
        public string Kind { get; init; } = "policy_probe";
        internal SqlWriteScopeKey? Reserved { get; init; }
        internal int Preparations { get; private set; }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            Preparations++;
            return new([new(Reserved ?? new(SqlWriteEntity.Position, 1, SqlWriteScopeRole.Field, "note"), SqlWriteLockMode.Exclusive)]);
        }
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Policy fixture must not reach SQL validation.");
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Policy fixture must not reach SQL mutation.");
    }
}
