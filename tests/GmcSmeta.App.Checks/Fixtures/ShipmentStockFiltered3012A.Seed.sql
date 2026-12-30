-- Only AFTER restoring a new isolated clone of the H verified preinstall backup,
-- with its independently obtained database GUID. sqlcmd -b -v FixtureGuid=<guid>.
-- Do not run this on H, 2912B, any installed runtime, or a previous attempt.
SET NOCOUNT ON; SET XACT_ABORT ON;
DECLARE @expected uniqueidentifier=TRY_CONVERT(uniqueidentifier,N'$(FixtureGuid)');
IF CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'WIN-03810OJ4GLM'
 OR DB_NAME() NOT IN(N'GmcSmetaPilot_Test_Dot_ShipmentStockFiltered_20261230A',N'GmcSmetaPilot_Test_Dot_ShipmentAllFiltered_20261230B')
 OR @expected IS NULL OR @expected IN ('A5D1E1EB-8254-4574-A2C3-87009D6B2A54','B4098A5B-DCCB-4D75-B4F6-59ECB8E1D456','C7C48C97-9AE5-4399-91E6-1B7249EA0D6C')
 OR NOT EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@expected)
 OR OBJECT_ID('dbo.gmc_write_runtime') IS NOT NULL OR OBJECT_ID('dbo.gmc_write_operations') IS NOT NULL
 THROW 51000,'Wrong or used isolated preinstall fixture.',1;
BEGIN TRY
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM dbo.objects WHERE id=30021 AND name=N'DOT QA Shipment 1981 H' AND archived=0)
 OR NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=40075 AND object_id=30021 AND kind=N'main')
 OR NOT EXISTS(SELECT 1 FROM dbo.systems WHERE id=52991 AND contract_id=40075)
 OR (SELECT COUNT(*) FROM dbo.positions WHERE system_id=52991)<>4
 OR (SELECT COUNT(*) FROM dbo.shipments WHERE object_id=30021)<>3
 OR (SELECT COUNT(*) FROM dbo.shipment_lines WHERE shipment_id IN(1,2,3))<>7
 OR (SELECT COUNT(*) FROM dbo.movements)<>6
 OR NOT EXISTS(SELECT 1 FROM dbo.shipments WHERE id=3 AND object_id=30021 AND fixed=0 AND number=N'QA-POSITIVE')
 OR NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE id=5 AND shipment_id=3 AND position_id=81362 AND qty=2.5 AND DATALENGTH(note)=30)
 OR NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE id=6 AND shipment_id=3 AND position_id=81363 AND qty=3.125 AND DATALENGTH(note)=0)
 OR NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE id=7 AND shipment_id=3 AND position_id=81364 AND CONVERT(binary(8),qty)=CONVERT(binary(8),CONVERT(float,0.10000000000000002)) AND DATALENGTH(note)=18)
 OR NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE id=3 AND shipment_id=2 AND position_id=81362 AND qty=2.75)
 OR EXISTS(SELECT * FROM (VALUES(CONVERT(bigint,81362),N'QA material A',15.),
    (81363,N'QA material B',20.),(81364,N'QA material C',25.),(81365,N'QA material D',30.)) expected(id,name,qty)
    EXCEPT SELECT id,name,qty FROM dbo.positions WHERE system_id=52991)
 OR EXISTS(SELECT * FROM (VALUES(CONVERT(bigint,81362),10.),(81363,11.),(81364,12.),(81365,13.)) expected(position_id,qty)
    EXCEPT SELECT position_id,qty FROM dbo.movements WHERE kind=N'in' AND position_id BETWEEN 81362 AND 81365)
 OR (SELECT COUNT(*) FROM dbo.movements WHERE position_id BETWEEN 81362 AND 81365)<>4
 THROW 51001,'H native baseline mismatch; stop.',1;

DELETE FROM dbo.shipment_lines WHERE shipment_id=3 AND id IN(5,6);
IF @@ROWCOUNT<>2 THROW 51002,'Unexpected synthetic exclusions.',1;
DELETE FROM dbo.movements WHERE position_id=81363 AND kind=N'in' AND qty=11;
IF @@ROWCOUNT<>1 THROW 51003,'Unexpected no-stock fixture change.',1;
UPDATE dbo.positions SET name=N'QA stock focus '+RIGHT(name,1) WHERE system_id=52991 AND id BETWEEN 81362 AND 81365;
IF @@ROWCOUNT<>4 THROW 51004,'Unexpected filtered candidates.',1;
DECLARE @i int=1,@p bigint,@peerLine bigint;
WHILE @i<=65
BEGIN
 INSERT dbo.positions(system_id,num,name,unit,qty,price,purchase_price,note,extra_json,[order],out_of_kp)
 VALUES(52991,CONVERT(nvarchar(20),@i+4),N'QA overflow '+RIGHT(N'000'+CONVERT(nvarchar(20),@i),3),
 N'pcs',100,1,1,N'',N'',@i+4,0);
 SET @p=SCOPE_IDENTITY();
 IF @p<>81365+@i THROW 51005,'Unexpected synthetic position ID; do not retry consumed identity range.',1;
 INSERT dbo.movements(position_id,kind,date,qty,doc,note,[user],created_at)
 VALUES(@p,N'in','20261228',2,N'QA outside filter',N'',N'QA',SYSDATETIME());
 IF @i=1
 BEGIN
  INSERT dbo.shipment_lines(shipment_id,position_id,qty,note)
  VALUES(1,@p,1.25,N'out of filter peer ');
  SET @peerLine=SCOPE_IDENTITY();
  IF @peerLine<>8 THROW 51006,'Unexpected peer line ID.',1;
 END;
 SET @i+=1;
END;
IF (SELECT COUNT(*) FROM dbo.positions WHERE system_id=52991)<>69
 OR (SELECT COUNT(*) FROM dbo.shipment_lines WHERE shipment_id=3)<>1
 OR (SELECT COUNT(*) FROM dbo.shipment_lines WHERE shipment_id IN(1,2,3))<>6
 OR (SELECT COUNT(*) FROM dbo.movements)<>70
 THROW 51007,'Unexpected final synthetic graph.',1;
COMMIT;
SELECT DB_NAME() AS exact_db,@expected AS exact_database_guid,69 AS candidate_count,65 AS overflow_count,70 AS movements,6 AS lines;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
