using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class PilotConnectionOwnershipAcceptance
{
    internal static void Run(PilotRunner p)
    {
        using var control = p.Conn();
        var originalVersion = PilotRunner.Text(control, "SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'");
        var originalRevision = SqlServerDatabase.Revision(control);
        // A dedicated one-slot test pool makes any leaked validated connection
        // observable on the very next open. Production pooling is unchanged.
        var good = new SqlConnectionStringBuilder(p.PilotConnection) { MaxPoolSize = 1 }.ConnectionString;
        var missing = new SqlConnectionStringBuilder(good)
        {
            InitialCatalog = p.DatabaseName + "_Missing", PoolBlockingPeriod = PoolBlockingPeriod.NeverBlock,
        }.ConnectionString;
        for (var i = 0; i < 3; i++)
        foreach (var asyncOpen in new[] { false, true })
        {
            var failed = false;
            try
            {
                using var unexpected = Open(missing, asyncOpen);
            }
            catch (SqlException ex) when (ex.Number is 4060 or 18456) { failed = true; }
            PilotRunner.Check(failed, "Expected real isolated missing-catalog login failure");
            Accept(p, good, asyncOpen);
        }
        try
        {
            PilotRunner.Execute(control, "UPDATE dbo.meta SET [value]=N'999' WHERE [key]=N'schema_version'");
            for (var i = 0; i < 3; i++)
            foreach (var asyncOpen in new[] { false, true })
            {
                var rejected = false;
                try { using var unexpected = Open(good, asyncOpen); }
                catch (InvalidOperationException ex) when (ex.Message.StartsWith("Схема SQL Server должна", StringComparison.Ordinal))
                { rejected = true; }
                PilotRunner.Check(rejected, "Schema guard must refuse without exhausting one-slot pool");
            }
        }
        finally
        {
            PilotRunner.Execute(control, "UPDATE dbo.meta SET [value]=@v WHERE [key]=N'schema_version'", ("@v", originalVersion));
        }
        Accept(p, good, false);
        Accept(p, good, true);
        PilotRunner.Check(SqlServerDatabase.Revision(control) == originalRevision, "Read failures changed business revision");
    }

    private static SqlConnection Open(string cs, bool asyncOpen) => asyncOpen
        ? SqlServerDatabase.OpenAsync(cs, CancellationToken.None).GetAwaiter().GetResult()
        : SqlServerDatabase.Open(cs);

    private static void Accept(PilotRunner p, string cs, bool asyncOpen)
    {
        using var connection = Open(cs, asyncOpen);
        PilotRunner.Check(connection.State == ConnectionState.Open, "Successful Open must return live connection");
        p.RequireOwned(connection);
        PilotRunner.Check(PilotRunner.Long(connection, "SELECT CONVERT(bigint,SESSIONPROPERTY('QUOTED_IDENTIFIER'))") == 1,
            "Session protections preserved");
    }
}
