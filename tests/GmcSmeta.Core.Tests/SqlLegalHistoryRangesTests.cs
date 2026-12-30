using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLegalHistoryRangesTests
{
    [Fact]
    public void ReadinessRequiresBothExactFixedNamedCompositeIndexes()
    {
        Assert.Equal(new[]{"attachments.IX_s1_attachments_owner","agreement_files.IX_s1_agreement_files_history"},
            SqlLegalHistoryRanges.Labels);
        var proof=SqlLegalHistoryRanges.RangeProofSql;
        Assert.Contains("(1,N'dbo.attachments',N'IX_s1_attachments_owner',3)",proof);
        Assert.Contains("(2,N'dbo.agreement_files',N'IX_s1_agreement_files_history',4)",proof);
        foreach(var part in new[]{
            "(1,1,N'contract_id')","(1,2,N'is_primary')","(1,3,N'id')",
            "(2,1,N'agreement_id')","(2,2,N'role')","(2,3,N'signed')","(2,4,N'id')",
            "DATALENGTH(i.name)=DATALENGTH(w.idx)","CONVERT(varbinary(256),i.name)=CONVERT(varbinary(256),w.idx)",
            "same_name.name COLLATE Latin1_General_100_CI_AI=w.idx",
            "i.type=2 AND i.is_unique=0","i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0",
            "i.allow_row_locks=1 AND i.allow_page_locks=1",
            "k.key_ordinal>0)=w.key_count","k.key_ordinal=expected.ordinal",
            "k.is_included_column=0 AND k.is_descending_key=0",
            "k.is_included_column=1"
        }) Assert.Contains(part,proof);
        Assert.DoesNotContain("IX_gmc_catalog_attachments_contract_id",proof);
    }

    [Fact]
    public void NativeOwnerShapeRequiresActualRestoredSchema32PhysicalKeysAndTrustedFks()
    {
        var shape=SqlLegalHistoryRanges.NativeOwnerPredicate;
        foreach(var part in new[]{
            "(N'dbo.attachments',N'id',N'bigint',8,1)","(N'dbo.attachments',N'contract_id',N'bigint',8,0)",
            "(N'dbo.attachments',N'is_primary',N'bit',1,0)","(N'dbo.agreement_files',N'id',N'bigint',8,1)",
            "(N'dbo.agreement_files',N'agreement_id',N'bigint',8,0)",
            "(N'dbo.agreement_files',N'role',N'nvarchar',64,0)","(N'dbo.agreement_files',N'signed',N'bit',1,0)",
            "c.user_type_id=c.system_type_id","c.max_length=wanted.len AND c.is_nullable=0",
            "c.is_identity=wanted.identity_col AND c.is_computed=0","c.is_hidden=0 AND c.generated_always_type=0",
            "i.is_primary_key=1 AND i.is_unique=1","more.key_ordinal>1",
            "(N'dbo.attachments',N'contract_id',N'dbo.contracts')",
            "(N'dbo.agreement_files',N'agreement_id',N'dbo.agreements')",
            "fk.is_disabled=0 AND fk.is_not_trusted=0 AND fk.is_not_for_replication=0",
            "fk.update_referential_action=0 AND fk.delete_referential_action=0",
            "more.constraint_column_id>1"
        }) Assert.Contains(part,shape);
        Assert.Contains(SqlServerWorkspace.SqlEmptyKpTrashCommand.IncomingMetadataVisiblePredicate,shape);
    }

    [Fact]
    public void ExactMetadataStatusNeverTreatsMissingOrIncompatibleAsReady()
    {
        Assert.True(new SqlLegalHistoryRanges.Status(true,[],[]).Ready);
        Assert.False(new SqlLegalHistoryRanges.Status(false,[],[]).Ready);
        Assert.False(new SqlLegalHistoryRanges.Status(true,[1],[]).Ready);
        Assert.False(new SqlLegalHistoryRanges.Status(true,[],[2]).Ready);
        Assert.False(new SqlLegalHistoryRanges.Status(true,[2],[1]).Ready);
    }

    [Theory]
    [InlineData(1,"IX_s1_attachments_owner","attachments","[contract_id] ASC,[is_primary] ASC,[id] ASC")]
    [InlineData(2,"IX_s1_agreement_files_history","agreement_files","[agreement_id] ASC,[role] ASC,[signed] ASC,[id] ASC")]
    public void OnlyReviewedFixedExactNameCanBeCreatedWithoutRepairOrActivation(int slot,string name,string table,string keys)
    {
        var sql=SqlLegalHistoryRanges.CreateSql(slot);
        Assert.Contains(SqlLegalHistoryRanges.NativeOwnerPredicate,sql);
        Assert.Contains($"name COLLATE Latin1_General_100_CI_AI=N'{name}'",sql);
        var create=$"CREATE NONCLUSTERED INDEX [{name}] ON dbo.[{table}]({keys})";
        Assert.Contains(create,sql);
        Assert.True(sql.IndexOf("THROW 51006",StringComparison.Ordinal)<sql.IndexOf(create,StringComparison.Ordinal));
        Assert.Contains("WITH (ALLOW_ROW_LOCKS=ON,ALLOW_PAGE_LOCKS=ON)",sql);
        Assert.Single(sql.Split("CREATE NONCLUSTERED INDEX",StringSplitOptions.None).Skip(1));
        foreach(var forbidden in new[]{"DROP ","ALTER ","INSERT ","UPDATE ","DELETE ","GRANT ","gmc_write_adapters","gmc_write_operations"})
            Assert.DoesNotContain(forbidden,sql);
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlLegalHistoryRanges.CreateSql(0));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlLegalHistoryRanges.CreateSql(3));
    }

    [Fact]
    public void PrepUsesOnlySharedExactAdministrativeTransactionAndExistingFingerprint()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var tools=Path.Combine(app,"..","..","tools","runtime-setup","GmcSmeta.RuntimeSetup");
        var range=File.ReadAllText(Path.Combine(db,"SqlLegalHistoryRanges.cs"));
        Assert.Contains("SqlAdministrativeLeadingRanges.ReadMissing(conn,tx,Definitions.Length,RangeProofSql,token)",range);
        Assert.Contains("status.IncompatibleSlots.Length!=0",range);
        Assert.Contains("SqlAdministrativeLeadingRanges.Ensure(conn,tx,Definitions.Length,RangeProofSql,CreateSql)",range);
        Assert.Contains("if(!ReadStatus(conn,tx).Ready)",range);
        var admin=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var route=admin.Split("internal static bool PrepareLegalHistoryRanges(")[1]
            .Split("private static bool PrepareAdministrativeRanges(")[0];
        Assert.Contains("PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlLegalHistoryRanges.Ensure)",route);
        Assert.DoesNotContain("EnableKind(",route);
        var common=admin.Split("private static bool PrepareAdministrativeRanges(")[1]
            .Split("internal static bool PrepareEmptyKpFolder(")[0];
        var guard=common.IndexOf("RequireUpgrade(",StringComparison.Ordinal);
        var fingerprint=common.IndexOf("readOriginalValues();",StringComparison.Ordinal);
        var ddl=common.IndexOf("ensure(conn,tx)",StringComparison.Ordinal);
        var final=common.IndexOf("RequireExactInstallation(",StringComparison.Ordinal);
        Assert.True(guard>=0 && guard<fingerprint && fingerprint<ddl && ddl<final);
        Assert.DoesNotContain("SqlLegalHistoryRanges.Ensure",File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs")));
        Assert.DoesNotContain("PrepareLegalHistoryRanges",File.ReadAllText(Path.Combine(tools,"RuntimeOfficeProtocolApply.cs")));
        var transfer=File.ReadAllText(Path.Combine(db,"SqlServerWorkspace.ContractTransferAvailability.cs"));
        Assert.Contains("!SqlLegalHistoryRanges.ReadStatus(conn,tx,token).Ready",transfer);
        Assert.DoesNotContain("SqlLegalHistoryRanges.Ensure",transfer);
        var program=File.ReadAllText(Path.Combine(tools,"Program.cs"));
        var preflight=program.Split("if (legalHistoryRangeStatus || legalHistoryRangePrepare)")[1]
            .Split("if (supplierDirectoryRangeStatus)")[0];
        Assert.Contains("IsolationLevel.Snapshot",preflight);
        Assert.Contains("target.RequireIdentity(conn,tx)",preflight);
        Assert.Contains("HasExactInstallation",preflight);
        Assert.Contains("SqlLegalHistoryRanges.ReadStatus(conn,tx)",preflight);
        Assert.Contains("Incompatible=incompatible",preflight);
        Assert.Contains("AdapterActivated=false",preflight);
        Assert.DoesNotContain("Backup(",preflight);
        Assert.DoesNotContain("Ensure(",preflight);
        var upgrade=program.Split("if (upgrade)")[1];
        var backup=upgrade.IndexOf("Backup(conn, target",StringComparison.Ordinal);
        var prepare=upgrade.IndexOf("SqlRuntimeObjectCreateUpgrade.PrepareLegalHistoryRanges(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues)",StringComparison.Ordinal);
        var verify=upgrade.IndexOf("MigrationFingerprint.RequireSame(rangeBefore",StringComparison.Ordinal);
        var commit=upgrade.IndexOf("try { tx.Commit(); }",StringComparison.Ordinal);
        Assert.True(backup>=0&&backup<prepare&&prepare<verify&&verify<commit);
        Assert.Contains("S-01 legal history exact range preparation before COMMIT",upgrade);
        Assert.Contains("Inspect --legal-history-ranges-status; do not retry an uncertain preparation.",upgrade);
        Assert.Contains("OriginalValuesVerifiedBeforeCommit=true,AdapterActivated=false",upgrade);
    }
}
