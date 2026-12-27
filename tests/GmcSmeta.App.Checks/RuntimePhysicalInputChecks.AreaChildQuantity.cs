using System.Data;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// One real immutable m² family on a fresh isolated restored Twin copy.
// This diagnostic neither invokes an admission method nor executes a business
// writer directly: disclosure, text input, Enter and own Undo use the mounted UI.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string AreaChildManifestFlag="GMC_INPUT_AREA_CHILD_QTY_MANIFEST";
    private const int AreaDocument=20066,AreaRoot=58137;
    private const string AreaDatabase="GmcSmetaPilot_TxMeasure_20261228Area1";
    private static readonly Guid AreaDatabaseGuid=Guid.Parse("BEA36D8F-012F-4ADA-BE4D-A7017713F1EF");
    private static SqlRuntimeInstallTarget? areaChildTarget;
    private static Guid areaEpoch;
    private static void AreaNeed(bool ok,string condition)
    { if(!ok)throw new InvalidOperationException("AREA_CHILD_QTY: "+condition); }
    internal static void ValidateAreaChildSelector()
    {
        if(Environment.GetEnvironmentVariable(AreaChildManifestFlag) is not {} path)return;
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??throw new InvalidOperationException("Exact area selector missing");
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){AreaChildManifestFlag,"GMC_INPUT_DISPOSABLE_COPY",
            "GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        AreaNeed(path.Length>0&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            Env("GMC_COST_DOCUMENT")==AreaDocument.ToString(CultureInfo.InvariantCulture)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(key=>key.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(key)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))),"exclusive restored area selector required");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));
        string Read(string key)=>manifest.RootElement.GetProperty(key).GetString()??throw new InvalidOperationException("Area manifest identity missing");
        string connection=Read("ConnectionString"),database=Read("Database"),deployment=Env("GMC_COST_DEPLOYMENT");
        Guid guid=Guid.Parse(Read("DatabaseGuid"));areaEpoch=Guid.Parse(Env("GMC_COST_EPOCH"));
        AreaNeed(database==AreaDatabase&&guid==AreaDatabaseGuid&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==guid&&
            areaEpoch!=Guid.Empty&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment)&&
            new SqlConnectionStringBuilder(connection).ConnectionString==new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION")).ConnectionString,
            "exact Area1 manifest/generation/transport required");
        areaChildTarget=new SqlRuntimeInstallTarget(connection,Read("Server"),database,guid);
    }

    private sealed record AreaImage(Dictionary<long,Dictionary<string,object?>> Rows,
        Dictionary<long,Dictionary<string,object?>> Purchases,long Journal,HashSet<Guid> SessionOperations,
        ContractTotals? Totals=null);
    private static AreaImage ReadAreaImage(string connection,string nonce,Guid session)=>
        ReadAreaImage(connection,nonce,session,areaChildTarget!,areaEpoch,AreaRoot,3);
    private static AreaImage ReadAreaImage(string connection,string nonce,Guid session,
        SqlRuntimeInstallTarget target,Guid epoch,int rootId,int children,bool totals=false)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            target.RequireIdentity(conn,tx);
            var floor=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
            AreaNeed(!floor.Cursor.IsPartial&&!floor.HistoryLost&&floor.Cursor.ProtocolEpoch==epoch,"complete exact area checkpoint required");
            var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,AreaDocument,ct,renameAndOrder:true);
            AreaNeed(owner is {ContractId:AreaDocument,Kind:"kp",CompanyId:2,Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null,AnnexNumber:""}&&owner.ProtocolEpoch==epoch,"exact unsigned ordinary Twin owner required");
            using var cmd=new SqlCommand("""
                SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                  WHERE sy.contract_id=@doc AND (p.id=@root OR p.parent_id=@root) ORDER BY p.id;
                SELECT q.* FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id
                  JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc AND (p.id=@root OR p.parent_id=@root) ORDER BY q.id;
                SELECT CASE WHEN (SELECT COUNT_BIG(*) FROM dbo.positions WHERE parent_id=@root)=@children
                  AND NOT EXISTS(SELECT 1 FROM dbo.positions child JOIN dbo.positions parent ON parent.id=child.parent_id WHERE parent.parent_id=@root)
                  AND NOT EXISTS(SELECT 1 FROM dbo.positions x JOIN dbo.positions p ON x.stage_src=p.id WHERE p.id=@root OR p.parent_id=@root)
                  AND NOT EXISTS(SELECT 1 FROM dbo.act_lines x JOIN dbo.positions p ON p.id=x.position_id WHERE p.id=@root OR p.parent_id=@root)
                  AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines x JOIN dbo.positions p ON p.id=x.position_id WHERE p.id=@root OR p.parent_id=@root)
                  AND NOT EXISTS(SELECT 1 FROM dbo.movements x JOIN dbo.positions p ON p.id=x.position_id WHERE p.id=@root OR p.parent_id=@root)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.stage_of=@doc OR c.base_contract_id=@doc)
                  THEN 1 ELSE 0 END;
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
                SELECT operation_id FROM dbo.gmc_write_operations WHERE client_session_id=@session;
                """,conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=AreaDocument;
            cmd.Parameters.Add("@root",SqlDbType.BigInt).Value=rootId;
            cmd.Parameters.Add("@children",SqlDbType.Int).Value=children;
            cmd.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
            using var reader=cmd.ExecuteReader();
            Dictionary<long,Dictionary<string,object?>> Rows()
            {
                var result=new Dictionary<long,Dictionary<string,object?>>();
                while(reader.Read())
                {
                    var row=new Dictionary<string,object?>(StringComparer.Ordinal);
                    for(int i=0;i<reader.FieldCount;i++)row.Add(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i));
                    result.Add(Convert.ToInt64(row["id"]),row);
                }
                return result;
            }
            var positions=Rows();AreaNeed(reader.NextResult(),"procurement image missing");var purchases=Rows();
            AreaNeed(reader.NextResult()&&reader.Read()&&reader.GetInt32(0)==1&&!reader.Read(),"family membership or protected reference changed");
            AreaNeed(reader.NextResult()&&reader.Read(),"journal image missing");long journal=reader.GetInt64(0);
            AreaNeed(!reader.Read()&&reader.NextResult(),"session journal image missing");
            var operations=new HashSet<Guid>();while(reader.Read())AreaNeed(operations.Add(reader.GetGuid(0)),"duplicate journal operation");
            AreaNeed(!reader.NextResult()&&positions.Count==children+1&&positions.TryGetValue(rootId,out var root)&&root["parent_id"] is null&&
                Area.IsSummary(root["extra_json"] as string)&&root["area_manual"] is null,"exact native derived m2 root and three children required");
            root=positions[rootId];
            AreaNeed(positions.Values.All(p=>Equals(p["system_id"],root["system_id"])&&p["stage_src"] is null&&Equals(p["out_of_kp"],false))&&
                positions.Where(p=>p.Key!=rootId).All(p=>Convert.ToInt64(p.Value["parent_id"])==rootId&&!Area.IsSummary(p.Value["extra_json"] as string))&&
                purchases.Count==1&&Convert.ToInt64(purchases.Values.Single()["position_id"])==rootId&&purchases.Values.Single()["cost_price"] is null,
                "exact native child/retained purchase role changed");
            reader.Close();
            var canonical=totals?Totals.ReadSelected(conn,[AreaDocument],ct,tx,rehearsalSchema:32).Single():null;
            return new AreaImage(positions,purchases,journal,operations,canonical);
        },default).GetAwaiter().GetResult();

    private static bool AreaNativeEqual(object? a,object? b)=>a switch
    {
        double d=>b is double e&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(e),
        float f=>b is float g&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(g),
        byte[] bytes=>b is byte[] other&&bytes.AsSpan().SequenceEqual(other),
        _=>Equals(a,b)
    };
    private static bool AreaRowsEqual(Dictionary<long,Dictionary<string,object?>> expected,Dictionary<long,Dictionary<string,object?>> actual)=>
        expected.Count==actual.Count&&expected.All(pair=>actual.TryGetValue(pair.Key,out var row)&&row.Count==pair.Value.Count&&
            pair.Value.All(cell=>row.TryGetValue(cell.Key,out var value)&&AreaNativeEqual(cell.Value,value)));
    private static IEnumerable<T> AreaVisuals<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);if(child is T member)yield return member;
            foreach(var next in AreaVisuals<T>(child))yield return next;
        }
    }

    private static int RunAreaChildQuantity(EstimateView page,string connection,string nonce,int document,Func<string,object?> state,Func<bool> idle)
    {
        string phase="preflight";
        try
        {
            AreaNeed(document==AreaDocument&&areaChildTarget is not null&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&
                state("_scopedReadNonce") is string ownerNonce&&ownerNonce==nonce&&state("_scopedSession") is Guid&&idle(),"exact mounted owner/session required");
            var session=(Guid)state("_scopedSession")!;
            bool Unsafe()=>state("_scopedUnresolved") is not null||state("_saveError") is not null||state("_serverConflict") is true||
                state("_scopedQueue") is ContractCellSaveQueue q&&(q.Blocked||q.FirstFailure is not null)||
                state("_cellSaveQueue") is ContractCellSaveQueue legacy&&(legacy.Blocked||legacy.FirstFailure is not null);
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>
                state(key) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> history?history.ToArray():[];
            AreaNeed(session!=Guid.Empty&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"fresh exact local history required");
            var before=ReadAreaImage(connection,nonce,session);
            AreaNeed(before.Journal==0&&before.SessionOperations.Count==0,"fresh untouched database required");
            ClaimChaos(document,AreaRoot); // no replay on this database GUID/epoch/document
            var family=before.Rows.Where(pair=>pair.Key!=AreaRoot).OrderBy(pair=>pair.Key).ToArray();
            decimal Total(long changed=0,double replacement=0)=>AreaCellPresentation.SummaryQuantity(family.Select(pair=>
                (pair.Value["name"] as string??"",pair.Value["unit"] as string??"",
                 pair.Key==changed?replacement:(double?)pair.Value["qty"]??0d,(double?)pair.Value["area_manual"])));
            var parentBefore=before.Rows[AreaRoot]["qty"] as double?;
            AreaNeed(parentBefore.HasValue&&Money.FromDouble(parentBefore.Value)==Total(),"authoritative parent quantity must already equal child area sum");
            long child=0;string input="";double childAfter=0,parentAfter=0;
            SqlWriteValue keyBefore=SqlWriteValue.From(null),keyAfter=keyBefore,mapAfter=keyBefore;
            foreach(var pair in family)
            {
                var m=pair.Value;
                if(m["qty"] is not double old||!double.IsFinite(old)||old<0||old>1e9)continue;
                string text=(old+1.25d).ToString("0.######",CultureInfo.InvariantCulture);
                var map=SqlWriteValue.From(m["formulas"]);
                var key=SqlFormulaKeyEvidence.Read(map,"qty");
                var prepared=SqlPositionNumericPolicy.Prepare(SqlPositionNumericField.Quantity,SqlWriteValue.From(old),key,text);
                if(prepared.Value.Value is not double next||next==old)continue;
                var total=Total(pair.Key,next);
                if(total==Total())continue;
                var projected=SqlFormulaKeyEvidence.Patch(map,"qty",key,prepared.Formula);
                // Choose an actually reversible native map, not a formatting
                // normalization case unrelated to this one child scenario.
                if(!SqlFormulaKeyEvidence.Patch(projected,"qty",prepared.Formula,key).Equals(map))continue;
                child=pair.Key;input=text;childAfter=next;parentAfter=(double)total;keyBefore=key;keyAfter=prepared.Formula;mapAfter=projected;break;
            }
            AreaNeed(child>0&&childAfter>=0&&parentAfter>=0,"no child with reversible native map and changed m2 total");
            phase="expand";
            AreaNeed(page.FindName("EstimateGrid") is DataGrid&&Equals(state("_visibleEstimateMode"),"estimate"),"actual Estimate tab required");
            var grid=(DataGrid)page.FindName("EstimateGrid");
            EditableEstimateRow Mounted(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsVirtual&&!r.IsGroup);
            var header=Mounted(AreaRoot);
            AreaNeed(header.IsAreaSummary&&header.IsExpandable&&header.IsCollapsed,"actual collapsed m2 root required");
            var number=grid.Columns.Single(c=>c.SortMemberPath=="number"&&c.Visibility==Visibility.Visible);
            grid.ScrollIntoView(header,number);grid.UpdateLayout();
            var numberCell=ScopedEnterHarness.VisibleCell(grid,header,number);
            AreaNeed(numberCell is not null,"actual root disclosure cell not visible");
            var buttons=AreaVisuals<Button>(numberCell!).Where(b=>b.IsVisible&&b.IsEnabled&&ReferenceEquals(b.DataContext,header)).Take(2).ToArray();
            AreaNeed(buttons.Length==1,"exact area disclosure button required");
            CostTabToolbarChecks.Click(buttons[0]);
            Program.PumpUntil(()=>Unsafe()||idle()&&grid.Items.OfType<EditableEstimateRow>().Count(r=>r.Source.ParentPositionId==AreaRoot&&!r.IsVirtual)==3,"actual three area children opened");
            AreaNeed(!Unsafe()&&!Mounted(AreaRoot).IsCollapsed&&ReadAreaImage(connection,nonce,session).Journal==before.Journal,"disclosure must be view-only");
            var leaf=Mounted(child);
            AreaNeed(leaf.IsSub&&!leaf.IsAreaSummary&&!leaf.OutOfKp&&leaf.Source.ParentPositionId==AreaRoot,"exact physical child editor required");
            var qty=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)=="qty");
            var sample=new Sample(new Slot(1,"qty",child,true)){Input=input};
            phase="forward gesture";
            AreaNeed(Gesture(grid,leaf,qty,sample)&&sample.Ready&&sample.Committed&&sample.CommitEvents==1,"actual native child gesture refused; do not retry");
            Program.PumpUntil(()=>Unsafe()||idle(),"own area quantity authoritative readback");
            AreaNeed(!Unsafe(),"unresolved area write; do not retry or undo");
            phase="forward proof";
            var after=ReadAreaImage(connection,nonce,session);
            var history=History("_scopedUndo");
            AreaNeed(history.Length==1&&history[0].Command.Adapter is SqlEstimateIdentityCommand,"exact own identity quantity history missing");
            var step=history[0];
            var expected=new Dictionary<SqlWriteTarget,(SqlWriteValue Before,SqlWriteValue After)>
            {
                [new(SqlWriteEntity.Position,child,"qty")]=(SqlWriteValue.From(before.Rows[child]["qty"]),SqlWriteValue.From(childAfter)),
                [new(SqlWriteEntity.Position,child,"formula_qty")]=(keyBefore,keyAfter),
                [new(SqlWriteEntity.Position,AreaRoot,"qty")]=(SqlWriteValue.From(before.Rows[AreaRoot]["qty"]),SqlWriteValue.From(parentAfter))
            };
            void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) actual,bool inverse)
            {
                var receipt=SqlWriteReceipt.RequireConfirmed(session,actual.Command.Intent,actual.Result);
                AreaNeed(receipt.Changes.Count==expected.Count&&receipt.Changes.All(c=>expected.TryGetValue(c.Target,out var v)&&
                    c.Before.Equals(inverse?v.After:v.Before)&&c.After.Equals(inverse?v.Before:v.After)),"exact child key and derived parent receipt required");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,actual.Command.Intent,actual.Result);
                using var proof=new SqlCommand("SELECT generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id AND client_session_id=@session",conn);
                proof.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=actual.Command.Intent.OperationId;
                proof.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
                AreaNeed(proof.ExecuteScalar() is byte[] bytes&&receipt.GeneratedIdentity is byte[] own&&bytes.SequenceEqual(own),"exact generated receipt witness missing");
            }
            Receipt(step,false);
            var expectedRows=before.Rows.ToDictionary(p=>p.Key,p=>new Dictionary<string,object?>(p.Value,StringComparer.Ordinal));
            expectedRows[child]["qty"]=childAfter;expectedRows[child]["formulas"]=mapAfter.Value;expectedRows[AreaRoot]["qty"]=parentAfter;
            bool displayed=Mounted(child).Source.Qty==Money.FromDouble(childAfter)&&Mounted(AreaRoot).Source.Qty==Money.FromDouble(parentAfter);
            AreaNeed(after.Journal==before.Journal+1&&after.SessionOperations.SetEquals([step.Command.Intent.OperationId])&&
                AreaRowsEqual(expectedRows,after.Rows)&&AreaRowsEqual(before.Purchases,after.Purchases)&&displayed,
                "forward native family/retained procurement/display proof differs; do not undo");
            Console.WriteLine($"PASS AREA_CHILD_FORWARD doc={AreaDocument} root={AreaRoot} child={child} native_rows=4 purchase_rows=1 receipt_targets=3 parent_recalculated=True display_exact=True no_extra_operation=True");
            phase="own Undo";
            AreaNeed(!Unsafe()&&page.FindName("UndoButton") is Button {IsVisible:true,IsEnabled:true},"own Undo unavailable");
            CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
            Program.PumpUntil(()=>Unsafe()||idle(),"own area Undo authoritative readback");
            AreaNeed(!Unsafe(),"unresolved inverse; never retry");
            phase="inverse proof";
            var restored=ReadAreaImage(connection,nonce,session);var redo=History("_scopedRedo");
            AreaNeed(History("_scopedUndo").Length==0&&redo.Length==1&&redo[0].Command.Adapter is SqlEstimateIdentityCommand,"exact own inverse history missing");
            Receipt(redo[0],true);
            AreaNeed(restored.Journal==after.Journal+1&&restored.SessionOperations.SetEquals([step.Command.Intent.OperationId,redo[0].Command.Intent.OperationId])&&
                AreaRowsEqual(before.Rows,restored.Rows)&&AreaRowsEqual(before.Purchases,restored.Purchases)&&
                Mounted(child).Source.Qty==Money.FromDouble((double)before.Rows[child]["qty"]!)&&
                Mounted(AreaRoot).Source.Qty==Money.FromDouble(parentBefore!.Value),"inverse exact native/display proof differs");
            Console.WriteLine($"PASS AREA_CHILD_UNDO doc={AreaDocument} root={AreaRoot} child={child} native_rows_restored=4 purchase_rows_unchanged=1 forward_inverse_receipts=2 no_replay=True");
            return 0;
        }
        catch(Exception ex){Console.WriteLine($"FAIL AREA_CHILD_QTY phase={phase} error={ex.GetType().Name} no_replay=True");return 1;}
    }
}
