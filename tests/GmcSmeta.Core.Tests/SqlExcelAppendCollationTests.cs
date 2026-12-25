using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlExcelAppendCollationTests
{
    [Fact]
    public void AppendAuditCapturesRealNativeIdWithoutGeneratingAnIdentityInItsWitness()
    {
        var staging=SqlServerExcelAppend.AppendAuditStagingSql;
        Assert.Contains("CREATE TABLE #excel_append_audit(",staging);
        Assert.Contains("id bigint NOT NULL, ts datetime2(7) NOT NULL",staging);
        Assert.Contains("entity_id bigint NULL",staging);
        Assert.Contains("contract_id bigint NULL, object_id bigint NULL",staging);
        Assert.DoesNotContain("IDENTITY",staging,StringComparison.OrdinalIgnoreCase);
        var batch=Assert.Single(Assert.Single(SqlServerExcelAppend.BuildAuditBatches(["S01 QA"],30072,1,"QA",default,captureAudit:true)));
        Assert.Contains("INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)",batch.CommandText);
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.ts,INSERTED.[user],INSERTED.entity,INSERTED.entity_id,INSERTED.action,INSERTED.details,INSERTED.contract_id,INSERTED.object_id INTO #excel_append_audit(id,ts,[user],entity,entity_id,action,details,contract_id,object_id)",batch.CommandText);
        Assert.DoesNotContain("IDENTITY_INSERT",batch.CommandText,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OrdinaryAndPairedAppendUseNativeDatabaseCollationWithoutChangingEquality()
    {
        var ordinary=SqlServerExcelExistingUpdate.InsertAdditionStagingSql;
        Assert.Contains("[key] NVARCHAR(600) COLLATE DATABASE_DEFAULT NOT NULL",ordinary);
        Assert.Contains("name NVARCHAR(2000) COLLATE DATABASE_DEFAULT NOT NULL",ordinary);
        Assert.Contains("unit NVARCHAR(32) COLLATE DATABASE_DEFAULT NOT NULL",ordinary);
        var dir=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var paired=File.ReadAllText(Path.Combine(dir,"SqlServerExcelPositionBatch.cs"));
        Assert.Contains("catalog_key NVARCHAR(600) COLLATE DATABASE_DEFAULT NOT NULL",paired);
        Assert.Contains("name NVARCHAR(MAX) COLLATE DATABASE_DEFAULT NOT NULL",paired);
        Assert.Contains("unit NVARCHAR(32) COLLATE DATABASE_DEFAULT NOT NULL",paired);
        var compare=File.ReadAllText(Path.Combine(dir,"SqlServerExcelExistingUpdate.cs"));
        Assert.Contains("p.name=n.name AND p.unit=n.unit",compare);
        Assert.Contains("JOIN dbo.catalog_items c ON c.[key]=n.[key]",compare);
        Assert.Contains("JOIN dbo.catalog_items c ON c.[key]=r.catalog_key",paired);
    }
}