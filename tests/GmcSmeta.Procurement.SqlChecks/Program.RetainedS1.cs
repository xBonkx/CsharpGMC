using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

internal static partial class Program
{
    // Same procurement regressions, separate owned provisioning lifecycle.
    // Never enters the CI runner's finally/DROP path and never accepts its external endpoint variable.
    private static int RunRetainedS1()
    {
        var nonce = Guid.NewGuid().ToString("N");
        var database = PasswordSafeDatabasePrefix + nonce[..10];
        var output = Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_OUT");
        if (string.IsNullOrWhiteSpace(output)) { Console.Error.WriteLine("Owned S-1 evidence directory required."); return 1; }
        var created = false;
        var status = "FAIL";
        var failureType = "";
        try
        {
            var admin = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_ADMIN") ?? "");
            if (!Regex.IsMatch(admin.DataSource, @"\A\(localdb\)\\GmcSqlConcur_[0-9a-f]{8}\z", RegexOptions.IgnoreCase) ||
                !admin.IntegratedSecurity || !admin.InitialCatalog.Equals("master", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fresh owned S-1 LocalDB master required.");
            admin.ConnectTimeout = 5;
            using (var master = new SqlConnection(admin.ConnectionString))
            {
                master.Open();
                using var identity = new SqlCommand("SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')), " +
                    "(SELECT COUNT(*) FROM sys.databases WHERE database_id>4)", master);
                using (var reader = identity.ExecuteReader())
                    if (!reader.Read() || reader.GetInt32(0) != 1 || reader.GetInt32(1) != 0)
                        throw new InvalidOperationException("Fresh LocalDB without user databases required.");
                using var create = new SqlCommand("CREATE DATABASE [" + database + "]", master);
                create.ExecuteNonQuery(); created = true;
            }
            var connection = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database }.ConnectionString;
            using (var owned = new SqlConnection(connection))
            {
                owned.Open();
                using var provenance = new SqlCommand("CREATE TABLE dbo.__s1_provenance(token uniqueidentifier NOT NULL,database_name sysname NOT NULL); " +
                    "INSERT dbo.__s1_provenance VALUES(@token,DB_NAME()); SELECT DB_NAME()", owned);
                provenance.Parameters.AddWithValue("@token", Guid.ParseExact(nonce, "N"));
                if (!Equals(provenance.ExecuteScalar(), database)) throw new InvalidOperationException("Owned database identity changed.");
            }
            Run(connection, nonce);
            status = "PASS";
            return 0;
        }
        catch (Exception ex)
        {
            failureType = ex.GetType().Name;
            Console.Error.WriteLine("S-1 procurement failed after " + checks + " checks; fixture retained: " + failureType);
            // These are synthetic inputs on an integrated-security LocalDB endpoint.
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "procurement.json"), JsonSerializer.Serialize(new {
                Status = status, ChecksCompleted = checks, FailureType = failureType, Database = database, Nonce = nonce,
                DatabaseCreated = created, DatabaseRetained = created, DatabaseDeleted = false, HostsTouched = false,
                SourceSha = Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_SHA"),
                Scope = "S-1 procurement/shipment public-API checks, synthetic partial schema; no UI/network acceptance"
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("Retained procurement evidence: " + output);
        }
    }
}
