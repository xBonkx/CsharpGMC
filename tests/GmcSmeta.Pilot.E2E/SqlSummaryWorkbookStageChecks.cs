using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class SqlSummaryWorkbookStageChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_S01_STAGED_SUMMARY_WORKBOOK_FIXTURE") == "1";
    internal sealed record LegalSeed(long Contract,long Object,long? Agreement,long? Company,string Kind,long Root,long PeerObject,long PeerAgreement,long PeerContract,long PeerRoot);
    internal sealed record Seed(long Contract, long A, long B, long SupplierA, long SupplierB,LegalSeed? Legal);
    private sealed record LegalNative(string Name,string Unit,long Catalog,string CatalogKey,SqlWriteValue[] Transport,
        Dictionary<string,long> Catalogs,SqlWriteValue[] Unchanged);
    private sealed record Draft(SqlMixedCellWriteCommand Outer, SqlSummaryWorkbookPart[] Parts);
    private sealed record Position(string Name, string Unit, double Qty, double Price, double? Purchase,
        long? Catalog, string? CatalogKey, string? Formulas, int Order);
    private sealed record Procurement(long Id, long? SupplierId, string? Name, DateTime UpdatedAt, string UpdatedBy);
    private sealed record Native(Dictionary<long,Position> Positions, Dictionary<long,Procurement> Purchases,
        SqlWriteValue[] Transport, Dictionary<string,long> Catalogs, Dictionary<string,long> Suppliers);

    private const string A = "QA workbook identity A", B = "QA workbook identity B";
    private const string SA = "QA workbook supplier A", SB = "QA workbook supplier B";
    private const string Unit = "шт";
    private static string NewA(string nonce) => "QA workbook changed A " + nonce[..8];
    private static string NewB(string nonce) => "QA workbook changed B " + nonce[..8];
    private static string Supplier(string nonce) => "QA workbook new supplier " + nonce[..8];
    private static string LinkedName(string nonce) => "QA workbook same root " + nonce[..8];
    private static string LinkedSupplier(string nonce) => "QA workbook same root supplier " + nonce[..8];
    private static string GroupedName(string nonce,bool second) => "QA workbook grouped " +(second?"B ":"A ")+nonce[..8];
    private static string GroupedSupplier(string nonce) => "QA workbook grouped supplier " + nonce[..8];
    private static string RetainedName(string nonce,bool clear) =>
        "QA workbook retained "+(clear?"clear ":"rename ")+nonce[..8];
    private static string RetainedOldSupplier(string nonce) => "QA workbook retained before " + nonce[..8];
    private static string RetainedNewSupplier(string nonce) => "QA workbook retained after " + nonce[..8];
    private const string LegalName = "QA workbook legal active root";
    private static string LegalChanged(string nonce) => "QA workbook legal new catalog " + nonce[..8];

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            Console.Error.WriteLine("Staged workbook assertion: "+message);
            throw new InvalidOperationException(message);
        }
    }

    internal static Seed SeedBeforeGuards(SqlConnection conn, SqlTransaction tx, string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        var legalProfile=Environment.GetEnvironmentVariable("GMC_S01_STAGED_LEGAL_TRANSPORT_FIXTURE")=="1";
        var companyProfile=Environment.GetEnvironmentVariable("GMC_S01_STAGED_COMPANY_TRANSPORT_FIXTURE")=="1";
        Check(!(legalProfile && companyProfile),"Choose one independent direct legal/company transport fixture.");
        var legal=legalProfile || companyProfile ? SeedLegalBeforeGuards(conn,tx,companyProfile):null;
        using var seed = new SqlCommand("""
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                archived,form,works_start)
            VALUES(N'QA staged workbook object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @object bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,transport_cost,locked,locked_by)
            VALUES(@object,N'kp',N'QA staged workbook',N'',N'QA-STAGED',N'24.12.2026',22,0,20.125,N'',N'',1,
                SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'',N'',0,N'old calculator ',10.25,0,N'');
            DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
            VALUES(@doc,N'QA workbook native roots',1,N'',N'');
            DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.catalog_items([key],name,unit) VALUES(@keyA,@a,@unit);
            DECLARE @catA bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.catalog_items([key],name,unit) VALUES(@keyB,@b,@unit);
            DECLARE @catB bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,[order],catalog_item_id)
            VALUES(@sys,@a,@unit,2.25,11.125,7.25,20,@catA);
            DECLARE @aId bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,[order],catalog_item_id)
            VALUES(@sys,@b,@unit,3.5,12.25,8.5,10,@catB);
            DECLARE @bId bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,[order])
            VALUES(@sys,@sa,@unit,4.25,13.25,9.25,30);
            DECLARE @saId bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,[order])
            VALUES(@sys,@sb,@unit,5.5,14.125,10.5,40);
            SELECT @doc,@aId,@bId,@saId,CONVERT(bigint,SCOPE_IDENTITY());
            """, conn, tx);
        seed.Parameters.Add("@a", SqlDbType.NVarChar, 255).Value = A;
        seed.Parameters.Add("@b", SqlDbType.NVarChar, 255).Value = B;
        seed.Parameters.Add("@sa", SqlDbType.NVarChar, 255).Value = SA;
        seed.Parameters.Add("@sb", SqlDbType.NVarChar, 255).Value = SB;
        seed.Parameters.Add("@unit", SqlDbType.NVarChar, 32).Value = Unit;
        seed.Parameters.Add("@keyA", SqlDbType.NVarChar, 600).Value = Catalog.Key(A, Unit);
        seed.Parameters.Add("@keyB", SqlDbType.NVarChar, 600).Value = Catalog.Key(B, Unit);
        using var reader = seed.ExecuteReader();
        Check(reader.Read(), "Missing workbook fixture seed.");
        var result = new Seed(reader.GetInt64(0),reader.GetInt64(1),reader.GetInt64(2),reader.GetInt64(3),reader.GetInt64(4),legal);
        Check(!reader.Read() && !reader.NextResult() && result.A < result.B && result.SupplierA < result.SupplierB,
            "Ambiguous workbook fixture selection.");
        return result;
    }

    private static LegalSeed SeedLegalBeforeGuards(SqlConnection conn,SqlTransaction tx,bool company)
    {
        // One independent editable MAIN or company KP with no acts/stages,
        // one foreign signed MAIN. Seed before native guards are installed.
        using var cmd=new SqlCommand("""
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start)
            VALUES(N'QA legal workbook object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @agreement bigint=NULL,@companyId bigint=NULL;
            IF @company=1
            BEGIN
                INSERT dbo.companies(name,vat_rate) VALUES(N'QA isolated company KP owner',22);
                SET @companyId=CONVERT(bigint,SCOPE_IDENTITY());
            END
            ELSE
            BEGIN
                INSERT dbo.agreements(object_id,number) VALUES(@obj,N'QA-LEGAL-WORKBOOK');
                SET @agreement=CONVERT(bigint,SCOPE_IDENTITY());
            END;
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,transport_cost,locked,locked_by,agreement_id,annex_number,company_id)
            VALUES(@obj,CASE WHEN @company=1 THEN N'kp' ELSE N'main' END,CASE WHEN @company=1 THEN N'QA company workbook KP' ELSE N'QA legal workbook MAIN' END,N'',CASE WHEN @company=1 THEN N'QA-COMPANY-WORKBOOK' ELSE N'QA-LEGAL-WORKBOOK' END,N'24.12.2026',22,0,20.125,N'',N'',0,
                SYSUTCDATETIME(),N'sum',0,N'',CASE WHEN @company=1 THEN N'volumes' ELSE N'' END,0,N'',N'',0,N'old legal calculator',10.25,0,N'',@agreement,N'',@companyId);
            DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@doc,N'QA legal active system',0,N'',N'');
            DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.catalog_items([key],name,unit) VALUES(@key,@name,@unit);
            DECLARE @catalog bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,[order],catalog_item_id)
            VALUES(@sys,@name,@unit,5.25,13.125,7.25,0,@catalog);
            DECLARE @root bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start)
            VALUES(N'QA legal workbook protected object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @peerObj bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.agreements(object_id,number) VALUES(@peerObj,N'QA-PROTECTED-WORKBOOK');
            DECLARE @peerAgreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,transport_cost,locked,locked_by,agreement_id,annex_number)
            VALUES(@peerObj,N'main',N'QA protected signed MAIN',N'',N'QA-PROTECTED-WORKBOOK',N'24.12.2026',22,2.25,15.5,N'',N'',0,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',1.25,N'protected calc',6.25,1,N'QA signed owner',@peerAgreement,N'');
            DECLARE @peerDoc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@peerDoc,N'QA protected system',0,N'',N'');
            DECLARE @peerSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,[order]) VALUES(@peerSys,N'QA protected root',@unit,4.5,23.75,8.5,0);
            DECLARE @peerRoot bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed,smr_amount,transport_amount,pnr_amount)
            VALUES(@peerDoc,N'1','20261214','20261201','20261214',1,2.25,15.5,1.25);
            DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@act,@peerRoot,1.5,23.75,0);
            SELECT @doc,@obj,@agreement,@companyId,@root,@peerObj,@peerAgreement,@peerDoc,@peerRoot;
            """,conn,tx);
        cmd.Parameters.Add("@company",SqlDbType.Bit).Value=company;
        cmd.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=LegalName;
        cmd.Parameters.Add("@unit",SqlDbType.NVarChar,32).Value=Unit;
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=Catalog.Key(LegalName,Unit);
        using var reader=cmd.ExecuteReader();
        Check(reader.Read(),"Missing staged legal seed.");
        long? OptionalId(int ordinal)=>reader.IsDBNull(ordinal)?null:reader.GetInt64(ordinal);
        var seed=new LegalSeed(reader.GetInt64(0),reader.GetInt64(1),OptionalId(2),OptionalId(3),company?"kp":"main",
            reader.GetInt64(4),reader.GetInt64(5),reader.GetInt64(6),reader.GetInt64(7),reader.GetInt64(8));
        Check(!reader.Read() && !reader.NextResult() && seed.Contract!=seed.PeerContract &&
            (company?seed.Company is >0 && seed.Agreement is null:seed.Agreement is >0 && seed.Company is null),
            "Ambiguous staged legal/company seed.");
        return seed;
    }

    private static T Snapshot<T>(string cs, string nonce, Func<SqlConnection,SqlTransaction,CancellationToken,T> read) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,read,default).GetAwaiter().GetResult();

    private static Native ReadNative(string cs,string nonce,Seed seed) => Snapshot(cs,nonce,(conn,tx,ct)=>
    {
        using var cmd = new SqlCommand("""
            SELECT p.id,p.name,p.unit,p.qty,p.price,p.purchase_price,p.catalog_item_id,i.[key],p.formulas,p.[order]
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id LEFT JOIN dbo.catalog_items i ON i.id=p.catalog_item_id
            WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT q.position_id,q.id,s.id,s.name,q.updated_at,q.updated_by
            FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.suppliers s ON s.id=q.supplier_id WHERE sy.contract_id=@doc ORDER BY p.id,q.id;
            SELECT transport_cost,transport_amount,transport_note FROM dbo.contracts WHERE id=@doc;
            SELECT [key],id FROM dbo.catalog_items WHERE [key] IN(@oldA,@oldB,@newA,@newB,@linkedKey,@retainedKey,@clearKey,@groupA,@groupB) ORDER BY id;
            SELECT name,id FROM dbo.suppliers WHERE name IN(@supplier,@linkedSupplier,@retainedOld,@retainedNew,@groupSupplier) ORDER BY id;
            """,conn,tx);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=seed.Contract;
        void Key(string arg,string value)=>cmd.Parameters.Add(arg,SqlDbType.NVarChar,600).Value=value;
        Key("@oldA",Catalog.Key(A,Unit));Key("@oldB",Catalog.Key(B,Unit));
        Key("@newA",Catalog.Key(NewA(nonce),"м"));Key("@newB",Catalog.Key(NewB(nonce),Unit));
        Key("@supplier",Supplier(nonce));Key("@linkedKey",Catalog.Key(LinkedName(nonce),Unit));
        Key("@linkedSupplier",LinkedSupplier(nonce));
        Key("@groupA",Catalog.Key(GroupedName(nonce,false),Unit));Key("@groupB",Catalog.Key(GroupedName(nonce,true),Unit));
        Key("@groupSupplier",GroupedSupplier(nonce));
        Key("@retainedKey",Catalog.Key(RetainedName(nonce,false),Unit));
        Key("@clearKey",Catalog.Key(RetainedName(nonce,true),Unit));
        Key("@retainedOld",RetainedOldSupplier(nonce));Key("@retainedNew",RetainedNewSupplier(nonce));
        using var reader=cmd.ExecuteReader();
        long? Id(int i)=>reader.IsDBNull(i)?null:reader.GetInt64(i);
        string? Text(int i)=>reader.IsDBNull(i)?null:reader.GetString(i);
        double? Number(int i)=>reader.IsDBNull(i)?null:reader.GetDouble(i);
        var positions=new Dictionary<long,Position>();
        while(reader.Read()) positions.Add(reader.GetInt64(0),new(reader.GetString(1),reader.GetString(2),
            reader.GetDouble(3),reader.GetDouble(4),Number(5),Id(6),Text(7),Text(8),reader.GetInt32(9)));
        Check(positions.Keys.ToHashSet().SetEquals([seed.A,seed.B,seed.SupplierA,seed.SupplierB]) && reader.NextResult(),
            "Native workbook owner differs from the seed.");
        var purchases=new Dictionary<long,Procurement>();
        while(reader.Read()) purchases.Add(reader.GetInt64(0),new(reader.GetInt64(1),Id(2),Text(3),
            reader.GetDateTime(4),reader.GetString(5)));
        Check(reader.NextResult() && reader.Read() && reader.FieldCount==3,"Missing native transport.");
        var transport=Enumerable.Range(0,reader.FieldCount).Select(i=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray();
        Check(!reader.Read() && reader.NextResult(),"Ambiguous native transport.");
        var catalogs=new Dictionary<string,long>(StringComparer.Ordinal);
        while(reader.Read()) catalogs.Add(reader.GetString(0),reader.GetInt64(1));
        Check(reader.NextResult(),"Missing supplier directory result.");
        var suppliers=new Dictionary<string,long>(StringComparer.Ordinal);
        while(reader.Read()) suppliers.Add(reader.GetString(0),reader.GetInt64(1));
        Check(!reader.NextResult(),"Unexpected native workbook result.");
        return new Native(positions,purchases,transport,catalogs,suppliers);
    });

    private static LegalNative ReadLegalNative(string cs,string nonce,LegalSeed seed) => Snapshot(cs,nonce,(conn,tx,ct)=>
    {
        using var cmd=new SqlCommand("""
            SELECT p.name,p.unit,p.catalog_item_id,i.[key] FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.catalog_items i ON i.id=p.catalog_item_id WHERE sy.contract_id=@doc AND p.id=@root;
            SELECT transport_cost,transport_amount,transport_note FROM dbo.contracts WHERE id=@doc;
            SELECT [key],id FROM dbo.catalog_items WHERE [key] IN(@old,@new) ORDER BY id;
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT o.* FROM dbo.objects o WHERE o.id IN(@obj,@peerObj) ORDER BY o.id;
            SELECT a.* FROM dbo.agreements a WHERE a.id IN(@agreement,@peerAgreement) ORDER BY a.id;
            SELECT c.* FROM dbo.companies c WHERE c.id=@company;
            SELECT c.* FROM dbo.contracts c WHERE c.id=@peerDoc OR c.stage_of=@doc OR c.base_contract_id=@doc ORDER BY c.id;
            SELECT s.* FROM dbo.systems s WHERE s.contract_id IN(@doc,@peerDoc) ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@peerDoc ORDER BY p.id;
            SELECT a.* FROM dbo.acts a WHERE a.contract_id IN(@doc,@peerDoc) ORDER BY a.id;
            SELECT l.* FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id WHERE a.contract_id IN(@doc,@peerDoc) ORDER BY l.id;
            SELECT q.* FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id IN(@doc,@peerDoc) ORDER BY q.id;
            SELECT f.* FROM dbo.agreement_files f WHERE f.agreement_id IN(@agreement,@peerAgreement) ORDER BY f.id;
            SELECT m.* FROM dbo.agreement_migration_links m WHERE m.agreement_id IN(@agreement,@peerAgreement) ORDER BY m.document_id;
            SELECT a.* FROM dbo.attachments a WHERE a.contract_id IN(@doc,@peerDoc) ORDER BY a.id;
            """,conn,tx);
        foreach(var (arg,id) in new[]{("@doc",seed.Contract),("@root",seed.Root),("@obj",seed.Object),
            ("@peerObj",seed.PeerObject),("@peerAgreement",seed.PeerAgreement),("@peerDoc",seed.PeerContract)})
            cmd.Parameters.Add(arg,SqlDbType.BigInt).Value=id;
        cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=(object?)seed.Agreement??DBNull.Value;
        cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=(object?)seed.Company??DBNull.Value;
        cmd.Parameters.Add("@old",SqlDbType.NVarChar,600).Value=Catalog.Key(LegalName,Unit);
        cmd.Parameters.Add("@new",SqlDbType.NVarChar,600).Value=Catalog.Key(LegalChanged(nonce),Unit);
        using var r=cmd.ExecuteReader();
        Check(r.Read(),"Missing native legal identity root.");
        var name=r.GetString(0);var unit=r.GetString(1);var catalog=r.GetInt64(2);var key=r.GetString(3);
        Check(!r.Read() && r.NextResult() && r.Read() && r.FieldCount==3,"Missing native legal transport.");
        var transport=Enumerable.Range(0,r.FieldCount).Select(i=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i))).ToArray();
        Check(!r.Read() && r.NextResult(),"Missing legal catalogue mapping.");
        var catalogs=new Dictionary<string,long>(StringComparer.Ordinal);
        while(r.Read())catalogs.Add(r.GetString(0),r.GetInt64(1));
        Check(r.NextResult(),"Missing full immutable legal witness.");
        var witness=new List<SqlWriteValue>();var result=0;
        void Add(object? value)=>witness.Add(SqlWriteValue.From(value is byte[] bytes?Convert.ToHexString(bytes):value));
        do
        {
            // Exactly three header fields and two identity fields belong to
            // this command. Every other native column, signed act and peer
            // row is independently compared, including binary row versions.
            var fields=Enumerable.Range(0,r.FieldCount).Where(i=>result switch
            {
                0=>r.GetName(i) is not ("transport_cost" or "transport_amount" or "transport_note"),
                1=>r.GetName(i) is not ("name" or "catalog_item_id"),
                _=>true
            }).ToArray();
            Add(fields.Length);
            foreach(var field in fields){Add(r.GetName(field));Add(r.GetDataTypeName(field));}
            while(r.Read())
            {
                Add(true);foreach(var field in fields)Add(r.IsDBNull(field)?null:r.GetValue(field));
            }
            Add(false);result++;
        }while(r.NextResult());
        return new LegalNative(name,unit,catalog,key,transport,catalogs,witness.ToArray());
    });

    private static bool SameLegalBusiness(LegalNative a,LegalNative b)=>a.Name==b.Name && a.Unit==b.Unit &&
        a.Catalog==b.Catalog && a.CatalogKey==b.CatalogKey && a.Transport.SequenceEqual(b.Transport) &&
        a.Unchanged.SequenceEqual(b.Unchanged);
    private static bool SameLegalAll(LegalNative a,LegalNative b)=>SameLegalBusiness(a,b) && SameMap(a.Catalogs,b.Catalogs);

    private static bool SameMap<K,V>(Dictionary<K,V> a,Dictionary<K,V> b) where K:notnull =>
        a.Count==b.Count && a.All(pair=>b.TryGetValue(pair.Key,out var value) && EqualityComparer<V>.Default.Equals(pair.Value,value));

    private static bool SameBusiness(Native a,Native b) => SameMap(a.Positions,b.Positions) &&
        SameMap(a.Purchases,b.Purchases) && a.Transport.SequenceEqual(b.Transport);
    private static bool SameAll(Native a,Native b) => SameBusiness(a,b) &&
        SameMap(a.Catalogs,b.Catalogs) && SameMap(a.Suppliers,b.Suppliers);

    private static Draft CaptureLegal(string cs,string nonce,LegalSeed seed,Guid operation,Guid session,Guid group) =>
        Snapshot(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,seed.Contract,nonce,estimateCells:true,token:ct);
            var native=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,ct,estimateCells:true);
            var header=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,seed.Contract,seed.Kind,ct,includeTransportNote:true);
            Check(graph.Identity.ContractId==seed.Contract && graph.Identity.ObjectId==seed.Object &&
                graph.Identity.AgreementId==seed.Agreement && graph.Identity.CompanyId==seed.Company &&
                graph.Identity.Kind==seed.Kind && graph.Identity.BaseContractId is null && graph.Identity.StageOf is null &&
                !graph.Graph.HasOtherContract && native.Rows.ContainsKey(seed.Root) && header.LegalOwner==graph.Identity,
                "Direct legal/company fixture did not capture the exact independent native owner.");
            if(seed.Agreement is long agreement)
            {
                // Compare native timestamp bytes independently of either
                // header/graph decoder; their agreeing on a lossy SQL string
                // is not evidence that the actual eight-byte identity matches.
                using var card=new SqlCommand("SELECT row_version FROM dbo.agreements WHERE id=@agreement;",conn,tx);
                card.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreement;
                Check(card.ExecuteScalar() is byte[] {Length:8} bytes &&
                    header.LegalOwner!.AgreementVersion==Convert.ToHexString(bytes),"Direct MAIN agreement rowversion is not exact canonical native hex.");
            }
            else Check(header.LegalOwner!.AgreementVersion is null,"Independent company KP acquired a false legal agreement version.");
            var view=SqlServerCostSummary.Summary(conn,checked((int)seed.Contract),out _,out _,ct,tx,32);
            var transport=SqlSummaryPriceExchange.CaptureTransport(header,view,cursor,conn.DataSource,conn.Database,nonce);
            Check(transport is not null,"Direct workbook real transport source was refused; supported owner="+
                SqlSummaryPriceExchange.SupportsTransportExchangeOwner(header)+", actual transport row count="+view.Extra.Count(row=>row.Kind=="trans"));
            var part=SqlSummaryPriceExchange.PrepareLegalTransportWorkbookPart(conn,tx,transport!,graph,new Dictionary<long,string>
                {[(long)SqlTotalsArticle.TransportCost]="31.125",[(long)SqlTotalsArticle.TransportAmount]="42.125"},
                nonce,operation,session,group,ct);
            var link=((ISqlSummaryWorkbookLegalTransportPart)part).LegalTransportLink;
            var identity=SqlEstimateIdentityCommand.PrepareExcelReplacementInSnapshot(conn,tx,native,graph,
                [new(new(seed.Root,LegalChanged(nonce),Unit,null,null,null),ReadNativeOrder(conn,tx,seed.Contract,seed.Root))],
                cursor,checkpoint,session,operation,null,ct,legalTransport:link).AsLegalTransportWorkbookPart(link);
            SqlSummaryWorkbookPart[] parts=[identity,part];
            return new Draft(SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,parts.Reverse()),parts);
        });

    private static Draft Capture(string cs,string nonce,Seed seed,Guid operation,Guid session,Guid group)=>
        Snapshot(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,seed.Contract,nonce,token:ct);
            var native=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,ct);
            // B precedes A in the displayed order despite its larger SQL ID.
            var identity=SqlEstimateIdentityCommand.PrepareExcelReplacementInSnapshot(conn,tx,native,graph,
                [new(new(seed.B,NewB(nonce),Unit,8.5m,82.125m,42.5m),10),
                 new(new(seed.A,NewA(nonce),"м",7.125m,71.25m,31.25m),20)],
                cursor,checkpoint,session,operation,null,ct).AsWorkbookPart();
            var missing=SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn,tx,seed.Contract,
                [seed.SupplierB,seed.SupplierA],ct,projectFirstAssignment:true).ToDictionary(x=>x.PositionId);
            Check(missing.Count==2,"Both distinct first procurement roots must be absent in the same Snapshot.");
            var supplier=SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,
                [(missing[seed.SupplierB],(long?)null),(missing[seed.SupplierA],(long?)null)],null,Supplier(nonce),operation,session)
                .AsWorkbookPart();
            var header=SqlTotalsArticleOriginal.Read(conn,tx,seed.Contract,ct,schema32Fixture:true,includeTransportNote:true);
            var transport=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,header,operation,session,125.25m,207.125m,"",[],group)
                .AsWorkbookTransportPart();
            // The input domain order is deliberately reversed; the outer
            // operation owns canonical domain order and physical mappings.
            SqlSummaryWorkbookPart[] parts=[identity,supplier,transport];
            return new Draft(SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,
                parts.Reverse()),parts);
        });

    private static int ReadNativeOrder(SqlConnection conn,SqlTransaction tx,long contract,long id)
    {
        using var cmd=new SqlCommand("""
            SELECT p.[order] FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE p.id=@position AND sy.contract_id=@contract;
            """,conn,tx);
        cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=id;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
        return SqlInteger.RequireInt32(cmd.ExecuteScalar()??throw new InvalidOperationException("Missing linked root native order."));
    }

    private static Draft CaptureFirstLink(string cs,string nonce,Seed seed,Guid operation,Guid session,Guid group)=>
        Snapshot(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,seed.Contract,nonce,token:ct);
            var native=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,ct);
            var row=native.Rows[seed.A];
            var catalog=(long?)row.Catalog.Value;
            var missing=SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn,tx,seed.Contract,[seed.A],ct,
                projectFirstAssignment:true).Single();
            var identity=SqlEstimateIdentityCommand.PrepareExcelReplacementInSnapshot(conn,tx,native,graph,
                [new(new(seed.A,LinkedName(nonce),Unit,null,null,null),ReadNativeOrder(conn,tx,seed.Contract,seed.A))],
                cursor,checkpoint,session,operation,null,ct).AsWorkbookPart();
            var supplier=SqlMaterialSupplierCreateCommand.CreateSummary(nonce,missing,catalog,null,
                LinkedSupplier(nonce),operation,session).AsWorkbookPart();
            var link=((ISqlSummaryWorkbookLinkedIdentityPart)identity).CreateSupplierLink(missing,catalog);
            Check(link.BeforeCatalogId is >0 && link.AfterCatalogId==0 && link.Before.PositionId==seed.A,
                "Same-root fixture must use a distinct generated catalogue key and an absent procurement.");
            SqlSummaryWorkbookPart[] parts=[identity,supplier];
            return new Draft(SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,
                parts.Reverse(),link),parts);
        });

    private static Draft CaptureGrouped(string cs,string nonce,Seed seed,Guid operation,Guid session,Guid group,bool reverse) =>
        Snapshot(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,seed.Contract,nonce,token:ct);
            var native=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,ct);
            var ids=new[]{seed.A,seed.B};
            // Display order is B then A but the exact child envelope is sorted by physical root.
            var missing=SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn,tx,seed.Contract,[seed.B,seed.A],ct,
                projectFirstAssignment:true).ToDictionary(x=>x.PositionId);
            var oldCatalogs=ids.ToDictionary(id=>id,id=>(long?)native.Rows[id].Catalog.Value);
            Check(missing.Count==ids.Length && oldCatalogs.Values.All(id=>id is >0) &&
                oldCatalogs.Values.Distinct().Count()==ids.Length,"Grouped fixture must have two distinct old catalogues and absent plans.");
            var identity=SqlEstimateIdentityCommand.PrepareExcelReplacementInSnapshot(conn,tx,native,graph,
                [new(new(seed.B,GroupedName(nonce,true),Unit,null,null,null),ReadNativeOrder(conn,tx,seed.Contract,seed.B)),
                 new(new(seed.A,GroupedName(nonce,false),Unit,null,null,null),ReadNativeOrder(conn,tx,seed.Contract,seed.A))],
                cursor,checkpoint,session,operation,null,ct).AsGroupedWorkbookPart();
            var links=((ISqlSummaryWorkbookGroupedIdentityPart)identity).CreateRootLinks(ids.ToDictionary(id=>id,
                id=>new SqlSummaryWorkbookRootBefore(missing[id],oldCatalogs[id],null)));
            SqlSummaryWorkbookPart SupplierPart(long id)=>SqlMaterialSupplierCreateCommand.CreateSummary(nonce,
                missing[id],oldCatalogs[id],null,GroupedSupplier(nonce),operation,session,exactFirstName:true).AsWorkbookPart();
            SqlSummaryWorkbookPart[] parts=[identity,SupplierPart(seed.B),SupplierPart(seed.A)];
            var outer=SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,
                reverse?parts.Reverse():parts,groupLinks:links);
            // Constructing another identity command would allocate a fresh
            // child AtomicGroupId. Compare caller order for exactly these
            // already-prepared immutable children and native link proofs.
            var opposite=SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,
                reverse?parts:parts.Reverse(),groupLinks:links);
            Check(outer.Intent.RequestFingerprint==opposite.Intent.RequestFingerprint,
                "Grouped workbook fingerprint depends on caller part order.");
            return new Draft(outer,parts);
        });

    private static SqlSummaryWorkbookRetainedProcurement ReadRetained(string cs,string nonce,long root) =>
        Snapshot(cs,nonce,(conn,tx,ct)=>SqlMaterialSupplierCreateCommand.ReadWorkbookRetainedProcurement(conn,tx,root,ct)
            ??throw new InvalidOperationException("Expected exact unprotected retained plan."));

    private static Draft CaptureRetained(string cs,string nonce,Seed seed,bool clear,Guid operation,Guid session,Guid group)=>
        Snapshot(cs,nonce,(conn,tx,ct)=>
        {
            var root=seed.SupplierA;
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,seed.Contract,nonce,token:ct);
            var native=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,ct);
            var old=SqlProcurementFieldOriginal.ReadCurrent(conn,tx,[(seed.Contract,root)],SqlProcurementField.Supplier,
                schema32Fixture:true,materialSupplier:true).Single();
            var retained=SqlMaterialSupplierCreateCommand.ReadWorkbookRetainedProcurement(conn,tx,root,ct)
                ??throw new InvalidOperationException("Missing ordinary retained plan.");
            var identityBefore=new SqlMaterialSupplierAbsence(old.ContractId,old.PositionId,old.ProtocolEpoch,old.Identity.SystemId,
                old.Identity.ObjectId,null,(string)old.Identity.Name.Value!,(string)old.Identity.Unit.Value!,
                old.DocumentLocked,old.DocumentLockedBy,old.DocumentLockedAt){OrdinaryRootForm=(string)old.Identity.Form.Value!};
            Check(retained.ProcurementId==old.ProcurementId && retained.Supplier is not null,
                "Retained linked scenario requires one exact existing assigned buy plan.");
            var beforeCatalog=(long?)native.Rows[root].Catalog.Value;
            var identity=SqlEstimateIdentityCommand.PrepareExcelReplacementInSnapshot(conn,tx,native,graph,
                [new(new(root,RetainedName(nonce,clear),Unit,null,null,null),ReadNativeOrder(conn,tx,seed.Contract,root))],
                cursor,checkpoint,session,operation,null,ct,retainedProcurement:retained)
                .AsRetainedWorkbookPart(identityBefore,beforeCatalog,retained);
            var supplier=(clear
                ? SqlMaterialSupplierCreateCommand.ClearSummaryForWorkbook(nonce,old,retained,operation,session)
                : SqlMaterialSupplierCreateCommand.ReassignSummaryForWorkbook(nonce,old,retained,null,RetainedNewSupplier(nonce),operation,session))
                .AsWorkbookPart();
            Check(((ISqlSummaryWorkbookRetainedIdentityPart)identity).RetainedLink.AfterCatalogId==0,
                "Retained scenario did not capture a distinct new catalogue target.");
            SqlSummaryWorkbookPart[] parts=[identity,supplier];
            return new Draft(SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,
                parts.Reverse()),parts);
        });

    private static SqlWriteReceipt Child(SqlSummaryWorkbookPart part,SqlWriteReceipt receipt,byte[] artifact)
    {
        var changes=receipt.Changes.ToDictionary(c=>c.Target);
        return new SqlWriteReceipt(part.Intent,part.Intent.Changes.Select(c=>changes[c.Target]))
            {GeneratedIdentity=artifact};
    }

    private static Dictionary<SqlSummaryWorkbookPartKind,byte[]> Decode(Draft draft,SqlWriteReceipt receipt,string nonce) =>
        DecodeAll(draft,receipt,nonce).ToDictionary(pair=>pair.Key.PartKind,pair=>pair.Value);

    private static Dictionary<SqlSummaryWorkbookPart,byte[]> DecodeAll(Draft draft,SqlWriteReceipt receipt,string nonce)
    {
        using var reader=new BinaryReader(new MemoryStream(receipt.GeneratedIdentity??throw new InvalidOperationException("No outer generated proof.")));
        var intent=draft.Outer.Intent;
        Check(SqlWriteBinaryCodec.MatchesJournalIdentity(reader,1,intent.OperationId,intent.ClientSessionId,intent.ProtocolEpoch,intent.RequestFingerprint) &&
            SqlWriteBinaryCodec.ReadGuid(reader)==Guid.ParseExact(nonce,"N") &&
            SqlWriteBinaryCodec.ReadJournalCount(reader,1+32+sizeof(int),draft.Parts.Length)==draft.Parts.Length,
            "Outer workbook receipt identity/order is not exact.");
        var artifacts=new Dictionary<SqlSummaryWorkbookPart,byte[]>();
        foreach(var part in draft.Parts.OrderBy(p=>p.PartKind).ThenBy(p=>p.PositionIds.DefaultIfEmpty(0L).Min()))
        {
            Check(reader.ReadByte()==(byte)part.PartKind &&
                reader.ReadBytes(32).SequenceEqual(Convert.FromHexString(part.Intent.RequestFingerprint)) &&
                reader.ReadInt32()==part.ArtifactBytes,"Wrong nested receipt partition.");
            var bytes=reader.ReadBytes(part.ArtifactBytes);
            Check(bytes.Length==part.ArtifactBytes,"Truncated child proof.");
            artifacts.Add(part,bytes);
        }
        Check(reader.BaseStream.Position==reader.BaseStream.Length,"Trailing outer generated proof.");
        return artifacts;
    }

    private static void VerifyForwardMappings(Draft draft,SqlWriteReceipt receipt,Native before,Native after,Seed seed,string nonce)
    {
        var proofs=Decode(draft,receipt,nonce);
        var identity=(SqlEstimateIdentityCommand)draft.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity).NativeAdapter;
        var catalog=identity.DecodeProof(proofs[SqlSummaryWorkbookPartKind.Identity],new(identity.Intent));
        foreach(var id in new[]{seed.A,seed.B})
        {
            var row=after.Positions[id];var newName=id==seed.A?NewA(nonce):NewB(nonce);
            Check(row.Name==newName && row.Catalog is >0 && row.CatalogKey==Catalog.Key(row.Name,row.Unit) &&
                catalog[id].Before==before.Positions[id].Catalog && catalog[id].After==row.Catalog &&
                after.Catalogs[row.CatalogKey!]==row.Catalog,"Wrong display-root to generated catalog ID mapping.");
        }
        Check(after.Positions[seed.A].Catalog!=after.Positions[seed.B].Catalog &&
            after.Positions[seed.A].Qty==7.125 && after.Positions[seed.A].Price==71.25 &&
            after.Positions[seed.A].Purchase==31.25 && after.Positions[seed.B].Qty==8.5 &&
            after.Positions[seed.B].Price==82.125 && after.Positions[seed.B].Purchase==42.5,
            "Workbook identity/numeric postimage is not exact.");
        var supplier=(SqlMaterialSupplierCreateCommand)draft.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Supplier).NativeAdapter;
        var mapped=supplier.DecodeWorkbookArtifact(proofs[SqlSummaryWorkbookPartKind.Supplier],new(supplier.Intent));
        var order=new[]{seed.SupplierA,seed.SupplierB};
        Check(mapped.Length==2 && after.Purchases.Count==2 && mapped[0].Id!=mapped[1].Id,"Not two distinct procurement identities.");
        for(var i=0;i<order.Length;i++)
        {
            var actual=after.Purchases[order[i]];var proof=mapped[i];
            Check(proof.Id==actual.Id && proof.Supplier.Id==actual.SupplierId && proof.Supplier.Name==actual.Name &&
                actual.Name==Supplier(nonce) && proof.UpdatedAt==actual.UpdatedAt && proof.UpdatedBy==actual.UpdatedBy &&
                after.Suppliers[actual.Name!]==actual.SupplierId && after.Positions[order[i]]==before.Positions[order[i]],
                "Supplier generated IDs/touches were attached to the wrong physical roots.");
        }
        Check(proofs[SqlSummaryWorkbookPartKind.Transport].Length==0 &&
            after.Transport.SequenceEqual(new[]{SqlWriteValue.From(125.25d),SqlWriteValue.From(207.125d),SqlWriteValue.From("")}),
            "Native transport cost/sale/note did not match the same operation.");
    }

    private static long JournalCount(string cs,string nonce,Guid? operation=null)=>Snapshot(cs,nonce,(conn,tx,ct)=>
    {
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations"+
            (operation.HasValue?" WHERE operation_id=@operation;":";"),conn,tx);
        if(operation is Guid id)cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=id;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar()!);
    });

    private static SqlWriteExecutionResult Confirm(string cs,string nonce,Seed seed,SqlMixedCellWriteCommand command,
        Guid session,SqlWriteExecutionResult result)=>Confirm(cs,nonce,seed.Contract,command,session,result);

    private static SqlWriteExecutionResult Confirm(string cs,string nonce,long contract,SqlMixedCellWriteCommand command,
        Guid session,SqlWriteExecutionResult result)
    {
        Check(SqlWriteReceipt.IsConfirmed(session,command.Intent,result),
            "Staged workbook was not confirmed: "+result.ErrorType+"/"+result.SqlErrorNumber);
        var receipt=SqlWriteReceipt.RequireConfirmed(session,command.Intent,result);
        Check(receipt.Changes.Count==command.Intent.Changes.Count &&
            JournalCount(cs,nonce,command.Intent.OperationId)==1 &&
            Snapshot(cs,nonce,(conn,tx,ct)=>command.ReadOwnedSummaryReceiptValues(conn,tx,contract,nonce,
                command.Intent.ProtocolEpoch!.Value,session,receipt,ct)?.Count)==receipt.Changes.Count,
            "One exact journal and all native child postimages were required.");
        return result;
    }

    private static void LateRollback(string cs,string nonce,Seed seed,Draft draft,Native original)
    {
        var command=draft.Outer;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,command.Intent,admitMissing:true,
                    requiredKinds:command.RequiredKinds,schema32FixtureNonce:nonce,stagedSummary:command).State==SqlWriteJournalState.NotRecorded,
                    "Unexpected staged fault receipt.");
                // Transport is the last native phase. Its trigger mutates a
                // previous identity part before the outer provisional journal.
                // Only the subsequent common terminal witness should reject.
                using var fault=new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_fixture_staged_workbook_last ON dbo.contracts AFTER UPDATE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF UPDATE(transport_amount) AND EXISTS(SELECT 1 FROM inserted WHERE id={seed.Contract} AND transport_amount=207.125)
                            UPDATE dbo.positions SET name=N'QA deliberately stale terminal identity' WHERE id={seed.A};
                    END;
                    """,conn,tx);
                fault.ExecuteNonQuery();
                try
                {
                    _=command.ApplyAndRecordStagedSummary(conn,tx,command.Intent);
                    throw new InvalidOperationException("Terminal workbook accepted an earlier member changed by its last phase.");
                }
                catch(SqlWriteDependencyException)
                {
                    Check(SqlWriteReceiptStore.Lookup(conn,tx,command.Intent).State==SqlWriteJournalState.Recorded,
                        "Fault was not detected at the common terminal after the provisional outer journal.");
                }
            }
            finally{tx.Rollback();}
        }
        Check(JournalCount(cs,nonce,command.Intent.OperationId)==0 && SameAll(original,ReadNative(cs,nonce,seed)),
            "Terminal rollback left a member, generated directory key or durable journal.");
    }

    private static void LateLinkedJournalRollback(string cs,string nonce,Seed seed,Draft draft,Native original,long root)=>
        LateLinkedJournalRollback(cs,nonce,draft,root,()=>SameAll(original,ReadNative(cs,nonce,seed)));

    private static void LateLinkedJournalRollback(string cs,string nonce,Draft draft,long root,Func<bool> sameOriginal)
    {
        var command=draft.Outer;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,command.Intent,admitMissing:true,
                    requiredKinds:command.RequiredKinds,schema32FixtureNonce:nonce,stagedSummary:command).State==SqlWriteJournalState.NotRecorded,
                    "Unexpected linked workbook fault receipt.");
                using var fault=new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_fixture_staged_link_journal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{command.Intent.OperationId:D}')
                            UPDATE dbo.positions SET name=N'QA deliberately changed linked terminal' WHERE id={root};
                    END;
                    """,conn,tx);
                fault.ExecuteNonQuery();
                try
                {
                    _=command.ApplyAndRecordStagedSummary(conn,tx,command.Intent);
                    throw new InvalidOperationException("Linked workbook accepted a postjournal changed member.");
                }
                catch(Exception error) when(error is SqlWriteDependencyException or DBConcurrencyException)
                {
                    Check(SqlWriteReceiptStore.Lookup(conn,tx,command.Intent).State==SqlWriteJournalState.Recorded,
                        "Linked fault was not rejected after its provisional journal.");
                }
                catch(SqlException error) when(error.Number==51005 &&
                    error.Message.Contains("Missing operation ownership or terminal operation",StringComparison.Ordinal))
                { } // The exact terminal business guard can refuse the attempted change first.
            }
            finally{tx.Rollback();}
        }
        Check(JournalCount(cs,nonce,command.Intent.OperationId)==0 && sameOriginal(),
            "Linked terminal fault left a durable member, directory key, or receipt.");
    }

    private static SqlWriteExecutionResult Recover(string cs,string nonce,Seed seed,SqlMixedCellWriteCommand command,
        Guid session,SqlWriteExecutionResult saved,Native expected)
    {
        var before=JournalCount(cs,nonce);
        var original=SqlWriteReceipt.RequireConfirmed(session,command.Intent,saved);
        var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,command);
        Check(recovered.AlreadyRecorded,"Typed linked recovery did not observe the original journal: "+
            recovered.State+"/"+recovered.ErrorType+"/"+recovered.SqlErrorNumber);
        Confirm(cs,nonce,seed,command,session,recovered);
        Check(SqlWriteReceipt.RequireConfirmed(session,command.Intent,recovered).GeneratedIdentity is {} artifact &&
            artifact.SequenceEqual(original.GeneratedIdentity!) && JournalCount(cs,nonce)==before &&
            SameAll(expected,ReadNative(cs,nonce,seed)),"Typed linked recovery lost the exact durable artifact or mutated state.");
        return recovered;
    }

    private static bool SameUnrelated(Native a,Native b,long root) =>
        SameMap(a.Positions.Where(p=>p.Key!=root).ToDictionary(),b.Positions.Where(p=>p.Key!=root).ToDictionary()) &&
        SameMap(a.Purchases.Where(p=>p.Key!=root).ToDictionary(),b.Purchases.Where(p=>p.Key!=root).ToDictionary()) &&
        a.Transport.SequenceEqual(b.Transport);

    private static void CheckFirstLink(string cs,string nonce,Seed seed,Action<string> pass)
    {
        var session=Guid.NewGuid();var group=Guid.NewGuid();
        var baseline=ReadNative(cs,nonce,seed);
        Check(baseline.Purchases.Count==0 && baseline.Positions[seed.A].Catalog is >0,"First link requires an exactly absent native procurement.");
        var fault=CaptureFirstLink(cs,nonce,seed,Guid.NewGuid(),session,group);
        LateLinkedJournalRollback(cs,nonce,seed,fault,baseline,seed.A);
        pass("s1_staged_workbook_same_root_first_late_journal_rollback");
        var first=CaptureFirstLink(cs,nonce,seed,Guid.NewGuid(),session,group);
        var stale=CaptureFirstLink(cs,nonce,seed,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var journalBefore=JournalCount(cs,nonce);
        var saved=Confirm(cs,nonce,seed,first.Outer,session,SqlWriteExecutor.Execute(cs,first.Outer.Intent,first.Outer));
        var after=ReadNative(cs,nonce,seed);
        var receipt=SqlWriteReceipt.RequireConfirmed(session,first.Outer.Intent,saved);
        var artifacts=Decode(first,receipt,nonce);
        var identity=first.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity);
        var supplier=first.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Supplier);
        var catalog=((SqlEstimateIdentityCommand)identity.NativeAdapter).DecodeProof(artifacts[identity.PartKind],new(identity.Intent))[seed.A];
        var supplierReceipt=Child(supplier,receipt,artifacts[supplier.PartKind]);
        var created=((ISqlSummaryWorkbookLinkedSupplierPart)supplier).ResolveCreatedProcurement(supplierReceipt);
        var touch=((SqlMaterialSupplierCreateCommand)supplier.NativeAdapter)
            .DecodeWorkbookArtifact(artifacts[supplier.PartKind],new(supplier.Intent)).Single();
        var native=after.Positions[seed.A];
        var procurement=after.Purchases[seed.A];
        Check(JournalCount(cs,nonce)==journalBefore+1 && SameUnrelated(baseline,after,seed.A) &&
            native.Name==LinkedName(nonce) && native.CatalogKey==Catalog.Key(native.Name,native.Unit) &&
            catalog.Before==baseline.Positions[seed.A].Catalog && native.Catalog is >0 && catalog.After==native.Catalog &&
            native==(baseline.Positions[seed.A] with {Name=native.Name,Catalog=native.Catalog,CatalogKey=native.CatalogKey}) &&
            created.PositionId==seed.A && created.ProcurementId==procurement.Id && created.SupplierId==procurement.SupplierId &&
            touch.Id==procurement.Id && touch.Supplier.Name==LinkedSupplier(nonce) &&
            touch.UpdatedAt==procurement.UpdatedAt && touch.UpdatedBy==procurement.UpdatedBy &&
            after.Suppliers[procurement.Name!]==procurement.SupplierId,
            "Same-root linked catalogue or first procurement proof did not match the same physical row.");
        var recovered=Recover(cs,nonce,seed,first.Outer,session,saved,after);
        Check(SqlWriteExecutor.Execute(cs,stale.Outer.Intent,stale.Outer).State==SqlWriteExecutionState.Rejected &&
            SameAll(after,ReadNative(cs,nonce,seed)),"A stale same-root workbook replaced the created procurement.");
        pass("s1_staged_workbook_same_root_first_catalog_supplier_typed_recovery_stale_peer");
        var inverse=first.Outer.CreateInverse(session,recovered,Guid.NewGuid());
        var undone=Confirm(cs,nonce,seed,inverse,session,SqlWriteExecutor.Execute(cs,inverse.Intent,inverse));
        Check(SameBusiness(baseline,ReadNative(cs,nonce,seed)),"Same-root Undo did not delete just its procurement and restore the old catalogue.");
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Confirm(cs,nonce,seed,redo,session,SqlWriteExecutor.Execute(cs,redo.Intent,redo));
        var again=ReadNative(cs,nonce,seed);
        Check(SameUnrelated(after,again,seed.A) && again.Positions[seed.A]==native &&
            again.Purchases[seed.A].SupplierId==procurement.SupplierId && again.Purchases[seed.A].Name==procurement.Name,
            "Same-root Redo did not restore the linked catalogue and supplier.");
        var reset=redo.CreateInverse(session,redone,Guid.NewGuid());
        Confirm(cs,nonce,seed,reset,session,SqlWriteExecutor.Execute(cs,reset.Intent,reset));
        Check(SameBusiness(baseline,ReadNative(cs,nonce,seed)),"Same-root final inverse did not restore native absence.");
        pass("s1_staged_workbook_same_root_first_undo_redo_exact_reset");
    }

    private static void CheckGrouped(string cs,string nonce,Seed seed,Action<string> pass)
    {
        var session=Guid.NewGuid();var group=Guid.NewGuid();
        var baseline=ReadNative(cs,nonce,seed);
        var roots=new[]{seed.A,seed.B};
        var supplierName=GroupedSupplier(nonce);
        Check(roots.All(id=>!baseline.Purchases.ContainsKey(id)) && baseline.Purchases.ContainsKey(seed.SupplierA) &&
            !baseline.Suppliers.ContainsKey(supplierName) &&
            roots.Select(id=>Catalog.Key(GroupedName(nonce,id==seed.B),Unit)).All(key=>!baseline.Catalogs.ContainsKey(key)),
            "Grouped workbook must start with two absent catalogues / first procurements and a free supplier name.");
        var fault=CaptureGrouped(cs,nonce,seed,Guid.NewGuid(),session,group,reverse:true);
        LateLinkedJournalRollback(cs,nonce,seed,fault,baseline,seed.B);
        pass("s1_staged_workbook_grouped_link_last_root_terminal_rollback");
        var operation=Guid.NewGuid();
        var forward=CaptureGrouped(cs,nonce,seed,operation,session,group,reverse:true);
        var fresh=CaptureGrouped(cs,nonce,seed,operation,session,group,reverse:true);
        var firstChild=forward.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity).Intent;
        var freshChild=fresh.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity).Intent;
        Check(firstChild.AtomicGroupId.HasValue && freshChild.AtomicGroupId.HasValue &&
            firstChild.AtomicGroupId!=freshChild.AtomicGroupId && firstChild.RequestFingerprint!=freshChild.RequestFingerprint &&
            forward.Outer.Intent.RequestFingerprint!=fresh.Outer.Intent.RequestFingerprint,
            "Grouped workbook lost the distinct identity of an independently prepared native child.");
        var stale=CaptureGrouped(cs,nonce,seed,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),reverse:false);
        var journalBefore=JournalCount(cs,nonce);
        var saved=Confirm(cs,nonce,seed,forward.Outer,session,SqlWriteExecutor.Execute(cs,forward.Outer.Intent,forward.Outer));
        var receipt=SqlWriteReceipt.RequireConfirmed(session,forward.Outer.Intent,saved);
        var artifacts=DecodeAll(forward,receipt,nonce);
        var identity=forward.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity);
        var catalog=((SqlEstimateIdentityCommand)identity.NativeAdapter).DecodeProof(artifacts[identity],new(identity.Intent));
        var after=ReadNative(cs,nonce,seed);
        Check(JournalCount(cs,nonce)==journalBefore+1 && after.Suppliers.Count==baseline.Suppliers.Count+1 &&
            baseline.Suppliers.All(p=>after.Suppliers.TryGetValue(p.Key,out var id)&&id==p.Value) &&
            after.Suppliers.TryGetValue(supplierName,out var directoryId) && directoryId>0 &&
            after.Catalogs.Count==baseline.Catalogs.Count+2 &&
            baseline.Catalogs.All(p=>after.Catalogs.TryGetValue(p.Key,out var id)&&id==p.Value) &&
            after.Purchases.Keys.ToHashSet().SetEquals(baseline.Purchases.Keys.Concat(roots)) &&
            baseline.Purchases.All(p=>after.Purchases[p.Key]==p.Value) &&
            roots.Select(id=>after.Purchases[id].Id).Distinct().Count()==roots.Length &&
            roots.Select(id=>after.Positions[id].Catalog).Distinct().Count()==roots.Length &&
            after.Transport.SequenceEqual(baseline.Transport) &&
            baseline.Positions.Where(p=>!roots.Contains(p.Key)).All(p=>after.Positions[p.Key]==p.Value),
            "Grouped workbook did not produce exactly one new supplier / receipt, two catalogues, or two exact physical procurements.");
        foreach(var id in roots)
        {
            var row=after.Positions[id];var procurement=after.Purchases[id];
            var supplier=forward.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Supplier && p.PositionIds.SequenceEqual([id]));
            var child=Child(supplier,receipt,artifacts[supplier]);
            var created=((ISqlSummaryWorkbookLinkedSupplierPart)supplier).ResolveCreatedProcurement(child);
            var touch=((SqlMaterialSupplierCreateCommand)supplier.NativeAdapter).DecodeWorkbookArtifact(artifacts[supplier],new(supplier.Intent)).Single();
            Check(row.Name==GroupedName(nonce,id==seed.B) && row.Catalog is >0 && row.CatalogKey==Catalog.Key(row.Name,row.Unit) &&
                catalog[id].Before==baseline.Positions[id].Catalog && catalog[id].After==row.Catalog &&
                after.Catalogs[row.CatalogKey!]==row.Catalog &&
                row==(baseline.Positions[id] with {Name=row.Name,Catalog=row.Catalog,CatalogKey=row.CatalogKey}) &&
                created.PositionId==id && created.ProcurementId==procurement.Id && created.SupplierId==procurement.SupplierId &&
                procurement.SupplierId==after.Suppliers[supplierName] && procurement.Name==supplierName &&
                touch.Id==procurement.Id && touch.Supplier.Name==supplierName && touch.Supplier.Id==procurement.SupplierId &&
                touch.UpdatedAt==procurement.UpdatedAt && touch.UpdatedBy==procurement.UpdatedBy,
                "Grouped receipt or native catalogue, procurement, shared directory identity, or touch was bound to the wrong root.");
        }
        var recovered=Recover(cs,nonce,seed,forward.Outer,session,saved,after);
        Check(SqlWriteExecutor.Execute(cs,stale.Outer.Intent,stale.Outer).State==SqlWriteExecutionState.Rejected &&
            SameAll(after,ReadNative(cs,nonce,seed)),"Stale grouped workbook replaced a native root or shared supplier.");
        pass("s1_staged_workbook_grouped_link_two_roots_shared_supplier_one_receipt_recovery_stale_peer");
        var inverse=forward.Outer.CreateInverse(session,recovered,Guid.NewGuid());
        var undone=Confirm(cs,nonce,seed,inverse,session,SqlWriteExecutor.Execute(cs,inverse.Intent,inverse));
        var restored=ReadNative(cs,nonce,seed);
        Check(SameBusiness(baseline,restored) && SameMap(after.Suppliers,restored.Suppliers) && SameMap(after.Catalogs,restored.Catalogs),
            "Grouped Undo did not restore both native roots/absence while retaining the exact created directory identities.");
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Confirm(cs,nonce,seed,redo,session,SqlWriteExecutor.Execute(cs,redo.Intent,redo));
        var repeated=ReadNative(cs,nonce,seed);
        Check(SameMap(after.Positions,repeated.Positions) && SameMap(after.Suppliers,repeated.Suppliers) &&
            SameMap(after.Catalogs,repeated.Catalogs) && repeated.Transport.SequenceEqual(baseline.Transport) &&
            repeated.Purchases.Keys.ToHashSet().SetEquals(baseline.Purchases.Keys.Concat(roots)) &&
            baseline.Purchases.All(p=>repeated.Purchases[p.Key]==p.Value) &&
            roots.Select(id=>repeated.Purchases[id].Id).Distinct().Count()==roots.Length &&
            roots.All(id=>repeated.Purchases[id].SupplierId==after.Suppliers[supplierName] && repeated.Purchases[id].Name==supplierName),
            "Grouped Redo did not recreate both own distinct procurements with the same exact directory identity.");
        var reset=redo.CreateInverse(session,redone,Guid.NewGuid());
        Confirm(cs,nonce,seed,reset,session,SqlWriteExecutor.Execute(cs,reset.Intent,reset));
        Check(SameBusiness(baseline,ReadNative(cs,nonce,seed)),"Grouped final inverse lost native baseline.");
        pass("s1_staged_workbook_grouped_link_two_roots_exact_undo_redo");
    }

    private static void VerifyRetainedState(string cs,string nonce,Seed seed,Native unrelated,Position expected,
        SqlSummaryWorkbookRetainedProcurement original,SqlServerSuppliers.Identity? supplier)
    {
        var root=seed.SupplierA;
        var native=ReadNative(cs,nonce,seed);
        var retained=ReadRetained(cs,nonce,root);
        var row=native.Purchases[root];
        // An inverse is a new confirmed assignment and therefore has a new
        // actual touch. Its typed readback verifies that touch; never fabricate
        // the old timestamp to make history appear unchanged.
        Check(SameUnrelated(unrelated,native,root) && native.Positions[root]==expected &&
            retained.ProcurementId==original.ProcurementId && retained.NativeDigest==original.NativeDigest &&
            retained.Supplier==supplier && row.Id==retained.ProcurementId &&
            original.Supplier is {} oldDirectory && native.Suppliers.TryGetValue(oldDirectory.Name,out var oldId) && oldId==oldDirectory.Id &&
            row.SupplierId==retained.Supplier?.Id && row.Name==retained.Supplier?.Name &&
            row.UpdatedAt==retained.UpdatedAt && row.UpdatedBy==retained.UpdatedBy,
            "Retained plan lost its physical identity, native source digest, or exact current supplier/touch.");
    }

    private static void CheckRetainedPlanVariant(string cs,string nonce,Seed seed,bool clear,Action<string> pass)
    {
        var root=seed.SupplierA;
        var session=Guid.NewGuid();var group=Guid.NewGuid();
        var baseline=ReadNative(cs,nonce,seed);
        var prior=ReadRetained(cs,nonce,root);
        var variant=clear?"clear":"reassign";
        var fault=CaptureRetained(cs,nonce,seed,clear,Guid.NewGuid(),session,group);
        LateLinkedJournalRollback(cs,nonce,seed,fault,baseline,root);
        Check(ReadRetained(cs,nonce,root)==prior,"Linked retained fault altered a native plan or its prior touch.");
        pass("s1_staged_workbook_retained_"+variant+"_late_journal_rollback");
        var next=CaptureRetained(cs,nonce,seed,clear,Guid.NewGuid(),session,group);
        var stale=CaptureRetained(cs,nonce,seed,clear,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var journalBefore=JournalCount(cs,nonce);
        var saved=Confirm(cs,nonce,seed,next.Outer,session,SqlWriteExecutor.Execute(cs,next.Outer.Intent,next.Outer));
        var receipt=SqlWriteReceipt.RequireConfirmed(session,next.Outer.Intent,saved);
        var artifacts=Decode(next,receipt,nonce);
        var identity=next.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity);
        var supplier=next.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Supplier);
        var retainedIdentity=(ISqlSummaryWorkbookRetainedIdentityPart)identity;
        var link=retainedIdentity.RetainedLink;
        var actualCatalog=retainedIdentity.ResolveRetainedCatalog(link,false,
            Child(identity,receipt,artifacts[identity.PartKind]));
        var proof=((ISqlSummaryWorkbookRetainedSupplierPart)supplier).ResolveRetainedProcurement(link,
            Child(supplier,receipt,artifacts[supplier.PartKind]));
        var current=ReadRetained(cs,nonce,root);
        var after=ReadNative(cs,nonce,seed);
        var native=after.Positions[root];
        Check(JournalCount(cs,nonce)==journalBefore+1 && proof.Current==current &&
            proof.OperationId==next.Outer.Intent.OperationId && proof.Session==session &&
            proof.Epoch==next.Outer.Intent.ProtocolEpoch && proof.Fingerprint==supplier.Intent.RequestFingerprint &&
            actualCatalog is >0 && actualCatalog==native.Catalog && native.CatalogKey==Catalog.Key(native.Name,native.Unit) &&
            native.Name==RetainedName(nonce,clear) &&
            native==(baseline.Positions[root] with {Name=native.Name,Catalog=native.Catalog,CatalogKey=native.CatalogKey}) &&
            (clear?current.Supplier is null:current.Supplier?.Name==RetainedNewSupplier(nonce) &&
                current.Supplier?.Id==after.Suppliers[RetainedNewSupplier(nonce)]),
            "Retained rename/supplier generated artifact does not bind the same plan, catalogue and touch.");
        VerifyRetainedState(cs,nonce,seed,baseline,native,prior,current.Supplier);
        var recovered=Recover(cs,nonce,seed,next.Outer,session,saved,after);
        Check(SqlWriteExecutor.Execute(cs,stale.Outer.Intent,stale.Outer).State==SqlWriteExecutionState.Rejected &&
            SameAll(after,ReadNative(cs,nonce,seed)) && ReadRetained(cs,nonce,root)==current,
            "A stale retained workbook changed the actual existing plan.");
        pass("s1_staged_workbook_retained_"+variant+"_native_catalog_plan_touch_one_receipt_stale_peer");
        var inverse=next.Outer.CreateInverse(session,recovered,Guid.NewGuid());
        var undone=Confirm(cs,nonce,seed,inverse,session,SqlWriteExecutor.Execute(cs,inverse.Intent,inverse));
        VerifyRetainedState(cs,nonce,seed,baseline,baseline.Positions[root],prior,prior.Supplier);
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Confirm(cs,nonce,seed,redo,session,SqlWriteExecutor.Execute(cs,redo.Intent,redo));
        VerifyRetainedState(cs,nonce,seed,baseline,native,prior,current.Supplier);
        var reset=redo.CreateInverse(session,redone,Guid.NewGuid());
        Confirm(cs,nonce,seed,reset,session,SqlWriteExecutor.Execute(cs,reset.Intent,reset));
        VerifyRetainedState(cs,nonce,seed,baseline,baseline.Positions[root],prior,prior.Supplier);
        pass("s1_staged_workbook_retained_"+variant+"_undo_redo_exact_plan");
    }

    private static void CheckRetainedPlan(string cs,string nonce,Seed seed,Action<string> pass)
    {
        var root=seed.SupplierA;
        var owner=Guid.NewGuid();
        var command=Snapshot(cs,nonce,(conn,tx,ct)=>
        {
            var absence=SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn,tx,seed.Contract,[root],ct,
                projectFirstAssignment:true).Single();
            return SqlMaterialSupplierCreateCommand.CreateSummary(nonce,absence,null,null,
                RetainedOldSupplier(nonce),Guid.NewGuid(),owner);
        });
        var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
        Check(SqlWriteReceipt.IsConfirmed(owner,command.Intent,result),"Could not create the retained-plan native fixture: "+
            result.ErrorType+"/"+result.SqlErrorNumber);
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,command.Intent,result);
        var created=command.DecodeWorkbookArtifact(receipt.GeneratedIdentity!,new(command.Intent)).Single();
        var initial=ReadRetained(cs,nonce,root);
        Check(initial.ProcurementId==created.Id && initial.Supplier?.Id==created.Supplier.Id &&
            initial.Supplier?.Name==RetainedOldSupplier(nonce) &&
            initial.UpdatedAt==created.UpdatedAt && initial.UpdatedBy==created.UpdatedBy,
            "The retained-plan seed is not the first native confirmed ordinary buy plan.");
        CheckRetainedPlanVariant(cs,nonce,seed,clear:false,pass);
        CheckRetainedPlanVariant(cs,nonce,seed,clear:true,pass);
        // Keep the fixture's original existing plan. Its own inverse would
        // require the latest exact touch, not the old creation's stale receipt.
    }

    private static void CheckLegal(string cs,string nonce,LegalSeed seed,Action<string> pass)
    {
        var baseline=ReadLegalNative(cs,nonce,seed);
        var name="s1_staged_workbook_"+(seed.Kind=="kp"?"company_kp":"legal_main");
        Check(baseline.Name==LegalName && baseline.Catalogs.Count==1 && baseline.Catalogs[baseline.CatalogKey]==baseline.Catalog,
            "Legal workbook seed must start with exactly one old catalogue and a free new key.");
        var session=Guid.NewGuid();var group=Guid.NewGuid();
        var fault=CaptureLegal(cs,nonce,seed,Guid.NewGuid(),session,group);
        LateLinkedJournalRollback(cs,nonce,fault,seed.Root,()=>SameLegalAll(baseline,ReadLegalNative(cs,nonce,seed)));
        pass(name+"_late_terminal_rolls_back_catalog_and_header");
        var next=CaptureLegal(cs,nonce,seed,Guid.NewGuid(),session,group);
        var stale=CaptureLegal(cs,nonce,seed,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var before=JournalCount(cs,nonce);
        SqlWriteExecutionResult ConfirmLegal(SqlMixedCellWriteCommand command,SqlWriteExecutionResult result)=>
            Confirm(cs,nonce,seed.Contract,command,session,result);
        SqlWriteExecutionResult Save(SqlMixedCellWriteCommand command)=>ConfirmLegal(command,SqlWriteExecutor.Execute(cs,command.Intent,command));
        var saved=Save(next.Outer);
        var receipt=SqlWriteReceipt.RequireConfirmed(session,next.Outer.Intent,saved);
        var after=ReadLegalNative(cs,nonce,seed);
        var artifacts=Decode(next,receipt,nonce);
        var identity=(SqlEstimateIdentityCommand)next.Parts.Single(p=>p.PartKind==SqlSummaryWorkbookPartKind.Identity).NativeAdapter;
        var delta=identity.DecodeProof(artifacts[SqlSummaryWorkbookPartKind.Identity],new(identity.Intent))[seed.Root];
        Check(JournalCount(cs,nonce)==before+1 && delta.Before==baseline.Catalog && delta.After==after.Catalog &&
            after.Catalog>0 && baseline.Catalog!=after.Catalog && after.Name==LegalChanged(nonce) && after.Unit==baseline.Unit &&
            after.CatalogKey==Catalog.Key(after.Name,after.Unit) && after.Catalogs.Count==baseline.Catalogs.Count+1 &&
            after.Catalogs[baseline.CatalogKey]==baseline.Catalog && after.Catalogs[after.CatalogKey]==after.Catalog &&
            after.Transport.SequenceEqual(new[]{SqlWriteValue.From(31.125d),SqlWriteValue.From(42.125d),SqlWriteValue.From("")}) &&
            after.Unchanged.SequenceEqual(baseline.Unchanged) && artifacts[SqlSummaryWorkbookPartKind.Transport].Length==0,
            "Legal native catalogue, header transport cost/sale/note, protected peer or outer receipt was not exact.");
        var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,next.Outer);
        ConfirmLegal(next.Outer,recovered);
        Check(recovered.AlreadyRecorded && SqlWriteReceipt.RequireConfirmed(session,next.Outer.Intent,recovered).GeneratedIdentity!.SequenceEqual(receipt.GeneratedIdentity!) &&
            JournalCount(cs,nonce)==before+1 && SameLegalAll(after,ReadLegalNative(cs,nonce,seed)),
            "Typed legal recovery changed the native owner, protected peer or existing generated proof.");
        Check(SqlWriteExecutor.Execute(cs,stale.Outer.Intent,stale.Outer).State==SqlWriteExecutionState.Rejected &&
            SameLegalAll(after,ReadLegalNative(cs,nonce,seed)),"Stale legal workbook overwrote native identity/header.");
        pass(name+"_catalog_transport_one_receipt_recovery_stale_peer");
        var inverse=next.Outer.CreateInverse(session,recovered,Guid.NewGuid());
        var undone=Save(inverse);
        Check(SameLegalBusiness(baseline,ReadLegalNative(cs,nonce,seed)),"Legal inverse lost the old native catalogue/header or changed a protected peer.");
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Save(redo);
        Check(SameLegalAll(after,ReadLegalNative(cs,nonce,seed)),"Legal redo did not restore the same physical generated catalogue/header.");
        var reset=redo.CreateInverse(session,redone,Guid.NewGuid());
        Save(reset);
        Check(SameLegalBusiness(baseline,ReadLegalNative(cs,nonce,seed)),"Legal final inverse lost native baseline.");
        pass(name+"_own_undo_redo_protected_peer");
    }

    internal static string[] Run(string cs,string nonce,SqlConnection conn,Seed seed)
    {
        var outcomes=new List<string>();
        void Pass(string name){outcomes.Add(name);Console.WriteLine("PASS "+name);}
        var kinds=new[]{SqlMixedCellWriteCommand.FixtureKind,SqlSchema32NoteCommand.CommandKind,
            SqlMaterialSupplierCreateCommand.FixtureKind,SqlTotalsArticleCommand.FixtureKind};
        void Enable(bool value)
        {
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind IN (@mixed,@identity,@supplier,@transport);",conn);
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=value;
            var parameters=new[]{"@mixed","@identity","@supplier","@transport"};
            for(var i=0;i<kinds.Length;i++)cmd.Parameters.Add(parameters[i],SqlDbType.NVarChar,64).Value=kinds[i];
            Check(cmd.ExecuteNonQuery()==kinds.Length,"Missing exact staged workbook adapter registry.");
        }
        Enable(true);
        try
        {
            // Independent opt-in profile; do not make previous ordinary/retained
            // scenario results depend on the newly reviewed direct legal route.
            if(seed.Legal is {} legal){CheckLegal(cs,nonce,legal,Pass);return outcomes.ToArray();}
            var session=Guid.NewGuid();var group=Guid.NewGuid();var baseline=ReadNative(cs,nonce,seed);
            Check(baseline.Purchases.Count==0 && baseline.Catalogs.Count==2 && baseline.Suppliers.Count==0 &&
                baseline.Positions[seed.B].Order<baseline.Positions[seed.A].Order,"Invalid native workbook seed.");
            var late=Capture(cs,nonce,seed,Guid.NewGuid(),session,group);
            LateRollback(cs,nonce,seed,late,baseline);Pass("s1_staged_workbook_late_terminal_rolls_back_all_members_and_ids");

            var next=Capture(cs,nonce,seed,Guid.NewGuid(),session,group);
            var peerSession=Guid.NewGuid();
            var stale=Capture(cs,nonce,seed,Guid.NewGuid(),peerSession,Guid.NewGuid());
            var journalBefore=JournalCount(cs,nonce);
            var saved=Confirm(cs,nonce,seed,next.Outer,session,SqlWriteExecutor.Execute(cs,next.Outer.Intent,next.Outer));
            var receipt=SqlWriteReceipt.RequireConfirmed(session,next.Outer.Intent,saved);
            var after=ReadNative(cs,nonce,seed);
            Check(JournalCount(cs,nonce)==journalBefore+1,"Staged workbook recorded multiple child journals.");
            VerifyForwardMappings(next,receipt,baseline,after,seed,nonce);
            Pass("s1_staged_workbook_forward_generated_ids_native_match");
            // Ordinary intent-only reconciliation deliberately does not own
            // the generated envelope. Use the exact staged adapter to read
            // and validate the separate durable proof without resubmitting DML.
            var reconciled=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,next.Outer);
            Check(reconciled.AlreadyRecorded,"Exact typed workbook recovery did not observe the original journal: "+
                reconciled.State+"/"+reconciled.ErrorType+"/"+reconciled.SqlErrorNumber);
            Confirm(cs,nonce,seed,next.Outer,session,reconciled);
            Check(SqlWriteReceipt.RequireConfirmed(session,next.Outer.Intent,reconciled).GeneratedIdentity is {} recovered &&
                recovered.SequenceEqual(receipt.GeneratedIdentity!),"Exact workbook generated artifact was not recovered from one journal.");
            Check(JournalCount(cs,nonce)==journalBefore+1 && SameAll(after,ReadNative(cs,nonce,seed)),
                "Typed reconciliation changed data or created another durable journal.");
            Pass("s1_staged_workbook_native_catalog_procurement_order_and_transport_one_receipt");
            Check(SqlWriteExecutor.Execute(cs,stale.Outer.Intent,stale.Outer).State==SqlWriteExecutionState.Rejected &&
                SameAll(after,ReadNative(cs,nonce,seed)),"Stale independent workbook overwrote native member state.");
            Pass("s1_staged_workbook_stale_peer_refuses_whole_operation");

            var inverse=next.Outer.CreateInverse(session,reconciled,Guid.NewGuid());
            var undone=Confirm(cs,nonce,seed,inverse,session,SqlWriteExecutor.Execute(cs,inverse.Intent,inverse));
            var restored=ReadNative(cs,nonce,seed);
            Check(SameBusiness(baseline,restored),"Own workbook undo did not restore all exact native values and first-procurement absence.");
            var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
            var redone=Confirm(cs,nonce,seed,redo,session,SqlWriteExecutor.Execute(cs,redo.Intent,redo));
            var again=ReadNative(cs,nonce,seed);
            Check(SameMap(after.Positions,again.Positions) && after.Transport.SequenceEqual(again.Transport) &&
                again.Purchases.Keys.ToHashSet().SetEquals(after.Purchases.Keys) &&
                again.Purchases.All(pair=>pair.Value.SupplierId==after.Purchases[pair.Key].SupplierId &&
                    pair.Value.Name==after.Purchases[pair.Key].Name),"Workbook redo lost a generated root or native header.");
            var finalUndo=redo.CreateInverse(session,redone,Guid.NewGuid());
            Confirm(cs,nonce,seed,finalUndo,session,SqlWriteExecutor.Execute(cs,finalUndo.Intent,finalUndo));
            Check(SameBusiness(baseline,ReadNative(cs,nonce,seed)),"Final own inverse lost native baseline.");
            Pass("s1_staged_workbook_own_undo_redo_and_exact_native_reset");
            CheckFirstLink(cs,nonce,seed,Pass);
            CheckRetainedPlan(cs,nonce,seed,Pass);
            CheckGrouped(cs,nonce,seed,Pass);
            return outcomes.ToArray();
        }
        finally{Enable(false);}
    }
}
