namespace GmcSmeta.Core.Db;

/// <summary>Runtime contract templates. No DDL, grants, or migration is executed by startup.</summary>
internal static class SqlRuntimeSecurity
{
    internal const string Role = "gmc_s01_writer";
    internal const string IdentityPredicate = """
        EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r
          WHERE r.id=1 AND r.contract_version=1 AND r.deployment_id=@nonce
            AND DATALENGTH(r.deployment_id)=64
            AND CONVERT(varbinary(64),r.deployment_id)=CONVERT(varbinary(64),@nonce)
            AND DATALENGTH(r.database_name)=DATALENGTH(DB_NAME())
            AND CONVERT(varbinary(256),r.database_name)=CONVERT(varbinary(256),DB_NAME())
            AND DATALENGTH(r.server_name)=DATALENGTH(@@SERVERNAME)
            AND CONVERT(varbinary(512),r.server_name)=CONVERT(varbinary(512),@@SERVERNAME))
        AND IS_ROLEMEMBER(N'gmc_s01_writer')=1
        AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime_principals rp
          JOIN sys.database_principals dp ON dp.principal_id=USER_ID() AND dp.sid=rp.user_sid
          WHERE rp.login_sid=SUSER_SID() AND dp.type IN(N'S',N'U'))
        """;

    internal const string ActiveDeploymentPredicate = """
        EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id
          WHERE r.id=1 AND r.epoch=p.epoch AND p.protocol_version=2)
        """;

    // Caller context cannot modify policy, bypass triggers through ALTER/bulk,
    // or invoke a user module with an ownership chain to privileged tables.
    // Unknown effective permission results are rejected, including column grants.
    internal const string PermissionsPredicate = SqlWriteSchemaReview.RuntimeDatabasePrivilegesPredicate + " AND " +
        SqlWriteSchemaReview.RuntimeServerPrivilegeScreenPredicate + " AND " + """
        NOT EXISTS(SELECT 1 FROM (VALUES
          (N'CREATE PROCEDURE'),(N'CREATE FUNCTION'),(N'CREATE VIEW'),
          (N'CREATE SYNONYM'),(N'CREATE ASSEMBLY'),(N'ALTER ANY ASSEMBLY')) elevated(permission_name)
          WHERE ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',elevated.permission_name),1)<>0)
        AND NOT EXISTS(SELECT 1 FROM sys.database_principals principal
          WHERE principal.type IN(N'S',N'U',N'G',N'E',N'X') AND principal.principal_id<>USER_ID()
            AND ISNULL(HAS_PERMS_BY_NAME(QUOTENAME(principal.name),N'USER',N'IMPERSONATE'),1)<>0)
        AND NOT EXISTS(SELECT 1 FROM sys.database_permissions p JOIN sys.user_token tok
          ON tok.principal_id=p.grantee_principal_id
          WHERE p.class=4 AND p.state IN(N'G',N'W') AND p.permission_name IN(N'IMPERSONATE',N'CONTROL'))
        AND NOT EXISTS(SELECT 1 FROM sys.objects o WHERE o.is_ms_shipped=0
          AND o.type IN(N'P',N'PC',N'FN',N'FS',N'FT',N'IF',N'TF',N'X',N'SN')
          AND ISNULL(HAS_PERMS_BY_NAME(QUOTENAME(SCHEMA_NAME(o.schema_id))+N'.'+QUOTENAME(o.name),N'OBJECT',N'EXECUTE'),1)<>0)
        AND NOT EXISTS(SELECT 1 FROM sys.tables t
          CROSS APPLY(SELECT QUOTENAME(SCHEMA_NAME(t.schema_id))+N'.'+QUOTENAME(t.name) qualified) q
          WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo'
          AND (ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'SELECT'),0)<>1
            OR (t.name IN(N'gmc_write_runtime',N'gmc_write_runtime_principals') AND
              (ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'INSERT'),1)<>0
                OR ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'UPDATE'),1)<>0
                OR ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'DELETE'),1)<>0
                OR EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=t.object_id
                  AND ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'UPDATE',c.name,N'COLUMN'),1)<>0)))
            OR (t.name=N'gmc_write_operations' AND ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'INSERT'),0)<>1)
            OR (t.name NOT IN(N'gmc_write_runtime',N'gmc_write_runtime_principals',N'gmc_write_protocol',
                N'gmc_write_adapters',N'gmc_write_guard_manifest',N'gmc_write_operations',N'__pilot_provenance')
              AND (ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'INSERT'),0)<>1
                OR ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'UPDATE'),0)<>1
                OR ISNULL(HAS_PERMS_BY_NAME(q.qualified,N'OBJECT',N'DELETE'),0)<>1))))
        """;

    // Reviewed deployment fragment, executed ONLY by a separately authorized
    // administrator after the schema32 protocol/guards/journal are installed.
    // @deployment, @epoch, @login and @user are parameters, not interpolated SQL.
    // Existing identities/roles are never silently repaired or made owners.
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
        IF SUSER_SID(@login) IS NULL OR NOT EXISTS(SELECT 1 FROM sys.database_principals
          WHERE name=@user AND type IN(N'S',N'U') AND sid=SUSER_SID(@login))
          THROW 51006,'Existing dedicated login and mapped database user required',1;
        IF DATABASE_PRINCIPAL_ID(N'gmc_s01_writer') IS NOT NULL
          THROW 51006,'Runtime role already exists; no implicit repair',1;
        CREATE TABLE dbo.gmc_write_runtime(
          id int NOT NULL PRIMARY KEY CHECK(id=1),contract_version int NOT NULL CHECK(contract_version=1),
          deployment_id nvarchar(32) NOT NULL,epoch uniqueidentifier NOT NULL,
          database_name nvarchar(128) NOT NULL,server_name nvarchar(128) NOT NULL);
        CREATE TABLE dbo.gmc_write_runtime_principals(
          login_sid varbinary(85) NOT NULL PRIMARY KEY,user_sid varbinary(85) NOT NULL UNIQUE);
        INSERT dbo.gmc_write_runtime VALUES(1,1,@deployment,@epoch,DB_NAME(),@@SERVERNAME);
        INSERT dbo.gmc_write_runtime_principals
          SELECT SUSER_SID(@login),sid FROM sys.database_principals WHERE name=@user;
        IF @@ROWCOUNT<>1 THROW 51006,'Exact runtime principal required',1;
        CREATE ROLE gmc_s01_writer AUTHORIZATION dbo;
        DECLARE @sql nvarchar(max)=N'ALTER ROLE gmc_s01_writer ADD MEMBER '+QUOTENAME(@user)+N';';
        EXEC sys.sp_executesql @sql;
        GRANT VIEW DEFINITION TO gmc_s01_writer;
        -- Object grants avoid granting write access to future policy tables.
        DECLARE @table sysname;
        DECLARE runtime_tables CURSOR LOCAL FAST_FORWARD FOR
          SELECT name FROM sys.tables WHERE is_ms_shipped=0 AND schema_id=SCHEMA_ID(N'dbo');
        OPEN runtime_tables;
        FETCH NEXT FROM runtime_tables INTO @table;
        WHILE @@FETCH_STATUS=0
        BEGIN
          SET @sql=N'GRANT SELECT, VIEW CHANGE TRACKING ON OBJECT::dbo.'+QUOTENAME(@table)+N' TO gmc_s01_writer;';
          IF @table=N'gmc_write_operations'
            SET @sql+=N'GRANT INSERT ON OBJECT::dbo.'+QUOTENAME(@table)+N' TO gmc_s01_writer;';
          ELSE IF @table NOT IN(N'gmc_write_runtime',N'gmc_write_runtime_principals',N'gmc_write_protocol',
              N'gmc_write_adapters',N'gmc_write_guard_manifest',N'__pilot_provenance')
            SET @sql+=N'GRANT INSERT,UPDATE,DELETE ON OBJECT::dbo.'+QUOTENAME(@table)+N' TO gmc_s01_writer;';
          EXEC sys.sp_executesql @sql;
          FETCH NEXT FROM runtime_tables INTO @table;
        END;
        CLOSE runtime_tables;
        DEALLOCATE runtime_tables;
        """;
}
