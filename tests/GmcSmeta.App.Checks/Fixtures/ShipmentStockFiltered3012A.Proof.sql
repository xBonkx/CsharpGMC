-- Independent read-only before/after proof. Compare all four native hashes and exact
-- selected/peer IDs. Successful Cancel + Add + explicit Remove => J0 -> J2,
-- with identical native graph (including every preexisting movement).
SET NOCOUNT ON;
DECLARE @expected uniqueidentifier=TRY_CONVERT(uniqueidentifier,N'$(FixtureGuid)');
IF CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'WIN-03810OJ4GLM'
 OR DB_NAME() NOT IN(N'GmcSmetaPilot_Test_Dot_ShipmentStockFiltered_20261230A',N'GmcSmetaPilot_Test_Dot_ShipmentAllFiltered_20261230B',N'GmcSmetaPilot_Test_Dot_ShipmentAllFiltered_20261230C',N'GmcSmetaPilot_Test_Dot_ShipmentDraftQty_20261230D')
 OR (DB_NAME()=N'GmcSmetaPilot_Test_Dot_ShipmentAllFiltered_20261230C' AND @expected<>'2cf72f6e-c19c-4ce0-a1fe-2b4bb76cb526')
 OR (DB_NAME()=N'GmcSmetaPilot_Test_Dot_ShipmentDraftQty_20261230D' AND @expected<>'59426459-90a1-43cd-a0ff-109cfebc9464')
 OR @expected IS NULL
 OR NOT EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@expected)
 THROW 51100,'Wrong / non-isolated native proof database.',1;
DECLARE @movements nvarchar(max)=(SELECT *,CONVERT(varchar(16),CONVERT(binary(8),qty),2) AS qtybits
 FROM dbo.movements ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES);
DECLARE @headers nvarchar(max)=(SELECT * FROM dbo.shipments WHERE object_id=30021 ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES);
DECLARE @positions nvarchar(max)=(SELECT * FROM dbo.positions WHERE system_id=52991 ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES);
DECLARE @lines nvarchar(max)=(SELECT s.*,CONVERT(varchar(16),CONVERT(binary(8),s.qty),2) AS qtybits
 FROM dbo.shipment_lines s WHERE s.shipment_id IN(1,2,3) ORDER BY s.id FOR JSON PATH,INCLUDE_NULL_VALUES);
SELECT DB_NAME() AS exact_db,
 CONVERT(varchar(64),HASHBYTES('SHA2_256',@movements),2) AS all_movements,
 CONVERT(varchar(64),HASHBYTES('SHA2_256',@headers),2) AS headers,
 CONVERT(varchar(64),HASHBYTES('SHA2_256',@positions),2) AS positions,
 CONVERT(varchar(64),HASHBYTES('SHA2_256',@lines),2) AS lines;
SELECT id,shipment_id,position_id,CONVERT(varchar(16),CONVERT(binary(8),qty),2) AS qtybits,
 DATALENGTH(note) AS note_bytes FROM dbo.shipment_lines WHERE shipment_id IN(1,2,3) ORDER BY id;
IF OBJECT_ID('dbo.gmc_write_operations') IS NULL SELECT 'PREINSTALL' AS journal_status;
ELSE EXEC sys.sp_executesql N'SELECT COUNT(*) AS durable_journal FROM dbo.gmc_write_operations;
SELECT operation_id,client_session_id,receipt_version,outcome,DATALENGTH(receipt) AS receipt_bytes,
 CONVERT(varchar(64),request_hash,2) AS request_hash FROM dbo.gmc_write_operations ORDER BY operation_id;';
