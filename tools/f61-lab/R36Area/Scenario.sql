SET NOCOUNT ON;
DECLARE @op uniqueidentifier=NEWID(),@session uniqueidentifier=NEWID(),@origin uniqueidentifier=NEWID(),
    @hash binary(32)=0xAB,@source binary(32)=0xCD;
INSERT dbo.gmc_write_operations VALUES(@origin,@session,@source,1,1,0x01);
INSERT dbo.contracts VALUES(1,N'all_rect');
INSERT dbo.systems(contract_id,name,[order],heading,source_num)
VALUES(1,N'П1',0,'',''),(1,N'Воздуховоды, фасонные изделия и изоляция (м²)',1,'','');
INSERT dbo.positions(system_id,parent_id,extra_json,price) VALUES
(2,NULL,CONCAT(N'{"m2":"group","m2_source":"',LOWER(REPLACE(CONVERT(char(36),@origin),'-','')),'/',
LOWER(REPLACE(CONVERT(char(36),@session),'-','')),'/',CONVERT(char(64),@source,2),'/1"}'),690),
(2,1,N'{"m2_sys":1,"m2_order":3}',12.3456789012345),(2,1,N'{"m2_sys":1,"m2_order":4}',45),
(1,NULL,N'{}',88);
SELECT * INTO #expected FROM dbo.positions;
SELECT * INTO #sections FROM dbo.systems;
EXECUTE AS USER='AppUser';
IF COALESCE(HAS_PERMS_BY_NAME('dbo.positions','OBJECT','ALTER'),0)<>0 OR
   COALESCE(HAS_PERMS_BY_NAME('dbo.systems','OBJECT','ALTER'),0)<>0 OR
   COALESCE(HAS_PERMS_BY_NAME('dbo.AreaSavedPositions','OBJECT','INSERT'),0)<>0
   THROW 52000,'Client has excess privileges',1;
BEGIN TRAN;
EXEC dbo.RestoreOwnAreaDeletionV2 0,@op,@session,@hash,1,2,1,@origin;
ROLLBACK;
REVERT;
IF EXISTS(SELECT * FROM #expected EXCEPT SELECT * FROM dbo.positions) THROW 52001,'Rollback failed',1;

DECLARE @pass int=0;
WHILE @pass<2
BEGIN
    SET @op=NEWID();
    EXECUTE AS USER='AppUser';
    BEGIN TRAN;
    EXEC dbo.RestoreOwnAreaDeletionV2 0,@op,@session,@hash,1,2,1,@origin;
    REVERT;
    INSERT dbo.gmc_write_operations VALUES(@op,@session,@hash,1,1,NULL);
    COMMIT;
    IF EXISTS(SELECT 1 FROM dbo.positions WHERE id IN (1,2,3)) OR NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id=4)
       OR EXISTS(SELECT 1 FROM dbo.systems WHERE id=2) OR EXISTS(SELECT 1 FROM dbo.contracts WHERE m2_mode<>'')
        THROW 52002,'Unexpected delete',1;
    IF @pass=1 BREAK;
    EXECUTE AS USER='Peer';
    BEGIN TRY
        BEGIN TRAN;
        EXEC dbo.RestoreOwnAreaDeletionV2 1,@op,@session,@hash,1,2,1,@origin;
        THROW 52003,'Peer restored',1;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT>0 ROLLBACK;
        IF ERROR_NUMBER()<>51008 THROW;
    END CATCH;
    REVERT;
    -- Reusing the right operation with a wrong hash must not consume the saved rows.
    DECLARE @wrong binary(32)=0xDE;
    EXECUTE AS USER='AppUser';
    BEGIN TRY
        BEGIN TRAN;
        EXEC dbo.RestoreOwnAreaDeletionV2 1,@op,@session,@wrong,1,2,1,@origin;
        THROW 52005,'Wrong receipt accepted',1;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT>0 ROLLBACK;
        IF ERROR_NUMBER()<>51008 THROW;
    END CATCH;
    REVERT;
    -- A late position collision occurs after restoring the service section.
    -- The whole inverse must roll back, preserving the peer and the original proof.
    SET IDENTITY_INSERT dbo.positions ON;
    INSERT dbo.positions(id,system_id,price) VALUES(3,1,123);
    SET IDENTITY_INSERT dbo.positions OFF;
    EXECUTE AS USER='AppUser';
    BEGIN TRY
        BEGIN TRAN;
        EXEC dbo.RestoreOwnAreaDeletionV2 1,@op,@session,@hash,1,2,1,@origin;
        THROW 52006,'Collision accepted',1;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT>0 ROLLBACK;
        IF ERROR_NUMBER()<>2627 THROW;
    END CATCH;
    REVERT;
    IF EXISTS(SELECT 1 FROM dbo.systems WHERE id=2) OR NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id=3 AND price=123)
        THROW 52007,'Partial inverse',1;
    DELETE dbo.positions WHERE id=3 AND price=123;
    EXECUTE AS USER='AppUser';
    BEGIN TRAN;
    EXEC dbo.RestoreOwnAreaDeletionV2 1,@op,@session,@hash,1,2,1,@origin;
    COMMIT;
    REVERT;
    IF EXISTS(SELECT * FROM #expected EXCEPT SELECT * FROM dbo.positions)
       OR EXISTS(SELECT * FROM dbo.positions EXCEPT SELECT * FROM #expected)
       OR EXISTS(SELECT * FROM #sections EXCEPT SELECT * FROM dbo.systems)
       OR EXISTS(SELECT * FROM dbo.AreaSavedPositions) OR EXISTS(SELECT * FROM dbo.AreaSavedSystems)
       OR NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE m2_mode='all_rect')
        THROW 52004,'Inverse changed native state',1;
    SET @pass+=1;
END;
PRINT 'PASS rollback, delete, peer refusal, exact inverse, delete again';
