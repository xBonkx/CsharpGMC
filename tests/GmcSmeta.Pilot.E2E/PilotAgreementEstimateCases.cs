using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

// Independent financial oracle in the nonce-owned synthetic Pilot fixture.
// Temporarily expose the legal link, not a production schema migration.
internal static class PilotAgreementEstimateCases
{
    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var obj = SqlServerWorkspace.CreateObject(cs,
            new ObjectProperties("AGR estimate finance QA", "", "", "", "", ""), p.Revision());
        int Document(string kind, string name) => checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
            new SqlServerWorkspace.NewContractData(kind, "QA-SAME-FINANCE", "", name, null, null), p.Revision()));
        var a = Document("main", "Annex A");
        var b = Document("main", "Annex B");
        var full = Document("kp", "Separate full KP");
        var unrelatedFull = Document("kp", "Other full KP");
        long Position(int doc, int qty, int price, int plan)
        {
            var section = SqlServerDatabase.AddSection(cs, doc, "QA same section", false, null, p.Revision());
            PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Section fixture");
            var result = SqlServerDatabase.AddPosition(cs, doc, section.SystemId!.Value, null, null, p.Revision());
            PilotRunner.Check(result.Saved && result.PositionId.HasValue, "Position fixture");
            var id = result.PositionId!.Value;
            PilotRunner.Execute(conn, "UPDATE dbo.positions SET name=N'QA same material',qty=@qty,price=@price,purchase_price=@plan WHERE id=@id",
                ("@qty", qty), ("@price", price), ("@plan", plan), ("@id", id));
            return id;
        }
        var pa = Position(a, 4, 100, 50);
        var pb = Position(b, 3, 70, 20);
        var pf = Position(full, 10, 40, 15);
        var pu = Position(unrelatedFull, 9, 60, 25);
        PilotRunner.Execute(conn, "UPDATE dbo.contracts SET form=N'',vat_rate=22,smr_mode=N'sum',smr_amount=30,transport_amount=20,pnr_amount=10 WHERE id IN (@a,@b)",
            ("@a", a), ("@b", b));
        var oldA = EstimateReader.Load(conn, a).Totals;
        var oldB = EstimateReader.Load(conn, b).Totals;
        PilotRunner.Execute(conn, "ALTER TABLE dbo.contracts ADD agreement_id bigint NULL");
        try
        {
            long Legal() => PilotRunner.Long(conn,
                "INSERT dbo.agreements(object_id,number) OUTPUT inserted.id VALUES(@obj,N'QA-SAME-FINANCE')", ("@obj", obj));
            var la = Legal();
            var lb = Legal();
            PilotRunner.Check(la != lb, "Distinct legal IDs required");
            PilotRunner.Execute(conn, "UPDATE dbo.contracts SET agreement_id=CASE id WHEN @a THEN @la ELSE @lb END WHERE id IN (@a,@b)",
                ("@a", a), ("@b", b), ("@la", la), ("@lb", lb));
            void Money(int doc, long position, decimal material, decimal plan, decimal payable)
            {
                var estimate = EstimateReader.Load(conn, doc);
                var totals = Totals.ReadOne(conn, doc);
                var cost = SqlServerCostTotals.SummaryAndTotals(conn, doc);
                PilotRunner.Check(estimate.Totals == totals && totals is not null &&
                    totals.Materials == material && totals.Smr == 30m && totals.Transport == 20m &&
                    totals.Pnr == 10m && totals.Total == payable && totals.Positions == 1,
                    "Independent materials/SMR/transport/PNR/payable mismatch");
                PilotRunner.Check(cost.Summary.Rows.Count == 1 && cost.Summary.Rows[0].Id == position &&
                    cost.Summary.Rows[0].MCost == plan && cost.Summary.Rows[0].MSell == material &&
                    cost.Totals.Lines.Single(x => x.Key == "mat").Cost == plan &&
                    cost.Totals.Lines.Single(x => x.Key == "mat").Sell == material &&
                    cost.Totals.Total == payable, "Cost scope or independent amount mismatch");
                var amounts = cost.Summary.Amounts;
                var gridTotal = CostSummaryPresentation.Build(cost.Summary).Single(row => row.IsTotal);
                PilotRunner.Check(cost.Totals.ArticleSubtotals() == (amounts.TotalCost, amounts.DocumentSell) &&
                    amounts.TotalCost == cost.Totals.Lines.Sum(line => line.Cost ?? 0m) &&
                    amounts.DocumentSell == cost.Totals.Lines.Sum(line => line.Sell ?? 0m) &&
                    amounts.DocumentSell == totals!.Net && gridTotal.TotalCost == amounts.TotalCost &&
                    gridTotal.TotalSell == amounts.PositionSell &&
                    amounts.Margin == cost.Totals.Lines.Sum(line => line.Sell ?? 0m) -
                        cost.Totals.Lines.Sum(line => line.Cost ?? 0m),
                    "Linked document Summary/Totals article parity mismatch");
            }
            var rev = p.Revision();
            PilotRunner.Check(oldA == Totals.ReadOne(conn, a) && oldB == Totals.ReadOne(conn, b),
                "Adding legal links changed historical financial projection");
            Money(a, pa, 400m, 200m, 460m);
            Money(b, pb, 210m, 60m, 270m);
            var cachedA = SqlServerCostSummary.Summary(conn, a);
            var foreignReuse = CostFinancialSnapshot.ReadTotals(conn, b, cachedA, rev);
            PilotRunner.Check(!ReferenceEquals(foreignReuse.Summary, cachedA) &&
                foreignReuse.Summary.Rows.Single().Id == pb &&
                foreignReuse.Totals.Lines.Single(x => x.Key == "mat").Cost == 60m,
                "Same revision reused foreign costs");
            PilotRunner.Check(!SqlServerCostSummary.SaveSummaryCells(cs, a, [(pb, "999")], "price", rev).Saved &&
                !SqlServerDatabase.SaveNumericPasteAtomic(cs, a, "price", [new(pb, 999m)], rev).Saved &&
                p.Revision() == rev, "Cross-annex write changed data or revision");
            PilotRunner.Check(SqlServerWorkspace.SetContractLocked(cs, b, true, p.Revision()),
                "Sign annex B");
            var signedRev = p.Revision();
            PilotRunner.Check(!SqlServerCostSummary.SaveSummaryCells(cs, b, [(pb, "999")], "price", signedRev).Saved &&
                !SqlServerCostTotals.SaveTotalsField(cs, b, "transport_amount", 999m, signedRev).Saved &&
                p.Revision() == signedRev, "Signed annex accepted financial edit");
            PilotRunner.Check(SqlServerCostSummary.SaveSummaryCells(cs, a, [(pa, "110")], "price", signedRev).Saved,
                "Valid annex edit failed");
            Money(a, pa, 440m, 200m, 500m);
            Money(b, pb, 210m, 60m, 270m);

            var stage = SqlServerStages.CreateStage(cs, full, p.Revision());
            var signed = SqlServerStages.CreateStage(cs, full, p.Revision());
            var otherStage = SqlServerStages.CreateStage(cs, unrelatedFull, p.Revision());
            PilotRunner.Check(SqlServerStages.SetStageQty(cs, stage, pf, 3m, p.Revision()).Saved &&
                SqlServerStages.SetStageQty(cs, signed, pf, 2m, p.Revision()).Saved &&
                SqlServerStages.SetStageQty(cs, otherStage, pu, 4m, p.Revision()).Saved, "Stage fixture allocations");
            PilotRunner.Check(SqlServerWorkspace.SetContractLocked(cs, signed, true, p.Revision()), "Sign stage");
            var rest = SqlServerStages.CreateRest(cs, full, p.Revision());
            var stable = p.Revision();
            PilotRunner.Check(!SqlServerStages.SetStageQty(cs, stage, pu, 1m, stable).Saved &&
                !SqlServerStages.SetStageQty(cs, signed, pf, 1m, stable).Saved &&
                p.Revision() == stable, "Foreign full KP or signed stage accepted quantity edit");
            var distribution = SqlServerStages.ReadStageDistribution(conn, full);
            var line = distribution.Rows.Single();
            PilotRunner.Check(distribution.Stages.Select(x => x.Id).SequenceEqual(new[] { stage, signed }) &&
                distribution.Remaining?.Id == rest && line.SrcId == pf && line.Qty == 10m &&
                line.PerStage.SequenceEqual(new[] { 3m, 2m }) && line.Rest == 5m,
                "Stage/rest source quantity or scope changed");
            PilotRunner.Check(Totals.ReadOne(conn, checked((int)stage))?.Materials == 120m &&
                Totals.ReadOne(conn, checked((int)signed))?.Materials == 80m &&
                Totals.ReadOne(conn, checked((int)rest))?.Materials == 200m &&
                Totals.ReadOne(conn, checked((int)otherStage))?.Materials == 240m,
                "Stage money does not match independent quantity times price");
            PilotRunner.Check(SqlServerDatabase.SaveCell(cs, pf, "price", "50", stable).Saved,
                "Source price change failed");
            PilotRunner.Check(Totals.ReadOne(conn, checked((int)stage))?.Materials == 150m &&
                Totals.ReadOne(conn, checked((int)signed))?.Materials == 80m &&
                Totals.ReadOne(conn, checked((int)rest))?.Materials == 250m &&
                Totals.ReadOne(conn, checked((int)otherStage))?.Materials == 240m,
                "Linked price update touched signed or unrelated stage");
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id IN (@full,@stage,@signed,@rest,@other,@otherStage) AND agreement_id IS NOT NULL",
                ("@full", full), ("@stage", stage), ("@signed", signed), ("@rest", rest),
                ("@other", unrelatedFull), ("@otherStage", otherStage)) == 0,
                "KP/stages guessed a legal ID from object or matching number");
            Money(a, pa, 440m, 200m, 500m);
            Money(b, pb, 210m, 60m, 270m);
        }
        finally
        {
            PilotRunner.Execute(conn, "ALTER TABLE dbo.contracts DROP COLUMN agreement_id");
        }
    }
}
