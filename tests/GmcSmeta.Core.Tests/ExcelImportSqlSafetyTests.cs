using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelImportSqlSafetyTests
{
    [Theory]
    [InlineData("Server=localhost;Database=master;Integrated Security=true")]
    [InlineData("Server=localhost;Database=RealGmcSmeta;Integrated Security=true")]
    [InlineData("Server=localhost;Database=GmcSmetaProduction;Integrated Security=true")]
    public void NewDocumentImport_NeverWritesOutsidePilot(string cs)
    {
        var block = new ExcelImportBlock { Sheet = "Смета" };
        var selection = new ExcelImportChoice(block, "kp", "", "", "");
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerExcelImport.Import(cs, null, "Объект", "input.xlsx", new[] { selection }, "rev"));
    }

    [Theory]
    [InlineData("Server=localhost;Database=master;Integrated Security=true")]
    [InlineData("Server=localhost;Database=LiveCompanyDB;Integrated Security=true")]
    public void AppendImport_NeverWritesOutsidePilot(string cs)
    {
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerExcelAppend.Append(cs, 1, "input.xlsx", Array.Empty<ExcelImportBlock>(), "rev"));
    }

    [Fact]
    public void AppendAndReplaceCaptureOwnReceiptBeforeCommit()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerExcelAppend.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var append = File.ReadAllText(Path.Combine(db, "SqlServerExcelAppend.cs"));
        Assert.Contains("RequireDocumentBaseline(conn, tx, (int)contractId,", append);
        Assert.Contains("RequireKpActive(conn, tx, contractId)", append);
        Assert.True(append.IndexOf("DocumentWriteReceipt(", StringComparison.Ordinal) <
            append.IndexOf("tx.Commit();", StringComparison.Ordinal));
        Assert.DoesNotContain("SqlServerDatabase.Revision(conn)", append);
        var paste = File.ReadAllText(Path.Combine(db, "SqlServerPaste.cs"));
        var replace = paste[paste.IndexOf("public static SaveResult ReplaceRows(", StringComparison.Ordinal)..
            paste.IndexOf("private static Dictionary<long, long> ReadReplaceTargetSections", StringComparison.Ordinal)];
        Assert.Contains("RequireDocumentBaseline(", replace);
        Assert.Contains("IsKpArchived(", replace);
        Assert.Contains("changed ? BumpPositionRevision(conn, tx) : rev", replace);
        Assert.Contains("DocumentWriteReceipt(", replace);
        var ui = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        Assert.Contains("AcceptMoveReceipt(saved)", File.ReadAllText(Path.Combine(ui, "EstimateView.Import.Structured.cs")));
        Assert.Contains("revision, baseline));", File.ReadAllText(Path.Combine(ui, "EstimateView.Clipboard.cs")));
    }

    [Fact]
    public void ExistingUpdatePinsPreviewScopeAndPreservesDedicatedUndo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerExcelExistingUpdate.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var update = File.ReadAllText(Path.Combine(db, "SqlServerExcelExistingUpdate.cs"));
        Assert.Contains("captureBaseline: true", update);
        Assert.Contains("documentBaseline: snapshot.DocumentBaseline", update);
        Assert.Contains("plan.Revision, lockedRevision, plan.DocumentBaseline", update);
        Assert.Contains("RequireKpActive(conn, tx, plan.ContractId)", update);
        Assert.DoesNotContain("DocumentWriteReceipt(", update);
        var plan = File.ReadAllText(Path.Combine(db, "ExcelExistingUpdatePlan.cs"));
        Assert.Contains("token, _additionBlocker, DocumentBaseline);", plan);
        Assert.Contains("DocumentBaseline = documentBaseline", plan);
        var legacy = File.ReadAllText(Path.Combine(db, "SqlServerSpecUpdate.cs"));
        Assert.Contains("return new SpecSqlApplyResult(appliedRevision", legacy);
    }

    [Fact]
    public void NegativeValues_AreRejectedBeforeOpeningPilotConnection()
    {
        var block = new ExcelImportBlock { Sheet = "Смета", FirstRow = 2, LastRow = 4 };
        var section = new ExcelImportSection { Name = "П1" };
        section.Positions.Add(new ExcelImportPosition
        {
            Name = "Позиция с ошибкой", Unit = "шт", Quantity = -1, Price = 100
        });
        block.Sections.Add(section);
        const string cs = "Server=localhost;Database=GmcSmetaPilot_Unreachable;Integrated Security=true";
        Assert.Throws<ArgumentException>(() =>
            SqlServerExcelAppend.Append(cs, 1, "input.xlsx", new[] { block }, "rev"));
        Assert.Throws<ArgumentException>(() =>
            SqlServerExcelImport.Import(cs, null, "Объект", "input.xlsx",
                new[] { new ExcelImportChoice(block, "kp", "", "", "Смета") }, "rev"));
    }
}
