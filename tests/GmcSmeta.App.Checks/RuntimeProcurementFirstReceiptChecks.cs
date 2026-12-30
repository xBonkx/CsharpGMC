using System.Collections;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// 703: actual first shop arrival on one independent root and own stock-history
// cancellation. Exact installed test copy, no retry after the attempt marker.
internal static partial class RuntimeProcurementFirstReceiptChecks
{
    private enum Scenario { FirstOnly, Positive, Stale, LegacyFirst, LegacyRefusal, Manufactured, ThirdPositive, ThirdOldSetup, ThirdOldRefusal, ThirdRedoRefusal, ThirdStale }
    private sealed record Fixture(string Root,string Database,string Deployment,Guid DatabaseId,Guid Epoch,bool Partial,
        bool Next=false,Scenario Variant=Scenario.FirstOnly,bool Third=false);
    private static readonly Fixture Full=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-first-receipt-fixture-2812q","GmcSmetaPilot_Test_Dot_ProcurementFirstReceipt_20261228Q","2359e7b407d544e3b281d1bc13f54307",Guid.Parse("a6235e21-903d-453e-867d-e609e4b94353"),Guid.Parse("478a157e-1d61-4a31-8fac-399b8d2a7c57"),false);
    private static readonly Fixture Partial=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-first-receipt-fixture-2812ac","GmcSmetaPilot_Test_Dot_ProcurementFirstReceipt_20261228AC","173516d4b0ee45749c6eb63e52cd9843",Guid.Parse("4b6fa724-39f3-406c-b3cc-313eada4b236"),Guid.Parse("336972d9-e4fb-4b5b-a41b-ee08e6d523eb"),true);
    private const string NextRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-next-receipt-fixture-3012-v2d";
    private const string NextDatabase="GmcSmetaPilot_Test_Dot_ProcurementNextReceipt_20261230V2D";
    private const string StaleRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-next-receipt-fixture-3012-v2-stale-d";
    private const string StaleDatabase="GmcSmetaPilot_Test_Dot_ProcurementNextReceipt_20261230V2StaleD";
    private const string LegacyRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-next-receipt-fixture-3012-v1";
    private const string LegacyDatabase="GmcSmetaPilot_Test_Dot_ProcurementNextReceipt_20261230V1";
    private static Fixture ReadNextBinding(string manifest,Scenario variant)
    {
        // Each branch is bound to an independently restored GUID; the
        // consumed positive fixture must not be used by a negative case.
        var (root,database,expected)=variant switch
        {
            Scenario.Positive=>(NextRoot,NextDatabase,Guid.Parse("E7DE6E9F-E695-436A-9BE7-8F281D228E09")),
            Scenario.Stale=>(StaleRoot,StaleDatabase,Guid.Parse("315EE27E-C830-44A5-B6A0-AC972F834483")),
            Scenario.LegacyFirst or Scenario.LegacyRefusal=>(LegacyRoot,LegacyDatabase,Guid.Parse("4E2078E3-D0CB-4445-8BD9-E64E413CCAAA")),
            Scenario.Manufactured=>(ManufacturedRoot,ManufacturedDatabase,ManufacturedDatabaseId),
            _=>throw new InvalidOperationException("Explicit receipt fixture variant required")
        };
        Need(Path.GetFullPath(manifest)==Path.Combine(root,"approved-target.json"),"next receipt fixture path mismatch");
        using var binding=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"next-approved-binding.json")));
        var b=binding.RootElement;
        Need(b.GetProperty("Database").GetString()==database,"next receipt database binding mismatch");
        var deployment=b.GetProperty("Deployment").GetString()??"";
        var id=b.GetProperty("DatabaseGuid").GetGuid();var epoch=b.GetProperty("Epoch").GetGuid();
        Need(id==expected&&epoch!=Guid.Empty&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment),"next receipt pin malformed");
        return new(root,database,deployment,id,epoch,true,variant!=Scenario.LegacyFirst,variant);
    }
    private const string ThirdRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-third-receipt-fixture-3012";
    private const string ThirdDatabase="GmcSmetaPilot_Test_Dot_ProcurementThirdReceipt_20261230P47";
    private static Fixture ReadThirdBinding(string manifest)
    {
        Need(Path.GetFullPath(manifest)==Path.Combine(ThirdRoot,"approved-target.json"),"third fixture exact path required");
        using var target=JsonDocument.Parse(File.ReadAllText(manifest));
        using var binding=JsonDocument.Parse(File.ReadAllText(Path.Combine(ThirdRoot,"third-approved-binding.json")));
        var b=binding.RootElement;var t=target.RootElement;
        var id=b.GetProperty("DatabaseGuid").GetGuid();var epoch=b.GetProperty("Epoch").GetGuid();
        var deployment=b.GetProperty("Deployment").GetString()??"";
        Need(b.GetProperty("Database").GetString()==ThirdDatabase&&t.GetProperty("Database").GetString()==ThirdDatabase&&
            Guid.Parse(t.GetProperty("DatabaseGuid").GetString()??"")==id&&id!=Guid.Empty&&epoch!=Guid.Empty&&
            id!=Full.DatabaseId&&id!=Partial.DatabaseId&&id!=ManufacturedDatabaseId&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment),"third fixture exact independent GUID/binding required");
        return new(ThirdRoot,ThirdDatabase,deployment,id,epoch,true,true,Scenario.ThirdPositive,true);
    }

    private static Fixture FixtureForRun=Full;
    private static string AttemptFile=>FixtureForRun.Variant switch
    {
        Scenario.LegacyFirst=>"wpf-v1-first-attempt.json",
        Scenario.LegacyRefusal=>"wpf-v1-refusal-attempt.json",
        Scenario.ThirdOldSetup=>"wpf-third-old-setup-attempt.json",
        Scenario.ThirdOldRefusal=>"wpf-third-old-refusal-attempt.json",
        _=>"wpf-attempt.json"
    };
    private static string Root=>FixtureForRun.Root;private static string Database=>FixtureForRun.Database;private static string Deployment=>FixtureForRun.Deployment;
    private static Guid DatabaseId=>FixtureForRun.DatabaseId;private static Guid Epoch=>FixtureForRun.Epoch;
    private const int ObjectId=30021,DocumentId=40075,SystemId=52991;
    private const long Position=81362,Peer=81363,Procurement=4661,PeerProcurement=4662;
    private static string Document=>FixtureForRun.Partial?"Приход QA partial AC":"из цеха QA 703Q";
    private static string ReceiptMenu=>FixtureForRun.Partial?"Пришло на склад…":"Изготовлено → на склад…";
    private static decimal ReceiptQuantity=>FixtureForRun.Partial?6.25m:15m;
    private static string ReceiptStatus=>FixtureForRun.Partial?"part_stock":"stock";
    private const string Note="QA first receipt note";
    private const string NextDocument="QA second receipt V2";
    private const string NextNote="QA own second receipt";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string message)
    {if(!condition)throw new InvalidOperationException("OWNED_PROCUREMENT_FIRST_RECEIPT "+message);}
    private static T Member<T>(object target,string name)=>(T)(target.GetType().GetField(name,Members)?.GetValue(target)
        ??target.GetType().GetProperty(name,Members)?.GetValue(target)??throw new InvalidOperationException("Missing actual "+name));
    private static T Named<T>(FrameworkElement owner,string name) where T:class=>owner.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Wait<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible&&b.IsLoaded,"actual button unavailable");b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));}

    private static void SelectActualPosition(ProcurementPane pane,Func<bool> ready,ProcurementPreviewRow row)
    {
        var grid=Named<DataGrid>(pane,"BuyGrid");grid.ScrollIntoView(row);grid.UpdateLayout();
        var column=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&c.IsReadOnly).OrderBy(c=>c.DisplayIndex).First();
        Need(GridSelectionScope.SelectSingleCell(grid,new DataGridCellInfo(row,column)),"actual procurement selection not admitted");
        // SelectedCellsChanged intentionally coalesces toolbar/detail
        // publication at DispatcherPriority.Background. Await the
        // real exact published selection, not an arbitrary sleep.
        var button=Named<Button>(pane,"ProcurementStatusButton");
        object? DetailTarget()=>pane.GetType().GetField("_detailTarget",Members)!.GetValue(pane);
        bool SelectionPublished()=>ready()&&!Member<bool>(pane,"_buySelectionQueued")&&
            !Member<bool>(pane,"_buySelectionNeedsResume")&&ReferenceEquals(DetailTarget(),row)&&
            GridSelectionScope.Rows(grid).OfType<ProcurementPreviewRow>().SequenceEqual([row])&&
            button.IsLoaded&&button.IsVisible&&button.IsEnabled;
        try{Program.PumpUntil(SelectionPublished,"actual deferred procurement toolbar/detail selection");}
        catch(TimeoutException)
        {
            Console.Error.WriteLine($"OWNED_FIRST_RECEIPT selection queued={Member<bool>(pane,"_buySelectionQueued")}"+
                $" resume={Member<bool>(pane,"_buySelectionNeedsResume")} actual_detail={ReferenceEquals(DetailTarget(),row)}"+
                $" selected={GridSelectionScope.Rows(grid).Length} status_visible={button.IsVisible} status_enabled={button.IsEnabled}"+
                $" footer={Named<TextBlock>(pane,"FooterText").Text}");
            throw;
        }
    }

    private static void CloseForReopen(ProcurementWindow window,ProcurementPane pane,Func<bool> ready,string label)
    {
        // IsLoaded can remain true on a closed FrameworkElement until the
        // deferred unload. Require the actual Closed event and removal from
        // the live application, not an unloading implementation detail.
        Program.PumpUntil(()=>ready()&&!pane.HasCacheActivity&&!Member<bool>(pane,"_openingScopedReceipt"),label+" settled UI");
        var closed=false;
        EventHandler onClosed=(_,_)=>closed=true;
        window.Closed+=onClosed;
        try
        {
            window.Close();
            try
            {
                Program.PumpUntil(()=>closed&&!window.IsVisible&&
                    !Application.Current.Windows.Cast<Window>().Any(w=>ReferenceEquals(w,window)),label+" actual Closed");
            }
            catch(TimeoutException)
            {
                Console.Error.WriteLine($"OWNED_FIRST_RECEIPT close refused: closed={closed} visible={window.IsVisible} loaded={window.IsLoaded}"+
                    $" pending={pane.HasPendingScopedBuyOutcome} cache={pane.HasCacheActivity}; no close or write retry.");
                throw;
            }
        }
        finally { window.Closed-=onClosed; }
    }

    private static string ExactConnection(string manifest)
    {
        Need(Path.GetFullPath(manifest)==Path.Combine(Root,"approved-target.json")&&
            Environment.MachineName=="WIN-03810OJ4GLM"&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&!File.Exists(Path.Combine(Root,AttemptFile)),
            "fresh exact private fixture required; never replay");
        using var target=JsonDocument.Parse(File.ReadAllText(manifest));
        using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"runtime-evidence","installation-status.json")));
        if(FixtureForRun.Variant==Scenario.LegacyFirst)
            Need(!File.Exists(Path.Combine(Root,"activation.log"))&&!File.Exists(Path.Combine(Root,"legacy-first-confirmed.json"))&&
                !File.Exists(Path.Combine(Root,"wpf-v1-refusal-attempt.json")),"V1 first requires fresh first-only activation");
        if(FixtureForRun.Variant==Scenario.LegacyRefusal)
            Need(File.Exists(Path.Combine(Root,"wpf-v1-first-attempt.json"))&&
                File.Exists(Path.Combine(Root,"legacy-first-confirmed.json"))&&
                File.ReadAllText(Path.Combine(Root,"wpf-v1-first-exit.txt")).Trim()=="0",
                "V1 refusal must follow a separately confirmed first-only process, never repeat it");
        if(FixtureForRun.Variant==Scenario.ThirdOldSetup)
            Need(!File.Exists(Path.Combine(Root,"third-activation.log"))&&!File.Exists(Path.Combine(Root,"third-approved-binding.json"))&&
                !File.Exists(Path.Combine(Root,"third-old-confirmed.json"))&&!File.Exists(Path.Combine(Root,"wpf-third-old-refusal-attempt.json")),
                "old B setup must use the exact first/next-only installation");
        if(FixtureForRun.Variant==Scenario.ThirdOldRefusal)
            Need(File.Exists(Path.Combine(Root,"wpf-third-old-setup-attempt.json"))&&File.Exists(Path.Combine(Root,"third-old-confirmed.json"))&&
                File.Exists(Path.Combine(Root,"wpf-third-old-setup-exit.txt"))&&
                File.ReadAllText(Path.Combine(Root,"wpf-third-old-setup-exit.txt")).Trim()=="0",
                "old B refusal follows separately confirmed J2 setup and official activation, no repeated A/B");
        using var activation=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,
            FixtureForRun.Variant==Scenario.LegacyFirst?"first-activation.log":"activation.log")));
        string Text(JsonElement json,string key)=>json.GetProperty(key).GetString()??"";
        var t=target.RootElement;var i=install.RootElement;var a=activation.RootElement;
        if(FixtureForRun.Next)
        {
            using var firstActivation=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"first-activation.log")));
            Need(Text(firstActivation.RootElement,"Status")=="ADAPTER_ENABLED"&&
                Text(firstActivation.RootElement,"Operation")=="--enable-procurement-first-receipt"&&
                Text(firstActivation.RootElement,"Database")==Database&&a.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&
                a.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean(),"first/next explicit activation receipts absent");
        }
        Need(Text(t,"Database")==Database&&Text(t,"Server")==Environment.MachineName&&Guid.Parse(Text(t,"DatabaseGuid"))==DatabaseId&&
            Text(i,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(i,"Database")==Database&&Guid.Parse(Text(i,"DatabaseGuid"))==DatabaseId&&
            Text(i,"Deployment")==Deployment&&Guid.Parse(Text(i,"Epoch"))==Epoch&&i.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean()&&
            i.GetProperty("ContractVersion").GetInt32()==1&&Text(a,"Status")=="ADAPTER_ENABLED"&&
            Text(a,"Operation")== (FixtureForRun.Next?"--enable-procurement-next-receipt":"--enable-procurement-first-receipt")&&Text(a,"Database")==Database,"installation/activation evidence mismatch");
        if(FixtureForRun.Third)
        {
            using var third=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"third-activation.log")));
            var registration=third.RootElement;
            Need(Text(registration,"Status")=="ADAPTER_ENABLED"&&Text(registration,"Operation")=="--enable-procurement-third-receipt"&&
                Text(registration,"Database")==Database&&registration.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&
                registration.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean(),"exact third optional activation evidence absent");
        }
        var cs=Text(t,"ConnectionString");var exact=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
        using var conn=new SqlConnection(exact.ConnectionString);conn.Open();exact.RequireIdentity(conn);
        return cs;
    }

    private sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Payload,byte[] Generated,byte[] Notification);
    private sealed record Native(string Graph,SqlWriteValue[][] Movements,SqlWriteValue[][] Audit,Journal[] Journal);
    private sealed record NativeScope(int Object,int Contract,int System,bool WholeDocument=false,
        long? AuditProcurementPosition=null,long? ExcludedProcurement=null,bool AllowScalarJournal=false,bool ObjectReturn=false);
    private static Native Read(string cs,string nonce,NativeScope? scope=null)
    {
        scope??=new(ObjectId,DocumentId,SystemId);
        // Bind the same protected production fixture transport. The historical
        // manufactured scenario additionally protects every system of its KP.
        var positionWhere=scope.WholeDocument?"p.system_id IN (SELECT id FROM dbo.systems WHERE contract_id=@doc)":"p.system_id=@sys";
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        if(scope.ObjectReturn)
        {
            Need(SqlServerProcurement.OwnedFirstReceipt.IsObjectReturnEnabled(conn,tx)&&
                SqlServerProcurement.OwnedFirstReceipt.ReviewedObjectReturnShape(conn,tx),
                "native reviewed standalone return adapter/ranges absent");
        }
        else
        {
            Need(SqlServerProcurement.OwnedFirstReceipt.IsEnabled(conn,tx)&&SqlServerProcurement.OwnedFirstReceipt.ReviewedShape(conn,tx),
                "native reviewed first-receipt adapter/ranges absent");
            Need(SqlServerProcurement.OwnedFirstReceipt.IsNextEnabled(conn,tx)==FixtureForRun.Next,
                "native exact first-only/next capability mismatch");
            Need(SqlServerProcurement.OwnedFirstReceipt.IsThirdEnabled(conn,tx)==FixtureForRun.Third,
                "native exact third capability mismatch");
        }
        using var cmd=new SqlCommand($"""
            SELECT * FROM dbo.objects WHERE id=@obj ORDER BY id;
            SELECT * FROM dbo.contracts WHERE id=@doc ORDER BY id;
            SELECT * FROM dbo.systems WHERE contract_id=@doc ORDER BY id;
            SELECT p.* FROM dbo.positions p WHERE {positionWhere} ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                WHERE {positionWhere} AND (@excludedProcurement IS NULL OR pr.id<>@excludedProcurement) ORDER BY pr.id;
            SELECT * FROM dbo.shipments WHERE object_id=@obj ORDER BY id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.positions p ON p.id=sl.position_id WHERE {positionWhere} ORDER BY sl.id;
            SELECT * FROM dbo.acts WHERE contract_id=@doc ORDER BY id;
            SELECT m.id,m.position_id,m.kind,m.[date],m.qty,m.doc,m.shipment_id,m.note,m.[user],m.created_at
                FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id WHERE {positionWhere} ORDER BY m.id;
            SELECT id,ts,[user],entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log
                WHERE contract_id=@doc OR (@auditProcurementPosition IS NOT NULL AND entity=N'procurement' AND entity_id=@auditProcurementPosition) ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity,notification
                FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=scope.Object;cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=scope.Contract;
        cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=scope.System;
        cmd.Parameters.Add("@excludedProcurement",SqlDbType.BigInt).Value=(object?)scope.ExcludedProcurement??DBNull.Value;
        cmd.Parameters.Add("@auditProcurementPosition",SqlDbType.BigInt).Value=(object?)scope.AuditProcurementPosition??DBNull.Value;
        using var r=cmd.ExecuteReader();
        SqlWriteValue[] Row()=>Enumerable.Range(0,r.FieldCount).Select(j=>SqlWriteValue.From(r.IsDBNull(j)?null:r.GetValue(j))).ToArray();
        SqlWriteValue[][] Rows(){var list=new List<SqlWriteValue[]>();while(r.Read())list.Add(Row());return list.ToArray();}
        var graph=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            foreach(var table in new[]{"objects","contracts","systems","positions","procurement","shipments","shipment_lines","acts"})
            {
                SqlWriteBinaryCodec.Text(writer,table);var rows=Rows();writer.Write(rows.Length);
                foreach(var row in rows){writer.Write(row.Length);foreach(var value in row)SqlWriteBinaryCodec.Scalar(writer,value);}
                Need(r.NextResult(),"native graph result missing");
            }
        });
        var movements=Rows();Need(r.NextResult(),"movement result missing");var audit=Rows();Need(r.NextResult(),"audit result missing");
        var journal=new List<Journal>();
        while(r.Read())
        {
            Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&
                (scope.AllowScalarJournal||!r.IsDBNull(6))&&!r.IsDBNull(7),"only exact confirmed receipt allowed");
            journal.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5),
                r.IsDBNull(6)?[]:(byte[])r.GetValue(6),(byte[])r.GetValue(7)));
        }
        Need(!r.NextResult(),"unexpected native result");r.Close();tx.Commit();
        return new(graph,movements,audit,journal.ToArray());
    }
    private static bool SameJournal(Journal a,Journal b)=>a.Operation==b.Operation&&a.Session==b.Session&&
        a.Hash.SequenceEqual(b.Hash)&&a.Payload.SequenceEqual(b.Payload)&&a.Generated.SequenceEqual(b.Generated)&&a.Notification.SequenceEqual(b.Notification);
    private static string SnapshotDigest(Native native)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        SqlWriteBinaryCodec.Text(writer,native.Graph);
        void Rows(SqlWriteValue[][] rows)
        {
            writer.Write(rows.Length);
            foreach(var row in rows){writer.Write(row.Length);foreach(var scalar in row)SqlWriteBinaryCodec.Scalar(writer,scalar);}
        }
        void Bytes(byte[] data){writer.Write(data.Length);writer.Write(data);}
        Rows(native.Movements);Rows(native.Audit);writer.Write(native.Journal.Length);
        foreach(var j in native.Journal)
        {
            writer.Write(j.Operation.ToByteArray());writer.Write(j.Session.ToByteArray());
            Bytes(j.Hash);Bytes(j.Payload);Bytes(j.Generated);Bytes(j.Notification);
        }
    });
    private sealed record LegacyFirstEvidence(Guid DatabaseId,Guid Epoch,string Deployment,Guid Operation,Guid Session,
        long MovementId,long AuditId,string NativeDigest);
    private static LegacyFirstEvidence RequireLegacyFirst(Native native)
    {
        var pin=JsonSerializer.Deserialize<LegacyFirstEvidence>(File.ReadAllText(Path.Combine(Root,"legacy-first-confirmed.json")))
            ??throw new InvalidOperationException("V1 first confirmation missing");
        Need(pin.DatabaseId==DatabaseId&&pin.Epoch==Epoch&&pin.Deployment==Deployment&&pin.Session!=Guid.Empty&&
            pin.Operation!=Guid.Empty&&native.Movements.Length==1&&native.Audit.Length==1&&native.Journal.Length==1&&
            native.Journal[0].Operation==pin.Operation&&native.Journal[0].Session==pin.Session&&
            native.Movements[0][0].Equals(SqlWriteValue.From(pin.MovementId))&&
            native.Movements[0][4].Equals(SqlWriteValue.From(6.25d))&&
            native.Audit[0][0].Equals(SqlWriteValue.From(pin.AuditId))&&SnapshotDigest(native)==pin.NativeDigest,
            "V1 original exact J1/native receipt differs; no refusal attempt");
        var journal=native.Journal[0];
        var proof=SqlServerProcurement.OwnedFirstReceipt.DecodeProof(journal.Generated,
            new(journal.Operation,journal.Session,Epoch,Convert.ToHexString(journal.Hash)),Deployment);
        Need(proof.MovementId==pin.MovementId&&proof.AuditId==pin.AuditId,"V1 original must have exact old envelope only");
        return pin;
    }

    private const string ExactNextRefusal="Приход не отправлен: Не подтверждён первый приход без выдач и правок или точный остаток поставки. Обновите список.";
    private const string ChangedOfferRefusal="Выбор или данные изменились. Приход не отправлен.";
    private const string ExactThirdPreparationRefusal="Приход не отправлен: "+ExactThirdMenuRefusal;
    private const string ExactThirdWriteRefusal="Операция прихода не выполнена. Строка или её движения не прошли проверку SQL; обновите закупки.";
    private static void ExpectRefusal(ProcurementPane pane,Action activate,bool allowChangedOffer,bool third=false)
    {
        // A later peer refresh can replace the footer. Observe the actual
        // typed terminal refusal without accepting a generic failure or
        // inferring success from a sleep/no-write.
        var footer=Named<TextBlock>(pane,"FooterText");
        var descriptor=DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))
            ??throw new InvalidOperationException("actual footer text observer unavailable");
        string? refusal=null;
        EventHandler changed=(_,_) =>
        {
            var text=footer.Text;
            if((third ? text==ExactThirdPreparationRefusal||text==ExactThirdWriteRefusal : text==ExactNextRefusal) ||
                allowChangedOffer&&text==ChangedOfferRefusal)refusal=text;
        };
        descriptor.AddValueChanged(footer,changed);
        try
        {
            activate();
            Program.PumpUntil(()=>!Member<bool>(pane,"_openingScopedReceipt")&&!pane.HasPendingScopedBuyOutcome&&refusal is not null,
                third?"actual terminal third receipt refusal":"actual terminal next receipt refusal");
        }
        finally { descriptor.RemoveValueChanged(footer,changed); }
        Need(refusal is not null,"missing exact terminal refusal");
        if(third)Console.WriteLine($"OWNED_THIRD_HELD_REFUSAL {(refusal==ExactThirdWriteRefusal?"protected SQL rejection":refusal==ExactThirdPreparationRefusal?"typed pair/remainder rejected":"stale UI selection rejected")}");
        else Console.WriteLine($"OWNED_NEXT_RECEIPT_REFUSAL {(refusal==ExactNextRefusal?"typed source/remainder rejected":"stale UI selection rejected")}");
    }

    private static SqlServerProcurement.OwnedFirstReceipt.Acknowledgement VerifyReceipt(string cs,string nonce,Guid session,
        object entry,Native state,bool undo,bool next=false,long position=Position,bool third=false,bool versionedNext=false,bool objectReturn=false)
    {
        var prepared=Member<SqlWritePreparedCommand>(entry,"Command");
        var result=Member<SqlWriteExecutionResult>(entry,"Result");
        Need(prepared.Adapter is SqlServerProcurement.OwnedFirstReceipt command&&command.PositionId==position&&command.IsUndo==undo&&command.MovementKind==(objectReturn?"back":"in"),
            "wrong exact own history adapter");
        var owned=(SqlServerProcurement.OwnedFirstReceipt)prepared.Adapter;
        var receipt=SqlWriteReceipt.RequireConfirmed(session,prepared.Intent,result);
        Need(receipt.Changes.Count==1&&receipt.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Position,position,objectReturn?"procurement_object_return":third?"procurement_third_receipt":next?"procurement_next_receipt":"procurement_first_receipt"),
            "wrong owned transition target");
        var evidence=state.Journal.Single(j=>j.Operation==prepared.Intent.OperationId);
        Need(evidence.Session==session&&evidence.Hash.SequenceEqual(Convert.FromHexString(prepared.Intent.RequestFingerprint)),
            "journal original identity mismatch");
        var persisted=SqlWriteReceiptCodec.Decode(evidence.Payload,prepared.Intent);
        Need(persisted.Changes.SequenceEqual(receipt.Changes)&&
            evidence.Notification.SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,prepared.Intent.ProtocolEpoch)),
            "durable receipt/notification changed");
        var ack=Member<SqlServerProcurement.OwnedFirstReceipt.Acknowledgement>(entry,"FirstReceipt");
        var proof=owned.VerifyGeneratedProof(evidence.Generated,new(prepared.Intent));
        var oldBytes=SqlServerProcurement.OwnedFirstReceipt.EncodeProof(prepared.Intent,nonce,proof);
        var expectedLength=objectReturn?152:FixtureForRun.Next&&!next&&!third&&!undo?224:versionedNext&&!undo?248:152;
        Need(evidence.Generated.Length==expectedLength&&(expectedLength==152?evidence.Generated.SequenceEqual(oldBytes):
            evidence.Generated.AsSpan(0,oldBytes.Length).SequenceEqual(oldBytes)),
            "unexpected original/inverse generated-proof format");
        var reread=Wait(owned.ConfirmAsync(cs,result,ack.Cursor),"actual protected first-receipt reread");
        Need(ack.MatchesCurrent&&reread.MatchesCurrent&&proof==ack.Proof&&reread.Proof==ack.Proof&&
            ack.OperationId==evidence.Operation&&reread.MovementId==ack.MovementId,
            "exact own receipt movement/audit/native digest mismatch");
        return ack;
    }
    private static void FillMovement(ProcurementWindow owner,Action activate,DateTime day,decimal received=0m,
        decimal? editedQuantity=null,bool cancel=false,Action? whileHeld=null,long position=Position,decimal planned=15m,
        string? defaultDocument=null,string? documentOverride=null,string? noteOverride=null,
        bool objectReturn=false,decimal issued=0m,string? warningText=null,string warningTitle="Проверка")
    {
        bool confirmed=false;Exception? failure=null;
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("exact owned first arrival dialog timeout; never retry");Environment.Exit(3);},
            null,TimeSpan.FromSeconds(whileHeld is null?35:90),Timeout.InfiniteTimeSpan);
        var before=Application.Current.Windows.Cast<Window>().ToHashSet();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            var fresh=Application.Current.Windows.Cast<Window>().Where(w=>!before.Contains(w)&&w.IsLoaded&&w.IsVisible).ToArray();
            if(fresh.Length==0)return;
            try
            {
                Need(fresh.Length==1&&fresh[0] is ProcurementMovementDialog&&ReferenceEquals(fresh[0].Owner,owner)&&
                    fresh[0].Title==SqlServerProcurement.MovementKindLabel(objectReturn?"back":"in"),"unexpected own arrival modal; no answer");
                var dialog=(ProcurementMovementDialog)fresh[0];
                var document=Member<TextBox>(dialog,"_document");var note=Member<TextBox>(dialog,"_note");
                var grid=Member<DataGrid>(dialog,"_grid");var date=Member<DatePicker>(dialog,"_date");
                Need(document.IsVisible&&document.IsEnabled&&!document.IsReadOnly&&document.Text==(defaultDocument??(FixtureForRun.Partial?"":"из цеха"))&&
                    date.SelectedDate?.Date==day&&grid.Items.OfType<ProcurementMovementDialog.Line>().Single() is
                    { } current&&current.Issued==issued&&current.PositionId==position&&current.Planned==planned&&current.Received==received&&
                    current.Quantity==(objectReturn?0m:planned-received)&&
                    !dialog.DirectToSite,"actual default shop document/quantity did not match");
                var quantity=editedQuantity??ReceiptQuantity;
                if(FixtureForRun.Partial||objectReturn)
                {
                    // A real editable Quantity cell, not a direct change to
                    // the Line model. WPF binding and the existing commit path
                    // must accept the reduced first arrival amount.
                    timer.Stop();var line=grid.Items.OfType<ProcurementMovementDialog.Line>().Single();
                    var column=grid.Columns.Single(c=>Equals(c.Header,"Количество"));
                    Need(!column.IsReadOnly,"actual quantity column readonly");grid.ScrollIntoView(line,column);grid.UpdateLayout();
                    Need(GridSelectionScope.SelectSingleCell(grid,new DataGridCellInfo(line,column))&&grid.BeginEdit(),"actual quantity editor refused");
                    grid.UpdateLayout();var editor=column.GetCellContent(line) as TextBox;
                    Need(editor is not null&&editor.IsEnabled&&!editor.IsReadOnly,"real quantity TextBox unavailable");
                    var culture=System.Globalization.CultureInfo.GetCultureInfo(editor!.Language.IetfLanguageTag);
                    editor.SetCurrentValue(TextBox.TextProperty,quantity.ToString(culture));
                    Need(GridEditInteraction.TryCommitEditor(grid)&&line.Quantity==quantity,"actual partial quantity did not commit");
                    Console.WriteLine($"OWNED_FIRST_RECEIPT actual quantity cell edited from {planned-received} to {line.Quantity}");
                }
                var documentText=documentOverride??(received==0m?Document:NextDocument);
                var noteText=noteOverride??(received==0m?Note:NextNote);
                document.Text=documentText;note.Text=noteText;
                Need(dialog.Document==documentText&&dialog.Note==noteText,"document/note not editable");
                void CancelActual()
                {
                    var cancelButton=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,"Отмена"));
                    Need(cancelButton.IsCancel&&cancelButton.IsEnabled&&cancelButton.IsVisible,"actual movement cancel unavailable");
                    // IsCancel uses WPF Button.OnClick/DialogCancelCommand.
                    // Raising only the routed Click event cannot execute it.
                    ((IInvokeProvider)new ButtonAutomationPeer(cancelButton).GetPattern(PatternInterface.Invoke)!).Invoke();
                }
                if(cancel)
                {
                    confirmed=true;timer.Stop();
                    if(objectReturn)CancelActual();
                    else dialog.DialogResult=false;
                    return;
                }
                if(whileHeld is not null)
                {
                    Need(dialog.IsLoaded&&dialog.IsVisible&&ReferenceEquals(dialog.Owner,owner),"peer requires actual held B modal");
                    whileHeld();
                    // Items is deliberately generated only when Conduct is
                    // clicked. Before that, prove the actual frozen DataGrid
                    // editor row rather than its not-yet-built output.
                    Need(dialog.IsVisible&&dialog.Items.Count==0&&
                        grid.Items.OfType<ProcurementMovementDialog.Line>().ToArray() is [var held]&&
                        held.PositionId==Position&&held.Planned==15m&&held.Received==received&&held.Issued==0m&&
                        held.Quantity==quantity&&dialog.MovementDate?.Date==day&&!dialog.DirectToSite&&
                        dialog.Document==documentText&&dialog.Note==noteText,"held B grid input changed during peer commit");
                    Console.WriteLine(received==10.25m?"OWNED_THIRD_RECEIPT actual held C grid values preserved; invoking Conduct once":
                        "OWNED_NEXT_RECEIPT actual held B grid values preserved; invoking Conduct once");
                }
                var button=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,"Провести"));
                timer.Stop();confirmed=true;
                if(warningText is not null)
                {
                    Need(objectReturn,"warning scenario only admitted for object return");
                    RuntimeOwnedShipmentRemovalChecks.ConfirmAction(dialog,()=>Click(button),warningTitle,warningText,warning:true);
                    Need(dialog.IsVisible&&dialog.IsLoaded,"invalid return closed the actual movement editor");
                    CancelActual();
                    return;
                }
                Click(button);
            }
            catch(Exception ex)
            {
                failure=ex;timer.Stop();if(fresh.Length==1&&fresh[0] is ProcurementMovementDialog owned&&ReferenceEquals(owned.Owner,owner))
                    owned.DialogResult=false;
                else Environment.Exit(3);
            }
        };
        timer.Start();
        try{activate();}
        finally{timer.Stop();}
        if(failure is not null)throw new InvalidOperationException("actual first receipt dialog checks failed",failure);
        Need(confirmed,"actual first arrival form not confirmed");
    }

    // Diagnostic for a verified private fixture only; the business executor
    // returns a safe refusal without exposing exception details to the user.
    // Observe the specific terminal path without altering its SQL or retrying.
    private sealed class FirstReceiptDiagnostic : IDisposable
    {
        private int emitted,reporting;
        internal FirstReceiptDiagnostic()=>AppDomain.CurrentDomain.FirstChanceException+=OnException;
        private void OnException(object? sender,System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if(args.Exception is not (SqlException or DBConcurrencyException or SqlWriteDependencyException or
                InvalidDataException or InvalidOperationException or ArgumentException or InvalidCastException or IndexOutOfRangeException)||
                Volatile.Read(ref emitted)>=12||Interlocked.Exchange(ref reporting,1)!=0)return;
            try
            {
                var methods=new System.Diagnostics.StackTrace(false).GetFrames().Select(f=>f.GetMethod()).
                    Where(m=>m is not null).Select(m=>m!.DeclaringType?.FullName+"."+m.Name).ToArray();
                if(!methods.Any(m=>m.Contains("SqlServerProcurement+OwnedFirstReceipt",StringComparison.Ordinal)||
                    m.Contains("SqlServerProcurement.ApplyIndependentMovementBatch",StringComparison.Ordinal)||
                    m.Contains("SqlServerProcurement.VerifyIndependentMovementBatch",StringComparison.Ordinal)))return;
                var terminal=methods.Where(m=>m.Contains("GmcSmeta.Core.Db.",StringComparison.Ordinal)).Take(12);
                Interlocked.Increment(ref emitted);
                Console.Error.WriteLine($"OWNED_FIRST_RECEIPT_DIAGNOSTIC type={args.Exception.GetType().Name}"+
                    $" sql={(args.Exception is SqlException sql?(int?)sql.Number:null)} detail={args.Exception.Message}"+
                    $" path={string.Join(" > ",terminal)}");
                Console.Error.Flush();
            }
            catch(Exception){ /* Diagnostic must not alter the terminal exception. */ }
            finally{Volatile.Write(ref reporting,0);}
        }
        public void Dispose()=>AppDomain.CurrentDomain.FirstChanceException-=OnException;
    }

    internal static int Run(string manifest,bool next=false)=>RunCore(manifest,next?Scenario.Positive:Scenario.FirstOnly);
    internal static int RunStale(string manifest)=>RunCore(manifest,Scenario.Stale);
    internal static int RunLegacyFirst(string manifest)=>RunCore(manifest,Scenario.LegacyFirst);
    internal static int RunLegacyRefusal(string manifest)=>RunCore(manifest,Scenario.LegacyRefusal);
    internal static int RunThird(string manifest)=>RunCore(manifest,Scenario.ThirdPositive);
    internal static int RunThirdOldSetup(string manifest)=>RunCore(manifest,Scenario.ThirdOldSetup);
    internal static int RunThirdOldRefusal(string manifest)=>RunCore(manifest,Scenario.ThirdOldRefusal);
    internal static int RunThirdRedoRefusal(string manifest)=>RunCore(manifest,Scenario.ThirdRedoRefusal);
    internal static int RunThirdStale(string manifest)=>RunCore(manifest,Scenario.ThirdStale);

    private static int RunCore(string manifest,Scenario variant)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        Application? app=null;ProcurementWindow? window=null;var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            FixtureForRun=variant==Scenario.ThirdPositive?ReadThirdBinding(manifest):
                variant is Scenario.ThirdOldSetup or Scenario.ThirdOldRefusal or Scenario.ThirdRedoRefusal or Scenario.ThirdStale?ReadThirdNegativeBinding(manifest,variant):
                variant!=Scenario.FirstOnly?ReadNextBinding(manifest,variant):new[]{Full,Partial}.Single(f=>Path.GetFullPath(manifest)==Path.Combine(f.Root,"approved-target.json"));
            var cs=ExactConnection(manifest);
            using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default),"exact admitted runtime");
            Need(lease.Nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="kp"&&!d.Locked&&!d.IsStage&&!d.StageRest&&
                    !d.IsKpArchived&&d.BaseContractId is null),"exact ordinary KP owner absent");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);
            var baseline=Read(cs,Deployment);
            var priorLegacy=variant==Scenario.LegacyRefusal?RequireLegacyFirst(baseline):null;
            var priorOldSecond=variant==Scenario.ThirdOldRefusal?RequireOldSecond(baseline):null;
            if(priorLegacy is null&&priorOldSecond is null)Need(baseline.Movements.Length==0&&baseline.Audit.Length==0&&baseline.Journal.Length==0,
                "fresh native J0/no movements required");
            using(var marker=new FileStream(Path.Combine(Root,AttemptFile),FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(marker,new{Database,DatabaseId,Deployment,Epoch,Position,StartedUtc=DateTime.UtcNow});
            using var diagnostic=new FirstReceiptDiagnostic();
            var profile=Path.Combine(Root,"isolated-wpf-profile");Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            ProcurementWindow Open(SqlWriteFeedCursor floor)=>new(cs,DocumentId,"QA first receipt 703",Deployment,floor,
                reportObjectId:ObjectId,scopedReportOwner:()=>lease.Cursor)
                {ShowActivated=true,ShowInTaskbar=false,WindowState=WindowState.Normal,Width=1366,Height=820};
            window=Open(lease.Cursor);var pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&
                Member<bool>(pane,"ScopedBuyReportReady");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Member<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            SqlServerProcurement.BuyRow Row(long id)=>Basis().Snapshot.Rows.Single(r=>r.PositionId==id);
            IList History(bool undo)=>Member<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            ProcurementPreviewRow Shown(long id)=>Named<DataGrid>(pane,"BuyGrid").Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id);
            void Select(long id)=>SelectActualPosition(pane,Ready,Shown(id));
            Program.PumpUntil(Ready,"complete native procurement pane");
            Need(Basis().ContractId==DocumentId&&
                Row(Position) is {ProcurementId:Procurement,Qty:15m,Issued:0m,Stage:"ordered",Work:false,OutOfKp:false}&&
                Row(Position).Received==(priorOldSecond is not null?10.25m:priorLegacy is null?0m:6.25m)&&
                Row(Peer) is {ProcurementId:PeerProcurement,Received:0m,Issued:0m,Stage:"paid"}&&
                (priorOldSecond is not null?Row(Position).TwoIndependentArrivals&&SqlServerProcurement.CanSelectThirdReceipt(Basis(),Position)&&
                    !SqlServerProcurement.CanSelectNextReceipt(Basis(),Position):
                    priorLegacy is null?SqlServerProcurement.CanSelectFirstReceipt(Basis(),Position):
                    SqlServerProcurement.CanSelectNextReceipt(Basis(),Position)&&!SqlServerProcurement.CanSelectFirstReceipt(Basis(),Position))&&
                Basis().NextReceiptRegistered==FixtureForRun.Next&&Basis().ThirdReceiptRegistered==FixtureForRun.Third,
                "actual receipt owner/peer not admitted");
            var statusBefore=Row(Position).Status;var session=Member<Guid>(pane,"_scopedBuySession");
            var status=Named<Button>(pane,"ProcurementStatusButton");ContextMenu? opened=null;bool? initialThirdDisabled=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>{
                if(sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,status))
                {
                    opened=menu;
                    if(FixtureForRun.Third&&Row(Position).TwoIndependentArrivals)
                    {
                        var receipts=menu.Items.OfType<MenuItem>().Where(m=>Equals(m.Header,ReceiptMenu)||
                            Equals(m.Header,"Изготовлено → на склад…")).ToArray();
                        initialThirdDisabled=receipts.Length==2&&receipts.All(m=>!m.IsEnabled);
                    }
                }
            }),true);
            MenuItem FirstMenu()
            {
                opened=null;initialThirdDisabled=null;Click(status);Program.PumpUntil(()=>opened is {IsOpen:true},"actual procurement status menu");
                return opened!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,ReceiptMenu));
            }
            Select(Position);
            if(priorOldSecond is not null)
            {
                Need(session!=priorOldSecond.ASession&&session!=priorOldSecond.BSession&&History(true).Count==0&&History(false).Count==0,
                    "old B refusal C must be independent of both source sessions");
                Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
                var oldHistory=Named<DataGrid>(pane,"MovementHistoryGrid");
                Program.PumpUntil(()=>oldHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Count(r=>r.Id==priorOldSecond.AMovement||r.Id==priorOldSecond.BMovement)==2,
                    "C sees exact old A+B physical history");
                foreach(var priorId in new[]{priorOldSecond.AMovement,priorOldSecond.BMovement})
                {
                    oldHistory.SelectedItem=oldHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==priorId);
                    Need(!Named<Button>(pane,"MovementDeleteButton").IsEnabled&&!pane.CanUseOwnHistoryToolbar(true),"C may not delete either old movement");
                }
                _=FirstMenu();VerifyThirdRefusalMenu(opened!,initialThirdDisabled);
                var unchanged=Read(cs,Deployment);
                Need(RequireOldSecond(unchanged)==priorOldSecond&&SnapshotDigest(unchanged)==SnapshotDigest(baseline)&&
                    Row(Position).Received==10.25m&&Shown(Position).ReceivedValue==10.25m&&Row(Peer).Stage=="paid"&&Row(Peer).Received==0m&&
                    History(true).Count==0&&History(false).Count==0&&!File.Exists(guard.ReportPath),
                    "old B152 refusal must preserve exact J2/native graph and no own history");
                CloseForReopen(window,pane,Ready,"C exact old B152 menu refusal");
                Need(RequireOldSecond(Read(cs,Deployment))==priorOldSecond&&!File.Exists(guard.ReportPath),
                    "closing C changed old A+B exact J2");
                Console.WriteLine("PASS P2.1 old B152 after explicit third activation; actual C both menus permanently disabled after exact proof refusal; A+B immutable J2, peer preserved, meta.rev=0");
                return 0;
            }
            var item=FirstMenu();Need(item.IsEnabled,"actual stock arrival gesture unavailable");
            var day=DateTime.Today;
            if(priorLegacy is not null)
            {
                Need(session!=priorLegacy.Session&&History(true).Count==0&&History(false).Count==0,
                    "legacy refusal B must not inherit A history");
                try
                {
                    ExpectRefusal(pane,()=>FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),
                        day,6.25m,4m),allowChangedOffer:false);
                }
                finally{opened!.IsOpen=false;}
                var unchanged=Read(cs,Deployment);
                Need(RequireLegacyFirst(unchanged)==priorLegacy&&History(true).Count==0&&History(false).Count==0&&
                    Row(Position).Received==6.25m&&Shown(Position).ReceivedValue==6.25m&&
                    Row(Peer).Stage=="paid"&&Row(Peer).Received==0m&&!File.Exists(guard.ReportPath),
                    "old V1 must remain exactly J1, no peer or history changes");
                var refusedFloor=Basis().Cursor;CloseForReopen(window,pane,Ready,"V1 refused B");
                window=Open(refusedFloor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                Program.PumpUntil(Ready,"V1 authoritative reopen");
                Need(RequireLegacyFirst(Read(cs,Deployment))==priorLegacy&&Row(Position).Received==6.25m&&
                    History(true).Count==0&&History(false).Count==0,"V1 reopen changed first receipt");
                Console.WriteLine("PASS P2.1 V1 first-only original refused after independent explicit next activation; actual B form; J1 preserved; meta.rev=0");
                return 0;
            }
            try{FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),day);}
            finally{opened!.IsOpen=false;}
            Console.WriteLine("OWNED_FIRST_RECEIPT actual first receipt dialog confirmed; preparing/awaiting one protected write");
            try{Program.PumpUntil(()=>Ready()&&History(true).Count==1&&Row(Position).Received==ReceiptQuantity,"actual first arrival confirmed readback/history");}
            catch(TimeoutException)
            {
                Console.Error.WriteLine($"OWNED_FIRST_RECEIPT actual pending={pane.HasPendingScopedBuyOutcome} enabled={pane.IsEnabled}"+
                    $" opening={Member<bool>(pane,"_openingScopedReceipt")} history={History(true).Count} footer={Named<TextBlock>(pane,"FooterText").Text}");
                throw;
            }
            var applied=Read(cs,Deployment);
            Need(applied.Graph==baseline.Graph&&applied.Movements.Length==1&&applied.Audit.Length==1&&applied.Journal.Length==1&&
                Row(Position).Status==ReceiptStatus&&Shown(Position).ReceivedValue==ReceiptQuantity&&Shown(Position).StatusCode==ReceiptStatus&&
                Row(Peer).Received==0m&&Row(Peer).Stage=="paid","actual native arrival/collateral/status mismatch");
            var proof=VerifyReceipt(cs,Deployment,session,History(true)[0]!,applied,false);
            var m=applied.Movements[0];
            Need(m.Length==10&&m[0].Equals(SqlWriteValue.From(proof.MovementId))&&m[1].Equals(SqlWriteValue.From(Position))&&
                m[2].Equals(SqlWriteValue.From("in"))&&m[3].Equals(SqlWriteValue.From(DateTime.SpecifyKind(day,DateTimeKind.Unspecified)))&&
                m[4].Equals(SqlWriteValue.From((double)ReceiptQuantity))&&m[5].Equals(SqlWriteValue.From(Document))&&m[6].Value is null&&
                m[7].Equals(SqlWriteValue.From(Note))&&m[8].Value is string&&m[9].Value is DateTime,
                "exact native arrival document/date/qty/created_at mismatch");
            Need(applied.Audit[0][0].Equals(SqlWriteValue.From(proof.Proof.AuditId))&&
                applied.Audit[0][4].Equals(SqlWriteValue.From(Position))&&applied.Audit[0][5].Equals(SqlWriteValue.From("in")),
                "exact first arrival audit mismatch");
            Console.WriteLine($"OWNED_FIRST_RECEIPT actual apply J0->1 movement={proof.MovementId} receipt={proof.OperationId}");
            if(variant==Scenario.LegacyFirst)
            {
                Need(!Basis().NextReceiptRegistered&&!SqlServerProcurement.CanSelectNextReceipt(Basis(),Position)&&
                    !SqlServerProcurement.CanSelectFirstReceipt(Basis(),Position),"first-only V1 cannot offer another stock arrival");
                CloseForReopen(window,pane,Ready,"V1 first-only A");
                var terminalV1=Read(cs,Deployment);
                Need(SnapshotDigest(terminalV1)==SnapshotDigest(applied)&&!File.Exists(guard.ReportPath),
                    "V1 first close changed native J1");
                var pin=new LegacyFirstEvidence(DatabaseId,Epoch,Deployment,proof.OperationId,session,proof.MovementId,
                    proof.Proof.AuditId,SnapshotDigest(terminalV1));
                using(var confirmedFile=new FileStream(Path.Combine(Root,"legacy-first-confirmed.json"),FileMode.CreateNew,FileAccess.Write))
                    JsonSerializer.Serialize(confirmedFile,pin);
                Console.WriteLine("PASS P2.1 V1 phase 1; real first-only arrival 6.25 J1, old generated envelope, closed; wait for explicit next activation");
                return 0;
            }
            if(FixtureForRun.Next)
            {
                var nextFloor=Basis().Cursor;var ownerA=session;
                CloseForReopen(window,pane,Ready,"A after durable first receipt");
                window=Open(nextFloor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                Program.PumpUntil(Ready,"reopened independent second procurement session");
                session=Member<Guid>(pane,"_scopedBuySession");status=Named<Button>(pane,"ProcurementStatusButton");
                Need(session!=ownerA&&History(true).Count==0&&History(false).Count==0&&
                    Row(Position).Received==6.25m&&SqlServerProcurement.CanSelectNextReceipt(Basis(),Position)&&
                    !SqlServerProcurement.CanSelectFirstReceipt(Basis(),Position),"reopened B not independent/partial");
                Select(Position);
                Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
                var nextHistory=Named<DataGrid>(pane,"MovementHistoryGrid");
                Program.PumpUntil(()=>nextHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Any(r=>r.Id==proof.MovementId),
                    "B sees original A movement");
                nextHistory.SelectedItem=nextHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==proof.MovementId);
                Need(!Named<Button>(pane,"MovementDeleteButton").IsEnabled&&!pane.CanUseOwnHistoryToolbar(true),"B may not undo A");
                if(variant==Scenario.Stale)
                {
                    var heldBasis=Basis();
                    var heldObserved=Member<SqlWriteFeedCursor>(pane,"_scopedBuyHistoryCursor");
                    var peerSession=Guid.NewGuid();
                    Native? peerState=null;
                    SqlServerProcurement.OwnedFirstReceipt.Acknowledgement? peerAck=null;
                    item=FirstMenu();Need(item.IsEnabled,"B actual held second receipt unavailable");
                    try
                    {
                        ExpectRefusal(pane,()=>FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),
                            day,6.25m,4m,whileHeld:()=>
                            {
                                Need(ReferenceEquals(heldBasis,Basis())&&ReferenceEquals(heldObserved,
                                    Member<SqlWriteFeedCursor>(pane,"_scopedBuyHistoryCursor"))&&
                                    peerSession!=session&&peerSession!=ownerA,
                                    "B held offer must be current until the independent typed peer begins");
                                const string peerDoc="QA stale independent peer receipt";
                                const string peerNote="QA stale peer only";
                                // The same reviewed prepare/executor/receipt path as
                                // the normal UI, on a distinct third client session.
                                // The original B modal stays visible until this is confirmed.
                                var peer=Wait(SqlServerProcurement.PrepareNextReceiptAsync(cs,Deployment,heldBasis,heldObserved,
                                    new(Position,4m),day,peerDoc,peerNote,peerSession),"independent stale peer typed prepare");
                                Need(peer.Kind==SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind&&peer.PositionId==Position,
                                    "wrong typed peer route");
                                var result=Wait(Task.Run(()=>SqlWriteExecutor.Execute(cs,peer.Intent,peer)),
                                    "independent peer second arrival; never replay");
                                var receipt=SqlWriteReceipt.RequireConfirmed(peerSession,peer.Intent,result);
                                peerAck=Wait(peer.ConfirmAsync(cs,result,heldObserved),"durable independent peer receipt");
                                peerState=Read(cs,Deployment);
                                Need(peerAck.MatchesCurrent&&peerState.Graph==baseline.Graph&&peerState.Movements.Length==2&&
                                    peerState.Audit.Length==2&&peerState.Journal.Length==2&&
                                    peerState.Movements.Single(x=>x[0].Equals(m[0])).SequenceEqual(m)&&
                                    peerState.Audit[0].SequenceEqual(applied.Audit[0])&&
                                    peerState.Journal.Any(x=>SameJournal(x,applied.Journal[0]))&&
                                    receipt.Changes.Count==1&&receipt.Changes[0].Target==
                                        new SqlWriteTarget(SqlWriteEntity.Position,Position,"procurement_next_receipt"),
                                    "peer did not produce exactly one durable second receipt while preserving A");
                                var journal=peerState.Journal.Single(x=>x.Operation==peer.Intent.OperationId);
                                Need(journal.Session==peerSession&&journal.Hash.SequenceEqual(Convert.FromHexString(peer.Intent.RequestFingerprint))&&
                                    SqlWriteReceiptCodec.Encode(receipt).SequenceEqual(journal.Payload)&&
                                    SqlWriteNotificationCodec.Encode(receipt,peer.Intent.ProtocolEpoch).SequenceEqual(journal.Notification)&&
                                    peer.VerifyGeneratedProof(journal.Generated,new(peer.Intent))==peerAck.Proof,
                                    "peer exact journal/ack mismatch");
                                var stock=peerState.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(peerAck.MovementId)));
                                Need(peerAck.MovementId!=proof.MovementId&&stock[1].Equals(SqlWriteValue.From(Position))&&
                                    stock[2].Equals(SqlWriteValue.From("in"))&&stock[3].Equals(m[3])&&stock[4].Equals(SqlWriteValue.From(4d))&&
                                    stock[5].Equals(SqlWriteValue.From(peerDoc))&&stock[6].Value is null&&stock[7].Equals(SqlWriteValue.From(peerNote))&&
                                    peerState.Audit[1][0].Equals(SqlWriteValue.From(peerAck.Proof.AuditId))&&
                                    peerState.Audit[1][4].Equals(SqlWriteValue.From(Position))&&peerState.Audit[1][5].Equals(SqlWriteValue.From("in")),
                                    "peer exact movement/audit mismatch");
                                Console.WriteLine($"OWNED_NEXT_RECEIPT peer confirmed while B modal held J1->2 movement={peerAck.MovementId} operation={peerAck.OperationId}");
                            }),allowChangedOffer:true);
                    }
                    finally{opened!.IsOpen=false;}
                    var savedPeer=peerState??throw new InvalidOperationException("No confirmed peer while held");
                    var savedAck=peerAck??throw new InvalidOperationException("No confirmed peer receipt");
                    Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(savedPeer)&&History(true).Count==0&&History(false).Count==0&&
                        !File.Exists(guard.ReportPath),"stale B created a write/history or changed peer/A");
                    CloseForReopen(window,pane,Ready,"stale B rejected");
                    window=Open(savedAck.Cursor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                    Program.PumpUntil(Ready,"stale B authoritative reopen after peer");
                    Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(savedPeer)&&Row(Position).Received==10.25m&&
                        Shown(Position).ReceivedValue==10.25m&&Row(Position).Status=="part_stock"&&Row(Peer).Stage=="paid"&&
                        Row(Peer).Received==0m&&!SqlServerProcurement.CanSelectNextReceipt(Basis(),Position)&&
                        History(true).Count==0&&History(false).Count==0&&!File.Exists(guard.ReportPath),
                        "stale reopen did not preserve truthful exact peer state");
                    Console.WriteLine("PASS P2.1 stale held B actual form, independent typed peer J2 only, exact terminal refusal, reopen A+peer unchanged; no B receipt/history or meta.rev");
                    return 0;
                }
                item=FirstMenu();Need(item.IsEnabled,"actual second receipt unavailable");
                try{FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),day,6.25m,4m,true);}
                finally{opened!.IsOpen=false;}
                Program.PumpUntil(()=>Ready()&&!Member<bool>(pane,"_openingScopedReceipt"),"B cancelled second receipt");
                var cancelled=Read(cs,Deployment);
                Need(cancelled.Graph==applied.Graph&&cancelled.Movements.Length==1&&cancelled.Movements[0].SequenceEqual(m)&&
                    cancelled.Journal.Length==1&&SameJournal(cancelled.Journal[0],applied.Journal[0])&&cancelled.Audit.Length==1&&
                    cancelled.Audit[0].SequenceEqual(applied.Audit[0]),"Cancel must remain J1");
                item=FirstMenu();Need(item.IsEnabled,"second receipt after cancelled offer unavailable");
                try{FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),day,6.25m,4m);}
                finally{opened!.IsOpen=false;}
                Program.PumpUntil(()=>Ready()&&History(true).Count==1&&Row(Position).Received==10.25m,"B durable second arrival");
                Native VerifyState(int count,decimal received,Native previous)
                {
                    var n=Read(cs,Deployment);var both=received>6.25m;
                    Need(n.Graph==baseline.Graph&&n.Movements.Length==(both?2:1)&&n.Audit.Length==count&&n.Journal.Length==count&&
                        n.Movements.Single(x=>x[0].Equals(m[0])).SequenceEqual(m)&&n.Audit[0].SequenceEqual(applied.Audit[0])&&
                        n.Journal.Count(x=>x.Session==ownerA)==1&&n.Journal.Count(x=>x.Session==session)==count-1&&
                        previous.Audit.Zip(n.Audit).All(p=>p.First.SequenceEqual(p.Second))&&
                        previous.Journal.All(a=>n.Journal.Any(b=>SameJournal(a,b)))&&
                        Row(Position).Received==received&&Shown(Position).ReceivedValue==received&&Row(Position).Status=="part_stock"&&
                        Row(Peer).Stage=="paid"&&Row(Peer).Received==0m&&!File.Exists(guard.ReportPath),"exact prior/native/peer/own journal mismatch");
                    return n;
                }
                var secondState=VerifyState(2,10.25m,applied);
                var ownProof=VerifyReceipt(cs,Deployment,session,History(true)[0]!,secondState,false,next:true,versionedNext:FixtureForRun.Third);
                void VerifySecondNative(Native n,SqlServerProcurement.OwnedFirstReceipt.Acknowledgement added)
                {
                    var b=n.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(added.MovementId)));
                    Need(added.MovementId!=proof.MovementId&&b[1].Equals(SqlWriteValue.From(Position))&&b[2].Equals(SqlWriteValue.From("in"))&&
                        b[3].Equals(m[3])&&b[4].Equals(SqlWriteValue.From(4d))&&b[5].Equals(SqlWriteValue.From(NextDocument))&&b[6].Value is null&&
                        b[7].Equals(SqlWriteValue.From(NextNote))&&b[8].Value is string&&b[9].Value is DateTime&&
                        n.Audit[^1][0].Equals(SqlWriteValue.From(added.Proof.AuditId))&&n.Audit[^1][4].Equals(SqlWriteValue.From(Position))&&
                        n.Audit[^1][5].Equals(SqlWriteValue.From("in")),"exact own second native/audit absent");
                }
                VerifySecondNative(secondState,ownProof);
                if(variant==Scenario.ThirdOldSetup)
                {
                    Need(!Basis().ThirdReceiptRegistered&&secondState.Journal.Single(x=>x.Operation==ownProof.OperationId).Generated.Length==152,
                        "old B setup must contain only the original 152-byte second proof");
                    Select(Position);item=FirstMenu();
                    Need(!item.IsEnabled&&!SqlServerProcurement.CanSelectThirdReceipt(Basis(),Position)&&!SqlServerProcurement.CanSelectNextReceipt(Basis(),Position),
                        "third must stay unavailable before activation");
                    opened!.IsOpen=false;
                    CloseForReopen(window,pane,Ready,"B old152 exact J2 before explicit third activation");
                    var oldTerminal=Read(cs,Deployment);
                    Need(SnapshotDigest(oldTerminal)==SnapshotDigest(secondState)&&!File.Exists(guard.ReportPath),
                        "closing old B152 altered exact J2");
                    var pin=new OldSecondEvidence(DatabaseId,Epoch,Deployment,proof.OperationId,ownerA,proof.MovementId,proof.Proof.AuditId,
                        ownProof.OperationId,session,ownProof.MovementId,ownProof.Proof.AuditId,SnapshotDigest(oldTerminal));
                    using(var confirmedFile=new FileStream(Path.Combine(Root,"third-old-confirmed.json"),FileMode.CreateNew,FileAccess.Write))
                        JsonSerializer.Serialize(confirmedFile,pin);
                    Need(RequireOldSecond(oldTerminal)==pin,"durable old B152 phase pin mismatch");
                    Console.WriteLine($"PASS P2.1 old B152 setup actual A J1 move={proof.MovementId}, B J2 move={ownProof.MovementId}; closed, await separate official third activation; no replay");
                    return 0;
                }
                if(variant is Scenario.ThirdPositive or Scenario.ThirdStale)
                {
                    var ownerB=session;
                    var retainedA=secondState.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(proof.MovementId)));
                    var retainedB=secondState.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(ownProof.MovementId)));
                    Need(secondState.Journal.Single(x=>x.Operation==ownProof.OperationId).Generated.Length==248&&
                        secondState.Journal.Single(x=>x.Operation==ownProof.OperationId).Generated.AsSpan(152,8)
                            .SequenceEqual(new byte[]{0x47,0x52,0x4e,0x33,3,0,0,0}),"B must be exact fresh GRN3, never inferred");
                    Console.WriteLine($"OWNED_THIRD actual A and B J2 exact GRI2/GRN3, moves={proof.MovementId},{ownProof.MovementId}");
                    nextFloor=Basis().Cursor;CloseForReopen(window,pane,Ready,"B after durable second GRN3");
                    window=Open(nextFloor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                    Program.PumpUntil(Ready,"independent third C session");
                    session=Member<Guid>(pane,"_scopedBuySession");status=Named<Button>(pane,"ProcurementStatusButton");
                    Need(session!=ownerA&&session!=ownerB&&History(true).Count==0&&History(false).Count==0&&
                        Row(Position).Received==10.25m&&Row(Position).TwoIndependentArrivals&&
                        SqlServerProcurement.CanSelectThirdReceipt(Basis(),Position)&&
                        !SqlServerProcurement.CanSelectFirstReceipt(Basis(),Position)&&!SqlServerProcurement.CanSelectNextReceipt(Basis(),Position),
                        "C exact two-arrival candidate or independent session absent");
                    Select(Position);
                    Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
                    var historyC=Named<DataGrid>(pane,"MovementHistoryGrid");
                    Program.PumpUntil(()=>historyC.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Count(r=>r.Id==proof.MovementId||r.Id==ownProof.MovementId)==2,
                        "C sees both preserved native arrivals");
                    foreach(var priorId in new[]{proof.MovementId,ownProof.MovementId})
                    {
                        historyC.SelectedItem=historyC.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==priorId);
                        Need(!Named<Button>(pane,"MovementDeleteButton").IsEnabled&&!pane.CanUseOwnHistoryToolbar(true),"C may never undo A/B");
                    }
                    MenuItem VerifiedThirdMenu()
                    {
                        var offered=FirstMenu();
                        Need(initialThirdDisabled==true,"C must be initially disabled until exact menu-local proof");
                        Program.PumpUntil(()=>opened is {IsOpen:true}&&offered.IsEnabled,"actual exact GRN3 pair enabled third");
                        Need(opened!.Items.OfType<MenuItem>().Single(x=>Equals(x.Header,"Изготовлено → на склад…")).IsEnabled,
                            "both standard receipt actions must share the same exact proof");
                        return offered;
                    }
                    const string thirdDoc="QA third receipt after V3 B",thirdNote="QA own third receipt";
                    item=VerifiedThirdMenu();
                    try{FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),
                        day,10.25m,2m,true,documentOverride:thirdDoc,noteOverride:thirdNote);}
                    finally{opened!.IsOpen=false;}
                    Program.PumpUntil(()=>Ready()&&!Member<bool>(pane,"_openingScopedReceipt"),"C cancelled actual third receipt");
                    Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(secondState)&&History(true).Count==0&&History(false).Count==0,
                        "C Cancel must preserve J2");
                    item=VerifiedThirdMenu();
                    if(variant==Scenario.ThirdStale)
                    {
                        var heldThirdBasis=Basis();
                        var heldThirdObserved=Member<SqlWriteFeedCursor>(pane,"_scopedBuyHistoryCursor");
                        var thirdPeerSession=Guid.NewGuid();
                        Native? thirdPeerState=null;
                        SqlServerProcurement.OwnedFirstReceipt.Acknowledgement? thirdPeerAck=null;
                        const decimal thirdPeerQuantity=1.5m; // stale C 2 still fits the new remainder 3.25
                        const string thirdPeerDocument="QA stale third independent peer";
                        const string thirdPeerNote="QA stale third peer only";
                        try
                        {
                            ExpectRefusal(pane,()=>FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),
                                day,10.25m,2m,documentOverride:thirdDoc,noteOverride:thirdNote,whileHeld:()=>
                                {
                                    Need(ReferenceEquals(heldThirdBasis,Basis())&&ReferenceEquals(heldThirdObserved,
                                        Member<SqlWriteFeedCursor>(pane,"_scopedBuyHistoryCursor"))&&
                                        thirdPeerSession!=session&&thirdPeerSession!=ownerA&&thirdPeerSession!=ownerB,
                                        "C held exact offer must be current until independent third peer begins");
                                    // A genuinely new independent typed offer, opened on its own
                                    // snapshot/session through the same product writer as the menu.
                                    // No peer DML/test shortcut and no replay after any result.
                                    var thirdPeer=Wait(SqlServerProcurement.PrepareThirdReceiptAsync(cs,Deployment,heldThirdBasis,heldThirdObserved,
                                        new(Position,thirdPeerQuantity),day,thirdPeerDocument,thirdPeerNote,thirdPeerSession),
                                        "independent held-third peer typed prepare");
                                    Need(thirdPeer.Kind==SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind&&thirdPeer.PositionId==Position,
                                        "wrong independent third peer route");
                                    var thirdPeerResult=Wait(Task.Run(()=>SqlWriteExecutor.Execute(cs,thirdPeer.Intent,thirdPeer)),
                                        "independent peer third arrival; never replay");
                                    var thirdPeerReceipt=SqlWriteReceipt.RequireConfirmed(thirdPeerSession,thirdPeer.Intent,thirdPeerResult);
                                    thirdPeerAck=Wait(thirdPeer.ConfirmAsync(cs,thirdPeerResult,heldThirdObserved),"durable independent third peer receipt");
                                    thirdPeerState=Read(cs,Deployment);
                                    Need(thirdPeerAck.MatchesCurrent&&thirdPeerState.Graph==baseline.Graph&&thirdPeerState.Movements.Length==3&&
                                        thirdPeerState.Audit.Length==3&&thirdPeerState.Journal.Length==3&&
                                        secondState.Movements.All(old=>thirdPeerState.Movements.Any(now=>now.SequenceEqual(old)))&&
                                        secondState.Audit.Zip(thirdPeerState.Audit).All(p=>p.First.SequenceEqual(p.Second))&&
                                        secondState.Journal.All(old=>thirdPeerState.Journal.Any(now=>SameJournal(old,now)))&&
                                        thirdPeerState.Journal.Count(j=>j.Session==ownerA)==1&&thirdPeerState.Journal.Count(j=>j.Session==ownerB)==1&&
                                        thirdPeerState.Journal.Count(j=>j.Session==thirdPeerSession)==1&&
                                        thirdPeerReceipt.Changes.Count==1&&thirdPeerReceipt.Changes[0].Target==
                                            new SqlWriteTarget(SqlWriteEntity.Position,Position,"procurement_third_receipt"),
                                        "peer did not produce exactly one durable third receipt while preserving A/B");
                                    var peerJournal=thirdPeerState.Journal.Single(j=>j.Operation==thirdPeer.Intent.OperationId);
                                    Need(peerJournal.Session==thirdPeerSession&&peerJournal.Hash.SequenceEqual(Convert.FromHexString(thirdPeer.Intent.RequestFingerprint))&&
                                        SqlWriteReceiptCodec.Encode(thirdPeerReceipt).SequenceEqual(peerJournal.Payload)&&
                                        SqlWriteNotificationCodec.Encode(thirdPeerReceipt,thirdPeer.Intent.ProtocolEpoch).SequenceEqual(peerJournal.Notification)&&
                                        peerJournal.Generated.Length==152&&thirdPeer.VerifyGeneratedProof(peerJournal.Generated,new(thirdPeer.Intent))==thirdPeerAck.Proof,
                                        "independent third peer exact journal/ack mismatch");
                                    var thirdPeerStock=thirdPeerState.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(thirdPeerAck.MovementId)));
                                    Need(thirdPeerAck.MovementId!=proof.MovementId&&thirdPeerAck.MovementId!=ownProof.MovementId&&
                                        thirdPeerStock[1].Equals(SqlWriteValue.From(Position))&&thirdPeerStock[2].Equals(SqlWriteValue.From("in"))&&
                                        thirdPeerStock[3].Equals(retainedA[3])&&thirdPeerStock[4].Equals(SqlWriteValue.From((double)thirdPeerQuantity))&&
                                        thirdPeerStock[5].Equals(SqlWriteValue.From(thirdPeerDocument))&&thirdPeerStock[6].Value is null&&
                                        thirdPeerStock[7].Equals(SqlWriteValue.From(thirdPeerNote))&&thirdPeerStock[8].Value is string&&thirdPeerStock[9].Value is DateTime&&
                                        thirdPeerState.Audit[^1][0].Equals(SqlWriteValue.From(thirdPeerAck.Proof.AuditId))&&
                                        thirdPeerState.Audit[^1][4].Equals(SqlWriteValue.From(Position))&&thirdPeerState.Audit[^1][5].Equals(SqlWriteValue.From("in")),
                                        "independent third peer exact native stock/audit mismatch");
                                    Console.WriteLine($"OWNED_THIRD peer confirmed while C modal held J2->3 movement={thirdPeerAck.MovementId} operation={thirdPeerAck.OperationId}");
                                }),allowChangedOffer:true,third:true);
                        }
                        finally{opened!.IsOpen=false;}
                        var savedThirdPeer=thirdPeerState??throw new InvalidOperationException("No confirmed third peer while held");
                        var savedThirdAck=thirdPeerAck??throw new InvalidOperationException("No confirmed independent third receipt");
                        Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(savedThirdPeer)&&History(true).Count==0&&History(false).Count==0&&
                            !File.Exists(guard.ReportPath),"stale held C created a receipt/history or changed A/B/peer");
                        CloseForReopen(window,pane,Ready,"stale held C rejected");
                        window=Open(savedThirdAck.Cursor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                        Program.PumpUntil(Ready,"stale C authoritative reopen after peer");
                        Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(savedThirdPeer)&&
                            Row(Position).Received==11.75m&&Shown(Position).ReceivedValue==11.75m&&Row(Position).Status=="part_stock"&&
                            Row(Peer).Stage=="paid"&&Row(Peer).Received==0m&&!SqlServerProcurement.CanSelectThirdReceipt(Basis(),Position)&&
                            History(true).Count==0&&History(false).Count==0&&!File.Exists(guard.ReportPath),
                            "stale C reopen did not preserve truthful exact A/B/peer state");
                        CloseForReopen(window,pane,Ready,"stale C exact J3 after reopen");
                        Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(savedThirdPeer)&&!File.Exists(guard.ReportPath),
                            "stale C final close changed J3");
                        Console.WriteLine("PASS P2.1 stale held C actual Conduct once while still within new remainder, independent typed peer third J3 only, exact terminal refusal, A+B+peer unchanged, no owner receipt/history/meta.rev");
                        return 0;
                    }
                    try{FillMovement(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),
                        day,10.25m,2m,documentOverride:thirdDoc,noteOverride:thirdNote);}
                    finally{opened!.IsOpen=false;}
                    Program.PumpUntil(()=>Ready()&&History(true).Count==1&&Row(Position).Received==12.25m,"actual C third arrival readback");
                    Native VerifyThirdState(int count,decimal received,Native previous)
                    {
                        var n=Read(cs,Deployment);
                        Need(n.Graph==baseline.Graph&&n.Movements.Length==(received>10.25m?3:2)&&n.Journal.Length==count&&n.Audit.Length==count&&
                            n.Movements.Single(x=>x[0].Equals(retainedA[0])).SequenceEqual(retainedA)&&
                            n.Movements.Single(x=>x[0].Equals(retainedB[0])).SequenceEqual(retainedB)&&
                            previous.Audit.Zip(n.Audit).All(p=>p.First.SequenceEqual(p.Second))&&
                            previous.Journal.All(a=>n.Journal.Any(b=>SameJournal(a,b)))&&
                            n.Journal.Count(x=>x.Session==ownerA)==1&&n.Journal.Count(x=>x.Session==ownerB)==1&&n.Journal.Count(x=>x.Session==session)==count-2&&
                            Row(Position).Received==received&&Shown(Position).ReceivedValue==received&&Row(Position).Status=="part_stock"&&
                            Row(Peer).Stage=="paid"&&Row(Peer).Received==0m&&!File.Exists(guard.ReportPath),"exact A/B native/history/peer C state mismatch");
                        return n;
                    }
                    void VerifyThirdNative(Native n,SqlServerProcurement.OwnedFirstReceipt.Acknowledgement added)
                    {
                        var c=n.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(added.MovementId)));
                        Need(added.MovementId!=proof.MovementId&&added.MovementId!=ownProof.MovementId&&
                            c[1].Equals(SqlWriteValue.From(Position))&&c[2].Equals(SqlWriteValue.From("in"))&&c[3].Equals(retainedA[3])&&
                            c[4].Equals(SqlWriteValue.From(2d))&&c[5].Equals(SqlWriteValue.From(thirdDoc))&&c[6].Value is null&&
                            c[7].Equals(SqlWriteValue.From(thirdNote))&&c[8].Value is string&&c[9].Value is DateTime&&
                            n.Audit[^1][0].Equals(SqlWriteValue.From(added.Proof.AuditId))&&
                            n.Audit[^1][4].Equals(SqlWriteValue.From(Position))&&n.Audit[^1][5].Equals(SqlWriteValue.From("in")),
                            "exact own third native movement/audit mismatch");
                    }
                    void VerifyThirdUndo(Native n,SqlServerProcurement.OwnedFirstReceipt.Acknowledgement inverse,long movement)
                    {
                        Need(inverse.MovementId==movement&&n.Audit[^1][0].Equals(SqlWriteValue.From(inverse.Proof.AuditId))&&
                            n.Audit[^1][4].Equals(SqlWriteValue.From(movement))&&n.Audit[^1][5].Equals(SqlWriteValue.From("delete")),
                            "C inverse targeted a different physical movement");
                    }
                    var thirdState=VerifyThirdState(3,12.25m,secondState);
                    var thirdProof=VerifyReceipt(cs,Deployment,session,History(true)[0]!,thirdState,false,third:true);
                    VerifyThirdNative(thirdState,thirdProof);
                    Console.WriteLine($"OWNED_THIRD actual C J3 move={thirdProof.MovementId}, exact own target");
                    Select(Position);item=FirstMenu();Need(!item.IsEnabled&&!SqlServerProcurement.CanSelectThirdReceipt(Basis(),Position),"fourth arrival must remain unavailable");
                    opened!.IsOpen=false;
                    Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
                    Program.PumpUntil(()=>historyC.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Any(r=>r.Id==thirdProof.MovementId),"C actual movement history");
                    var ownC=historyC.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==thirdProof.MovementId);
                    historyC.SelectedItem=ownC;var removeC=Named<Button>(pane,"MovementDeleteButton");
                    Program.PumpUntil(()=>removeC.IsEnabled,"C own cancel enabled");
                    RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>Click(removeC),"Отмена своего прихода",
                    $"Отменить свой приход на {ownC.Qty:0.###} {Shown(Position).Unit}?\n"+
                    $"Позиция: {Shown(Position).EstimateName}\nДата: {ownC.Date:dd.MM.yyyy}\nОстаток и статус будут пересчитаны.");
                    Program.PumpUntil(()=>Ready()&&History(false).Count==1&&History(true).Count==0&&Row(Position).Received==10.25m,"C actual own undo");
                    var undoneC=VerifyThirdState(4,10.25m,thirdState);
                    var inverseC=VerifyReceipt(cs,Deployment,session,History(false)[0]!,undoneC,true,third:true);
                    VerifyThirdUndo(undoneC,inverseC,thirdProof.MovementId);
                    window.Activate();Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(false),"C host redo route");
                    pane.UseOwnHistoryToolbar(false);
                    Program.PumpUntil(()=>Ready()&&History(true).Count==1&&History(false).Count==0&&Row(Position).Received==12.25m,"C own redo");
                    var redoneC=VerifyThirdState(5,12.25m,undoneC);
                    var redoC=VerifyReceipt(cs,Deployment,session,History(true)[0]!,redoneC,false,third:true);
                    VerifyThirdNative(redoneC,redoC);
                    Need(redoC.MovementId!=thirdProof.MovementId,"C redo reused deleted physical ID");
                    Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(true),"C host final undo");
                    pane.UseOwnHistoryToolbar(true);
                    Program.PumpUntil(()=>Ready()&&History(false).Count==1&&Row(Position).Received==10.25m,"C final own undo");
                    var finalC=VerifyThirdState(6,10.25m,redoneC);
                    VerifyThirdUndo(finalC,VerifyReceipt(cs,Deployment,session,History(false)[0]!,finalC,true,third:true),redoC.MovementId);
                    nextFloor=Basis().Cursor;CloseForReopen(window,pane,Ready,"C after final own undo");
                    window=Open(nextFloor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                    Program.PumpUntil(Ready,"reopen exact A and B");
                    VerifyThirdState(6,10.25m,finalC);
                    Need(History(true).Count==0&&History(false).Count==0,"C history leaked into reopened session");
                    Console.WriteLine("PASS P2.1 third receipt real WPF A GRI2/B GRN3/C independent, menu proof+Cancel J2, C J3/own undo J4/redo J5/final undo J6, A+B unchanged, meta.rev=0");
                    return 0;
                }
                if(variant!=Scenario.ThirdRedoRefusal)
                {
                    Select(Position);item=FirstMenu();Need(!item.IsEnabled&&!SqlServerProcurement.CanSelectNextReceipt(Basis(),Position),"third arrival admitted");
                    opened!.IsOpen=false;
                }
                else Need(Basis().ThirdReceiptRegistered&&secondState.Journal.Single(x=>x.Operation==ownProof.OperationId).Generated.Length==248,
                    "REDO negative fixture must first create an actual B GRN3");
                Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
                Program.PumpUntil(()=>nextHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Any(r=>r.Id==ownProof.MovementId),"B's real selected movement history");
                var ownMovement=nextHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==ownProof.MovementId);
                nextHistory.SelectedItem=ownMovement;var removeOwn=Named<Button>(pane,"MovementDeleteButton");
                Program.PumpUntil(()=>removeOwn.IsEnabled,"B own cancellation enabled");
                RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>Click(removeOwn),"Отмена своего прихода",
                    $"Отменить свой приход на {ownMovement.Qty:0.###} {Shown(Position).Unit}?\n"+
                    $"Позиция: {Shown(Position).EstimateName}\nДата: {ownMovement.Date:dd.MM.yyyy}\nОстаток и статус будут пересчитаны.");
                Program.PumpUntil(()=>Ready()&&History(false).Count==1&&History(true).Count==0&&Row(Position).Received==6.25m,"B own actual undo");
                var undone=VerifyState(3,6.25m,secondState);
                var ownUndo=VerifyReceipt(cs,Deployment,session,History(false)[0]!,undone,true,next:true);
                Need(ownUndo.MovementId==ownProof.MovementId&&undone.Audit[^1][0].Equals(SqlWriteValue.From(ownUndo.Proof.AuditId))&&
                    undone.Audit[^1][4].Equals(SqlWriteValue.From(ownProof.MovementId))&&undone.Audit[^1][5].Equals(SqlWriteValue.From("delete")),"B Undo targeted the wrong movement");
                // Standalone host has no EstimateView toolbar; exercise the
                // same public-to-host history route used by its actual buttons.
                window.Activate();Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(false),"B own redo toolbar route");
                pane.UseOwnHistoryToolbar(false);
                Program.PumpUntil(()=>Ready()&&History(true).Count==1&&History(false).Count==0&&Row(Position).Received==10.25m,"B own redo");
                var redone=VerifyState(4,10.25m,undone);
                var ownRedo=VerifyReceipt(cs,Deployment,session,History(true)[0]!,redone,false,next:true);
                VerifySecondNative(redone,ownRedo);Need(ownRedo.MovementId!=ownProof.MovementId,"redo reused deleted physical ID");
                if(variant==Scenario.ThirdRedoRefusal)
                {
                    Need(redone.Journal.Single(x=>x.Operation==ownRedo.OperationId).Generated.Length==152&&
                        redone.Journal.Single(x=>x.Operation==ownProof.OperationId).Generated.Length==248&&
                        redone.Movements.All(x=>!x[0].Equals(SqlWriteValue.From(ownProof.MovementId))),
                        "REDO must have new physical ID and no GRN3 origin");
                    var ownerB=session;nextFloor=Basis().Cursor;
                    CloseForReopen(window,pane,Ready,"B REDO exact J4");
                    var beforeC=Read(cs,Deployment);
                    Need(SnapshotDigest(beforeC)==SnapshotDigest(redone),"closing B REDO altered J4");
                    window=Open(nextFloor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                    Program.PumpUntil(Ready,"C independent session after B REDO");
                    session=Member<Guid>(pane,"_scopedBuySession");status=Named<Button>(pane,"ProcurementStatusButton");
                    Need(session!=ownerA&&session!=ownerB&&History(true).Count==0&&History(false).Count==0&&
                        Row(Position).Received==10.25m&&Shown(Position).ReceivedValue==10.25m&&Row(Position).TwoIndependentArrivals&&
                        SqlServerProcurement.CanSelectThirdReceipt(Basis(),Position)&&!SqlServerProcurement.CanSelectNextReceipt(Basis(),Position),
                        "C candidate missing after exact B REDO or inherited old history");
                    Select(Position);_=FirstMenu();VerifyThirdRefusalMenu(opened!,initialThirdDisabled);
                    Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(beforeC)&&History(true).Count==0&&History(false).Count==0&&
                        Row(Position).Received==10.25m&&Row(Peer).Received==0m&&Row(Peer).Stage=="paid"&&!File.Exists(guard.ReportPath),
                        "third after B REDO changed J4/native rows/peer or history");
                    CloseForReopen(window,pane,Ready,"C exact B REDO refusal");
                    Need(SnapshotDigest(Read(cs,Deployment))==SnapshotDigest(beforeC)&&!File.Exists(guard.ReportPath),
                        "closing C altered exact REDO J4");
                    Console.WriteLine($"PASS P2.1 B REDO negative: A GRI2, original B GRN3 {ownProof.MovementId}, own undo then REDO152 {ownRedo.MovementId}; actual C both menus disabled, no C receipt, exact J4 peer and A+B, meta.rev=0");
                    return 0;
                }
                Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(true),"B final undo toolbar route");
                pane.UseOwnHistoryToolbar(true);
                Program.PumpUntil(()=>Ready()&&History(false).Count==1&&Row(Position).Received==6.25m,"B final undo");
                var final=VerifyState(5,6.25m,redone);
                var finalUndo=VerifyReceipt(cs,Deployment,session,History(false)[0]!,final,true,next:true);
                Need(finalUndo.MovementId==ownRedo.MovementId,"B final Undo targeted the wrong movement");
                nextFloor=Basis().Cursor;CloseForReopen(window,pane,Ready,"B after own final undo");
                window=Open(nextFloor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
                Program.PumpUntil(Ready,"reopen exact preserved A after all B writes");
                VerifyState(5,6.25m,final);
                Need(History(true).Count==0&&History(false).Count==0,"reopen unexpectedly inherited own history");
                Console.WriteLine("PASS P2.1 actual WPF first A / independent B / Cancel J1 / second J2 / own movement undo J3 / host history redo J4 / undo J5 / reopen unchanged A and peer / meta.rev=0");
                return 0;
            }
            // Any first movement (including partial stock) forbids another first gesture. Inspect, do not click.
            Select(Position);item=FirstMenu();
            Need(!item.IsEnabled&&!SqlServerProcurement.CanSelectFirstReceipt(Basis(),Position),"repeated arrival unexpectedly admitted");
            opened!.IsOpen=false;
            var expander=Named<Expander>(pane,"MovementHistoryExpander");expander.IsExpanded=true;
            var history=Named<DataGrid>(pane,"MovementHistoryGrid");
            Program.PumpUntil(()=>history.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Any(r=>r.Id==proof.MovementId),
                "actual stock history readback");
            var movement=history.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==proof.MovementId);
            history.SelectedItem=movement;var remove=Named<Button>(pane,"MovementDeleteButton");
            Program.PumpUntil(()=>remove.IsEnabled,"exact own arrival cancellation enabled");
            Need(!Named<Button>(pane,"MovementEditButton").IsEnabled,"unsupported movement edit enabled");
            RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>Click(remove),"Отмена своего прихода",
                $"Отменить свой приход на {movement.Qty:0.###} {Shown(Position).Unit}?\n"+
                $"Позиция: {Shown(Position).EstimateName}\nДата: {movement.Date:dd.MM.yyyy}\nОстаток и статус будут пересчитаны.");
            Program.PumpUntil(()=>Ready()&&History(false).Count==1&&History(true).Count==0&&Row(Position).Received==0m,
                "actual own receipt cancellation confirmed");
            var restored=Read(cs,Deployment);
            Need(restored.Graph==baseline.Graph&&restored.Movements.Length==0&&restored.Audit.Length==2&&restored.Journal.Length==2&&
                restored.Audit[0].SequenceEqual(applied.Audit[0])&&restored.Journal.Any(j=>SameJournal(j,applied.Journal[0]))&&
                Row(Position).Status==statusBefore&&Shown(Position).ReceivedValue==0m&&Row(Peer).Received==0m,
                "own cancellation did not exactly restore stock, protected facts and peer");
            var inverse=VerifyReceipt(cs,Deployment,session,History(false)[0]!,restored,true);
            Need(inverse.MovementId==proof.MovementId&&inverse.OperationId!=proof.OperationId&&
                restored.Audit[1][0].Equals(SqlWriteValue.From(inverse.Proof.AuditId))&&restored.Audit[1][4].Equals(SqlWriteValue.From(proof.MovementId))&&
                restored.Audit[1][5].Equals(SqlWriteValue.From("delete")),"exact own inverse audit mismatch");
            var floor=Basis().Cursor;window.Close();window=null;
            window=Open(floor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            Program.PumpUntil(Ready,"reopen authoritative procurement");
            var terminal=Read(cs,Deployment);
            Need(terminal.Graph==restored.Graph&&terminal.Movements.Length==0&&terminal.Audit.Length==2&&
                terminal.Audit.Zip(restored.Audit).All(p=>p.First.SequenceEqual(p.Second))&&terminal.Journal.Length==2&&
                terminal.Journal.All(a=>restored.Journal.Any(b=>SameJournal(a,b)))&&Row(Position).Received==0m&&Row(Position).Status==statusBefore&&
                !File.Exists(guard.ReportPath),"reopen changed native graph/audit/receipt or prohibited SQL called");
            Console.WriteLine($"PASS 703 actual WPF {(FixtureForRun.Partial?"ordinary partial":"shop full")} first receipt editable document/qty={ReceiptQuantity}, status={ReceiptStatus}, repeat disabled, own movement undo J0->2 movement={proof.MovementId} receipt={proof.OperationId} inverse={inverse.OperationId}; exact restored peer/stock/graph/reopen meta.rev blocks=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{EstimateUiSettings.CheckProfileDirectory=previousProfile;app?.Shutdown();}
    }
}