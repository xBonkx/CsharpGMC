-- Offline parser input / future synthetic fixture only; not a runtime migration.
-- Bind @nonce and @databaseName in a future separately approved owned fixture
-- harness. With these immutable defaults this file cannot seed any SQL database.
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @nonce nvarchar(40)=NULL, @databaseName sysname=NULL;
IF @nonce IS NULL OR @databaseName IS NULL OR DATALENGTH(@nonce)<>64
   OR DB_NAME() COLLATE Latin1_General_100_BIN2 NOT LIKE N'GmcSmetaPilot[_]S01RateRecipe[_]%'
   OR CONVERT(varbinary(256),DB_NAME())<>CONVERT(varbinary(256),@databaseName)
   OR ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>1
   OR @@TRANCOUNT<>0
   THROW 51000,N'Offline only unless exact fresh LocalDB fixture is separately approved and bound.',1;
IF OBJECT_ID(N'dbo.__pilot_provenance',N'U') IS NULL
   OR OBJECT_ID(N'dbo.gmc_write_protocol',N'U') IS NOT NULL
   OR OBJECT_ID(N'dbo.gmc_write_runtime',N'U') IS NOT NULL
   THROW 51000,N'Pre-protocol owned synthetic fixture required.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.__pilot_provenance WHERE DATALENGTH(token)=64
    AND CONVERT(varbinary(80),token)=CONVERT(varbinary(80),@nonce)
    AND CONVERT(varbinary(256),database_name)=CONVERT(varbinary(256),DB_NAME())
    AND CONVERT(varbinary(512),server_name)=CONVERT(varbinary(512),@@SERVERNAME))
   OR NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32')
   OR NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'agr10_schema_manifest' AND [value]=N'AGR10-expand-1')
   THROW 51000,N'Exact fixture provenance and synthetic schema32 shape required.',1;
IF EXISTS(SELECT 1 FROM dbo.objects WHERE name=N'S01 single-rate fixture')
   THROW 51000,N'Fixture already exists; no implicit change.',1;

BEGIN TRANSACTION;
INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start)
    VALUES(N'S01 single-rate fixture',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
INSERT dbo.companies(name,vat_rate) VALUES(N'S01 donor company',22);
DECLARE @donorCompany bigint=CONVERT(bigint,SCOPE_IDENTITY());
INSERT dbo.companies(name,vat_rate) VALUES(N'S01 recipient company',22);
DECLARE @targetCompany bigint=CONVERT(bigint,SCOPE_IDENTITY());
DECLARE @kp table (id bigint NOT NULL, number nvarchar(64) NOT NULL);
INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
    source_file,source_sheet,[order],created_at,company_id,base_contract_id,smr_mode,smr_percent,note,kp_phase,stage_of,stage_rest,form,m2_mode,
    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
    OUTPUT inserted.id,inserted.number INTO @kp(id,number)
    VALUES(@obj,N'kp',N'S01 donor',N'',N'R-D',N'19.12.2026',22,0,0,N'',N'',1,SYSUTCDATETIME(),@donorCompany,NULL,N'sum',0,N'',N'volumes',NULL,0,N'',N'',0,N'',0,N'',NULL,N''),
          (@obj,N'kp',N'S01 recipient',N'',N'R-T',N'19.12.2026',22,0,0,N'',N'',2,SYSUTCDATETIME(),@targetCompany,NULL,N'sum',0,N'',N'volumes',NULL,0,N'',N'',0,N'',0,N'',NULL,N'');
DECLARE @donor bigint=(SELECT id FROM @kp WHERE number=N'R-D');
DECLARE @target bigint=(SELECT id FROM @kp WHERE number=N'R-T');
INSERT dbo.systems(contract_id,name,[order],parent_id,heading,source_num,stage_sys_src) VALUES(@donor,N'Вентиляция',0,NULL,N'',N'',NULL);
DECLARE @donorSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
INSERT dbo.systems(contract_id,name,[order],parent_id,heading,source_num,stage_sys_src) VALUES(@target,N'Вентиляция',0,NULL,N'',N'',NULL);
DECLARE @targetSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
INSERT dbo.positions(system_id,parent_id,stage_src,num,basis,name,unit,qty,price,purchase_price,work_cost,work_sell,[order],formulas)
    VALUES(@donorSystem,NULL,NULL,N'1',N'Р-ФИКС',N'Клапан S01-R',N'шт',2,100.25,41.125,7,9,0,N'{}');
DECLARE @donorPosition bigint=CONVERT(bigint,SCOPE_IDENTITY());
INSERT dbo.positions(system_id,parent_id,stage_src,num,basis,name,unit,qty,price,purchase_price,work_cost,work_sell,[order],formulas)
    VALUES(@targetSystem,NULL,NULL,N'1',N'Р-ФИКС',N'Клапан S01-R',N'шт',2,0,NULL,5,8,0,N'{ "qty": "1+1" }');
DECLARE @targetPosition bigint=CONVERT(bigint,SCOPE_IDENTITY());
INSERT dbo.positions(system_id,parent_id,stage_src,num,basis,name,unit,qty,price,purchase_price,[order])
    VALUES(@targetSystem,NULL,NULL,N'2',N'Р-ФИКС',N'Независимая строка S01-R',N'шт',3,19.5,8.125,1);
DECLARE @controlPosition bigint=CONVERT(bigint,SCOPE_IDENTITY());
SELECT @obj AS object_id,@donor AS donor_kp,@target AS recipient_kp,@donorPosition AS donor_position,
       @targetPosition AS recipient_position,@controlPosition AS untouched_position;
ROLLBACK TRANSACTION; -- This offline recipe never persists a seed.
