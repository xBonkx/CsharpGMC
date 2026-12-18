-- GENERATED from SqlRuntimeSecurity.DeploymentSql; not executed. Requires separately authorized deployment.
-- Caller parameters: @deployment nvarchar(32), @epoch uniqueidentifier, @login sysname, @user sysname.
-- Precondition: reviewed schema32 protocol, tracked journal and complete business guards already installed.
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
