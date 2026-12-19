namespace GmcSmeta.Core.Db;

/// <summary>Runtime contract templates. No DDL, grants, or migration is executed by startup.</summary>
internal static class SqlRuntimeSecurity
{
    // The owner uses trusted SQL users with full access. Identity pins the
    // installation, not a role, SID, or a separately approved application user.
    internal const string IdentityPredicate = """
        EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r
          WHERE r.id=1 AND r.contract_version=1 AND r.deployment_id=@nonce
            AND DATALENGTH(r.deployment_id)=64
            AND CONVERT(varbinary(64),r.deployment_id)=CONVERT(varbinary(64),@nonce)
            AND DATALENGTH(r.database_name)=DATALENGTH(DB_NAME())
            AND CONVERT(varbinary(256),r.database_name)=CONVERT(varbinary(256),DB_NAME())
            AND DATALENGTH(r.server_name)=DATALENGTH(@@SERVERNAME)
            AND CONVERT(varbinary(512),r.server_name)=CONVERT(varbinary(512),@@SERVERNAME))
        """;

    internal const string ActiveDeploymentPredicate = """
        EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id
          WHERE r.id=1 AND r.epoch=p.epoch AND p.protocol_version=2)
        """;

    // Called only by the separately authorized installer in its transaction.
    // SQL accounts and their permissions are managed outside the application.
    internal const string DeploymentSql = """
        SET XACT_ABORT ON;
        IF @@TRANCOUNT=0 THROW 51006,'Explicit deployment transaction required',1;
        DECLARE @barrier int;
        EXEC @barrier=sys.sp_getapplock @Resource=N'GMC.SqlWrite.v2/01Protocol',@LockMode=N'Exclusive',
          @LockOwner=N'Transaction',@LockTimeout=0;
        IF @barrier<0 THROW 51006,'Quiesce clients before deployment',1;
        IF DATALENGTH(@deployment)<>64 OR @deployment COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9a-f]%'
          OR @deployment=N'00000000000000000000000000000000'
          OR @epoch=CONVERT(uniqueidentifier,N'00000000-0000-0000-0000-000000000000')
          OR @deployment IS NULL OR @epoch IS NULL
          THROW 51006,'Exact deployment and epoch required',1;
        IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch)
          THROW 51006,'Installed protocol epoch required',1;
        CREATE TABLE dbo.gmc_write_runtime(
          id int NOT NULL PRIMARY KEY CHECK(id=1),contract_version int NOT NULL CHECK(contract_version=1),
          deployment_id nvarchar(32) NOT NULL,epoch uniqueidentifier NOT NULL,
          database_name nvarchar(128) NOT NULL,server_name nvarchar(128) NOT NULL);
        INSERT dbo.gmc_write_runtime VALUES(1,1,@deployment,@epoch,DB_NAME(),@@SERVERNAME);
        """;
}
