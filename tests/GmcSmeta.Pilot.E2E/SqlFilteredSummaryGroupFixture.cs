using System.Data;
using Microsoft.Data.SqlClient;

// The existing strict provisioner calls this once, inside the nonce-owned
// transaction before the journal/protocol guards exist. No post-install DML.
internal static class SqlFilteredSummaryGroupFixture
{
    internal const string Profile="strict-filtered-summary-work-v1";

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
            DECLARE @a bigint,@b bigint;
            INSERT dbo.systems(contract_id,name,[order],parent_id,heading,source_num,stage_sys_src)
                VALUES(@doc,N'S01 filtered A',1,NULL,N'',N'',NULL);
            SET @a=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],parent_id,heading,source_num,stage_sys_src)
                VALUES(@doc,N'S01 filtered B',2,NULL,N'',N'',NULL);
            SET @b=CONVERT(bigint,SCOPE_IDENTITY());
            -- Search-only selector S01G123 gives A three of four and B two of
            -- four independent physical roots. The work rates start at SQL NULL;
            -- hidden roots have meaningful amounts, unlike all-zero placeholders.
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,work_price,work_sell,work_cost,[order])
                VALUES(@a,N'S01G123 A 1',N'pcs',1,5,2,1,NULL,NULL,0),
                      (@a,N'S01G123 A 2',N'pcs',2,6,3,2,NULL,NULL,1),
                      (@a,N'S01G123 A 3',N'pcs',3,7,4,3,NULL,NULL,2),
                      (@a,N'S01 hidden A 4',N'pcs',4,8,5,4,NULL,NULL,3),
                      (@b,N'S01 hidden B 1',N'pcs',1,8,4,2,NULL,NULL,0),
                      (@b,N'S01G123 B 2',N'pcs',2,9,5,3,NULL,NULL,1),
                      (@b,N'S01 hidden B 3',N'pcs',3,10,6,4,NULL,NULL,2),
                      (@b,N'S01G123 B 4',N'pcs',4,11,7,5,NULL,NULL,3);
            IF @@ROWCOUNT<>8 THROW 51007,'Incomplete filtered group seed',1;
            """,conn,tx);
        cmd.ExecuteNonQuery();
    }
}
