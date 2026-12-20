using System.Data;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

// Independent regression in the nonce-owned disposable Pilot only.
// The existing synthetic schema has agreement cards; enable its missing link
// column only for this final case, without claiming a production migration.
internal static class PilotAgreementProcurementCases
{
    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        using var conn = p.Conn();
        p.RequireOwned(conn);
        long Object(string name) => SqlServerWorkspace.CreateObject(cs,
            new ObjectProperties(name, "", "", "", "", ""), p.Revision());
        var obj = Object("AGR procurement scope QA");
        var other = Object("AGR foreign object QA");
        int Document(long owner, string kind, string name) => checked((int)
            SqlServerWorkspace.CreateEmptyContract(cs, owner,
                new SqlServerWorkspace.NewContractData(kind, "QA-SAME", "", name, null, null), p.Revision()));
        var a = Document(obj, "main", "Annex A");
        var b = Document(obj, "main", "Annex B");
        var foreign = Document(other, "main", "Foreign annex");
        var historic = Document(obj, "kp", "Historical noncandidate");
        long Position(int doc, string name, int qty, int price, int plan)
        {
            var section = SqlServerDatabase.AddSection(cs, doc, "QA scope system", false, null, p.Revision());
            PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Prepare scope system");
            var result = SqlServerDatabase.AddPosition(cs, doc, section.SystemId!.Value, null, null, p.Revision());
            PilotRunner.Check(result.Saved && result.PositionId.HasValue, "Prepare scope position");
            var id = result.PositionId!.Value;
            PilotRunner.Execute(conn, "UPDATE dbo.positions SET name=@name,qty=@qty,price=@price,purchase_price=@plan WHERE id=@id",
                ("@name", name), ("@qty", qty), ("@price", price), ("@plan", plan), ("@id", id));
            return id;
        }
        var pa = Position(a, "Same material", 10, 100, 50);
        var pb = Position(b, "Same material", 5, 200, 80);
        var pf = Position(foreign, "Same material", 3, 300, 90);
        var ph = Position(historic, "Historical material", 2, 70, 30);

        PilotRunner.Execute(conn, "ALTER TABLE dbo.contracts ADD agreement_id bigint NULL");
        try
        {
            long Legal(long owner) => PilotRunner.Long(conn,
                "INSERT dbo.agreements(object_id,number) OUTPUT inserted.id VALUES(@obj,N'QA-SAME')", ("@obj", owner));
            var la = Legal(obj);
            var lb = Legal(obj);
            var lf = Legal(other);
            PilotRunner.Execute(conn, "UPDATE dbo.contracts SET agreement_id=CASE id WHEN @a THEN @la WHEN @b THEN @lb ELSE @lf END WHERE id IN (@a,@b,@f)",
                ("@a", a), ("@b", b), ("@f", foreign), ("@la", la), ("@lb", lb), ("@lf", lf));

            void Procure(int doc, long id, decimal cost, decimal received)
            {
                PilotRunner.Check(SqlServerProcurement.SetProc(cs, doc, new[] { id }, "QA supplier",
                    "ordered", null, null, cost, null, null, null, null, p.Revision()).Saved, "Set procurement");
                PilotRunner.Check(SqlServerProcurement.AddMovements(cs, doc,
                    new[] { new SqlServerProcurement.MovementInput(id, received) },
                    "in", DateTime.Today, "QA receipt", "", p.Revision()).Saved, "Receipt");
            }
            Procure(a, pa, 61m, 4m);
            Procure(b, pb, 92m, 3m);
            Procure(foreign, pf, 103m, 2m);
            var rev = p.Revision();
            PilotRunner.Check(!SqlServerProcurement.SetProc(cs, a, new[] { pb }, "Wrong", null,
                null, null, 999m, null, null, null, null, rev).Saved && p.Revision() == rev,
                "Equal legal number allowed cross-document write");
            PilotRunner.Check(!SqlServerProcurement.AddMovements(cs, a,
                new[] { new SqlServerProcurement.MovementInput(pb, 1m) }, "in",
                DateTime.Today, "", "", rev).Saved && p.Revision() == rev,
                "Equal legal number allowed cross-document movement");

            long Issue(int doc, long id, decimal qty) => SqlServerProcurement.IssueViaListBatch(cs, doc,
                new[] { new SqlServerProcurement.MovementInput(id, qty) },
                DateTime.Today, "QA shared site recipient", false, p.Revision()).ShipmentId;
            var sheet = Issue(a, pa, 1m);
            PilotRunner.Check(Issue(b, pb, 2m) == sheet, "Object-wide issue was regrouped by legal ID");

            var extra = SqlServerProcurement.AddExtra(cs, a, null, "QA relocated material", "шт", 3m, 81m, p.Revision());
            PilotRunner.Check(extra.Saved && extra.Id.HasValue, "Priced extra failed");
            var pe = extra.Id!.Value;
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id=@id AND responsible=N'' AND buy_name=N'QA relocated material' AND cost_price=81",
                ("@id", pe)) == 1, "Extra mandatory procurement fields/cost lost");
            PilotRunner.Check(SqlServerProcurement.AddMovements(cs, a,
                new[] { new SqlServerProcurement.MovementInput(pe, 2m) }, "in", DateTime.Today,
                "QA extra receipt", "", p.Revision()).Saved, "Extra receipt");
            PilotRunner.Check(Issue(a, pe, 1m) == sheet, "Extra issue missing from object sheet");
            var oldHistory = SqlServerProcurement.MovementsForPosition(conn, a, pe).ToArray();
            PilotRunner.Check(oldHistory.Length == 2, "Extra history fixture incomplete");

            var dop = SqlServerProcurement.CreateDopFromExtras(cs, a, p.Revision(), new[] { pe });
            PilotRunner.Check(dop.Saved && dop.Id.HasValue, "Supplement from extra failed");
            var d = checked((int)dop.Id!.Value);
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=@id AND base_contract_id=@base AND agreement_id=@legal",
                ("@id", d), ("@base", a), ("@legal", la)) == 1, "Supplement inherited wrong legal identity");
            PilotRunner.Check(SqlServerProcurement.MovementsForPosition(conn, a, pe).Count == 0 &&
                SqlServerProcurement.MovementsForPosition(conn, d, pe).SequenceEqual(oldHistory),
                "Historical movements lost or remained visible in the old document");

            void MoneyAndScope(int doc, long id, decimal price, decimal qty, decimal cost, decimal received, decimal issued)
            {
                var snapshot = SqlServerProcurement.ReadBuySnapshot(cs, doc);
                PilotRunner.Check(snapshot.Rows.Count == 1 && snapshot.Rows[0].PositionId == id,
                    "Procurement snapshot crossed document boundary");
                var row = snapshot.Rows[0];
                PilotRunner.Check(row.Price == price && row.Qty == qty && row.CostPrice == cost &&
                    row.Received == received && row.Issued == issued && row.Qty * row.Price == qty * price,
                    "Procurement quantity/financial projection changed");
                var raw = PilotRunner.Double(conn,
                    "SELECT p.qty*p.price FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc",
                    ("@id", id), ("@doc", doc));
                PilotRunner.Check((decimal)raw == qty * price, "Independent SQL financial snapshot mismatch");
                var delta = SqlServerProcurement.ReadChangedBuyRows(cs, doc, new[] { id }, snapshot.Revision);
                PilotRunner.Check(delta is { Count: 1 } && delta[0].PositionId == id &&
                    delta[0].Price == price && delta[0].CostPrice == cost &&
                    delta[0].Received == received && delta[0].Issued == issued,
                    "Sparse procurement projection changed scope or values");
            }
            MoneyAndScope(a, pa, 100m, 10m, 61m, 4m, 1m);
            MoneyAndScope(b, pb, 200m, 5m, 92m, 3m, 2m);
            MoneyAndScope(d, pe, 81m, 3m, 81m, 2m, 1m);
            MoneyAndScope(foreign, pf, 300m, 3m, 103m, 2m, 0m);
            PilotRunner.Check(SqlServerProcurement.ReadChangedBuyRows(cs, a, new[] { pb }, p.Revision()) is null,
                "Foreign row accepted by sparse procurement read");

            var candidates = SqlServerShipments.IssuableRows(conn, obj);
            PilotRunner.Check(candidates.Count == 3 && candidates.Single(x => x.PositionId == pa).ContractId == a &&
                candidates.Single(x => x.PositionId == pb).ContractId == b &&
                candidates.Single(x => x.PositionId == pe).ContractId == d,
                "Object shipment candidates lost source document identity");
            var lines = SqlServerShipments.LinesOf(conn, sheet);
            PilotRunner.Check(lines.Count == 3 && lines.Single(x => x.PositionId == pe).ContractId == d &&
                lines.Single(x => x.PositionId == pa).ContractId == a &&
                lines.Single(x => x.PositionId == pb).ContractId == b &&
                lines.Sum(x => x.Qty * x.Price) == 581m,
                "Shipment financial read or relocated identity changed");
            var changes = SqlServerShipments.ReadChangedRows(cs, obj, sheet, new[] { pa, pb, pe }, p.Revision());
            PilotRunner.Check(changes is not null && changes.Lines.SequenceEqual(lines),
                "Sparse shipment read changed scope or financial data");
            var printRevision = p.Revision();
            var print = SqlServerShipmentPrintData.Read(conn, obj, sheet, printRevision);
            PilotRunner.Check(print.Lines.Count == 3 &&
                print.Lines.Where(x => x.Name == "Same material").Select(x => x.Quantity)
                    .OrderBy(x => x).SequenceEqual(new[] { 1m, 2m }) &&
                print.Lines.Single(x => x.Name == "QA relocated material").Quantity == 1m &&
                p.Revision() == printRevision, "Shipment export omitted or changed a legal annex");

            // The foreign object's position has a real independent receipt and no issue.
            // Adding it to its OWN open sheet creates no outgoing movement yet.
            var receiptSheet = SqlServerShipments.Create(cs, other, p.Revision());
            CheckUnconsumedFirstReceiptRange(p, foreign, pf, receiptSheet);

            var draft = SqlServerShipments.Create(cs, obj, p.Revision());
            var draftRev = p.Revision();
            PilotRunner.Check(!SqlServerShipments.AddRowsBatch(cs, draft,
                new[] { (PositionId: pf, Qty: 1m) }, draftRev, false, obj).Saved && p.Revision() == draftRev,
                "Foreign-object shipment write accepted");
            // Fault injection: a historical same-object noncandidate is valid to read;
            // a corrupt foreign-object link must never appear in the historical fallback.
            PilotRunner.Execute(conn, "INSERT dbo.shipment_lines(shipment_id,position_id,qty) VALUES(@sheet,@pos,1)",
                ("@sheet", draft), ("@pos", ph));
            var historical = SqlServerShipments.LinesOf(conn, draft).Single();
            PilotRunner.Check(historical.ContractId == historic && historical.PositionId == ph &&
                historical.Price == 70m && historical.Qty == 1m, "Historical noncandidate was dropped");
            PilotRunner.Execute(conn, "INSERT dbo.shipment_lines(shipment_id,position_id,qty) VALUES(@sheet,@pos,1)",
                ("@sheet", draft), ("@pos", pf));
            bool rejected = false;
            try { _ = SqlServerShipments.LinesOf(conn, draft); }
            catch (InvalidOperationException) { rejected = true; }
            PilotRunner.Check(rejected && p.Revision() == draftRev, "Foreign historical line was exposed or mutated");
            rejected = false;
            try { _ = SqlServerShipmentPrintData.Read(conn, obj, draft, draftRev); }
            catch (InvalidOperationException) { rejected = true; }
            PilotRunner.Check(rejected && p.Revision() == draftRev, "Print batch exposed a foreign historical line");
        }
        finally
        {
            PilotRunner.Execute(conn, "ALTER TABLE dbo.contracts DROP COLUMN agreement_id");
        }
    }

    // This exercises only a prerequisite for own Undo, NOT the S-01 command.
    private static void CheckUnconsumedFirstReceiptRange(PilotRunner p, int contract, long position, long sheet)
    {
        using var owner = p.Conn();
        using var peer = p.Conn();
        var history = SqlServerProcurement.MovementsForPosition(owner, contract, position);
        PilotRunner.Check(history is [{ Kind: "in", ShipmentId: null }], "Expected exactly one independent receipt");
        var receipt = new SqlServerProcurement.IndependentMovementLedgerRow(history[0].Id, "in", null,
            BitConverter.DoubleToInt64Bits((double)history[0].Qty)); // controlled fixture stores 2 exactly
        PilotRunner.Check(PilotRunner.Long(peer, "SELECT COUNT_BIG(*) FROM dbo.shipments WHERE id=@id AND fixed=0",
            ("@id", sheet)) == 1, "Expected a draft issue sheet");
        void Reserve(SqlTransaction tx)
        {
            using var add = new SqlCommand("""
                INSERT dbo.shipment_lines(shipment_id,position_id,qty) VALUES(@sheet,@pos,1);
                """, peer, tx);
            add.Parameters.Add("@sheet", SqlDbType.BigInt).Value = sheet;
            add.Parameters.Add("@pos", SqlDbType.BigInt).Value = position;
            add.ExecuteNonQuery();
        }

        using (var locked = owner.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlServerProcurement.RequireFirstReceiptStock(owner, locked, position, receipt);
            PilotRunner.Execute(peer, "SET LOCK_TIMEOUT 300;");
            using var racing = peer.BeginTransaction();
            bool blocked = false;
            try { Reserve(racing); }
            catch (SqlException ex) when (ex.Number == 1222) { blocked = true; }
            finally { if (racing.Connection is not null) racing.Rollback(); }
            PilotRunner.Check(blocked, "A new draft line slipped through the protected empty position range");
            locked.Rollback();
        }

        using var after = peer.BeginTransaction();
        Reserve(after);
        var blockedByDraft = false;
        try { SqlServerProcurement.RequireFirstReceiptStock(peer, after, position, receipt); }
        catch (SqlWriteDependencyException ex) when (ex.Message.Contains("ведомости позиции", StringComparison.Ordinal))
        { blockedByDraft = true; }
        PilotRunner.Check(blockedByDraft, "Draft line was not seen for the received position");
        PilotRunner.Check(SqlServerProcurement.MovementsForPosition(peer, contract, position, tx: after)
            is [{ Kind: "in", ShipmentId: null }], "Draft reservation unexpectedly created a movement");
        after.Rollback();
    }
}
