using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using PriceSeries=GmcSmeta.Core.Db.SqlFinancialGraphCommand.LinkedLiteralPriceSeries;
using QuantitySeries=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedQuantitySeries;
using CopyWitness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;
using Indexes=GmcSmeta.Core.Db.SqlFinancialGraphCommand.AddressedLinkedSale.Indexes;
using Addressed=GmcSmeta.Core.Db.SqlFinancialGraphCommand.AddressedLinkedSale;

namespace GmcSmeta.App.Checks;

// Native read-only differential of two orders for the same existing linked
// opening proofs. No writer executes, no production code or query changes.
internal static partial class RuntimePaletteWorktablePlanChecks
{
    internal const string LinkedMetadataLoanFlag="GMC_INPUT_LINKED_METADATA_LOAN_DIFFERENTIAL";
    internal const string LinkedMetadataLoanManifestFlag="GMC_INPUT_LINKED_METADATA_LOAN_MANIFEST";
    internal static bool LinkedMetadataLoanRequested=>Env(LinkedMetadataLoanFlag)=="1";
    private const int LoanDocument=13;
    private static string LoanMarker=>Path.Combine(DirectoryPath,GuidPin.ToString("N")+".linked-metadata-loan-doc13.readonly.consumed");
    private static readonly (int Doc,string MarkerSha,string LogSha)[] PriorJoins=
    [
        (13,"DA69AF4AE3E59B97F9C863CCA9ECA054356D6F0DAADE38F1E0DF9FF411AB1A98","F12B07CC72FB21DDBCD95ED5C5D01F23E1D26FCE6AD910A6B602A67C7CCBEE02"),
        (27,"28D30A250A22982892DBE99540CC0BC6B498989539356DBD5096EA94B94E96ED","8C2B89F0E31F2B936B8426F4478CD29028836207C1DF2C341073EBC0EF8EA006")
    ];
    private const string PriorOpenMarkerSha="9A3B35D3DAC0E98077C8365B583C74EF714D8D85CB6EE7E7E7472ECAF87925CF",
        PriorOpenLogSha="B508016C06702E9A5278D6D5C551AE8E46370F90622ACA7C57849AFAAF59C8D2";
    private static void LN(bool condition,string cause){if(!condition)throw new InvalidOperationException("LINKED_METADATA_LOAN "+cause);}
    private static void RequireLoanPrior()
    {
        RequirePriorPlans();
        foreach(var prior in PriorJoins)
        {
            string marker=Path.Combine(DirectoryPath,GuidPin.ToString("N")+$".palette-parent-join-doc{prior.Doc}.readonly.consumed");
            string log=Path.Combine(DirectoryPath,$"linkedQty30C-palette-parent-join-doc{prior.Doc}-runtime.log");
            LN(File.Exists(marker)&&File.Exists(log)&&Hash(File.ReadAllBytes(marker))==prior.MarkerSha&&
                Hash(File.ReadAllBytes(log))==prior.LogSha,"previous independently completed native differential changed");
        }
        var openMarker=Path.Combine(DirectoryPath,GuidPin.ToString("N")+".palette-opening-candidate-repeat-doc13.readonly.consumed");
        var openLog=Path.Combine(DirectoryPath,"linkedQty30C-palette-opening-candidate-repeat-doc13-live","runtime.log");
        LN(File.Exists(openMarker)&&File.Exists(openLog)&&Hash(File.ReadAllBytes(openMarker))==PriorOpenMarkerSha&&
            Hash(File.ReadAllBytes(openLog))==PriorOpenLogSha,"prior actual linked WPF opening evidence changed");
    }
    internal static void ValidateLinkedMetadataLoanSelector()
    {
        if(Environment.GetEnvironmentVariable(LinkedMetadataLoanFlag) is not null||Environment.GetEnvironmentVariable(LinkedMetadataLoanManifestFlag) is not null)
            RequireLinkedMetadataLoan(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT"),CultureInfo.InvariantCulture));
    }
    private static void RequireLinkedMetadataLoan(string connection,int document)
    {
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){LinkedMetadataLoanFlag,LinkedMetadataLoanManifestFlag,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID"};
        var cs=new SqlConnectionStringBuilder(connection);
        var path=Path.GetFullPath(Env(LinkedMetadataLoanManifestFlag));
        var expected=Path.Combine(DirectoryPath,"linkedQty30C-linked-metadata-loan-readonly-manifest.json");
        LN(LinkedMetadataLoanRequested&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&cs.DataSource=="localhost"&&cs.InitialCatalog==Database&&
            cs.IntegratedSecurity&&!cs.TrustServerCertificate&&document==LoanDocument&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==GuidPin&&Env("GMC_COST_DEPLOYMENT")==Deployment&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==Epoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!="")&&string.Equals(path,expected,StringComparison.OrdinalIgnoreCase)&&
            File.Exists(PriorMarker)&&!File.Exists(LoanMarker),"exact independent read-only fixture selector");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));var m=manifest.RootElement;
        string M(string field)=>m.GetProperty(field).GetString()??"";
        var priorBytes=File.ReadAllBytes(PriorMarker);
        using var prior=JsonDocument.Parse(priorBytes);var p=prior.RootElement;
        (int,string,string)[] Proofs(string field)=>m.GetProperty(field).EnumerateArray().Select(x=>(x.GetProperty("Document").GetInt32(),
            x.GetProperty("MarkerSha256").GetString()!,x.GetProperty("LogSha256").GetString()!)).ToArray();
        LN(M("Mode")=="linked-metadata-loan-readonly"&&M("Database")==Database&&M("DataSource")=="localhost"&&
            Guid.Parse(M("DatabaseGuid"))==GuidPin&&Guid.Parse(M("Epoch"))==Epoch&&M("Deployment")==Deployment&&
            Guid.Parse(M("PriorWriteSession"))==PriorSession&&m.GetProperty("PriorJournal").GetInt32()==60&&
            m.GetProperty("Documents").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual([13])&&
            m.GetProperty("PriorTracking").GetInt64()==60&&Proofs("PriorReadProofs").SequenceEqual(PriorReads)&&
            Proofs("PriorPlanProofs").SequenceEqual(PriorPlans)&&Proofs("PriorJoinProofs").SequenceEqual(PriorJoins)&&
            M("PriorOpenMarkerSha256")==PriorOpenMarkerSha&&M("PriorOpenLogSha256")==PriorOpenLogSha&&
            M("PriorWriteMarkerSha256")==PriorMarkerSha256&&Hash(priorBytes)==PriorMarkerSha256&&
            Guid.Parse(p.GetProperty("guid").GetString()!)==GuidPin&&Guid.Parse(p.GetProperty("epoch").GetString()!)==Epoch&&
            p.GetProperty("deployment").GetString()==Deployment&&Guid.Parse(p.GetProperty("session").GetString()!)==PriorSession&&
            p.GetProperty("mode").GetString()=="linked-rest-qty30-held"&&p.GetProperty("document").GetInt32()==13&&
            p.GetProperty("ids").GetArrayLength()==30,"exact original write and prior read evidence");
        RequireLoanPrior();
    }

    private const BindingFlags LoanPrivate=BindingFlags.Instance|BindingFlags.NonPublic;
    private static T LoanField<T>(object source,string name)
    {
        var field=source.GetType().GetField(name,LoanPrivate);
        LN(field is not null&&field.GetValue(source) is T,"exact reviewed private test oracle field "+name);
        return (T)field!.GetValue(source)!;
    }
    private static object? LoanProperty(object source,string name)
    {
        var prop=source.GetType().GetProperty(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
        LN(prop is not null,"exact reviewed test oracle property "+name);
        return prop!.GetValue(source);
    }
    private static string IndexDigest(Indexes value)
    {
        var names=LoanField<string[]>(value,"names");
        LN(names.Length==8&&names.All(n=>!string.IsNullOrEmpty(n)),"exact eight-slot ordered native index metadata");
        return SqlWriteFingerprint.ComputeEvidence(w=>{w.Write(names.Length);foreach(string n in names)w.Write(n);});
    }
    private static Indexes NativeCopyIndexes(CopyWitness[] copies,SqlFinancialGraphOriginal financial,
        SqlFeedSnapshot.OwnedProjectionCheckpoint cp)
    {
        LN(copies.Length>0&&copies.All(w=>w.IsNativeFor(financial,cp.Cursor,w.Root)),"exact native positive rest witnesses");
        var first=LoanField<Indexes>(copies[0],"indexes");
        LN(copies.All(w=>ReferenceEquals(LoanField<Indexes>(w,"indexes"),first)),"one actually decoded index object in native copy packet");
        _=IndexDigest(first);
        return first;
    }
    private sealed class LoanSeal
    {
        private readonly SqlConnection conn;private readonly SqlTransaction tx;private readonly SqlFinancialGraphOriginal original;
        private readonly SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint;private readonly EstimateDocument document;
        private readonly Indexes indexes;
        private LoanSeal(SqlConnection c,SqlTransaction t,SqlFinancialGraphOriginal o,SqlFeedSnapshot.OwnedProjectionCheckpoint cp,
            EstimateDocument d,Indexes i)=>(conn,tx,original,checkpoint,document,indexes)=(c,t,o,cp,d,i);
        // Test-only seal: constructed only directly after the actual native
        // CaptureEligible call below (never by manufacturing an index list).
        internal static LoanSeal? Create(SqlConnection c,SqlTransaction t,SqlFinancialGraphOriginal o,
            SqlFeedSnapshot.OwnedProjectionCheckpoint cp,EstimateDocument d,CopyWitness[]? native)
        {
            if(native is not {Length:>0}||!ReferenceEquals(t.Connection,c)||t.IsolationLevel!=IsolationLevel.Snapshot||
                !o.IsLinkedReadIn(t)||!cp.IsLinkedReadIn(t)||cp.Cursor.IsPartial||cp.Cursor.ProtocolEpoch!=o.Identity.ProtocolEpoch||
                !cp.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)||o.Identity.ContractId!=d.ContractId||
                !d.MoneyFromStages||d.Locked||native.Any(w=>!w.IsNativeFor(o,cp.Cursor,w.Root)))return null;
            return new(c,t,o,cp,d,NativeCopyIndexes(native,o,cp));
        }
        internal Indexes? In(SqlConnection c,SqlTransaction t,SqlFinancialGraphOriginal o,
            SqlFeedSnapshot.OwnedProjectionCheckpoint cp,EstimateDocument d)=>
            ReferenceEquals(conn,c)&&ReferenceEquals(tx,t)&&ReferenceEquals(t.Connection,conn)&&t.IsolationLevel==IsolationLevel.Snapshot&&
            ReferenceEquals(original,o)&&ReferenceEquals(checkpoint,cp)&&ReferenceEquals(checkpoint.Cursor,cp.Cursor)&&
            ReferenceEquals(document,d)&&o.IsLinkedReadIn(t)&&cp.IsLinkedReadIn(t)?indexes:null;
    }

    private sealed record LoanStats(bool Known,int Statements,long Reads,long Lob,long Cpu,long Elapsed,long CompileCpu,long CompileElapsed,double Client);
    private sealed record LoanMeasure(int Trips,LoanStats Stats);
    private static LoanStats LoanNativeStatistics(IReadOnlyList<string> messages,double elapsed,int expectedStatements)
    {
        if(expectedStatements==0)return new(messages.Count==0,0,0,0,0,0,0,0,elapsed);
        var groups=new List<Metric>();var current=new List<string>();
        foreach(string message in messages)
        {
            current.Add(message);
            if(Regex.IsMatch(message,@"^\s*(Время работы SQL Server:|SQL Server Execution Times:)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            {
                groups.Add(NativeStatistics(current,0));current.Clear();
            }
        }
        // No guessed CPU/duration from double-counted or unrecognized batch
        // messages: only one exact execution message per expected SELECT.
        bool known=current.Count==0&&groups.Count==expectedStatements&&groups.All(m=>m.Known);
        return new(known,groups.Count,groups.Sum(m=>m.Reads),groups.Sum(m=>m.Lob),groups.Sum(m=>m.Cpu),
            groups.Sum(m=>m.Elapsed),groups.Sum(m=>m.CompileCpu),groups.Sum(m=>m.CompileElapsed),elapsed);
    }
    private static (T Value,LoanMeasure Metric) MeasureLoan<T>(SqlConnection conn,Func<T> action,int expectedTrips,int expectedStatements)
    {
        conn.ResetStatistics();var messages=new List<string>();
        void Message(object sender,SqlInfoMessageEventArgs args){foreach(SqlError e in args.Errors)messages.Add(e.Message);}
        conn.InfoMessage+=Message;var watch=Stopwatch.StartNew();
        T value;
        try{value=action();}
        catch(SqlException ex){throw new InvalidOperationException("LINKED_METADATA_LOAN native diagnostic SQL error "+ex.Number.ToString(CultureInfo.InvariantCulture));}
        finally{conn.InfoMessage-=Message;}
        watch.Stop();
        int trips=Convert.ToInt32(conn.RetrieveStatistics()["ServerRoundtrips"],CultureInfo.InvariantCulture);
        LN(trips==expectedTrips,"actual native roundtrip count differs");
        return (value,new(trips,LoanNativeStatistics(messages,watch.Elapsed.TotalMilliseconds,expectedStatements)));
    }
    private sealed record LoanSide(PriceSeries Prices,QuantitySeries Quantities,CopyWitness[] Copies,Indexes Metadata,
        LoanSeal? Loan,LoanMeasure PriceMeasure,LoanMeasure NoCopy,LoanMeasure CopiesMeasure,LoanMeasure QuantityMeasure)
    {
        internal int Trips=>PriceMeasure.Trips+NoCopy.Trips+CopiesMeasure.Trips+QuantityMeasure.Trips;
        internal LoanStats Total
        {
            get
            {
                var m=new[]{PriceMeasure.Stats,NoCopy.Stats,CopiesMeasure.Stats,QuantityMeasure.Stats};
                return new(m.All(x=>x.Known),m.Sum(x=>x.Statements),m.Sum(x=>x.Reads),m.Sum(x=>x.Lob),m.Sum(x=>x.Cpu),
                    m.Sum(x=>x.Elapsed),m.Sum(x=>x.CompileCpu),m.Sum(x=>x.CompileElapsed),m.Sum(x=>x.Client));
            }
        }
    }

    private static Dictionary<long,object> PriceRoots(PriceSeries series)
    {
        LN(series.IsAddressedOnly&&!series.IsHistorical&&series.RootOnlyPrice,
            "actual addressed literal price root series required to compare its metadata");
        var dictionary=LoanField<IEnumerable>(series,"roots");
        var roots=new Dictionary<long,object>();
        foreach(object item in dictionary)
        {
            LN(LoanProperty(item,"Key") is long id&&id>0&&LoanProperty(item,"Value") is not null,"native price root dictionary shape");
            roots.Add((long)LoanProperty(item,"Key")!,LoanProperty(item,"Value")!);
        }
        LN(roots.Count>0,"actual independent addressed price roots");
        return roots;
    }
    private static Addressed PriceProof(object root)
    {
        LN(LoanProperty(root,"Addressed") is Addressed {FixedOnly:true},"exact fixed-only addressed root proof");
        return (Addressed)LoanProperty(root,"Addressed")!;
    }
    private static Indexes PriceIndexes(PriceSeries series)
    {
        var roots=PriceRoots(series);
        var values=roots.Values.Select(r=>LoanField<Indexes>(PriceProof(r),"indexes")).ToArray();
        LN(values.Length>0&&values.All(i=>ReferenceEquals(i,values[0])),"one native linked price metadata object");
        return values[0];
    }
    private static bool SameCells(IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> a,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> b)=>
        a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var value)&&value.Equals(x.Value));
    private static bool SameSet(object? a,object? b)=>a is null?b is null:
        a is IReadOnlySet<long> s&&b is IReadOnlySet<long> t&&s.SetEquals(t);
    private static void ComparePrices(PriceSeries a,PriceSeries b,SqlFinancialGraphOriginal basis,EstimateDocument document,
        Indexes nativeA,Indexes nativeB,CancellationToken token)
    {
        LN(nativeA.SameAs(nativeB)&&IndexDigest(nativeA)==IndexDigest(nativeB)&&ReferenceEquals(PriceIndexes(a),nativeA)&&
            ReferenceEquals(PriceIndexes(b),nativeB),"exact index metadata values/order and retained native objects");
        var ar=PriceRoots(a);var br=PriceRoots(b);
        LN(ar.Keys.ToHashSet().SetEquals(br.Keys)&&ReferenceEquals(LoanField<SqlFinancialGraphOriginal>(a,"basis"),basis)&&
            ReferenceEquals(LoanField<SqlFinancialGraphOriginal>(b,"basis"),basis)&&ReferenceEquals(LoanField<EstimateDocument>(a,"document"),document)&&
            ReferenceEquals(LoanField<EstimateDocument>(b,"document"),document),"exact root selector/graph/display");
        foreach(var (id,root) in ar)
        {
            token.ThrowIfCancellationRequested();var other=br[id];
            LN(ReferenceEquals(LoanProperty(root,"Row"),LoanProperty(other,"Row"))&&
                ReferenceEquals(LoanProperty(root,"Proof"),LoanProperty(other,"Proof"))&&
                Equals(LoanProperty(root,"Price"),LoanProperty(other,"Price"))&&Equals(LoanProperty(root,"Map"),LoanProperty(other,"Map"))&&
                SameSet(LoanProperty(root,"StagePrices"),LoanProperty(other,"StagePrices")),"exact native retained root/price/map/stage selector");
            var x=PriceProof(root);var y=PriceProof(other);
            LN(x.Position==id&&y.Position==id&&ReferenceEquals(x.RootProof,y.RootProof)&&
                ReferenceEquals(LoanField<SqlFinancialGraphOriginal>(x,"basis"),basis)&&ReferenceEquals(LoanField<SqlFinancialGraphOriginal>(y,"basis"),basis)&&
                ReferenceEquals(LoanField<Indexes>(x,"indexes"),nativeA)&&ReferenceEquals(LoanField<Indexes>(y,"indexes"),nativeB)&&
                LoanField<IEnumerable>(x,"stages").Cast<object>().SequenceEqual(LoanField<IEnumerable>(y,"stages").Cast<object>())&&
                LoanField<IEnumerable>(x,"copies").Cast<object>().SequenceEqual(LoanField<IEnumerable>(y,"copies").Cast<object>())&&
                SameCells(LoanField<IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>>(x,"membership"),LoanField<IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>>(y,"membership"))&&
                new[]{"price","qty","map"}.All(f=>LoanField<SqlWriteValue>(x,f).Equals(LoanField<SqlWriteValue>(y,f))),
                "exact addressed dependency/membership/raw operand witness");
        }
        EstimateRow? first=null;
        foreach(var row in document.PositionsInOrder)
        {
            token.ThrowIfCancellationRequested();
            bool can=a.CanReserve(basis,document,row);
            LN(can==b.CanReserve(basis,document,row)&&can==ar.ContainsKey(row.Id),"exact every displayed price admission");
            string sample=row.Price==1m?"2":"1";
            bool aa=a.TryLiteral(basis,document,row,sample,out var x),bb=b.TryLiteral(basis,document,row,sample,out var y);
            LN(aa==bb&&Equals(x,y)&&!a.TryLiteral(basis,document,row,"=1+1",out _)&&!b.TryLiteral(basis,document,row,"=1+1",out _),
                "exact literal/negative price policy");
            if(aa&&first is null)first=row;
        }
        LN(first is not null,"actual admissible price sample");
        var operation=Guid.NewGuid();var session=Guid.NewGuid();
        string input=first!.Price==1m?"2":"1";
        // Pure command construction only: no queue, no DML or journal.
        var left=a.Prepare(basis,document,first,input,operation,session);
        var right=b.Prepare(basis,document,first,input,operation,session);
        LN(left.IsAddressedLinkedSale&&right.IsAddressedLinkedSale&&left.Intent.RequestFingerprint==right.Intent.RequestFingerprint&&
            left.Intent.Changes.SequenceEqual(right.Intent.Changes),"exact in-memory actual addressed intent");
    }

    private static void CompareQuantities(LoanSide a,LoanSide b,SqlEstimateIdentityOriginal identity,SqlFinancialGraphOriginal basis,
        EstimateDocument document,SqlFeedSnapshot.OwnedProjectionCheckpoint cp,CancellationToken token)
    {
        LN(a.Quantities.HasRestCopies&&b.Quantities.HasRestCopies&&a.Copies.Length==b.Copies.Length&&
            a.Copies.Select(c=>c.Root).SequenceEqual(b.Copies.Select(c=>c.Root)),"exact native retained copy selector/order");
        foreach(var (x,y) in a.Copies.Zip(b.Copies))
            LN(x.IsNativeFor(basis,cp.Cursor,x.Root)&&y.IsNativeFor(basis,cp.Cursor,y.Root)&&x.Root==y.Root&&x.Copy==y.Copy&&
                x.RestStage==y.RestStage&&x.FixedStage==y.FixedStage&&x.FixedSum==y.FixedSum&&SameCells(x.NativeValues,y.NativeValues),
                "exact native positive copy raw/dependency fields");
        EstimateRow? first=null;
        foreach(var row in document.PositionsInOrder)
        {
            token.ThrowIfCancellationRequested();
            LN(a.Quantities.CanReserve(identity,basis,document,cp.Cursor,row)==b.Quantities.CanReserve(identity,basis,document,cp.Cursor,row)&&
                a.Quantities.HasRestCopy(row.Id)==b.Quantities.HasRestCopy(row.Id),"exact every displayed quantity admission");
            string sample=row.Qty==1m?"2":"1";
            bool aa=a.Quantities.TryLiteral(identity,basis,document,cp.Cursor,row,sample,out var x),
                bb=b.Quantities.TryLiteral(identity,basis,document,cp.Cursor,row,sample,out var y);
            LN(aa==bb&&Equals(x,y)&&!a.Quantities.TryLiteral(identity,basis,document,cp.Cursor,row,"=1+1",out _)&&
                !b.Quantities.TryLiteral(identity,basis,document,cp.Cursor,row,"=1+1",out _),"exact literal/negative linked quantity policy");
            if(aa&&first is null)first=row;
        }
        LN(first is not null,"actual admissible rest quantity sample");
        var operation=Guid.NewGuid();var session=Guid.NewGuid();
        string input=first!.Qty==1m?"2":"1";
        var left=a.Quantities.Prepare(identity,basis,document,cp.Cursor,first,input,operation,session);
        var right=b.Quantities.Prepare(identity,basis,document,cp.Cursor,first,input,operation,session);
        LN(left.IsLinkedRestCopyQuantity&&right.IsLinkedRestCopyQuantity&&left.Intent.RequestFingerprint==right.Intent.RequestFingerprint&&
            left.Intent.Changes.SequenceEqual(right.Intent.Changes),"exact in-memory actual copied quantity intent");
    }

    internal static int RunLinkedMetadataLoan(string connection,string nonce,int document)
    {
        RequireLinkedMetadataLoan(connection,document);
        LN(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"actual owned native lease");
        Journal? firstJournal=null;SqlWriteFeedCursor? firstCursor=null;IReadOnlySet<string>? firstKinds=null;
        SqlFinancialGraphOriginal? firstGraph=null;SqlEstimateIdentityOriginal? firstIdentity=null;EstimateDocument? firstDocument=null;
        int result;
        try
        {
        result=SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
        {
            using(var target=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND @@SERVERNAME=@server AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                target.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=Database;
                target.Parameters.Add("@server",SqlDbType.NVarChar,128).Value=Environment.MachineName;
                target.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=GuidPin;
                target.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=Deployment;
                target.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=Epoch;
                LN(target.ExecuteScalar() is true,"actual exact restored database and epoch");
            }
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token,sealLinkedRead:true);
            var before=ReadJournal(conn,tx,token);
            LN(!cp.HistoryLost&&!cp.Cursor.IsPartial&&cp.Cursor.Version==60&&cp.Cursor.ProtocolEpoch==Epoch&&cp.IsLinkedReadIn(tx)&&
                before.Digest=="0226F0734B4A1A5EBA689D384A365C071F0F639A9749E276C0A7D085E149C06B"&&
                cp.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind),"actual complete native restored J60/checkpoint");
            (firstJournal,firstCursor,firstKinds)=(before,cp.Cursor,cp.EnabledKinds);
            var basis=SqlFinancialGraphOriginal.Capture(conn,tx,LoanDocument,nonce,estimateCells:true,sealLinkedRead:true);
            var owner=basis.Identity;
            var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,owner,token,estimateCells:true);
            var (dto,metadata)=EstimateReader.ReadSqlDocumentAsync(conn,LoanDocument,token,tx,includeDiscount:true,captureNativeSectionOrders:true,
                withMetadata:true).GetAwaiter().GetResult();
            LN(owner is {ContractId:13,ObjectId:2,Kind:"kp",CompanyId:2,Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&
                owner.ProtocolEpoch==Epoch&&basis.IsLinkedReadIn(tx)&&basis.Graph.HasCompleteNativeSnapshot&&basis.Graph.HasOtherContract&&
                basis.Graph.Cells.Count==79255&&basis.AddressedPurchases is {Count:>0}&&basis.EstimateCells&&basis.SummaryLink is null&&
                identity.Owner==owner&&identity.Rows.Count==2698&&metadata is {Id:13,ObjectId:2,Kind:"kp",CompanyId:2,StageOf:null,StageRest:false,Locked:false,IsKpArchived:false}&&
                dto.ContractId==13&&dto.Positions==2698&&dto.NativePositionOrders?.Count==2698&&dto.MoneyFromStages&&dto.SmrMode=="sum"&&!dto.Locked&&
                QuantitySeries.PositiveNoCopyExclusion(basis.Graph,dto,token),
                "exact actual linked owner, identity, complete native graph, same Snapshot and positive no-copy exclusion");
            (firstGraph,firstIdentity,firstDocument)=(basis,identity,dto);
            using(var marker=new FileStream(LoanMarker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(marker,new{mode="linked-metadata-loan-readonly",document,guid=GuidPin,epoch=Epoch,journal=60,ct=60,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            Console.WriteLine($"LINKED_LOAN_OWNER doc={document} owner=2 company=2 graph=79255 identity=2698 positions=2698 journal=60 ct=60 same_snapshot=True no_copy_exclusion=True");
            conn.StatisticsEnabled=true;
            using(var enable=new SqlCommand("SET STATISTICS IO ON; SET STATISTICS TIME ON;",conn,tx))enable.ExecuteNonQuery();
            try
            {
                PriceSeries? PriceWithLoan(LoanSeal? seal,SqlFeedSnapshot.OwnedProjectionCheckpoint supplied)
                {
                    var indexes=seal?.In(conn,tx,basis,supplied,dto);
                    return indexes is null?PriceSeries.CaptureNative(conn,tx,basis,dto,token):
                        PriceSeries.Capture(basis,dto,token,indexes);
                }
                LoanSide RunSide(bool loanFirst)
                {
                    (PriceSeries? Value,LoanMeasure Metric)? price=null;
                    if(!loanFirst)price=MeasureLoan(conn,()=>PriceSeries.CaptureNative(conn,tx,basis,dto,token),1,1);
                    var noCopy=MeasureLoan(conn,()=>QuantitySeries.Capture(conn,tx,identity,basis,dto,cp.Cursor,token,cp),0,0);
                    LN(noCopy.Value is null,"actual positive no-copy exclusion without a no-copy query");
                    var rest=MeasureLoan(conn,()=>CopyWitness.CaptureEligible(conn,tx,basis,cp,dto,token),1,2);
                    var copies=rest.Value;
                    LN(copies is {Length:>=30}&&copies.Any(c=>c.Root==4496&&c.Copy==7852)&&copies.Any(c=>c.Root==4489&&c.Copy==7849)&&
                        copies.All(c=>c.RestStage==17&&c.FixedStage==14&&c.IsNativeFor(basis,cp.Cursor,c.Root)),
                        "actual exact original positive rest-copy cohort");
                    var quantity=MeasureLoan(conn,()=>QuantitySeries.CaptureRestCopies(conn,tx,identity,basis,dto,cp,copies!,token,openingSubset:true),0,0);
                    LN(quantity.Value is {HasRestCopies:true},"actual native copied quantity series");
                    var restIndexes=NativeCopyIndexes(copies!,basis,cp);
                    LoanSeal? seal=null;
                    if(loanFirst)
                    {
                        seal=LoanSeal.Create(conn,tx,basis,cp,dto,copies);
                        var loan=seal?.In(conn,tx,basis,cp,dto);
                        LN(loan is not null&&ReferenceEquals(loan,restIndexes),"exact same native Snapshot index-object loan");
                        price=MeasureLoan(conn,()=>PriceWithLoan(seal,cp),0,0);
                    }
                    LN(price.HasValue&&price.Value.Value is not null,"actual existing addressed price capture");
                    var prices=price!.Value.Value!;
                    var priceIndexes=PriceIndexes(prices);
                    LN(priceIndexes.SameAs(restIndexes)&&IndexDigest(priceIndexes)==IndexDigest(restIndexes)&&
                        (loanFirst?ReferenceEquals(priceIndexes,restIndexes):!ReferenceEquals(priceIndexes,restIndexes)),
                        "exact same ordered metadata values: baseline distinct actual SELECT objects, candidate one actual loan object");
                    var side=new LoanSide(prices,quantity.Value!,copies!,priceIndexes,seal,price.Value.Metric,noCopy.Metric,rest.Metric,quantity.Metric);
                    LN(side.Trips==(loanFirst?1:2),"exact two versus one native operations");
                    return side;
                }

                void Compare(LoanSide a,LoanSide b)
                {
                    LN(a.Metadata.SameAs(b.Metadata)&&IndexDigest(a.Metadata)==IndexDigest(b.Metadata),"exact eight-slot ordered metadata");
                    ComparePrices(a.Prices,b.Prices,basis,dto,a.Metadata,b.Metadata,token);
                    CompareQuantities(a,b,identity,basis,dto,cp,token);
                }
                var warmA=RunSide(false);var warmB=RunSide(true);Compare(warmA,warmB);
                Console.WriteLine(FormattableString.Invariant($"LINKED_LOAN_WARMUP baseline_trips={warmA.Trips} candidate_trips={warmB.Trips} baseline_compile_cpu={warmA.Total.CompileCpu} candidate_compile_cpu={warmB.Total.CompileCpu} baseline_compile_ms={warmA.Total.CompileElapsed} candidate_compile_ms={warmB.Total.CompileElapsed} excluded_from_warm=True"));
                var baseline=new List<LoanStats>();var candidate=new List<LoanStats>();
                bool[] order=[false,true,true,false,true,false,false,true];
                for(int i=0;i<order.Length;i++)
                {
                    bool loanFirst=order[i];var measured=RunSide(loanFirst);
                    Compare(warmA,measured);
                    var m=measured.Total;(loanFirst?candidate:baseline).Add(m);
                    var price=measured.PriceMeasure.Stats;var rest=measured.CopiesMeasure.Stats;
                    Console.WriteLine(FormattableString.Invariant($"LINKED_LOAN_SAMPLE order={i+1} pair={i/2+1} side={(loanFirst?"loan":"existing")} actual_trips={measured.Trips} price_trips={measured.PriceMeasure.Trips} no_copy_trips={measured.NoCopy.Trips} rest_trips={measured.CopiesMeasure.Trips} quantity_trips={measured.QuantityMeasure.Trips} exact_parity=True native_metrics={m.Known} statements={m.Statements} reads={m.Reads} lob={m.Lob} cpu={m.Cpu} server_ms={m.Elapsed} client_ms={m.Client:F3} compile_cpu={m.CompileCpu} compile_ms={m.CompileElapsed} price_reads={price.Reads} price_server_ms={price.Elapsed} rest_reads={rest.Reads} rest_server_ms={rest.Elapsed}"));
                }
                LN(baseline.Count==4&&candidate.Count==4,"exact four warm pairs");
                bool known=baseline.Concat(candidate).All(m=>m.Known);
                bool noCompile=baseline.Concat(candidate).All(m=>m.CompileCpu==0&&m.CompileElapsed==0);
                double br=Median(baseline.Select(m=>(double)m.Reads)),cr=Median(candidate.Select(m=>(double)m.Reads));
                double bt=Median(baseline.Select(m=>(double)m.Elapsed)),ct=Median(candidate.Select(m=>(double)m.Elapsed));
                double bc=Median(baseline.Select(m=>(double)m.Cpu)),cc=Median(candidate.Select(m=>(double)m.Cpu));
                double bw=Median(baseline.Select(m=>m.Client)),cw=Median(candidate.Select(m=>m.Client));
                bool gain=known&&noCompile&&cr<br&&candidate.Max(m=>m.Reads)<=baseline.Min(m=>m.Reads)&&ct<bt&&cc<=bc&&cw<bw;
                // Negative loan controls are exact stale/cloned sealed objects,
                // never fabricated native data. A null result keeps the old
                // actual standalone metadata capture, measured separately.
                var sealedLoan=warmB.Loan;
                LN(sealedLoan is not null&&sealedLoan.In(conn,tx,basis,cp,dto) is {} current&&ReferenceEquals(current,warmB.Metadata)&&
                    LoanSeal.Create(conn,tx,basis,cp,dto,null) is null&&sealedLoan.In(conn,tx,basis with {},cp,dto) is null&&
                    sealedLoan.In(conn,tx,basis,cp with {},dto) is null&&sealedLoan.In(conn,tx,basis,cp,dto with {}) is null,
                    "absent/cloned graph/checkpoint/display loan controls refused");
                var absentFallback=MeasureLoan(conn,()=>PriceWithLoan(null,cp),1,1);
                var staleFallback=MeasureLoan(conn,()=>PriceWithLoan(sealedLoan,cp with {}),1,1);
                LN(absentFallback.Value is not null&&staleFallback.Value is not null,"actual original fallback price capture");
                ComparePrices(warmA.Prices,absentFallback.Value!,basis,dto,warmA.Metadata,PriceIndexes(absentFallback.Value!),token);
                ComparePrices(warmA.Prices,staleFallback.Value!,basis,dto,warmA.Metadata,PriceIndexes(staleFallback.Value!),token);
                Console.WriteLine(FormattableString.Invariant($"LINKED_LOAN_WARM paired=4 native_metrics={known} no_recompile={noCompile} baseline_trips=2 candidate_trips=1 baseline_reads={br:F0} candidate_reads={cr:F0} baseline_cpu={bc:F2} candidate_cpu={cc:F2} baseline_ms={bt:F2} candidate_ms={ct:F2} baseline_client_ms={bw:F3} candidate_client_ms={cw:F3} stable_warm_gain={gain} copy_count={warmB.Copies.Length} price_roots={PriceRoots(warmB.Prices).Count} metadata_sha={IndexDigest(warmB.Metadata)} absent_fallback_trips={absentFallback.Metric.Trips} stale_fallback_trips={staleFallback.Metric.Trips} negative_loans_refused=True exact_parity=True"));
            }
            finally
            {
                using var disable=new SqlCommand("SET STATISTICS IO OFF; SET STATISTICS TIME OFF;",conn,tx);
                disable.ExecuteNonQuery();conn.StatisticsEnabled=false;
            }
            var after=ReadJournal(conn,tx,token);var post=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            LN(after==before&&!post.HistoryLost&&post.Cursor.IsSameCompletedCheckpoint(cp.Cursor)&&post.EnabledKinds.SetEquals(cp.EnabledKinds),"same native read-only checkpoint unchanged");
            return 0;
        },default).GetAwaiter().GetResult();
        }
        finally
        {
            if(firstJournal is not null&&firstCursor is not null&&firstKinds is not null)
            {
                var terminal=ReadOpeningNative(connection,nonce,LoanDocument);
                LN(terminal.Journal==firstJournal&&terminal.Cursor.IsSameCompletedCheckpoint(firstCursor)&&terminal.Kinds.SetEquals(firstKinds),
                    "independent terminal exact native journal/CT/epoch");
                bool graphExact=firstGraph is not null&&firstIdentity is not null&&firstDocument is not null&&
                    terminal.Financial.Identity==firstGraph.Identity&&SqlLinkedFinancialGraph.Same(terminal.Financial.Graph,firstGraph.Graph)&&
                    SameOpeningIdentity(terminal.Identity,firstIdentity)&&SameOpeningDocument(terminal.Document,firstDocument);
                if(firstGraph is not null)LN(graphExact,"independent exact native graph/identity/document postflight");
                LN(Hash(File.ReadAllBytes(PriorMarker))==PriorMarkerSha256,"prior consumed write marker changed");
                RequireLoanPrior();
                Console.WriteLine($"LINKED_LOAN_POSTFLIGHT journal=60 ct=60 graph={terminal.Financial.Graph.Cells.Count} graph_identity_document_exact={graphExact} unchanged=True independent_snapshot=True prior_markers_unchanged=True");
            }
        }
        Console.WriteLine("PASS LINKED_METADATA_LOAN exact_read_only_native_comparison=True no_product_change=True no_raw_metadata_names_or_params_saved=True");
        return result;
    }
}
