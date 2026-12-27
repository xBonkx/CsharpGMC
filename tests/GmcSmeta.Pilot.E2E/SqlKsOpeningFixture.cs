using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Separate test-only KS-2 fixture. Seed before the existing owned
/// journal/guard installer, in its fresh transaction; never repair or seed a
/// running protected database. Nothing in the regular small KS fixture changes.</summary>
internal static class SqlKsOpeningFixture
{
    internal const string Profile = "strict-ks-opening-v1";
    internal const string LinkedProfile = "strict-ks-linked-opening-v1";
    internal const string LinkedSystemsProfile = "strict-ks-linked-systems-opening-v1";
    internal const string LinkedFixedChildProfile = "strict-ks-linked-fixed-child-opening-v1";
    internal const string DocumentNumber = "S01-KS-OPENING-2500";
    internal sealed record Identity(int Document, long Agreement, long Draft, long Signed, int Roots, int? Overview, int? FixedChild);

    internal static Identity Seed(SqlConnection connection, SqlTransaction transaction, string nonce, bool linked = false, bool systems = false, bool fixedChild = false)
    {
        if (systems && !linked) throw new ArgumentException("Section allocation profile requires a linked legal owner.");
        if (fixedChild && (!linked || systems)) throw new ArgumentException("Fixed child profile requires the linked percent owner.");
        SqlWriteClientAdmission.RequireOwnedFixture(connection, transaction, nonce);
        using var seed = new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32')
                OR OBJECT_ID(N'dbo.gmc_write_operations') IS NOT NULL
                OR OBJECT_ID(N'dbo.gmc_write_protocol') IS NOT NULL
                OR OBJECT_ID(N'dbo.gmc_write_adapters') IS NOT NULL
                OR EXISTS(SELECT 1 FROM sys.triggers WHERE name LIKE N'gmc[_]v2[_]guard[_]%')
                OR EXISTS(SELECT 1 FROM dbo.contracts WHERE number=@number)
                THROW 51007,'Separate fresh/pre-guard KS opening fixture required.',1;

            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                archived,form,works_start)
                VALUES(@number,N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @object bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.agreements(object_id,number,subject)
                VALUES(@object,@number,N'Isolated KS opening fixture');
            DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                VALUES(@object,N'main',@number,N'',@number,N'24.12.2026',22,300,50,N'',N'',0,SYSUTCDATETIME(),
                N'sum',0,N'',N'',0,N'',N'',25,N'',0,N'',@agreement,N'');
            DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.agreement_migration_links(document_id,agreement_id) VALUES(@doc,@agreement);

            -- The linked run opens the DC's act from its main agreement overview.
            -- Leave the established ordinary fixture unchanged.
            DECLARE @overview int=NULL;
            IF @linked=1
            BEGIN
                SET @overview=CONVERT(int,@doc);
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,base_contract_id)
                    SELECT object_id,N'dop',@number+N'-DOP',ks_site_part,@number+N'-DOP',[date],vat_rate,0,transport_amount,
                        source_file,source_sheet,1,created_at,CASE WHEN @systems=1 THEN N'systems' ELSE N'percent' END,
                        CASE WHEN @systems=1 THEN 0 ELSE 7.5 END,note,kp_phase,stage_rest,form,m2_mode,
                        pnr_amount,transport_note,locked,locked_by,agreement_id,N'2',@overview
                    FROM dbo.contracts WHERE id=@overview;
                SET @doc=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreement_migration_links(document_id,agreement_id) VALUES(@doc,@agreement);
            END;

            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@doc,N'KS opening section A',0,N'',N'');
            DECLARE @a bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@doc,N'KS opening section B',1,N'',N'');
            DECLARE @b bigint=CONVERT(bigint,SCOPE_IDENTITY());
            WITH digits(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) d(n)),
            seq AS (SELECT TOP(1250) ROW_NUMBER() OVER(ORDER BY a.n,b.n,c.n,d.n) AS n
                FROM digits a CROSS JOIN digits b CROSS JOIN digits c CROSS JOIN digits d
                ORDER BY a.n,b.n,c.n,d.n)
            INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                SELECT v.system_id,CONCAT(N'KS opening ',v.label,N' ',n),N'шт',10,v.price,0,n
                FROM seq CROSS JOIN (VALUES(@a,N'A',17.5),(@b,N'B',25.25)) v(system_id,label,price);
            IF @@ROWCOUNT<>2500 THROW 51007,'Incomplete KS opening roots.',1;

            -- Normal stages have kind=kp (not main/dop). The legal annex,
            -- never the fixed child, owns the act lines. Use the same native
            -- source links as stage movement; copy only one unit of each ten.
            DECLARE @child int=NULL;
            IF @fixedChild=1
            BEGIN
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,stage_of,stage_no,stage_sum)
                    SELECT object_id,N'kp',N'KS opening fixed stage',N'',number,[date],vat_rate,0,0,
                        N'',N'',2,SYSUTCDATETIME(),smr_mode,smr_percent,N'',kp_phase,0,form,m2_mode,
                        0,N'',0,N'',agreement_id,N'',id,1,53437.50
                    FROM dbo.contracts WHERE id=@doc AND kind=N'dop' AND base_contract_id=@overview AND agreement_id=@agreement;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing fixed stage legal parent.',1;
                SET @child=CONVERT(int,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    SELECT @child,name,[order],heading,source_num,id FROM dbo.systems WHERE contract_id=@doc AND id IN (@a,@b);
                IF @@ROWCOUNT<>2 THROW 51007,'Missing fixed stage sections.',1;
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],stage_src)
                    SELECT s.id,p.name,p.unit,1,p.price,p.work_price,p.[order],p.id
                    FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.stage_sys_src
                    WHERE s.contract_id=@child AND p.parent_id IS NULL AND p.out_of_kp=0;
                IF @@ROWCOUNT<>2500 THROW 51007,'Missing fixed stage copies.',1;
            END;

            INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed,smr_amount,transport_amount,pnr_amount)
                VALUES(@doc,N'1','20261130','20261101','20261130',1,30,7,1);
            DECLARE @signed bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed,smr_amount,transport_amount,pnr_amount)
                VALUES(@doc,N'2','20261224','20261201','20261224',0,120,20,5);
            DECLARE @draft bigint=CONVERT(bigint,SCOPE_IDENTITY());

            IF @systems=1
            BEGIN
                -- Contract-wide SMR comes from the two native section amounts.
                -- Each act closes its own explicit (non-proportional) allocation.
                UPDATE dbo.systems SET smr_amount=CASE WHEN id=@a THEN 120.5 ELSE 379.5 END
                    WHERE contract_id=@doc AND id IN (@a,@b);
                IF @@ROWCOUNT<>2 THROW 51007,'Missing exact systems-opening sections.',1;
                UPDATE dbo.acts SET smr_by_system=1,section_amounts_json=CASE WHEN id=@draft
                    THEN CONCAT(N'{"smr":{"',@a,N'":75,"',@b,N'":45},"transport":{"',@a,N'":12,"',@b,N'":8}}')
                    ELSE CONCAT(N'{"smr":{"',@a,N'":19,"',@b,N'":11},"transport":{"',@a,N'":3,"',@b,N'":4}}') END
                    WHERE contract_id=@doc AND id IN (@signed,@draft);
                IF @@ROWCOUNT<>2 THROW 51007,'Missing exact systems-opening act headers.',1;
            END;

            INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                SELECT v.act,p.id,v.qty,p.price,0
                FROM dbo.positions p CROSS JOIN (VALUES(@signed,1),(@draft,2)) v(act,qty)
                WHERE p.system_id IN (@a,@b) AND p.parent_id IS NULL AND p.out_of_kp=0;
            IF @@ROWCOUNT<>5000 THROW 51007,'Incomplete native act rows.',1;
            SELECT CONVERT(int,@doc),@agreement,@draft,@signed,CONVERT(int,2500),@overview,@child;
            """, connection, transaction);
        seed.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = DocumentNumber;
        seed.Parameters.Add("@linked", SqlDbType.Bit).Value = linked;
        seed.Parameters.Add("@systems", SqlDbType.Bit).Value = systems;
        seed.Parameters.Add("@fixedChild", SqlDbType.Bit).Value = fixedChild;
        using var result=seed.ExecuteReader();
        if (!result.Read()) throw new InvalidOperationException("Missing KS opening fixture identity.");
        var identity=new Identity(result.GetInt32(0),SqlInteger.ReadInt64(result,1),
            SqlInteger.ReadInt64(result,2),SqlInteger.ReadInt64(result,3),result.GetInt32(4),result.IsDBNull(5)?null:result.GetInt32(5),
            result.IsDBNull(6)?null:result.GetInt32(6));
        if (identity.Document<=0 || identity.Agreement<=0 || identity.Draft<=0 || identity.Signed<=0 ||
            identity.Draft==identity.Signed || identity.Roots!=2500 || (linked ? identity.Overview is not > 0 || identity.Overview==identity.Document : identity.Overview is not null) ||
            (fixedChild ? identity.FixedChild is not > 0 || identity.FixedChild==identity.Document || identity.FixedChild==identity.Overview : identity.FixedChild is not null) ||
            result.Read() || result.NextResult())
            throw new InvalidOperationException("Ambiguous KS opening fixture identity.");
        return identity; // caller commits and installs the normal owned guards before publishing the manifest
    }
}
