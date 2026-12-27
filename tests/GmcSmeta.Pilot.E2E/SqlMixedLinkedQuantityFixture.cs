using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Test-only extension to the fresh R66 seed, before any write guard or journal exists.
internal static class SqlMixedLinkedQuantityFixture
{
    internal const string Profile="strict-mixed-linked-quantity-v1";
    internal const string AddressedPurchaseProfile="strict-linked-addressed-purchase-v1";
    internal sealed record Identity(int Document,int FixedStage,int RestStage,int CopiedRoot,int PlainRoot,int RestCopy);
    internal static Identity Seed(SqlConnection conn,SqlTransaction tx,string nonce,bool addressedPurchase=false)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32')
                OR OBJECT_ID(N'dbo.gmc_write_operations') IS NOT NULL OR OBJECT_ID(N'dbo.gmc_write_protocol') IS NOT NULL
                OR OBJECT_ID(N'dbo.gmc_write_adapters') IS NOT NULL OR EXISTS(SELECT 1 FROM sys.triggers WHERE name LIKE N'gmc[_]v2[_]guard[_]%')
                THROW 51007,'Pre-guard owned schema32 fixture required.',1;
            DECLARE @doc bigint=(SELECT id FROM dbo.contracts WHERE number=N'R66 isolated draft 0' AND kind=N'kp'
                    AND company_id IS NULL AND agreement_id IS NULL AND base_contract_id IS NULL AND stage_of IS NULL
                    AND stage_rest=0 AND stage_sum IS NULL AND locked=0 AND annex_number=N'');
            DECLARE @system bigint=(SELECT id FROM dbo.systems WHERE contract_id=@doc AND stage_sys_src IS NULL);
            IF @doc IS NULL OR @system IS NULL OR (SELECT COUNT(*) FROM dbo.systems WHERE contract_id=@doc)<>1
                OR (SELECT COUNT(*) FROM dbo.positions WHERE system_id=@system)<>2500 OR EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@doc)
                THROW 51007,'Unexpected R66 fixture opening.',1;
            DECLARE @a bigint=(SELECT id FROM dbo.positions WHERE system_id=@system AND [order]=1 AND name=N'Row 1' AND qty=2 AND price=17.5),
                    @b bigint=(SELECT id FROM dbo.positions WHERE system_id=@system AND [order]=2 AND name=N'Row 2' AND qty=2 AND price=17.5);
            IF @a IS NULL OR @b IS NULL OR EXISTS(SELECT 1 FROM dbo.positions WHERE stage_src IN (@a,@b) OR parent_id IN (@a,@b))
                THROW 51007,'Missing pristine independent roots.',1;
            INSERT dbo.companies(name) VALUES(N'S01 mixed root quantity');
            DECLARE @company bigint=CONVERT(bigint,SCOPE_IDENTITY());
            IF NOT EXISTS(SELECT 1 FROM dbo.tags WHERE [key]=N'kp')
                INSERT dbo.tags([key],name,rules) VALUES(N'kp',N'Mixed linked quantity',N'{"round_rows":true}');
            ELSE UPDATE dbo.tags SET rules=N'{"round_rows":true}' WHERE [key]=N'kp';
            UPDATE dbo.contracts SET company_id=@company,smr_mode=N'sum',form=N'kp' WHERE id=@doc;
            DECLARE @stages table(id bigint,is_rest bit);
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,stage_of,stage_no,stage_sum,company_id)
                OUTPUT inserted.id,inserted.stage_rest INTO @stages
                SELECT c.object_id,N'kp',v.title,N'',v.title,c.[date],c.vat_rate,0,0,N'',N'',v.seq,SYSUTCDATETIME(),
                    v.mode,0,N'',N'',v.rest,c.form,N'',0,N'',v.locked,N'',NULL,N'',@doc,v.seq,v.fixed,@company
                FROM dbo.contracts c CROSS JOIN (VALUES(N'Mixed fixed',1,N'sum',0,1,100.0),
                    (N'Mixed rest',2,N'systems',1,0,NULL)) v(title,seq,mode,rest,locked,fixed) WHERE c.id=@doc;
            DECLARE @rest bigint=(SELECT id FROM @stages WHERE is_rest=1),@fixed bigint=(SELECT id FROM @stages WHERE is_rest=0);
            INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                VALUES(@rest,N'Mixed rest rows',0,N'',N'',@system);
            DECLARE @restSection bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],stage_src)
                SELECT @restSection,name,unit,qty,price,work_price,0,id FROM dbo.positions WHERE id=@a;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing mixed rest copy.',1;
            SELECT CONVERT(int,@doc),CONVERT(int,@fixed),CONVERT(int,@rest),CONVERT(int,@a),CONVERT(int,@b),CONVERT(int,SCOPE_IDENTITY());
            """,conn,tx);
        Identity result;
        using(var reader=cmd.ExecuteReader())
        {
            if(!reader.Read())throw new InvalidDataException("Mixed fixture identity missing.");
            result=new(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2),reader.GetInt32(3),reader.GetInt32(4),reader.GetInt32(5));
            if(reader.Read()||reader.NextResult())throw new InvalidDataException("Ambiguous fixture identity.");
        }
        // Only this distinct profile has a populated independent price for the
        // actual clear/Undo/Redo gesture. Never seed after admission or reuse a consumed DB.
        if(addressedPurchase)
        {
            using var seed=new SqlCommand("""
                UPDATE p SET purchase_price=7.25 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id=@doc AND p.[order]=31 AND p.name=N'Row 31' AND p.purchase_price IS NULL
                    AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                    AND NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id OR c.stage_src=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id);
                IF @@ROWCOUNT<>1 THROW 51007,'Missing pristine addressed price for own clear/undo',1;
                """,conn,tx);
            seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=result.Document;
            seed.ExecuteNonQuery();
        }
        // Identical lookup-key support to the reviewed native installation. Never add keys after launch.
        SqlCatalogPurchaseIndexes.Ensure(conn,tx);
        using var indexes=new SqlCommand(SqlRuntimeInstaller.LegalIndexDdl,conn,tx);indexes.ExecuteNonQuery();
        return result;
    }
}
