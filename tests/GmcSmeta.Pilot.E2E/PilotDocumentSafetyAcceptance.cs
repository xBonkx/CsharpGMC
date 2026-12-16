using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class PilotDocumentSafetyAcceptance
{
    private static string State(PilotRunner p)
    {
        using var c = p.Conn();
        return string.Join("|", new[] { "objects", "contracts", "acts", "change_log", "meta" }
            .Select(t => PilotRunner.Text(c, "SELECT * FROM dbo.[" + t + "] FOR JSON PATH, INCLUDE_NULL_VALUES")));
    }

    private static void Reject(PilotRunner p, Action action, string label)
    {
        var before = State(p);
        var rejected = false;
        try { action(); }
        catch (ArgumentException) { rejected = true; }
        catch (InvalidOperationException) { rejected = true; }
        PilotRunner.Check(rejected && State(p) == before, "Expected atomic rejection: " + label);
    }

    private static long New(PilotRunner p, long obj, string kind, long? parent = null) =>
        SqlServerWorkspace.CreateEmptyContract(p.PilotConnection, obj,
            new SqlServerWorkspace.NewContractData(kind, "QA", "", "Safety fixture", null, parent), p.Revision());

    private static ContractProperties Props(PilotRunner p, long id)
    {
        using var c = p.Conn();
        var d = SqlServerWorkspace.ReadContract(c, id);
        return new(d.Kind, d.Number, d.Date, d.Name, d.CompanyId, d.BaseContractId,
            (decimal)d.VatRate, d.Note, d.Form);
    }

    internal static void Links(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var a = New(p, p.ObjectId, "main");
        var b = New(p, p.ObjectId, "main");
        var ds = New(p, p.ObjectId, "dop", a);
        var otherObj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("Other safety object"), p.Revision());
        var foreign = New(p, otherObj, "main");
        var stage = SqlServerStages.CreateStage(cs, p.SmallContract, p.Revision());
        var props = Props(p, ds);
        foreach (var bad in new[] { ds, foreign, stage, ds + 999999 })
            Reject(p, () => SqlServerWorkspace.UpdateContract(cs, ds, props with { BaseContractId = bad }, p.Revision()), "invalid base " + bad);
        var peerDs = New(p, p.ObjectId, "dop", a);
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, ds, props with { BaseContractId = peerDs }, p.Revision()), "DS as parent");
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, ds, props with { Date = "bad" }, p.Revision()), "date");
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, ds, props with { VatRate = 101 }, p.Revision()), "VAT");
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, ds, props with { Kind = "bad" }, p.Revision()), "kind");
        PilotRunner.Check(SqlServerWorkspace.UpdateContract(cs, ds, props with { BaseContractId = b }, p.Revision()), "valid reparent");
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, a, Props(p, a) with { Kind = "dop", BaseContractId = b }, p.Revision()), "parent with dependent DS");
        Reject(p, () => New(p, p.ObjectId, "dop"), "new unlinked DS");
        var legacy = New(p, p.ObjectId, "dop", b);
        using (var c = p.Conn()) PilotRunner.Execute(c, "UPDATE dbo.contracts SET base_contract_id=NULL WHERE id=@id", ("@id", legacy));
        PilotRunner.Check(SqlServerWorkspace.UpdateContract(cs, legacy, Props(p, legacy) with { Name = "Edited legacy" }, p.Revision()), "legacy unrelated edit");
        PilotRunner.Check(SqlServerWorkspace.UpdateContract(cs, legacy, Props(p, legacy) with { BaseContractId = p.LargeContract }, p.Revision()), "full KP remains valid base");
        var section = SqlServerDatabase.AddSection(cs, ds, "Signed KS fixture", false, null, p.Revision());
        PilotRunner.Check(section.Saved && section.SystemId.HasValue, "DS section");
        var act = SqlServerActs.Create(cs, ds, p.Revision());
        SqlServerActs.AddExtraLine(cs, act, section.SystemId!.Value, "KS safety amount", "шт", 2, 100, p.Revision(), ds);
        PilotRunner.Check(SqlServerActs.ToggleSigned(cs, act, true, p.Revision(), ds).Saved, "sign DS act");
        var figures = SqlServerActs.Ks3Figures(cs, act);
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, ds, Props(p, ds) with { BaseContractId = a }, p.Revision()), "signed act reparent");
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, ds, Props(p, ds) with { Kind = "main" }, p.Revision()), "signed act type");
        var after = SqlServerActs.Ks3Figures(cs, act);
        PilotRunner.Check(figures.Period == after.Period && figures.Year == after.Year && figures.Start == after.Start &&
            figures.Total == after.Total, "KS3 amounts unchanged after rejected reparent");
    }

    internal static void Archive(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var props = Props(p, p.SmallContract);
        long existingStage;
        using (var c = p.Conn()) existingStage = SqlServerStages.StagesOf(c, p.SmallContract).First(s => !s.Rest).Id;
        var main = New(p, p.ObjectId, "main");
        var ds = New(p, p.ObjectId, "dop", main);
        var kp = New(p, p.ObjectId, "kp");
        var section = SqlServerDatabase.AddSection(cs, kp, "Archive fixture", false, null, p.Revision());
        PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Archive section");
        var added = SqlServerDatabase.AddPosition(cs, kp, section.SystemId!.Value, null, null, p.Revision());
        PilotRunner.Check(added.Saved && added.PositionId.HasValue, "Archive position");
        var pos = added.PositionId!.Value;
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, pos, "qty", "3", p.Revision(), kp).Saved, "Archive qty");
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, pos, "price", "45.50", p.Revision(), kp).Saved, "Archive price");
        string Data()
        {
            using var c = p.Conn();
            return string.Join("|", new[] { "objects", "contracts", "systems", "positions", "procurement", "acts" }
                .Select(t => PilotRunner.Text(c, "SELECT * FROM dbo.[" + t + "] FOR JSON PATH, INCLUDE_NULL_VALUES")));
        }
        var originalData = Data();
        var key = "gmc_kp_archived:" + kp.ToString(System.Globalization.CultureInfo.InvariantCulture);
        void ArchiveFault(bool archive, string body)
        {
            var action = archive ? "archive_kp" : "unarchive_kp";
            using var c = p.Conn();
            PilotRunner.Execute(c, $@"CREATE TRIGGER dbo.pilot_kp_archive_fault ON dbo.change_log AFTER INSERT AS
                BEGIN SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted WHERE entity=N'contract' AND entity_id={kp} AND action=N'{action}')
                BEGIN {body} END; END;");
            try
            {
                var beforeFault = State(p);
                var rejected = false;
                try { SqlServerWorkspace.SetKpArchived(cs, kp, archive, p.Revision()); }
                catch (System.Data.DBConcurrencyException) { rejected = true; }
                PilotRunner.Check(rejected && State(p) == beforeFault && Data() == originalData,
                    "Archive post-audit fault rolls back marker, owner, log and revision");
            }
            finally { PilotRunner.Execute(c, "DROP TRIGGER dbo.pilot_kp_archive_fault"); }
        }
        // The row count alone cannot detect an audit trigger that changes
        // the intended marker (including a trailing space) or the KP owner header.
        ArchiveFault(true, $"UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]=N'{key}';");
        ArchiveFault(true, $"UPDATE dbo.contracts SET name=N'Unexpected archive edit' WHERE id={kp};");
        ArchiveFault(true, $"UPDATE dbo.meta SET [key]=[key]+N' ' WHERE [key]=N'{key}';");
        ArchiveFault(true, $"UPDATE dbo.contracts SET note=N'Unexpected archive note' WHERE id={kp};");
        ArchiveFault(true, $"UPDATE dbo.contracts SET smr_amount=ISNULL(smr_amount,0)+0.01 WHERE id={kp};");
        ArchiveFault(true, $"UPDATE dbo.contracts SET declared_total=CASE WHEN declared_total IS NULL THEN 0 END WHERE id={kp};");
        ArchiveFault(true, $"UPDATE dbo.contracts SET locked_by=locked_by+N' ' WHERE id={kp};");
        var originalRevision = p.Revision();
        PilotRunner.Check(SqlServerWorkspace.SetKpArchived(cs, kp, true, originalRevision), "Archive one KP");
        PilotRunner.Check(Data() == originalData, "Archive must not change any original rows");
        using (var c = p.Conn())
        {
            var obj = Workspace.Objects(c).Single(o => o.Id == p.ObjectId);
            var docs = Workspace.ReadObjectDocumentMetadata(c, checked((int)p.ObjectId));
            PilotRunner.Check(!obj.Archived && docs.Single(d => d.Id == kp).IsKpArchived, "Only KP archived");
            PilotRunner.Check(!docs.Single(d => d.Id == main).IsKpArchived &&
                !docs.Single(d => d.Id == ds).IsKpArchived, "Contract and DS stay active");
        }
        Reject(p, () => SqlServerWorkspace.SetKpArchived(cs, kp, false, originalRevision), "stale archive revision");
        Reject(p, () => SqlServerWorkspace.SetKpArchived(cs, main, true, p.Revision()), "cannot archive contract individually");
        Reject(p, () => SqlServerWorkspace.SetKpArchived(cs, p.SmallContract, true, p.Revision()), "cannot hide KP with stages");
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, kp, Props(p, kp) with { Name = "Bad" }, p.Revision()), "archived KP header");
        PilotRunner.Check(!SqlServerDatabase.SaveCell(cs, pos, "qty", "8", p.Revision(), kp).Saved,
            "Archived KP cell cannot change");
        PilotRunner.Check(Data() == originalData, "Archived KP data preserved");
        var archivedState = State(p);
        PilotRunner.Check(!SqlServerWorkspace.SetKpArchived(cs, kp, true, p.Revision()) && State(p) == archivedState,
            "Repeated KP archive is no-op");
        ArchiveFault(false, $"INSERT dbo.meta ([key],[value]) VALUES (N'{key}',N'2000-01-01');");
        ArchiveFault(false, $"UPDATE dbo.contracts SET transport_amount=ISNULL(transport_amount,0)+0.01 WHERE id={kp};");
        PilotRunner.Check(SqlServerWorkspace.SetKpArchived(cs, kp, false, p.Revision()), "Restore KP");
        PilotRunner.Check(Data() == originalData, "Restore must not change any original rows");
        using (var c = p.Conn())
            PilotRunner.Check(!Workspace.ReadDocumentMetadata(c, checked((int)kp))!.IsKpArchived, "Restored marker removed");
        Reject(p, () => SqlServerStages.CreateStage(cs, main, p.Revision()), "main stage");
        Reject(p, () => SqlServerStages.CreateStage(cs, ds, p.Revision()), "DS stage");
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, true, p.Revision());
        Reject(p, () => SqlServerWorkspace.UpdateObject(cs, p.ObjectId, new ObjectProperties("Bad archive edit"), p.Revision()), "archive object");
        Reject(p, () => SqlServerWorkspace.UpdateContract(cs, p.SmallContract, props with { Name = "Bad archive contract" }, p.Revision()), "archive contract");
        Reject(p, () => SqlServerWorkspace.SetKpPhase(cs, p.SmallContract, "prices", p.Revision()), "archive phase");
        Reject(p, () => SqlServerWorkspace.SetContractLocked(cs, p.SmallContract, true, p.Revision()), "archive lock");
        Reject(p, () => SqlServerStages.CreateStage(cs, p.SmallContract, p.Revision()), "archive stage");
        Reject(p, () => SqlServerStages.RenameStage(cs, p.SmallContract, existingStage, "Archived stage", p.Revision()), "archive existing stage");
        SqlServerWorkspace.ChangeArchiveYear(cs, p.ObjectId, 2024, p.Revision());
        using (var c = p.Conn()) PilotRunner.Check(PilotRunner.Long(c,
            "SELECT YEAR(archived_on) FROM dbo.objects WHERE id=@id", ("@id", p.ObjectId)) == 2024, "archive year persisted");
        var before = State(p);
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, true, p.Revision());
        PilotRunner.Check(State(p) == before, "repeat archive preserves year/log/revision");
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, false, p.Revision());
        before = State(p);
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, false, p.Revision());
        PilotRunner.Check(State(p) == before, "repeat unarchive is no-op");
        PilotRunner.Check(SqlServerWorkspace.UpdateObject(cs, p.ObjectId, new ObjectProperties("Restored object"), p.Revision()), "restore object edit");
        PilotRunner.Check(SqlServerWorkspace.UpdateContract(cs, p.SmallContract, props with { Name = "Restored contract" }, p.Revision()), "restore contract edit");
        PilotRunner.Check(SqlServerWorkspace.SetKpPhase(cs, p.SmallContract, "prices", p.Revision()), "restored phase edit");
        var stage = SqlServerStages.CreateStage(cs, p.SmallContract, p.Revision());
        var foreign = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("Foreign stage object"), p.Revision());
        using (var c = p.Conn()) PilotRunner.Execute(c, "UPDATE dbo.contracts SET object_id=@obj WHERE id=@id",
            ("@obj", foreign), ("@id", stage));
        Reject(p, () => SqlServerStages.RenameStage(cs, p.SmallContract, stage, "Bad stage", p.Revision()), "corrupt stage object");
        Reject(p, () => SqlServerWorkspace.UpdateObject(cs, p.ObjectId, new ObjectProperties("Empty revision"), ""), "empty revision");
    }
}
