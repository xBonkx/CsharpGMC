using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real Materials toolbar palette, stale mounted selection refused, only one
// physical ordinary root's internal color changed and its own Undo restored.
internal static class RuntimeFinalQaMaterialsColorChecks
{
    internal const string Flag="GMC_INPUT_FINALQA_MATERIALS_COLOR_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag) is "diagnostic" or "fixed" or "palette";
    private static bool FixedRequested=>Environment.GetEnvironmentVariable(Flag)=="fixed";
    private static bool TwinRequested=>Environment.GetEnvironmentVariable(Flag)=="palette";
    // Distinct immutable, single-use baseline and fix fixtures. A/B were
    // consumed/retired and cannot be selected by this reviewed harness.
    private sealed record Fixture(string Database,string Deployment,Guid DatabaseGuid,Guid Epoch,string Marker);
    private static readonly Fixture DiagnosticFixture=new("GmcSmetaPilot_Test_Dot_FinalQA_MaterialsColor_20261227C","cfcc9399b3d7433a98d90a4c465018b3",
        Guid.Parse("54e37a6c-c44a-48bd-bae4-8bb7e6e1742b"),Guid.Parse("676e2400-a05d-475d-894c-1f07bf6c184f"),"finalQAMaterialsColorC-attempt.json");
    private static readonly Fixture FixedFixture=new("GmcSmetaPilot_Test_Dot_FinalQA_MaterialsColor_20261227D","a313ddaa9fcd44ecbb8736f5a7e00935",
        Guid.Parse("ee5075c5-0438-47ad-b317-ae5df81a2f11"),Guid.Parse("aeea6abe-f2f6-4f0b-a0cb-a951b4a04aa0"),"finalQAMaterialsColorD-attempt.json");
    private static readonly Fixture PaletteFixture=new("GmcSmetaPilot_TxMeasure_20261228PaletteColor1","56e3011dff324be5b73f69a83976d6c5",
        Guid.Parse("37fcd5d2-0595-4680-a9f8-841dea3e3a58"),Guid.Parse("3cffee80-9db8-43aa-9006-7aa0815d11e3"),"paletteColor1-attempt.json");
    private static Fixture Reviewed=>TwinRequested?PaletteFixture:FixedRequested?FixedFixture:DiagnosticFixture;
    private static string Database=>Reviewed.Database;
    private static string Deployment=>Reviewed.Deployment;
    private static Guid DatabaseGuid=>Reviewed.DatabaseGuid;
    private static Guid Epoch=>Reviewed.Epoch;
    private static int Document=>TwinRequested?20066:27;
    private static int ObjectId=>TwinRequested?10016:2;
    private static int Positions=>TwinRequested?1248:2323;
    private static int FilterSystem=>TwinRequested?32560:1194;
    private const long TwinA=57957,TwinB=57973;
    private static string AttemptPath=>TwinRequested?Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Palette-"+DatabaseGuid.ToString("N")+".once"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",Reviewed.Marker);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_MATERIALS_COLOR: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&
            guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath)&&
            (!TwinRequested||DatabaseGuid!=Guid.Empty&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"),
            "exact fresh supplied-backup company fixture required; never replay");
    }
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private sealed record NativeRoot(long Id,long SystemId,long? StageSourceId,SqlWriteValue Outside,bool Work,bool AreaSummary);
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Header,Dictionary<long,SqlWriteValue> Colors,
        Dictionary<long,NativeRoot> Roots,string OtherPositionFields);
    private static Native Read(string cs,string nonce)
    {
        var baseline=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,document:Document,objectId:ObjectId,positions:Positions);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor),"raw palette and financial graph must have same completed native checkpoint");
        using var cmd=new SqlCommand("SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id; SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);using var r=cmd.ExecuteReader();
        var colors=new Dictionary<long,SqlWriteValue>();var roots=new Dictionary<long,NativeRoot>();
        int id=r.GetOrdinal("id"),color=r.GetOrdinal("cost_color"),parent=r.GetOrdinal("parent_id"),system=r.GetOrdinal("system_id"),
            stage=r.GetOrdinal("stage_src"),outside=r.GetOrdinal("out_of_kp"),name=r.GetOrdinal("name"),extra=r.GetOrdinal("extra_json");
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(r.FieldCount);
            while(r.Read())
            {
                writer.Write(true);long position=SqlInteger.ReadInt64(r,id);colors.Add(position,SqlWriteValue.From(r.IsDBNull(color)?null:r.GetValue(color)));
                if(r.IsDBNull(parent))
                {
                    // Read exactly the existing canonical Materials decoder's
                    // semantic flags from the same raw p.* native snapshot.
                    // No name or extra_json text is emitted to diagnostics.
                    roots.Add(position,new(position,SqlInteger.ReadInt64(r,system),r.IsDBNull(stage)?null:SqlInteger.ReadInt64(r,stage),
                        SqlWriteValue.From(r.IsDBNull(outside)?null:r.GetValue(outside)),
                        EstimateStatistics.IsWorkName(r.IsDBNull(name)?"":r.GetString(name)),
                        Area.IsSummary(r.IsDBNull(extra)?null:r.GetString(extra))));
                }
                for(int i=0;i<r.FieldCount;i++){writer.Write(r.GetName(i));if(i!=color)SqlNativeValueWitness.WriteEvidence(writer,r,i);}
            }
            writer.Write(false);
        });
        Need(colors.Count==Positions&&colors.Values.All(v=>v.Value is null or string)&&r.NextResult()&&r.Read()&&r.GetInt64(0)==baseline.Journal&&
            !r.Read()&&!r.NextResult()&&roots.Count==(TwinRequested?431:848),"exact raw palette membership/journal differs");r.Close();tx.Commit();return new(baseline,colors,roots,digest);
    }
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var transport=new SqlConnectionStringBuilder(cs);
        Need(!TwinRequested||transport.DataSource=="localhost"&&transport.IntegratedSecurity&&!transport.TrustServerCertificate&&SqlRuntimeAdmission.Active&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"exact isolated Twin palette transport required");
        var before=Read(cs,nonce);var graph=before.Header.Graph;
        Need(before.Header.Journal==0&&graph.Cells.Count==(TwinRequested?16599:30830),"exact pristine native graph required");
        object? S(string name)=>M(page,name);
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
            Equals(S("_visibleEstimateMode"),"materials")&&S("ScopedMaterialsRequestReady") is true&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(floor);
        void Wait(string phase,Func<bool> current)
        {Program.PumpUntil(()=>Failed()||current(),phase);Need(!Failed()&&current(),phase+" failed; no replay");}
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        var session=(Guid)S("_scopedSession")!;
        Need(History().Length==0&&History(false).Length==0&&!Failed(),"fresh mounted history expected");
        if(TwinRequested)
        {
            Wait("exact mounted Estimate opening",()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
                Equals(S("_visibleEstimateMode"),"estimate")&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Header.Cursor)&&
                S("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal identity&&identity.Owner.ContractId==Document&&identity.Owner.ObjectId==ObjectId&&
                identity.Owner.CompanyId==2&&identity.Nonce==nonce&&identity.Rows.Count==Positions);
            Console.WriteLine($"FINAL_QA_MAT_COLOR_OWNER phase=estimate owner={Document} positions={Positions} checkpoint={before.Header.Cursor.Version} journal={before.Header.Journal}");
        }
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Wait("open current actual Materials",Ready);
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;var grid=(DataGrid)panel.FindName("MaterialsGrid");
        var palette=(Button)panel.FindName("MaterialsColorButton");var filter=(ComboBox)panel.FindName("MaterialsSystemFilter");
        var orig=(CostMaterialsData)S("_materialsData")!;
        if(TwinRequested)
        {
            Need(S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Header.Cursor)&&
                S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsSameCompletedCheckpoint(floor),"same exact Estimate/Materials opening checkpoint required");
            Console.WriteLine($"FINAL_QA_MAT_COLOR_OWNER phase=materials owner={Document} checkpoint={before.Header.Cursor.Version} journal=0 same_owner_checkpoint=true");
        }
        var nativeRoots=graph.Cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field=="parent_id"&&p.Value.Value is null).Select(p=>p.Key.Id).ToHashSet();
        Need(nativeRoots.SetEquals(before.Roots.Keys),"raw root membership differs from entire graph");
        if(!TwinRequested)Need(nativeRoots.Count==848&&nativeRoots.SetEquals(before.Roots.Keys)&&nativeRoots.Count(id=>before.Colors[id].Value is null)==0&&
            nativeRoots.Count(id=>before.Colors[id].Value is "")==843&&nativeRoots.Count(id=>before.Colors[id].Value is string {Length:>0})==5,"exact original raw root color distribution differs");
        var expectedNative=before.Roots.Values.Where(r=>r.SystemId==FilterSystem).OrderBy(r=>r.Id).ToArray();
        if(!TwinRequested)Need(expectedNative.Select(n=>n.Id).SequenceEqual(Enumerable.Range(11822,7).Select(id=>(long)id))&&
            expectedNative.All(n=>!n.Work&&n.AreaSummary==(n.Id==11828)&&
            graph.Cells.Count(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field=="parent_id"&&p.Value.MatchesNative(n.Id))==(n.Id==11828?4:0)&&
            before.Colors[n.Id].Value is ""&&n.StageSourceId is null&&n.Outside.MatchesNative(false)&&
            graph.Cells[new(SqlWriteEntity.Position,n.Id,"system_id")].MatchesNative(n.SystemId)&&
            graph.Cells[new(SqlWriteEntity.Position,n.Id,"parent_id")].Value is null&&
            graph.Cells[new(SqlWriteEntity.Position,n.Id,"stage_src")].Value is null&&
            graph.Cells[new(SqlWriteEntity.Position,n.Id,"out_of_kp")].Equals(n.Outside)&&
            n.Work==EstimateStatistics.IsWorkName(graph.Cells[new(SqlWriteEntity.Position,n.Id,"name")].Value as string??"")),
            "exact seven original native empty-color physical roots differ");
        if(TwinRequested)
            Need(new[]{TwinA,TwinB}.All(id=>before.Roots.TryGetValue(id,out var native)&&native is {Work:false,AreaSummary:false,StageSourceId:null}&&
                native.SystemId==FilterSystem&&native.Outside.MatchesNative(false)&&before.Colors[id].Value is ""&&
                graph.Cells[new(SqlWriteEntity.Position,id,"parent_id")].Value is null&&
                graph.Cells[new(SqlWriteEntity.Position,id,"stage_src")].Value is null&&
                graph.Cells[new(SqlWriteEntity.Position,id,"out_of_kp")].MatchesNative(false)&&
                !graph.Cells.Any(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field is ("parent_id" or "stage_src")&&p.Value.MatchesNative(id))),
                "exact selected Twin native physical roots differ");
        var expectedPure=expectedNative.Where(n=>!n.Work&&!n.AreaSummary).Select(n=>n.Id).ToArray();
        Console.WriteLine($"FINAL_QA_MAT_COLOR_NATIVE filter={FilterSystem} roots={expectedNative.Length} pure={expectedPure.Length} shape=[{string.Join(",",expectedNative.Select(n=>$"{n.Id}:work={n.Work}:area={n.AreaSummary}"))}]");
        var selectedOption=filter.Items.Cast<object>().Single(o=>Equals(M(o,"Id"),(long)FilterSystem));
        // SelectionChanged is the actual mounted ComboBox event path.
        filter.SelectedItem=selectedOption;
        bool Pure(EstimateView.MaterialsRow r)=>!r.IsSub&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsWork&&r.PositionId>0&&r.SystemId==FilterSystem&&
            r.Source is {ParentId:null,IsAreaSummary:false,Work:false}&&nativeRoots.Contains(r.PositionId);
        EstimateView.MaterialsRow[] Rows()=>grid.Items.OfType<EstimateView.MaterialsRow>().Where(Pure).ToArray();
        Wait("actual filtered Materials",Ready);
        var dto=orig.Positions.Where(p=>p.SystemId==FilterSystem&&p.ParentId is null).OrderBy(p=>p.Id).ToArray();
        var actual=grid.Items.OfType<EstimateView.MaterialsRow>().ToArray();
        var mounted=actual.Where(r=>r.PositionId>0&&r.Source?.ParentId is null&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub).OrderBy(r=>r.PositionId).ToArray();
        var roots=Rows().Select(r=>r.PositionId).Order().ToArray();
        Console.WriteLine($"FINAL_QA_MAT_COLOR_DTO roots={dto.Length} shape=[{string.Join(",",dto.Select(p=>$"{p.Id}:work={p.Work}:area={p.IsAreaSummary}"))}]");
        Console.WriteLine($"FINAL_QA_MAT_COLOR_MOUNT rows={actual.Length} roots={mounted.Length} pure={roots.Length} shape=[{string.Join(",",actual.Take(64).Select(p=>$"{p.PositionId}:system={p.SystemId}:sub={p.IsSub}:group={p.IsGroup}:header={p.IsSystemHeader}:work={p.IsWork}:area={p.Source?.IsAreaSummary}"))}] truncated={actual.Length>64}");
        Need(ReferenceEquals(orig,S("_materialsData"))&&Equals(S("_materialsMode"),"kp")&&Equals(S("_materialsSort"),"kp")&&
            Equals(M(filter.SelectedItem,"Id"),(long)FilterSystem)&&((TextBox)panel.FindName("MaterialsSearch")).Text.Length==0&&
            ((ToggleButton)panel.FindName("MaterialsNoCostToggle")).IsChecked!=true&&((ToggleButton)panel.FindName("MaterialsNoPriceToggle")).IsChecked!=true,
            "unexpected additional Materials filter/mode or source changed; no action");
        if(!TwinRequested)Need(dto.Select(p=>p.Id).SequenceEqual(expectedNative.Select(n=>n.Id))&&dto.Zip(expectedNative).All(pair=>
            pair.First.Work==pair.Second.Work&&pair.First.IsAreaSummary==pair.Second.AreaSummary&&pair.First.CostColor==""),
            "native/DTO root identity or canonical Work/Area flags differ; no action");
        // Kp build includes every native root, including the area parent;
        // its four children default collapsed. The same canonical visibility
        // selector (not a second filter algorithm) determines the full view.
        var visibility=(MaterialsVisibleRows)S("_materialsVisibleRows")!;
        var canonical=visibility.CaptureFilterWork("",false,false,FilterSystem)(default).Rows;
        Need(MaterialsVisibleRows.SameReferences(actual,canonical),"actual filter differs from current canonical selector; no action");
        if(!TwinRequested)Need(mounted.Select(p=>p.PositionId).SequenceEqual(expectedNative.Select(n=>n.Id))&&mounted.Zip(dto).All(pair=>
            ReferenceEquals(pair.First.Source,pair.Second)&&pair.First.SystemId==FilterSystem&&pair.First.IsWork==pair.Second.Work&&
            pair.First.Source?.IsAreaSummary==pair.Second.IsAreaSummary),"canonical DTO/actual mounted root identity or type differs; no action");
        if(!TwinRequested)Need(expectedPure.SequenceEqual(Enumerable.Range(11822,6).Select(id=>(long)id))&&roots.SequenceEqual(expectedPure)&&
            roots.Distinct().Count()==roots.Length&&roots.All(id=>before.Colors[id].Value is ""),
            "exact pure eligible native/DTO/actual root membership differs; no action");
        if(TwinRequested)
            Need(roots.Distinct().Count()==roots.Length&&new[]{TwinA,TwinB}.All(id=>roots.Contains(id)&&
                mounted.SingleOrDefault(p=>p.PositionId==id) is {} view&&dto.SingleOrDefault(p=>p.Id==id) is {} native&&
                ReferenceEquals(view.Source,native)&&native is {ParentId:null,Work:false,IsAreaSummary:false}&&
                native.CostColor==(before.Colors[id].Value as string??"")),"selected Twin native/DTO/actual physical root membership differs");
        long a=TwinRequested?TwinA:roots[0],b=TwinRequested?TwinB:roots[1];var colorA=before.Colors[a];var colorB=before.Colors[b];
        var swatch=RowColorPalette.Colors.First(c=>RowColorPalette.Normalize(colorA.Value as string)!=c.Hex);
        var desired=SqlWriteValue.From(swatch.Hex);
        // A/B are exact independent physical roots with all native and displayed
        // current values checked, not inferred from one visually grouped row.
        foreach(var id in new[]{a,b})
        {
            Need(graph.Cells[new(SqlWriteEntity.Position,id,"system_id")].MatchesNative((long)FilterSystem)&&
                graph.Cells[new(SqlWriteEntity.Position,id,"stage_src")].Value is null&&
                graph.Cells[new(SqlWriteEntity.Position,id,"out_of_kp")].MatchesNative(false),"physical root owner differs");
        }
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,A=a,B=b,Swatch=swatch.Hex,StartedUtc=DateTime.UtcNow});
        var name=grid.Columns.Single(c=>Equals(c.Header,"Наименование"));
        EstimateView.MaterialsRow Row(long id)=>Rows().Single(r=>r.PositionId==id);
        bool Gate(long id)=>typeof(EstimateView).GetMethod("MaterialsColorSelectionReady",Members)!.Invoke(page,[new[]{id}]) is true;
        void Select(long id)
        {
            var row=Row(id);grid.ScrollIntoView(row,name);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,name);Need(cell is not null,"actual physical cell not mounted");GridEditingChecks.Click(cell!,1);
            Need(ReferenceEquals(grid.CurrentCell.Item,row)&&grid.SelectedCells.Any(c=>ReferenceEquals(c.Item,row))&&
                !cell!.IsEditing&&Gate(id),"actual selected root color guard unavailable");
        }
        string?[] Tiles()=>new[]{"MatTileRevValue","MatTileCostValue","MatTileMarginValue"}.Select(k=>((TextBlock)panel.FindName(k)).Text).ToArray();
        var originalTiles=Tiles();
        void NativeImage(bool applied,int journal)
        {
            var current=Read(cs,nonce);
            Need(current.Header.Journal==journal&&current.OtherPositionFields==before.OtherPositionFields&&
                SqlLinkedFinancialGraph.Same(current.Header.Graph,graph)&&current.Colors.Count==before.Colors.Count&&
                current.Roots.Count==before.Roots.Count&&before.Roots.All(p=>current.Roots.TryGetValue(p.Key,out var root)&&root==p.Value)&&
                before.Colors.All(p=>current.Colors.TryGetValue(p.Key,out var value)&&value.Equals(applied&&p.Key==a?desired:p.Value))&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(current.Header.Cursor),"native color or collateral/checkpoint differs");
        }
        void Display(bool applied)
        {
            Need(Ready()&&Equals(M(filter.SelectedItem,"Id"),(long)FilterSystem)&&Rows().Select(r=>r.PositionId).Order().SequenceEqual(roots)&&
                Tiles().SequenceEqual(originalTiles),"filter, row membership or money tiles changed");
            var expectedA=RowColorPalette.Background((applied?desired:colorA).Value as string);
            var expectedB=RowColorPalette.Background(colorB.Value as string);
            var rowA=Row(a);var rowB=Row(b);
            // Capture the authoritative DTO, raw row source and canonical
            // backing before the visual assertion. A preview getter can equal
            // the next value while the canonical init-only backing remains old.
            var data=(CostMaterialsData)S("_materialsData")!;
            var canonicalA=data.Positions.Single(p=>p.Id==a);var canonicalB=data.Positions.Single(p=>p.Id==b);
            var lookup=(IReadOnlyDictionary<long,CostMaterialsPosition>)S("_materialsById")!;
            var knownA=lookup[a];var knownB=lookup[b];
            string expectedRawA=(applied?desired:colorA).Value as string??"",expectedRawB=colorB.Value as string??"";
            string? sourceA=rowA.Source?.CostColor,sourceB=rowB.Source?.CostColor;
            string displayA=rowA.RowBackground,displayB=rowB.RowBackground;
            var backingA=M(rowA,"_rowBackground");var backingB=M(rowB,"_rowBackground");
            var overlayA=M(M(rowA,"_salePreview"),"Text");var displayCellA=M(rowA,"_displayCell")?.ToString();
            var floor=(SqlWriteFeedCursor)S("_scopedCursor")!;var material=(SqlWriteFeedCursor)S("_scopedMaterialsCursor")!;
            bool cursorExact=material.IsSameCompletedCheckpoint(floor),continuation=material.IsCompletedContinuationOf(floor);
            bool sameSourceA=ReferenceEquals(rowA.Source,canonicalA)&&ReferenceEquals(rowA.Source,knownA),
                sameSourceB=ReferenceEquals(rowB.Source,canonicalB)&&ReferenceEquals(rowB.Source,knownB);
            // Focus B so selection paint does not mask A's actual bound background.
            Select(b);grid.ScrollIntoView(rowA,name);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,rowA,name);var rowContainer=grid.ItemContainerGenerator.ContainerFromItem(rowA) as DataGridRow;
            var brush=rowContainer?.Background as SolidColorBrush;
            bool actualBrush=cell is not null&&brush is not null&&brush.Color==(Color)ColorConverter.ConvertFromString(expectedA);
            Console.WriteLine("FINAL_QA_MAT_COLOR_READBACK "+JsonSerializer.Serialize(new{applied,a,b,
                expectedRawA,expectedRawB,expectedA,expectedB,sourceA,sourceB,canonicalA=canonicalA.CostColor,canonicalB=canonicalB.CostColor,
                lookupA=knownA.CostColor,lookupB=knownB.CostColor,sameSourceA,sameSourceB,displayA,displayB,backingA,backingB,overlayA,displayCellA,
                rowBrush=brush?.Color.ToString(),actualBrush,cursorExact,continuation,floorVersion=floor.Version,materialVersion=material.Version,
                mode=S("_materialsMode"),sort=S("_materialsSort"),visibleMode=S("_visibleEstimateMode"),
                revisionEqual=Equals(S("_materialsRevision"),S("_serverRevision"))}));
            Need(canonicalA.CostColor==expectedRawA&&canonicalB.CostColor==expectedRawB&&knownA.CostColor==expectedRawA&&knownB.CostColor==expectedRawB&&
                sameSourceA&&sameSourceB&&sourceA==expectedRawA&&sourceB==expectedRawB,"authoritative DTO or exact row source color differs");
            Need(displayA==expectedA&&displayB==expectedB&&Equals(backingA,expectedA)&&Equals(backingB,expectedB),"canonical row background or backing differs");
            Need(actualBrush,"actual row background binding differs");
            Console.WriteLine($"FINAL_QA_MAT_COLOR_DISPLAY applied={applied} a={a} b={b} swatch={expectedA} actual_background=true money_tiles_exact=true");
        }
        NativeImage(false,0);Display(false);
        ContextMenu Open(long id)
        {
            Select(id);var menu=CostTabToolbarChecks.OpenMenu(palette,()=>
                ((IInvokeProvider)new ButtonAutomationPeer(palette).GetPattern(PatternInterface.Invoke)!).Invoke());
            Need(menu.Items.OfType<MenuItem>().Count(m=>m.IsEnabled)==RowColorPalette.Colors.Count+1,"actual complete palette items unavailable");return menu;
        }
        MenuItem Choice(ContextMenu menu)=>menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,swatch.Name));
        // The stale callback deliberately tests an already retired menu token;
        // genuine live apply below uses the open menu accessibility action.
        var stale=Open(a);var staleChoice=Choice(stale);stale.IsOpen=false;
        Select(b);Need(Gate(b),"B independently eligible before stale callback");
        staleChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
        Wait("retired palette callback refused",Ready);Need(History().Length==0&&History(false).Length==0,"stale palette created history");
        NativeImage(false,0);Display(false);
        Console.WriteLine($"FINAL_QA_MAT_COLOR_STALE a={a} b={b} exact_native=true journal=0");
        var menu=Open(a);var choice=Choice(menu);Need(menu.IsOpen&&choice.IsEnabled,"real open color menu choice unavailable");
        var watched=Row(a);var notifications=new List<string>();
        // Observe the actual common paint and subsequent retirement callback,
        // without holding SQL, changing the event order or injecting a draft.
        void ColorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if(args.PropertyName!=nameof(EstimateView.MaterialsRow.RowBackground)||notifications.Count>=16)return;
            notifications.Add(JsonSerializer.Serialize(new{row=a,display=watched.RowBackground,backing=M(watched,"_rowBackground"),
                source=watched.Source?.CostColor,overlay=M(M(watched,"_salePreview"),"Text"),cell=M(watched,"_displayCell")?.ToString(),
                pending=S("_scopedWritePending"),awaiting=S("_saveAwaitingReadback"),history=History().Length}));
        }
        watched.PropertyChanged+=ColorChanged;
        try
        {
            ((IInvokeProvider)new MenuItemAutomationPeer(choice).GetPattern(PatternInterface.Invoke)!).Invoke();
            Wait("actual color confirmed",()=>Ready()&&History().Length==1&&History(false).Length==0);
        }
        finally
        {
            watched.PropertyChanged-=ColorChanged;
            foreach(var note in notifications)Console.WriteLine("FINAL_QA_MAT_COLOR_NOTIFY "+note);
        }
        var own=new HashSet<Guid>();var target=new SqlWriteTarget(SqlWriteEntity.Position,a,"cost_color");
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool applied)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&own.Add(cmd.Intent.OperationId)&&receipt is {Changes.Count:1},"own scalar color receipt missing");
            var change=receipt!.Changes.Single();Need(change.Target==target&&change.Before.Equals(applied?colorA:desired)&&change.After.Equals(applied?desired:colorA),"wrong exact raw color receipt");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable own color receipt differs");
            Console.WriteLine($"FINAL_QA_MAT_COLOR_RECEIPT applied={applied} id={a} before_null={change.Before.Value is null} after_null={change.After.Value is null} adapter={cmd.Adapter.GetType().Name}");
        }
        Receipt(History().Single(),true);NativeImage(true,1);
        Exception? displayError=null;try{Display(true);}catch(Exception ex){displayError=ex;Console.WriteLine("FINAL_QA_MAT_COLOR_DISPLAY_DEFECT "+ex.Message);}
        CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
        Wait("actual own color undo",()=>Ready()&&History().Length==0&&History(false).Length==1);
        Receipt(History(false).Single(),false);NativeImage(false,2);Display(false);
        if(displayError is not null)throw new InvalidOperationException("confirmed color paint differed; own native Undo restored",displayError);
        Need(own.Count==2,"expected exact two own durable color operations");
        Console.WriteLine($"FINAL_QA_MATERIALS_COLOR_RESULT actual_palette=true actual_menu_invoke=true stale_retired_callback_refused=true a={a} b={b} raw_original_null={colorA.Value is null} selected_color={swatch.Hex} receipts=2 other_positions_unchanged={Positions-1} graph_cells_unchanged={graph.Cells.Count} exact_native_restore=true exact_paint=true pass=True");
        return 0;
    }
}
