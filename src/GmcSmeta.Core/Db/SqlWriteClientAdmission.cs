using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Separate S-1 admission from legacy storage-schema compatibility.
/// No DDL, auto-upgrade, adapter enabling or fallback.</summary>
public static class SqlWriteClientAdmission
{
    // Reject even incomplete protocol installation. Ordinary UI uses global
    // revision readers and legacy writers, so it must not open this workspace.
    internal const string ProtocolFootprintSql = """
        SELECT CASE WHEN EXISTS(
            SELECT 1 FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
            WHERE s.name=N'dbo' AND (o.name IN (N'gmc_write_protocol',N'gmc_write_adapters',
                N'gmc_write_guard_manifest',N'gmc_write_operations')
                OR o.name LIKE N'gmc[_]v2[_]guard[_]%'))
            THEN 1 ELSE 0 END;
        """;

    public static void RequireLegacyWorkspace(SqlConnection connection, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        token.ThrowIfCancellationRequested();
        using var command = new SqlCommand(ProtocolFootprintSql, connection) { CommandTimeout = 5 };
        using var cancellation = SqlReadCancellation.Register(command, token);
        var footprint = command.ExecuteScalar();
        token.ThrowIfCancellationRequested();
        RequireLegacyFootprint(footprint);
    }

    internal static void RequireLegacyFootprint(object? value)
    {
        if (value is not int flag || flag != 0)
            throw new InvalidOperationException("База содержит новый протокол S-1 или неполную установку. " +
                "Обычный редактор пока не поддерживает этот режим. Автоматический откат запрещён.");
    }

    // Existing legacy admission has explicitly approved Cutover exceptions.
    // These must NEVER be inherited by experimental S-1 writers/readers.
    internal static void RequireScopedPilot(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (builder.InitialCatalog.StartsWith("GmcSmetaPilot_Cutover", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(builder.AttachDBFilename))
            throw new InvalidOperationException("S-1 is not admitted on Cutover or attached databases.");
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
    }
}
