using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A1966/A1971: the existing actual toolbar, preview, confirmation and own
// history route on separately installed and officially opted-in test copies.
internal static partial class RuntimeFinalQaRateTransferChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_RATE_TRANSFER_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private static string Database=>_natural?.Database??_retained?.Database??"GmcSmetaPilot_Test_Dot_FinalQA_Rate_20261227A";
    private static string Deployment=>_natural?.Deployment??_retained?.Deployment??"9eb3e85547dd4299a076b11fd8b88fee";
    private static Guid DatabaseGuid=>_natural?.DatabaseGuid??_retained?.DatabaseGuid??Guid.Parse("0d70d2fc-6149-4449-a4d0-31e11981d395");
    private static Guid Epoch=>_natural?.Epoch??_retained?.Epoch??Guid.Parse("b862ed5e-f18f-4eb5-a9f8-c5ad7b29dd84");
    private static int Source=>_natural?.Source??_retained?.Source??6;
    private static int Target=>_natural?.Target??_retained?.Target??7;
    private static int SourceObject=>_natural?.SourceObject??_retained?.SourceObject??3;
    private static int ObjectId=>_natural?.TargetObject??_retained?.TargetObject??3;
    private static int Donor=>_natural?.Donor??_retained?.Donor??3240;
    private static int Recipient=>_natural?.Recipient??_retained?.Recipient??3239;
    private static int SourcePositions=>_natural?.SourcePositions??_retained?.SourcePositions??30;
    private static int TargetPositions=>_natural?.TargetPositions??_retained?.TargetPositions??18;
    private static bool Retained=>_retained is not null;
    private static bool ExplicitRetained=>_retained?.PreserveSuppliers==true;
    private static bool AbsentRetained=>_retained?.TargetProcurementAbsent==true;
    private static double? Before=>WorkTransfer?_natural!.TargetCost:SaleTransfer?_natural!.TargetPrice:Retained?_retained!.TargetPrice:4500d;
    private static double After=>WorkTransfer?_natural!.SourceCost:SaleTransfer?_natural!.SourcePrice!.Value:_retained?.SourcePrice??19950d;
    private static int RateField=>WorkTransfer?RateFields.WorkCost:Retained?RateFields.PurchasePrice:RateFields.Price;
    private static string PriceField=>WorkTransfer?"work_cost":Retained?"purchase_price":"price";
    private sealed record RateLeg(int Field,string Column,double? Before,double After);
    private static RateLeg[] Legs=>WorkTransfer ? [new(RateField,PriceField,Before,After),new(RateFields.WorkSell,"work_sell",_natural!.TargetSell,_natural.SourceSell)] :
        [new(RateField,PriceField,Before,After)];
    private static decimal? Display(double? value)=>value is double d?Money.FromDouble(d):null;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",NaturalTransfer?$"rate-{_natural!.Mode}-{DatabaseGuid:N}-attempt.json":Retained?$"rate-retained-{DatabaseGuid:N}-attempt.json":"finalQARateA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_RATE: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES", "explicit disposable rate test required");
        if(Environment.GetEnvironmentVariable(RetainedManifestFlag) is {Length:>0} manifest)
        {
            if(catalog.StartsWith("GmcSmetaPilot_Test_Dot_RateWork_",StringComparison.Ordinal)||
                catalog.StartsWith("GmcSmetaPilot_Test_Dot_RateSale_",StringComparison.Ordinal))
                RequireNaturalTarget(manifest,catalog,guid,deployment,epoch,document);
            else RequireRetainedTarget(manifest,catalog,guid,deployment,epoch,document);
        }
        else Need(!Retained&&!NaturalTransfer,"reviewed fixture selector lost");
        Need(catalog==Database&&guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Target&&!File.Exists(AttemptPath),
            "exact fresh reviewed optional rate-transfer fixture required; never replay");
    }
    private static object? F(object? instance,string name)=>instance?.GetType().GetField(name,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(name,Members)?.GetValue(instance);
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsEnabled,"actual button inaccessible "+button.Name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Source,RuntimeKpPhaseMenuChecks.Native Target,
        EstimateDocument TargetDto,IReadOnlySet<string> Kinds,string? RawCollateralProof);
    private static Native Read(string cs,string nonce)
    {
        RuntimeKpPhaseMenuChecks.Native ReadHeader(bool donor)=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,
            Database,DatabaseGuid,Epoch,document:donor?Source:Target,objectId:donor?SourceObject:ObjectId,positions:donor?SourcePositions:TargetPositions);
        var a=ReadHeader(true);var b=ReadHeader(false);
        Need(a.Journal==b.Journal&&a.Cursor.IsSameCompletedCheckpoint(b.Cursor)&&
            SqlServerRateTransfer.IsOwnedOrdinaryRateKp(a.Metadata)&&SqlServerRateTransfer.IsOwnedOrdinaryRateKp(b.Metadata),
            "native ordinary pair or checkpoint differs");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var checkpoint=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(checkpoint.IsSameCompletedCheckpoint(b.Cursor)&&kinds.Contains(SqlServerRateTransfer.OwnedCommand.FixtureKind)&&
            !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_area_by_system")&&!kinds.Contains("fixture32_empty_kp_to_trash"),
            "only explicitly enabled rate extension may be present");
        var dto=EstimateReader.LoadSqlAsync(conn,Target,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        Need(dto.ContractId==Target&&dto.Positions==TargetPositions&&!dto.Locked&&!dto.MoneyFromStages,"target native DTO differs");
        string? proof=NaturalTransfer?ReadNaturalProof(conn,tx):Retained?ReadRetainedProof(conn,tx):null;
        tx.Commit();return new(a,b,dto,kinds,proof);
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var baseline=Read(cs,nonce);
        var legs=Legs;
        SqlWriteTarget SourceTarget(RateLeg leg)=>new(SqlWriteEntity.Position,Donor,leg.Column);
        SqlWriteTarget RecipientTarget(RateLeg leg)=>new(SqlWriteEntity.Position,Recipient,leg.Column);
        double? Value(RateLeg leg,bool applied)=>applied?leg.After:leg.Before;
        var expectedTargets=legs.ToDictionary(RecipientTarget);
        SqlWriteValue Cell(SqlLinkedFinancialGraph.Snapshot graph,int id,string field)=>graph.Cells[new(SqlWriteEntity.Position,id,field)];
        var sg=baseline.Source.Graph;var tg=baseline.Target.Graph;
        Need(baseline.Source.Journal==0&&baseline.Target.Journal==0&&legs.All(l=>sg.Cells[SourceTarget(l)].MatchesNative(l.After)&&tg.Cells[RecipientTarget(l)].MatchesNative(l.Before)),
            "pristine checkpoint and exact original prices required");
        if(NaturalTransfer)RequireNaturalOriginal(sg,tg,baseline.TargetDto);
        else if(Retained)RequireRetainedOriginal(sg,tg);
        else Need(Cell(sg,Donor,"system_id").MatchesNative(307L)&&Cell(tg,Recipient,"system_id").MatchesNative(308L)&&
            Cell(sg,Donor,"name").Equals(Cell(tg,Recipient,"name"))&&Cell(sg,Donor,"unit").Equals(Cell(tg,Recipient,"unit"))&&
            Cell(sg,Donor,"formulas").MatchesNative("")&&Cell(tg,Recipient,"formulas").MatchesNative("")&&
            Cell(sg,Donor,"qty").MatchesNative(1d)&&Cell(tg,Recipient,"qty").MatchesNative(8d),
            "exact original native pair or pristine checkpoint differs");
        if(Retained||NaturalTransfer)Directory.CreateDirectory(Path.GetDirectoryName(AttemptPath)!);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Source,Target,Donor,Recipient,Retained,ExplicitRetained,AbsentRetained,WorkTransfer,SaleTransfer,Before,Legs=legs,StartedUtc=DateTime.UtcNow});
            marker.Flush(true); // Once consumed, failures/unknown commits are never replayed.
        }

        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        object? M(string name)=>F(page,name);
        var session=(Guid)M("_scopedSession")!;
        var button=(Button)page.FindName("TransferRatesButton");
        bool Current()=>main.IsCurrentEstimatePage(Target,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate");
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Guard()=>typeof(EstimateView).GetMethod("CanOpenScopedRateTransfer",Members)!.Invoke(page,null) is true;
        bool Idle()=>Current()&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!Failed()&&
            M("_scopedRateTransferOpen") is false;
        bool Ready()=>Idle()&&M("_materialsPrewarmScheduled") is false&&Guard()&&button.IsVisible&&button.IsEnabled;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(string phase,Func<bool> until)
        {
            try{Program.PumpUntil(()=>Failed()||until(),phase);}
            finally{if(Failed()||!until())Console.WriteLine($"FINAL_QA_RATE_WAIT phase={phase} current={Current()} guard={Guard()} "+
                $"toolbar={button.IsEnabled} tooltip=<{button.ToolTip}> transfer={page.CanTransferDocument} prewarm={M("_materialsPrewarmScheduled")} "+
                $"opening={M("_scopedRateTransferOpen")} busy={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} "+
                $"recovery={page.HasCellRecovery} status=<{((TextBlock)main.FindName("StatusText")).Text}>");}
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        void Frame(bool applied,long journal)
        {
            var a=Read(cs,nonce);
            Need(a.Source.Journal==journal&&a.Target.Journal==journal&&a.Kinds.SetEquals(baseline.Kinds)&&
                a.Source.Basis.Identity.SameNative(baseline.Source.Basis.Identity)&&a.Source.Basis.Controls==baseline.Source.Basis.Controls&&
                a.Source.Metadata==baseline.Source.Metadata&&a.Target.Basis.Identity.SameNative(baseline.Target.Basis.Identity)&&
                a.Target.Basis.Controls==baseline.Target.Basis.Controls&&a.Target.Metadata==baseline.Target.Metadata&&
                SqlLinkedFinancialGraph.Same(sg,a.Source.Graph)&&a.Target.Graph.Cells.Count==tg.Cells.Count&&
                a.RawCollateralProof==baseline.RawCollateralProof&&(!Retained&&!WorkTransfer||a.TargetDto.Totals==baseline.TargetDto.Totals)&&
                (!SaleTransfer||SaleTotalsMatch(baseline.TargetDto,a.TargetDto,applied))&&
                tg.Cells.All(p=>a.Target.Graph.Cells.TryGetValue(p.Key,out var value)&&
                    (expectedTargets.TryGetValue(p.Key,out var leg)?value.MatchesNative(Value(leg,applied)):value.Equals(p.Value)))&&
                Current()&&M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(a.Target.Cursor)&&
                M("_estimate") is EstimateDocument shown&&shown.ContractId==Target&&shown.Totals==a.TargetDto.Totals&&
                (WorkTransfer||((Retained?shown.Rows.Single(r=>!r.IsSystem&&r.Id==Recipient).PurchasePrice:shown.Rows.Single(r=>!r.IsSystem&&r.Id==Recipient).Price)==Display(Value(legs[0],applied))&&
                (Retained?a.TargetDto.Rows.Single(r=>!r.IsSystem&&r.Id==Recipient).PurchasePrice:a.TargetDto.Rows.Single(r=>!r.IsSystem&&r.Id==Recipient).Price)==Display(Value(legs[0],applied)))),
                "exact donor/recipient graph, header/checkpoint or visible native price/totals differs");
            var labels=EstimateView.FormatEstimateMoneyLabels(a.TargetDto,provisional:false);
            Need(((TextBlock)page.FindName("TotalText")).Text==labels.Total&&((TextBlock)page.FindName("MaterialsText")).Text==labels.Materials,
                "actual visible financial footer differs");
            Console.WriteLine($"FINAL_QA_RATE_FRAME journal={journal} donor_cells={a.Source.Graph.Cells.Count} recipient_cells={a.Target.Graph.Cells.Count} "+
                $"donor={string.Join(",",legs.Select(l=>$"{l.Column}:{l.After:R}"))} recipient={string.Join(",",legs.Select(l=>$"{l.Column}:{Value(l,applied)?.ToString("R")??"NULL"}"))} total={a.TargetDto.Totals.Total} formula_unchanged=true owner_current=true retained_collateral={Retained||NaturalTransfer}");
        }
        Wait("current target naturally settled and admitted command enabled",Ready);Frame(false,0);
        Need(History().Length==0&&History(false).Length==0&&M("_scopedFeedKinds") is IReadOnlySet<string> shownKinds&&
            shownKinds.Contains(SqlServerRateTransfer.OwnedCommand.FixtureKind),"optional toolbar not backed by displayed native capability");
        // Both existing affordances must agree on actual admission before use.
        var more=(Button)page.FindName("MoreActionsButton");
        var actions=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
        var transfer=actions.Items.OfType<MenuItem>().Single(i=>i.Header is string s&&s.StartsWith("Скопировать расценки",StringComparison.Ordinal));
        Need(actions.IsOpen&&ReferenceEquals(actions.PlacementTarget,more)&&transfer.IsEnabled&&button.IsEnabled,"toolbar/menu admission differs");
        actions.IsOpen=false;

        bool reviewed=false,saved=false,cancelPrompt=false;Exception? error=null;
        CostTabToolbarChecks.OpenModal<RateTransferDialog>(()=>Click(button),dialog=>
        {
            try
            {
                var owned=F(dialog,"_owned") as RateTransferDialog.OwnedSession
                    ??throw new InvalidOperationException("actual rate modal is not owned");
                Need(dialog.Owner==main&&Current()&&owned.Session==session&&owned.Ready()&&owned.SourceCurrent(Source)&&
                    M("_scopedRateTransferOpen") is true&&!dialog.WriteAttempted,"actual modal owner/source/session differs");
                Need(dialog.AllObjects.IsChecked!=true&&dialog.SmrCheck.IsChecked==false&&dialog.MaterialsCheck.IsChecked!=true,
                    "review starts in ordinary same-object sale mode");
                if(Retained||NaturalTransfer)
                {
                    Need(dialog.AllObjects.IsVisible&&!dialog.SourceCombo.Items.Cast<object>().Any(o=>F(o,"Id") is int id&&id==Source),"foreign donor must not be selectable before explicit cross-object review");
                    dialog.AllObjects.IsChecked=true;
                    if(WorkTransfer)dialog.SmrCheck.IsChecked=true;
                    else if(Retained)dialog.MaterialsCheck.IsChecked=true;
                }
                dialog.SourceCombo.SelectedItem=dialog.SourceCombo.Items.Cast<object>().Single(o=>F(o,"Id") is int id&&id==Source);
                Need(F(dialog.SourceCombo.SelectedItem,"Id") is int sourceId&&sourceId==Source,"actual source choice differs");
                dialog.OverwriteCheck.IsChecked=!Retained||ExplicitRetained;
                Need(F(dialog,"_fields") is int[] fields&&fields.SequenceEqual(legs.Select(l=>l.Field))&&
                    (dialog.SmrCheck.IsChecked==true)==WorkTransfer&&(dialog.MaterialsCheck.IsChecked==true)==Retained,
                    "exact selected rate mode and fields required");
                Click(dialog.CheckButton);
                Program.PumpUntil(()=>F(dialog,"_ownedOriginal") is SqlServerRateTransfer.OwnedOriginal||!owned.Ready(),"native rate preview");
                var original=F(dialog,"_ownedOriginal") as SqlServerRateTransfer.OwnedOriginal
                    ??throw new InvalidOperationException("native preview refused: "+dialog.InfoText.Text);
                Need(original.Nonce==nonce&&original.Epoch==Epoch&&original.Data.Source.Id==Source&&original.Data.Target.Id==Target&&
                    original.SourceObject==SourceObject&&original.TargetObject==ObjectId&&original.SourceCompany==2&&original.TargetCompany==2&&
                    original.HasOwnedOrdinaryRatePair(Donor,Recipient)&&
                    !original.Data.ProtectedPrices.Contains(Recipient)&&original.Data.Source.Vat==original.Data.Target.Vat&&
                    (NaturalTransfer?NaturalOriginalPreview(original):Retained?original.HasOwnedPurchaseRatePair(Donor,Recipient)&&original.Rows[Donor].PurchasePrice==After&&original.Rows[Recipient].PurchasePrice==Before&&
                        original.Rows[Donor].RetainedPlan?.SupplierName==_retained!.SourceSupplierName&&original.Rows[Recipient].RetainedPlan?.SupplierName==_retained!.TargetSupplierName&&
                        original.Rows[Donor].Supplier==_retained!.SourceSupplier&&original.Rows[Recipient].Supplier==_retained!.TargetSupplier&&
                        original.Rows[Donor].ProcurementId==_retained!.SourceProcurement&&original.Rows[Recipient].ProcurementId==_retained!.TargetProcurement&&
                        (AbsentRetained?original.Rows[Recipient] is {CanCreatePurchase:true,ProcurementId:null,Supplier:null,RetainedPlan:null,UpdatedBy:null,UpdatedAt:null}:
                            original.Rows[Recipient].RetainedPlan is {HistoryProof.Length:64} retainedPlan&&retainedPlan.FactPrice==_retained!.TargetFact)&&
                        original.Rows[Donor].Formulas is (null or "")&&original.Rows[Recipient].Formulas is (null or ""):
                        original.HasOwnedCustomerPriceFormulaPair(Donor,Recipient)&&original.Rows[Donor].Price==After&&original.Rows[Recipient].Price==Before&&
                        original.Rows[Donor].Formulas==""&&original.Rows[Recipient].Formulas==""),
                    "native preview pair/identity/amount/formula/protection differs");
                RatePreviewRow Row()=>dialog.PreviewGrid.Items.OfType<RatePreviewRow>().Single(r=>r.Row.Source.Id==Donor);
                var row=Row();var recipient=original.Data.Target.Rows.Single(r=>r.Id==Recipient);
                Need(row.Row.Source.Key==recipient.Key&&RateTransfer.Compatible(row.Row.Source,recipient)&&
                    legs.All(l=>row.Row.Source.Rate(l.Field)==Display(l.After)&&recipient.Rate(l.Field)==Display(l.Before)),
                    "actual displayed source/target identities and rates differ");
                dialog.PreviewGrid.SelectedItem=row;
                if(row.Row.Target is null)
                {
                    Need(!row.Row.Exact&&row.NeedsReview&&!dialog.ApplyButton.IsEnabled&&dialog.ChooseButton.IsEnabled,
                        "unreviewed cross-system row must not be writable");
                    // Pick the exact reviewed physical recipient through the
                    // actual existing modal, never set the internal manual map.
                    CostTabToolbarChecks.OpenModal<Window>(()=>Click(dialog.ChooseButton),picker=>
                    {
                        try
                        {
                            Need(picker.Owner==dialog&&picker.Title=="Выбрать позицию в смете","unexpected owned picker");
                            var choices=CostTabToolbarChecks.Walk<ComboBox>(picker).Single();
                            var ok=CostTabToolbarChecks.Walk<Button>(picker).Single(b=>!b.IsCancel);
                            Need(!ok.IsEnabled,"implicit physical target choice");
                            choices.SelectedItem=choices.Items.Cast<object>().Single(o=>F(o,"Id") is int id&&id==Recipient);
                            Need(ok.IsEnabled,"exact target choice did not enable actual button");
                            Click(ok);
                        }
                        catch(Exception ex){error=ex;if(picker.Owner==dialog)picker.Close();}
                    });
                    Need(error is null,"manual picker refused: "+error?.Message);
                    row=Row();
                }
                if(ExplicitRetained)
                {
                    Need(dialog.KeepSuppliersCheck.IsVisible&&dialog.KeepSuppliersCheck.IsChecked!=true&&dialog.OverwriteCheck.IsChecked==true&&
                        row.Row.Target?.Id==Recipient&&row.Row.SupplierChange==_retained!.SourceSupplierName&&
                        row.Row.Changes.SequenceEqual([(RateField,Display(After)!.Value)]),"default combined preview must offer both the selected price and supplier");
                    int generation=(int)F(dialog,"_previewGeneration")!;
                    dialog.KeepSuppliersCheck.IsChecked=true;
                    Need(ReferenceEquals(F(dialog,"_ownedOriginal"),original)&&F(dialog,"_previewGeneration") is int current&&current>generation&&
                        dialog.PreviewGrid.SelectedItems.Count==0&&!dialog.ApplyButton.IsEnabled&&!dialog.WriteAttempted,
                        "price-only switch must reuse the prepared native snapshot and invalidate selection without a write");
                    row=Row();
                    Frame(false,0);
                    Console.WriteLine("FINAL_QA_RATE_EXPLICIT_MODE combined_supplier_offer=true retained_supplier=true same_capture=true selection_invalidated=true journal=0");
                }
                Need(row.Row.Target?.Id==Recipient&&row.Row.Changes.SequenceEqual(legs.Select(l=>(l.Field,Display(l.After)!.Value)))&&
                    row.Row.SupplierChange is null&&!row.Row.ZeroReview&&(!Retained||original.KeepsReviewedSupplier(row.Row,ExplicitRetained,ExplicitRetained))&&
                    (row.Row.Exact||F(dialog,"_manual") is Dictionary<int,int> manual&&manual.Count==1&&manual.GetValueOrDefault(Donor)==Recipient),
                    "actual reviewed preview not exact single physical recipient and price");
                dialog.PreviewGrid.SelectedItem=row;
                Need(dialog.PreviewGrid.SelectedItems.Count==1&&ReferenceEquals(dialog.PreviewGrid.SelectedItem,row)&&
                    dialog.ApplyButton.IsEnabled&&!dialog.WriteAttempted,"single reviewed selection not admitted");
                reviewed=true;
                Console.WriteLine($"FINAL_QA_RATE_PREVIEW donor={Donor} recipient={Recipient} auto_exact={row.Row.Exact} "+
                    $"manual={!row.Row.Exact} work_transfer={WorkTransfer} sale_cross_object={SaleTransfer} before={string.Join(",",legs.Select(l=>l.Before))} after={string.Join(",",legs.Select(l=>l.After))} actual_selection=1");
                Frame(false,0);
                void Confirm(bool accept)
                {
                    bool seen=false;Exception? confirmationError=null;
                    CostTabToolbarChecks.OpenModal<Window>(()=>Click(dialog.ApplyButton),w=>
                    {
                        try
                        {
                            Need(w.Owner==dialog&&w.Title=="Подтвердить перенос","unexpected confirmation owner or caption");
                            var text=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(w).Select(t=>t.Text));
                            var controls=CostTabToolbarChecks.Walk<Button>(w).ToArray();
                            Need(text.Contains($"Из: {row.Row.Source.SystemLabel} · {row.Row.Source.Name}",StringComparison.Ordinal),
                                "confirmation missing exact donor row");
                            Need(text.Contains($"В: {recipient.SystemLabel} · {recipient.Name}",StringComparison.Ordinal),
                                "confirmation missing exact recipient row");
                            if(WorkTransfer)
                            {
                                var workCulture=System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
                                foreach(var workLeg in legs)
                                    Need(text.Contains($"{RateFields.Short[workLeg.Field]}: {Display(workLeg.Before)!.Value.ToString("0.######",workCulture)} → {Display(workLeg.After)!.Value.ToString("0.######",workCulture)}",StringComparison.Ordinal),
                                        "confirmation missing exact work cost/sale pair: "+workLeg.Column);
                                Need(!text.Contains("Поставщик:",StringComparison.Ordinal)&&!text.Contains("Поставщик останется:",StringComparison.Ordinal),"work mode confirmation must not offer a supplier change");
                            }
                            else if(Retained)
                            {
                                var fixture=_retained!;
                                var culture=System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
                                string before=Display(Before)?.ToString("0.######",culture)??"пусто";
                                string after=Display(After)!.Value.ToString("0.######",culture);
                                string targetSupplier=AbsentRetained?"\u2014":$"{fixture.TargetSupplierName} (№{fixture.TargetSupplier})";
                                Need(text.Contains($"{RateFields.Short[RateField]}: {before} → {after}",StringComparison.Ordinal),
                                    "confirmation missing exact purchase price pair");
                                Need(text.Contains($"Цена от {fixture.SourceSupplierName} (№{fixture.SourceSupplier}). Поставщик останется: {targetSupplier}.",StringComparison.Ordinal),
                                    "confirmation missing exact retained native supplier or absence caption");
                            }
                            else
                            {
                                var saleCulture=System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
                                Need(text.Contains($"{RateFields.Short[RateFields.Price]}: {Display(Before)!.Value.ToString("0.######",saleCulture)} → {Display(After)!.Value.ToString("0.######",saleCulture)}",StringComparison.Ordinal),
                                    "confirmation missing exact customer price pair");
                                if(SaleTransfer)Need(!text.Contains("Поставщик:",StringComparison.Ordinal)&&!text.Contains("Поставщик останется:",StringComparison.Ordinal),
                                    "sale-only confirmation must not offer supplier changes");
                            }
                            Need(controls.Length==2&&controls.Count(b=>b.IsDefault)==1&&Equals(controls.Single(b=>b.IsDefault).Content,"Нет")&&
                                controls.Count(b=>Equals(b.Content,"Да"))==1&&controls.Count(b=>Equals(b.Content,"Нет"))==1,
                                "confirmation missing unique Yes/No buttons and safe default No");
                            seen=true;Click(controls.Single(b=>Equals(b.Content,accept?"Да":"Нет")));
                        }
                        catch(Exception ex){confirmationError=ex;if(w.Owner==dialog)w.Close();}
                    });
                    Need(seen&&confirmationError is null,"exact confirmation refused: "+confirmationError?.Message);
                }
                Confirm(false);
                Need(dialog.IsVisible&&!dialog.WriteAttempted&&dialog.ApplyButton.IsEnabled&&
                    ReferenceEquals(dialog.PreviewGrid.SelectedItem,row),"No did not retain the same exact preview");
                Frame(false,0);cancelPrompt=true;
                Console.WriteLine("FINAL_QA_RATE_CANCEL actual_default_no=true journal_delta=0 native_graph_unchanged=true");
                Confirm(true);Program.PumpUntil(()=>!dialog.IsVisible||Failed(),"actual price-only transfer handoff");
                Need(dialog.WriteAttempted&&!Failed(),"actual confirmed transfer not admitted");
                saved=true;
            }
            catch(Exception ex){error=ex;if(dialog.Owner==main&&dialog.IsVisible)dialog.Close();}
        });
        Need(error is null&&reviewed&&cancelPrompt&&saved,"actual rate modal failed: "+error?.Message);
        Wait("price transfer authoritative receipt",()=>Ready()&&History().Length==1&&History(false).Length==0);
        Frame(true,1);
        var operations=new HashSet<Guid>();
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool beforeApplied,bool afterApplied)
        {
            var cmd=step.Command;
            Need(cmd.Adapter is SqlServerRateTransfer.OwnedCommand ownedCommand&&ownedCommand.SourceId==Source&&operations.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.Count==legs.Length&&legs.All(l=>cmd.Intent.Changes.Count(c=>c.Target==RecipientTarget(l)&&
                    c.Expected.MatchesNative(Value(l,beforeApplied))&&c.Desired.MatchesNative(Value(l,afterApplied)))==1),"wrong native rate command");
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            Need((!Retained&&!NaturalTransfer||receipt.GeneratedIdentity is null)&&receipt.Changes.Count==legs.Length&&legs.All(l=>receipt.Changes.Count(c=>
                c.Target==RecipientTarget(l)&&c.Before.MatchesNative(Value(l,beforeApplied))&&c.After.MatchesNative(Value(l,afterApplied)))==1),"wrong confirmed rate receipt image");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
            Need(((SqlServerRateTransfer.OwnedCommand)cmd.Adapter).MatchesTargetReadback(conn,tx,Target,Epoch,receipt,default),
                "typed native rate receipt readback mismatch");
            tx.Commit();
            Console.WriteLine($"FINAL_QA_RATE_RECEIPT op={cmd.Intent.OperationId:D} cells={legs.Length} before={string.Join(",",legs.Select(l=>Value(l,beforeApplied)))} after={string.Join(",",legs.Select(l=>Value(l,afterApplied)))} exact=true");
        }
        Verify(History()[^1],false,true);
        void Inverse(bool undo,long journal)
        {
            var action=(Button)page.FindName(undo?"UndoButton":"RedoButton");
            Wait("actual own transfer history available",()=>Ready()&&action.IsVisible&&action.IsEnabled);
            Click(action);
            Wait("own transfer history authoritative",()=>Ready()&&History().Length==(undo?0:1)&&History(false).Length==(undo?1:0));
            Frame(!undo,journal);Verify(History(!undo)[^1],undo,!undo);
        }
        Inverse(true,2);
        Inverse(false,3);
        Inverse(true,4);
        Need(operations.Count==4,"wrong history operation count");
        Console.WriteLine(WorkTransfer?"FINAL_QA_RATE_WORK PASS: actual cross-object work cost/sale pair replacement, full native collateral and unchanged sum-mode total; No journal0, Yes + own Undo/Redo/Undo four exact two-cell receipts and original pair restored.":
            SaleTransfer?"FINAL_QA_RATE_SALE_CROSS_OBJECT PASS: actual cross-object customer price-only replacement, exact materials/net/payable/VAT change, donor and complete raw collateral unchanged; No journal0, Yes + own Undo/Redo/Undo four exact receipts and original price restored.":
            AbsentRetained?"FINAL_QA_RATE_RETAINED_ABSENT PASS: actual cross-object filled purchase price-only replacement, recipient native procurement/supplier/movement/issue absence unchanged, no generated identity; No journal0, Yes + own Undo/Redo/Undo four exact receipts and original price restored.":
            ExplicitRetained?"FINAL_QA_RATE_RETAINED_FILLED PASS: actual cross-object filled purchase price-only replacement, explicit option keeps both distinct suppliers, fact/movement/full collateral unchanged; No journal0, Yes + own Undo/Redo/Undo four exact receipts and original filled price restored.":
            Retained?"FINAL_QA_RATE_RETAINED PASS: actual cross-object blank purchase price, distinct verified suppliers retained, native fact/movement/full collateral unchanged; No journal0, Yes + own Undo/Redo/Undo four exact receipts and target NULL restored.":
            "FINAL_QA_RATE PASS: actual admitted toolbar/menu, same-object customer price preview and selected physical row, confirmation No journal0, Yes + own Undo/Redo/Undo exact four native receipts and complete donor/recipient raw graph restored.");
        return 0;
    }
}
