namespace GmcSmeta.Core.Db;

/// <summary>One immutable dispatch description produced by the executor's common validation.</summary>
internal sealed class SqlWritePreparedCommand
{
    internal SqlWriteIntent Intent { get; }
    internal ISqlWriteAdapter Adapter { get; }
    internal SqlWriteScopePlan DomainScope { get; }
    internal SqlWriteScopePlan ExecutionScope { get; }

    internal SqlWritePreparedCommand(SqlWriteIntent intent, ISqlWriteAdapter adapter,
        SqlWriteScopePlan domainScope, SqlWriteScopePlan executionScope)
    { Intent = intent; Adapter = adapter; DomainScope = domainScope; ExecutionScope = executionScope; }
}
