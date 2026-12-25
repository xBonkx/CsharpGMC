using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentMaterialsSaleHistorySourceTests
{
    [Fact]
    public void ParentAckDoesNotAdmitMaterialsHistoryUntilItsOwnExactReadAndFinalOwnerCheck()
    {
        static string Read(string name)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir.FullName,"src","GmcSmeta.App",name))) dir = dir.Parent!;
            return File.ReadAllText(Path.Combine(dir.FullName,"src","GmcSmeta.App",name)).Replace("\r\n","\n");
        }
        var router = Read("EstimateView.ScopedDiscount.cs");
        Assert.Contains("IsVisibleMaterialsSaleHistory(steps[^1].Command) && !MaterialsSaleHistoryPublished(steps[^1])", router);
        Assert.Contains("CaptureMaterialsSaleHistoryOwner(undo, previous)", router);
        Assert.Contains("ownerBeforeAdmission: numericOwner ?? identityOwner", router);
        var feed = Read("EstimateView.ScopedMaterialsFeed.cs");
        var gate = feed[feed.IndexOf("private bool IsVisibleMaterialsSaleHistory(")..feed.IndexOf("private bool CanPollScopedMaterials(")];
        Assert.Contains("IsDirectMaterialsSalePrice: true", gate);
        Assert.Contains("IsExplicitMaterialsPriceClear: true", gate);
        Assert.Contains("_materialsRevision.Length != 0 && _materialsRevision == _serverRevision", gate);
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)", gate);
        Assert.Contains("number.MatchesOwnedReadback(receipt, cells.Numbers)", gate);
        Assert.Contains("MaterialsSaleGroupPublished(number)", gate);
        Assert.Contains("number.HasDisplayedGroup", gate);
        Assert.Contains("number.MatchesOwnedGroupComposition(row.MemberIds)", gate);
        foreach (var owner in new[] { "visit == _materialsFeedVisit", "load == _materialsLoadVersion",
            "ReferenceEquals(cells, _scopedMaterialsCells)", "ReferenceEquals(data, _materialsData)",
            "ReferenceEquals(previous.Command, steps[^1].Command)", "ReferenceEquals(previous.Result, steps[^1].Result)" })
            Assert.Contains(owner, gate);
        Assert.DoesNotContain("SelectedItem", gate);
        Assert.DoesNotContain("CurrentCell", gate);
        var load = Read("EstimateView.Materials.cs");
        var finish = load[load.IndexOf("request.Dispose(); // release ownership before updating UI state")..];
        Assert.Contains("else if (readNonce is not null) UpdateUndoButtons();", finish[finish.IndexOf("_materialsLoading = false;")..]);
    }

    [Fact]
    public void ReceiptMatchesItsOwnPriceAndFormulaNotAnUnrelatedQuantity()
    {
        var native = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key, object value) => typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true); Set(nameof(native.ProtocolEpoch), Guid.NewGuid());
        Set(nameof(native.ContractId), 12L); Set(nameof(native.ObjectId), 13L);
        Set(nameof(native.SystemId), 14L); Set(nameof(native.PositionId), 15L);
        Set(nameof(native.Field), "note"); Set(nameof(native.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(native.Unit), SqlWriteValue.From("шт")); Set(nameof(native.CatalogId), SqlWriteValue.From(null));
        Set(nameof(native.Form), SqlWriteValue.From(""));
        var before = new SqlScopedNumericCell(native, SqlPositionNumericField.SalePrice, SqlWriteValue.From(null), SqlWriteValue.From("\"=1+2\""));
        var session = Guid.NewGuid();
        var sale = SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Guid.NewGuid().ToString("N"), before,
            Guid.NewGuid(), session, "37");
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent, c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        Assert.True(sale.IsDirectMaterialsSalePrice);
        Assert.False(SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"), before,
            Guid.NewGuid(), session, "37", requireInEstimate: true).IsDirectMaterialsSalePrice);
        var result = Confirm(sale);
        var accepted = sale.AdvanceOwnedLogical(session, result);
        var numbers = new Dictionary<(long,string), SqlScopedNumericCell>
        {
            [(15,"price")] = accepted,
            [(15,"qty")] = new(native, SqlPositionNumericField.Quantity, SqlWriteValue.From(99d), SqlWriteValue.From(null))
        };
        Assert.True(sale.MatchesOwnedReadback(result.Receipt!, numbers));
        var undo = sale.CreateInverse(session, result, Guid.NewGuid());
        Assert.DoesNotContain(undo.Intent.Changes, c => c.Target.Field == "qty");
        var undone = Confirm(undo);
        numbers[(15,"price")] = before;
        Assert.True(undo.MatchesOwnedReadback(undone.Receipt!, numbers));
        Assert.False(sale.MatchesOwnedReadback(result.Receipt!, numbers));
        Assert.True(undo.IsDirectMaterialsSalePrice);
        var redo = undo.CreateInverse(session, undone, Guid.NewGuid());
        Assert.True(redo.IsDirectMaterialsSalePrice);
        Assert.Equal(sale.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        numbers[(15,"price")] = new(native, before.Field, accepted.Value, before.FormulaEvidence);
        Assert.False(sale.MatchesOwnedReadback(result.Receipt!, numbers));
    }

    private static SqlNoteWriteBaseline OrdinaryRoot(Guid epoch, long id)
    {
        var native = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key, object value) => typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true); Set(nameof(native.ProtocolEpoch), epoch);
        Set(nameof(native.ContractId), 12L); Set(nameof(native.ObjectId), 13L);
        Set(nameof(native.SystemId), 14L); Set(nameof(native.PositionId), id);
        Set(nameof(native.Field), "note"); Set(nameof(native.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(native.Unit), SqlWriteValue.From("шт")); Set(nameof(native.CatalogId), SqlWriteValue.From(null));
        Set(nameof(native.Form), SqlWriteValue.From(""));
        return native;
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "")]
    [InlineData(true, "{\"work_price\":\"=1+2\"}")]
    public void OwnEstimateLiteralRetainsStructureOnlyWithExactNativeTerminalValueAndRawMap(bool quantity, string? rawMap)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        var leaf = OrdinaryRoot(epoch,10);
        var owner = new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var row = new SqlEstimateIdentityOriginal.Row(10,14,null,null,false,leaf.Name,leaf.Unit,leaf.CatalogId,
            SqlWriteValue.From(12d),SqlWriteValue.From(null),SqlWriteValue.From(null),SqlWriteValue.From(rawMap));
        var unrelated = row with { Id = 20 };
        SqlEstimateIdentityOriginal Snapshot(params SqlEstimateIdentityOriginal.Row[] rows) =>
            new(nonce,owner,rows) { EstimateCells = true };
        var source = Snapshot(row,unrelated);
        var field = quantity ? SqlPositionNumericField.Quantity : SqlPositionNumericField.SalePrice;
        var cmd = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,new SqlScopedNumericCell(leaf,field,SqlWriteValue.From(12d),SqlWriteValue.From(null)),
            Guid.NewGuid(),session,"27.1",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var receipt = new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(d => new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        SqlPurchasePriceOriginal Read(double price, string? map) => new(leaf, SqlWriteValue.From(price),SqlWriteValue.From(map),field);
        var fresh = Read(27.1d,rawMap);
        var result = Assert.IsType<SqlEstimateIdentityOriginal>(source.AfterOwnLiteral(nonce,owner,fresh,receipt));
        Assert.Same(unrelated,result.Rows[20]);
        Assert.Same(row.Formulas,result.Rows[10].Formulas);
        Assert.Equal(SqlWriteValue.From(quantity ? 27.1d : 12d),result.Rows[10].Quantity);
        Assert.Equal(SqlWriteValue.From(12d),source.Rows[10].Quantity);
        if (!quantity) Assert.Same(source,result);
        Assert.Null(source.AfterOwnLiteral(nonce,owner,Read(Math.BitIncrement(27.1d),rawMap),receipt));
        Assert.Null(source.AfterOwnLiteral(nonce,owner,Read(27.1d,rawMap is null ? "" : null),receipt));
        Assert.Null(source.AfterOwnLiteral(nonce,owner with { Locked = true },fresh,receipt));
        Assert.Null(source.AfterOwnLiteral(Guid.NewGuid().ToString("N"),owner,fresh,receipt));
        Assert.Null(Snapshot(row,unrelated with { Parent = 10 }).AfterOwnLiteral(nonce,owner,fresh,receipt));
        if (quantity) Assert.Null(Snapshot(row with { Quantity = SqlWriteValue.From(Math.BitIncrement(12d)) })
            .AfterOwnLiteral(nonce,owner,fresh,receipt));
    }

    [Theory]
    [InlineData("applied",2,-1,false)]
    [InlineData("applied",SqlWriteQueueMode.MaxPendingCommands,-1,true)]
    [InlineData("unknown",5,2,true)]
    [InlineData("one-bit",5,2,true)]
    [InlineData("different-field",5,2,true)]
    [InlineData("applied",SqlWriteQueueMode.MaxPendingCommands,-1,false)]
    [InlineData("rejected",5,0,false)]
    [InlineData("rejected",5,2,false)]
    [InlineData("unknown",5,2,false)]
    [InlineData("foreign",5,2,false)]
    [InlineData("one-bit",5,2,false)]
    public async Task RepeatedEstimateNumberUsesVerifiedPreviousReceiptWithoutBlockingInput(string outcome, int count, int faultAt, bool quantity)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        SqlPurchasePriceKeyCommand Edit(SqlScopedNumericCell before, string input) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,before,Guid.NewGuid(),session,input,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(c.Intent,c.Intent.Changes.Select(d => new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));
        static SqlWritePreparedCommand Prepare(SqlPurchasePriceKeyCommand c) => SqlWriteExecutor.Prepare(c.Intent,c);
        var field = quantity ? SqlPositionNumericField.Quantity : SqlPositionNumericField.SalePrice;
        var original = new SqlScopedNumericCell(OrdinaryRoot(epoch,10),field,SqlWriteValue.From(12d),SqlWriteValue.From(null));
        var calls = new List<Guid>(); var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new OrderedWriteGate();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command =>
        {
            await hold.Task;
            var index = calls.Count;
            calls.Add(command.Intent.OperationId);
            if (index == faultAt)
            {
                if (outcome == "rejected") return new(SqlWriteExecutionState.Rejected);
                if (outcome == "unknown") return new(SqlWriteExecutionState.Unconfirmed);
                if (outcome == "foreign") return Confirm(Edit(original,"27.1"));
            }
            return Confirm((SqlPurchasePriceKeyCommand)command.Adapter);
        }));
        var screen = new EditableEstimateRow(new EstimateRow(RowKind.Position,1,1,10,false,"1","Труба","шт",
            quantity ? 12m : 2m,12m,quantity ? 144m : 24m,null,false,"") { WorkPrice = 3m });
        var prices = new SqlPurchasePriceKeyCommand[count];
        var pending = new Task<ContractCellSaveQueue.Receipt>[count];
        var paint = new Action<PendingCellOutcome>[count];
        var before = original;
        for (var i = 0; i < count; i++)
        {
            if (outcome == "one-bit" && i == faultAt) before = new(before.Identity,before.Field,
                SqlWriteValue.From(Math.BitIncrement((double)before.Value.Value!)),before.FormulaEvidence);
            if (outcome == "different-field" && i == faultAt) before = new(before.Identity,SqlPositionNumericField.SalePrice,before.Value,before.FormulaEvidence);
            decimal value = 27.1m+i;
            var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            prices[i] = Edit(before,text);
            paint[i] = screen.BeginNumericPreview(SqlPositionNumericPolicy.Column(field),text,value);
            pending[i] = i == 0 ? queue.EnqueueScoped(Prepare(prices[i]),gate.Reserve()) :
                queue.EnqueueAfterOwnEstimateNumber(Prepare(prices[i]),gate.Reserve(),prices[i-1],pending[i-1]);
            before = Assert.IsType<SqlScopedNumericCell>(prices[i].ProjectLiteralEstimateNumber());
        }
        try { Assert.All(pending,p => Assert.False(p.IsCompleted)); } finally { hold.SetResult(); }
        var receipts = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(15));
        var executed = outcome == "applied" ? count : faultAt + (outcome is "one-bit" or "different-field" ? 0 : 1);
        Assert.Equal(prices.Take(executed).Select(p => p.Intent.OperationId),calls);
        int applied = outcome == "applied" ? count : faultAt;
        Assert.All(receipts.Take(applied),r => Assert.True(r.Saved));
        Assert.All(receipts.Skip(applied),r => Assert.False(r.Saved));
        Assert.All(receipts.Skip(executed),r => Assert.False(r.UnknownCommit)); // never reached SQL
        if (outcome is "unknown" or "foreign") Assert.True(receipts[faultAt].UnknownCommit);
        Assert.Null(Edit(before,"=32+3").ProjectLiteralEstimateNumber());
        var legacy = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,original,Guid.NewGuid(),session,"35",requireInEstimate:true);
        Assert.Null(legacy.ProjectLiteralEstimateNumber()); // no terminal post-journal source
        Assert.All(prices,c => Assert.True(c.RequiresOwnedFormulaCreationJournalProof));
        foreach (var callback in paint.Take(applied))
        {
            callback(PendingCellOutcome.Confirmed);
            var latest = 27.1m+count-1;
            Assert.Equal((quantity ? 12 : 2)*latest,screen.DisplayAmount); // late ACKs never erase the last input
            Assert.Equal(quantity ? 3*latest : 6m,screen.DisplayWorkAmount);
            Assert.Equal(quantity ? 12m : 2m,screen.Source.Qty);
            Assert.Equal(12m,screen.Source.Price);
        }
        if (applied < 2) return;
        var journal = receipts.Take(applied).Select(r=>r.ScopedResult!.Receipt!).ToArray();
        Assert.True(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,[journal[^1]]));
        var cursor = journal[^1].Changes[1].After;
        var redo = new SqlPurchasePriceKeyCommand[applied];
        for (var i = applied-1; i >= 0; --i)
        {
            var undo = prices[i].CreateInverse(session,receipts[i].ScopedResult!,Guid.NewGuid());
            Assert.Equal(cursor,undo.Intent.Changes[1].Expected);
            cursor = undo.Intent.Changes[1].Desired;
            redo[i] = undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        }
        Assert.Equal(original.Value,cursor);
        foreach (var step in redo) { Assert.Equal(cursor,step.Intent.Changes[1].Expected); cursor=step.Intent.Changes[1].Desired; }
        Assert.Equal(journal[^1].Changes[1].After,cursor);
    }

    [Theory]
    [InlineData(false,"applied")]
    [InlineData(true,"applied")]
    [InlineData(false,"rejected")]
    [InlineData(true,"unknown")]
    [InlineData(false,"foreign")]
    [InlineData(true,"wrong-native")]
    [InlineData(false,"peer-second")]
    public async Task SameOrdinaryRootQuantityAndSaleUseOneConfirmedPredecessorAndTwoOwnInverses(bool priceFirst,string fault)
    {
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlScopedNumericCell Origin(SqlPositionNumericField field,double value,long id=10,string? formula=null) =>
            new(OrdinaryRoot(epoch,id),field,SqlWriteValue.From(value),SqlWriteValue.From(formula));
        var quantity=Origin(SqlPositionNumericField.Quantity,2d);
        var price=Origin(SqlPositionNumericField.SalePrice,12d);
        var firstOriginal=priceFirst?price:quantity; var other=priceFirst?quantity:price;
        var firstText=priceFirst?"15":"4"; var secondText=priceFirst?"4":"15";
        SqlPurchasePriceKeyCommand Edit(SqlScopedNumericCell cell,string text) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,text,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));
        static SqlWritePreparedCommand Prepare(SqlPurchasePriceKeyCommand c) => SqlWriteExecutor.Prepare(c.Intent,c);
        var first=Edit(firstOriginal,firstText); var second=Edit(other,secondText);
        var wrong=Origin(other.Field,Math.BitIncrement((double)other.Value.Value!));
        Assert.True(second.FollowsLiteralEstimateField(first,other));
        Assert.False(second.FollowsLiteralEstimateField(first,wrong));
        Assert.False(first.CanFollowLiteralEstimateField(Origin(other.Field,(double)other.Value.Value!,11)));
        Assert.False(first.CanFollowLiteralEstimateField(Origin(other.Field,(double)other.Value.Value!,formula:"\"2*6\"")));
        Assert.False(second.FollowsLiteralEstimateField(Edit(firstOriginal,"=2*4"),other));
        Assert.False(Edit(other,"=3*5").FollowsLiteralEstimateField(first,other));
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<Guid>(); var gate=new OrderedWriteGate();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command =>
        {
            await hold.Task;
            calls.Add(command.Intent.OperationId);
            if (ReferenceEquals(command.Adapter,first))
            {
                if(fault=="rejected") return new(SqlWriteExecutionState.Rejected);
                if(fault=="unknown") return new(SqlWriteExecutionState.Unconfirmed);
                if(fault=="foreign") return Confirm(Edit(firstOriginal,"9"));
            }
            if(fault=="peer-second" && ReferenceEquals(command.Adapter,second))
                return new(SqlWriteExecutionState.Rejected);
            return Confirm((SqlPurchasePriceKeyCommand)command.Adapter);
        }));
        var screen=new EditableEstimateRow(new EstimateRow(RowKind.Position,1,1,10,false,"1","Труба","шт",
            2m,12m,24m,null,false,"") { WorkPrice=3m });
        var a=queue.EnqueueScoped(Prepare(first),gate.Reserve());
        var paintA=screen.BeginNumericPreview(SqlPositionNumericPolicy.Column(first.Field),firstText,priceFirst?15m:4m);
        var b=queue.EnqueueAfterOwnEstimateNumber(Prepare(second),gate.Reserve(),first,a,fault=="wrong-native"?wrong:other);
        var paintB=screen.BeginNumericPreview(SqlPositionNumericPolicy.Column(second.Field),secondText,priceFirst?4m:15m);
        try
        {
            Assert.False(a.IsCompleted || b.IsCompleted);
            Assert.Equal(60m,screen.DisplayAmount); Assert.Equal(12m,screen.DisplayWorkAmount);
            Assert.Equal(2m,screen.Source.Qty); Assert.Equal(12m,screen.Source.Price);
        }
        finally { hold.SetResult(); }
        var receipts=await Task.WhenAll(a,b).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(fault is "applied" or "peer-second" ? new[]{first.Intent.OperationId,second.Intent.OperationId} :
            new[]{first.Intent.OperationId},calls);
        if(fault!="applied")
        {
            Assert.False(receipts[1].Saved || receipts[1].UnknownCommit);
            if(fault is "unknown" or "foreign") Assert.True(receipts[0].UnknownCommit);
            if(receipts[0].Saved) paintA(PendingCellOutcome.Confirmed);
            paintB(PendingCellOutcome.Rejected);
            return;
        }
        Assert.All(receipts,r=>Assert.True(r.Saved));
        paintA(PendingCellOutcome.Confirmed);
        Assert.Equal(60m,screen.DisplayAmount); // predecessor ACK cannot roll back the other editor
        paintB(PendingCellOutcome.Confirmed);
        Assert.Equal(60m,screen.DisplayAmount);
        Assert.Equal(12m,screen.DisplayWorkAmount);
        var journal=receipts.Select(r=>r.ScopedResult!.Receipt!).ToArray();
        Assert.True(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,journal));
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,12,1,7),journal.Select((r,i)=>
            SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,11+i)));
        Assert.True(page.ProvesCellWrites(floor,journal,exactFifo:true));
        Assert.False(page.ProvesCellWrites(floor,journal.Reverse().ToArray(),exactFifo:true));
        var undoB=second.CreateInverse(session,receipts[1].ScopedResult!,Guid.NewGuid());
        var undoA=first.CreateInverse(session,receipts[0].ScopedResult!,Guid.NewGuid());
        Assert.Equal(other.Value,undoB.Intent.Changes[1].Desired);
        Assert.Equal(firstOriginal.Value,undoA.Intent.Changes[1].Desired);
        Assert.DoesNotContain(undoB.Intent.Changes,c=>c.Target.Field==SqlPositionNumericPolicy.Column(first.Field));
        Assert.DoesNotContain(undoA.Intent.Changes,c=>c.Target.Field==SqlPositionNumericPolicy.Column(second.Field));
        Assert.False(second.FollowsConfirmedEstimateNumber(first,receipts[0])); // no accidental widening of same-key repeat
    }

    [Theory]
    [InlineData(SqlPositionNumericField.Quantity, false)]
    [InlineData(SqlPositionNumericField.SalePrice, false)]
    [InlineData(SqlPositionNumericField.Quantity, true)]
    public async Task IndependentEstimatePrefixAndRepeatedLastCellUseFourOwnedTickets(SqlPositionNumericField field, bool unknownPrefix)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        SqlScopedNumericCell Origin(int id, SqlPositionNumericField f) =>
            new(OrdinaryRoot(epoch,id),f,SqlWriteValue.From(12d),SqlWriteValue.From(null));
        SqlPurchasePriceKeyCommand Edit(SqlScopedNumericCell cell, string text, Guid? who=null) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),who ?? session,text,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var a = Edit(Origin(10,SqlPositionNumericField.Quantity),"4");
        var c = Edit(Origin(11,SqlPositionNumericField.SalePrice),"22.1");
        var b = Edit(Origin(12,field),"8.25");
        var b2 = Edit(Assert.IsType<SqlScopedNumericCell>(b.ProjectLiteralEstimateNumber()),"9.375");
        Assert.All(new[] {a,c}, prior => Assert.True(prior.AllowsIndependentRepeatOf(b)));
        Assert.False(Edit(Origin(12,SqlPositionNumericField.Quantity),"4").AllowsIndependentRepeatOf(b));
        Assert.False(Edit(Origin(99,field),"2*3").AllowsIndependentRepeatOf(b));
        Assert.False(Edit(Origin(99,field),"3",Guid.NewGuid()).AllowsIndependentRepeatOf(b));
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new[] {a,c,b,b2};
        var calls = new List<Guid>(); var gate = new OrderedWriteGate();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command =>
        {
            await hold.Task;
            calls.Add(command.Intent.OperationId);
            return unknownPrefix && ReferenceEquals(command.Adapter,c) ? new(SqlWriteExecutionState.Unconfirmed)
                : new(SqlWriteExecutionState.ConfirmedApplied, new(command.Intent,command.Intent.Changes.Select(d =>
                    new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));
        }));
        var tickets = new List<Task<ContractCellSaveQueue.Receipt>>();
        foreach (var command in commands)
        {
            var prepared = SqlWriteExecutor.Prepare(command.Intent,command);
            tickets.Add(ReferenceEquals(command,b2) ? queue.EnqueueAfterOwnEstimateNumber(prepared,gate.Reserve(),b,tickets[^1])
                : queue.EnqueueScoped(prepared,gate.Reserve()));
        }
        try { Assert.All(tickets,ticket => Assert.False(ticket.IsCompleted)); } finally { hold.SetResult(); }
        var receipts = await Task.WhenAll(tickets).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(commands.Take(unknownPrefix ? 2 : 4).Select(cmd=>cmd.Intent.OperationId),calls);
        if (unknownPrefix)
        {
            Assert.True(receipts[0].Saved && receipts[1].UnknownCommit);
            Assert.All(receipts[2..],r=>Assert.False(r.Saved || r.UnknownCommit));
            return;
        }
        Assert.All(receipts,r=>Assert.True(r.Saved));
        var journal = receipts.Select(r=>r.ScopedResult!.Receipt!).ToArray();
        Assert.True(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,[journal[0],journal[1],journal[3]]));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,[journal[0],journal[3]]));
        for (var i = 0; i < commands.Length; ++i)
            Assert.Equal(journal[i].Changes[1].Before,commands[i].CreateInverse(session,receipts[i].ScopedResult!,
                Guid.NewGuid()).Intent.Changes[1].Desired);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WarmCostSaleThenEstimateSaleRequiresOwnDisjointNativeRoot(bool unknown)
    {
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlScopedNumericCell Cell(long id,SqlPositionNumericField field=SqlPositionNumericField.SalePrice,double value=12,string? formula=null) =>
            new(OrdinaryRoot(epoch,id),field,SqlWriteValue.From(value),SqlWriteValue.From(formula));
        var cost=SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,Cell(10),Guid.NewGuid(),session,"15");
        SqlPurchasePriceKeyCommand Kp(long id,string input="25", Guid? owner=null) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,Cell(id),Guid.NewGuid(),owner??session,input,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var kp=Kp(11);
        var basis=new Dictionary<(long,string),SqlScopedNumericCell>{[(11,"price")]=Cell(11),[(11,"qty")]=Cell(11,SqlPositionNumericField.Quantity)};
        Assert.True(cost.AllowsWarmEstimateSale(kp,11,basis));
        Assert.False(cost.AllowsWarmEstimateSale(Kp(10),10,basis));
        Assert.False(cost.AllowsWarmEstimateSale(Kp(11,"2*9"),11,basis));
        Assert.False(cost.AllowsWarmEstimateSale(Kp(11,owner:Guid.NewGuid()),11,basis));
        basis[(11,"price")]=Cell(11,value:12.000000001); // same displayed price, different SQL FLOAT
        Assert.False(cost.AllowsWarmEstimateSale(kp,11,basis));
        basis[(11,"price")]=Cell(11); basis[(11,"qty")]=Cell(11,SqlPositionNumericField.Quantity,12,"=12");
        Assert.False(cost.AllowsWarmEstimateSale(kp,11,basis));

        var first=SqlWriteExecutor.Prepare(cost.Intent,cost); var second=SqlWriteExecutor.Prepare(kp.Intent,kp);
        Assert.False(first.DomainScope.ConflictsWith(second.DomainScope));
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<Guid>(); var gate=new OrderedWriteGate();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command =>
        {
            await hold.Task;
            calls.Add(command.Intent.OperationId);
            return unknown ? new(SqlWriteExecutionState.Unconfirmed) :
                new(SqlWriteExecutionState.ConfirmedApplied,new(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        }));
        var a=queue.EnqueueScoped(first,gate.Reserve()); var b=queue.EnqueueScoped(second,gate.Reserve());
        try { Assert.False(a.IsCompleted || b.IsCompleted); } finally { hold.SetResult(); }
        var ack=await Task.WhenAll(a,b).WaitAsync(TimeSpan.FromSeconds(15));
        if (unknown)
        {
            Assert.Equal(new[]{cost.Intent.OperationId},calls);
            Assert.True(ack[0].UnknownCommit); Assert.False(ack[1].Saved || ack[1].UnknownCommit);
            return;
        }
        Assert.Equal(new[]{cost.Intent.OperationId,kp.Intent.OperationId},calls);
        Assert.All(ack,r=>Assert.True(r.Saved));
        foreach (var (cmd,r) in new[]{cost,kp}.Zip(ack))
        {
            var result=r.ScopedResult!;
            Assert.True(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result));
            var inverse=cmd.CreateInverse(session,result,Guid.NewGuid());
            Assert.All(result.Receipt!.Changes,c=>Assert.Contains(inverse.Intent.Changes,d=>
                d.Target==c.Target && d.Expected.Equals(c.After) && d.Desired.Equals(c.Before)));
        }
    }

    [Theory]
    [InlineData("applied",false)]
    [InlineData("rejected",false)]
    [InlineData("unknown",false)]
    [InlineData("foreign",false)]
    [InlineData("wrong-native",false)]
    [InlineData("applied",true)]
    [InlineData("rejected",true)]
    [InlineData("unknown",true)]
    [InlineData("foreign",true)]
    [InlineData("wrong-native",true)]
    public async Task WarmSaleThenOpposingQuantityOfSameRootUsesExactForeignTabOriginalAndOwnAck(string fault,bool estimateFirst)
    {
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlScopedNumericCell Cell(SqlPositionNumericField field,double value,long id=10,string? formula=null) =>
            new(OrdinaryRoot(epoch,id),field,SqlWriteValue.From(value),SqlWriteValue.From(formula));
        var sold=Cell(SqlPositionNumericField.SalePrice,10d);
        var quantity=Cell(SqlPositionNumericField.Quantity,2d);
        var wrong=Cell(SqlPositionNumericField.Quantity,Math.BitIncrement(2d));
        SqlPurchasePriceKeyCommand Sale(SqlScopedNumericCell cell,string value) =>
            estimateFirst ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,value,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true) :
                SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),session,value);
        SqlPurchasePriceKeyCommand Qty(SqlScopedNumericCell cell,string value) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,value,
                requireInEstimate:true,formulaCreationFromEstimateEditor:!estimateFirst,protectCostTabQuantity:estimateFirst);
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));
        var first=Sale(sold,"12"); var second=Qty(quantity,"3");
        if(estimateFirst) Assert.NotNull(first.ProjectLiteralEstimateNumber());
        else Assert.Null(first.ProjectLiteralEstimateNumber()); // a cost sale has its own terminal journal contract
        Assert.True(second.RequiresOwnedFormulaCreationJournalProof);
        Assert.True(second.FollowsLiteralEstimateField(first,quantity));
        Assert.False(second.FollowsLiteralEstimateField(first,wrong));
        Assert.False(second.FollowsLiteralEstimateField(first,Cell(SqlPositionNumericField.Quantity,2d,11)));
        Assert.False(second.FollowsLiteralEstimateField(first,Cell(SqlPositionNumericField.Quantity,2d,formula:"\"1+1\"")));
        Assert.False(second.FollowsLiteralEstimateField(Sale(Cell(SqlPositionNumericField.SalePrice,10d,11),"12"),quantity));
        Assert.False(second.FollowsLiteralEstimateField(Sale(Cell(SqlPositionNumericField.SalePrice,10d,formula:"\"2*5\""),"12"),quantity));
        var a=SqlWriteExecutor.Prepare(first.Intent,first); var b=SqlWriteExecutor.Prepare(second.Intent,second);
        Assert.True(a.DomainScope.ConflictsWith(b.DomainScope)); // same physical JSON lock
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<Guid>(); var gate=new OrderedWriteGate();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command =>
        {
            await hold.Task;
            calls.Add(command.Intent.OperationId);
            if(ReferenceEquals(command.Adapter,first))
            {
                if(fault=="rejected") return new(SqlWriteExecutionState.Rejected);
                if(fault=="unknown") return new(SqlWriteExecutionState.Unconfirmed);
                if(fault=="foreign") return Confirm(Sale(sold,"13"));
            }
            return Confirm((SqlPurchasePriceKeyCommand)command.Adapter);
        }));
        var x=queue.EnqueueScoped(a,gate.Reserve());
        var y=queue.EnqueueAfterOwnEstimateNumber(b,gate.Reserve(),first,x,fault=="wrong-native"?wrong:quantity);
        var screen=new EditableEstimateRow(new EstimateRow(RowKind.Position,1,1,10,false,"1","Труба","шт",
            2m,10m,20m,null,false,"") { WorkPrice=3m });
        var adopt=screen.BeginNumericPreview("price","12",12m);
        var paint=screen.BeginNumericPreview("qty","3",3m);
        try { Assert.False(x.IsCompleted || y.IsCompleted); Assert.Equal(36m,screen.DisplayAmount); }
        finally { hold.SetResult(); }
        var result=await Task.WhenAll(x,y).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(fault=="applied" ? new[]{first.Intent.OperationId,second.Intent.OperationId} : new[]{first.Intent.OperationId},calls);
        if(fault!="applied")
        {
            Assert.False(result[1].Saved || result[1].UnknownCommit);
            if(fault is "unknown" or "foreign") Assert.True(result[0].UnknownCommit);
            return;
        }
        Assert.All(result,r=>Assert.True(r.Saved));
        adopt(PendingCellOutcome.Confirmed); Assert.Equal(36m,screen.DisplayAmount);
        paint(PendingCellOutcome.Confirmed); Assert.Equal(36m,screen.DisplayAmount);
        var journal=result.Select(r=>r.ScopedResult!.Receipt!).ToArray();
        Assert.True(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,journal));
        var originals=new Dictionary<(long,string),SqlScopedNumericCell> { [(10,"price")]=first.AdvanceOwnedLogical(session,result[0].ScopedResult!),
            [(10,"qty")]=second.AdvanceOwnedLogical(session,result[1].ScopedResult!) };
        Assert.True(first.MatchesOwnedReadback(journal[0],originals)); Assert.True(second.MatchesOwnedReadback(journal[1],originals));
        Assert.Equal(quantity.Value,second.CreateInverse(session,result[1].ScopedResult!,Guid.NewGuid()).Intent.Changes[1].Desired);
        Assert.Equal(sold.Value,first.CreateInverse(session,result[0].ScopedResult!,Guid.NewGuid()).Intent.Changes[1].Desired);
    }

    [Theory]
    [InlineData("applied",false)]
    [InlineData("rejected",false)]
    [InlineData("unknown",false)]
    [InlineData("foreign",false)]
    [InlineData("wrong-native",false)]
    [InlineData("peer-second",false)]
    [InlineData("applied",true)]
    [InlineData("rejected",true)]
    [InlineData("unknown",true)]
    [InlineData("foreign",true)]
    [InlineData("wrong-native",true)]
    [InlineData("peer-second",true)]
    public async Task WarmQuantityThenOpposingCostOrEstimateSaleOfSameRootConsumesOnlyActualAck(string fault,bool costFirst)
    {
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlScopedNumericCell Cell(SqlPositionNumericField field,double value,long id=10) =>
            new(OrdinaryRoot(epoch,id),field,SqlWriteValue.From(value),SqlWriteValue.From(null));
        var quantity=Cell(SqlPositionNumericField.Quantity,2d);
        var price=Cell(SqlPositionNumericField.SalePrice,10d);
        var wrong=Cell(SqlPositionNumericField.SalePrice,Math.BitIncrement(10d));
        SqlPurchasePriceKeyCommand Qty(SqlScopedNumericCell cell,string value) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,value,
                requireInEstimate:true,formulaCreationFromEstimateEditor:!costFirst,protectCostTabQuantity:costFirst);
        SqlPurchasePriceKeyCommand Sale(SqlScopedNumericCell cell,string value) =>
            costFirst ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,value,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true)
                : SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),session,value);
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));
        var first=Qty(quantity,"3"); var second=Sale(price,"12");
        Assert.True(first.RequiresOwnedFormulaCreationJournalProof);
        if(costFirst)
        {
            Assert.Null(SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,quantity,Guid.NewGuid(),session,"3",
                requireInEstimate:true).ProjectLiteralEstimateNumber());
            Assert.False(Qty(quantity,"=1+2").RequiresOwnedFormulaCreationJournalProof);
        }
        Assert.True(second.FollowsLiteralEstimateField(first,price));
        Assert.False(second.FollowsLiteralEstimateField(first,wrong));
        Assert.False(Sale(Cell(SqlPositionNumericField.SalePrice,10d,11),"12").FollowsLiteralEstimateField(first,price));
        Assert.False(second.FollowsLiteralEstimateField(Qty(quantity,"=1+2"),price));
        var a=SqlWriteExecutor.Prepare(first.Intent,first); var b=SqlWriteExecutor.Prepare(second.Intent,second);
        Assert.True(a.DomainScope.ConflictsWith(b.DomainScope));
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<Guid>(); var gate=new OrderedWriteGate();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command =>
        {
            await hold.Task;
            calls.Add(command.Intent.OperationId);
            if(ReferenceEquals(command.Adapter,first))
            {
                if(fault=="rejected") return new(SqlWriteExecutionState.Rejected);
                if(fault=="unknown") return new(SqlWriteExecutionState.Unconfirmed);
                if(fault=="foreign") return Confirm(Qty(quantity,"4"));
            }
            if(fault=="peer-second" && ReferenceEquals(command.Adapter,second)) return new(SqlWriteExecutionState.Rejected);
            return Confirm((SqlPurchasePriceKeyCommand)command.Adapter);
        }));
        var x=queue.EnqueueScoped(a,gate.Reserve());
        var y=queue.EnqueueAfterOwnEstimateNumber(b,gate.Reserve(),first,x,fault=="wrong-native"?wrong:price);
        try { Assert.False(x.IsCompleted || y.IsCompleted); }
        finally { hold.SetResult(); }
        var result=await Task.WhenAll(x,y).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(fault is "applied" or "peer-second" ? new[]{first.Intent.OperationId,second.Intent.OperationId} :
            new[]{first.Intent.OperationId},calls);
        if(fault!="applied")
        {
            Assert.False(result[1].Saved || result[1].UnknownCommit);
            if(fault is "unknown" or "foreign") Assert.True(result[0].UnknownCommit);
            return;
        }
        Assert.All(result,r=>Assert.True(r.Saved));
        var journal=result.Select(r=>r.ScopedResult!.Receipt!).ToArray();
        Assert.True(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,journal));
        var originals=new Dictionary<(long,string),SqlScopedNumericCell> { [(10,"qty")]=first.AdvanceOwnedLogical(session,result[0].ScopedResult!),
            [(10,"price")]=second.AdvanceOwnedLogical(session,result[1].ScopedResult!) };
        Assert.True(first.MatchesOwnedReadback(journal[0],originals)); Assert.True(second.MatchesOwnedReadback(journal[1],originals));
        Assert.Equal(price.Value,second.CreateInverse(session,result[1].ScopedResult!,Guid.NewGuid()).Intent.Changes[1].Desired);
        Assert.Equal(quantity.Value,first.CreateInverse(session,result[0].ScopedResult!,Guid.NewGuid()).Intent.Changes[1].Desired);
        Assert.False(second.FollowsConfirmedEstimateNumber(first,result[0])); // no accidental admission as same-field repeat
    }

    [Theory]
    [InlineData(false,0)]
    [InlineData(true,0)]
    [InlineData(false,1)]
    [InlineData(true,2)]
    [InlineData(true,1)]
    [InlineData(false,2)]
    [InlineData(false,3)]
    [InlineData(true,3)]
    public async Task OpposingRootPairThenIndependentCostSaleKeepsOneOrderedFifoAndOwnTerminalReceipts(bool saleFirst,int fault)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        SqlScopedNumericCell Cell(SqlPositionNumericField field,double value,long id) =>
            new(OrdinaryRoot(epoch,id),field,SqlWriteValue.From(value),SqlWriteValue.From(null));
        var quantity=Cell(SqlPositionNumericField.Quantity,2d,10);
        var price=Cell(SqlPositionNumericField.SalePrice,10d,10);
        var peer=Cell(SqlPositionNumericField.SalePrice,10d,11);
        SqlPurchasePriceKeyCommand Estimate(SqlScopedNumericCell cell,string value) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,value,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        SqlPurchasePriceKeyCommand Sale(SqlScopedNumericCell cell,string value) =>
            SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),session,value);
        var first=saleFirst?Estimate(price,"12"):Estimate(quantity,"3");
        var second=saleFirst?SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,quantity,Guid.NewGuid(),session,"3",
            requireInEstimate:true,protectCostTabQuantity:true):Sale(price,"12");
        var other=saleFirst?quantity:price;
        var third=Sale(peer,"15");
        Assert.True(second.FollowsLiteralEstimateField(first,other));
        var a=SqlWriteExecutor.Prepare(first.Intent,first);var b=SqlWriteExecutor.Prepare(second.Intent,second);
        var c=SqlWriteExecutor.Prepare(third.Intent,third);
        Assert.True(a.DomainScope.ConflictsWith(b.DomainScope));
        Assert.False(a.DomainScope.ConflictsWith(c.DomainScope));
        Assert.False(b.DomainScope.ConflictsWith(c.DomainScope));
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<Guid>();var gate=new OrderedWriteGate();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command =>
        {
            await hold.Task;
            calls.Add(command.Intent.OperationId);
            if(fault==1 && ReferenceEquals(command.Adapter,first)) return new(SqlWriteExecutionState.Unconfirmed);
            if(fault==2 && ReferenceEquals(command.Adapter,second)) return new(SqlWriteExecutionState.Rejected);
            if(fault==3 && ReferenceEquals(command.Adapter,first))
            {
                var delta=command.Intent.Changes.Single(d=>d.Target.Field==(saleFirst?"price":"qty"));
                return new(SqlWriteExecutionState.Rejected,conflict:new SqlWriteConflict(delta.Target,delta.Expected,SqlWriteValue.From(99d),delta.Desired,true));
            }
            return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
                command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));
        }));
        var x=queue.EnqueueScoped(a,gate.Reserve());
        var y=queue.EnqueueAfterOwnEstimateNumber(b,gate.Reserve(),first,x,other);
        var z=queue.EnqueueScoped(c,gate.Reserve());
        try {Assert.False(x.IsCompleted || y.IsCompleted || z.IsCompleted);}
        finally {hold.SetResult();}
        var result=await Task.WhenAll(x,y,z).WaitAsync(TimeSpan.FromSeconds(15));
        var submitted=new[]{first.Intent.OperationId,second.Intent.OperationId,third.Intent.OperationId};
        int dispatched=fault switch{0=>3,2=>2,_=>1};
        Assert.Equal(submitted.Take(dispatched),calls);
        if(fault!=0)
        {
            Assert.True(queue.Blocked);
            if(fault==3)Assert.True(result[0].IsolatedConflict);
            Assert.All(result.Skip(dispatched),r=>{Assert.False(r.Saved);Assert.False(r.UnknownCommit);Assert.Null(r.ScopedResult);});
            Assert.Same(second.Intent,result[1].ScopedIntent);Assert.Same(third.Intent,result[2].ScopedIntent);
            if(fault==2)
            {
                Assert.True(result[0].Saved);
                Assert.Throws<InvalidOperationException>(()=>first.CreateInverse(Guid.NewGuid(),result[0].ScopedResult!,Guid.NewGuid()));
                Assert.NotNull(first.CreateInverse(session,result[0].ScopedResult!,Guid.NewGuid()));
            }
            return;
        }
        Assert.All(result,r=>Assert.True(r.Saved));
        var journal=result.Select(r=>r.ScopedResult!.Receipt!).ToArray();
        Assert.True(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,journal));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,journal,journal.Take(2)));
        var originals=new Dictionary<(long,string),SqlScopedNumericCell>
        {
            [(10,saleFirst?"price":"qty")]=first.AdvanceOwnedLogical(session,result[0].ScopedResult!),
            [(10,saleFirst?"qty":"price")]=second.AdvanceOwnedLogical(session,result[1].ScopedResult!),
            [(11,"price")]=third.AdvanceOwnedLogical(session,result[2].ScopedResult!)
        };
        Assert.True(first.MatchesOwnedReadback(journal[0],originals));
        Assert.True(second.MatchesOwnedReadback(journal[1],originals));
        Assert.True(third.MatchesOwnedReadback(journal[2],originals));
        Assert.Equal(peer.Value,third.CreateInverse(session,result[2].ScopedResult!,Guid.NewGuid()).Intent.Changes[1].Desired);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice)]
    [InlineData(SqlPositionNumericField.WorkPrice)]
    public void LiteralMaterialsPurchaseCanPrecedeIndependentEstimateSaleOnlyAcrossDifferentRoots(SqlPositionNumericField target)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        SqlPurchasePriceKeyCommand Price(long id, bool materials, string input = "27", string? realm = null,
            Guid? owner = null, Guid? generation = null, SqlPositionNumericField? field = null)
        {
            var f = field ?? (materials ? SqlPositionNumericField.PurchasePrice : target);
            var cell = new SqlScopedNumericCell(OrdinaryRoot(generation ?? epoch, id), f, SqlWriteValue.From(12d), SqlWriteValue.From(null));
            return materials ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(realm ?? nonce, cell, Guid.NewGuid(), owner ?? session, input)
                : SqlPurchasePriceKeyCommand.CreateOwnedLogical(realm ?? nonce, cell, Guid.NewGuid(), owner ?? session, input,
                    requireInEstimate:true, formulaCreationFromEstimateEditor:true);
        }
        var buy = Price(10,true); var sell = Price(11,false);
        Assert.True(SqlPurchasePriceKeyCommand.IsEstimatePriceAfterMaterialPurchase(SqlPositionNumericPolicy.Column(target)));
        Assert.False(buy.AllowsEstimatePriceAfterMaterialPurchase(Price(11,false,field:SqlPositionNumericField.Quantity)));
        Assert.True(buy.AllowsEstimatePriceAfterMaterialPurchase(sell));
        Assert.False(buy.AllowsEstimatePriceAfterMaterialPurchase(Price(10,false)));
        Assert.False(buy.AllowsEstimatePriceAfterMaterialPurchase(Price(11,false,"=3*9")));
        Assert.False(buy.AllowsEstimatePriceAfterMaterialPurchase(Price(11,false,field:SqlPositionNumericField.PurchasePrice)));
        Assert.False(buy.AllowsEstimatePriceAfterMaterialPurchase(Price(11,false,owner:Guid.NewGuid())));
        Assert.False(buy.AllowsEstimatePriceAfterMaterialPurchase(Price(11,false,generation:Guid.NewGuid())));
        Assert.False(buy.AllowsEstimatePriceAfterMaterialPurchase(Price(11,false,realm:Guid.NewGuid().ToString("N"))));
        Assert.False(Price(10,true,"=2*6").AllowsEstimatePriceAfterMaterialPurchase(sell));
        Assert.False(Price(10,true,field:SqlPositionNumericField.SalePrice).AllowsEstimatePriceAfterMaterialPurchase(sell));
        Assert.False(Price(10,false,field:SqlPositionNumericField.PurchasePrice).AllowsEstimatePriceAfterMaterialPurchase(sell));
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var images = new Dictionary<(long,string), SqlScopedNumericCell>();
        foreach (var (cmd,id) in new[] { (buy,10L), (sell,11L) })
            images[(id,SqlPositionNumericPolicy.Column(cmd.Field))] = new(OrdinaryRoot(epoch,id),cmd.Field,SqlWriteValue.From(27d),SqlWriteValue.From(null));
        Assert.True(buy.MatchesOwnedReadback(Confirm(buy).Receipt!, images));
        Assert.True(sell.MatchesOwnedReadback(Confirm(sell).Receipt!, images));
        var inverse = sell.CreateInverse(session,Confirm(sell),Guid.NewGuid());
        images[(11,SqlPositionNumericPolicy.Column(target))] = new(OrdinaryRoot(epoch,11),sell.Field,SqlWriteValue.From(12d),SqlWriteValue.From(null));
        Assert.True(inverse.MatchesOwnedReadback(Confirm(inverse).Receipt!, images));
        Assert.True(buy.MatchesOwnedReadback(Confirm(buy).Receipt!, images));
        Assert.False(sell.MatchesOwnedReadback(Confirm(sell).Receipt!, images));
        Assert.Throws<InvalidOperationException>(() => sell.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost)]
    [InlineData(SqlPositionNumericField.WorkSell)]
    public async Task OrdinaryWorkSameFieldCannotBorrowEstimateNumberPredecessorEvenAfterExactOwnAck(SqlPositionNumericField field)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var source=OrdinaryRoot(epoch,10);
        SqlPurchasePriceKeyCommand Work(SqlNoteWriteBaseline row,double? before,string input)=>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,new SqlScopedNumericCell(row,field,
                SqlWriteValue.From(before),SqlWriteValue.From(null)),Guid.NewGuid(),session,input,requireInEstimate:true);
        var first=Work(source,null,"27");
        var other=Work(OrdinaryRoot(epoch,11),12d,"29");
        // Even a successor prepared against the actual intended raw postimage
        // is not a supported estimate-number continuation: WORK owns one
        // scalar, not the estimate formula-key plus scalar receipt shape.
        var repeat=Work(source,27d,"31");
        Assert.All(new[]{first,other,repeat},c=>Assert.True(c.RequiresOwnedSummaryWorkJournalProof));
        var firstValue=Assert.Single(first.Intent.Changes);var again=Assert.Single(repeat.Intent.Changes);
        Assert.Equal(firstValue.Target,again.Target);Assert.Equal(firstValue.Desired,again.Expected);
        Assert.False(first.CanComposeLiteralPriceWith(repeat));
        Assert.Null(first.ProjectLiteralEstimateNumber());Assert.Null(repeat.ProjectLiteralEstimateNumber());
        var a=SqlWriteExecutor.Prepare(first.Intent,first);var b=SqlWriteExecutor.Prepare(other.Intent,other);
        var wrongContinuation=SqlWriteExecutor.Prepare(repeat.Intent,repeat);
        Assert.False(a.DomainScope.ConflictsWith(b.DomainScope));
        Assert.True(a.DomainScope.ConflictsWith(wrongContinuation.DomainScope));
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<Guid>();var gate=new OrderedWriteGate();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,async command=>
        {
            await hold.Task;
            calls.Add(command.Intent.OperationId);
            return new(SqlWriteExecutionState.ConfirmedApplied,new(command.Intent,
                command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));
        }));
        var firstTicket=queue.EnqueueScoped(a,gate.Reserve());
        var independentTicket=queue.EnqueueScoped(b,gate.Reserve());
        var repeatedTicket=queue.EnqueueAfterOwnEstimateNumber(wrongContinuation,gate.Reserve(),first,firstTicket);
        try { Assert.False(firstTicket.IsCompleted || independentTicket.IsCompleted || repeatedTicket.IsCompleted); }
        finally { hold.SetResult(); }
        var receipts=await Task.WhenAll(firstTicket,independentTicket,repeatedTicket).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(new[]{first.Intent.OperationId,other.Intent.OperationId},calls);
        Assert.True(receipts[0].Saved && receipts[1].Saved);
        Assert.False(repeat.FollowsConfirmedEstimateNumber(first,receipts[0]));
        Assert.False(receipts[2].Saved || receipts[2].UnknownCommit);
        Assert.Null(receipts[2].ScopedResult);
        Assert.Same(repeat.Intent,receipts[2].ScopedIntent);
        Assert.False(receipts[2].RequiresScopedReconciliation(session,repeat.Intent));
        Assert.True(queue.Blocked);
        Assert.Equal(firstValue.Expected,Assert.Single(first.CreateInverse(session,receipts[0].ScopedResult!,Guid.NewGuid()).Intent.Changes).Desired);
        Assert.Throws<InvalidOperationException>(()=>repeat.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.False(SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(session,
            [receipts[0].ScopedResult!.Receipt!,receipts[1].ScopedResult!.Receipt!],
            [receipts[0].ScopedResult!.Receipt!,receipts[1].ScopedResult!.Receipt!]));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.PurchasePrice, SqlPositionNumericField.SalePrice)]
    [InlineData(SqlPositionNumericField.WorkCost, SqlPositionNumericField.WorkSell)]
    [InlineData(SqlPositionNumericField.WorkCost, SqlPositionNumericField.SalePrice)]
    [InlineData(SqlPositionNumericField.PurchasePrice, SqlPositionNumericField.WorkSell)]
    public void SameRootLiteralPricesHaveIndependentNativeReceiptsAndOwnInverse(SqlPositionNumericField left, SqlPositionNumericField right)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        var root = OrdinaryRoot(epoch, 10);
        SqlPurchasePriceKeyCommand Price(SqlPositionNumericField f, SqlNoteWriteBaseline? row = null, Guid? owner = null)
        {
            var cell = new SqlScopedNumericCell(row ?? root, f, SqlWriteValue.From(12d), SqlWriteValue.From(null));
            return f is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice
                ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce, cell, Guid.NewGuid(), owner ?? session, "27")
                : SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, cell, Guid.NewGuid(), owner ?? session, "27", requireInEstimate: true);
        }
        var a = Price(left); var b = Price(right);
        Assert.True(a.CanComposeLiteralPriceWith(b)); Assert.True(b.CanComposeLiteralPriceWith(a));
        Assert.False(a.CanComposeLiteralPriceWith(Price(left)));
        Assert.False(a.CanComposeLiteralPriceWith(Price(right, OrdinaryRoot(epoch, 11))));
        Assert.False(a.CanComposeLiteralPriceWith(Price(right, owner: Guid.NewGuid())));
        var sale = new SqlScopedNumericCell(root, SqlPositionNumericField.SalePrice, SqlWriteValue.From(12d), SqlWriteValue.From(null));
        var fact = new SqlProcurementFieldOriginal(root, 3, SqlProcurementField.FactCost, SqlWriteValue.From(0d), null);
        Assert.False(SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce, sale, Guid.NewGuid(), session, "27", fact).IsIndependentLiteralPrice);
        Assert.False(SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce, sale, Guid.NewGuid(), session, "=3*9").IsIndependentLiteralPrice);
        var plan = new SqlScopedNumericCell(root, SqlPositionNumericField.PurchasePrice, SqlWriteValue.From(12d), SqlWriteValue.From(null));
        Assert.False(SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce, sale, plan, Guid.NewGuid(), session, 15m).CanComposeLiteralPriceWith(Price(SqlPositionNumericField.PurchasePrice)));
        var images = new Dictionary<(long,string), SqlScopedNumericCell>();
        foreach (var cmd in new[] {a,b}) images[(10, SqlPositionNumericPolicy.Column(cmd.Field))] =
            new(root, cmd.Field, SqlWriteValue.From(27d), SqlWriteValue.From(null));
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.True(a.MatchesOwnedReadback(Confirm(a).Receipt!, images)); Assert.True(b.MatchesOwnedReadback(Confirm(b).Receipt!, images));
        var undoB = b.CreateInverse(session, Confirm(b), Guid.NewGuid());
        images[(10, SqlPositionNumericPolicy.Column(right))] = new(root, right, SqlWriteValue.From(12d), SqlWriteValue.From(null));
        Assert.True(undoB.MatchesOwnedReadback(Confirm(undoB).Receipt!, images));
        Assert.True(a.MatchesOwnedReadback(Confirm(a).Receipt!, images)); Assert.False(b.MatchesOwnedReadback(Confirm(b).Receipt!, images));
        Assert.Throws<InvalidOperationException>(() => a.CreateInverse(session, new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
    }

    [Theory]
    [InlineData(33, SqlPositionNumericField.SalePrice)]
    [InlineData(33, SqlPositionNumericField.PurchasePrice)]
    [InlineData(2500, SqlPositionNumericField.SalePrice)]
    [InlineData(2500, SqlPositionNumericField.PurchasePrice)]
    public void ExplicitMaterialsClearIsOneAtomicPriceAndFormulaReceipt(int count, SqlPositionNumericField field)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var rows = Enumerable.Range(1, count).Select(i => new SqlScopedNumericCell(OrdinaryRoot(epoch, i),
            field, SqlWriteValue.From(i % 3 == 0 ? null : i % 3 == 1 ? 0d : 12.5d),
            SqlWriteValue.From(i % 3 == 2 ? "\"25/2\"" : null))).ToArray();
        var column = SqlPositionNumericPolicy.Column(field);
        var sale = field == SqlPositionNumericField.SalePrice;
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(epoch.ToString("N"), rows,
            Guid.NewGuid(), session, rows.ToDictionary(r => r.PositionId, _ => sale ? "0" : ""), Guid.NewGuid(),
            requireInEstimate: true, clearMaterialsPrice: true);
        Assert.True(command.IsOwnedFinancialSelection && command.RequiresOwnedMaterialsJournalProof);
        Assert.True(command.IsExplicitMaterialsPriceClear);
        Assert.NotNull(command.Intent.AtomicGroupId);
        Assert.Equal(count * 2, command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes, change =>
        {
            Assert.True(change.Target.Field == "formula_" + column || change.Target.Field == column);
            Assert.Equal(change.Target.Field != column || !sale || change.Target.Id % 3 == 0
                ? null : (object)0d, change.Desired.Value);
        });
        Assert.DoesNotContain(command.Intent.Expectations, x => x.Target.Entity == SqlWriteEntity.Procurement);
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var result = Confirm(command);
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.True(undo.IsExplicitMaterialsPriceClear && undo.RequiresOwnedMaterialsJournalProof);
        Assert.Equal(command.Intent.AtomicGroupId, undo.Intent.AtomicGroupId);
        Assert.Equal(command.Intent.Changes.Select(c => (c.Target, c.Expected)), undo.Intent.Changes.Select(c => (c.Target, c.Desired)));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData(33, "0")]
    [InlineData(2501, "")]
    public void LargeMaterialsPlanClearDoesNotAcceptNonEmptyInputsOrTruncatedSelections(int count, string input)
    {
        var epoch = Guid.NewGuid();
        var rows = Enumerable.Range(1, count).Select(i => new SqlScopedNumericCell(OrdinaryRoot(epoch, i),
            SqlPositionNumericField.PurchasePrice, SqlWriteValue.From(12.5d), SqlWriteValue.From(null))).ToArray();
        Assert.Throws<ArgumentException>(() => SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(epoch.ToString("N"), rows,
            Guid.NewGuid(), Guid.NewGuid(), rows.ToDictionary(r => r.PositionId, _ => input), Guid.NewGuid(),
            requireInEstimate: true, clearMaterialsPrice: true));
    }

    [Fact]
    public void CompleteMaterialSaleGroupBorrowsOnlyItsExactAcceptedImageAndKeepsOneNativeUndo()
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid();
        var cells = new long[]{1,2}.Select(id => new SqlScopedNumericCell(OrdinaryRoot(epoch,id),
            SqlPositionNumericField.SalePrice,SqlWriteValue.From(10d),SqlWriteValue.From(null))).ToArray();
        var cmd = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(epoch.ToString("N"),cells,Guid.NewGuid(),session,
            cells.ToDictionary(c=>c.PositionId,_=>"12.5"),Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedMaterials(cells,[("Фланец","шт")]),requireInEstimate:true);
        Assert.True(cmd.RequiresOwnedMaterialsJournalProof && cmd.MatchesOwnedGroupComposition([2,1]));
        Assert.False(cmd.MatchesOwnedGroupComposition([1,3]));
        var writer=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        EstimateRow Row(int id) => new(RowKind.Position,1,id,id,false,id.ToString(),"Фланец","шт",id,10m,id*10m,null,false,"") {SystemId=14};
        var a=Row(1); var b=Row(2);
        var h=new EstimateRow(RowKind.System,0,0,0,false,"","Система","",0,0,0,null,false,"") {SystemId=14};
        var baseline=new EstimateDocument(12,"","","","","",20,true,false,"",1,2,[h,a,b],[a,b],
            new ContractTotals(12,"kp","",20,0,0,0,0,0,0,0,0,2)) {RoundRows=true};
        var doc=EstimateDeletePreview.Calculate(baseline,baseline.Rows,true);
        var data=new CostMaterialsData([],new[]{a,b}.Select(r=>new CostMaterialsPosition(r.Id,14,null,r.Name,r.Unit,
            r.Qty,r.Price,null,null,"","","",false)).ToArray(),0,null,false);
        AcceptedMoneyImage? delta=null;
        var total=SqlServerCostSummary.PreviewMaterialsContract(doc,data,[writer.Intent.Changes],default,
            share:result=>delta=AcceptedMoneyImage.Create(doc,result,[writer.Intent.Changes],default));
        Assert.NotNull(delta);
        Assert.Equal(total,delta.Document.Totals);
        Assert.Equal(37.5m,delta.Sections.Single().After.Amount);
        var screen=new EditableEstimateRow(a);
        bool pending=true;
        var retire=screen.ShareCostPrice(null,()=>pending,delta.Positions[1].After);
        Assert.Equal(12.5m,screen.DisplayAmount);
        pending=false; retire();
        Assert.Equal(10m,screen.DisplayAmount);
        Assert.Same(a,screen.Source);
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.Equal(cmd.Intent.AtomicGroupId,cmd.CreateInverse(session,confirmed,Guid.NewGuid()).Intent.AtomicGroupId);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Fact]
    public void PublishedMaterialsGroupMustKeepTheExactCapturedMembers()
    {
        var native = OrdinaryRoot(Guid.NewGuid(), 15);
        var cell = new SqlScopedNumericCell(native, SqlPositionNumericField.SalePrice,
            SqlWriteValue.From(10d), SqlWriteValue.From(null));
        var session = Guid.NewGuid();
        var single = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"), cell,
            Guid.NewGuid(), session, "37", requireInEstimate: true);
        Assert.False(single.HasDisplayedGroup);
        Assert.True(single.MatchesOwnedGroupComposition([15]));
        var group = SqlCostGroupOriginal.FromOwnedSummary([cell], SqlCostGroupMode.Same,
            name: "Фланец", unit: "шт", fullGroupIds: [15, 16]);
        var grouped = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"), [cell],
            Guid.NewGuid(), session, new Dictionary<long, string> { [15] = "37" }, Guid.NewGuid(), group,
            requireInEstimate: true);
        Assert.True(grouped.HasDisplayedGroup);
        Assert.True(grouped.MatchesOwnedGroupComposition([15]));
        Assert.False(grouped.MatchesOwnedGroupComposition([15, 17]));
        Assert.False(grouped.MatchesOwnedGroupComposition([]));
    }
}
