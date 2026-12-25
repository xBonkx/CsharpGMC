using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using Input=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.IndependentRootInput;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentRootPrefixTests
{
    [Fact]
    public void LiteralPrefixRetainsOnlyExactImmutableSourceAndDistinctScopeEvidence()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        SqlEstimateIdentityOriginal.Row Row(long id)=>new(id,14,null,null,false,V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V("{}"));
        var source=new SqlEstimateIdentityOriginal(nonce,owner,Enumerable.Range(1,32).Select(i=>Row(i))){EstimateCells=true};
        var foreignSource=new SqlEstimateIdentityOriginal(nonce,owner,source.Rows.Values){EstimateCells=true};
        SqlScopedNumericCell Native(long id,SqlPositionNumericField field=SqlPositionNumericField.Quantity)
        {
            var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
            Set(nameof(native.Schema32Fixture),true);Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);
            Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);Set(nameof(native.PositionId),id);
            Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
            Set(nameof(native.Field),"note");Set(nameof(native.Form),V(""));Set(nameof(native.OriginalNote),V("old"));
            return new(native,field,V(8d),V(null));
        }
        SqlWritePreparedCommand Prepare(SqlScopedNumericCell cell,Guid? actor=null,Guid? operation=null,string text="9")
        {
            var writer=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,operation??Guid.NewGuid(),actor??session,text,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            return SqlWriteExecutor.Prepare(writer.Intent,writer);
        }
        Input Capture(SqlScopedNumericCell cell,SqlWritePreparedCommand command,SqlEstimateIdentityOriginal? tree=null)=>
            Assert.IsType<Input>(Input.Capture(tree??source,command,cell.PositionId,cell));
        // Pure differential oracle for the old complete immutable-map fold.
        // Unlike production it deliberately reconstructs every earlier scope.
        var membershipKey=new SqlWriteScopeKey(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Membership);
        bool OldScope(IReadOnlyList<Input> inputs)
        {
            if(inputs.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands)return false;
            var positions=new HashSet<long>();var operations=new HashSet<Guid>();
            var footprint=new Dictionary<SqlWriteScopeKey,SqlWriteLockMode>();
            foreach(var input in inputs)
            {
                if(input.Command.Intent.ClientSessionId!=inputs[0].Command.Intent.ClientSessionId || !positions.Add(input.Position) ||
                    !operations.Add(input.Command.Intent.OperationId))return false;
                foreach(var request in input.Command.DomainScope.Requests)
                {
                    if(request.Key==membershipKey)
                    {
                        if(request.Mode==SqlWriteLockMode.Exclusive && !input.IsIdentity)return false;
                        continue;
                    }
                    if(!footprint.TryAdd(request.Key,request.Mode) && (request.Mode==SqlWriteLockMode.Exclusive ||
                        footprint[request.Key]==SqlWriteLockMode.Exclusive))return false;
                }
            }
            return true;
        }
        var prefix=Input.Prefix.Empty;
        var all=new List<Input>();
        for(int i=1;i<=30;i++)
        {
            var cell=Native(i,i%2==0?SqlPositionNumericField.SalePrice:SqlPositionNumericField.Quantity);
            var command=Prepare(cell);var input=Capture(cell,command);
            Assert.True(input.MatchesPendingLiteral(source,command,i,cell));
            Assert.False(input.MatchesPendingLiteral(source,command,i,Native(i,cell.Field))); // equal values are not same original
            Assert.False(input.MatchesPendingLiteral(foreignSource,command,i,cell));
            Assert.False(input.MatchesPendingLiteral(source,Prepare(cell),i,cell));
            Assert.False(input.MatchesPendingLiteral(source,command,i+1,cell));
            var prior=prefix;all.Add(input);prefix=Assert.IsType<Input.Prefix>(prefix.Append(input));
            Assert.Equal(i-1,prior.Inputs.Count);Assert.Equal(all,prefix.Inputs);
            Assert.Same(all[0].Command.DomainScope,prefix.OpeningScope);
            var openingKeys=all[0].Command.DomainScope.Requests.Select(r=>r.Key).ToHashSet();
            Assert.Equal(all.Skip(1).SelectMany(a=>a.Command.DomainScope.Requests).Select(r=>r.Key)
                .Where(k=>k!=membershipKey&&!openingKeys.Contains(k)).Distinct().Count(),prefix.AdditionalScopeCount);
            if(i==1)Assert.Equal(0,prefix.AdditionalScopeCount);
            Assert.True(OldScope(all));Assert.True(Input.FormsIndependentSeries(prefix.Inputs));
            Assert.Null(prefix.Append(input)); // even exact repeated command/root is not independent
            Assert.False(input.Confirmed(new(SqlWriteExecutionState.Unconfirmed),session));
        }
        var next=Native(31);var nextCommand=Prepare(next);var tail=Capture(next,nextCommand);
        Assert.Null(prefix.Append(Capture(next,Prepare(next,Guid.NewGuid()))));
        Assert.Null(prefix.Append(Capture(next,Prepare(next,operation:all[0].Command.Intent.OperationId))));
        Assert.Null(prefix.Append(Capture(next,nextCommand,foreignSource)));
        var conflict=all[0].Command.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Exclusive);
        var conflicting=new SqlWritePreparedCommand(nextCommand.Intent,nextCommand.Adapter,
            new SqlWriteScopePlan(nextCommand.DomainScope.Requests.Append(conflict)),nextCommand.ExecutionScope,nextCommand.FixtureNonce);
        Assert.Null(prefix.Append(Capture(next,conflicting)));
        var membership=new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive);
        var fenced=new SqlWritePreparedCommand(nextCommand.Intent,nextCommand.Adapter,
            new SqlWriteScopePlan(nextCommand.DomainScope.Requests.Append(membership)),nextCommand.ExecutionScope,nextCommand.FixtureNonce);
        Assert.Null(prefix.Append(Capture(next,fenced)));
        Assert.Null(Input.Prefix.Empty.Append(Capture(next,fenced))); // first fence is never deferred
        Assert.False(OldScope([Capture(next,fenced)]));
        Input ScopedTail(SqlWriteScopeRequest request)=>Capture(next,new SqlWritePreparedCommand(nextCommand.Intent,nextCommand.Adapter,
            new SqlWriteScopePlan(nextCommand.DomainScope.Requests.Append(request)),nextCommand.ExecutionScope,nextCommand.FixtureNonce));
        var firstShared=all[0].Command.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Shared&&r.Key!=membershipKey);
        var firstExclusive=all[0].Command.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Exclusive&&r.Key!=membershipKey);
        var firstKeys=all[0].Command.DomainScope.Requests.Select(r=>r.Key).ToHashSet();
        var suffixExclusive=all[1].Command.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Exclusive&&!firstKeys.Contains(r.Key));
        var suffixShared=all[1].Command.DomainScope.Requests.First(r=>r.Mode==SqlWriteLockMode.Shared&&!firstKeys.Contains(r.Key)&&r.Key!=membershipKey);
        foreach(var request in new[]{firstShared with {Mode=SqlWriteLockMode.Exclusive},firstExclusive with {Mode=SqlWriteLockMode.Shared},
            suffixExclusive with {Mode=SqlWriteLockMode.Shared},suffixShared with {Mode=SqlWriteLockMode.Exclusive}})
        {
            var collision=ScopedTail(request);
            Assert.False(OldScope([..all,collision]));Assert.Null(prefix.Append(collision));
        }
        var sharedTail=ScopedTail(firstShared);Assert.True(OldScope([..all,sharedTail]));
        Assert.NotNull(prefix.Append(sharedTail));
        // The authorized identity membership exception is unchanged even on
        // the first scope. Its real normalized scope remains authoritative.
        var text=SqlEstimateIdentityCommand.Create(source,"name",[32],"B",Guid.NewGuid(),session);
        var textInput=Assert.IsType<Input>(Input.Capture(source,SqlWriteExecutor.Prepare(text.Intent,text),32));
        var textFirst=Assert.IsType<Input.Prefix>(Input.Prefix.Empty.Append(textInput));
        Assert.Same(textInput.Command.DomainScope,textFirst.OpeningScope);Assert.Equal(0,textFirst.AdditionalScopeCount);
        Assert.Equal(OldScope([textInput,tail]),textFirst.Append(tail) is not null);
        var formula=Native(32);var formulaCommand=Prepare(formula,text:"=4+5");
        Assert.False(Capture(formula,formulaCommand).MatchesPendingLiteral(source,formulaCommand,32,formula));
        Assert.Equal(30,prefix.Inputs.Count); // discarded offered tails never mutate accepted proof
        Assert.Equal(31,Assert.IsType<Input.Prefix>(prefix.Append(tail)).Inputs.Count);
        Assert.Equal(all,prefix.Inputs);
    }

    private sealed class PatchScope(Action end):IDisposable
    {
        public void Dispose()=>end();
    }

    [Theory]
    [InlineData(null,null,true)]
    [InlineData("{}",null,true)]
    [InlineData("{\"price\":\"=2*4\"}",null,true)]
    [InlineData("{\"qty\":null}",null,false)]
    [InlineData("{\"qty\":null}","null",true)]
    [InlineData("{}","null",false)]
    [InlineData("{\"qty\":\"=2*4\"}","\"=2*4\"",true)]
    [InlineData("{\"qty\":\"=2*4\"}","\"=1+7\"",false)]
    [InlineData("{\"qty\":\"=2*4\"}","\"\\u003d2*4\"",false)]
    [InlineData("{\"qty\":null,\"QTY\":null}","null",false)]
    [InlineData("{\"qty\":{}}",null,false)]
    [InlineData("{\"qty\":",null,false)]
    public void OneNativePatchRetainsTheOldExactFormulaPreimageAndRefusals(string? map,string? expectedFormula,bool allowed)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(12,13,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var source=new SqlEstimateIdentityOriginal(nonce,owner,[new SqlEstimateIdentityOriginal.Row(1,14,null,null,false,
            V("A"),V("m"),V(null),V(8d),V(null),V("{}"),V(map))]){EstimateCells=true};
        var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
        Set(nameof(native.Schema32Fixture),true);Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);
        Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);Set(nameof(native.PositionId),1L);
        Set(nameof(native.Name),V("A"));Set(nameof(native.Unit),V("m"));Set(nameof(native.CatalogId),V(null));
        Set(nameof(native.Field),"note");Set(nameof(native.Form),V(""));Set(nameof(native.OriginalNote),V("old"));
        var cell=new SqlScopedNumericCell(native,SqlPositionNumericField.Quantity,V(8d),V(expectedFormula));
        var command=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,"9",requireInEstimate:true,
            formulaCreationFromEstimateEditor:true);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        // Independent legacy oracle: former Read + Patch against the exact same
        // immutable map. The actual admitted command must agree, treating absent,
        // SQL NULL, JSON null, malformed and noncanonical expected tokens precisely.
        bool oldAllowed;
        try
        {
            var formula=command.Intent.Changes[0];
            oldAllowed=SqlFormulaKeyEvidence.Read(V(map),"qty").Equals(formula.Expected);
            if(oldAllowed)_=SqlFormulaKeyEvidence.Patch(V(map),"qty",formula.Expected,formula.Desired);
        }
        catch(Exception ex) when(ex is System.IO.InvalidDataException or InvalidOperationException or System.Text.Json.JsonException){oldAllowed=false;}
        Assert.Equal(allowed,oldAllowed);
        int started=0,ended=0;
        var actual=Input.Capture(source,prepared,1,cell,phase:name=>{
            Assert.Equal("independent_root_formula_patch",name);started++;return new PatchScope(()=>ended++);
        });
        Assert.Equal(1,started);Assert.Equal(1,ended);Assert.Equal(allowed,actual is not null);
        if(actual is not null)
        {
            Assert.False(actual.Confirmed(new(SqlWriteExecutionState.Unconfirmed),session));
            var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
            Assert.True(actual.Confirmed(ack,session));Assert.False(actual.Confirmed(ack,Guid.NewGuid()));
            Assert.Equal(V(expectedFormula),command.CreateInverse(session,ack,Guid.NewGuid()).Intent.Changes[0].Desired);
        }
    }

}
