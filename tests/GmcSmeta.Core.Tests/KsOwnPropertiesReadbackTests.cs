using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsOwnPropertiesReadbackTests
{
    private static SqlActChargeOriginal Pnr(SqlActChargeOriginal.Scope scope,long id=51,double amount=7)
    {
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlActChargeOriginal)ctor.Invoke([scope,id,SqlActChargeField.Pnr,SqlWriteValue.From(amount),true,
            Array.Empty<SqlWriteValue>(),null,null]);
    }

    private static SqlWriteReceipt Receipt(SqlActPropertiesCommand c)=>
        new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnOrdinaryPropertiesReuseExactOwnerAndAllNativeFields(bool structural)
    {
        var date=new DateTime(2026,1,1);
        var h=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",
            date,date,date,"sum","main",null,"7",null,false);
        var native=new SqlActPropertiesCommand.Native(h,51,"ДС-1","2026-01-01","старое ");
        var doc=new SqlServerKsContractScope.Document(41,7,"main","X","Договор",null,"",20m,"","sum");
        var act=new SqlServerActs.ActInfo(51,"1",date,date,date,false,2,50m,ContractId:41);
        var legal=new SqlServerKsContractScope.Scope(41,"X",[doc],[act]) {LegalAgreementId=31,
            Storage=new(null,null,null)};
        var basis=new SqlActPropertiesCommand.Original(native,legal,"legal") {
            LegalNativeGraph=new("owners","","native peers"),SelectedLines="native lines"};
        var changedDate=structural ? date.AddDays(1) : date;
        var edit=new SqlServerActs.ActDraftEdit(structural ? "2" : "1",changedDate,date,changedDate,
            3m,5m,7m,false,"ДС-2","2026-01-02","точный текст ");
        var owner=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlActPropertiesCommand Prepare(SqlActPropertiesCommand.Original original)=>
            SqlActPropertiesCommand.CreateOwnedSchema32(nonce,original,edit,Guid.NewGuid(),owner);
        var command=Prepare(basis); var own=Receipt(command);
        Assert.Equal(structural,command.IsStructural);
        Assert.Equal(7,own.Changes.Count);
        var expected=h with {ActNumber=edit.Number,Date=edit.Date,From=edit.PeriodFrom,To=edit.PeriodTo};
        var fresh=native with {Identity=expected,DsNo=edit.DsNo,DsDate=edit.DsDate,DsExtra=edit.DsExtra};
        var charge=Pnr(expected,amount:99d); // independent peer charge does not rewrite our properties
        bool? Match(SqlActPropertiesCommand.Native? observed,IReadOnlyCollection<SqlActChargeOriginal>? charges=null,
            SqlWriteReceipt? evidence=null)=>command.MatchPlainPropertiesReadback(41,51,evidence??own,observed,charges??[charge]);
        Assert.True(Match(fresh));
        Assert.False(Match(fresh with {DsNo="ДС-3"}));
        Assert.False(Match(fresh with {DsDate="2026-01-03"}));
        Assert.False(Match(fresh with {DsExtra=fresh.DsExtra.TrimEnd()})); // native text, not display
        Assert.Null(Match(null));
        Assert.Null(Match(fresh,[]));
        Assert.Null(Match(fresh,[Pnr(expected,id:52)]));
        Assert.Null(Match(fresh with {ActId=52}));
        Assert.Null(Match(fresh,evidence:Receipt(Prepare(basis))));
        Assert.Null(command.MatchPlainPropertiesReadback(42,51,own,fresh,[charge]));
        foreach(var identity in new[]{expected with {Epoch=Guid.NewGuid()},expected with {ObjectId=8},
            expected with {AgreementId=32},expected with {AgreementVersion="0000000000000002"},
            expected with {ContractId=42},expected with {BaseContractId=40,DocumentKind="dop"},
            expected with {Signed=true},expected with {ManualTotalCents=123},expected with {ExplicitGroup="КС-3"},
            expected with {Date=expected.Date.AddDays(1)}})
            Assert.Null(Match(fresh with {Identity=identity},[Pnr(identity)]));
        var financial=Pnr(expected);
        typeof(SqlActChargeOriginal).GetProperty("SpecialFinancialCharge",BindingFlags.Instance|BindingFlags.NonPublic)!
            .SetValue(financial,true);
        Assert.Null(Match(fresh,[financial]));
        var linked=Prepare(basis with {Scope=legal with {Documents=[doc,doc with {Id=42,Kind="dop",BaseContractId=41}]}});
        Assert.Null(linked.MatchPlainPropertiesReadback(41,51,Receipt(linked),fresh,[charge]));
        var stored=Prepare(basis with {Scope=legal with {Storage=new(null,null,"initial")}});
        Assert.Null(stored.MatchPlainPropertiesReadback(41,51,Receipt(stored),fresh,[charge]));

        if(structural)
            Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(owner,
                new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid()));
        else
        {
            var undo=command.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
            Assert.True(undo.MatchPlainPropertiesReadback(41,51,Receipt(undo),native,[Pnr(h)]));
            Assert.False(undo.MatchPlainPropertiesReadback(41,51,Receipt(undo),fresh,[charge]));
            Assert.Null(undo.MatchPlainPropertiesReadback(41,51,own,native,[Pnr(h)]));
            var redo=undo.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
            Assert.True(redo.MatchPlainPropertiesReadback(41,51,Receipt(redo),fresh,[charge]));
        }
    }
}
