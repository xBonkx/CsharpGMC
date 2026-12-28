using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class PairedEmptyDopTrashWriteTests
{
    [Fact]
    public void PairedWriterCannotMistakeStandaloneRestoreForItsInverse()
    {
        var path = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db",
            "SqlServerTrash.EmptyDopWrite.cs");
        Assert.True(File.Exists(path), "A dedicated legal DOP trash writer is missing.");
        var src = File.ReadAllText(path);
        Assert.Contains("SqlEmptyDopTrashRestoreCommand.FixtureKind", src);
        Assert.DoesNotContain("SqlStandaloneTrashRestoreCommand", src);
        Assert.DoesNotContain("meta.rev", src);
        var journal = src.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal > 0);
        Assert.Contains("RequireMoved(", src[journal..]);
        Assert.Contains("RequireNoExternalDependencies", src[journal..]);
        Assert.Contains("RequirePairAvailable", src[journal..]);
    }

    [Fact]
    public void TaggedFolderWitnessSurvivesOnlyTheIntendedChildMoveAndRestore()
    {
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 8, 3, 5);
        var folder = new SqlEmptyKpCreateCommand.Basis(3, "Объект", "r4",
            [new(11, 1, 6), new(17, 2, 6), new(19, 3, null)], [], cursor);
        var approved = SqlServerTrash.EmptyDopFolderNativeDigest(folder, 17);
        var moved = folder with { Members = [new(11, 1, 6), new(19, 3, null)] };
        var restored = folder with { Members = [new(11, 1, 6), new(19, 3, null), new(23, 2, 6)] };
        Assert.Equal(approved, SqlServerTrash.EmptyDopFolderNativeDigest(moved, null));
        Assert.Equal(approved, SqlServerTrash.EmptyDopFolderNativeDigest(restored, 23));
        foreach (var other in new string?[] { null, "", "R4", "r4 " })
            Assert.NotEqual(approved, SqlServerTrash.EmptyDopFolderNativeDigest(folder with { Form = other }, 17));
        Assert.NotEqual(SqlServerTrash.EmptyDopFolderNativeDigest(folder with { Form = "" }, 17),
            SqlServerTrash.EmptyDopFolderNativeDigest(folder with { Form = null }, 17));
        Assert.NotEqual(approved, SqlServerTrash.EmptyDopFolderNativeDigest(folder with { Name = "Объект " }, 17));
        Assert.NotEqual(approved, SqlServerTrash.EmptyDopFolderNativeDigest(moved with { Members = [new(11, 1, 6)] }, null));
        Assert.Throws<System.Text.EncoderFallbackException>(() =>
            SqlServerTrash.EmptyDopFolderNativeDigest(folder with { Form = "\uD800" }, 17));

        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        var write = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopWrite.cs"));
        Assert.Contains("allowTaggedFolder: true", write);
        Assert.Contains("SqlEmptyDopCreateCommand.SupportsRetainedParent(main) : SqlEmptyDopCreateCommand.SupportsParent(main)", write);
        Assert.Contains("EmptyDopFolderNativeDigest(folder, expectedChildId)", write);
        var restore = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopRestore.cs"));
        Assert.Contains("SqlEmptyDopTrashCommand.RequireSourceReceipt", restore);
        Assert.Contains("ReadEmptyDopFamilyWitness", restore);
        Assert.Contains("RequireRestoredEmptyDopRows(original.Envelope, restored, ids.RootId)", restore);
    }

    [Fact]
    public void OtherDirectDsArePinnedByExactNativeIdsAndHeaders()
    {
        const long main = 11;
        var native = new Dictionary<long, string> { [11] = "MAIN", [19] = "ДС A", [33] = "ДС B" };
        var approved = SqlServerTrash.EmptyDopFamilyNativeDigest(main, [11, 19, 33], native);
        // Same retained card immediately before/after delete and reinsert of
        // the selected DS; a new generated selected ID is excluded upstream.
        Assert.Equal(approved, SqlServerTrash.EmptyDopFamilyNativeDigest(main, [33, 11, 19], native));
        Assert.Equal("MAIN", SqlServerTrash.EmptyDopFamilyNativeDigest(main, [11],
            new Dictionary<long, string> { [11] = "MAIN" }));
        Assert.NotEqual(approved, SqlServerTrash.EmptyDopFamilyNativeDigest(main, [11, 19, 33],
            new Dictionary<long, string> { [11] = "MAIN", [19] = "ДС A ", [33] = "ДС B" }));
        foreach (var members in new long[][] { [11, 19], [11, 19, 33, 44], [11, 19, 19], [11, 19, 44], [19, 33] })
            Assert.Throws<SqlWriteDependencyException>(() => SqlServerTrash.EmptyDopFamilyNativeDigest(main, members, native));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerTrash.EmptyDopFamilyNativeDigest(main, [11, 19, 33],
            new Dictionary<long, string> { [11] = "MAIN", [19] = "ДС A" }));
    }

    [Fact]
    public void SiblingReadUsesExactBothWayNativeProofWithoutChangingFirstDsCreation()
    {
        using var first = SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, true, []);
        Assert.DoesNotContain("@retainedDop", first.CommandText);
        Assert.Contains("WHERE base_contract_id=c.id AND (@added IS NULL OR id<>@added)", first.CommandText);
        Assert.DoesNotContain("JOIN dbo.contracts p ON p.id=c.base_contract_id", first.CommandText);
        using var family = SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, true, [19, 33]);
        Assert.Equal(11L, family.Parameters["@parent"].Value);
        Assert.Equal(15L, family.Parameters["@added"].Value);
        Assert.Equal(19L, family.Parameters["@retainedDop0"].Value);
        Assert.Equal(33L, family.Parameters["@retainedDop1"].Value);
        Assert.Contains("AND id NOT IN (@retainedDop0,@retainedDop1)", family.CommandText);
        Assert.Contains("c.id IN (@retainedDop0,@retainedDop1)", family.CommandText);
        Assert.Contains("FORCESEEK(IX_s1_subject_base(base_contract_id)),HOLDLOCK", family.CommandText);
        Assert.Contains("p.object_id=c.object_id", family.CommandText);
        Assert.Contains("p.agreement_id=c.agreement_id AND p.company_id=c.company_id", family.CommandText);
        Assert.Contains("c.stage_sum IS NULL AND c.stage_rest=0", family.CommandText);
        Assert.Contains("c.locked=0 AND DATALENGTH(c.annex_number)=0", family.CommandText);
        Assert.Contains("WHERE document_id=c.id AND agreement_id<>c.agreement_id", family.CommandText);
        Assert.Contains("NOT " + SqlServerWorkspace.KpArchiveExistsForContractSql, family.CommandText);
        Assert.Contains("FORCESEEK(IX_s1_subject_acts(contract_id)),HOLDLOCK", family.CommandText);
        var siblingProof = family.CommandText[family.CommandText.IndexOf("JOIN dbo.contracts p ON p.id=c.base_contract_id", StringComparison.Ordinal)..];
        Assert.DoesNotContain("dbo.acts", siblingProof); // retained acts use the paired lifecycle's native witness
        using var snapshot = SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, false, true, [19, 33]);
        Assert.DoesNotContain("HOLDLOCK", snapshot.CommandText);
        foreach (var bad in new long[][] { [11], [15], [19, 19], [0], [-1] })
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, true, bad));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlExcelCreateCommand.BindDsBaseRead(7, null, 15, false, true, [19]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, false, [19]));
        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        var write = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopWrite.cs"));
        Assert.Contains("forWrite, expectedChildId, token", write);
        Assert.Contains("retainedDops: retained", write);
        Assert.Contains("EmptyDopFamilyNativeDigest(evidence.ParentMainId, members, native)", write);
        Assert.Contains("ReadEmptyDopFamilyWitness(conn, tx, cursor, e, null, forWrite, token, allowRetainedMain: true, contribution: original.Family.RetainedActs?.SelectedContribution) != original.Family", write);
        var restore = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopRestore.cs"));
        Assert.Contains("ReadEmptyDopFamilyWitness(conn, tx, cursor, original.Evidence, ids.RootId, forWrite, token, allowRetainedMain: true, contribution: original.Family.RetainedActs?.SelectedContribution) != original.Family", restore);
    }

    [Fact]
    public void ExistingSignedPeerActsUseTheCommonExactNativeReadBeforeAndAfterBothLifecycles()
    {
        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        var write = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopWrite.cs"));
        Assert.Contains("SqlActLifecycleCommand.ReadNativeDeletionLines(conn, tx, 0, lines, token", write);
        Assert.Contains("agreementId: evidence.AgreementId, expectedPeerActs: acts, boundByCapturedCount: true", write);
        Assert.Contains("scope.Acts.Any(a => a.ContractId == selected)", write);
        Assert.Contains("sy.contract_id IS NULL OR sy.contract_id<>a.contract_id", write);
        Assert.Contains("scope.LegalAgreementId != evidence.AgreementId", write);
        Assert.Contains("membershipOnly: !expandedTerms", write);
        Assert.Contains("storage.Ledger, storage.Order, storage.Initial, storage.Opening, storage.OptionalDeductions", write);
        Assert.Contains("if (family.RetainedActs is { SelectedContribution: null } acts) RequireNeutralEmptyDop(envelope, acts.VatRateBits);", write);
        Assert.Contains("ReadEmptyDopFamilyWitness(conn, tx, cursor, e, null, forWrite, token, allowRetainedMain: true, contribution: original.Family.RetainedActs?.SelectedContribution) != original.Family", write);
        var restore = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopRestore.cs"));
        Assert.Contains("if (family.RetainedActs is { SelectedContribution: null } acts) RequireNeutralEmptyDop(envelope, acts.VatRateBits);", restore);
        Assert.Contains("ReadEmptyDopFamilyWitness(conn, tx, cursor, original.Evidence, ids.RootId, forWrite, token, allowRetainedMain: true, contribution: original.Family.RetainedActs?.SelectedContribution) != original.Family", restore);
    }

    [Fact]
    public void Locked_retained_sibling_is_read_only_and_ordinary_create_keeps_its_lock_guard()
    {
        using var ordinary = SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, true, [19, 33]);
        using var paired = SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, true, [19, 33], allowLockedRetained: true);
        Assert.Contains("c.locked=0 AND DATALENGTH(c.annex_number)=0", ordinary.CommandText);
        var siblingAt = paired.CommandText.IndexOf("JOIN dbo.contracts p ON p.id=c.base_contract_id", StringComparison.Ordinal);
        Assert.True(siblingAt > 0);
        Assert.Contains("AND c.locked=0", paired.CommandText[..siblingAt]); // MAIN stays unlocked
        Assert.Contains("c.locked IN (0,1) AND DATALENGTH(c.annex_number)=0", paired.CommandText[siblingAt..]);
        Assert.Contains("WHERE stage_of=c.id", paired.CommandText[siblingAt..]);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, true, [], allowLockedRetained: true));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlExcelCreateCommand.BindDsBaseRead(7, 11, 15, true, false, [19], allowLockedRetained: true));

        var graph = SqlSectionOrderOriginal.RetainedSignedDopIdentitySql;
        Assert.Contains("c.kind=N'dop' AND c.locked=1 AND c.stage_of IS NULL", graph);
        Assert.Contains("parent.contract_id<>c.id", graph);
        Assert.Contains("parentSy.contract_id<>c.id", graph);
        Assert.Contains("childSy.contract_id<>c.id", graph);
        Assert.Contains("a.contract_id<>d.id", graph);
        Assert.DoesNotContain("OR a.signed<>0", graph); // local signed KS remains admitted
        Assert.Contains("AND c.locked=0", SqlSectionOrderOriginal.OwnedIdentitySql);
        Assert.Contains("AND c.locked=0", SqlSectionOrderOriginal.RenameOrderIdentitySql);
        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        var bases = File.ReadAllText(Path.Combine(db, "SqlExcelCreateCommand.Legal.cs"));
        Assert.Contains("retainedSignatureEpoch: null, out _", bases);
        Assert.Contains("ReadRetainedDopSignature(conn, tx,", bases);
        Assert.Contains("Header = rows[signed.Id], Signature = signature", bases);
        var write = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopWrite.cs"));
        Assert.Contains("retainedSignatureEpoch: cursor.ProtocolEpoch, hasLockedRetained: out var hasLockedRetained", write);
        Assert.Contains("if (acts == 0 && lines == 0 && !hasLockedRetained && !expandedTerms && contribution is null)", write);
        Assert.Contains("if (family.RetainedActs is { SelectedContribution: null } acts) RequireNeutralEmptyDop(envelope, acts.VatRateBits);", write);
        var sign = File.ReadAllText(Path.Combine(db, "SqlServerWorkspace.ContractLockCommand.cs"));
        Assert.Contains("RetainedDopSignatureDigest(ReadRetainedLegalContent(conn, tx, id,", sign);
        Assert.Contains("retainReadLocks: true", sign);
        Assert.Contains("WITH(HOLDLOCK,FORCESEEK)", sign);
    }

    [Fact]
    public void Retained_signed_DS_digest_preserves_exact_owner_signature_and_native_content()
    {
        var owner = new SqlServerWorkspace.SqlContractLockCommand.Owner(7, "dop", 42, 11, null, 8, "", null);
        var native = new SqlServerWorkspace.SqlContractLockCommand.Original(Guid.NewGuid(), 19, owner,
            true, "Подписант\uD800", new DateTime(2026, 12, 24, 10, 0, 0).AddTicks(123), new string('A', 64));
        string Witness(SqlServerWorkspace.SqlContractLockCommand.Original original) =>
            SqlServerWorkspace.SqlContractLockCommand.RetainedDopSignatureDigest(original, 19, 7, 42, 8, 11);
        var original = Witness(native);
        foreach (var changed in new[]
        {
            native with { LockedBy = "Подписант\uD801" }, native with { LockedAt = native.LockedAt!.Value.AddTicks(1) },
            native with { Content = new string('B', 64) }, native with { Epoch = Guid.NewGuid() },
            native with { Identity = owner with { Form = "r4" } }, native with { Identity = owner with { TagId = 24 } }
        })
            Assert.NotEqual(original, Witness(changed));
        foreach (var rejected in new[]
        {
            native with { Locked = false }, native with { LockedAt = null }, native with { LockedBy = null },
            native with { Identity = owner with { ObjectId = 99 } }, native with { Identity = owner with { AgreementId = 43 } },
            native with { Identity = owner with { CompanyId = 9 } }, native with { Identity = owner with { BaseId = 12 } },
            native with { Identity = owner with { StageOf = 11 } }, native with { Identity = owner with { Kind = "main" } },
            native with { ContractId = 20 }, native with { Content = "" }
        })
            Assert.Throws<SqlWriteDependencyException>(() => Witness(rejected));
    }

    [Fact]
    public void ReversibleEmptyDopCanPinMainActsAndSignatureWithoutOpeningCreateOrForget()
    {
        using var regular=SqlExcelCreateCommand.BindDsBaseRead(7,11,15,true,true,[19]);
        using var paired=SqlExcelCreateCommand.BindDsBaseRead(7,11,15,true,true,[19],allowLockedRetained:true,allowRetainedMain:true);
        Assert.DoesNotContain("retained_main_acts",regular.CommandText);
        var root=paired.CommandText[..paired.CommandText.IndexOf("JOIN dbo.contracts p ON p.id=c.base_contract_id",StringComparison.Ordinal)];
        Assert.Contains("retained_main_acts",root);
        Assert.Contains("c.locked IN (0,1)",root);
        Assert.Contains("IX_s1_subject_acts(contract_id)",root);
        Assert.DoesNotContain("AND NOT EXISTS(SELECT 1 FROM dbo.acts",root);
        Assert.Contains("WHERE stage_of=c.id",root);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelCreateCommand.BindDsBaseRead(7,null,15,true,true,[],allowRetainedMain:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelCreateCommand.BindDsBaseRead(7,11,15,true,false,[],allowRetainedMain:true));
        var graph=SqlSectionOrderOriginal.RetainedMainIdentitySql;
        Assert.Contains("c.kind=N'main' AND c.locked IN (0,1) AND c.stage_of IS NULL",graph);
        Assert.Contains("DATALENGTH(r.annex_number) BETWEEN 2 AND 400",graph);
        Assert.DoesNotContain("OR a.signed<>0",graph);
        Assert.Contains("a.contract_id<>d.id",graph);
        Assert.Contains("parentSy.contract_id<>c.id",graph);
        var db=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var write=File.ReadAllText(Path.Combine(db,"SqlServerTrash.EmptyDopWrite.cs"));
        Assert.Contains("allowRetainedMain: true",write);
        Assert.Contains("retained.Length == 0 && !allowRetainedMain",write);
        var restore=File.ReadAllText(Path.Combine(db,"SqlServerTrash.EmptyDopRestore.cs"));
        Assert.Contains("allowRetainedMain: !forForget",restore);
        Assert.Contains("allowRetainedMain: false",restore);
        Assert.Contains("allowRetainedMain: true",restore);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RetainedMainContentNeverChangesTheExactOwnerOrSignedFields(bool locked)
    {
        var owner=new SqlServerWorkspace.SqlContractLockCommand.Owner(7,"main",42,null,null,8,"",null);
        var native=new SqlServerWorkspace.SqlContractLockCommand.Original(Guid.NewGuid(),11,owner,locked,
            locked?"Автор":null,locked?new DateTime(2026,12,24).AddTicks(123):null,new string('A',64));
        string Proof(SqlServerWorkspace.SqlContractLockCommand.Original original)=>
            SqlServerWorkspace.SqlContractLockCommand.RetainedMainContentDigest(original,11,7,42,8,locked);
        Assert.NotEqual(Proof(native),Proof(native with {Content=new string('B',64)}));
        Assert.NotEqual(Proof(native),Proof(native with {Identity=owner with {Form="r4"}}));
        if(locked)
        {
            Assert.NotEqual(Proof(native),Proof(native with {LockedAt=native.LockedAt!.Value.AddTicks(1)}));
            Assert.Throws<SqlWriteDependencyException>(()=>Proof(native with {LockedBy=null}));
            Assert.Throws<SqlWriteDependencyException>(()=>Proof(native with {LockedAt=null}));
        }
        foreach(var changed in new[]{native with {Locked=!locked},native with {ContractId=12},
            native with {Identity=owner with {ObjectId=9}},native with {Identity=owner with {AgreementId=43}},
            native with {Identity=owner with {CompanyId=9}},native with {Identity=owner with {BaseId=19}},
            native with {Identity=owner with {StageOf=19}},native with {Identity=owner with {Kind="dop"}}})
            Assert.Throws<SqlWriteDependencyException>(()=>Proof(changed));
    }

    [Fact]
    public void NumberedMainAndSpecialTermsUseOnlyTheReversibleRetainedIdentity()
    {
        var old=SqlSectionOrderOriginal.RetainedSignedDopIdentitySql;
        var reviewed=SqlSectionOrderOriginal.RetainedDopIdentitySql;
        Assert.Contains("DATALENGTH(b.annex_number)=0",old);
        Assert.Contains("DATALENGTH(b.annex_number) BETWEEN 0 AND 400",reviewed);
        Assert.Contains("c.kind=N'dop' AND c.locked IN (0,1) AND c.stage_of IS NULL",reviewed);
        Assert.Contains("a.contract_id<>d.id",reviewed);
        Assert.Contains("parentSy.contract_id<>c.id",reviewed);
        Assert.DoesNotContain("OR a.signed<>0",reviewed);
        Assert.Contains("AND c.locked=0",SqlSectionOrderOriginal.OwnedIdentitySql);
        using var regular=SqlExcelCreateCommand.BindDsBaseRead(7,11,15,true,true,[19]);
        using var paired=SqlExcelCreateCommand.BindDsBaseRead(7,11,15,true,true,[19],allowLockedRetained:true,allowRetainedMain:true);
        Assert.DoesNotContain(",c.form,c.smr_mode",regular.CommandText);
        Assert.Equal(2,paired.CommandText.Split(",c.form,c.smr_mode",StringSplitOptions.None).Length-1);
        var db=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var write=File.ReadAllText(Path.Combine(db,"SqlServerTrash.EmptyDopWrite.cs"));
        Assert.Contains("membershipOnly: !expandedTerms",write);
        Assert.Contains("Totals.ReadSelected(conn,",write);
        Assert.Contains("RequireNeutralRetainedTotals",write);
        Assert.Contains("ReadContractMaterialTags(conn,tx,[document.Id],token,",write);
        Assert.Contains("protectNativeKeys: forWrite",write);
        Assert.Contains("RequireSpecialForm",write);
        var bases=File.ReadAllText(Path.Combine(db,"SqlExcelCreateCommand.Legal.cs"));
        Assert.Contains("allowNumberedMain: allowRetainedMain",bases);
        Assert.Contains("if(expandedTerms)",bases);
        Assert.Contains("ReadRetainedDopContent",bases);
        var restore=File.ReadAllText(Path.Combine(db,"SqlServerTrash.EmptyDopRestore.cs"));
        Assert.Contains("allowRetainedMain: !forForget",restore);
        Assert.Contains("allowRetainedMain: false",restore);
    }

    [Fact]
    public void CanonicalRetainedFinancialTotalsExcludeOnlyAnActuallyZeroSelectedDs()
    {
        var main=new GmcSmeta.Core.Domain.ContractTotals(10,"main","r4",20,100,30,130,130,21.67m,1);
        var peer=new GmcSmeta.Core.Domain.ContractTotals(20,"dop","dns",20,200,30,230,276,46,2);
        var selected=new GmcSmeta.Core.Domain.ContractTotals(30,"dop","",20,0,0,0,0,0,0);
        var retained=SqlServerTrash.RequireNeutralRetainedTotals([peer,selected,main],[10L,20L],30);
        Assert.Equal(new[]{main,peer},retained);
        Assert.Equal(retained,SqlServerTrash.RequireNeutralRetainedTotals([peer,main],[10L,20L],null));
        foreach(var nonzero in new[]{selected with {Materials=1,Smr=-1},selected with {Transport=1},
            selected with {Pnr=1},selected with {DiscountPercent=1},selected with {DiscountAmount=1},
            selected with {Net=1},selected with {Vat=1},selected with {Total=1},selected with {Positions=1},
            selected with {Kind="main"},selected with {Form="r4"}})
            Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireNeutralRetainedTotals([main,peer,nonzero],[10L,20L],30));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireNeutralRetainedTotals([main,peer],[10L,20L],30));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireNeutralRetainedTotals([main,peer,selected],[10L,20L],null));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireNeutralRetainedTotals([main,selected,selected],[10L,20L],30));
    }

    [Fact]
    public void NonneutralContributionCannotTravelAcrossSignaturesOrLegalHistory()
    {
        var scope=new SqlServerKsContractScope.Scope(10,"C",[],[]){Storage=new(null,null,null)};
        SqlServerTrash.RequireUnprotectedContributionScope(scope,false,0,20L);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireUnprotectedContributionScope(scope,true,0,20L));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireUnprotectedContributionScope(scope,false,1,20L));
        foreach(var changed in new[]{scope with {Storage=null},scope with {Storage=new("{}",null,null)},
            scope with {Storage=new(null,"[]",null)},scope with {Storage=new(null,null,"{}")},
            scope with {Storage=new(null,null,null){Opening="{}"}},scope with {Storage=new(null,null,null){OptionalDeductions="[]"}}})
            Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireUnprotectedContributionScope(changed,false,0,20L));
        var selected=new GmcSmeta.Core.Domain.ContractTotals(30,"dop","",22,0,30,30,27,4.87m,0,0,0,10,3);
        var main=new GmcSmeta.Core.Domain.ContractTotals(10,"main","r4",22,100,30,130,130,23.44m,1);
        var proof=new SqlServerTrash.EmptyDopContribution(BitConverter.DoubleToInt64Bits(22d),selected);
        Assert.Equal(new[]{main},SqlServerTrash.RequireRetainedFinancialTotals([main,selected],[10L],30,proof));
        Assert.Equal(new[]{main},SqlServerTrash.RequireRetainedFinancialTotals([main,selected with {Id=31}],[10L],31,proof));
        Assert.Equal(new[]{main},SqlServerTrash.RequireRetainedFinancialTotals([main],[10L],null,proof));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireRetainedFinancialTotals([main,selected with {Total=28}],[10L],30,proof));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireNeutralRetainedTotals([main,selected],[10L],30));
    }

    [Fact]
    public void CommittedTrashIdIsBoundToExactPayloadAndOriginalOperation()
    {
        const string nonce = "e8f820f8daec4d42b7a605da87ff624f";
        var epoch = Guid.NewGuid();
        var evidence = new SqlServerTrash.EmptyDopEvidence(17, 3, 5, 11, 6, "ДС 1  ", "", 2,
            Guid.NewGuid(), Guid.NewGuid());
        var digest = new string('A', 64);
        var intent = SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence, digest);
        var stored = SqlWriteGeneratedIds.Encode(intent, nonce, [23]);
        var read = SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence, digest);
        Assert.Equal(23L, Assert.Single(SqlWriteGeneratedIds.Decode(stored, read, nonce, 1)));
        foreach (var wrong in new[]
        {
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence, new string('B', 64)),
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence with { OldId = 32 }, digest),
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence with { ClientSessionId = Guid.NewGuid() }, digest),
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(Guid.NewGuid(), evidence, digest)
        })
            Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(stored, wrong, nonce, 1));
    }

    [Fact]
    public void RecoveredAcknowledgmentUsesOwnDurableTrashIdButRejectsWrongDirectBytes()
    {
        const string nonce = "e8f820f8daec4d42b7a605da87ff624f";
        var epoch = Guid.NewGuid();
        var evidence = new SqlServerTrash.EmptyDopEvidence(17, 3, 5, 11, 6, "ДС 1", "", 2,
            Guid.NewGuid(), Guid.NewGuid());
        var basis = new SqlServerTrash.SqlEmptyDopTrashCommand.Basis(new(epoch, 8, 3, 5), evidence,
            new("MAIN", "Договор", "Состав объекта", "Объект"), "ДС 1", "Объект", new string('A', 64));
        var command = new SqlServerTrash.SqlEmptyDopTrashCommand(nonce, basis);
        var intent = command.Intent;
        var change = Assert.Single(intent.Changes);
        var stored = SqlWriteGeneratedIds.Encode(intent, nonce, [23]);
        var directReceipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = stored };
        // Same decode used by journal reconciliation: the auxiliary proof is
        // read separately from its protected column.
        var recoveredReceipt = SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(directReceipt), intent);
        var reconciled = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, recoveredReceipt,
            alreadyRecorded: true);
        var ack = SqlWriteReceipt.RequireConfirmed(evidence.ClientSessionId, intent, reconciled);
        Assert.Null(ack.GeneratedIdentity);
        Assert.Equal(23L, command.DecodeConfirmedTrashId(stored, ack.GeneratedIdentity));
        Assert.Equal(23L, command.DecodeConfirmedTrashId(stored, directReceipt.GeneratedIdentity));
        Assert.Throws<SqlWriteDependencyException>(() => command.DecodeConfirmedTrashId(null, directReceipt.GeneratedIdentity));
        var wrongDirect = SqlWriteGeneratedIds.Encode(intent, nonce, [24]);
        Assert.Throws<SqlWriteDependencyException>(() => command.DecodeConfirmedTrashId(stored, wrongDirect));
        var otherOperation = SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch,
            evidence with { OperationId = Guid.NewGuid() }, basis.Digest);
        var wrongStored = SqlWriteGeneratedIds.Encode(otherOperation, nonce, [23]);
        Assert.Throws<InvalidDataException>(() => command.DecodeConfirmedTrashId(wrongStored, ack.GeneratedIdentity));
    }

    [Fact]
    public void PairedLifecycleReadsRequiredGeneratedSlotWithoutDynamicSqlInBothDirections()
    {
        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        var move = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopWrite.cs"));
        var restore = File.ReadAllText(Path.Combine(db, "SqlServerTrash.EmptyDopRestore.cs"));
        Assert.Contains("ReadRequiredPayload(conn, tx, new(reconstructed), SqlWriteGeneratedIds.PayloadBytes(1), token)",move);
        Assert.Contains("ReadRequiredPayload(conn, tx, new(Intent), SqlWriteGeneratedIds.PayloadBytes(1), token)",move);
        Assert.Contains("ReadRequiredPayload(conn, tx, new(Intent), RestoreIdentity.PayloadBytes, token)",restore);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(",move);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(",restore);
        Assert.Contains("SqlWriteGeneratedIds.Decode(ids, reconstructed, nonce, 1).Single() != trashId",move);
        Assert.Contains("DecodeConfirmedTrashId(stored, ack.GeneratedIdentity)",move);
        Assert.Contains("!generated.AsSpan().SequenceEqual(expectedGenerated)",restore);
        Assert.Contains("RestoreIdentity.Decode(generated, Intent, FixtureNonce)",restore);
        Assert.DoesNotContain("sp_executesql",SqlWriteGeneratedIds.ReadRequiredPayloadSql);
        Assert.Contains("operation_id=@op AND client_session_id=@owner",SqlWriteGeneratedIds.ReadRequiredPayloadSql);
        Assert.Contains("request_hash=@fingerprint AND receipt_version=1 AND outcome=1",SqlWriteGeneratedIds.ReadRequiredPayloadSql);
    }
}
