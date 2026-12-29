using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ScopedEstimateEnterChecks
{
    internal static void CheckWaitingInput() => Scenario(false,"price",waitingText:true);

    internal static void Run()
    {
        if(Environment.GetEnvironmentVariable("GMC_KP_SAME_GROUP_READ") is "1" or "company-procurement")
        {SameGroupReadback(company:Environment.GetEnvironmentVariable("GMC_KP_SAME_GROUP_READ")=="company-procurement");return;}
        if(Environment.GetEnvironmentVariable("GMC_KP_RETURN_SCALAR") is {} returned && returned is
            ("qty-price" or "qty-qty" or "price-price" or "price-qty" or "price-stale-token" or "price-stale-row" or
                "price-stale-visit" or "price-stale-session" or "price-stale-receipt" or "price-stale-peer" or
                "qty-reject" or "price-reject" or "price-reject-token" or "price-reject-row" or "price-reject-visit" or
                "price-reject-session" or "price-reject-native" or "price-reject-raw" or "price-reject-active" or
                "price-reject-conflict" or "price-reject-unknown"))
        {
            Scenario(false,returned.EndsWith("qty",StringComparison.Ordinal)?"qty":"price",returnedScalar:returned);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK") == "1")
        {
            Scenario(holdRead:false,nextField:"price",discardDraft:true);
            return;
        }
        Scenario(holdRead:false,nextField:"price"); // Enter A while SQL cannot complete; then admit B.
        Scenario(holdRead:true,nextField:"qty");
        Scenario(holdRead:true,nextField:"price");
        Scenario(holdRead:false,nextField:"price",unknownB:true);
        Scenario(holdRead:false,nextField:"price",discardDraft:true);
        Scenario(holdRead:false,nextField:"price",expiryProbe:true);
        Scenario(holdRead:true,nextField:"qty",expiryPending:true);
    }


    private static void SameGroupReadback(bool company=false)
    {
        const int contract=12, obj=14, system=8;
        EstimateRow Root(int id,int sort,string name)
        {
            var row=new EstimateRow(RowKind.Position,1,sort,id,false,sort.ToString(),name,"шт",2,10,20,5,false,""){SystemId=system};
            return company?row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(2d,10d,null)):row;
        }
        var roots=new[]{Root(31,1,"Group A"),Root(32,2,"Group A"),Root(41,3,"Group B"),Root(42,4,"Group B")};
        var heading=new EstimateRow(RowKind.System,0,0,0,false,"","Section","",0,0,80,null,false,""){SystemId=system};
        var doc=new EstimateDocument(contract,company?"KP":"КП","КП","","","",0m,!company,false,"",1,4,[heading,..roots],roots,
            new(contract,"kp","",0,80,0,80,80,0,4)){RoundRows=!company,RowRounding=company?TagRules.ParseRoundRows(null):null,SmrMode=company?"sum":"pos",Statistics=new(80,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[system]=0},NativeSectionSources=new Dictionary<int,long?>{[system]=null},
            NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.SortKey-1),(long?)null,(bool?)false))};
        using var h=new ScopedEnterHarness(doc,company?new DocRow(contract,obj,"kp","KP",doc.Title,"","","",false,80,0,80,4)
            {CompanyId=2,LegalIdentity=new(null,false,"","",null,"")}:null);
        long Procurement(int id)=>1000L+id;
        var owner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",company?2L:null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        if(!company)foreach(var row in roots)
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                nums[(row.Id,f)]=ScopedEnterHarness.Number(h.Cursor,contract,obj,row,f,v,noCatalog:true);
        var cellType=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(cellType,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,roots.Select(r=>
            new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V(null),V(2d),V(null),V(null),V(null))))
            {EstimateCells=true};
        h.Set("_scopedEstimateIdentity",identities);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        if(company)CompanySameFinancialFixture.Install(h,owner,roots,Procurement,estimateOnly:true);
        // Use the real Same projection, not synthetic header objects. It keeps
        // the actual four physical models and the complete published group map.
        h.Set("_temporaryGroupMode",EstimateGroups.Same);
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        if(typeof(EstimateView).GetMethod("ApplyGroupedFilter",members)!.Invoke(h.Page,[false,false,false,false]) is not true)
            throw new InvalidOperationException("KP Same: actual grouping projection failed");
        h.Window.Activate();h.Window.UpdateLayout();
        var source=grid.ItemsSource;
        var groups=grid.Items.OfType<EditableEstimateRow>().Where(r=>r.IsGroup).ToArray();
        var idsA=new long[]{31,32};var idsB=new long[]{41,42};
        var groupA=groups.Single(r=>r.GroupMemberIds.SequenceEqual(idsA));
        var groupB=groups.Single(r=>r.GroupMemberIds.SequenceEqual(idsB));
        var price=grid.Columns.Single(c=>c.SortMemberPath=="price");
        void Need(bool condition,string detail){if(!condition)throw new InvalidOperationException("KP Same: "+detail);}
        TextBox? Begin(EditableEstimateRow group)=>ScopedEnterHarness.Begin(grid,group,price);
        void Edit(EditableEstimateRow group,string text)
        {
            var box=Begin(group)??throw new InvalidOperationException("KP Same: genuine group editor refused");
            box.Text=text; ScopedEnterHarness.Enter(grid);
        }
        void Exact(SqlWritePreparedCommand cmd,EditableEstimateRow group,long[] ids,double after)
        {
            Need(cmd.Intent.AtomicGroupId is not null && cmd.Adapter is SqlPurchasePriceKeyCommand number &&
                (!company || number.IsCompanyEstimateMaterialGroup && number.IndependentGroupOwner==owner) &&
                number.MatchesOwnedEstimateNumericSelection(identities,group.GroupKey,ids,ids) &&
                cmd.Intent.Changes.Where(c=>c.Target.Field=="price").Select(c=>c.Target.Id).SequenceEqual(ids) &&
                cmd.Intent.Changes.Where(c=>c.Target.Field=="price").All(c=>c.Expected.Value is double before && before==10d && c.Desired.Value is double v && v==after) &&
                cmd.Intent.Changes.All(c=>ids.Contains(c.Target.Id) && (c.Target.Field=="price" || c.Target.Field=="formula_price" && c.Expected.Equals(c.Desired))),
                "native group ticket not exact");
        }
        bool Amount(EditableEstimateRow group,decimal amount)=>group.DisplayAmountText==EstimateVisualPolicy.AmountText(amount);
        bool Footer(decimal amount)=>((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(amount);
        Need(groups.Length==2&&groupA.IsCollapsed&&groupB.IsCollapsed&&Amount(groupA,40)&&Amount(groupB,40),"two-group canonical baseline absent");
        object? Member(object value,string name)=>value.GetType().GetProperty(name,members)?.GetValue(value)??value.GetType().GetField(name,members)?.GetValue(value);
        bool NativeAvailable(EditableEstimateRow row,bool readingOwn=false)=>typeof(EstimateView).GetMethod("CompanyEstimateGroupNative",members)!
            .Invoke(h.Page,[row,"price",readingOwn]) is not null;
        if(company)
        {
            var parent=h.Get("_scopedEstimateFinancial")!;
            Need(Member(parent,"FinancialRoots") is SqlFinancialGraphCommand.FinancialRootSeries series &&
                roots.All(r=>series.Operands[r.Id].ProcurementId==Procurement(r.Id) && series.Operands[r.Id].Fact.Value is null) &&
                NativeAvailable(groupA)&&NativeAvailable(groupB),"genuine company native parent group operands missing before first input");
            Console.WriteLine("PASS both company KP groups own current native parent price and distinct positive procurements");
        }
        Edit(groupA,"11");
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"KP Same A actual native group dispatched");
        Exact(h.Submitted[0],groupA,idsA,11d);
        ScopedEnterHarness.Wait(()=>Amount(groupA,44)&&Amount(groupB,40)&&Footer(84),"KP Same A canonical groups and contract total before ACK");
        h.AckNext();var read=h.HoldConfirmedReadback();
        var receipts=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
        var key=receipts.Keys.Cast<object>().Single();var receipt=receipts[key];
        if(company)
        {
            var burst=h.Get("_scopedCellBurst")!;var lane=Member(burst,"GroupLane")!;
            Need(ReferenceEquals(Member(lane,"CompanyBasis"),h.Get("_scopedEstimateFinancial")) &&
                Member(lane,"Owner") is Func<bool> own && own() &&
                typeof(EstimateView).GetMethod("CompleteGroupWorkReceipts",members)!.Invoke(h.Page,[burst]) is true &&
                NativeAvailable(groupB,readingOwn:true)&&!read.IsCancellationRequested,
                "company KP actual group A receipt or independent group B native source refused");
            Console.WriteLine("PASS company KP A owns actual receipt/read and disjoint B still owns native selector");
        }
        receipts.Remove(key);
        try{Need(Begin(groupB) is null&&!read.IsCancellationRequested&&h.Submitted.Length==1,"missing A receipt stole reader");}
        finally{receipts.Add(key,receipt);}
        Edit(groupB,"12");
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"KP Same B actual disjoint group dispatched");
        Exact(h.Submitted[1],groupB,idsB,12d);
        Need(read.IsCancellationRequested&&ReferenceEquals(source,grid.ItemsSource)&&h.Submitted[0].Intent.OperationId!=h.Submitted[1].Intent.OperationId&&
            !h.Submitted[0].DomainScope.ConflictsWith(h.Submitted[1].DomainScope),"independent group handoff did not retain original frame");
        ScopedEnterHarness.Wait(()=>Amount(groupA,44)&&Amount(groupB,48)&&Footer(92),"KP Same A+B canonical group and contract total before B ACK");
        h.FinishObsoleteRead(read);h.FinishCrossTab(2,false,false);
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        var first=(SqlPurchasePriceKeyCommand)history[0].Command.Adapter;
        Need(first.CreateInverse(h.Session,history[0].Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
            history[0].Result.Receipt!.Changes.Select(c=>new SqlWriteChange(c.Target,c.After,c.Before))),"A own Undo must restore all native members");
        if(company)CompanySameFinancialFixture.CheckReadback(h,roots,Procurement,history,estimate:true);
        _=h.HoldConfirmedReadback();
        Console.WriteLine("PASS KP Same group A own ACK/read -> disjoint group B: exact members, groups and contract total, both native receipts/Undo; missing receipt refused");
    }

    private static void Scenario(bool holdRead,string nextField,bool unknownB=false,bool discardDraft=false,bool expiryProbe=false,bool expiryPending=false,bool waitingText=false,string? returnedScalar=null)
    {
        var heading=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,40,null,false,""){SystemId=8};
        EstimateRow Root(int id,int sort) => new EstimateRow(RowKind.Position,1,sort,id,false,sort.ToString(),
            "Узел "+id,"шт",2,10,20,null,false,""){SystemId=8};
        var a=Root(31,1);var b=Root(42,2);
        var original=new EstimateDocument(12,"КП","КП","","","",0m,true,false,"",1,2,[heading,a,b],[a,b],
            new(12,"kp","",0,40,0,40,40,0,2)){RoundRows=true,SmrMode="pos",Statistics=new(40,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[8]=0},NativeSectionSources=new Dictionary<int,long?>{[8]=null},
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[31]=(8,null,0,null,false),[42]=(8,null,1,null,false)}};
        using var h=new ScopedEnterHarness(original);
        var owner=new SqlSectionIdentity(12,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in new[]{a,b})
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("work_price",null),("area_manual",null)})
                nums[(row.Id,f)]=ScopedEnterHarness.Number(h.Cursor,12,14,row,f,v);
        var type=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,new[]{a,b}.Select(r=>
            new SqlEstimateIdentityOriginal.Row(r.Id,8,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null))))
            {EstimateCells=true};
        h.Set("_scopedEstimateIdentity",identities);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        var rows=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem).ToArray();
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>c.SortMemberPath==f);
        TextBox? Begin(int i,string f)=>ScopedEnterHarness.Begin(grid,rows[i],Col(f));
        h.Window.Activate();
        if(waitingText) { h.CheckWaitingInput(grid,rows[1],Col("price")); return; }
        void Expire(SqlWriteFeedCursor floor,SqlWriteFeedCursor current,long minimum) => typeof(EstimateView)
            .GetMethod("RequestExpiredParentReadback",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,[floor,current,minimum]);
        SqlWriteFeedCursor Current() => new(h.Cursor.ProtocolEpoch,h.Cursor.Version+3,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
        var timer=(EstimateRefreshScheduler)h.Get("_reloadTimer")!;
        if(expiryProbe)
        {
            timer.Stop();var current=Current();var revision=h.Get("_publishedEstimateRevision");
            // Same numeric value does not make an obsolete publication the current owner.
            var retired=new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
            Expire(retired,current,h.Cursor.Version+1);Expire(h.Cursor,current,h.Cursor.Version);
            if(timer.IsEnabled || !Equals(revision,h.Get("_publishedEstimateRevision")))throw new Exception("Nonexpired or retired publication revoked the current editor");
            var draft=Begin(0,"qty")??throw new Exception("Expected real editable draft before expired feed hint");draft.Text="123";
            Expire(h.Cursor,current,h.Cursor.Version+1);
            if(!timer.IsEnabled || draft.Text!="123" || !Equals(revision,h.Get("_publishedEstimateRevision")) || h.Submitted.Length!=0)
                throw new Exception("History expiry lost unsubmitted draft instead of deferring fresh read");
            timer.Stop();grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            Expire(h.Cursor,current,h.Cursor.Version+1);
            if(!timer.IsEnabled || !Equals(h.Get("_publishedEstimateRevision"),"") || !ReferenceEquals(h.Get("_scopedCursor"),h.Cursor) ||
                !ReferenceEquals(h.Get("_scopedFeedCursor"),current) || h.Submitted.Length!=0 || h.Get("_serverConflict") is true)
                throw new Exception("History expiry did not schedule an authoritative refresh under the exact forward floor");
            timer.Stop(); // this offline check never starts a SQL read
            return;
        }
        if(returnedScalar is not null)
        {
            // Register the exact production visibility observers. This synthetic
            // test must never start an idle SQL/feed poll; retain only the observers.
            typeof(EstimateView).GetMethod("InitializeScopedEstimateFeed",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,null);
            if(h.Get("_scopedEstimatePollTimer") is not System.Windows.Threading.DispatcherTimer poll)throw new Exception("Missing visibility observer timer");
            poll.Stop();h.Set("_scopedEstimatePollTimer",null);
        }
        var firstField=returnedScalar?.StartsWith("price",StringComparison.Ordinal)==true?"price":"qty";
        var amountA=firstField=="qty"?30m:22m;
        var input=Begin(0,firstField)??throw new Exception("Eligible initial ordinary КП editor is unavailable");
        input.Text=firstField=="qty"?"3":"11";
        ScopedEnterHarness.Enter(grid);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Enter A accepted by held ordinary queue");
        if(rows[0].DisplayAmount!=amountA) throw new Exception("A line price should already show 3 × 10");
        ScopedEnterHarness.Wait(()=>((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(20m+amountA),
            "КП visible materials total before SQL ACK");
        if(returnedScalar is not null)
        {
            const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
            var slot=firstField=="price"?(PendingCellDisplay?)typeof(EditableEstimateRow).GetField("_pricePreview",members)!.GetValue(rows[0]):
                ((System.Collections.IDictionary?)typeof(EditableEstimateRow).GetField("_numericPreviews",members)!.GetValue(rows[0]))?[firstField] as PendingCellDisplay;
            var token=slot?.Current??throw new Exception("Missing A exact display token");
            void Need(bool condition,string detail){if(!condition)throw new InvalidOperationException(detail);}
            Need(slot!.OwnsPaint(token,false),"A token should be pending before ACK and navigation");
            var visit=(long)h.Get("_scopedEstimateVisit")!;
            var burst=h.Get("_scopedCellBurst");var published=grid.ItemsSource;
            var first=h.Submitted.Single();
            var targetName=firstField=="qty"?"SummaryModeTab":"MaterialsModeTab";
            var targetMode=firstField=="qty"?"summary":"materials";
            if(returnedScalar.Contains("-reject",StringComparison.Ordinal))
            {
                ScopedEnterHarness.Wait(()=>!GridEditInteraction.HasLayoutBlockingEdit(grid),"A editor row completion before failure check");
                ((RadioButton)h.Page.FindName(targetName)).IsChecked=true;
                Need(Equals(h.Get("_visibleEstimateMode"),targetMode),"Target radio did not actually open");
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                Need(Equals(h.Get("_visibleEstimateMode"),"estimate")&&ReferenceEquals(published,grid.ItemsSource)&&ReferenceEquals(burst,h.Get("_scopedCellBurst"))&&
                    (long)h.Get("_scopedEstimateVisit")!>=visit+2&&slot.OwnsPaint(token,false),"Failed actual visit return before A outcome");
                var expectedRaw=firstField=="qty"?"3":"11";
                var originalRaw=firstField=="qty"?EstimateVisualPolicy.Quantity(a.Qty):EstimateVisualPolicy.Money(a.Price);
                string Raw()=>firstField=="qty"?rows[0].QtyText:rows[0].PriceText;
                Need(Raw()==expectedRaw,"Fixture must retain the actual dirty WPF text");
                bool definite=returnedScalar is "qty-reject" or "price-reject";
                bool unknown=returnedScalar=="price-reject-unknown";
                bool peer=returnedScalar=="price-reject-conflict";
                TextBox? active=null;
                if(returnedScalar=="price-reject-active")
                {
                    active=Begin(1,"qty")??throw new InvalidOperationException("Independent native editor did not open after return");
                    active.Text="13";
                }
                var acceptedSlots=(System.Collections.IList)burst!.GetType().GetProperty("Accepted",members|BindingFlags.Public)!.GetValue(burst)!;
                var acceptedItem=acceptedSlots[0]!;
                var originalCallback=acceptedItem.GetType().GetProperty("PricePreview",members|BindingFlags.Public)!;
                var finish=(Action<PendingCellOutcome>)originalCallback.GetValue(acceptedItem)!;
                bool callbackObserved=false,callbackCorrect=false;
                originalCallback.SetValue(acceptedItem,(Action<PendingCellOutcome>)(outcome=>
                {
                    if(outcome!=(unknown?PendingCellOutcome.Uncertain:PendingCellOutcome.Rejected))return;
                    callbackObserved=true;
                    var owns=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
                    var originalHistory=(System.Collections.ICollection)h.Get("_scopedUndo")!;
                    var stillPending=slot.OwnsPaint(token,false);
                    Action restore=static()=>{};
                    PendingCellDisplay.Edit? replacementToken=null;
                    var expectedAfter=expectedRaw;
                    try
                    {
                        switch(returnedScalar)
                        {
                            case "price-reject-token":
                                _=rows[0].BeginNumericPreview("price",token.Text,token.Number);
                                replacementToken=slot.Current;
                                if(replacementToken is null||ReferenceEquals(replacementToken,token))return;
                                break;
                            case "price-reject-row":
                                var prior=(List<EditableEstimateRow>)h.Get("_rows")!;
                                var replacement=prior.ToList();var freshRow=new EditableEstimateRow(rows[0].Source);
                                replacement[replacement.IndexOf(rows[0])]=freshRow;
                                restore=()=>{h.Set("_rows",prior);grid.ItemsSource=(System.Collections.IEnumerable)published;};
                                h.Set("_rows",replacement);grid.ItemsSource=replacement;break;
                            case "price-reject-visit":
                                var actualVisit=(long)h.Get("_scopedEstimateVisit")!;
                                restore=()=>h.Set("_scopedEstimateVisit",actualVisit);
                                h.Set("_scopedEstimateVisit",actualVisit+1);break;
                            case "price-reject-session":
                                var actualSession=h.Session;restore=()=>h.Set("_scopedSession",actualSession);
                                h.Set("_scopedSession",Guid.NewGuid());break;
                            case "price-reject-native":
                                var actualCells=h.Get("_scopedCells")!;
                                var equalCells=Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
                                    [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null);
                                restore=()=>h.Set("_scopedCells",actualCells);h.Set("_scopedCells",equalCells);break;
                            case "price-reject-raw":
                                rows[0].PriceText="14";expectedAfter="14";break;
                        }
                        var editing=active is null||ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),active)&&active.Text=="13";
                        finish(outcome);
                        callbackCorrect=stillPending&&owns.Count==0&&originalHistory.Count==0&&h.Get("_scopedWritePending") is true&&
                            (definite?Raw()==originalRaw&&slot.Current is null&&rows[0].DisplayAmount==20m:
                                Raw()==expectedAfter&&(replacementToken is null?slot.OwnsPaint(token,false):slot.OwnsPaint(replacementToken,false))&&editing&&
                                (active is null||ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),active)&&active.Text=="13"));
                        Console.WriteLine($"KP_RETURN_REJECT {returnedScalar} observed={callbackObserved} correct={callbackCorrect} tokenBefore={stillPending} tokenAfter={slot.Current is not null} rawRestored={Raw()==originalRaw} amount={rows[0].DisplayAmount}");
                    }
                    finally { restore(); }
                }));
                h.RejectNext(unknown:unknown,isolated:peer);
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"returned A terminal failure collected");
                timer.Stop();
                Need(callbackObserved&&callbackCorrect,"RED returned rejection did not restore precisely its own original field, or touched an invalid owner");
                Need(h.Submitted.Length==1&&h.Get("_serverConflict") is true&&h.Get("_saveAwaitingReadback") is true&&
                    ((System.Collections.ICollection)h.Get("_scopedUndo")!).Count==0,"failure fabricated history, retried or lost mandatory reconciliation");
                if(definite)Need(Raw()==originalRaw&&rows[0].DisplayAmount==20m&&h.Get("_scopedUnresolved") is null,"Definite rejection did not retain original amount before native reload");
                if(unknown)Need(h.Get("_scopedUnresolved") is not null,"Unknown result treated as a definite rejection");
                Console.WriteLine($"PASS returned KP {returnedScalar} exact outcome display/recovery fence, no Undo or retry");
                return;
            }
            bool negative=returnedScalar.StartsWith("price-stale-",StringComparison.Ordinal);
            bool negativeObserved=false;
            if(negative)
            {
                // The real collector still installs A's valid receipt. During
                // only the display callback, invalidate one captured witness;
                // restore it before the ordinary terminal reconciliation.
                var accepted=(System.Collections.IList)burst!.GetType().GetProperty("Accepted",members|BindingFlags.Public)!.GetValue(burst)!;
                var item=accepted[0]!;
                var callback=item.GetType().GetProperty("PricePreview",members|BindingFlags.Public)!;
                var complete=(Action<PendingCellOutcome>)callback.GetValue(item)!;
                callback.SetValue(item,(Action<PendingCellOutcome>)(outcome=>
                {
                    var owns=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
                    if(outcome!=PendingCellOutcome.Confirmed||owns.Count!=1||owns.Single().Value.Receipt.OperationId!=first.Intent.OperationId)return;
                    var originalReceipt=owns.Single();
                    Action restore=static()=>{};
                    PendingCellDisplay.Edit? replacementToken=null;
                    try
                    {
                        switch(returnedScalar)
                        {
                            case "price-stale-token":
                                _=rows[0].BeginNumericPreview("price",token.Text,token.Number);
                                replacementToken=slot.Current;
                                if(replacementToken is null||ReferenceEquals(replacementToken,token))return;
                                break;
                            case "price-stale-row":
                                var prior=(List<EditableEstimateRow>)h.Get("_rows")!;
                                var replacement=prior.ToList();
                                var newRow=new EditableEstimateRow(rows[0].Source);
                                replacement[replacement.IndexOf(rows[0])]=newRow;
                                restore=()=>{h.Set("_rows",prior);grid.ItemsSource=(System.Collections.IEnumerable)published;};
                                h.Set("_rows",replacement);grid.ItemsSource=replacement;
                                if(ReferenceEquals(newRow,rows[0])||!ReferenceEquals(newRow.Source,rows[0].Source))return;
                                break;
                            case "price-stale-visit":
                                var returnedVisit=(long)h.Get("_scopedEstimateVisit")!;
                                restore=()=>h.Set("_scopedEstimateVisit",returnedVisit);
                                h.Set("_scopedEstimateVisit",returnedVisit+1);break;
                            case "price-stale-session":
                                var session=h.Session;restore=()=>h.Set("_scopedSession",session);
                                h.Set("_scopedSession",Guid.NewGuid());break;
                            case "price-stale-receipt":
                                restore=()=>owns.Add(originalReceipt.Key,originalReceipt.Value);
                                owns.Remove(originalReceipt.Key);break;
                            case "price-stale-peer":
                                var conflict=h.Get("_serverConflict");restore=()=>h.Set("_serverConflict",conflict);
                                h.Set("_serverConflict",true);break;
                        }
                        complete(outcome);
                        negativeObserved=replacementToken is not null?slot.OwnsPaint(replacementToken,false):slot.OwnsPaint(token,false);
                    }
                    finally { restore(); }
                }));
            }
            var unsubmitted=Begin(1,nextField)??throw new Exception("Independent draft before return unavailable");
            unsubmitted.Text="13";
            h.DiscardGridDraftAndSwitch(grid,targetName,targetMode,()=>rows[0].DisplayAmount==amountA&&rows[1].DisplayAmount==20m,preview:true);
            Need((long)h.Get("_scopedEstimateVisit")!>=visit+2&&ReferenceEquals(published,grid.ItemsSource)&&ReferenceEquals(burst,h.Get("_scopedCellBurst"))&&h.Submitted.Length==1,
                "Expected observed actual return and only A accepted");
            var ownedReader=(CancellationTokenSource?)h.Get("_reloadCancellation")??throw new Exception("Returned A mandatory reader absent");
            var receipts=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
            Need(h.Get("_inputReadback") is not null&&receipts.Count==1&&receipts.Single().Value.Receipt.OperationId==first.Intent.OperationId,
                "Returned A exact receipt unavailable");
            if(negative)
            {
                var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                Need(negativeObserved&&!slot.OwnsPaint(token,true)&&history.Count==1&&
                    ReferenceEquals(history[0].Result.Receipt,receipts.Single().Value.Receipt)&&h.Submitted.Length==1,
                    "A receipt settled an obsolete paint, or its real own history was lost");
                Console.WriteLine($"PASS returned KP {returnedScalar} refused obsolete display yet retained A receipt/Undo and mandatory reader");
                return;
            }
            var aSettled=slot.OwnsPaint(token,true);
            Console.WriteLine($"KP_RETURN_A {returnedScalar} visit={visit}->{h.Get("_scopedEstimateVisit")} pending={slot.OwnsPaint(token,false)} settled={aSettled}");
            Need(Begin(0,firstField) is null&&!ownedReader.IsCancellationRequested,"Same target stole A reader");
            var successor=Begin(1,nextField)??throw new Exception("RED independent returned KP B waits for A reader");
            Need(ownedReader.IsCancellationRequested&&h.Submitted.Length==1,"B did not retire only A reader");
            h.FinishObsoleteRead(ownedReader);
            successor.Text=nextField=="qty"?"4":"12";ScopedEnterHarness.Enter(grid);
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"returned KP B submitted on ordinary FIFO");
            var desired=nextField=="qty"?4d:12d;
            Need(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==b.Id&&d.Target.Field==nextField&&d.Expected.Value is double before&&before==(nextField=="qty"?2d:10d)&&
                d.Desired.Value is double after&&after==desired),"B native original or literal mismatched");
            var amountB=nextField=="qty"?40m:24m;
            ScopedEnterHarness.Wait(()=>rows[0].DisplayAmount==amountA&&rows[1].DisplayAmount==amountB&&
                ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(amountA+amountB),"returned A+B exact provisional row/total before B ACK");
            h.FinishCrossTab(2,false,false);_=h.HoldConfirmedReadback();
            Need(receipts.Count==2&&h.Submitted.Length==2,"Returned A+B exact receipts/terminal reader lost");
            Console.WriteLine($"PASS ordinary returned KP {returnedScalar} B admission, native amounts, two receipts/Undo; A settled={aSettled}");
            Need(aSettled,"RED returned KP positive receipt did not settle A original display token");
            return;
        }
        CancellationTokenSource? read=null;
        if(holdRead)
        {
            h.AckNext();
            read=h.HoldConfirmedReadback();
        }
        // Trying a real but conflicting editor must leave the held native reader alone.
        if(Begin(0,"name") is not null || read?.IsCancellationRequested==true) throw new Exception("Identity overlap stole predecessor");
        if(holdRead && (Begin(1,"name") is not null || read!.IsCancellationRequested))
            throw new Exception("Contract membership conflict must not steal an active read");
        h.Set("_serverConflict",true);
        if(Begin(1,nextField) is not null || read?.IsCancellationRequested==true) throw new Exception("Conflicting page admits edit");
        h.Set("_serverConflict",false);
        h.Set("_estimate",original with {Locked=true});
        if(Begin(1,nextField) is not null || read?.IsCancellationRequested==true) throw new Exception("Signed page admits edit");
        h.Set("_estimate",original);
        var next=Begin(1,nextField)??throw new Exception("Independent КП "+nextField+" waits for "+(holdRead?"readback":"SQL"));
        if(read is not null) h.FinishObsoleteRead(read);
        if(discardDraft)
        {
            next.Text="незавершённое";
            h.DiscardGridDraftAndSwitch(grid,"SummaryModeTab","summary",()=>rows[0].DisplayAmount==30m && rows[1].DisplayAmount==20m,preview:true);
            return;
        }
        next.Text=nextField=="qty"?"4":nextField=="price"?"11":"Затвор";
        ScopedEnterHarness.Enter(grid);
        if(!holdRead)
        {
            if(h.Submitted.Length!=1 || rows[1].DisplayAmount!=22m)
                throw new Exception("Second input did not paint before first SQL completed");
            h.AckNext();
        }
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered durable admission of actual next editor");
        if(!h.Submitted[1].Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==b.Id && c.Target.Field==nextField))
            throw new Exception("Second editor wrote a different cell");
        if(unknownB)
        {
            h.RejectNext(unknown:true);
            ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"uncertain terminal collection");
            if(h.Submitted.Length!=2 || h.Get("_serverConflict") is not true) throw new Exception("Unknown result retried or accepted");
        }
        else
        {
            h.AckNext();
            var terminalRead=h.HoldConfirmedReadback();
            if(h.Get("_scopedCellReadbacks") is not System.Collections.IDictionary proofs || proofs.Count!=2 ||
                h.Get("_saveAwaitingReadback") is not true || h.Submitted[0].Intent.OperationId==h.Submitted[1].Intent.OperationId)
                throw new Exception("Second edit lost either independent receipt or required reconciliation");
            if(expiryPending)
            {
                var burst=h.Get("_scopedCellBurst");var observed=h.Get("_scopedFeedCursor");
                Expire(h.Cursor,Current(),h.Cursor.Version+1);
                if(!timer.IsEnabled || terminalRead.IsCancellationRequested || !ReferenceEquals(burst,h.Get("_scopedCellBurst")) ||
                    !ReferenceEquals(observed,h.Get("_scopedFeedCursor")) || proofs.Count!=2 || h.Submitted.Length!=2)
                    throw new Exception("History expiry stole the active own-receipt read or repeated SQL");
                timer.Stop();
            }
        }
    }
}
