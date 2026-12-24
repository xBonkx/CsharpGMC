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
}
