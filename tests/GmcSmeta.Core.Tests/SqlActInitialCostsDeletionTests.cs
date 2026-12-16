using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActInitialCostsDeletionTests
{
    [Fact]
    public void ReusesDisplayedProjectionAndLocksOnlyTheReviewedMetadataThroughReceipt()
    {
        var ui=Source("src/GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("SqlActLifecycleCommand.CaptureInitialCostsDeletionEvidence",ui);
        var adapter=Source("src/GmcSmeta.Core/Db/SqlActLifecycleCommand.cs");
        var expected=adapter.IndexOf("RequireInitialCostsDeletionStorage(conn,tx,deletion,holdLock:true)",StringComparison.Ordinal);
        var dml=adapter.IndexOf("SqlServerActs.ApplyDelete(",StringComparison.Ordinal);
        var receipt=adapter.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt",dml,StringComparison.Ordinal);
        var terminal=adapter.IndexOf("RequireInitialCostsDeletionStorage(conn,tx,deletion,holdLock:false)",StringComparison.Ordinal);
        Assert.True(expected>=0 && expected<dml && dml<receipt && receipt<terminal);
    }

    [Theory]
    [InlineData("ordinary",true)]
    [InlineData("missing marker",false)]
    [InlineData("physical NULL deductions",false)]
    [InlineData("physical empty opening",false)]
    [InlineData("same amount different bytes",false)]
    [InlineData("wrong owner",false)]
    [InlineData("signed peer",true)]
    [InlineData("signed target",false)]
    [InlineData("second signed peer",true)]
    [InlineData("signed aggregate overflow",false)]
    [InlineData("signed header overflow",false)]
    [InlineData("adjusted signed peer",false)]
    [InlineData("annex",false)]
    [InlineData("saved order",false)]
    public void InitialCostsOnlyUsesExactLiveStorageAndLegalScope(string scenario,bool admitted)
    {
        const long agreement=31, contract=41, act=51;
        const string raw="""{"Year":2026,"StartNet":125.51,"YearNet":50.10}""";
        var date=new DateTime(2026,1,1);
        var selected=new SqlServerActs.ActInfo(act,"1",date,date,date,false,1,100m,contract);
        var documents=new SqlServerKsContractScope.Document[] { new(contract,7,"main","X","",null,"",20m,"") };
        var scope=new SqlServerKsContractScope.Scope(contract,"X",documents,[selected])
        {
            LegalAgreementId=agreement,
            InitialCosts=new Ks3InitialCosts(2026,125.51m,50.10m),
            Storage=new(null,null,raw)
        };
        var initial=SqlServerKsInitialCosts.Key(agreement);
        var keys=new Dictionary<string,string?> { [initial]=raw };
        switch(scenario)
        {
            case "missing marker": keys.Clear(); break;
            case "physical NULL deductions": keys[SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement)]=null; break;
            case "physical empty opening": keys[SqlServerKsContractScope.OpeningKey(7,"X")]=""; break;
            case "same amount different bytes": keys[initial]=raw+" "; break;
            case "wrong owner": scope=scope with { LegalAgreementId=99 }; break;
            case "signed peer": scope=scope with { Acts=[selected,selected with { Id=52,Signed=true }] }; break;
            case "signed target": scope=scope with { Acts=[selected with { Signed=true }] }; break;
            case "second signed peer": scope=scope with { Acts=[selected,selected with { Id=52,Signed=true },selected with { Id=53,Signed=true }] }; break;
            case "signed aggregate overflow":
                scope=scope with { Acts=[selected,selected with { Id=52,Signed=true,Lines=4096 },
                    selected with { Id=53,Signed=true,Lines=1 }] };
                break;
            case "signed header overflow":
                scope=scope with { Acts=[selected,..Enumerable.Range(52,129)
                    .Select(id=>selected with { Id=id,Signed=true,Lines=0 })] };
                break;
            case "adjusted signed peer": scope=scope with { Acts=[selected,selected with { Id=52,Signed=true,GrossAdjustmentCents=1 }] }; break;
            case "annex": scope=scope with { Documents=[documents[0],documents[0] with { Id=42,Kind="dop" }] }; break;
            case "saved order": scope=scope with { Storage=new(null,"{}",raw) }; break;
        }
        var exact=SqlActChargeOriginal.ExtraFinancialStorageFingerprint(keys);
        void Admit()=>SqlActLifecycleCommand.RequireInitialCostsDeletionScope(scope,agreement,contract,act,exact);
        if(admitted) Admit();
        else Assert.Throws<SqlWriteDependencyException>(Admit);
    }

    [Theory]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public void OrdinaryLinkedDopRetainsTheExactMainAndItsSignedHistory(bool wrongBase,bool admitted)
    {
        const string raw="""{"Year":2026,"StartNet":125.51,"YearNet":50.10}""";
        var date=new DateTime(2026,1,1);
        var selected=new SqlServerActs.ActInfo(51,"2",date,date,date,false,1,100m,42);
        var documents=new SqlServerKsContractScope.Document[]
        {
            new(41,7,"main","MAIN","",null,"",20m,"","sum"),
            new(42,7,"dop","DOP","",wrongBase?43:41,"",20m,"","sum")
        };
        var scope=new SqlServerKsContractScope.Scope(42,"MAIN",documents,
            [selected,selected with { Id=52,ContractId=41,Signed=true }])
        {
            LegalAgreementId=31,
            InitialCosts=new Ks3InitialCosts(2026,125.51m,50.10m),
            Storage=new(null,null,raw)
        };
        var exact=SqlActChargeOriginal.ExtraFinancialStorageFingerprint(
            new Dictionary<string,string?> { [SqlServerKsInitialCosts.Key(31)]=raw });
        void Admit()=>SqlActLifecycleCommand.RequireInitialCostsDeletionScope(scope,31,42,51,exact);
        if(admitted) Admit();
        else Assert.Throws<SqlWriteDependencyException>(Admit);
    }

    [Fact]
    public void LinkedSignatureKeepsBroadReviewedGraphButNeverDowngradesAnExactAcceptedWitness()
    {
        var signature=Source("src/GmcSmeta.Core/Db/SqlActSignatureCommand.cs");
        var capture=signature.IndexOf("string? linkedOrdinaryInitialEvidence=null",StringComparison.Ordinal);
        var fallback=signature.IndexOf("catch(SqlWriteDependencyException) { /* Keep the established linked signature proof. */ }",
            capture,StringComparison.Ordinal);
        var apply=signature.IndexOf("private SqlWriteReceipt ApplyCore",fallback,StringComparison.Ordinal);
        var pre=signature.IndexOf("reviewedExact!=current.LinkedOrdinaryInitialEvidence",apply,StringComparison.Ordinal);
        var dml=signature.IndexOf("SqlServerActs.ApplySignature",pre,StringComparison.Ordinal);
        var journal=signature.IndexOf("SqlWriteReceiptStore.Record",dml,StringComparison.Ordinal);
        var terminal=signature.IndexOf("exact!=SqlActLifecycleCommand.ReadLinkedOrdinaryInitialEvidence",journal,StringComparison.Ordinal);
        Assert.True(capture>=0 && fallback>capture && apply>fallback && pre>apply && dml>pre && journal>dml && terminal>journal);
        Assert.Contains("!SqlServerKsContractScope.MatchesGroupWrite(linked,currentLegal)",signature);
        Assert.Contains("RequireLinkedSignatureAfter(conn,tx,linked,h,after,desired,expected.Discount)",signature);
        Assert.DoesNotContain("catch(SqlWriteDependencyException)",signature[apply..terminal]);
        var lifecycle=Source("src/GmcSmeta.Core/Db/SqlActLifecycleCommand.cs");
        Assert.Contains("original.LinkedOrdinaryInitialEvidence is null ||",lifecycle);
        Assert.Contains("!IsOrdinaryInitialOwnerScope(scope,contractId)",lifecycle);
    }

    private static string Source(string file)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,file));
    }
}
