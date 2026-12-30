using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActAdjustedSignatureAdmissionTests
{
    [Fact]
    public void FullLifecycleReusesLegalNativeWitnessAndExistingBusinessCores()
    {
        var lifecycle=Source("SqlActLifecycleCommand");
        var signature=Source("SqlActSignatureCommand");
        var properties=Source("SqlActPropertiesCommand");
        var group=Source("SqlKsGroupCommand");
        Assert.Contains("ReadLegalNativeGraph",lifecycle);
        Assert.Contains("ProjectCreationStorage",lifecycle);
        Assert.Contains("allowSpecialFinancialCharges:true",properties);
        Assert.Contains("LegalNativeGraph",signature);
        Assert.Contains("ReadLegalNativeGraph",group);
        Assert.DoesNotContain("Корректировка связанного черновика особой формы КС-2 не допущена.",signature);
        Assert.Contains("SqlServerActs.ApplyCreate",lifecycle);
        Assert.Contains("SqlServerActs.ApplyDelete",lifecycle);
        Assert.Contains("SqlServerActs.ApplySignature",signature);
        Assert.Contains("SqlServerActs.ApplyDraftFields",properties);
        Assert.Contains("SqlServerKsExplicitGroups.ApplyPlan",group);
    }

    internal static string Source(string name)
    {
        var path = "src/GmcSmeta.Core/Db/" + name + ".cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void LinkedReopenChangesOnlySelectedActAndKeepsOpeningDeductionsAndPeerTotals()
    {
        var date=new DateTime(2026,12,16);
        var selected=new SqlServerActs.ActInfo(7,"1",date,date,date,true,1,900m,21,
            Vat:150m,Ks3Net:750m,Materials:1000m,VatRate:20m,DiscountPercent:10m);
        var peer=new SqlServerActs.ActInfo(8,"2",date,date,date,true,1,300m,22);
        var before=new SqlServerKsContractScope.Scope(21,"42",[],[selected,peer],new(date,150m))
        {
            LegalAgreementId=3,InitialCosts=new(2026,300m,200m),OptionalDeductionsActIds=new HashSet<long>{8},
            Storage=new(null,null,"initial") { Opening="exact imported opening" }
        };

        var after=SqlActSignatureCommand.ProjectLinkedSignature(before,7,false,15m);
        Assert.Equal(selected with { Signed=false,DiscountPercent=15m,Total=850m,Vat=141.67m,Ks3Net=708.33m },after.Acts[0]);
        Assert.Same(peer,after.Acts[1]);
        Assert.Same(before.Opening,after.Opening);
        Assert.Same(before.InitialCosts,after.InitialCosts);
        Assert.Same(before.OptionalDeductionsActIds,after.OptionalDeductionsActIds);
        Assert.Same(before.Storage,after.Storage);
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(after,after with { Acts=[after.Acts[0],peer with { Total=301m }] }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(after,after with { OptionalDeductionsActIds=new HashSet<long>() }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(after,after with { Storage=before.Storage with { Opening="other" } }));
        Assert.True(SqlServerKsContractScope.MatchesGroupWrite(after,after));
    }

    [Fact]
    public void LinkedSignatureHasAnIndependentAdmissionAndProvesExactLegalAggregateAfterJournal()
    {
        var signature=Source("SqlActSignatureCommand");
        var charge=Source("SqlActChargeCommand");
        Assert.Contains("captureSignatureLinkedFinancial",signature);
        Assert.Contains("captureSignatureLinkedFinancial",charge);
        Assert.Contains("SqlServerKsContractScope.MatchesGroupWrite",signature);
        Assert.Contains("KsFinancialPolicy.Calculate",signature);
        var journal=signature.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=signature.IndexOf("RequireLinkedSignatureAfter",journal,StringComparison.Ordinal);
        Assert.True(journal>=0 && after>journal);
        Assert.Contains("SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive",signature);
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string appPath="src/GmcSmeta.App/ActsEditorView.ScopedWrites.cs";
        while(root is not null && !File.Exists(Path.Combine(root.FullName,appPath))) root=root.Parent;
        Assert.NotNull(root);
        var app=File.ReadAllText(Path.Combine(root.FullName,appPath));
        var alternate=app.IndexOf("captureSignatureLinkedFinancial:true",StringComparison.Ordinal);
        var deletion=app.IndexOf("deletion=captured;",alternate,StringComparison.Ordinal);
        var refusal=app.IndexOf("catch(SqlWriteDependencyException)",deletion,StringComparison.Ordinal);
        var fallback=app.IndexOf("deletion=SqlActLifecycleCommand.CaptureLinkedDeletionEvidence",refusal,StringComparison.Ordinal);
        Assert.True(alternate>=0 && deletion>alternate && refusal>deletion && fallback>refusal);
        Assert.Contains("token,captureDeletion:false,",app[..alternate]);
        var end=app.IndexOf("if(!details.Signed && enabled.Contains(SqlActChargeCommand.FixtureKind))",fallback,StringComparison.Ordinal);
        var capture=app[app.IndexOf("private static ScopedActInputs ReadScopedActInputs",StringComparison.Ordinal)..end];
        // The same SQL owner, period bounds and legal/native graph already refused. The
        // deletion-only fallback has different admission flags and must stay independent.
        Assert.Equal(1,capture.Split("SqlActSignatureCommand.FromProjection(",StringSplitOptions.None).Length-1);
        Assert.DoesNotContain("signature=",app[refusal..end]);
        Assert.Contains("a.period_from IS NOT NULL AND a.period_to IS NOT NULL",charge);
        Assert.Contains("if(trimmed==number.Trim(' ')) return false;",signature);
        Assert.Contains("SqlServerKsContractScope.OpeningKey(header.ObjectId,trimmed)",signature);
    }

    [Fact]
    public void OrdinaryExplicitGroupSigningUsesTheReviewedLegalGraphOnBothCapturePaths()
    {
        var signature=Source("SqlActSignatureCommand");
        var explicitRouting=signature.IndexOf("header.Form.Length==0 && header.ExplicitGroup is not null",
            StringComparison.Ordinal);
        Assert.True(explicitRouting>=0);
        Assert.Contains("var reviewed=Read(conn,tx,contractId,actId,ct,captureDeletion:false,captureSignatureLinkedFinancial:true)",signature);
        Assert.Contains("linked is null && NeedsLinkedSignatureGraph(conn,tx,h.Identity)",signature);

        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string appPath="src/GmcSmeta.App/ActsEditorView.ScopedWrites.cs";
        while(root is not null && !File.Exists(Path.Combine(root.FullName,appPath))) root=root.Parent;
        Assert.NotNull(root);
        var app=File.ReadAllText(Path.Combine(root!.FullName,appPath));
        Assert.Contains("original is { SignatureLegalScope:not null, LegalNativeGraph:not null }",app);
        Assert.Contains("signature=original;",app);
        Assert.Contains("signatureLegal=ReadLinkedSignatureLegal(conn,tx,header,token,readModel);",signature);
        Assert.Contains("SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,signatureLegal,actId,token,signature:true)",signature);
    }

    [Fact]
    public void ExplicitGroupSignAndReopenPreserveTheLedgerAndRejectPeerChanges()
    {
        var date=new DateTime(2026,12,16);
        var selected=new SqlServerActs.ActInfo(7,"1",date,date,date,false,1,900m,21,
            Vat:150m,Ks3Net:750m,Materials:1000m,VatRate:20m,DiscountPercent:10m);
        var peer=new SqlServerActs.ActInfo(8,"2",date,date,date,true,1,300m,22);
        var group=new KsExplicitGroup("1",[new(7,21),new(8,22)]);
        var before=new SqlServerKsContractScope.Scope(21,"42",[],[selected,peer],null)
        {
            LegalAgreementId=3,ExplicitGroups=new(1,[group]),Storage=new("reviewed ledger",null,null)
        };
        var signed=SqlActSignatureCommand.ProjectLinkedSignature(before,7,true,10m);
        Assert.Equal(selected with { Signed=true },signed.Acts[0]);
        Assert.Same(before.ExplicitGroups,signed.ExplicitGroups);
        Assert.Same(before.Storage,signed.Storage);
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(signed,
            signed with { Acts=[signed.Acts[0],peer with { Total=301m }] }));
        Assert.False(SqlServerKsContractScope.MatchesGroupWrite(signed,
            signed with { ExplicitGroups=new(1,[group with { Members=[new(7,21)] }]) }));
        var reopened=SqlActSignatureCommand.ProjectLinkedSignature(signed,7,false,10m);
        Assert.True(SqlServerKsContractScope.MatchesGroupWrite(before,reopened));
    }

    [Fact]
    public void ExecutorRecordsAdjustmentBeforeSingleExactNativeProof()
    {
        var executor = Source("SqlWriteExecutor");
        var dispatch = executor.IndexOf("adapter is SqlActAdjustmentCommand adjustment", StringComparison.Ordinal);
        var fallback = executor.IndexOf("receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal);
        var fallbackJournal = executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && fallback > dispatch && fallbackJournal > fallback);
        Assert.Contains("return (SqlWriteJournalResult.Recorded(adjustment.ApplyAndRecord(conn, tx, intent)), false);", executor[dispatch..fallback]);

        var source = Source("SqlActAdjustmentCommand");
        Assert.Contains("internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>\n        ApplyCore(conn,tx,intent,record:true);", source.Replace("\r\n","\n"));
        var dml = source.IndexOf("SqlServerActs.ApplySmrBySystem(", StringComparison.Ordinal);
        var journal = source.IndexOf("if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", StringComparison.Ordinal);
        var native = source.IndexOf("var persisted=ReadBasis(", StringComparison.Ordinal);
        var published = source.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(dml >= 0 && journal > dml && native > journal && published > native);
        var proof = source[native..published];
        Assert.Contains("RequirePersistedAdjustment(desired,actual)", proof);
        Assert.Contains("RequirePersistedIdentity", proof);
        Assert.Contains("RequirePersistedLines", proof);
        Assert.Contains("RequirePersistedHeader", proof);
        Assert.Contains("RequirePersistedBudget", proof);
        Assert.DoesNotContain("ReadBasis(", source[dml..journal]);
        Assert.Contains("Changes(act,n,desired,", source[dml..journal]);
    }

    [Fact]
    public void ExecutorRecordsSignatureBeforeExactGraphProof()
    {
        var executor = Source("SqlWriteExecutor");
        var dispatch = executor.IndexOf("adapter is SqlActSignatureCommand signature", StringComparison.Ordinal);
        Assert.True(dispatch >= 0);
        var fallback = executor.IndexOf("receipt = adapter.Apply(conn, tx, intent);", dispatch, StringComparison.Ordinal);
        var fallbackJournal = executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        Assert.True(fallback > dispatch && fallbackJournal > fallback);
        Assert.Contains("return (SqlWriteJournalResult.Recorded(signature.ApplyAndRecord(conn, tx, intent)), false);", executor[dispatch..fallback]);

        var source = Source("SqlActSignatureCommand");
        Assert.Contains("internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>\n        ApplyCore(conn,tx,intent,record:true);", source.Replace("\r\n","\n"));
        var dml = source.IndexOf("SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        Assert.True(dml >= 0);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", dml, StringComparison.Ordinal);
        var native = source.IndexOf("var after=ReadHeader(", dml, StringComparison.Ordinal);
        var reviewed = source.IndexOf("ReviewedContentDigest(afterDetails,afterSheet)", dml, StringComparison.Ordinal);
        var settings = source.IndexOf("!=financialSettings", dml, StringComparison.Ordinal);
        var published = source.IndexOf("return receipt;", dml, StringComparison.Ordinal);
        Assert.True(journal > dml && native > journal && reviewed > native &&
            settings > reviewed && published > settings);
    }

    [Fact]
    public void SignatureBindsExactFinancialSettingsFromReviewedSnapshotBeforeDml()
    {
        var signature = Source("SqlActSignatureCommand");
        var charge = Source("SqlActChargeCommand");
        var captureStart = signature.IndexOf("internal static Original FromProjection(", StringComparison.Ordinal);
        var capture = signature.IndexOf("var header=ReadHeader(conn,tx,contractId,actId,", captureStart, StringComparison.Ordinal);
        var captureEnd = signature.IndexOf("private static SqlActChargeOriginal ReadHeader(", StringComparison.Ordinal);
        Assert.True(captureStart >= 0 && captureEnd > captureStart && capture > captureStart && capture < captureEnd);
        Assert.Contains("captureSignatureFinancialSettings:true,captureSignatureLinkedFinancial:captureSignatureLinkedFinancial,readModel:readModel).Single()", signature[captureEnd..]);
        Assert.Contains("c.vat_rate,a.rows_exact", charge);
        Assert.Contains("? SqlActSignatureCommand.ReadNativeFinancialSettingsValues(reader,financial+6+unselected.Length+3) : null;", charge);
        Assert.Contains("result[i].NativeLineCount,result[i].SignatureFinancialSettings", charge);
        Assert.Contains("Digest(new { original.Digest,settings.VatRateBits,settings.RowsExact })", signature);
        Assert.Contains("Digest(new { original.Digest,settings.VatRateBits,settings.RowsExact,Legal=LegalDigest(legal)", signature);
        var before = signature.IndexOf("var financialSettings=ReadNativeFinancialSettings(conn,tx,h.Identity.ContractId,h.ActId);", StringComparison.Ordinal);
        var compare = signature.IndexOf("financialSettings!=reviewedSettings", StringComparison.Ordinal);
        var dml = signature.IndexOf("SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        Assert.True(before >= 0 && compare > before && dml > compare);
    }

    [Fact]
    public void SignAndUnsignUseSameExactGrossAdjustmentBeforeReceipt()
    {
        var signature = Source("SqlActSignatureCommand");
        Assert.Contains("act.Signed,hasExtras,act.GrossAdjustmentCents,token", signature);
        Assert.Contains("current.GrossAdjustmentCents!=original.GrossAdjustmentCents", signature);
        var dml = signature.IndexOf("SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        Assert.True(dml >= 0);
        var after = signature[dml..];
        Assert.Contains("desired,original.HasExtras,original.GrossAdjustmentCents", after[..after.IndexOf("return receipt;", StringComparison.Ordinal)]);
    }

    [Fact]
    public void OtherChargeReadersAndDeletionDoNotGainTheNewCapability()
    {
        var charge = Source("SqlActChargeCommand");
        Assert.Contains("long expectedGrossAdjustmentCents=0", charge);
        Assert.Contains("a.gross_adjustment_cents=@grossAdjustment", charge);
        Assert.Contains("bool allowAdjustedSpecialForms=false", charge);
        // The metadata-only extra reader independently opts into gross
        // support. Other callers must retain their original stage boundary.
        Assert.Contains("allowAdjustedSpecialForms && allowSpecialForms;", charge);
        Assert.Contains("requireUnstaged:expectedGrossAdjustmentCents!=0", charge);
        Assert.Contains("requireUnstaged:grossAdjustment!=0", charge);
        Assert.Equal(2, charge.Split("requireUnstaged:fullRestGraph is null ? grossAdjustment!=0 : !fullRestGraph.AllowChildStage",
            StringSplitOptions.None).Length-1);
        var quantity=Source("SqlActQuantityCommand");
        Assert.Contains("bool allowChildStage=false", quantity);
        Assert.Contains("(allowExtraFinancialMetadata || tryExtraFinancialMetadata || allowChildStage) && !fullFormulaScope", quantity);
        Assert.DoesNotContain("(allowExtraFinancialMetadata || allowChildStage) && graph.FixedExtras.Count==0", quantity);
        Assert.Contains("requireUnstaged:!childStage,allowExtras:true,captureUnselected:captureUnselectedCharges", quantity);
        Assert.Contains("requireUnstaged:!original.AllowChildStage,currentInTransaction:current.Header", quantity);
        Assert.Contains("requireUnstaged:false,expectedSigned:signed", Source("SqlActSignatureCommand"));
        Assert.Contains("requireUnstaged:false,captureUnselected:true,allowSpecialForms:true", Source("SqlActAdjustmentCommand"));
        Assert.Contains("@grossAdjustment=0 OR DATALENGTH(c.form)=0 OR @adjustedSpecialForm=1", charge);
        Assert.Contains("else if(identity.Form.Length!=0)", Source("SqlActLifecycleCommand"));
    }

    [Fact]
    public void AdjustedSpecialFormUsesStrictHeaderAndExistingDraftEditBeforeReceipt()
    {
        var signature = Source("SqlActSignatureCommand");
        var adjustment = Source("SqlActAdjustmentCommand");
        const string optIn = "expectedGrossAdjustmentCents:grossAdjustmentCents,allowAdjustedSpecialForms:true";
        Assert.Contains(optIn, signature);
        Assert.Contains(optIn, adjustment);
        var write = signature.IndexOf("if(SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        var apply = signature.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var before = signature[apply..write];
        Assert.Contains("admission.ExecuteScalar() is not true", before);
        Assert.Contains("SqlActAdjustmentCommand.FixtureKind", before);
        Assert.Contains("RequireEditableDraft(SqlActAdjustmentCommand.Read(", before);
        var postAudit = signature[write..];
        var draft = postAudit.IndexOf("SqlActAdjustmentCommand.FromProjection(", StringComparison.Ordinal);
        Assert.True(draft > postAudit.IndexOf("after.Identity.SameNative(", StringComparison.Ordinal));
        Assert.Contains("if(!desired && original.RequiresEditableSpecialDraft)", postAudit[..draft]);
        var receipt = postAudit.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(receipt > draft);
        Assert.Contains("RequireEditableDraft(draft,after.Identity)", postAudit[draft..receipt]);
        Assert.Contains("draft.GrossAdjustmentCents!=original.GrossAdjustmentCents", signature);
        Assert.Contains("draft.Identity.SameNative(expected)", signature);
    }
}
