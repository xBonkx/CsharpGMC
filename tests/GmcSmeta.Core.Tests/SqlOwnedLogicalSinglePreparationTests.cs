using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlOwnedLogicalSinglePreparationTests
{
    private static SqlNoteWriteBaseline Native(Guid epoch,long id=15,bool schema=true,long? parent=null)
    {
        var native=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(native,value);
        Set(nameof(native.Schema32Fixture),schema);Set(nameof(native.ProtocolEpoch),epoch);Set(nameof(native.ContractId),12L);
        Set(nameof(native.ObjectId),13L);Set(nameof(native.SystemId),14L);Set(nameof(native.PositionId),id);
        Set(nameof(native.Name),SqlWriteValue.From("A"));Set(nameof(native.Unit),SqlWriteValue.From("m"));Set(nameof(native.CatalogId),SqlWriteValue.From(null));
        Set(nameof(native.Field),"note");Set(nameof(native.Form),SqlWriteValue.From(""));Set(nameof(native.OriginalNote),SqlWriteValue.From(""));
        Set(nameof(native.ComponentNumeric),parent.HasValue);Set(nameof(native.ParentId),parent);
        return native;
    }

    private sealed class Phase(Action end):IDisposable
    {
        public void Dispose()=>end();
    }

    [Theory]
    [InlineData(SqlPositionNumericField.Quantity,8d,null,"9",true,true)]
    [InlineData(SqlPositionNumericField.Quantity,8d,null,"=4+5",true,false)]
    [InlineData(SqlPositionNumericField.Quantity,8d,"null","9",true,false)]
    [InlineData(SqlPositionNumericField.Quantity,8d,null," = 9 ",true,true)]
    [InlineData(SqlPositionNumericField.Quantity,8d,null,"",true,true)]
    [InlineData(SqlPositionNumericField.Quantity,8d,null,"9",false,false)]
    [InlineData(SqlPositionNumericField.SalePrice,8d,null,"9",true,false)]
    [InlineData(SqlPositionNumericField.PurchasePrice,8d,"\"=2*4\"","",true,false)]
    public void SingletonRetainsExactCanonicalIntentScopeAndOldLiteralHistoryClassification(SqlPositionNumericField field,
        double? before,string? formula,string input,bool protect,bool expectHistory)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var original=new SqlScopedNumericCell(Native(epoch),field,SqlWriteValue.From(before),SqlWriteValue.From(formula));
        var col=SqlPositionNumericPolicy.Column(field);
        // Same prior canonical construction: exact two logical changes + all
        // native dependencies, no replay, no displayed value substituted.
        var desired=SqlPositionNumericPolicy.Prepare(field,original.Value,original.FormulaEvidence,input);
        SqlWriteTarget Target(string name)=>new(SqlWriteEntity.Position,original.PositionId,name);
        var expected=new SqlWriteIntent(operation,session,SqlPurchasePriceKeyCommand.FixtureKind,
            [new(Target("formula_"+col),original.FormulaEvidence,desired.Formula),new(Target(col),original.Value,desired.Value)],
            SqlPositionNumericPolicy.Dependencies(original.Identity,field).Append(new(Target("out_of_kp"),SqlWriteValue.From(false))).Distinct(),null,epoch);
        var scope=new SqlWriteScopePlan(SqlPlainPositionRead.IdentityScopes(original.Identity)
            .Append(SqlPlainPositionRead.FieldScope(Target("formulas"),SqlWriteLockMode.Exclusive))
            .Concat(expected.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(expected.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
        var actual=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,original,operation,session,input,
            requireInEstimate:true,protectCostTabQuantity:protect);
        var phases=new List<string>();var ended=new List<string>();
        var observed=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,original,operation,session,input,
            requireInEstimate:true,protectCostTabQuantity:protect,phase:name=>{phases.Add(name);return new Phase(()=>ended.Add(name));});
        foreach(var command in new[]{actual,observed})
        {
            Assert.Equal(expected.RequestFingerprint,command.Intent.RequestFingerprint);
            Assert.Equal(expected.Changes.ToArray(),command.Intent.Changes.ToArray());
            Assert.Equal(expected.Expectations.ToArray(),command.Intent.Expectations.ToArray());
            Assert.Equal(scope.Requests.ToArray(),SqlWriteExecutor.Prepare(command.Intent,command).DomainScope.Requests.ToArray());
            Assert.Equal(expectHistory,command.RequiresOwnedFormulaCreationJournalProof);
            Assert.False(command.RequiresOwnedMaterialsJournalProof);
            var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
                command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
            var inverse=command.CreateInverse(session,ack,Guid.NewGuid());
            Assert.Equal(original.Value,inverse.Intent.Changes.Single(c=>c.Target.Field==col).Desired);
            Assert.Equal(original.FormulaEvidence,inverse.Intent.Changes.Single(c=>c.Target.Field=="formula_"+col).Desired);
            Assert.Equal(expectHistory,inverse.RequiresOwnedFormulaCreationJournalProof);
        }
        Assert.Equal(phases.Order().ToArray(),ended.Order().ToArray());
        foreach(var phase in new[]{"owned_logical_validate","owned_logical_basis","owned_number_prepare_value","owned_number_intent","owned_number_scope","owned_number_audit"})
            Assert.Single(phases.Where(p=>p==phase));
    }

    [Fact]
    public void DirectValidationAndGroupMembershipStillRejectWrongOriginalsAndRetainComponentGuard()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        SqlScopedNumericCell Cell(Guid e,long id=15,bool schema=true,long? parent=null)=>new(Native(e,id,schema,parent),
            SqlPositionNumericField.Quantity,SqlWriteValue.From(8d),SqlWriteValue.From(null));
        var valid=Cell(epoch);
        Assert.Throws<InvalidOperationException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogical("wrong",valid,Guid.NewGuid(),session,"9"));
        Assert.Throws<ArgumentException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,Cell(epoch,schema:false),Guid.NewGuid(),session,"9"));
        Assert.Throws<ArgumentException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,valid,Guid.NewGuid(),session,"invalid"));
        Assert.Throws<ArgumentException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,[valid],Guid.NewGuid(),session,
            new Dictionary<long,string>{{15,"9"}},Guid.NewGuid(),requireInEstimate:true));
        foreach(var wrong in new[]{valid,Cell(Guid.NewGuid(),16)})
            Assert.Throws<ArgumentException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,[valid,wrong],Guid.NewGuid(),session,
                new Dictionary<long,string>{{15,"9"},{16,"9"}},Guid.NewGuid(),requireInEstimate:true));
        var component=Cell(epoch,16,parent:15);
        var command=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,component,Guid.NewGuid(),session,"9",protectCostTabQuantity:true);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Position,16,"out_of_kp"),SqlWriteValue.From(false)),command.Intent.Expectations);
        Assert.True(command.RequiresOwnedFormulaCreationJournalProof);
        var scope=SqlWriteExecutor.Prepare(command.Intent,command).DomainScope.Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,15,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),scope);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,15,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),scope);
    }
}
