using GmcSmeta.Core.Db;
namespace GmcSmeta.Core.Tests;

public sealed class KsMutationAccessSourceTests
{
    [Fact]
    public void NumberedMainAndTheBaseOfAnAnnexRemainOrdinaryLegalOwners()
    {
        var predicate=SqlActChargeOriginal.DocumentOwnerEligibility;
        Assert.DoesNotContain("DATALENGTH(c.annex_number)=0",predicate);
        Assert.DoesNotContain("DATALENGTH(b.annex_number)=0",predicate);
        Assert.Contains("DATALENGTH(c.annex_number) BETWEEN 0 AND 400",predicate);
        Assert.Contains("DATALENGTH(b.annex_number) BETWEEN 0 AND 400",predicate);
        Assert.Contains("c.base_contract_id IS NULL",predicate);
        Assert.Contains("b.agreement_id=g.id",predicate);
        Assert.Contains("c.company_id=g.company_id",predicate);
        Assert.Contains("ml.agreement_id<>c.agreement_id",predicate);
        Assert.Contains("d.kind=N'main'",predicate);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1/А")]
    [InlineData("1 ")]
    public void NumberedMainKeepsItsExactNativeIdentity(string annexNumber)
    {
        var date=new DateTime(2026,12,19);
        var original=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","MAIN","","ACT",date,date,date,
            "sum","main",null,annexNumber,null,false);
        Assert.True(original.SameNative(original with {}));
        Assert.False(original.SameNative(original with {AnnexNumber=annexNumber+"x"}));
        Assert.False(original.SameNative(original with {AnnexNumber=annexNumber+" "}));
        Assert.NotEqual(SqlActSignatureCommand.Digest(original),SqlActSignatureCommand.Digest(original with {AnnexNumber="other"}));
    }
    private static string Source(string name, string project = "GmcSmeta.App")
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", project, name);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void SameNumberMainSiblingsKeepExactOwnerAndMalformedSiblingFences()
    {
        var predicate=SqlActChargeOriginal.DocumentOwnerEligibility;
        Assert.DoesNotContain("AND d.kind=N'main' AND d.id<>COALESCE(b.id,c.id))",predicate);
        Assert.Contains("AND NOT EXISTS(SELECT 1 WHERE d.kind COLLATE Latin1_General_100_BIN2=N'main'",predicate);
        Assert.Contains("d.object_id=c.object_id",predicate);
        Assert.Contains("d.base_contract_id IS NULL AND d.stage_of IS NULL AND d.stage_rest=0",predicate);
        Assert.Contains("DATALENGTH(LTRIM(RTRIM(d.number)))=DATALENGTH(LTRIM(RTRIM(COALESCE(b.number,c.number))))",predicate);
        Assert.Contains("LTRIM(RTRIM(d.number)) COLLATE Latin1_General_100_BIN2=",predicate);
        Assert.Contains("d.company_id=g.company_id OR (d.company_id IS NULL AND g.company_id IS NULL)",predicate);
        Assert.Contains("ml.document_id=d.id AND ml.agreement_id<>g.id",predicate);
        Assert.Contains("N'gmc_kp_archived:'+CONVERT(nvarchar(32),d.id)",predicate);
        Assert.Contains("d.id NOT IN(c.id,b.id)",SqlActChargeOriginal.OrdinaryInitialLinkedOwner);
        Assert.Contains("d.id<>c.id",SqlActChargeOriginal.OrdinaryInitialOnlyOwner);
    }

    [Fact]
    public void NumberedSupplementNeedsItsExactBlankMainInTheSameCompleteAgreement()
    {
        SqlServerKsContractScope.Document main=new(1,7,"main","","first",null,"",22m,"");
        var other=main with {Id=2};
        var dop=main with {Id=3,Kind="dop",Number="3",BaseContractId=1};
        var legal=new SqlServerKsContractScope.Scope(3,"",
            SqlServerKsContractScope.ResolveDocuments(3,[main,other,dop]),[]) { LegalAgreementId=4 };
        KsLegalScopePolicy.RequireOverview(legal,new Dictionary<long,long>{{1,4},{2,4},{3,4}});
        SqlActChargeOriginal.RequireBlankMainLegalOwner(legal,3,4);
        Assert.Throws<InvalidOperationException>(()=>KsLegalScopePolicy.RequireOverview(legal,
            new Dictionary<long,long>{{1,5},{2,4},{3,4}}));
        void Reject(params SqlServerKsContractScope.Document[] docs) =>
            Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireBlankMainLegalOwner(
                legal with {Documents=docs},3,4));
        Reject(other,dop);
        Reject(main,main,dop);
        Reject(main with {ObjectId=8},dop);
        Reject(main with {Number=" "},dop);
        Reject(main,dop with {BaseContractId=null});
        Reject(main,dop with {Number=""});
    }

    [Fact]
    public void BlankMainKeepsHistoricalGroupingAndRequiresOneCompleteLegalOwner()
    {
        var sql=SqlActChargeOriginal.KsDocumentOwnerEligibility;
        Assert.Contains("DATALENGTH(c.number)=0",sql);
        Assert.Contains("DATALENGTH(d.number)=0",sql);
        Assert.Contains("DATALENGTH(b.number)=0",sql);
        Assert.DoesNotContain("DATALENGTH(b.number)=0",SqlActChargeOriginal.DocumentOwnerEligibility);
        Assert.Contains("LTRIM(RTRIM(d.number)) COLLATE Latin1_General_100_BIN2=",sql);
        Assert.Contains("c.company_id=g.company_id",sql);
        Assert.DoesNotContain("DATALENGTH(c.number)=0",SqlActChargeOriginal.DocumentOwnerEligibility);
        var documents=new SqlServerKsContractScope.Document[] {
            new(9,7,"main","","first",null,"dns",20m,""),
            new(10,7,"main","","second",null,"dns",20m,"")};
        var legal=new SqlServerKsContractScope.Scope(9,"",SqlServerKsContractScope.ResolveDocuments(9,documents),[]) { LegalAgreementId=4 };
        Assert.Equal(2,legal.Documents.Count);
        KsLegalScopePolicy.RequireOverview(legal,new Dictionary<long,long>{{9,4},{10,4}});
        SqlActChargeOriginal.RequireBlankMainLegalOwner(legal,9,4);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireBlankMainLegalOwner(legal with { AgreementNumber="legal-card-number" },9,4));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireBlankMainLegalOwner(legal,9,5));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireBlankMainLegalOwner(legal with { Documents=[documents[0] with {Number=" "},documents[1]] },9,4));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireBlankMainLegalOwner(legal with { Documents=[documents[0] with {Number=null!},documents[1]] },9,4));
        var chargeSource=Source("Db/SqlActChargeCommand.cs","GmcSmeta.Core");
        Assert.Contains("AND a.signed=@signed",chargeSource);
        Assert.Contains("""cmd.Parameters.Add("@signed",SqlDbType.Bit).Value=expectedSigned""",chargeSource);
        Assert.Throws<InvalidOperationException>(()=>KsLegalScopePolicy.RequireOverview(legal,new Dictionary<long,long>{{9,4},{10,5}}));
        Assert.Throws<InvalidOperationException>(()=>KsLegalScopePolicy.RequireOverview(legal,new Dictionary<long,long>{{9,4},{10,4},{11,4}}));
    }

    [Fact]
    public void OrdinaryCreationProtectedIdentityCannotUseAnotherActOrOperation()
    {
        const string nonce = "11223344556677889900aabbccddeeff";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var scope = new SqlServerKsContractScope.Scope(7,"1",
            [new(7,3,"main","1","",null,"",0m,"")],[]);
        var original = new SqlActLifecycleCommand.CreationOriginal(epoch,4,"1",scope,null,"digest");
        var date = new DateTime(2026,12,15);
        var period = new GmcSmeta.Core.Domain.KsCreationPeriod(date,date,date);
        var legacy = SqlActLifecycleCommand.CreateOwnedSchema32(nonce,original,period,operation,session);
        var command = SqlActLifecycleCommand.CreateOwnedSchema32(nonce,
            original with { RequiresProtectedIdentity=true },period,operation,session);
        Assert.NotEqual(legacy.Intent.RequestFingerprint,command.Intent.RequestFingerprint);

        var stored = SqlWriteGeneratedIds.Encode(command.Intent,nonce,[42]);
        Assert.Equal(42L,command.VerifyProtectedCreatedId(stored,null,42)); // Journal-only recovery.
        Assert.Equal(42L,command.VerifyProtectedCreatedId(stored,stored.ToArray(),42)); // Direct ACK.
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(null,null,42));
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(stored[..^1],null,42));
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(stored,null,43)); // Repointed marker.
        var otherId = SqlWriteGeneratedIds.Encode(command.Intent,nonce,[43]);
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(stored,otherId,42));
        var old = SqlWriteGeneratedIds.Encode(legacy.Intent,nonce,[42]);
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(old,null,42));
        var otherOwner = SqlWriteGeneratedIds.Encode(command.Intent,Guid.NewGuid().ToString("N"),[42]);
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(otherOwner,null,42));
    }

    [Fact]
    public void ContractAccessIsReadEvenForAnEmptyActListAndRevisionFenced()
    {
        var source = Source("ActsEditorView.Loading.cs");
        var before = source.IndexOf("var before = Revision();", StringComparison.Ordinal);
        var access = source.IndexOf("var contractCanWrite = ReadContractWriteAccess(conn, contractId, token);", StringComparison.Ordinal);
        var acts = source.IndexOf("var acts = cachedActs", StringComparison.Ordinal);
        var resolve = source.IndexOf("var id = ResolveRequestedAct(acts, requestedId, exactRequested);", StringComparison.Ordinal);
        var projection = source.IndexOf("ReadActProjection(conn, contractId, id, totals, rules, token,", StringComparison.Ordinal);
        var baseline = source.IndexOf("var writeBaseline = contractCanWrite", StringComparison.Ordinal);
        var after = source.IndexOf("var after = Revision();", StringComparison.Ordinal);
        var fence = source.IndexOf("if (KsReadRevisionPolicy.IsStable(before, after))", StringComparison.Ordinal);
        var publish = source.IndexOf("return new ActLoadSnapshot(acts, id, after, sheet, details, totals, rules, sharedExtras, contractCanWrite, writeBaseline);", StringComparison.Ordinal);
        Assert.True(before >= 0 && access > before && acts > access && resolve > acts &&
            projection > resolve && baseline > projection && after > baseline && fence > after && publish > fence);
        Assert.Contains("SqlServerDatabase.ReadCellWriteBaseline(conn, null, contractId, token) : null;", source[baseline..after]);
        Assert.Contains("return KsWorkspaceProjection.ResolveActId(acts, requestedId);", source);
        Assert.Contains("if(id==0) return (null,null,new());", source);
        Assert.Contains("ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", source);
    }

    [Fact]
    public void LockedContractAndPreviewCannotCreateActsEvenWithoutExistingActs()
    {
        var source = Source("ActsEditorView.xaml.cs");
        var start = source.IndexOf("private bool ApplyActSnapshot", StringComparison.Ordinal);
        var access = source.IndexOf("_contractLocked = !loaded.ContractCanWrite", start, StringComparison.Ordinal);
        var empty = source.IndexOf("if (current is null)", start, StringComparison.Ordinal);
        Assert.True(access > start && empty > access);
        Assert.Contains("IsPreviewDatabase", source[access..empty]);
        Assert.Contains("private bool _contractLocked = true", source);
        Assert.Contains("!ActWritePending && !_contractLocked && _contractId > 0", source);
        var create = Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("if (!CanCreateAct || !IsVisible || !stillCurrent() || _revision != expectedRevision)", create);
        Assert.Contains("documentId == _contractId ? CanCreateAct : CanNavigateWorkspace", create);
        Assert.Contains("EmbeddedEditor.CanOfferCreateActFor(source.Id, CanCreateActFromSavedGroup)", Source("ContractActsWorkspace.xaml.cs"));
        Assert.Contains("x:Name=\"NewActButton\" IsEnabled=\"False\"", Source("ContractActsWorkspace.xaml"));
    }

    [Theory]
    [InlineData("private async void SmrBySystem_Changed(")]
    public void HeaderWritesUseFrozenActAndContract(string marker)
    {
        var source = Source("ActsEditorView.xaml.cs");
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        var capture = source.IndexOf("var target = CaptureActCommand();", start, StringComparison.Ordinal);
        var guard = source.IndexOf("if (!IsCurrentActCommand(target) || _signed || _contractLocked)", capture, StringComparison.Ordinal);
        var write = source.IndexOf("target.ConnectionString, target.ActId, edit, target.Revision, target.ContractId", guard, StringComparison.Ordinal);
        Assert.True(start >= 0 && capture > start && guard > capture && write > guard);
    }

    [Fact]
    public void ChargeWritesShareTheQuantityQueueAndUseFreshRevisionCheckedHeader()
    {
        var source = Source("ActsEditorView.ChargeQueue.cs");
        Assert.Contains("existing?.Target ?? CaptureActCommand()", source);
        Assert.Contains("session.Edits.Add(new(0, value", source);
        Assert.DoesNotContain("SqlServerActs.ReadDetails(target.ConnectionString, target.ActId)", source);
        Assert.Contains("SqlServerActs.SaveCharge(target.ConnectionString, target.ActId, target.ContractId,", source);
        Assert.Contains("kind.ToString(), value, revision, baseline", source);
        var queue = Source("ActsEditorView.QuantityQueue.cs");
        Assert.Contains("TakeWhile(next => next.Charge is null)", queue);
        Assert.Contains("SaveQueuedCharge(session.Target, revision, charge, edit.Qty, chargeBaseline)", queue);
        Assert.Contains("RememberActWriteReceipt(chargeSaved)", queue);
        Assert.Contains("ChargeEditorActive()", queue);
    }

    [Fact]
    public void OwnedOrdinaryCreationIsVisibleInActsModeAndStillRequiresExactAdmission()
    {
        var host=Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("CreateActPanel.Visibility = acts ? Visibility.Visible : Visibility.Collapsed;",host);
        Assert.Contains("var acts = ActsPage.Visibility == Visibility.Visible;",host);
        Assert.Contains("NewActButton.IsEnabled = ready && ActSourceCombo.SelectedItem",host);

        Assert.Contains("EmbeddedEditor.CanOfferCreateActFor(source.Id, CanCreateActFromSavedGroup)",host);
        Assert.Contains("_allActs?.CaptureCreationTarget(source.Id) is not null",host);

        var editor=Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("documentId==_contractId && (ScopedCreateCanSubmit",editor);
        Assert.Contains("!ScopedCreateCanSubmit || !stillCurrent()",editor);
        Assert.Contains("if(period is null || !CurrentTarget()) return;",editor);
        Assert.Contains("ScopedCommandReady && _scopedCreationEnabled",Source("ActsEditorView.ScopedWrites.cs"));

        var lifecycle=Source("Db/SqlActLifecycleCommand.cs","GmcSmeta.Core");
        Assert.Contains("SqlActChargeOriginal.RequireSpecialForm(form",lifecycle);
        Assert.Contains("scope.Storage is null || !protectedIdentity",lifecycle);
        Assert.Contains("ProjectCreationStorage",lifecycle);
        Assert.Contains("SqlActChargeOriginal.KsDocumentOwnerEligibility",lifecycle);
        Assert.Contains("@unstaged",lifecycle);
        var owner=Source("Db/SqlActChargeCommand.cs","GmcSmeta.Core");
        Assert.Contains("c.stage_of IS NULL AND c.stage_rest=0",owner);
        Assert.Contains("DATALENGTH(c.form)=0",owner);
    }

    [Fact]
    public void SavedGroupCanRevealTheOwnEditorForCreationButCannotWriteFromTheReport()
    {
        var route = Source("ContractActsWorkspace.CreateAct.cs");
        Assert.Contains("CanLeaveForOwnedGroupMutation: true", route);
        Assert.Contains("ReferenceEquals(EditorGroupHost.Content, report) && report.SourceDocumentId == _contractId", route);
        Assert.Contains("visit == _groupPresentationVersion &&", route);
        Assert.Contains("ReferenceEquals(presentation, EditorGroupHost.Content)", route);
        Assert.Contains("PresentationCurrent() && target.Document.Id==hostDocumentId", route);
        var close = route.IndexOf("CloseEditorGroupReport(visit, refresh: false)", StringComparison.Ordinal);
        var visible = route.IndexOf("!StillCurrent() || !EmbeddedEditor.CanOfferCreateActFor(source.Id)) return;",
            StringComparison.Ordinal);
        var write = route.IndexOf("await EmbeddedEditor.CreateScopedWorkspaceActAsync", StringComparison.Ordinal);
        Assert.True(close >= 0 && visible > close && write > visible);
        Assert.Contains("IsSavedGroup &&", Source("KsGroupReportWindow.xaml.cs"));
        Assert.Contains("!_closed && !_exportInProgress && IsLoaded && IsVisible", Source("KsGroupReportWindow.xaml.cs"));
    }

    [Fact]
    public void CreateActPreservesExactUnroundedContractVatBeforeAndAfterAudit()
    {
        Assert.Equal((decimal)20d,(decimal)Math.BitIncrement(20d));
        Assert.NotEqual(BitConverter.DoubleToInt64Bits(20d),BitConverter.DoubleToInt64Bits(Math.BitIncrement(20d)));
        var lifecycle=Source("Db/SqlActLifecycleCommand.cs","GmcSmeta.Core");
        Assert.Contains("c.vat_rate,c.form,o.name",lifecycle);
        Assert.Contains("NativeVatRateBits(reader,4),evidence",lifecycle);
        Assert.Contains("reader.IsDBNull(ordinal)?null:BitConverter.DoubleToInt64Bits(reader.GetDouble(ordinal))",lifecycle);
        Assert.Contains("identity.Discount,identity.VatRateBits",lifecycle);
        var insert=lifecycle.IndexOf("var id=SqlServerActs.ApplyCreate",StringComparison.Ordinal);
        var receipt=lifecycle.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",insert,StringComparison.Ordinal);
        var verify=lifecycle.IndexOf("contractVatRateBits:current.ContractVatRateBits",StringComparison.Ordinal);
        Assert.True(insert>=0 && insert<receipt && receipt<verify);
        Assert.Contains("SELECT c.vat_rate FROM dbo.contracts c WHERE c.id=@cid",lifecycle);
        Assert.Contains("verifyCreatedFields && NativeVatRateBits(reader,2)!=contractVatRateBits",lifecycle);
        Assert.Contains("bool verifyCreatedFields=false",lifecycle);
        Assert.Contains("ReadCreatedId(conn,tx,creation.ContractId,Intent.OperationId,token:token);",lifecycle);
    }

    [Fact]
    public void CreationSourceCannotChangeDuringEditorCommitOrPeriodSelection()
    {
        var host=Source("ContractActsWorkspace.CreateAct.cs");
        Assert.Contains("if(ReferenceEquals(e.Source,ActSourceCombo)) ++_creationSourceGeneration;",host);
        var capture=host.IndexOf("var sourceGeneration = _creationSourceGeneration;",StringComparison.Ordinal);
        var guard=host.IndexOf("_creationSourceGeneration == sourceGeneration",StringComparison.Ordinal);
        var commit=host.IndexOf("!EmbeddedEditor.TryCommitWorkspaceNavigation()",StringComparison.Ordinal);
        Assert.True(capture>=0 && guard>capture && commit>guard);
        Assert.Contains("ReferenceEquals(ActSourceCombo.SelectedItem,source)",host);
        Assert.Contains("if (!StillCurrent() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || !StillCurrent()) return;",host);
    }

    [Fact]
    public void CreateAndBatchWritesUseFrozenTarget()
    {
        var source = Source("ActsEditorView.xaml.cs");
        var create = Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("SqlServerActs.Create(connectionString, contractId, revision, period,", create);
        Assert.Contains("baseline, originalScope", create);
        Assert.Contains("MatchesGroupWrite(originalScope, current)", create);
        var host=Source("ContractActsWorkspace.CreateAct.cs");
        Assert.Contains("StillCurrent, target.Scope", host);
        Assert.Contains("CreateScopedWorkspaceActAsync(StillCurrent,target.Scope)", host);
        Assert.Contains("ReferenceEquals(editorCursor,EmbeddedEditor.ScopedReadCursor)", host);
        Assert.Contains("treeCursor.IsCompletedContinuationOf(editorCursor)", host);
        Assert.Contains("ScopedReadCursor is not { IsPartial:false } cursor", create);
        var capture=create.IndexOf("var nonce=_scopedReadNonce!",StringComparison.Ordinal);
        var commit=create.IndexOf("!TryCommitWorkspaceNavigation() || !CurrentTarget()",capture,StringComparison.Ordinal);
        var read=create.IndexOf("CaptureCreationAsync(cs,nonce,cid,cursor)",commit,StringComparison.Ordinal);
        Assert.True(capture>=0 && commit>capture && read>commit);
        Assert.Contains("finally { _openingScopedCreation=false; }",create);
        var lifecycle=Source("Db/SqlActLifecycleCommand.cs", "GmcSmeta.Core");
        var peerBefore=lifecycle.IndexOf("var nativeGraph=SqlActChargeCommand.ReadLegalNativeGraph",StringComparison.Ordinal);
        var insert=lifecycle.IndexOf("SqlServerActs.ApplyCreate",peerBefore,StringComparison.Ordinal);
        var peerAfter=lifecycle.IndexOf("current.LegalNativeGraph!=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,after,id)",insert,StringComparison.Ordinal);
        Assert.True(peerBefore>=0 && insert>peerBefore && peerAfter>insert);
        var nativeGraph=Source("Db/SqlActChargeCommand.cs","GmcSmeta.Core");
        Assert.Contains("expectedPeerActs:acts",nativeGraph);
        Assert.Contains("completeLifecycle:true",nativeGraph);
        Assert.Contains("if(expectedPeerActs is int expectedHeaders)",lifecycle);
        Assert.Contains("!reader.NextResult() || reader.FieldCount!=22",lifecycle);
        Assert.Contains("if(headers!=expectedHeaders)",lifecycle);
        Assert.Contains("a.pnr_amount",lifecycle);
        Assert.Contains("a.note,a.smr_by_system,a.created_at",lifecycle);
        Assert.Contains("a.discount_percent,a.discount_override,a.manual_total_cents,a.section_amounts_json",lifecycle);
        Assert.Contains("var peerScope=agreementId.HasValue || stageFullId.HasValue;", lifecycle);
        Assert.Contains("writer.Write(peerScope?0L:actId)",lifecycle);
        Assert.Contains("if(peerScope) writer.Write((agreementId??stageFullId)!.Value);", lifecycle);
        Assert.Contains("AND c.kind IN (N'main',N'dop') AND a.id<>@act",lifecycle);
        Assert.Contains("created.Total!=0m || created.Ks3Net!=0m || created.Vat!=0m",lifecycle);
        Assert.Contains("SELECT TOP(2) l.entity_id,CONVERT(bit,CASE WHEN EXISTS(",lifecycle);
        Assert.Contains("if(id<=0 || !exists || reader.Read() || reader.NextResult())",lifecycle);
        // Check the native postimage only before COMMIT. Later recovery
        // of a confirmed ID must not reject an independently edited act.
        Assert.Contains("verifyCreatedFields:true,previousId:previous?.Id",lifecycle[insert..peerAfter]);
        Assert.Contains("DATALENGTH(a.note)=0",lifecycle);
        Assert.Contains("@previous IS NULL OR p.id IS NOT NULL",lifecycle);
        Assert.Contains("CONVERT(varbinary(max),a.ds_no)=CONVERT(varbinary(max),ISNULL(p.ds_no,N''))",lifecycle);
        Assert.Contains("CONVERT(varbinary(max),a.ds_extra)=CONVERT(varbinary(max),ISNULL(p.ds_extra,N''))",lifecycle);
        Assert.Contains("a.ds_date IS NULL AND p.ds_date IS NULL",lifecycle);
        Assert.Contains("@previous IS NULL AND DATALENGTH(a.ds_date)=0",lifecycle);
        Assert.Contains("SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token)",lifecycle);
        Assert.Contains("ks_creation_protected_identity",lifecycle);
        Assert.Contains("current.RequiresProtectedIdentity!=creation.RequiresProtectedIdentity",lifecycle);
        var journal=lifecycle.IndexOf("if(recordReceipt) SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",insert,StringComparison.Ordinal);
        Assert.True(journal>insert && peerAfter>journal);
        Assert.Contains("SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[id])",lifecycle[insert..journal]);
        Assert.Contains("!current.Forms.SequenceEqual(creation.Forms)",lifecycle);
        Assert.Contains("allowSpecialForms:true,allowExtras:true",lifecycle);
        Assert.Contains("createdHeader.Identity.SpecialForm!=current.SelectedForm",lifecycle);
        Assert.Contains("current.Forms.SequenceEqual(ReadCreationForms(conn,tx,current.AgreementId,after))",lifecycle[peerAfter..]);
        Assert.Contains("new(SqlWriteEntity.Tag,form.Evidence.Id,SqlWriteScopeRole.Identity)",lifecycle);
        Assert.Contains("if(forms.Count!=0) digest=SqlActSignatureCommand.Digest",lifecycle);
        var executor=Source("Db/SqlWriteExecutor.cs", "GmcSmeta.Core");
        var dispatch=executor.IndexOf("SqlActLifecycleCommand { IsCreation: true } actCreation",StringComparison.Ordinal);
        var terminal=executor.IndexOf("return (SqlWriteJournalResult.Recorded(actCreation.ApplyAndRecordCreation(conn, tx, intent)), false);",StringComparison.Ordinal);
        var fallback=executor.IndexOf("receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        var fallbackJournal=executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && terminal>dispatch && fallback>terminal && fallbackJournal>fallback);
        Assert.Contains("return ApplyCore(conn,tx,intent,recordReceipt:true);", lifecycle[lifecycle.IndexOf("internal SqlWriteReceipt ApplyAndRecordCreation",StringComparison.Ordinal)..lifecycle.IndexOf("internal SqlWriteReceipt ApplyAndRecordDeletion",StringComparison.Ordinal)]);
        Assert.Contains("if(!IsCreation) throw new InvalidOperationException",lifecycle);
        var receiptId=lifecycle.IndexOf("internal long ReadReceiptCreatedId",StringComparison.Ordinal);
        var confirmedId=lifecycle.IndexOf("internal Task<long> ReadConfirmedCreatedIdAsync",StringComparison.Ordinal);
        var requireIntent=lifecycle.IndexOf("private void RequireIntent",StringComparison.Ordinal);
        Assert.True(receiptId>=0 && confirmedId>receiptId && requireIntent>confirmedId);
        Assert.Contains("ReadCreatedId(conn,tx,creation.ContractId,Intent.OperationId,token:token);",lifecycle[receiptId..confirmedId]);
        var proof=lifecycle[receiptId..confirmedId];
        Assert.Contains("if(!creation.RequiresProtectedIdentity && emitted is null) return id;",proof);
        Assert.Contains("SqlWriteGeneratedIds.Read(conn,tx,Intent,count:1,token)",proof);
        Assert.Contains("payload is null || emitted is not null && !emitted.AsSpan().SequenceEqual(payload)",proof);
        Assert.Contains("SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,expectedCount:1)[0]!=id",proof);
        Assert.DoesNotContain("verifyCreatedFields:true",proof);
        var receipt=lifecycle[confirmedId..requireIntent];
        var confirmed=receipt.IndexOf("SqlWriteReceipt.RequireConfirmed(session,Intent,result)",StringComparison.Ordinal);
        var epoch=receipt.IndexOf("if(cursor.ProtocolEpoch!=Intent.ProtocolEpoch)",StringComparison.Ordinal);
        var receiptRead=receipt.IndexOf("return ReadReceiptCreatedId(conn,tx,ct,receipt.GeneratedIdentity);",StringComparison.Ordinal);
        Assert.True(confirmed>=0 && epoch>confirmed && receiptRead>epoch);
        Assert.Contains("createdHeader.Identity.AgreementVersion!=current.AgreementVersion",lifecycle);
        Assert.Contains("BitConverter.DoubleToInt64Bits(createdHeader.Identity.Discount)!=BitConverter.DoubleToInt64Bits(current.ContractDiscount)",lifecycle);
        Assert.DoesNotContain("requireAct:",lifecycle);
        var tree=Source("AllContractActsWindow.Selection.cs");
        Assert.Contains("return new(scope,document,cursor)",tree);
        Assert.Contains("ReferenceEquals(target.Cursor,_scopedCursor)",tree);
        Assert.Contains("RefreshCreationSources(overview)",Source("ContractActsWorkspace.OwnedKs2.cs"));
        var props=source.IndexOf("private async void Props_Click",StringComparison.Ordinal);
        var scoped=source.IndexOf("await OpenScopedPropertiesAsync()",props,StringComparison.Ordinal);
        var legacy=source.IndexOf("if (_actId == 0 || _signed || _contractLocked)",props,StringComparison.Ordinal);
        Assert.True(props>=0 && scoped>props && legacy>scoped);
        Assert.DoesNotContain("SqlServerActs.Create(", source);
        Assert.DoesNotContain("SqlServerActs.Create(\n                _connectionString, _contractId, ServerRevision())", create);
        Assert.Contains("string doneMessage, ActCommandTarget target)", source);
        Assert.Contains("var revision = target.Revision;", source);
        Assert.Contains("var contractId = target.ContractId;", source);
        Assert.Contains("вписано строк: {edits.Count}\", target);", source);
    }
}
