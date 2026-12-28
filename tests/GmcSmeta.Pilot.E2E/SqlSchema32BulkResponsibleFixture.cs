using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Test-only, nonce-owned synthetic LocalDB profile. All business rows are seeded
// before guards; the already-installed typed procurement adapter is the only
// enabled writer. No test operation is submitted here.
internal static class SqlSchema32BulkResponsibleFixture
{
    internal const string Flag="GMC_S01_PROCUREMENT_RESPONSIBLE_FIXTURE";
    internal const string InvoiceFlag="GMC_S01_PROCUREMENT_BULK_INVOICE_FIXTURE";
    internal sealed record Seed(int Document,long Object,long[] Positions,long[] Procurements,bool Invoice);
    private static void Need(bool condition,string why)
    { if(!condition)throw new InvalidOperationException("RESPONSIBLE FIXTURE: "+why); }

    internal static Seed SeedBeforeGuards(SqlConnection conn,SqlTransaction tx,string nonce,bool invoice=false)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var sql=new SqlCommand("""
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                archived,form,works_start)
            VALUES(@object,N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by)
            VALUES(@obj,N'kp',@document,N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,
                N'',N'',0,N'',N'',0,N'',0,N'');
            DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
            VALUES(@doc,N'S1 ordinary procurement section',0,N'',N'');
            DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
            VALUES(@system,N'S1 zinc duct',10,20,0,0),(@system,N'S1 zinc pipe',15,30,0,1),
                (@system,N'S1 retained peer grille',5,40,0,2);
            INSERT dbo.procurement(position_id,source,stage,responsible,note,order_ref,invoice_ref,replacement)
              SELECT id,N'buy',N'plan',
                CASE [order] WHEN 0 THEN N' Old A ' WHEN 1 THEN N'Old B' ELSE N'Independent peer' END,
                N'S1 retained note',N'S1 retained order',
                CASE WHEN @invoice=1 THEN CASE [order] WHEN 0 THEN N' Old INV A ' WHEN 1 THEN N'Old INV B' ELSE N'Independent peer invoice' END
                    ELSE N'S1 retained invoice' END,N'S1 retained replacement'
              FROM dbo.positions WHERE system_id=@system;
            IF @@ROWCOUNT<>3 THROW 51007,'Missing exact responsible procurement seeds',1;
            SELECT @doc,@obj,p.id,pr.id FROM dbo.positions p JOIN dbo.procurement pr ON pr.position_id=p.id
             WHERE p.system_id=@system ORDER BY p.[order],p.id;
            """,conn,tx);
        sql.Parameters.Add("@invoice",SqlDbType.Bit).Value=invoice;
        sql.Parameters.Add("@object",SqlDbType.NVarChar,255).Value=(invoice?"S1 bulk invoice object ":"S1 bulk responsible object ")+nonce;
        sql.Parameters.Add("@document",SqlDbType.NVarChar,255).Value=(invoice?"S1 bulk invoice KP ":"S1 bulk responsible KP ")+nonce;
        using var r=sql.ExecuteReader();int document=0;long owner=0;var positions=new List<long>();var procurements=new List<long>();
        while(r.Read())
        {
            var next=SqlInteger.ReadInt64(r,0);var obj=SqlInteger.ReadInt64(r,1);
            if(document==0){document=checked((int)next);owner=obj;}
            Need(next==document&&obj==owner,"inconsistent exact owner");
            positions.Add(SqlInteger.ReadInt64(r,2));procurements.Add(SqlInteger.ReadInt64(r,3));
        }
        Need(document>0&&owner>0&&positions.Count==3&&positions.Distinct().Count()==3&&
            procurements.Distinct().Count()==3&&!r.NextResult(),"exact three seeds required");
        return new(document,owner,positions.ToArray(),procurements.ToArray(),invoice);
    }

    internal static string EnableAndVerify(SqlConnection conn,string nonce,Guid epoch,Seed seed)
    {
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var sql=new SqlCommand("""
                IF EXISTS(SELECT 1 FROM dbo.gmc_write_operations)
                    OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE enabled=1)
                    OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND epoch=@epoch)
                    OR NOT EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                       WHERE c.id=@doc AND o.id=@obj AND c.name=@title AND c.kind=N'kp' AND c.locked=0
                         AND c.company_id IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                         AND c.stage_of IS NULL AND o.archived=0)
                    THROW 51007,'Fresh independent responsible fixture required',1;
                UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE enabled=0 AND protocol_version=2 AND kind=@field;
                IF @@ROWCOUNT<>1 THROW 51007,'Existing procurement adapter required',1;
                """,conn,tx);
            sql.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=epoch;
            sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=seed.Document;
            sql.Parameters.Add("@obj",SqlDbType.BigInt).Value=seed.Object;
            sql.Parameters.Add("@title",SqlDbType.NVarChar,255).Value=(seed.Invoice?"S1 bulk invoice KP ":"S1 bulk responsible KP ")+nonce;
            sql.Parameters.Add("@field",SqlDbType.NVarChar,64).Value=SqlProcurementFieldCommand.FixtureKind;
            sql.ExecuteNonQuery();tx.Commit();
        }
        var basis=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(conn.ConnectionString,nonce,seed.Document).GetAwaiter().GetResult();
        Need(basis.ContractId==seed.Document&&basis.WriteScope&&basis.ProjectionAdmitted&&!basis.Cursor.IsPartial&&
            basis.Cursor.ProtocolEpoch==epoch&&basis.ReviewedRows is null&&basis.Snapshot.Rows.Count==3,"exact native writable Buy snapshot");
        var expected=seed.Invoice?new[]{" Old INV A ","Old INV B","Independent peer invoice"}:
            new[]{" Old A ","Old B","Independent peer"};
        var field=seed.Invoice?SqlProcurementField.InvoiceRef:SqlProcurementField.Responsible;
        for(var i=0;i<3;i++)
        {
            var row=basis.Snapshot.Rows.Single(r=>r.PositionId==seed.Positions[i]);
            var original=basis.Originals[(row.PositionId,field)];
            Need(row is { Work:false,ParentPositionId:null,OutOfKp:false }&&row.ProcurementId==seed.Procurements[i]&&
                (seed.Invoice?row.InvoiceRef:row.Responsible)==expected[i]&&original.ProcurementId==row.ProcurementId&&
                original.LegalOwner is {Kind:"kp",Locked:false,BaseContractId:null,AgreementId:null,StageOf:null}&&
                original.Value.MatchesNative(expected[i]),"exact native responsible original/owner");
        }
        Console.WriteLine($"{(seed.Invoice?"INVOICE":"RESPONSIBLE")}_FIXTURE doc={seed.Document} object={seed.Object} rows={string.Join(",",seed.Positions)} procurements={string.Join(",",seed.Procurements)} nonce={nonce} epoch={epoch:D} journal=0");
        return seed.Invoice?"s01_bulk_invoice_fresh_reviewed_native_fixture":"s01_bulk_responsible_fresh_reviewed_native_fixture";
    }
}
