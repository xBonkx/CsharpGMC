using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActExtraTerminalEditMoveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MetadataOnlyEditRetainsNativeHistoricalPrice(bool shared)
    {
        var positionPrice=Math.BitIncrement(30d);
        var historicalPrice=Math.BitIncrement(15d);
        var position=new SqlActExtraCommand.Position(7,0,"Старое","шт",4d,positionPrice,
            true,true,false,false,true,"",shared,shared?2d:0d,"",false);
        var line=new SqlActExtraCommand.Line(8,7,2d,"=2",historicalPrice,0d);
        var retained=SqlActExtraCommand.RetainedEditPrices(position,line);
        Assert.Equal(BitConverter.DoubleToInt64Bits(shared?historicalPrice:positionPrice),
            BitConverter.DoubleToInt64Bits(retained.Price));
        Assert.Equal(BitConverter.DoubleToInt64Bits(historicalPrice),
            BitConverter.DoubleToInt64Bits(retained.LinePrice??retained.Price));
        Assert.Equal(shared,!retained.LinePrice.HasValue);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActExtraCommand.RetainedEditPrices(position,line with {PositionId=9}));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActExtraCommand.RetainedEditPrices(position,line with {Price=double.NaN}));
    }

    [Fact]
    public void MetadataOnlyEditUsesNativePriceThroughDialogSqlAndRedo()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,"src",path));
        var ui=Read("GmcSmeta.App/ActsEditorView.xaml.cs");
        Assert.Contains("string.Equals(priceBox.Text,displayedPriceText,StringComparison.Ordinal)",ui);
        Assert.Contains("preservePrice:values.PreservePrice",ui);
        var command=Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("RetainedEditPrices(p,line)",command);
        Assert.Contains("nativeInverseEdit?price:null",command);
        Assert.Contains("preservePrice:forward.preservePrice",command);
        var sql=Read("GmcSmeta.Core/Db/SqlServerActs.Extras.cs");
        Assert.Contains("row.NativePrice is not double oldNative",sql);
        Assert.Contains("BitConverter.DoubleToInt64Bits(native)!=BitConverter.DoubleToInt64Bits(oldNative)",sql);
        Assert.Contains("clone.Parameters.Add(\"@price\",SqlDbType.Float).Value=nativeInversePrice??(double)price;",sql);
        Assert.Contains("relink.Parameters.Add(\"@price\",SqlDbType.Float).Value=nativeInversePrice??(double)price;",sql);
    }

    [Fact]
    public void ExecutorUsesSingleTerminalScanForReversibleExtraEditAndMove()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        string Read(string file)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
        var executor=Read("SqlWriteExecutor.cs");
        var dispatch=executor.IndexOf("SqlActExtraCommand { RequiresTerminalEditMove: true } extraEditMove",StringComparison.Ordinal);
        var terminal=executor.IndexOf("extraEditMove.ApplyAndRecordEditMove(conn, tx, intent)",StringComparison.Ordinal);
        var generic=executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && dispatch<terminal && terminal<generic);
        var command=Read("SqlActExtraCommand.cs");
        Assert.Contains("action is Action.Move or Action.UndoClone || action==Action.Edit && !clone",command);
        var apply=command[command.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        var edit=apply.IndexOf("SqlServerActs.UpdateExtraLineCore",StringComparison.Ordinal);
        var move=apply.IndexOf("SqlServerActs.MoveExtraLineCore",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        var after=apply.IndexOf("var after=Read(",StringComparison.Ordinal);
        var inverseImage=apply.IndexOf("confirmedReadback=after;",StringComparison.Ordinal);
        Assert.True(edit>=0 && move>edit && journal>move && after>journal && inverseImage>after);
        Assert.Equal(after,apply.LastIndexOf("var after=Read(",StringComparison.Ordinal));
    }

    [Fact]
    public void SpecialExtraMetadataUsesSameTerminalJournalAndNativeLegalWitness()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        var code=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlActExtraCommand.cs"));
        Assert.Contains("allowSpecialForms:protectedEditTarget.HasValue",code);
        Assert.Contains("h.Dependencies(bindGrossAdjustment:true)",code);
        Assert.Contains("allowAdjustedSpecialForms:protectedEditTarget.HasValue && expectedGrossAdjustmentCents!=0",code);
        Assert.Contains("!protectedEditTarget.HasValue && (h.Identity.SectionJson.Length!=0",code);
        Assert.Contains("original.Header.Identity.GrossAdjustmentCents!=0 || original.Header.Identity.SectionJson.Length!=0",code);
        Assert.Contains("original.Header.Identity.SmrBySystem || original.Header.Identity.ManualTotalCents!=-1",code);
        Assert.Equal(2,code.Split("expectedGrossAdjustmentCents:h.Identity.GrossAdjustmentCents",StringSplitOptions.None).Length-1);
        var readback=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlActReceiptReadback.cs"));
        Assert.Contains("SqlActExtraCommand extraCommand=>extraCommand.ReceiptGrossAdjustmentCents",readback);
        Assert.Contains("original.Header.Identity.SpecialForm is null || original.ProtectedEditTarget!=positionId",code);
        Assert.Contains("action is not (Action.Edit or Action.Move or Action.UndoClone)",code);
        Assert.Contains("DATALENGTH(ds_extra)<=@specialTextBytes",code);
        Assert.Contains("new SqlActQuantityCommand.SpecialWorkWitness(Ds(2),Ds(3),Ds(4))",code);
        Assert.Contains("!current.Header.Identity.SameNative(h.Identity)",code);
        Assert.Contains("!after.Header.Identity.SameNative(h.Identity)",code);
        Assert.Contains("after.SpecialRequisites!=current.SpecialRequisites",code);
        var apply=code[code.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        Assert.True(apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal)<
            apply.IndexOf("after.SpecialRequisites!=current.SpecialRequisites",StringComparison.Ordinal));
        var digest=code[code.IndexOf("internal string Digest =>",StringComparison.Ordinal)..
            code.IndexOf("internal string FixtureNonce",StringComparison.Ordinal)];
        Assert.DoesNotContain("SpecialRequisites",digest);
    }

    [Theory]
    [InlineData(true,false,false)]
    [InlineData(false,true,false)]
    [InlineData(false,false,true)]
    [InlineData(false,false,false)]
    public void ReversibleEditRejectsNativePostJournalMetadataOrFormulaMutation(
        bool metadataChanged,bool positionFormulaChanged,bool lineFormulaChanged)
    {
        const string metadata="{\"src\":\"Исходное наименование\"}";
        const string positionFormulas="{\"qty\":\"=2+2\",\"price\":\"=15*2\"}";
        string Evidence(string extra,string formulas)=>SqlActSignatureCommand.Digest(new[]{extra,formulas});
        var original=new SqlActExtraCommand.Position(7,0,"Старое","шт",4d,30d,
            true,true,false,false,false,Evidence(metadata,positionFormulas),false,0d,"",false);
        var expected=original with {Name="Новое"};
        var expectedLine=new SqlActExtraCommand.Line(8,7,4d,"=4",30d,0d);
        // Keep the numeric columns and IDs byte-identical while simulating
        // a journal-trigger change to an otherwise untouched native field.
        var after=expected with { Other=Evidence(metadataChanged?metadata+" ":metadata,
            positionFormulaChanged?positionFormulas.Replace("2+2","3+1",StringComparison.Ordinal):positionFormulas) };
        var line=expectedLine with {Formula=lineFormulaChanged?"=2+2":"=4"};
        if(metadataChanged || positionFormulaChanged || lineFormulaChanged)
            Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireEditedPostimage(after,expected,line,expectedLine));
        else
            SqlActExtraCommand.RequireEditedPostimage(after,expected,line,expectedLine);
    }
}
