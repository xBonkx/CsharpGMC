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


    // A1273: consume the exact existing typed result shapes. ScriptedReader
    // preserves SQL NULL and signed zero (DataTable may normalize -0).
    // No DB/provider execution or successful transaction/receipt is simulated.
    private const double LowerNative=2.67499951d,HigherNative=2.67500049d;
    private static double NegativeZero=>BitConverter.Int64BitsToDouble(long.MinValue);
    private static decimal NativeDecimal(double? raw)=>raw is double value?Money.FromDouble(value):0m;
    private static long ExpectedNativeBits(double? raw)=>
        raw is double value?BitConverter.DoubleToInt64Bits(value):0x7ff8000000000000L;
    private static Totals.NativeClientValues ExpectedNative(double? qty,double? price,double? work)=>
        new(ExpectedNativeBits(qty),ExpectedNativeBits(price),ExpectedNativeBits(work));
    private static double? AlternateRaw(double? raw)
    {
        if(raw is null)return 0d;
        if(BitConverter.DoubleToInt64Bits(raw.Value)==0L)return NegativeZero;
        if(BitConverter.DoubleToInt64Bits(raw.Value)==long.MinValue)return null;
        return raw==LowerNative?HigherNative:raw==HigherNative?LowerNative:Math.BitIncrement(raw.Value);
    }

    private static (EstimateReader.LiteralDisplayRow Literal,Totals.NativeClientValues Native,CostSummaryRow Financial) DecodeA1273Literal(
        int id,long contract,long system,double? qty,double? price,double? work,SqlPositionFeedFields mask)
    {
        // Existing strict literal mixed readback has 29 columns, including the
        // old raw qty/price/work/formulas and financial cost-note suffix.
        object?[] values=[Guid.Empty,system,14L,"Item "+id,"шт",null,"",null,null,"",null,3d,
            qty,price,work,null,(int)mask,null,null,(long)id,null,id.ToString(),false,id,null,"","{}","",""];
        using var r=ScriptedReader.Of((Enumerable.Range(0,values.Length).Select(i=>"c"+i).ToArray(),[values]));
        Assert.True(r.Read());
        var literal=new EstimateReader.LiteralDisplayRow(r,contract,id);
        // Inspect only the actual private decoder result. No field mutation,
        // fake Snapshot transaction, or attempt to authorize financial readback.
        var evidence=typeof(EstimateReader.LiteralDisplayRow).GetField("native",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(evidence);
        var native=Assert.IsType<Totals.NativeClientValues>(evidence.GetValue(literal));
        Assert.Equal(ExpectedNative(qty,price,work),native);
        var financial=EstimateReader.LiteralDisplayRow.DecodeFinancialDisplay(r,id,checked((int)system),"Item "+id,"шт","");
        Assert.Equal(ExpectedNative(qty,price,null),financial.NativeReadValues);
        Assert.False(r.Read());Assert.False(r.NextResult());
        return (literal,native,financial);
    }

    [Theory]
    [InlineData("sum","true",false)]
    [InlineData("pos","true",true)]
    [InlineData("percent","true",false)]
    [InlineData("systems","true",true)]
    [InlineData("sum","false",true)]
    [InlineData("pos","false",false)]
    [InlineData("percent","false",true)]
    [InlineData("systems","false",false)]
    [InlineData("sum","unknown",false)]
    [InlineData("pos","unknown",true)]
    [InlineData("percent","unknown",false)]
    [InlineData("systems","unknown",true)]
    public void NativeClientWitnessThreeExistingReadersPreserveNullableFloatAndTypedChanges(string mode,string rule,bool vatTop)
    {
        const int contract=41,system=7;
        var json="{"+(rule=="unknown"?"":"\"round_rows\":"+rule+",")+
            "\"vat_top\":"+vatTop.ToString().ToLowerInvariant()+"}";
        (double? Qty,double? Price,double? Work)[] raw=
        [
            (null,0d,NegativeZero),(0d,NegativeZero,null),(NegativeZero,null,0d),
            (1d,LowerNative,HigherNative),(2d,HigherNative,LowerNative),(Math.BitIncrement(1d),1.005d,.125d)
        ];
        static string[] Names(int count)=>Enumerable.Range(0,count).Select(i=>"c"+i).ToArray();
        var capture=new Totals.ClientCapture(requireNative:true);
        using var fullReader=ScriptedReader.Of(
            (Names(2),[["qa",json]]),
            (Names(10),[[(long)contract,"kp","qa",20d,mode,19d,15d,2d,3d,7.5d]]),
            (Names(3),[[(long)system,(long)contract,11d]]),
            (Names(5),raw.Select((r,i)=>new object?[]{(long)system,r.Qty,r.Price,r.Work,(long)i+1}).ToArray()),
            (Names(2),[[(long)contract,(long)raw.Length]]));
        var full=Assert.Single(Totals.ReadSqlResultSets(fullReader,out var rules,true,default,capture));
        var fromTotals=Assert.IsType<Totals.ClientBasis>(capture.Basis);
        Assert.Same(full,fromTotals.Document);
        Assert.False(fullReader.NextResult());

        var decision=rules.RowRounding("qa");
        Assert.Equal(rule=="unknown"?(bool?)null:rule=="true",decision.Explicit);
        var terms=new TotalsContract(contract,"kp","qa",20m,mode,19m,15m,2m,3m,7.5m);
        TotalsSystem[] systems=[new(system,11m)];
        var legacyAmounts=Totals.CalculateOne(rules,terms,systems,raw.Select(r=>new TotalsPosition(system,
            NativeDecimal(r.Qty),NativeDecimal(r.Price),NativeDecimal(r.Work),false,false)).ToArray(),raw.Length);
        Assert.Equal(legacyAmounts,full); // existing canonical rule, no raw-cent cutover

        // Actual opening Summary row layout: work_price remains ordinal 13,
        // not UWcost/UWsell. The same row feeds OpeningClientInputs.
        using var summaryReader=ScriptedReader.Of((Names(17),raw.Select((r,i)=>new object?[]{
            (long)i+1,(long)system,"Item "+(i+1),"шт",r.Qty,r.Price,3d,null,null,false,null,null,"",r.Work,"","",null
        }).ToArray()));
        var inputs=new SqlServerCostSummary.OpeningClientInputs();
        inputs.System(system,11m);
        var summaryRows=new List<CostSummaryRow>(raw.Length);
        while(summaryReader.Read())
        {
            var row=SqlServerCostSummary.MapSummaryPosition(summaryReader);
            var expected=raw[checked((int)row.Id)-1];
            Assert.Equal(ExpectedNative(expected.Qty,expected.Price,null),row.NativeReadValues);
            inputs.Root(row,Totals.ReadClientAmount(summaryReader,13),
                Totals.NativeClientValues.Read(summaryReader.GetValue(4),summaryReader.GetValue(5),summaryReader.GetValue(13)));
            summaryRows.Add(row);
        }
        Assert.Equal(raw.Length,summaryRows.Count);Assert.False(summaryReader.NextResult());
        var summaryCapture=new Totals.ClientCapture(requireNative:true);
        var summaryTotal=inputs.Finish(contract,terms,rules,summaryRows,default,summaryCapture);
        var fromSummary=Assert.IsType<Totals.ClientBasis>(summaryCapture.Basis);
        Assert.Equal(full,summaryTotal);Assert.Same(summaryTotal,fromSummary.Document);
        Assert.True(fromTotals.MatchesDisplayed(summaryRows));Assert.True(fromSummary.MatchesDisplayed(summaryRows));

        // Build an ordinary visible document and then use the real literal
        // display mapper + WithTotals, without needing a positive SQL lease.
        var roots=raw.Select((r,i)=>new EstimateRow(RowKind.Position,1,i+1,i+1,false,(i+1).ToString(),
            "Item "+(i+1),"шт",NativeDecimal(r.Qty),NativeDecimal(r.Price),
            Money.Amount(NativeDecimal(r.Qty),NativeDecimal(r.Price)),3m,false,"")
            {SystemId=system,WorkPrice=r.Work is null?null:NativeDecimal(r.Work)}).ToArray();
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0m,0m,full.Materials,null,false,"")
            {SystemId=system,SystemSmrBasis=(11m,null)};
        var parent=new EstimateDocument(contract,"","КП","","","qa",20m,vatTop,false,"",1,raw.Length,
            [header,..roots],roots,full)
        {
            SmrMode=mode,SmrPercent=terms.SmrPercent,RoundRows=decision.Effective,
            RowRounding=decision,FormRuleEvidence=rules.ExactForm("qa"),Statistics=EstimateReader.Statistics(full)
        };
        foreach(var (r,i) in raw.Select((r,i)=>(r,i)))
        {
            var id=i+1;
            var (literal,native,financial)=DecodeA1273Literal(id,contract,system,r.Qty,r.Price,r.Work,SqlPositionFeedFields.SalePrice);
            Assert.Equal(summaryRows[i].NativeReadValues,financial.NativeReadValues);
            parent=Assert.IsType<EstimateDocument>(literal.WithTotals(parent,[(long)id],full,rules));
            var kp=parent.PositionsInOrder.Single(row=>row.Id==id);
            Assert.Equal(native with {WorkBits=ExpectedNativeBits(null)},kp.NativeReadValues);
            Assert.Equal(native.WorkBits,kp.NativeWorkBits);
            Assert.Equal((NativeDecimal(r.Qty),NativeDecimal(r.Price)),(kp.Qty,kp.Price));
            Assert.Equal(r.Work is null?null:(decimal?)NativeDecimal(r.Work),kp.WorkPrice);
            Assert.Equal(Money.Amount(kp.Qty,kp.Price),kp.Amount); // unchanged row amount policy
            Assert.Null((kp with {}).NativeReadValues); // not a detached/draft native witness
            Assert.Equal(full,parent.Totals);
            var baseline=new Totals.ClientRow(id,system,kp.Qty,kp.Price,kp.WorkPrice??0m){Native=native};
            Assert.True(fromTotals.MatchesRow(baseline));Assert.True(fromSummary.MatchesRow(baseline));

            var nextQ=AlternateRaw(r.Qty);var nextP=AlternateRaw(r.Price);var nextW=AlternateRaw(r.Work);
            Assert.Equal(NativeDecimal(r.Qty),NativeDecimal(nextQ));
            Assert.Equal(NativeDecimal(r.Price),NativeDecimal(nextP));
            Assert.Equal(NativeDecimal(r.Work),NativeDecimal(nextW));
            foreach(var basis in new[]{fromTotals,fromSummary})
            {
                // Raw drift in any *unaddressed* operand must refuse even
                // though its actual decimal presentation is identical.
                foreach(var (changed,mask) in new[]{
                    (ExpectedNative(nextQ,r.Price,r.Work),SqlPositionFeedFields.SalePrice),
                    (ExpectedNative(r.Qty,nextP,r.Work),SqlPositionFeedFields.Quantity),
                    (ExpectedNative(r.Qty,r.Price,nextW),SqlPositionFeedFields.Quantity)})
                {
                    var fields=new Dictionary<long,SqlPositionFeedFields>{{id,mask}};
                    var observed=new Dictionary<long,Totals.ClientRow>{{id,baseline with {Native=changed}}};
                    Assert.False(basis.MatchesChanges(fields,observed,default));
                    Assert.Null(basis.TryAdvance(fields,observed,default));
                }
                // The actual next literal reader supplies the new raw bits:
                // the admitted typed expected/desired witness (not the
                // display decimal) is what permits the exact addressed delta.
                foreach(bool quantity in new[]{true,false})
                {
                    var mask=quantity?SqlPositionFeedFields.Quantity:SqlPositionFeedFields.SalePrice;
                    var field=quantity?"qty":"price";
                    var before=quantity?r.Qty:r.Price;var after=quantity?nextQ:nextP;
                    var (_,nextNative,_)=DecodeA1273Literal(id,contract,system,
                        quantity?nextQ:r.Qty,quantity?r.Price:nextP,r.Work,mask);
                    var current=baseline with {Native=nextNative};
                    var change=new SqlWriteChange(new(SqlWriteEntity.Position,id,field),SqlWriteValue.From(before),SqlWriteValue.From(after));
                    Assert.False(basis.TryProjectLiteral(change with {Expected=SqlWriteValue.From(after)},current with {Native=null},out _));
                    Assert.True(basis.TryProjectLiteral(change,current with {Native=null},out var projected));
                    Assert.Equal(current,projected);
                    var address=new Dictionary<long,SqlPositionFeedFields>{{id,mask}};
                    var exact=new Dictionary<long,Totals.ClientRow>{{id,projected}};
                    Assert.True(basis.MatchesChanges(address,exact,default));
                    var advanced=Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(address,exact,default));
                    Assert.Equal(full,advanced.Document);
                    Assert.True(advanced.MatchesRow(current));Assert.False(advanced.MatchesRow(baseline));
                    Assert.True(basis.MatchesRow(baseline)); // immutable original
                }
            }
        }
        Assert.Equal(full,parent.Totals);
        Assert.Null(SqlServerCostSummary.PreviewContract(parent with {Locked=true},
            new CostSummaryData([],summaryRows,[],[],full.Smr){DocumentTotals=full},
            [[new SqlWriteChange(new(SqlWriteEntity.Position,4,"price"),SqlWriteValue.From(LowerNative),SqlWriteValue.From(HigherNative))]],default));
    }

    [Fact]
    public void NativeClientWitnessSharesExistingQueryFieldsWithoutAnAdditionalResult()
    {
        // Invoke the actual pure SQL text builder; do not execute SQL or count
        // provider calls on a fake connection. The capture adds only the raw ID
        // to the existing positions result, not a second result or query.
        var builder=typeof(Totals).GetMethod("SqlBatchText",
            System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(builder);
        Func<string,string> owner=column=>column+"=@id";
        var before=Assert.IsType<string>(builder.Invoke(null,[owner,true,false,null]));
        var after=Assert.IsType<string>(builder.Invoke(null,[owner,true,true,null]));
        Assert.Equal(before,after.Replace("p.work_price,p.id","p.work_price",StringComparison.Ordinal));
        var sets=after.Split(';',StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5,sets.Length);
        Assert.Single(sets.Where(s=>s.StartsWith("SELECT p.system_id,p.qty,p.price,p.work_price,p.id",StringComparison.Ordinal)));
        var opening=SqlServerCostSummary.OpeningSummaryBatch(false,true,totalsMetadata:true);
        var summarySets=opening.Split(';',StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(6,summarySets.Length);
        Assert.Contains("p.qty, p.price",summarySets[1]);Assert.Contains("p.work_price",summarySets[1]);
        Assert.Single(summarySets.Where(s=>s.Contains("p.qty, p.price",StringComparison.Ordinal)));
        const string literalRaw="p.purchase_price,p.qty,p.price,p.work_price,p.formulas,requested.mask";
        Assert.Contains(literalRaw,SqlPlainPositionRead.LiteralDisplayExtra);
        Assert.Contains(literalRaw,SqlPlainPositionRead.LiteralFinancialDisplayExtra);

        var totals=Source("Domain/Totals.cs");
        Assert.Contains("clientCapture is not null, knownSnapshotRules",totals);
        Assert.Contains("return ReadSqlResultSets(r, out rules",totals);
        var sum=Source("Domain/Totals.SqlSums.cs");
        Assert.Contains("NativeClientValues.Read(rawQty,rawPrice,rawWork)",sum);
        var summary=Source("Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("client?.Root(row, Totals.ReadClientAmount(r, 13)",summary);
        Assert.Contains("Totals.NativeClientValues.Read(r.GetValue(4),r.GetValue(5),r.GetValue(13))",summary);
        Assert.Contains("documentTotals = client.Finish(contractId, header, rules, rows, token, openingCapture)",summary);
        var literal=Source("Domain/EstimateReader.Sparse.cs");
        Assert.Contains("native=Totals.NativeClientValues.Read(r.GetValue(Columns.Qty),r.GetValue(Columns.Price),r.GetValue(Columns.Work))",literal);
        Assert.Contains("if (!basis.MatchesChanges(fields,observed,token)) return null;",literal);
        Assert.Contains("clientCapture:capture,observedTerms:ObserveTerms",literal);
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
