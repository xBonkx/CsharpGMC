using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using MoveCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpTrashMetadataSqlTests
{
    private const string Database="GmcSmetaPilot_Test_Dot_TrashMetadata_20261226";
    private static readonly Guid DatabaseId=Guid.Parse("ee298ebf-1bef-4ee3-a11c-0f5da2b3d710");
    private const string ConnectionEnv="GMC_TRASH_METADATA_CONNECTION",GuidEnv="GMC_TRASH_METADATA_DATABASE_GUID";

    // Deliberately opt-in: the exact shared production predicate contains
    // actual dbo table names. It is not rewritten or run against tempdb or
    // an installed business schema. Only the pinned empty disposable DB is
    // accepted, and all synthetic DDL/permissions are transaction-local.
    public sealed class TrashMetadataSqlFactAttribute:FactAttribute
    {
        public TrashMetadataSqlFactAttribute()
        {
            if(Environment.GetEnvironmentVariable(ConnectionEnv) is null && Environment.GetEnvironmentVariable(GuidEnv) is null)
                Skip="Set both exact disposable TrashMetadata fixture connection and database GUID.";
        }
    }

    [TrashMetadataSqlFact]
    public void VisibleAndHiddenUnreviewedNativeCascadeRequireCompleteCatalogOnlyOnOptionalTrashRoute()
    {
        Assert.True(OperatingSystem.IsWindows());
        string? cs=Environment.GetEnvironmentVariable(ConnectionEnv);
        Assert.False(string.IsNullOrWhiteSpace(cs));
        Assert.True(Guid.TryParse(Environment.GetEnvironmentVariable(GuidEnv),out var guid)&&guid==DatabaseId);
        var target=new SqlRuntimeInstallTarget(cs!,Environment.MachineName,Database,DatabaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);
        const string clean="""
            SELECT CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM sys.tables WHERE is_ms_shipped=0)
              AND SCHEMA_ID(N's01_trash_hidden') IS NULL
              AND DATABASE_PRINCIPAL_ID(N's01_trash_metadata_user') IS NULL
              AND DATABASE_PRINCIPAL_ID(N's01_trash_metadata_role') IS NULL THEN 1 ELSE 0 END);
            """;
        using(var initial=new SqlCommand(clean,conn))Assert.True(initial.ExecuteScalar() is true,
            "The exact disposable fixture must be empty; never borrow a business table or principal.");
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            using var cmd=new SqlCommand {Connection=conn,Transaction=tx,CommandTimeout=15};
            void Exec(string sql){cmd.CommandText=sql;cmd.ExecuteNonQuery();}
            object Scalar(string sql){cmd.CommandText=sql;return cmd.ExecuteScalar()!;}
            bool Probe(string predicate)=>Scalar("SELECT CONVERT(bit,CASE WHEN "+predicate+" THEN 1 ELSE 0 END);") is true;
            long VisibleHiddenCascade()=>Convert.ToInt64(Scalar("SELECT COUNT_BIG(*) FROM sys.foreign_keys WHERE name=N'FK_s01_hidden_cascade' AND delete_referential_action=1;"));
            int DbViewDefinition()=>Convert.ToInt32(Scalar("SELECT ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION'),0);"));
            void AsLimited(Action check)
            {
                Exec("EXECUTE AS USER=N's01_trash_metadata_user';");
                try{check();}
                finally{Exec("REVERT;");}
            }
            try
            {
                // No data mutation, no runtime/optional adapter installation.
                // Minimal native reviewed single-column cascade and a truly
                // unreviewed table in a different schema outside dbo guards.
                Exec("""
                    CREATE TABLE dbo.meta([key] nvarchar(32) NOT NULL PRIMARY KEY);
                    CREATE TABLE dbo.contracts(id bigint NOT NULL PRIMARY KEY);
                    CREATE TABLE dbo.systems(id bigint NOT NULL PRIMARY KEY,contract_id bigint NOT NULL,
                        CONSTRAINT FK_s01_reviewed_cascade FOREIGN KEY(contract_id) REFERENCES dbo.contracts(id) ON DELETE CASCADE);
                    """);
                Assert.True(Probe(MoveCommand.SafeIncomingSchemaPredicate));
                Exec("CREATE SCHEMA s01_trash_hidden AUTHORIZATION dbo;");
                Exec("""
                    CREATE TABLE s01_trash_hidden.unreviewed(id bigint NOT NULL PRIMARY KEY,contract_id bigint NOT NULL,
                        CONSTRAINT FK_s01_hidden_cascade FOREIGN KEY(contract_id) REFERENCES dbo.contracts(id) ON DELETE CASCADE);
                    CREATE USER s01_trash_metadata_user WITHOUT LOGIN;
                    CREATE ROLE s01_trash_metadata_role AUTHORIZATION dbo;
                    ALTER ROLE s01_trash_metadata_role ADD MEMBER s01_trash_metadata_user;
                    GRANT SELECT ON OBJECT::dbo.meta TO s01_trash_metadata_role;
                    GRANT SELECT ON OBJECT::dbo.contracts TO s01_trash_metadata_role;
                    """);
                Assert.Equal(1L,VisibleHiddenCascade());
                Assert.False(Probe(MoveCommand.SafeIncomingSchemaPredicate));
                AsLimited(()=>
                {
                    Assert.True(Probe(SqlWriteProtocolAdmission.MetadataVisiblePredicate));
                    Assert.Equal(0,DbViewDefinition());Assert.Equal(0L,VisibleHiddenCascade());
                    Assert.False(Probe(MoveCommand.IncomingMetadataVisiblePredicate));
                    Assert.False(Probe(MoveCommand.SafeIncomingSchemaPredicate));
                });
                // Database-level grant does not rule out a more specific role
                // DENY. The forbidden object's metadata must not be joined to
                // sys.objects to discover the permission row.
                Exec("""
                    GRANT VIEW DEFINITION TO s01_trash_metadata_role;
                    DENY VIEW DEFINITION ON SCHEMA::s01_trash_hidden TO s01_trash_metadata_role;
                    """);
                AsLimited(()=>
                {
                    Assert.Equal(1,DbViewDefinition());Assert.Equal(0L,VisibleHiddenCascade());
                    Assert.True(Probe(SqlWriteProtocolAdmission.MetadataVisiblePredicate));
                    Assert.False(Probe(MoveCommand.IncomingMetadataVisiblePredicate));
                    Assert.False(Probe(MoveCommand.SafeIncomingSchemaPredicate));
                });
                Exec("REVOKE VIEW DEFINITION ON SCHEMA::s01_trash_hidden FROM s01_trash_metadata_role;");
                AsLimited(()=>
                {
                    Assert.Equal(1,DbViewDefinition());Assert.Equal(1L,VisibleHiddenCascade());
                    Assert.True(Probe(MoveCommand.IncomingMetadataVisiblePredicate));
                    Assert.False(Probe(MoveCommand.SafeIncomingSchemaPredicate));
                });
                Exec("DROP TABLE s01_trash_hidden.unreviewed;");
                AsLimited(()=>Assert.True(Probe(MoveCommand.SafeIncomingSchemaPredicate)));
                // A denied CONTROL is also unsafe even if the remaining
                // cascade is in the reviewed set and the global runtime
                // metadata check still passes. Revoke restores the proof.
                Exec("DENY CONTROL ON OBJECT::dbo.systems TO s01_trash_metadata_role;");
                AsLimited(()=>
                {
                    Assert.Equal(1,DbViewDefinition());
                    Assert.True(Probe(SqlWriteProtocolAdmission.MetadataVisiblePredicate));
                    Assert.False(Probe(MoveCommand.IncomingMetadataVisiblePredicate));
                    Assert.False(Probe(MoveCommand.SafeIncomingSchemaPredicate));
                });
                Exec("REVOKE CONTROL ON OBJECT::dbo.systems FROM s01_trash_metadata_role;");
                AsLimited(()=>Assert.True(Probe(MoveCommand.SafeIncomingSchemaPredicate)));
                Assert.True(Probe(MoveCommand.SafeIncomingSchemaPredicate));
            }
            finally{if(tx.Connection is not null)tx.Rollback();}
        }
        target.RequireIdentity(conn);
        using var final=new SqlCommand(clean,conn);
        Assert.True(final.ExecuteScalar() is true,"Rollback-only metadata fixture left a table, schema or principal.");
    }
}
