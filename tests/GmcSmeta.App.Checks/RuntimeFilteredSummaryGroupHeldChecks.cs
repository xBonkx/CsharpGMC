using System.Data;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real search-filtered ordinary KP selector edits only visible members,
// but must retain the full original membership in its native proof. Verify
// existing editor, next editor while SQL waits, and own inverse independently.
internal static class RuntimeFilteredSummaryGroupHeldChecks
{
    private const int LegacyDocument=30072;
    private const long LegacyASystem=42949,LegacyBSystem=42950;
    private const string Database="GmcSmetaPilot_Test_Dot_GroupWorkFilteredB_20261227",Deployment="8437176c114e45c1bb6ebd978e00d9d4";
    private static readonly Guid DatabaseGuid=Guid.Parse("7427b3fc-f262-485d-8059-1969e9055fa0"),LegacyEpoch=Guid.Parse("015c3636-1ccb-439a-a10d-45a29cfc2112");
    private sealed record Scope(int Document,Guid Epoch,long ASystem,long BSystem,long[] A,long[] B,long[] FullA,long[] FullB,
        string Search,int Rows,int Systems);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? M(object? o,string n)=>o?.GetType().GetField(n,Members)?.GetValue(o)??o?.GetType().GetProperty(n,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FILTERED_GROUP_HELD: "+why);}
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>[Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,row.ShownMoney.Value.WCostText,row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];
    private sealed record Image(SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,string Owner,string Systems,string Other,
        Dictionary<long,SqlWriteValue> Sell,Dictionary<long,SqlWriteValue> Cost,long Journal);
    private static string Digest(SqlDataReader reader,Action<SqlDataReader>? capture,out int count,params string[] omit)
    {
        int rows=0;var hash=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(reader.FieldCount);
            while(reader.Read())
            {
                rows++;writer.Write(true);capture?.Invoke(reader);
                for(int i=0;i<reader.FieldCount;i++)
                {var field=reader.GetName(i);writer.Write(field);if(!omit.Contains(field,StringComparer.Ordinal))SqlNativeValueWitness.WriteEvidence(writer,reader,i);}
            }
            writer.Write(false);
        });count=rows;return hash;
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_SAVE")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_FILTERED_GROUP_HELD")=="1"&&document==LegacyDocument&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==DatabaseGuid&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var epoch)&&epoch==LegacyEpoch&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact pristine private filtered fixture");
        return RunCore(page,connection,nonce,new(LegacyDocument,LegacyEpoch,LegacyASystem,LegacyBSystem,
            [71124,71125,71126],[71129,71131],[71124,71125,71126,71127],[71128,71129,71130,71131],"123",47,20));
    }

    // Only the strictly owned LocalDB startup path may call this entry. The
    // existing restored-runtime selector above keeps its original exact pins.
    internal static int RunOwned(EstimateView page,string connection,string nonce,Guid epoch,Guid databaseGuid,string server)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection,nonce);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial&&M(page,"_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(cursor),
            "fresh owned fixture owner/checkpoint differs");
        using var cmd=new SqlCommand("""
            SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')),CONVERT(nvarchar(128),@@SERVERNAME),r.database_guid
                FROM sys.database_recovery_status r WHERE database_id=DB_ID();
            SELECT c.id FROM dbo.contracts c WHERE c.number=N'R66 isolated draft 0' AND c.kind=N'kp' AND c.locked=0
                AND c.company_id IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL
                AND c.stage_sum IS NULL AND c.smr_mode=N'pos' AND c.form=N'kp'
                AND (SELECT COUNT(*) FROM dbo.systems WHERE contract_id=c.id)=3
                AND (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=c.id)=2500
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT s.contract_id,s.id,s.name,p.id,p.[order],p.name,p.unit,p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost
                FROM dbo.systems s JOIN dbo.contracts c ON c.id=s.contract_id JOIN dbo.positions p ON p.system_id=s.id
                WHERE c.number=N'R66 isolated draft 0' AND s.name IN(N'S01 filtered A',N'S01 filtered B')
                AND s.parent_id IS NULL AND s.stage_sys_src IS NULL AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                AND NOT EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.positions z WHERE z.parent_id=p.id)
                ORDER BY s.name,p.[order];
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        int doc;long aSystem=0,bSystem=0;var a=new long[4];var b=new long[4];
        using(var reader=cmd.ExecuteReader())
        {
            Need(reader.Read()&&reader.GetInt32(0)==1&&reader.GetString(1)==server&&reader.GetGuid(2)==databaseGuid&&!reader.Read()&&
                reader.NextResult()&&reader.Read(),"owned fixture database identity differs");
            doc=checked((int)reader.GetInt64(0));
            Need(M(page,"_estimate") is EstimateDocument display&&display.ContractId==doc&&!reader.Read()&&reader.NextResult(),
                "exact ordinary owned target missing");
            var all=new HashSet<long>();
            for(int i=0;i<8;i++)
            {
                var j=i%4;bool first=i<4;bool match=first?j<3:j%2==1;
                Need(reader.Read()&&reader.GetInt64(0)==doc&&reader.GetInt64(1)>0&&reader.GetString(2)==(first?"S01 filtered A":"S01 filtered B")&&
                    reader.GetInt64(3)>0&&all.Add(reader.GetInt64(3))&&reader.GetInt32(4)==j&&
                    reader.GetString(5)==(match?"S01G123 ":"S01 hidden ")+(first?"A ":"B ")+(j+1)&&reader.GetString(6)=="pcs"&&
                    reader.GetDouble(7)==j+1&&reader.GetDouble(8)==(first?5:8)+j&&reader.GetDouble(9)==(first?2:4)+j&&
                    reader.GetDouble(10)==(first?1:2)+j&&reader.IsDBNull(11)&&reader.IsDBNull(12),"exact preguard root values changed");
                var system=reader.GetInt64(1);
                if(first){if(j==0)aSystem=system;Need(aSystem==system,"A system differs");a[j]=reader.GetInt64(3);}
                else {if(j==0)bSystem=system;Need(bSystem==system&&bSystem!=aSystem,"B system differs");b[j]=reader.GetInt64(3);}
            }
            Need(!reader.Read()&&reader.NextResult()&&reader.Read()&&reader.GetInt64(0)==0&&!reader.Read()&&!reader.NextResult(),
                "fixture already used, no replay");
        }
        tx.Commit();
        Console.WriteLine($"FILTERED_GROUP_OWNED_SEED document={doc} native_rows=2500 systems=3 pristine_journal=0");
        return RunCore(page,connection,nonce,new(doc,epoch,aSystem,bSystem,a[..3],[b[1],b[3]],a,b,"S01G123",2500,3));
    }

    private static int RunCore(EstimateView page,string connection,string nonce,Scope scope)
    {
        var (Document,Epoch,ASystem,BSystem,A,B,FullA,FullB,search,expectedRows,expectedSystems)=scope;
        long[] Ids=[..FullA,..FullB];
        object? S(string n)=>M(page,n);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        string State()=> $"unsafe={Unsafe()} pending={S("_scopedWritePending")} writes={S("_pendingWrites")} undo={History("_scopedUndo").Length} readback={S("_saveAwaitingReadback")} snapshot={S("SummarySnapshotReady")} burst={S("_scopedCellBurst") is not null} error={S("_saveError")} conflict={S("_serverConflict")} unresolved={S("_scopedUnresolved") is not null}";
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            S(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        var session=(Guid)S("_scopedSession")!;
        var ledger=(CellEditRecoveryLedger)S("_cellRecovery")!;
        Need(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&ledger.Count==0,"fresh owner/history required");
        bool Current()=>Idle()&&!Unsafe()&&Equals(S("_visibleEstimateMode"),"summary")&&
            S("_scopedCursor") is SqlWriteFeedCursor parent&&S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&
            parent.IsSameCompletedCheckpoint(summary)&&S("_costSummaryData") is CostSummaryData;
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Current(),"current native filtered Summary");
        Need(Current()&&S("_summaryMode") is "kp"&&S("_summarySort") is "kp"&&S("ScopedSummaryUnfiltered") is true&&
            S("_estimate") is EstimateDocument {Locked:false,MoneyFromStages:false,SmrMode:"pos"},"exact unfiltered filtered Summary unavailable "+State());
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");grid.UpdateLayout();
        var data=(CostSummaryData)S("_costSummaryData")!;
        object? source=null;
        EstimateView.SummaryRow Header(long system)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==system);
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
        DataGridColumn Column(string key)=>grid.Columns.Single(c=>c.SortMemberPath==key&&c.Visibility==Visibility.Visible);
        Need(data.Rows.Count==expectedRows&&Header(ASystem).MemberIds.SequenceEqual(FullA)&&Header(BSystem).MemberIds.SequenceEqual(FullB)&&
            Ids.All(id=>Row(id) is {Kind:"pos",IsFact:false,IsWork:false,HasKids:false,IsTransport:false,SupplierGroupKey:null,MemberIds:[var physical]}&&id==physical),
            "exact complete native groups not mounted before search");
        ((TextBox)panel.FindName("SummarySearch")).Text=search;
        Program.PumpUntil(()=>Unsafe()||Current()&&S("ScopedSummaryUnfiltered") is false&&S("_summarySearchDirty") is false&&
            M(S("_summarySearchProjection"),"IsPending") is false&&S("_summaryDeferredRows") is null,"actual search selector settled");
        Need(!Unsafe()&&Current()&&S("ScopedSummaryUnfiltered") is false&&Header(ASystem).MemberIds.SequenceEqual(A)&&
            Header(BSystem).MemberIds.SequenceEqual(B),"actual search did not produce both exact partial selectors");
        var visible=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsPositionRow).Select(r=>r.PositionId).ToHashSet();
        Need(A.Concat(B).All(visible.Contains)&&Ids.Except(A.Concat(B)).All(id=>!visible.Contains(id))&&
            S("_summaryLabels") is IReadOnlyDictionary<long,string> labels&&
            visible.SetEquals(data.Rows.Where(r=>GridSearchQuery.MatchesAll(GridSearchQuery.Words(search),r.Name,labels.GetValueOrDefault(r.SystemId,""),r.Supplier)).Select(r=>r.Id)),
            "mounted filtered subset differs from exact search matches");
        Console.WriteLine($"FILTERED_GROUP_SELECTION search={search} visible_total={visible.Count} A={string.Join(',',A)} fullA={string.Join(',',FullA)} B={string.Join(',',B)} fullB={string.Join(',',FullB)}");
        source=grid.ItemsSource;
        var before=Read();
        Need(before.Journal==0&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor)&&
            before.Graph.HasCompleteNativeSnapshot&&!before.Graph.HasOtherContract&&Ids.All(id=>before.Sell[id].Value is null),
            "exact pristine filtered baseline differs; no replay");
        var desired=A.Select(id=>new SqlWriteChange(new(SqlWriteEntity.Position,id,"work_sell"),before.Sell[id],SqlWriteValue.From(7d))).ToArray();
        var desiredB=B.Select(id=>new SqlWriteChange(new(SqlWriteEntity.Position,id,"work_cost"),before.Cost[id],SqlWriteValue.From(8d))).ToArray();
        Need(desiredB.All(c=>!c.Expected.Equals(c.Desired)),"B fixture must exercise real changes");
        CostSummaryData Frame(bool a,bool b)=>data with {Rows=data.Rows.Select(row=>a&&A.Contains(row.Id)?row with
            {UWsell=7m,WSell=Money.Amount(row.Qty,7m,MidpointRounding.ToEven),NowSell=false}:b&&B.Contains(row.Id)?row with
            {UWcost=8m,WCost=Money.Amount(row.Qty,8m,MidpointRounding.ToEven),NowCost=false}:row).ToArray()};
        var initialUnits=A.ToDictionary(id=>id,id=>Row(id).PreviewWorkSellText);
        var initialCostUnits=B.ToDictionary(id=>id,id=>Row(id).PreviewWorkCostText);
        var initialGroupUnit=Header(ASystem).PreviewWorkSellText;
        var initialCostGroupUnit=Header(BSystem).PreviewWorkCostText;
        var original=before.Graph;
        bool Exact(bool changed,bool nextChanged,bool report)
        {
            var expected=Frame(changed,nextChanged);var shown=expected.Rows.Where(r=>visible.Contains(r.Id)).ToArray();
            if(!visible.SetEquals(grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsPositionRow).Select(r=>r.PositionId)))return false;
            bool leaves=A.All(id=>expected.Rows.Single(r=>r.Id==id) is {} e&&Paint(Row(id)).SequenceEqual(Values(e.MCost,e.MSell,e.WCost,e.WSell))&&
                Row(id).PreviewWorkSellText==(changed?SummaryMoneyDisplay.Unit(7m,false,false).Text:initialUnits[id])) &&
                B.All(id=>expected.Rows.Single(r=>r.Id==id) is {} e&&Paint(Row(id)).SequenceEqual(Values(e.MCost,e.MSell,e.WCost,e.WSell)) &&
                    Row(id).PreviewWorkCostText==(nextChanged?SummaryMoneyDisplay.Unit(8m,false,false).Text:initialCostUnits[id]));
            var group=expected.Rows.Where(r=>A.Contains(r.Id)).ToArray();
            bool heading=Paint(Header(ASystem)).SequenceEqual(Values(group.Sum(r=>r.MCost),group.Sum(r=>r.MSell),group.Sum(r=>r.WCost),group.Sum(r=>r.WSell)))&&
                Header(ASystem).PreviewWorkSellText==(changed?Money.Format(7m):initialGroupUnit);
            var nextGroup=expected.Rows.Where(r=>B.Contains(r.Id)).ToArray();
            heading=heading&&Paint(Header(BSystem)).SequenceEqual(Values(nextGroup.Sum(r=>r.MCost),nextGroup.Sum(r=>r.MSell),nextGroup.Sum(r=>r.WCost),nextGroup.Sum(r=>r.WSell))) &&
                Header(BSystem).PreviewWorkCostText==(nextChanged?Money.Format(8m):initialCostGroupUnit);
            decimal mc=shown.Sum(r=>r.MCost),ms=shown.Sum(r=>r.MSell),wc=shown.Sum(r=>r.WCost),ws=shown.Sum(r=>r.WSell);
            bool footer=Paint(grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow)).SequenceEqual(Values(mc,ms,wc,ws));
            (string,decimal)[] tiles=[("SummaryTileMatValue",ms),("SummaryTileWorkValue",ws),
                ("SummaryTileCostValue",mc+wc),("SummaryTileSellValue",ms+ws),("SummaryTileMatMarginValue",ms-mc),("SummaryTileWorkMarginValue",ws-wc)];
            bool tile=tiles.All(t=>panel.FindName(t.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(t.Item2));
            if(report)Console.WriteLine($"FILTERED_GROUP_PAINT changed={changed} next={nextChanged} leaves={leaves} heading={heading} footer={footer} six_tiles={tile}");
            return leaves&&heading&&footer&&tile;
        }
        Need(Exact(false,false,true),"filtered native initial amounts differ");
        bool Gate(string method,EstimateView.SummaryRow row,string col)=>
            typeof(EstimateView).GetMethod(method,Members)!.Invoke(page,[row,col]) is true;
        (bool Opened,bool Accepted) Gesture(long system,string key,string text,bool commit)
        {
            var row=Header(system);var col=Column(key);var watch=Stopwatch.StartNew();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col);
            if(cell is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,col);}
            Need(cell is not null,"actual group cell not mounted");
            double scroll=watch.Elapsed.TotalMilliseconds;watch.Restart();GridEditingChecks.Click(cell!,1);
            bool selected=ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col)&&cell!.IsKeyboardFocusWithin&&!cell.IsEditing;
            double click=watch.Elapsed.TotalMilliseconds;watch.Restart();var typed=GridEditingChecks.TypeAtCell(cell!,text);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool open=selected&&typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==text;
            double symbol=watch.Elapsed.TotalMilliseconds,enter=0;int commits=0;bool canceled=false;
            void End(object? _,DataGridCellEditEndingEventArgs e)
            {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}}
            if(open&&commit)
            {
                grid.CellEditEnding+=End;watch.Restart();
                try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=End;enter=watch.Elapsed.TotalMilliseconds;}
            }
            bool accepted=open&&commit&&commits==1&&!canceled&&GridEditInteraction.EditingCellContent(grid) is null;
            if(!accepted&&editor is not null)grid.CancelEdit(DataGridEditingUnit.Cell);
            Console.WriteLine($"FILTERED_GROUP_GESTURE system={system} field={key} scroll_ms={scroll:F2} click_ms={click:F2} symbol_ms={symbol:F2} enter_ms={enter:F2} opened={open} accepted={accepted} {State()}");
            return (open,accepted);
        }
        // Observe native originals and owner fences, not a second admission,
        // fake fixture projection or writer. On refusal this identifies which
        // witness was withheld without submitting/repeating another command.
        void AdmissionEvidence(long system,string field)
        {
            var row=Header(system);
            var baseline=M(M(S("_summaryAggregateBaseline"),"AmountSnapshot"),"Data");
            var numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
            var kp=M(S("_scopedCells"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
            var suppliers=S("_scopedSummarySuppliers") as IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>;
            Console.WriteLine($"FILTERED_GROUP_EVIDENCE system={system} shape={row is {Kind:"system",IsTransport:false,IsFact:false,IsWork:false,HasKids:false,SupplierGroupKey:null,SupplierMixed:false}} ordinary={S("OrdinaryEstimateMoneyOwner")} supplier_owner={S("SummarySupplierSelectionDocument")} display={S("SummaryDisplayCurrent")} search_scope={S("SummaryGroupSearchScope")} readonly={S("_summaryReadOnlyShape")} confirmed_order={S("_summaryConfirmedOrder") is not null} supplier_dialog={S("_summarySupplierDialogOpen")} projection={M(S("_summaryProjection"),"IsPending")} search_pending={M(S("_summarySearchProjection"),"IsPending")} deferred={S("_summaryDeferredRows") is not null} baseline={ReferenceEquals(data,baseline)} kp_count={kp?.Count} summary_count={numbers?.Count} supplier_count={suppliers?.Count}");
            foreach(var id in row.MemberIds)
            {
                var cell=numbers?.GetValueOrDefault((id,field));var parent=kp?.GetValueOrDefault((id,"purchase_price"));var witness=suppliers?.GetValueOrDefault(id);
                bool identity=cell is not null&&parent is not null&&SqlPlainPositionRead.SameIdentity(cell.Identity,parent.Identity);
                bool vacant=witness is {IsProcurementAbsent:true,SupplierId:null,SupplierName:null,NativeInvoiceFact:null,Form:"" or "kp",Source.Length:0};
                bool witnessMatches=cell is not null&&witness is not null&&witness.SystemId==system&&witness.ObjectId==cell.Identity.ObjectId&&
                    witness.PositionName==cell.Identity.Name.Value as string&&witness.Unit==cell.Identity.Unit.Value as string;
                Console.WriteLine($"FILTERED_GROUP_MEMBER id={id} field={field} summary={cell is not null} kp={parent is not null} identity={identity} schema_root={cell?.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false}} formula_absent={cell?.FormulaEvidence.Value is null} witness={witness is not null} vacant={vacant} match={witnessMatches}");
            }
        }
        AdmissionEvidence(ASystem,"work_sell");AdmissionEvidence(BSystem,"work_cost");
        Console.WriteLine($"FILTERED_GROUP_GATE A_standalone={Gate("SummaryCellAllowed",Header(ASystem),"w_usell")} B_standalone={Gate("SummaryCellAllowed",Header(BSystem),"w_ucost")} A_common={Gate("SummaryGroupWorkAvailable",Header(ASystem),"w_usell")} B_common={Gate("SummaryGroupWorkAvailable",Header(BSystem),"w_ucost")}");
        bool preFrame=false,secondOpen=false,secondAccepted=false,blocked=false;Func<bool>[] filteredWitnesses=[];bool witnessWasCurrent=false;
        string DispatcherState(out bool exact,bool afterB=false)
        {
            var burst=S("_scopedCellBurst");var lane=M(burst,"SummaryGroupLane");
            var reserved=(M(lane,"Reservations") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
            var accepted=(M(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
            var preparation=M(burst,"Preparation") as Task;
            var first=accepted.FirstOrDefault();
            var cmd=M(first,"Command") as SqlWritePreparedCommand;
            exact=(afterB?(reserved.Length is 1 or 2)&&(accepted.Length is 1 or 2):reserved.Length==1&&accepted.Length==1)&&cmd is not null&&
                ReferenceEquals(M(reserved[0],"Prepared"),cmd)&&M(reserved[0],"ExactMembership") is true&&
                M(first,"Completion") is Task {IsCompleted:false}&&cmd.Adapter is SqlPurchasePriceKeyCommand number&&
                number.Field==SqlPositionNumericField.WorkSell&&number.MatchesOwnedSummarySystemWorkSelection(ASystem,A,FullA)&&
                cmd.Intent.ClientSessionId==session&&cmd.Intent.ProtocolEpoch==before.Cursor.ProtocolEpoch&&
                cmd.Intent.Changes.SequenceEqual(desired.OrderBy(c=>c.Target.Id));
            return $"prepare={preparation?.Status} reserved={reserved.Length} prepared={reserved.Count(r=>M(r,"Prepared") is SqlWritePreparedCommand)} accepted={accepted.Length} next={M(burst,"Next")} queue={S("ScopedQueuePending")} first_operation={cmd?.Intent.OperationId} {State()}";
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.work_sell IS NULL",conn,tx){CommandTimeout=5};
                var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);
                hold.Parameters.Add("@system",SqlDbType.BigInt).Value=ASystem;
                foreach(var id in A){idParam.Value=id;Need(Convert.ToInt64(hold.ExecuteScalar())==id,"hold complete exact A system");}
                using var holderId=new SqlCommand("SELECT @@SPID",conn,tx){CommandTimeout=2};
                int holder=Convert.ToInt32(holderId.ExecuteScalar());
                Need(holder>0,"invalid held session");
                using var observer=new FilteredSummaryHeldObserver(connection,nonce,before.Cursor,holder);
                observer.HolderLocks();
                Need(observer.JournalEmpty(),"held fixture journal is not pristine");
                var result=Gesture(ASystem,"w_usell","7",true);
                if(!result.Accepted)
                {
                    Need(Read().Journal==0&&History("_scopedUndo").Length==0,"refused editor unexpectedly changed journal");
                    Console.WriteLine("FILTERED_GROUP_UNAVAILABLE actual A refused; no native write");return 1;
                }
                var timer=Stopwatch.StartNew();
                long lastPoll=-150;
                FilteredSummaryHeldObserver.Request? direct=null;
                bool Waiting()
                {
                    if(Unsafe() || direct is not null || timer.ElapsedMilliseconds>=15000)return true;
                    if(timer.ElapsedMilliseconds-lastPoll<150)return false;
                    lastPoll=timer.ElapsedMilliseconds;
                    var state=DispatcherState(out var exact);
                    direct=observer.Sample(lastPoll,state,exact);
                    return direct is not null;
                }
                FilteredSummaryHeldObserver.Request? heldNow=null;
                try
                {
                    Program.PumpUntil(Waiting,"actual filtered first native lock wait");
                    var dispatch=DispatcherState(out var firstExact);
                    heldNow=observer.Sample(timer.ElapsedMilliseconds,dispatch,firstExact,forceLog:true);
                    if(!Unsafe()&&direct is not null&&heldNow is not null&&
                        heldNow.Session==direct.Session&&heldNow.RequestId==direct.RequestId&&observer.JournalEmpty()&&
                        timer.ElapsedMilliseconds<15000)
                    {
                        // The journal query has returned; prove the SAME
                        // physical request still waits before allowing B.
                        heldNow=observer.Sample(timer.ElapsedMilliseconds,DispatcherState(out var beforeB),beforeB,forceLog:true);
                        blocked=heldNow is not null&&heldNow.Session==direct.Session&&heldNow.RequestId==direct.RequestId&&
                            timer.ElapsedMilliseconds<15000&&!Unsafe();
                    }
                }
                catch(Exception ex) when(ex is SqlException or TimeoutException or InvalidOperationException or InvalidCastException)
                {
                    blocked=false;
                    Console.WriteLine($"FILTERED_GROUP_WAIT_OBSERVER_REFUSED {ex.GetType().Name}: {ex.Message}");
                }
                Console.WriteLine($"FILTERED_GROUP_WAIT_PROOF elapsed_ms={timer.ElapsedMilliseconds} exact={blocked} holder={holder} writer={heldNow?.Session} path={heldNow?.Path}");
                if(blocked)
                {
                    Console.WriteLine($"FILTERED_GROUP_B_GATE pending={S("_scopedWritePending")} snapshot={S("SummarySnapshotReady")} standalone={Gate("SummaryCellAllowed",Header(BSystem),"w_ucost")} common={Gate("SummaryGroupWorkAvailable",Header(BSystem),"w_ucost")}");
                    Need(!Gate("SummaryGroupWorkAvailable",Header(ASystem),"w_ucost"),"overlapping A unexpectedly admitted");
                    var next=Gesture(BSystem,"w_ucost","8",true);
                    secondOpen=next.Opened;secondAccepted=next.Accepted;
                    var frameTimer=Stopwatch.StartNew();
                    Program.PumpUntil(()=>Unsafe()||Exact(true,true,false)||frameTimer.ElapsedMilliseconds>800,"filtered local group frames");
                    preFrame=Exact(true,true,true);
                    var heldDrafts=(System.Collections.IDictionary)S("_summaryMoneyDrafts")!;
                    filteredWitnesses=heldDrafts.Values.Cast<object>().Select(d=>M(d,"FilteredSystemDisplayCurrent")).OfType<Func<bool>>().ToArray();
                    witnessWasCurrent=filteredWitnesses.Length==2&&filteredWitnesses.All(w=>w());
                    Console.WriteLine($"FILTERED_GROUP_DISPLAY_WITNESS current={witnessWasCurrent}");
                    var retained=observer.Sample(timer.ElapsedMilliseconds,DispatcherState(out var retainedExact,afterB:true),retainedExact,forceLog:true);
                    blocked=retained is not null&&retained.Session==heldNow!.Session&&retained.RequestId==heldNow.RequestId;
                }
                else Console.WriteLine("FILTERED_GROUP_HELD_NOT_PROVED; B not attempted; settle only already accepted A after unlock");
                Need(!Unsafe()&&ReferenceEquals(source,grid.ItemsSource)&&History("_scopedUndo").Length==0&&observer.JournalEmpty()&&ledger.Count==0,
                    "filtered held owner/journal changed before release");
                Console.WriteLine($"FILTERED_GROUP_PREACK actual_wait={blocked} second_editor={secondOpen} second_accepted={secondAccepted} exact_frame={preFrame} journal=0");
            }
            finally{tx.Rollback();}
        }
        Program.PumpUntil(()=>Unsafe()||Idle(),"native filtered FIFO and mandatory readback");
        Need(!Unsafe()&&Idle()&&ledger.Count==0,"filtered FIFO write/readback did not settle; no replay "+State());
        var saved=History("_scopedUndo");
        // Even when the next editor is refused, restore only confirmed own
        // changes through actual Undo before reporting failure.
        Need(saved.Length==(secondAccepted?2:1),"unexpected confirmed history count; no replay");
        Verify(saved[0],false,false);
        if(secondAccepted)Verify(saved[1],true,false);
        var afterA=original;foreach(var change in desired)afterA=afterA.ProjectCell(change);
        var after=afterA;if(secondAccepted)foreach(var change in desiredB)after=after.ProjectCell(change);
        Same(Read(saved),after,changed:true,nextChanged:secondAccepted,journal:saved.Length,"saved filtered groups");
        Need(Current()&&Exact(true,secondAccepted,true),"filtered native mounted save differs");
        bool retired=filteredWitnesses.All(w=>!w());
        Console.WriteLine($"FILTERED_GROUP_SAVE native_exact=true own_receipt=true complete_selector=true old_display_retired={retired}");
        var undo=(Button)page.FindName("UndoButton");
        if(secondAccepted)
        {
            Undo(1);
            var inverseB=History("_scopedRedo").Last();Verify(inverseB,true,true);
            Same(Read(inverseB),afterA,changed:true,nextChanged:false,journal:3,"own filtered B inverse");
            Need(Current()&&Exact(true,false,true),"filtered mounted B inverse differs");
        }
        Undo(0);
        var inverse=History("_scopedRedo").Last();Verify(inverse,false,true);
        Same(Read(inverse),original,changed:false,nextChanged:false,journal:2*saved.Length,"own filtered A inverse");
        Need(Current()&&Exact(false,false,true),"filtered mounted original not restored");
        Need(blocked&&preFrame&&witnessWasCurrent&&retired&&filteredWitnesses.All(w=>!w())&&secondOpen&&secondAccepted,
            "filtered preACK leaf/current witness, second Enter, or owner retirement differs; confirmed own inverse restored");
        Console.WriteLine($"PASS FILTERED_GROUP_FIFO_NATIVE own_save_undo=4 exact_native_graph=true exact_mounted=true preACK_frame={preFrame} next_editor={secondOpen} next_accepted={secondAccepted} retired_display=true");
        return 0;

        void Undo(int remaining)
        {
            Need(undo.IsEnabled,"actual filtered group Undo unavailable");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==remaining,"actual filtered group own Undo");
            Need(!Unsafe()&&Idle()&&History("_scopedUndo").Length==remaining&&History("_scopedRedo").Length==saved.Length-remaining&&ledger.Count==0,
                "filtered group own Undo/readback refused; no retry "+State());
        }

        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool next,bool inverse)
        {
            var (cmd,result)=step;var receipt=result.Receipt;
            var expected=(next?desiredB:desired).OrderBy(c=>c.Target.Id).Select(c=>new SqlWriteAppliedChange(c.Target,inverse?c.Desired:c.Expected,inverse?c.Expected:c.Desired));
            Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result)&&receipt is not null&&receipt.Changes.SequenceEqual(expected)&&
                cmd.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummarySaleJournalProof:true,IsOwnedSummarySystemWorkGroup:false} number&&
                number.MatchesOwnedSummarySystemWorkSelection(next?BSystem:ASystem,next?B:A,next?FullB:FullA)&&
                M(M(number,"displayGroup"),"summaryFullGroupIds") is IEnumerable<long> full&&full.SequenceEqual((next?FullB:FullA).Order()),
                "exact native filtered group receipt or full-members witness differs");
            Console.WriteLine($"FILTERED_GROUP_RECEIPT next={next} inverse={inverse} complete_system_marker={((SqlPurchasePriceKeyCommand)cmd.Adapter).IsOwnedSummarySystemWorkGroup}");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"durable filtered group receipt differs");
        }
        void Same(Image image,SqlLinkedFinancialGraph.Snapshot graph,bool changed,bool nextChanged,int journal,string phase)
        {
            var want=new Dictionary<long,SqlWriteValue>(before.Sell);
            var wantCost=new Dictionary<long,SqlWriteValue>(before.Cost);
            if(changed)foreach(var change in desired)want[change.Target.Id]=change.Desired;
            if(nextChanged)foreach(var change in desiredB)wantCost[change.Target.Id]=change.Desired;
            Need(image.Journal==journal&&image.Owner==before.Owner&&image.Systems==before.Systems&&image.Other==before.Other&&
                SqlLinkedFinancialGraph.Same(image.Graph,graph)&&image.Sell.Count==want.Count&&want.All(x=>image.Sell.TryGetValue(x.Key,out var value)&&value.Equals(x.Value))&&
                image.Cost.Count==wantCost.Count&&wantCost.All(x=>image.Cost.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),
                phase+": native owner/graph/raw work/unrelated values changed");
        }
        Image Read(params (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] terminal)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"native epoch changed");
            var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
            using var sql=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
                    AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL AND c.smr_mode=N'pos'
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
                SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
                SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,s.parent_id,
                    CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) THEN 1 ELSE 0 END,
                    CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id) THEN 1 ELSE 0 END
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND s.id IN(@systemA,@systemB) ORDER BY p.id;
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
                """,conn,tx);
            sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;
            sql.Parameters.Add("@systemA",SqlDbType.BigInt).Value=ASystem;
            sql.Parameters.Add("@systemB",SqlDbType.BigInt).Value=BSystem;
            string owner,systems,other;long journal;var sell=new Dictionary<long,SqlWriteValue>();var cost=new Dictionary<long,SqlWriteValue>();
            using(var r=sql.ExecuteReader())
            {
                owner=Digest(r,null,out var owners);Need(owners==1&&r.NextResult(),"filtered exact standalone owner missing");
                systems=Digest(r,null,out int numSystems);Need(numSystems==expectedSystems&&r.NextResult(),"native filtered systems changed");
                int key=r.GetOrdinal("id"),price=r.GetOrdinal("work_sell"),buy=r.GetOrdinal("work_cost");
                other=Digest(r,row=>{sell.Add(row.GetInt64(key),SqlWriteValue.From(row.IsDBNull(price)?null:row.GetValue(price)));
                    cost.Add(row.GetInt64(key),SqlWriteValue.From(row.IsDBNull(buy)?null:row.GetValue(buy)));},out var rows,"work_sell","work_cost");
                Need(rows==expectedRows&&r.NextResult(),"native filtered row set changed");var members=new Dictionary<long,List<long>>();
                while(r.Read())
                {
                    Need(r.IsDBNull(2)&&r.IsDBNull(3)&&!r.GetBoolean(4)&&r.GetInt32(6)==0&&r.GetInt32(7)==0,"group linked/child/procurement/hidden row changed");
                    var sy=r.GetInt64(1);if(!members.TryGetValue(sy,out var ids))members.Add(sy,ids=new());ids.Add(r.GetInt64(0));
                }
                Need(members.Count==2&&members[ASystem].SequenceEqual(FullA.Order())&&members[BSystem].SequenceEqual(FullB.Order())&&r.NextResult()&&r.Read(),"complete filtered group membership changed");
                journal=r.GetInt64(0);Need(!r.Read()&&!r.NextResult(),"unexpected native result");
            }
            foreach(var t in terminal)
            {
                Need(t.Command.Adapter is SqlPurchasePriceKeyCommand,"expected group command");
                var number=(SqlPurchasePriceKeyCommand)t.Command.Adapter;bool next=number.Field==SqlPositionNumericField.WorkCost;
                var members=next?B:A;var raw=next?cost:sell;var field=next?"work_cost":"work_sell";
                var numbers=SqlScopedNumericCell.FromProjection(SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,members.Select(id=>((long)Document,id)).ToArray(),
                    number.Field,requireInEstimate:true).ToArray(),default).ToDictionary(c=>(c.PositionId,field));
                Need(numbers.Count==members.Length&&numbers.All(x=>x.Value.Value.Equals(raw[x.Key.PositionId]))&&
                    number.MatchesOrdinarySummaryWorkReadback(conn,tx,t.Result.Receipt!,numbers,default),
                    "exact filtered native selector/receipt readback differs");
            }
            tx.Commit();return new(cursor,graph,owner,systems,other,sell,cost,journal);
        }
    }
}
