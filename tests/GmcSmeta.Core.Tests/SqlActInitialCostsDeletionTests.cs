using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActInitialCostsDeletionTests
{
    [Fact]
    public void EmptyFinancialSnapshotIsDistinctFromMissingEvidenceAndFromANullValuedKey()
    {
        using var table = new System.Data.DataTable();
        table.Columns.Add("key", typeof(string));
        table.Columns.Add("value", typeof(string));
        using var empty = table.CreateDataReader();
        var absent = SqlServerKsContractScope.ReadStorageValues(empty, default);
        Assert.Empty(absent);
        Assert.Null(SqlActChargeOriginal.ExtraFinancialStorageFingerprint(absent));

        table.Rows.Add(SqlServerKsInitialCosts.Key(31), DBNull.Value);
        using var populated = table.CreateDataReader();
        var present = SqlServerKsContractScope.ReadStorageValues(populated, default);
        Assert.NotNull(SqlActChargeOriginal.ExtraFinancialStorageFingerprint(present));

        var signature = Source("src/GmcSmeta.Core/Db/SqlActSignatureCommand.cs");
        Assert.Contains("if(header.ExtraFinancialStorageValues is null)", signature);
        Assert.DoesNotContain("if(header.ExtraFinancialStorageDigest is null)", signature);
    }

    [Fact]
    public void OptionalProjectionKeepsNullRowsAbsenceAndPhysicalKeySpelling()
    {
        var optional=SqlServerKsExplicitGroups.OptionalDeductionsKey(31).ToUpperInvariant();
        var before=new Dictionary<string,string?> {
            [SqlServerKsInitialCosts.Key(31)]=null,[optional]="[51,52]",["ks3_opening:7:X"]="raw opening" };
        var after=SqlActLifecycleCommand.ProjectOptionalStorage(before,31,"[52]");
        Assert.Equal(3,after.Count);
        Assert.Null(after[SqlServerKsInitialCosts.Key(31)]);
        Assert.Equal("raw opening",after["ks3_opening:7:X"]);
        Assert.Equal("[52]",after[optional]);
        Assert.Equal("[51,52]",before[optional]);
        Assert.False(after.ContainsKey(SqlServerKsExplicitGroups.OrderKey(31)));
        Assert.NotEqual(SqlActChargeOriginal.ExtraFinancialStorageFingerprint(before),
            SqlActChargeOriginal.ExtraFinancialStorageFingerprint(after));
    }

    [Fact]
    public void ReusesDisplayedProjectionAndLocksOnlyTheReviewedMetadataThroughReceipt()
    {
        var ui=Source("src/GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("SqlActLifecycleCommand.CaptureLinkedDeletionEvidence",ui);
        var adapter=Source("src/GmcSmeta.Core/Db/SqlActLifecycleCommand.cs");
        var expected=adapter.IndexOf("RequireDeletionStorage(conn,tx,deletion,holdLock:true)",StringComparison.Ordinal);
        var dml=adapter.IndexOf("SqlServerActs.ApplyDelete(",StringComparison.Ordinal);
        var receipt=adapter.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt",dml,StringComparison.Ordinal);
        var terminal=adapter.IndexOf("RequireDeletionStorage(conn,tx,deletion,holdLock:false)",StringComparison.Ordinal);
        Assert.True(expected>=0 && expected<dml && dml<receipt && receipt<terminal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R4CreationChangesOnlyTheOptionalLedgerAndPreservesAllOtherStorage(bool mark)
    {
        var before=new SqlServerKsContractScope.GroupStorage("ledger", "order", "initial")
            { Opening="opening",OptionalDeductions="[7,3]" };
        var after=SqlActLifecycleCommand.ProjectCreationStorage(before,new HashSet<long>{7,3},11,mark);
        Assert.Equal(before.Ledger,after.Ledger);
        Assert.Equal(before.Order,after.Order);
        Assert.Equal(before.Initial,after.Initial);
        Assert.Equal(before.Opening,after.Opening);
        Assert.Equal(mark ? "[3,7,11]" : "[7,3]",after.OptionalDeductions);
        if(!mark) Assert.Same(before,after);
    }

    [Theory]
    [InlineData("",false)]
    [InlineData("dns",true)]
    [InlineData("r4",true)]
    [InlineData("custom",true)]
    public void OptionalDeletionUsesExistingPlanAndPreservesPeersForEveryForm(string form,bool adjusted)
    {
        var date=new DateTime(2026,1,1);
        var target=new SqlServerActs.ActInfo(51,"1",date,date,date,false,1,100m,41,
            GrossAdjustmentCents:adjusted?137:0);
        var peer=target with { Id=52,Signed=true };
        var scope=new SqlServerKsContractScope.Scope(41,"X",[new(41,7,"main","X","",null,form,20m,"")],[target,peer])
        {
            LegalAgreementId=31,Storage=new(null,null,"initial") { Opening="opening",OptionalDeductions="[51,52]" },
            OptionalDeductionsActIds=new HashSet<long>{51,52}
        };
        var plan=SqlServerKsExplicitGroups.PlanDraftDeletion(scope,41,51);
        Assert.False(plan.RemoveMembership);
        Assert.Null(plan.LedgerJson);
        Assert.False(plan.OrderAfter(51).Changed);
        Assert.Equal("[52]",SqlActLifecycleCommand.OptionalAfterDeletion(scope,51));
        Assert.Same(scope,plan.Before);
        Assert.True(scope.OptionalDeductionsActIds.SetEquals(new long[]{51,52}));
        Assert.Throws<InvalidOperationException>(()=>SqlServerKsExplicitGroups.PlanDraftDeletion(scope,41,52));
    }

    [Fact]
    public void LinkedSignatureAndDeletionUseOneCompleteNativeWitnessBeforeAndAfterJournal()
    {
        var signature=Source("src/GmcSmeta.Core/Db/SqlActSignatureCommand.cs");
        var apply=signature.IndexOf("private SqlWriteReceipt ApplyCore",StringComparison.Ordinal);
        var pre=signature.IndexOf("original.LegalNativeGraph!=current.LegalNativeGraph",apply,StringComparison.Ordinal);
        var dml=signature.IndexOf("SqlServerActs.ApplySignature",pre,StringComparison.Ordinal);
        var journal=signature.IndexOf("SqlWriteReceiptStore.Record",dml,StringComparison.Ordinal);
        var terminal=signature.IndexOf("original.LegalNativeGraph!=SqlActChargeCommand.ReadLegalNativeGraph",journal,StringComparison.Ordinal);
        Assert.True(apply>=0 && pre>apply && dml>pre && journal>dml && terminal>journal);
        Assert.Contains("!SqlServerKsContractScope.MatchesGroupWrite(linked,currentLegal)",signature);
        Assert.Contains("RequireLinkedSignatureAfter(conn,tx,linked,h,after,desired,expected.Discount)",signature);
        Assert.DoesNotContain("catch(SqlWriteDependencyException)",signature[apply..terminal]);
        var lifecycle=Source("src/GmcSmeta.Core/Db/SqlActLifecycleCommand.cs");
        Assert.Contains("SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,legal,h.ActId)",lifecycle);
        Assert.DoesNotContain("RequireInitialCostsDeletionScope",lifecycle);
    }

    private static string Source(string file)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,file));
    }
}
