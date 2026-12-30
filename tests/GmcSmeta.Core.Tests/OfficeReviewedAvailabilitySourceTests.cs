namespace GmcSmeta.Core.Tests;

// Source-order guards, not a claim of live SQL acceptance. The production
// office CLI is identity/approval-pinned and must never be invoked by unit tests.
public sealed class OfficeReviewedAvailabilitySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"tools","runtime-setup")))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,file)).Replace("\r\n","\n");
    }

    private const string Office="tools/runtime-setup/GmcSmeta.RuntimeSetup/RuntimeOfficeProtocolApply.cs";
    private const string Status="src/GmcSmeta.Core/Db/SqlRuntimeOptionalAdapterStatus.cs";

    private static void Ordered(string text,params string[] fragments)
    {
        var offset=0;
        foreach(var fragment in fragments)
        {
            var next=text.IndexOf(fragment,offset,StringComparison.Ordinal);
            Assert.True(next>=0,"Missing or out-of-order office proof: "+fragment);
            offset=next+fragment.Length;
        }
    }

    [Fact]
    public void ReviewedAvailabilityUsesExplicitOptInsAndDoesNotBroadenTheDefaultInstallOrLauncher()
    {
        var source=Source(Office);
        Ordered(source,"ReviewedOldKinds.Length==11","PrepareReviewedOldKinds(","RequireReviewedOldKinds(conn,tx);");
        var availability=source[source.IndexOf("ReviewedAvailabilityKinds=[",StringComparison.Ordinal)..
            source.IndexOf("private static void Need",StringComparison.Ordinal)];
        Ordered(availability,"SqlAccessListIssueCommand.FixtureKind,SqlServerProcurement.OwnedFirstReceipt.FixtureKind",
            "SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind,SqlServerShipments.OwnedShipmentAddRows.FixtureKind",
            "DRAFT_REMOVAL_NOT_ADMITTED","tx.Save(savepoint)",
            "EnableAccessListIssue(conn,tx,target,deployment,epoch)",
            "EnableFirstReceipt(conn,tx,target,deployment,epoch)",
            "EnableShipmentDraftRemoval(conn,tx,target,deployment,epoch)",
            "EnableShipmentDraftAddition(conn,tx,target,deployment,epoch)");
        // No office-level duplicate SQL writer or registry insertion.
        Assert.DoesNotContain("INSERT dbo.gmc_write_adapters",availability);
        Assert.DoesNotContain("UPDATE dbo.gmc_write_adapters",availability);
        Assert.DoesNotContain("PrepareReviewedAvailability",Source("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs"));
        Assert.DoesNotContain("EnableFirstReceipt",Source("tools/runtime-setup/Launch-S01Application.ps1"));
        Assert.DoesNotContain("EnableAccessListIssue",Source("tools/runtime-setup/Launch-S01Application.ps1"));
    }

    [Fact]
    public void OfficeOptionalRefusalRequiresKnownPreflightCommittableStateAndVerifiedAbsence()
    {
        var source=Source(Office);
        var method=source[source.IndexOf("private static AvailabilityDecision[] PrepareReviewedAvailability",StringComparison.Ordinal)..
            source.IndexOf("private static void Need",StringComparison.Ordinal)];
        Ordered(method,"Inspect(conn,tx,target,deployment,epoch,capabilities)",
            "Status:\"MISSING\",Reason:\"ADAPTER_ROW_MISSING\"",
            "tx.Save(savepoint)","catch(Exception error) when(ReviewedAvailabilityRefusal(kind,error) is not null)",
            "XACT_STATE()=1 AND @@TRANCOUNT=1","if(!Equals(state.ExecuteScalar(),1))throw;",
            "tx.Rollback(savepoint)","Inspect(conn,tx,target,deployment,epoch,[capability]).Single()",
            "Status:\"MISSING\",Reason:\"ADAPTER_ROW_MISSING\",TypedAdapterRegistered:true",
            "RequireReviewedAvailability(conn,tx,target,deployment,epoch,contractVersion,decisions)");
        Assert.DoesNotContain("SET XACT_ABORT OFF",method);
        Assert.DoesNotContain("tx.Commit(",method);
        Assert.DoesNotContain("Task.Run",method);

        var refusal=source[source.IndexOf("private static string? ReviewedAvailabilityRefusal",StringComparison.Ordinal)..
            source.IndexOf("private static string[] AvailabilityKindsForContractVersion",StringComparison.Ordinal)];
        Assert.Contains("error.GetType()==typeof(InvalidOperationException)",refusal);
        Assert.Contains("error is SqlException {Number:51006}",refusal);
        Assert.Contains("return null;",refusal);
        Assert.DoesNotContain("SqlWriteConflictException",refusal);
    }

    [Fact]
    public void NewLetterIsOnlyAReviewedOptionalFreshGuidGenerationCapability()
    {
        var source=Source(Office);
        Ordered(source,"AvailabilityKindsForContractVersion(int contractVersion)",
            "SqlRuntimeSecurity.LegacyContractVersion=>ReviewedAvailabilityKinds",
            "SqlRuntimeSecurity.GuidContractVersion=>[..ReviewedAvailabilityKinds,SqlServerLetters.DraftCreateCommand.FixtureKind]",
            "HasExactInstallation(conn,tx,deployment,epoch,contractVersion)",
            "AvailabilityKindsForContractVersion(contractVersion)",
            "Explicit approved fresh office reader generation was not verified.",
            "SqlServerLetters.DraftCreateCommand.FixtureKind when contractVersion==SqlRuntimeSecurity.GuidContractVersion",
            "EnableLetterDraftCreation(conn,tx,target,deployment,epoch)");
        Assert.Contains("LETTER_NATIVE_OWNER_RANGES_NOT_VERIFIED",source);
        Assert.Contains("LETTER_LEGAL_FILE_RANGE_NOT_PREPARABLE",source);
        Assert.Contains("PrepareReviewedAvailability(conn,tx,target,c.Deployment,epoch,c.ContractVersion)",source);
        Assert.Contains("RequireReviewedAvailability(conn,tx,target,c.Deployment,Guid.ParseExact(c.Epoch,\"N\"),c.ContractVersion,availability)",source);
        Assert.DoesNotContain("EnableLetterDraftCreation",Source("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs"));
        Assert.DoesNotContain("EnableLetterDraftCreation",Source("tools/runtime-setup/Launch-S01Application.ps1"));

        var inspection=Source("tools/runtime-setup/GmcSmeta.RuntimeSetup/RuntimeOfficeProtocolSetup.cs");
        Assert.Contains("EXISTS(SELECT 1 FROM dbo.gmc_write_operations)",inspection);
        Assert.Contains("INSTALLED_V1_WITH_DURABLE_RECEIPTS_FRESH_V2_ONLY",inspection);
        Assert.Contains("INSTALLED_V1_FRESH_V2_ONLY",inspection);
        Assert.Contains("InPlaceGuidUpgradeSupported=false",inspection);
        Assert.Contains("RuntimeStartupVerified=false,ApplyExecuted=false",inspection);
    }

    [Fact]
    public void OfficeRetainsTheOriginalSingleCommitAndReportsVerifiedMetadataNotFunctionalAcceptance()
    {
        var source=Source(Office);
        Ordered(source,"SqlRuntimeInstaller.Install(conn,tx,target",
            "var copyUndoSchema=PrepareReviewedOldKinds(conn,tx,target",
            "availability=PrepareReviewedAvailability(conn,tx,target",
            "RequireReviewedOldKinds(conn,tx);",
            "PRECOMMIT_OPTIONAL_CAPABILITY",
            "RuntimeOfficeAccessSetup.ProvisionApproved(conn,tx,role)",
            "MigrationFingerprint.RequireSame(before",
            "Unexpected nonempty office journal.",
            "commitAttempted=true;tx.Commit();committed=true;",
            "RequireReviewedOldKinds(conn,tx);",
            "RequireReviewedAvailability(conn,tx,target,c.Deployment",
            "COMMITTED_OPTIONAL_CAPABILITY",
            "COMMITTED_EXACT_PROTOCOL_AND_ROLE_VERIFIED");
        Assert.Contains("Status=availability.Enabled?\"READY_METADATA_ONLY\":\"NOT_ENABLED\"",source);
        Assert.Contains("UNKNOWN_COMMIT_REQUIRES_INSPECTION_NO_RETRY",source);

        var status=Source(Status);
        var inspect=status[status.IndexOf("internal static Entry[] Inspect(",StringComparison.Ordinal)..
            status.IndexOf("internal static void BindAdapterProbe",StringComparison.Ordinal)];
        Assert.DoesNotContain("tx.Commit",inspect);
        Assert.Contains("target.RequireIdentity(conn, tx)",inspect);
        Assert.Contains("SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn, tx, deployment, epoch)",inspect);
        Assert.Contains("OwnedFirstReceipt.ReviewedShape",inspect);
    }
}
