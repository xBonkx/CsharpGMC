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
