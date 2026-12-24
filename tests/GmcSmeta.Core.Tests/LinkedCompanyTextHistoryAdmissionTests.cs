using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedCompanyTextHistoryAdmissionTests
{
    [Fact]
    public void LinkedHistoryHandoffUsesActualOwnerGenerationAndTerminalNativeIdentity()
    {
        var source=AppResourceSource.ReadSource("EstimateView.CostTabIdentity.cs");
        Assert.Contains("IsLinkedCompanyEstimateTextHistory(step.Command)",source);
        Assert.Contains("original.Nonce!=_scopedReadNonce",source);
        Assert.Contains("!ReferenceEquals(_scopedIdentityCursor,cursor)",source);
        Assert.Contains("_scopedFeedCursor.Version!=cursor.Version",source);
        Assert.Contains("!FinancialBasisCurrent(_scopedEstimateFinancial,cursor)",source);
        Assert.Contains("LinkedCompanyEstimateTextNative(original,basis.Original,row,metadata,document.Form,target.Field)",source);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(session,command.Intent,result)",source);
        Assert.Contains("delta.Target!=target || !delta.Before.Equals(change.Expected) || !delta.After.Equals(change.Desired)",source);
        Assert.Contains("original.Owner.Dependencies().All(e=>command.Intent.Expectations.Contains(e))",source);
        Assert.Contains("(e.Field==target.Field?delta.After:before).Equals(e.Value)",source);
        Assert.Contains("text.DecodeProof(receipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(command.Intent))",source);
        Assert.Contains("native.Catalog.MatchesNative(catalog.After)",source);
        Assert.Contains("native.Name.Equals(name) && native.Unit.Equals(unit)",source);
    }

    [Fact]
    public void ExactCatalogArtifactChangesDirectionForOwnUndoAndRedo()
    {
        var nonce=Guid.NewGuid().ToString("N");var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var owner=new SqlSectionIdentity(13,2,epoch,"kp","kp",8,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var row=new SqlEstimateIdentityOriginal.Row(10,3,null,null,false,V("A"),V("m"),V(71L),V(8d),V(null),V("{}"),V("{}"));
        var original=new SqlEstimateIdentityOriginal(nonce,owner,[row]){EstimateCells=true};
        var forward=SqlEstimateIdentityCommand.Create(original,"unit",[10L],"kg",Guid.NewGuid(),session);
        static SqlWriteReceipt Receipt(SqlEstimateIdentityCommand command,long before,long after)
            =>new(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{10,new(before,after)}})};
        var forwardReceipt=Receipt(forward,71,81);
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,forwardReceipt);
        Assert.True(SqlWriteReceipt.IsConfirmed(session,forward.Intent,confirmed));
        Assert.False(SqlWriteReceipt.IsConfirmed(Guid.NewGuid(),forward.Intent,confirmed));
        var inverse=forward.CreateInverse(session,confirmed,Guid.NewGuid());
        var inverseReceipt=Receipt(inverse,81,71);
        var reversed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,inverseReceipt);
        var redo=inverse.CreateInverse(session,reversed,Guid.NewGuid());
        var redoReceipt=Receipt(redo,71,81);
        Assert.Equal(81L,forward.DecodeProof(forwardReceipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(forward.Intent))[10].After);
        Assert.Equal(71L,inverse.DecodeProof(inverseReceipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(inverse.Intent))[10].After);
        Assert.Equal(81L,redo.DecodeProof(redoReceipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(redo.Intent))[10].After);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="catalog_item_id" && e.Expected.Equals(V(71L)));
        Assert.DoesNotContain(inverse.Intent.Expectations,e=>e.Target.Field=="catalog_item_id");
        Assert.Contains(inverse.Intent.Expectations,e=>e.Target.Field=="identity_history_operation");
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="identity_history_fingerprint");
        Assert.Throws<System.IO.InvalidDataException>(()=>inverse.DecodeProof(forwardReceipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(inverse.Intent)));
        Assert.Throws<System.IO.InvalidDataException>(()=>redo.DecodeProof(inverseReceipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(redo.Intent)));
        Assert.Equal(V("m"),inverse.Intent.Changes.Single().Desired);
        Assert.Equal(V("kg"),redo.Intent.Changes.Single().Desired);
    }
}
