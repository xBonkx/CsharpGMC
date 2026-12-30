using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Explicit separately authorized office cutover only. No account creation,
// forced eviction, automatic retry, legacy fallback or application launch.
internal static class RuntimeOfficeProtocolApply
{
    internal sealed record Artifact(string Path,string Sha256);
    internal sealed record Configuration(string ConnectionString,string Server,string Database,Guid DatabaseGuid,
        string AdministratorLogin,string ApprovedPrincipal,string ApprovedPrincipalSid,string Deployment,string Epoch,int ContractVersion,
        string InstallerCommit,string CandidateSourceCommit,string InitialQaSourceCommit,string EvidenceDirectory,string BackupPath,string RollbackBackupPath,
        Artifact RestoreManifest,Artifact BaseFingerprint,Artifact FinanceParity,Artifact FinalRunPlan,Artifact FinalSummary,
        Artifact FinalSourcePin,Artifact FinalBuildEvidence,Artifact HistoricalEvidence,Artifact FamilyEvidence,
        Artifact QaTargetApproval,Artifact QaInstallation,Artifact InstallPostproof,Artifact OriginalQaBuildEvidence,
        Artifact OriginalQaParity,Artifact InstalledStoragePrepPatch,
        Artifact? OriginalHistoricalEvidence=null,Artifact? CurrentNativeRebind=null,Artifact? BaseRefreeze=null,Artifact? HistoricalRebindProof=null,
        bool PrepareLegacyStorage=false,bool ApproveOfficeProtocolApply=false,bool ConfirmAllLegacyClientsClosedAndWillNotResume=false,
        bool ApproveQaRuntimeParityOnly=false,bool ApproveGuestAcceptancePending=false);
    private sealed record Proof(Guid Family,Guid BackupSet,string BackupSha,IReadOnlyList<MigrationFingerprint.Table> Tables,
        Dictionary<string,MigrationFingerprint.Digest> Originals);
    // Exact 11 former user-facing optional capabilities rehearsed on the
    // restored schema32 copy. Their required metadata remains unchanged;
    // additional independently accepted capabilities are reviewed separately.
    private static readonly string[] ReviewedOldKinds=[
        SqlKpCopyCommand.FixtureKind,SqlServerRateTransfer.OwnedCommand.FixtureKind,SqlAreaBySystemCommand.FixtureKind,
        SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind,SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind,
        SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind,SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind,
        SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind,SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind,
        SqlCarActiveCommand.PersonFixtureKind,SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind];

    private static void RequireReviewedOldKinds(SqlConnection conn,SqlTransaction tx)
    {
        Need(ReviewedOldKinds.Length==11 && ReviewedOldKinds.Distinct(StringComparer.Ordinal).Count()==11,
            "Exact reviewed old capability set changed.");
        foreach(var kind in ReviewedOldKinds)
        {
            var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(k=>k.Kind==kind);
            using var cmd=new SqlCommand { Connection=conn,Transaction=tx,CommandTimeout=5 };
            SqlRuntimeOptionalAdapterStatus.BindAdapterProbe(cmd,capability);
            Need(Equals(cmd.ExecuteScalar(),1),"Required reviewed old capability not verified: "+kind);
        }
    }

    // All callbacks reuse the existing held administrative transaction and
    // native proof. The outer office operation already froze the source,
    // verified a rollback backup and owns the only COMMIT. Reacquiring the
    // same transaction-owned protocol barrier is intentional and safe.
    private static bool PrepareReviewedOldKinds(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)
    {
        _=SqlRuntimeObjectCreateUpgrade.EnableKpCopy(conn,tx,target,deployment,epoch,out var copyUndoSchema);
        _=SqlRuntimeObjectCreateUpgrade.EnableRateTransfer(conn,tx,target,deployment,epoch);
        _=SqlRuntimeObjectCreateUpgrade.EnableAreaBySystem(conn,tx,target,deployment,epoch);
        _=SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn,tx,target,deployment,epoch,SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind);
        _=SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn,tx,target,deployment,epoch,SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind);
        _=SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn,tx,target,deployment,epoch,SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind);
        _=SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn,tx,target,deployment,epoch,SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind);
        _=SqlRuntimeObjectCreateUpgrade.EnableEmptyDopTrash(conn,tx,target,deployment,epoch);
        _=SqlRuntimeObjectCreateUpgrade.EnablePersonActive(conn,tx,target,deployment,epoch);
        // Same reviewed administrative range preparation as the CLI: capture
        // every current table (including installed runtime metadata) before
        // creating the three indexes, then compare before activating trash.
        List<MigrationFingerprint.Table>? rangeOriginals=null;
        Dictionary<string,MigrationFingerprint.Digest>? rangeBefore=null;
        _=SqlRuntimeObjectCreateUpgrade.PrepareEmptyObjectTrashRanges(conn,tx,target,deployment,epoch,()=>
        {
            rangeOriginals=MigrationFingerprint.Describe(conn,tx);
            rangeBefore=MigrationFingerprint.Read(conn,rangeOriginals,transaction:tx);
        });
        if(rangeOriginals is null || rangeBefore is null)throw new InvalidOperationException("Missing empty folder range fingerprint.");
        MigrationFingerprint.RequireSame(rangeBefore,MigrationFingerprint.Read(conn,rangeOriginals,transaction:tx),
            "office empty folder range preparation before activation");
        _=SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn,tx,target,deployment,epoch,SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind);
        RequireReviewedOldKinds(conn,tx);
        return copyUndoSchema;
    }

    // A2061 list issue, A2039 first independent receipt, A2060 selected-only
    // draft composition. This is the explicit approved office cutover only:
    // neither the default runtime installer nor the ordinary launcher adds them.
    // A2064 new draft belongs only to a freshly installed, explicitly approved
    // GUID reader generation; this is not an upgrade of an installed v1 journal.
    private static readonly string[] ReviewedAvailabilityKinds=[
        SqlAccessListIssueCommand.FixtureKind,SqlServerProcurement.OwnedFirstReceipt.FixtureKind,
        SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind,SqlServerShipments.OwnedShipmentAddRows.FixtureKind];
    private sealed record AvailabilityDecision(string Kind,bool Enabled,string Reason);

    // Keep an exact, small set of expected preflight refusals. An unexpected
    // exception, timeout, lost connection or uncommittable transaction must
    // leave the normal outer rollback/unknown-outcome handling in charge.
    private static string? ReviewedAvailabilityRefusal(string kind,Exception error)
    {
        if(error.GetType()==typeof(InvalidOperationException))
            return error.Message switch
            {
                "Не подтверждена нативная структура для этой операции; манифест не изменён."=>"NATIVE_SHAPE_NOT_VERIFIED",
                "Exact native seek ranges not confirmed."=>"NATIVE_RANGES_NOT_VERIFIED",
                _=>null
            };
        if(error is SqlException {Number:51006} &&
            error.Message is "Cannot prepare the exact first receipt position index" or "Cannot prepare the exact catalog range index")
            return "NATIVE_RANGE_NOT_PREPARABLE";
        if(kind==SqlServerLetters.DraftCreateCommand.FixtureKind)
        {
            if(error is SqlWriteDependencyException {Message:"Состав или владелец письма изменился. Откройте список заново."})
                return "LETTER_NATIVE_OWNER_RANGES_NOT_VERIFIED";
            if(error is SqlException {Number:51006,Message:"Cannot prepare the exact letter creation legal file range"})
                return "LETTER_LEGAL_FILE_RANGE_NOT_PREPARABLE";
        }
        return null;
    }

    private static string[] AvailabilityKindsForContractVersion(int contractVersion) => contractVersion switch
    {
        SqlRuntimeSecurity.LegacyContractVersion=>ReviewedAvailabilityKinds,
        SqlRuntimeSecurity.GuidContractVersion=>[..ReviewedAvailabilityKinds,SqlServerLetters.DraftCreateCommand.FixtureKind],
        _=>throw new ArgumentOutOfRangeException(nameof(contractVersion))
    };

    private static SqlRuntimeOptionalAdapterStatus.Capability[] ReviewedAvailabilityCapabilities(int contractVersion) =>
        AvailabilityKindsForContractVersion(contractVersion).Select(kind=>
            SqlRuntimeOptionalAdapterStatus.Kinds.Single(c=>c.Kind==kind)).ToArray();

    private static void RequireReviewedAvailability(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,int contractVersion,IReadOnlyList<AvailabilityDecision> decisions)
    {
        Need(SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,deployment,epoch,contractVersion),
            "Explicit approved office reader generation was not verified.");
        Need(decisions.Select(d=>d.Kind).SequenceEqual(AvailabilityKindsForContractVersion(contractVersion)),
            "Exact reviewed additional capability set changed.");
        var status=SqlRuntimeOptionalAdapterStatus.Inspect(conn,tx,target,deployment,epoch,ReviewedAvailabilityCapabilities(contractVersion));
        foreach(var decision in decisions)
        {
            var entry=status.Single(r=>r.Kind==decision.Kind);
            Need(entry.TypedAdapterRegistered &&
                (decision.Enabled ? entry is {Status:"READY",Reason:"METADATA_ONLY"}
                    : entry is {Status:"MISSING",Reason:"ADAPTER_ROW_MISSING"}),
                "Office optional capability metadata differs from its isolated preflight result: "+decision.Kind);
        }
    }

    private static AvailabilityDecision[] PrepareReviewedAvailability(SqlConnection conn,SqlTransaction tx,
        SqlRuntimeInstallTarget target,string deployment,Guid epoch,int contractVersion)
    {
        Need(SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,deployment,epoch,contractVersion),
            "Explicit approved fresh office reader generation was not verified.");
        var capabilities=ReviewedAvailabilityCapabilities(contractVersion);
        var original=SqlRuntimeOptionalAdapterStatus.Inspect(conn,tx,target,deployment,epoch,capabilities);
        Need(original.All(e=>e.TypedAdapterRegistered && e is {Status:"MISSING",Reason:"ADAPTER_ROW_MISSING"}),
            "Unexpected initial metadata for additional reviewed office capabilities.");
        var decisions=new List<AvailabilityDecision>(capabilities.Length);
        foreach(var capability in capabilities)
        {
            var kind=capability.Kind;
            // Do not admit add if the existing required remove route was
            // refused. No independent add-only row can be stranded.
            if(kind==SqlServerShipments.OwnedShipmentAddRows.FixtureKind &&
                !decisions.Single(d=>d.Kind==SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind).Enabled)
            {
                decisions.Add(new(kind,false,"DRAFT_REMOVAL_NOT_ADMITTED"));
                continue;
            }

            // Existing office range preparation also prepares the exact
            // access_lists owner key shared with list issue. Its existing
            // opt-in still proves its own native columns, FK, key and slot.
            var savepoint="s01_office_optional_"+decisions.Count;
            tx.Save(savepoint);
            try
            {
                var added=kind switch
                {
                    SqlAccessListIssueCommand.FixtureKind=>SqlRuntimeObjectCreateUpgrade.EnableAccessListIssue(conn,tx,target,deployment,epoch),
                    SqlServerProcurement.OwnedFirstReceipt.FixtureKind=>SqlRuntimeObjectCreateUpgrade.EnableFirstReceipt(conn,tx,target,deployment,epoch),
                    SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind=>SqlRuntimeObjectCreateUpgrade.EnableShipmentDraftRemoval(conn,tx,target,deployment,epoch),
                    SqlServerShipments.OwnedShipmentAddRows.FixtureKind=>SqlRuntimeObjectCreateUpgrade.EnableShipmentDraftAddition(conn,tx,target,deployment,epoch),
                    SqlServerLetters.DraftCreateCommand.FixtureKind when contractVersion==SqlRuntimeSecurity.GuidContractVersion=>
                        SqlRuntimeObjectCreateUpgrade.EnableLetterDraftCreation(conn,tx,target,deployment,epoch),
                    _=>throw new InvalidOperationException("Unknown reviewed availability capability.")
                };
                Need(added,"Reviewed availability activation did not insert its one expected row.");
                decisions.Add(new(kind,true,"METADATA_ONLY"));
            }
            catch(Exception error) when(ReviewedAvailabilityRefusal(kind,error) is not null)
            {
                // Both prepared indexes and any adapter row must roll back
                // together. Savepoint rollback is legal only for a known
                // committable SQL transaction. No recovery by replay.
                using(var state=new SqlCommand("SELECT CASE WHEN XACT_STATE()=1 AND @@TRANCOUNT=1 THEN 1 ELSE 0 END;",conn,tx))
                    if(!Equals(state.ExecuteScalar(),1))throw;
                tx.Rollback(savepoint);
                var restored=SqlRuntimeOptionalAdapterStatus.Inspect(conn,tx,target,deployment,epoch,[capability]).Single();
                Need(restored is {Status:"MISSING",Reason:"ADAPTER_ROW_MISSING",TypedAdapterRegistered:true},
                    "Optional capability rollback or exact office deployment was not verified.");
                decisions.Add(new(kind,false,ReviewedAvailabilityRefusal(kind,error)!));
            }
        }
        // The same native status reader will repeat these exact proofs after
        // COMMIT. The outer fingerprint still covers all original values.
        RequireReviewedAvailability(conn,tx,target,deployment,epoch,contractVersion,decisions);
        return decisions.ToArray();
    }

    private static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    private static bool Sha(string? v,int length)=>v is not null&&v.Length==length&&v.All(char.IsAsciiHexDigit);
    private static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private static string Text(JsonElement r,string name)=>r.GetProperty(name).GetString()??throw new InvalidOperationException("Missing release evidence field: "+name);
    private static Guid Id(JsonElement r,string name)=>r.GetProperty(name).GetGuid();
    private static bool Flag(JsonElement r,string name)=>r.GetProperty(name).GetBoolean();
    private static long Number(JsonElement r,string name)=>r.GetProperty(name).GetInt64();
    private static string Hash(Stream stream)=>Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    private static byte[] Bytes(Artifact artifact)
    {
        Need(Sha(artifact.Sha256,64)&&Path.IsPathFullyQualified(artifact.Path),"Exact approved release evidence path/SHA required.");
        using var stream=new FileStream(artifact.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Need(stream.Length is >0 and <=16777216,"Invalid release evidence size.");
        var bytes=new byte[checked((int)stream.Length)];stream.ReadExactly(bytes);
        Need(Same(Convert.ToHexString(SHA256.HashData(bytes)),artifact.Sha256),"Approved release evidence SHA differs.");
        return bytes;
    }
    private static JsonDocument Read(Artifact artifact)=>JsonDocument.Parse(Bytes(artifact),new JsonDocumentOptions{AllowDuplicateProperties=false});
    private static bool Identity(JsonElement r,string server,string database,Guid guid)=>
        Text(r,"Server")==server&&Text(r,"Database")==database&&Id(r,"DatabaseGuid")==guid;

    private static Proof RequireParity(Configuration c,bool validateOnly)
    {
        using var bdoc=Read(c.BaseFingerprint);using var mdoc=Read(c.RestoreManifest);using var fdoc=Read(c.FinanceParity);
        using var pdoc=Read(c.FinalSourcePin);using var adoc=Read(c.QaTargetApproval);using var idoc=Read(c.QaInstallation);
        using var rdoc=Read(c.FinalRunPlan);using var sdoc=Read(c.FinalSummary);using var hdoc=Read(c.HistoricalEvidence);
        var b=bdoc.RootElement;var m=mdoc.RootElement;var f=fdoc.RootElement;var pin=pdoc.RootElement;var approved=adoc.RootElement;var install=idoc.RootElement;
        var plan=rdoc.RootElement;var summary=sdoc.RootElement;var history=hdoc.RootElement;
        const string historical="de5d310102675f7aa84c996e02b3e62c5703fc5a";
        var backup=Text(b,"BackupSha256");var set=Id(b,"BackupSetGuid");var family=Id(b,"BackupFamilyGuid");var baseline=b.GetProperty("BaseIdentity");
        Need(Text(b,"Status")=="PASS"&&Text(b,"CandidateSourceCommit")==c.InitialQaSourceCommit&&Text(b,"HistoricalSourceCommit")==historical&&
            Id(b,"SourceBindingId")==c.DatabaseGuid&&family!=Guid.Empty&&set!=Guid.Empty&&Sha(backup,64)&&Id(baseline,"FamilyGuid")==family&&
            Number(baseline,"Schema")==32&&Flag(baseline,"ReadOnly")&&Number(baseline,"SnapshotIsolationState")==1&&
            Same(Text(b,"RestoreManifestSha256"),c.RestoreManifest.Sha256)&&Same(Text(b,"FamilyEvidenceSha256"),c.FamilyEvidence.Sha256),
            "Immutable Base fingerprint does not bind this exact backup/source and initial QA candidate.");
        Need(Text(m,"Status")=="TWO_ISOLATED_RESTORES_VERIFIED_NO_MIGRATION"&&Text(m,"SourceDatabase")==c.Database&&
            Flag(m,"VerifyOnlyPassed")&&Flag(m,"CopyOnly")&&Flag(m,"HasChecksum")&&Same(Text(m,"BackupSha256"),backup)&&Id(m,"BackupSetGuid")==set&&
            string.Equals(Path.GetFullPath(Text(m,"BackupPath")),Path.GetFullPath(c.BackupPath),StringComparison.OrdinalIgnoreCase),"Fresh actual restore manifest differs.");
        using(var file=new FileStream(c.BackupPath,FileMode.Open,FileAccess.Read,FileShare.Read))
            Need(file.Length==Number(m,"BackupBytes")&&Same(Hash(file),backup),"Actual verified backup bytes differ.");
        var copies=m.GetProperty("Copies").EnumerateArray().ToArray();
        Need(copies.Length==2,"Expected two isolated actual restored copies.");
        var old=copies.Single(x=>Text(x,"Database").EndsWith("_Base",StringComparison.Ordinal));
        var next=copies.Single(x=>Text(x,"Database").EndsWith("_S01",StringComparison.Ordinal));
        var originalServer=Text(m,"NativeServer");var server=plan.TryGetProperty("CurrentNativeServer",out var current)?current.GetString()??"":originalServer;
        var oldDb=Text(old,"Database");var nextDb=Text(next,"Database");var oldGuid=Id(old,"DatabaseGuid");var nextGuid=Id(next,"DatabaseGuid");
        Need(oldDb.StartsWith("GmcSmetaPilot_ReleaseCheck_",StringComparison.Ordinal)&&nextDb==oldDb[..^5]+"_S01"&&oldGuid!=Guid.Empty&&nextGuid!=Guid.Empty&&oldGuid!=nextGuid&&
            oldGuid!=c.DatabaseGuid&&nextGuid!=c.DatabaseGuid&&Identity(baseline,originalServer,oldDb,oldGuid)&&Text(old,"SchemaVersion")=="32"&&Text(next,"SchemaVersion")=="32"&&
            Flag(old,"IsReadOnly")&&Number(old,"SnapshotIsolationState")==1&&!Flag(next,"IsReadOnly"),"Restored native Base/S01 identities/protection differ.");
        Need(Text(pin,"Scope")=="TEST_ONLY_NOT_FOR_RELEASE"&&Text(pin,"SourceCommit")==c.CandidateSourceCommit&&Identity(pin,server,nextDb,nextGuid)&&
            Text(pin,"CopyNonce")==Text(m,"CopyNonce")&&Same(Text(pin,"BackupSha256"),backup)&&Id(pin,"BackupSetGuid")==set&&
            Flag(approved,"ApproveRestoredQaCopy")&&Text(approved,"SourceCommit")==c.InitialQaSourceCommit&&Identity(approved,originalServer,nextDb,nextGuid)&&
            Flag(approved,"PrepareLegacyStorage")==c.PrepareLegacyStorage&&Same(Text(approved,"BackupSha256"),backup)&&Id(approved,"BackupSetGuid")==set,
            "Final private QA source or initial approved installation plan differs.");
        Need(Text(install,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Identity(install,originalServer,nextDb,nextGuid)&&Flag(install,"OriginalValuesVerifiedBeforeCommit")&&
            Number(install,"ContractVersion")==c.ContractVersion&&Number(install,"Guards")>0&&Number(install,"Adapters")>0&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(Text(install,"Deployment"))&&Id(install,"Epoch")!=Guid.Empty&&
            Text(install,"Deployment")!=c.Deployment&&Id(install,"Epoch")!=Guid.ParseExact(c.Epoch,"N"),"QA installation evidence or independent production binding differs.");
        Need(Text(history,"Status")=="PASS"&&Text(history,"SourceCommit")==historical&&Identity(history,server,oldDb,oldGuid)&&
            Number(history,"Schema")==32&&Same(Text(history,"BackupSha256"),backup)&&Text(history,"CoreAssembly")=="1.35.31+"+historical&&Sha(Text(history,"CoreSha256"),64),
            "Actual previous compiled historical reader evidence differs.");
        bool SameRun(JsonElement r)=>Text(r,"Scope")=="EXACT_PINNED_QA_READERS_ONLY"&&!Flag(r,"OrdinaryRuntimeVerified")&&
            Text(r,"CandidateSourceCommit")==c.CandidateSourceCommit&&Text(r,"HistoricalSourceCommit")==historical&&
            Text(r,"InstallerSourceCommit")==c.InitialQaSourceCommit&&Same(Text(r,"BackupSha256"),backup)&&Id(r,"BackupSetGuid")==set&&
            Id(r,"BackupFamilyGuid")==family&&Id(r,"SourceBindingId")==c.DatabaseGuid;
        Need(Text(plan,"Status")=="READY_NO_DATABASE_EXECUTION"&&Text(summary,"Status")=="PASS_QA_FINANCIAL_PARITY"&&SameRun(plan)&&SameRun(summary)&&
            Number(summary,"DifferenceCount")==0&&Number(summary,"NativeExitCode")==0&&
            Same(Text(summary,"RunPlanSha256"),c.FinalRunPlan.Sha256)&&Same(Text(summary,"FinancialParitySha256"),c.FinanceParity.Sha256)&&
            Identity(plan.GetProperty("BaseIdentity"),server,oldDb,oldGuid)&&Identity(plan.GetProperty("S01Identity"),server,nextDb,nextGuid)&&
            Text(plan.GetProperty("S01Identity"),"Deployment")==Text(install,"Deployment")&&Id(plan.GetProperty("S01Identity"),"Epoch")==Id(install,"Epoch")&&
            Number(plan.GetProperty("S01Identity"),"ContractVersion")==c.ContractVersion,"Final exact repeat plan/summary or installed generation differs.");
        // Hash-linked files used by the final runner. Read actual bytes, not
        // caller-supplied status booleans. Native financial output is checked below.
        void Link(Artifact a,string planField,string? summaryField=null,bool alreadyRead=false)
        {
            Need(Same(Text(plan,planField),a.Sha256)&&(summaryField is null||Same(Text(summary,summaryField),a.Sha256)),"Final parity evidence linkage differs: "+planField);
            if(!alreadyRead)_=Bytes(a);
        }
        Link(c.BaseFingerprint,"ExistingBaseFingerprintSha256","BaseFingerprintSha256",true);
        Link(c.RestoreManifest,"RestoreManifestSha256",alreadyRead:true);Link(c.FamilyEvidence,"FamilyEvidenceSha256");
        Link(c.QaTargetApproval,"ApprovedTargetSha256",alreadyRead:true);Link(c.QaInstallation,"InstallStatusSha256",alreadyRead:true);
        Link(c.FinalSourcePin,"SourcePinSha256","FinalSourcePinSha256",true);using var buildDoc=Read(c.FinalBuildEvidence);var candidateBuild=buildDoc.RootElement;
        Link(c.FinalBuildEvidence,"BuildEvidenceSha256","FinalBuildEvidenceSha256",true);
        Link(c.HistoricalEvidence,"HistoricalEvidenceSha256","HistoricalEvidenceSha256",true);Link(c.InstallPostproof,"InstallPostproofSha256","InstallPostproofSha256");
        Link(c.OriginalQaBuildEvidence,"OriginalQaBuildEvidenceSha256","OriginalQaBuildEvidenceSha256");Link(c.OriginalQaParity,"OriginalQaParitySha256","OriginalQaParitySha256");
        Link(c.InstalledStoragePrepPatch,"InstalledStoragePrepPatchSha256","InstalledStoragePrepPatchSha256");
        Need(Text(candidateBuild,"Scope")=="TEST_ONLY_NOT_FOR_RELEASE"&&Text(candidateBuild,"SourceCommit")==c.CandidateSourceCommit&&Identity(candidateBuild,server,nextDb,nextGuid)&&Text(candidateBuild,"CopyNonce")==Text(m,"CopyNonce")&&Same(Text(candidateBuild,"SourcePinSha256"),c.FinalSourcePin.Sha256)&&Same(Text(candidateBuild,"StoragePrepPatchSha256"),c.InstalledStoragePrepPatch.Sha256)&&Same(Text(candidateBuild,"InstallStatusSha256"),c.QaInstallation.Sha256)&&Same(Text(candidateBuild,"PostproofSha256"),c.InstallPostproof.Sha256)&&Same(Text(candidateBuild,"PilotSha256"),Text(plan,"PilotSha256"))&&Same(Text(candidateBuild,"CoreSha256"),Text(plan,"CandidateCoreSha256")),"Final candidate reader build evidence differs.");
        // LocalDB's transient native server name can change on a restart.
        // Keep the original installation/Base immutable and require the exact
        // hash-linked rebind + refrozen Base + repeated historical output.
        if(server!=originalServer)
        {
            Need(originalServer.StartsWith(@"DIMA\LOCALDB#",StringComparison.Ordinal)&&server.StartsWith(@"DIMA\LOCALDB#",StringComparison.Ordinal)&&
                Text(plan,"OriginalNativeServer")==originalServer&&Text(summary,"OriginalNativeServer")==originalServer&&Text(summary,"CurrentNativeServer")==server,
                "Unexpected restored QA native server transition.");
            var oldHistoryArtifact=c.OriginalHistoricalEvidence??throw new InvalidOperationException("Missing original historical evidence.");
            var rebindArtifact=c.CurrentNativeRebind??throw new InvalidOperationException("Missing exact LocalDB native rebind evidence.");
            var refreezeArtifact=c.BaseRefreeze??throw new InvalidOperationException("Missing Base refreeze evidence.");
            var historyProofArtifact=c.HistoricalRebindProof??throw new InvalidOperationException("Missing historical rebind proof.");
            Link(oldHistoryArtifact,"OriginalHistoricalEvidenceSha256","OriginalHistoricalEvidenceSha256",true);
            Link(rebindArtifact,"CurrentNativeRebindSha256","CurrentNativeRebindSha256",true);
            Link(refreezeArtifact,"BaseRefreezeSha256","BaseRefreezeSha256",true);
            Link(historyProofArtifact,"HistoricalRebindProofSha256","HistoricalRebindProofSha256",true);
            Need(Same(Text(candidateBuild,"CurrentNativeRebindSha256"),rebindArtifact.Sha256)&&Same(Text(candidateBuild,"BaseRefreezeSha256"),refreezeArtifact.Sha256),"Final candidate build uses a different QA native rebind.");
            using var ohdoc=Read(oldHistoryArtifact);using var rbdoc=Read(rebindArtifact);using var rfdoc=Read(refreezeArtifact);using var hpdoc=Read(historyProofArtifact);
            var oh=ohdoc.RootElement;var rb=rbdoc.RootElement;var rf=rfdoc.RootElement;var hp=hpdoc.RootElement;
            Need(Text(rb,"Scope")=="TEST_ONLY_NOT_FOR_RELEASE"&&Text(rb,"Outcome")=="Committed"&&Text(rb,"Database")==nextDb&&
                Id(rb,"DatabaseGuid")==nextGuid&&Id(rb,"FamilyGuid")==family&&Text(rb,"Before")==originalServer&&Text(rb,"After")==server&&
                Text(rb,"Deployment")==Text(install,"Deployment")&&Id(rb,"Epoch")==Id(install,"Epoch")&&Number(rb,"ContractVersion")==c.ContractVersion&&
                Sha(Text(rb,"BackupSha256"),64)&&Number(rb,"BackupBytes")>0&&Number(rb,"OriginalTables")==Number(b,"TableCount")+SqlRuntimeInstaller.AddedTables.Length&&
                Number(rb,"OriginalRows")>=Number(b,"RowCount")&&Flag(rb,"OriginalValuesExceptServerVerifiedBeforeCommit")&&
                Flag(rb,"BaseReadOnlyVerifiedBeforeAfter")&&Flag(rb,"ExactStockManifestVerifiedAfterCommit"),"Exact isolated native server rebind not verified.");
            Need(Text(rf,"Status")=="PASS_BASE_READONLY_REFROZEN_SAME_ORIGINALS"&&Text(rf,"Scope")=="TEST_ONLY_NOT_FOR_RELEASE"&&
                Identity(rf,server,oldDb,oldGuid)&&Id(rf,"FamilyGuid")==family&&Flag(rf,"ReadOnly")&&!Flag(rf,"AutoClose")&&Number(rf,"Snapshot")==1&&
                Number(rf,"FreshNonPooledReopens")>=2&&Same(Text(rf,"OriginalFingerprintSha256"),c.BaseFingerprint.Sha256)&&
                Number(rf,"TableCount")==Number(b,"TableCount")&&Number(rf,"RowCount")==Number(b,"RowCount")&&
                JsonElement.DeepEquals(rf.GetProperty("Originals"),b.GetProperty("Originals")),"Refrozen Base differs from immutable originals.");
            Need(Identity(oh,originalServer,oldDb,oldGuid)&&oh.EnumerateObject().Count()==history.EnumerateObject().Count()&&
                oh.EnumerateObject().Where(p=>p.Name!="Server").All(p=>history.TryGetProperty(p.Name,out var v)&&JsonElement.DeepEquals(p.Value,v))&&
                Text(hp,"Status")=="PASS_SAME_HISTORICAL_FINANCE_NATIVE_SERVER_ONLY"&&Text(hp,"Scope")=="TEST_ONLY_NOT_FOR_RELEASE"&&
                Text(hp,"HistoricalSourceCommit")==historical&&Same(Text(hp,"HistoricalCoreSha256"),Text(history,"CoreSha256"))&&
                Sha(Text(hp,"HistoricalCliSha256"),64)&&Text(hp,"OriginalServer")==originalServer&&Text(hp,"Server")==server&&Id(hp,"DatabaseGuid")==oldGuid&&
                Same(Text(hp,"OriginalHistoricalSha256"),oldHistoryArtifact.Sha256)&&Same(Text(hp,"CurrentHistoricalSha256"),c.HistoricalEvidence.Sha256)&&
                Same(Text(hp,"BaseRefreezeSha256"),refreezeArtifact.Sha256)&&Same(Text(hp,"CurrentNativeRebindSha256"),rebindArtifact.Sha256)&&
                Same(Text(hp,"OriginalBaseFingerprintSha256"),c.BaseFingerprint.Sha256)&&Number(hp,"NativeExitCode")==0,
                "Historical reader results differ beyond the exact isolated native server name.");
        }
        else Need(c.OriginalHistoricalEvidence is null&&c.CurrentNativeRebind is null&&c.BaseRefreeze is null&&c.HistoricalRebindProof is null,
            "Unexpected native rebind evidence without a native server change.");
        Need(new[]{"PilotSha256","CandidateCoreSha256","FingerprintSha256","FingerprintCoreSha256"}.All(k=>Sha(Text(plan,k),64))&&
            JsonElement.DeepEquals(plan.GetProperty("HistoricalCounts"),summary.GetProperty("HistoricalCounts")),"Final compiled reader or historical census evidence incomplete.");
        var mode=Text(f,"S01Mode");var sides=f.GetProperty("Sides");var legacy=sides.GetProperty("legacy");var owned=sides.GetProperty("s01");
        Need(Text(f,"Status")=="PASS"&&Number(f,"DifferenceCount")==0&&f.GetProperty("Differences").GetArrayLength()==0&&Text(f,"HistoricalCommit")==historical&&
            Same(Text(f,"BackupSha256"),backup)&&Text(f,"SourceAssembly")=="1.0.0"&&
            Identity(legacy.GetProperty("Identity"),server,oldDb,oldGuid)&&Identity(owned.GetProperty("Identity"),server,nextDb,nextGuid)&&
            mode=="qa-runtime"&&!Flag(f,"OrdinaryRuntimeVerified")&&(validateOnly||c.ApproveQaRuntimeParityOnly),
            "Exact zero-difference final financial parity or explicit QA-only acceptance missing.");
        var counts=legacy.GetProperty("Counts");var docs=Number(counts,"Contracts");var acts=Number(counts,"Acts");
        Need(JsonElement.DeepEquals(counts,owned.GetProperty("Counts"))&&docs>0&&acts>=0&&Number(counts,"SignedActs")<=acts&&
            Number(counts,"Groups")>=0&&Number(counts,"SingleKs3")==acts&&Number(counts,"Estimate")==docs&&Number(counts,"Summary")==docs&&Number(counts,"Totals")==docs,
            "Financial comparison did not cover every document/act and tab.");
        var tables=b.GetProperty("Tables").Deserialize<List<MigrationFingerprint.Table>>()??throw new InvalidOperationException("Missing original schema descriptors.");
        var originals=b.GetProperty("Originals").Deserialize<Dictionary<string,MigrationFingerprint.Digest>>()??throw new InvalidOperationException("Missing original native hashes.");
        Need(tables.Count==Number(b,"TableCount")&&originals.Count==tables.Count&&originals.Values.Sum(x=>x.Rows)==Number(b,"RowCount")&&
            tables.Count==Number(summary,"OriginalTableCount")&&originals.Values.Sum(x=>x.Rows)==Number(summary,"OriginalRowCount")&&
            tables.All(t=>t.Schema=="dbo"&&t.Columns.Any(col=>col.KeyOrdinal>0)&&originals.TryGetValue(t.Key,out var d)&&d.Rows>=0&&Sha(d.Hash,64))&&
            tables.Select(t=>t.Key).Distinct(StringComparer.Ordinal).Count()==tables.Count,"Incomplete all-table original native fingerprint.");
        var raw=counts.GetProperty("Raw");var names=new[]{"contracts","systems","positions","tags","acts","act_lines","procurement"};
        Need(raw.EnumerateObject().Count()==names.Length&&names.All(n=>originals.TryGetValue("[dbo].["+n+"]",out var v)&&Number(raw,n)==v.Rows)&&
            Number(raw,"contracts")==docs&&Number(raw,"acts")==acts,"Financial raw-row census differs from immutable restored Base.");
        return new(family,set,backup,tables,originals);
    }

    internal static int Run(string path,bool validateOnly=false)
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(path),new JsonDocumentOptions{AllowDuplicateProperties=false});
        var c=doc.RootElement.Deserialize<Configuration>(new JsonSerializerOptions{UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow})??
            throw new InvalidOperationException("Missing explicit office cutover approval.");
        Need((validateOnly||c.ApproveOfficeProtocolApply&&c.ConfirmAllLegacyClientsClosedAndWillNotResume&&c.ApproveGuestAcceptancePending)&&
            Sha(c.CandidateSourceCommit,40)&&Sha(c.InitialQaSourceCommit,40)&&c.InstallerCommit==c.CandidateSourceCommit&&
            c.Server==@"DIMA\SQLEXPRESS"&&c.Database==SqlSchemaCompatibility.ApprovedCutoverDatabase&&c.DatabaseGuid!=Guid.Empty&&
            c.AdministratorLogin==@"DIMA\User"&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(c.Deployment)&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(c.Epoch)&&SqlRuntimeSecurity.SupportedContractVersion(c.ContractVersion),
            "Separate owner cutover approval, old clients retired, pending real guest acceptance and exact production binding required.");
        var proof=RequireParity(c,validateOnly);var build=RuntimeOfficeProtocolSetup.RequireBuild(c.InstallerCommit);
        // Keep the original restored-and-verified backup immutable until exit.
        using var approvedBackup=new FileStream(c.BackupPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        Need(Same(Hash(approvedBackup),proof.BackupSha),"Approved original backup bytes changed.");
        var directory=RuntimeOfficeProtocolSetup.RequireEvidenceDirectory(c.EvidenceDirectory);
        var plannedRollback=RuntimeDatabaseBackup.RequireNewOfficePath(c.RollbackBackupPath,c.Database,c.Deployment);
        var attempt=Path.Combine(directory,"office-protocol-apply-attempt.json");var status=Path.Combine(directory,"office-protocol-apply-status.jsonl");
        Need(!File.Exists(attempt)&&!File.Exists(status),"Previous cutover attempt exists; inspect, never retry.");
        var target=SqlRuntimeInstallTarget.ForApprovedOfficeMaintenance(c.ConnectionString,c.Server,c.Database,c.DatabaseGuid);
        var role=RuntimeOfficeAccessSetup.Validate(new(c.ConnectionString,c.Server,c.Database,c.DatabaseGuid,c.Deployment,c.Epoch,c.ContractVersion,
            c.ApprovedPrincipal,c.ApprovedPrincipalSid,directory,ApproveOfficeClientAccess:true));
        if(validateOnly)
        {
            Console.WriteLine(JsonSerializer.Serialize(new{Status="OFFICE_EVIDENCE_FILE_CHECK_PASSED_NO_SQL",c.Server,c.Database,c.DatabaseGuid,c.Deployment,c.Epoch,
                c.ContractVersion,c.CandidateSourceCommit,c.InitialQaSourceCommit,Build=build,BaseTables=proof.Tables.Count,BaseRows=proof.Originals.Values.Sum(x=>x.Rows),
                RollbackBackupPath=plannedRollback,DatabaseConnectionOpened=false,OfficeApprovalRequiredForApply=true,OrdinaryRuntimeVerified=false}));
            return 0;
        }
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();
        void Identity(SqlTransaction? tx=null)
        {
            SqlRuntimeInstallTarget.RequireExactAdministrator(conn,tx,c.Server,c.Database,c.DatabaseGuid);
            using var q=new SqlCommand("""
                SELECT CASE WHEN CONVERT(varbinary(512),ORIGINAL_LOGIN())=CONVERT(varbinary(512),@admin)
                  AND EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid AND family_guid=@family)
                  AND CONVERT(nvarchar(32),CONNECTIONPROPERTY('net_transport'))=N'TCP'
                  AND CONVERT(nvarchar(32),CONNECTIONPROPERTY('auth_scheme')) IN(N'NTLM',N'KERBEROS')
                  THEN 1 ELSE 0 END;
                """,conn,tx){CommandTimeout=10};
            q.Parameters.Add("@admin",SqlDbType.NVarChar,128).Value=c.AdministratorLogin;
            q.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=c.DatabaseGuid;q.Parameters.Add("@family",SqlDbType.UniqueIdentifier).Value=proof.Family;
            Need(Equals(q.ExecuteScalar(),1),"Office administrator/TLS transport/source family differs.");
        }
        void RequireAccess(int mode)
        {
            using var q=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND user_access=@mode AND is_auto_update_stats_async_on=0) THEN 1 ELSE 0 END;",conn){CommandTimeout=10};
            q.Parameters.Add("@mode",SqlDbType.Int).Value=mode;Need(Equals(q.ExecuteScalar(),1),"Unexpected office database access mode or asynchronous statistics.");
        }
        void SetAccess(bool single)
        {
            Identity();using var q=new SqlCommand("ALTER DATABASE ["+c.Database+"] SET "+(single?"SINGLE_USER":"MULTI_USER")+" WITH NO_WAIT;",conn){CommandTimeout=15};
            q.ExecuteNonQuery();RequireAccess(single?1:0);
        }
        void RequireOriginal(SqlTransaction tx)
        {
            Identity(tx);target.RequireIdentity(conn,tx);SqlRuntimeInstaller.RequirePristine(conn,tx);
            var actual=MigrationFingerprint.Describe(conn,tx);
            Need(actual.Count==proof.Tables.Count&&actual.Zip(proof.Tables).All(p=>p.First.Schema==p.Second.Schema&&p.First.Name==p.Second.Name&&p.First.Columns.SequenceEqual(p.Second.Columns)),
                "Current frozen source native column descriptors differ from restored Base.");
            MigrationFingerprint.RequireSame(proof.Originals,MigrationFingerprint.Read(conn,actual,transaction:tx),"frozen office source against immutable restored Base");
        }
        Identity();RequireAccess(0);SqlRuntimeInstaller.RequirePristine(conn);SqlRuntimeInstaller.RequireIdle(conn);
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        { Identity(tx);RuntimeOfficeAccessSetup.RequireUninstalledAccessTarget(conn,tx,role);tx.Commit(); }
        using(var file=new FileStream(attempt,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
        {
            JsonSerializer.Serialize(file,new{c.Server,c.Database,c.DatabaseGuid,FamilyGuid=proof.Family,BackupSetGuid=proof.BackupSet,BackupSha256=proof.BackupSha,
                c.Deployment,c.Epoch,c.ContractVersion,c.CandidateSourceCommit,c.InitialQaSourceCommit,Build=build,c.PrepareLegacyStorage,c.ApprovedPrincipal,c.ApprovedPrincipalSid,
                c.BaseFingerprint,c.RestoreManifest,c.FinanceParity,c.FinalRunPlan,c.FinalSummary,c.FinalSourcePin,c.FinalBuildEvidence,c.HistoricalEvidence,
                c.FamilyEvidence,c.QaTargetApproval,c.QaInstallation,c.InstallPostproof,c.OriginalQaBuildEvidence,c.OriginalQaParity,c.InstalledStoragePrepPatch,
                c.OriginalHistoricalEvidence,c.CurrentNativeRebind,c.BaseRefreeze,c.HistoricalRebindProof,RollbackBackupPath=plannedRollback,
                c.ConfirmAllLegacyClientsClosedAndWillNotResume,c.ApproveQaRuntimeParityOnly,c.ApproveGuestAcceptancePending,StartedUtc=DateTime.UtcNow});file.Flush(flushToDisk:true);
        }
        using var log=new FileStream(status,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        Guid? rollbackBackupSet=null;
        void Record(string stage,string? backup=null,AvailabilityDecision? availability=null)
        {
            var bytes=availability is null ?
                JsonSerializer.SerializeToUtf8Bytes(new{Stage=stage,AtUtc=DateTime.UtcNow,Backup=backup,RollbackBackupSetGuid=rollbackBackupSet,
                    RollbackBackupPosition=rollbackBackupSet.HasValue?(int?)1:null,c.Deployment,c.Epoch}) :
                JsonSerializer.SerializeToUtf8Bytes(new{Stage=stage,AtUtc=DateTime.UtcNow,Backup=backup,RollbackBackupSetGuid=rollbackBackupSet,
                    RollbackBackupPosition=rollbackBackupSet.HasValue?(int?)1:null,c.Deployment,c.Epoch,availability.Kind,
                    Status=availability.Enabled?"READY_METADATA_ONLY":"NOT_ENABLED",availability.Reason});
            log.Write(bytes);log.WriteByte(10);log.Flush(flushToDisk:true);
        }
        AvailabilityDecision[] availability=[];
        var frozen=false;var installStarted=false;var commitAttempted=false;var committed=false;string? rollbackBackup=null;
        try
        {
            Record("MAINTENANCE_REQUESTED");SqlRuntimeInstaller.RequireIdle(conn);SetAccess(true);frozen=true;Record("SINGLE_USER_RETAINED");
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                RequireOriginal(tx);RuntimeOfficeAccessSetup.RequireUninstalledAccessTarget(conn,tx,role);
                var schema=SqlWriteSchemaReview.CaptureRuntimeInstallation(conn,tx,target);
                SqlWriteSchemaReview.RequireRuntimeInstallShape(c.PrepareLegacyStorage?SqlRuntimeSchemaPreparation.PlannedShape(schema):schema,runtimeOptionsReady:false);
                tx.Commit();
            }
            var verifiedBackup=RuntimeDatabaseBackup.CreateOffice(conn,c.Server,c.Database,c.DatabaseGuid,proof.Family,c.Deployment,plannedRollback,()=>target.RequireIdentity(conn));
            rollbackBackup=verifiedBackup.Path;rollbackBackupSet=verifiedBackup.BackupSetGuid;
            Record("FROZEN_SOURCE_AND_ROLLBACK_BACKUP_VERIFIED",rollbackBackup);
            SqlRuntimeInstaller.PrepareOptions(conn,target);installStarted=true;
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                Identity(tx);target.RequireIdentity(conn,tx);
                var originals=MigrationFingerprint.Describe(conn,tx);
                var canonical=c.PrepareLegacyStorage?SqlRuntimeSchemaPreparation.CanonicalStorage:null;
                Func<string,string,MigrationFingerprint.Column,int?>? legacy=canonical is null?null:
                    (key,type,col)=>SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key,type,col.Type,col.MaxLength,col.Precision,col.Scale,col.Nullable);
                var before=canonical is null?proof.Originals:MigrationFingerprint.Read(conn,originals,transaction:tx,canonicalStorage:canonical,canonicalLegacy:legacy);
                var epoch=Guid.ParseExact(c.Epoch,"N");
                SqlRuntimeInstaller.Install(conn,tx,target,c.Deployment,epoch,c.PrepareLegacyStorage,c.ContractVersion);
                var copyUndoSchema=PrepareReviewedOldKinds(conn,tx,target,c.Deployment,epoch);
                Record(copyUndoSchema?"PRECOMMIT_11_REVIEWED_OLD_ADAPTER_ROWS_COPY_UNDO_SCHEMA_VERIFIED":
                    "PRECOMMIT_11_REVIEWED_OLD_ADAPTER_ROWS_COPY_UNDO_SCHEMA_NOT_VERIFIED",rollbackBackup);
                availability=PrepareReviewedAvailability(conn,tx,target,c.Deployment,epoch,c.ContractVersion);
                RequireReviewedOldKinds(conn,tx);
                foreach(var decision in availability)Record("PRECOMMIT_OPTIONAL_CAPABILITY",rollbackBackup,decision);
                RuntimeOfficeAccessSetup.ProvisionApproved(conn,tx,role);
                var allowed=SqlRuntimeInstaller.AddedTables.Select(t=>"[dbo].["+t+"]").ToHashSet(StringComparer.Ordinal);
                MigrationFingerprint.RequireSame(before,MigrationFingerprint.Read(conn,originals,transaction:tx,allowedAddedTables:allowed,canonicalStorage:canonical,canonicalLegacy:legacy),"office original values before COMMIT");
                using(var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx))Need(Equals(journal.ExecuteScalar(),0L),"Unexpected nonempty office journal.");
                target.RequireIdentity(conn,tx);Record("EXACT_PROTOCOL_ROLE_AND_ORIGINAL_VALUES_PRECOMMIT",rollbackBackup);
                commitAttempted=true;tx.Commit();committed=true;
            }
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                Identity(tx);target.RequireIdentity(conn,tx);
                Need(SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,c.Deployment,Guid.ParseExact(c.Epoch,"N"),c.ContractVersion)&&
                    RuntimeOfficeAccessSetup.VerifyProvisioned(conn,tx,role),"Post-COMMIT exact office installation or access role not verified.");
                RequireReviewedOldKinds(conn,tx);
                RequireReviewedAvailability(conn,tx,target,c.Deployment,Guid.ParseExact(c.Epoch,"N"),c.ContractVersion,availability);
                tx.Commit();
            }
            foreach(var decision in availability)Record("COMMITTED_OPTIONAL_CAPABILITY",rollbackBackup,decision);
            Record("COMMITTED_EXACT_PROTOCOL_AND_ROLE_VERIFIED",rollbackBackup);SetAccess(false);frozen=false;
            Record("OFFICE_INSTALLED_MULTIPLE_CLIENT_ACCESS_RESTORED_GUEST_LIVE_PENDING",rollbackBackup);
            Console.WriteLine("OFFICE_INSTALLED_METADATA_AND_ORIGINALS_VERIFIED; old executables must not resume; actual guest/new client acceptance remains pending.");return 0;
        }
        catch
        {
            bool reopened=false;
            if(frozen&&!commitAttempted&&conn.State==ConnectionState.Open)
            {
                try
                {
                    target.RequireIdentity(conn);SqlRuntimeInstaller.RequirePristine(conn);
                    if(installStarted)
                    {using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);RequireOriginal(tx);RuntimeOfficeAccessSetup.RequireUninstalledAccessTarget(conn,tx,role);tx.Commit();}
                    SetAccess(false);reopened=true;
                }
                catch { /* do not guess rollback or force a session out */ }
            }
            try{Record(committed?"COMMITTED_REVIEW_REQUIRED_NO_RETRY":commitAttempted?"UNKNOWN_COMMIT_REQUIRES_INSPECTION_NO_RETRY":
                reopened?"PRECOMMIT_PRISTINE_ROLLBACK_MULTIPLE_CLIENT_ACCESS_RESTORED_OPTIONS_MAY_REMAIN":"MAINTENANCE_OUTCOME_REQUIRES_INSPECTION_NO_RETRY",rollbackBackup);}catch{}
            throw;
        }
    }
}
