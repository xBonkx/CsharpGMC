using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using CardHit=GmcSmeta.Core.Domain.AgreementPositionSearch.Hit;

internal static partial class RuntimeKsVolumeFinalQaChecks
{
    // Ordinary Contracts card search on the same isolated native legal owner.
    // Actual mounted controls and a real hit-tested result gesture; no direct
    // call of OpenCardPosition, OpenEstimate, or FocusPositionFromSearch.
    internal static int RunCardSearch(string manifestPath)
    {
        Application? app=null;MainWindow? shell=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed disposable card-search copy only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");Need(!File.Exists(marker),"consumed mutation fixture");
            var runtime=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(runtime.ConnectionString)){conn.Open();runtime.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&doc.Positions==PositionCount&&doc.LegalIdentity?.AgreementId==Agreement,"exact legal card owner differs");
            var baseline=Read(cs,lease.Nonce);Need(baseline.Journal==0&&baseline.Cursor is {Version:0,TrackingStartVersion:0,JournalTableObjectId:1390627997}&&
                baseline.Lines==LineCount&&baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before),"native baseline not pristine");
            (Workspace.ScopedObjectNavigation Navigation,SqlServerKsContractScope.Scope Legal,EstimateCardData.SearchPosition Position) NativeCard()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor),"card-search native cursor differs");
                var legal=SqlServerKsContractScope.Read(conn,Document,32,default,tx,requireOverview:true);
                Need(legal.SelectedDocumentId==Document&&legal.LegalAgreementId==Agreement&&legal.Acts.Count==12&&
                    legal.Documents.Select(d=>d.Id).OrderBy(id=>id).SequenceEqual(new long[]{9,10,11,12})&&legal.Documents.All(d=>d.ObjectId==ObjectId),"exact native legal group differs");
                var navigation=Workspace.ReadScopedObjectNavigation(conn,tx,ObjectId,null,cursor,default,NavigationMode.Contracts);
                Need(navigation.Object.Id==ObjectId&&!navigation.Object.Archived&&navigation.CardMode==NavigationMode.Contracts&&navigation.Cards is not null,"native ordinary Contracts cards unavailable");
                var cards=navigation.Cards!.Cards.Where(c=>AgreementPositionSearch.Searchable(c.Document,ObjectId)&&c.Document.LegalIdentity?.AgreementId==Agreement).ToArray();
                Need(cards.Select(c=>(c.Id,c.Estimate.SearchPositions?.Length??-1)).SequenceEqual(new (int,int)[]{(9,150),(10,949),(11,16),(12,19)}),
                    "exact native legal searchable cards/order/counts differ");
                var target=cards.Single(c=>c.Id==Document).Estimate.SearchPositions!.Single(p=>p.Id==Position);
                // Independently verify the exact physical root, not a row number,
                // copied/linked component, or any result outside the legal owner.
                using(var cmd=new SqlCommand("""
                    SELECT p.id,p.system_id,p.parent_id,p.qty,p.name,p.unit,p.stage_src,p.catalog_item_id,p.[order],sy.parent_id,sy.[order]
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    JOIN dbo.contracts c ON c.id=sy.contract_id
                    WHERE p.id=@position AND c.id=@doc AND c.object_id=@object AND c.company_id=@company AND c.agreement_id=@agreement
                    """,conn,tx))
                {
                    cmd.Parameters.AddWithValue("@position",Position);cmd.Parameters.AddWithValue("@doc",Document);
                    cmd.Parameters.AddWithValue("@object",ObjectId);cmd.Parameters.AddWithValue("@company",Company);cmd.Parameters.AddWithValue("@agreement",Agreement);
                    using var r=cmd.ExecuteReader();Need(r.Read()&&SqlInteger.ReadInt64(r,0)==Position&&SqlInteger.ReadInt64(r,1)==SystemId&&r.IsDBNull(2)&&
                        SqlWriteValue.From(r.GetValue(3)).MatchesNative((double)Full)&&!r.IsDBNull(4)&&!r.IsDBNull(5)&&r.GetString(4)==target.Name&&r.GetString(5)==target.Unit&&
                        r.IsDBNull(6)&&SqlInteger.ReadInt64(r,7)==1966&&SqlInteger.ReadInt64(r,8)==2&&SqlInteger.ReadInt64(r,9)==357&&SqlInteger.ReadInt64(r,10)==13&&
                        target.Quantity==Full&&!r.Read(),"exact native physical root/subsystem/order/catalog/text/unit/quantity differs");
                }
                Need(target.Name.Length==20&&!target.Name.Any(char.IsControl)&&
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes(target.Name)))=="B9BF56B55444EF0B367EFACF33C95D5BECFA7A32C049C80E63183FBD109E010D"&&
                    Convert.ToHexString(System.Text.Encoding.Unicode.GetBytes(target.Unit))=="48044204","exact reviewed native search name/unit witness differs");
                tx.Commit();return(navigation,legal,target);
            }
            bool SameCards(ObjectDocuments? a,ObjectDocuments b)
            {
                if(a is null||a.Total!=b.Total||a.Materials!=b.Materials||a.Smr!=b.Smr||a.VatTop!=b.VatTop||a.Cards.Count!=b.Cards.Count)return false;
                return a.Cards.Zip(b.Cards).All(pair=>pair.First.Document==pair.Second.Document&&pair.First.BaseTitle==pair.Second.BaseTitle&&pair.First.TagName==pair.Second.TagName&&
                    pair.First.Estimate==pair.Second.Estimate with {SearchPositions=pair.First.Estimate.SearchPositions}&&
                    (pair.First.Estimate.SearchPositions is { } rows?pair.Second.Estimate.SearchPositions is { } other&&rows.SequenceEqual(other):pair.Second.Estimate.SearchPositions is null));
            }
            (Workspace.ScopedObjectNavigation Navigation,SqlServerKsContractScope.Scope Legal,EstimateCardData.SearchPosition Position)? initialSnapshot=null;
            try
            {
            var initial=NativeCard();initialSnapshot=initial;var initialCards=initial.Navigation.Cards!;
            var nativeGroup=initialCards.Cards.Where(c=>AgreementPositionSearch.Searchable(c.Document,ObjectId)&&c.Document.LegalIdentity?.AgreementId==Agreement).ToArray();
            string term=initial.Position.Name;
            var absent="gmcqaabsent"+Guid.NewGuid().ToString("N");
            CardHit[] Matches(string q)=>AgreementPositionSearch.Match(nativeGroup,ObjectId,Agreement,q,int.MaxValue,new Progress<CardHit[]>(),default);
            var expected=Matches(term);Need(expected.Select(h=>(h.Card.Id,h.Position.Id)).SequenceEqual(new (int,int)[]{(10,4287),(10,3590),(12,4471)})&&
                expected[1].Position==initial.Position&&expected.All(h=>nativeGroup.Any(c=>c.Id==h.Card.Id))&&Matches(absent).Length==0,"native ordered search hits or empty-search witness differs");
            Console.WriteLine($"FINAL_CARD_SEARCH_NATIVE_BASELINE cards={string.Join(",",nativeGroup.Select(c=>$"{c.Id}/{c.Estimate.SearchPositions!.Length}"))} hits={string.Join(",",expected.Select(h=>$"{h.Card.Id}:{h.Position.Id}"))} target_index=1 cursor={baseline.Cursor.Version} journal={baseline.Journal}");
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-card-search-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);EstimateUiSettings.CheckProfileDirectory=scratch;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            GmcSmeta.App.Checks.RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(scratch,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();shell.Activate();var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual ordinary Contracts workspace");Need(init.GetAwaiter().GetResult(),"actual workspace failed");
            var mode=(RadioButton)shell.FindName("ContractsMode");if(mode.IsChecked!=true)
            {((ISelectionItemProvider)new RadioButtonAutomationPeer(mode).GetPattern(PatternInterface.SelectionItem)!).Select();}
            Program.PumpUntil(()=>mode.IsChecked==true,"actual Contracts mode");
            var tree=(TreeView)shell.FindName("NavigationTree");var node=GmcSmeta.App.Checks.RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items).Single(n=>n.Tag is ObjectRow {Id:ObjectId,Archived:false});
            node.BringIntoView();((ISelectionItemProvider)new TreeViewItemAutomationPeer(node).GetPattern(PatternInterface.SelectionItem)!).Select();
            var content=(ContentControl)shell.FindName("PageHost");var objectPage=(FrameworkElement)shell.FindName("ObjectPage");
            var totals=(FrameworkElement)shell.FindName("ObjectTotals");var scroll=(ScrollViewer)shell.FindName("ObjectCardsScroll");
            var cardsView=(ItemsControl)shell.FindName("DocumentCards");var results=(DataGrid)shell.FindName("CardSearchResults");
            var picker=(ComboBox)shell.FindName("CardSearchAgreement");var search=(TextBox)shell.FindName("CardPositionSearch");
            var status=(TextBlock)shell.FindName("ObjectCardsStatus");var bar=(FrameworkElement)shell.FindName("CardSearchBar");
            Program.PumpUntil(()=>ReferenceEquals(content.Content,objectPage)&&M(shell,"_displayedObjectId") is int displayed&&displayed==ObjectId&&
                M(shell,"_objectCardTransitionPending") is false&&M(shell,"_cardSearchOwner") is not null&&bar.IsVisible&&picker.IsVisible&&picker.IsEnabled,
                "actual legal object card and search owner ready");
            var actualCards=(ObjectDocuments)totals.DataContext;var owner=M(shell,"_cardSearchOwner")!;
            Need(SameCards(actualCards,initialCards)&&M(owner,"Object") is ObjectRow obj&&obj==initial.Navigation.Object&&
                ReferenceEquals(M(owner,"Documents"),actualCards)&&M(owner,"Cursor") is SqlWriteFeedCursor cardCursor&&cardCursor.IsSameCompletedCheckpoint(baseline.Cursor),"actual legal card differs from independent native projection");
            var selectedGroup=picker.Items.Cast<object>().Single(g=>M(g,"Id") is long legalId&&legalId==Agreement);
            if(!ReferenceEquals(picker.SelectedItem,selectedGroup))
            {
                var peer=(IExpandCollapseProvider)new ComboBoxAutomationPeer(picker).GetPattern(PatternInterface.ExpandCollapse)!;peer.Expand();
                Program.PumpUntil(()=>picker.ItemContainerGenerator.ContainerFromItem(selectedGroup) is ComboBoxItem,"actual legal selector item");
                var item=(ComboBoxItem)picker.ItemContainerGenerator.ContainerFromItem(selectedGroup);
                GridEditingChecks.Click(item,1);
                Program.PumpUntil(()=>ReferenceEquals(picker.SelectedItem,selectedGroup),"actual legal selector click");
                if(picker.IsDropDownOpen)peer.Collapse();
            }
            Program.PumpUntil(()=>ReferenceEquals(picker.SelectedItem,selectedGroup)&&search.IsEnabled,"actual selected legal agreement search");
            Need(M(selectedGroup,"Cards") is ObjectDocumentCard[] groupCards&&groupCards.Select(c=>c.Id).SequenceEqual(nativeGroup.Select(c=>c.Id)),"actual selected agreement cards differ");
            var originalPage=cardsView.ItemsSource;Need(originalPage is not null&&scroll.IsVisible&&node.IsSelected&&shell.IsActive,"actual card page not mounted");
            var work=(GridSearchRequestSlot)M(shell,"_cardSearchWork")!;
            bool ExactHits()=>results.Items.OfType<CardHit>().Select(h=>(h.Card.Id,h.Position,h.First,h.Last))
                .SequenceEqual(expected.Select(h=>(h.Card.Id,h.Position,h.First,h.Last)));
            search.Focus();search.Text=absent;
            Program.PumpUntil(()=>!work.IsPending&&results.Items.Count==0&&status.IsVisible&&scroll.Visibility==Visibility.Hidden&&
                status.Text=="Совпадений в выбранном договоре нет.","actual nonexistent query settles empty");
            search.Text=term;
            Program.PumpUntil(()=>!work.IsPending&&results.IsVisible&&ExactHits(),"actual real legal position matches exact native result");
            Need(scroll.Visibility==Visibility.Hidden&&status.Visibility==Visibility.Collapsed,"actual search chrome not settled");
            // The real ClearSearch button is a visual child in PythonIconSearch's
            // ControlTemplate, not a logical TextBox descendant.
            search.ApplyTemplate();shell.UpdateLayout();
            Program.PumpUntil(()=>search.Template.FindName("ClearSearch",search) is Button b&&
                ReferenceEquals(GridSearchChrome.GetClearTarget(b),search)&&b.IsVisible&&b.IsEnabled,"actual templated search Clear control");
            var clear=(Button)search.Template.FindName("ClearSearch",search);
            Click(clear);Program.PumpUntil(()=>search.Text.Length==0&&!work.IsPending&&results.ItemsSource is null&&results.Visibility==Visibility.Collapsed&&scroll.IsVisible,
                "actual Clear restores legal card page");
            Need(ReferenceEquals(cardsView.ItemsSource,originalPage)&&ReferenceEquals(totals.DataContext,actualCards)&&ReferenceEquals(M(shell,"_cardSearchOwner"),owner),"actual Clear replaced the exact card owner/page");
            // Two real TextChanged events in the same dispatcher turn: only the
            // final query may publish. Never infer success from a partial prefix.
            search.Text=absent;search.Text=term;
            Program.PumpUntil(()=>!work.IsPending&&results.IsVisible&&search.Text==term&&ExactHits(),"actual latest rapid query wins");
            var hit=results.Items.OfType<CardHit>().Single(h=>h.Card.Id==Document&&h.Position.Id==Position);
            var column=results.Columns.Single(c=>c.SortMemberPath=="Position.Name");results.ScrollIntoView(hit,column);results.UpdateLayout();
            Program.PumpUntil(()=>GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(results,hit,column) is not null,"actual hit-tested native position result");
            var cell=GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(results,hit,column)!;
            Need(ReferenceEquals(cell.DataContext,hit)&&ItemsControl.ContainerFromElement(results,cell) is DataGridRow row&&ReferenceEquals(row.Item,hit),"actual hit has wrong physical row");
            GridEditingChecks.Click(cell,1);Program.PumpUntil(()=>ReferenceEquals(results.SelectedItem,hit),"actual selected position result");
            Program.PumpUntil(()=>GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(results,hit,column) is not null,"actual rendered selected result");
            cell=GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(results,hit,column)!;
            Need(ReferenceEquals(cell.DataContext,hit)&&ReferenceEquals(results.SelectedItem,hit)&&!work.IsPending&&ReferenceEquals(content.Content,objectPage),"position hit retired before real gesture");
            int doubleClicks=0;results.AddHandler(Control.MouseDoubleClickEvent,new MouseButtonEventHandler((_,_)=>doubleClicks++),handledEventsToo:true);
            GridEditingChecks.Click(cell,2);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Console.WriteLine($"FINAL_CARD_SEARCH_GESTURE object={ObjectId} legal={Agreement} matches={expected.Length} doc={Document} position={Position} routed_double_clicks={doubleClicks}");
            Need(doubleClicks>0,"test did not deliver an actual routed double-click; no navigation conclusion");
            Program.PumpUntil(()=>content.Content is EstimateView opened&&opened.IsVisible&&opened.MatchesDocumentIdentity(doc)&&
                shell.IsCurrentEstimatePage(Document,ObjectId,opened)&&opened.ScopedNonce==lease.Nonce&&opened.ScopedCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&
                !opened.CacheReadOrWriteInProgress&&opened.FindName("EstimateGrid") is DataGrid g&&g.SelectedItem is EditableEstimateRow selected&&!selected.IsSystem&&selected.Id==Position,
                "actual target document and physical position selected after opening");
            var view=(EstimateView)content.Content;var grid=(DataGrid)view.FindName("EstimateGrid");var physical=(EditableEstimateRow)grid.SelectedItem;
            var nameColumn=grid.Columns.Single(c=>c.SortMemberPath=="name");
            Program.PumpUntil(()=>ReferenceEquals(grid.SelectedItem,physical)&&ReferenceEquals(grid.CurrentCell.Item,physical)&&
                ReferenceEquals(grid.CurrentCell.Column,nameColumn)&&GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(grid,physical,nameColumn) is not null,
                "actual opened NameColumn independently hit-tested after automatic focus/scroll");
            Need(!physical.IsSystem&&!physical.IsVirtual&&!physical.IsSub&&physical.Source.SystemId==SystemId&&physical.Source.ParentPositionId is null&&
                physical.Source.Name==initial.Position.Name&&physical.Source.Unit==initial.Position.Unit&&physical.Source.Qty==initial.Position.Quantity&&
                shell.IsCurrentEstimatePage(Document,ObjectId,view)&&view.MatchesDocumentMetadata(initial.Navigation.Documents.Single(d=>d.Id==Document))&&M(shell,"_cardSearchOwner") is null&&results.ItemsSource is null&&
                results.Visibility==Visibility.Collapsed&&!work.IsPending&&GridEditInteraction.EditingCellContent(grid) is null,"actual opened root or retired search owner differs");
            Console.WriteLine($"FINAL_CARD_SEARCH_ACTUAL_PASS object={ObjectId} legal={Agreement} matches={expected.Length} doc={Document} position={Position} native_root=True empty=True clear=True rapid_latest=True current_name_cell=True visible=True old_search_retired=True");return 0;
            }
            finally
            {
                var terminal=Read(cs,lease.Nonce);VerifyRaw(baseline,terminal,Before,0);
                Need(terminal.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&!File.Exists(marker),"read-only card search changed native checkpoint/marker");
                bool fullCardVerified=false;
                if(initialSnapshot is { } original)
                {
                    var after=NativeCard();Need(after.Navigation.Object==original.Navigation.Object&&after.Navigation.Documents.SequenceEqual(original.Navigation.Documents)&&
                        SameCards(after.Navigation.Cards,original.Navigation.Cards!)&&after.Legal.Storage==original.Legal.Storage&&
                        SqlServerKsContractScope.MatchesGroupWrite(original.Legal,after.Legal)&&after.Position==original.Position,"read-only card search changed native owner/legal/cards/root");
                    fullCardVerified=true;
                }
                Console.WriteLine($"FINAL_CARD_SEARCH_NATIVE_TERMINAL journal={terminal.Journal} raw_graph_unchanged=True native_cells={terminal.Cells.Count} legal_scope_unchanged={fullCardVerified} card_search_positions_unchanged={fullCardVerified} marker=False");
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)GmcSmeta.App.Checks.RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;
        }
    }
}
