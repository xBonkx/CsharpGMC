using System.Data;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real primary sidebar New KP, on ONE reviewed installed disposable copy.
// A read-only native object lock holds the actual writer just long enough
// to observe its immutable pending command. No direct write, replay, DDL,
// legacy route, private admission injection or compensating deletion.
internal static class RuntimeEmptyKpCreationUIChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_KpEmptyCreate_20261225";
    private static readonly Guid DatabaseId=Guid.Parse("7cee5351-8964-4e5f-9088-d17588968c9e");
    private const string Deployment="ed37184c9cc247a988999ad152c4a514";
    private static readonly Guid Epoch=Guid.Parse("1810dd67-1391-4541-b89a-e124445f9fe4");
    private const int SourceDocument=30072,Owner=1;
    private static readonly SqlEmptyKpCreateCommand.Member[] OriginalFolder=[new(1,1,2),new(24,2,2),new(30072,3,null)];
    private const long Company=2;
    private const double Vat=22d;
    private const string Number="S01-QA-EMPTY-KP-25122026",Date="25.12.2026",Name="S01 QA exact empty KP";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("EMPTY_KP_UI: "+why);}
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T
        ??throw new InvalidOperationException("Missing actual control "+name);
    private static T Wait<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible,"unavailable actual button "+b.Name+" "+b.Content);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static void Input(TextBox t,string text)
    {Need(t.IsEnabled&&t.IsVisible&&!t.IsReadOnly,"unavailable actual text input "+t.Name);t.Focus();t.Text=text;Need(t.Text==text,"actual field not set");}
    private static long Int(SqlDataReader reader,int ordinal)=>Convert.ToInt64(reader.GetValue(ordinal),CultureInfo.InvariantCulture);
    private sealed record Counts(long Contracts,long Objects,long Systems,long Positions,long Acts,long Agreements,long Audit,long Indexes,long Journal);
    private static Counts ReadCounts(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.objects),
              (SELECT COUNT_BIG(*) FROM dbo.systems),(SELECT COUNT_BIG(*) FROM dbo.positions),
              (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.agreements),
              (SELECT COUNT_BIG(*) FROM dbo.change_log),
              (SELECT COUNT_BIG(*) FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts')),
              (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations);
            """,conn,tx);
        using var reader=cmd.ExecuteReader();Need(reader.Read(),"missing baseline counts");
        var result=new Counts(Int(reader,0),Int(reader,1),Int(reader,2),Int(reader,3),Int(reader,4),Int(reader,5),Int(reader,6),Int(reader,7),Int(reader,8));
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous baseline counts");reader.Close();tx.Commit();return result;
    }
    private static bool NativeFolderReady(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        bool ready=SqlEmptyKpFolderIndex.Ready(conn,tx)&&SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default)&&
            SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default).Contains(SqlEmptyKpCreateCommand.FixtureKind);
        tx.Commit();return ready;
    }
    private static long ReadGeneratedId(string cs,string nonce,SqlEmptyKpCreateCommand command,Guid owner)
    {
        var intent=command.Intent;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var sql=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations;
            """,conn);
        using var r=sql.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==intent.OperationId&&r.GetGuid(1)==owner&&
            ((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&r.GetInt32(3)==SqlWriteReceiptCodec.Version&&
            r.GetByte(4)==1&&!r.IsDBNull(5)&&!r.IsDBNull(6),"exact actual confirmed native creation journal missing");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),intent);
        Need(receipt.Changes is [var change]&&change.Target==intent.Changes.Single().Target&&
            change.Before.MatchesNative(null)&&change.After.MatchesNative(intent.OperationId.ToString("N")),"exact empty KP native receipt mismatch");
        var generated=(byte[])r.GetValue(6);Need(!r.Read()&&!r.NextResult(),"more than one native operation");
        return SqlWriteGeneratedIds.Decode(generated,intent,nonce,1).Single();
    }
    private static long VerifyNative(string cs,string nonce,SqlEmptyKpCreateCommand.Basis before,
        SqlWriteFeedCursor floor,long id,SqlServerWorkspace.NewContractData input)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,floor);
        var after=SqlEmptyKpCreateCommand.Read(conn,tx,before.ObjectId,cursor,locked:false,default);
        long order=checked((before.Members.Max(m=>m.Order)??0L)+1);
        Need(cursor.IsCompletedContinuationOf(floor)&&SqlEmptyKpCreateCommand.MatchesMembership(before,after,new(id,order,Company)),
            "created native ID/order is not in the exact original object folder");
        using var sql=new SqlCommand("""
            SELECT c.id,c.object_id,c.kind,c.name,c.number,c.[date],c.vat_rate,c.company_id,c.[order],
                c.base_contract_id,c.agreement_id,c.annex_number,c.stage_of,c.stage_no,c.stage_rest,c.locked,
                c.kp_phase,c.form,c.smr_mode,c.smr_percent,c.smr_amount,c.transport_amount,c.pnr_amount,c.created_at,
                (SELECT COUNT_BIG(*) FROM dbo.systems s WHERE s.contract_id=c.id),
                (SELECT COUNT_BIG(*) FROM dbo.acts a WHERE a.contract_id=c.id),
                (SELECT COUNT_BIG(*) FROM dbo.contracts n WHERE n.stage_of=c.id OR n.base_contract_id=c.id)
            FROM dbo.contracts c WHERE c.id=@id;
            SELECT id,ts,entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log
            WHERE entity=N'contract' AND entity_id=@id AND action=N'create';
            """,conn,tx);
        sql.Parameters.AddWithValue("@id",id);
        using var r=sql.ExecuteReader();
        Need(r.Read()&&Int(r,0)==id&&Int(r,1)==before.ObjectId&&r.GetString(2)=="kp"&&
            r.GetString(3)==input.Name&&r.GetString(4)==input.Number&&r.GetString(5)==input.Date&&r.GetDouble(6)==Vat&&
            Int(r,7)==Company&&Int(r,8)==order&&r.IsDBNull(9)&&r.IsDBNull(10)&&r.GetString(11)==""&&r.IsDBNull(12)&&r.IsDBNull(13)&&
            !Convert.ToBoolean(r.GetValue(14))&&!Convert.ToBoolean(r.GetValue(15))&&r.GetString(16)=="volumes"&&r.GetString(17)==""&&
            r.GetString(18)=="sum"&&Convert.ToDouble(r.GetValue(19))==0d&&Convert.ToDouble(r.GetValue(20))==0d&&
            Convert.ToDouble(r.GetValue(21))==0d&&Convert.ToDouble(r.GetValue(22))==0d&&!r.IsDBNull(23)&&
            Int(r,24)==0&&Int(r,25)==0&&Int(r,26)==0&&!r.Read()&&r.NextResult(),"native empty KP header/dependencies mismatch");
        Need(r.Read()&&Int(r,0)>0&&!r.IsDBNull(1)&&r.GetString(2)=="contract"&&Int(r,3)==id&&r.GetString(4)=="create"&&
            r.GetString(5)==before.Name+": "+Documents.ContractTitleText("kp",input.Number,input.Date,input.Name)&&Int(r,6)==id&&Int(r,7)==before.ObjectId,
            "exact native creation audit mismatch");
        long audit=Int(r,0);Need(!r.Read()&&!r.NextResult(),"duplicate creation audit");r.Close();tx.Commit();return audit;
    }

    internal static int Run()
    {
        Application? app=null;MainWindow? window=null;
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        try
        {
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId&&
                Env("GMC_COST_DEPLOYMENT")==Deployment&&Guid.Parse(Env("GMC_COST_EPOCH"))==Epoch,"only the exact installed synthetic KP fixture");
            string cs=Env("GMC_SMETA_SQL_CONNECTION");var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var source=lease.Documents.Single(d=>d.Id==SourceDocument);
            var obj=lease.Objects.Single(o=>o.Id==source.ObjectId&&!o.Archived);
            Need(source is {ObjectId:Owner,Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null}&&obj.Id==Owner&&
                source.LegalIdentity?.AgreementId is null&&lease.Cursor.ProtocolEpoch==Epoch&&NativeFolderReady(cs,lease.Nonce),
                "exact active ordinary source or administrative folder index/typed kind missing (never prepare from button)");
            var nativeCounts=ReadCounts(cs,lease.Nonce);Need(nativeCounts.Journal==0,"fixture already used; no replay");
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();
            Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"actual runtime workspace"),"workspace startup failed");
            window.RetentionOpen(SourceDocument);var host=Named<ContentControl>(window,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView page&&page.IsLoaded&&page.CanTransferDocument&&
                Member(page,"_estimate") is EstimateDocument {ContractId:SourceDocument},"actual existing KP on selected folder");
            Need(Member(window,"CurrentMode") is NavigationMode.Kp&&Member(window,"ScopedShellNonce") is string nonce&&nonce==lease.Nonce&&
                Member(window,"ScopedShellCursor") is SqlWriteFeedCursor sealedCursor&&!sealedCursor.IsPartial&&sealedCursor.ProtocolEpoch==Epoch&&
                Member(window,"_emptyKpPending") is null&&Member(window,"_emptyKpBusy") is false,"actual current scoped KP shell required");
            var floor=(SqlWriteFeedCursor)Member(window,"ScopedShellCursor")!;
            var basis=Wait(SqlEmptyKpCreateCommand.CaptureAsync(cs,lease.Nonce,obj.Id,floor),"read-only exact native folder basis");
            Need(basis.ObjectId==Owner&&basis.Name==obj.Name&&basis.Form==""&&basis.Members.SequenceEqual(OriginalFolder)&&
                basis.NativeCompanies.Single(c=>c.Display.Id==Company).VatBits==BitConverter.DoubleToInt64Bits(Vat)&&
                basis.Cursor.IsCompletedContinuationOf(floor),"native selected folder/company mismatch");
            var button=Named<Button>(window,"NewObjectButton");Need(Equals(button.Content,"Новое КП"),"actual sidebar KP caption not current");
            var selected=Member(window,"_selectedObject");Need(selected is null||selected is ObjectRow current&&current.Id==obj.Id,"wrong visible folder");
            bool pickerRequired=selected is null,picked=false,formAccepted=false;
            var input=new SqlServerWorkspace.NewContractData("kp",Number,Date,Name,Company,null);
            SqlEmptyKpCreateCommand? actual=null;Guid ownSession=(Guid)Member(window,"_emptyKpSession")!;
            Need(ownSession!=Guid.Empty,"actual UI session missing");
            // Bound the *test process only*. Never answer unrelated modal
            // warnings or invoke a second click on an unknown result.
            int stopped=0;string phase="before_sidebar";
            void Phase(string current){phase=current;Console.WriteLine("EMPTY_KP_UI_PHASE "+current);Console.Out.Flush();}
            var seen=new HashSet<Window>();
            // Capture and parent picker must run without an artificial row
            // hold. Acquire only when the exact protected form is ready to
            // submit, then observe the actual pending command before ACK.
            SqlConnection? heldConn=null;SqlTransaction? heldTx=null;
            void HoldExactParent()
            {
                Need(heldConn is null&&heldTx is null,"duplicate synthetic writer hold");
                Phase("before_exact_writer_hold");
                heldConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                heldTx=heldConn.BeginTransaction(IsolationLevel.Serializable);
                using var hold=new SqlCommand("SELECT id,name FROM dbo.objects WITH(XLOCK,HOLDLOCK) WHERE id=@object AND archived=0 AND (form IS NULL OR form=N'');",heldConn,heldTx);
                hold.Parameters.AddWithValue("@object",obj.Id);hold.CommandTimeout=5;
                using var r=hold.ExecuteReader();Need(r.Read()&&Int(r,0)==obj.Id&&r.GetString(1)==obj.Name&&!r.Read(),"could not hold exact synthetic parent row");
                Phase("exact_writer_held");
            }
            void ReleaseHold()
            {
                try{heldTx?.Rollback();}
                finally{heldTx?.Dispose();heldConn?.Dispose();heldTx=null;heldConn=null;}
            }
            bool Owned(Window w)
            {
                for(var owner=w.Owner;owner is not null;owner=owner.Owner)if(ReferenceEquals(owner,window))return true;
                return false;
            }
            using var watchdog=new System.Threading.Timer(_=>
            {
                if(Interlocked.CompareExchange(ref stopped,1,0)!=0)return;
                Console.Error.WriteLine("EMPTY_KP_UI timed out phase="+phase+"; inspect exact native journal; no retry or unrelated modal dismissal");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                try
                {
                    var owned=Application.Current.Windows.Cast<Window>().Where(w=>w.IsVisible&&w.IsLoaded&&Owned(w)).ToArray();
                    foreach(var dialog in owned.Where(seen.Add))
                    {
                        Console.WriteLine($"EMPTY_KP_UI_MODAL type={dialog.GetType().Name} owner={dialog.Owner?.GetType().Name} title={dialog.Title}");
                        // Log only a visible warning owned by this test shell
                        // or its actual new-KP form; never dismiss it.
                        if(dialog.GetType()==typeof(Window))
                        {
                            string message=string.Join(" | ",Visuals<TextBlock>(dialog).Select(t=>t.Text).Where(t=>!string.IsNullOrWhiteSpace(t)).Distinct());
                            Console.WriteLine("EMPTY_KP_UI_OWNED_WARNING "+message[..Math.Min(message.Length,500)]);
                        }
                        Console.Out.Flush();
                    }
                    if(owned.Length!=1)return;
                    if(owned[0] is SectionPickerDialog picker&&!picked)
                    {
                        Need(pickerRequired&&picker.Title=="Новое КП","unexpected actual parent picker");
                        var combo=Visuals<ComboBox>(picker).Single();
                        combo.SelectedItem=combo.Items.Cast<object>().Single(x=>Member(x,"Id") is long id&&id==obj.Id);
                        Need(picker.SelectedSectionId==obj.Id,"object picker did not select exact native ID");
                        picked=true;Phase("exact_parent_picker_selected");Click(Visuals<Button>(picker).Single(b=>Equals(b.Content,"Продолжить")));
                    }
                    else if(owned[0] is ContractDialog form&&!formAccepted)
                    {
                        Need((!pickerRequired||picked)&&form.Title=="Создание документа"&&Named<TextBlock>(form,"ObjectText").Text==obj.Name&&
                            !Named<ComboBox>(form,"KindCombo").IsEnabled&&Member(Named<ComboBox>(form,"KindCombo").SelectedItem,"Key") is string kind&&kind=="kp"&&
                            Named<RadioButton>(form,"EmptyRadio").IsChecked==true&&!Named<RadioButton>(form,"CopyRadio").IsEnabled&&
                            Named<Button>(form,"ImportExcelButton").Visibility==Visibility.Collapsed,"actual new KP form is not the protected empty route");
                        Input(Named<TextBox>(form,"NumberBox"),Number);Input(Named<TextBox>(form,"DateBox"),Date);Input(Named<TextBox>(form,"NameBox"),Name);
                        var companies=Named<ComboBox>(form,"CompanyCombo");companies.SelectedItem=companies.Items.Cast<object>().Single(c=>Member(c,"Id") is long id&&id==Company);
                        Need(form.SelectedCompanyId==Company,"actual company selection mismatch");
                        var create=Named<Button>(form,"OkButton");Need(Equals(create.Content,"Создать"),"wrong actual form action");
                        Phase("exact_empty_form_ready");HoldExactParent();
                        formAccepted=true;Click(create);Phase("actual_create_click_returned");
                        Need(form.Result is {Kind:"kp",CopyFrom:null,BaseContractId:null,AgreementId:null,AnnexNumber:""} result&&
                            result.Number==Number&&result.Date==Date&&result.Name==Name&&result.CompanyId==Company&&!form.ImportExcelRequested,"actual form accepted another proposal");
                    }
                }
                catch(Exception ex)
                {
                    timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);
                }
            };
            try
            {
                try
                {
                    Phase("actual_sidebar_click picker_required="+pickerRequired);timer.Start();Click(button);
                    Phase("actual_sidebar_click_returned");
                    Program.PumpUntil(()=>formAccepted&&Member(Member(window,"_emptyKpPending"),"Command") is SqlEmptyKpCreateCommand,"actual native command admitted before ACK");
                    Need(heldTx is not null,"actual typed command escaped before the exact writer hold");
                    actual=(SqlEmptyKpCreateCommand)Member(Member(window,"_emptyKpPending"),"Command")!;
                    var intent=actual.Intent;Phase("actual_pending_intent operation="+intent.OperationId);
                    var expected=new SqlEmptyKpCreateCommand(lease.Nonce,basis,input,intent.OperationId,ownSession).Intent;
                    Need(intent.ClientSessionId==ownSession&&intent.Kind==SqlEmptyKpCreateCommand.FixtureKind&&intent.ProtocolEpoch==Epoch&&
                        intent.RequestFingerprint==expected.RequestFingerprint&&intent.Changes is [var change]&&
                        change.Target==new SqlWriteTarget(SqlWriteEntity.Object,obj.Id,"empty_kp_create")&&change.Expected.MatchesNative(null)&&
                        change.Desired.MatchesNative(intent.OperationId.ToString("N"))&&Member(Member(window,"_emptyKpPending"),"Confirmed") is null&&
                        ReadCounts(cs,lease.Nonce)==nativeCounts,"wrong actual immutable command or native ACK escaped before release");
                    Console.WriteLine($"EMPTY_KP_UI submitted owner={obj.Id} source={SourceDocument} operation={intent.OperationId} picker={picked} no_ack=true exact_intent=true");
                }
                finally{ReleaseHold();Phase("writer_hold_released");}
                Program.PumpUntil(()=>Member(window,"_emptyKpBusy") is false&&Member(window,"_emptyKpPending") is null&&
                    Member(window,"_openDocumentId") is int opened&&opened!=SourceDocument&&host.Content is EstimateView page&&page.IsLoaded&&page.CanTransferDocument&&
                    Member(page,"_estimate") is EstimateDocument doc&&doc.ContractId==opened,"native creation and actual new estimate open");
            }
            finally{timer.Stop();Interlocked.Exchange(ref stopped,1);}
            Need(actual is not null,"actual typed native command missing");
            long generated=ReadGeneratedId(cs,lease.Nonce,actual!,ownSession);
            Need(generated is >0 and <=int.MaxValue&&basis.Members.All(m=>m.Id!=generated),"native generated identity was not new");
            var created=Member(window,"_docs") is IEnumerable<DocRow> docs?docs.Single(d=>d.Id==generated):throw new InvalidOperationException("Actual published navigation missing");
            Need(created.ObjectId==obj.Id&&created.Kind=="kp"&&created.Number==Number&&created.Date==Date&&created.Name==Name&&created.CompanyId==Company&&
                !created.Locked&&!created.IsStage&&!created.IsKpArchived&&created.LegalIdentity?.AgreementId is null&&created.Positions==0&&created.Total==0m&&
                Member(window,"_openDocumentId") is int openedId&&openedId==generated&&host.Content is EstimateView editor&&
                Member(editor,"_estimate") is EstimateDocument document&&document.ContractId==generated&&document.Positions==0&&document.Systems==0&&
                document.Totals.Total==0m&&document.VatRate==(decimal)Vat&&!document.Locked&&!editor.HasUnsettledCacheWrites&&
                Member(window,"ScopedShellCursor") is SqlWriteFeedCursor currentCursor&&currentCursor.IsCompletedContinuationOf(floor),"actual new empty estimate/navigation disagreed with native generated identity");
            long audit=VerifyNative(cs,lease.Nonce,basis,floor,generated,input);
            var expectedCounts=nativeCounts with{Contracts=nativeCounts.Contracts+1,Audit=nativeCounts.Audit+1,Journal=1};
            Need(ReadCounts(cs,lease.Nonce)==expectedCounts&&NativeFolderReady(cs,lease.Nonce),"creation changed unrelated native objects or folder index");
            var createdPage=(EstimateView)host.Content;
            Need(!Named<Button>(createdPage,"UndoButton").IsEnabled&&!Named<Button>(createdPage,"RedoButton").IsEnabled,
                "new document must not pretend its empty row history supports deleting creation");
            window.Close();window=null;
            Need(ReadCounts(cs,lease.Nonce)==expectedCounts,"normal close repeated or changed native creation");
            Console.WriteLine($"EMPTY_KP_UI_RESULT owner={obj.Id} source={SourceDocument} created={generated} audit={audit} actual_sidebar=true exact_native_receipt=true exact_generated_id=true folder_index_ready=true exact_empty_open=true journal=1 creation_undo_supported=false no_ddl=true");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);Console.Error.Flush();
            // Never trigger the original close recovery or repeat an
            // unresolved write just to clean up a failed test process.
            if(window is not null&&(Member(window,"_emptyKpPending") is not null||Member(window,"_emptyKpBusy") is true))Environment.Exit(1);
            return 1;
        }
        finally{window?.Close();app?.Shutdown();}
    }
}
