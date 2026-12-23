using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementCardOrganizationTests
{
    [Theory]
    [InlineData("Organization","cust_org","До ")]
    [InlineData("Position","cust_post","Директор ")]
    [InlineData("Name","cust_name","Имя ")]
    public void OneNativeCustomerSignerFieldRequiresBothExactOriginsAndNeverAuthorizesCompanyReplacement(string key,string column,string before)
    {
        var field=Enum.Parse<SqlKsCustomerSignerCommand.Field>(key);
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var card=new SqlOwnedAgreementSubjectCommand.Original(epoch,13,17,19,"M","Адрес ")
            {Address=true,RowVersion="00000000000000AB"};
        var signer=new SqlKsCustomerSignerCommand.Basis(epoch,19,13,17,"M","",card.RowVersion!,"Имя ",
            new("Директор ",255),new("До ",255));
        SqlKsCustomerSignerCommand Make(SqlKsCustomerSignerCommand.Basis value,SqlOwnedAgreementSubjectCommand.Original owner,
            string next="После ")=>SqlKsCustomerSignerCommand.CreateCardSigner(nonce,value,owner,field,next,operation,session);
        Assert.True(SqlKsCustomerSignerCommand.MatchesCard(signer,card));
        var edit=Make(signer,card);
        var change=Assert.Single(edit.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Agreement,17,column),change.Target);
        Assert.Equal(before,change.Expected.Value);Assert.Equal("После ",change.Desired.Value);
        Assert.Contains(edit.Intent.Expectations,e=>e.Target.Field=="customer_address" && (string?)e.Expected.Value=="Адрес ");
        var oldRoute=SqlKsCustomerSignerCommand.Create(nonce,signer,"После ",operation,session,field)!;
        Assert.DoesNotContain(oldRoute.Intent.Expectations,e=>e.Target.Field=="customer_address");
        var ownerLock=new SqlWriteScopeKey(SqlWriteEntity.Object,13,SqlWriteScopeRole.Membership);
        Assert.Contains(edit.PrepareScope(edit.Intent).Requests,e=>e.Key==ownerLock && e.Mode==SqlWriteLockMode.Shared);
        Assert.DoesNotContain(oldRoute.PrepareScope(oldRoute.Intent).Requests,e=>e.Key==ownerLock);
        foreach(var wrong in new[]{card with {Epoch=Guid.NewGuid()},card with {Address=false},card with {MainId=20},
            card with {ObjectId=99},card with {AgreementId=21},card with {MainNumber="M "},
            card with {RowVersion=null},card with {RowVersion="00000000000000AC"}})
            Assert.Throws<SqlWriteDependencyException>(()=>Make(signer,wrong));
        Assert.False(SqlKsCustomerSignerCommand.MatchesCard(null,card));Assert.False(SqlKsCustomerSignerCommand.MatchesCard(signer,null));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(signer with {AnnexNumber=" "},card));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(signer,card,before));
        if(field!=SqlKsCustomerSignerCommand.Field.Name)
            Assert.Throws<SqlWriteDependencyException>(()=>Make(signer with {Organization=null,Position=null},card));
        var spaces=Assert.Single(Make(signer,card,before+" ").Intent.Changes);
        Assert.Equal(before,spaces.Expected.Value);Assert.Equal(before+" ",spaces.Desired.Value);
        Assert.Throws<SqlWriteDependencyException>(()=>Make(signer,card,new string('X',256)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(edit.Intent,[new(change.Target,change.Expected,change.Desired)]));
        // A receipt on its own cannot restore the baseline; the writer must witness the new version.
        Assert.False(edit.MatchesCardReadback(session,ack,signer,card));
        Assert.Throws<InvalidOperationException>(()=>edit.CreateInverse(session,ack,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>edit.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var terminal=signer.With(field,"После ") with {LegalVersion="00000000000000AC"};
        var reread=card with {RowVersion=terminal.LegalVersion};
        typeof(SqlKsCustomerSignerCommand).GetField("witnessed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .SetValue(edit,terminal);
        Assert.True(edit.MatchesCardReadback(session,ack,terminal,reread));
        Assert.False(edit.MatchesCardReadback(session,ack,terminal,card));
        Assert.False(edit.MatchesCardReadback(session,ack,terminal,null)); // signed/lost legal scope
        Assert.False(edit.MatchesCardReadback(session,ack,terminal,reread with {Subject="Адрес"}));
        Assert.False(edit.MatchesCardReadback(Guid.NewGuid(),ack,terminal,reread));
        var undo=edit.CreateInverse(session,ack,Guid.NewGuid());
        var inverse=Assert.Single(undo.Intent.Changes);
        Assert.Equal(change.Target,inverse.Target);Assert.Equal(change.Desired,inverse.Expected);Assert.Equal(change.Expected,inverse.Desired);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="customer_address" && (string?)e.Expected.Value=="Адрес ");
    }

    [Fact]
    public void CardWiresAllThreeActualEditorsToOneValidatedSaveAndNoRetryOnRecovery()
    {
        var markup=AppResourceSource.ReadSource("AgreementCardView.xaml");
        var page=AppResourceSource.ReadSource("AgreementCardView.xaml.cs");
        var editor=AppResourceSource.ReadSource("AgreementCardView.OwnedLegalCreate.cs");
        foreach(var (box,field) in new[]{("CustOrgBox","Organization"),("CustPostBox","Position"),("CustNameBox","Name")})
        {
            Assert.Contains($"x:Name=\"{box}\" TextChanged=\"AddressEditor_Changed\"",markup);
            Assert.Contains($"({box},SqlKsCustomerSignerCommand.Field.{field})",page);
        }
        Assert.Contains("CustomerSignerEditor.ApplyLimit(box, editable?.OwnedSigner?.Get(field))",page);
        Assert.Contains("CustomerSignerEditor.ApplyLimit(box, value)",AppResourceSource.ReadSource("KsRequisitesWindow.xaml.cs"));
        Assert.Contains("ChangedSignerEditors(snapshot)",editor);
        Assert.Contains("signerChanges.Length>1",editor);
        Assert.Contains("CreateCardSigner(nonce,native,legalGuard,signerChanges[0].Field,signerChanges[0].Box.Text",editor);
        Assert.Contains("ExecutePrepared(_connection,c)",editor);
        Assert.Contains("ReconcileOwnedSchema32(_connection,nonce,command.Intent)",editor);
        Assert.Contains("signer.MatchesCardReadback",editor);
    }
}
