using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using Input=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.IndependentRootInput;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentMixedRootSeriesTests
{
    [Theory]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlWriteExecutionState.Rejected)]
    [InlineData(SqlWriteExecutionState.Unconfirmed)]
    public async Task MixedDistinctRootsReserveBeforeAnyAckAndKeepActualFifo(SqlWriteExecutionState firstOutcome)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,Enumerable.Range(1,8).Select(i=>Row(i))){EstimateCells=true};
        SqlNoteWriteBaseline Native(long id,string field="note",bool scalar=false,Guid? e=null)
        {
            var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
            Set(nameof(native.Schema32Fixture),true);Set(nameof(native.EstimateScalarOnly),scalar);Set(nameof(native.NoteOwner),scalar?owner:null);
            Set(nameof(native.ProtocolEpoch),e??epoch);Set(nameof(native.ContractId),12L);Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);
            Set(nameof(native.PositionId),id);Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
            Set(nameof(native.Field),field);Set(nameof(native.Form),V(""));Set(nameof(native.OriginalNote),V("old"));
            return native;
        }
        var inputs=new List<Input>();var nativeNumbers=new Dictionary<long,SqlScopedNumericCell>();
        SqlWritePreparedCommand Number(long id,SqlPositionNumericField field,string text,Guid actor,Guid? e=null)
        {
            var cell=new SqlScopedNumericCell(Native(id,e:e),field,V(8d),V(null));nativeNumbers[id]=cell;
            var command=field==SqlPositionNumericField.PurchasePrice?SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),actor,text):
                SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),actor,text,requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        void AddNumber(long id,SqlPositionNumericField field,string text)
        {
            var cmd=Number(id,field,text,session);inputs.Add(Assert.IsType<Input>(Input.Capture(source,cmd,id,nativeNumbers[id])));
        }
        void AddText(long id,string field)
        {
            var command=SqlEstimateIdentityCommand.Create(source,field,[id],"B",Guid.NewGuid(),session);
            inputs.Add(Assert.IsType<Input>(Input.Capture(source,SqlWriteExecutor.Prepare(command.Intent,command),id)));
        }
        AddNumber(1,SqlPositionNumericField.Quantity,"=4+5");
        AddText(2,"name");
        var note=Native(3,"note",true);var n=SqlSchema32NoteCommand.Create(nonce,note,Guid.NewGuid(),session,"new");
        inputs.Add(Assert.IsType<Input>(Input.Capture(source,SqlWriteExecutor.Prepare(n.Intent,n),3,note:note)));
        AddNumber(4,SqlPositionNumericField.SalePrice,"11");
        AddText(5,"unit");
        AddNumber(6,SqlPositionNumericField.PurchasePrice,"=3+8");
        AddNumber(7,SqlPositionNumericField.WorkPrice,"12");
        Assert.True(Input.FormsIndependentSeries(inputs)); // no receipt for any slot yet
        Assert.False(Input.FormsIndependentSeries([..inputs,inputs[0]]));
        var foreign=Number(8,SqlPositionNumericField.Quantity,"9",Guid.NewGuid());
        Assert.False(Input.FormsIndependentSeries([..inputs,Assert.IsType<Input>(Input.Capture(source,foreign,8,nativeNumbers[8]))]));
        var stale=Number(8,SqlPositionNumericField.Quantity,"9",session,Guid.NewGuid());
        Assert.Null(Input.Capture(source,stale,8,nativeNumbers[8]));
        var normal=Number(8,SqlPositionNumericField.Quantity,"9",session);
        var collision=inputs[0].Command.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Exclusive);
        var scope=new SqlWriteScopePlan(normal.DomainScope.Requests.Append(collision));
        var conflicting=new SqlWritePreparedCommand(normal.Intent,normal.Adapter,scope,normal.ExecutionScope,normal.FixtureNonce);
        Assert.False(Input.FormsIndependentSeries([..inputs,Assert.IsType<Input>(Input.Capture(source,conflicting,8,nativeNumbers[8]))]));
        Assert.False(inputs[0].Confirmed(new(SqlWriteExecutionState.Unconfirmed),session));
        // Queue the already proved immutable native commands before releasing
        // the first actual ordered write. Reject/unknown must not run a tail.
        var gate=new OrderedWriteGate();using var hold=gate.Reserve();var attempts=new List<Guid>();
        SqlWriteExecutionResult Confirm(SqlWritePreparedCommand command)
        {
            byte[]? proof=command.Adapter is SqlEstimateIdentityCommand text?text.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>
                {{command.Intent.Changes[0].Target.Id,new(null,72L)}}):null;
            return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=proof});
        }
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,command=>
        {
            attempts.Add(command.Intent.OperationId);
            return Task.FromResult(attempts.Count==1 && firstOutcome!=SqlWriteExecutionState.ConfirmedApplied?new SqlWriteExecutionResult(firstOutcome):Confirm(command));
        }));
        var receipts=inputs.Select(input=>queue.EnqueueScoped(input.Command,gate.Reserve())).ToArray();
        Assert.All(receipts,r=>Assert.False(r.IsCompleted));Assert.Empty(attempts);
        hold.Dispose();var results=await Task.WhenAll(receipts).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if(firstOutcome==SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.Equal(inputs.Select(input=>input.Command.Intent.OperationId),attempts);
            for(int i=0;i<inputs.Count;i++)Assert.True(inputs[i].Confirmed(results[i].ScopedResult,session));
        }
        else
        {
            Assert.Single(attempts);Assert.True(queue.Blocked);Assert.False(results[0].Saved);
            Assert.Equal(firstOutcome==SqlWriteExecutionState.Unconfirmed,results[0].UnknownCommit);
            Assert.All(results.Skip(1),r=>{Assert.False(r.Saved);Assert.False(r.UnknownCommit);Assert.Null(r.ScopedResult);});
        }
    }

    [Theory]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(true,SqlWriteExecutionState.Rejected)]
    [InlineData(true,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(false,SqlWriteExecutionState.Rejected)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed)]
    public async Task PendingLiteralOrMaterialNoteCanPrecedeIndependentKnownFirstPurchase(bool noteFirst,SqlWriteExecutionState outcome)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2)]){EstimateCells=true};
        var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
        Set(nameof(native.Schema32Fixture),true);Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);
        Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);Set(nameof(native.PositionId),1L);
        Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
        Set(nameof(native.Field),noteFirst?"cost_note":"note");Set(nameof(native.Form),V(""));Set(nameof(native.OriginalNote),V("old"));
        var scalar=new SqlScopedNumericCell(native,SqlPositionNumericField.Quantity,V(8d),V(null));
        SqlWritePreparedCommand first;
        if(noteFirst)
        {
            var note=SqlSchema32NoteCommand.Create(nonce,native,Guid.NewGuid(),session,"new");
            first=SqlWriteExecutor.Prepare(note.Intent,note);
        }
        else
        {
            var qty=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,scalar,Guid.NewGuid(),session,"9",requireInEstimate:true);
            first=SqlWriteExecutor.Prepare(qty.Intent,qty);
        }
        var prior=Assert.IsType<Input>(Input.Capture(source,first,1,noteFirst?null:scalar,noteFirst?native:null));
        var absence=new SqlMaterialSupplierAbsence(12,2,epoch,14,13,null,"A","m",false,null,null){OrdinaryRootForm=""};
        var choice=new SqlSupplierChoice(88,"Supplier",epoch);
        SqlWritePreparedCommand Create(SqlMaterialSupplierAbsence r,Guid? actor=null,string? fixture=null)
        {
            var c=SqlMaterialSupplierCreateCommand.Create(fixture??nonce,r,choice,Guid.NewGuid(),actor??session);
            return SqlWriteExecutor.Prepare(c.Intent,c);
        }
        var second=Create(absence);var create=Assert.IsType<SqlMaterialSupplierCreateCommand>(second.Adapter);
        Assert.True(prior.CanPrecedeFirstMaterialSupplier(second,absence));Assert.True(create.IsKnownFirstMaterialRoot);
        Assert.False(prior.CanPrecedeFirstMaterialSupplier(Create(absence with {PositionId=1}),absence with {PositionId=1}));
        Assert.False(prior.CanPrecedeFirstMaterialSupplier(second,absence with {Name="B"}));
        Assert.False(prior.CanPrecedeFirstMaterialSupplier(Create(absence,Guid.NewGuid()),absence));
        Assert.False(prior.CanPrecedeFirstMaterialSupplier(Create(absence,fixture:Guid.NewGuid().ToString("N")),absence));
        Assert.False(prior.CanPrecedeFirstMaterialSupplier(Create(absence with {ObjectId=99}),absence with {ObjectId=99}));
        var free=SqlMaterialSupplierCreateCommand.CreateByName(nonce,absence,"new supplier",Guid.NewGuid(),session);
        Assert.False(prior.CanPrecedeFirstMaterialSupplier(SqlWriteExecutor.Prepare(free.Intent,free),absence));
        var clash=new SqlWritePreparedCommand(second.Intent,second.Adapter,new SqlWriteScopePlan(second.DomainScope.Requests.Append(
            first.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Exclusive))),second.ExecutionScope,second.FixtureNonce);
        Assert.False(prior.CanPrecedeFirstMaterialSupplier(clash,absence));
        var attempts=new List<Guid>();
        SqlWriteExecutionResult Confirm(SqlWritePreparedCommand c)
        {
            byte[]? proof=c.Adapter is SqlMaterialSupplierCreateCommand supplier?supplier.EncodeProof(c.Intent,
                new(137,new DateTime(2026,1,1),"test",new SqlServerSuppliers.Identity(choice.Id,choice.Name))):null;
            return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))){GeneratedIdentity=proof});
        }
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,c=>
        {
            attempts.Add(c.Intent.OperationId);
            return Task.FromResult(attempts.Count==1 && outcome!=SqlWriteExecutionState.ConfirmedApplied?new SqlWriteExecutionResult(outcome):Confirm(c));
        }));
        var gate=new OrderedWriteGate();using var held=gate.Reserve();
        var a=queue.EnqueueScoped(first,gate.Reserve());var b=queue.EnqueueScoped(second,gate.Reserve());
        Assert.False(a.IsCompleted);Assert.False(b.IsCompleted);Assert.Empty(attempts);
        held.Dispose();var results=await Task.WhenAll(a,b).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if(outcome==SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.Equal(new[]{first.Intent.OperationId,second.Intent.OperationId},attempts);
            Assert.True(prior.Confirmed(results[0].ScopedResult,session));Assert.True(results[1].Saved);
            var own=results[1].ScopedResult!;
            Assert.NotNull(own.Receipt!.GeneratedIdentity);
            var undo=create.CreateInverse(session,own,Guid.NewGuid());
            var inverse=Assert.Single(undo.Intent.Changes);Assert.Equal(2L,inverse.Target.Id);Assert.Null(inverse.Desired.Value);
            Assert.Throws<InvalidOperationException>(()=>create.CreateInverse(session,results[0].ScopedResult!,Guid.NewGuid()));
        }
        else
        {
            Assert.Single(attempts);Assert.False(results[1].Saved);Assert.False(results[1].UnknownCommit);Assert.True(queue.Blocked);
            Assert.Equal(outcome==SqlWriteExecutionState.Unconfirmed,results[0].UnknownCommit);
        }
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void PendingSummaryFirstCreationRequiresEveryExactIndependentNativeVacancy(bool batch,bool freeName)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2),Row(3)]){EstimateCells=true};
        var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
        Set(nameof(native.Schema32Fixture),true);Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);
        Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);Set(nameof(native.PositionId),1L);
        Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
        Set(nameof(native.Field),"note");Set(nameof(native.Form),V(""));Set(nameof(native.OriginalNote),V("old"));
        var cell=new SqlScopedNumericCell(native,SqlPositionNumericField.Quantity,V(8d),V(null));
        var quantity=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,"9",requireInEstimate:true);
        var first=SqlWriteExecutor.Prepare(quantity.Intent,quantity);
        var prior=Assert.IsType<Input>(Input.Capture(source,first,1,cell));
        SqlMaterialSupplierAbsence Absence(long id)=>new(12,id,epoch,14,13,null,"A","m",false,null,null){OrdinaryRootForm=""};
        var vacancy=new SqlServerCostSummary.SummarySupplierWitness(0,null,"",null,14,13,"A","m","",null);
        var frozen=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{2,vacancy}};
        if(batch)frozen.Add(3,vacancy);
        var choice=freeName?null:new SqlSupplierChoice(88,"Supplier",epoch);
        SqlWritePreparedCommand Prepare(Guid actor,long firstId=2,bool exact=true)
        {
            var create=batch?SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,
                    [(Absence(firstId),null),(Absence(3),null)],choice,"Supplier",Guid.NewGuid(),actor,exactFirstName:freeName&&exact)
                :SqlMaterialSupplierCreateCommand.CreateSummary(nonce,Absence(firstId),null,choice,"Supplier",Guid.NewGuid(),actor,exactFirstName:freeName&&exact);
            return SqlWriteExecutor.Prepare(create.Intent,create);
        }
        var second=Prepare(session);
        Assert.True(prior.CanPrecedeFirstSummarySupplier(second,frozen));
        Assert.False(prior.CanPrecedeFirstSummarySupplier(Prepare(Guid.NewGuid()),frozen));
        var sameRoot=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(frozen);sameRoot.Remove(2);sameRoot.Add(1,vacancy);
        Assert.False(prior.CanPrecedeFirstSummarySupplier(Prepare(session,1),sameRoot));
        var stale=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(frozen){[2]=vacancy with {NativeInvoiceFact=0d}};
        Assert.False(prior.CanPrecedeFirstSummarySupplier(second,stale));
        stale[2]=vacancy with {ObjectId=99};Assert.False(prior.CanPrecedeFirstSummarySupplier(second,stale));
        stale[2]=vacancy with {CatalogId=99};Assert.False(prior.CanPrecedeFirstSummarySupplier(second,stale));
        if(freeName)Assert.False(prior.CanPrecedeFirstSummarySupplier(Prepare(session,exact:false),frozen));
        var clash=new SqlWritePreparedCommand(second.Intent,second.Adapter,new SqlWriteScopePlan(second.DomainScope.Requests.Append(
            first.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Exclusive))),second.ExecutionScope,second.FixtureNonce);
        Assert.False(prior.CanPrecedeFirstSummarySupplier(clash,frozen));
    }

    [Fact]
    public void PendingFirstSummaryUsesExistingSelectionReaderFifoAndTerminalNativeCreationProof()
    {
        var supplier=AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("OpenFirstSupplierContinuation(e) || OpenPendingFirstSummarySupplier(e)",summary);
        Assert.Contains("held.Targets,hit,Owner,held.Burst",supplier);
        Assert.Contains("live.Prior.CanPrecedeFirstSummarySupplier(prepared,firstWitnesses)",supplier);
        Assert.Contains("labels?.Count != ids.Length",supplier);
        Assert.Contains("pendingBurst is null && (!same",supplier);
        Assert.Contains("owner.Cells.AddRange(labels)",supplier);
        Assert.Contains("preparedRecovery:recovery",supplier);
    }

    [Fact]
    public void PendingKnownFirstMaterialsUsesExistingSelectionAndFullGeneratedReceiptReadback()
    {
        var supplier=AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        var materials=AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var parent=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("ScopedMaterialsSupplierActionSelection(supplierIds)",materials);
        Assert.Contains("PendingFirstMaterialSupplier(pendingRow) is not null",supplier);
        Assert.Contains("candidate.Prior.CanPrecedeFirstMaterialSupplier(prepared,candidate.Absence)",supplier);
        Assert.Contains("!ReferenceEquals(held.Burst,candidate.Burst) || held.Absence!=candidate.Absence",supplier);
        Assert.Contains("SqlSupplierChoice.TryResolveDirectoryName(basis.Directory,input,out var known)",supplier);
        Assert.Contains("""EnqueueScopedBurstInput(burst,row.PositionId,"supplier""",supplier);
        Assert.Contains("outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome",supplier);
        Assert.Contains("SqlMaterialSupplierCreateCommand.VerifyKnownFirstSummaryReceipts",parent);
        Assert.Contains("ConfirmMaterialNoteSeries(materialNoteTail",parent);
        Assert.Contains("supplierBurst.Accepted.Any(a=>a.Command.Adapter is SqlMaterialSupplierCreateCommand) &&",materials);
        Assert.Contains("!KnownFirstSupplierPriceLane(supplierBurst,row.PositionId,field,\"materials\",readingOwn:probeReadback)) return false",materials);
        Assert.Contains("if(afterFirstSupplier && !KnownFirstSupplierPriceLane(burst,id,editor.Field,\"materials\",prepared)) return false",materials);
        var lane=materials.Split("private bool KnownFirstSupplierPriceLane(")[1].Split("// Only the literal, native root value")[0];
        Assert.Contains("count<1 || count>=SqlWriteQueueMode.MaxPendingCommands",lane);
        Assert.Contains("suppliers is not [var supplier] || supplier.Field!=\"supplier\" || supplier.Id==id",lane);
        Assert.Contains("entry.Id==id || entry.Id==supplier.Id || !DirectInput(entry.Command) || !CurrentReceipt(entry)",lane);
        Assert.Contains("!basis.Absent.TryGetValue(supplier.Id,out absence)",lane);
        Assert.Contains("!creation.MatchesFrozenIndependentFirstMaterial(identity,absence)",lane);
        Assert.Contains("!CurrentReceipt(supplier,generated:true)",lane);
        Assert.Contains("MixedRootNumber(mode,id,field) is not {FormulaEvidence.Value:null}",lane);
        Assert.Contains("proof.CanPrecedeFirstMaterialSupplier(supplier.Command,absence)",lane);
        Assert.Contains("!Compatible(proof) || prefix.Append(proof) is not {} advanced",lane);
        Assert.Contains("!Compatible(next) || prefix.Append(next) is null",lane);
        Assert.Contains("!generated || own?.GeneratedIdentity is not null",materials);
    }

    [Theory]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied,null,false)]
    [InlineData(true,SqlWriteExecutionState.Rejected,null,false)]
    [InlineData(true,SqlWriteExecutionState.Unconfirmed,null,false)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied,null,false)]
    [InlineData(false,SqlWriteExecutionState.Rejected,null,false)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed,null,false)]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.Quantity,false)]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.SalePrice,false)]
    [InlineData(true,SqlWriteExecutionState.Rejected,SqlPositionNumericField.Quantity,false)]
    [InlineData(true,SqlWriteExecutionState.Rejected,SqlPositionNumericField.SalePrice,false)]
    [InlineData(true,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.Quantity,false)]
    [InlineData(true,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.SalePrice,false)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.Quantity,false)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.SalePrice,false)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.PurchasePrice,false)]
    [InlineData(false,SqlWriteExecutionState.Rejected,SqlPositionNumericField.Quantity,false)]
    [InlineData(false,SqlWriteExecutionState.Rejected,SqlPositionNumericField.SalePrice,false)]
    [InlineData(false,SqlWriteExecutionState.Rejected,SqlPositionNumericField.PurchasePrice,false)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.Quantity,false)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.SalePrice,false)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.PurchasePrice,false)]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.Quantity,true)]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.SalePrice,true)]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.PurchasePrice,true)]
    [InlineData(true,SqlWriteExecutionState.Rejected,SqlPositionNumericField.Quantity,true)]
    [InlineData(true,SqlWriteExecutionState.Rejected,SqlPositionNumericField.SalePrice,true)]
    [InlineData(true,SqlWriteExecutionState.Rejected,SqlPositionNumericField.PurchasePrice,true)]
    [InlineData(true,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.Quantity,true)]
    [InlineData(true,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.SalePrice,true)]
    [InlineData(true,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.PurchasePrice,true)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.Quantity,true)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.SalePrice,true)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied,SqlPositionNumericField.WorkPrice,true)]
    [InlineData(false,SqlWriteExecutionState.Rejected,SqlPositionNumericField.Quantity,true)]
    [InlineData(false,SqlWriteExecutionState.Rejected,SqlPositionNumericField.SalePrice,true)]
    [InlineData(false,SqlWriteExecutionState.Rejected,SqlPositionNumericField.WorkPrice,true)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.Quantity,true)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.SalePrice,true)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed,SqlPositionNumericField.WorkPrice,true)]
    public async Task WarmKpAndMaterialNotesShareOnlyTheirDistinctNativeRootsBeforeAck(bool materialFirst,SqlWriteExecutionState outcome,SqlPositionNumericField? field,bool reverse)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2)]){EstimateCells=true};
        SqlNoteWriteBaseline Native(long id,bool material,Guid? e=null)
        {
            var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
            Set(nameof(native.Schema32Fixture),true);Set(nameof(native.EstimateScalarOnly),!material);Set(nameof(native.NoteOwner),material?null:owner);
            Set(nameof(native.ProtocolEpoch),e??epoch);Set(nameof(native.ContractId),12L);Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);
            Set(nameof(native.PositionId),id);Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
            Set(nameof(native.Field),material?"cost_note":"note");Set(nameof(native.Form),V(""));Set(nameof(native.OriginalNote),V("old"));
            return native;
        }
        SqlWritePreparedCommand Prepare(SqlNoteWriteBaseline native,Guid? actor=null)
        {
            var command=SqlSchema32NoteCommand.Create(nonce,native,Guid.NewGuid(),actor??session,"new");
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        SqlScopedNumericCell? Number(SqlNoteWriteBaseline native,bool numeric)=>numeric && field is {} f?new(Native(native.PositionId,true,native.ProtocolEpoch),f,V(8d),V(null)):null;
        SqlWritePreparedCommand PrepareInput(SqlNoteWriteBaseline native,bool numeric,bool material,Guid? actor=null)
        {
            if(Number(native,numeric) is not {} cell)return Prepare(native,actor);
            var command=material && field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice)
                ? SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,cell,Guid.NewGuid(),actor??session,"9")
                : SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),actor??session,"9",requireInEstimate:true,
                    formulaCreationFromEstimateEditor:!material,protectCostTabQuantity:material);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        Input? CaptureInput(SqlEstimateIdentityOriginal tree,SqlWritePreparedCommand command,SqlNoteWriteBaseline native,bool numeric)=>
            Input.Capture(tree,command,native.PositionId,Number(native,numeric),numeric?null:native);
        var a=Native(1,materialFirst);var b=Native(2,!materialFirst);
        bool firstNumber=reverse && field.HasValue,lastNumber=!reverse && field.HasValue;
        var first=PrepareInput(a,firstNumber,materialFirst);var second=PrepareInput(b,lastNumber,!materialFirst);
        if(field is not null)Assert.True(((SqlPurchasePriceKeyCommand)(reverse?first:second).Adapter).IsOrdinaryInputLiteral);
        var head=Assert.IsType<Input>(CaptureInput(source,first,a,firstNumber));var tail=Assert.IsType<Input>(CaptureInput(source,second,b,lastNumber));
        Assert.True(head.CanPrecede(tail));Assert.False(first.DomainScope.ConflictsWith(second.DomainScope));
        var same=Native(1,!materialFirst);Assert.False(head.CanPrecede(Assert.IsType<Input>(CaptureInput(source,PrepareInput(same,lastNumber,!materialFirst),same,lastNumber))));
        Assert.False(head.CanPrecede(Assert.IsType<Input>(CaptureInput(source,PrepareInput(b,lastNumber,!materialFirst,Guid.NewGuid()),b,lastNumber))));
        var replaced=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2)]){EstimateCells=true};
        Assert.False(head.CanPrecede(Assert.IsType<Input>(CaptureInput(replaced,second,b,lastNumber))));
        var stale=Native(2,!materialFirst,Guid.NewGuid());Assert.Null(CaptureInput(source,second,stale,lastNumber));
        if(field is {} f)Assert.Null(Input.Capture(source,reverse?first:second,reverse?1:2,
            new SqlScopedNumericCell(Number(reverse?a:b,true)!.Identity,f,V(Math.BitIncrement(8d)),V(null))));
        var gate=new OrderedWriteGate();using var hold=gate.Reserve();var attempts=new List<Guid>();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,command=>
        {
            attempts.Add(command.Intent.OperationId);
            return Task.FromResult(attempts.Count==1 && outcome!=SqlWriteExecutionState.ConfirmedApplied?new SqlWriteExecutionResult(outcome):
                new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))));
        }));
        var receipts=new[]{queue.EnqueueScoped(first,gate.Reserve()),queue.EnqueueScoped(second,gate.Reserve())};
        Assert.All(receipts,r=>Assert.False(r.IsCompleted));Assert.Empty(attempts);
        hold.Dispose();var results=await Task.WhenAll(receipts).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if(outcome==SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.Equal(new[]{first.Intent.OperationId,second.Intent.OperationId},attempts);
            Assert.True(head.Confirmed(results[0].ScopedResult,session));Assert.True(tail.Confirmed(results[1].ScopedResult,session));
            for(int i=0;i<2;i++)
            {
                if((i==0?firstNumber:lastNumber) && field is {} inverseField)
                {
                    var command=(SqlPurchasePriceKeyCommand)(i==0?first.Adapter:second.Adapter);
                    var change=command.CreateInverse(session,results[i].ScopedResult!,Guid.NewGuid()).Intent.Changes.Single(c=>c.Target.Field==SqlPositionNumericPolicy.Column(inverseField));
                    Assert.Equal(i==0?1L:2L,change.Target.Id);Assert.Equal(V(8d),change.Desired);
                }
                else
                {
                    var command=(SqlSchema32NoteCommand)(i==0?first.Adapter:second.Adapter);
                    var change=Assert.Single(command.CreateInverse(session,results[i].ScopedResult!,Guid.NewGuid()).Intent.Changes);
                    Assert.Equal(i==0?1L:2L,change.Target.Id);Assert.Equal(i==0?a.Field:b.Field,change.Target.Field);Assert.Equal(V("old"),change.Desired);
                }
            }
        }
        else
        {
            Assert.Single(attempts);Assert.True(queue.Blocked);Assert.False(results[1].Saved);Assert.False(results[1].UnknownCommit);
            Assert.Equal(outcome==SqlWriteExecutionState.Unconfirmed,results[0].UnknownCommit);
        }
    }

    [Fact]
    public void CrossTabNotesUseTheExistingVisitLeaseAndActualBothWriterEntries()
    {
        var offer=AppResourceSource.ReadSource("EstimateView.CrossTabNotes.cs");
        var fifo=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var materials=AppResourceSource.ReadSource("EstimateView.Materials.cs");
        Assert.Contains("existingOwner??ArmAcceptedCostVisits(tab,tab.Mode==\"summary\"?\"summary\":\"materials\",Stable,third",offer);
        Assert.Contains("CaptureWarmThirdSummary(burst,parentForSummary.Source,kp,summaryNumbers",offer);
        Assert.Contains("materialCursor.IsSameCompletedCheckpoint(burst.Cursor)",offer);
        Assert.Contains("id==offer.First.Id",offer);
        Assert.Contains("admission.Offer.Native.CanPrecede(target)",offer);
        Assert.Contains("OwnCellReceipt(burst,first)",offer);
        Assert.Contains("noteHandoff:noteArrival",fifo);Assert.Contains("noteHandoff:noteArrival,noteTargetOwner:Owns",materials);
        Assert.Contains("burst.CrossNotesJoined=true",fifo);
        Assert.Contains("burst.CrossNoteSeries=new(noteHandoff.Offer,crossNoteNative!,",fifo);
        Assert.Contains("noteHandoff.Offer.First.Field==\"cost_note\" ?",fifo);
        Assert.Contains("pair.EstimateNoteVisit!=(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit)",offer);
        Assert.Contains("SupportsIndependentRootNumber(offer.Identity,number)",offer);
        Assert.Contains("native.MatchesNativeNumber(field,number.Value)",offer);
        var prefix=AppResourceSource.ReadSource("EstimateView.CostTabIdentity.cs");
        Assert.Contains("ReferenceEquals(cross.Origin.First,item) ? cross.Origin.Native",prefix);
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("noteHandoff:noteArrival,noteTargetOwner:Owns",summary);
        var accepted=AppResourceSource.ReadSource("EstimateView.AcceptedMoney.cs");
        Assert.Contains("var noteTail=ExactCrossNoteMoneyTail(burst)",accepted);
        Assert.Contains("HasMixedRootDraft(first,allowWaiting:true)",offer);
        Assert.Contains("CurrentMaterialMoneyPair(token,row,first",offer);
        Assert.Contains("ReferenceEquals(draft.Inputs,first.Command.Intent.Changes)",offer);
        Assert.Contains("if(offer.Native.Command.Adapter is SqlPurchasePriceKeyCommand && note is null)return null",offer);
        Assert.Contains("if(offer.UnitOrigin is not null && !UnitMaterialTarget(mode,field,number,note))return null",offer);
        Assert.Contains("(field,native) is (\"qty\",SqlPositionNumericField.Quantity) or (\"purchase_price\",SqlPositionNumericField.PurchasePrice)",offer);
        Assert.Contains("writer.IsDirectMaterialsPurchasePrice && writer.IsIndependentLiteralPrice",offer);
        Assert.Contains("mode==\"materials\" &&",offer);
        Assert.Contains("field==\"cost_note\" && note.Field==field && number is null",offer);
        Assert.Contains("command.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true}",offer);
        Assert.Contains("UnitMaterialNumber(field,number?.Field) && (command is null || UnitMaterialWriter(field,command))",offer);
        Assert.Contains("!UnitMaterialTarget(_visibleEstimateMode,admission.Field,admission.Number,admission.Note,next)",offer);
        Assert.Contains("field==\"purchase_price\" && !NativePlanMatches(parent.Source,number)",offer);
        Assert.Contains("ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false",offer);
        Assert.Contains("writer.MatchesOrdinaryTextQueueOriginal(identity,first.Id,\"unit\")",offer);
        Assert.Contains("Area.AutoArea(source.Name,before).Value is not null || Area.AutoArea(source.Name,after).Value is not null",offer);
        Assert.Contains("SameWarmMaterialPlanNative(burst,source,material)",offer);
        Assert.Contains("if(unit is null && !Numeric() && summaryNumbers is not null",offer);
        Assert.Contains("pair.Origin.UnitOrigin is {} unit && ReferenceEquals(unit.Native,pair.Origin.Native) && unit.PaintCurrent()",offer);
        Assert.Contains("first.Field==\"unit\" && first.Command.Adapter is SqlEstimateIdentityCommand && first.Id!=last.Id && UnitMaterialWriter(last.Field,last.Command)",offer);
        Assert.Contains("first.PricePreview+=settle",offer);
        Assert.Contains("Identity.Owner:{Locked:false,CompanyId:null}",offer);
        Assert.Contains("SqlServerCostSummary.MatchesRootPriceSnapshot(last.Command,before,after)",offer);
        Assert.Contains("row.After==(Before with {PurchasePrice=Plan})",offer);
        Assert.Contains("ReferenceEquals(delta.Document,source) && delta.Sections.Count==0",offer);
        Assert.Contains("planDisplay=unitPlan?CaptureCrossUnitPlanDisplay(tab,image):null",accepted);
        Assert.Contains("if(unitPlan && planDisplay is null)return",accepted);
        Assert.Contains("!ReferenceEquals(noteTail,planDisplay.Writer) || !planDisplay.Current()",accepted);
        Assert.Contains("? !SqlServerCostSummary.UnsignedMaterialOwner(noteTail,_contractId)",accepted);
        Assert.Contains("planDisplay is not null && !planDisplay.Matches(delta,image)",accepted);
        Assert.Contains("if(!keepNumericOrigin)CaptureAcceptedCellTab",fifo);
        Assert.Contains("WithdrawSkippedCrossNote(burst,item)",fifo);
        Assert.Contains("first.Command.Adapter is SqlPurchasePriceKeyCommand?first.Command:last.Command",offer);
        Assert.Contains("BeginCrossTabEstimateNote(burst,row,original,prepared)",fifo);
        Assert.Contains("BeginCrossTabEstimateNote(burst,row,note,prepared)",fifo);
        Assert.Contains("!CanAppendIndependentRootInput(burst,prepared,\"estimate\")",fifo);
    }

}
