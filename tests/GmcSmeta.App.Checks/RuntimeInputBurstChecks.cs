using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real SQL / real WPF, explicitly disposable local restored database only.
// This diagnostic drives routed Enter off-screen; no SQL executor, document or edit simulation.
internal static class RuntimeInputBurstChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    const double Budget=50;
    sealed record Edit(long Id,string Field,string? NativeField,string Text,double EnterMs,double NextMs,int Attempts,string Before,string Result);
    internal static int Run(string? sectionScenario=null)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        Application? app=null; MainWindow? window=null;
        EstimateView? chaosShutdownPage=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            // Separate managed stand discovery never weakens the old disposable-copy admission.
            if (RuntimePhysicalInputChecks.SharedStandGroupRequested)
                return RuntimePhysicalInputChecks.DescribeSharedStandGroupRequest(sectionScenario);
            if (RuntimeCostOpeningReadOnlyChecks.ManagedRequested)
                return RuntimeCostOpeningReadOnlyChecks.DescribeManagedReadOnlyRequest(sectionScenario);
            if (sectionScenario is not null) RuntimeSectionStepsChecks.RequireTarget();
            RuntimePaletteOwnerTailDifferentialChecks.ValidateSelector();
            RuntimePaletteWorktablePlanChecks.ValidateSelector();
            RuntimePaletteWorktablePlanChecks.ValidateParentJoinSelector();
            RuntimePaletteWorktablePlanChecks.ValidateOpeningSelector();
            // New source-quantity standalone/reverse fixture is mutually exclusive,
            // validated before any native connection or dispatch.
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameSrcIdleReverseFlag) is not null ||
                Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameSrcIdleReverseManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySameSrcIdleReverseTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            // Dedicated reverse selector validates its exact pin and excludes
            // every other nonempty GMC_INPUT mode before any SQL/dispatch.
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyReverseFlag) is not null ||
                Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyReverseManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySamePresentQtyReverseTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyFourFlag) is not null || Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyFourManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySamePresentQtyFourTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyThirtyFlag) is not null || Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyThirtyManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySamePresentQtyThirtyTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameQtyHistoryFlag) is not null || Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameQtyHistoryManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySameQtyHistoryTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyFlag) is not null || Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySamePresentQtyManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySamePresentQtyTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            RuntimePaletteWorktablePlanChecks.ValidateLinkedMetadataLoanSelector();
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameGroupQtyTwelveFlag) is not null || Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameGroupQtyTwelveManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySameGroupQtyTwelveTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameGroupQtyFlag) is not null || Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummarySameGroupQtyManifest) is not null)
                RuntimePhysicalInputChecks.RequireSummarySameGroupQtyTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TvinsQuickReturnFlag) is not null)
                RuntimePhysicalInputChecks.ValidateTvinsQuickReturnSelector(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",
                    int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            else if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TvinsCrossHeldFlag) is not null ||
                Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TvinsCrossEdgeTraceFlag) is not null)
                RuntimePhysicalInputChecks.ValidateTvinsCrossHeldSelector(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",
                    int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            if(RuntimePhysicalInputChecks.MaterialsSameSingletonHeldRequested)
                RuntimePhysicalInputChecks.RequireMaterialsSameSingletonHeldTarget(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??""));
            RuntimePhysicalInputChecks.ValidateLinkedQtyThirtySelector();
            // The owned path is deliberately separate from the real-instance
            // runtime identity gate. A strict fresh manifest, not an arbitrary
            // connection string or an exception to that gate, admits LocalDB.
            if(Environment.GetEnvironmentVariable("GMC_INPUT_OWNED_ADDRESSED_MANIFEST") is {Length:>0} ownedManifest)
            {
                var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_OWNED_ADDRESSED_MANIFEST","GMC_INPUT_ADDRESSED_PURCHASE_ONLY",
                    "GMC_INPUT_ADDRESSED_NOTE_MIX","GMC_INPUT_ADDRESSED_OWN_UNDO"};
                bool note=Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_NOTE_MIX")=="1";
                bool undo=Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_OWN_UNDO")=="1";
                if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
                    Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
                    Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_PURCHASE_ONLY")!="1" ||
                    note==undo || new[]{"GMC_INPUT_ADDRESSED_NOTE_MIX","GMC_INPUT_ADDRESSED_OWN_UNDO"}.Any(key=>
                        Environment.GetEnvironmentVariable(key) is {Length:>0} value&&value!="1") || !GmcSmeta.Core.StartupTrace.Enabled ||
                    Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                        name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(name)&&
                        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Owned addressed run requires a clean isolated manifest, trace and exactly one mixed/history mode.");
                return OwnedMixedLinkedQuantityChecks.Run(ownedManifest,
                    (mounted,connection,nonce)=>RunMountedBurst(mounted,connection,nonce,true));
            }
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
            if(Env("GMC_INPUT_DISPOSABLE_COPY")!="YES") throw new InvalidOperationException("Explicit disposable test copy required");
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.SummaryPriceThirtyFlag)))
                RuntimePhysicalInputChecks.RequireSummaryPriceThirtyTarget(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT")));
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.MaterialsSameThirtyFlag)))
                RuntimePhysicalInputChecks.RequireMaterialsSameThirtyTarget(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT")));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.MaterialsSameSaleHistoryFlag) is not null)
                RuntimePhysicalInputChecks.RequireMaterialsSameSaleHistoryTarget(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT")));
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.MaterialsSameGroupQtyFlag)))
                RuntimePhysicalInputChecks.RequireMaterialsSameGroupQtyTarget(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT")));
            bool materialsSameQty=Environment.GetEnvironmentVariable(RuntimeMaterialsSameQuantityChecks.Flag)=="1";
            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeMaterialsSameQuantityChecks.Flag)))
                RuntimeMaterialsSameQuantityChecks.RequireTarget(new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION")).InitialCatalog,int.Parse(Env("GMC_COST_DOCUMENT")));
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TvinsEstimate30Flag) is not null)
                RuntimePhysicalInputChecks.ValidateTvinsEstimate30Selector(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT")));
            _=RuntimePhysicalInputChecks.ReadChaosSeed(); // refuse conflicting selectors before SQL
            RuntimePhysicalInputChecks.ValidateAreaChildSelector();
            RuntimePhysicalInputChecks.ValidateAreaRootPriceSelector();
            RuntimePhysicalInputChecks.ValidateLarge27DerivedSelector();
            RuntimePhysicalInputChecks.ValidateLinkedNoteQaSelector();
            bool strict=RuntimePhysicalInputChecks.StrictBurst;
            var linkedTrace=RuntimePhysicalInputChecks.ReadLinkedTraceRequest();
            if(strict)
            {
                // Fail before even opening SQL if a stale fixture selector could
                // divert this opt-in to a different experiment or setup routine.
                var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",RuntimePhysicalInputChecks.StrictBurstFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Strict physical burst requires a clean set of GMC_INPUT selectors");
            }
            bool physicalMixed=strict || Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_MIXED")=="1" ||
                Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_FINANCIAL_ROOTS")=="1" ||
                Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_FINANCIAL_MIXED")=="1";
            bool clickCommit = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_INPUT_CLICK_COMMIT_SERIES"));
            if (clickCommit && !physicalMixed)
                throw new InvalidOperationException("Click-commit series requires an explicit physical mixed mode");
            var cs=Env("GMC_SMETA_SQL_CONNECTION"); var builder=new SqlConnectionStringBuilder(cs);
            if(!builder.InitialCatalog.StartsWith("GmcSmetaPilot_TxMeasure_",StringComparison.Ordinal) &&
               !builder.InitialCatalog.StartsWith("GmcSmetaPilot_Test_",StringComparison.Ordinal)) throw new InvalidOperationException("Use a disposable local measurement database");
            RuntimeSummaryWorkBurstChecks.RequireWork1(builder.InitialCatalog);
            linkedTrace?.RequireTarget(builder.InitialCatalog,Env("GMC_INPUT_DATABASE_GUID"),Env("GMC_COST_DEPLOYMENT"),Env("GMC_COST_EPOCH"),Env("GMC_COST_DOCUMENT"));
            bool inlineGroupedStage=RuntimeInlineGroupedStageChecks.SetupRequested||RuntimeInlineGroupedStageChecks.RunRequested;
            if(!inlineGroupedStage && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_INPUT_INLINE_GROUP_STAGE_TRANSFER")))
                throw new InvalidOperationException("Stage transfer requires an explicit inline-group setup or run selector");
            if(inlineGroupedStage)
            {
                var stageSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_INLINE_GROUP_STAGE_SETUP","GMC_INPUT_INLINE_GROUP_STAGE_ONLY","GMC_INPUT_INLINE_GROUP_STAGE_TRANSFER"};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!stageSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Inline grouped stage requires a clean set of GMC_INPUT selectors");
                RuntimeInlineGroupedStageChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool computedRest=RuntimeComputedRestChecks.SetupRequested||RuntimeComputedRestChecks.RunRequested;
            if(computedRest)
            {
                var restSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_COMPUTED_REST_SETUP","GMC_INPUT_COMPUTED_REST_ONLY"};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!restSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Computed-rest test requires a clean set of GMC_INPUT selectors");
                RuntimeComputedRestChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool kpPhase=RuntimeKpPhaseMenuChecks.RunRequested;
            if(!kpPhase && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeKpPhaseMenuChecks.Flag)))
                throw new InvalidOperationException("KP phase requires its explicit run selector");
            if(kpPhase)
            {
                var phaseSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeKpPhaseMenuChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!phaseSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("KP phase requires a clean set of GMC_INPUT selectors");
                RuntimeKpPhaseMenuChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            const string linkedRestCopyFlag="GMC_INPUT_LINKED_REST_COPY_HELD_ONLY";
            const string linkedRestDirectFlag="GMC_INPUT_LINKED_REST_COPY_DIRECT_ONLY";
            bool linkedRestHeld=Environment.GetEnvironmentVariable(linkedRestCopyFlag)=="1";
            bool linkedRestDirect=Environment.GetEnvironmentVariable(linkedRestDirectFlag)=="1";
            bool linkedRestCopy=linkedRestHeld||linkedRestDirect;
            if(linkedRestHeld&&linkedRestDirect || new[]{linkedRestCopyFlag,linkedRestDirectFlag}.Any(name=>
                Environment.GetEnvironmentVariable(name) is {Length:>0} value&&value!="1"))
                throw new InvalidOperationException("Linked rest-copy requires exactly one explicit run selector");
            if(linkedRestCopy)
            {
                var restCopySelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",linkedRestCopyFlag,linkedRestDirectFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!restCopySelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Linked rest-copy requires a clean set of GMC_INPUT selectors");
                RuntimeLinkedHeldInputChecks.RequireRestCopyTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")),linkedRestDirect);
            }
            const string cacheEvictionFlag="GMC_INPUT_SCOPED_CACHE_EVICTION_ONLY";
            const string cacheHitFlag="GMC_INPUT_SCOPED_CACHE_HIT_ONLY";
            bool cacheEviction=RuntimeScopedCacheEvictionChecks.RunRequested;
            if(new[]{cacheEvictionFlag,cacheHitFlag}.Any(name=>Environment.GetEnvironmentVariable(name) is {Length:>0} value&&value!="1"))
                throw new InvalidOperationException("Scoped cache test requires an explicit valid selector");
            if(!cacheEviction && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(cacheEvictionFlag)) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(cacheHitFlag))))
                throw new InvalidOperationException("Scoped cache eviction requires its explicit run selector");
            if(cacheEviction)
            {
                var cacheSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",cacheEvictionFlag,cacheHitFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!cacheSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Scoped cache eviction requires a clean set of GMC_INPUT selectors");
                RuntimeScopedCacheEvictionChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool kpHeaderCostTabs=RuntimeKpHeaderCostTabsChecks.RunRequested;
            if(!kpHeaderCostTabs && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeKpHeaderCostTabsChecks.Flag)))
                throw new InvalidOperationException("KP header cost tabs requires its explicit run selector");
            if(kpHeaderCostTabs)
            {
                var headerSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeKpHeaderCostTabsChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!headerSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("KP header cost tabs requires a clean set of GMC_INPUT selectors");
                RuntimeKpHeaderCostTabsChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool childStageRename=RuntimeChildStageRenameChecks.RunRequested;
            if(!childStageRename && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeChildStageRenameChecks.Flag)))
                throw new InvalidOperationException("Child stage rename requires its explicit run selector");
            if(childStageRename)
            {
                var stageRenameSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeChildStageRenameChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!stageRenameSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Child stage rename requires a clean set of GMC_INPUT selectors");
                RuntimeChildStageRenameChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool naturalOpening=RuntimeNaturalOpeningSupersessionChecks.RunRequested;
            if(!naturalOpening && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeNaturalOpeningSupersessionChecks.Flag)))
                throw new InvalidOperationException("Natural opening supersession requires its explicit run selector");
            if(naturalOpening)
            {
                var openingSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeNaturalOpeningSupersessionChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!openingSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Natural opening supersession requires a clean set of GMC_INPUT selectors");
                RuntimeNaturalOpeningSupersessionChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool kpNumberMenu=RuntimeKpNumberMenuChecks.RunRequested;
            if(!kpNumberMenu && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeKpNumberMenuChecks.Flag)))
                throw new InvalidOperationException("KP number menu requires its explicit run selector");
            if(kpNumberMenu)
            {
                var numberSelectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeKpNumberMenuChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!numberSelectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("KP number menu requires a clean set of GMC_INPUT selectors");
                RuntimeKpNumberMenuChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool positionOrderWpf=RuntimePositionOrderWpfChecks.RunRequested;
            if(!positionOrderWpf && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePositionOrderWpfChecks.Flag)))
                throw new InvalidOperationException("Position order WPF requires its explicit run selector");
            if(positionOrderWpf)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimePositionOrderWpfChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Position order WPF requires a clean set of GMC_INPUT selectors");
                RuntimePositionOrderWpfChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool documentCompare=RuntimeDocumentCompareChecks.RunRequested;
            if(!documentCompare && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeDocumentCompareChecks.Flag)))
                throw new InvalidOperationException("Document compare requires its explicit run selector");
            if(documentCompare)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeDocumentCompareChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Document compare requires a clean set of GMC_INPUT selectors");
                RuntimeDocumentCompareChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool standaloneDiscount=RuntimeStandaloneDiscountMenuChecks.RunRequested;
            if(!standaloneDiscount && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeStandaloneDiscountMenuChecks.Flag)))
                throw new InvalidOperationException("Standalone discount requires its explicit run selector");
            if(standaloneDiscount)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeStandaloneDiscountMenuChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Standalone discount requires a clean set of GMC_INPUT selectors");
                RuntimeStandaloneDiscountMenuChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaRateTransfer=RuntimeFinalQaRateTransferChecks.RunRequested;
            if(!finalQaRateTransfer && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaRateTransferChecks.Flag)) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaRateTransferChecks.RetainedManifestFlag))))
                throw new InvalidOperationException("Final QA rate transfer requires its explicit run selector");
            if(finalQaRateTransfer)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaRateTransferChecks.Flag,RuntimeFinalQaRateTransferChecks.RetainedManifestFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA rate transfer requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaRateTransferChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaEmptyTrash=RuntimeFinalQaEmptyTrashChecks.RunRequested;
            if(!finalQaEmptyTrash && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaEmptyTrashChecks.Flag)))
                throw new InvalidOperationException("Final QA empty trash requires its explicit run selector");
            if(finalQaEmptyTrash)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaEmptyTrashChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA empty trash requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaEmptyTrashChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaKpArchive=RuntimeFinalQaKpArchiveChecks.RunRequested;
            if(!finalQaKpArchive && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaKpArchiveChecks.Flag)))
                throw new InvalidOperationException("Final QA KP archive requires its explicit run selector");
            if(finalQaKpArchive)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaKpArchiveChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA KP archive requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaKpArchiveChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool financialActDifferential=RuntimeFinancialGraphActMembershipChecks.RunRequested;
            if(!financialActDifferential && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinancialGraphActMembershipChecks.Flag)))
                throw new InvalidOperationException("Financial act differential requires its explicit run selector");
            if(financialActDifferential)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinancialGraphActMembershipChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Financial act differential requires a clean set of GMC_INPUT selectors");
                RuntimeFinancialGraphActMembershipChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaArea=RuntimeFinalQaAreaChecks.RunRequested;
            if(!finalQaArea && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaAreaChecks.Flag)))
                throw new InvalidOperationException("Final QA area requires its explicit run selector");
            if(finalQaArea)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaAreaChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA area requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaAreaChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaSystemCopy=RuntimeFinalQaSystemCopyChecks.RunRequested;
            if(!finalQaSystemCopy && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaSystemCopyChecks.Flag)) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaSystemCopyChecks.ManifestFlag))))
                throw new InvalidOperationException("Final QA system copy requires its explicit run selector");
            if(finalQaSystemCopy)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaSystemCopyChecks.Flag,RuntimeFinalQaSystemCopyChecks.ManifestFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA system copy requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaSystemCopyChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaCatalogOffers=RuntimeFinalQaCatalogOffersChecks.RunRequested;
            if(!finalQaCatalogOffers && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaCatalogOffersChecks.Flag)) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaCatalogOffersChecks.ManifestFlag))))
                throw new InvalidOperationException("Final QA catalogue offers requires its explicit run selector");
            if(finalQaCatalogOffers)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaCatalogOffersChecks.Flag,RuntimeFinalQaCatalogOffersChecks.ManifestFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA catalogue offers requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaCatalogOffersChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaPositionFamilyDuplicate=RuntimeFinalQaPositionFamilyDuplicateChecks.RunRequested;
            if(!finalQaPositionFamilyDuplicate && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaPositionFamilyDuplicateChecks.Flag)) ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaPositionFamilyDuplicateChecks.ManifestFlag))))
                throw new InvalidOperationException("Final QA position family duplicate requires its explicit run selector");
            if(finalQaPositionFamilyDuplicate)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaPositionFamilyDuplicateChecks.Flag,RuntimeFinalQaPositionFamilyDuplicateChecks.ManifestFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA position family duplicate requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaPositionFamilyDuplicateChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaPositionTransfer=RuntimeFinalQaPositionTransferChecks.RunRequested;
            if(!finalQaPositionTransfer && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaPositionTransferChecks.Flag)) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaPositionTransferChecks.ManifestFlag))))
                throw new InvalidOperationException("Final QA position transfer requires its explicit run selector");
            if(finalQaPositionTransfer)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaPositionTransferChecks.Flag,RuntimeFinalQaPositionTransferChecks.ManifestFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA position transfer requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaPositionTransferChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaTvinsWork=RuntimeTvinsSummaryWorkInputChecks.RunRequested;
            if(!finalQaTvinsWork && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeTvinsSummaryWorkInputChecks.Flag)))
                throw new InvalidOperationException("TVINS work input requires its explicit run selector");
            if(finalQaTvinsWork)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeTvinsSummaryWorkInputChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("TVINS work input requires a clean set of GMC_INPUT selectors");
                RuntimeTvinsSummaryWorkInputChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaTvinsMissingWork=RuntimeTvinsSummaryMissingWorkChecks.RunRequested;
            if(!finalQaTvinsMissingWork && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeTvinsSummaryMissingWorkChecks.Flag)))
                throw new InvalidOperationException("TVINS missing-work input requires its explicit run selector");
            if(finalQaTvinsMissingWork)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeTvinsSummaryMissingWorkChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("TVINS missing-work input requires a clean set of GMC_INPUT selectors");
                RuntimeTvinsSummaryMissingWorkChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool twinFact=RuntimePhysicalInputChecks.TwinFactRequested;
            if(!twinFact && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TwinFactFlag)))
                throw new InvalidOperationException("Twin invoice fact requires its explicit run selector");
            if(twinFact)RuntimePhysicalInputChecks.RequireTwinFactTarget(builder,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            bool twinTransport=RuntimePhysicalInputChecks.TwinTransportRequested;
            if(!twinTransport && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TwinTransportFlag)))
                throw new InvalidOperationException("Twin Summary transport requires its explicit run selector");
            if(twinTransport)RuntimePhysicalInputChecks.RequireTwinTransportTarget(builder,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            bool twinFormula=RuntimePhysicalInputChecks.TwinFormulaRequested;
            if(!twinFormula && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TwinFormulaFlag)))
                throw new InvalidOperationException("Twin formula pair requires its explicit run selector");
            if(twinFormula)RuntimePhysicalInputChecks.RequireTwinFormulaTarget(builder,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            bool twinLocale=RuntimePhysicalInputChecks.TwinLocaleRequested;
            if(!twinLocale && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TwinLocaleFlag)))
                throw new InvalidOperationException("Twin localized input requires its explicit run selector");
            if(twinLocale)RuntimePhysicalInputChecks.RequireTwinLocaleTarget(builder,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            bool twinHistoryPeer=RuntimePhysicalInputChecks.TwinHistoryPeerRequested;
            if(!twinHistoryPeer && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TwinHistoryPeerFlag)))
                throw new InvalidOperationException("Twin sale history peer requires its explicit run selector");
            if(twinHistoryPeer)RuntimePhysicalInputChecks.RequireTwinHistoryPeerTarget(builder,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            bool twinInvalid=RuntimePhysicalInputChecks.TwinInvalidRequested;
            if(!twinInvalid && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TwinInvalidFlag)))
                throw new InvalidOperationException("Twin invalid input requires its explicit run selector");
            if(twinInvalid)RuntimePhysicalInputChecks.RequireTwinInvalidTarget(builder,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            bool finalQaTvinsSupplier=RuntimeTvinsMaterialsSupplierChecks.RunRequested;
            if(!finalQaTvinsSupplier && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeTvinsMaterialsSupplierChecks.Flag)))
                throw new InvalidOperationException("TVINS materials supplier requires its explicit run selector");
            if(finalQaTvinsSupplier)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeTvinsMaterialsSupplierChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("TVINS materials supplier requires a clean set of GMC_INPUT selectors");
                RuntimeTvinsMaterialsSupplierChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaMaterialsColor=RuntimeFinalQaMaterialsColorChecks.RunRequested;
            if(!finalQaMaterialsColor && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaMaterialsColorChecks.Flag)))
                throw new InvalidOperationException("Final QA materials color requires its explicit run selector");
            if(finalQaMaterialsColor)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaMaterialsColorChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA materials color requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaMaterialsColorChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaMaterialsPlanClear=RuntimeFinalQaMaterialsPlanClearChecks.RunRequested;
            if(!finalQaMaterialsPlanClear && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaMaterialsPlanClearChecks.Flag)))
                throw new InvalidOperationException("Final QA materials plan clear requires its explicit run selector");
            if(finalQaMaterialsPlanClear)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaMaterialsPlanClearChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA materials plan clear requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaMaterialsPlanClearChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaBlankInsert=RuntimeFinalQaBlankInsertChecks.RunRequested;
            if(!finalQaBlankInsert && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaBlankInsertChecks.Flag)))
                throw new InvalidOperationException("Final QA blank insert requires its explicit run selector");
            if(finalQaBlankInsert)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaBlankInsertChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA blank insert requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaBlankInsertChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaSmrTransfer=RuntimeSummarySystemTransferChecks.FinalQaRequested;
            if(!finalQaSmrTransfer && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeSummarySystemTransferChecks.FinalQaFlag)))
                throw new InvalidOperationException("Final QA SMR transfer requires its explicit run selector");
            if(finalQaSmrTransfer)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeSummarySystemTransferChecks.FinalQaFlag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA SMR transfer requires a clean set of GMC_INPUT selectors");
                RuntimeSummarySystemTransferChecks.RequireFinalQaTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool finalQaDel=RuntimeFinalQaDelChecks.RunRequested;
            if(!finalQaDel && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeFinalQaDelChecks.Flag)))
                throw new InvalidOperationException("Final QA structural Del requires its explicit run selector");
            if(finalQaDel)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeFinalQaDelChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Final QA structural Del requires a clean set of GMC_INPUT selectors");
                RuntimeFinalQaDelChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            bool paletteDifferential=RuntimeEstimatePaletteProjectionChecks.RunRequested;
            if(!paletteDifferential && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RuntimeEstimatePaletteProjectionChecks.Flag)))
                throw new InvalidOperationException("Palette differential requires its explicit run selector");
            if(paletteDifferential)
            {
                var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",RuntimeEstimatePaletteProjectionChecks.Flag};
                if(Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                    name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(name)&&
                    !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))))
                    throw new InvalidOperationException("Palette differential requires a clean set of GMC_INPUT selectors");
                RuntimeEstimatePaletteProjectionChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),
                    Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),int.Parse(Env("GMC_COST_DOCUMENT")));
            }
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")));
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            var deployment=Env("GMC_COST_DEPLOYMENT"); var epoch=Guid.Parse(Env("GMC_COST_EPOCH")); var document=int.Parse(Env("GMC_COST_DOCUMENT"));
            bool leafStage=Environment.GetEnvironmentVariable("GMC_INPUT_LEAF_STAGE_ONLY")=="1";
            bool leafSetup=Environment.GetEnvironmentVariable("GMC_INPUT_LEAF_STAGE_FIXTURE_SETUP")=="1";
            if(leafSetup)RuntimeLeafStageFixtureChecks.RequireSetup(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),document);
            if(leafStage)RuntimeLeafStageReadbackChecks.RequireTarget(builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),document);
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            if(!lease.Documents.Any(d=>d.Id==document && d.Kind=="kp" && !d.StageRest &&
                (childStageRename?d.Id==40&&d.StageOf==13&&!d.Locked:leafStage?d.StageOf==RuntimeLeafStageReadbackChecks.Parent && !d.Locked:!d.IsStage))) throw new InvalidOperationException("Exact ordinary KP required");
            if(RuntimePaletteOwnerTailDifferentialChecks.RunRequested)return RuntimePaletteOwnerTailDifferentialChecks.Run(cs,lease.Nonce,document);
            if(RuntimePaletteWorktablePlanChecks.RunRequested)return RuntimePaletteWorktablePlanChecks.Run(cs,lease.Nonce,document);
            if(RuntimePaletteWorktablePlanChecks.ParentJoinRequested)return RuntimePaletteWorktablePlanChecks.RunParentJoin(cs,lease.Nonce,document);
            if(RuntimePaletteWorktablePlanChecks.LinkedMetadataLoanRequested)return RuntimePaletteWorktablePlanChecks.RunLinkedMetadataLoan(cs,lease.Nonce,document);
            if(financialActDifferential)return RuntimeFinancialGraphActMembershipChecks.Run(cs,lease.Nonce,document);
            if(paletteDifferential)return RuntimeEstimatePaletteProjectionChecks.Run(cs,lease.Nonce,document);
            if(leafSetup)return RuntimeLeafStageFixtureChecks.Run(cs,lease.Nonce,document);
            if(RuntimeInlineGroupedStageChecks.SetupRequested)return RuntimeInlineGroupedStageChecks.Setup(cs,lease.Nonce,document);
            if(RuntimeComputedRestChecks.SetupRequested)return RuntimeComputedRestChecks.Setup(cs,lease.Nonce,document);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_ESTIMATE_OPEN_WHOLE_EQUIVALENCE")=="1") return RuntimeEstimateOpeningProjectionEquivalenceChecks.Run(cs,lease.Nonce,document);
            bool paletteOpening=RuntimePaletteWorktablePlanChecks.OpeningRequested;
            bool openingOnly=sectionScenario is not null||paletteOpening||Environment.GetEnvironmentVariable("GMC_INPUT_OPENING_ONLY")=="1";
            bool largeOrdinary=Environment.GetEnvironmentVariable("GMC_INPUT_LARGE_ORDINARY_BURST")=="1";
            if(largeOrdinary)RuntimePhysicalInputChecks.RequireLargeOrdinaryFixture(cs,document,deployment,epoch);
            // The real footer check owns its own UI preferences; never make
            // the operator's hidden totals or persisted layout part of admission.
            if(linkedTrace is not null) EstimateUiSettings.CheckProfileDirectory=linkedTrace.CreatePrivateProfile();
            else if(physicalMixed || largeOrdinary || clickCommit || openingOnly || RuntimePercentHeaderSummaryWorkChecks.Enabled || inlineGroupedStage || computedRest || kpPhase || linkedRestCopy || cacheEviction || kpHeaderCostTabs || childStageRename || naturalOpening || kpNumberMenu || positionOrderWpf || documentCompare || standaloneDiscount || finalQaRateTransfer || finalQaEmptyTrash || finalQaKpArchive || finalQaArea || finalQaDel || finalQaSmrTransfer || finalQaPositionTransfer || finalQaSystemCopy || finalQaPositionFamilyDuplicate || finalQaCatalogOffers || finalQaTvinsWork || finalQaTvinsMissingWork || materialsSameQty || finalQaTvinsSupplier || twinFact || twinTransport || twinFormula || twinLocale || twinInvalid || twinHistoryPeer || finalQaMaterialsColor || finalQaMaterialsPlanClear || finalQaBlankInsert ||
                Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_PAIR_062") is "before" or "after" or "profile-before" or "profile-after" ||
                RuntimeLargeSummaryWorkInputChecks.SlotPairSide is ("before" or "after") || RuntimeSummaryWorkBurstChecks.Work1Requested)
            {
                var profile=Path.Combine(Path.GetTempPath(),(strict?"gmc-strict-burst-":physicalMixed || largeOrdinary || clickCommit?"gmc-physical-burst-":openingOnly?"gmc-kp-open-check-":"gmc-percent-header-check-")+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            }
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication(); GridEditInteraction.Install();
            // Explicit visibility option only for the existing verified strict
            // native campaign; no changes to admission or SQL. Do not steal
            // focus or touch the normal launcher. The disposable target already
            // passed its exact runtime GUID/deployment/epoch validation above.
            bool visibleStrict=strict && Environment.GetEnvironmentVariable("GMC_RATE_TEST_VISIBLE_WINDOW")=="1";
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=visibleStrict,
                Left=visibleStrict?24:-10000,Top=visibleStrict?48:-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation(); window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false); Program.PumpUntil(()=>init.IsCompleted,"runtime workspace");
            if(!init.GetAwaiter().GetResult()) throw new Exception("Workspace failed");
            if(paletteOpening)return RuntimePaletteWorktablePlanChecks.RunOpeningReadOnly(window,cs,lease.Nonce,document);
            if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.TwinDocumentNavFlag)=="1")
                return RuntimePhysicalInputChecks.RunTwinDocumentNavigation(window,cs,lease.Nonce,document,lease.Documents.ToArray());
            if(cacheEviction)return RuntimeScopedCacheEvictionChecks.Run(window,cs,lease.Nonce,document);
            if(naturalOpening)return RuntimeNaturalOpeningSupersessionChecks.Run(window,cs,lease.Nonce,document);
            if(kpNumberMenu)return RuntimeKpNumberMenuChecks.Run(window,cs,lease.Nonce,document);
            if(!leafStage && Environment.GetEnvironmentVariable("GMC_INPUT_OPENING_OVERLAP")=="1")
            {
                var destination=int.Parse(Env("GMC_INPUT_SECOND_DOCUMENT"));
                return RuntimeOpeningOverlapChecks.Run(window,cs,
                    lease.Documents.Single(d=>d.Id==document),lease.Documents.Single(d=>d.Id==destination));
            }
            if(!leafStage && Environment.GetEnvironmentVariable("GMC_INPUT_RECOVERY_NAV")=="1") return RuntimeRecoveryNavigationChecks.Run(window, lease.Documents.Single(d=>d.Id==document), lease.Documents.Single(d=>d.Id==int.Parse(Env("GMC_INPUT_SECOND_DOCUMENT"))), long.Parse(Env("GMC_INPUT_RECOVERY_POSITION")));
            bool historicalSale=Environment.GetEnvironmentVariable("GMC_INPUT_HISTORICAL_KP_SALE")=="1";
            bool ordinaryRawSale=Environment.GetEnvironmentVariable("GMC_INPUT_ORDINARY_RAW_SALE")=="1";
            bool acceptedPrewarm=Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1";
            bool summaryWorkRead=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_READ")=="1";
            bool summaryWorkBurst=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1";
            bool warmPlanPair=Environment.GetEnvironmentVariable("GMC_INPUT_WARM_PLAN_PAIR")=="1";

            var opened=Stopwatch.StartNew(); window.RetentionOpen(document); var host=(ContentControl)window.FindName("PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView p && p.IsLoaded && !p.CacheReadOrWriteInProgress && p.CacheRowWeight>=(linkedTrace is not null || openingOnly || physicalMixed || historicalSale || ordinaryRawSale || acceptedPrewarm || summaryWorkRead || summaryWorkBurst || warmPlanPair || leafStage || inlineGroupedStage || computedRest || kpPhase || linkedRestCopy || kpHeaderCostTabs || childStageRename || positionOrderWpf || documentCompare || standaloneDiscount || finalQaRateTransfer || finalQaEmptyTrash || finalQaKpArchive || finalQaArea || finalQaDel || finalQaSmrTransfer || finalQaPositionTransfer || finalQaSystemCopy || finalQaPositionFamilyDuplicate || finalQaCatalogOffers || finalQaTvinsWork || finalQaTvinsMissingWork || materialsSameQty || finalQaTvinsSupplier || twinFact || twinTransport || twinFormula || twinLocale || twinInvalid || twinHistoryPeer || finalQaMaterialsColor || finalQaMaterialsPlanClear || finalQaBlankInsert ? 1 : 2500),"real large KP");
            var page=(EstimateView)host.Content;
            Console.WriteLine($"OPEN document={document} row_weight={page.CacheRowWeight} elapsed_ms={opened.Elapsed.TotalMilliseconds:F1} utc={DateTime.UtcNow:O}");
            if(sectionScenario is not null)return RuntimeSectionStepsChecks.Run(page,cs,document,sectionScenario);
            if(linkedTrace is not null)return RuntimePhysicalInputChecks.RunLinkedTrace(page,cs,lease.Nonce,linkedTrace);
            if(leafStage)return RuntimeLeafStageReadbackChecks.Run(page,cs,lease.Nonce,document);
            if(RuntimeInlineGroupedStageChecks.RunRequested)return RuntimeInlineGroupedStageChecks.Run(page,cs,lease.Nonce,document);
            if(RuntimeComputedRestChecks.RunRequested)return RuntimeComputedRestChecks.Run(page,cs,lease.Nonce,document);
            if(kpPhase)return RuntimeKpPhaseMenuChecks.Run(page,cs,lease.Nonce,document);
            if(kpHeaderCostTabs)return RuntimeKpHeaderCostTabsChecks.Run(page,cs,lease.Nonce,document);
            if(childStageRename)return RuntimeChildStageRenameChecks.Run(page,cs,lease.Nonce,document);
            if(positionOrderWpf)return RuntimePositionOrderWpfChecks.Run(page,cs,lease.Nonce,document);
            if(documentCompare)return RuntimeDocumentCompareChecks.Run(page,cs,lease.Nonce,document);
            if(standaloneDiscount)return RuntimeStandaloneDiscountMenuChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaRateTransfer)return RuntimeFinalQaRateTransferChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaEmptyTrash)return RuntimeFinalQaEmptyTrashChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaKpArchive)return RuntimeFinalQaKpArchiveChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaArea)return RuntimeFinalQaAreaChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaDel)return RuntimeFinalQaDelChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaSmrTransfer)return RuntimeSummarySystemTransferChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaSystemCopy)return RuntimeFinalQaSystemCopyChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaPositionFamilyDuplicate)return RuntimeFinalQaPositionFamilyDuplicateChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaCatalogOffers)return RuntimeFinalQaCatalogOffersChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaPositionTransfer)return RuntimeFinalQaPositionTransferChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaTvinsWork)return RuntimeTvinsSummaryWorkInputChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaTvinsMissingWork)return RuntimeTvinsSummaryMissingWorkChecks.Run(page,cs,lease.Nonce,document);
            if(materialsSameQty)return RuntimeMaterialsSameQuantityChecks.Run(page,cs,lease.Nonce,document);
            if(twinFact)
            {
                var previousColumnProfile=TableColumnMenu.TestProfileDirectory;
                try{TableColumnMenu.TestProfileDirectory=EstimateUiSettings.CheckProfileDirectory;return RuntimePhysicalInputChecks.RunTwinFact(page,cs,lease.Nonce,document);}
                finally{TableColumnMenu.TestProfileDirectory=previousColumnProfile;}
            }
            if(twinTransport)
            {
                var previousColumnProfile=TableColumnMenu.TestProfileDirectory;
                try{TableColumnMenu.TestProfileDirectory=EstimateUiSettings.CheckProfileDirectory;return RuntimePhysicalInputChecks.RunTwinTransport(page,cs,lease.Nonce,document);}
                finally{TableColumnMenu.TestProfileDirectory=previousColumnProfile;}
            }
            if(twinFormula)return RuntimePhysicalInputChecks.RunTwinFormula(page,cs,lease.Nonce,document);
            if(twinLocale)
            {
                var previousColumnProfile=TableColumnMenu.TestProfileDirectory;
                try{TableColumnMenu.TestProfileDirectory=EstimateUiSettings.CheckProfileDirectory;return RuntimePhysicalInputChecks.RunTwinLocale(page,cs,lease.Nonce,document);}
                finally{TableColumnMenu.TestProfileDirectory=previousColumnProfile;}
            }
            if(twinHistoryPeer)
            {
                var previousColumnProfile=TableColumnMenu.TestProfileDirectory;
                try{TableColumnMenu.TestProfileDirectory=EstimateUiSettings.CheckProfileDirectory;return RuntimePhysicalInputChecks.RunTwinHistoryPeer(page,cs,lease.Nonce,document);}
                finally{TableColumnMenu.TestProfileDirectory=previousColumnProfile;}
            }
            if(twinInvalid)
            {
                var previousColumnProfile=TableColumnMenu.TestProfileDirectory;
                try{TableColumnMenu.TestProfileDirectory=EstimateUiSettings.CheckProfileDirectory;return RuntimePhysicalInputChecks.RunTwinInvalid(page,cs,lease.Nonce,document);}
                finally{TableColumnMenu.TestProfileDirectory=previousColumnProfile;}
            }
            if(finalQaTvinsSupplier)return RuntimeTvinsMaterialsSupplierChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaMaterialsColor)return RuntimeFinalQaMaterialsColorChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaMaterialsPlanClear)return RuntimeFinalQaMaterialsPlanClearChecks.Run(page,cs,lease.Nonce,document);
            if(finalQaBlankInsert)return RuntimeFinalQaBlankInsertChecks.Run(page,cs,lease.Nonce,document);
            if(linkedRestCopy)return RuntimeLinkedHeldInputChecks.RunQuantities(page,cs,lease.Nonce,document,restCopy:true,direct:linkedRestDirect);
            if(openingOnly)
            {
                var excel=typeof(EstimateView).GetField("_scopedExcelAppendOriginal",Private)!.GetValue(page);
                Console.WriteLine($"OPENING_ONLY excel_deferred={excel is null} clean_ready={!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites}");
                if(excel is not null || page.CacheReadOrWriteInProgress || page.HasUnsettledCacheWrites)return 1;
                return 0;
            }
            if(historicalSale)return RuntimeHistoricalKpSaleChecks.Run(page,cs,lease.Nonce,document);
            if(ordinaryRawSale)return RuntimeOrdinaryRawSaleChecks.Run(page,cs,lease.Nonce,document);
            if(largeOrdinary)return RuntimePhysicalInputChecks.RunLargeOrdinary(page,cs,lease.Nonce,document);
            if(acceptedPrewarm)return RuntimeMaterialsAcceptedPrewarmChecks.Run(page,cs,lease.Nonce,document);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_SAVE")=="1") return RuntimeSummaryGroupSaveChecks.Run(page,cs,lease.Nonce,document);
            if(summaryWorkRead)return RuntimeSummaryPlanningReadChecks.Run(page,cs,lease.Nonce,document);
            if(summaryWorkBurst)return RuntimeSummaryWorkBurstChecks.Run(page,cs,lease.Nonce,document);
            if(warmPlanPair)return RuntimeWarmPlanPairChecks.Run(page,cs,lease.Nonce,document);
            if(RuntimeTwinTotalsInputChecks.RunRequested) return RuntimeTwinTotalsInputChecks.Run(page,cs,lease.Nonce,document);
            if(physicalMixed)
            {
                if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.ChaosSeedFlag) is not null)chaosShutdownPage=page;
                return RuntimePhysicalInputChecks.Run(page,cs,lease.Nonce,document);
            }
            if(Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_COST_PURCHASE_ONLY")=="1") return RuntimeAddressedCostPurchaseChecks.Run(page,cs,lease.Nonce);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_PRICE_SERIES_ONLY")=="1") return RuntimeLinkedPriceSeriesChecks.Run(page,cs,lease.Nonce);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_FULL_SALE_READBACK_ONLY")=="1") return RuntimeLinkedFullSaleReadbackChecks.Run(page,cs,lease.Nonce,document);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_QTY_HELD_ONLY")=="1") return RuntimeLinkedHeldInputChecks.RunQuantities(page,cs,lease.Nonce,document);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_HELD_INPUT_ONLY")=="1") return RuntimeLinkedHeldInputChecks.Run(page,cs,lease.Nonce,document);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_COMPANY_TEXT_ONLY")=="1") return RuntimeLinkedCompanyTextChecks.Run(page,cs,lease.Nonce);
            if(Environment.GetEnvironmentVariable("GMC_INPUT_TVINS_GROUP_PRICES")=="1")
            {
                object? State(string key)=>typeof(EstimateView).GetField(key,Private)!.GetValue(page);
                bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites &&
                    !page.NestedCacheAsyncInProgress && State("_materialsLoading") is false && State("_materialsBusy") is false;
                ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                Program.PumpUntil(()=>Idle() && State("_materialsData")!=null,"Materials");
                var grid=(DataGrid)((FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child).FindName("MaterialsGrid");
                typeof(EstimateView).GetMethod("MaterialsSetView",Private)!.Invoke(page,["same","kp"]);
                EstimateView.MaterialsRow? Group()=>grid.Items.OfType<EstimateView.MaterialsRow>()
                    .SingleOrDefault(r=>r.IsGroup && r.MemberIds.Order().SequenceEqual(new long[]{57951,57952}));
                Program.PumpUntil(()=>Idle() && Group()!=null,"TVINS group");
                void Verify(int sale,double plan)
                {
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                    using var cmd=new SqlCommand("""
                        SELECT COUNT(*) FROM dbo.positions p JOIN dbo.procurement pr ON pr.position_id=p.id
                        WHERE ((p.id=57951 AND pr.id=4268) OR (p.id=57952 AND pr.id=4269))
                        AND p.price=@sale AND p.purchase_price=@plan AND pr.supplier_id=12 AND pr.cost_price IS NULL
                        """,conn);
                    cmd.Parameters.AddWithValue("@sale",sale);
                    cmd.Parameters.AddWithValue("@plan",plan);
                    if((int)cmd.ExecuteScalar()! !=2)throw new InvalidOperationException($"TVINS SQL mismatch {sale}/{plan}");
                    Console.WriteLine($"TVINS verified {sale}/{plan}");
                }
                void EditPrice(string header,decimal value)
                {
                    page.UpdateLayout();
                    var col=grid.Columns.Single(c=>Equals(c.Header,header));
                    var editor=ScopedEnterHarness.Begin(grid,Group()!,col)??throw new InvalidOperationException("Blocked "+header);
                    editor.Text=value.ToString(CultureInfo.CurrentCulture);
                    ScopedEnterHarness.Enter(grid);
                    Program.PumpUntil(()=>Idle() && Group()!=null,"ACK "+header);
                }
                Verify(29946,17967.6);
                EditPrice("Цена клиенту",29947);
                Verify(29947,17967.6);
                EditPrice("Закуп за ед.",17968);
                Verify(29947,17968);
                EditPrice("Закуп за ед.",17967.6m);
                Verify(29947,17967.6);
                EditPrice("Цена клиенту",29946);
                Verify(29946,17967.6);
                return 0;
            }
            return RunMountedBurst(page,cs,lease.Nonce,false);
        }
        catch(Exception ex) when(RuntimePhysicalInputChecks.LinkedTraceRequested)
        {
            // Provider details can contain host names, connection or test data.
            Console.Error.WriteLine("LINKED_FIRST_TRACE stopped="+ex.GetType().Name+" no_replay=true");return 1;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            try
            {
                if(chaosShutdownPage is not null)
                {
                    RuntimePhysicalInputChecks.ChaosShutdownEvidence(chaosShutdownPage,app,"close_begin");
                    RuntimePhysicalInputChecks.RequestChaosTraceDrain();
                }
                window?.Close();
                if(chaosShutdownPage is not null)RuntimePhysicalInputChecks.ChaosShutdownEvidence(chaosShutdownPage,app,"close_returned");
                if(chaosShutdownPage is not null)Console.WriteLine("FORGE_PHYSICAL_SHUTDOWN phase=shutdown_begin");
                app?.Shutdown();
                if(chaosShutdownPage is not null)Console.WriteLine("FORGE_PHYSICAL_SHUTDOWN phase=shutdown_returned");
            }
            finally {EstimateUiSettings.CheckProfileDirectory=previousProfile;}
        }
        static int RunMountedBurst(EstimateView page,string cs,string nonce,bool owned)
        {
            object? Field(string n)=>typeof(EstimateView).GetField(n,Private)!.GetValue(page);
            bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
            // Collect only transitions in actual admission/publication state. No re-invocation
            // of a writer or admission method, no values, no changes to any guard.
            var traceEnabled=Environment.GetEnvironmentVariable("GMC_INPUT_GATE_TRACE")=="1";
            var fields=typeof(EstimateView).GetFields(Private).ToDictionary(f=>f.Name);
            object? F(string name)=>fields.TryGetValue(name,out var info)?info.GetValue(page):null;
            string B(string name)=>F(name) is true?"1":"0";
            string H(string name)=>F(name) is null?"0":"1";
            string Count(string name)=>F(name) is System.Collections.ICollection c?c.Count.ToString(CultureInfo.InvariantCulture):"?";
            string QueueCount()=>F("_scopedQueue") is ContractCellSaveQueue q?q.PendingCount.ToString(CultureInfo.InvariantCulture):"0";
            string Burst(){var burst=F("_scopedCellBurst");if(burst is null)return "none";var t=burst.GetType();object? Get(string name)=>t.GetField(name,Private|BindingFlags.Public)?.GetValue(burst)??t.GetProperty(name,Private|BindingFlags.Public)?.GetValue(burst);return $"running={Get("Running")};accepted={(Get("Accepted") as System.Collections.ICollection)?.Count};company={Get("CompanyRows") is not null};cost={Get("CostTabOwner") is not null}";}
            string State(string tab)=>$"pending={F("_pendingWrites")};scoped_write={B("_scopedWritePending")};queue={QueueCount()};burst={Burst()};await_read={B("_saveAwaitingReadback")};read={H("_reloadCancellation")};refresh={B("_refreshing")};publication={B("_estimateReadbackPublicationPending")};projection={B("_estimateProjectionPublishing")};receipt={H("_scopedConfirmedReadback")};receipt_count={Count("_scopedCellReadbacks")};unresolved={H("_scopedUnresolved")};conflict={B("_serverConflict")};error={H("_saveError")};estimate_rev_match={Equals(F("_serverRevision"),F("_publishedEstimateRevision"))};mode={F("_visibleEstimateMode")};mat_mode={F("_materialsMode")};summary_mode={F("_summaryMode")};mat_busy={B("_materialsBusy")};mat_load={B("_materialsLoading")};mat_cells={H("_scopedMaterialsCells")};mat_rev_match={Equals(F("_materialsRevision"),F("_serverRevision"))};sum_busy={B("_summaryBusy")};sum_load={B("_summaryLoading")};sum_cells={H("_scopedSummaryNumbers")};sum_rev_match={Equals(F("_summaryRevision"),F("_serverRevision"))};sum_owner_match={ReferenceEquals(F("_scopedSummaryOwner"),F("_scopedCursor"))};idle={Idle()}";
            string? lastTrace=null;
            void Trace(string tab,string key,long id,string phase,bool force=false)
            {
                if(!traceEnabled)return;var state=State(tab);var identity=$"{tab}|{key}|{id}|{state}";
                if(!force && identity==lastTrace)return;lastTrace=identity;
                Console.WriteLine($"GATE utc={DateTime.UtcNow:O} tab={tab} field={key} row={id} phase={phase} {state}");
            }
            bool failed=false,ownedLatencyPassed=true;
            bool addressedOnly=Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_PURCHASE_ONLY")=="1";
            bool waitOwnReadback=addressedOnly && Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_OWN_READBACK")=="1";
            bool verifyOwnUndo=addressedOnly && Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_OWN_UNDO")=="1";
            bool mixedNote=addressedOnly && Environment.GetEnvironmentVariable("GMC_INPUT_ADDRESSED_NOTE_MIX")=="1";
            if(mixedNote && verifyOwnUndo)throw new InvalidOperationException("Run mixed note and clear history independently");
            var ownedEvidence=owned?new OwnedAddressedPurchaseEvidence(page,cs,nonce,mixedNote):null;
            var summaryOnly=!owned && !addressedOnly && Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_IDENTITY_ONLY")=="1";
            foreach(var tab in addressedOnly?new[]{"Estimate"}:summaryOnly?new[]{"Summary"}:new[]{"Estimate","Materials","Summary"})
            {
                var t0=DateTime.UtcNow; var timer=Stopwatch.StartNew(); ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
                Program.PumpUntil(()=>tab=="Estimate" || (tab=="Materials"?Field("_materialsLoading") is false && Field("_materialsData") is not null:Field("_summaryLoading") is false && Field("_costSummaryData") is not null),tab);
                page.UpdateLayout();
                var grid=tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):(DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
                if(Environment.GetEnvironmentVariable("GMC_INPUT_GRID_CACHE_TEST")=="1") { RuntimeViewportCacheOption.Apply(grid); grid.UpdateLayout(); RuntimeViewportCacheOption.Report(grid,"before_series"); }
                Console.WriteLine($"TAB {tab} start={t0:O} ready={DateTime.UtcNow:O} ms={timer.Elapsed.TotalMilliseconds:F1}");
                if(tab=="Estimate" && page.FindName("PurchaseToggle") is CheckBox purchase && purchase.IsEnabled) {purchase.IsChecked=true;page.UpdateLayout();}
                long Id(object r)=>r switch {EditableEstimateRow x when !x.IsSystem=>x.Id,EstimateView.MaterialsRow {IsSystemHeader:false,IsGroup:false,IsSub:false,HasChildren:false} m=>m.PositionId,EstimateView.SummaryRow {Kind:"pos",HasKids:false} s=>s.PositionId,_=>0};
                var ids=grid.Items.Cast<object>().Select(Id).Where(i=>i>0).Distinct().Take(100).ToArray();
                var itemSource=grid.ItemsSource;
                Dictionary<long,object> IndexRows()=>grid.Items.Cast<object>().Where(r=>Id(r)>0).GroupBy(Id).ToDictionary(g=>g.Key,g=>g.First());
                var rowIndex=IndexRows();
                object Row(long id)
                {
                    if(!ReferenceEquals(itemSource,grid.ItemsSource)){itemSource=grid.ItemsSource;rowIndex=IndexRows();}
                    if(rowIndex.TryGetValue(id,out var row))return row;
                    return grid.Items.Cast<object>().First(r=>Id(r)==id);
                }
                var columns=grid.Columns.Where(c=>!c.IsReadOnly && c.Visibility==Visibility.Visible).OrderBy(c=>c.DisplayIndex).ToArray();
                string Key(DataGridColumn c)=>string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"?":c.SortMemberPath;
                // The set is discovered from the actual mounted grid, not a hard-coded synthetic fixture.
                Console.WriteLine($"COLUMNS {tab} editable_candidates={string.Join('|',columns.Select(Key))} hidden={string.Join('|',grid.Columns.Where(c=>!c.IsReadOnly&&c.Visibility!=Visibility.Visible).Select(Key))}");
                var inputById=new Dictionary<long,string>();
                var rawPurchaseBefore=new Dictionary<long,object?>();
                if(addressedOnly)
                {
                    var basis=Field("_scopedEstimateFinancial")??throw new InvalidOperationException("Missing real financial original");
                    var original=(SqlFinancialGraphOriginal)basis.GetType().GetProperty("Original")!.GetValue(basis)!;
                    var proofs=original.AddressedPurchases??throw new InvalidOperationException("Addressed purchase batch proof absent");
                    foreach(var row in grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsSub&&!r.IsGroup&&!r.IsVirtual&&!r.IsAreaSummary&&!r.OutOfKp))
                    {
                        if(!proofs.TryGetValue(row.Id,out var proof))continue;
                        var native=original.Graph.Cells[new(SqlWriteEntity.Position,row.Id,"purchase_price")].Value;
                        var input=(native is double value?value+1.25:17.25).ToString("R",CultureInfo.InvariantCulture);
                        if(verifyOwnUndo && inputById.Count==29)
                        {
                            if(native is not double)continue;
                            input=""; // an actual nonempty cell, cleared through the existing writer
                        }
                        bool note=mixedNote && inputById.Count%2==0;
                        if(note)
                        {
                            if(typeof(EstimateView).GetMethod("AddressedNoteEditorReady",Private)!.Invoke(page,[row,null,null]) is not true)continue;
                            input="S01 actual mixed note "+DateTime.UtcNow.ToString("HHmmssfff",CultureInfo.InvariantCulture)+" "+row.Id;
                        }
                        if((note || proof.AllowsLiteral(original,input)) && inputById.TryAdd(row.Id,input))rawPurchaseBefore.Add(row.Id,native);
                        if(inputById.Count==30)break;
                    }
                    ids=inputById.Keys.ToArray();columns=columns.Where(c=>c.SortMemberPath=="purchase" || mixedNote && c.SortMemberPath=="note").ToArray();
                    Console.WriteLine($"ADDRESSED_CANDIDATES captured={proofs.Count} selected={ids.Length}");
                    if(ids.Length>0)
                    {
                        var ready=typeof(EstimateView).GetMethod(mixedNote?"AddressedNoteEditorReady":"AddressedPurchaseEditorReady",Private)!;
                        object?[] args=[Row(ids[0]),null,null];
                        if(ready.Invoke(page,args) is not true)
                            throw new InvalidOperationException("Actual first addressed purchase editor not eligible; no legacy fallback in this scenario: "+State(tab));
                    }
                }
                var edits=new List<Edit>();
                // Reproduce a stranded first WPF row after text followed by numeric edits.
                var allowed=summaryOnly ? new[]{"name","unit","qty","m_ucost","m_uprice"}
                    .Select(key=>columns.Single(c=>Key(c)==key)).ToArray() : columns;
                int attemptsRequired=summaryOnly ? allowed.Length : 30;
                if(allowed.Length==0 || ids.Length<attemptsRequired+(addressedOnly?0:10)){failed=true;continue;}
                var buffered=new List<string>();var phases=new List<(string Name,double Ms)>();
                void Emit(string line){if(addressedOnly&&!traceEnabled)buffered.Add(line);else Console.WriteLine(line);}
                var targetLatency=new List<(string Target,double Next,double Enter)>();
                Stopwatch? previousEnter=null;
                object? heldLease=null;
                for(int i=0;i<attemptsRequired;i++)
                {
                    if(ownedEvidence?.Unsafe()==true)break;
                    var col=mixedNote?allowed.Single(c=>c.SortMemberPath==(i%2==0?"note":"purchase")):allowed[i%allowed.Length]; var id=ids[addressedOnly?i:i+10]; var key=Key(col);
                    var targetVisibility="unknown";
                    var begin=Stopwatch.StartNew(); int attempts=0; TextBox? editor=null;
                    do
                    {
                        Trace(tab,key,id,"before_begin"); attempts++; editor=ScopedEnterHarness.Begin(grid,Row(id),col,addressedOnly?(name,ms)=>{phases.Add((name,ms)); if(name is "target_visible" or "target_scroll")targetVisibility=name;}:null);
                        Trace(tab,key,id,editor is null?"after_denied":"after_admitted",editor is not null);
                        if(editor!=null || owned) break; // an owned acceptance run never retries admission
                        if(GridEditInteraction.EditingCellContent(grid) is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);Trace(tab,key,id,"cancel_non_text_editor",true);}
                        // Real message-pump turn allows outstanding SQL and readback to progress;
                        // no fixed sleep is inserted into the measured successful path.
                        var frame=new DispatcherFrame(); var retry=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(10)}; retry.Tick+=(_,_)=>{retry.Stop();frame.Continue=false;};retry.Start();Dispatcher.PushFrame(frame);
                    }while(begin.ElapsedMilliseconds<2000 && !Idle());
                    double beginMs=begin.Elapsed.TotalMilliseconds; double nextMs=previousEnter?.Elapsed.TotalMilliseconds??beginMs;
                    if(editor is null){ Emit($"BLOCKED {tab} field={key} row={id} ms={nextMs:F1} attempts={attempts} idle={Idle()}"); failed=true; previousEnter=null; if(owned)break; continue; }
                    var old=editor.Text; var field=NativeField(tab,key); var text=addressedOnly?inputById[id]:TextFor(tab,key,field,old,i);
                    editor.Text=text;
                    Trace(tab,key,id,"before_enter",true); var enter=Stopwatch.StartNew(); previousEnter=enter; var utc=DateTime.UtcNow;
                    ScopedEnterHarness.Enter(grid); double enterMs=enter.Elapsed.TotalMilliseconds; Trace(tab,key,id,"after_enter",true);
                    edits.Add(new(id,key,field,text,enterMs,nextMs,attempts,old,"submitted"));
                    if(i>0 && !(waitOwnReadback && i==1))targetLatency.Add((targetVisibility,nextMs,enterMs));
                    var visible=Row(id) switch {EditableEstimateRow r=>Convert.ToString(r.DisplayAmount,CultureInfo.InvariantCulture),EstimateView.MaterialsRow r=>r.PendingAmountText,EstimateView.SummaryRow r=>r.ShownMoney.Value.MSellText,_=>"?"};
                    Emit($"EDIT {tab} row={id} field={key} utc={utc:O} enter_ms={enterMs:F1} next_ms={nextMs:F1} begin_ms={beginMs:F1} attempts={attempts} visible_sale={visible}");
                    if(addressedOnly && Row(id) is EditableEstimateRow purchaseRow)
                    {
                        if(field=="note")
                        {
                            Emit($"VISIBLE_NOTE row={id} exact={purchaseRow.Note==text}");
                            if(purchaseRow.Note!=text)failed=true;
                        }
                        else
                        {
                            Emit($"VISIBLE_PURCHASE row={id} shown={purchaseRow.PreviewPurchaseText}");
                            if(text.Length==0 ? !string.IsNullOrWhiteSpace(purchaseRow.PreviewPurchaseText) : !GsNumericMatches(purchaseRow.PreviewPurchaseText,text))failed=true;
                        }
                        var candidate=Field("_scopedCellBurst");
                        if(candidate?.GetType().GetField("AddressedPurchaseLane",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(candidate) is not true)
                        {
                            Program.PumpUntil(()=>Idle()||ownedEvidence?.Unsafe()==true,"refused addressed lane cleanup");
                            throw new InvalidOperationException("Addressed input fell through to another writer; no replay");
                        }
                    }
                    if(waitOwnReadback && i==0)
                    {
                        Program.PumpUntil(()=>Field("_inputReadback") is not null || Idle(),"actual first SQL ACK and own readback");
                        heldLease=Field("_inputReadback")??throw new InvalidOperationException("Actual SQL ACK did not arm its own readback lease: "+State(tab));
                        var ready=typeof(EstimateView).GetMethod("AddressedPurchaseEditorReady",Private)!;
                        if(ready.Invoke(page,[Row(id),null,null]) is true) throw new InvalidOperationException("Same row admitted over its own readback");
                        Console.WriteLine("OWN_READBACK actual lease active; same-row denied");
                        previousEnter=null; // intentionally waited for SQL ACK, not a latency sample
                    }
                    if(waitOwnReadback && i==1)
                    {
                        var active=Field("_scopedCellBurst");
                        var superseded=active?.GetType().GetProperty("SupersededOwnRead",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(active) ??
                            active?.GetType().GetField("SupersededOwnRead",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(active);
                        if(attempts!=1 || !ReferenceEquals(heldLease,superseded))throw new InvalidOperationException("Independent editor did not consume owned readback lease");
                        Console.WriteLine("OWN_READBACK independent next editor consumed actual lease");
                    }
                    if(nextMs>Budget||enterMs>Budget){if(owned)ownedLatencyPassed=false;else failed=true;}
                    if(owned&&failed)break;
                }
                foreach(var line in buffered)Console.WriteLine(line);
                foreach(var group in phases.GroupBy(x=>x.Name))
                {
                    var times=group.Select(x=>x.Ms).Order().ToArray();
                    Console.WriteLine($"BEGIN_PHASE {tab} {group.Key} n={times.Length} p95_ms={times[(int)Math.Ceiling(times.Length*.95)-1]:F1} max_ms={times[^1]:F1}");
                }
                foreach(var group in targetLatency.GroupBy(x=>x.Target))
                {
                    var next=group.Select(x=>x.Next).Order().ToArray();
                    Console.WriteLine($"TARGET {tab} {group.Key} n={next.Length} next_p95_ms={next[(int)Math.Ceiling(next.Length*.95)-1]:F1} next_max_ms={next[^1]:F1} enter_max_ms={group.Max(x=>x.Enter):F1}");
                }
                if(Environment.GetEnvironmentVariable("GMC_INPUT_GRID_CACHE_TEST")=="1")RuntimeViewportCacheOption.Report(grid,"after_series");
                var settle=Stopwatch.StartNew();
                try
                {
                    Program.PumpUntil(()=>{Trace(tab,"settle",0,"settle");return Idle()||ownedEvidence?.Unsafe()==true;},tab+" SQL/readback settle");
                }
                catch(TimeoutException)
                {
                    var view=grid.Items as System.ComponentModel.IEditableCollectionView;
                    Console.WriteLine($"TIMEOUT {tab} {State(tab)} row_edit={view?.IsEditingItem} cell_edit={GridEditInteraction.EditingCellContent(grid) is not null} nested={page.NestedCacheAsyncInProgress} unsettled={page.HasUnsettledCacheWrites}");
                    throw;
                }
                if(ownedEvidence?.Unsafe()==true)throw new InvalidOperationException("Owned addressed SQL/readback refused; no replay");
                ownedEvidence?.Forward(edits.Select(e=>new OwnedAddressedPurchaseEvidence.Edit(e.Id,e.NativeField??"",e.Text)).ToArray(),mixedNote);
                Console.WriteLine($"SETTLE {tab} utc={DateTime.UtcNow:O} ms={settle.Elapsed.TotalMilliseconds:F1} submitted={edits.Count}");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                foreach(var e in edits)
                {
                    if(e.NativeField is null){Console.WriteLine($"UNVERIFIED {tab} field={e.Field} row={e.Id} (non-position storage)");failed=true;continue;}
                    using var command=new SqlCommand("SELECT ["+e.NativeField+"] FROM dbo.positions WHERE id=@id",conn);
                    command.Parameters.AddWithValue("@id",e.Id); var actual=command.ExecuteScalar();
                    var match=addressedOnly && e.Text.Length==0 ? actual is DBNull : actual is string s ? s==e.Text : double.TryParse(e.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double n) && actual is not null and not DBNull && Math.Abs(Convert.ToDouble(actual)-n)<.00001;
                    Console.WriteLine($"SQL {tab} field={e.Field} row={e.Id} verified={match}"); if(!match)failed=true;
                }
                if(verifyOwnUndo && edits.Count==30)
                {
                    var last=edits[^1];
                    if(last.Text!="" || rawPurchaseBefore[last.Id] is not double oldPrice)throw new InvalidOperationException("Clear test did not use a populated native cell");
                    int History(string key)=>(Field(key) as System.Collections.ICollection)?.Count??0;
                    bool NativeMatch(Edit e,bool undo)
                    {
                        using var query=new SqlCommand("SELECT purchase_price FROM dbo.positions WHERE id=@id",conn);
                        query.Parameters.AddWithValue("@id",e.Id);var actual=query.ExecuteScalar();
                        return undo && e.Id==last.Id ? actual is double d && d.Equals(oldPrice) :
                            e.Text=="" ? actual is DBNull : actual is double n && n.Equals(double.Parse(e.Text,CultureInfo.InvariantCulture));
                    }
                    foreach(bool undo in new[]{true,false})
                    {
                        int priorHistory=History(undo?"_scopedUndo":"_scopedRedo");
                        if(page.FindName(undo?"UndoButton":"RedoButton") is not Button {IsEnabled:true} button || priorHistory<1)
                            throw new InvalidOperationException("Actual history button disabled after own ACK");
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Program.PumpUntil(()=>ownedEvidence?.Unsafe()==true||Idle() && History(undo?"_scopedUndo":"_scopedRedo")==priorHistory-1,undo?"actual own Undo":"actual own Redo");
                        ownedEvidence?.HistoryStep(new(last.Id,last.NativeField??"",last.Text),undo);
                        bool exact=edits.All(e=>NativeMatch(e,undo));
                        Console.WriteLine($"HISTORY {(undo?"UNDO":"REDO")} exact_native={exact} all_30_peers_unchanged={exact}");
                        if(!exact || Field("_serverConflict") is true || Field("_saveError") is not null)throw new InvalidOperationException("Own history did not preserve the other accepted cells");
                    }
                }
                var lat=edits.Skip(1).Select(e=>e.NextMs).Order().ToArray();
                if(lat.Length>0) Console.WriteLine($"RESULT {tab} edits={edits.Count}/{attemptsRequired} p95_ms={lat[(int)Math.Ceiling(lat.Length*.95)-1]:F1} max_ms={lat[^1]:F1} enter_max_ms={edits.Max(e=>e.EnterMs):F1}");
            }
            if(owned)Console.WriteLine($"OWNED_ADDRESSED_LATENCY budget_ms={Budget} budget_pass={ownedLatencyPassed}; readback_pass={!failed}");
            return failed?1:0;
        }
    }
    static bool GsNumericMatches(string shown,string input)
    {
        var normalized=shown.Replace(" ","").Replace("\u00a0","").Replace("\u202f","");
        return decimal.TryParse(normalized,NumberStyles.Number,CultureInfo.GetCultureInfo("ru-RU"),out var actual) &&
            decimal.TryParse(input,NumberStyles.Float,CultureInfo.InvariantCulture,out var expected) && actual==Math.Round(expected,2,MidpointRounding.AwayFromZero);
    }
    internal static string? NativeField(string tab,string key)=>tab switch
    {
        "Estimate"=>key switch {"name"=>"name","unit"=>"unit","basis"=>"basis","qty"=>"qty","price"=>"price","purchase"=>"purchase_price","work"=>"work_price","note"=>"note","areaUnit"=>"area_manual",_=>null},
        "Materials"=>key switch {"Наименование"=>"name","Ед."=>"unit","Кол-во"=>"qty","Цена клиенту"=>"price","Закуп за ед."=>"purchase_price","Пометки"=>"cost_note",_=>null},
        _=>key switch {"name"=>"name","unit"=>"unit","qty"=>"qty","m_ucost"=>"purchase_price","m_uprice"=>"price","w_ucost"=>"work_cost","w_usell"=>"work_sell",_=>null}
    };
    static string TextFor(string tab,string key,string? field,string old,int i)
    {
        if(field is "name" or "note" or "cost_note" or "basis") return "S01 measurement "+DateTime.UtcNow.ToString("HHmmss",CultureInfo.InvariantCulture)+"-"+(i+1).ToString(CultureInfo.InvariantCulture);
        if(field=="unit") return old=="шт"?"м":"шт";
        if(key=="supplier" || key=="Поставщик") return "S01 test supplier";
        if(double.TryParse(old,NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.GetCultureInfo("ru-RU"),out var n) ||
            double.TryParse(old,NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out n))
            return (n+1.25).ToString("0.#####",CultureInfo.InvariantCulture);
        return (i+11).ToString(CultureInfo.InvariantCulture);
    }
}
