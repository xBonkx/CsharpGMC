using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Test-only, nonce-owned synthetic LocalDB profile. All business rows are seeded
// before guards; only the existing reviewed field adapter (and Excel adapter for
// the exact order/invoice sheet profile) is enabled. No operation is submitted here.
internal static class SqlSchema32BulkResponsibleFixture
{
    internal const string Flag="GMC_S01_PROCUREMENT_RESPONSIBLE_FIXTURE";
    internal const string InvoiceFlag="GMC_S01_PROCUREMENT_BULK_INVOICE_FIXTURE";
    internal const string OrderFlag="GMC_S01_PROCUREMENT_BULK_ORDER_FIXTURE";
    internal const string NoteFlag="GMC_S01_PROCUREMENT_BULK_NOTE_FIXTURE";
    internal const string ReplacementFlag="GMC_S01_PROCUREMENT_BULK_REPLACEMENT_FIXTURE";
    internal const string SheetPairFlag="GMC_S01_PROCUREMENT_ORDER_INVOICE_SHEET_FIXTURE";
    internal const string SheetSamePairFlag="GMC_S01_PROCUREMENT_ORDER_INVOICE_SAME_SHEET_FIXTURE";
    internal const string SheetDuePairFlag="GMC_S01_PROCUREMENT_DUE_INVOICE_SHEET_FIXTURE";
    internal const string SheetNotePairFlag="GMC_S01_PROCUREMENT_NOTE_INVOICE_SHEET_FIXTURE";
    internal const string SheetCostPairFlag="GMC_S01_PROCUREMENT_COST_INVOICE_SHEET_FIXTURE";
    internal sealed record Seed(int Document,long Object,long[] Positions,long[] Procurements,SqlProcurementField Field,bool SheetPair,bool SameSet);
    private static string Kind(SqlProcurementField field)=>field switch
    {
        SqlProcurementField.Responsible=>"responsible",SqlProcurementField.InvoiceRef=>"invoice",
        SqlProcurementField.OrderRef=>"order",SqlProcurementField.Note=>"note",SqlProcurementField.Replacement=>"replacement",_=>throw new ArgumentOutOfRangeException(nameof(field))
    };
    private static string SheetKind(SqlProcurementField field,bool sameSet)=>field==SqlProcurementField.DueDate?
        "due-invoice-sheet":field==SqlProcurementField.FactCost?"cost-invoice-sheet":field==SqlProcurementField.Note?"note-invoice-sheet":sameSet?"order-invoice-same-sheet":"order-invoice-sheet";
    private static void Need(bool condition,string why)
    { if(!condition)throw new InvalidOperationException("RESPONSIBLE FIXTURE: "+why); }

    internal static Seed SeedBeforeGuards(SqlConnection conn,SqlTransaction tx,string nonce,SqlProcurementField field=SqlProcurementField.Responsible,bool sheetPair=false,bool sameSet=false)
    {
        Need((!sheetPair||field is SqlProcurementField.OrderRef or SqlProcurementField.DueDate or SqlProcurementField.Note or SqlProcurementField.FactCost)&&
             (!sameSet||sheetPair&&field==SqlProcurementField.OrderRef),"exact reviewed sheet pair profile");
        var kind=sheetPair?SheetKind(field,sameSet):Kind(field);var count=sheetPair?4:3;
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
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order],purchase_price)
            VALUES(@system,N'S1 zinc duct',10,20,0,0,NULL),(@system,N'S1 zinc pipe',15,30,0,1,CASE WHEN @cost=1 THEN CONVERT(float,88.25) ELSE NULL END),
                (@system,CASE WHEN @sheet=1 THEN N'S1 paired grille' ELSE N'S1 retained peer grille' END,5,40,0,2,NULL);
            IF @sheet=1 INSERT dbo.positions(system_id,name,qty,price,work_price,[order],purchase_price)
                VALUES(@system,N'S1 retained peer valve',2,45,0,3,CASE WHEN @cost=1 THEN CONVERT(float,91.25) ELSE NULL END);
            INSERT dbo.procurement(position_id,source,stage,responsible,note,order_ref,invoice_ref,replacement,paid_date,due_date,cost_price)
              SELECT id,N'buy',CASE WHEN @sheet=1 OR @order=1 THEN CASE [order] WHEN 1 THEN N'paid' WHEN 2 THEN N'skip' WHEN 3 THEN N'ordered' ELSE N'plan' END ELSE N'plan' END,
                CASE [order] WHEN 0 THEN N' Old A ' WHEN 1 THEN N'Old B' ELSE N'Independent peer' END,
                CASE WHEN @sheet=1 AND [order]=3 THEN N'S1 peer initial note'
                    WHEN @sheet=1 AND @note=1 THEN CASE [order] WHEN 1 THEN N'S1-MANUAL-NOTE-B'+NCHAR(13)+NCHAR(10)+N'line B' ELSE N'' END
                    WHEN @note=1 THEN CASE [order]
                    WHEN 0 THEN N' Old NOTE A '+NCHAR(10)+N'line A '+NCHAR(13)+NCHAR(10)+N' tail A '
                    WHEN 1 THEN N'Old NOTE B'+NCHAR(13)+NCHAR(10)+N'line B'
                    ELSE N'Independent peer note'+NCHAR(13)+NCHAR(10)+N'retained line' END
                    WHEN @replacement=1 THEN CASE [order] WHEN 0 THEN N'Retained note A'+NCHAR(10)+N'source'
                      WHEN 1 THEN N'Retained note B'+NCHAR(13)+NCHAR(10)+N'source' ELSE N'Retained peer note' END ELSE N'S1 retained note' END,
                CASE WHEN @sheet=1 THEN CASE [order] WHEN 1 THEN N'S1-MANUAL-ORDER-B' WHEN 3 THEN N'S1-PEER-ORDER' ELSE N'' END
                    WHEN @order=1 THEN CASE [order] WHEN 0 THEN N' Old ORD A ' WHEN 1 THEN N'Old ORD B' ELSE N'Independent peer order' END
                    ELSE N'S1 retained order' END,
                CASE WHEN @sheet=1 THEN CASE [order] WHEN 0 THEN CASE WHEN @same=1 THEN N'' ELSE N'S1-MANUAL-INVOICE-A' END
                    WHEN 1 THEN CASE WHEN @same=1 THEN N'S1-MANUAL-INVOICE-B' ELSE N'' END WHEN 3 THEN N'S1-PEER-INVOICE' ELSE N'' END
                    WHEN @invoice=1 THEN CASE [order] WHEN 0 THEN N' Old INV A ' WHEN 1 THEN N'Old INV B' ELSE N'Independent peer invoice' END
                    ELSE N'S1 retained invoice' END,
                CASE WHEN @replacement=1 THEN CASE [order]
                    WHEN 0 THEN N' Old REPL A '+NCHAR(10)+N'line A '+NCHAR(13)+NCHAR(10)+N' tail A '
                    WHEN 1 THEN N'Old REPL B'+NCHAR(13)+NCHAR(10)+N'line B'
                    ELSE N'Independent peer replacement'+NCHAR(13)+NCHAR(10)+N'retained line' END ELSE N'S1 retained replacement' END,
                CASE WHEN (@order=1 OR @sheet=1) AND [order]=1 THEN CONVERT(date,'20261224',112) ELSE NULL END,
                CASE WHEN @due=1 THEN CASE [order] WHEN 1 THEN CONVERT(date,'20261224',112) WHEN 3 THEN CONVERT(date,'20270215',112) ELSE NULL END ELSE NULL END,
                CASE WHEN @cost=1 THEN CASE [order] WHEN 1 THEN CONVERT(float,0) WHEN 3 THEN CONVERT(float,19.75) ELSE NULL END ELSE NULL END
              FROM dbo.positions WHERE system_id=@system;
            IF @@ROWCOUNT<>@count THROW 51007,'Missing exact procurement seeds',1;
            SELECT @doc,@obj,p.id,pr.id FROM dbo.positions p JOIN dbo.procurement pr ON pr.position_id=p.id
             WHERE p.system_id=@system ORDER BY p.[order],p.id;
            """,conn,tx);
        sql.Parameters.Add("@invoice",SqlDbType.Bit).Value=field==SqlProcurementField.InvoiceRef;
        sql.Parameters.Add("@order",SqlDbType.Bit).Value=field==SqlProcurementField.OrderRef;
        sql.Parameters.Add("@note",SqlDbType.Bit).Value=field==SqlProcurementField.Note;
        sql.Parameters.Add("@replacement",SqlDbType.Bit).Value=field==SqlProcurementField.Replacement;
        sql.Parameters.Add("@sheet",SqlDbType.Bit).Value=sheetPair;
        sql.Parameters.Add("@same",SqlDbType.Bit).Value=sameSet;
        sql.Parameters.Add("@due",SqlDbType.Bit).Value=field==SqlProcurementField.DueDate;
        sql.Parameters.Add("@cost",SqlDbType.Bit).Value=field==SqlProcurementField.FactCost;
        sql.Parameters.Add("@count",SqlDbType.Int).Value=count;
        sql.Parameters.Add("@object",SqlDbType.NVarChar,255).Value=$"S1 bulk {kind} object "+nonce;
        sql.Parameters.Add("@document",SqlDbType.NVarChar,255).Value=$"S1 bulk {kind} KP "+nonce;
        using var r=sql.ExecuteReader();int document=0;long owner=0;var positions=new List<long>();var procurements=new List<long>();
        while(r.Read())
        {
            var next=SqlInteger.ReadInt64(r,0);var obj=SqlInteger.ReadInt64(r,1);
            if(document==0){document=checked((int)next);owner=obj;}
            Need(next==document&&obj==owner,"inconsistent exact owner");
            positions.Add(SqlInteger.ReadInt64(r,2));procurements.Add(SqlInteger.ReadInt64(r,3));
        }
        Need(document>0&&owner>0&&positions.Count==count&&positions.Distinct().Count()==count&&
            procurements.Distinct().Count()==count&&!r.NextResult(),"exact seed count required");
        return new(document,owner,positions.ToArray(),procurements.ToArray(),field,sheetPair,sameSet);
    }

    internal static string EnableAndVerify(SqlConnection conn,string nonce,Guid epoch,Seed seed)
    {
        var kind=seed.SheetPair?SheetKind(seed.Field,seed.SameSet):Kind(seed.Field);var count=seed.SheetPair?4:3;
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
                UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE enabled=0 AND protocol_version=2
                    AND (kind=@field OR (@sheet=1 AND kind=@sheetKind));
                IF @@ROWCOUNT<>@adapterCount THROW 51007,'Existing exact procurement adapters required',1;
                """,conn,tx);
            sql.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=epoch;
            sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=seed.Document;
            sql.Parameters.Add("@obj",SqlDbType.BigInt).Value=seed.Object;
            sql.Parameters.Add("@title",SqlDbType.NVarChar,255).Value=$"S1 bulk {kind} KP "+nonce;
            sql.Parameters.Add("@field",SqlDbType.NVarChar,64).Value=SqlProcurementFieldCommand.FixtureKind;
            sql.Parameters.Add("@sheet",SqlDbType.Bit).Value=seed.SheetPair;
            sql.Parameters.Add("@sheetKind",SqlDbType.NVarChar,64).Value=SqlServerProcurement.OwnedSheetInvoiceWrite.FixtureKind;
            sql.Parameters.Add("@adapterCount",SqlDbType.Int).Value=seed.SheetPair?2:1;
            sql.ExecuteNonQuery();tx.Commit();
        }
        var basis=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(conn.ConnectionString,nonce,seed.Document).GetAwaiter().GetResult();
        Need(basis.ContractId==seed.Document&&basis.WriteScope&&basis.ProjectionAdmitted&&!basis.Cursor.IsPartial&&
            basis.Cursor.ProtocolEpoch==epoch&&basis.ReviewedRows is null&&basis.Snapshot.Rows.Count==count,"exact native writable Buy snapshot");
        var expected=seed.SheetPair&&seed.Field==SqlProcurementField.Note?new[]{"","S1-MANUAL-NOTE-B\r\nline B","","S1 peer initial note"}:
            seed.SheetPair?new[]{"","S1-MANUAL-ORDER-B","","S1-PEER-ORDER"}:seed.Field switch
        {
            SqlProcurementField.InvoiceRef=>new[]{" Old INV A ","Old INV B","Independent peer invoice"},
            SqlProcurementField.OrderRef=>new[]{" Old ORD A ","Old ORD B","Independent peer order"},
            SqlProcurementField.Note=>new[]{" Old NOTE A \nline A \r\n tail A ","Old NOTE B\r\nline B","Independent peer note\r\nretained line"},
            SqlProcurementField.Replacement=>new[]{" Old REPL A \nline A \r\n tail A ","Old REPL B\r\nline B","Independent peer replacement\r\nretained line"},
            _=>new[]{" Old A ","Old B","Independent peer"}
        };
        var stages=seed.SheetPair?new[]{"plan","paid","skip","ordered"}:
            seed.Field==SqlProcurementField.OrderRef?new[]{"plan","paid","skip"}:new[]{"plan","plan","plan"};
        string[] sheetInvoices=seed.SameSet?["","S1-MANUAL-INVOICE-B","","S1-PEER-INVOICE"]:["S1-MANUAL-INVOICE-A","","","S1-PEER-INVOICE"];
        var field=seed.Field;
        DateTime?[] sheetDates=[null,new DateTime(2026,12,24),null,new DateTime(2027,2,15)];
        decimal?[] sheetCosts=[null,0m,null,19.75m];
        for(var i=0;i<count;i++)
        {
            var row=basis.Snapshot.Rows.Single(r=>r.PositionId==seed.Positions[i]);
            var original=basis.Originals[(row.PositionId,field)];
            Need(row is { Work:false,ParentPositionId:null,OutOfKp:false }&&row.ProcurementId==seed.Procurements[i]&&
                (field==SqlProcurementField.FactCost?row.CostPrice==sheetCosts[i]:field==SqlProcurementField.DueDate?row.DueDate==sheetDates[i]:
                    (field switch {SqlProcurementField.InvoiceRef=>row.InvoiceRef,SqlProcurementField.OrderRef=>row.OrderRef,SqlProcurementField.Note=>row.Note,SqlProcurementField.Replacement=>row.Replacement,_=>row.Responsible})==expected[i])&&
                row.Stage==stages[i]&&(field!=SqlProcurementField.OrderRef||
                    original.Companion?.MatchesNative(stages[i])==true)&&original.ProcurementId==row.ProcurementId&&
                original.LegalOwner is {Kind:"kp",Locked:false,BaseContractId:null,AgreementId:null,StageOf:null}&&
                original.Value.MatchesNative(field==SqlProcurementField.FactCost?(object?)(double?)sheetCosts[i]:field==SqlProcurementField.DueDate?(object?)sheetDates[i]:expected[i]),"exact native original/owner");
            if(seed.SheetPair)
            {
                var invoice=basis.Originals[(row.PositionId,SqlProcurementField.InvoiceRef)];
                Need(row.InvoiceRef==sheetInvoices[i]&&invoice.ProcurementId==row.ProcurementId&&
                    invoice.Value.MatchesNative(sheetInvoices[i]),"exact invoice-only/paired preimage");
            }
        }
        Console.WriteLine($"{kind.ToUpperInvariant()}_FIXTURE doc={seed.Document} object={seed.Object} rows={string.Join(",",seed.Positions)} procurements={string.Join(",",seed.Procurements)} nonce={nonce} epoch={epoch:D} journal=0");
        return $"s01_bulk_{kind}_fresh_reviewed_native_fixture";
    }
}
