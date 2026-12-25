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
}
