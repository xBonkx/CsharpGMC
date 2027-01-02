using System.Data;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The grid, routed Enter, native adapters, queue tickets and readback handoff are real.
// The harness holds only the SQL writer/reader. Never issue an SQL command.
internal static class MaterialsScopedEnterChecks
{
    internal static void RunSameLabels()
    {
        foreach(long? company in new long?[]{55,null})
        foreach(bool group in new[]{true,false})
        foreach(bool stale in new[]{false,true})
        {
            const int contract=41,system=7;
            var roots=new[]{1,2,3}.Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
                id.ToString(),id==3?"Решётка":"Клапан","шт",2,10,20,null,false,""){ SystemId=system }).ToArray();
            var doc=new EstimateDocument(contract,"Test","KP","","","kp",0,false,false,"",1,3,roots,roots,
                new(contract,"kp","kp",0,60,0,60,60,0,3)){RoundRows=true,SmrMode="sum",Statistics=new(60,0,0)};
            using var h=new ScopedEnterHarness(doc,new DocRow(contract,14,"kp","КП",doc.Title,"","","",false,0,0,0,3)
                {CompanyId=company,LegalIdentity=new(null,false,"","",null,"")});
            void Call(string method,params object?[] args) =>
                typeof(EstimateView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,args);
            static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
            var owner=new SqlSectionIdentity(contract,14,h.Cursor.ProtocolEpoch,"kp","kp",company,null,null,"",null,null,null,false,true);
            var original=new SqlEstimateIdentityOriginal(h.Nonce,owner,roots.Select(r=>new SqlEstimateIdentityOriginal.Row(
                r.Id,system,null,null,false,V(r.Name),V(r.Unit),V(77L),V(2d),V(null),V(null),V(null))).ToArray()){EstimateCells=true};
            var data=new CostMaterialsData([(system,"System",false,null)],roots.Select(r=>new CostMaterialsPosition(
                r.Id,system,null,r.Name,r.Unit,2,10,null,null,"","","",false)).ToArray(),0,null,false);
            Call("EnsureMaterialsView");h.Set("_estimate",null);h.Page.RetentionCostMode("materials");h.Set("_estimate",doc);
            h.Set("_scopedEstimateIdentity",original);h.Set("_scopedIdentityCursor",h.Cursor);
            h.Set("_scopedMaterialsCursor",h.Cursor);h.Set("_materialsFeedBasis",h.Cursor);h.Set("_materialsFeedObserved",h.Cursor);
            h.Set("_materialsFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_materialsRevision",h.Get("_serverRevision"));
            h.Set("_materialsMode","same");h.Set("_materialsData",data);Call("MaterialsPrepareCache");Call("MaterialsRebuild",false,false);
            var grid=((EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child).MaterialsGrid;
            h.Window.Activate();h.Window.UpdateLayout();
            var row=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>!r.IsSystemHeader && r.IsGroup==group);
            var column=grid.Columns.Single(c=>c.Header?.ToString()=="Наименование");
            string target=group?"Решётка":"Клапан";
            void Edit(EstimateView.MaterialsRow current,string input)
            {
                var editor=ScopedEnterHarness.Begin(grid,current,column)??throw new InvalidOperationException($"Label refused group={group}, company={company}");
                editor.Text=input;
                if(stale && ReferenceEquals(current,row) && input==target)h.Set("_scopedIdentityCursor",null);
                ScopedEnterHarness.Enter(grid);
                h.Window.UpdateLayout();
                if(h.Get("_scopedMaterialsEditor") is not null || GridEditInteraction.HasActiveCellEditor(grid) ||
                    grid.Items.Cast<object>().Any(item=>GridEditInteraction.FindTextEditor(column.GetCellContent(item)) is not null))
                    throw new InvalidOperationException("Enter retained an editing cell");
            }
            var other=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>!r.IsSystemHeader && r.IsGroup!=group);
            Edit(other,other.Name);
            if(h.Submitted.Length!=0)throw new InvalidOperationException("Unchanged label issued a write");
            Edit(row,target);
            if(stale)
            {
                var ledger=(CellEditRecoveryLedger)h.Get("_cellRecovery")!;
                var failed=ledger.Snapshot();
                if(failed is not [{UnknownCommit:false,Edit.Field:"name"} draft] || draft.Edit.Input!=target ||
                    !draft.Edit.PositionIds.SequenceEqual(group?new long[]{1,2}:[3L]) || h.Submitted.Length!=0)
                    throw new InvalidOperationException("Stale name was lost, duplicated or sent");
                ledger.Acknowledge(failed);
                ScopedEnterHarness.Wait(()=>!GridEditInteraction.HasLayoutBlockingEdit(grid),"retire stale label");
                continue;
            }
            if(row.PreviewIdentityName!=target)throw new InvalidOperationException("Label was not painted on Enter");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"same label to offline queue");
            ScopedEnterHarness.Wait(()=>!GridEditInteraction.HasLayoutBlockingEdit(grid),"retire accepted label before ACK");
            var changes=h.Submitted.Single().Intent.Changes;
            if(!changes.Select(c=>c.Target.Id).SequenceEqual(group?new long[]{1,2}:[3L]) ||
                changes.Any(c=>c.Target.Field!="name" || !Equals(c.Desired.Value,target)))
                throw new InvalidOperationException("Rename touched destination peers");
            h.RejectNext(false);
            ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"same label refusal");
            if(row.PreviewIdentityName==target || h.Submitted.Length!=1)throw new InvalidOperationException("Refusal kept or repeated label");
        }
        Console.WriteLine("PASS Materials Same labels, group and singleton, with and without company");
    }

    // №02.1: existing supplier directory selection in a vacant physical
    // ordinary KP Materials row must not pin another row's retail editor.
    // The real mapper, routed Enter, admission, FIFO and receipt codec run;
    // only the native opening fixture and held transport are synthetic.
    private static void InlineKnownFirstSupplierPrice(string mode)
    {
        const int contract=41,obj=14,system=7;
        var rule=new TagRules.RoundRowsDecision(TagRules.RoundRowsRule.Disabled,false);
        var roots=Enumerable.Range(1,2).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Material "+id,"u",2,10,20,null,false,""){SystemId=system}).ToArray();
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","System","",0,0,40,null,false,""){SystemId=system};
        var doc=new EstimateDocument(contract,"Test","KP","","","kp",0,false,false,"",1,2,[header,..roots],roots,
            new(contract,"kp","kp",0,40,0,40,40,0,2)){RoundRows=false,RowRounding=rule,SmrMode="sum",Statistics=new(40,0,0),
                NativeSectionOrders=new Dictionary<int,int?>{[system]=0},
                NativeSectionSources=new Dictionary<int,long?>{[system]=null},
                NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.Id-1),(long?)null,(bool?)false))};
        using var h=new ScopedEnterHarness(doc);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Call(string method,params object?[] args)=>typeof(EstimateView).GetMethod(method,flags)!.Invoke(h.Page,args);
        void Need(bool b,string detail){if(!b)throw new InvalidOperationException("INLINE KNOWN FIRST SUPPLIER: "+detail);}
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var owner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var identity=new SqlEstimateIdentityOriginal(h.Nonce,owner,roots.Select(r=>new SqlEstimateIdentityOriginal.Row(
            r.Id,system,null,null,false,V(r.Name),V(r.Unit),V(null),V(2d),V(null),V(null),V(null)))){EstimateCells=true};
        // Decode the same native nulls and raw FLOATs as the Materials SQL reader.
        CostMaterialsPosition Native(EstimateRow row)
        {
            using var table=new DataTable();for(int i=0;i<15;i++)table.Columns.Add("c"+i,typeof(object));
            table.Rows.Add((long)row.Id,(long)system,DBNull.Value,row.Name,row.Unit,2d,10d,DBNull.Value,
                DBNull.Value,"","","","",DBNull.Value,DBNull.Value);
            using var reader=table.CreateDataReader();Need(reader.Read(),"native fixture row missing");
            return SqlServerCostSummary.ReadMaterialsPosition(reader,new(0,1,2,3,4,5,6,7,8,9,10,11,12,13,14),true);
        }
        var data=new CostMaterialsData([(system,"System",false,null)],roots.Select(Native).ToArray(),0,null,false)
            {NativeRowRounding=new("kp",rule)};
        var opening=SqlOrdinarySaleOpening.PrepareRows(contract,h.Cursor,rule,data,data.Positions,
            r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),default,new OrdinarySaleOpeningOwner(contract,obj,"kp",h.Nonce,rule));
        Need(opening is not null,"native vacant opening proof missing");
        OrdinarySalePublication<CostMaterialsPosition>.RetainOpening(opening!);
        // Both independently decoded parent and tab scalar maps own the same
        // physical rows and canonical NULL catalog/plan/formula values.
        object Cells()
        {
            var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
            foreach(var r in roots)
            foreach(var(f,v) in new (string,double?)[]{("price",10d),("qty",2d),("purchase_price",null),("work_price",null),("area_manual",null)})
                numbers.Add((r.Id,f),ScopedEnterHarness.Number(h.Cursor,contract,obj,r,f,v,noCatalog:true,form:"kp"));
            Need(roots.All(r=>SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,numbers[(r.Id,"price")])),"raw independent price witness missing");
            return typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
                .GetConstructors(flags).Single(c=>c.GetParameters().Length==3).Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),
                    numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        }
        object Financial(bool estimate)
        {
            var graph=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            void Put(SqlWriteEntity entity,long id,string field,object? value)=>graph[new(entity,id,field)]=V(value);
            Put(SqlWriteEntity.Object,obj,"archived",false);
            Put(SqlWriteEntity.Contract,contract,"name","Test");Put(SqlWriteEntity.Contract,contract,"kind","kp");
            Put(SqlWriteEntity.Contract,contract,"stage_of",null);Put(SqlWriteEntity.Contract,contract,"form","kp");
            Put(SqlWriteEntity.Contract,contract,"smr_mode","sum");Put(SqlWriteEntity.Contract,contract,"material_tag_id",null);
            Put(SqlWriteEntity.System,system,"contract_id",(long)contract);Put(SqlWriteEntity.System,system,"stage_sys_src",null);
            Put(SqlWriteEntity.System,system,"name","System");
            foreach(var r in roots)
            {
                void P(string field,object? value)=>Put(SqlWriteEntity.Position,r.Id,field,value);
                P("system_id",(long)system);P("parent_id",null);P("stage_src",null);P("out_of_kp",false);P("name",r.Name);P("unit",r.Unit);
                P("price",10d);P("qty",2d);P("purchase_price",null);P("formulas",null);P("work_price",null);P("work_cost",null);P("work_sell",null);
            }
            var original=new SqlFinancialGraphOriginal(h.Nonce,owner,new(owner.ContractId,graph)){EstimateCells=estimate};
            return Activator.CreateInstance(typeof(EstimateView).GetNestedType("ScopedFinancialBasis",BindingFlags.NonPublic)!,
                flags,null,[h.Cursor,original],null)!;
        }
        var absences=roots.ToDictionary(r=>(long)r.Id,r=>new SqlMaterialSupplierAbsence(contract,r.Id,h.Cursor.ProtocolEpoch,
            system,obj,null,r.Name,r.Unit,false,null,null){OrdinaryRootForm="kp"});
        var choice=new SqlSupplierChoice(88,"Known supplier",h.Cursor.ProtocolEpoch);
        SqlSupplierChoice[] directory=mode=="ambiguous"?[choice,new(89,choice.Name,h.Cursor.ProtocolEpoch)]:[choice];
        var supplier=Activator.CreateInstance(typeof(EstimateView).GetNestedType("ScopedMaterialsSupplierBasis",BindingFlags.NonPublic)!,
            flags,null,[h.Cursor,new Dictionary<long,SqlProcurementFieldOriginal>(),absences,directory,null,false],null)!;
        supplier.GetType().GetProperty("CanCreateSupplierRow",flags)!.SetValue(supplier,true);
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,SqlSchema32NoteCommand.CommandKind,
            SqlMaterialSupplierCreateCommand.FixtureKind,SqlProcurementFieldCommand.FixtureKind};
        Call("InitializeScopedEstimateFeed");((System.Windows.Threading.DispatcherTimer)h.Get("_scopedEstimatePollTimer")!).Stop();
        h.Set("_scopedEstimatePollTimer",null);
        Call("EnsureMaterialsView");h.Set("_estimate",null);((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
        var panel=(EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child;
        var grid=panel.MaterialsGrid;h.WaitMountedCostGrid(grid);h.Set("_estimate",doc);
        h.Set("_scopedFeedKinds",kinds);h.Set("_materialsFeedKinds",kinds);
        h.Set("_scopedEstimateIdentity",identity);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        h.Set("_scopedEstimateFinancial",Financial(true));h.Set("_scopedMaterialsFinancial",Financial(false));
        h.Set("_scopedCells",Cells());h.Set("_scopedMaterialsCells",Cells());h.Set("_scopedMaterialsSupplier",supplier);
        h.Set("_scopedMaterialsCursor",h.Cursor);h.Set("_materialsFeedBasis",h.Cursor);h.Set("_materialsFeedObserved",h.Cursor);
        h.Set("_materialsRevision",h.Get("_serverRevision"));h.Set("_materialsMode","kp");h.Set("_materialsData",data);
        Call("MaterialsPrepareCache");Call("MaterialsRebuild",false,false);
        h.Window.Activate();h.Window.UpdateLayout();
        var rows=grid.Items.OfType<EstimateView.MaterialsRow>().Where(r=>!r.IsSystemHeader).OrderBy(r=>r.PositionId).ToArray();
        Need(rows.Length==2&&rows.All(r=>!r.IsGroup&&!r.IsSub&&!r.HasChildren&&r.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Supplier.Length:0}),
            "fixture is not two genuine vacant physical roots");
        Need(grid.IsVisible&&h.Get("_visibleEstimateMode") is "materials"&&data.MatchesRowRounding(doc)&&
            rows.All(r=>r.PendingAmountText==Money.Format(20))&&panel.MatTileRevValue.Text==Money.Format(40),"coherent mounted starting publication missing");
        var a=rows[0];var b=rows[1];
        var price=grid.Columns.Single(c=>Equals(c.Header,"Цена клиенту"));
        var supplierColumn=grid.Columns.Single(c=>Equals(c.Header,"Поставщик"));
        Need(ScopedEnterHarness.Begin(grid,b,price) is not null,"independent B price refused even when idle");
        ScopedEnterHarness.Enter(grid);Need(h.Submitted.Length==0,"unchanged B issued a write");
        ScopedEnterHarness.Wait(()=>!GridEditInteraction.HasLayoutBlockingEdit(grid),"retire unchanged B editor");
        var editor=ScopedEnterHarness.Begin(grid,a,supplierColumn)??throw new InvalidOperationException("Known directory supplier editor refused before the scenario");
        editor.Text=mode=="by-name"?"New unlisted supplier":choice.Name;ScopedEnterHarness.Enter(grid);
        if(mode=="ambiguous")
        {
            Need(h.Submitted.Length==0&&h.Get("_scopedCellBurst") is null,"ambiguous supplier reached the shared lane");
            h.FinishLinkedQuantityFixture();Console.WriteLine("PASS ambiguous name: no command or reservation.");return;
        }
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"actual native A supplier dispatched");
        var first=h.Submitted.Single();
        ScopedEnterHarness.Wait(()=>!GridEditInteraction.HasLayoutBlockingEdit(grid),"retire accepted A editor while SQL held");
        if(mode=="by-name")
        {
            Need(first.Adapter is SqlMaterialSupplierCreateCommand {IsKnownFirstMaterialRoot:false}&&
                first.Intent.Changes is [var named]&&named.Target.Id==a.PositionId&&named.Desired.MatchesNative("New unlisted supplier")&&
                h.Get("_scopedCellBurst") is null&&ScopedEnterHarness.Begin(grid,b,price) is null,"by-name creation borrowed known supplier lane");
            h.RejectNext();ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
            Need(h.Submitted.Length==1,"by-name refusal replayed or dispatched B");
            h.FinishLinkedQuantityFixture();Console.WriteLine("PASS new name stays standalone (no new admission).");return;
        }
        Need(first.Adapter is SqlMaterialSupplierCreateCommand {IsKnownFirstMaterialRoot:true} creation&&
            creation.MatchesFrozenIndependentFirstMaterial(identity,absences[a.PositionId])&&
            first.Intent.Changes is [var change]&&change.Target.Id==a.PositionId&&change.Target.Field=="material_supplier_creation"&&
            change.Expected.Value is null&&change.Desired.MatchesNative(choice.Id),"A was not exact known-directory native creation");
        Need(a.PendingSupplier==choice.Name&&b.PendingSupplier==""&&ReferenceEquals(a.Source,data.Positions[0])&&
            a.Source!.NativeProcurementId is null&&h.Get("_scopedWritePending") is true,"A optimistic paint was not exact or native identity was guessed");
        Console.WriteLine("PASS idle B and actual known supplier A; exact native vacant owner, submitted=1, generated procurement not guessed.");
        var burst=h.Get("_scopedCellBurst");
        if(burst is null)
        {
            // Keep the original RED diagnostic exact, including A's genuine
            // confirmed receipt and history, rather than failing on setup.
            Need(ScopedEnterHarness.Begin(grid,b,price) is null,"standalone A unexpectedly admitted B");
            h.AckKnownFirstSupplier(choice,137);ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
            OwnHistory(1);h.FinishLinkedQuantityFixture();
            throw new InvalidOperationException("RED 02.1: independent B blocked before A ACK (standalone A)");
        }
        Need(ScopedEnterHarness.Begin(grid,a,price) is null&&h.Submitted.Length==1,"same-RID retail borrowed vacant supplier lane");
        bool Ready()=>Call("MaterialsBurstScalarReady",b,"price",false) is true;
        Need(Ready(),"actual independent B scalar admission missing before mutation controls");
        void Refuse(string field,object? invalid)
        {
            var held=h.Get(field);h.Set(field,invalid);
            try{Need(!Ready(),"stale/wrong evidence allowed B: "+field);}
            finally{h.Set(field,held);}
            Need(Ready(),"restoring exact original failed: "+field);
        }
        Refuse("_scopedIdentityCursor",null);
        Refuse("_materialsFeedObserved",new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version+1,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId));
        Refuse("_scopedReadNonce",Guid.NewGuid().ToString("N"));
        Refuse("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,owner,identity.Rows.Values.Select(r=>
            r.Id==a.PositionId?r with {Catalog=V(99L)}:r)){EstimateCells=true});
        Refuse("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,owner with {ObjectId=obj+1},identity.Rows.Values){EstimateCells=true});
        Need(ReferenceEquals(burst,h.Get("_scopedCellBurst"))&&h.Submitted.Length==1,"negative probes changed queue ownership");
        Console.WriteLine("PASS same root, stale cursor/observed/nonce, different native catalog and owner refused.");

        if(mode=="missing")
        {
            // A deliberately incomplete transport ACK: no generated identity.
            // Never install a replacement receipt or an artificial lease.
            h.AckNext();ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
            Need(Call("ExactSoleKnownFirstSupplier",burst,"materials") is null&&
                ScopedEnterHarness.Begin(grid,b,price) is null&&h.Submitted.Length==1,"missing generated A receipt admitted B");
            h.FinishLinkedQuantityFixture();Console.WriteLine("PASS missing generated receipt does not admit B.");return;
        }
        CancellationTokenSource? heldRead=null;
        if(mode is "after" or "escape")
        {
            h.AckKnownFirstSupplier(choice,137);heldRead=h.HoldConfirmedReadback(first);
            var receipts=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
            var own=receipts.Single();
            Need(ReferenceEquals(own.Value.Adapter,first.Adapter)&&own.Value.Receipt.GeneratedIdentity is not null&&
                own.Value.Receipt.OperationId==first.Intent.OperationId,"held reader not based on actual generated A receipt");
            Need(receipts.Remove(own.Key),"actual A receipt missing");
            try{Need(ScopedEnterHarness.Begin(grid,b,price) is null&&!heldRead.IsCancellationRequested,"missing ledger receipt retired A reader");}
            finally{receipts.Add(own.Key,own.Value);}
            var other=SqlMaterialSupplierCreateCommand.Create(h.Nonce,absences[a.PositionId],choice,Guid.NewGuid(),h.Session);
            var artifact=other.EncodeProof(other.Intent,new(138,new DateTime(2026,1,1),"test",new SqlServerSuppliers.Identity(choice.Id,choice.Name)));
            var wrong=new SqlWriteReceipt(other.Intent,other.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=artifact};
            receipts[own.Key]=(own.Value.Adapter,wrong);
            try{Need(ScopedEnterHarness.Begin(grid,b,price) is null&&!heldRead.IsCancellationRequested,"other operation's generated receipt retired A reader");}
            finally{receipts[own.Key]=own.Value;}
            Need(h.Submitted.Length==1&&ReferenceEquals(h.Get("_reloadCancellation"),heldRead)&&ReferenceEquals(h.Get("_scopedCellBurst"),burst),"receipt negative probes changed ownership");
        }
        var next=ScopedEnterHarness.Begin(grid,b,price)??throw new InvalidOperationException("Independent B editor refused in "+mode);
        if(heldRead is not null)
        {
            Need(heldRead.IsCancellationRequested&&!ReferenceEquals(h.Get("_reloadCancellation"),heldRead),"valid B failed to retire only the exact A reader");
            h.FinishObsoleteRead(heldRead);
        }
        next.Text="11";
        if(mode=="escape")
        {
            Need(grid.CancelEdit(DataGridEditingUnit.Cell)&&grid.CancelEdit(DataGridEditingUnit.Row)&&!GridEditInteraction.HasLayoutBlockingEdit(grid),"Escape did not discard B draft");
            ((EstimateRefreshScheduler)h.Get("_reloadTimer")!).Stop();
            OwnHistory(1);
            Need(h.Submitted.Length==1&&Call("ExactSoleKnownFirstSupplier",burst,"materials") is not null,"Escape lost A's original receipt or submitted B");
            _=h.HoldConfirmedReadback(first);
            h.FinishLinkedQuantityFixture();Console.WriteLine("PASS Escape B retains and rearms real A reader/receipt/Undo.");return;
        }
        ScopedEnterHarness.Enter(grid);
        ScopedEnterHarness.Wait(()=>b.PendingAmountText==Money.Format(22)&&panel.MatTileRevValue.Text==Money.Format(42),"B visible price and sum before its ACK");
        Need(a.PendingAmountText==Money.Format(20)&&b.PendingSupplier==""&&ReferenceEquals(a.Source,data.Positions[0])&&
            ReferenceEquals(b.Source,data.Positions[1])&&a.Source!.NativeProcurementId is null,
            "B changed A or guessed a native procurement identity");
        Need(ReferenceEquals(burst,h.Get("_scopedCellBurst")),"B created another FIFO");
        var accepted=(System.Collections.ICollection)burst.GetType().GetProperty("Accepted",flags)!.GetValue(burst)!;
        Need(accepted.Count==2,"B had no actual admitted FIFO slot");
        if(heldRead is null)Need(h.Submitted.Length==1,"B dispatched before A generated receipt");
        if(mode is "reject" or "unknown")
        {
            h.RejectNext(mode=="unknown");ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
            var ledger=(CellEditRecoveryLedger)h.Get("_cellRecovery")!;
            var failures=ledger.Snapshot();
            Need(failures.Count(f=>f.Edit.PositionIds.SequenceEqual([b.PositionId])&&f.Edit.Field=="price"&&f.Edit.Input=="11"&&!f.UnknownCommit)==1&&
                h.Submitted.Length==1&&h.Get("_serverConflict") is true&&
                ((List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!).Count==0&&
                b.PendingAmountText==Money.Format(20)&&panel.MatTileRevValue.Text!=Money.Format(42),"failed A dispatched/replayed B, fabricated Undo or kept guessed B totals");
            Need(mode=="unknown"?h.Get("_scopedUnresolved") is not null:failures.Any(f=>f.Edit.PositionIds.SequenceEqual([a.PositionId])&&!f.UnknownCommit),
                "A's terminal outcome was misclassified");
            h.FinishLinkedQuantityFixture();Console.WriteLine("PASS "+mode+" A: never dispatched B, B retained as known-unsent, no fictitious Undo.");return;
        }
        if(heldRead is null)h.AckKnownFirstSupplier(choice,137);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"B dispatched only after generated A ACK");
        var second=h.Submitted[1];
        Need(second.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true}&&
            !first.DomainScope.ConflictsWith(second.DomainScope)&&second.Intent.ClientSessionId==h.Session&&
            second.Intent.Changes.Any(c=>c.Target.Id==b.PositionId&&c.Target.Field=="price"&&c.Expected.MatchesNative(10d)&&c.Desired.MatchesNative(11d))&&
            second.Intent.Changes.All(c=>c.Target.Id==b.PositionId),"B did not retain its exact independent native command/scope");
        h.AckNext();ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
        var terminalHistory=OwnHistory(2);
        var capture=Call("CaptureCellReadback");
        Need(capture is not null&&capture.GetType().GetProperty("Writes",flags)!.GetValue(capture) is ValueTuple<ISqlWriteAdapter,SqlWriteReceipt>[] writes&&
            writes.Length==2&&writes.Zip(terminalHistory).All(p=>ReferenceEquals(p.First.Item1,p.Second.Command.Adapter)&&ReferenceEquals(p.First.Item2,p.Second.Result.Receipt)),
            "terminal readback did not freeze exact A and B native receipts");
        Console.WriteLine("PASS "+mode+" A/B: same FIFO, B 22 / total 42 before ACK, disjoint typed scopes, actual receipt readback shape and own Undo.");
        h.FinishLinkedQuantityFixture();

        List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> OwnHistory(int count)
        {
            var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
            Need(history.Count==count&&ReferenceEquals(history[0].Command,first)&&
                history[0].Result.Receipt is {GeneratedIdentity:{}} receipt&&receipt.OperationId==first.Intent.OperationId&&
                receipt.ClientSessionId==h.Session&&receipt.RequestFingerprint==first.Intent.RequestFingerprint,"actual generated A receipt/own Undo absent");
            var typed=(SqlMaterialSupplierCreateCommand)first.Adapter;
            var nativeProof=typed.DecodeProof(history[0].Result.Receipt!.GeneratedIdentity!,new(first.Intent));
            Need(nativeProof.Id==137&&nativeProof.Supplier.Id==choice.Id&&nativeProof.Supplier.Name==choice.Name,"native generated supplier proof mismatch");
            var inverse=typed.CreateInverse(h.Session,history[0].Result,Guid.NewGuid());
            Need(inverse.Intent.Changes is [var reverse]&&reverse.Target==first.Intent.Changes[0].Target&&
                reverse.Expected.MatchesNative(choice.Id)&&reverse.Desired.Value is null,"own supplier inverse did not target exact A");
            if(count==2)Need(ReferenceEquals(history[1].Command,h.Submitted[1])&&
                history[1].Result.Receipt is {} own&&SqlWriteReceipt.IsConfirmed(h.Session,history[1].Command.Intent,history[1].Result),"B own native receipt missing");
            return history;
        }
    }

    internal static void RunWarmMaterialNoteKpSaleReturn()
    {
        Scenario(false,materialNoteKpSale:true);
        Scenario(true,materialNoteKpSale:true);
        Scenario(true,materialNoteKpSale:true,firstUnknown:true);
        Scenario(true,materialNoteKpSale:true,rejectMiddle:true);
    }

    internal static void RunWarmFourDistinctNumbers()
    {
        Scenario(false,4,saleFirst:true,distinctSaleQuantity:true);
        Scenario(true,4,saleFirst:true,distinctSaleQuantity:true);
        Scenario(true,4,saleFirst:true,distinctSaleQuantity:true,rejectMiddle:true);
    }

    internal static void RunWarmKpSaleMaterialQty()
    {
        Scenario(false,saleFirst:true,distinctSaleQuantity:true);
        Scenario(true,saleFirst:true,distinctSaleQuantity:true);
        Scenario(true,saleFirst:true,distinctSaleQuantity:true,firstUnknown:true);
    }

    internal static void RunWarmQtyKpSale()
    {
        Scenario(false,reverse:true,quantityFirst:true,distinctQuantitySale:true);
        Scenario(true,reverse:true,quantityFirst:true,distinctQuantitySale:true);
        Scenario(true,reverse:true,quantityFirst:true,distinctQuantitySale:true,firstUnknown:true);
    }

    internal static void CheckWaitingInput() => Scenario(null,waitingText:true);


    // #809: one actual direct child editor and the same complete native family
    // retained in both read checkpoints. The real FIFO is held at its transport;
    // a forecast is never a successful SQL receipt, readback or Undo.
    private static void RunComponentContractPreview(bool unknown,bool siblings=false,bool secondSibling=false)
    {
        const int contract=41,obj=14,system=7,parentId=1;
        int childId=secondSibling?3:2,otherSibling=secondSibling?2:3;
        string scenario=siblings?"#815":"#809";
        const decimal oldQty=2m,newQty=5.555m,childPlan=2.755m;
        bool vatTop=!unknown,roundRows=!unknown;
        string mode=unknown?"pos":"percent";
        using var settings=new DataTable();
        settings.Columns.Add("key");settings.Columns.Add("rules");
        settings.Rows.Add("kp",roundRows?"""{"round_rows":true,"vat_top":true}""":"{}");
        using var ruleReader=settings.CreateDataReader();
        var rules=TagRules.Read(ruleReader);
        var terms=new TotalsContract(contract,"kp","kp",22m,mode,0m,9.125m,4.5m,7.25m,2.5m);
        TotalsSystem[] systems=[new(system,0m)];
        EstimateRow Row(int id,string name,int? parent,decimal qty,decimal price,decimal plan,decimal work) =>
            new EstimateRow(RowKind.Position,parent.HasValue?2:1,id,id,parent.HasValue,id.ToString(),name,"u",qty,price,
                Money.Round2(qty*price),plan,false,"") {SystemId=system,ParentPositionId=parent,WorkPrice=work}
            .CaptureNativeSaleInputs(Totals.NativeClientValues.Read((double)qty,(double)price,(double)work));
        EstimateRow[] rows=[Row(parentId,"Parent family",null,3m,27.015m,7.125m,1.375m),
            Row(childId,secondSibling?"Component beta":"Component alpha",parentId,oldQty,77m,childPlan,40m),
            Row(3,"Other root",null,4m,11.015m,3.5m,.375m)];
        if(siblings)rows=[rows[0],rows[1],Row(otherSibling,secondSibling?"Component alpha":"Component beta",parentId,4m,80.015m,9.5m,51m),
            Row(4,"Hidden sibling",parentId,6m,70.015m,1.255m,50m),
            Row(5,"Other root",null,4m,11.015m,3.5m,.375m)];
        ContractTotals Canonical(IEnumerable<EstimateRow> r)=>Totals.CalculateOne(rules,terms,systems,
            r.Select(p=>new TotalsPosition(p.SystemId,p.Qty,p.Price,p.WorkPrice!.Value,p.OutOfKp,p.IsSub)).ToArray(),rows.Length);
        var before=Canonical(rows);
        var after=Canonical(rows.Select(r=>r.Id==childId?r with {Qty=newQty}:r));
        var section=new EstimateRow(RowKind.System,0,0,0,false,"","System","",0,0,before.Materials,null,false,""){SystemId=system};
        var doc=new EstimateDocument(contract,"Test","KP","","","kp",terms.VatRate,vatTop,false,"",1,rows.Length,
            [section,..rows],rows,before)
        {
            RoundRows=roundRows,RowRounding=rules.RowRounding("kp"),SmrMode=mode,SmrPercent=terms.SmrPercent,
            Statistics=new(before.Materials,before.Smr,0m),
            NativeSectionOrders=new Dictionary<int,int?>{[system]=0},
            NativeSectionSources=new Dictionary<int,long?>{[system]=null},
            NativePositionOrders=rows.Select((r,index)=>(r,index)).ToDictionary(x=>x.r.Id,x=>(system,x.r.ParentPositionId,(int?)x.index,(long?)null,(bool?)false))
        };
        // Decode exact FLOAT/NULL operands, including the child's real parent,
        // with the same mapper used by the native Materials reader.
        CostMaterialsPosition Native(EstimateRow row)
        {
            using var table=new DataTable();
            for(int i=0;i<15;i++)table.Columns.Add("c"+i,typeof(object));
            table.Rows.Add((long)row.Id,(long)system,(object?)(long?)row.ParentPositionId??DBNull.Value,row.Name,row.Unit,
                (double)row.Qty,(double)row.Price,(double)row.PurchasePrice!.Value,DBNull.Value,"","","","",DBNull.Value,DBNull.Value);
            using var reader=table.CreateDataReader();
            if(!reader.Read())throw new InvalidOperationException("#809 missing native row");
            return SqlServerCostSummary.ReadMaterialsPosition(reader,new(0,1,2,3,4,5,6,7,8,9,10,11,12,13,14),true);
        }
        var original=rows.Select(Native).ToArray();
        const decimal transportCost=2.25m;
        var data=new CostMaterialsData([(system,"System",false,null)],original,terms.Transport,transportCost,false)
            {NativeRowRounding=new("kp",rules.RowRounding("kp"))};
        var changed=original.Select(r=>r.Id==childId?r with {Qty=newQty}:r).ToArray();
        var beforeSystem=MaterialsTileTotals.Count(original);var afterSystem=MaterialsTileTotals.Count(changed);
        var beforeTiles=MaterialsTileTotals.IncludeTransport(beforeSystem,data.TransportAmount,data.TransportCost);
        var afterTiles=MaterialsTileTotals.IncludeTransport(afterSystem,data.TransportAmount,data.TransportCost);
        var totals=SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,after.Materials,after.Smr),
            after,0,vatTop,false,false,0,terms.Pnr,transportCost,terms.Transport,0,0,0);
        string Margin((decimal Rev,decimal Cost,decimal Cov) t)=>
            $"{Money.Format(t.Cov-t.Cost)}  ·  {((t.Cov-t.Cost)/t.Cov*100m).ToString("0.0",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))}%";
        void Need(bool b,string why)
        {if(!b)throw new InvalidOperationException(scenario+" "+mode+"/"+(unknown?"unknown":"reject")+": "+why);}
        Need(before==after&&afterTiles.Rev==beforeTiles.Rev&&afterTiles.Cov==beforeTiles.Cov&&
            afterTiles.Cost-beforeTiles.Cost==(newQty-oldQty)*childPlan&&afterTiles.Cost!=beforeTiles.Cost&&
            Margin(beforeTiles)!=Margin(afterTiles)&&after.Smr>0&&after.Vat>0&&after.DiscountAmount>0&&
            totals.Total==before.Total&&totals.Vat==SqlServerCostTotals.DisplayVat(before,vatTop)&&
            totals.DiscountPercent==before.DiscountPercent&&totals.Lines.Single(l=>l.Key=="smr").Sell==before.Smr&&
            totals.Lines.Single(l=>l.Key=="mat").Sell==before.Materials&&totals.Lines.Single(l=>l.Key=="trans").Sell==before.Transport,
            "nontrivial complete canonical contract/cost/margin fixture was not exact");
        var family=SqlServerCostSummary.ReadOrdinaryMaterialFamilies(doc,data,new HashSet<long>{parentId},default);
        Need(family is not null&&family.Keys.Order().SequenceEqual(siblings?[1L,2L,3L,4L]:[1L,2L])&&
            (!siblings || ReferenceEquals(family[otherSibling],original[2])&&ReferenceEquals(family[4],original[3]))&&
            ReferenceEquals(family[parentId],original[0])&&ReferenceEquals(family[childId],original[1])&&data.MatchesRowRounding(doc),
            "complete ordinary singleton family/checkpoint does not match");
        using var h=new ScopedEnterHarness(doc);
        // Distinct completed native checkpoints, same generation/version.
        var matCursor=new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
        var observed=new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
        Need(!ReferenceEquals(matCursor,h.Cursor)&&!ReferenceEquals(observed,matCursor)&&
            matCursor.IsSameCompletedCheckpoint(h.Cursor)&&observed.IsSameCompletedCheckpoint(matCursor),
            "parent and Materials do not own separately captured matching complete checkpoints");
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Call(string method,params object?[] args)=>typeof(EstimateView).GetMethod(method,flags)!.Invoke(h.Page,args);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var owner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var identity=new SqlEstimateIdentityOriginal(h.Nonce,owner,rows.Select(r=>new SqlEstimateIdentityOriginal.Row(
            r.Id,system,r.ParentPositionId,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V((double)r.Qty),V(null),V(null),V(null))))
            {EstimateCells=true};
        // The Estimate numeric map normally has no component quantity. The
        // Materials reader captures that exact typed child key and parent.
        var kpNumbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in rows.Where(r=>!r.IsSub))
            foreach(var (field,value) in new (string,double?)[]{("price",(double)row.Price),("qty",(double)row.Qty),
                ("purchase_price",(double)row.PurchasePrice!.Value),("work_price",(double)row.WorkPrice!.Value),("area_manual",null)})
                kpNumbers.Add((row.Id,field),ScopedEnterHarness.Number(h.Cursor,contract,obj,row,field,value,form:"kp"));
        var matNumbers=new Dictionary<(long,string),SqlScopedNumericCell>(kpNumbers);
        foreach(var child in rows.Where(r=>r.IsSub))
        {
            using var native=new DataTable();
            object[] values=[h.Cursor.ProtocolEpoch,(long)system,(long)obj,child.Name,child.Unit,(long)child.Id+100,
                "","Test","System","kp",(long)child.ParentPositionId!.Value];
            foreach(var value in values)native.Columns.Add("c"+native.Columns.Count,value.GetType());
            native.Rows.Add(values);using var rdr=native.CreateDataReader();
            Need(rdr.Read(),"native component cell absent");
            var key=new SqlNoteWriteBaseline(rdr,contract,child.Id,true,parentOrdinal:10,componentNumeric:true);
            matNumbers.Add((child.Id,"qty"),new(key,SqlPositionNumericField.Quantity,V((double)child.Qty),V(null)));
        }
        Need(matNumbers[(childId,"qty")].Identity is {ComponentNumeric:true,ParentId:parentId,StageSourceId:null}&&
            identity.HasChildren(parentId)&&!identity.HasChildren(childId)&&!kpNumbers.ContainsKey((childId,"qty")),
            "native typed component owner was not retained separately");
        var factory=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(flags).Single(c=>c.GetParameters().Length==3);
        object Cells(Dictionary<(long,string),SqlScopedNumericCell> numbers)=>factory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),
                numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        Call("InitializeScopedEstimateFeed");
        ((System.Windows.Threading.DispatcherTimer)h.Get("_scopedEstimatePollTimer")!).Stop();
        h.Set("_scopedEstimatePollTimer",null);
        Call("EnsureMaterialsView");
        h.Set("_estimate",null);((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
        var panel=(EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child;
        var grid=panel.MaterialsGrid;h.WaitMountedCostGrid(grid);h.Set("_estimate",doc);
        h.Set("_scopedEstimateIdentity",identity);h.Set("_scopedStructureIdentity",owner);h.Set("_scopedIdentityCursor",h.Cursor);
        h.Set("_scopedCells",Cells(kpNumbers));h.Set("_scopedMaterialsCells",Cells(matNumbers));
        h.Set("_scopedMaterialsCursor",matCursor);h.Set("_materialsFeedBasis",matCursor);h.Set("_materialsFeedObserved",observed);
        h.Set("_materialsFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_materialsRevision",h.Get("_serverRevision"));
        h.Set("_materialsMode","kp");h.Set("_materialsData",data);
        Call("MaterialsPrepareCache");Call("MaterialsRebuild",false,false);
        h.Window.Activate();h.Window.UpdateLayout();
        if(siblings)
        {
            panel.MaterialsSearch.Text="Component";
            ScopedEnterHarness.Wait(()=>!grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.PositionId==4)&&
                grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.PositionId==2)&&
                grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.PositionId==3)&&
                h.Get("_materialsSearchDirty") is false,"#815 real search hid sibling #4 while keeping two editors");
        }
        var parent=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==parentId&&!r.IsSystemHeader);
        var childRow=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==childId&&!r.IsSystemHeader);
        var header=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.IsSystemHeader&&r.SystemId==system);
        bool Header((decimal Rev,decimal Cost,decimal Cov,int Missing,int NoPrice) counts)=>
            header.PendingAmountText==Money.Format(counts.Rev)&&header.PendingPurchaseAmount==Money.Format(Money.Round2(counts.Cost))&&
            header.PendingMarginText==Money.Format(Money.Round2(counts.Cov-counts.Cost));
        var source=grid.ItemsSource;var label=panel.MatContractPreview;
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        var ownParentAmount=parent.PendingAmountText;var ownParentPurchase=parent.PendingPurchaseAmount;
        var ownParentMargin=parent.PendingMarginText;var oldChildCost=childRow.PendingPurchaseAmount;
        bool Original()=>ReferenceEquals(h.Get("_estimate"),doc)&&ReferenceEquals(h.Get("_materialsData"),data)&&
            ReferenceEquals(data.Positions,original)&&ReferenceEquals(parent.Source,original[0])&&ReferenceEquals(childRow.Source,original[1])&&
            doc.Totals==before&&rows[1].Qty==oldQty&&original[1].Qty==oldQty&&
            rows[0].Qty==3m&&original[0].Qty==3m&&matNumbers[(childId,"qty")].Value.MatchesNative((double)oldQty)&&history.Count==0;
        bool ConfirmedQty()=>childRow.QtyText==NumberText.QtyText(oldQty)&&
            childRow.QtyRaw==oldQty.ToString("0.############################",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        bool MoneyBaseline()=>childRow.PendingPurchaseAmount==oldChildCost&&
            parent.PendingAmountText==ownParentAmount&&parent.PendingPurchaseAmount==ownParentPurchase&&
            parent.PendingMarginText==ownParentMargin&&Header(beforeSystem)&&panel.MatTileRevValue.Text==Money.Format(beforeTiles.Rev)&&
            panel.MatTileCostValue.Text==Money.Format(beforeTiles.Cost)&&panel.MatTileMarginValue.Text==Margin(beforeTiles)&&
            label.Visibility==Visibility.Collapsed&&string.IsNullOrEmpty(label.Text)&&label.ToolTip is null;
        bool Baseline()=>ConfirmedQty()&&childRow.PreviewQtyText==NumberText.QtyText(oldQty)&&MoneyBaseline();
        bool ComponentGate()=>Call("MaterialsComponentBurstReady",childRow) is true;
        Need(grid.IsVisible&&h.Get("_visibleEstimateMode") is "materials"&&
            childRow.IsSub&&!childRow.HasChildren&&!childRow.IsGroup&&parent.HasChildren&&ReferenceEquals(childRow.Parent,parent)&&
            Original()&&Baseline()&&ComponentGate(),"actual mounted singleton component and exact checkpoint gate missing");
        // That stronger forecast admission does not treat a later observed
        // checkpoint as a same-checkpoint proof (an unsubmitted CAS editor can
        // have a separate policy).
        h.Set("_materialsFeedObserved",new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version+1,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId));
        try {Need(!ComponentGate()&&Baseline()&&h.Submitted.Length==0,"different checkpoint lent the component forecast");}
        finally {h.Set("_materialsFeedObserved",observed);}
        Need(ComponentGate(),"exact checkpoint did not recover its actual component gate");
        var column=grid.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="qty");
        var editor=ScopedEnterHarness.Begin(grid,childRow,column)??throw new InvalidOperationException("#809 actual child quantity editor refused");
        editor.Text="5.555";ScopedEnterHarness.Enter(grid);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"#809 real child writer held");
        var cmd=h.Submitted.Single();
        Need(cmd.Adapter is SqlPurchasePriceKeyCommand number&&ReferenceEquals(number.Intent,cmd.Intent)&&
            SqlServerCostSummary.LiteralMaterialComponent(number)==(childId,parentId)&&
            SqlServerCostSummary.MatchesComponentSnapshot(cmd,original[1])&&cmd.Intent.AtomicGroupId is null&&
            cmd.Intent.ProtocolEpoch==h.Cursor.ProtocolEpoch&&cmd.Intent.ClientSessionId==h.Session&&
            cmd.Intent.Changes.Count==2&&cmd.Intent.Changes.All(c=>c.Target.Id==childId)&&
            cmd.Intent.Changes.Single(c=>c.Target.Field=="qty") is { } qty&&qty.Expected.MatchesNative((double)oldQty)&&qty.Desired.MatchesNative((double)newQty)&&
            cmd.Intent.Changes.Single(c=>c.Target.Field=="formula_qty") is { } formula&&formula.Expected.Value is null&&formula.Desired.Value is null,
            "not the exact sole native child qty/formula CAS and parent witness");
        var text=$"К оплате без изменения: {Money.Format(totals.Total)} ₽ · предварительно";
        var vat=vatTop?"НДС сверху":"в том числе НДС";
        var tip=$"{text}\nДо сверки с SQL Server: СМР {Money.Format(after.Smr)} ₽, {vat} {Money.Format(after.Vat)} ₽, скидка {Money.Format(after.DiscountAmount)} ₽.";
        bool Pending()=>label.Visibility==Visibility.Visible&&label.Text==text&&Equals(label.ToolTip,tip)&&
            childRow.PreviewQtyText==NumberText.QtyText(newQty)&&childRow.PendingPurchaseAmount==Money.Format(newQty*childPlan)&&
            parent.PendingAmountText==ownParentAmount&&parent.PendingPurchaseAmount==ownParentPurchase&&
            parent.PendingMarginText==ownParentMargin&&Header(afterSystem)&&panel.MatTileRevValue.Text==Money.Format(afterTiles.Rev)&&
            panel.MatTileCostValue.Text==Money.Format(afterTiles.Cost)&&panel.MatTileMarginValue.Text==Margin(afterTiles);
        ScopedEnterHarness.Wait(Pending,"#809 actual worker child qty, purchase, margin and unchanged contractual payable");
        if(siblings)
        {
            var sibling=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==otherSibling);
            var priorSiblingCost=sibling.PendingPurchaseAmount;
            Need(Call("MaterialsComponentBurstReady",sibling) is false&&
                ScopedEnterHarness.Begin(grid,sibling,column) is null&&h.Submitted.Length==1,
                "#815 existing guard must refuse another child of the same parent while its sibling is held");
            Need(sibling.PreviewQtyText==NumberText.QtyText(4m)&&
                !grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.PositionId==4)&&
                ReferenceEquals(data.Positions,original)&&original[2].Qty==4m&&original[3].Qty==6m&&
                original[3].Plan==1.255m&&Original()&&Pending(),
                "#815 visible sibling refusal/hidden family or exact pending money changed");
            Console.WriteLine($"PASS #815 SIBLINGS_PRE_ACK edited={childId} family=4 visible_children=2 hidden_id=4 held_other_guard=true payable={totals.Total:F2} cost={beforeTiles.Cost:F2}->{afterTiles.Cost:F2} hidden_plan=1.255 subtotal_exact=true raw_owner=true no_receipt=true");
            h.RejectNext(false);
            ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false&&Baseline()&&
                sibling.PreviewQtyText==NumberText.QtyText(4m)&&sibling.PendingPurchaseAmount==priorSiblingCost,
                "#815 refusal withdraws forecast and restores the complete family");
            Need(Original()&&h.Submitted.Length==1&&h.Get("_serverConflict") is true&&
                ((System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!).Count==0,
                "#815 refusal invented or replayed a receipt");
            Console.WriteLine($"PASS #815 SIBLINGS_TERMINAL edited={childId} restored=true hidden_retained=true no_receipt=true no_undo=true no_replay=true sql=NONE");
            h.FinishLinkedQuantityFixture();
            return;
        }
        Need(Original()&&ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(h.Get("_scopedCursor"),h.Cursor)&&
            ReferenceEquals(h.Get("_scopedMaterialsCursor"),matCursor)&&ReferenceEquals(h.Get("_materialsFeedBasis"),matCursor)&&
            ReferenceEquals(h.Get("_materialsFeedObserved"),observed)&&h.Submitted.Length==1&&h.Get("_scopedWritePending") is true,
            "forecast replaced confirmed DTO/owner/Undo or completed held writer");
        Console.WriteLine($"PASS #809 COMPONENT_PRE_ACK mode={mode} vatTop={vatTop} child={childId} parent={parentId} family=2 qty={oldQty}->{newQty} cost={beforeTiles.Cost:F2}->{afterTiles.Cost:F2} margin={beforeTiles.Cov-beforeTiles.Cost:F2}->{afterTiles.Cov-afterTiles.Cost:F2} payable_unchanged={totals.Total:F2} smr={after.Smr:F2} vat={after.Vat:F2} discount={after.DiscountAmount:F2} system_header_exact=true margin_percent_exact=true two_completed_checkpoints=true checkpoint_refused=true submitted=1 no_receipt=true");
        // The product keeps the exact uncertain raw edit for recovery rather
        // than falsely calling it rejected or exposing its forecast. Observe
        // the actual owned slot/token without altering either.
        var quantitySlots=(System.Runtime.CompilerServices.ConditionalWeakTable<object,PendingCellDisplay>)
            typeof(EstimateView).GetField("QuantityPreviews",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        Need(quantitySlots.TryGetValue(childRow,out var heldSlot)&&heldSlot.Current is not null&&heldSlot.HasForecast&&
            heldSlot.Text==NumberText.QtyText(newQty),"actual pending raw quantity slot/token missing");
        var heldToken=heldSlot!.Current;
        bool UncertainQty()=>quantitySlots.TryGetValue(childRow,out var slot)&&ReferenceEquals(slot,heldSlot)&&
            ReferenceEquals(slot.Current,heldToken)&&slot.Text==NumberText.QtyText(newQty)&&
            childRow.PreviewQtyText==NumberText.QtyText(newQty)&&!slot.HasForecast&&slot.ForecastText is null&&
            slot.Status=="Исход неизвестен"&&ConfirmedQty();
        bool UnresolvedOwner()=>h.Get("_scopedUnresolved") is { } unresolved&&
            ReferenceEquals(unresolved.GetType().GetProperty("Command",flags)?.GetValue(unresolved)??
                unresolved.GetType().GetField("Command",flags)?.GetValue(unresolved),cmd);
        h.RejectNext(unknown);
        ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"#809 actual terminal collector");
        bool Terminal()=>unknown?UncertainQty()&&MoneyBaseline()&&UnresolvedOwner():Baseline();
        var terminalDeadline=System.Diagnostics.Stopwatch.StartNew();
        Program.PumpUntil(()=>Terminal()||terminalDeadline.Elapsed>=TimeSpan.FromSeconds(8),"#809 terminal real UI witnesses");
        Console.WriteLine($"#809_TERMINAL_DETAIL unknown={unknown} confirmed_qty={ConfirmedQty()} displayed_qty={childRow.PreviewQtyText} raw_slot_uncertain={UncertainQty()} unresolved_same_command={UnresolvedOwner()} child_cost={childRow.PendingPurchaseAmount==oldChildCost} parent_sale={parent.PendingAmountText==ownParentAmount} parent_cost={parent.PendingPurchaseAmount==ownParentPurchase} parent_margin={parent.PendingMarginText==ownParentMargin} system={Header(beforeSystem)} tile_sale={panel.MatTileRevValue.Text==Money.Format(beforeTiles.Rev)} tile_cost={panel.MatTileCostValue.Text==Money.Format(beforeTiles.Cost)} tile_margin={panel.MatTileMarginValue.Text==Margin(beforeTiles)} label_hidden={label.Visibility==Visibility.Collapsed} label_empty={string.IsNullOrEmpty(label.Text)} tooltip_cleared={label.ToolTip is null}");
        Need(Terminal(),"actual terminal failed to restore money/confirmed qty or preserve its exact uncertain raw token");
        Need(Original()&&h.Submitted.Length==1&&h.Get("_serverConflict") is true&&
            h.Get("_scopedCellReadbacks") is System.Collections.IDictionary proofs&&proofs.Count==0&&
            (!unknown||UnresolvedOwner()),
            "refused/unknown component invented a readback, Undo, replay or confirmed value");
        Console.WriteLine($"PASS #809 COMPONENT_TERMINAL unknown={unknown} money_restored=true confirmed_qty_unchanged=true raw_uncertain_retained={unknown} no_receipt=true no_undo=true no_replay=true sql=NONE");
        h.FinishLinkedQuantityFixture();
    }

    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_MATERIALS_COMPONENT_CONTRACT") == "siblings")
        {
            RunComponentContractPreview(false,siblings:true);
            RunComponentContractPreview(false,siblings:true,secondSibling:true);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_MATERIALS_COMPONENT_CONTRACT") == "single")
        {
            RunComponentContractPreview(false);
            RunComponentContractPreview(true);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_990_WARM_REGROUP") == "1")
        {
            MaterialsWarmRegroupMountedChecks.Run();
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_A1301_COLD_FILTER") == "1")
        {
            MaterialsColdFilterAcceptanceChecks.Run();
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_CTX026_MENU_MATRIX") == "1")
        {
            MaterialsViewMenuChecks.Run();
            return;
        }
        if(Environment.GetEnvironmentVariable("GMC_MATERIALS_INLINE_FIRST_SUPPLIER") is { } supplierMode &&
            supplierMode is ("1" or "before" or "after" or "escape" or "reject" or "unknown" or "missing" or "by-name" or "ambiguous"))
        {
            InlineKnownFirstSupplierPrice(supplierMode=="1"?"before":supplierMode);
            return;
        }
        if(Environment.GetEnvironmentVariable("GMC_MATERIALS_KP_THIRD_NOTE") is {} joinedNotes && joinedNotes is
            ("1" or "pair" or "reject-b" or "unknown-b" or "reject-c" or "series" or "series-reject-b" or "series-unknown-b" or "series-reject-d"))
        {
            Scenario(false,count:joinedNotes.StartsWith("series",StringComparison.Ordinal)?10:2,materialNoteKpSale:true,joinedReverseNotes:true);
            return;
        }
        if(Environment.GetEnvironmentVariable("GMC_MATERIALS_GROUP_CONTRACT") is {} contractCase &&
           contractCase is ("reject" or "unknown" or "leave"))
        {
            Scenario(null,sameGroupRead:true,planWork:true,groupContractCase:contractCase);
            return;
        }
        if(Environment.GetEnvironmentVariable("GMC_MATERIALS_SAME_GROUP_OWN_READ") is "1" or "company-suppliers")
        {
            Scenario(null,sameGroupRead:true,sameGroupCompany:Environment.GetEnvironmentVariable("GMC_MATERIALS_SAME_GROUP_OWN_READ")=="company-suppliers");
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_MATERIALS_RETURN_SCALAR") is { } scalar && scalar is ("qty" or "price" or "pending-qty" or "pending-price" or "unknown-price" or
            "next-price" or "next-qty" or "next-qty-price" or "next-qty-qty" or "escape-price" or "escape-qty" or "unknown-next-price" or "next-stale-price"))
        {
            Scenario(null,discardDraft:true,returnedScalar:scalar);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK") == "1")
        {
            Scenario(null,discardDraft:true);
            return;
        }
        RunWarmMaterialNoteKpSaleReturn();
        RunWarmKpSaleMaterialQty();
        RunWarmFourDistinctNumbers();
        RunWarmQtyKpSale();
        Scenario(null,discardDraft:true);
        Scenario(null,failedDraft:true); Scenario(null,failedDraft:true,draftUnknown:true);
        Scenario(null,precise:"qty"); Scenario(null,precise:"price"); Scenario(null); Scenario(false); Scenario(true); Scenario(false,3);
        Scenario(false,9); Scenario(true,9); Scenario(true,9,rejectMiddle:true);
        Scenario(false,2,resume:true); Scenario(false,9,resume:true); Scenario(true,9,resume:true);
        Scenario(false,3,mixedAfter:1); Scenario(true,3,mixedAfter:1); Scenario(true,9,rejectMiddle:true,mixedAfter:2);
        Scenario(false,reverse:true); Scenario(true,reverse:true);
        Scenario(false,reverse:true,returnToMaterials:true);
        Scenario(true,reverse:true,returnToMaterials:true,returnBeforeLocal:true);
        Scenario(false,3,returnToKp:true); Scenario(true,9,returnToKp:true);
        Scenario(false,sameRoot:true); Scenario(true,sameRoot:true);
        Scenario(false,reverse:true,sameRoot:true); Scenario(true,reverse:true,sameRoot:true);
        Scenario(false,reverse:true,quantityFirst:true); Scenario(true,reverse:true,quantityFirst:true);
        Scenario(false,saleFirst:true); Scenario(true,saleFirst:true);
        Scenario(false,sameRoot:true,returnToKp:true); Scenario(false,saleFirst:true,returnToKp:true);
        Scenario(false,reverse:true,sameRoot:true,returnToMaterials:true);
        Scenario(true,reverse:true,quantityFirst:true,returnToMaterials:true);
        Scenario(false,reverse:true,sameRoot:true,returnToMaterials:true,returnBeforeLocal:true);
        Scenario(true,reverse:true,quantityFirst:true,returnToMaterials:true,returnBeforeLocal:true);
        Scenario(true,reverse:true,quantityFirst:true,returnToMaterials:true,returnBeforeLocal:true,firstUnknown:true);
        Scenario(false,sameRoot:true,returnToKp:true,returnBeforeLocal:true);
        Scenario(true,saleFirst:true,returnToKp:true,returnBeforeLocal:true);
        Scenario(true,sameRoot:true,returnToKp:true,returnBeforeLocal:true,firstUnknown:true);
        Scenario(false,sameRoot:true,thirdSummary:true);
        Scenario(true,saleFirst:true,thirdSummary:true,returnBeforeLocal:true);
        Scenario(true,sameRoot:true,thirdSummary:true,thirdConflict:true);
        Scenario(false,reverse:true,sameRoot:true,thirdSummary:true);
        Scenario(true,reverse:true,quantityFirst:true,thirdSummary:true,returnBeforeLocal:true);
        Scenario(true,reverse:true,sameRoot:true,thirdSummary:true,thirdConflict:true);
        Scenario(false,sameRoot:true,thirdInput:true);
        Scenario(false,saleFirst:true,thirdInput:true,thirdPrepared:true);
        Scenario(true,sameRoot:true,thirdInput:true,thirdFault:1);
        Scenario(true,saleFirst:true,thirdInput:true,thirdFault:2);
        Scenario(false,sameRoot:true,thirdInput:true,thirdQty:true,fourthInput:true);
        Scenario(false,saleFirst:true,thirdInput:true,thirdQty:true,fourthInput:true,thirdPrepared:true);
        Scenario(true,sameRoot:true,thirdInput:true,thirdQty:true,thirdFault:1);
        Scenario(true,saleFirst:true,thirdInput:true,thirdQty:true,thirdFault:2);
        Scenario(true,sameRoot:true,thirdInput:true,thirdQty:true,fourthInput:true,thirdFault:3);
        Scenario(true,saleFirst:true,thirdInput:true,thirdQty:true,fourthInput:true,thirdFault:3);
        Scenario(false,planPair:true); Scenario(true,planPair:true);
        Scenario(false,planPair:true,reverse:true); Scenario(true,planPair:true,reverse:true);
        Scenario(false,planPair:true,planWork:true); Scenario(true,planPair:true,planWork:true);
        Scenario(false,planPair:true,planWork:true,reverse:true); Scenario(true,planPair:true,planWork:true,reverse:true);
    }

    internal static void RunNativeRaw()
    {
        RoundRowsWarmReuse();
        OrdinaryNativeSale(false); OrdinaryNativeSale(true);
    }

    // A1266 is a local rule/owner acceptance, not a SQL transport test.
    // The real EstimateView and both cost panels are mounted in the offline
    // ScopedEnterHarness; only the input read packet is locally constructed.
    // Never open a SQL connection, fabricate a receipt or admit a write.
    private static void RoundRowsWarmReuse()
    {
        const int contract=41,system=7;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        const string off="""{"round_rows":false}""",on="""{"round_rows":true}""";
        const string absent="{}",broken="{damaged",duplicate="""{"round_rows":true,"round_rows":false}""";
        TagRules Tags(string json,string form="kp")
        {
            using var table=new DataTable();table.Columns.Add("key");table.Columns.Add("rules");
            table.Rows.Add(form,json);using var reader=table.CreateDataReader();return TagRules.Read(reader);
        }
        foreach(var baselineJson in new[]{off,on})
        {
            var rules=Tags(baselineJson);var rule=rules.RowRounding("kp");
            var roots=new[]{new EstimateRow(RowKind.Position,1,1,1,false,"1","Material","u",2m,10m,20m,null,false,"")
                {SystemId=system}.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(2d,10d,null))};
            var section=new EstimateRow(RowKind.System,0,0,0,false,"","System","",0,0,20m,null,false,""){SystemId=system};
            var totals=Totals.CalculateOne(rules,new(contract,"kp","kp",0,"sum",0,0,0,0),
                [new(system,0)],[new(system,2m,10m,0,false,false)],1);
            var baseline=new EstimateDocument(contract,"Local rule","KP","","","kp",0m,false,false,"",1,1,[section,..roots],roots,totals)
            {
                RoundRows=rule.Effective,RowRounding=rule,FormRuleEvidence=rules.ExactForm("kp"),
                SmrMode="sum",Statistics=EstimateReader.Statistics(totals)
            };
            using var h=new ScopedEnterHarness(baseline);
            object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,flags)!.Invoke(h.Page,args);
            void Need(bool b,string detail){if(!b)throw new InvalidOperationException("A1266 local rule "+baselineJson+": "+detail);}
            var kinds=(IReadOnlySet<string>)h.Get("_scopedFeedKinds")!;
            string connection=(string)h.Get("_sqlConnectionString")!;
            using var originConnection=new Microsoft.Data.SqlClient.SqlConnection(connection); // closed, metadata only

            SqlServerCostTotals.OwnedTotals Packet(string json,string form)
            {
                var tag=Tags(json,form);var decided=tag.RowRounding(form);
                // Keep the original total object for the same form; a foreign
                // form has the same financial values, not the same owner.
                var header=form=="kp"?totals:totals with {Form=form};
                List<CostSummaryRow> rows=[SqlServerCostSummary.MapNativeSummaryPosition(
                    roots[0].Id,system,roots[0].Name,roots[0].Unit,2d,10d,null,null,null,null,"","","",true,null)];
                var raw=new CostSummaryData([(system,"System",false)],rows,[],[],header.Smr)
                {
                    Origin=CostSummaryOrigin.From(originConnection,contract),DocumentTotals=header,
                    RoundClientRows=decided.Effective,RowRounding=decided
                };
                var data=SqlServerCostSummary.FinalizePrivateSummaryRows(rows,default,openingBounds:true,
                    roundClientRows:decided.Effective)!.Attach(raw);
                var amounts=CostSummaryAmounts.PrepareSnapshot(data);
                Need(amounts.Exact && data.Rows is SqlServerCostSummary.OpeningRows owning && owning.IsOwner(data) &&
                    ReferenceEquals(amounts.Data,data),"packet lacks exact local opening/amount owner");
                var totalData=SqlServerCostTotals.ProjectTotals(amounts.Amounts,header,amounts.NoCost,false,false,true,0m,0m,0m,0m,0m,0m,0m);
                return new(totalData,null,h.Cursor,kinds,false)
                {
                    Document=header,Opening=new SqlServerCostTotals.SummaryOpening(h.Nonce,data,tag,null){Amounts=amounts}
                };
            }

            // Invoke the actual application prewarm matcher and its async
            // consumer. Positive packet is required first: a generic missing
            // owner/focus/refused fixture cannot make negative cases pass.
            SqlServerCostTotals.OwnedTotals Probe(EstimateDocument current,string packetJson,string form,bool accept)
            {
                h.Set("_estimate",current);
                var packet=Packet(packetJson,form);
                using var lifetime=new CancellationTokenSource();
                var held=typeof(EstimateView).GetNestedType("CostOpeningPrewarm",BindingFlags.NonPublic)!
                    .GetConstructors(flags).Single(c=>c.GetParameters().Length==11).Invoke(
                    [current,h.Get("_doc"),h.Cursor,connection,h.Nonce,h.Session,h.Get("_serverRevision"),
                        kinds,lifetime,Task.FromResult(packet),null]);
                h.Set("_costOpeningPrewarm",held);
                try
                {
                    Need(ReferenceEquals(Call("MatchCostOpeningPrewarm",held),packet)==accept,
                        "actual prewarm matcher accepted/refused wrong rule/form: "+packetJson+"/"+form);
                    var awaiting=(Task)Call("AwaitCostOpeningPrewarmAsync",current,h.Cursor,CancellationToken.None)!;
                    ScopedEnterHarness.Wait(()=>awaiting.IsCompleted,"local rule prewarm consumer");
                    awaiting.GetAwaiter().GetResult();
                    var result=awaiting.GetType().GetProperty("Result")!.GetValue(awaiting);
                    Need((result is not null)==accept,"actual prewarm async consumer disagreed");
                    if(result is not null)
                    {
                        Need(ReferenceEquals(result.GetType().GetField("Item1")!.GetValue(result),packet),
                            "async consumer did not keep exact matching owner");
                        var stillCurrent=(Func<bool>)result.GetType().GetField("Item2")!.GetValue(result)!;
                        Need(stillCurrent(),"matching prewarm owner lost before any change");
                    }
                    return packet;
                }
                finally{h.Set("_costOpeningPrewarm",null);}
            }

            var summary=EstimateView.EnsureSummaryView((Border)h.Page.FindName("SummaryPanel"),h.Page);
            h.Set("_estimate",null);h.Page.RetentionCostMode("summary");
            h.WaitMountedCostGrid(summary.SummaryGrid);h.Set("_summaryMode","kp");
            void RenderSummary(SqlServerCostTotals.OwnedTotals packet)
            {
                var data=packet.Opening!.Data;
                h.Set("_costSummaryData",data);Call("SummaryRebuild",false,null);
                h.Window.UpdateLayout();
                Need(summary.SummaryGrid.IsLoaded && summary.SummaryGrid.IsVisible &&
                    summary.SummaryGrid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="pos"&&r.PositionId==1) &&
                    summary.SummaryTileMatValue.Text==Money.Format(totals.Materials) &&
                    h.Get("_summaryPublishedAmounts") is CostSummaryAmounts.Snapshot amounts &&
                    amounts.Data.RowRounding==data.RowRounding && amounts.Data.DocumentTotals==data.DocumentTotals,
                    "actual Summary full local publication lost rule/amount/row");
            }
            RenderSummary(Probe(baseline,baselineJson,"kp",true));
            var changes=rule.Effective?new[]{duplicate}:new[]{absent,broken};
            EstimateDocument Fresh(string json)
            {
                var next=Tags(json);var decision=next.RowRounding("kp");
                Need(decision!=rule&&decision.Effective==rule.Effective,"fixture is not same-effective drift");
                return baseline with {RowRounding=decision,RoundRows=decision.Effective,FormRuleEvidence=next.ExactForm("kp")};
            }
            foreach(var nextJson in changes)
            {
                Probe(baseline,nextJson,"kp",false);
                var fresh=Fresh(nextJson);
                Probe(fresh,baselineJson,"kp",false);
                RenderSummary(Probe(fresh,nextJson,"kp",true));
            }
            Probe(baseline,baselineJson,"other",false);
            RenderSummary(Probe(baseline,baselineJson,"kp",true));

            // Independently exercise the actual warm Materials patch gate on
            // the same real page and grid. A rejected patch must not advance
            // the old publication; full local rebuild is the legitimate fallback.
            Call("EnsureMaterialsView");h.Set("_estimate",null);h.Page.RetentionCostMode("materials");
            var materialsPanel=(EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child;
            var grid=materialsPanel.MaterialsGrid;h.WaitMountedCostGrid(grid);h.Set("_estimate",baseline);
            h.Set("_materialsMode","kp");h.Set("_materialsSort","kp");
            CostMaterialsData Materials(string json,string form="kp")=>
                new CostMaterialsData([(system,"System",false,null)],
                    [new CostMaterialsPosition(1,system,null,roots[0].Name,roots[0].Unit,2m,10m,null,null,"","","",false)
                        .CaptureNativeSaleInputs(2d,10d)],0m,null,false)
                {NativeRowRounding=CostMaterialsData.MaterialRowRounding.Read(form,form,json)};
            void SetData(CostMaterialsData data)
            {h.Set("_materialsData",data);Call("MaterialsPrepareCache");}
            bool Patch(CostMaterialsData data)=>Call("TryPatchMaterialsKp",data,default((decimal,decimal,decimal,int,int)),null) is true;
            void CheckMaterials(CostMaterialsData data)
            {
                h.Window.UpdateLayout();
                var found=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==1);
                Need(grid.IsVisible&&grid.IsLoaded&&ReferenceEquals(h.Get("_materialsKpPublished"),data)&&
                    h.Get("_materialsKpCounts") is MaterialsTileTotals.GroupedCounts counts&&ReferenceEquals(counts.Source,data.Positions)&&
                    ReferenceEquals(found.Source,data.Positions[0])&&found.PendingAmountText==Money.Format(20m),
                    "actual Materials publication/amount/source mismatch");
            }
            CostMaterialsData Positive()
            {
                h.Set("_estimate",baseline);
                var initial=Materials(baselineJson);SetData(initial);Call("MaterialsRebuild",false,false);
                CheckMaterials(initial);
                var same=initial with {Positions=initial.Positions.ToArray()};SetData(same);
                Need(Patch(same),"exact same-rule mounted patch was refused");
                CheckMaterials(same);return same;
            }
            foreach(var nextJson in changes)
            {
                var previous=Positive();var fresh=Fresh(nextJson);var next=Materials(nextJson);
                SetData(next);Need(!Patch(next),"changed provenance was reused by mounted Materials patch");
                Need(ReferenceEquals(h.Get("_materialsKpPublished"),previous),"refused patch advanced old publication");
                h.Set("_estimate",fresh);Call("MaterialsRebuild",true,false);CheckMaterials(next);
            }
            var owner=Positive();var foreign=Materials(baselineJson,"other");SetData(foreign);
            Need(!Patch(foreign)&&ReferenceEquals(h.Get("_materialsKpPublished"),owner),"foreign form advanced a warm Materials patch");
            Positive();
            Need(h.Submitted.Length==0&&originConnection.State==ConnectionState.Closed,
                "local verification issued a writer or opened an origin connection");
            Console.WriteLine($"PASS A1266 local mounted rule guards: base={rule.Rule}, same-effective drift={changes.Length}, foreign form refused, fresh Summary/Materials published; no SQL server/receipt");
        }
    }

    // Real Materials editor, native prepared adapter, FIFO and existing token.
    // The local harness holds only the transport; live SQL acceptance is separate.
    private static void OrdinaryNativeSale(bool unknown)
    {
        const int contract=41,obj=14,system=7;
        const double lower=2.67499951,higher=2.67500049;
        var rule=new TagRules.RoundRowsDecision(TagRules.RoundRowsRule.Disabled,false);
        var roots=Enumerable.Range(1,2).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Raw row "+id,"u",1m,2.675m,2.67m,null,false,""){SystemId=system}).ToArray();
        var doc=new EstimateDocument(contract,"KP","KP","","","kp",0,false,false,"",1,2,roots,roots,
            new(contract,"kp","kp",0,5.35m,0,5.35m,5.35m,0,2))
            {RoundRows=false,RowRounding=rule,SmrMode="sum",Statistics=new(5.35m,0,0)};
        using var h=new ScopedEnterHarness(doc);
        void Need(bool condition,string detail){if(!condition)throw new InvalidOperationException("RAW MATERIALS: "+detail);}
        void Call(string method,params object?[] args) =>
            typeof(EstimateView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,args);
        CostMaterialsPosition Native(EstimateRow row,double price)
        {
            using var table=new DataTable();for(int i=0;i<15;i++)table.Columns.Add("c"+i,typeof(object));
            table.Rows.Add((long)row.Id,(long)system,DBNull.Value,row.Name,row.Unit,1d,price,DBNull.Value,
                DBNull.Value,"","","","",DBNull.Value,DBNull.Value);
            using var r=table.CreateDataReader();r.Read();
            return SqlServerCostSummary.ReadMaterialsPosition(r,new(0,1,2,3,4,5,6,7,8,9,10,11,12,13,14),true);
        }
        var data=new CostMaterialsData([(system,"Raw system",false,null)],roots.Select(r=>Native(r,lower)).ToArray(),0,null,false)
            {NativeRowRounding=new("kp",rule)};
        void Retain(CostMaterialsData image,SqlWriteFeedCursor floor)
        {
            var proof=SqlOrdinarySaleOpening.PrepareRows(contract,floor,rule,image,image.Positions,
                r=>(r.SystemId,r.Id,r.Qty,r.Price,r.NativeSaleValues),default,
                new OrdinarySaleOpeningOwner(contract,obj,"kp",h.Nonce,rule))!;
            OrdinarySalePublication<CostMaterialsPosition>.RetainOpening(proof);
            Need(ReferenceEquals(OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(image,floor),proof),"native fixture proof missing");
        }
        Retain(data,h.Cursor);
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in roots)
        {
            using var table=new DataTable();object[] native=[h.Cursor.ProtocolEpoch,(long)system,(long)obj,row.Name,row.Unit,
                (long)row.Id+100,"","","","kp"];
            foreach(var value in native)table.Columns.Add("c"+table.Columns.Count,value.GetType());
            table.Rows.Add(native);using var r=table.CreateDataReader();r.Read();
            var identity=new SqlNoteWriteBaseline(r,contract,row.Id,true);
            numbers.Add((row.Id,"price"),new(identity,SqlPositionNumericField.SalePrice,SqlWriteValue.From(lower),SqlWriteValue.From(null)));
            numbers.Add((row.Id,"qty"),new(identity,SqlPositionNumericField.Quantity,SqlWriteValue.From(1d),SqlWriteValue.From(null)));
        }
        var cells=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)
            .Single(c=>c.GetParameters().Length==3).Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        Call("EnsureMaterialsView");h.Set("_estimate",null);h.Page.RetentionCostMode("materials");h.Set("_estimate",doc);
        h.Set("_scopedCells",cells);h.Set("_scopedMaterialsCells",cells);
        h.Set("_scopedMaterialsCursor",h.Cursor);h.Set("_materialsFeedBasis",h.Cursor);h.Set("_materialsFeedObserved",h.Cursor);
        h.Set("_materialsFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_materialsRevision",h.Get("_serverRevision"));
        h.Set("_materialsData",data);Call("MaterialsPrepareCache");Call("MaterialsRebuild",false,false);
        var grid=((EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child).MaterialsGrid;
        var rows=grid.Items.OfType<EstimateView.MaterialsRow>().Where(r=>!r.IsSystemHeader).OrderBy(r=>r.PositionId).ToArray();
        h.Window.Activate();h.Window.UpdateLayout();
        Need(rows.Length==2&&rows.All(r=>r.PendingAmountText==Money.Format(2.67m))&&doc.Totals.Total==5.35m,"opening row cents/contract differ");
        var column=grid.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="price");
        var editor=ScopedEnterHarness.Begin(grid,rows[0],column)??throw new InvalidOperationException("RAW Materials editor refused");
        editor.Text="2.67500049";ScopedEnterHarness.Enter(grid);
        Need(rows[0].PendingAmountText==Money.Format(2.68m)&&rows[1].PendingAmountText==Money.Format(2.67m),"exact cents were not shown before held SQL");
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"raw Materials native write");
        var intent=h.Submitted.Single().Intent;
        Need(intent.Changes.Any(c=>c.Target.Id==1&&c.Target.Field=="price"&&c.Expected.MatchesNative(lower)&&c.Desired.MatchesNative(higher)),"equal decimals lost native intent");
        h.RejectNext(unknown);
        ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"raw Materials rejection/unknown");
        Need(rows.All(r=>r.PendingAmountText==Money.Format(2.67m))&&h.Submitted.Length==1,"failure exposed guessed cents or replayed");
        // Separately check the actual authoritative sparse renderer (not a fabricated
        // write receipt). Equal decimal A is rebound, untouched B retains its raw value.
        var next=MaterialsProjection.PreviewRows(data,new HashSet<long>{1},_=>Native(roots[0],higher));
        Retain(next,h.Cursor);
        h.Set("_materialsData",next);Call("MaterialsPrepareCache");Call("MaterialsRebuild",true,false);
        Need(ReferenceEquals(rows[0].Source,next.Positions[0])&&rows[0].PendingAmountText==Money.Format(2.68m)&&
            rows[1].PendingAmountText==Money.Format(2.67m),"equal decimal authoritative patch lost proof");
        h.Set("_materialsData",data);Call("MaterialsPrepareCache");Call("MaterialsRebuild",true,false);
        Need(ReferenceEquals(rows[0].Source,data.Positions[0])&&rows.All(r=>r.PendingAmountText==Money.Format(2.67m)),"exact reverse display did not restore native cents");
    }
    // Exercise the same native mapper used by both Materials SQL readers.
    private static CostMaterialsPosition CompanySamePosition(EstimateRow row,long procurement,long supplier)
    {
        using var table=new DataTable();
        Type[] fields=[typeof(long),typeof(long),typeof(long),typeof(string),typeof(string),
            typeof(double),typeof(double),typeof(double),typeof(double),typeof(string),typeof(string),
            typeof(string),typeof(string),typeof(long),typeof(long)];
        foreach(var type in fields)table.Columns.Add("c"+table.Columns.Count,type);
        table.Rows.Add((long)row.Id,(long)row.SystemId,DBNull.Value,row.Name,row.Unit,(double)row.Qty,(double)row.Price,
            (double)row.PurchasePrice!.Value,DBNull.Value,supplier==201L?"Supplier A":"Supplier B","","","",procurement,supplier);
        using var reader=table.CreateDataReader();
        if(!reader.Read())throw new InvalidOperationException("Native Materials position missing");
        var ordinals=new SqlServerCostSummary.MaterialsPositionOrdinals(0,1,2,3,4,5,6,7,8,9,10,11,12,13,14);
        return SqlServerCostSummary.ReadMaterialsPosition(reader,ordinals,captureProcurementIdentity:true);
    }

    private static void CheckGroupMoney(ContractTotals after,ContractTotals before)
    {
        if(after.Materials!=84m||before.Materials!=80m||after.Total==before.Total||after.Smr<=0||
            after.Vat<=0||after.DiscountAmount<=0||after.Total==after.Materials)
            throw new InvalidOperationException("#803 canonical fixture must exercise separate nonzero payable, VAT, discount and SMR");
    }

    private static void Scenario(bool? siblingUnknown,int count=2,bool rejectMiddle=false,bool resume=false,int mixedAfter=0,bool reverse=false,string? precise=null,bool sameRoot=false,bool quantityFirst=false,bool saleFirst=false,bool returnToKp=false,bool returnToMaterials=false,bool returnBeforeLocal=false,bool firstUnknown=false,bool thirdSummary=false,bool thirdConflict=false,bool thirdInput=false,bool thirdPrepared=false,int thirdFault=0,bool discardDraft=false,bool thirdQty=false,bool fourthInput=false,bool failedDraft=false,bool draftUnknown=false,bool planPair=false,bool planWork=false,bool distinctQuantitySale=false,bool distinctSaleQuantity=false,bool materialNoteKpSale=false,bool waitingText=false,string? returnedScalar=null,bool sameGroupRead=false,bool sameGroupCompany=false,bool joinedReverseNotes=false,string? groupContractCase=null)
    {
        const int contract=41, obj=14, system=7;
        var n=Math.Max(4,count+1); var start=20m*n;
        var roots=Enumerable.Range(1,n).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Материал "+id,"шт",2,10,20,3,false,""){ SystemId=system }).ToArray();
        if(sameGroupRead) for(int i=0;i<roots.Length;i++) roots[i]=roots[i] with {Name=i<2?"Group A":"Group B"};
        if(precise=="qty") { roots[0]=roots[0] with {Qty=2.675432m, Amount=26.75m}; start+=6.75m; }
        if(precise=="price") { roots[0]=roots[0] with {Price=2.675m, Amount=5.35m}; start-=14.65m; }
        var smrStart=planWork?4m*n:0m;
        if(planWork)roots=roots.Select(r=>r with {WorkPrice=2m}).ToArray();
        var doc=new EstimateDocument(contract,"КП","КП","","","",0,false,false,"",1,n,roots,roots,
            new(contract,"kp","",0,start,smrStart,start+smrStart,start+smrStart,0,n)){RoundRows=!sameGroupCompany,RowRounding=sameGroupCompany?TagRules.ParseRoundRows(null):null,SmrMode=planWork?"pos":"sum",Statistics=new(start,smrStart,0)};
        ContractTotals? groupAfter=null;
        if(groupContractCase is not null)
        {
            using var setting=new DataTable();setting.Columns.Add("key");setting.Columns.Add("rules");
            setting.Rows.Add("","""{"round_rows":true}""");
            using var reader=setting.CreateDataReader();var groupRules=TagRules.Read(reader);
            var terms=new TotalsContract(contract,"kp","",22m,"pos",0m,0m,0m,0m,5m);
            ContractTotals Canonical(IEnumerable<EstimateRow> r)=>Totals.CalculateOne(groupRules,terms,[new(system,0m)],
                r.Select(p=>new TotalsPosition(p.SystemId,p.Qty,p.Price,p.WorkPrice!.Value,p.OutOfKp,p.IsSub)).ToArray(),n);
            var basis=Canonical(roots);
            groupAfter=Canonical(roots.Select(r=>r.Id<=2?r with {Price=11}:r));
            doc=doc with { VatRate=22m,VatTop=false,RoundRows=groupRules.RowRounding("").Effective,RowRounding=groupRules.RowRounding(""),
                Totals=basis,Statistics=new(basis.Materials,basis.Smr,0m) };
            CheckGroupMoney(groupAfter,basis);
        }
        if(siblingUnknown.HasValue || returnedScalar is not null || sameGroupRead)
        {
            var head=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,start,null,false,""){SystemId=system};
            doc=doc with { Rows=[head,..roots],NativeSectionOrders=new Dictionary<int,int?>{[system]=0},
                NativeSectionSources=new Dictionary<int,long?>{[system]=null},
                NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.Id-1),(long?)null,(bool?)false)) };
        }
        using var h=new ScopedEnterHarness(doc,sameGroupCompany?new DocRow(contract,obj,"kp","KP",doc.Title,"","","",false,start,smrStart,start+smrStart,n)
            {CompanyId=2,LegalIdentity=new(null,false,"","",null,"")}:null);
        void Call(string method,params object?[] args) =>
            typeof(EstimateView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,args);
        void Check(bool result,string detail){if (!result) throw new InvalidOperationException(detail);}
        // The offline harness binds its isolated nonce after opening. Enable
        // the production visibility observers for this actual warm handoff.
        if(distinctQuantitySale || distinctSaleQuantity || materialNoteKpSale || returnedScalar is not null || sameGroupRead)Call("InitializeScopedEstimateFeed");
        if(sameGroupRead || joinedReverseNotes)
        {
            ((System.Windows.Threading.DispatcherTimer)h.Get("_scopedEstimatePollTimer")!).Stop();
            h.Set("_scopedEstimatePollTimer",null);
        }
        var tab=(Border)h.Page.FindName("MaterialsPanel"); Call("EnsureMaterialsView");
        h.Set("_estimate",null);
        if(discardDraft || sameGroupRead) ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
        else h.Page.RetentionCostMode("materials");
        if(discardDraft || sameGroupRead) h.WaitMountedCostGrid(((EstimateMaterialsPanel)tab.Child).MaterialsGrid);
        h.Set("_estimate",doc);
        var panel=(EstimateMaterialsPanel)tab.Child; var grid=panel.MaterialsGrid;
        var positions=roots.Select(e=>new CostMaterialsPosition(e.Id,system,null,e.Name,e.Unit,e.Qty,e.Price,3,null,"","","",false)).ToArray();
        long Procurement(int id)=>1000L+id;
        long Supplier(int id)=>id<=2?201L:202L;
        if(sameGroupCompany)positions=roots.Select(r=>CompanySamePosition(r,Procurement(r.Id),Supplier(r.Id))).ToArray();
        var data=new CostMaterialsData([(system,"Раздел",false,null)],positions,0,null,false);
        if(sameGroupCompany)data=data with {NativeRowRounding=CostMaterialsData.MaterialRowRounding.Read("",null,null)};
        if(groupAfter is not null)data=data with {NativeRowRounding=new("",doc.RowRounding!.Value)};
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        var notes=new Dictionary<(long,string),SqlNoteWriteBaseline>();
        var kpNotes=new Dictionary<long,SqlNoteWriteBaseline>();
        foreach(var r in roots)
        {
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",3),("work_price",planWork?2d:null),("area_manual",null)})
                numbers.Add((r.Id,f),ScopedEnterHarness.Number(h.Cursor,contract,obj,r,f,r.Id==1 && f==precise ? (f=="qty" ? 2.67543249d : 2.67500049d) : v));
            using var table=new DataTable(); object[] keys=[h.Cursor.ProtocolEpoch,(long)system,(long)obj,
                r.Name,r.Unit,(long)r.Id+100,"","КП","Раздел",""];
            foreach(var key in keys) table.Columns.Add("c"+table.Columns.Count,key.GetType());
            table.Rows.Add(keys); using var reader=table.CreateDataReader();reader.Read();
            notes.Add((r.Id,"cost_note"),new SqlNoteWriteBaseline(reader,contract,r.Id,true,field:"cost_note"));
            if(joinedReverseNotes)kpNotes.Add(r.Id,new SqlNoteWriteBaseline(reader,contract,r.Id,true));
        }
        if(sameGroupCompany){numbers.Clear();notes.Clear();}
        var cellFactory=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)
            .Single(c=>c.GetParameters().Length==3);
        var cells=cellFactory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),numbers,notes]);
        h.Set("_scopedCells",joinedReverseNotes?cellFactory.Invoke([kpNotes,numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>()]):cells);
        h.Set("_scopedMaterialsCells",cells);
        h.Set("_scopedMaterialsCursor",h.Cursor);h.Set("_materialsFeedBasis",h.Cursor);h.Set("_materialsFeedObserved",h.Cursor);
        h.Set("_materialsFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_materialsRevision",h.Get("_serverRevision"));
        if(sameGroupRead)h.Set("_materialsMode","same");
        var companyOwner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",sameGroupCompany?2L:null,null,null,"",null,null,null,false,true);
        var companyPrices=sameGroupCompany?CompanySameFinancialFixture.Install(h,companyOwner,roots,Procurement,data):null;
        h.Set("_materialsData",data); Call("MaterialsPrepareCache");Call("MaterialsRebuild",false,false);
        EstimateSummaryPanel? third=null;
        if(thirdSummary)
        {
            third=EstimateView.EnsureSummaryView((Border)h.Page.FindName("SummaryPanel"),h.Page);
            var records=roots.Select(row=>new CostSummaryRow(row.Id,system,row.Name,row.Unit,row.Qty,"",row.Qty*3,row.Amount,0,0,
                false,false,true,true,3,row.Price,null,null,false,3,false,false){ProcurementIdentityKnown=true}).ToArray();
            var summaryData=new CostSummaryData([(system,"Раздел",false)],records,[],[],0)
                {RoundClientRows=true,DocumentTotals=doc.Totals};
            var suppliers=roots.ToDictionary(r=>(long)r.Id,r=>new SqlServerCostSummary.SummarySupplierWitness(
                0,null,"",null,system,obj,r.Name,r.Unit,"",(long)r.Id+100));
            h.Set("_scopedSummaryNumbers",cells); h.Set("_scopedSummarySuppliers",suppliers);
            h.Set("_summaryMode","kp"); h.Set("_costSummaryData",summaryData);
            foreach(var key in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"}) h.Set(key,h.Cursor);
            h.Set("_summaryFeedKinds",h.Get("_scopedFeedKinds")); h.Set("_summaryRevision",h.Get("_serverRevision"));
            Call("SummaryRebuild",false,null);
        }
        h.Window.UpdateLayout();
        Action? replacingPhysical=null;
        if(returnedScalar=="next-stale-price")
        {
            // Observe a real collection replacement before WPF ends its old editor.
            var published=new System.Collections.ObjectModel.ObservableCollection<EstimateView.MaterialsRow>(grid.Items.OfType<EstimateView.MaterialsRow>());
            published.CollectionChanged+=(_,args)=>
            {
                if(args.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Replace)replacingPhysical?.Invoke();
            };
            grid.ItemsSource=published;h.Window.UpdateLayout();
        }
        var rows=grid.Items.OfType<EstimateView.MaterialsRow>().Where(r=>!r.IsSystemHeader).OrderBy(r=>r.PositionId).ToArray();
        DataGridColumn Column(string text)=>grid.Columns.Single(c=>Equals(c.Header,text));
        if(waitingText) { h.CheckWaitingInput(grid,rows[1],Column("Цена клиенту")); return; }
        void Edit(int i,string title,string value)
        {
            var box=ScopedEnterHarness.Begin(grid,rows[i],Column(title))??throw new Exception($"Materials editor unavailable: {i} {title}");
            box.Text=value; ScopedEnterHarness.Enter(grid);
        }
        var source=grid.ItemsSource;
        EstimateRowViewIndex PrepareNativeIdentity()
        {
            // The offline mount did not execute the real opening's native
            // identity/index publication. Supply the same immutable ordinary
            // roots, not an accepted command, receipt, or reader lease.
            var identity=companyOwner;
            static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
            h.Set("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,identity,roots.Select(r=>
                new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V(sameGroupCompany?null:(long?)r.Id+100),V(2d),V(null),V(null),V(null))))
                {EstimateCells=true});
            h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",identity);
            var index=(EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(h.Page)!;
            _=index.ByPositionId;return index;
        }
        if(sameGroupRead)
        {
            _=PrepareNativeIdentity();
            var groupA=rows.Single(r=>r.IsGroup&&r.MemberIds.SequenceEqual([1L,2L]));
            var groupB=rows.Single(r=>r.IsGroup&&r.MemberIds.SequenceEqual([3L,4L]));
            var groupPriceCol=grid.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="price");
            TextBox? BeginGroup(EstimateView.MaterialsRow row)=>ScopedEnterHarness.Begin(grid,row,groupPriceCol);
            void EditGroup(EstimateView.MaterialsRow row,string text)
            {
                var box=BeginGroup(row)??throw new InvalidOperationException("Materials Same: genuine group editor refused");
                box.Text=text; ScopedEnterHarness.Enter(grid);
            }
            void ExactCommand(SqlWritePreparedCommand cmd,long[] ids,double after)
            {
                Check(cmd.Intent.AtomicGroupId is not null && cmd.Adapter is SqlPurchasePriceKeyCommand number &&
                    (!sameGroupCompany || number.IsCompanyMaterialGroupSparseReadback && number.IndependentGroupOwner==companyOwner) &&
                    number.MatchesOwnedGroupComposition(ids) && cmd.Intent.Changes.Where(c=>c.Target.Field=="price").Select(c=>c.Target.Id).SequenceEqual(ids) &&
                    cmd.Intent.Changes.Where(c=>c.Target.Field=="price").All(c=>c.Expected.Value is double before && before==10d && c.Desired.Value is double value && value==after) &&
                    cmd.Intent.Changes.All(c=>ids.Contains(c.Target.Id) && (c.Target.Field=="price" || c.Target.Field=="formula_price" && c.Expected.Equals(c.Desired))),"Materials Same: native group ticket not exact");
            }
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            object? Member(object value,string name)=>value.GetType().GetProperty(name,flags)?.GetValue(value)??value.GetType().GetField(name,flags)?.GetValue(value);
            bool NativeAvailable(EstimateView.MaterialsRow row,bool readingOwn=false)=>typeof(EstimateView).GetMethod("MaterialsGroupPriceAvailable",flags)!
                .Invoke(h.Page,[row,"price",null,readingOwn]) is true;
            bool SupplierFrame(int count)
            {
                if(!sameGroupCompany)return true;
                var financial=h.Get("_scopedMaterialsFinancial");
                if(financial is null || !ReferenceEquals(companyPrices,Member(financial,"GroupPrices")) ||
                    !ReferenceEquals(h.Get("_materialsData"),data) || positions.Any(r=>r.NativeProcurementId!=Procurement((int)r.Id) ||
                        r.NativeCostValues?.SupplierId!=Supplier((int)r.Id) || r.Plan!=3m||r.Fact is not null))return false;
                var previews=(System.Collections.IDictionary)h.Get("_materialsSalePreviews")!;
                if(previews.Count!=count)return false;
                foreach(var preview in previews.Values.Cast<object>())
                {
                    if(Member(preview,"Batch") is not EstimateView.MaterialMoneyBatch {NativeWriter:not null} batch || batch.After.Count!=2 ||
                        batch.Before.Any(p=>!ReferenceEquals(p.Value,positions.Single(r=>r.Id==p.Key))) ||
                        batch.After.Any(p=>p.Value.NativeProcurementId!=Procurement((int)p.Key) || p.Value.Supplier!=batch.Before[p.Key].Supplier ||
                            p.Value.Plan!=3m || p.Value.Fact is not null || p.Value.Price!=(p.Key<=2?11m:12m)))return false;
                }
                return true;
            }
            bool GroupAmount(EstimateView.MaterialsRow row,decimal expected)=>row.PendingAmountText==Money.Format(expected);
            bool GroupFrame(decimal first,decimal second)=>GroupAmount(groupA,first)&&GroupAmount(groupB,second)&&
                panel.MatTileRevValue.Text==Money.Format(first+second)&&panel.MatContractPreview.Visibility==Visibility.Visible&&
                panel.MatContractPreview.Text.Contains(Money.Format(groupAfter?.Total??(first+second)))&&SupplierFrame(second==40m?1:2);
            h.Window.Activate();
            Check(GroupAmount(groupA,40)&&GroupAmount(groupB,40)&&panel.MatTileRevValue.Text==Money.Format(80),"Materials Same: exact mounted two-group baseline absent");
            if(sameGroupCompany)
            {
                Check(data.MatchesRowRounding(doc)&&SupplierFrame(0)&&NativeAvailable(groupA)&&NativeAvailable(groupB),
                    "Materials Same: genuine company retained native group source missing before first input");
                Console.WriteLine("PASS both company Materials groups use exact native group-only prices, raw suppliers and parent/tab graph");
            }
            EditGroup(groupA,"11");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Materials Same A actual native group dispatched");
            ExactCommand(h.Submitted[0],[1L,2L],11d);
            ScopedEnterHarness.Wait(()=>GroupFrame(44,40),"Materials Same A canonical groups/tile/contract before ACK");
            if(groupAfter is {} expected)
            {
                var preview=panel.MatContractPreview;
                var projected=SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,expected.Materials,expected.Smr),
                    expected,0,false,false,false,0,expected.Pnr,0,expected.Transport,0,0,0);
                Check(projected.Total==expected.Total&&projected.Vat==SqlServerCostTotals.DisplayVat(expected,false)&&
                      projected.DiscountPercent==expected.DiscountPercent&&
                      projected.Lines.Single(l=>l.Key=="smr").Sell==expected.Smr&&
                      projected.Lines.Single(l=>l.Key=="mat").Sell==expected.Materials&&
                      preview.Visibility==Visibility.Visible&&preview.Text.Contains(Money.Format(projected.Total))&&
                      preview.ToolTip is string tip&&tip.Contains(Money.Format(expected.Smr))&&
                      tip.Contains(Money.Format(expected.Vat))&&tip.Contains(Money.Format(expected.DiscountAmount))&&
                      panel.MatTileRevValue.Text==Money.Format(expected.Materials)&&
                      panel.MatTileRevValue.Text!=Money.Format(expected.Total)&&
                      ReferenceEquals(h.Get("_materialsData"),data)&&ReferenceEquals(h.Get("_estimate"),doc)&&
                      doc.Totals!=expected&&h.Submitted.Length==1,
                    "#803 full group canonical payable/SMR/VAT/discount vs actual Materials tile/tooltip");
                Console.WriteLine($"PASS #803 GROUP_PRE_ACK members=2 payable={projected.Total:F2} materials={expected.Materials:F2} smr={expected.Smr:F2} vat={expected.Vat:F2} discount={expected.DiscountAmount:F2} canonical_matches=true raw_owner=true no_receipt=true");
                if(groupContractCase=="leave")
                {
                    ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                    h.Window.UpdateLayout();
                    ScopedEnterHarness.Wait(()=>h.Get("_visibleEstimateMode") is "estimate"&&!grid.IsVisible,
                        "#803 actual tab switched with first group held");
                    Check(!preview.IsVisible&&h.Submitted.Length==1,
                        "#803 no stale forecast visible after tab switch");
                }
                h.RejectNext(groupContractCase=="unknown");
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false&&preview.Visibility==Visibility.Collapsed&&
                    string.IsNullOrEmpty(preview.Text)&&preview.ToolTip is null,"#803 forecast removed by terminal callback");
                Check(h.Submitted.Length==1&&h.Get("_serverConflict") is true&&
                      ((List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!).Count==0&&
                      ((System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!).Count==0&&
                      ReferenceEquals(h.Get("_estimate"),doc)&&doc.Totals!=expected,
                    "#803 terminal created invented acceptance/readback/Undo");
                if(groupContractCase!="leave")Check(GroupAmount(groupA,40)&&GroupAmount(groupB,40)&&
                    panel.MatTileRevValue.Text==Money.Format(80),"#803 rejected money restored");
                Console.WriteLine($"PASS #803 GROUP_TERMINAL case={groupContractCase} removed=true no_receipt=true no_undo=true no_replay=true sql=NONE");
                h.FinishLinkedQuantityFixture();
                return;
            }
            h.AckNext();var groupRead=h.HoldConfirmedReadback();
            var groupReceipts=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
            var groupKey=groupReceipts.Keys.Cast<object>().Single();var groupReceipt=groupReceipts[groupKey];
            if(sameGroupCompany)
            {
                var burst=h.Get("_scopedCellBurst")!;var lane=Member(burst,"GroupLane")!;
                Check(ReferenceEquals(Member(lane,"CompanyBasis"),h.Get("_scopedMaterialsFinancial")) &&
                    Member(lane,"Owner") is Func<bool> own && own() &&
                    typeof(EstimateView).GetMethod("CompleteGroupWorkReceipts",flags)!.Invoke(h.Page,[burst]) is true &&
                    NativeAvailable(groupB,readingOwn:true)&&!groupRead.IsCancellationRequested,
                    "Materials Same: actual retained A receipt or independent native B not available");
                Console.WriteLine("PASS company Materials A owns actual receipt/read and disjoint B still owns native selector");
            }
            groupReceipts.Remove(groupKey);
            try{Check(BeginGroup(groupB) is null&&!groupRead.IsCancellationRequested&&h.Submitted.Length==1,"Materials Same: missing A receipt stole reader");}
            finally{groupReceipts.Add(groupKey,groupReceipt);}
            EditGroup(groupB,"12");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"Materials Same B independent native group dispatched");
            ExactCommand(h.Submitted[1],[3L,4L],12d);
            Check(groupRead.IsCancellationRequested&&ReferenceEquals(source,grid.ItemsSource)&&h.Submitted[0].Intent.OperationId!=h.Submitted[1].Intent.OperationId&&
                !h.Submitted[0].DomainScope.ConflictsWith(h.Submitted[1].DomainScope),"Materials Same: independent group handoff did not retain original frame");
            ScopedEnterHarness.Wait(()=>GroupFrame(44,48),"Materials Same A+B canonical group/tile/contract before B ACK");
            h.FinishObsoleteRead(groupRead);h.FinishCrossTab(2,false,false);
            var groupHistory=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
            var firstGroup=(SqlPurchasePriceKeyCommand)groupHistory[0].Command.Adapter;
            Check(firstGroup.CreateInverse(h.Session,groupHistory[0].Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
                groupHistory[0].Result.Receipt!.Changes.Select(c=>new SqlWriteChange(c.Target,c.After,c.Before))),"Materials Same: A own Undo must restore all native members");
            if(sameGroupCompany)CompanySameFinancialFixture.CheckReadback(h,roots,Procurement,groupHistory,materials:true);
            _=h.HoldConfirmedReadback();
            Console.WriteLine("PASS Materials Same group A own ACK/read to disjoint B: exact groups, totals, both native receipts/Undo; missing receipt refused");
            return;
        }
        if(precise is not null)
        {
            h.Window.Activate();
            h.CheckCostLiteral(grid, rows[0], Column(precise=="qty" ? "Кол-во" : "Цена клиенту"), "_scopedMaterialsCursor",
                precise, precise=="qty" ? rows[0].QtyRaw : rows[0].PriceRaw, precise=="qty" ? 2.675432d : 2.675d);
            return;
        }
        if(failedDraft)
        {
            h.Window.Activate();Edit(0,"Цена клиенту","12");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Materials first native price held");
            var draft=ScopedEnterHarness.Begin(grid,rows[1],Column("Кол-во"))??throw new Exception("Independent Materials draft unavailable");
            draft.Text="7,123";
            h.FailWithUnsubmittedCostDraft(grid,rows[1].PositionId,"qty",draft.Text,draftUnknown);
            Check(panel.MatContractPreview.Visibility!=Visibility.Visible,"failed first write must not keep calculated contract preview");
            return;
        }
        if(discardDraft && returnedScalar is not null)
        {
            var index=PrepareNativeIdentity();
            DataGridColumn NativeColumn(string field)=>grid.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")==field);
            var scalarField=returnedScalar.EndsWith("qty",StringComparison.Ordinal)?"qty":"price";
            var column=NativeColumn(scalarField);
            var nextQuantity=returnedScalar.StartsWith("next-qty-",StringComparison.Ordinal);
            var nextField=nextQuantity?"qty":"price";
            var nextColumn=NativeColumn(nextField);
            bool PendingPaint()=>scalarField=="qty"?rows[0].PreviewQtyText==NumberText.QtyText(3):rows[0].PendingSaleText==Money.Format(11);
            h.Window.Activate();
            var firstBox=ScopedEnterHarness.Begin(grid,rows[0],column)??throw new InvalidOperationException("Materials scalar A did not open");
            firstBox.Text=scalarField=="qty"?"3":"11";
            ScopedEnterHarness.Enter(grid);
            const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            Func<bool>? OriginReturn()=>h.Get("_acceptedCellTab") is {} tabOwner
                ? tabOwner.GetType().GetField("MaterialsOriginReturn",members)?.GetValue(tabOwner) as Func<bool>:null;
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && PendingPaint() && OriginReturn()?.Invoke()==true,
                "native Materials A display and exact retained visit lease");
            var burst=h.Get("_scopedCellBurst")!;
            Func<bool>? Owner(string key)=>burst.GetType().GetProperty(key,members)!.GetValue(burst) as Func<bool>;
            var oldWriter=Owner("CostTabOwner")??throw new InvalidOperationException("Missing Materials A writer");
            Check(oldWriter(),"A writer did not own its original native visit");
            var first=h.Submitted.Single();
            Check(first.Adapter is SqlPurchasePriceKeyCommand && first.Intent.Changes.Any(d=>d.Target.Id==rows[0].PositionId &&
                d.Target.Field==scalarField && d.Desired.Value is double expected && expected==(scalarField=="qty"?3d:11d)),"A did not use ordinary native scalar command");
            if(returnedScalar.StartsWith("pending-",StringComparison.Ordinal) || returnedScalar=="unknown-price")
            {
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
                Check(PendingPaint() && h.Submitted.Length==1 && !oldWriter() && Owner("CostTabReadOwner") is null &&
                    ReferenceEquals(grid.ItemsSource,source) && OriginReturn()?.Invoke()==true,"pending return obtained a new read owner before ACK");
                if(returnedScalar=="unknown-price")
                {
                    h.FinishCrossTab(1,true,false);
                    Check(Owner("CostTabReadOwner") is null && h.Submitted.Length==1,"unknown committed A installed a reader or replayed");
                    Console.WriteLine("PASS unknown returned Materials A did not acquire new read authority or replay");
                    return;
                }
                var pendingB=ScopedEnterHarness.Begin(grid,rows[1],nextColumn)??throw new InvalidOperationException("pending return regression: B refused before A ACK");
                Check(Owner("CostTabReadOwner") is null && Owner("CostTabOwner")?.Invoke()==true && !oldWriter(),"pending rebind lost its own writer");
                pendingB.Text="12"; ScopedEnterHarness.Enter(grid);
                h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"pending returned B same FIFO");
                h.FinishCrossTab(2,false,false);
                Check(Owner("CostTabReadOwner") is null,"confirmed A overwrote the pending rebind's writer/reader");
                _=h.HoldConfirmedReadback();
                Console.WriteLine("PASS existing pending Materials return "+scalarField+" A -> B unchanged");
                return;
            }
            var draft=ScopedEnterHarness.Begin(grid,rows[1],nextColumn)??throw new InvalidOperationException("Independent unsubmitted Materials B draft unavailable");
            draft.Text="13";
            try
            {
                // Drives real radio switches; only A reaches fake FIFO ACK.
                // HoldConfirmedReadback hooks before its SQL snapshot opens.
                h.DiscardGridDraftAndSwitch(grid,"EstimateModeTab","estimate",PendingPaint,preview:true);
            }
            catch(Exception ex) when(ex.Message=="Retained receipts did not authorize this reader")
            {
                var held=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
                Check(ReferenceEquals(burst,h.Get("_scopedCellBurst")) && h.Submitted.Length==1 && !oldWriter() &&
                    ReferenceEquals(grid.ItemsSource,source) && (string?)h.Get("_visibleEstimateMode")=="materials" &&
                    PendingPaint() && held.Count==1 && held.Single().Value.Receipt.OperationId==first.Intent.OperationId &&
                    held.Single().Value.Receipt.ClientSessionId==h.Session && ReferenceEquals(held.Single().Value.Adapter,first.Adapter),
                    "Materials RED lost exact returned source or A's positive receipt");
                throw new InvalidOperationException("RED: returned Materials "+returnedScalar+" A owns exact ACK and paint, but no owned reader before B",ex);
            }
            var lease=h.Get("_inputReadback");
            var reader=(System.Threading.CancellationTokenSource?)h.Get("_reloadCancellation");
            Check(lease is not null && reader is not null && !oldWriter() && Owner("CostTabReadOwner")?.Invoke()==true,
                "Returned Materials A did not arm only its own reader");
            var readOwner=Owner("CostTabReadOwner")!;
            var receipts=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
            var own=receipts.Single();
            var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
            Check(history.Count==1 && ReferenceEquals(history[0].Result.Receipt,own.Value.Receipt) &&
                own.Value.Receipt.OperationId==first.Intent.OperationId && own.Value.Receipt.ClientSessionId==h.Session,
                "Returned Materials A lost own receipt/history");
            var inverse=((SqlPurchasePriceKeyCommand)first.Adapter).CreateInverse(h.Session,history[0].Result,Guid.NewGuid());
            Check(inverse.Intent.Changes.SequenceEqual(own.Value.Receipt.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before))),
                "A inverse must use its own exact native receipt");
            void Refuse(string key,object? substitute)
            {
                var old=h.Get(key);h.Set(key,substitute);
                try { Check(!readOwner(),"Returned A reader accepted changed "+key); }
                finally{h.Set(key,old);}
            }
            Refuse("_materialsFeedObserved",new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version+1,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId));
            Refuse("_materialsFeedVisit",(int)h.Get("_materialsFeedVisit")!+1);
            Refuse("_scopedMaterialsCells",cells.GetType().GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)
                .Single(c=>c.GetParameters().Length==3).Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),numbers,notes]));
            Refuse("_materialsData",data with {});
            Refuse("_serverConflict",true);
            receipts.Remove(own.Key);
            try{Check(!readOwner(),"A reader accepted a missing receipt");}finally{receipts.Add(own.Key,own.Value);}
            Check(readOwner() && !oldWriter() && ScopedEnterHarness.Begin(grid,rows[0],column) is null &&
                h.Submitted.Length==1 && !reader!.IsCancellationRequested && ReferenceEquals(lease,h.Get("_inputReadback")),
                "Returned Materials reader allowed overlapping A or lost its lease");
            if(returnedScalar.StartsWith("next-",StringComparison.Ordinal) || returnedScalar.StartsWith("escape-",StringComparison.Ordinal) || returnedScalar=="unknown-next-price")
            {
                var next=ScopedEnterHarness.Begin(grid,rows[1],nextColumn)??throw new InvalidOperationException("RED: independent Materials "+nextField+" B waits for returned "+scalarField+" A's exact own reader");
                Check(reader!.IsCancellationRequested && ReferenceEquals(burst,h.Get("_scopedCellBurst")) &&
                    !oldWriter() && Owner("CostTabOwner")?.Invoke()==true && h.Submitted.Length==1,
                    "B did not safely take the same queue and retire only A's reader");
                next.Text=nextQuantity?"4":"12";
                if(returnedScalar=="next-stale-price")
                {
                    var published=(System.Collections.ObjectModel.ObservableCollection<EstimateView.MaterialsRow>)source;
                    var physical=rows[1];
                    var replacement=(EstimateView.MaterialsRow)typeof(object).GetMethod("MemberwiseClone",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(physical,null)!;
                    var slot=published.IndexOf(physical);bool notified=false;
                    replacingPhysical=()=>
                    {
                        notified=true;
                        Check(ReferenceEquals(grid.CurrentCell.Item,physical) && ReferenceEquals(published[slot],replacement) &&
                            ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),next),"old B editor must remain mounted during replacement");
                        ScopedEnterHarness.Enter(grid);
                        Check(h.Submitted.Length==1 && Owner("CostTabOwner")?.Invoke()==false,"retired B borrowed replacement authority");
                    };
                    Check(!ReferenceEquals(physical,replacement) && ReferenceEquals(physical.Source,replacement.Source),"expected equivalent B replacement");
                    published[slot]=replacement;replacingPhysical=null;
                    ((EstimateRefreshScheduler)h.Get("_reloadTimer")!).Stop();
                    h.FinishObsoleteRead(reader);
                    Check(notified && h.Submitted.Length==1 && receipts.Count==1 && ReferenceEquals(own.Value.Receipt,receipts.Single().Value.Receipt) &&
                        history.Count==1 && ReferenceEquals(own.Value.Receipt,history[0].Result.Receipt) && h.Get("_saveAwaitingReadback") is true &&
                        Owner("CostTabReadOwner")?.Invoke()==false,"stale B lost A receipt/Undo or reused obsolete reader");
                    Console.WriteLine("PASS stale B replacement refused Enter and retained A receipt/Undo for reconciliation");
                    return;
                }
                if(returnedScalar.StartsWith("escape-",StringComparison.Ordinal))
                {
                    Check(grid.CancelEdit(DataGridEditingUnit.Cell) && grid.CancelEdit(DataGridEditingUnit.Row) && !GridEditInteraction.HasLayoutBlockingEdit(grid),"Escape left active editor");
                    ((EstimateRefreshScheduler)h.Get("_reloadTimer")!).Stop();
                    h.FinishObsoleteRead(reader);
                    Check(h.Submitted.Length==1 && receipts.Count==1 && ReferenceEquals(own.Value.Receipt,receipts.Single().Value.Receipt) &&
                        Owner("CostTabReadOwner")?.Invoke()==true && history.Count==1 && ReferenceEquals(own.Value.Receipt,history[0].Result.Receipt),"Escape lost A's exact reader/receipt/Undo or submitted B");
                    _=h.HoldConfirmedReadback();
                    Console.WriteLine("PASS escaped Materials B leaves actual A receipt and terminal reader");
                    return;
                }
                ScopedEnterHarness.Enter(grid);
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"distinct B on same returned Materials queue");
                Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                    d.Target.Id==rows[1].PositionId && d.Target.Field==nextField && d.Expected.Value is double prior && prior==(nextQuantity?2d:10d) &&
                    d.Desired.Value is double desired && desired==(nextQuantity?4d:12d)),"wrong native B original");
                Check(PendingPaint() && (nextQuantity?rows[1].PreviewQtyText==NumberText.QtyText(4):rows[1].PendingSaleText==Money.Format(12)),
                    "accepted A+B values lost their exact visible display");
                var amountA=scalarField=="qty"?30m:22m;
                var amountB=nextQuantity?40m:24m;
                var total=start-40m+amountA+amountB;
                ScopedEnterHarness.Wait(()=>rows[0].PendingAmountText==Money.Format(amountA) && rows[1].PendingAmountText==Money.Format(amountB) &&
                    panel.MatTileRevValue.Text==Money.Format(total) && panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatContractPreview.Text.Contains(Money.Format(total)),"settled A and pending B exact row and contract amounts before B ACK");
                h.FinishObsoleteRead(reader);
                var unknownB=returnedScalar=="unknown-next-price";
                h.FinishCrossTab(2,unknownB,false);
                if(!unknownB)
                {
                    Check(receipts.Count==2 && !oldWriter(),"A+B receipt ledger or old owner changed");
                    _=h.HoldConfirmedReadback();
                    Console.WriteLine("PASS returned Materials "+scalarField+" A -> independent "+nextField+" B, both native receipts/Undo and terminal reader");
                }
                return;
            }
            // Value-equal replacement of the actual display token is not A's
            // receipt, even when it happens to contain the same confirmed text.
            if(scalarField=="price")
            {
                var replacement=rows[0].BeginScalarPrice(Money.Format(11),EstimateView.MaterialDisplayCell.Sale,null);
                rows[0].CompleteSalePreview(replacement,PendingCellOutcome.Confirmed);
                Check(rows[0].OwnsLiteralSaleToken(replacement,true),"expected replacement settled price token");
            }
            else
            {
                var replacement=(Action<PendingCellOutcome>)typeof(EstimateView).GetMethod("BeginCostTabIdentityPreview",BindingFlags.NonPublic|BindingFlags.Instance)!
                    .Invoke(h.Page,[rows[0],"qty",NumberText.QtyText(3),null])!;
                replacement(PendingCellOutcome.Confirmed);
            }
            Check(!readOwner() && !oldWriter() && h.Submitted.Length==1 && receipts.Count==1 &&
                ReferenceEquals(receipts.Single().Value.Receipt,own.Value.Receipt) && !reader!.IsCancellationRequested,
                "A reader borrowed value-equal replacement paint or lost positive receipt");
            Console.WriteLine("PASS returned Materials "+scalarField+" A reader, receipt/Undo, overlapping A fenced, stale/peer/visit/native/receipt refusals");
            return;
        }
        if(discardDraft)
        {
            Edit(0,"Пометки","один");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Materials first accepted before tab draft");
            var draft=ScopedEnterHarness.Begin(grid,rows[1],Column("Кол-во"))??throw new Exception("No independent Materials draft");
            draft.Text="незавершённое";
            h.DiscardGridDraftAndSwitch(grid,"EstimateModeTab","estimate",()=>rows[0].PendingNoteText=="один",preview:false);
            return;
        }
        if(siblingUnknown is bool unknown)
        {
            h.Set("_estimate",null); h.Page.RetentionCostMode("estimate"); h.Set("_estimate",doc);
            var identity=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
            static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
            h.Set("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,identity,roots.Select(r=>
                new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null))))
                {EstimateCells=true});
            h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",identity);
            var kp=(DataGrid)h.Page.FindName("EstimateGrid");
            var a=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==roots[0].Id && !r.IsSystem);
            h.Window.Activate();
            if(materialNoteKpSale)
            {
                // Real estimate opening publishes the mounted index. This offline
                // harness assigned _rows directly, as in the other warm reverse tests.
                var index=(EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(h.Page)!;
                _=index.ByPositionId;
                var b=index.MountedPosition(roots[1].Id)!;
                h.Set("_estimate",null);((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;h.Set("_estimate",doc);
                var noteColumn=grid.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="cost_note");
                var noteBox=ScopedEnterHarness.Begin(grid,rows[0],noteColumn)??throw new InvalidOperationException("Materials note editor unavailable");
                const string noteText="retained note A";
                noteBox.Text=noteText;ScopedEnterHarness.Enter(grid);
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && rows[0].PendingNoteText==noteText,"held Materials note");
                Check(h.Submitted[0].Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true},"not the native note writer");
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                if(joinedReverseNotes)
                {
                    var column=kp.Columns.Single(col=>col.SortMemberPath=="note");
                    var c=index.MountedPosition(roots[2].Id)!;
                    Check(c.Note=="" && b.Note=="","fixture originals do not match empty native notes");
                    Check(ScopedEnterHarness.Begin(kp,a,column) is null,"same root borrowed the Materials note admission");
                    var priorObserved=h.Get("_materialsFeedObserved");h.Set("_materialsFeedObserved",null);
                    Check(ScopedEnterHarness.Begin(kp,b,column) is null,"stale Materials source lent a second note");
                    h.Set("_materialsFeedObserved",priorObserved);
                    var secondNoteBox=ScopedEnterHarness.Begin(kp,b,column)??throw new InvalidOperationException("Distinct KP note B waited for Materials note A");
                    const string textB="retained note B",textC="retained note C";
                    secondNoteBox.Text=textB;ScopedEnterHarness.Enter(kp);
                    ScopedEnterHarness.Wait(()=>b.Note==textB && h.Submitted.Length==1,"visible B against held A");
                    var burst=h.Get("_scopedCellBurst")!;
                    var prefixProof=typeof(EstimateView).GetMethod("CurrentAcceptedRootProof",BindingFlags.NonPublic|BindingFlags.Instance)!;
                    bool Joined()=>burst.GetType().GetProperty("CrossNotesJoined",BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(burst) is true;
                    SqlEstimateIdentityCommand.IndependentRootInput.Prefix? Prefix(bool confirmed)=>
                        (SqlEstimateIdentityCommand.IndependentRootInput.Prefix?)prefixProof.Invoke(h.Page,[burst,h.Get("_scopedEstimateIdentity"),confirmed]);
                    bool Candidate(bool confirmed,EditableEstimateRow? candidateRow=null)=>
                        (bool)typeof(EstimateView).GetMethod("IndependentRootCandidate",BindingFlags.NonPublic|BindingFlags.Instance)!
                            .Invoke(h.Page,[burst,(long)(candidateRow??c).Id,"note","estimate",confirmed])!;
                    var first=h.Submitted.Single();
                    h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"A/B actual note FIFO");
                    var commands=h.Submitted;
                    bool Exact(SqlWritePreparedCommand cmd,long id,string field,string text)=>cmd.Intent.ClientSessionId==h.Session &&
                        cmd.Intent.Changes is [var change] && change.Target.Id==id && change.Target.Field==field &&
                        change.Expected.MatchesNative("") && change.Desired.MatchesNative(text);
                    Check(Exact(first,a.Id,"cost_note",noteText) && commands[1].Adapter is SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true} &&
                        Exact(commands[1],b.Id,"note",textB),"A/B not the exact native note owners and preimages");
                    ScopedEnterHarness.Wait(()=>Prefix(false) is not null,"A own receipt and actual pending B retained");
                    Check(Joined() && Prefix(false) is {} prior && prior.Inputs.Select(x=>x.Command).SequenceEqual(commands) &&
                        !prior.ContainsPosition(c.Id) && Candidate(false),"expected an actual retained two-note prefix and disjoint C native candidate");
                    var mode=Environment.GetEnvironmentVariable("GMC_MATERIALS_KP_THIRD_NOTE");
                    bool pairOnly=mode=="pair",seriesMode=mode?.StartsWith("series",StringComparison.Ordinal)==true;
                    int wanted=pairOnly?2:seriesMode?10:3;
                    var receipts=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
                    var aTarget=first.Intent.Changes[0].Target;var aReceipt=receipts[aTarget];
                    Check(ScopedEnterHarness.Begin(kp,a,column) is null && ScopedEnterHarness.Begin(kp,b,column) is null,
                        "joined note could overlap A or B");
                    void RefuseC(string state,object? invalid)
                    {
                        var old=h.Get(state);try
                        {
                            h.Set(state,invalid);
                            Check(ScopedEnterHarness.Begin(kp,c,column) is null,"C accepted with stale "+state);
                        }
                        finally{h.Set(state,old);}
                    }
                    RefuseC("_materialsFeedObserved",null);
                    RefuseC("_scopedFeedCursor",new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,20,1,7));
                    RefuseC("_scopedEstimateVisit",(long)h.Get("_scopedEstimateVisit")!+1);
                    RefuseC("_serverConflict",true);
                    receipts.Remove(aTarget);
                    try{Check(ScopedEnterHarness.Begin(kp,c,column) is null,"C borrowed missing A receipt");}
                    finally{receipts.Add(aTarget,aReceipt);}
                    b.Note="different paint";
                    try{Check(ScopedEnterHarness.Begin(kp,c,column) is null,"C borrowed a detached B note paint");}
                    finally{b.Note=textB;}
                    Check(h.Submitted.Length==2 && c.Note=="" && b.Note==textB,"negative C probes changed the accepted inputs");
                    var tail=new List<(EditableEstimateRow Row,string Text)>();
                    int? refusedSlot=null;
                    for(int i=2;i<wanted;i++)
                    {
                        var nextRoot=index.MountedPosition(roots[i].Id)!;
                        var desiredText=i==2?textC:"retained note "+(char)('A'+i);
                        Check(nextRoot.Note=="" && Candidate(false,nextRoot),"distinct native note candidate not retained: "+i);
                        if(seriesMode && i==3)
                        {
                            var latest=tail[^1];
                            latest.Row.Note="detached latest paint";
                            try{Check(ScopedEnterHarness.Begin(kp,nextRoot,column) is null,"next note borrowed stale latest paint");}
                            finally{latest.Row.Note=latest.Text;}
                            Check(ScopedEnterHarness.Begin(kp,a,column) is null && ScopedEnterHarness.Begin(kp,b,column) is null &&
                                ScopedEnterHarness.Begin(kp,latest.Row,column) is null &&
                                ScopedEnterHarness.Begin(kp,nextRoot,kp.Columns.Single(col=>col.SortMemberPath=="price")) is null,
                                "joined note suffix admitted overlap or money");
                        }
                        var nextNote=ScopedEnterHarness.Begin(kp,nextRoot,column);
                        if(nextNote is null)
                        {
                            Check(nextRoot.Note=="" && b.Note==textB && h.Submitted.Length==2 &&
                                tail.All(e=>e.Row.Note==e.Text),"refusal changed accepted values or dispatched a command");
                            refusedSlot=i;break;
                        }
                        nextNote.Text=desiredText;ScopedEnterHarness.Enter(kp);
                        ScopedEnterHarness.Wait(()=>nextRoot.Note==desiredText && Prefix(false)?.Inputs.Count==i+1,"native note accepted into existing FIFO");
                        tail.Add((nextRoot,desiredText));
                        Check(h.Submitted.Length==2 && Prefix(false) is {} queued && queued.Inputs.Select(x=>x.Position)
                            .SequenceEqual(new long[]{a.Id,b.Id}.Concat(tail.Select(e=>(long)e.Row.Id))) &&
                            Exact(queued.Inputs[^1].Command,nextRoot.Id,"note",desiredText),
                            "suffix dispatched before B ACK or lost exact native membership");
                    }
                    if(seriesMode && refusedSlot is null)
                    {
                        foreach(var earlier in tail)
                            Check(ScopedEnterHarness.Begin(kp,earlier.Row,column) is null,"overlap acquired an earlier suffix root");
                        var unused=index.MountedPosition(roots[wanted].Id)!;
                        var latest=tail[^1];
                        latest.Row.Note="detached final paint";
                        try{Check(ScopedEnterHarness.Begin(kp,unused,column) is null,"new note borrowed detached final suffix paint");}
                        finally{latest.Row.Note=latest.Text;}
                        receipts.Remove(aTarget);
                        try{Check(ScopedEnterHarness.Begin(kp,unused,column) is null,"long suffix borrowed missing older A receipt");}
                        finally{receipts.Add(aTarget,aReceipt);}
                    }
                    if(mode is "reject-b" or "unknown-b" or "series-reject-b" or "series-unknown-b")
                    {
                        Check(refusedSlot is null && tail.Count==wanted-2,"test must own every expected skipped note before rejecting B");
                        h.FinishCrossTab(2,true,mode is "reject-b" or "series-reject-b");
                        Check(b.Note=="" && tail.All(e=>e.Row.Note=="") && h.Submitted.Length==2,
                            "B rejection/uncertainty left skipped notes displayed or replayed");
                        Console.WriteLine("PASS "+mode+"; all "+tail.Count+" skipped notes rolled back; only A has local Undo");
                        return;
                    }
                    h.AckNext();
                    for(int i=0;i<tail.Count;i++)
                    {
                        var entry=tail[i];int dispatched=i+3;
                        ScopedEnterHarness.Wait(()=>h.Submitted.Length==dispatched,"actual native suffix dispatch");
                        Check(h.Submitted[dispatched-1].Adapter is SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true} &&
                            Exact(h.Submitted[dispatched-1],entry.Row.Id,"note",entry.Text),"suffix command lost exact native preimage");
                        if(mode=="reject-c" && i==0 || mode=="series-reject-d" && i==1)
                        {
                            Check(refusedSlot is null && tail.Count==wanted-2,"test must own every expected suffix before rejection");
                            h.FinishCrossTab(dispatched,true,true);
                            Check(b.Note==textB && tail.Take(i).All(e=>e.Row.Note==e.Text) &&
                                tail.Skip(i).All(e=>e.Row.Note==""),"rejected/skipped suffix changed confirmed prefix or left pending text");
                            Console.WriteLine("PASS "+mode+" restores rejected+skipped originals; "+(dispatched-1)+" own Undo entries");
                            return;
                        }
                        h.AckNext();
                    }
                    ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
                    var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                    var proof=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
                    Check(history.Select(e=>e.Command).SequenceEqual(h.Submitted) && proof.Count==h.Submitted.Length &&
                        Prefix(true) is {} terminal && terminal.Inputs.Select(e=>e.Command).SequenceEqual(h.Submitted),
                        "terminal own receipts/prefix/Undo are not the actual accepted notes");
                    foreach(var step in history)
                    {
                        var writer=(SqlSchema32NoteCommand)step.Command.Adapter;var receipt=step.Result.Receipt!;
                        Check(proof.Values.Any(p=>ReferenceEquals(p.Adapter,writer) && ReferenceEquals(p.Receipt,receipt)) &&
                            writer.CreateInverse(h.Session,step.Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
                                receipt.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before))),"own inverse lost exact note preimage");
                        bool refused=false;
                        try{writer.CreateInverse(Guid.NewGuid(),step.Result,Guid.NewGuid());}catch(InvalidOperationException){refused=true;}
                        Check(refused,"foreign session acquired local note Undo");
                    }
                    var noteRead=typeof(EstimateView).GetMethod("CaptureCellReadback",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,null);
                    Check(noteRead is not null && noteRead.GetType().GetProperty("Writes",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)!
                        .GetValue(noteRead) is (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] writes &&
                        writes.Select(w=>w.Receipt.OperationId).SequenceEqual(h.Submitted.Select(x=>x.Intent.OperationId)),
                        "native full readback did not capture the actual FIFO");
                    // Independently decode the terminal native note rows (not the
                    // writer's AdvanceConfirmed/Undo projection). Use the same
                    // full Snapshot's existing per-operation receipt checks.
                    SqlNoteWriteBaseline Terminal(EstimateRow row,string field,string text)
                    {
                        using var table=new DataTable(); object[] values=[h.Cursor.ProtocolEpoch,(long)system,(long)obj,
                            row.Name,row.Unit,(long)row.Id+100,text,"KP","System",""];
                        foreach(var value in values)table.Columns.Add("c"+table.Columns.Count,value.GetType());
                        table.Rows.Add(values);using var reader=table.CreateDataReader();reader.Read();
                        return new(reader,contract,row.Id,true,field:field);
                    }
                    var materialNotes=new Dictionary<(long,string),SqlNoteWriteBaseline>{[(a.Id,"cost_note")]=Terminal(roots[0],"cost_note",noteText)};
                    var materialWrites=new[]{((SqlSchema32NoteCommand)history[0].Command.Adapter,history[0].Result.Receipt!)};
                    Check(EstimateView.ConfirmMaterialNoteSeries(materialWrites,materialNotes,h.Nonce,h.Cursor,h.Session,true)?.SetEquals(
                        [history[0].Result.Receipt!.OperationId])==true,"full material-note native verifier lost A");
                    materialNotes[(a.Id,"cost_note")]=Terminal(roots[0],"cost_note","wrong");
                    Check(EstimateView.ConfirmMaterialNoteSeries(materialWrites,materialNotes,h.Nonce,h.Cursor,h.Session,true) is null,
                        "full material-note verifier accepted a wrong persisted value");
                    foreach(var step in history.Skip(1))
                    {
                        var writer=(SqlSchema32NoteCommand)step.Command.Adapter;var receipt=step.Result.Receipt!;
                        var id=receipt.Changes[0].Target.Id;var root=roots.Single(r=>r.Id==id);var desired=id==b.Id?textB:tail.Single(e=>e.Row.Id==id).Text;
                        Check(writer.MatchesEstimateTextReadback(receipt,Terminal(root,"note",desired)) &&
                            !writer.MatchesEstimateTextReadback(receipt,Terminal(root,"note","wrong")),"native estimate note reader lost exact terminal value");
                    }
                    _=h.HoldConfirmedReadback();
                    Console.WriteLine("PASS actual "+history.Count+" note tickets, terminal native proof and own Undo; stale/peer/missing receipt/overlap refusals");
                    Check(refusedSlot is null && history.Count==wanted,"RED legitimate distinct KP note slot "+(refusedSlot+1)+" refused by joined reverse note fence");
                    Console.WriteLine("PASS "+mode+"; "+wanted+" actual independent native notes");
                    return;
                }
                var sale=kp.Columns.Single(c=>c.SortMemberPath=="price");
                Check(ScopedEnterHarness.Begin(kp,a,sale) is null,"same-row cross note was admitted");
                var observed=h.Get("_materialsFeedObserved");h.Set("_materialsFeedObserved",null);
                Check(ScopedEnterHarness.Begin(kp,b,sale) is null,"stale Materials acquired an independent price");
                h.Set("_materialsFeedObserved",observed);
                var price=ScopedEnterHarness.Begin(kp,b,sale)??throw new InvalidOperationException("Distinct KP sale waited for Materials note");
                price.Text="12";ScopedEnterHarness.Enter(kp);
                ScopedEnterHarness.Wait(()=>b.DisplayAmount==24 && ((TextBlock)h.Page.FindName("TotalText")).Text==EstimateVisualPolicy.AmountText(start+4),
                    "exact KP row and total before note ACK");
                ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
                ScopedEnterHarness.Wait(()=>rows[0].PendingNoteText==noteText && rows[1].PendingSaleText==Money.Format(12) &&
                    rows[1].PendingAmountText==Money.Format(24) && rows[1].PendingPurchaseAmount==Money.Format(6) &&
                    panel.MatTileRevValue.Text==Money.Format(start+4) && panel.MatContractPreview.Text.Contains(Money.Format(start+4)),
                    "return shows exact accepted note and unrelated KP sale, group tiles and contract before ACK");
                Check(h.Submitted.Length==1 && ReferenceEquals(rows[1].Source,positions[1]) && positions[1].Price==10m &&
                    ScopedEnterHarness.Begin(grid,rows[2],noteColumn) is null,"unverified third write or mutation of native opening");
                if(firstUnknown)h.FinishCrossTab(1,true,false);
                else
                {
                    h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"note then sale FIFO");
                    Check(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==b.Id && d.Target.Field=="price" &&
                        d.Expected.MatchesNative(10d) && d.Desired.MatchesNative(12d)),"native KP sale original replaced");
                    h.FinishCrossTab(2,unknown,rejectMiddle);
                }
                Console.WriteLine($"PASS warm Materials note -> KP sale -> Materials before ACK; unknown={unknown} firstUnknown={firstUnknown} rejected={rejectMiddle}");
                return;
            }
            if(planPair)
            {
                var b=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==roots[1].Id && !r.IsSystem);
                var saleColumn=kp.Columns.Single(c=>c.SortMemberPath==(planWork?"work":"price"));
                if(planWork)saleColumn.Visibility=Visibility.Visible;
                var desired=planWork?"4":"12";var combined=start+smrStart+4m;
                bool KpRoot(EditableEstimateRow r)=>planWork?r.PreviewWorkText==EstimateVisualPolicy.Money(4):r.DisplayAmount==24;
                if(reverse)
                {
                    var first=ScopedEnterHarness.Begin(kp,a,saleColumn)??throw new InvalidOperationException("КП sale unavailable");
                    first.Text=desired;ScopedEnterHarness.Enter(kp);
                    ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"held client price/work");
                    ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
                    ScopedEnterHarness.Wait(()=>h.Get("_acceptedCellTab") is {} own &&
                        own.GetType().GetProperty("InputPrefix",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(own) is not null &&
                        rows[0].PendingSaleText==Money.Format(planWork?10:12),"warm client price/work owner shared with Materials");
                    Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Закуп за ед.")) is null,"same native root purchase admitted as independent");
                    var old=h.Get("_materialsFeedObserved");h.Set("_materialsFeedObserved",null);
                    Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Закуп за ед.")) is null,"foreign native checkpoint admitted plan");
                    h.Set("_materialsFeedObserved",old);
                    Edit(1,"Закуп за ед.","7");
                    ScopedEnterHarness.Wait(()=>rows[1].PendingPurchaseAmount==Money.Format(14) && panel.MatContractPreview.Text.Contains(Money.Format(combined)),
                        "actual sale and disjoint plan share the existing canonical contract and purchase totals");
                    Check(h.Submitted.Length==1 && rows[0].PendingAmountText==Money.Format(planWork?20:24),"plan waited for client SQL");
                    if(!unknown)
                    {
                        ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                        ScopedEnterHarness.Wait(()=>b.PreviewPurchaseText==EstimateVisualPolicy.Money(7) && KpRoot(a),
                            "combined plan+sale/work retained on return to КП");
                    }
                }
                else
                {
                    h.Set("_estimate",null);((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;h.Set("_estimate",doc);
                    Edit(0,"Закуп за ед.","7");
                    ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && rows[0].PendingCostText==Money.Format(7),"held material plan");
                    ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                    ScopedEnterHarness.Wait(()=>a.PreviewPurchaseText==EstimateVisualPolicy.Money(7),"exact cost token on КП");
                    Check(ScopedEnterHarness.Begin(kp,a,saleColumn) is null,"same native plan root admitted");
                    var second=ScopedEnterHarness.Begin(kp,b,saleColumn)??throw new InvalidOperationException("independent client price must not wait for plan ACK");
                    second.Text=desired;ScopedEnterHarness.Enter(kp);
                    Check(h.Submitted.Length==1 && a.PreviewPurchaseText==EstimateVisualPolicy.Money(7) && KpRoot(b),
                        "accepted plan and client price/work must both paint before SQL");
                    ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
                    ScopedEnterHarness.Wait(()=>rows[0].PendingPurchaseAmount==Money.Format(14) && rows[1].PendingAmountText==Money.Format(planWork?20:24) &&
                        panel.MatContractPreview.Text.Contains(Money.Format(combined)),"forward plan and client price/work retain joint Materials frame before ACK");
                    Check(h.Submitted.Length==1,"return waited for SQL or submitted another writer");
                }
                if(unknown){h.FinishCrossTab(1,true,false);return;}
                h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"native plan and sale FIFO");
                Check(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==roots[1].Id && d.Target.Field==(reverse?"purchase_price":planWork?"work_price":"price") &&
                    Equals(d.Expected.Value,reverse?3d:planWork?2d:10d) && Equals(d.Desired.Value,reverse?7d:planWork?4d:12d)),"second writer used its exact native value, not borrowed display");
                h.FinishCrossTab(2,false,false);return;
            }
            var thirdSource=third?.SummaryGrid.ItemsSource;
            void OpenThird(bool afterAck=false)
            {
                if(third is null) return;
                var thirdRow=third.SummaryGrid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow && r.PositionId==a.Id);
                bool Initial()=>thirdRow.ShownMoney.Value.MSellText==Money.Format(20) &&
                    third.SummaryTileSellValue.Text==Money.Format(start);
                if(!afterAck)
                {
                    if(thirdConflict) h.Set("_summaryFeedObserved",null);
                    var radio=(RadioButton)h.Page.FindName("SummaryModeTab");
                    if(returnBeforeLocal) h.ReturnBeforeLocal(radio,(Border)h.Page.FindName("SummaryPanel"),Initial,estimateWorker:reverse);
                    else radio.IsChecked=true;
                    Check(third.IsVisible,"third warm view was pinned by SQL");
                    if(thirdConflict) h.Set("_summaryFeedObserved",h.Cursor); // cannot resurrect the rejected move
                }
                if(thirdConflict) Check(Initial(),"a revoked third checkpoint acquired borrowed money");
                else ScopedEnterHarness.Wait(()=>thirdRow.PreviewQtyText==NumberText.QtyText(3) &&
                    thirdRow.PreviewSalePriceText==Money.Format(12) && thirdRow.ShownMoney.Value.MSellText==Money.Format(36) &&
                    third.SummaryTileSellValue.Text==Money.Format(start+16) &&
                    third.SummaryTileSellDetail.Text.Contains(Money.Format(start+16)),
                    "third warm Summary displays the same admitted pair before SQL");
                Check(h.Submitted.Length==(afterAck?2:1) && ReferenceEquals(thirdSource,third.SummaryGrid.ItemsSource) &&
                    thirdRow.QtyRaw==NumberText.QtyText(2) &&
                    ScopedEnterHarness.Begin(third.SummaryGrid,thirdRow,third.SummaryGrid.Columns.Single(c=>c.SortMemberPath=="m_uprice")) is null,
                    "third display replaced its native originals, acquired a writer or awaited SQL");
            }
            void ReturnToEstimate(bool afterAck=false)
            {
                if(!returnToKp) return;
                if(!afterAck) ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                var footer=(TextBlock)h.Page.FindName("MaterialsText");
                var section=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem);
                ScopedEnterHarness.Wait(()=>a.DisplayAmount==36 && a.PreviewQtyText==EstimateVisualPolicy.Quantity(3) &&
                    a.PreviewPriceText==EstimateVisualPolicy.Money(12) && footer.Text==EstimateVisualPolicy.AmountText(start+16) &&
                    section.OwnsSectionAmountPreview(start+16),"return КП retains same-root row, section and contract");
                Check(h.Submitted.Length==(afterAck?2:1),"third navigation sent a writer or awaited SQL");
                Check(a.Source.Qty==2 && a.Source.Price==10 && ScopedEnterHarness.Begin(kp,a,kp.Columns.Single(c=>c.SortMemberPath=="price")) is null,
                    "display return did not preserve original owner or admitted another editor");
            }
            void ReturnToMaterials(bool afterAck=false)
            {
                if(!returnToMaterials) return;
                if(!afterAck) ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
                bool pair=sameRoot || quantityFirst;
                var total=start+(pair?16:14);
                ScopedEnterHarness.Wait(()=>rows[pair?0:1].PreviewQtyText==NumberText.QtyText(3) &&
                    rows[0].PendingSaleText==Money.Format(12) && rows[0].PendingAmountText==Money.Format(pair?36:24) &&
                    (pair || rows[1].PendingAmountText==Money.Format(30)) &&
                    panel.MatTileRevValue.Text==Money.Format(total) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatContractPreview.Text.Contains(Money.Format(total)),"return Materials retains the admitted КП row and contract");
                Check(h.Submitted.Length==(afterAck?2:1) && ReferenceEquals(source,grid.ItemsSource),
                    "return Materials cannot wait for SQL, replace owner or enqueue a third writer");
                Check(rows[0].Source is {Qty:2,Price:10} && ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,
                    "carried projection cannot authorize another edit or change its native original");
            }
            bool ExtraRoot()
            {
                if(!thirdInput) return false;
                if(thirdPrepared) ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+16) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible,"pair prepared without SQL ACK");
                Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,
                    "same native key was admitted as independent tail");
                var cursor=h.Get("_materialsFeedObserved"); h.Set("_materialsFeedObserved",null);
                Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null,"foreign feed acquired tail");
                h.Set("_materialsFeedObserved",cursor);
                Edit(1,thirdQty?"Кол-во":"Цена клиенту",thirdQty?"3":"15");
                Check(h.Submitted.Length==1 && rows[0].PendingAmountText==Money.Format(36) &&
                    rows[1].PendingAmountText==Money.Format(30),"independent third native sale waited for preceding receipt");
                ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+26) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatContractPreview.Text.Contains(Money.Format(start+26)),"same-root pair plus independent tail uses cumulative contract");
                if(fourthInput)
                {
                    Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Кол-во")) is null,"tail repeat cannot borrow its old native original");
                    Edit(2,"Цена клиенту","13");
                    ScopedEnterHarness.Wait(()=>rows[2].PendingAmountText==Money.Format(26) &&
                        panel.MatTileRevValue.Text==Money.Format(start+32) && panel.MatContractPreview.Text.Contains(Money.Format(start+32)),
                        "fourth independent sale and third quantity retain the canonical total while first SQL is held");
                    Check(h.Submitted.Length==1,"fourth writer dispatched before own preceding ACKs");
                }
                if(thirdFault==1) {h.FinishCrossTab(1,true,false);return true;}
                if(thirdFault==3)
                {
                    h.FinishCrossTab(1,true,false,isolated:true);
                    var failures=((CellEditRecoveryLedger)h.Get("_cellRecovery")!).Snapshot();
                    var expected=new[]{(Id:(long)a.Id,Field:saleFirst?"price":"qty",Input:saleFirst?"12":"3"),
                        (Id:(long)a.Id,Field:saleFirst?"qty":"price",Input:saleFirst?"3":"12"),
                        (Id:rows[1].PositionId,Field:"qty",Input:"3"),(Id:rows[2].PositionId,Field:"price",Input:"13")};
                    Check(failures.Length==expected.Length && !failures.Any(f=>f.UnknownCommit) &&
                        failures.Select(f=>(f.Edit.PositionIds.Single(),f.Edit.Field,f.Edit.Input)).SequenceEqual(expected),
                        "isolated first conflict lost accepted raw cross-tab inputs or treated an unsent dependent as lost COMMIT");
                    Check(panel.MatTileRevValue.Text!=Money.Format(start+32) && rows[0].PendingAmountText!=Money.Format(36) &&
                        rows[2].PendingAmountText!=Money.Format(26),"a refused long series left accepted forecasts after the failure");
                    return true;
                }
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered opposing receipt");
                if(thirdFault==2) {h.FinishCrossTab(2,true,true);return true;}
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"disjoint third sale after both actual ACKs");
                Check(h.Submitted[2].Intent.Changes.Any(d=>d.Target.Id==rows[1].PositionId && d.Target.Field==(thirdQty?"qty":"price") &&
                    Equals(d.Expected.Value,thirdQty?2d:10d) && Equals(d.Desired.Value,thirdQty?3d:15d)),"tail used the pair's native original");
                if(fourthInput)
                {
                    h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==4,"fourth actual SQL writer after third receipt");
                    Check(h.Submitted[3].Intent.Changes.Any(d=>d.Target.Id==rows[2].PositionId && d.Target.Field=="price" &&
                        d.Expected.Value is 10d && d.Desired.Value is 13d),"fourth writer's original");
                }
                h.FinishCrossTab(fourthInput?4:3,false,false);
                h.CheckOpposingPairTailReadback();
                return true;
            }
            if(reverse)
            {
                // In production the warm displayed КП has its mounted identity index;
                // this fixture assigned its snapshot without running the native opener.
                var index=(EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(h.Page)!;
                _=index.ByPositionId;
                var b=index.MountedPosition(roots[1].Id)!;var qty=kp.Columns.Single(c=>c.SortMemberPath=="qty");
                h.Set("_estimate",null); ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true; h.Set("_estimate",doc);
                if(quantityFirst)
                {
                    void WaitStage(Func<bool> done,string operation)
                    {
                        if(!distinctQuantitySale){ScopedEnterHarness.Wait(done,operation);return;}
                        var timer=System.Diagnostics.Stopwatch.StartNew();
                        ScopedEnterHarness.Wait(()=>done()||timer.Elapsed>=TimeSpan.FromSeconds(8),operation);
                        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
                        object? Member(object? value,string name)=>value?.GetType().GetField(name,members)?.GetValue(value)??value?.GetType().GetProperty(name,members)?.GetValue(value);
                        var lease=h.Get("_acceptedCellTab");
                        var origin=Member(lease,"MaterialsOriginReturn") as Func<bool>;
                        var current=Member(lease,"ImageCurrent") as Func<bool>;
                        var acceptedCount=Member(Member(lease,"Burst"),"Accepted") is System.Collections.IList items?items.Count:0;
                        var result=done();
                        Console.WriteLine($"WARM_QTY_STAGE {operation} pass={result} mode={h.Get("_visibleEstimateMode")} submitted={h.Submitted.Length} accepted={acceptedCount} offer={Member(lease,"InputPrefix") is not null} origin={origin?.Invoke()} image={Member(lease,"Image") is not null} image_current={current?.Invoke()} a={a.DisplayAmount} b={b.DisplayAmount} materials={panel.MatTileRevValue.Text} footer={((TextBlock)h.Page.FindName("MaterialsText")).Text}");
                        Check(result,operation);
                    }
                    Edit(0,"Кол-во","3");
                    WaitStage(()=>h.Submitted.Length==1 && panel.MatContractPreview.Visibility==Visibility.Visible &&
                        panel.MatTileRevValue.Text==Money.Format(start+10),"held Materials quantity and contract");

                    ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                    var estimateFooter=(TextBlock)h.Page.FindName("MaterialsText");
                    WaitStage(()=>a.DisplayAmount==30 && estimateFooter.Text==EstimateVisualPolicy.AmountText(start+10),
                        "Materials quantity painted on warm КП");
                    var saleColumn=kp.Columns.Single(c=>c.SortMemberPath=="price");
                    Check(ScopedEnterHarness.Begin(kp,b,qty) is null,"quantity prefix must not authorize every field on another root");
                    if(distinctQuantitySale)
                    {
                        var floor=h.Get("_materialsFeedObserved");h.Set("_materialsFeedObserved",null);
                        Check(ScopedEnterHarness.Begin(kp,b,saleColumn) is null,"stale Materials floor admitted KP sale");
                        h.Set("_materialsFeedObserved",floor);
                        var editor=ScopedEnterHarness.Begin(kp,b,saleColumn)??throw new Exception("Distinct KP price waits for Materials qty");
                        editor.Text="12";ScopedEnterHarness.Enter(kp);
                        WaitStage(()=>a.DisplayAmount==30 && b.DisplayAmount==24 &&
                            estimateFooter.Text==EstimateVisualPolicy.AmountText(start+14),"exact distinct A+B money before ACK");
                        Check(h.Submitted.Length==1,"successor submitted before first receipt");
                        if(firstUnknown)h.FinishCrossTab(1,true,false);
                        else
                        {
                            h.AckNext();WaitStage(()=>h.Submitted.Length==2,"ordered independent sale");
                            Check(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==b.Id && d.Target.Field=="price" &&
                                d.Expected.Value is 10d && d.Desired.Value is 12d),"successor did not use own native original");
                            h.FinishCrossTab(2,unknown,false);
                        }
                        Console.WriteLine($"PASS warm Materials quantity -> distinct KP sale before ACK; unknown={unknown}; firstUnknown={firstUnknown}");
                        return;
                    }
                    var currentFeed=h.Get("_materialsFeedObserved"); h.Set("_materialsFeedObserved",null);
                    Check(ScopedEnterHarness.Begin(kp,a,saleColumn) is null,"wrong feed acquired the quantity prefix");
                    h.Set("_materialsFeedObserved",currentFeed);
                    var priceEditor=ScopedEnterHarness.Begin(kp,a,saleColumn)??throw new Exception("Warm КП same-root price waits for Materials qty");
                    priceEditor.Text="12"; ScopedEnterHarness.Enter(kp);
                    Check(h.Submitted.Length==1 && a.PreviewQtyText==EstimateVisualPolicy.Quantity(3) && a.DisplayAmount==36,
                        "same root quantity and price must paint before first ACK");
                    if(returnBeforeLocal && thirdSummary) OpenThird();
                    else if(returnBeforeLocal)
                    {
                        h.ReturnBeforeLocal((RadioButton)h.Page.FindName("MaterialsModeTab"),tab,
                            ()=>rows[0].PendingAmountText==Money.Format(30) && panel.MatTileRevValue.Text==Money.Format(start+10));
                        if(firstUnknown)
                        {
                            h.FinishCrossTab(1,true,false);
                            Check(rows[0].PendingAmountText!=Money.Format(36) && panel.MatTileRevValue.Text!=Money.Format(start+16),
                                "unknown first COMMIT published a late dependent projection");
                            return;
                        }
                    }
                    ScopedEnterHarness.Wait(()=>estimateFooter.Text==EstimateVisualPolicy.AmountText(start+16),"same-root contract before quantity ACK");
                    if(!returnBeforeLocal) OpenThird();
                    ReturnToMaterials();
                    h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered КП price after Materials qty");
                    OpenThird(afterAck:true);
                    ReturnToMaterials(afterAck:true);
                    Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                        d.Target.Id==a.Id && d.Target.Field=="price" && d.Expected.Value is 10d && d.Desired.Value is 12d),
                        "quantity overlay must not replace the exact native price original");
                    h.FinishCrossTab(2,unknown,false);
                    Console.WriteLine($"PASS warm Materials qty → КП same-root price before ACK; unknown={unknown}");
                    return;
                }
                Edit(0,"Цена клиенту","12");
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatTileRevValue.Text==Money.Format(start+4),"held native Materials A price and prepared contract image");
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                var footer=(TextBlock)h.Page.FindName("MaterialsText");
                ScopedEnterHarness.Wait(()=>a.DisplayAmount==24 && footer.Text==EstimateVisualPolicy.AmountText(start+4),"A price on warm КП");
                var target=sameRoot?a:b;
                h.Set("_serverConflict",true);
                Check(ScopedEnterHarness.Begin(kp,target,qty) is null,"Conflict admits a cost → КП price prefix");
                h.Set("_serverConflict",false);
                var seen=h.Get("_materialsFeedObserved"); h.Set("_materialsFeedObserved",null);
                Check(ScopedEnterHarness.Begin(kp,target,qty) is null,"Foreign checkpoint lent its price");
                h.Set("_materialsFeedObserved",seen);
                var edit=ScopedEnterHarness.Begin(kp,target,qty)??throw new Exception("Warm КП qty waits for material A");
                edit.Text="3"; ScopedEnterHarness.Enter(kp);
                Check(h.Submitted.Length==1 && a.DisplayAmount==(sameRoot?36m:24m) && b.DisplayAmount==(sameRoot?20m:30m) &&
                    a.PreviewPriceText==EstimateVisualPolicy.Money(12),"A+B not painted before A ACK");
                if(returnBeforeLocal && thirdSummary) OpenThird();
                else if(returnBeforeLocal)
                    h.ReturnBeforeLocal((RadioButton)h.Page.FindName("MaterialsModeTab"),tab,
                        ()=>rows[0].PendingAmountText==Money.Format(24) && panel.MatTileRevValue.Text==Money.Format(start+4));
                ScopedEnterHarness.Wait(()=>footer.Text==EstimateVisualPolicy.AmountText(start+(sameRoot?16m:14m)),"A+B exact КП monetary footer while A held");
                if(!returnBeforeLocal) OpenThird();
                ReturnToMaterials();
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered КП qty after Materials A");
                OpenThird(afterAck:true);
                ReturnToMaterials(afterAck:true);
                Check(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==target.Id && d.Target.Field=="qty" &&
                    d.Expected.Value is 2d && d.Desired.Value is 3d) &&
                    h.Submitted[1].Intent.ClientSessionId==h.Session,"Reverse transfer lost native target or owner");
                h.FinishCrossTab(2,unknown,false);
                Console.WriteLine($"PASS warm Materials price → КП qty, real A+B amounts, receipt and own Undo; sameRoot={sameRoot}; unknown={unknown}");
                return;
            }
            if(saleFirst)
            {
                var saleColumn=kp.Columns.Single(c=>c.SortMemberPath=="price");
                var saleEditor=ScopedEnterHarness.Begin(kp,a,saleColumn)??throw new Exception("КП sale A unavailable");
                saleEditor.Text="12"; ScopedEnterHarness.Enter(kp);
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && a.DisplayAmount==24 &&
                    ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+4),"held КП price row and contract");
                ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
                ScopedEnterHarness.Wait(()=>rows[0].LinkedSaleSource?.Price==12 &&
                    panel.MatTileRevValue.Text==Money.Format(start+4),"warm Materials price before ACK");
                Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null,"price prefix cannot authorize every field on another root");
                if(distinctSaleQuantity)
                {
                    var qty=Column("Кол-во");var sale=Column("Цена клиенту");
                    var observed=h.Get("_materialsFeedObserved");h.Set("_materialsFeedObserved",null);
                    Check(ScopedEnterHarness.Begin(grid,rows[1],qty) is null,"stale Materials floor admitted independent quantity");
                    h.Set("_materialsFeedObserved",observed);
                    h.Set("_serverConflict",true);
                    Check(ScopedEnterHarness.Begin(grid,rows[1],qty) is null,"conflict admitted independent quantity");
                    h.Set("_serverConflict",false);
                    Edit(1,"Кол-во","3");
                    Check(h.Submitted.Length==1 && rows[0].PendingAmountText==Money.Format(24) &&
                        rows[1].PendingAmountText==Money.Format(30) && rows[1].PendingPurchaseAmount==Money.Format(9),
                        "distinct Materials quantity waited for KP sale or discarded the pending sale");
                    ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+14) &&
                        panel.MatContractPreview.Visibility==Visibility.Visible &&
                        panel.MatContractPreview.Text.Contains(Money.Format(start+14)),"held KP sale + distinct Materials quantity in native contract");
                    Check(ReferenceEquals(source,grid.ItemsSource) && rows[0].Source is {Price:10,Qty:2} &&
                        rows[1].Source is {Price:10,Qty:2} && ScopedEnterHarness.Begin(grid,rows[1],sale) is null,
                        "combined paint mutated originals or admitted overlapping input");
                    if(count==4)
                    {
                        h.Set("_serverConflict",true);
                        Check(ScopedEnterHarness.Begin(grid,rows[2],sale) is null,"conflict acquired third editor");
                        h.Set("_serverConflict",false);
                        void EnterAt(int ordinal,DataGridColumn column,string literal)
                        {
                            var box=ScopedEnterHarness.Begin(grid,rows[ordinal],column)??throw new InvalidOperationException("blocked editor "+ordinal);
                            box.Text=literal;ScopedEnterHarness.Enter(grid);
                        }
                        EnterAt(2,sale,"15");
                        ScopedEnterHarness.Wait(()=>rows[2].PendingAmountText==Money.Format(30) &&
                            panel.MatTileRevValue.Text==Money.Format(start+24),"third independent root pre-ACK canonical amount");
                        EnterAt(3,qty,"4");
                        ScopedEnterHarness.Wait(()=>rows[3].PendingAmountText==Money.Format(40) && rows[3].PendingPurchaseAmount==Money.Format(12) &&
                            panel.MatTileRevValue.Text==Money.Format(start+44) && panel.MatContractPreview.Visibility==Visibility.Visible &&
                            panel.MatContractPreview.Text.Contains(Money.Format(start+44)),"fourth independent root pre-ACK canonical contract and tile");
                        Check(h.Submitted.Length==1 && ReferenceEquals(grid.ItemsSource,source) &&
                            rows[0].PendingAmountText==Money.Format(24) && rows[1].PendingAmountText==Money.Format(30) &&
                            rows[2].PendingAmountText==Money.Format(30) && rows.Take(4).All(r=>r.Source is {Price:10,Qty:2}) &&
                            ScopedEnterHarness.Begin(grid,rows[0],qty) is null,"lost earlier paints/native originals or borrowed a pending root");
                        string[] fields=["price","qty","price","qty"];double[] afters=[12,3,15,4];
                        int dispatched=unknown?2:4;
                        for(var i=1;i<dispatched;i++)
                        {
                            h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==i+1,"next exact FIFO scalar "+i);
                        }
                        for(var i=0;i<dispatched;i++)
                            Check(h.Submitted[i].Intent.ClientSessionId==h.Session &&
                                h.Submitted[i].Intent.Changes.Any(d=>d.Target.Id==rows[i].PositionId && d.Target.Field==fields[i] &&
                                    d.Expected.MatchesNative(fields[i]=="qty"?2d:10d) && d.Desired.MatchesNative(afters[i])),"native operation/source "+i);
                        h.FinishCrossTab(dispatched,unknown,rejectMiddle);
                        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                        Check(history.Count==(unknown?1:4) && history.Select(x=>x.Command.Intent.OperationId).Distinct().Count()==history.Count &&
                            history.All(x=>x.Command.Adapter is SqlPurchasePriceKeyCommand numeric &&
                                numeric.CreateInverse(h.Session,x.Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
                                    x.Result.Receipt!.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before)))),
                            "missing own receipt/inverse or replayed rejected/unknown tail");
                        Console.WriteLine($"PASS held KP sale -> Materials qty/price/qty (four distinct roots); dispatched={dispatched}, unknown={unknown}, rejected={rejectMiddle}");
                        return;
                    }
                    if(firstUnknown)h.FinishCrossTab(1,true,false);
                    else
                    {
                        h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"quantity after owned sale receipt");
                        Check(h.Submitted[1].Intent.ClientSessionId==h.Session &&
                            h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==rows[1].PositionId && d.Target.Field=="qty" &&
                                d.Expected.Value is 2d && d.Desired.Value is 3d),"Materials quantity lost its native original");
                        h.FinishCrossTab(2,unknown,false);
                    }
                    Console.WriteLine($"PASS warm KP sale -> distinct Materials quantity before ACK; unknown={unknown}; firstUnknown={firstUnknown}");
                    return;
                }
                var currentFeed=h.Get("_materialsFeedObserved"); h.Set("_materialsFeedObserved",null);
                Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Кол-во")) is null,"foreign feed acquired the price prefix");
                h.Set("_materialsFeedObserved",currentFeed);
                Edit(0,"Кол-во","3");
                Check(h.Submitted.Length==1 && ReferenceEquals(source,grid.ItemsSource) &&
                    rows[0].PendingSaleText==Money.Format(12) && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                    rows[0].PendingAmountText==Money.Format(36) && rows[0].PendingPurchaseAmount==Money.Format(9),
                    "both actual native operands and joint cost must paint before price ACK");
                if(ExtraRoot()) return;
                if(returnBeforeLocal && !thirdSummary)
                    h.ReturnBeforeLocal((RadioButton)h.Page.FindName("EstimateModeTab"),(Border)h.Page.FindName("EstimateTablePanel"),
                        ()=>a.DisplayAmount==24 && ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+4),
                        estimateWorker:false);
                else if(!returnBeforeLocal) ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+16) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatContractPreview.Text.Contains(Money.Format(start+16)),"Materials tile and contract before price ACK");
                OpenThird();
                ReturnToEstimate();
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered Materials qty after КП sale");
                OpenThird(afterAck:true);
                ReturnToEstimate(afterAck:true);
                Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                    d.Target.Id==rows[0].PositionId && d.Target.Field=="qty" && d.Expected.Value is 2d && d.Desired.Value is 3d),
                    "same root quantity must use untouched native original");
                h.FinishCrossTab(2,unknown,false);
                Console.WriteLine($"PASS warm КП sale → Materials same-root qty, own receipts and joint amount before SQL; unknown={unknown}");
                return;
            }
            var box=ScopedEnterHarness.Begin(kp,a,kp.Columns.Single(c=>c.SortMemberPath=="qty"))??throw new Exception("КП qty A unavailable");
            box.Text="3"; ScopedEnterHarness.Enter(kp);
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && a.DisplayAmount==30 && ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+10),"КП A before held writer");
            ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
            ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+10) && rows[0].LinkedSaleSource?.Qty==3,"warm Materials exact A");
            if (sameRoot)
            {
                h.Set("_serverConflict",true);
                Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,"Conflict admits same-root prefix");
                h.Set("_serverConflict",false);
                var observed=h.Get("_materialsFeedObserved"); h.Set("_materialsFeedObserved",null);
                Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,"Foreign checkpoint admits same root");
                h.Set("_materialsFeedObserved",observed);
                Edit(0,"Цена клиенту","12");
                Check(h.Submitted.Length==1 && ReferenceEquals(source,grid.ItemsSource) &&
                    rows[0].PreviewQtyText==NumberText.QtyText(3) && rows[0].PendingAmountText==Money.Format(36) &&
                    rows[0].PendingPurchaseAmount==Money.Format(9),"same-root joint row must use both actual inputs before ACK");
                if(ExtraRoot()) return;
                if(returnBeforeLocal && !thirdSummary)
                {
                    h.ReturnBeforeLocal((RadioButton)h.Page.FindName("EstimateModeTab"),(Border)h.Page.FindName("EstimateTablePanel"),
                        ()=>a.DisplayAmount==30 && ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+10),
                        estimateWorker:false);
                    if(firstUnknown)
                    {
                        h.FinishCrossTab(1,true,false);
                        Check(a.DisplayAmount!=36 && ((TextBlock)h.Page.FindName("MaterialsText")).Text!=EstimateVisualPolicy.AmountText(start+16),
                            "unknown prefix published a late carried cost projection");
                        return;
                    }
                }
                else if(!returnBeforeLocal) ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+16) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatContractPreview.Text.Contains(Money.Format(start+16)),"same root Material tile and contract before quantity ACK");
                OpenThird();
                ReturnToEstimate();
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered same-root price after quantity");
                OpenThird(afterAck:true);
                ReturnToEstimate(afterAck:true);
                Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                    d.Target.Id==rows[0].PositionId && d.Target.Field=="price" && d.Expected.Value is 10d && d.Desired.Value is 12d),
                    "same root must use untouched native customer price, not borrowed quantity");
                h.FinishCrossTab(2,unknown,false);
                Console.WriteLine($"PASS warm КП qty → Materials same-root sale, exact joint row and contract before ACK; unknown={unknown}");
                return;
            }
            h.Set("_serverConflict",true);
            Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null,"Conflict must not borrow a warm visit");
            h.Set("_serverConflict",false);
            Edit(1,"Цена клиенту","12");
            ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+14),"A+B exact total before either SQL ACK");
            Check(h.Submitted.Length==1 && ReferenceEquals(source,grid.ItemsSource) && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                rows[0].PendingAmountText==Money.Format(30) && rows[1].PendingAmountText==Money.Format(24),"Both real entered values/amounts must survive the handoff");
            var targetTotal=start+14;
            for(var i=2;i<count;i++)
            {
                if(i==2)
                {
                    Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null &&
                        ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,"Tail must not overwrite A or B");
                    h.Set("_serverConflict",true);
                    Check(ScopedEnterHarness.Begin(grid,rows[i],Column("Цена клиенту")) is null,"Conflicting page admits tail");
                    h.Set("_serverConflict",false);
                    var visit=(int)h.Get("_materialsFeedVisit")!;
                    h.Set("_materialsFeedVisit",visit+1);
                    Check(ScopedEnterHarness.Begin(grid,rows[i],Column("Цена клиенту")) is null,"Another visit borrowed prefix");
                    h.Set("_materialsFeedVisit",visit);
                }
                if(i==count-1 && i>3)
                {
                    // Same count and same grid, but one middle paint no longer
                    // belongs to its ticket. Do not silently drop it from the proof.
                    var paints=(System.Collections.IDictionary)h.Get("_materialsSalePreviews")!;
                    object Key(int k)=>paints.Keys.Cast<object>().Single(o=>o is System.Runtime.CompilerServices.ITuple t && ReferenceEquals(t[0],rows[k]));
                    var key=Key(2);var keep=paints[key];paints[key]=paints[Key(3)];
                    try { Check(ScopedEnterHarness.Begin(grid,rows[i],Column("Цена клиенту")) is null,"Substituted middle paint admitted a new price"); }
                    finally { paints[key]=keep; }
                    Check(ScopedEnterHarness.Begin(grid,rows[3],Column("Цена клиенту")) is null,"Previously admitted middle root reopened");
                }
                Edit(i,"Цена клиенту",(11+i).ToString());
                targetTotal+=2*(i+1);
                Check(h.Submitted.Length==1 && rows[i].PendingAmountText==Money.Format(2*(11+i)),
                    "Real input waited for the held writer or did not immediately paint its amount "+i);
            }
            if(count>2)
            {
                ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(targetTotal) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains(Money.Format(targetTotal)),
                    "Complete row, tile and contract money before first SQL receipt");
                Check(ReferenceEquals(source,grid.ItemsSource) && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                    rows[0].PendingAmountText==Money.Format(30) &&
                    Enumerable.Range(1,count-1).All(i=>rows[i].PendingAmountText==Money.Format(2*(11+i))),
                    "Earlier ticket lost its display");
            }
            if(returnToKp)
            {
                var footer=(TextBlock)h.Page.FindName("MaterialsText");
                var originalIndex=(EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(h.Page)!;
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                ScopedEnterHarness.Wait(()=>a.DisplayAmount==30 && Enumerable.Range(1,count-1).All(i=>
                    originalIndex.MountedPosition(roots[i].Id)?.DisplayAmount==2*(11+i)) &&
                    footer.Text==EstimateVisualPolicy.AmountText(targetTotal),"return КП displays all admitted independent Materials prices");
                Check(h.Submitted.Length==1 && Enumerable.Range(1,count-1).All(i=>originalIndex.MountedPosition(roots[i].Id)?.Source.Price==10),
                    "return КП borrowed an editor or replaced exact native prices");
                ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
                ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(targetTotal) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains(Money.Format(targetTotal)),
                    "return Materials reuses canonical aggregate");
                Check(h.Submitted.Length==1 && ReferenceEquals(source,grid.ItemsSource),"return must not wait for SQL or replace the grid");
            }
            int expected=mixedAfter!=0 ? (rejectMiddle ? mixedAfter+1 : count+1) : rejectMiddle ? (count+1)/2 : count;
            for(var i=1;i<expected;i++)
            {
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==i+1,"next ordered native price "+i);
                Check(h.Submitted[i].Intent.Changes.Any(d=>d.Target.Id==rows[i].PositionId && d.Target.Field=="price") &&
                    h.Submitted[i].Intent.ClientSessionId==h.Session && h.Submitted.Select(c=>c.Intent.OperationId).Distinct().Count()==i+1,
                    "Incorrect native operation/session/order");
                if(i==1 && count>2) Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,
                    "First ACK must not grant an overlapping editor");
                if(i==mixedAfter)
                {
                    var prefix=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
                    ScopedEnterHarness.Wait(()=>prefix.Count==i,"collector published exact ordered ACK head");
                    var epoch=h.Get("_scopedCellReadbackEpoch");h.Set("_scopedCellReadbackEpoch",Guid.NewGuid());
                    try { Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null,"Foreign ACK epoch admitted D"); }
                    finally { h.Set("_scopedCellReadbackEpoch",epoch); }
                    var keys=prefix.Keys.Cast<object>().ToArray();var evidence=prefix[keys[0]];
                    if(keys.Length>1) prefix[keys[0]]=prefix[keys[1]]; else prefix.Remove(keys[0]);
                    try { Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null,"Missing/substituted native ACK admitted D"); }
                    finally { prefix[keys[0]]=evidence; }
                    h.Set("_serverConflict",true);
                    Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null,"Conflicting mixed head admitted D");
                    h.Set("_serverConflict",false);
                    Edit(count,"Цена клиенту","31"); targetTotal+=42;
                    Check(h.Submitted.Length==i+1 && rows[count].PendingAmountText==Money.Format(62),
                        "Waiting for a pending SQL operation before painting the independent native price");
                    ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(targetTotal) &&
                        panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains(Money.Format(targetTotal)),
                        "Shared row/tile/contract projection of ACK head and pending tail");
                    Check(prefix.Count==i && h.Submitted.Length==i+1 && ReferenceEquals(source,grid.ItemsSource) &&
                        rows[0].PendingAmountText==Money.Format(30) && Enumerable.Range(1,count-1).All(j=>
                            rows[j].PendingAmountText==Money.Format(2*(11+j))),"Mixed series lost native A, pending tail or receipt order");
                }
            }
            if(resume)
            {
                h.AckNext();
                var parked=h.HoldConfirmedReadback();
                var proof=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
                Check(proof.Count==count && ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null &&
                    !parked.IsCancellationRequested,"An overlapping editor consumed the parked reader");
                var key=proof.Keys.Cast<object>().First();var saved=proof[key];
                proof.Remove(key);
                try { Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null && !parked.IsCancellationRequested,
                    "Missing retained receipt consumed the parked reader"); }
                finally { proof.Add(key,saved); }
                h.Set("_serverConflict",true);
                Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null && !parked.IsCancellationRequested,
                    "Conflicting visit consumed the parked reader");
                h.Set("_serverConflict",false);
                var next=ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту"))??throw new Exception("Own readback blocks fresh native price");
                Check(parked.IsCancellationRequested && ReferenceEquals(source,grid.ItemsSource),"Editor did not supersede its own reader");
                next.Text="31"; ScopedEnterHarness.Enter(grid); expected++;
                Check(rows[count].PendingAmountText==Money.Format(62) && proof.Count==count,
                    "New price did not paint before the prior reader had to relinquish its worker");
                h.FinishObsoleteRead(parked);
                targetTotal+=42;
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==expected && panel.MatTileRevValue.Text==Money.Format(targetTotal) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains(Money.Format(targetTotal)),
                    "Complete post-ACK money from exact prefix plus new price");
                Check(h.Submitted[^1].Intent.Changes.Any(d=>d.Target.Id==rows[count].PositionId && d.Target.Field=="price") &&
                    rows[count].PendingAmountText==Money.Format(62) && rows[0].PendingAmountText==Money.Format(30) &&
                    Enumerable.Range(1,count-1).All(i=>rows[i].PendingAmountText==Money.Format(2*(11+i))) && proof.Count==count,
                    "Tail lost the prefix, its actual receipt, or its own address");
            }
            h.FinishCrossTab(expected,unknown,rejectMiddle);
            Console.WriteLine($"PASS warm КП qty → Materials price: exact pending amounts, FIFO and receipt owner; tickets={count}, failure={unknown}, rejectMiddle={rejectMiddle}, resumed={resume}, mixedAfter={mixedAfter}");
            return;
        }
        Edit(0,"Пометки","один"); ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"first actual Materials note");
        Edit(1,"Кол-во","5"); Edit(2,"Пометки","два");
        ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(110),"Materials tile before first SQL receipt");
        Check(h.Submitted.Length==1 && rows[0].PendingNoteText=="один" && rows[2].PendingNoteText=="два" &&
            rows[1].PendingAmountText==Money.Format(50) && ReferenceEquals(source,grid.ItemsSource),
            "Independent typed inputs and aggregate must be visible while the first note is held.");
        h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"quantity after note");
        h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"second note after quantity"); h.AckNext();
        var read=h.HoldConfirmedReadback();
        Edit(3,"Цена клиенту","12"); ScopedEnterHarness.Wait(()=>h.Submitted.Length==4,"Materials writer after held ACK/readback");
        Check(read.IsCancellationRequested && ReferenceEquals(source,grid.ItemsSource) && rows[3].PendingAmountText==Money.Format(24),
            "An unpublished own readback must yield to the next independent editor, without erasing its source.");
        var pair=h.Submitted.Where(c=>c.Adapter is SqlSchema32NoteCommand).Select(c=>((SqlSchema32NoteCommand)c.Adapter,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))))).ToArray();
        var after=notes.ToDictionary(k=>k.Key,k=>k.Value);
        foreach(var (_,receipt) in pair)
        {
            var d=receipt.Changes.Single(); var k=(d.Target.Id,d.Target.Field);
            after[k]=after[k].WithConfirmedValue(d.After);
        }
        Check(EstimateView.ConfirmMaterialNoteSeries(pair,after,h.Nonce,h.Cursor,h.Session,true)?.Count==2 &&
            EstimateView.ConfirmMaterialNoteSeries(pair,notes,h.Nonce,h.Cursor,h.Session,true) is null &&
            EstimateView.ConfirmMaterialNoteSeries([pair[0],pair[0]],after,h.Nonce,h.Cursor,h.Session,true) is null &&
            EstimateView.ConfirmMaterialNoteSeries(pair,after,h.Nonce,h.Cursor,Guid.NewGuid(),true) is null,
            "The complete note series requires every distinct own receipt and the matching fresh native postimage.");
        h.FinishObsoleteRead(read);
        h.AckNext();
        Console.WriteLine("PASS Materials: native notes, qty and price, real Enter, immediate row/tile, held writer and owned readback, complete note receipts.");
    }
}
