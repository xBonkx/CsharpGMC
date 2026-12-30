# Disposable LocalDB only. No external connection string or existing database.
$ErrorActionPreference='Stop'
$instance='R36_'+[Guid]::NewGuid().ToString('N').Substring(0,10)
$pilot=Get-Content "$PSScriptRoot/../../../tests/GmcSmeta.Pilot.E2E/PilotSchema.cs" -Raw
$module=Get-Content "$PSScriptRoot/RestoreOwnAreaDeletionV2.sql" -Raw -Encoding UTF8
$adapter=Get-Content "$PSScriptRoot/../../../src/GmcSmeta.Core/Db/SqlAreaBySystemCommand.Removal.cs" -Raw
$probe=[regex]::Match($adapter,'(?s)SELECT OBJECT_DEFINITION.*?(?=""")').Value
$digest=[regex]::Match($adapter,'[0-9A-F]{64}').Value
$secret=[Guid]::NewGuid().ToString('N')
function Invoke-AreaFixture([string]$query) {
    $file=[IO.Path]::GetTempFileName()
    try {
        Set-Content -LiteralPath $file -Value $query -Encoding UTF8
        sqlcmd -S "(localdb)\$instance" -b -f 65001 -i $file
        if($LASTEXITCODE){throw 'SQL failed'}
    } finally {Remove-Item -LiteralPath $file}
}
sqllocaldb create $instance -s
if($LASTEXITCODE){throw 'LocalDB creation failed'}
try {
$systems=[regex]::Match($pilot,'(?s)CREATE TABLE dbo.systems .*?\);').Value
$positions=[regex]::Match($pilot,'(?s)CREATE TABLE dbo.positions .*?\);').Value
Invoke-AreaFixture @"
USE tempdb
GO
CREATE TABLE dbo.contracts(id bigint PRIMARY KEY,m2_mode nvarchar(16));
$systems
$positions
CREATE TABLE dbo.gmc_write_operations(operation_id uniqueidentifier PRIMARY KEY, client_session_id uniqueidentifier,
    request_hash binary(32),receipt_version int,outcome tinyint,generated_identity varbinary(max));
SELECT TOP(0) NEWID() op, USER_ID() owner_id, NEWID() owner_session, CAST(0 AS binary(32)) fingerprint,
    NEWID() origin, CAST('' AS nvarchar(16)) old_mode, CAST(0 AS bigint) summary, 0 members,s.*
    INTO dbo.AreaSavedSystems FROM (SELECT * FROM dbo.systems UNION ALL SELECT * FROM dbo.systems) s;
CREATE UNIQUE INDEX one_system ON dbo.AreaSavedSystems(op);
SELECT TOP(0) NEWID() op,p.* INTO dbo.AreaSavedPositions FROM (SELECT * FROM dbo.positions UNION ALL SELECT * FROM dbo.positions) p;
CREATE UNIQUE INDEX one_position ON dbo.AreaSavedPositions(op,id);
GO
$module
GO
CREATE CERTIFICATE AreaRestoreCert ENCRYPTION BY PASSWORD='$secret' WITH SUBJECT='R36 lab';
CREATE USER AreaSigner FROM CERTIFICATE AreaRestoreCert;
GRANT ALTER ON dbo.systems TO AreaSigner;
GRANT ALTER ON dbo.positions TO AreaSigner;
ADD SIGNATURE TO dbo.RestoreOwnAreaDeletionV2 BY CERTIFICATE AreaRestoreCert WITH PASSWORD='$secret';
ALTER CERTIFICATE AreaRestoreCert REMOVE PRIVATE KEY;
CREATE USER AppUser WITHOUT LOGIN;
GRANT EXECUTE ON dbo.RestoreOwnAreaDeletionV2 TO AppUser;
GRANT VIEW DEFINITION TO AppUser;
GRANT SELECT ON dbo.positions TO AppUser;
GRANT SELECT ON dbo.systems TO AppUser;
EXECUTE AS USER='AppUser';
DECLARE @verified TABLE(definition nvarchar(max));
INSERT @verified $probe;
IF NOT EXISTS(SELECT 1 FROM @verified WHERE HASHBYTES('SHA2_256',
    TRIM(NCHAR(10)+NCHAR(13)+N' ' FROM REPLACE(SUBSTRING(definition,CHARINDEX('CREATE PROCEDURE',definition),LEN(definition)),NCHAR(13),N'')))=0x$digest)
    THROW 52008,'Application module verification failed',1;
REVERT;
CREATE USER Peer WITHOUT LOGIN;
GRANT EXECUTE ON dbo.RestoreOwnAreaDeletionV2 TO Peer;
GO
$(Get-Content "$PSScriptRoot/Scenario.sql" -Raw -Encoding UTF8)
"@
Invoke-AreaFixture @'
USE tempdb;
IF (SELECT COUNT(*) FROM dbo.positions)<>1 OR NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id=4 AND price=88)
    OR EXISTS(SELECT 1 FROM dbo.systems WHERE id=2)
    OR (SELECT COUNT(*) FROM dbo.AreaSavedPositions)<>3
    OR NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=1 AND m2_mode='')
    THROW 52010,'Reopened data differ',1;
PRINT 'PASS new connection after second deletion';
'@
} finally {
    sqllocaldb stop $instance
    sqllocaldb delete $instance
}
