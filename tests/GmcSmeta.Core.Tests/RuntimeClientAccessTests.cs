using System.Data;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class RuntimeClientAccessTests
{
    private const string InstanceVariable = "GMC_ACCESS_TEST_LOCALDB";
    private const string Deployment = "1234567890abcdef1234567890abcdef";

    public sealed class LocalAccessTheoryAttribute : TheoryAttribute
    {
        public LocalAccessTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable(InstanceVariable) is null)
                Skip = "Set GMC_ACCESS_TEST_LOCALDB to a disposable GmcSqlConcur_<8 hex> instance.";
        }
    }

    [LocalAccessTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task StartupRepairsOnlyTheEnrolledRoleAndPreservesDenials(int version)
    {
        var instance = Environment.GetEnvironmentVariable(InstanceVariable)!;
        Assert.Matches(new Regex(@"\AGmcSqlConcur_[0-9a-f]{8}\z"), instance);
        var database = "GmcSmetaPilot_SqlConcur_" + Guid.NewGuid().ToString("N")[..12];
        using var c = new SqlConnection($@"Server=(localdb)\{instance};Database=master;Integrated Security=true;Pooling=false;Encrypt=false");
        c.Open();
        void Exec(string text) { using var cmd = new SqlCommand(text,c); cmd.ExecuteNonQuery(); }
        int Number(string text) { using var cmd = new SqlCommand(text,c); return (int)cmd.ExecuteScalar()!; }
        Assert.Equal(1, Number("SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB'));"));
        Exec($"CREATE DATABASE [{database}];");
        try
        {
            Exec($"ALTER DATABASE [{database}] SET ALLOW_SNAPSHOT_ISOLATION ON;");
            Exec($"ALTER DATABASE [{database}] SET CHANGE_TRACKING=ON;");
            c.ChangeDatabase(database);
            var epoch = Guid.NewGuid();
            Exec($"""
                CREATE TABLE dbo.meta([key] nvarchar(64),[value] nvarchar(64));
                INSERT dbo.meta VALUES(N'schema_version',N'32'),(N'agr10_schema_manifest',N'AGR10-expand-1');
                CREATE TABLE dbo.contracts(id int PRIMARY KEY);
                {SqlWriteProtocolSchema.JournalDdl}
                ALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING;
                {SqlWriteProtocolSchema.MetadataDdl}
                INSERT dbo.gmc_write_protocol SELECT 1,2,'{epoch:D}',object_id,begin_version FROM sys.change_tracking_tables;
                """);
            foreach (var kind in SqlWriteProtocolAdmission.RuntimeInstallKinds)
            {
                using var cmd = new SqlCommand("INSERT dbo.gmc_write_adapters VALUES(@kind,2,1);", c);
                cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = kind;
                cmd.ExecuteNonQuery();
            }
            foreach (var name in new[] { "meta", "contracts", "gmc_write_operations" })
            {
                var id = Number($"SELECT OBJECT_ID(N'dbo.{name}');");
                Exec(name == "gmc_write_operations" ? SqlWriteProtocolSchema.JournalGuardDdl(id) : SqlWriteProtocolSchema.GuardDdl(name,id));
                var trigger = Number($"SELECT OBJECT_ID(N'dbo.{SqlWriteProtocolSchema.TriggerName(id)}');");
                Exec($"INSERT dbo.gmc_write_guard_manifest VALUES({id},{trigger},HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION({trigger}))));");
            }
            using (var tx = c.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                using var deploy = new SqlCommand(SqlRuntimeSecurity.DeploymentSqlFor(version), c, tx);
                deploy.Parameters.Add("@deployment", SqlDbType.NVarChar, 32).Value = Deployment;
                deploy.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
                deploy.ExecuteNonQuery();
                Assert.True(SqlRuntimeObjectCreateUpgrade.HasExactInstallation(c, tx, Deployment, epoch, version));
                RuntimeClientAccessSetup.CreateModule(c, tx, Deployment, epoch, version);
                tx.Commit();
            }
            Exec("""
                CREATE USER staff WITHOUT LOGIN;
                CREATE USER colleague WITHOUT LOGIN;
                CREATE USER outsider WITHOUT LOGIN;
                ALTER ROLE gmc_s01_client ADD MEMBER staff;
                ALTER ROLE gmc_s01_client ADD MEMBER colleague;
                """);
            void Start() => SqlRuntimeClientAccess.Ensure(c, Deployment, epoch, version, default);
            void Reject() => Assert.Throws<SqlRuntimeClientAccess.AccessException>(Start);
            Start(); // Already authorized dbo needs no repair.
            Exec("EXECUTE AS USER='outsider';");
            Reject();
            Exec("REVERT; EXECUTE AS USER='staff';");
            Assert.NotEmpty(SqlRuntimeHealthCheck.MissingPermissions(c, default));
            Assert.Throws<SqlRuntimeClientAccess.AccessException>(() =>
                SqlRuntimeClientAccess.Ensure(c, Deployment, Guid.NewGuid(), version, default));
            Assert.Throws<SqlRuntimeClientAccess.AccessException>(() =>
                SqlRuntimeClientAccess.Ensure(c, Guid.NewGuid().ToString("N"), epoch, version, default));
            Assert.Throws<SqlRuntimeClientAccess.AccessException>(() =>
                SqlRuntimeClientAccess.Ensure(c, Deployment, epoch, 3-version, default));
            Assert.NotEmpty(SqlRuntimeHealthCheck.MissingPermissions(c, default));
            Exec("REVERT; INSERT dbo.gmc_write_adapters VALUES('unexpected',2,1); EXECUTE AS USER='staff';");
            Reject();
            Assert.NotEmpty(SqlRuntimeHealthCheck.MissingPermissions(c, default));
            Exec("REVERT; DELETE dbo.gmc_write_adapters WHERE kind='unexpected'; EXECUTE AS USER='staff';");
            using (var peer = new SqlConnection(c.ConnectionString))
            {
                peer.Open();
                peer.ChangeDatabase(database);
                using var impersonate = new SqlCommand("EXECUTE AS USER='colleague';", peer);
                impersonate.ExecuteNonQuery();
                using var both = new Barrier(2);
                Task Launch(SqlConnection client) => Task.Run(() =>
                {
                    Assert.True(both.SignalAndWait(TimeSpan.FromSeconds(10)));
                    SqlRuntimeClientAccess.Ensure(client, Deployment, epoch, version, default);
                    Assert.Empty(SqlRuntimeHealthCheck.MissingPermissions(client, default));
                });
                await Task.WhenAll(Launch(c), Launch(peer));
            }
            Assert.Empty(SqlRuntimeHealthCheck.MissingPermissions(c, default));
            Assert.Equal(0, Number("SELECT HAS_PERMS_BY_NAME('dbo.gmc_write_operations','OBJECT','UPDATE');"));
            Assert.Equal(0, Number("SELECT HAS_PERMS_BY_NAME('dbo.gmc_write_protocol','OBJECT','INSERT');"));
            Assert.Equal(0, Number("SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL');"));
            Assert.Equal(0, Number("SELECT COUNT(*) FROM CHANGETABLE(CHANGES dbo.gmc_write_operations,0) c;"));
            Exec("REVERT; DENY EXECUTE ON dbo.gmc_s01_ensure_access TO staff; EXECUTE AS USER='staff';");
            Start(); // Repeated launch must not invoke the procedure.
            Exec("""
                REVERT;
                REVOKE EXECUTE ON dbo.gmc_s01_ensure_access FROM staff;
                REVOKE VIEW CHANGE TRACKING ON dbo.gmc_write_operations FROM gmc_s01_client;
                DENY UPDATE ON dbo.contracts TO staff;
                EXECUTE AS USER='staff';
                """);
            Reject();
            Assert.Equal(0, Number("SELECT HAS_PERMS_BY_NAME('dbo.gmc_write_operations','OBJECT','VIEW CHANGE TRACKING');"));
            Exec("REVERT; REVOKE UPDATE ON dbo.contracts FROM staff; EXECUTE AS USER='staff';");
            Start();
            Assert.Empty(SqlRuntimeHealthCheck.MissingPermissions(c, default));
            Exec("REVERT; DENY INSERT ON dbo.contracts TO gmc_s01_client; EXECUTE AS USER='staff';");
            Reject();
            Assert.Equal(0, Number("SELECT HAS_PERMS_BY_NAME('dbo.contracts','OBJECT','INSERT');"));
            Exec("REVERT; EXECUTE AS USER='outsider';");
            Reject();
            Assert.NotEmpty(SqlRuntimeHealthCheck.MissingPermissions(c, default));
            Exec("REVERT;");
            Assert.Equal(0, Number("SELECT COUNT(*) FROM dbo.gmc_write_operations;"));
        }
        finally
        {
            c.Close();
            c.Open();
            Exec($"DROP DATABASE [{database}];");
        }
    }
}
