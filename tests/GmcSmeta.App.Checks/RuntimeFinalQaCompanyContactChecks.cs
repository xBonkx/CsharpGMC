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
        const string lifecycleRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812g-company-lifecycle-qa";
        // A separate fresh diagnostic fixture after the first lifecycle attempt
        // rolled back. It cannot consume or replay the old G/F fixtures.
        const string diagnosticRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812i-company-lifecycle-diagnostic-qa";
        // A third distinct copy after the statically reviewed identity read fix;
        // the failed G/H attempts remain consumed, never reopened.
        const string repairedRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812k-company-lifecycle-static-qa";
        var repairedManifest=Path.Combine(repairedRoot,"approved-target.json");
        bool repaired=Path.GetFullPath(manifestPath)==repairedManifest;
        var diagnosticManifest=Path.Combine(diagnosticRoot,"approved-target.json");
        bool diagnostic=repaired||Path.GetFullPath(manifestPath)==diagnosticManifest;
        var lifecycleManifest=Path.Combine(lifecycleRoot,"approved-target.json");
        var freshManifest=Path.Combine(freshRoot,"approved-target.json");
        bool lifecycle=diagnostic||Path.GetFullPath(manifestPath)==lifecycleManifest;
        bool fresh=lifecycle||Path.GetFullPath(manifestPath)==freshManifest;
        var database=repaired?"GmcSmetaPilot_TxMeasure_20261228CompanyLifecycleI":diagnostic?"GmcSmetaPilot_TxMeasure_20261228CompanyLifecycleH":lifecycle?"GmcSmetaPilot_TxMeasure_20261228CompanyLifecycleG":fresh?"GmcSmetaPilot_TxMeasure_20261228ContactRedoF":"GmcSmetaPilot_Test_Dot_FinalQA_CompanyWrite_20261227A";
        var server=fresh?"WIN-03810OJ4GLM":"WIN-PJILKU9M5U1";
        var deployment=repaired?"98efcee92303433eb131b6cc8367e9bd":diagnostic?"ccdd0e5c136047b385036894acd004fe":lifecycle?"5a2b5e711ce44af2a6c1ea47dc7093a0":fresh?"1441866863fa406185163d479ad8cc43":"1c85d3ce80f1474bbf873a5e1dcd108f";
        var databaseGuid=Guid.Parse(repaired?"20d16fbd-a4e3-4c80-85a6-b36857f75d3f":diagnostic?"a7e033e2-01a4-456e-8717-8cfd7967be37":lifecycle?"124b5e5b-38a4-417a-a514-367c6243ad51":fresh?"f2fa3f66-dcf8-4b79-ab8c-00193d5081b9":"0107d0d8-27a5-4468-a1ff-92d2985ad5f9");
        var epoch=Guid.Parse(repaired?"6a201ed4-744a-4362-b770-92344a977545":diagnostic?"fc8efde3-06fd-4b33-b095-9591f275a5fe":lifecycle?"04262a81-36b6-436d-89ce-ca8dc95a5b4e":fresh?"5784d998-13e8-41d4-9ef7-a9e3bffa5d69":"748c8c39-d51f-4a58-9c03-2f6ec5f0850c");
        var evidenceRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225");
        var exactManifest=repaired?repairedManifest:diagnostic?diagnosticManifest:lifecycle?lifecycleManifest:fresh?freshManifest:Path.Combine(evidenceRoot,"finalQACompanyWriteA-target.json");
        var exactInstall=repaired?repairedRoot:diagnostic?diagnosticRoot:lifecycle?lifecycleRoot:fresh?freshRoot:Path.Combine(evidenceRoot,"finalQACompanyWriteA-install");
        var marker=repaired?Path.Combine(repairedRoot,"company-lifecycle-attempt.json"):diagnostic?Path.Combine(diagnosticRoot,"company-lifecycle-attempt.json"):lifecycle?Path.Combine(lifecycleRoot,"company-lifecycle-attempt.json"):fresh?Path.Combine(freshRoot,"contact-redo-attempt.json"):Path.Combine(evidenceRoot,"finalQACompanyWriteA-attempt.json");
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
            return RunCore(lease,marker,fresh,lifecycle,diagnostic);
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
    private static SqlWriteReceipt ReadReceipt(string cs,string nonce,SqlWriteIntent intent,bool generated=false)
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
            r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6)!=generated,
            "exact own contact receipt missing");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),intent);
        if(generated)receipt=new SqlWriteReceipt(intent,receipt.Changes){GeneratedIdentity=(byte[])r.GetValue(6)};
        Need(!r.Read()&&!r.NextResult(),"ambiguous durable directory operation");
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
    private static int RunCore(SqlWorkspaceStartupAdmission.OwnedStartupLease lease,string markerPath,bool fresh,bool lifecycle,bool diagnostic)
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

            if(lifecycle)return RunLifecycleModal(shell,menu,entry,lease,markerPath,baseline,guard.ReportPath,diagnostic);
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

    // Existing create/metadata/delete typed routes only. The new company is a
    // generated unused QA row; never mutate either original used organization.
    private static int RunLifecycleModal(MainWindow shell,MenuItem menu,MenuItem entry,
        SqlWorkspaceStartupAdmission.OwnedStartupLease lease,string marker,Frame baseline,string guardPath,bool diagnostic)
    {
        Need(baseline.Companies.CreateEditable&&baseline.Companies.MetadataEditable&&baseline.Companies.DeleteEditable,
            "exact installed native lifecycle capabilities unavailable");
        var cs=lease.ConnectionString;var nonce=lease.Nonce;var epoch=lease.Cursor.ProtocolEpoch;
        var name="QA lifecycle "+Guid.NewGuid().ToString("N");
        const string address="QA initial address",editedAddress="QA updated address",legal="QA legal name";
        var phase=0;long id=0;Guid session=Guid.Empty;CompanyWindow? owner=null;
        SqlCompanyCreateCommand? creation=null;SqlCompanyMetadataCommand? metadata=null;SqlCompanyDeleteCommand? deletion=null;
        SqlServerWorkspaceNavigation.CompanyEntry? created=null,edited=null;
        Frame? final=null;
        int createProbe=0,reporting=0;
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> observe=(_,args)=>
        {
            if(Volatile.Read(ref createProbe)==0 || Interlocked.Exchange(ref reporting,1)!=0)return;
            try
            {
                // Capture only the throw originating in this generated-company
                // writer transaction. The test never retries or alters product
                // exception handling, and never prints any row or SQL values.
                var methods=new StackTrace(1,false).GetFrames().Select(f=>f.GetMethod()).Where(m=>m is not null).ToArray();
                if(!methods.Any(m=>m!.DeclaringType==typeof(SqlCompanyCreateCommand)&&m.Name=="ApplyAndRecord"))return;
                var ex=args.Exception;
                if(ex is not (SqlException or System.Data.DBConcurrencyException or SqlWriteDependencyException or
                    InvalidOperationException or InvalidDataException or ArgumentException or OverflowException))return;
                var route=string.Join(">",methods.Where(m=>m!.DeclaringType?.Namespace=="GmcSmeta.Core.Db")
                    .Select(m=>m!.DeclaringType!.Name+"."+m.Name).Take(12));
                if(ex is SqlException sql)
                    Console.Error.WriteLine($"FINAL_QA_COMPANY_CREATE_EXCEPTION type={ex.GetType().Name} sql_number={sql.Number} state={sql.State} class={sql.Class} route={route}");
                else if(ex is System.Data.DBConcurrencyException or SqlWriteDependencyException or InvalidDataException)
                    Console.Error.WriteLine($"FINAL_QA_COMPANY_CREATE_EXCEPTION type={ex.GetType().Name} route={route} detail={ex.Message.Replace('\r',' ').Replace('\n',' ')}");
                else
                    Console.Error.WriteLine($"FINAL_QA_COMPANY_CREATE_EXCEPTION type={ex.GetType().Name} route={route}");
                Console.Error.Flush();
            }
            catch { /* Diagnostics cannot modify the product exception path. */ }
            finally{Volatile.Write(ref reporting,0);}
        };
        if(diagnostic)AppDomain.CurrentDomain.FirstChanceException+=observe;
        using var watchdog=new System.Threading.Timer(_=>{
            Console.Error.WriteLine("FINAL_QA_COMPANY_LIFECYCLE timeout; never retry consumed fixture");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);

        void CheckNative(Frame current,int journal,SqlServerWorkspaceNavigation.CompanyEntry? expected)
        {
            Need(current.Journal==journal && SamePolicy(baseline.Companies,current.Companies) &&
                SameNativeRows(baseline.References.Documents,current.References.Documents) &&
                SameNativeRows(baseline.References.Agreements,current.References.Agreements),
                "existing native references/policy changed");
            if(expected is null)
            {
                Preserve(baseline,current,baseline.Companies.Rows,journal);
                return;
            }
            Need(SameRows(baseline.Companies.Rows,current.Companies.Rows.Where(c=>c.Id!=id).ToArray()) &&
                SameRows([expected],current.Companies.Rows.Where(c=>c.Id==id).ToArray()) &&
                current.Card.LegalCompanies.SingleOrDefault(c=>c.Id==id)==
                    new SqlServerAgreements.Company(id,name,legal,"QA post","QA signer") &&
                SameCard(baseline.Card,current.Card with {LegalCompanies=current.Card.LegalCompanies.Where(c=>c.Id!=id).ToArray()}),
                "unexpected original directory/legal change or missing exact generated company");
        }
        T Capture<T>(CompanyWindow dialog,string kind,string field,long target) where T:class,ISqlWriteAdapter
        {
            var pending=F<object?>(dialog,"_pendingContact");
            Need(pending is not null,"actual pending company lifecycle command absent; no replay");
            var adapter=P<ISqlWriteAdapter>(pending!,"Adapter") as T;
            var intent=P<SqlWriteIntent>(pending!,"Intent");
            var sameOwner=adapter switch
            {
                SqlCompanyCreateCommand create=>create.FixtureNonce==nonce&&ReferenceEquals(create.Intent,intent),
                SqlCompanyMetadataCommand meta=>meta.FixtureNonce==nonce&&ReferenceEquals(meta.Intent,intent),
                SqlCompanyDeleteCommand remove=>remove.FixtureNonce==nonce&&ReferenceEquals(remove.Intent,intent),
                _=>false
            };
            Need(adapter is not null && adapter.Kind==kind && sameOwner &&
                intent.ClientSessionId==session && intent.ProtocolEpoch==epoch &&
                intent.Kind==kind && !P<bool>(pending!,"Undo") && intent.Changes.Count==1 &&
                intent.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Company,target,field),
                "wrong typed company lifecycle intention");
            return adapter!;
        }
        void ConfirmDeletion(CompanyWindow dialog,Button delete,bool yes)
        {
            Exception? error=null;bool handled=false;
            CostTabToolbarChecks.OpenModal<Window>(()=>Click(delete),prompt=>
            {
                try
                {
                    Need(ReferenceEquals(prompt.Owner,dialog)&&prompt.Title=="\u041e\u0440\u0433\u0430\u043d\u0438\u0437\u0430\u0446\u0438\u0438" &&
                        CostTabToolbarChecks.Walk<TextBlock>(prompt).Any(t=>t.Text=="\u0423\u0434\u0430\u043b\u0438\u0442\u044c \u00ab"+name+"\u00bb?"),
                        "unexpected confirmation; never approve");
                    var buttons=CostTabToolbarChecks.Walk<Button>(prompt).ToArray();
                    var cancel=buttons.Single(b=>Equals(b.Content,"\u041e\u0442\u043c\u0435\u043d\u0430"));
                    var apply=buttons.Single(b=>Equals(b.Content,"\u0423\u0434\u0430\u043b\u0438\u0442\u044c"));
                    Need(cancel.IsDefault&&!apply.IsDefault&&cancel.IsEnabled&&apply.IsEnabled,
                        "actual default-safe generated company confirmation unavailable");
                    handled=true;Click(yes?apply:cancel);
                }
                catch(Exception ex){error=ex;if(ReferenceEquals(prompt.Owner,dialog))prompt.Close();}
            });
            if(error is not null)throw new InvalidOperationException("company confirmation failed",error);
            Need(handled,"company deletion confirmation not handled");
        }
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            var dialog=Application.Current.Windows.OfType<CompanyWindow>().SingleOrDefault(w=>w.Owner==shell);
            if(dialog is null||!dialog.IsLoaded)return;
            try
            {
                Need(owner is null||ReferenceEquals(owner,dialog),"unexpected replacement company dialog");
                owner=dialog;
                // The normal owner may be held by its own refusal modal. Catch
                // only the exact newly owned create-error popup before the busy
                // gate, log its message, and terminate without replying/replay.
                if(diagnostic&&phase==2)
                {
                    var errorWindows=Application.Current.Windows.OfType<Window>()
                        .Where(w=>w.IsVisible&&ReferenceEquals(w.Owner,dialog)).ToArray();
                    if(errorWindows.Length!=0)
                    {
                        Need(errorWindows.Length==1,"ambiguous generated-company popup");
                        var error=errorWindows[0];
                        Need(error.Title=="\u041a\u043e\u043d\u0442\u0430\u043a\u0442\u044b \u043e\u0440\u0433\u0430\u043d\u0438\u0437\u0430\u0446\u0438\u0438" ||
                            error.Title=="\u041d\u043e\u0432\u0430\u044f \u043e\u0440\u0433\u0430\u043d\u0438\u0437\u0430\u0446\u0438\u044f",
                            "unrecognized generated-company popup; no interaction");
                        var texts=CostTabToolbarChecks.Walk<TextBlock>(error).Select(t=>t.Text).Take(4);
                        Console.Error.WriteLine("FINAL_QA_COMPANY_CREATE_REFUSAL "+string.Join(" | ",texts));
                        Console.Error.Flush();Environment.Exit(1);
                    }
                }
                var cursor=F<SqlWriteFeedCursor?>(dialog,"_companiesCursor");
                if(cursor is null||F<ReferenceWindowOperation>(dialog,"_operation").IsBusy||F<bool>(dialog,"_loading"))return;
                Need(cursor.IsCompletedContinuationOf(baseline.Companies.Cursor) && F<object?>(dialog,"_pendingContact") is null,
                    "actual lifecycle owner not current");
                var rows=F<IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry>>(dialog,"_companies");
                var list=F<ListBox>(dialog,"_list");
                var fields=F<Dictionary<string,TextBox>>(dialog,"_fields");
                var save=F<Button>(dialog,"_contactSave");var add=F<Button>(dialog,"_newCompanyButton");
                var delete=F<Button>(dialog,"_deleteCompanyButton");
                Need(ReferenceEquals(list.ItemsSource,rows)&& !F<Button>(dialog,"_contactUndoButton").IsEnabled &&
                    !F<Button>(dialog,"_contactRedoButton").IsEnabled,"unsupported non-contact inverse exposed");
                if(phase==0)
                {
                    Need(SameRows(rows,baseline.Companies.Rows)&&!F<bool>(dialog,"_dirty"),"initial directory differs");
                    session=F<Guid>(dialog,"_contactSession");Need(session!=Guid.Empty,"missing actual company owner");
                    list.SelectedItem=rows.Single(r=>r.Id==CompanyId);
                    Need(!delete.IsEnabled&&fields["Address"].IsReadOnly&&add.IsEnabled,
                        "used signed company metadata/delete guard weakened");
                    phase=1;Click(add);return;
                }
                if(phase==1)
                {
                    Need(F<bool>(dialog,"_creatingCompany")&&F<long>(dialog,"_editingId")==0&&list.SelectedItem is null &&
                        fields.Values.All(f=>!f.IsReadOnly)&&!save.IsEnabled&&!delete.IsEnabled&&
                        SameRows(rows,baseline.Companies.Rows),"actual empty creation draft unavailable");
                    fields["Name"].Text=name;fields["Address"].Text=address;fields["InnKpp"].Text="QA";
                    fields["LegalFull"].Text=legal;fields["Phone"].Text="123";fields["Email"].Text="qa@example.invalid";
                    fields["Vat"].Text="22";fields["SignerPost"].Text="QA post";fields["SignerName"].Text="QA signer";
                    Need(save.IsEnabled&&F<bool>(dialog,"_dirty")&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,
                        "draft save not admitted or premature write");
                    using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        var bytes=Encoding.UTF8.GetBytes($"session={session:D} epoch={epoch:D} generated-company-only");
                        file.Write(bytes);file.Flush(true);
                    }
                    phase=2;
                    if(diagnostic)Volatile.Write(ref createProbe,1);
                    Click(save);
                    creation=Capture<SqlCompanyCreateCommand>(dialog,SqlCompanyCreateCommand.FixtureKind,"company_creation",1);
                    Need(creation.Intent.Changes[0].Expected.MatchesNative(null),"creation is not exact generated insert");
                    Console.WriteLine($"FINAL_QA_COMPANY_LIFECYCLE_SUBMITTED phase=create operation={creation.Intent.OperationId:D}");Console.Out.Flush();
                    return;
                }
                Need(!F<bool>(dialog,"_dirty")&&!save.IsEnabled,"confirmed company lifecycle failed to settle clean");
                if(phase==2)
                {
                    Volatile.Write(ref createProbe,0);
                    var receipt=ReadReceipt(cs,nonce,creation!.Intent,generated:true);
                    id=creation.DecodeConfirmedId(receipt.GeneratedIdentity,null);
                    Need(id>0&&baseline.Companies.Rows.All(c=>c.Id!=id),"generated company identity reused original");
                    var current=Native(cs,nonce,cursor);
                    created=current.Companies.Rows.Single(c=>c.Id==id);
                    var native=created.NativeContacts;
                    Need(created is {Uses:0,AgreementUses:0,Order:2,Logo:null,VatRate:22}&&created.Name==name&&
                        created.Address==address&&created.InnKpp=="QA"&&created.LegalFull==legal&&
                        created.Email=="qa@example.invalid"&&created.Phone=="123"&&created.SignerPost=="QA post"&&
                        created.SignerName=="QA signer"&&native is {Form:{}}&&native.Form.Vat.MatchesNative(22d)&&
                        native.Name==name&&native.Phone=="123"&&native.Email=="qa@example.invalid"&&
                        native.Form.Address==address&&native.Form.InnKpp=="QA"&&native.Form.LegalFull==legal&&
                        native.Form.SignerPost=="QA post"&&native.Form.SignerName=="QA signer"&&
                        native.Form.Order.Value is (int or long)&&Convert.ToInt64(native.Form.Order.Value)==2&&native.Form.LogoDigest is null&&
                        ReferenceEquals(list.SelectedItem,rows.Single(r=>r.Id==id))&&delete.IsEnabled&&
                        !fields["Address"].IsReadOnly,"new exact generated company/readback differs");
                    CheckNative(current,1,created);
                    Console.WriteLine($"FINAL_QA_COMPANY_LIFECYCLE_CREATE generated_id={id} receipt=true journal=1");
                    fields["Address"].Text=editedAddress;
                    Need(save.IsEnabled&&!delete.IsEnabled,"dirty unused metadata did not admit Save");
                    phase=3;Click(save);
                    metadata=Capture<SqlCompanyMetadataCommand>(dialog,SqlCompanyMetadataCommand.FixtureKind,"company_metadata",id);
                    var originalNative=created.NativeContacts!;
                    var wanted=SqlCompanyContactCommand.WithForm(id,originalNative.Name,originalNative.Phone,originalNative.Email,
                        originalNative.Form! with {Address=editedAddress});
                    Need(metadata.Intent.OperationId!=creation.Intent.OperationId&&metadata.Original.Item==originalNative&&metadata.Desired==wanted,
                        "actual metadata changed unrelated native requisites");
                    return;
                }
                if(phase==3)
                {
                    var receipt=ReadReceipt(cs,nonce,metadata!.Intent);
                    var current=Native(cs,nonce,cursor);
                    edited=created! with {Address=editedAddress,NativeContacts=metadata.Desired};
                    CheckNative(current,2,edited);
                    Need(receipt.Changes.Single().Before.MatchesNative(SqlCompanyContactCommand.FullDigest(created.NativeContacts!))&&
                        receipt.Changes.Single().After.MatchesNative(SqlCompanyContactCommand.FullDigest(metadata.Desired))&&
                        fields["Address"].Text==editedAddress&&delete.IsEnabled&&ReferenceEquals(list.SelectedItem,rows.Single(r=>r.Id==id)),
                        "native metadata receipt or selected new organization differs");
                    Console.WriteLine("FINAL_QA_COMPANY_LIFECYCLE_METADATA exact_address=true receipt=true journal=2");
                    phase=4;ConfirmDeletion(dialog,delete,false);return;
                }
                if(phase==4)
                {
                    CheckNative(Native(cs,nonce,cursor),2,edited);
                    Need(delete.IsEnabled&&ReferenceEquals(list.SelectedItem,rows.Single(r=>r.Id==id)),
                        "Cancel changed exact unused organization");
                    phase=5;ConfirmDeletion(dialog,delete,true);
                    deletion=Capture<SqlCompanyDeleteCommand>(dialog,SqlCompanyDeleteCommand.FixtureKind,"company_delete",id);
                    Need(deletion.Original.Item==edited!.NativeContacts&&deletion.Intent.OperationId!=creation!.Intent.OperationId&&
                        deletion.Intent.OperationId!=metadata!.Intent.OperationId,"delete did not freeze exact own generated row");
                    return;
                }
                Need(phase==5&&rows.All(r=>r.Id!=id),"unexpected lifecycle terminal state");
                var removed=ReadReceipt(cs,nonce,deletion!.Intent);
                Need(removed.Changes.Single().Before.MatchesNative(SqlCompanyContactCommand.FullDigest(edited!.NativeContacts!))&&
                    removed.Changes.Single().After.MatchesNative(null),"exact physical deletion receipt absent");
                final=Native(cs,nonce,cursor);CheckNative(final,3,null);
                Need(!File.Exists(guardPath),"forbidden global meta.rev");
                phase=6;timer.Stop();
                Click(RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog).Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c")));
            }
            catch(Exception ex){timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);}
        };
        timer.Start();
        try{entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,entry));}
        finally
        {
            timer.Stop();menu.IsSubmenuOpen=false;
            if(diagnostic)AppDomain.CurrentDomain.FirstChanceException-=observe;
        }
        Need(phase==6&&owner is not null&&final is not null&&!Application.Current.Windows.OfType<CompanyWindow>().Any(w=>w.Owner==shell),
            "actual company lifecycle/clean close incomplete");
        CheckNative(Native(cs,nonce,final!.Companies.Cursor),3,null);
        Console.WriteLine("FINAL_QA_COMPANY_LIFECYCLE_RESULT create=true metadata=true deletion_cancel=true deletion=true durable_receipts=3 journal=0->1->2->3 generated_id_verified=true original_directory_restored=true signed_links_unchanged=true clean_close=true meta_rev=0 no_external_file_or_message=true no_invented_undo=true");
        return 0;
    }

}
