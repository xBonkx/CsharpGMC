using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSystemAuxiliaryMetadataTests
{
    private const string Database="GmcSmetaPilot_Test_Dot_TrashMetadata_20261226";
    private static readonly Guid DatabaseId=Guid.Parse("ee298ebf-1bef-4ee3-a11c-0f5da2b3d710");
    private const string ConnectionEnv="GMC_SYSTEM_AUX_METADATA_CONNECTION",GuidEnv="GMC_SYSTEM_AUX_METADATA_DATABASE_GUID";
    private static readonly string[] AuxiliaryTables=["gmc_letter_files","gmc_letter_history","gmc_letter_releases","gmc_letter_sending","gmc_letters",
        "gmc_metal_lots","gmc_metal_materials","gmc_metal_movements","gmc_metal_opening","gmc_metal_register","gmc_metal_register_history"];

    [Fact]
    public void AuxiliaryExceptionIsExactSystemAndFullLetterOnlyAndKeepsExistingNativeFences()
    {
        var system=SqlKpCopyUndoSql.SchemaSql(systemOnly:true);var full=SqlKpCopyUndoSql.SchemaSql();
        foreach(var table in AuxiliaryTables)
        {
            Assert.Contains($"(N'{table}',0x",system,StringComparison.Ordinal);
            Assert.Contains($"(N'{table}',0x",full,StringComparison.Ordinal);
        }
        // Full copy Undo shares the structural hash, but the additional
        // conjunct admits only these five reviewed native letter tables.
        const string letters="N'gmc_letters',N'gmc_letter_files',N'gmc_letter_history',N'gmc_letter_releases',N'gmc_letter_sending'";
        var restriction="t.name IN("+letters+") AND EXISTS(SELECT 1 FROM (VALUES";
        Assert.Contains(restriction,full,StringComparison.Ordinal);
        Assert.DoesNotContain(restriction,system,StringComparison.Ordinal);
        Assert.Contains("auxiliary.tbl=t.name COLLATE Latin1_General_100_BIN2",full);
        Assert.Contains("auxiliary.shape=HASHBYTES('SHA2_256'",full);
        Assert.Contains("OBJECT_ID(N'dbo.contracts'),OBJECT_ID(N'dbo.systems'),OBJECT_ID(N'dbo.positions')",full);
        Assert.Contains(SqlServerWorkspace.SqlEmptyKpTrashCommand.IncomingMetadataVisiblePredicate,full);
        Assert.DoesNotContain("GRANT ",full,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE INDEX",full,StringComparison.OrdinalIgnoreCase);
        // Presence of any of the five requires the complete native owner/key
        // proof, plus strict current/history soft-link checks on both sides
        // of the physical removal and journal receipt, not just metadata.
        var undo=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlKpCopyCommand.OwnUndo.cs");
        Assert.Contains("return !letters || SqlLetterOwnerRanges.ReadStatus(conn,tx,token).Ready;",undo);
        Assert.Contains("new(new(SqlWriteEntity.Contract,target,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)",undo);
        var before=undo.IndexOf("RequireNoIncoming(conn,tx,undo.Map,removed:false,letters)",StringComparison.Ordinal);
        var remove=undo.IndexOf("RemoveOnlyMappedRows(conn,tx,basis.ObjectId,undo.Map)",StringComparison.Ordinal);
        var receipt=undo.IndexOf("SqlWriteReceiptStore.RecordKpCopy(conn,tx,this,receipt)",StringComparison.Ordinal);
        var after=undo.IndexOf("RequireNoIncoming(conn,tx,undo.Map,removed:true,letters)",StringComparison.Ordinal);
        Assert.True(before>=0 && remove>before && receipt>remove && after>receipt);
        Assert.Contains("if(SqlKpCopyUndoSql.RequireSchema(conn,tx)!=letters)",undo[receipt..after]);
        Assert.Contains("if(letters) SqlServerTrash.RequireNoIncomingCopyLetterOwners(conn,tx,map.TargetId);",undo);
        var dependency=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/TrashExternalDependencies.cs");
        Assert.Contains("ExternalDependencyTables.Where(t=>t.Name is \"gmc_letters\" or \"gmc_letter_history\")",dependency);
        Assert.Contains("referenced = MatchExternalTrashPayload(scope,reader.GetString(table.PayloadIndex),typedDependency);",dependency);
        Assert.Contains("try { return scope.MatchesPayload(payload); }",dependency);
        Assert.Contains("if (referenced)",dependency);
        Assert.Contains("auxiliary.tbl=t.name COLLATE Latin1_General_100_BIN2",system);
        Assert.Contains("auxiliary.shape=HASHBYTES('SHA2_256'",system);
        Assert.Contains("sys.computed_columns",system);
        Assert.Contains("sys.check_constraints",system);
        Assert.Contains("sys.default_constraints",system);
        Assert.Contains("i.is_primary_key=1",system);
        Assert.Contains("f.parent_object_id=t.object_id",system);
        Assert.Contains("sys.security_policies",system);
        Assert.Contains("OBJECT_ID(N'dbo.systems'),OBJECT_ID(N'dbo.positions')",system);
        Assert.Contains("(N'systems',N'parent_id')",system);
        Assert.Contains("(N'systems',N'stage_sys_src')",system);
        Assert.Contains(SqlServerWorkspace.SqlEmptyKpTrashCommand.IncomingMetadataVisiblePredicate,system);
        Assert.DoesNotContain("gmc_metal_legacy_import",system);
        Assert.DoesNotContain("gmc_metal_legacy_events",system);
        Assert.DoesNotContain("GRANT ",system,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE INDEX",system,StringComparison.OrdinalIgnoreCase);
    }

    public sealed class AuxiliaryMetadataSqlFactAttribute:FactAttribute
    {
        public AuxiliaryMetadataSqlFactAttribute()
        {
            if(Environment.GetEnvironmentVariable(ConnectionEnv) is null && Environment.GetEnvironmentVariable(GuidEnv) is null)
                Skip="Run separately with exact empty TrashMetadata database and auxiliary metadata environment flags.";
        }
    }

    [AuxiliaryMetadataSqlFact]
    public void OfficialAuxiliarySchemaPassesOnlyForSystemRowsAndMutatedMetadataFailsClosed()
    {
        // Same empty dedicated metadata copy, never the installed mixed Excel
        // database. Separate opt-in flags prevent concurrent trash schema tests.
        Assert.True(OperatingSystem.IsWindows());string? cs=Environment.GetEnvironmentVariable(ConnectionEnv);
        Assert.False(string.IsNullOrWhiteSpace(cs));Assert.True(Guid.TryParse(Environment.GetEnvironmentVariable(GuidEnv),out var guid)&&guid==DatabaseId);
        var target=new SqlRuntimeInstallTarget(cs!,Environment.MachineName,Database,DatabaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);
        const string clean="""
            SELECT CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM sys.tables WHERE is_ms_shipped=0)
               AND DATABASE_PRINCIPAL_ID(N's01_aux_metadata_user') IS NULL
               AND DATABASE_PRINCIPAL_ID(N's01_aux_metadata_role') IS NULL
               AND OBJECT_ID(N'dbo.s01_aux_policy_filter') IS NULL
               AND NOT EXISTS(SELECT 1 FROM sys.security_policies WHERE name=N's01_aux_policy') THEN 1 ELSE 0 END);
            """;
        using(var initial=new SqlCommand(clean,conn))Assert.True(initial.ExecuteScalar() is true,"Exact disposable database must be empty.");
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            using var cmd=new SqlCommand {Connection=conn,Transaction=tx,CommandTimeout=30};
            void Exec(string sql){cmd.CommandText=sql;cmd.ExecuteNonQuery();}
            object Scalar(string sql){cmd.CommandText=sql;return cmd.ExecuteScalar()!;}
            bool Probe(bool systemOnly=true,bool indexes=true)=>Scalar(SqlKpCopyUndoSql.SchemaSql(systemOnly,requireSeekIndexes:indexes)) is true;
            static string ExistingSchema(Type type)=>Assert.IsType<string>(type.GetField("Schema",BindingFlags.NonPublic|BindingFlags.Static)?.GetRawConstantValue());
            try
            {
                // Minimal old owner shape with the actual required leading
                // bigint seek indexes and reviewed native relationships.
                Exec("""
                    CREATE TABLE dbo.meta([key] nvarchar(32) NOT NULL PRIMARY KEY);
                    CREATE TABLE dbo.objects(id bigint NOT NULL PRIMARY KEY);
                    CREATE TABLE dbo.contracts(id bigint NOT NULL PRIMARY KEY);
                    CREATE TABLE dbo.systems(id bigint NOT NULL PRIMARY KEY,parent_id bigint NULL,stage_sys_src bigint NULL,contract_id bigint NULL REFERENCES dbo.contracts(id));
                    CREATE INDEX ix_aux_system_parent ON dbo.systems(parent_id);
                    CREATE INDEX ix_aux_system_stage ON dbo.systems(stage_sys_src);
                    CREATE INDEX ix_aux_system_contract ON dbo.systems(contract_id);
                    CREATE TABLE dbo.positions(id bigint NOT NULL PRIMARY KEY,parent_id bigint NULL,stage_src bigint NULL,system_id bigint NULL REFERENCES dbo.systems(id));
                    CREATE INDEX ix_aux_position_parent ON dbo.positions(parent_id);
                    CREATE INDEX ix_aux_position_stage ON dbo.positions(stage_src);
                    CREATE INDEX ix_aux_position_system ON dbo.positions(system_id);
                    CREATE TABLE dbo.act_lines(id bigint NOT NULL PRIMARY KEY,position_id bigint NULL REFERENCES dbo.positions(id));
                    CREATE INDEX ix_aux_act_position ON dbo.act_lines(position_id);
                    CREATE TABLE dbo.shipment_lines(id bigint NOT NULL PRIMARY KEY,position_id bigint NULL REFERENCES dbo.positions(id));
                    CREATE INDEX ix_aux_shipment_position ON dbo.shipment_lines(position_id);
                    CREATE TABLE dbo.procurement(id bigint NOT NULL PRIMARY KEY,position_id bigint NULL REFERENCES dbo.positions(id));
                    CREATE INDEX ix_aux_procurement_position ON dbo.procurement(position_id);
                    CREATE TABLE dbo.movements(id bigint NOT NULL PRIMARY KEY,position_id bigint NULL REFERENCES dbo.positions(id));
                    CREATE INDEX ix_aux_movement_position ON dbo.movements(position_id);
                    """);
                Assert.True(Probe());Assert.True(Probe(systemOnly:false,indexes:false));
                // No copied DDL: the same private literal used by the normal
                // letter and metal schema owners produces all eleven tables.
                Exec(ExistingSchema(typeof(SqlServerLetters)));Exec(ExistingSchema(typeof(SqlServerMetalWarehouse)));
                Assert.True(Probe());Assert.False(Probe(systemOnly:false,indexes:false));
                Assert.Equal(11L,Convert.ToInt64(Scalar("SELECT COUNT_BIG(*) FROM sys.tables WHERE name LIKE N'gmc_letter%' OR name LIKE N'gmc_metal%';")));
                Exec("ALTER TABLE dbo.gmc_letter_history ADD position_id bigint NULL;");Assert.False(Probe());
                Exec("ALTER TABLE dbo.gmc_letter_history DROP COLUMN position_id;");Assert.True(Probe());
                Exec("ALTER TABLE dbo.gmc_letter_files ALTER COLUMN title nvarchar(256) NOT NULL;");Assert.False(Probe());
                Exec("ALTER TABLE dbo.gmc_letter_files ALTER COLUMN title nvarchar(255) NOT NULL;");Assert.True(Probe());
                // The old object-domain ID cannot be repurposed as an estimate
                // position FK; even an empty column/table is not safe proof.
                Exec("ALTER TABLE dbo.gmc_metal_movements ADD CONSTRAINT s01_aux_bad_edge FOREIGN KEY(object_id) REFERENCES dbo.positions(id);");Assert.False(Probe());
                Exec("ALTER TABLE dbo.gmc_metal_movements DROP CONSTRAINT s01_aux_bad_edge;");Assert.True(Probe());
                Exec("ALTER TABLE dbo.gmc_metal_register_history ADD CONSTRAINT s01_aux_bad_check CHECK(register_revision>0);");Assert.False(Probe());
                Exec("ALTER TABLE dbo.gmc_metal_register_history DROP CONSTRAINT s01_aux_bad_check;");Assert.True(Probe());
                Exec("CREATE TABLE dbo.gmc_metal_legacy_events(id bigint NOT NULL PRIMARY KEY);");Assert.False(Probe());
                Exec("DROP TABLE dbo.gmc_metal_legacy_events;");Assert.True(Probe());
                Exec("CREATE FUNCTION dbo.s01_aux_policy_filter(@id bigint) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS allowed WHERE @id IS NOT NULL;");
                Exec("CREATE SECURITY POLICY dbo.s01_aux_policy ADD FILTER PREDICATE dbo.s01_aux_policy_filter(id) ON dbo.positions WITH (STATE=ON);");Assert.False(Probe());
                Exec("DROP SECURITY POLICY dbo.s01_aux_policy; DROP FUNCTION dbo.s01_aux_policy_filter;");Assert.True(Probe());
                // Missing metadata cannot hide a new edge/table. A visible
                // database-level grant plus a narrower DENY is not sufficient.
                Exec("CREATE USER s01_aux_metadata_user WITHOUT LOGIN; CREATE ROLE s01_aux_metadata_role AUTHORIZATION dbo; ALTER ROLE s01_aux_metadata_role ADD MEMBER s01_aux_metadata_user; GRANT VIEW DEFINITION TO s01_aux_metadata_role;");
                Exec("EXECUTE AS USER=N's01_aux_metadata_user';");try{Assert.True(Probe());}finally{Exec("REVERT;");}
                Exec("DENY VIEW DEFINITION ON OBJECT::dbo.gmc_letter_files TO s01_aux_metadata_role;");
                Exec("EXECUTE AS USER=N's01_aux_metadata_user';");try{Assert.False(Probe());}finally{Exec("REVERT;");}
                Exec("REVOKE VIEW DEFINITION ON OBJECT::dbo.gmc_letter_files FROM s01_aux_metadata_role;");Assert.True(Probe());
                // Last, change a persisted computed expression. The ordinary
                // table name, column names and types alone cannot admit it.
                Exec("DROP INDEX UX_gmc_letters_year_number ON dbo.gmc_letters; ALTER TABLE dbo.gmc_letters DROP COLUMN letter_year; ALTER TABLE dbo.gmc_letters ADD letter_year AS DATEPART(month,letter_date) PERSISTED;");Assert.False(Probe());
            }
            finally{if(tx.Connection is not null)tx.Rollback();}
        }
        target.RequireIdentity(conn);using var final=new SqlCommand(clean,conn);Assert.True(final.ExecuteScalar() is true,"Rollback-only metadata fixture left schema artifacts.");
    }
}