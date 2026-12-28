using System.Collections;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A fresh, separately restored, coordinator-pinned supplied backup only.
// Do not use the common read-only A or retry any submitted operation.
internal static class RuntimeFinalQaCompanyContactChecks
{
    private const long CompanyId=2,LegalId=2;
    private const int ObjectId=4,DocumentId=4;

    internal static int Run(string manifestPath)
    {
        // A new officially installed full SQL copy with the exact same
        // physical company/locked legal document; the old marker stays intact.
        const string freshRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812f-contact-redo-qa";
        var freshManifest=Path.Combine(freshRoot,"approved-target.json");
        bool fresh=Path.GetFullPath(manifestPath)==freshManifest;
        var database=fresh?"GmcSmetaPilot_TxMeasure_20261228ContactRedoF":"GmcSmetaPilot_Test_Dot_FinalQA_CompanyWrite_20261227A";
        var server=fresh?"WIN-03810OJ4GLM":"WIN-PJILKU9M5U1";
        var deployment=fresh?"1441866863fa406185163d479ad8cc43":"1c85d3ce80f1474bbf873a5e1dcd108f";
        var databaseGuid=Guid.Parse(fresh?"f2fa3f66-dcf8-4b79-ab8c-00193d5081b9":"0107d0d8-27a5-4468-a1ff-92d2985ad5f9");
        var epoch=Guid.Parse(fresh?"5784d998-13e8-41d4-9ef7-a9e3bffa5d69":"748c8c39-d51f-4a58-9c03-2f6ec5f0850c");
        var evidenceRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225");
        var exactManifest=fresh?freshManifest:Path.Combine(evidenceRoot,"finalQACompanyWriteA-target.json");
        var exactInstall=fresh?freshRoot:Path.Combine(evidenceRoot,"finalQACompanyWriteA-install");
        var marker=fresh?Path.Combine(freshRoot,"contact-redo-attempt.json"):Path.Combine(evidenceRoot,"finalQACompanyWriteA-attempt.json");
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
                Path.GetFullPath(manifestPath)==exactManifest && Environment.MachineName==server &&
                !File.Exists(marker),"exact fresh CompanyWriteA / isolated desktop / unused receipt attempt required");
            using var manifest=System.Text.Json.JsonDocument.Parse(File.ReadAllText(exactManifest));
            var targetInfo=manifest.RootElement;
            string Read(System.Text.Json.JsonElement json,string name)=>json.GetProperty(name).GetString()??"";
            Need(Read(targetInfo,"Database")==database && Read(targetInfo,"Server")==server &&
                Guid.Parse(Read(targetInfo,"DatabaseGuid"))==databaseGuid &&
                Read(targetInfo,"EvidenceDirectory")==exactInstall,"wrong restored test manifest");
            using var installed=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(exactInstall,"installation-status.json")));
            var status=installed.RootElement;
            Need(Read(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED" &&
                Read(status,"Database")==database && Read(status,"Server")==server &&
                Guid.Parse(Read(status,"DatabaseGuid"))==databaseGuid &&
                Read(status,"Deployment")==deployment && Guid.Parse(Read(status,"Epoch"))==epoch &&
                status.GetProperty("ContractVersion").GetInt32()==1 &&
                status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),
                "wrong supplied-copy runtime installation evidence");
            var connection=Read(targetInfo,"ConnectionString");
            var target=new SqlRuntimeInstallTarget(connection,server,database,databaseGuid);
            using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                connection,deployment,epoch,timeout.Token));
            Need(lease.Nonce==deployment && lease.Cursor.ProtocolEpoch==epoch && !lease.Cursor.IsPartial &&
                lease.Objects.Single(o=>o.Id==ObjectId).Archived==false &&
                lease.Documents.Single(d=>d.Id==DocumentId) is {ObjectId:ObjectId,Kind:"main",Locked:true,
                    CompanyId:CompanyId,BaseContractId:null,IsStage:false,StageRest:false,IsKpArchived:false,LegalIdentity.AgreementId:LegalId},
                "pinned native signed legal owner differs");
            return RunCore(lease,marker,fresh);
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }

    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_COMPANY_CONTACT: "+why);
    }

    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private static bool SameRows(IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry> a,
        IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry> b)
    {
        if(a.Count!=b.Count)return false;
        for(var i=0;i<a.Count;i++)
        {
            var left=a[i];var right=b[i];
            if((left with {Logo=null})!=(right with {Logo=null}) ||
                (left.Logo is null)!=(right.Logo is null) ||
                left.Logo is { } bytes && !bytes.SequenceEqual(right.Logo!))return false;
        }
        return true;
    }

    private static bool SamePolicy(SqlServerWorkspaceNavigation.OwnedCompanySnapshot a,
        SqlServerWorkspaceNavigation.OwnedCompanySnapshot b)=>
        a.ContactEditable==b.ContactEditable && a.CreateEditable==b.CreateEditable &&
        a.DeleteEditable==b.DeleteEditable && a.MetadataEditable==b.MetadataEditable &&
        a.CreatedId==b.CreatedId;

    private static bool SameCard(SqlServerWorkspace.AgreementCardSnapshot a,SqlServerWorkspace.AgreementCardSnapshot b)=>
        a.Properties==b.Properties && a.Print==b.Print && a.Agreement==b.Agreement && a.Contractor==b.Contractor &&
        a.LegalEnabled==b.LegalEnabled && a.RequiresLegalSelection==b.RequiresLegalSelection &&
        Equals(a.SelectedLegal,b.SelectedLegal) && a.LegalCards.SequenceEqual(b.LegalCards) &&
        a.LegalCompanies.SequenceEqual(b.LegalCompanies) && a.Documents.SequenceEqual(b.Documents) &&
        a.SignedLegalFiles.SequenceEqual(b.SignedLegalFiles) && a.SignedLegalPdf==b.SignedLegalPdf &&
        a.Tags.SequenceEqual(b.Tags);

    private sealed record References(SqlWriteFeedCursor Cursor,object[][] Documents,object[][] Agreements);
    private static Task<References> ReadReferences(string connection,string nonce,SqlWriteFeedCursor floor)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            // Exact native row images of only the referencing documents
            // and legal cards; nothing is printed, and no file is opened.
            using var cmd=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.company_id=@company ORDER BY c.id;
                SELECT a.* FROM dbo.agreements a WHERE a.company_id=@company ORDER BY a.id;
                """,conn,tx);
            cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=CompanyId;
            using var registration=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            object[][] Current()
            {
                var rows=new List<object[]>();
                while(reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    var values=new object[reader.FieldCount];
                    Need(reader.GetValues(values)==values.Length,"native reference row incomplete");
                    rows.Add(values);
                }
                return rows.ToArray();
            }
            var documents=Current();
            Need(reader.NextResult(),"native legal reference set missing");
            var agreements=Current();
            Need(!reader.NextResult(),"unexpected native reference result");
            return new References(cursor,documents,agreements);
        },CancellationToken.None);

    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),
        _=>Equals(a,b)
    };
    private static bool SameNativeRows(object[][] a,object[][] b)=>a.Length==b.Length &&
        a.Zip(b).All(pair=>pair.First.Length==pair.Second.Length &&
            pair.First.Zip(pair.Second).All(fields=>SameValue(fields.First,fields.Second)));

    private sealed record Frame(SqlServerWorkspaceNavigation.OwnedCompanySnapshot Companies,
        References References,SqlServerWorkspace.AgreementCardSnapshot Card,long Journal);
    private static Frame Native(string cs,string nonce,SqlWriteFeedCursor floor)
    {
        var companies=Await(SqlServerWorkspaceNavigation.ReadOwnedCompaniesAsync(cs,nonce,floor,CancellationToken.None));
        var refs=Await(ReadReferences(cs,nonce,companies.Cursor));
        var card=Await(SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(cs,nonce,ObjectId,LegalId,
            displayed:refs.Cursor));
        Need(companies.Cursor.IsCompletedContinuationOf(floor) &&
            refs.Cursor.IsSameCompletedCheckpoint(companies.Cursor) &&
            card.ScopedCursor?.IsSameCompletedCheckpoint(companies.Cursor)==true,
            "native company/legal/doc snapshot checkpoint differs");
        return new(companies,refs,card,RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce));
    }

    private static void Preserve(Frame original,Frame current,IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry> rows,long journal)
    {
        Need(current.Journal==journal && SameRows(rows,current.Companies.Rows) &&
            SamePolicy(original.Companies,current.Companies) &&
            SameNativeRows(original.References.Documents,current.References.Documents) &&
            SameNativeRows(original.References.Agreements,current.References.Agreements) &&
            SameCard(original.Card,current.Card),
            "company/list/linked legal-document postimage or journal differs");
    }

    // Read the immutable durable evidence for the actual captured command.
    // No Lookup, operation lock, reconciliation, fence, retry or DML.
    private static SqlWriteReceipt ReadReceipt(string cs,string nonce,SqlWriteIntent intent)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations WHERE operation_id=@operation;
            """,conn,tx);
        cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==intent.OperationId&&r.GetGuid(1)==intent.ClientSessionId&&
            ((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6),
            "exact own contact receipt missing");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),intent);
        Need(!r.Read()&&!r.NextResult(),"ambiguous durable contact operation");
        r.Close();tx.Commit();
        return receipt;
    }

    private static SqlWriteIntent Captured(object attempt,Guid session,Guid epoch,bool undo,
        string? before,string? after,string digest,Guid? group=null)
    {
        var adapter=P<ISqlWriteAdapter>(attempt,"Adapter") as SqlCompanyContactCommand;
        var intent=P<SqlWriteIntent>(attempt,"Intent");
        Need(adapter is not null && ReferenceEquals(adapter.Intent,intent) &&
            P<bool>(attempt,"Undo")==undo && intent.Kind==SqlCompanyContactCommand.FixtureKind &&
            intent.ClientSessionId==session && intent.ProtocolEpoch==epoch &&
            intent.AtomicGroupId==(group??intent.OperationId) && intent.Changes.Count==1 &&
            intent.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Company,CompanyId,"email") &&
            intent.Changes[0].Expected.MatchesNative(before) && intent.Changes[0].Desired.MatchesNative(after) &&
            intent.Expectations.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Company,CompanyId,"owner_digest"),SqlWriteValue.From(digest))),
            "actual captured contact command is not exact");
        return intent;
    }

    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual contact button unavailable");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }

    // Only the exact coordinator-pinned, private, unused lease is supplied.
    // The marker is created before the first potential write; no retry.
    private static int RunCore(SqlWorkspaceStartupAdmission.OwnedStartupLease lease,string markerPath,bool fresh)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            var cs=lease.ConnectionString;var nonce=lease.Nonce;var epoch=lease.Cursor.ProtocolEpoch;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var baseline=Native(cs,nonce,lease.Cursor);
            var original=baseline.Companies.Rows.Single(c=>c.Id==CompanyId);
            var native=original.NativeContacts;
            Need(native is {Form:not null} && baseline.Journal==0 && baseline.Companies.ContactEditable &&
                original.Uses>0 && original.AgreementUses>0 &&
                baseline.References.Documents.LongLength==original.Uses &&
                baseline.References.Agreements.LongLength==original.AgreementUses &&
                baseline.Card.SelectedLegal is {Id:LegalId,ObjectId:ObjectId,CompanyId:CompanyId} &&
                baseline.Card.Documents.SingleOrDefault(r=>r.Document.Id==DocumentId) is
                    {Document.Locked:true,CanEdit:false,CanEditOwnedApplication:false},
                "exact native used contact owner/linked signed document absent");
            var originalNative=native!;
            if(fresh)
                Need(baseline.Companies.Rows.Count==2 && original.Uses==48 && original.AgreementUses==10 &&
                    SqlServerPeopleAccess.OrderStateDigest("contact-redo-qa",
                        originalNative.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),originalNative.Name,
                        originalNative.Phone,originalNative.Email)=="96BD3B0DDFD224E607251F7BB67C33CD0EA996DEF0CC677E0B3A16A730754F69",
                    "exact freshly inventoried native company signature differs");
            var sentinel="qa-company-"+Guid.NewGuid().ToString("N")+"@example.invalid";
            Need(originalNative.Email!=sentinel,"sentinel collision");
            var changed=baseline.Companies.Rows.Select(r=>r.Id==CompanyId ?
                r with {Email=sentinel,NativeContacts=originalNative with {Email=sentinel}}:r).ToArray();
            Console.WriteLine($"FINAL_QA_COMPANY_CONTACT_BASELINE company=2 linked_contracts={original.Uses} linked_agreements={original.AgreementUses} journal=0");

            var profile=Path.Combine(fresh?Path.GetDirectoryName(markerPath)!:Path.GetTempPath(),"gmc-finalqa-company-contact-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,
                ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"fresh company contact workspace");
            Need(init.GetAwaiter().GetResult(),"fresh company contact workspace failed");
            var menu=(MenuItem)shell.FindName("MainMenuItem");menu.IsSubmenuOpen=true;
            var entry=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041d\u0430\u0448\u0438 \u043e\u0440\u0433\u0430\u043d\u0438\u0437\u0430\u0446\u0438\u0438\u2026"));
            Need(shell.IsLoaded&&shell.IsVisible&&menu.IsEnabled&&entry.IsEnabled&&
                ReferenceEquals(shell.FindName("MainMenuItem"),menu)&&
                menu.Items.OfType<MenuItem>().Any(item=>ReferenceEquals(item,entry)),"actual company contact menu unavailable");

            var phase=0;CompanyWindow? owner=null;
            SqlWriteIntent? forward=null,inverse=null,redoIntent=null,restoreIntent=null;
            Guid session=Guid.Empty;
            Frame? postForward=null,postUndo=null,postRedo=null,postRestore=null;
            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_COMPANY_CONTACT timeout; inspect consumed fixture, never replay");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                var dialog=Application.Current.Windows.OfType<CompanyWindow>().SingleOrDefault(w=>w.Owner==shell);
                if(dialog is null||!dialog.IsLoaded)return;
                try
                {
                    Need(owner is null||ReferenceEquals(owner,dialog),"unexpected replacement dialog");
                    owner=dialog;
                    var rows=F<IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry>>(dialog,"_companies");
                    var cursor=F<SqlWriteFeedCursor?>(dialog,"_companiesCursor");
                    if(F<ReferenceWindowOperation>(dialog,"_operation").IsBusy||F<bool>(dialog,"_loading")||
                        rows.Count==0||cursor is null)return;
                    Need(cursor.IsCompletedContinuationOf(baseline.Companies.Cursor),"company owner cursor unavailable");
                    var list=F<ListBox>(dialog,"_list");
                    if(phase==0)
                    {
                        Need(SameRows(rows,baseline.Companies.Rows),"initial modal rows differ");
                        session=F<Guid>(dialog,"_contactSession");Need(session!=Guid.Empty,"native session absent");
                        list.SelectedItem=rows.Single(r=>r.Id==CompanyId);phase=1;return;
                    }
                    Need(list.SelectedItem is SqlServerWorkspaceNavigation.CompanyEntry {Id:CompanyId} selected &&
                        ReferenceEquals(selected,rows.Single(r=>r.Id==CompanyId)) &&
                        F<long>(dialog,"_editingId")==CompanyId,"actual company selection lost");
                    var fields=F<Dictionary<string,TextBox>>(dialog,"_fields");
                    var save=F<Button>(dialog,"_contactSave");var undo=F<Button>(dialog,"_contactUndoButton");var redo=F<Button>(dialog,"_contactRedoButton");
                    Need(!fields["Phone"].IsReadOnly&&!fields["Email"].IsReadOnly&&
                        fields.Where(p=>p.Key!="Phone"&&p.Key!="Email").All(p=>p.Value.IsReadOnly)&&
                        !F<Button>(dialog,"_deleteCompanyButton").IsEnabled&&
                        !F<Button>(dialog,"_chooseCompanyLogo").IsEnabled&&!F<Button>(dialog,"_clearCompanyLogo").IsEnabled,
                        "used metadata guard or admitted contacts differs");
                    Need(F<object?>(dialog,"_pendingContact") is null&&!F<bool>(dialog,"_dirty")&&!save.IsEnabled,
                        "native owner failed to settle clean");
                    Need(fields["Phone"].Text==original.Phone,"unchanged phone differs");
                    if(phase==1)
                    {
                        Need(!undo.IsEnabled&&!redo.IsEnabled&&fields["Email"].Text==original.Email,"unexpected clean contact history state");
                        // The attempt marker covers the only potential writes.
                        using(var marker=new FileStream(markerPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        {
                            var bytes=Encoding.UTF8.GetBytes($"company={CompanyId} session={session:D} epoch={epoch:D}");
                            marker.Write(bytes);marker.Flush(true);
                        }
                        fields["Email"].Text=sentinel;
                        Need(F<bool>(dialog,"_dirty")&&save.IsEnabled&&!undo.IsEnabled&&!redo.IsEnabled,"actual email edit did not admit Save");
                        phase=2;Click(save);
                        var attempt=F<object?>(dialog,"_pendingContact")??F<object?>(dialog,"_contactUndo");
                        Need(attempt is not null,"actual forward pending or confirmed attempt absent; never replay");
                        forward=Captured(attempt!,session,epoch,false,originalNative.Email,sentinel,originalNative.OwnerDigest);
                        Console.WriteLine($"FINAL_QA_COMPANY_CONTACT_SUBMITTED phase=forward operation={forward.OperationId:D} session={session:D}");
                        return;
                    }
                    if(phase==2)
                    {
                        Need(undo.IsEnabled && !redo.IsEnabled && fields["Email"].Text==sentinel && SameRows(rows,changed),
                            "confirmed forward display/own Undo absent");
                        var own=F<object?>(dialog,"_contactUndo");Need(own is not null,"own forward receipt absent");
                        Need(ReferenceEquals(P<SqlWriteIntent>(own!,"Intent"),forward),"own forward intent replaced");
                        var ack=P<SqlWriteExecutionResult?>(own!,"Ack");
                        var uiReceipt=SqlWriteReceipt.RequireConfirmed(session,forward!,ack!);
                        postForward=Native(cs,nonce,cursor);
                        Preserve(baseline,postForward,changed,1);
                        var durable=ReadReceipt(cs,nonce,forward!);
                        Need(durable.Changes.SequenceEqual(uiReceipt.Changes),"durable forward receipt differs from UI acknowledgement");
                        Console.WriteLine("FINAL_QA_COMPANY_CONTACT_FORWARD actual_save=true changed_fields=1 own_receipt=true linked_metadata_unchanged=true journal=1");
                        phase=3;Click(undo);
                        var attempt=F<object?>(dialog,"_pendingContact");
                        Need(attempt is not null,"actual inverse attempt not observed; never replay");
                        inverse=Captured(attempt!,session,epoch,true,sentinel,originalNative.Email,originalNative.OwnerDigest,forward!.AtomicGroupId);
                        Need(inverse.OperationId!=forward.OperationId,"inverse reused operation ID");
                        Console.WriteLine($"FINAL_QA_COMPANY_CONTACT_SUBMITTED phase=undo operation={inverse.OperationId:D} same_atomic_group=true");
                        return;
                    }
                    void CheckOwnHistory(string field,SqlWriteIntent intent)
                    {
                        var own=F<object?>(dialog,field);
                        Need(own is not null&&ReferenceEquals(P<SqlWriteIntent>(own!,"Intent"),intent),
                            "own contact history changed intent");
                        var ack=SqlWriteReceipt.RequireConfirmed(session,intent,P<SqlWriteExecutionResult?>(own!,"Ack")!);
                        Need(ReadReceipt(cs,nonce,intent).Changes.SequenceEqual(ack.Changes),"durable own contact receipt differs");
                    }
                    if(phase==3)
                    {
                        Need(!undo.IsEnabled && redo.IsEnabled && F<object?>(dialog,"_contactUndo") is null &&
                            fields["Email"].Text==original.Email && SameRows(rows,baseline.Companies.Rows),
                            "actual Undo did not restore original display and enable own Redo");
                        postUndo=Native(cs,nonce,cursor);
                        Preserve(baseline,postUndo,baseline.Companies.Rows,2);
                        CheckOwnHistory("_contactRedo",inverse!);
                        phase=4;Click(redo);
                        var attempt=F<object?>(dialog,"_pendingContact");
                        Need(attempt is not null,"actual redo attempt not observed; never replay");
                        redoIntent=Captured(attempt!,session,epoch,false,originalNative.Email,sentinel,originalNative.OwnerDigest,forward!.AtomicGroupId);
                        Need(redoIntent.OperationId!=forward.OperationId&&redoIntent.OperationId!=inverse!.OperationId,"redo reused operation ID");
                        return;
                    }
                    if(phase==4)
                    {
                        Need(undo.IsEnabled && !redo.IsEnabled && F<object?>(dialog,"_contactRedo") is null &&
                            fields["Email"].Text==sentinel && SameRows(rows,changed),
                            "actual own Redo did not restore the changed display and Undo");
                        postRedo=Native(cs,nonce,cursor);Preserve(baseline,postRedo,changed,3);
                        CheckOwnHistory("_contactUndo",redoIntent!);
                        phase=5;Click(undo);
                        var attempt=F<object?>(dialog,"_pendingContact");
                        Need(attempt is not null,"actual final restore attempt not observed; never replay");
                        restoreIntent=Captured(attempt!,session,epoch,true,sentinel,originalNative.Email,originalNative.OwnerDigest,forward!.AtomicGroupId);
                        Need(new[]{forward.OperationId,inverse!.OperationId,redoIntent!.OperationId,restoreIntent.OperationId}.Distinct().Count()==4,
                            "final restore reused operation ID");
                        return;
                    }
                    Need(phase==5 && !undo.IsEnabled && redo.IsEnabled && F<object?>(dialog,"_contactUndo") is null &&
                        fields["Email"].Text==original.Email && SameRows(rows,baseline.Companies.Rows),
                        "actual final Undo did not restore original contact");
                    postRestore=Native(cs,nonce,cursor);Preserve(baseline,postRestore,baseline.Companies.Rows,4);
                    CheckOwnHistory("_contactRedo",restoreIntent!);
                    phase=6;timer.Stop();
                    Click(RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog)
                        .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c")));
                }
                catch(Exception ex)
                {
                    // Unknown error or dirty/pending owner cannot be dismissed
                    // or guessed. Stop only this isolated test, leave evidence.
                    timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);
                }
            };
            timer.Start();
            try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,entry));}
            finally{timer.Stop();menu.IsSubmenuOpen=false;}
            Need(phase==6&&owner is not null&&postForward is not null&&postUndo is not null&&postRedo is not null&&postRestore is not null&&
                !Application.Current.Windows.OfType<CompanyWindow>().Any(w=>w.Owner==shell),"actual contact Save/Undo/clean Close incomplete");
            var final=Native(cs,nonce,postRestore!.Companies.Cursor);
            Preserve(baseline,final,baseline.Companies.Rows,4);
            Need(!File.Exists(guard.ReportPath),"forbidden global meta.rev access");
            Console.WriteLine("FINAL_QA_COMPANY_CONTACT_RESULT actual_menu=true selected_company=2 actual_save=true own_undo=true own_redo=true durable_receipts=4 original_restored=true linked_metadata_unchanged=true journal=0->1->2->3->4 clean_close=true no_external_message_or_file_open=true meta_rev=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
