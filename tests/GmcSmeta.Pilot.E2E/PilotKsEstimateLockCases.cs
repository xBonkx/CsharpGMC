using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class PilotKsEstimateLockCases
{
    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var contract = p.SmallContract;
        // A trigger can rewrite the signature after OUTPUT; neither that change
        // nor the audit/revision may survive the failed readback.
        var revisionBefore = p.Revision();
        using (var probe = p.Conn())
        {
            using var create = probe.CreateCommand();
            create.CommandText = """
                CREATE TRIGGER dbo.pilot_contract_lock_corrupt ON dbo.contracts AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF UPDATE(locked)
                        UPDATE c SET locked_by=N'pilot-corrupt'
                        FROM dbo.contracts c JOIN inserted i ON i.id=c.id;
                END;
                """;
            create.ExecuteNonQuery();
            try
            {
                bool rejected = false;
                try { SqlServerWorkspace.SetContractLocked(cs, contract, true, revisionBefore); }
                catch (System.Data.DBConcurrencyException) { rejected = true; }
                PilotRunner.Check(rejected, "After-trigger signature mismatch must reject");
                PilotRunner.Check(p.Revision() == revisionBefore, "Signature failure changed revision");
                PilotRunner.Check(PilotRunner.Long(probe,
                    "SELECT CONVERT(int,locked) FROM dbo.contracts WHERE id=@id", ("@id", contract)) == 0,
                    "Signature failure did not roll back");
            }
            finally
            {
                using var drop = probe.CreateCommand();
                drop.CommandText = "DROP TRIGGER dbo.pilot_contract_lock_corrupt";
                drop.ExecuteNonQuery();
            }
        }
        PilotRunner.Check(SqlServerWorkspace.SetContractLocked(cs, contract, true, p.Revision()), "Sign estimate");
        var signedRevision = p.Revision();
        PilotRunner.Check(!SqlServerWorkspace.SetContractLocked(cs, contract, true, signedRevision) &&
            p.Revision() == signedRevision, "Repeated sign must be a no-op");
        var date = new DateTime(2026, 11, 30);
        var period = new KsCreationPeriod(date, date.AddDays(-10), date.AddDays(-1));
        var act = SqlServerActs.Create(cs, contract, p.Revision(), period);
        var details = SqlServerActs.ReadDetails(cs, act);
        PilotRunner.Check(!details.ContractLocked && details.Date == date &&
            details.PeriodFrom == period.From && details.PeriodTo == period.To, "Create with chosen period in signed estimate");
        var edit = new SqlServerActs.ActDraftEdit("QA-KS", date, period.From, period.To, 0, 0, 0, false);
        PilotRunner.Check(SqlServerActs.SaveDraft(cs, act, edit, p.Revision(), contract).Saved, "Edit KS properties");
        var beforeCharge = SqlServerActs.ReadDetails(cs, act);
        PilotRunner.Check(SqlServerActs.SaveCharge(cs, act, contract, "Pnr", 12.5m, p.Revision()).Saved,
            "Direct PNR in signed estimate");
        PilotRunner.Check(SqlServerActs.ReadDetails(cs, act) == (beforeCharge with { Pnr = 12.5m }),
            "Direct PNR changed another header field");
        PilotRunner.Check(!SqlServerActs.SaveCharge(cs, act, -1, "Pnr", 13m, p.Revision()).Saved,
            "Wrong contract charge accepted");
        PilotRunner.Check(!SqlServerActs.SaveCharge(cs, act, contract, "unknown", 13m, p.Revision()).Saved,
            "Unknown charge accepted");
        var extra = SqlServerActs.AddExtraLine(cs, act, p.SmallSystem, "Extra QA", "шт", 2m, 100m,
            p.Revision(), contract);
        PilotRunner.Check(extra > 0, "Add extra to KS in signed estimate");
        PilotRunner.Check(SqlServerActs.ToggleSigned(cs, act, true, p.Revision(), contract).Saved, "Sign KS");
        PilotRunner.Check(!SqlServerActs.SaveDraft(cs, act, edit, p.Revision(), contract).Saved, "Signed KS stays protected");
        PilotRunner.Check(!SqlServerActs.SaveCharge(cs, act, contract, "Pnr", 13m, p.Revision()).Saved,
            "Signed KS charge stays protected");
        PilotRunner.Check(SqlServerActs.ToggleSigned(cs, act, false, p.Revision(), contract).Saved, "Unsign KS");
        var stale = p.Revision();
        PilotRunner.Check(SqlServerActs.SaveDraft(cs, act, edit with { Number = "QA-KS-2" }, stale, contract).Saved,
            "Save after unsign");
        PilotRunner.Check(!SqlServerActs.SaveDraft(cs, act, edit, stale, contract).Saved, "Stale writer stays rejected");
        using var conn = p.Conn();
        PilotRunner.Check(PilotRunner.Long(conn, "SELECT CONVERT(int,locked) FROM dbo.contracts WHERE id=@id",
            ("@id", contract)) == 1, "Estimate signature preserved");
        PilotRunner.Check(!SqlServerDatabase.SaveCell(cs, p.FirstPosition, "price", "999", p.Revision()).Saved,
            "Estimate itself remains protected");
    }
}
