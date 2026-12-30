-- Fresh, isolated E only. Native original H canonical proof precedes this one-shot seed.
-- No runtime or journal may exist. New positions/stock/drafts only; all original rows retained.
SET NOCOUNT ON; SET XACT_ABORT ON;
IF CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'WIN-03810OJ4GLM'
 OR DB_NAME()<>N'GmcSmetaPilot_Test_Dot_ShipmentDraftFix_20261230E'
 OR NOT EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid='ad83bd89-9040-4dd7-956c-458b71581512' AND family_guid='08a212a1-d988-486c-8e18-78ff07663fab')
 OR OBJECT_ID('dbo.gmc_write_runtime') IS NOT NULL OR OBJECT_ID('dbo.gmc_write_operations') IS NOT NULL
 THROW 51000,'Wrong or used isolated target.',1;
BEGIN TRY
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM dbo.objects WHERE id=30021 AND name=N'DOT QA Shipment 1981 H' AND archived=0)
 OR NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=40075 AND object_id=30021 AND kind=N'main' AND locked=0 AND stage_of IS NULL AND stage_rest=0 AND agreement_id IS NULL)
 OR EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=40075)
 OR EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=40075 AND (signed<>0 OR signed IS NULL))
 OR NOT EXISTS(SELECT 1 FROM dbo.systems WHERE id=52991 AND contract_id=40075)
 OR (SELECT COUNT(*) FROM dbo.positions WHERE system_id=52991)<>4
 OR (SELECT COUNT(*) FROM dbo.shipments WHERE object_id=30021)<>3
 OR (SELECT COUNT(*) FROM dbo.shipment_lines WHERE shipment_id IN(1,2,3))<>7
 OR (SELECT COUNT(*) FROM dbo.movements)<>6
 OR IDENT_CURRENT('dbo.positions')<>81365 OR IDENT_CURRENT('dbo.shipments')<>3
 OR IDENT_CURRENT('dbo.shipment_lines')<>7 OR IDENT_CURRENT('dbo.movements')<>7
 THROW 51001,'Original H graph or identity mismatch; never reseed.',1;
DECLARE @a bigint,@b bigint,@peer bigint,@owner bigint,@m bigint,@l bigint;
INSERT dbo.positions(system_id,num,name,unit,qty,price,purchase_price,note,extra_json,[order],out_of_kp)
 VALUES(52991,N'5',N'QA Fix material A',N'pcs',15,1,1,N'fix source A ',N'',5,0);
SET @a=SCOPE_IDENTITY(); IF @a<>81366 THROW 51002,'Unexpected A ID.',1;
INSERT dbo.positions(system_id,num,name,unit,qty,price,purchase_price,note,extra_json,[order],out_of_kp)
 VALUES(52991,N'6',N'QA Fix material B',N'pcs',20,1,1,N'fix source B ',N'',6,0);
SET @b=SCOPE_IDENTITY(); IF @b<>81367 THROW 51003,'Unexpected B ID.',1;
INSERT dbo.movements(position_id,kind,[date],qty,doc,note,[user],created_at)
 VALUES(@a,N'in','20261230',8,N'QA incoming A',N'original A ',N'QA',SYSDATETIME());
SET @m=SCOPE_IDENTITY(); IF @m<>8 THROW 51004,'Unexpected stock A ID.',1;
INSERT dbo.movements(position_id,kind,[date],qty,doc,note,[user],created_at)
 VALUES(@b,N'in','20261230',9,N'QA incoming B',N'original B ',N'QA',SYSDATETIME());
SET @m=SCOPE_IDENTITY(); IF @m<>9 THROW 51005,'Unexpected stock B ID.',1;
INSERT dbo.shipments(object_id,number,[date],recipient,issued_by,note,fixed,fixed_at,fixed_by,created_at)
 VALUES(30021,N'QA-FIX-PEER','20261230',N'QA peer recipient',N'QA',N'peer note ',0,NULL,N'',SYSDATETIME());
SET @peer=SCOPE_IDENTITY(); IF @peer<>4 THROW 51006,'Unexpected peer ID.',1;
INSERT dbo.shipments(object_id,number,[date],recipient,issued_by,note,fixed,fixed_at,fixed_by,created_at)
 VALUES(30021,N'QA-FIX-OWNER','20261230',N'QA owner recipient',N'QA',N'owner note ',0,NULL,N'',SYSDATETIME());
SET @owner=SCOPE_IDENTITY(); IF @owner<>5 THROW 51007,'Unexpected owner ID.',1;
INSERT dbo.shipment_lines(shipment_id,position_id,qty,note) VALUES(@peer,@a,1.25,N'peer line ');
SET @l=SCOPE_IDENTITY(); IF @l<>8 THROW 51008,'Unexpected peer line ID.',1;
INSERT dbo.shipment_lines(shipment_id,position_id,qty,note) VALUES(@owner,@a,2.5,N'owner A ');
SET @l=SCOPE_IDENTITY(); IF @l<>9 THROW 51009,'Unexpected owner A ID.',1;
INSERT dbo.shipment_lines(shipment_id,position_id,qty,note) VALUES(@owner,@b,3.125,N'owner B ');
SET @l=SCOPE_IDENTITY(); IF @l<>10 THROW 51010,'Unexpected owner B ID.',1;
IF (SELECT COUNT(*) FROM dbo.positions WHERE system_id=52991)<>6
 OR (SELECT COUNT(*) FROM dbo.shipments WHERE object_id=30021)<>5
 OR (SELECT COUNT(*) FROM dbo.shipment_lines WHERE shipment_id IN(1,2,3,4,5))<>10
 OR (SELECT COUNT(*) FROM dbo.movements)<>8
 OR EXISTS(SELECT 1 FROM dbo.positions p WHERE p.id IN(@a,@b) AND (p.parent_id IS NOT NULL OR p.stage_src IS NOT NULL))
 OR EXISTS(SELECT 1 FROM dbo.positions p WHERE p.parent_id IN(@a,@b) OR p.stage_src IN(@a,@b))
 OR EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id IN(@a,@b))
 OR EXISTS(SELECT 1 FROM dbo.movements WHERE position_id IN(@a,@b) AND (kind<>N'in' OR shipment_id IS NOT NULL))
 THROW 51011,'Final clean ordinary draft seed mismatch.',1;
COMMIT;
SELECT DB_NAME() db,CONVERT(uniqueidentifier,'ad83bd89-9040-4dd7-956c-458b71581512') db_guid,@owner owner_shipment,@peer peer_shipment,@a position_A,@b position_B;
END TRY
BEGIN CATCH
IF @@TRANCOUNT>0 ROLLBACK;
THROW;
END CATCH;
