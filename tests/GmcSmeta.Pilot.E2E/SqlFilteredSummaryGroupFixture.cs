using System.Data;
using Microsoft.Data.SqlClient;

// The existing strict provisioner calls this once, inside the nonce-owned
// transaction before the journal/protocol guards exist. No post-install DML.
internal static class SqlFilteredSummaryGroupFixture
{
    internal const string Profile="strict-filtered-summary-work-v3";

    internal static void Seed(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("""
            IF OBJECT_ID(N'dbo.gmc_write_protocol') IS NOT NULL OR OBJECT_ID(N'dbo.gmc_write_operations') IS NOT NULL
                THROW 51007,'Filtered Summary fixture must be seeded before protocol installation.',1;
            DECLARE @doc bigint=(SELECT id FROM dbo.contracts WHERE number=N'R66 isolated draft 0'
                AND kind=N'kp' AND locked=0 AND stage_of IS NULL AND base_contract_id IS NULL AND company_id IS NULL AND agreement_id IS NULL);
            IF @doc IS NULL OR (SELECT COUNT(*) FROM dbo.systems WHERE contract_id=@doc)<>1 OR
                (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc)<>2500
                THROW 51007,'Expected pristine ordinary R66 draft 0.',1;
            IF NOT EXISTS(SELECT 1 FROM dbo.tags WHERE [key]=N'kp')
                INSERT dbo.tags([key],name,rules) VALUES(N'kp',N'Filtered group fixture',N'{"round_rows":true}');
            ELSE UPDATE dbo.tags SET rules=N'{"round_rows":true}' WHERE [key]=N'kp';
            UPDATE dbo.contracts SET form=N'kp',smr_mode=N'pos',vat_rate=0 WHERE id=@doc;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact standalone owner',1;
            DECLARE @a bigint,@b bigint,@oldSystem bigint=(SELECT id FROM dbo.systems WHERE contract_id=@doc);
            IF @oldSystem IS NULL OR (SELECT COUNT(*) FROM dbo.positions p WHERE p.system_id=@oldSystem
                AND p.[order] BETWEEN 2491 AND 2498 AND p.name=N'Row '+CONVERT(nvarchar(16),p.[order])
                AND p.qty=2 AND p.price=17.5 AND p.purchase_price IS NULL AND p.work_price IS NULL
                AND p.work_sell IS NULL AND p.work_cost IS NULL AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                AND NOT EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines z WHERE z.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.positions z WHERE z.parent_id=p.id))<>8
                THROW 51007,'Missing exact pristine roots for filtered groups.',1;
            INSERT dbo.systems(contract_id,name,[order],parent_id,heading,source_num,stage_sys_src)
                VALUES(@doc,N'S01 filtered A',1,NULL,N'',N'',NULL);
            SET @a=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],parent_id,heading,source_num,stage_sys_src)
                VALUES(@doc,N'S01 filtered B',2,NULL,N'',N'',NULL);
            SET @b=CONVERT(bigint,SCOPE_IDENTITY());
            -- Search-only selector S01G123 gives A three of four and B two of
            -- four independent physical roots. The work rates start at SQL NULL;
            -- hidden roots have meaningful amounts, unlike all-zero placeholders.
            -- Move eight already seeded ordinary roots before installing
            -- any guard. Do not append rows beyond MaxLargeRows=2500: that
            -- would deliberately withhold the native supplier-absence proofs.
            -- Leave Row 2500, the existing R66 endpoint, untouched.
            UPDATE p SET system_id=v.system_id,name=v.name,unit=N'pcs',qty=v.qty,price=v.price,
                purchase_price=v.purchase_price,work_price=v.work_price,[order]=v.sequence
            FROM dbo.positions p JOIN (VALUES
                    (2491,@a,N'S01G123 A 1',1,5,2,1,0),
                    (2492,@a,N'S01G123 A 2',2,6,3,2,1),
                    (2493,@a,N'S01G123 A 3',3,7,4,3,2),
                    (2494,@a,N'S01 hidden A 4',4,8,5,4,3),
                    (2495,@b,N'S01 hidden B 1',1,8,4,2,0),
                    (2496,@b,N'S01G123 B 2',2,9,5,3,1),
                    (2497,@b,N'S01 hidden B 3',3,10,6,4,2),
                    (2498,@b,N'S01G123 B 4',4,11,7,5,3))
                v(oldOrder,system_id,name,qty,price,purchase_price,work_price,sequence) ON p.[order]=v.oldOrder
            WHERE p.system_id=@oldSystem AND p.name=N'Row '+CONVERT(nvarchar(16),v.oldOrder);
            IF @@ROWCOUNT<>8 OR (SELECT COUNT(*) FROM dbo.positions WHERE system_id=@oldSystem)<>2492 OR
                (SELECT COUNT(*) FROM dbo.positions WHERE system_id=@a)<>4 OR
                (SELECT COUNT(*) FROM dbo.positions WHERE system_id=@b)<>4 OR
                (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc)<>2500
                THROW 51007,'Incomplete or oversized filtered group seed.',1;
            """,conn,tx);
        cmd.ExecuteNonQuery();
    }
}
