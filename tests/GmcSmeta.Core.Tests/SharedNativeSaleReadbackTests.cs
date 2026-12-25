using System.Data;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SharedNativeSaleReadbackTests
{
    private const int Contract=41,System=7,Id=1;
    private const double Lower=2.67499951d,Higher=2.67500049d;
    private static readonly SqlServerCostSummary.MaterialsPositionOrdinals Shape=new(0,1,2,3,4,5,6,7,8,9,10,11,12,13);
    private static CostMaterialsPosition Material(object? qty,object? price)
    {
        using var table=new DataTable();for(var i=0;i<14;i++)table.Columns.Add($"c{i}",typeof(object));
        table.Rows.Add((long)Id,(long)System,DBNull.Value,"Клапан","шт",qty??DBNull.Value,price??DBNull.Value,
            DBNull.Value,DBNull.Value,"","","","",DBNull.Value);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        return SqlServerCostSummary.ReadMaterialsPosition(reader,Shape,false);
    }
    private static CostSummaryRow Summary(object? qty,object? price)=>SqlServerCostSummary.FinalizeRow(
        SqlServerCostSummary.MapNativeSummaryPosition(Id,System,"Клапан","шт",qty,price,null,null,null,null,"","","",true,null));
    private static EstimateRow Position(object? qty,object? price)
    {
        decimal Dec(object? x)=>x is double d?Money.FromDouble(d):0m;
        return new EstimateRow(RowKind.Position,1,1,Id,false,"1","Клапан","шт",Dec(qty),Dec(price),
            Money.Amount(Dec(qty),Dec(price)),null,false,""){SystemId=System,WorkPrice=0m}
            .CaptureNativeSaleInputs(Totals.NativeClientValues.Read(qty,price,null));
    }
    private static SqlWriteChange Change(double before,double after)=>new(new(SqlWriteEntity.Position,Id,"price"),SqlWriteValue.From(before),SqlWriteValue.From(after));

    public static IEnumerable<object[]> Terms()
    {
        foreach(var mode in new[]{"sum","pos","percent","systems"})
        foreach(var rule in new[]{"{}","{\"round_rows\":false}"})yield return new object[]{mode,rule};
    }

    [Theory]
    [MemberData(nameof(Terms))]
    public void ActualSharedMoneyPathRequiresSameRawPairBeforePreviewAndFreshNativePairAfterReadback(string mode,string rule)
    {
        using var settings=new DataTable();settings.Columns.Add("key");settings.Columns.Add("rules");settings.Rows.Add("kp",rule);
        using var reader=settings.CreateDataReader();var tags=TagRules.Read(reader);
        var terms=new TotalsContract(Contract,"kp","kp",0m,mode,19.125m,5m,2m,3m,0m);
        var totals=Totals.CalculateOne(tags,terms,[new(System,7.125m)],[new(System,1m,2.675m,0m,false,false)],1);
        var row=Position(1d,Lower);var high=Position(1d,Higher);
        var section=new EstimateRow(RowKind.System,0,0,0,false,"","П1","",0,0,2.675m,null,false,""){SystemId=System};
        var document=new EstimateDocument(Contract,"","","","","kp",0m,false,false,"",1,1,[section,row],[row],totals)
            {RoundRows=false,RowRounding=tags.RowRounding("kp"),SmrMode=mode,SmrPercent=terms.SmrPercent,Statistics=EstimateReader.Statistics(totals)};
        var oldMaterial=Material(1d,Lower);var newMaterial=Material(1d,Higher);
        var oldSummary=Summary(1d,Lower);var newSummary=Summary(1d,Higher);
        var materials=new CostMaterialsData([], [oldMaterial],terms.Transport,null,false);
        var summary=new CostSummaryData([], [oldSummary],[],[],totals.Smr){DocumentTotals=totals,RowRounding=document.RowRounding};
        Assert.Equal(row,high);Assert.Equal(oldMaterial,newMaterial);Assert.Equal(oldSummary,newSummary);
        Assert.Equal(row.NativeSaleValues,oldMaterial.NativeSaleValues);Assert.Equal(row.NativeSaleValues,oldSummary.NativeSaleValues);
        Assert.Equal((1d,Lower),oldSummary.NativeSaleValues!.Value.SalePair);
        Assert.Null((row with{}).NativeSaleValues);Assert.Null((oldSummary with{}).NativeSaleValues);
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(materials,materials with{Positions=[newMaterial]}));
        Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(summary,summary with{Rows=[newSummary]}));
        Assert.NotNull(SqlServerCostSummary.TryReuseEqualReadback(summary,summary with{Rows=[Summary(1d,Lower)]}));
        var mounted=new EditableEstimateRow(row);var same=Position(1d,Lower);
        Assert.True(mounted.TryReuseAuthoritative(same));Assert.Same(same,mounted.Source);
        Assert.False(mounted.TryReuseAuthoritative(high));Assert.Same(same,mounted.Source);

        var good=Change(Lower,Higher);var wrong=Change(2.675d,Higher);
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(document,materials,[[wrong]],default));
        Assert.Null(SqlServerCostSummary.PreviewContract(document,summary,[[wrong]],default));
        Assert.Empty(SqlServerCostSummary.PreparedMoneyRows(summary,[Id],[wrong]));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(document,materials with{Positions=[newMaterial]},[[good]],default));
        Assert.Null(SqlServerCostSummary.PreviewContract(document,summary with{Rows=[newSummary]},[[good]],default));
        EstimateDocument? next=null;
        Assert.Equal(totals,SqlServerCostSummary.PreviewMaterialsContract(document,materials,[[good]],default,share:image=>next=image));
        var projected=Assert.IsType<EstimateDocument>(next);
        Assert.Equal(totals,SqlServerCostSummary.PreviewContract(document,summary,[[good]],default));
        Assert.Null(AcceptedMoneyImage.Create(document,projected,[[wrong]],default));
        var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(document,projected,[[good]],default));
        var ms=Assert.IsType<CostMaterialsData>(delta.Materials(materials,default));
        var ss=Assert.IsType<CostSummaryData>(delta.Summary(summary,default));
        // A pending clone is not a native SQL publication even when all decimals agree.
        Assert.Null(projected.PositionsInOrder.Single().NativeSaleValues);
        Assert.NotSame(oldMaterial,ms.Positions.Single());Assert.Null(ms.Positions.Single().NativeSaleValues);
        Assert.NotSame(oldSummary,ss.Rows.Single());Assert.Null(ss.Rows.Single().NativeSaleValues);
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(ms,materials with{Positions=[newMaterial]}));
        Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(ss,summary with{Rows=[newSummary]}));

        var clientRow=new Totals.ClientRow(Id,System,1m,2.675m,0m){Native=Totals.NativeClientValues.Read(1d,Lower,0d)};
        var basis=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,false,false,7.125m,1,[clientRow],totals));
        Assert.True(basis.MatchesDisplayed([oldSummary]));Assert.False(basis.MatchesDisplayed([newSummary]));
        Assert.False(basis.TryProjectLiteral(wrong,clientRow,out _));
        Assert.True(basis.TryProjectLiteral(good,clientRow,out var observed));
        var terminal=Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(new Dictionary<long,SqlPositionFeedFields>{{Id,SqlPositionFeedFields.SalePrice}},
            new Dictionary<long,Totals.ClientRow>{{Id,observed}},default));
        Assert.Equal(totals,terminal.Document);Assert.True(terminal.MatchesDisplayed([newSummary]));Assert.False(terminal.MatchesDisplayed([oldSummary]));
        // This is source transport, not a unilateral change to money/rule of signed or legacy documents.
        Assert.Equal(2.68m,totals.Materials);Assert.Equal(row.Amount,projected.PositionsInOrder.Single().Amount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SummaryParentProjectionUsesActualTypedNativePostimageAndExactCapturedRule(bool roundRows)
    {
        var rule=new TagRules.RoundRowsDecision(roundRows?TagRules.RoundRowsRule.Enabled:TagRules.RoundRowsRule.Disabled,roundRows);
        const double qty=2d,oldPrice=10d,newPrice=12.3456789012345d;
        var sourceRow=new EstimateRow(RowKind.Position,1,1,Id,false,"1","Монтаж воздуховодов","шт",2m,10m,20m,null,false,"")
            {SystemId=System}.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(qty,oldPrice,null));
        var section=new EstimateRow(RowKind.System,0,0,0,false,"1","П1","",0m,0m,20m,null,false,""){SystemId=System};
        var raw=new EstimateDocument(Contract,"","","","","kp",0m,false,false,"",1,1,[section,sourceRow],[sourceRow],
            new ContractTotals(Contract,"kp","kp",0m,0m,0m,0m,0m,0m,1)){RoundRows=roundRows,RowRounding=rule,SmrMode="sum"};
        var doc=EstimateDeletePreview.Calculate(raw,raw.Rows,roundRows);
        CostSummaryRow Summary(double q)=>SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(Id,System,sourceRow.Name,sourceRow.Unit,
            q,oldPrice,null,null,null,null,"","","",true,null),roundClientRows:roundRows);
        var summary=new CostSummaryData([], [Summary(qty)], [], [], doc.Totals.Smr)
            {DocumentTotals=doc.Totals,RowRounding=rule,RoundClientRows=roundRows};
        var change=Change(oldPrice,newPrice);
        EstimateDocument? projected=null;
        Assert.NotNull(SqlServerCostSummary.PreviewContract(doc,summary,[[change]],default,share:image=>projected=image));
        Assert.NotNull(projected);Assert.Equal(Money.FromDouble(newPrice),projected.PositionsInOrder[0].Price);
        Assert.Null(projected.PositionsInOrder[0].NativeReadValues);
        Assert.Null(SqlServerCostSummary.PreviewContract(doc,summary with{Rows=[Summary(Math.BitIncrement(qty))]},[[change]],default));
        Assert.Null(SqlServerCostSummary.PreviewContract(doc,summary with{RoundClientRows=!roundRows},[[change]],default));
        var edit=new EstimateEditPreview.Edit(Id,"price","NOT A NUMBER"){NativeChange=change};
        Assert.Equal(projected.Totals,EstimateEditPreview.TryCreate(doc,[edit])!.Totals);
        var wrong=edit with {NativeChange=Change(Math.BitIncrement(oldPrice),newPrice)};
        Assert.Null(EstimateEditPreview.TryCreate(doc,[wrong]));
        Assert.Null(EstimateEditPreview.TryCreate(doc,[edit,edit]));
    }

    [Theory]
    [InlineData("price","ok")]
    [InlineData("qty","ok")]
    [InlineData("purchase_price","ok")]
    [InlineData("price","peer")]
    [InlineData("price","missing")]
    [InlineData("price","stale")]
    [InlineData("purchase_price","peer")]
    [InlineData("purchase_price","stale")]
    [InlineData("price","wrong_receipt")]
    public void ConfirmedCostProjectionRetainsOnlyExactOwnNativeSaleOperands(string field,string drift)
    {
        // Use the ordinary cost readers and the actual addressed money-overlay
        // paths. The two graph values can have the same visible decimals.
        var oldMaterial=Material(1d,Lower);var oldSummary=Summary(1d,Lower);
        var materials=new CostMaterialsData([], [oldMaterial],0m,null,false);
        var summary=new CostSummaryData([], [oldSummary],[],[],0m);
        SqlWriteTarget Target(string name)=>new(SqlWriteEntity.Position,Id,name);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var original=field=="price"?V(Lower):field=="qty"?V(1d):V(null);
        var desired=field=="price"?V(Higher):field=="qty"?V(Math.BitIncrement(1d)):V(5d);
        var change=new SqlWriteChange(Target(field),original,desired);
        var receipt=new Dictionary<SqlWriteTarget,SqlWriteAppliedChange>
        {
            [change.Target]=new(change.Target,change.Expected,drift=="wrong_receipt"?V(2.675d):change.Desired)
        };
        var beforeQty=1d;
        var beforePrice=drift=="stale"?Higher:Lower;
        var afterQty=field=="qty"?(double)desired.Value!:drift=="peer"?Math.BitIncrement(1d):beforeQty;
        var afterPrice=field=="price"?(double)desired.Value!:beforePrice;
        var beforeGraph=new SqlLinkedFinancialGraph.Snapshot(Contract,new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [Target("qty")]=V(beforeQty),[Target("price")]=V(beforePrice) });
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [Target("qty")]=V(afterQty),[Target("price")]=V(afterPrice) };
        if(drift=="missing")cells.Remove(Target("price"));
        var afterGraph=new SqlLinkedFinancialGraph.Snapshot(Contract,cells);
        var native=Totals.NativeClientValues.ReadConfirmedSale(beforeGraph,afterGraph,Id,receipt);
        if(native is not {} pair)
        {
            Assert.True(drift is "peer" or "missing" or "wrong_receipt" || drift=="stale" && field=="price");
            return;
        }
        var pending=oldMaterial with {Qty=Money.FromDouble(afterQty),Price=Money.FromDouble(afterPrice),
            Plan=field=="purchase_price"?5m:oldMaterial.Plan};
        var prepared=pending.ConfirmSaleReadback(oldMaterial,pair.Before,pair.After);
        var money=SqlServerCostSummary.PreparedMoneyRows(summary,[Id],[change],confirmedReadback:
            (old,next)=>next.ConfirmSaleReadback(old,pair.Before,pair.After));
        if(drift!="ok")
        {
            Assert.Null(prepared);
            Assert.Empty(money);
            return;
        }
        Assert.NotNull(prepared);
        var nextMaterials=MaterialsProjection.PreviewRows(materials,new HashSet<long>{Id},row=>prepared!);
        var nextSummary=Assert.IsType<CostSummaryData>(SqlServerCostSummary.OverlaySummaryMoney(summary,[money],CostMissingPrice.None,out _,default));
        Assert.Equal(pair.After,nextMaterials.Positions.Single().NativeSaleValues);
        Assert.Equal(pair.After,nextSummary.Rows.Single().NativeSaleValues);
        Assert.Equal(pair.Before,oldMaterial.NativeSaleValues);
        Assert.Equal(pair.Before,oldSummary.NativeSaleValues);
        Assert.Null((nextMaterials.Positions.Single() with {}).NativeSaleValues);
        Assert.Null((nextSummary.Rows.Single() with {}).NativeSaleValues);
        var inverse=new Dictionary<SqlWriteTarget,SqlWriteAppliedChange>
        { [change.Target]=new(change.Target,change.Desired,change.Expected) };
        var undo=Totals.NativeClientValues.ReadConfirmedSale(afterGraph,beforeGraph,Id,inverse);
        Assert.True(undo.HasValue);
        var inverseMaterial=nextMaterials.Positions.Single() with {Qty=oldMaterial.Qty,Price=oldMaterial.Price,Plan=oldMaterial.Plan};
        var restored=inverseMaterial.ConfirmSaleReadback(nextMaterials.Positions.Single(),undo.Value.Before,undo.Value.After);
        Assert.Equal(pair.Before,Assert.IsType<CostMaterialsPosition>(restored).NativeSaleValues);
        var inverseMoney=SqlServerCostSummary.PreparedMoneyRows(nextSummary,[Id],
            [new SqlWriteChange(change.Target,change.Desired,change.Expected)],confirmedReadback:
            (old,next)=>next.ConfirmSaleReadback(old,undo.Value.Before,undo.Value.After));
        Assert.Equal(pair.Before,inverseMoney[Id].NativeSaleValues);
    }

    [Fact]
    public void AllNativeReuseGatesDistinguishSqlNullPositiveZeroNegativeZeroAndUnavailableProof()
    {
        var nullRoot=Position(null,Lower);var zero=Position(0d,Lower);
        Assert.Equal(nullRoot,zero);Assert.False(nullRoot.SameNativeSaleInputs(zero));
        Assert.False(zero.SameNativeSaleInputs(Position(BitConverter.Int64BitsToDouble(long.MinValue),Lower)));
        Assert.False(nullRoot.SameNativeSaleInputs(nullRoot with{}));
        var msNull=Material(null,Lower);var msZero=Material(0d,Lower);
        Assert.Equal(msNull,msZero);Assert.False(msNull.SameNativeSaleInputs(msZero));
        var ssNull=Summary(null,Lower);var ssZero=Summary(0d,Lower);
        Assert.Equal(ssNull,ssZero);Assert.False(ssNull.SameNativeSaleInputs(ssZero));
        Assert.False(ssZero.SameNativeSaleInputs(Summary(BitConverter.Int64BitsToDouble(long.MinValue),Lower)));
        Assert.False(ssNull.SameNativeSaleInputs(ssNull with{}));
    }

    [Theory]
    [InlineData("purchase",false)] [InlineData("note",false)]
    [InlineData("purchase",true)] [InlineData("note",true)]
    public void ConfirmedUnchangedKpPairIsRetainedOnlyFromTheExactTerminalGraph(string field,bool peer)
    {
        var old=Position(1d,Lower);
        SqlWriteTarget Target(string name)=>new(SqlWriteEntity.Position,Id,name);
        SqlLinkedFinancialGraph.Snapshot Graph(double price)=>new(Contract,new Dictionary<SqlWriteTarget,SqlWriteValue>
            {{Target("qty"),SqlWriteValue.From(1d)},{Target("price"),SqlWriteValue.From(price)}});
        var before=Graph(Lower);var after=Graph(peer?Higher:Lower);
        var next=field=="purchase"?old with {PurchasePrice=5m}:old with {Note="confirmed"};
        Assert.Null(next.NativeReadValues);
        var verified=next.ConfirmUnchangedSaleReadback(old,before,after);
        if(peer){Assert.Null(verified);return;}
        Assert.Same(next,verified); Assert.Equal(old.NativeReadValues,verified!.NativeReadValues);
        Assert.Null((next with {}).NativeReadValues);
        Assert.Null((old with {PurchasePrice=5m}).ConfirmUnchangedSaleReadback(old with{},before,after));
        Assert.Null((old with {PurchasePrice=5m}).ConfirmUnchangedSaleReadback(old,Graph(Higher),Graph(Higher)));
        Assert.Null((old with {Qty=2m}).ConfirmUnchangedSaleReadback(old,before,after));
        var inverse=next with {PurchasePrice=old.PurchasePrice,Note=old.Note};
        Assert.NotNull(inverse.ConfirmUnchangedSaleReadback(next,after,before));
        Assert.True(old.SameNativeSaleInputs(inverse));
    }


    [Theory]
    [InlineData("{}",2.67499951,2.67)]
    [InlineData("{}",2.675,2.67)]
    [InlineData("{}",2.67500049,2.68)]
    [InlineData("{\"round_rows\":false}",2.67499951,2.67)]
    [InlineData("{\"round_rows\":false}",2.675,2.67)]
    [InlineData("{\"round_rows\":false}",2.67500049,2.68)]
    [InlineData("{\"round_rows\":true}",2.67499951,2.68)]
    [InlineData("{\"round_rows\":true}",2.675,2.68)]
    [InlineData("{\"round_rows\":true}",2.67500049,2.68)]
    public void OneOpeningPublicationUsesAllThreeExistingNativeTransportsWithoutChangingCanonicalTotals(string json,double price,double cents)
    {
        var rule=SqlOrdinarySaleOpening.ReadRule("kp","kp",json,false)!.Value;
        using var settings=new DataTable();settings.Columns.Add("key");settings.Columns.Add("rules");settings.Rows.Add("kp",json);
        using var reader=settings.CreateDataReader();var tags=TagRules.Read(reader);
        Assert.Equal(tags.RowRounding("kp"),rule);
        var terms=new TotalsContract(Contract,"kp","kp",0m,"sum",0m,0m,0m,0m,0m);
        var total=Totals.CalculateOne(tags,terms,[new(System,0m)],[new(System,1m,2.675m,0m,false,false)],1);
        var kp=Position(1d,price);var material=Material(1d,price);var summary=Summary(1d,price);
        var doc=new EstimateDocument(Contract,"","","","","kp",0m,false,false,"",1,1,[kp],[kp],total)
            {RoundRows=rule.Effective,RowRounding=rule};
        var md=new CostMaterialsData([], [material],0m,null,false);
        var sd=new CostSummaryData([], [summary],[],[],total.Smr){DocumentTotals=total,RowRounding=rule};
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),3,1,7);
        var kpProof=SqlOrdinarySaleOpening.PrepareRows(Contract,cursor,rule,doc,doc.PositionsInOrder,
            r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),default);
        var materialProof=SqlOrdinarySaleOpening.PrepareRows(Contract,cursor,rule,md,md.Positions,
            r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),default);
        var summaryProof=SqlOrdinarySaleOpening.PrepareRows(Contract,cursor,rule,sd,sd.Rows,
            r=>(r.SystemId,r.Id,r.Qty,r.UPrice,r.NativeSaleValues),default);
        Assert.Equal(2.68m,total.Materials);Assert.Equal(2.68m,kp.Amount);
        if(rule.Effective)
        {
            Assert.Null(kpProof);Assert.Null(materialProof);Assert.Null(summaryProof);
            Assert.Null(OrdinarySalePublication<EstimateRow>.OpeningAccessor(doc));
            Assert.Equal(EstimateVisualPolicy.AmountText(2.68m),new EditableEstimateRow(kp).DisplayAmountText);
            return;
        }
        OrdinarySalePublication<EstimateRow>.RetainOpening(kpProof!);
        OrdinarySalePublication<CostMaterialsPosition>.RetainOpening(materialProof!);
        OrdinarySalePublication<CostSummaryRow>.RetainOpening(summaryProof!);
        var expected=Money.FromDouble(cents);
        var access=OrdinarySalePublication<EstimateRow>.OpeningAccessor(doc)!;
        Assert.Null(OrdinarySalePublication<EstimateRow>.OpeningAccessor(doc with{}));
        Assert.Null(access(kp with{}));
        Assert.Equal(expected,OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(md)!(material)!.Amount);
        Assert.Equal(expected,OrdinarySalePublication<CostSummaryRow>.OpeningAccessor(sd)!(summary)!.Amount);
        var opening=new EstimateRowViewIndex.OpeningPrefix(doc.Rows,[new(kp,false,0)],false,access);
        var display=Assert.Single(EstimateRowViewIndex.PrepareUnpublished(doc.Rows,false,default,opening,access));
        Assert.Equal(EstimateVisualPolicy.AmountText(expected),display.DisplayAmountText);
        Assert.Equal(kp.DisplayAmount,display.DisplayAmount);
        var next=Position(1d,price);
        Assert.True(display.TryReuseAuthoritative(next));
        Assert.Equal(EstimateVisualPolicy.AmountText(2.68m),display.DisplayAmountText);
        Assert.Equal(expected,OrdinarySalePublication<EstimateRow>.OpeningFor(doc,cursor,kp)!.Amount);
        Assert.Equal(expected,OrdinarySalePublication<CostMaterialsPosition>.OpeningFor(md,cursor,material)!.Amount);
        Assert.Equal(expected,OrdinarySalePublication<CostSummaryRow>.OpeningFor(sd,cursor,summary)!.Amount);
        Assert.Null(OrdinarySalePublication<EstimateRow>.OpeningFor(doc with{},cursor,kp));
        Assert.Null(OrdinarySalePublication<CostMaterialsPosition>.OpeningFor(md with{},cursor,material));
        Assert.Null(OrdinarySalePublication<CostSummaryRow>.OpeningFor(sd with{},cursor,summary));
        Assert.Null(OrdinarySalePublication<EstimateRow>.OpeningFor(doc,cursor,kp with{}));
        Assert.Null(OrdinarySalePublication<CostMaterialsPosition>.OpeningFor(md,cursor,material with{}));
        Assert.Null(OrdinarySalePublication<CostSummaryRow>.OpeningFor(sd,cursor,summary with{}));
        Assert.Null(OrdinarySalePublication<EstimateRow>.OpeningFor(doc,new SqlWriteFeedCursor(cursor.ProtocolEpoch,3,1,7),kp));
        Assert.Null(OrdinarySalePublication<CostMaterialsPosition>.OpeningFor(md,cursor,material,pending:true));
        Assert.Null(OrdinarySalePublication<CostSummaryRow>.OpeningFor(sd,cursor,summary,pending:true));
    }

    [Theory]
    [InlineData("kp",null,null,false,true)]
    [InlineData("",null,null,false,true)]
    [InlineData("kp","kp","{}",false,true)]
    [InlineData("kp","KP","{}",false,false)]
    [InlineData("kp","kp","{\"round_rows\":false}",true,false)]
    [InlineData("kp","kp","{\"round_rows\":true,\"vat_top\":true}",false,false)]
    [InlineData("kp","kp","{\"round_rows\":false,\"round_rows\":true}",false,false)]
    public void OpeningRuleIsExactOrdinalAbsentOrExplicitAndNeverMalformed(string form,string? key,string? json,bool oversized,bool accepted) =>
        Assert.Equal(accepted,SqlOrdinarySaleOpening.ReadRule(form,key,json,oversized) is not null);

    [Fact]
    public void EarlyOpeningProbeIsAnOptInPackedResultBeforeAllThreeActualFirstFrames()
    {
        var core=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core");
        var header=File.ReadAllText(Path.Combine(core,"Db","SqlOrdinarySaleOpening.cs"));
        Assert.Contains("GMC_S01_DIAGNOSTIC_CASE_ID",header);Assert.Contains("ordinary_sale_opening",header);
        Assert.Contains("SqlWriteProtocolAdmission.Fixture32SchemaPredicate",header);
        Assert.Contains("c.locked=0 AND o.archived=0",header);
        Assert.Contains("c.vat_rate=0 AND c.discount_percent=0",header);
        Assert.DoesNotContain("ExecuteReader",header);
        var kp=File.ReadAllText(Path.Combine(core,"Domain","Estimate.cs"));
        Assert.Contains("openingSales.Prefix(\"@id\")+cmd.CommandText",kp);
        Assert.Contains("openingSales?.Bind(transaction,document,metadata,token)",kp);
        var material=File.ReadAllText(Path.Combine(core,"Db","SqlMaterialsSnapshotRead.cs"));
        Assert.Contains("openingSales?.Prefix(\"@owner\")",material);
        var attach=material.IndexOf("openingSales.Bind(tx,contractId,data,token)",StringComparison.Ordinal);
        Assert.True(attach>=0 && material.IndexOf("displayReady?.Invoke(data)",attach,StringComparison.Ordinal)>attach);
        var summary=File.ReadAllText(Path.Combine(core,"Db","SqlServerCostSummary.Read.cs"));
        Assert.Contains("openingSales.Prefix(\"@id\")+command.CommandText",summary);
        Assert.Contains("openingSales?.Bind(transaction,contractId,data,token)",summary);
    }

    [Fact]
    public void ActualFirstFrameRowFormattersUseIdenticalSealedDisplayProofWithoutChangingContractTotals()
    {
        var kp=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var row=AppResourceSource.ReadSource("EditableEstimateRow.cs");
        var materials=AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var materialLabel=AppResourceSource.ReadSource("EstimateView.Materials.PricePreview.cs");
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.Projection.cs");
        var summaryLabel=AppResourceSource.ReadSource("EstimateView.CostSummary.Rows.cs");
        Assert.Contains("OpeningAccessor(initial)",kp);Assert.Contains("offered = new(initial.Rows, prefix, prepareInitialArea,ordinarySale)",kp);
        Assert.Contains("? ordinary.Amount : OptimisticAmount()",row);
        Assert.Contains("OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data)",materials);
        Assert.Contains("MatMoney(ordinary.Amount)",materialLabel);
        Assert.Contains("OrdinarySalePublication<CostSummaryRow>.OpeningAccessor(data)",summary);
        Assert.Contains("display.MSellText=SumText(ordinary.Amount)",summaryLabel);
        Assert.Contains("r.MCost, r.MSell, r.WCost, r.WSell",summaryLabel);
    }
}
