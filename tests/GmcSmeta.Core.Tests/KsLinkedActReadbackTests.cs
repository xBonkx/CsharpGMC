using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsLinkedActReadbackTests
{
    private static SqlActChargeOriginal Header(SqlActChargeOriginal.Scope scope,long id=51)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var h=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(flags).Single().Invoke([
            scope,id,SqlActChargeField.Pnr,SqlWriteValue.From(0d),true,
            new[]{SqlWriteValue.From(0d),SqlWriteValue.From(0d)},null,
            ((long?)BitConverter.DoubleToInt64Bits(20d),(bool?)true)]);
        typeof(SqlActChargeOriginal).GetProperty("ExtraFinancialStorageDigest",flags)!.SetValue(h,"exact opening");
        return h;
    }

    private static (SqlActChargeOriginal.Scope Identity,SqlServerKsContractScope.Scope Legal) Basis(bool signed)
    {
        var date=new DateTime(2026,12,16);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"native version","DS","","2",
            date,date,date,"sum","dop",40,"7","MAIN",signed,ContractDiscount:15d,Discount:10d);
        var main=new SqlServerKsContractScope.Document(40,7,"main","MAIN","main",null,"",20m,"","sum");
        var annex=new SqlServerKsContractScope.Document(41,7,"dop","DS","annex",40,"",20m,"","sum");
        var selected=new SqlServerActs.ActInfo(51,"2",date,date,date,signed,1,900m,ContractId:41,
            Vat:150m,Ks3Net:750m,Materials:1000m,VatRate:20m,DiscountPercent:10m);
        var peer=new SqlServerActs.ActInfo(52,"1",date.AddDays(-1),date.AddDays(-1),date.AddDays(-1),true,1,300m,ContractId:40,
            Vat:50m,Ks3Net:250m,VatRate:20m,Materials:300m);
        var legal=new SqlServerKsContractScope.Scope(41,"MAIN",[main,annex],[selected,peer]) {
            LegalAgreementId=31,Storage=new(null,null,"exact native marker")};
        return (scope,legal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkedSignatureReadbackUsesOwnNativeFlagRateLegalScopeAndEverySignedPeer(bool sign)
    {
        var (h,legal)=Basis(!sign);
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("owners","","exact signed lines","keys","selected header");
        var original=new SqlActSignatureCommand.Original(Header(h),"projection","audit",1,
            NativeLinesDigest:"native lines",ReviewedContentDigest:"reviewed content",SignatureLegalScope:legal){LegalNativeGraph=graph};
        var cmd=SqlActSignatureCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),Guid.NewGuid(),sign);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var plan=cmd.PrepareScope(cmd.Intent);
        var rate=sign?10m:15m;
        var after=SqlActSignatureCommand.ProjectLinkedSignature(legal,51,sign,rate);
        var fresh=original with {Header=Header(h with {Signed=sign,Discount=(double)rate}),SignatureLegalScope=after};
        Assert.True(cmd.MatchLinkedSignatureReadback(41,51,plan,receipt,fresh));
        Assert.Same(legal.Acts[1],after.Acts[1]);
        Assert.False(cmd.MatchLinkedSignatureReadback(41,51,plan,receipt,fresh with {
            SignatureLegalScope=after with {Acts=[after.Acts[0],after.Acts[1] with {Total=301m}]}}));
        Assert.False(cmd.MatchLinkedSignatureReadback(41,51,plan,receipt,fresh with {LegalNativeGraph=graph with {PeerLinesAndHeaders="other"}}));
        Assert.False(cmd.MatchLinkedSignatureReadback(41,51,plan,receipt,fresh with {ReviewedContentDigest="new"}));
        Assert.False(cmd.MatchLinkedSignatureReadback(41,51,plan,receipt,fresh with {SignatureLegalScope=after with {Storage=after.Storage! with {Initial="other"}}}));
        Assert.Null(cmd.MatchLinkedSignatureReadback(41,51,plan,receipt,fresh with {SignatureLegalScope=null}));
        Assert.Null(cmd.MatchLinkedSignatureReadback(41,51,new(plan.Requests.Where(r=>r.Key!=new SqlWriteScopeKey(SqlWriteEntity.Contract,40,SqlWriteScopeRole.State))),receipt,fresh));
    }

    [Fact]
    public void LinkedDsPropertiesCanReuseExactLoadedLegalAuthorityWithoutTouchingSignedPeer()
    {
        var (h,legal)=Basis(false);
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("owners","","exact peers","keys");
        var native=new SqlActPropertiesCommand.Native(h,51,"old","","old extra");
        var original=new SqlActPropertiesCommand.Original(native,legal,"legal"){
            LegalNativeGraph=graph,SelectedLines="native lines"};
        var edit=new SqlServerActs.ActDraftEdit(h.ActNumber,h.Date,h.From,h.To,0,0,0,false,"new","","new extra");
        var cmd=SqlActPropertiesCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),original,edit,Guid.NewGuid(),Guid.NewGuid());
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var authority=new SqlActSignatureCommand.Original(Header(h),"projection","audit",1,
            NativeLinesDigest:"native lines",ReviewedContentDigest:"reviewed content",SignatureLegalScope:legal)
        {LegalNativeGraph=graph with {SelectedHeader="native DS changed"}};
        var actual=native with {DsNo=edit.DsNo,DsExtra=edit.DsExtra};
        Assert.True(cmd.MatchLinkedPropertiesReadback(41,51,receipt,actual,authority));
        Assert.False(cmd.MatchLinkedPropertiesReadback(41,51,receipt,actual with {DsExtra="other"},authority));
        Assert.Null(cmd.MatchLinkedPropertiesReadback(41,51,receipt,actual,authority with {LegalNativeGraph=null}));
        // DS text can preserve a later independent peer edit; don't call it
        // a mismatch of our own DS receipt or skip the old fallback.
        Assert.Null(cmd.MatchLinkedPropertiesReadback(41,51,receipt,actual,authority with {
            SignatureLegalScope=legal with {Acts=[legal.Acts[0],legal.Acts[1] with {Total=301m}]}}));
    }
}
