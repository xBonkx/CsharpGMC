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
    public void MoveHistoryRestoresExactNativeOrdersAndRequiresOwnConfirmedPostimage()
    {
        const System.Reflection.BindingFlags privateInstance=
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var day=new DateTime(2026,12,16);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v1","C","",
            "1",day,day,day,"pos","main",null,"",null,false);
        var header=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(privateInstance).Single()
            .Invoke([scope,4L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),true,
                Array.Empty<SqlWriteValue>(),null,null]);
        var regular=new SqlActExtraCommand.Position(7,4,"Работа","шт",3d,30d,
            false,true,false,false,true,"regular",false,0d,"",false,SystemId:5);
        var extra=regular with {Id=8,Order=17,Extra=true,Other="extra"};
        var line=new SqlActExtraCommand.Line(9,8,3d,"=1+2",30d,0d);
        var original=new SqlActExtraCommand.Original(header,5,"system",0d,0d,
            [regular,extra],[line],[],ProtectedEditTarget:8);
        var owner=Guid.NewGuid();
        var move=SqlActExtraCommand.Move(Guid.NewGuid().ToString("N"),original,8,-1,null,false,Guid.NewGuid(),owner);
        var inverseOperation=Guid.NewGuid();
        var receipt=new SqlWriteReceipt(move.Intent,move.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        Assert.False(move.IsMoveInverse);
        Assert.Throws<InvalidOperationException>(()=>move.CreateInverse(owner,confirmed,inverseOperation));

        // Seed only the transaction-local postimage. SQL turnover/readback itself
        // stays covered by the terminal dispatch test and live acceptance.
        typeof(SqlActExtraCommand).GetField("confirmedReadback",privateInstance)!.SetValue(move,
            original with {Positions=[regular with {Order=1},extra with {Order=0}]});
        Assert.Throws<InvalidOperationException>(()=>move.CreateInverse(Guid.NewGuid(),confirmed,inverseOperation));
        var inverse=move.CreateInverse(owner,confirmed,inverseOperation);
        Assert.True(inverse.IsMoveInverse);
        Assert.Equal(move.ReceiptLineOwners,inverse.ReceiptLineOwners);
        Assert.Collection(inverse.Intent.Changes,
            change=>Check(change,7,1,4),
            change=>Check(change,8,0,17));

        static void Check(SqlWriteChange change,long id,int before,int after)
        {
            Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,id,"order"),change.Target);
            Assert.Equal(SqlWriteValue.From(before),change.Expected);
            Assert.Equal(SqlWriteValue.From(after),change.Desired);
        }
    }

    [Fact]
    public void ConfirmedMoveInverseDependencyRefusalCannotLeaveAnUnusableHistoryHead()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        var code=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","ActsEditorView.ScopedWrites.cs"));
        var ack=code[code.IndexOf("directInverseConflict=pending.Direction!=0",StringComparison.Ordinal)..];
        Assert.Contains("pending.Command.Adapter is SqlActExtraCommand { IsMoveInverse:true }",ack);
        Assert.Contains("result.ErrorType==nameof(SqlWriteDependencyException)",ack);
        Assert.Contains("if(directInverseConflict && ScopedPendingOwnerCurrent(pending)",ack);
        Assert.Contains("ScopedHistorySourceCurrent(pending.Direction,pending.HistorySource)",ack);
    }

    [Fact]
    public void DisplayedSheetWithoutQuantityGraphMatchesExactNativeLineNotRoundedDisplay()
    {
        var line=new SqlActExtraCommand.Line(8,7,2.123456789d,"@42*2",15.123456789d,3.123456789d);
        var row=new SqlServerActs.ActSheetRow(7,3,"1.1","Доппозиция","шт",2.123457m,15.123457m,
            3.123457m,true,"",8,2.123457m,line.Formula,15.123457m,3.123457m,0m,0m,false)
        {
            NativeLineBits=(BitConverter.DoubleToInt64Bits(line.Qty),BitConverter.DoubleToInt64Bits(line.Price),
                BitConverter.DoubleToInt64Bits(line.WorkPrice))
        };
        Assert.True(row.MatchesNativeActLine(line));
        Assert.True((row with {NumText="2.1"}).MatchesNativeActLine(line));
        Assert.False((row with {NativeLineBits=null}).MatchesNativeActLine(line));
        Assert.False(row.MatchesNativeActLine(line with {Qty=Math.BitIncrement(line.Qty)}));
        Assert.False(row.MatchesNativeActLine(line with {Price=Math.BitIncrement(line.Price)}));
        Assert.False(row.MatchesNativeActLine(line with {WorkPrice=Math.BitIncrement(line.WorkPrice)}));
        Assert.False(row.MatchesNativeActLine(line with {Formula="@42+2"}));
        Assert.False(row.MatchesNativeActLine(line with {PositionId=9}));
        Assert.False(row.MatchesNativeActLine(line with {Id=10}));
    }

    [Fact]
    public void MetadataOnlyEditUsesNativeSheetWhenFullFormulaGraphIsUnavailable()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,"src",path));
        var sheet=Read("GmcSmeta.Core/Db/SqlServerActs.Grid.cs");
        Assert.Contains("NativeLineBits = transaction?.IsolationLevel == IsolationLevel.Snapshot",sheet);
        Assert.Contains("BitConverter.DoubleToInt64Bits(r.GetDouble(11))",sheet);
        Assert.Contains("BitConverter.DoubleToInt64Bits(r.GetDouble(13))",sheet);
        Assert.Contains("BitConverter.DoubleToInt64Bits(r.GetDouble(14))",sheet);
        var quantity=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        var proof=quantity[quantity.IndexOf("internal static void RequireDisplayedExtraLines(",StringComparison.Ordinal)..
            quantity.IndexOf("private static Original CaptureExtraEvidence(",StringComparison.Ordinal)];
        Assert.Contains("displayedGraph is null && row.MatchesNativeActLine(line)",proof);
        Assert.DoesNotContain("(double)row.LineQty",proof);
        Assert.DoesNotContain("(double)row.LinePrice",proof);
        Assert.DoesNotContain("(double)row.LineWorkPrice",proof);
        var ui=Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("if(extraAdapter && (extraGrossAdjustment==0 || sheet.Form.Length!=0)",ui);
        Assert.Contains("(!extras && hasExistingExtra || graph is null && (extraDeletion || hasExistingExtra))",ui);
        Assert.Contains("if(header.ExtraFinancialStorageDigest is not null)",ui);
        Assert.Contains("extras=extraDeletion=false;",ui);
        Assert.Contains("extras,extraDeletion,extras || extraEditHeader is not null,extraEditHeader",ui);
        Assert.Contains("SqlActQuantityCommand.RequireDisplayedExtraLines(displayedGraph,sheet,basis)",ui);
        var command=Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("ActQuantityFormulas.Calculate(formulaLines,formulaLines.ToDictionary",command);
        Assert.Contains("ActQuantityFormulas.RequireAllowedStoredReferences(peer.Line.Formula,sources)",command);
        Assert.Contains("original.ProtectedEditTarget is long editTarget",command);
        Assert.Contains("RequireEditedPostimage(saved,expected,line,oldLine with {PositionId=id,Price=linePrice})",command);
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
        var generic=executor.IndexOf("receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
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
        Assert.Contains("requireUnstaged:!protectedEditTarget.HasValue && !allowDeletionChildStage,",code);
        Assert.Contains("allowSpecialForms:protectedEditTarget.HasValue || linkedDeletionTarget.HasValue",code);
        Assert.Contains("(original.LinkedDeletionTarget!=positionId || action!=Action.Delete)",code);
        Assert.Contains("allowAdjustedSpecialForms:(protectedEditTarget.HasValue || linkedDeletionTarget.HasValue) && expectedGrossAdjustmentCents!=0",code);
        Assert.Contains("allowExtraFinancialMetadata:protectedEditTarget.HasValue || allowDeletionFinancialMetadata",code);
        var ui=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","ActsEditorView.ScopedWrites.cs"));
        Assert.Contains("requireUnstaged:false,allowExtras:true,allowSpecialForms:true",ui);
        Assert.Contains("allowAdjustedSpecialForms:extraGrossAdjustment!=0",ui);
        var header=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlActChargeCommand.cs"));
        Assert.Contains("c.stage_of IS NULL AND c.stage_rest=0",header);
        Assert.Contains("OR p.stage_src IS NOT NULL",header);
        Assert.Contains("r.GetInt32(retainedExtra)==1 && r.GetInt32(unsafeExtra)==0",code);
        Assert.Contains("SqlWriteEntity.Contract,h.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive",code);
        var stage=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlStageAllocationCommand.cs"));
        Assert.Contains("g.Members.Select(m => m.Id).Append(g.FullId)",stage);
        Assert.Contains("SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive",stage);
        Assert.Contains("h.Dependencies(bindGrossAdjustment:true)",code);
        Assert.Contains("allowAdjustedSpecialForms:(protectedEditTarget.HasValue || linkedDeletionTarget.HasValue) && expectedGrossAdjustmentCents!=0",code);
        Assert.Contains("!protectedEditTarget.HasValue && !linkedDeletionTarget.HasValue && (h.Identity.SectionJson.Length!=0",code);
        Assert.Contains("var reviewedDeletion=action==Action.Delete && original.LinkedDeletionTarget==positionId",code);
        Assert.Contains("original.Header.Identity.GrossAdjustmentCents==0 || original.Header.Identity.SpecialForm is not null",code);
        Assert.Contains("original.Header.Identity.SmrMode==\"pos\" ||",code);
        Assert.Contains("SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,original.Header.Identity.SmrMode)",code);
        Assert.Contains("!SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,h.Identity.SmrMode)",code);
        Assert.Contains("!protectedEditTarget.HasValue && h.Identity.SmrMode!=\"pos\"",code);
        Assert.Contains("original.Header.Identity.GrossAdjustmentCents!=0 || original.Header.Identity.SectionJson.Length!=0",code);
        Assert.Contains("original.Header.Identity.SmrBySystem || original.Header.Identity.ManualTotalCents!=-1",code);
        Assert.Contains("(original.AllowDeletionFinancialMetadata || original.AllowDeletionChildStage) && !reviewedDeletion",code);
        Assert.Contains("(original.Header.ExtraFinancialStorageDigest is null || original.AllowDeletionFinancialMetadata)",code);
        Assert.Contains("(allowDeletionFinancialMetadata || allowDeletionChildStage) && !linkedDeletionTarget.HasValue",code);
        Assert.Equal(2,code.Split("allowDeletionFinancialMetadata:original.AllowDeletionFinancialMetadata,allowDeletionChildStage:original.AllowDeletionChildStage",StringSplitOptions.None).Length-1);
        Assert.Contains("allowDeletionFinancialMetadata:linkedDeletionTarget.HasValue && displayedGraph?.AllowExtraFinancialMetadata==true",ui);
        Assert.Contains("allowDeletionChildStage:linkedDeletionTarget.HasValue && displayedGraph?.AllowChildStage==true",ui);
        Assert.Equal(2,code.Split("expectedGrossAdjustmentCents:h.Identity.GrossAdjustmentCents",StringSplitOptions.None).Length-1);
        var readback=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlActReceiptReadback.cs"));
        Assert.Contains("SqlActExtraCommand extraCommand=>extraCommand.ReceiptGrossAdjustmentCents",readback);
        Assert.Contains("original.Header.Identity.SpecialForm is null || original.SpecialRequisites is null",code);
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
        Assert.DoesNotContain("ExtraFinancialStorageDigest",digest);
    }

    [Fact]
    public void ExtraFinancialStorageKeepsExactRawValuesAndKeyPresence()
    {
        var markers=new Dictionary<string,string?>
        {
            ["initial"]="  {\"Year\":2026,\"StartNet\":1,\"YearNet\":0}  ",
            ["deductions"]="[1,2]",
            ["opening"]=null
        };
        var original=SqlActChargeOriginal.ExtraFinancialStorageFingerprint(markers);
        Assert.NotNull(original);
        Assert.Equal(original,SqlActChargeOriginal.ExtraFinancialStorageFingerprint(
            markers.Reverse().ToDictionary(p=>p.Key,p=>p.Value)));
        Assert.Null(SqlActChargeOriginal.ExtraFinancialStorageFingerprint(new Dictionary<string,string?>()));
        markers.Remove("opening");
        Assert.NotEqual(original,SqlActChargeOriginal.ExtraFinancialStorageFingerprint(markers));
        markers["opening"]="";
        Assert.NotEqual(original,SqlActChargeOriginal.ExtraFinancialStorageFingerprint(markers));
        markers["opening"]=null;
        markers["initial"]=markers["initial"]!.Trim();
        Assert.NotEqual(original,SqlActChargeOriginal.ExtraFinancialStorageFingerprint(markers));
    }

    [Fact]
    public void BoundedKsStorageReadDoesNotConfuseOversizedWithNull()
    {
        using var rows=new System.Data.DataTable();
        rows.Columns.Add("key",typeof(string));
        rows.Columns.Add("value",typeof(string));
        rows.Columns.Add("bytes",typeof(long));
        rows.Rows.Add("initial",DBNull.Value,DBNull.Value);
        rows.Rows.Add("deductions","",0L);
        using(var reader=rows.CreateDataReader())
        {
            var values=SqlServerKsContractScope.ReadStorageValues(reader,default,16);
            Assert.Null(values["initial"]);
            Assert.Equal("",values["deductions"]);
        }
        rows.Rows.Add("opening",DBNull.Value,18L);
        using var oversized=rows.CreateDataReader();
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlServerKsContractScope.ReadStorageValues(oversized,default,16));
    }

    [Fact]
    public void ExtraFinancialMetadataOptInDoesNotWidenOtherWritersOrUndo()
    {
        var charge=SqlActAdjustedSignatureAdmissionTests.Source("SqlActChargeCommand");
        var extra=SqlActAdjustedSignatureAdmissionTests.Source("SqlActExtraCommand");
        Assert.Contains("bool allowExtraFinancialMetadata=false",charge);
        Assert.Contains(": allowSpecialForms ? DirectChargeEligibility : KsDocumentEligibility;",charge);
        // Only KS readers use the newly reviewed blank historical MAIN number.
        Assert.Contains("DocumentOwnerEligibility = BuildDocumentOwnerEligibility(allowBlankMain:false)",charge);
        Assert.Contains("KsDocumentOwnerEligibility = BuildDocumentOwnerEligibility(allowBlankMain:true)",charge);
        Assert.Contains("DocumentEligibility = DocumentOwnerEligibility",charge);
        Assert.Contains("KsDocumentEligibility = KsDocumentOwnerEligibility",charge);
        Assert.Contains("DirectChargeEligibility = KsDocumentOwnerEligibility",charge);
        Assert.Contains("allowExtraFinancialMetadata || captureSignatureLinkedFinancial",charge);
        Assert.Contains("allowExtraFinancialMetadata:protectedEditTarget.HasValue || allowDeletionFinancialMetadata",extra);
        Assert.Contains("(s.BaseNumber??s.DocumentNumber).Trim(),token,holdLock,includeGroups:false)",charge);
        Assert.Contains("Add(\"@opening\",SqlServerKsContractScope.OpeningKey(objectId,agreementNumber))",charge);
        Assert.Contains("SqlServerKsContractScope.ReadStorageValues(reader,token,maxBytes)",charge);
        Assert.Contains("SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(pair.Value))",charge);
        Assert.Contains("SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Shared",charge);
        Assert.Contains("SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared",charge);
        var apply=extra[extra.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        Assert.True(apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal)<
            apply.IndexOf("after.Header.ExtraFinancialStorageDigest!=current.Header.ExtraFinancialStorageDigest",StringComparison.Ordinal));
        var dependencies=charge[charge.IndexOf("internal IEnumerable<SqlWriteExpectation> Dependencies(",StringComparison.Ordinal)..
            charge.IndexOf("internal SqlActChargeOriginal Advance(",StringComparison.Ordinal)];
        Assert.DoesNotContain("ExtraFinancialStorageDigest",dependencies);
    }

    [Theory]
    [InlineData(false,true,false,false)]
    [InlineData(false,false,true,false)]
    [InlineData(false,false,false,true)]
    [InlineData(false,false,false,false)]
    [InlineData(true,true,false,false)]
    [InlineData(true,false,true,false)]
    [InlineData(true,false,false,true)]
    [InlineData(true,false,false,false)]
    public void ReversibleEditRejectsNativePostJournalMetadataOrFormulaMutation(
        bool clone,bool metadataChanged,bool positionFormulaChanged,bool lineFormulaChanged)
    {
        const string metadata="{\"src\":\"Исходное наименование\",\"excel_imported_qty\":\"4\",\"m2_sys\":2}";
        const string positionFormulas="{\"qty\":\"=2+2\",\"price\":\"=15*2\",\"work_sell\":\"=2*3\"}";
        string Evidence(string extra,string formulas)=>SqlActSignatureCommand.Digest(new[]{extra,formulas});
        var original=new SqlActExtraCommand.Position(7,0,"Старое","шт",4d,30d,
            true,true,false,false,true,Evidence(metadata,positionFormulas),clone,clone?2d:0d,"",false);
        var expected=clone
            ? original with {Id=11,Order=1,Name="Новое",Qty=2d,Shared=false,RemainingQty=0d}
            : original with {Name="Новое"};
        var expectedLine=new SqlActExtraCommand.Line(8,expected.Id,clone?2d:4d,clone?"=2":"=4",30d,0d);
        // Keep the numeric columns and IDs byte-identical while simulating
        // a journal-trigger change to an otherwise untouched native field.
        var after=expected with { Other=Evidence(metadataChanged?metadata+" ":metadata,
            positionFormulaChanged?positionFormulas.Replace("2+2","3+1",StringComparison.Ordinal):positionFormulas) };
        var line=expectedLine with {Formula=lineFormulaChanged?"=1+1":expectedLine.Formula};
        if(metadataChanged || positionFormulaChanged || lineFormulaChanged)
            Assert.Throws<InvalidDataException>(()=>SqlActExtraCommand.RequireEditedPostimage(after,expected,line,expectedLine));
        else
            SqlActExtraCommand.RequireEditedPostimage(after,expected,line,expectedLine);
    }
}
