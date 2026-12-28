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
    private static CostMaterialsPosition Material(object? qty,object? price,int id=Id)
    {
        using var table=new DataTable();for(var i=0;i<14;i++)table.Columns.Add($"c{i}",typeof(object));
        table.Rows.Add((long)id,(long)System,DBNull.Value,"Клапан","шт",qty??DBNull.Value,price??DBNull.Value,
            DBNull.Value,DBNull.Value,"","","","",DBNull.Value);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        return SqlServerCostSummary.ReadMaterialsPosition(reader,Shape,false);
    }
    private static CostSummaryRow Summary(object? qty,object? price,int id=Id)=>SqlServerCostSummary.FinalizeRow(
        SqlServerCostSummary.MapNativeSummaryPosition(id,System,"Клапан","шт",qty,price,null,null,null,null,"","","",true,null));
    private static EstimateRow Position(object? qty,object? price,int id=Id)
    {
        decimal Dec(object? x)=>x is double d?Money.FromDouble(d):0m;
        return new EstimateRow(RowKind.Position,id,id,id,false,"1","Клапан","шт",Dec(qty),Dec(price),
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
            {RoundRows=rule.Effective,RowRounding=rule,FormRuleEvidence=tags.ExactForm("kp")};
        var md=new CostMaterialsData([], [material],0m,null,false);
        var sd=new CostSummaryData([], [summary],[],[],total.Smr){DocumentTotals=total,RowRounding=rule};
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),3,1,7);
        var owner=new OrdinarySaleOpeningOwner(Contract,9,"kp",Guid.NewGuid().ToString("N"),rule,tags.ExactForm("kp"));
        var kpProof=SqlOrdinarySaleOpening.PrepareRows(Contract,cursor,rule,doc,doc.PositionsInOrder,
            r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),default,owner);
        var materialProof=SqlOrdinarySaleOpening.PrepareRows(Contract,cursor,rule,md,md.Positions,
            r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),default,owner);
        var summaryProof=SqlOrdinarySaleOpening.PrepareRows(Contract,cursor,rule,sd,sd.Rows,
            r=>(r.SystemId,r.Id,r.Qty,r.UPrice,r.NativeSaleValues),default,owner);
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
    [InlineData("{\"round_rows\":false}")]
    [InlineData("{}")]
    public void OneActiveRawSaleTransitionForecastAndOwnReceiptUndoForAllThreeNativeRows(string rules)
    {
        var epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var floor=new SqlWriteFeedCursor(epoch,3,1,7);var terminal=new SqlWriteFeedCursor(epoch,4,1,7);
        var restored=new SqlWriteFeedCursor(epoch,5,1,7);
        var rule=SqlOrdinarySaleOpening.ReadRule("kp","kp",rules,false)!.Value;
        var owner=new OrdinarySaleOpeningOwner(Contract,9,"kp",nonce,rule,new(true,rules));
        SqlNoteWriteBaseline Identity(long id=Id,long objectId=9)
        {
            using var table=new DataTable();for(int i=0;i<10;i++)table.Columns.Add("c"+i,typeof(object));
            var sample=Position(1d,Lower);
            table.Rows.Add(epoch,(long)System,objectId,sample.Name,sample.Unit,DBNull.Value,DBNull.Value,"KP","System","kp");
            using var reader=table.CreateDataReader();Assert.True(reader.Read());return new(reader,Contract,id,schema32Fixture:true);
        }
        SqlPurchasePriceKeyCommand Writer(double original,string input,long id=Id,long objectId=9,bool directCost=false)
        {
            var cell=new SqlScopedNumericCell(Identity(id,objectId),SqlPositionNumericField.SalePrice,SqlWriteValue.From(original),SqlWriteValue.From(null));
            return directCost?SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),session,input):
                SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,input,requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        }
        var writer=Writer(Lower,"2.67500049");var costWriter=Writer(Lower,"2.67500049",directCost:true);
        Assert.NotNull(writer.OrdinarySaleLiteral());Assert.NotNull(costWriter.OrdinarySaleLiteral());
        var prepared=SqlWriteExecutor.Prepare(writer.Intent,writer);var preparedCost=SqlWriteExecutor.Prepare(costWriter.Intent,costWriter);
        var receipt=new SqlWriteReceipt(writer.Intent,writer.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),
            r.OperationId,r.ClientSessionId,epoch,r.RequestFingerprint,version);
        var page=new SqlWriteFeedPage(terminal,[Event(receipt,4)]);
        var undo=writer.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var undoReceipt=new SqlWriteReceipt(undo.Intent,undo.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undoPage=new SqlWriteFeedPage(restored,[Event(undoReceipt,5)]);
        Assert.Equal(Lower,undoReceipt.Changes.Single(c=>c.Target.Field=="price").After.Value);
        var kpA=Position(1d,Lower);var kpB=Position(1d,Lower,2);var kpHigh=Position(1d,Higher);var kpBack=Position(1d,Lower);
        var matA=Material(1d,Lower);var matB=Material(1d,Lower,2);var matHigh=Material(1d,Higher);var matBack=Material(1d,Lower);
        var sumA=Summary(1d,Lower);var sumB=Summary(1d,Lower,2);var sumHigh=Summary(1d,Higher);var sumBack=Summary(1d,Lower);

        Assert.Equal(2.675m,kpA.Price);Assert.Equal(kpA.Price,kpHigh.Price);
        Assert.Equal(matA.Price,matHigh.Price);Assert.Equal(sumA.UPrice,sumHigh.UPrice);
        Assert.Equal(kpA.Amount,kpHigh.Amount);Assert.Equal(sumA.MSell,sumHigh.MSell);
        using var settings=new DataTable();settings.Columns.Add("key");settings.Columns.Add("rules");settings.Rows.Add("kp",rules);
        using var tagReader=settings.CreateDataReader();var tags=TagRules.Read(tagReader);
        var terms=new TotalsContract(Contract,"kp","kp",0m,"sum",0m,0m,0m,0m,0m);
        var total=Totals.CalculateOne(tags,terms,[new(System,0m)],
            [new(System,1m,kpA.Price,0m,false,false),new(System,1m,kpB.Price,0m,false,false)],2);
        Assert.Equal(5.35m,total.Materials);
        Check(kpA,kpB,kpHigh,kpBack,r=>(r.SystemId,r.Id,r.NativeSaleValues),r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),
            rows=>new EstimateDocument(Contract,"","","","","kp",0m,false,false,"",1,2,rows,rows,total)
                 {RoundRows=false,RowRounding=rule,FormRuleEvidence=tags.ExactForm("kp")});
        Check(matA,matB,matHigh,matBack,r=>(r.SystemId,r.Id,r.NativeSaleValues),r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),
            rows=>new CostMaterialsData([],rows,0m,null,false){NativeRowRounding=new("kp",rule)});
        Check(sumA,sumB,sumHigh,sumBack,r=>(r.SystemId,r.Id,r.NativeSaleValues),r=>(r.SystemId,r.Id,r.Qty,r.UPrice,r.NativeSaleValues),
            rows=>new CostSummaryData([],rows,[],[],total.Smr){DocumentTotals=total,RowRounding=rule});

        void Check<T>(T a,T b,T high,T back,Func<T,(long System,long Id,Totals.NativeClientValues? Raw)> read,
            Func<T,(long System,long Id,decimal Qty,decimal Price,Totals.NativeClientValues? Raw)> open,Func<T[],object> imageFor) where T:class
        {
            T[] oldRows=[a,b],newRows=[high,b],undoRows=[back,b];
            var image=imageFor(oldRows);var nextImage=imageFor(newRows);var undoImage=imageFor(undoRows);
            var prior=SqlOrdinarySaleOpening.PrepareRows(Contract,floor,rule,image,oldRows,open,default,owner)!;
            OrdinarySalePublication<T>.RetainOpening(prior);
            Assert.Same(prior,OrdinarySalePublication<T>.OpeningPublicationFor(image,floor));
            var priorA=prior.For(image,floor,a)!;var priorB=prior.For(image,floor,b)!;
            Assert.Equal(2.67m,priorA.Amount);Assert.Equal(2.67m,priorB.Amount);
            var forecast=prior.Forecast(image,floor,a,prepared)!;
            Assert.Same(priorA,forecast.Source);Assert.Equal(2.68m,forecast.Amount);Assert.Equal(Higher,forecast.NativePrice);
            Assert.Equal(2.68m,prior.Forecast(image,floor,a,preparedCost)!.Amount);
            Assert.Equal(2.67m,prior.For(image,floor,a)!.Amount); // pending never mutates authoritative proof
            Assert.Null(prior.Forecast(image,floor,b,prepared));Assert.Null(prior.Forecast(nextImage,floor,a,prepared));
            var stale=Writer(Higher,"3");var later=SqlWriteExecutor.Prepare(stale.Intent,stale);
            Assert.Null(prior.Forecast(image,floor,a,later));
            Assert.Equal(3m,prior.Forecast(image,floor,a,[prepared,later])!.Amount);
            Assert.Null(prior.Forecast(image,floor,a,[later,prepared]));
            Assert.Null(prior.Forecast(image,floor,a,[prepared,preparedCost]));
            var foreign=Writer(Lower,"3",objectId:99);Assert.Null(prior.Forecast(image,floor,a,SqlWriteExecutor.Prepare(foreign.Intent,foreign)));
            var equalCursor=new SqlWriteFeedCursor(epoch,3,1,7);
            Assert.Null(prior.Forecast(image,equalCursor,a,prepared));
            var rebound=prior.RebindSameCompletedCheckpoint(image,equalCursor,nonce)!;
            Assert.Equal(2.68m,rebound.Forecast(image,equalCursor,a,prepared)!.Amount);
            Assert.Null(OrdinarySalePublication<T>.OpeningPublicationFor(image,equalCursor));
            Assert.Null(prior.RebindSameCompletedCheckpoint(image,terminal,nonce));
            Assert.Null(prior.RebindSameCompletedCheckpoint(image,equalCursor,Guid.NewGuid().ToString("N")));
            var lateImage=imageFor(oldRows);var late=new OrdinarySalePublication<T>(lateImage,floor,[(a,priorA),(b,priorB)]);
            OrdinarySalePublication<T>.RetainOpening(late);
            Assert.Null(late.Forecast(lateImage,floor,a,prepared));
            Assert.Null(OrdinarySalePublication<T>.OpeningPublicationFor(lateImage,floor));
            var next=prior.AdvanceConfirmed(image,floor,nextImage,terminal,oldRows,newRows,read,[(writer,receipt)],page,session)!;
            Assert.NotNull(next);
            OrdinarySalePublication<T>.RetainOpening(next);
            Assert.Equal(2.68m,OrdinarySalePublication<T>.OpeningFor(nextImage,terminal,high)!.Amount);
            Assert.Same(priorB,next.For(nextImage,terminal,b));
            T[] staleRows=[a,b];
            Assert.Null(prior.AdvanceConfirmed(image,floor,imageFor(staleRows),terminal,oldRows,staleRows,read,[(writer,receipt)],page,session));
            Assert.Null(prior.AdvanceConfirmed(image,floor,new object(),terminal,oldRows,newRows,read,[(writer,receipt)],page,session));
            // Same effective rounding is not enough: a normal tagged-absent
            // receipt cannot bind a new source which lost or replaced its tag.
            if(rule.Rule==TagRules.RoundRowsRule.Absent && nextImage is EstimateDocument changedTag)
            {
                Assert.Null(prior.AdvanceConfirmed(image,floor,changedTag with {FormRuleEvidence=new(false,null)},terminal,
                    oldRows,newRows,read,[(writer,receipt)],page,session));
                Assert.Null(prior.AdvanceConfirmed(image,floor,changedTag with {FormRuleEvidence=new(true,"{ } ")},terminal,
                    oldRows,newRows,read,[(writer,receipt)],page,session));
            }
            T[] replacedPeer=[high,back];
            Assert.Null(prior.AdvanceConfirmed(image,floor,imageFor(replacedPeer),terminal,oldRows,replacedPeer,read,[(writer,receipt)],page,session));
            Assert.Null(prior.AdvanceConfirmed(image,floor,nextImage,terminal,oldRows,newRows,read,[(writer,receipt)],page,Guid.NewGuid()));
            Assert.Null(prior.AdvanceConfirmed(image,floor,nextImage,terminal,oldRows,newRows,read,[(writer,receipt)],new SqlWriteFeedPage(terminal,[]),session));
            var final=next.AdvanceConfirmed(nextImage,terminal,undoImage,restored,newRows,undoRows,read,[(undo,undoReceipt)],undoPage,session)!;
            Assert.NotNull(final);Assert.Equal(2.67m,final.For(undoImage,restored,back)!.Amount);Assert.Same(priorB,final.For(undoImage,restored,b));
        }
    }
    [Theory]
    [InlineData("kp",null,null,false,true)]
    [InlineData("",null,null,false,true)]
    [InlineData("kp","kp","{}",false,true)]
    [InlineData("kp","KP","{}",false,false)]
    [InlineData("kp","kp","{\"round_rows\":false}",true,false)]
    [InlineData("kp","kp","{\"round_rows\":true,\"vat_top\":true}",false,false)]
    [InlineData("kp","kp","{\"vat_top\":true}",false,false)]
    [InlineData("kp","kp","malformed",false,false)]
    [InlineData("kp","kp","{\"round_rows\":false,\"round_rows\":true}",false,false)]
    public void OpeningRuleIsExactOrdinalAbsentOrExplicitAndNeverMalformed(string form,string? key,string? json,bool oversized,bool accepted) =>
        Assert.Equal(accepted,SqlOrdinarySaleOpening.ReadRule(form,key,json,oversized) is not null);

    [Fact]
    public void NormalRuleRequiresAnExactKpTagForAbsentPropertyAndIneligibleShellOwnersSkipTheProbe()
    {
        var disabled=SqlOrdinarySaleOpening.ReadRule("kp","kp","{\"round_rows\":false}",false)!.Value;
        var absent=SqlOrdinarySaleOpening.ReadRule("kp",null,null,false)!.Value;
        Assert.True(SqlOrdinarySaleOpening.RuleAllowed("kp",disabled,false));
        Assert.False(SqlOrdinarySaleOpening.RuleAllowed("",disabled,false));
        Assert.False(SqlOrdinarySaleOpening.RuleAllowed("kp",absent,false));
        var tagged=SqlOrdinarySaleOpening.ReadRule("kp","kp","{}",false)!.Value;
        Assert.Equal(absent,tagged); // identical decision is not proof of tag presence
        Assert.True(SqlOrdinarySaleOpening.RuleAllowed("kp",tagged,false,new(true,"{}")));
        Assert.False(SqlOrdinarySaleOpening.RuleAllowed("kp",tagged,false,new(false,null)));
        Assert.False(SqlOrdinarySaleOpening.RuleAllowed("kp",tagged,false,new(true,null)));
        Assert.False(SqlOrdinarySaleOpening.RuleAllowed("kp",tagged,false,new(true,"")));
        Assert.False(SqlOrdinarySaleOpening.RuleAllowed("",tagged,false,new(true,"{}")));
        var nonce=Guid.NewGuid().ToString("N");
        var missing=new OrdinarySaleOpeningOwner(Contract,9,"kp",nonce,tagged);
        Assert.False(missing.Valid);Assert.Null(OrdinarySaleEvidence.Capture(missing,System,Id,1d,Lower));
        var exact=new OrdinarySaleOpeningOwner(Contract,9,"kp",nonce,tagged,new(true,"{}"));
        Assert.False(new OrdinarySaleOpeningOwner(Contract,9,"kp",nonce,tagged,new(true,"malformed")).Valid);
        Assert.False(new OrdinarySaleOpeningOwner(Contract,9,"kp",nonce,tagged,new(true,"{\"vat_top\":true}")).Valid);
        Assert.False(new OrdinarySaleOpeningOwner(Contract,9,"kp",nonce,tagged,new(true,"{\"round_rows\":true}")).Valid);
        Assert.True(exact.Valid);Assert.Equal(2.67m,OrdinarySaleEvidence.Capture(exact,System,Id,1d,Lower)!.Amount);
        Assert.Null(OrdinarySaleEvidence.Capture(Contract,System,Id,null,1d,Lower));
        Assert.True(SqlOrdinarySaleOpening.RuleAllowed("kp",absent,true));
        Assert.True(SqlOrdinarySaleOpening.RuleAllowed("",absent,true));
        var doc=new DocRow(7,9,"kp","","","","","",false,0,0,0,0);
        Assert.True(SqlOrdinarySaleOpening.MayProbe(doc,7));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc,8));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc,7,true));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc with {CompanyId=1},7));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc with {Locked=true},7));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc with {BaseContractId=2},7));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc with {StageOf=2},7));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc with {KpArchivedOn="2026-01-01"},7));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc with {LegalIdentity=new(5,true,"","",null,"")},7));
        Assert.False(SqlOrdinarySaleOpening.MayProbe(doc with {Kind="main"},7));
    }

    [Fact]
    public void EarlyOpeningProbeIsAnOwnerGatedPackedResultBeforeAllThreeActualFirstFrames()
    {
        var core=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core");
        var header=File.ReadAllText(Path.Combine(core,"Db","SqlOrdinarySaleOpening.cs"));
        Assert.Contains("GMC_S01_DIAGNOSTIC_CASE_ID",header);Assert.Contains("ordinary_sale_opening",header);
        Assert.Contains("(ordinaryHint || diagnostic)",header);
        Assert.Contains("RuleAllowed(h.Form,h.Rule,diagnostic,h.TagEvidence)",header);
        Assert.Contains("data.FormRuleEvidence!=header.TagEvidence",header);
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
        Assert.Contains("OrdinarySaleAmountText() ?? N2(OptimisticAmount())",row);
        Assert.Contains("ForecastOrdinarySale",row);
        Assert.Contains("OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data)",materials);
        Assert.Contains("MatMoney(ordinary.Amount)",materialLabel);
        Assert.Contains("ReferenceEquals(forecast.Source,OrdinarySaleDisplay)",materialLabel);
        Assert.Contains("ReferenceEquals(input.RawSales?.Target,data)",summary);
        Assert.Contains("record.OrdinarySaleCents=raw?.AmountFor(row)",summary);
        Assert.Contains("r.MCost, r.MSell, r.WCost, r.WSell, r.Ids.Count==1?r.OrdinarySaleCents:null",summaryLabel);
        Assert.Contains("row.MSellText = SumText(rawSaleCents ?? mSell)",summaryLabel);
        Assert.Contains("rawSaleCents.HasValue && wSell==0m ? row.MSellText : SumText(mSell + wSell)",summaryLabel);
        Assert.Contains("row.MatLegacyMargin = mSell - mCost; row.WorkLegacyMargin = wSell - wCost",summaryLabel);
        Assert.Contains("SummaryMoneyDisplay.Margin(mCost, mSell)",summaryLabel);
        Assert.Contains("SummaryMoneyDisplay.Margin(wCost, wSell)",summaryLabel);
        Assert.DoesNotContain("ApplySummaryRawSaleLabel",summaryLabel);
        var pending=AppResourceSource.ReadSource("EstimateView.CostSummary.SalePreview.cs");
        Assert.Contains("SetSummaryAmounts(new(),mCost,mSell,wCost,wSell,kind==\"pos\" && members.Length==1?rawCents:null)",pending);
        Assert.DoesNotContain("ApplySummaryRawSaleLabel",pending);
    }
}
