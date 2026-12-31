using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Db;

/// <summary>
/// SQL Server-only WPF smoke checks. Read-only; never calls SaveCell/DeletePosition.
/// Requires GMC_SMETA_SQL_CONNECTION pointing to a synthetic pilot database.
/// Explicit --metal-report-acceptance creates and drops its own local synthetic database.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if S01_STRICT_TEST
        // The downloadable diagnostic harness must not expose unrelated Pilot modes.
        if (args is not ["--s01-owned-tab-check"])
        {
            Console.Error.WriteLine("S01 test package: only the owned strict tab check is allowed.");
            return 2;
        }
        return OwnedS01TabChecks.Run();
#else
        if (args is ["--runtime-document-tree-menu-check"]) return RuntimeDocumentTreeMenuChecks.Run();
        if (args is ["--runtime-estimate-act-graph-scope-check"]) return RuntimeEstimateActGraphScopeChecks.Run();
        if (args is ["--runtime-live-tab-latency-check"]) return RuntimeLiveTabLatencyChecks.Run();
        if (args is ["--runtime-company-missing-work-parity-check"]) return RuntimeCompanyMissingWorkParityChecks.Run();
        if (args is ["--runtime-company-material-direct-parity-check"]) return RuntimeCompanyMaterialDirectParityChecks.Run();
        if (args is ["--runtime-financial-lock-transport-check"]) return RuntimeFinancialLockTransportChecks.Run();
        if (args is ["--performance-diagnostics-restart-check",var profile,var phase,var commit]) { var app=CreateApplication(); try { PerformanceDiagnosticsAboutChecks.RunRestart(profile,phase,commit); } finally { app.Shutdown(); } return 0; }
        if (args is ["--performance-diagnostics-about-check"]) { var app=CreateApplication(); try { PerformanceDiagnosticsAboutChecks.Run(); } finally { app.Shutdown(); } return 0; }
        if (args is ["--final-qa-empty-object-trash-stale-check",var staleFolderManifest]) return RuntimeFinalQaEmptyTrashChecks.RunFreshEmptyObject(staleFolderManifest,stale:true);
        if (args is ["--final-qa-empty-object-trash-check",var folderTrashManifest]) return RuntimeFinalQaEmptyTrashChecks.RunFreshEmptyObject(folderTrashManifest);
        if (args is ["--final-qa-owned-legal-transfer-prepare",var legalTransferSetup]) return RuntimeFinalQaOwnedLegalTransferChecks.Prepare(legalTransferSetup);
        if (args is ["--final-qa-owned-legal-date-prepare",var legalDateSetup]) return RuntimeFinalQaOwnedLegalTransferChecks.PrepareDate(legalDateSetup);
        if (args is ["--final-qa-owned-legal-date-check",var legalDateManifest]) return RuntimeFinalQaOwnedLegalTransferChecks.RunDate(legalDateManifest);
        if (args is ["--final-qa-owned-legal-transfer-check",var legalTransferManifest]) return RuntimeFinalQaOwnedLegalTransferChecks.Run(legalTransferManifest);
        if (args is ["--contract-lock-progress-check"]) { var app=CreateApplication(); try { ContractLockProgressChecks.Run(); } finally { app.Shutdown(); } return 0; }
        if (args is ["--excel-replacement-progress-check"]) { var app=CreateApplication(); try { ExcelReplacementProgressChecks.Run(); return 0; } finally { app.Shutdown(); } }
        if (args is ["--scoped-smr-mode-footer-check"]) { var app=CreateApplication(); try { ScopedSmrModeFooterChecks.Run(); return 0; } finally { app.Shutdown(); } }
        if (args is ["--materials-request-status-check"]) { var app=CreateApplication(); try { MaterialsRequestStatusChecks.Run(); } finally { app.Shutdown(); } return 0; }
        if (args is ["--s01-owned-fixed-stage-opening-check",var fixedStageManifest,var fixedStageMode]) return OwnedFixedStageOpeningChecks.Run(fixedStageManifest,fixedStageMode);
        if (args is ["--s01-owned-ordinary-mixed-burst-check",var ordinaryBurstManifest]) return RuntimePhysicalInputChecks.RunOwnedOrdinaryMixedBurst(ordinaryBurstManifest);
        if (args is ["--company-supplier-menu-check"]) return CompanySupplierMenuChecks.Run();
        if (args is ["--runtime-bulk-responsible-menu-check"]) return RuntimeBulkResponsibleChecks.Run();
        if (args is ["--runtime-bulk-invoice-menu-check"]) return RuntimeBulkResponsibleChecks.Run(SqlProcurementField.InvoiceRef);
        if (args is ["--runtime-bulk-order-menu-check"]) return RuntimeBulkResponsibleChecks.Run(SqlProcurementField.OrderRef);
        if (args is ["--runtime-bulk-note-menu-check"]) return RuntimeBulkResponsibleChecks.Run(SqlProcurementField.Note);
        if (args is ["--runtime-bulk-replacement-menu-check"]) return RuntimeBulkResponsibleChecks.Run(SqlProcurementField.Replacement);
        if (args is ["--runtime-independent-material-price-parity-check"]) return RuntimeIndependentMaterialPriceParityChecks.Run();
        if (args is ["--runtime-materials-palette-reuse-check",var paletteReuseManifest]) return RuntimeMaterialsPaletteReuseChecks.Run(paletteReuseManifest);
        if (args is ["--runtime-materials-supplier-absence-json-check",var supplierAbsenceJsonManifest]) return RuntimeMaterialsSupplierAbsenceJsonChecks.Run(supplierAbsenceJsonManifest);
        if (args is ["--runtime-materials-procurement-json-check",var procurementJsonManifest]) return RuntimeMaterialsProcurementJsonChecks.Run(procurementJsonManifest);
        if (args is ["--runtime-materials-company-exclusion-check",var companyExclusionManifest]) return RuntimeMaterialsCompanyExclusionChecks.Run(companyExclusionManifest);
        if (args is ["--runtime-materials-company-note-json-check",var companyNoteJsonManifest]) return RuntimeMaterialsCompanyMaterialNoteJsonChecks.Run(companyNoteJsonManifest);
        if (args is ["--runtime-finalqa-kp-copy-check"]) return RuntimeFinalQaKpCopyChecks.Run();
        if (args is ["--runtime-finalqa-excel-admission-check"]) return RuntimeFinalQaExcelAdmissionChecks.Run();
        if (args is ["--runtime-finalqa-identity-escape-check",var escapeManifest]) return RuntimeFinalQaIdentityEscapeChecks.Run(escapeManifest);
        if (args is ["--runtime-finalqa-kp-phase-gate-check",var phaseManifest]) return RuntimeFinalQaKpPhaseGateChecks.Run(phaseManifest);
        if (args is ["--runtime-finalqa-purchase-toggle-check",var purchaseToggleManifest]) return RuntimeFinalQaPurchaseToggleChecks.Run(purchaseToggleManifest);
        if (args is ["--runtime-finalqa-derived-cost-refusal-check",var derivedAreaManifest]) return RuntimeFinalQaDerivedCostRefusalChecks.Run(derivedAreaManifest);
        if (args is ["--runtime-finalqa-catalog-picker-page-check",var catalogPickerPageManifest]) return RuntimeFinalQaCatalogPickerPageChecks.Run(catalogPickerPageManifest);
        if (args is ["--runtime-finalqa-company-empty-logo-check",var companyLogoManifest]) return RuntimeFinalQaCompanyEmptyLogoChecks.Run(companyLogoManifest);
        if (args is ["--runtime-finalqa-blank-tag-save-check",var blankTagManifest]) return RuntimeFinalQaBlankTagSaveChecks.Run(blankTagManifest);
        if(args is ["--final-qa-spec-history-check",var specHistoryManifest]) return GmcSmeta.App.Checks.RuntimeFinalQaSpecHistoryChecks.Run(specHistoryManifest);
        if (args is ["--final-qa-access-history-check", var accessHistoryManifest]) return RuntimeFinalQaAccessHistoryChecks.Run(accessHistoryManifest);
        if (args is ["--final-qa-access-list-issue-check", var accessIssueManifest]) return RuntimeFinalQaAccessListIssueChecks.Run(accessIssueManifest);
        if (args is ["--s01-access-list-xlsx-check"]) return S01AccessListIssueDocumentChecks.Run();
        if(args is ["--runtime-finalqa-object-archive-gate-check",var objectArchiveManifest]) return RuntimeFinalQaObjectArchiveGateChecks.Run(objectArchiveManifest);
        if(args is ["--runtime-finalqa-section-rename-noop-check",var sectionRenameManifest]) return RuntimeFinalQaSectionRenameNoOpChecks.Run(sectionRenameManifest);
        if (args is ["--runtime-finalqa-add-row-search-check",var addRowManifest]) return RuntimeFinalQaAddRowSearchGateChecks.Run(addRowManifest);
        if (args is ["--final-qa-legal-folder-tag-cancel-check", var folderTagManifest]) return RuntimeFinalQaLegalFolderTagCancelChecks.Run(folderTagManifest);
        if (args is ["--replace-resize-choice-check", var resizeChoiceMode] && resizeChoiceMode is ("baseline" or "fixed")) return ReplaceDialogResizeChoiceChecks.Run(resizeChoiceMode == "fixed");
        if (args is ["--runtime-finalqa-kp-export-gate-check",var exportManifest]) return RuntimeFinalQaKpExportGateChecks.Run(exportManifest);
        if (args is ["--runtime-finalqa-linked-cost-idle-check"]) return RuntimePhysicalInputChecks.RunFinalQaLinkedCostIdle();
        if (args is ["--final-qa-ks-signed-check", var ksManifest, var ksDoc, var ksAct]) return RuntimeKsFinalQaChecks.Run(ksManifest, ksDoc, ksAct);
        if (args is ["--final-qa-ks-r4-signed-check", var r4Manifest, var r4Doc, var r4Act]) return RuntimeKsFinalQaChecks.RunR4(r4Manifest, r4Doc, r4Act);
        if(args is ["--final-qa-ks-volume-check", var ksVolumeManifest]) return RuntimeKsVolumeFinalQaChecks.Run(ksVolumeManifest);
        if(args is ["--final-qa-ks-progress-check", var ksProgressManifest]) return RuntimeKsVolumeFinalQaChecks.RunProgress(ksProgressManifest);
        if(args is ["--final-qa-ks-group-requisites-check", var ksGroupManifest]) return RuntimeKsVolumeFinalQaChecks.RunGroupRequisites(ksGroupManifest);
        if(args is ["--final-qa-ks-filters-check",var ksFiltersManifest]) return RuntimeKsVolumeFinalQaChecks.RunFilters(ksFiltersManifest);
        if(args is ["--final-qa-ks-samegroups-check",var ksSameGroupsManifest]) return RuntimeKsVolumeFinalQaChecks.RunSameGroups(ksSameGroupsManifest);
        if(args is ["--final-qa-ks-history-check",var ksHistoryManifest]) return RuntimeKsVolumeFinalQaChecks.RunHistory(ksHistoryManifest);
        if(args is ["--final-qa-ks-linked-member-check",var ksLinkedMemberManifest]) return RuntimeKsVolumeFinalQaChecks.RunLinkedMember(ksLinkedMemberManifest);
        if(args is ["--final-qa-card-position-search-check",var cardSearchManifest]) return RuntimeKsVolumeFinalQaChecks.RunCardSearch(cardSearchManifest);
        if(args is ["--final-qa-director-navigation-check",var directorNavigationManifest]) return GmcSmeta.App.Checks.RuntimeFinalQaDirectorNavigationChecks.Run(directorNavigationManifest);
        if (args is ["--final-qa-document-history-check", var documentHistoryManifest]) return RuntimeFinalQaDocumentHistoryChecks.Run(documentHistoryManifest);
        if (args is ["--final-qa-procurement-read-check", var procurementReadManifest]) return RuntimeFinalQaProcurementReadChecks.Run(procurementReadManifest);
        if (args is ["--runtime-procurement-sheet-pair-check"]) return RuntimeProcurementSheetPairChecks.Run();
        if (args is ["--runtime-owned-order-invoice-sheet-check"]) return RuntimeOwnedOrderInvoiceSheetChecks.Run();
        if (args is ["--runtime-owned-order-invoice-same-sheet-check"]) return RuntimeOwnedOrderInvoiceSheetChecks.Run(sameSet:true);
        if (args is ["--runtime-owned-due-invoice-sheet-check"]) return RuntimeOwnedOrderInvoiceSheetChecks.Run(duePair:true);
        if (args is ["--runtime-owned-note-invoice-sheet-check"]) return RuntimeOwnedOrderInvoiceSheetChecks.Run(notePair:true);
        if (args is ["--runtime-owned-cost-invoice-sheet-check"]) return RuntimeOwnedOrderInvoiceSheetChecks.Run(costPair:true);
        if (args is ["--final-qa-procurement-request-cancel-check", var requestManifest, var requestMode] && requestMode is ("baseline" or "fixed")) return RuntimeFinalQaProcurementRequestCancelChecks.Run(requestManifest,requestMode=="fixed");
        if (args is ["--final-qa-orders-history-check", var ordersManifest, var ordersMode] && ordersMode is ("baseline" or "fixed")) return RuntimeFinalQaOrdersHistoryChecks.Run(ordersManifest, ordersMode == "fixed");
        if (args is ["--final-qa-people-search-count-check", var peopleSearchManifest, var peopleSearchMode] && peopleSearchMode is ("baseline" or "fixed")) return RuntimeFinalQaPeopleSearchCountChecks.Run(peopleSearchManifest, peopleSearchMode == "fixed");
        if (args is ["--runtime-native-del-check"]) return RuntimeNativeDelChecks.Run();
        if (args is ["--runtime-native-del-preflight-check"]) return RuntimeNativeDelChecks.Run(readOnly:true);
        if (args is ["--final-qa-active-attachment-menu-check", var activeAttachmentManifest]) return RuntimeArchivedAttachmentMenuChecks.RunSuppliedActive(activeAttachmentManifest);
        if (args is ["--final-qa-legal-card-check", var legalCardManifest]) return RuntimeFinalQaLegalCardChecks.Run(legalCardManifest);
        if (args is ["--final-qa-company-read-check", var companyReadManifest]) return RuntimeFinalQaCompanyReadChecks.Run(companyReadManifest);
        if (args is ["--final-qa-company-contact-check", var companyContactManifest]) return RuntimeFinalQaCompanyContactChecks.Run(companyContactManifest);
        if (args is ["--final-qa-supplier-directory-check", var supplierDirectoryManifest]) return RuntimeFinalQaSupplierDirectoryChecks.Run(supplierDirectoryManifest);
        if (args is ["--final-qa-people-create-check", var peopleCreateManifest]) return RuntimeFinalQaPeopleCreateChecks.Run(peopleCreateManifest);
        if (args is ["--final-qa-directory-reorder-check", var directoryReorderManifest]) return RuntimeFinalQaDirectoryReorderChecks.Run(directoryReorderManifest);
        if (args is ["--final-qa-person-delete-check", var personDeleteManifest]) return RuntimeFinalQaPersonDeleteChecks.Run(personDeleteManifest);
        if (args is ["--final-qa-car-delete-check", var carDeleteManifest]) return RuntimeFinalQaPersonDeleteChecks.Run(carDeleteManifest,car:true);
        if (args is ["--final-qa-person-delete-menu-check", var personDeleteMenuManifest]) return RuntimeFinalQaPersonDeleteChecks.Run(personDeleteMenuManifest,contextMenu:true);
        if (args is ["--final-qa-car-delete-menu-check", var carDeleteMenuManifest]) return RuntimeFinalQaPersonDeleteChecks.Run(carDeleteMenuManifest,car:true,contextMenu:true);
        if (args is ["--final-qa-ordinary-first-supplier-check", var ordinaryFirstSupplierManifest]) return RuntimeFinalQaOrdinaryFirstSupplierChecks.Run(ordinaryFirstSupplierManifest);
        if (args is ["--final-qa-excel-preserved-check", var preservedExcelManifest]) return RuntimeExcelQuantityReviewChecks.RunPreservedRows(preservedExcelManifest);
        if (args is ["--final-qa-excel-linked-bundle-check", var linkedBundleManifest]) return RuntimeExcelQuantityReviewChecks.RunLinkedBundle(linkedBundleManifest);
        if (args is ["--final-qa-excel-peer-delete-check", var peerDeleteExcelManifest]) return RuntimeExcelQuantityReviewChecks.RunPreservedRows(peerDeleteExcelManifest,peerDelete:true);
        if (args is ["--final-qa-excel-peer-substitution-check", var peerSubstitutionExcelManifest]) return RuntimeExcelQuantityReviewChecks.RunPreservedRows(peerSubstitutionExcelManifest,peerSubstitution:true);
        if (args is ["--final-qa-tag-note-check", var tagNoteManifest]) return RuntimeFinalQaTagNoteChecks.Run(tagNoteManifest);
        if (args is ["--final-qa-catalog-rename-check", var catalogRenameManifest]) return RuntimeFinalQaCatalogRenameChecks.Run(catalogRenameManifest);
        if (args is ["--runtime-finalqa-people-directory-check",var peopleManifest]) return RuntimeFinalQaPeopleDirectoryChecks.Run(peopleManifest);
        if (args is ["--runtime-finalqa-people-mutation-check",var peopleWriteManifest]) return RuntimeFinalQaPeopleMutationChecks.Run(peopleWriteManifest);
        if (args is ["--archived-attachment-menu-check"])
        {
            var app = CreateApplication();
            try { RuntimeArchivedAttachmentMenuChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--attachment-picker-admission-check"])
        {
            var app = CreateApplication();
            try { AttachmentPickerAdmissionChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--agreement-card-row-action-check"])
        {
            var app = CreateApplication();
            try { AgreementCardRowActionChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--attachment-role-menu-check"])
        {
            var app = CreateApplication();
            try { AttachmentRoleMenuChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--card-position-search-owner-check"])
        {
            var app = CreateApplication();
            try { CardPositionSearchOwnerChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--contract-dialog-legal-defaults-check"])
        {
            var app = CreateApplication();
            try { ContractDialogLegalDefaultsChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--agreement-pdf-cancel-check"])
        {
            var app = CreateApplication();
            try { AgreementPdfCancelChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--estimate-money-labels-check"]) return EstimateMoneyLabelsChecks.Run();
        if (args is ["--runtime-excel-quantity-review-check"]) return RuntimeExcelQuantityReviewChecks.Run();
        if (args is ["--runtime-excel-mixed-review-check"]) return RuntimeExcelQuantityReviewChecks.Run(mixed:true);
        if (args is ["--runtime-excel-family-review-check"]) return RuntimeExcelQuantityReviewChecks.Run(mixed:true,family:true);
        if (args is ["--runtime-excel-formula-family-review-check"]) return RuntimeExcelQuantityReviewChecks.Run(mixed:true,family:true,formulaFamily:true);
        if (args is ["--seed-stage-forget-ui-fixture"]) return RuntimeStageForgetUiChecks.Seed();
        if (args is ["--runtime-stage-forget-ui-check"]) return RuntimeStageForgetUiChecks.Run();
        if (args is ["--excel-explicit-review-ui-check"])
        {
            var app=CreateApplication();
            try{return ExcelExplicitReviewUiChecks.Run();}
            finally{app.Shutdown();}
        }        if (args is ["--seed-guid-letter-metadata-fixture"]) return RuntimeGuidLetterMetadataChecks.Seed();
        if (args is ["--seed-guid-letter-open-fixture"]) return RuntimeGuidLetterMetadataChecks.SeedOpen();
        if (args is ["--seed-guid-letter-header-fixture"]) return RuntimeGuidLetterMetadataChecks.SeedHeader();
        if (args is ["--prepare-guid-dop-letter-fixture"]) return RuntimeGuidDopLetterFixtureChecks.Prepare();
        if (args is ["--runtime-guid-letter-file-append-ui-check"])
        {
            var app=CreateApplication();
            try{return RuntimeGuidLetterFileAppendUiChecks.Run();}
            finally{app.Shutdown();}
        }
        if (args is ["--runtime-guid-letter-create-ui-check"])
        {
            var app=CreateApplication();
            try{return RuntimeGuidLetterCreateUiChecks.Run();}
            finally{app.Shutdown();}
        }
        if (args is ["--runtime-guid-letter-header-ui-check"])
        {
            var app=CreateApplication();
            try{return RuntimeGuidLetterHeaderUIChecks.Run();}
            finally{app.Shutdown();}
        }
        if (args is ["--runtime-guid-letter-open-readonly-check"])
        {
            var app=CreateApplication();
            try{return RuntimeGuidLetterOpenReadOnlyChecks.Run();}
            finally{app.Shutdown();}
        }
        if (args is ["--runtime-guid-letter-metadata-check"]) return RuntimeGuidLetterMetadataChecks.Run();
        if (args is ["--runtime-guid-letter-metadata-ui-check"])
        {
            var app=CreateApplication();
            try{return RuntimeGuidLetterMetadataUiChecks.Run();}
            finally{app.Shutdown();}
        }
        if (args is ["--runtime-guid-letter-history-ui-check"])
        {
            var app=CreateApplication();
            try{return RuntimeGuidLetterHistoryUiChecks.Run();}
            finally{app.Shutdown();}
        }
        if (args is ["--letter-draft-editor-check"])
        {
            var app = CreateApplication();
            try { ScopedLetterEditorChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--generated-slot-owner-packet-diff",var ownerPacketManifest]) return RuntimeGeneratedSlotOwnerPacketChecks.Run(ownerPacketManifest);

        if (args is ["--summary-row-sequence-check"])
        {
            var app=CreateApplication();
            try { SummaryRowSequenceChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--estimate-frame-reopen-check"])
        {
            var app = CreateApplication();
            try { CheckSummaryTableFrame(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--tab-column-fit-check"])
        {
            var app = CreateApplication();
            try { ViewportColumnFitChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--totals-rows-check"])
        {
            var app = CreateApplication();
            try { TotalsRowsCurrentChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--linked-kp-money-opening-check"])
        {
            var app = CreateApplication();
            try { LinkedKpMoneyOpeningChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--materials-prewarm-check"])
        {
            var app = CreateApplication();
            try { MaterialsPrewarmChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--tab-sql-readonly-check", var configPath, var exportPath])
            return TabSqlReadChecks.Run(configPath, exportPath);
        if (args is ["--ks-opening-tags-readonly-check"])
            return RuntimeKsOpeningTagsChecks.Run();
        if (args is ["--ks-embedded-check"])
        {
            var app = CreateApplication();
            try { KsEmbeddedLifecycleChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--summary-system-transfer-held-check"])
        {
            var app = CreateApplication();
            try { SummarySystemTransferFrameChecks.Run(); Console.WriteLine("PASS held Summary system transfer"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--summary-price-exchange-check"])
        {
            var app = CreateApplication();
            try { SummaryPriceExchangeChecks.Run(); Console.WriteLine("PASS Summary price exchange"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--materials-same-label-check"])
        {
            var app = CreateApplication();
            try { GridEditInteraction.Install(); MaterialsScopedEnterChecks.RunSameLabels(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--summary-group-editor-owner-check"])
        {
            var app = CreateApplication();
            try { GridEditInteraction.Install(); SummaryGroupEditorOwnerChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--ui-response-check"])
        {
            var app = CreateApplication();
            try { UiResponseChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--materials-exact-aggregate-suffix-check"])
        {
            var app = CreateApplication();
            try { UiResponseChecks.CheckMaterialsExactAggregateSuffix(); Console.WriteLine("PASS exact Materials aggregate suffix"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        if (args is ["--materials-visible-check"])
        {
            MaterialsVisibleRowsChecks.Run();
            Console.WriteLine("PASS materials visible rows checks");
            return 0;
        }
        if (args is ["--materials-snapshot-check"])
        {
            MaterialsVisibleRowsChecks.CheckEqualSnapshotSource();
            Console.WriteLine("PASS equal Materials Snapshot ownership");
            return 0;
        }
        if (args is ["--runtime-linked-purchase-effect-check"]) return RuntimeLinkedPurchaseEffectChecks.Run();
        if (args is ["--runtime-linked-rest-copy-witness-check"]) return RuntimeLinkedRestCopyWitnessChecks.Run();
        if (args is ["--runtime-linked-rest-copy-write-check"]) return RuntimeLinkedRestCopyWriteChecks.Run();
        if (args is ["--runtime-linked-rest-copy-readback-check"]) return RuntimeLinkedRestCopyReadbackChecks.Run();
        if (args is ["--runtime-addressed-linked-sale-effect-check"]) return RuntimeAddressedLinkedSaleEffectChecks.Run();
        if (args is ["--runtime-financial-root-series-concurrent-check"]) return RuntimeFinancialRootSeriesConcurrentChecks.Run();
        if (args is ["--runtime-empty-kp-create-ui-check"]) return RuntimeEmptyKpCreationUIChecks.Run();
        if (args is ["--runtime-owned-shipment-add-check",var shipmentAddManifest]) return RuntimeOwnedShipmentRemovalChecks.Run(shipmentAddManifest,addition:true);
        if (args is ["--runtime-owned-shipment-removal-check",var shipmentRemovalManifest]) return RuntimeOwnedShipmentRemovalChecks.Run(shipmentRemovalManifest);
        if (args is ["--runtime-procurement-first-receipt-check",var firstReceiptManifest]) return RuntimeProcurementFirstReceiptChecks.Run(firstReceiptManifest);
        if (args is ["--runtime-procurement-next-receipt-check",var nextReceiptManifest]) return RuntimeProcurementFirstReceiptChecks.Run(nextReceiptManifest,next:true);
        if (args is ["--runtime-procurement-next-stale-check",var nextStaleManifest]) return RuntimeProcurementFirstReceiptChecks.RunStale(nextStaleManifest);
        if (args is ["--runtime-procurement-next-v1-first-check",var nextV1FirstManifest]) return RuntimeProcurementFirstReceiptChecks.RunLegacyFirst(nextV1FirstManifest);
        if (args is ["--runtime-procurement-next-v1-refusal-check",var nextV1RefusalManifest]) return RuntimeProcurementFirstReceiptChecks.RunLegacyRefusal(nextV1RefusalManifest);
        if (args is ["--runtime-procurement-manufactured-next-check",var manufacturedNextManifest]) return RuntimeProcurementFirstReceiptChecks.RunManufactured(manufacturedNextManifest);
        if (args is ["--runtime-procurement-third-receipt-check",var thirdReceiptManifest]) return RuntimeProcurementFirstReceiptChecks.RunThird(thirdReceiptManifest);
        if (args is ["--runtime-procurement-object-return-check",var returnManifest]) return RuntimeProcurementFirstReceiptChecks.RunObjectReturn(returnManifest);
        if (args is ["--runtime-procurement-third-old-setup-check",var thirdOldSetupManifest]) return RuntimeProcurementFirstReceiptChecks.RunThirdOldSetup(thirdOldSetupManifest);
        if (args is ["--runtime-procurement-third-old-refusal-check",var thirdOldRefusalManifest]) return RuntimeProcurementFirstReceiptChecks.RunThirdOldRefusal(thirdOldRefusalManifest);
        if (args is ["--runtime-procurement-third-redo-refusal-check",var thirdRedoRefusalManifest]) return RuntimeProcurementFirstReceiptChecks.RunThirdRedoRefusal(thirdRedoRefusalManifest);
        if (args is ["--runtime-procurement-third-stale-check",var thirdStaleManifest]) return RuntimeProcurementFirstReceiptChecks.RunThirdStale(thirdStaleManifest);
        if (args is ["--runtime-procurement-extra-create-check",var extraCreateManifest]) return RuntimeProcurementExtraCreateChecks.Run(extraCreateManifest);
        if (args is ["--runtime-procurement-extra-delete-check",var extraDeleteManifest]) return RuntimeProcurementExtraDeleteChecks.Run(extraDeleteManifest);
        if (args is ["--runtime-procurement-extra-edit-check",var extraEditManifest]) return RuntimeProcurementExtraEditChecks.Run(extraEditManifest);
        if (args is ["--runtime-procurement-shop-request-check",var shopRequestManifest]) return RuntimeProcurementShopRequestChecks.Run(shopRequestManifest);
        if (args is ["--owned-section-history",var sectionManifest]) return RuntimeSectionStepsChecks.RunOwned(sectionManifest);
        if (args is ["--runtime-section-steps-check", "stay" or "move" or "modal"]) return RuntimeInputBurstChecks.Run(args[1]);
        if (args is ["--runtime-input-burst-check"]) return RuntimeInputBurstChecks.Run();
        if (args is ["--runtime-cost-cells"]) return RuntimeCostCellChecks.Run();
        if (args is ["--s01-order-issue-document-check"]) return S01OrderIssueDocumentChecks.Run();
        if (args is ["--s01-owned-order-issue-ui-check"]) return RuntimeOwnedOrderIssueChecks.Run();
        if (args is ["--s01-runtime-admission-contract"]) return S01RuntimeAdmissionChecks.Run();
        if (args is [var mixed, var manifest, var outcome] && mixed is ("--s01-owned-pnr-quantity-check" or "--s01-owned-pnr-sale-check" or
            "--s01-owned-quantity-pnr-check" or "--s01-owned-sale-pnr-check" or "--s01-owned-transport-quantity-check" or
            "--s01-owned-transport-sale-check" or "--s01-owned-quantity-transport-check" or "--s01-owned-sale-transport-check" or
            "--s01-owned-smr-quantity-check" or "--s01-owned-smr-sale-check" or
            "--s01-owned-quantity-smr-check" or "--s01-owned-sale-smr-check" or
            "--s01-owned-expense-quantity-check" or "--s01-owned-expense-sale-check" or
            "--s01-owned-quantity-expense-check" or "--s01-owned-sale-expense-check") &&
            outcome is ("confirm" or "refuse"))
            return OwnedPnrQuantityChecks.Run(manifest, outcome=="refuse",sale:mixed.Contains("sale",StringComparison.Ordinal),
                reverse:mixed.StartsWith("--s01-owned-quantity-",StringComparison.Ordinal) || mixed.StartsWith("--s01-owned-sale-",StringComparison.Ordinal),
                transport:mixed.Contains("transport",StringComparison.Ordinal),
                expenseKind:mixed.Contains("expense",StringComparison.Ordinal) ? SqlTotalsArticle.TransportCost : null,
                smr:mixed.Contains("smr",StringComparison.Ordinal));
        if (args is [var expenseCheck,var expenseManifest,var expenseOutcome,var expenseField,var rootField,var order] &&
            expenseCheck is ("--s01-owned-mixed-expense-check" or "--s01-owned-mixed-expense-clear-check") &&
            expenseOutcome is ("confirm" or "refuse") && rootField is ("qty" or "price") && order is ("expense" or "root") &&
            SqlTotalsArticlePolicy.TryFind(expenseField,out var expenseKind) && SqlTotalsArticlePolicy.ExpenseLine(expenseKind) is not null)
            return OwnedPnrQuantityChecks.Run(expenseManifest,expenseOutcome=="refuse",sale:rootField=="price",
                reverse:order=="root",expenseKind:expenseKind,clearExpense:expenseCheck=="--s01-owned-mixed-expense-clear-check");
        if (args is ["--s01-owned-percent-mixed-root-check",var percentManifest,var percentOutcome,var percentField,var percentRoot,var percentOrder] &&
            percentOutcome is ("confirm" or "refuse") && percentRoot is ("qty" or "price") && percentOrder is ("article" or "root") &&
            SqlTotalsArticlePolicy.TryFind(percentField,out var percentKind) && SqlTotalsArticlePolicy.AllowsMixedRootMode(percentKind,"percent"))
            return OwnedPnrQuantityChecks.Run(percentManifest,percentOutcome=="refuse",sale:percentRoot=="price",
                reverse:percentOrder=="root",transport:percentKind==SqlTotalsArticle.TransportAmount,
                expenseKind:SqlTotalsArticlePolicy.ExpenseLine(percentKind) is not null ? percentKind : null,mode:"percent",
                footerPercent:percentKind==SqlTotalsArticle.SmrPercent);
        if (args is ["--s01-owned-derived-mixed-root-check",var derivedManifest,var derivedOutcome,var smrMode,var derivedField,var derivedRoot,var derivedOrder] &&
            smrMode is ("pos" or "systems") && derivedOutcome is ("confirm" or "refuse") && derivedRoot is ("qty" or "price") && derivedOrder is ("article" or "root") &&
            SqlTotalsArticlePolicy.TryFind(derivedField,out var derivedKind) && SqlTotalsArticlePolicy.AllowsMixedRootMode(derivedKind,smrMode))
            return OwnedPnrQuantityChecks.Run(derivedManifest,derivedOutcome=="refuse",sale:derivedRoot=="price",
                reverse:derivedOrder=="root",transport:derivedKind==SqlTotalsArticle.TransportAmount,
                expenseKind:SqlTotalsArticlePolicy.ExpenseLine(derivedKind) is not null ? derivedKind : null,mode:smrMode);
        if (args is ["--s01-owned-mixed-triple-check",var tripleManifest,var tripleOutcome,var tripleRoot] &&
            tripleOutcome is ("confirm" or "refuse") && tripleRoot is ("qty" or "price"))
            return OwnedPnrQuantityChecks.Run(tripleManifest,tripleOutcome=="refuse",sale:tripleRoot=="price",reverse:true,triple:true);
        if (args is ["--s01-owned-mixed-triple-check",var orderedManifest,var orderedOutcome,var orderedRoot,var orderedIndex] &&
            orderedOutcome is ("confirm" or "refuse") && orderedRoot is ("qty" or "price") && orderedIndex is ("1" or "2"))
            return OwnedPnrQuantityChecks.Run(orderedManifest,orderedOutcome=="refuse",sale:orderedRoot=="price",triple:true,
                tripleRootIndex:orderedIndex=="1" ? 1 : 2);
        if (args is ["--s01-owned-two-roots-article-check",var rootsManifest,var rootsOutcome,var rootsField] &&
            rootsOutcome is ("confirm" or "refuse") && rootsField is ("qty" or "price"))
            return OwnedPnrQuantityChecks.Run(rootsManifest,rootsOutcome=="refuse",sale:rootsField=="price",reverse:true,twoRoots:true);
        if (args is ["--s01-owned-two-roots-article-check",var orderedRootsManifest,var orderedRootsOutcome,var orderedRootsField,var articleIndex] &&
            orderedRootsOutcome is ("confirm" or "refuse") && orderedRootsField is ("qty" or "price") && articleIndex is ("0" or "1"))
            return OwnedPnrQuantityChecks.Run(orderedRootsManifest,orderedRootsOutcome=="refuse",sale:orderedRootsField=="price",
                reverse:articleIndex=="1",twoRoots:true,twoRootArticleIndex:articleIndex=="0" ? 0 : 1);
        if (args is ["--s01-owned-mixed-fields-article-check",var mixedFieldsManifest,var mixedFieldsOutcome,var firstField,var mixedArticleIndex] &&
            mixedFieldsOutcome is ("confirm" or "refuse") && firstField is ("qty" or "price") && mixedArticleIndex is ("0" or "1" or "2"))
            return OwnedPnrQuantityChecks.Run(mixedFieldsManifest,mixedFieldsOutcome=="refuse",sale:firstField=="price",
                reverse:mixedArticleIndex!="0",twoRoots:true,twoRootArticleIndex:int.Parse(mixedArticleIndex),oppositeRootField:true);
        if (args is ["--s01-owned-four-mixed-check",var fourManifest,var fourOutcome,var fourRoot,var fourRootCount,var fourOrder] &&
            fourOutcome is ("confirm" or "refuse") && fourRoot is ("qty" or "price") && fourRootCount is ("1" or "2") && fourOrder is ("roots" or "articles"))
            return OwnedPnrQuantityChecks.Run(fourManifest,fourOutcome=="refuse",sale:fourRoot=="price",
                reverse:fourOrder=="roots",twoRoots:fourRootCount=="2",oppositeRootField:fourRootCount=="2",fourWrites:true);
        if (args is ["--s01-owned-four-mixed-order-check",var layoutManifest,var layoutOutcome,var layoutRoot,var layout] &&
            layoutOutcome is ("confirm" or "refuse") && layoutRoot is ("qty" or "price") &&
            layout.Length==4 && layout.Count(c=>c=='r') is (1 or 2) && layout.All(c=>c is 'a' or 'r'))
            return OwnedPnrQuantityChecks.Run(layoutManifest,layoutOutcome=="refuse",sale:layoutRoot=="price",
                reverse:layout[0]=='r',twoRoots:layout.Count(c=>c=='r')==2,oppositeRootField:true,fourWrites:true,fourSequence:layout);
        if (args is ["--s01-owned-mixed-series-check",var seriesManifest,var seriesOutcome,var seriesRoot,var seriesLayout] &&
            seriesOutcome is ("confirm" or "refuse") && seriesRoot is ("qty" or "price") && seriesLayout.Length>=5 &&
            seriesLayout.All(c=>c is 'a' or 'r') &&
            SqlTotalsArticlePolicy.FitsMixedRootSeries(seriesLayout.Count(c=>c=='r'),seriesLayout.Count(c=>c=='a')))
            return OwnedPnrQuantityChecks.Run(seriesManifest,seriesOutcome=="refuse",sale:seriesRoot=="price",
                reverse:seriesLayout[0]=='r',twoRoots:seriesLayout.Count(c=>c=='r')==2,oppositeRootField:true,fourWrites:true,fourSequence:seriesLayout);
        if (args is ["--s01-owned-filtered-summary-work-check",var filteredWorkManifest]) return OwnedFilteredSummaryGroupChecks.Run(filteredWorkManifest);
        if (args is ["--s01-owned-mixed-linked-qty-check",var mixedQtyManifest]) return OwnedMixedLinkedQuantityChecks.Run(mixedQtyManifest);
        if (args is ["--ks-opening-native-linked-systems-check",var ksSystemsManifest]) return OwnedKsOpeningChecks.Run(ksSystemsManifest,linked:true,systems:true);
        if (args is ["--s01-owned-ks-linked-fixed-child-opening-2500-check",var ksFixedManifest]) return OwnedKsOpeningChecks.Run(ksFixedManifest,linked:true,fixedChild:true);
        if (args is ["--ks-opening-native-linked-check",var ksLinkedManifest]) return OwnedKsOpeningChecks.Run(ksLinkedManifest,linked:true);
        if (args is ["--ks-opening-native-unsigned-check",var ksOpeningManifest]) return OwnedKsOpeningChecks.Run(ksOpeningManifest);
        if (args is ["--owned-estimate-opening-grant-check", var grantManifest, var grantDoc, var grantJournal, var grantCheckpoint]) return OwnedEstimateOpeningGrantChecks.Run(grantManifest, grantDoc, grantJournal, grantCheckpoint);
        if (args is ["--s01-owned-tab-check"]) return OwnedS01TabChecks.Run();
        if (args.Length == 1 && args[0] == "--s1-note-owner-check")
        {
            var ownerApp = CreateApplication();
            try { S1ScopedNoteOwnerChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
            finally { ownerApp.Shutdown(); }
        }
        if (args.Length == 1 && args[0] == "--f61-network-client")
        {
            var networkApp = CreateApplication();
            try { F61NetworkClientChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name); return 1; }
            finally { networkApp.Shutdown(); }
        }
        if (args.Length == 1 && args[0] == "--materials-drag-check")
        {
            var app = CreateApplication();
            try { MaterialsDragChecks.Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app.Shutdown(); }
        }
        try
        {
            if (args.Length == 1 && args[0] == "--financial-columns-check" ||
                args.Length == 2 && args[0] == "--demo" &&
                Environment.GetEnvironmentVariable("GMC_FINANCIAL_COLUMNS_CHECK") == "1")
            {
                if (args[0] == "--demo") GmcSmeta.Core.Demo.DemoMode.ConfigureProcess(args);
                var financialApp = CreateApplication();
                FinancialColumnsChecks.Run();
                financialApp.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--error-journal-check")
            {
                var journalApp = CreateApplication();
                ErrorJournalChecks.Run();
                journalApp.Shutdown();
                return 0;
            }
            if (args is ["--estimate-phase-check"])
            {
                var phaseApp = CreateApplication();
                try { EstimatePhaseChecks.Run(); }
                finally { phaseApp.Shutdown(); }
                return 0;
            }
            if (args is ["--estimate-color-check"])
            {
                var colorApp = CreateApplication();
                try { EstimateColorChecks.Run(); }
                finally { colorApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--summary-markup-cell-check")
            {
                var markupApp = CreateApplication();
                SummaryMarkupCellChecks.Run();
                markupApp.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--concurrent-cell-check")
            {
                var concurrentApp = CreateApplication();
                ConcurrentCellChecks.Run();
                concurrentApp.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--excel-schedule-parity-check")
            {
                var excelApp = CreateApplication();
                try { ExcelScheduleParityChecks.Run(); }
                finally { excelApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--summary-excel-check")
            {
                SummaryExcelChecks.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] is "--material-undo-check" or "--cost-tabs-toolbar-check" or "--estimate-toolbar-check" or "--summary-sort-check")
            {
                var materialApp = CreateApplication();
                MaterialUndoAcceptanceChecks.Run(toolbarOnly: args[0] == "--cost-tabs-toolbar-check",
                    estimateOnly: args[0] == "--estimate-toolbar-check", summarySortOnly: args[0] == "--summary-sort-check");
                materialApp.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--stage-undo-check")
            {
                var stageApp = CreateApplication();
                StageUndoAcceptanceChecks.Run();
                stageApp.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--fill-work-check")
            {
                var fillApp = CreateApplication();
                FillWorkAcceptanceChecks.Run();
                fillApp.Shutdown();
                return 0;
            }
            if (args is ["--metal-receive-dialog-check"])
            {
                var metalReceiveApp = CreateApplication();
                try { MetalReceiveDialogChecks.Run(); return 0; }
                finally { metalReceiveApp.Shutdown(); }
            }
            if (args.Length == 2 && args[0] == "--metal-report-acceptance")
            {
                MetalReportAcceptanceChecks.Run(args[1]);
                return 0;
            }
            if (args.Length == 1 && args[0] is "--rate-transfer-check" or "--rate-transfer-loaded-check")
            {
                var rateApp = CreateApplication();
                RateTransferDialogChecks.Run(args[0] == "--rate-transfer-loaded-check");
                rateApp.Shutdown();
                return 0;
            }
            if (args is ["--accepted-cost-visits-check"])
            {
                var visitsApp = CreateApplication();
                try { AcceptedCostVisitsChecks.Run(); }
                finally { visitsApp.Shutdown(); }
                return 0;
            }
            if (args is ["--instant-input-burst-check"])
            {
                var burstApp = CreateApplication();
                try { GridEditInteraction.Install(); InstantInputBurstChecks.Run(); }
                finally { burstApp.Shutdown(); }
                return 0;
            }
            if (args is ["--materials-native-raw-check"])
            {
                var rawApp = CreateApplication();
                try { GridEditInteraction.Install(); MaterialsScopedEnterChecks.RunNativeRaw(); }
                finally { rawApp.Shutdown(); }
                return 0;
            }
            if (args is ["--summary-totals-return-check"])
            {
                var summaryTotalsReturnApp = CreateApplication();
                try { GridEditInteraction.Install(); SummaryTotalsReturnChecks.Run(); }
                finally { summaryTotalsReturnApp.Shutdown(); }
                return 0;
            }
            if (args is ["--scoped-enter-material-note-kp-sale-return-check"])
            {
                var noteSaleApp = CreateApplication();
                try { GridEditInteraction.Install(); MaterialsScopedEnterChecks.RunWarmMaterialNoteKpSaleReturn(); }
                finally { noteSaleApp.Shutdown(); }
                return 0;
            }
            if (args is ["--scoped-enter-four-distinct-numbers"])
            {
                var fourDistinctApp = CreateApplication();
                try { GridEditInteraction.Install(); MaterialsScopedEnterChecks.RunWarmFourDistinctNumbers(); }
                finally { fourDistinctApp.Shutdown(); }
                return 0;
            }
            if (args is ["--scoped-enter-kp-sale-material-qty-check"])
            {
                var kpSaleMaterialQtyApp = CreateApplication();
                try { GridEditInteraction.Install(); MaterialsScopedEnterChecks.RunWarmKpSaleMaterialQty(); }
                finally { kpSaleMaterialQtyApp.Shutdown(); }
                return 0;
            }
            if(args is ["--scoped-linked-qty-held-check"])
            {
                var linkedQuantityApp=CreateApplication();
                try {GridEditInteraction.Install();ScopedLinkedQuantityChecks.Run();}
                finally {linkedQuantityApp.Shutdown();}
                return 0;
            }
            if (args is ["--scoped-enter-warm-qty-kp-sale-check"])
            {
                var warmQuantityApp = CreateApplication();
                try { GridEditInteraction.Install(); MaterialsScopedEnterChecks.RunWarmQtyKpSale(); }
                finally { warmQuantityApp.Shutdown(); }
                return 0;
            }
            if (args is ["--waiting-input-check"])
            {
                var waitingApp = CreateApplication();
                try
                {
                    GridEditInteraction.Install();
                    ScopedEstimateEnterChecks.CheckWaitingInput();
                    MaterialsScopedEnterChecks.CheckWaitingInput();
                    SummaryEnterChecks.CheckWaitingInput();
                }
                finally { waitingApp.Shutdown(); }
                return 0;
            }
            if (args is ["--scoped-enter-check"] or ["--scoped-enter-check", "kp" or "materials" or "summary" or "totals" or "ks"])
            {
                var enterApp = CreateApplication();
                try
                {
                    GridEditInteraction.Install();
                    var view = args.Length == 2 ? args[1] : null;
                    if (view is null or "kp") ScopedEstimateEnterChecks.Run();
                    if (view is null or "materials") MaterialsScopedEnterChecks.Run();
                    if (view is null or "summary") SummaryEnterChecks.Run();
                    if (view is null or "totals") TotalsEnterChecks.Run();
                    if (view is null or "ks") KsScopedEnterChecks.Run();
                }
                finally { enterApp.Shutdown(); }
                return 0;
            }
            if (args is ["--summary-retail-opening-check"])
            {
                var retailApp = CreateApplication();
                try { SummaryWideProjectionChecks.CheckedRetailSort(SummaryRetailMenuChecks.Run); }
                finally { retailApp.Shutdown(); }
                Console.WriteLine("Summary retail sort: real menu / 3300 native rows, stable ties, subtree and fallback checks (no SQL).");
                return 0;
            }
            if (args is ["--summary-opening-input-check"])
            {
                var inputApp = CreateApplication();
                try { SummaryOpeningInputChecks.Run(); }
                finally { inputApp.Shutdown(); }
                return 0;
            }
            if (args is ["--summary-opening-stability-check"])
            {
                var fitApp = CreateApplication();
                try { SummaryOpeningStabilityChecks.Run(); }
                finally { fitApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ks-resource-check")
            {
                var ksResourceApp = CreateApplication();
                LazyContractActsChecks.Run();
                ksResourceApp.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ks-tree-drag-check")
            {
                var dragApp = CreateApplication();
                KsTreeDragChecks.Run();
                dragApp.Shutdown();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--background-agreement-check")
            {
                var background = CreateApplication();
                BackgroundAgreementChecks.Run(args[1]);
                background.Shutdown();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--background-estimate-check")
            {
                AppContext.SetSwitch("Switch.System.Windows.Controls.Text.UseAdornerForTextboxSelectionRendering", false);
                var background = CreateApplication();
                BackgroundEstimateChecks.Run(args[1]);
                background.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--column-menu-check")
            {
                ColumnMenuChecks.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--legacy-summary-check")
            {
                SummaryProjectionMoneyChecks.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--estimate-footer-check")
            {
                EstimateFooterLayoutChecks.Run();
                return 0;
            }
            if ((args.Length is 4 or 5) && args[0] == "--visual-diff")
            {
                VisualDifferenceChecks.CompareFiles(args[1], args[2], args[3], args.Length == 5 ? args[4] : null);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--icon-catalog")
            {
                var iconApp = CreateApplication();
                try { VisualAuditChecks.ShowInteractiveIconCatalog(); }
                finally { iconApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 2 && args[0] == "--materials-grid-check")
            {
                var materialsApp = CreateApplication();
                try { MaterialsGridAuditChecks.Run(args[1]); }
                finally { materialsApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 2 && args[0] == "--document-header-glyph-check")
            {
                var headerApp = CreateApplication();
                DocumentTabScopeChecks.Run();
                DocumentHeaderGlyphChecks.Run(args[1]);
                headerApp.Shutdown();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--icon-states-check")
            {
                var statesApp = CreateApplication();
                IconStatesChecks.Run(args[1]);
                statesApp.Shutdown();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--toolbar-icon-check")
            {
                var iconApp = CreateApplication();
                ToolbarIconChecks.Run(args[1]);
                iconApp.Shutdown();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--navigation-surface-check")
            {
                var navigationApp = CreateApplication();
                NavigationSurfaceChecks.Run(args[1]);
                navigationApp.Shutdown();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--navigation-glyph-check")
            {
                var navigationApp = CreateApplication();
                NavigationGlyphChecks.Run(args[1]);
                navigationApp.Shutdown();
                return 0;
            }
            // Paired design acceptance: the real workspace in its own --demo mode (the demo guard
            // binds the process to exactly this command line), output chosen through the environment.
            var gridChromeOutput = Environment.GetEnvironmentVariable("GMC_ESTIMATE_GRID_CHROME_OUT");
            var gridLayoutOutput = Environment.GetEnvironmentVariable("GMC_ESTIMATE_GRID_LAYOUT_OUT");
            var gridOutput = Environment.GetEnvironmentVariable("GMC_ESTIMATE_GRID_OUT");
            var kpTotalsOutput = Environment.GetEnvironmentVariable("GMC_KP_TOTALS_OUT");
            var gridAuditOutput = Environment.GetEnvironmentVariable("GMC_GRID_AUDIT_OUT");
            var headerOutput = Environment.GetEnvironmentVariable("GMC_ESTIMATE_HEADER_OUT");
            if (args.Length == 2 && args[0] == "--demo" &&
                (gridAuditOutput is { Length: > 0 } || kpTotalsOutput is { Length: > 0 } || headerOutput is { Length: > 0 } || gridChromeOutput is { Length: > 0 } || gridLayoutOutput is { Length: > 0 } || gridOutput is { Length: > 0 } ||
                 Environment.GetEnvironmentVariable("GMC_ESTIMATE_FOOTER_OUT") is { Length: > 0 } ||
                 Environment.GetEnvironmentVariable("GMC_PAIRED_DUMP_OUT") is { Length: > 0 }))
            {
                GmcSmeta.Core.Demo.DemoMode.ConfigureProcess(args);
                var pairedApp = CreateApplication();
                VisualRenderingPolicy.Install();
                WindowWorkArea.Install();
                ContextMenuIcons.InstallSeparatorNormalization();
                GridEditInteraction.Install();
                GridSortInteraction.Install();
                try
                {
                    if (gridAuditOutput is { Length: > 0 })
                        EstimateFooterDesignChecks.Run(gridAuditOutput, args[1], GridAuditChecks.Run);
                    else if (kpTotalsOutput is { Length: > 0 })
                        EstimateFooterDesignChecks.Run(kpTotalsOutput, args[1], KpTotalsDesignChecks.Run);
                    else if (headerOutput is { Length: > 0 })
                        EstimateFooterDesignChecks.Run(headerOutput, args[1], EstimateHeaderDesignChecks.Run, [2, 3, 4]);
                    else if (gridChromeOutput is { Length: > 0 })
                        EstimateFooterDesignChecks.Run(gridChromeOutput, args[1], EstimateGridChromeDesignChecks.Run, [2, 5]);
                    else if (gridLayoutOutput is { Length: > 0 })
                        EstimateFooterDesignChecks.Run(gridLayoutOutput, args[1], EstimateGridLayoutDesignChecks.Run, [2, 5]);
                    else if (gridOutput is { Length: > 0 })
                        EstimateFooterDesignChecks.Run(gridOutput, args[1], EstimateGridDesignChecks.Run);
                    else if (Environment.GetEnvironmentVariable("GMC_ESTIMATE_FOOTER_OUT") is { Length: > 0 } footerOutput)
                        EstimateFooterDesignChecks.Run(footerOutput, args[1]);
                    else
                    {
                        var documents = (Environment.GetEnvironmentVariable("GMC_PAIRED_DUMP_DOCUMENTS") ?? "3,2,4")
                            .Split(',').Select(int.Parse).ToArray();
                        PairedSurfaceDump.Run(Environment.GetEnvironmentVariable("GMC_PAIRED_DUMP_OUT")!, args[1], documents);
                    }
                }
                finally { pairedApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 2 && args[0] == "--visual-audit")
            {
                var auditApp = CreateApplication();
                VisualAuditChecks.Export(args[1]);
                auditApp.Shutdown();
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--director-home-layout-check")
            {
                var layoutApp = CreateApplication();
                try { DirectorHomeLayoutChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { layoutApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--director-home14-check")
            {
                var directorApp = CreateApplication();
                try { DirectorHome14Checks.Run(args.Length == 2 ? args[1] : null); }
                finally { directorApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--director-home18-check")
            {
                var moneyApp = CreateApplication();
                try { DirectorHome18Checks.Run(args.Length == 2 ? args[1] : null); }
                finally { moneyApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--director-home16-check")
            {
                var alignApp = CreateApplication();
                try { DirectorHome16Checks.Run(args.Length == 2 ? args[1] : null); }
                finally { alignApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--frame-ownership-check")
            {
                var frameApp = CreateApplication();
                try { FrameOwnershipChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { frameApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--shadow-layout-check")
            {
                var shadowApp = CreateApplication();
                try { ShadowLayoutChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { shadowApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--window-fit-check")
            {
                var fitApp = CreateApplication();
                try { WindowFitChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { fitApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--style-override-check")
            {
                var styleApp = CreateApplication();
                try { StyleOverrideChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { styleApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--procurement-grid-check")
            {
                var procurementGridApp = CreateApplication();
                try { ProcurementGridDesignChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { procurementGridApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--procurement-badge-check")
            {
                var procurementBadgeApp = CreateApplication();
                try { ProcurementBadgeChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { procurementBadgeApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--procurement-history-check")
            {
                var procurementHistoryApp = CreateApplication();
                try { ProcurementHistoryCompactChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { procurementHistoryApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--procurement-shop-check")
            {
                var procurementShopApp = CreateApplication();
                try { ProcurementShopSelectionChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { procurementShopApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--procurement-filter-check")
            {
                var procurementFilterApp = CreateApplication();
                try { ProcurementFilterChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { procurementFilterApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--summary-toolbar-check")
            {
                var summaryToolbarApp = CreateApplication();
                try { SummaryToolbarChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { summaryToolbarApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--summary-filter-check")
            {
                var summaryFilterApp = CreateApplication();
                try { SummaryFilterChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { summaryFilterApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--summary-missing-check")
            {
                var summaryMissingApp = CreateApplication();
                try { SummaryMissingChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { summaryMissingApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--summary-layout-check")
            {
                var summaryLayoutApp = CreateApplication();
                try { SummaryLayoutChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { summaryLayoutApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--summary-tiles-check")
            {
                var summaryTilesApp = CreateApplication();
                try { SummaryTileChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { summaryTilesApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--shipment-design-check")
            {
                var shipmentDesignApp = CreateApplication();
                try { ShipmentDesignChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { shipmentDesignApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 2 && args[0] == "--estimate-write-live-check")
        {
            // PERF-015/016: the first edit, Undo/Redo, bursts and a close during a write on a disposable pilot database.
            var estimateWriteApp = CreateApplication();
            VisualRenderingPolicy.Install();
            try { EstimateWriteLiveChecks.Run(args[1]); }
            finally { estimateWriteApp.Shutdown(); }
            return 0;
        }
        if (args.Length == 2 && args[0] == "--estimate-live-check")
        {
            // PERF-009/040: the cached estimate and its search against a disposable pilot database.
            var estimateLiveApp = CreateApplication();
            VisualRenderingPolicy.Install();
            try { EstimateLiveChecks.Run(args[1]); }
            finally { estimateLiveApp.Shutdown(); }
            return 0;
        }
        if (args.Length == 2 && args[0] == "--director-acts-live-check")
        {
            // PERF-034/020: the director summary and the acts editor against a disposable pilot database.
            var directorActsApp = CreateApplication();
            VisualRenderingPolicy.Install();
            try { DirectorActsLiveChecks.Run(args[1]); }
            finally { directorActsApp.Shutdown(); }
            return 0;
        }
        if (args.Length == 2 && args[0] == "--shipment-live-check")
            {
                // PERF-027/028: the production pane against a disposable pilot database.
                var shipmentLiveApp = CreateApplication();
                VisualRenderingPolicy.Install();
                try { ShipmentLiveChecks.Run(args[1]); }
                finally { shipmentLiveApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--toolbar-gap-check")
            {
                var gapApp = CreateApplication();
                try { ToolbarGapChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { gapApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--ks-requisites-spacing-check")
            {
                var spacingApp = CreateApplication();
                try { KsRequisitesSpacingChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { spacingApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--scrollviewer-inset-check")
            {
                var scrollApp = CreateApplication();
                try { ScrollViewerInsetChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { scrollApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--pane-mode-margin-check")
            {
                var paneApp = CreateApplication();
                try { PaneModeMarginChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { paneApp.Shutdown(); }
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--cell-and-tab-inset-check")
            {
                var cellTabApp = CreateApplication();
                try { CellAndTabInsetChecks.Run(args.Length == 2 ? args[1] : null); }
                finally { cellTabApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 6 && args[0] == "--wpf-document-open-check")
            {
                WorkspaceRetentionChecks.RequireIsolatedPilot();
                var documentApp = CreateApplication();
                try { WpfDocumentOpenChecks.Run(args[1], args[2], args[3],
                    int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture),
                    int.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture)); }
                finally { documentApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 2 && args[0] == "--workspace-retention-check")
            {
                WorkspaceRetentionChecks.RequireIsolatedPilot();
                var retentionApp = CreateApplication();
                try { WorkspaceRetentionChecks.Run(args[1]); }
                finally { retentionApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 2 && args[0] == "--layout-interaction-check")
            {
                var interactionApp = CreateApplication();
                try { LayoutInteractionChecks.Run(args[1]); }
                finally { interactionApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 2 && args[0] == "--layout-performance-check")
            {
                var layoutApp = CreateApplication();
                try { LayoutPerformanceChecks.Run(args[1]); }
                finally { layoutApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--document-tab-scope-check")
            {
                var tabs = CreateApplication();
                DocumentTabScopeChecks.Run();
                tabs.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--status-area-check")
            {
                var statusApp = CreateApplication();
                try { StatusAreaChecks.Run(); }
                finally { statusApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--layout-toggle-check")
            {
                var toggleApp = CreateApplication();
                try { LayoutToggleChecks.Run(); }
                finally { toggleApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--grid-unification-check")
            {
                GridUnificationChecks.Run();
                Console.WriteLine("Grid unification WPF checks passed (no SQL).");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--offline-check")
            {
                var offline = CreateApplication();
                RunOfflineChecks();
                Console.WriteLine("Offline WPF checks passed (no SQL).");
                offline.Shutdown();
                return 0;
            }
            if (args is ["--grid-paste-ownership-check"])
            {
                var pasteApp = CreateApplication();
                try
                {
                    GridEditInteraction.Install();
                    GridEditingChecks.RunPasteOwnershipChecks();
                    Console.WriteLine("Passed: range paste, active editor once and departed owner refused (no SQL).");
                }
                finally { pasteApp.Shutdown(); }
                return 0;
            }
            if (args is ["--grid-edit-entry-check"])
            {
                var editApp = CreateApplication();
                try { GridEditingChecks.RunEntryChecks(); }
                finally { editApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--supplier-completion-check")
            {
                var supplierApp = CreateApplication();
                try { GridEditingChecks.RunSupplierChecks(); }
                finally { supplierApp.Shutdown(); }
                return 0;
            }
            if (args is ["--ks-opening-grid-check"])
            {
                var ksOpeningApp = CreateApplication();
                try { KsActGridOpeningChecks.Run(); }
                finally { ksOpeningApp.Shutdown(); }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ks-reference-check")
            {
                var ksApp = CreateApplication();
                CheckKsReferenceHighlights();
                KsRowNotificationChecks.Run();
                CheckKsFormulaReferenceHighlight();
                Console.WriteLine("KS reference highlight checks passed (no SQL).");
                ksApp.Shutdown();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ks-print-requisites-check")
            {
                var ksApp = CreateApplication();
                try { KsPrintRequisitesChecks.Run(); }
                finally { ksApp.Shutdown(); }
                return 0;
            }
            // The no-argument invocation is the historical explicit SQL smoke
            // route. An unmatched switch (including a recognized mode with the
            // wrong arity) must never reach it or accidentally run offline checks.
            if (args.Length != 0)
            {
                Console.Error.WriteLine("Unknown check mode or invalid argument count. No checks were run.");
                return 2;
            }
            var app = CreateApplication();
            RunOfflineChecks();
            var cs = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
            if (string.IsNullOrWhiteSpace(cs))
                throw new InvalidOperationException("Set GMC_SMETA_SQL_CONNECTION to the synthetic pilot database.");
            int seedContractId;
            using (var probe = SqlServerDatabase.Open(cs))
            {
                if (!probe.Database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("WPF checks require a GmcSmetaPilot_* database.");
                // Дым читает только метаданные: выбираем документ с максимумом позиций.
                using var cmd = probe.CreateCommand();
                cmd.CommandText = "SELECT TOP(1) s.contract_id FROM dbo.positions p JOIN dbo.systems s ON p.system_id=s.id GROUP BY s.contract_id ORDER BY COUNT(*) DESC";
                seedContractId = Convert.ToInt32(cmd.ExecuteScalar());
            }

            var window = new MainWindow();
            window.InitializeWorkspaceNavigation();
            var startupRoot = (UIElement)window.FindName("RootLayout");
            if (startupRoot.IsEnabled)
                throw new Exception("Workspace commands enabled before startup data was loaded.");
            // Start on a Dispatcher callback so async continuations return to the STA.
            var startup = Dispatcher.CurrentDispatcher.InvokeAsync<Task<bool>>(
                () => window.InitializeWorkspaceAsync(offerRetry: false)).Task.Unwrap();
            PumpUntil(() => startup.IsCompleted, "workspace initialization");
            if (!startup.GetAwaiter().GetResult() || !startupRoot.IsEnabled)
                throw new Exception("SQL Server workspace initialization did not complete.");
            var host = (ContentControl)window.FindName("PageHost");
            var tree = (TreeView)window.FindName("NavigationTree");
            if (tree.Items.Count == 0) throw new Exception("No SQL Server documents in navigation.");

            // EstimateView грузит строки только в Loaded — окно должно быть показано,
            // иначе страница никогда не привяжется к PresentationSource.
            window.Show();
            // Дерево навигации объектное (редизайн карточек): DocRow в тегах узлов больше нет —
            // документ открываем через MainWindow.OpenEstimate по первому не-этапному DocRow.
            var docsField = window.GetType().GetField("_docs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? throw new Exception("Navigation document collection not found.");
            var firstDocument = ((System.Collections.IEnumerable)docsField.GetValue(window)!)
                .OfType<GmcSmeta.Core.Domain.DocRow>()
                .FirstOrDefault(d => !d.IsStage && d.Id == seedContractId)
                ?? ((System.Collections.IEnumerable)docsField.GetValue(window)!)
                    .OfType<GmcSmeta.Core.Domain.DocRow>()
                    .FirstOrDefault(d => !d.IsStage) ?? throw new Exception("No SQL Server document to inspect.");
            typeof(MainWindow).GetMethod("OpenEstimate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!
                .Invoke(window, new object[] { firstDocument.Id, null, false, false });
            PumpUntil(() => host.Content is EstimateView, "estimate opening");
            if (host.Content is not EstimateView page)
                throw new Exception("Document did not open in the SQL Server editor.");
            var grid = (DataGrid)page.FindName("EstimateGrid");
            try
            {
                PumpUntil(() => grid.Items.Count > 0, "estimate rows");
            }
            catch (TimeoutException)
            {
                // Диагностика гонки публикации: состояние страницы без изменений продукта.
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                string Describe(string field)
                {
                    var value = typeof(EstimateView).GetField(field, flags)?.GetValue(page);
                    return $"{field}={value?.ToString() ?? "null"}";
                }
                var status = typeof(MainWindow).GetMethod("SetEstimateStatus", flags);
                _ = status;
                var rowsCollection = (System.Collections.ICollection?)typeof(EstimateView).GetField("_rows", flags)?.GetValue(page);
                var statusText = (window.FindName("StatusText") as System.Windows.Controls.TextBlock)?.Text;
                Console.Error.WriteLine("estimate-rows diagnostics: "
                    + $"statusText={statusText ?? "null"}; "
                    + string.Join("; ", Describe("_saveError"), Describe("_publishedEstimateRevision"),
                        Describe("_serverRevision"), Describe("_serverConflict"), Describe("_reloadAfterAttach"),
                        Describe("_refreshing"), Describe("_detached"))
                    + $"; rowsCollection={(rowsCollection is null ? -1 : rowsCollection.Count)}");
                throw;
            }
            if (page.FindName("ContractActsPanel") is not Border { Child: null })
                throw new Exception("Initial estimate must not create the hidden KS workspace.");
            if (page.FindName("TotalsPanel") is not Border { Child: null })
                throw new Exception("Initial estimate must not create the hidden totals panel.");
            if (page.FindName("MaterialsPanel") is not Border { Child: null })
                throw new Exception("Initial estimate must not create the hidden materials panel.");
            if (page.FindName("SummaryPanel") is not Border { Child: null })
                throw new Exception("Initial estimate must not create the hidden summary panel.");
            foreach (var width in new[] { 1366d, 1920d })
            {
                var element = (FrameworkElement)window.Content;
                element.Measure(new Size(width, 820));
                element.Arrange(new Rect(0, 0, width, 820));
                element.UpdateLayout();
                if (grid.ActualWidth < 300) throw new Exception("Estimate grid is too narrow.");
                Console.WriteLine($"SQL Server WPF {width:0}px: {grid.Items.Count} rows");
            }
            // Панель редактора: разделы/перемещение/удаление — контекстное меню строки
            // (паритет Python), кнопками являются добавление строки и групповые операции.
            foreach (var name in new[] { "AddRowButton", "AddOptionsButton", "CatalogAddButton",
                        "BottomAddRowButton", "EstimateSearch" })
                if (page.FindName(name) is not System.Windows.FrameworkElement)
                    throw new Exception($"Missing SQL Server editor control: {name}");

            var filter = (TextBox)page.FindName("EstimateSearch");
            var count = grid.Items.Count;
            // Поиск дебаунсится (EstimateSearchTimer 180 мс) — ждать применения, как в реальном UI.
            filter.Text = "__not_found_123456789__";
            PumpUntil(() => grid.Items.Count == 0, "filter applied");
            filter.Clear();
            PumpUntil(() => grid.Items.Count == count, "filter restore");
            Console.WriteLine("SQL Server editor WPF smoke OK. No writes performed.");
            CheckSettingsMenu(window);
            // BUG-F54.07: живые маршруты продакшн-кода на демо-БД + отказ-сценарии.
            SqlRouteAcceptanceChecks.Run(cs);
            window.Close();
            app.Shutdown();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
#endif
    }

    internal static void PumpUntil(Func<bool> complete, string operation)
    {
        if (complete()) return;
        var frame = new DispatcherFrame();
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(20),
        };
        timer.Tick += (_, _) =>
        {
            if (complete() || timeout.Elapsed > TimeSpan.FromSeconds(60))
                frame.Continue = false;
        };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        if (!complete()) throw new TimeoutException("Timed out: " + operation);
    }

    /// <summary>
    /// Builds the real App.xaml resource dictionary and ru-RU language override so the
    /// WPF checks see production templates. Shared by the offline and SQL modes.
    /// </summary>
    internal static Application CreateApplication()
    {
        // Харнесс работает без Application.Run: у главного потока нет
        // DispatcherSynchronizationContext, поэтому продолжения async-загрузки
        // сметы уходили на поток пула и падали на первом доступе к UI.
        // Фикс 28.11 стоял только в дефолтном режиме; режим retention с реальным
        // SQL-открытием сметы воспроизводил ту же гонку — закрепляем контекст
        // для всех режимов сразу.
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(
                System.Windows.Threading.Dispatcher.CurrentDispatcher));
        // Load the app assembly up front: the merged dictionary pack URI needs it resolved.
        var appAssembly = typeof(MainWindow).Assembly.GetName().Name!;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/App.xaml")))
            root = root.Parent;
        if (root is null) throw new FileNotFoundException("Cannot find App.xaml");
        var appXml = System.Xml.Linq.XDocument.Load(
            Path.Combine(root.FullName, "src/GmcSmeta.App/App.xaml")).Root!;
        var appDictionary = appXml.Descendants()
            .First(e => e.Name.LocalName == "ResourceDictionary");
        // Relative merged-dictionary sources would resolve against this checks assembly,
        // so point them at the real GmcSmeta.App resource assembly.
        foreach (var dictionary in appDictionary.DescendantsAndSelf()
                     .Where(e => e.Name.LocalName == "ResourceDictionary"))
        {
            var sourceAttribute = dictionary.Attribute("Source");
            if (sourceAttribute is null) continue;
            var value = sourceAttribute.Value.Trim();
            if (value.Length == 0 || value.StartsWith('/')) continue;
            sourceAttribute.Value = "/" + appAssembly + ";component/" + value.TrimStart('/');
        }
        var resources = new System.Xml.Linq.XElement(appDictionary.Name,
            appXml.Attributes().Where(a => a.IsNamespaceDeclaration),
            appDictionary.Elements());
        app.Resources = (ResourceDictionary)XamlReader.Parse(resources.ToString());
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("ru-RU")));
        return app;
    }

    /// <summary>
    /// Every WPF check that needs no database. CI runs this mode on windows-latest so the
    /// App project is not the only thing compiled and these regressions cannot rot silently.
    /// </summary>
#if !S01_STRICT_TEST
    private static void RunOfflineChecks()
    {
        DocumentTabScopeChecks.Run();
        CheckOwnedWindowCloseGuard();
        ExcelScheduleParityChecks.Run();
        CheckEstimateUiSettingsRecovery();
        CheckComboBoxDisplayMemberPath();
        CheckCatalogPageSelection();
        CheckEstimateCalculatedColumns();
        CheckEstimateRowViewIndex();
        EstimateRowIndexReadbackChecks.Run();
        CheckEstimateVisibleRowPresentation();
        EstimateRowReadbackChecks.Run();
        EstimateGridRowUpdateChecks.Run();
        EstimateScrollingChecks.Run();
        GridEditingChecks.Run();
        GridSelectionScopeChecks.Run();
        GridSearchShortcutChecks.Run();
        VisualAuditChecks.RunLayoutChecks();
        NavigationSearchRestoreChecks.Run();
        DeferredWorkspaceModulesChecks.Run();
        RateTransferDialogChecks.Run();
        CheckProcurementUnchangedDisplay();
        CheckShipmentTabReuse();
        CheckSignedActTabReuse();
        LazyContractActsChecks.Run();
        KsVisualPolishChecks.Run();
        KsTreeDragChecks.Run();
        LazyEstimateTotalsChecks.Run();
        TotalsRowsCurrentChecks.Run();
        EstimateFooterLayoutChecks.Run();
        FrameOwnershipChecks.Run(null, writeEvidence: false);
        ShadowLayoutChecks.Run(null, writeEvidence: false);
        WindowFitChecks.Run(null, writeEvidence: false);
        StyleOverrideChecks.Run(null, writeEvidence: false);
        ProcurementGridDesignChecks.Run(null, writeEvidence: false);
        ProcurementBadgeChecks.Run(null, writeEvidence: false);
        ProcurementHistoryCompactChecks.Run(null, writeEvidence: false);
        ProcurementShopSelectionChecks.Run(null, writeEvidence: false);
        ProcurementFilterChecks.Run(null, writeEvidence: false);
        SummaryToolbarChecks.Run(null, writeEvidence: false);
        SummaryFilterChecks.Run(null, writeEvidence: false);
        SummaryMissingChecks.Run(null, writeEvidence: false);
        SummaryLayoutChecks.Run(null, writeEvidence: false);
        SummaryTileChecks.Run(null, writeEvidence: false);
        ShipmentDesignChecks.Run(null, writeEvidence: false);
        ToolbarGapChecks.Run(null, writeEvidence: false);
        KsRequisitesSpacingChecks.Run(null, writeEvidence: false);
        ScrollViewerInsetChecks.Run(null, writeEvidence: false);
        PaneModeMarginChecks.Run(null, writeEvidence: false);
        LazyEstimateMaterialsChecks.Run();
        MaterialsPrewarmChecks.Run();
        LazyEstimateSummaryChecks.Run();
        CheckKsReferenceHighlights();
        KsRowNotificationChecks.Run();
        CheckSummaryTableFrame();
        SummaryColumnFitChecks.Run();
        CheckNumericPastePlanning();
        CheckKsFormulaReferenceHighlight();
        ColumnMenuChecks.Run();
        MenuBehaviorChecks.Run();
        SummaryProjectionMoneyChecks.Run();
        SummaryRowSequenceChecks.Run();
        SummaryExcelChecks.Run();
        LiveWorkbookSnapshotChecks.Run();
        MetalRegisterSheetChecks.Run();
        MaterialsVisibleRowsChecks.Run();
    }
#endif

    // Real WPF ownership, no SQL: an ancestor must not destroy an unresolved
    // child, and a closed child must never keep its former parent pinned.
    private static void CheckOwnedWindowCloseGuard()
    {
        CheckOwnedWindowCloseGuard(0); // constructor-time registration
        CheckOwnedWindowCloseGuard(1); // already loaded owner
        CheckOwnedWindowCloseGuard(2); // exact operation lifetime
    }

    private static void CheckOwnedWindowCloseGuard(int mode)
    {
        static Window NewWindow() => new()
        {
            Width = 200, Height = 120, ShowActivated = false, ShowInTaskbar = false
        };
        var root = NewWindow();
        var parent = NewWindow();
        var child = NewWindow();
        bool pending = true, rootClosed = false, parentClosed = false, childClosed = false;
        root.Closed += (_, _) => rootClosed = true;
        parent.Closed += (_, _) => parentClosed = true;
        child.Closed += (_, _) => childClosed = true;
        void Guard(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (pending) e.Cancel = true;
        }
        child.Closing += Guard;
        IDisposable? operation = null;
        if (mode == 0) ReferenceWindowOperation.ProtectOwnerCloseWhile(child, () => pending);
        try
        {
            root.Show();
            parent.Owner = root;
            parent.Show();
            child.Owner = parent;
            child.Show();
            PumpUntil(() => child.IsLoaded, "owned window close guard attached");
            if (mode == 1) ReferenceWindowOperation.ProtectOwnerCloseWhile(child, () => pending);
            if (mode == 2) operation = ReferenceWindowOperation.ProtectAncestorClose(child, Guard);

            child.Close();
            parent.Close();
            root.Close();
            root.Close(); // a cancelled attempt must not retire the guard
            if (rootClosed || parentClosed || childClosed)
                throw new InvalidOperationException("An unresolved owned SQL operation lost its window.");

            pending = false;
            operation?.Dispose(); // operation settled before its host closes
            operation?.Dispose(); // idempotent release
            child.Close();
            if (!childClosed)
                throw new InvalidOperationException("A settled child cannot close.");
            pending = true; // stale callback must not be invoked after release/Closed
            root.Close();
            if (!rootClosed || !parentClosed)
                throw new InvalidOperationException("A closed child left an ancestor guard attached.");
            Console.WriteLine($"PASS S-01 owned window close guard ({mode}): pending child, ancestor close, repeated cancellation, release.");
        }
        finally
        {
            pending = false;
            operation?.Dispose();
            if (!childClosed) child.Close();
            if (!parentClosed) parent.Close();
            if (!rootClosed) root.Close();
        }
    }

    /// <summary>
    /// Регрессия S-15: подменю «Настройки» содержит масштаб шрифта (FONT_SCALES эталона);
    /// обучающие плашки удалены по запросу владельца. ApplyFontScale меняет LayoutTransform.
    /// </summary>
    private static void CheckSettingsMenu(MainWindow window)
    {
        var top = (MenuItem)window.FindName("MainMenuItem")!;
        var settings = top.Items.OfType<MenuItem>().Single(m => (m.Header as string) == "Настройки");
        var names = top.Items.OfType<MenuItem>().Select(m => m.Header as string).ToArray();
        if (names.Contains("Сервис") || Array.IndexOf(names, "Письма") >= Array.IndexOf(names, "Склад металла") ||
            Array.IndexOf(names, "Склад металла") >= Array.IndexOf(names, "Учёт металла"))
            throw new Exception("Main menu order does not match the Python reference plus metal register.");
        if (!top.Items.OfType<MenuItem>().Any(m => (m.Header as string) == "Найти везде…" && m.InputGestureText == "Ctrl+P"))
            throw new Exception("Global search shortcut is missing.");
        if (top.Items.OfType<MenuItem>().Any(m => (m.Header as string) == "Как работать" || m.InputGestureText == "F1"))
            throw new Exception("Removed help menu must not be present.");
        if (!settings.Items.OfType<MenuItem>().Any(m => (m.Header as string) == "Сведения о подключении SQL Server") ||
            !settings.Items.OfType<MenuItem>().Any(m => (m.Header as string) == "Резервные копии SQL Server"))
            throw new Exception("SQL Server settings entries are missing.");
        // Заголовок пункта масштаба содержит текущий процент («Размер шрифта · 100 %»).
        var font = settings.Items.OfType<MenuItem>()
            .First(m => m.Header is string header && header.StartsWith("Размер шрифта", StringComparison.Ordinal));
        var scales = font.Items.OfType<MenuItem>().Select(m => (double)m.Tag!).ToList();
        if (!scales.SequenceEqual(new[] { 1.0, 1.1, 1.2 }))
            throw new Exception("Font scale options do not match Python FONT_SCALES.");
        if (settings.Items.OfType<MenuItem>().Any(m => (m.Header as string) == "Показать подсказки снова"))
            throw new Exception("Obsolete hint-reset command must not be present.");
        if (!top.Items.OfType<MenuItem>().Any(m => (m.Header as string) == "О программе"))
            throw new Exception("Missing 'О программе'.");

        window.ApplyFontScale(1.2);
        var root = (FrameworkElement)window.FindName("RootLayout")!;
        if (root.LayoutTransform is not System.Windows.Media.ScaleTransform { ScaleX: 1.2, ScaleY: 1.2 })
            throw new Exception("Font scale did not apply ScaleTransform to the root layout.");
        window.ApplyFontScale(1.0);
        if (root.LayoutTransform is not null)
            throw new Exception("Font scale 1.0 must clear the transform.");
        Console.WriteLine("Settings menu and font scale OK.");
    }

    /// <summary>
    /// Регрессия S-04: кастомный шаблон ComboBox должен брать подпись из DisplayMemberPath,
    /// иначе закрытый список показывает ToString() элемента («ViewChoice { Code = ... }»).
    /// </summary>
    private static void CheckComboBoxDisplayMemberPath()
    {
        var combo = new ComboBox
        {
            Width = 220,
            DisplayMemberPath = "Label",
            ItemsSource = new[] { new LabeledChoice("kp", "Как в КП") },
            SelectedIndex = 0,
        };
        var host = new Border { Width = 300, Height = 60, Child = combo };
        host.Measure(new Size(300, 60));
        host.Arrange(new Rect(0, 0, 300, 60));
        host.UpdateLayout();
        var text = FirstTextBlock(combo);
        if (text != "Как в КП")
            throw new Exception($"ComboBox DisplayMemberPath is not applied, shows '{text}'");
        Console.WriteLine("ComboBox DisplayMemberPath OK: " + text);
    }

    /// <summary>S-20: invalid UI zoom and nullable lists must not break startup.</summary>
    private static void CheckEstimateUiSettingsRecovery()
    {
        // В демо-режиме (--demo-launch) LoadFromPath читает настройки только из профиля:
        // пишем фикстуру в temp профиля, иначе путь уводится в профиль и чек получает пустые настройки.
        var root = Path.Combine(GmcSmeta.Core.Demo.DemoMode.Active
                ? GmcSmeta.Core.Demo.DemoMode.ProfileRoot : Path.GetTempPath(),
            "temp", "gmc-settings-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "estimate-ui.json");
            File.WriteAllText(path, """
                {"FontScale": 100, "TableZoom": -10, "StageModeKp": null,
                 "ColumnWidths": {"Нормальная": 125, "Слишком широкая": 90000},
                 "ColumnOrder": null, "HiddenColumns": null}
                """);
            var value = EstimateUiSettings.LoadFromPath(path);
            if (value.FontScale != 1.0 || value.TableZoom != 0.8 ||
                value.StageModeKp is null || value.ColumnOrder is null ||
                value.HiddenColumns is null || value.ColumnWidths.Count != 1 ||
                value.ColumnWidths["Нормальная"] != 125)
                throw new Exception("Invalid UI preferences were not normalized.");
            if (!File.Exists(path))
                throw new Exception("Valid JSON with invalid values must be retained.");

            var automatic = EstimateUiSettings.LoadFromPath(path);
            if (automatic.PurchaseVisible is not null)
                throw new Exception("Missing purchase setting must remain automatic.");
            var otherPage = EstimateUiSettings.LoadFromPath(path);
            automatic.ChoosePurchaseVisibility(false);
            automatic.SaveToPath(path);
            otherPage.SaveToPath(path);
            if (EstimateUiSettings.LoadFromPath(path).PurchaseVisible != false)
                throw new Exception("Unrelated cached-view settings save overwrote explicit purchase choice.");
            otherPage.ChoosePurchaseVisibility(true);
            otherPage.SaveToPath(path);
            automatic.SaveToPath(path);
            if (EstimateUiSettings.LoadFromPath(path).PurchaseVisible != true)
                throw new Exception("Latest purchase choice did not survive cached-view settings save.");
            var firstLayout = EstimateUiSettings.LoadFromPath(path);
            var staleLayout = EstimateUiSettings.LoadFromPath(path);
            firstLayout.ColumnWidths["Цена"] = 147;
            firstLayout.ColumnOrder = ["№", "Цена", "Наименование"];
            firstLayout.HiddenColumns = ["Примечание"];
            firstLayout.AreaUnitVisible = true;
            firstLayout.ResetPurchaseVisibility();
            firstLayout.SaveToPath(path);
            staleLayout.EstimateHintHidden = true;
            staleLayout.SaveToPath(path);
            var persisted = EstimateUiSettings.LoadFromPath(path);
            if (persisted.PurchaseVisible is not null || !persisted.EstimateHintHidden ||
                persisted.ColumnWidths["Цена"] != 147 || !persisted.ColumnOrder.SequenceEqual(firstLayout.ColumnOrder) ||
                !persisted.HiddenColumns.SequenceEqual(firstLayout.HiddenColumns) || !persisted.AreaUnitVisible)
                throw new Exception("Stale settings instance overwrote column choices or automatic purchase mode.");
            var stageLayoutA = EstimateUiSettings.LoadFromPath(path);
            var stageLayoutB = EstimateUiSettings.LoadFromPath(path);
            stageLayoutA.StageColumnOrders[101] = ["stage:0", "Цена", "stage:41", "№"];
            stageLayoutA.SaveToPath(path);
            stageLayoutB.StageColumnOrders[102] = ["№", "stage:42", "Цена", "stage:0"];
            stageLayoutB.SaveToPath(path);
            stageLayoutA.SaveToPath(path);
            var stageLayouts = EstimateUiSettings.LoadFromPath(path);
            if (!stageLayouts.StageColumnOrders[101].SequenceEqual(stageLayoutA.StageColumnOrders[101]) ||
                !stageLayouts.StageColumnOrders[102].SequenceEqual(stageLayoutB.StageColumnOrders[102]))
                throw new Exception("Separate KP stage layouts must survive saves by cached views.");
            stageLayoutA.StageColumnOrders[101] = [];
            stageLayoutA.SaveToPath(path);
            stageLayoutB.SaveToPath(path);
            stageLayouts = EstimateUiSettings.LoadFromPath(path);
            if (stageLayouts.StageColumnOrders[101].Count != 0 ||
                !stageLayouts.StageColumnOrders[102].SequenceEqual(stageLayoutB.StageColumnOrders[102]))
                throw new Exception("Resetting one stage layout must not reset or restore another KP layout.");

            File.WriteAllText(path, "{invalid-json");
            var fallback = EstimateUiSettings.LoadFromPath(path);
            if (fallback.FontScale != 1.0 || File.Exists(path) ||
                Directory.GetFiles(root, "estimate-ui.json.corrupt-*").Length != 1)
                throw new Exception("Corrupt UI JSON was not preserved separately.");
            Console.WriteLine("UI settings recovery OK.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>S-21: page selection must not touch items on another catalog page.</summary>
    private static void CheckCatalogPageSelection()
    {
        var first = new CatalogPickRow { Id = 1, Name = "Вентилятор" };
        var second = new CatalogPickRow { Id = 2, Name = "Воздуховод" };
        var otherPage = new CatalogPickRow { Id = 3, Name = "Решётка", Selected = true };
        CatalogPickerWindow.SetSelectedOnPage([first, second], true);
        if (!first.Selected || !second.Selected || !otherPage.Selected)
            throw new Exception("Select page affected incorrect catalog positions.");

        CatalogPickerWindow.SetSelectedOnPage([first, second], false);
        if (first.Selected || second.Selected || !otherPage.Selected)
            throw new Exception("Clear page changed saved selections from another page.");
        Console.WriteLine("Catalog page selection OK.");
    }

    /// <summary>S-23: typed qty/price/work must repaint calculated estimate cells.</summary>
    private static void CheckSummaryTableFrame()
    {
        var frame = new SummaryTableFrame { CornerRadius = new CornerRadius(9) };
        frame.Measure(new Size(200, 100));
        frame.Arrange(new Rect(0, 0, 200, 100));
        if (frame.Clip is not System.Windows.Media.RectangleGeometry clip ||
            clip.Rect.Width != 200 || clip.Rect.Height != 100 || clip.RadiusX != 9 ||
            clip.FillContains(new Point(0, 0)) || !clip.FillContains(new Point(100, 50)))
            throw new Exception("Summary table rounded clip does not match its bounds.");
        frame.Measure(new Size(400, 150));
        frame.Arrange(new Rect(0, 0, 400, 150));
        if (frame.Clip.Bounds.Width != 400 || frame.Clip.Bounds.Height != 150)
            throw new Exception("Summary table clip was not resized.");
        // A's estimate frame is collapsed on Materials, detached for B, and reattached
        // still collapsed. The first visible layout must work at the *same* size.
        var host = new Grid();
        host.Children.Add(frame);
        var window = new Window { Width = 400, Height = 200, Content = host, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var size = frame.RenderSize;
            frame.Visibility = Visibility.Collapsed;
            window.Content = new Border();
            PumpUntil(() => !frame.IsLoaded, "estimate A detached");
            window.Content = host;
            PumpUntil(() => frame.IsLoaded, "estimate A reattached while on Materials");
            frame.Visibility = Visibility.Visible;
            window.UpdateLayout();
            if (size.Width <= 0 || size.Height <= 0 || frame.RenderSize != size ||
                frame.Clip is not System.Windows.Media.RectangleGeometry restored ||
                restored.Rect.Size != size || !restored.FillContains(new Point(size.Width / 2, size.Height / 2)))
                throw new Exception("Estimate table clip did not recover after Materials → B → A → Estimate.");
        }
        finally { window.Close(); }
        var grouped = new EstimateView.SummaryRow { Kind = "system", SystemId = 5 };
        var supplier = new EstimateView.SummaryRow { Kind = "system", SystemId = 0, SupplierGroupKey = "" };
        var noGroup = new EstimateView.SummaryRow { Kind = "system", SystemId = 0 };
        if (!grouped.CanCollapseSystem || !supplier.CanCollapseSystem || noGroup.CanCollapseSystem ||
            new EstimateView.SummaryRow().IsIndented)
            throw new Exception("Summary group affordances do not match supported actions.");
        var column = new DataGridTextColumn { Header = "Закупка ∑", SortMemberPath = "w_wcost" };
        TableColumnMenu.SetMenuTitle(column, "СМР · закупка ∑");
        if (TableColumnMenu.Title(column) != "СМР · закупка ∑" || column.SortMemberPath != "w_wcost")
            throw new Exception("Column menu title must distinguish the financial group without changing identity.");
        Console.WriteLine("Summary table clip, group affordances and column labels OK.");
    }

    private static void CheckEstimateRowViewIndex()
    {
        static EditableEstimateRow Section(int key, int id, string name) =>
            new(new GmcSmeta.Core.Domain.EstimateRow(
                GmcSmeta.Core.Domain.RowKind.System, 0, key, 0, false, "",
                name, "", 0, 0, 0, null, false, "") { SystemId = id });
        static EditableEstimateRow Position(int key, int id, int section, bool area = false) =>
            new(new GmcSmeta.Core.Domain.EstimateRow(
                GmcSmeta.Core.Domain.RowKind.Position, 1, key, id, false, "1",
                "Строка " + id, "шт", 1, 1, 1, null, false, "")
                { SystemId = section, IsAreaSummary = area });

        var section = Section(0, 5, "П1");
        var second = Section(1, 6, "В1");
        var rows = new List<EditableEstimateRow> { section, second };
        rows.AddRange(Enumerable.Range(1, 2500)
            .Select(id => Position(id + 1, id, 5, area: id == 10)));
        var index = new EstimateRowViewIndex(rows);
        if (index.BySortKey.Count != 2502 || index.ByPositionId.Count != 2500 ||
            !ReferenceEquals(index.BySortKey[11], index.ByPositionId[10]) ||
            !index.AreaSummaryIds.SetEquals(new[] { 10 }) ||
            !ReferenceEquals(index.BySortKey, index.BySortKey) ||
            !ReferenceEquals(index.ByPositionId, index.ByPositionId) ||
            !ReferenceEquals(index.AreaSummaryIds, index.AreaSummaryIds))
            throw new Exception("Estimate structural lookups must be reused for the same snapshot.");

        if (index.SectionName(5, "?") != "П1" || index.SectionName(6, "?") != "В1" ||
            index.SectionName(7, "?") != "?")
            throw new Exception("Section names must use system IDs, not the shared row ID.");
        section.Name = "П1 изменена";
        if (index.SectionName(5, "?") != section.Name)
            throw new Exception("Section labels must not cache editable text.");

        var replacement = Position(2, 3000, 6, area: true);
        var next = new EstimateRowViewIndex(new[] { Section(0, 6, "В2"), replacement });
        if (ReferenceEquals(next.Rows, index.Rows) || next.ByPositionId.ContainsKey(10) ||
            !next.AreaSummaryIds.SetEquals(new[] { 3000 }) ||
            next.SectionName(6, "?") != "В2" || next.SectionName(5, "?") != "?" ||
            !ReferenceEquals(next.BySortKey[2], replacement))
            throw new Exception("Reloaded estimates must not retain old structural lookups.");
        Console.WriteLine("Estimate row snapshot index and live section labels OK.");
    }

    private static void CheckEstimateVisibleRowPresentation()
    {
        var section = new EditableEstimateRow(new GmcSmeta.Core.Domain.EstimateRow(
            GmcSmeta.Core.Domain.RowKind.System, 1, 0, 0, false, "4",
            "Подсистема П1", "", 0, 0, 0, null, false, "") { SystemId = 5 });
        var parent = new EditableEstimateRow(new GmcSmeta.Core.Domain.EstimateRow(
            GmcSmeta.Core.Domain.RowKind.Position, 2, 1, 10, false, "5",
            "Клапан", "шт", 1, 1, 1, null, false, "") { SystemId = 5 });
        var child = new EditableEstimateRow(new GmcSmeta.Core.Domain.EstimateRow(
            GmcSmeta.Core.Domain.RowKind.Position, 3, 2, 11, true, "",
            "Привод", "шт", 1, 0, 0, null, false, "")
            { SystemId = 5, ParentPositionId = 10 });
        var index = new EstimateRowViewIndex(new[] { section, parent, child });

        // Simulate rows reused from grouped mode, including a hidden child.
        parent.DisplayNum = "Старая группа";
        parent.DisplayIndentLevel = 1;
        child.DisplayNum = "Старая группа";
        child.DisplayIndentLevel = 2;
        index.PrepareDocumentRow(parent, flat: true);
        if (parent.DisplayNum != section.Name || parent.DisplayIndentLevel != 0 ||
            child.DisplayNum != "Старая группа" || child.DisplayIndentLevel != 2)
            throw new Exception("Preparing one visible row must not rewrite a hidden child.");

        section.Name = "Подсистема переименована";
        index.PrepareDocumentRow(parent, flat: true);
        index.PrepareDocumentRow(child, flat: true);
        if (parent.DisplayNum != section.Name || child.DisplayNum != section.Name ||
            parent.DisplayIndentLevel != 0 || child.DisplayIndentLevel != 1)
            throw new Exception("Flat view must refresh live system labels and component depth.");

        foreach (var row in index.Rows)
        {
            index.PrepareDocumentRow(row, flat: false);
            if (row.DisplayNum != row.Num || row.DisplayIndentLevel != row.Level)
                throw new Exception("Returning to document order must restore numbers and structural depth.");
        }

        var changes = 0;
        parent.PropertyChanged += (_, _) => changes++;
        index.PrepareDocumentRow(parent, flat: false);
        if (changes != 0)
            throw new Exception("An unchanged visible row must not raise redundant notifications.");
        Console.WriteLine("Estimate visible-row presentation and grouping transitions OK.");
    }

    private static void CheckKsReferenceHighlights()
    {
        var rows = Enumerable.Range(1, 25000)
            .Select(id => new KsRowVm { PositionId = id }).ToArray();
        var section = new KsRowVm { IsSection = true, PositionId = 1 };
        var duplicate = new KsRowVm { PositionId = 1 };
        var enumerated = 0;
        IEnumerable<KsRowVm> Source()
        {
            foreach (var row in rows.Append(section).Append(duplicate))
            {
                enumerated++;
                yield return row;
            }
        }

        var highlights = new KsReferenceHighlights(Source());
        highlights.Update(new long[] { 1, 25000, 99999, 2 });
        var first = rows[0].ReferenceBrush;
        var second = rows[^1].ReferenceBrush;
        if (first?.ToString() != "#FF2563EB" || second?.ToString() != "#FFDC2626" ||
            rows[1].ReferenceBrush?.ToString() != "#FF9333EA" ||
            !ReferenceEquals(duplicate.ReferenceBrush, first) || section.HasReference)
            throw new Exception("KS reference palette, duplicate ID or section handling changed.");

        var notifications = 0;
        rows[0].PropertyChanged += (_, _) => notifications++;
        highlights.Update(new long[] { 1, 25000, 99999, 2 });
        if (notifications != 0)
            throw new Exception("Unchanged reference color must not notify WPF.");
        highlights.Update(new long[] { 25000, 1 });
        if (!ReferenceEquals(rows[^1].ReferenceBrush, first) ||
            !ReferenceEquals(rows[0].ReferenceBrush, second) ||
            rows[1].HasReference || !ReferenceEquals(duplicate.ReferenceBrush, second))
            throw new Exception("KS reference removal or reordering failed.");

        highlights.Clear();
        highlights.Clear();
        if (rows.Any(row => row.HasReference) || duplicate.HasReference || section.HasReference ||
            enumerated != rows.Length + 2)
            throw new Exception("Reference cleanup or single source enumeration failed.");

        var replacement = new KsRowVm { PositionId = 1 };
        var replacementHighlights = new KsReferenceHighlights(new[] { replacement });
        replacementHighlights.Update(new long[] { 1 });
        if (!replacement.HasReference || rows[0].HasReference)
            throw new Exception("A replacement grid must not highlight old rows.");
        replacementHighlights.Clear();
        Console.WriteLine("KS sparse reference highlighting, colors and snapshot replacement OK.");
    }

    private static void CheckSignedActTabReuse()
    {
        static void Expect(bool expected, string published, string displayed,
            string list, string observed, long publishedId, long selectedId, bool clean)
        {
            if (ActsEditorView.CanReuseActOnReturn(published, displayed, list, observed,
                publishedId, selectedId, clean) != expected)
                throw new Exception("Act tab reuse guard accepted stale or mutable data.");
        }
        Expect(true, "r1", "r1", "r1", "r1", 42, 42, true);
        Expect(true, "r1", "r1", "r1", "r1", 0, 0, true);
        Expect(false, "r1", "r1", "r1", "r1", 42, 42, false); // draft or active editor
        Expect(false, "r1", "r2", "r1", "r2", 42, 42, true); // write receipt
        Expect(false, "r1", "r1", "r2", "r1", 42, 42, true);
        Expect(false, "r1", "r1", "r1", "r2", 42, 42, true);
        Expect(false, "r1", "r1", "r1", "r1", 42, 43, true);
        Expect(false, "", "", "", "", 0, 0, true);
        Console.WriteLine("Signed act tab revision and published snapshot guards OK.");
    }

    private static void CheckShipmentTabReuse()
    {
        static void Expect(bool expected, string? cached, string displayed,
            string observed, long current, long requested, bool dirty = false)
        {
            if (ShipmentsPane.CanReuseShipmentSnapshot(cached, displayed, observed,
                current, requested, dirty) != expected)
                throw new Exception("Shipment tab reuse accepted an invalid snapshot or rejected a clean one.");
        }
        Expect(true, "r1", "r1", "r1", 42, 42);
        Expect(true, "r1", "r1", "r1", 0, 0); // confirmed empty object
        Expect(false, "r1", "r1", "r2", 42, 42);
        Expect(false, "r1", "r2", "r2", 42, 42); // newer write receipt
        Expect(false, null, "r1", "r1", 42, 42); // invalidated by incremental write
        Expect(false, "r1", "r1", "r1", 42, 43);
        Expect(false, "r1", "r1", "r1", 42, 42, dirty: true);
        Expect(false, "", "", "", 0, 0);
        Console.WriteLine("Shipment tab revision, selection and readback guards OK.");
    }

    private static void CheckProcurementUnchangedDisplay()
    {
        static ProcurementPreviewRow Row(int id) => new()
        {
            PositionId = id, GroupLabel = "П1 · 2500 поз.", GroupIdentity = "system:1",
            GroupTitle = "П1", GroupDisplayNumber = "1"
        };
        var current = Enumerable.Range(1, 2500).Select(Row).ToList();
        var visible = current.ToList();
        var index = GridRowSequence.UniqueIndices(current, row => row.PositionId);
        if (index is null || index.Count != 2500 || index[1235] != 1234 ||
            index.ContainsKey(3000))
            throw new Exception("Sparse procurement index must resolve exact visible slots.");
        if (!GridRowSequence.ContainsIndexedReference(current, index, current[1234], row => row.PositionId) ||
            GridRowSequence.ContainsIndexedReference(current, index, Row(1235), row => row.PositionId))
            throw new Exception("A stable ID cannot authorize a foreign row instance.");
        var replacementRow = Row(1235);
        var priorRow = current[1234];
        current[1234] = replacementRow;
        if (!GridRowSequence.ContainsIndexedReference(current, index, replacementRow, row => row.PositionId) ||
            GridRowSequence.ContainsIndexedReference(current, index, priorRow, row => row.PositionId))
            throw new Exception("Sparse replacement must retire the previous row instance.");
        current[1234] = priorRow;
        if (GridRowSequence.UniqueIndices(new[] { Row(1), Row(2), Row(1) }, row => row.PositionId) is not null)
            throw new Exception("Ambiguous procurement identity must reject sparse indexing.");
        if (GridRowSequence.UniqueIndices(Array.Empty<ProcurementPreviewRow>(), row => row.PositionId) is not { Count: 0 })
            throw new Exception("An empty visible projection has a valid empty index.");
        if (!ProcurementPane.SameBuyRowReferences(current, visible))
            throw new Exception("Unchanged procurement rows must retain their current view.");

        visible[1234] = Row(1235);
        if (ProcurementPane.SameBuyRowReferences(current, visible))
            throw new Exception("Authoritative readback must replace a visible row even if its ID matches.");
        visible[1234] = current[1234];
        visible.Reverse();
        if (ProcurementPane.SameBuyRowReferences(current, visible) ||
            ProcurementPane.SameBuyRowReferences(current, visible.Take(10).ToArray()))
            throw new Exception("Changed order or membership must not be a no-op.");

        var first = current[0];
        var key = ProcurementPane.BuyDisplayKey.Of(first);
        first.GroupTitle = "Новое название";
        if (key == ProcurementPane.BuyDisplayKey.Of(first))
            throw new Exception("Group title changes must invalidate detached view keys.");
        first.GroupTitle = "П1";
        first.GroupDisplayNumber = "2";
        if (key == ProcurementPane.BuyDisplayKey.Of(first))
            throw new Exception("Group number changes must invalidate detached view keys.");
        Console.WriteLine("Procurement no-op projection and authoritative replacements OK.");
    }

    private static void CheckEstimateCalculatedColumns()
    {
        var source = new GmcSmeta.Core.Domain.EstimateRow(
            GmcSmeta.Core.Domain.RowKind.Position, 1, 1, 7, false, "1",
            "Монтаж вентиляции", "шт", 2m, 100m, 200m, null, false, "");
        var row = new EditableEstimateRow(source);
        var changed = new HashSet<string>();
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null) changed.Add(e.PropertyName);
        };

        row.QtyText = "3";
        if (row.DisplayAmountText != "300,00" ||
            !changed.Contains(nameof(EditableEstimateRow.DisplayAmountText)))
            throw new Exception("Changing quantity did not refresh the displayed amount.");

        changed.Clear();
        row.PriceText = "250";
        if (row.DisplayAmountText != "750,00" ||
            row.DisplayPriceText != "250" ||
            !changed.Contains(nameof(EditableEstimateRow.DisplayAmountText)) ||
            !changed.Contains(nameof(EditableEstimateRow.DisplayPriceText)))
            throw new Exception("Changing price did not refresh the displayed amount/price.");

        changed.Clear();
        row.PriceText = "0";
        if (row.DisplayPriceText != "—" || !row.HasNoPrice ||
            !changed.Contains(nameof(EditableEstimateRow.DisplayPriceText)) ||
            !changed.Contains(nameof(EditableEstimateRow.HasNoPrice)))
            throw new Exception("Zero price did not refresh the missing-price indicator.");

        changed.Clear();
        row.WorkText = "90";
        if (row.WorkDisplayText != "90" ||
            !changed.Contains(nameof(EditableEstimateRow.WorkDisplayText)))
            throw new Exception("Changing work price did not refresh the displayed work price.");
        Console.WriteLine("Estimate calculated column notifications OK.");
    }

    /// <summary>S-24: numeric paste mapping on a 2500-row synthetic estimate, no SQL.</summary>
    private static void CheckNumericPastePlanning()
    {
        static EditableEstimateRow Row(int id, int? parentId = null) =>
            new(new GmcSmeta.Core.Domain.EstimateRow(
                GmcSmeta.Core.Domain.RowKind.Position, parentId is null ? 1 : 2,
                id, id, parentId is not null, id.ToString(), "Строка " + id,
                "шт", 1m, 1m, 1m, null, false, "")
            { ParentPositionId = parentId, SystemId = 5 });

        var rows = Enumerable.Range(1, 2500).Select(i => Row(i)).ToList();
        rows.Insert(1, Row(9001, parentId: 1));
        var qty = EstimateView.PlanNumericPasteTargets(rows, 0, "qty", 2500);
        if (qty.Count != 2500 || qty[1].Id != 9001)
            throw new Exception("Quantity paste must include component rows.");
        var price = EstimateView.PlanNumericPasteTargets(rows, 0, "price", 2500);
        if (price.Count != 2500 || price[1].Id != 2)
            throw new Exception("Price paste must skip component rows.");
        if (EstimateView.PlanNumericPasteTargets(rows, -1, "price", 1).Count != 0 ||
            EstimateView.PlanNumericPasteTargets(rows, rows.Count, "qty", 1).Count != 0)
            throw new Exception("Stale current-row index must not create paste targets.");
        // From the last real row there is only one destination: the UI must refuse
        // a two-number paste rather than silently discarding the second value.
        var tail = EstimateView.PlanNumericPasteTargets(rows, rows.Count - 1, "qty", 2);
        if (tail.Count != 1)
            throw new Exception("Incomplete destination planning was not detected.");

        // One embedded empty clipboard row must neither shift prices nor
        // accidentally fall through to importing new estimate positions.
        if (EstimateView.TryParseNumberColumn("1\n\n2", out _) ||
            !EstimateView.NumericColumnHasGaps("1\n\n2\n") ||
            EstimateView.NumericColumnHasGaps("1\n2\n") ||
            EstimateView.NumericColumnHasGaps("1\tшт\n2\tм") ||
            !EstimateView.TryParseNumberColumn("1\n2\n", out var trailing) ||
            trailing.Count != 2 ||
            trailing[0] != 1m || trailing[1] != 2m)
            throw new Exception("Numeric clipboard parser must reject holes and allow final newline.");

        if (!EstimateView.TryParseNumberColumn("0,000000123\n1,23456789", out var values) ||
            values.Count != 2 || values[0] != 0.000000123m ||
            values[1].ToString(System.Globalization.CultureInfo.InvariantCulture) != "1.23456789" ||
            EstimateView.TryParseNumberColumn("1000000000001", out _) ||
            EstimateView.TryParseNumberColumn("-1", out _))
            throw new Exception("Numeric paste validation lost precision or accepted invalid values.");
        Console.WriteLine("2500-row numeric paste planning and precision OK.");
    }

    private sealed record LabeledChoice(string Code, string Label);

    private static string? FirstTextBlock(DependencyObject node)
    {
        if (node is TextBlock text) return text.Text;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            if (FirstTextBlock(System.Windows.Media.VisualTreeHelper.GetChild(node, i)) is { } found)
                return found;
        return null;
    }

    private static TreeViewItem? FindDocument(ItemCollection items)
    {
        foreach (var item in items.OfType<TreeViewItem>())
        {
            if (item.Tag is GmcSmeta.Core.Domain.DocRow) return item;
            var next = FindDocument(item.Items);
            if (next is not null) return next;
        }
        return null;
    }

    private static void CheckKsFormulaReferenceHighlight()
    {
        var pythonPalette = new[]
        {
            "#2563EB", "#DC2626", "#16803C", "#9333EA",
            "#C2410C", "#087F8C", "#A21CAF", "#946200"
        };
        if (!GmcSmeta.Core.Domain.KsFormulaReferenceColors.Palette.SequenceEqual(pythonPalette))
            throw new Exception("KS formula reference palette does not match Python 0.67.9 REFERENCE_COLORS.");
        if (GmcSmeta.Core.Domain.KsFormulaReferenceColors.ShadeAlpha != 30)
            throw new Exception("KS formula reference shade alpha does not match Python setAlpha(30).");
        if (GmcSmeta.Core.Domain.KsFormulaReferenceColors.BorderThickness != 2)
            throw new Exception("KS formula reference border thickness does not match Python pen width 2.");
        if (GmcSmeta.Core.Domain.KsFormulaReferenceColors.NowCellBackground != "#DCE8FF")
            throw new Exception("KS now-cell base does not match Python col_tint #DCE8FF.");
        if (GmcSmeta.Core.Domain.KsFormulaReferenceColors.ShadeOver(
                0, GmcSmeta.Core.Domain.KsFormulaReferenceColors.NowCellBackground) != "#C6D8FD")
            throw new Exception("KS alpha-30 fill is not composited over the now-cell base.");

        var view = new ActsEditorView();
        var style = view.Resources["KsNowCell"] as System.Windows.Style
            ?? throw new Exception("KsNowCell style is missing.");
        var trigger = style.Triggers.OfType<System.Windows.DataTrigger>()
            .FirstOrDefault(t => t.Binding is System.Windows.Data.Binding b && b.Path?.Path == "HasReference")
            ?? throw new Exception("HasReference DataTrigger is missing in KsNowCell.");
        var setters = trigger.Setters.OfType<System.Windows.Setter>().ToList();
        if (!setters.Any(s => s.Property == System.Windows.Controls.Control.BorderBrushProperty))
            throw new Exception("HasReference trigger does not set BorderBrush.");
        if (!setters.Any(s => s.Property == System.Windows.Controls.Control.BorderThicknessProperty &&
                              s.Value is System.Windows.Thickness t && t == new System.Windows.Thickness(2)))
            throw new Exception("HasReference trigger border thickness is not 2.");
        if (!setters.Any(s => s.Property == System.Windows.Controls.Control.BackgroundProperty &&
                              s.Value is System.Windows.Data.Binding { Path.Path: "ReferenceFillBrush" }))
            throw new Exception("HasReference trigger does not paint the alpha-30 fill.");

        var selected = style.Triggers.OfType<System.Windows.MultiDataTrigger>()
            .FirstOrDefault(t => t.Conditions.Count == 2 &&
                                 t.Conditions.Any(c => c.Binding is System.Windows.Data.Binding { Path.Path: "HasReference" }) &&
                                 t.Conditions.Any(c => c.Binding is System.Windows.Data.Binding { Path.Path: "IsSelected" }))
            ?? throw new Exception("Selected referenced cells do not keep the shade over the selection.");
        if (!selected.Setters.OfType<System.Windows.Setter>().Any(
                s => s.Property == System.Windows.Controls.Control.BackgroundProperty &&
                     s.Value is System.Windows.Data.Binding { Path.Path: "ReferenceSelectedFillBrush" }))
            throw new Exception("Selected referenced cells do not bind the selection shade.");

        var row = new GmcSmeta.App.KsRowVm();
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        row.ReferenceBrush = System.Windows.Media.Brushes.Red;
        row.ReferenceFillBrush = System.Windows.Media.Brushes.LightBlue;
        row.ReferenceSelectedFillBrush = System.Windows.Media.Brushes.LightCyan;
        if (!row.HasReference ||
            !changed.Contains("ReferenceFillBrush") ||
            !changed.Contains("ReferenceSelectedFillBrush"))
            throw new Exception("KS row does not notify the reference fill brushes.");
        row.ReferenceBrush = null;
        row.ReferenceFillBrush = null;
        row.ReferenceSelectedFillBrush = null;
        if (row.HasReference)
            throw new Exception("KS row reference highlight did not clear.");
        Console.WriteLine("KS formula reference palette/fill/border parity OK (Python 0.67.9).");
    }
}
