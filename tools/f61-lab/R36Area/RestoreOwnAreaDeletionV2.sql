-- Synthetic lab only. Invoked inside the caller's transaction after V2 and
-- semantic edge validation. Native copies avoid float/NULL/JSON round trips.
CREATE PROCEDURE dbo.RestoreOwnAreaDeletionV2
    @undo bit, @operation uniqueidentifier, @session uniqueidentifier,
    @hash binary(32), @contract bigint, @section bigint, @summary bigint,
    @origin uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF XACT_STATE()<>1 OR @undo IS NULL OR @operation IS NULL OR @session IS NULL
        OR @hash IS NULL OR @contract IS NULL OR @section IS NULL OR @summary IS NULL
        OR @origin IS NULL OR @operation=@origin OR USER_ID() IS NULL
        THROW 51000,'Invalid area request',1;

    DECLARE @mode nvarchar(16), @n int, @marker nvarchar(4000);
    SELECT @mode=m2_mode FROM dbo.contracts WITH(UPDLOCK,HOLDLOCK) WHERE id=@contract;
    IF @mode IS NULL THROW 51001,'Missing contract',1;

    IF @undo=0
    BEGIN
        SELECT @marker=JSON_VALUE(p.extra_json,'$.m2_source')
        FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
        JOIN dbo.systems s WITH(UPDLOCK,HOLDLOCK) ON s.id=p.system_id
        WHERE p.id=@summary AND p.parent_id IS NULL AND s.id=@section AND s.contract_id=@contract
          AND s.name=N'Воздуховоды, фасонные изделия и изоляция (м²)'
          AND s.parent_id IS NULL AND s.stage_sys_src IS NULL AND s.smr_amount IS NULL;
        IF @mode NOT IN ('all','all_rect') OR NOT EXISTS(
            SELECT 1 FROM dbo.gmc_write_operations WHERE operation_id=@origin AND client_session_id=@session
            AND outcome=1 AND receipt_version=1 AND generated_identity IS NOT NULL
            AND @marker=CONCAT(LOWER(REPLACE(CONVERT(char(36),@origin),'-','')),'/',
                LOWER(REPLACE(CONVERT(char(36),@session),'-','')),'/',CONVERT(char(64),request_hash,2),
                '/',DATALENGTH(generated_identity)))
            OR EXISTS(SELECT 1 FROM dbo.gmc_write_operations WITH(UPDLOCK,HOLDLOCK) WHERE operation_id=@operation)
            THROW 51002,'Missing origin or repeated operation',1;

        INSERT dbo.AreaSavedPositions SELECT @operation,p.* FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
            WHERE p.system_id=@section;
        SET @n=@@ROWCOUNT;
        IF @n<2 OR EXISTS(SELECT 1 FROM dbo.AreaSavedPositions WHERE op=@operation AND
            (stage_src IS NOT NULL OR out_of_kp<>0 OR (id<>@summary AND
            (parent_id IS NULL OR parent_id<>@summary OR TRY_CONVERT(bigint,JSON_VALUE(extra_json,'$.m2_sys')) IS NULL))))
            THROW 51003,'Unexpected area family',1;
        INSERT dbo.AreaSavedSystems SELECT @operation,USER_ID(),@session,@hash,@origin,@mode,@summary,@n,s.*
            FROM dbo.systems s WHERE id=@section;
        DELETE FROM dbo.positions WHERE system_id=@section AND parent_id=@summary;
        IF @@ROWCOUNT<>@n-1 THROW 51004,'Changed children',1;
        DELETE FROM dbo.positions WHERE id=@summary AND system_id=@section;
        IF @@ROWCOUNT<>1 THROW 51005,'Changed summary',1;
        DELETE FROM dbo.systems WHERE id=@section AND contract_id=@contract;
        IF @@ROWCOUNT<>1 THROW 51006,'Changed section',1;
        UPDATE dbo.contracts SET m2_mode=N'' WHERE id=@contract;
        RETURN;
    END;

    IF DATALENGTH(@mode)<>0 THROW 51007,'Area already active',1;
    SELECT @n=s.members,@mode=s.old_mode FROM dbo.AreaSavedSystems s WITH(UPDLOCK,HOLDLOCK)
    JOIN dbo.gmc_write_operations j ON j.operation_id=s.op AND j.client_session_id=s.owner_session
        AND j.request_hash=s.fingerprint AND j.receipt_version=1 AND j.outcome=1
    WHERE s.op=@operation AND s.owner_id=USER_ID() AND s.owner_session=@session AND s.fingerprint=@hash
        AND s.origin=@origin AND s.contract_id=@contract AND s.id=@section AND s.summary=@summary;
    IF @n IS NULL THROW 51008,'No own committed deletion',1;

    BEGIN TRY
        SET IDENTITY_INSERT dbo.systems ON;
        INSERT dbo.systems(id,contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src)
        SELECT id,contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src
        FROM dbo.AreaSavedSystems WHERE op=@operation;
        SET IDENTITY_INSERT dbo.systems OFF;

        SET IDENTITY_INSERT dbo.positions ON;
        INSERT dbo.positions(id,system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,purchase_price,
            note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,work_price,cost_note,cost_color,work_sell,work_cost)
        SELECT id,system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,purchase_price,
            note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,work_price,cost_note,cost_color,work_sell,work_cost
        FROM dbo.AreaSavedPositions WHERE op=@operation;
        IF @@ROWCOUNT<>@n THROW 51009,'Incomplete inverse',1;
        SET IDENTITY_INSERT dbo.positions OFF;
    END TRY
    BEGIN CATCH
        SET IDENTITY_INSERT dbo.systems OFF;
        SET IDENTITY_INSERT dbo.positions OFF;
        THROW;
    END CATCH;
    UPDATE dbo.contracts SET m2_mode=@mode WHERE id=@contract;
    DELETE FROM dbo.AreaSavedPositions WHERE op=@operation;
    DELETE FROM dbo.AreaSavedSystems WHERE op=@operation;
END
