using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// A1984: create an ordinary retired snapshot only in the unpublished,
// nonce-owned synthetic fixture. Same canonical KeepContract and exact
// fixture retirement as structural SeedRestore, no hand-authored JSON.
internal static class SqlSchema32RetiredTotalsPeerFixture
{
    internal static void SeedBeforeGuards(SqlConnection conn,SqlTransaction tx,string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        if(Environment.GetEnvironmentVariable("GMC_RETIRED_COMPANY_TOTALS_PEER")!="1" ||
            Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_NEW_NAME")!="1" ||
            Environment.GetEnvironmentVariable("GMC_S01_MATERIAL_SUPPLIER_COMPANY_ONLY")!="1" ||
            conn.Database!="GmcSmetaPilot_SqlConcur_"+nonce[..12])
            throw new InvalidOperationException("Exact dedicated A1984 seed profile required.");
        using var seed=new SqlCommand("""
            IF ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>1 OR OBJECT_ID(N'dbo.gmc_write_protocol',N'U') IS NOT NULL
              THROW 51007,'A1984: only the unpublished LocalDB fixture may seed an ordinary snapshot',1;
            IF EXISTS(SELECT 1 FROM dbo.objects WHERE name=@objectName)
                OR EXISTS(SELECT 1 FROM dbo.trash WHERE object_name=@objectName)
              THROW 51007,'A1984: separate peer fixture already exists',1;
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start)
            VALUES(@objectName,N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
            VALUES(@obj,N'kp',@docName,N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',NULL,NULL,N'');
            DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@doc,N'A1984 retired peer system',0,N'',N'');
            DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                VALUES(@sys,N'A1984 retired peer row',N'ea',3,20,0,0);
            SELECT @obj,@doc,@sys,CONVERT(bigint,SCOPE_IDENTITY());
            """,conn,tx);
        var objectName="S1 A1984 peer object "+nonce;
        var docName="S1 A1984 peer KP "+nonce;
        seed.Parameters.Add("@objectName",SqlDbType.NVarChar,120).Value=objectName;
        seed.Parameters.Add("@docName",SqlDbType.NVarChar,120).Value=docName;
        long obj,doc,sys,pos;
        using(var reader=seed.ExecuteReader())
        {
            if(!reader.Read())throw new InvalidOperationException("Missing exact A1984 peer fixture seed.");
            obj=SqlInteger.ReadInt64(reader,0);doc=SqlInteger.ReadInt64(reader,1);
            sys=SqlInteger.ReadInt64(reader,2);pos=SqlInteger.ReadInt64(reader,3);
            if(reader.Read()||reader.NextResult()||new[]{obj,doc,sys,pos}.Any(id=>id<=0))
                throw new InvalidOperationException("Ambiguous A1984 peer fixture.");
        }
        // Capture every native column through the normal trash envelope builder.
        var trash=SqlServerTrash.KeepContract(conn,tx,doc,expectedObjectId:obj);
        using var retire=new SqlCommand("""
            DELETE p FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE p.id=@pos AND s.id=@sys AND s.contract_id=@doc;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact A1984 peer row',1;
            DELETE dbo.systems WHERE id=@sys AND contract_id=@doc;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact A1984 peer system',1;
            DELETE dbo.contracts WHERE id=@doc AND object_id=@obj AND kind=N'kp' AND name=@docName;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact A1984 peer contract',1;
            DELETE dbo.objects WHERE id=@obj AND name=@objectName;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact A1984 peer object',1;
            """,conn,tx);
        retire.Parameters.Add("@obj",SqlDbType.BigInt).Value=obj;
        retire.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
        retire.Parameters.Add("@sys",SqlDbType.BigInt).Value=sys;
        retire.Parameters.Add("@pos",SqlDbType.BigInt).Value=pos;
        retire.Parameters.Add("@objectName",SqlDbType.NVarChar,120).Value=objectName;
        retire.Parameters.Add("@docName",SqlDbType.NVarChar,120).Value=docName;
        retire.ExecuteNonQuery();
        using var snapshot=SqlServerTrash.ReadStageRestoreRecord(conn,tx,trash);
        var envelope=snapshot.Document.RootElement;
        var exact=SqlServerTrash.ReadOrdinaryForgetRows(envelope,snapshot.Entry.Kind,snapshot.Entry.Rows);
        if(snapshot.Entry is not {Kind:"contract",Rows:1,StageOf:null,IsPairedEmptyDop:false} ||
            snapshot.Entry.ObjectName!=objectName || !exact.Documents.SequenceEqual(new[]{doc}) ||
            !exact.Systems.SequenceEqual(new[]{sys}) || !exact.Positions.SequenceEqual(new[]{pos}))
            throw new InvalidOperationException("Canonical peer snapshot lost the exact retired identities.");
        Console.WriteLine($"PASS A1984 peer fixture trash={trash} object={obj} doc={doc} system={sys} position={pos}");
    }

    // Exactly three already-registered default fixture kinds. The production
    // installer and runtime manifest stay unchanged; this is seed-only, under
    // the same exclusive protocol lease as EnableFixtureNotes.
    internal static void EnableReviewedPeerProfile(string cs,string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var kinds=new[]{SqlPurchasePriceKeyCommand.FixtureKind,SqlTotalsArticleCommand.FixtureKind,SqlTrashForgetCommand.FixtureKind};
        if(Environment.GetEnvironmentVariable("GMC_RETIRED_COMPANY_TOTALS_PEER")!="1" ||
            Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_NEW_NAME")!="1" ||
            Environment.GetEnvironmentVariable("GMC_S01_MATERIAL_SUPPLIER_COMPANY_ONLY")!="1" ||
            kinds.Any(kind=>!SqlWriteProtocolAdmission.Fixture32Kinds.Contains(kind,StringComparer.Ordinal)))
            throw new InvalidOperationException("Exact default fixture peer admission required.");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        if(conn.Database!="GmcSmetaPilot_SqlConcur_"+nonce[..12])throw new InvalidOperationException("Unexpected reviewed fixture database.");
        using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
        using var cmd=new SqlCommand("""
            IF ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>1 OR DB_NAME()<>@db OR
                NOT EXISTS(SELECT 1 FROM dbo.trash WHERE object_name=@peer)
              THROW 51007,'Missing exact A1984 reviewed fixture',1;
            """,conn,tx);
        SqlWriteProtocolAdmission.AppendRequireFixture32Schema(cmd);
        cmd.CommandText+="""
            UPDATE dbo.gmc_write_adapters SET enabled=1
                WHERE protocol_version=2 AND enabled=0 AND (
                    (kind COLLATE Latin1_General_100_BIN2=@numeric AND DATALENGTH(kind)=DATALENGTH(@numeric)) OR
                    (kind COLLATE Latin1_General_100_BIN2=@totals AND DATALENGTH(kind)=DATALENGTH(@totals)) OR
                    (kind COLLATE Latin1_General_100_BIN2=@trash AND DATALENGTH(kind)=DATALENGTH(@trash)));
            IF @@ROWCOUNT<>3 THROW 51007,'A1984 expected three installed disabled default kinds',1;
            """;
        cmd.Parameters.Add("@db",SqlDbType.NVarChar,128).Value="GmcSmetaPilot_SqlConcur_"+nonce[..12];
        cmd.Parameters.Add("@peer",SqlDbType.NVarChar,120).Value="S1 A1984 peer object "+nonce;
        cmd.Parameters.Add("@numeric",SqlDbType.NVarChar,64).Value=kinds[0];
        cmd.Parameters.Add("@totals",SqlDbType.NVarChar,64).Value=kinds[1];
        cmd.Parameters.Add("@trash",SqlDbType.NVarChar,64).Value=kinds[2];
        cmd.ExecuteNonQuery();tx.Commit();
        Console.WriteLine("PASS A1984 exact registered default numeric, Totals articles, trash Forget fixture profile");
    }
}
