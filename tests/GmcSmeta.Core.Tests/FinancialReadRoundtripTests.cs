using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class FinancialReadRoundtripTests
{
    [Fact]
    public void MetadataProjectionKeepsContractScopeAndAllocatedStagePredicate()
    {
        var sql = SqlServerCostTotals.TotalsMetadataReadSql;
        Assert.Contains("FROM dbo.contracts c WHERE c.id=@id", sql);
        Assert.Contains("stage.stage_of=c.id", sql);
        Assert.Contains("stage.stage_sum IS NOT NULL", sql);
        Assert.Contains("ISNULL(stage.stage_rest,0)=0", sql);
        Assert.Contains("CONVERT(bigint, CASE WHEN EXISTS", sql);
        Assert.DoesNotContain("SELECT *", sql);
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", name));
    }

    [Fact]
    public void ReadTotalsUsesOneMetadataCommandAndPreservesWriteGuard()
    {
        var code = Source("Db/SqlServerCostTotals.cs");
        var writeStart = code.IndexOf("public static SqlServerDatabase.SaveResult SaveTotalsField", StringComparison.Ordinal);
        Assert.True(writeStart > 0);
        var read = code[..writeStart];
        Assert.Contains("new SqlCommand(TotalsMetadataReadSql, conn)", read);
        Assert.Contains("fromStages = SqlFlag.Read(r, 11)", read);
        Assert.Contains("!locked && smrMode == \"sum\" && (stageOf is not null || !fromStages)", read);
        Assert.DoesNotContain("ExecuteScalarAsync", read);
        var write = code[code.IndexOf("public static SqlServerDatabase.SaveResult SaveTotalsField", StringComparison.Ordinal)..];
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", write);
        Assert.Contains("SELECT TOP(1) 1 FROM dbo.contracts WHERE stage_of=@id", write);
    }

    [Fact]
    public void OwnedTotalsConsumesItsMetadataFromTheExistingSummaryCommand()
    {
        var totals = Source("Db/SqlServerCostTotals.cs");
        var summary = Source("Db/SqlServerCostSummary.Read.cs");
        var owned = totals[totals.IndexOf("internal static OwnedTotals ReadOwnedTotals", StringComparison.Ordinal)..
            totals.IndexOf("// The calling mixed FIFO verifier", StringComparison.Ordinal)];
        Assert.Contains("totalsMetadata: capture", owned);
        Assert.Contains("BuildTotalsFromMetadata(summary, document, rules, metadata, ct, prepared ?? openingAmounts)", owned);
        Assert.Contains("PrepareOwnedTotalsAmounts(summary", owned);
        var prepare = totals[totals.IndexOf(" PrepareOwnedTotalsAmounts(", StringComparison.Ordinal)..
            totals.IndexOf("internal static OwnedTotals ReadOwnedTotals", StringComparison.Ordinal)];
        Assert.Contains("rows.IsOwner(summary)",prepare);
        Assert.Equal(1,prepare.Split("CostSummaryAmounts.PrepareSnapshot(").Length-1);
        Assert.Contains("CostSummaryAmounts.TryPrepareIndexedSnapshot(opening,token)",prepare);
        Assert.DoesNotContain("OwnFinancialRows",owned);
        Assert.Contains("new(nonce, summary, rules, suppliers) { Amounts = openingAmounts,", owned);
        Assert.Contains("OrdinarySales=OrdinarySalePublication<CostSummaryRow>.OpeningPublicationFor(summary,checkpoint.Cursor)", owned);
        Assert.Contains("OpeningCapture(clientCapture, totalsMetadata?.Client)", summary);
        Assert.Contains("client.Finish(contractId, header, rules, rows, token, openingCapture)", summary);
        Assert.DoesNotContain("CaptureOwnedSchema32InSnapshot", owned);
        Assert.DoesNotContain("BuildTotals(conn, contractId", owned);
        Assert.Contains("stageGroupHint: metadata.StageOf is not null || metadata.FromStages", owned);
        Assert.Contains("SqlServerCostTotals.OpeningMetadataAndTermsSql", summary);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, transaction!)", summary);
        Assert.Contains("SqlServerCostTotals.ReadOpeningHeader(r, contractId, token)", summary);
        Assert.Contains("CostArticleProjection.Append", summary);
    }

    [Fact]
    public void ColdTotalsUseOneCostAndClientBatchWithoutReadingSectionsTwice()
    {
        var sql = SqlServerCostSummary.OpeningSummaryBatch(true, true, totalsMetadata: true);
        var sets = sql.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(6, sets.Length);
        Assert.Contains("id,name,parent_id,smr_amount", sets[0]);
        Assert.Contains("p.work_price", sets[1]);
        Assert.Contains("pr.supplier_id, pr.source", sets[1]);
        Assert.Contains("p.parent_id IS NULL", sets[1]);
        Assert.Contains("p.parent_id IS NOT NULL", sets[2]);
        Assert.Equal(SqlServerCostTotals.OpeningMetadataAndTermsSql, sets[4]);
        Assert.Contains(Totals.OwnedContractTermsColumns,sets[4]);
        Assert.Contains("stage.stage_of=c.id",sets[4]);
        Assert.Contains("OBJECT_ID(N'contracts')=OBJECT_ID(N'dbo.contracts')",sets[4]);
        Assert.EndsWith(Totals.OwnedTagsSql,sql);
        Assert.Single(sets.Where(s => s.Contains("WHERE c.id=@id") || s.Contains("FROM contracts WHERE id=@id")));
        Assert.Equal(2, sets.Count(q => q.Contains("FROM dbo.positions")));
        var read = Source("Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("if ((!openingSummary || documentTotals is null) && contractId > 0)", read);
        Assert.Contains("Totals.ReadSqlBatch(conn", read);
    }

    [Fact]
    public void OpeningSummaryReusesItsOwnedDisplayInputsWithCanonicalFallback()
    {
        var read = Source("Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("openingSummary ? OpeningSummaryBatch(supplierWitnesses is not null", read);
        Assert.Contains("if (client is not null) header = Totals.ReadOpeningTerms(r, contractId, 7)", read);
        Assert.Contains("if (totalsMetadata is not null && (!openingSummary || totalsMetadata.Value is not null))", read);
        Assert.Contains("if (openingSummary && (transaction is null || rehearsalSchema != 32 || contractId <= 0", read);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, transaction!)", read);
    }

    [Theory]
    [InlineData("sum", 10)]
    [InlineData("pos", 3)]
    [InlineData("systems", 9)]
    [InlineData("percent", 2)]
    public void AppendedClientProjectionUsesCanonicalFinancialInputs(string mode, int smr)
    {
        static DataTable Table(object[] sample)
        {
            var t = new DataTable();
            for (int i = 0; i < sample.Length; i++) t.Columns.Add("c" + i, sample[i].GetType());
            t.Rows.Add(sample);
            return t;
        }
        var tags = Table(["q", "{\"vat_top\":true,\"round_rows\":true}"]);
        var head = Table([7L, "kp", "q", 20d, mode, 10d, 10d, 0d, 0d, 0d]);
        var systems = Table([10L, 7L, 4d]); systems.Rows.Add(20L, 7L, 5d);
        var positions = Table([10L, 2d, 10.001d, 2d]); positions.Rows.Add(20L, -1d, 0d, 1d);
        var counts = Table([7L, 5L]); // includes components, unlike client position inputs
        var sets = new[] { tags, head, systems, positions, counts };
        using var reader = new DataTableReader(sets);
        var total = Assert.Single(Totals.ReadSqlResultSets(reader, out var rules, true, default));
        Assert.True(rules.Has("q", "vat_top"));
        Assert.Equal(20m, total.Materials); Assert.Equal((decimal)smr, total.Smr);
        Assert.Equal((20m + smr) * 1.2m, total.Total); Assert.Equal(5, total.Positions);
        using var missing = new DataTableReader(sets[..^1]);
        Assert.Throws<InvalidOperationException>(() => Totals.ReadSqlResultSets(missing, out _, true, default));
        using var canceled = new DataTableReader(sets);
        Assert.Throws<OperationCanceledException>(() => Totals.ReadSqlResultSets(canceled, out _, true, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(true,"systems")]
    [InlineData(false,"pos")]
    [InlineData(true,"percent")]
    public void ExactOpeningContributionsAdvanceOneQtyAndPnrWithCanonicalCents(bool round,string mode)
    {
        using var table=new DataTable(); table.Columns.Add("key"); table.Columns.Add("rules");
        table.Rows.Add("test",round?"{\"round_rows\":true,\"vat_top\":true}":"{}");
        using var tagReader=table.CreateDataReader(); var rules=TagRules.Read(tagReader);
        var terms=new TotalsContract(7,"kp","test",20,mode,1.05m,15m,2.50m,0,3.125m);
        var open=new SqlServerCostSummary.OpeningClientInputs();
        TotalsSystem[] systems=[new(7,11m),new(9,4m)];
        foreach(var sys in systems) open.System(sys.Id,sys.SmrAmount);
        static CostSummaryRow Row(long id,int system,decimal qty,decimal price) =>
            new(id,system,"","",qty,"",0,0,0,0,false,false,false,false,null,price,null,999m,false,null,false,false);
        List<CostSummaryRow> roots=[Row(27,9,-2m,1.125m),Row(29,7,3m,2.005m)];
        open.Root(roots[0],.125m,Totals.NativeClientValues.Read(-2d,1.125d,.125d));
        open.Root(roots[1],1.234m,Totals.NativeClientValues.Read(3d,2.00500049d,1.234d)); open.Component(31);
        var capture=new Totals.ClientCapture(requireNative:true);
        var document=open.Finish(7,terms,rules,roots,default,capture);
        var basis=Assert.IsType<Totals.ClientBasis>(capture.Basis);
        Assert.Same(document,basis.Document);
        Assert.True(basis.MatchesRow(new(29,7,3m,2.005m,1.234m),displayOnly:true));
        Assert.False(basis.MatchesRow(new(29,7,3m,2.005m,999m),displayOnly:true)); // planning value is not native work_price
        Assert.True(basis.MatchesRow(new(29,7,3m,2.005m,1.234m) { Native=Totals.NativeClientValues.Read(3d,2.00500049d,1.234d) }));
        var next=new Totals.ClientRow(29,7,7m,2.005m,1.234m) { Native=Totals.NativeClientValues.Read(7d,2.00500049d,1.234d) };
        var mask=new Dictionary<long,SqlPositionFeedFields>{{29,SqlPositionFeedFields.Quantity}};
        Assert.Null(basis.TryAdvance(mask,new Dictionary<long,Totals.ClientRow>{{29,next with { SystemId=9 }}},default));
        Assert.Null(basis.TryAdvance(mask,new Dictionary<long,Totals.ClientRow>{{29,next with { Native=Totals.NativeClientValues.Read(7d,2.00499951d,1.234d) }}},default));
        var advanced=basis.TryAdvance(mask,new Dictionary<long,Totals.ClientRow>{{29,next}},default);
        Assert.NotNull(advanced);
        var mixed=advanced!.TryReprice(mode,10.01m,terms.Transport,terms.SmrAmount,terms.SmrPercent);
        var canonical=Totals.CalculateOne(rules,terms with { Pnr=10.01m },systems,
            [new(7,7m,2.005m,1.234m,false,false),new(9,-2m,1.125m,.125m,false,false)],3);
        Assert.Equal(canonical,mixed?.Document);
    }

    [Fact]
    public void WarmSummaryTotalsUseTheSameStageProofWithoutProbingPlainOriginalFirst()
    {
        var text = Source("Db/SqlServerCostTotals.cs");
        var start = text.IndexOf("private static OwnedTotals ReadOwnedTotalsFromSummary(", StringComparison.Ordinal);
        var end = text.IndexOf("// Shared scalar projection", start, StringComparison.Ordinal);
        var warm = text[start..end];
        Assert.Contains("var summary = source.Summary.Data", warm);
        Assert.Contains("ReadTotalsMetadata(conn, contractId, ct, tx)", warm);
        Assert.Contains("BuildTotalsFromMetadata(summary, document, source.Rules, metadata, ct, source.Summary)", warm);
        Assert.Contains("stageGroupHint: metadata.StageOf is not null || metadata.FromStages", warm);
        Assert.DoesNotContain("new SqlCommand(", warm);
    }

    [Fact]
    public void OwnedTotalsMayBorrowOnlyAfterACompleteUnchangedSummaryFeedWindow()
    {
        var text = Source("Db/SqlServerCostTotals.cs");
        int proof = text.IndexOf("record OwnedSummarySource(", StringComparison.Ordinal);
        int capture = text.IndexOf(" CaptureOwnedTotalsAsync(", StringComparison.Ordinal);
        Assert.True(proof >= 0 && capture > proof);
        Assert.Contains("CostSummaryOrigin.Matches", text[proof..capture]);
        Assert.Contains("Published.IsCompletedContinuationOf(owner)", text[proof..capture]);
        Assert.Contains("Observed.IsCompletedContinuationOf(Published)", text[proof..capture]);
        int probe = text.IndexOf("probeCursor: cached.Observed, probeKinds: cached.EnabledKinds", capture, StringComparison.Ordinal);
        int floor = text.IndexOf("!checkedSummary.Cursor.IsCompletedContinuationOf(cached.Observed)", capture, StringComparison.Ordinal);
        int fast = text.IndexOf("ReadOwnedTotalsFromSummary", capture, StringComparison.Ordinal);
        Assert.True(probe > capture && floor > probe && fast > floor);
        Assert.Contains("retainedDisplayed:SqlFeedSnapshot.OldestDisplayed(displayed,published)", text[probe..floor]);
        Assert.Contains("checkedSummary.Unchanged", text[floor..fast]);
        Assert.Contains("return ReadOwnedTotals(conn, tx, contractId, checkedSummary, ct, nonce, displayReady,ordinaryHint,", text[fast..]);
    }

    [Fact]
    public void ColdTotalsOffersTheExactFiguresBeforeReadingWriterOriginals()
    {
        var text = Source("Db/SqlServerCostTotals.cs");
        var full = text.Split("internal static OwnedTotals ReadOwnedTotals(")[1]
            .Split("internal static OwnedTotals? TryReadMixedRoot")[0];
        var loan = text.Split("private static OwnedTotals ReadOwnedTotalsFromSummary(")[1]
            .Split("// Shared scalar projection")[0];
        foreach (var route in new[] { full, loan })
        {
            int amount = route.IndexOf("BuildTotalsFromMetadata(", StringComparison.Ordinal);
            int complete = route.IndexOf("CompleteOwnedTotals(", amount, StringComparison.Ordinal);
            Assert.True(amount >= 0 && complete > amount);
            Assert.Contains("displayReady: displayReady", route[complete..]);
        }
        var completion = text.Split("private static OwnedTotals CompleteOwnedTotals(")[1]
            .Split("// Caller supplies")[0];
        int offered = completion.IndexOf("displayReady?.Invoke(totals, checkpoint.Cursor)", StringComparison.Ordinal);
        int original = completion.IndexOf("SqlTotalsArticleOriginal.ReadDirectOwned(", StringComparison.Ordinal);
        int result = completion.IndexOf("new OwnedTotals(totals, original, checkpoint.Cursor", StringComparison.Ordinal);
        Assert.True(offered >= 0 && original > offered && result > original);
        Assert.Contains("!checkpoint.HistoryLost && !checkpoint.Cursor.IsPartial", completion[..offered]);
        var capture = text.Split("internal static Task<OwnedTotals> CaptureOwnedTotalsAsync(")[1]
            .Split("internal static Task<(SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint, OwnedTotals? Data)>")[0];
        Assert.Contains("ReadOwnExpense(conn,tx,contractId,displayed,observed!,expense,ct,nonce,ordinaryHint).Data", capture);
        Assert.Contains("ReadOwnedTotalsFromSummary(conn, tx, contractId, cached, checkedSummary, ct, nonce,", capture);
        Assert.Contains("retired ? null : displayReady",capture);
        Assert.Contains("return ReadOwnedTotals(conn, tx, contractId, checkpoint, ct, nonce, displayReady,OpeningHint(checkpoint))", capture);
        Assert.Contains("ReferenceEquals(ordinaryOpeningSource?.Cursor,displayed)",capture);
        Assert.Contains("CanOmitOrdinarySaleOpening(ordinaryOpeningSource,nonce,contractId,current)",capture);
    }

    [Fact]
    public void RetiredCompanyFallbackReusesOnlyTheSealedPositiveReadBeforeTheFullNativeProjectionCompletes()
    {
        var text=Source("Db/SqlServerCostTotals.cs");
        var capture=text.Split("internal static Task<OwnedTotals> CaptureOwnedTotalsAsync(")[1]
            .Split("internal static Task<(SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint, OwnedTotals? Data)>")[0];
        Assert.Contains("sealLinkedRead:retired",capture);
        var borrow=capture.IndexOf("var loan=ReadOwnedTotalsFromSummary(",StringComparison.Ordinal);
        var refusal=capture.IndexOf("totals_summary_retired_header_refused",StringComparison.Ordinal);
        var positive=capture.IndexOf("if(loan.Original is not null && cached.RetiredCompanyId is long company)",StringComparison.Ordinal);
        var fallback=capture.IndexOf("retiredArticle:retiredArticle",StringComparison.Ordinal);
        Assert.True(borrow>=0 && refusal>borrow && positive>refusal && fallback>positive);
        var full=text.Split("internal static OwnedTotals ReadOwnedTotals(")[1]
            .Split("internal static OwnedTotals? TryReadMixedRoot")[0];
        Assert.Contains("SqlServerCostSummary.Summary(conn, contractId, out var document, out var rules",full);
        Assert.Contains("BuildTotalsFromMetadata(summary, document, rules, metadata",full);
        Assert.Contains("SqlFinancialArticleSnapshot.FromOpening",full);
        Assert.Contains("retiredArticle:retiredArticle",full);
        var completion=text.Split("private static OwnedTotals CompleteOwnedTotals(")[1]
            .Split("// Caller supplies")[0];
        Assert.Contains("checkpoint.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind)",completion);
        var sealedRead=completion.IndexOf("ReferenceEquals(conn,tx.Connection) && checkpoint.IsLinkedReadIn(tx)",StringComparison.Ordinal);
        var reuse=completion.IndexOf("MatchRetiredSummaryArticle(held.Loan,held.CompanyId,contractId,document,checkpoint,stageGroupHint)",StringComparison.Ordinal);
        var skipped=completion.IndexOf("if(original is not null) StartupTrace.Mark(\"totals_native_article_read_reused\")",StringComparison.Ordinal);
        var actualRead=completion.IndexOf("SqlTotalsArticleOriginal.ReadDirectOwned(",StringComparison.Ordinal);
        Assert.True(sealedRead>=0 && reuse>sealedRead && skipped>reuse && actualRead>skipped);
        Assert.Contains("else",completion[skipped..actualRead]);
        Assert.Equal(actualRead,completion.LastIndexOf("SqlTotalsArticleOriginal.ReadDirectOwned(",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TotalsAndSummaryShareOneNativeOpeningFoldAndIndexedCopy(bool exact)
    {
        const int n=10000,id=7;
        using var conn=new Microsoft.Data.SqlClient.SqlConnection("Server=A;Database=B;Integrated Security=true");
        var raw=Enumerable.Range(1,n).Select(i=>SqlServerCostSummary.MapNativeSummaryPosition(i,2,"QA","m",2d,11.125d,
            i%3==0?null:5d,null,null,null,"","","",true,null)).ToList();
        var rows=SqlServerCostSummary.FinalizePrivateSummaryRows(raw,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true),openingBounds:true)!;
        var sale=raw.Sum(row=>row.MSell);
        var header=new ContractTotals(id,"kp","kp",0m,sale,10m,sale+17m,sale+17m,0m,n,4m,3m);
        IReadOnlyList<(string Label,decimal Cost,decimal Sell,string Kind)> extra=exact?[]:[("tiny",0.000000001m,0m,"works")];
        var data=rows.Attach(new CostSummaryData([(2L,"system",false)],raw,extra,[],10m)
            {Origin=CostSummaryOrigin.From(conn,id),DocumentTotals=header});
        var (opening,indexed)=SqlServerCostTotals.PrepareOwnedTotalsAmounts(data,true,true,default);
        var native=Assert.IsType<CostSummaryAmounts.Snapshot>(opening);
        Assert.Same(data,native.Data);
        Assert.Equal(exact,native.Exact);
        Assert.Equal(CostSummaryAmounts.CalculateForTotals(data,default,out var missing),native.Amounts);
        Assert.Equal(missing,native.NoCost);
        var rules=new TagRules();
        var meta=new SqlServerCostTotals.DisplayMetadata(false,null,"sum","kp",2m,3m,null,4m,null,null,null,false);
        var totals=SqlServerCostTotals.BuildTotalsFromMetadata(data,header,rules,meta,default,indexed??opening);
        Assert.True(totals.SameTotals(SqlServerCostTotals.BuildTotalsFromMetadata(data,header,rules,meta,default)));

        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),100,1,2);
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,SqlTotalsArticleCommand.FixtureKind};
        var openingView=new SqlServerCostTotals.SummaryOpening("owner",data,rules,null){Amounts=opening};
        var published=new SqlServerCostTotals.OwnedTotals(totals,null,cursor,kinds,false){Document=header,Opening=openingView};
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor,kinds,true,false){Window=new(cursor,[])};
        var loan=Assert.IsType<SqlServerCostTotals.SummaryOpening>(published.BorrowSummary(conn,"owner",id,false,checkpoint));
        Assert.Same(native,loan.SameOpeningAmounts);
        if(exact)
        {
            var prepared=Assert.IsType<CostSummaryAmounts.Snapshot>(indexed);
            Assert.Same(native.Amounts,prepared.Amounts);
            Assert.Same(prepared,CostSummaryAmounts.PreparedIndex(native));
            // The later Summary caller gets the previously created object and
            // indexed buffer. It neither copies 10k rows nor folds their money.
            Assert.Same(prepared,CostSummaryAmounts.TryPrepareIndexedSnapshot(loan.SameOpeningAmounts!));
            Assert.True(CostRowPreview.HasMatchingIndex(prepared.Data.Rows,SqlServerCostSummary.PreviewRowId));
            Assert.All(data.Rows.Zip(prepared.Data.Rows),pair=>
            {
                Assert.Same(pair.First,pair.Second);
                Assert.True(pair.First.SameNativeInputs(pair.Second));
            });
        }
        else
        {
            Assert.Null(indexed);
            Assert.Null(CostSummaryAmounts.PreparedIndex(native));
            Assert.Null(CostSummaryAmounts.TryPrepareIndexedSnapshot(loan.SameOpeningAmounts!));
        }

        Assert.Null(published.BorrowSummary(conn,"other",id,false,checkpoint));
        Assert.Null(published.BorrowSummary(conn,"owner",id,false,checkpoint with {Cursor=new(cursor.ProtocolEpoch,101,1,2)}));
        Assert.Null(published.BorrowSummary(conn,"owner",id,false,checkpoint with {HistoryLost=true}));
        Assert.Null(published.BorrowSummary(conn,"owner",id,false,checkpoint with {EnabledKinds=new HashSet<string>()}));
        Assert.Null(published.BorrowSummary(conn,"owner",id,false,checkpoint with {Cursor=new(Guid.NewGuid(),100,1,2)}));
        Assert.Null((published with {Opening=openingView with {Data=data with {}}}).BorrowSummary(conn,"owner",id,false,checkpoint));
        var displaced=SqlServerCostTotals.PrepareOwnedTotalsAmounts(data with {},true,true,default);
        Assert.Null(displaced.Opening);Assert.Null(displaced.Indexed);
        var unavailable=SqlServerCostTotals.PrepareOwnedTotalsAmounts(data,false,true,default);
        Assert.Null(unavailable.Opening);Assert.Null(unavailable.Indexed);
        Assert.Throws<OperationCanceledException>(()=>SqlServerCostTotals.PrepareOwnedTotalsAmounts(data,true,true,new(true)));
    }

    [Fact]
    public void OrdinarySummaryMetadataLendsOnlyItsExactCompletedEmptyWindow()
    {
        using var conn=new Microsoft.Data.SqlClient.SqlConnection("Server=A;Database=B;Integrated Security=true");
        var header=new ContractTotals(7,"kp","",0,0,0,0,0,0,0);
        List<CostSummaryRow> rows=[];
        var raw=new CostSummaryData([],rows,[],[],0){Origin=CostSummaryOrigin.From(conn,7),DocumentTotals=header};
        var data=SqlServerCostSummary.FinalizePrivateSummaryRows(rows,default,openingBounds:true)!.Attach(raw);
        var amounts=CostSummaryAmounts.PrepareSnapshot(data);
        Assert.True(amounts.Exact);
        var kinds=new HashSet<string>{SqlTotalsArticleCommand.FixtureKind};
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),100,1,2);
        var metadata=new SqlServerCostTotals.DisplayMetadata(false,null,"pos","kp",null,0m,null,0m,null,null,null,false);
        var held=new SqlServerCostTotals.OwnedSummaryDisplay(data,cursor,"owner",metadata);
        var source=new SqlServerCostTotals.OwnedSummarySource(amounts,new TagRules(),cursor,cursor,kinds){HeaderDisplay=held};
        var current=new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor,kinds,true,false){Window=new(cursor,[])};

        Assert.Same(metadata,source.SameOpeningMetadata("owner",current));
        Assert.Null(source.SameOpeningMetadata("other",current));
        Assert.Null((source with {HeaderDisplay=held with {Data=data with {}}}).SameOpeningMetadata("owner",current));
        Assert.Null((source with {HeaderDisplay=held with {Metadata=metadata with {Locked=true}}}).SameOpeningMetadata("owner",current));
        Assert.Null((source with {HeaderDisplay=held with {Metadata=metadata with {FromStages=true}}}).SameOpeningMetadata("owner",current));
        Assert.Null(source.SameOpeningMetadata("owner",current with {Unchanged=false}));
        Assert.Null(source.SameOpeningMetadata("owner",current with {HistoryLost=true}));
        Assert.Null(source.SameOpeningMetadata("owner",current with {Window=null}));
        Assert.Null(source.SameOpeningMetadata("owner",current with {EnabledKinds=new HashSet<string>()}));
        var next=new SqlWriteFeedCursor(cursor.ProtocolEpoch,101,1,2);
        Assert.Null(source.SameOpeningMetadata("owner",current with {Cursor=next,Window=new(next,[])}));
    }

    [Fact]
    public void TotalsLendsOnlyTheFullOriginalAtItsExactSqlCheckpoint()
    {
        using var conn = new Microsoft.Data.SqlClient.SqlConnection("Server=A;Database=B;Integrated Security=true");
        using var wrongDb = new Microsoft.Data.SqlClient.SqlConnection("Server=A;Database=X;Integrated Security=true");
        using var wrongLogin = new Microsoft.Data.SqlClient.SqlConnection("Server=A;Database=B;User ID=other");
        var header = new ContractTotals(7, "kp", "", 0, 0, 0, 0, 0, 0, 0);
        List<CostSummaryRow> rows = [];
        var raw = new CostSummaryData([], rows, [], [], 0) { Origin = CostSummaryOrigin.From(conn,7), DocumentTotals = header };
        var data = SqlServerCostSummary.FinalizePrivateSummaryRows(rows,default,openingBounds:true)!.Attach(raw);
        var kinds = new HashSet<string> { SqlProcurementFieldCommand.FixtureKind };
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 100, 1, 2);
        var ck = new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor, kinds, false, false);
        var rules = new TagRules();
        var suppliers = new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>();
        var amounts = CostSummaryAmounts.PrepareSnapshot(data);
        var opening = new SqlServerCostTotals.SummaryOpening("owner", data, rules, suppliers) { Amounts = amounts };
        Assert.Same(amounts, opening.SameOpeningAmounts);
        var otherAmounts = CostSummaryAmounts.PrepareSnapshot(data with { });
        Assert.Null((opening with { Amounts = otherAmounts }).SameOpeningAmounts);
        var publication = new SqlServerCostTotals.OwnedTotals(new([],0,false,0,0,0,false,true),null,cursor,kinds,false)
            { Document = header, Opening = opening };
        Assert.Same(opening,publication.BorrowSummary(conn,"owner",7,false,ck));
        Assert.Null(publication.BorrowSummary(conn,"other",7,false,ck));
        Assert.Null(publication.BorrowSummary(wrongDb,"owner",7,false,ck));
        Assert.Null(publication.BorrowSummary(wrongLogin,"owner",7,false,ck));
        Assert.Null(publication.BorrowSummary(conn,"owner",8,false,ck));
        Assert.Null(publication.BorrowSummary(conn,"owner",7,true,ck));
        var locked = publication with { Totals = publication.Totals with { Locked = true } };
        Assert.Null(locked.BorrowSummary(conn,"owner",7,true,ck));
        foreach (var cursor2 in new SqlWriteFeedCursor[] { new(cursor.ProtocolEpoch,101,1,2),
            new(cursor.ProtocolEpoch,99,1,2), new(Guid.NewGuid(),100,1,2), new(cursor.ProtocolEpoch,100,2,2),
            new(cursor.ProtocolEpoch,100,1,3), new(cursor.ProtocolEpoch,100,1,2,101,101,Guid.NewGuid()) })
            Assert.Null(publication.BorrowSummary(conn,"owner",7,false,ck with { Cursor=cursor2 }));
        Assert.Null(publication.BorrowSummary(conn,"owner",7,false,ck with { HistoryLost=true }));
        Assert.Null(publication.BorrowSummary(conn,"owner",7,false,ck with { EnabledKinds=new HashSet<string>() }));
        foreach (var invalid in new[] { publication with { HistoryLost=true }, publication with { Opening=null },
            publication with { Document=header with {} }, publication with { Opening=opening with { Data=raw } },
            publication with { Opening=opening with { Data=data with {} } } })
            Assert.Null(invalid.BorrowSummary(conn,"owner",7,false,ck));
    }

    [Fact]
    public void SqlActsWithoutKnownTotalsReusesRulesAndRetainsOtherRoutes()
    {
        var code = Source("Domain/Finance.Acts.cs");
        Assert.Contains("knownTotals is null && conn is Microsoft.Data.SqlClient.SqlConnection", code);
        Assert.Contains("Totals.ReadSqlBatch(conn, null, out var rules)", code);
        Assert.Contains("ReadActsCore(conn, totals, rules, null)", code);
        Assert.Contains("knownTotals ?? Totals.ReadAll(conn), TagRules.Load(conn), null", code);
    }
}
