// Bounded S-1 acceptance subset over the existing public-API cases. The caller
// verifies a fresh owned LocalDB, provisions nonce provenance, and preserves it.
internal static partial class PilotCases
{
    internal static void RunS1Retained(PilotRunner p)
    {
        p.RunCase("s1-workspace", () => CreateWorkspace(p));
        p.RunCase("s1-first-position", () => FirstPosition(p));
        p.RunCase("s1-small-2500-fixture", () => SeedAndRead(p, p.SmallSystem, 2500));
        // The markup regression requires an initially empty LargeSystem and
        // creates its own exact 501-position fixture. Do not seed it twice.
        RunFresh("s1-smr-501-position-batches-rollback-own-undo", () => PilotSmrAcceptance.Batches(p));
        RunFresh("s1-smr-403-system-money-rounding", () => PilotSmrAcceptance.Rounding(p));
        RunFresh("s1-stage-257-rest-and-129-components", () => Stage(p));
        RunFresh("s1-stage-linked-prices-and-signature", () => StageLinkedPrices(p));
        RunFresh("s1-structural-copy-paste-and-middle-order", () => StageExcelPaste(p));
        RunFresh("s1-257-position-delete-and-stage-dependency", () => LargeParentDelete(p));
        RunFresh("s1-procurement-movements-shipment-and-refusals", () => PilotExtendedCases.ProcurementAndIssuedList(p));
        RunFresh("s1-batched-financial-director-parity", () => PilotFinanceBatchCases.Run(p));

        RunFresh("s1-257-ks-quantities-and-charges-count-proof", () => PilotDmlCountRegression.QuantityAndCharges(p));
        RunFresh("s1-129-root-child-system-copy-count-proof", () => PilotDmlCountRegression.CopySection(p));
        RunFresh("s1-259-contract-copy-exact-parents-area-and-rollback", () => PilotContractCopyBatchChecks.Run(p));
        p.RunCase("s1-batch-counts-nocount-and-late-error", () => PilotDmlCountRegression.BatchCounts(p));

        void RunFresh(string name, Action action) => p.RunCase(name, () =>
        {
            // Cases deliberately archive/sign/delete fixture data. Give each
            // an independent workspace rather than rewriting their final state.
            CreateWorkspace(p);
            action();
        });
    }
}
