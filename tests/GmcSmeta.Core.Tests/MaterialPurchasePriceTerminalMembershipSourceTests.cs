using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialPurchasePriceTerminalMembershipSourceTests
{
    [Fact]
    public void DirectOrdinaryMaterialsPricesVerifyNativePostimageAfterTheProvisionalReceipt()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root.FullName, "src", path));
        var app = Read("GmcSmeta.App/EstimateView.Materials.cs");
        var planner = app[app.IndexOf("private SqlWritePreparedCommand PrepareScopedMaterialsEdit", StringComparison.Ordinal)..
            app.IndexOf("private MaterialsRow[]? ScopedMaterialsSelection", StringComparison.Ordinal)];
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice", planner);
        Assert.Contains("!clearSalePrice && rows[0].Identity is {ParentId:null,ComponentNumeric:false}", planner);
        Assert.Contains("PrepareMaterialsNumberGroup(nonce, rows, operation, _scopedSession", planner);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup", app);
        Assert.Contains("CreateDirectScopedRootNumber(nonce,rows[0]",planner);
        var common = Read("GmcSmeta.App/EstimateView.CostTabIdentity.cs");
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,operation,session,input,requireInEstimate:true",common);

        var writer = Read("GmcSmeta.Core/Db/SqlPurchasePriceWriteSql.cs");
        var terminalInput = writer.IndexOf("var terminalInput = recordTerminalGroup", StringComparison.Ordinal);
        var businessRead = writer.IndexOf("var preimageOnly", StringComparison.Ordinal);
        var provider = writer.IndexOf("cmd.CommandText = bulk ?", StringComparison.Ordinal);
        var record = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        var terminal = writer.IndexOf("Actual(reader, verifyGroup: false)", record, StringComparison.Ordinal);
        Assert.True(terminalInput >= 0 && businessRead > terminalInput && provider > businessRead && record > provider && terminal > record);
        Assert.Contains("directMaterialsPrice", writer[terminalInput..businessRead]);
        Assert.Contains("directMaterialsPrice", writer[businessRead..provider]);
        Assert.Contains("var exactPreimageFormula = directMaterialsPrice ||", writer[businessRead..provider]);
        Assert.Contains("SqlPlainPositionRead.PlainOwnedRootMarkerReceiptEligibility", writer[terminalInput..businessRead]);
        var markers = SqlPlainPositionRead.PlainOwnedRootMarkerReceiptEligibility;
        Assert.Contains("km.[key]=N'gmc_kp_archived:'", markers);
        Assert.Contains("ml.document_id=c.id", markers);
        Assert.DoesNotContain("dbo.positions", markers);
        Assert.DoesNotContain("dbo.contracts", markers);
        Assert.DoesNotContain("HOLDLOCK", markers);
    }

    [Fact]
    public void UnchangedOwnedMaterialsPurchaseStillChecksExactNativePricesAndHiddenMembershipAfterJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        var writer = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlPurchasePriceWriteSql.cs"));
        var gate = writer.IndexOf("var verifyUnchangedMaterialsPurchase = recordTerminalGroup", StringComparison.Ordinal);
        var terminalInput = writer.IndexOf("var terminalInput = recordTerminalGroup", StringComparison.Ordinal);
        var establishGroup = writer.IndexOf("var verifyTerminalGroup", StringComparison.Ordinal);
        var record = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        var terminal = writer.IndexOf("finalRead + terminalGroup!.BindCurrent(cmd)", StringComparison.Ordinal);
        Assert.True(gate >= 0 && terminalInput > gate && establishGroup > terminalInput &&
            record > establishGroup && terminal > record);
        Assert.Contains("field == SqlPositionNumericField.PurchasePrice", writer[gate..terminalInput]);
        Assert.Contains("terminalGroup?.IsOwnedMaterials == true", writer[gate..terminalInput]);
        Assert.Contains("|| verifyUnchangedMaterialsPurchase", writer[terminalInput..establishGroup]);
        Assert.Contains("|| verifyUnchangedMaterialsPurchase", writer[establishGroup..record]);
        Assert.Contains("Actual(reader, verifyGroup: true)", writer[terminal..]);
    }

    [Fact]
    public void OwnedGroupedPriceRechecksMembershipAfterBusinessAndAuditTriggers()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));

        var command = Read("SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("Field == SqlPositionNumericField.PurchasePrice && displayGroup?.IsOwnedMaterials == true", command);
        var writer = Read("SqlPurchasePriceWriteSql.cs");
        var audit = writer.IndexOf("Guarded numeric audit incomplete", StringComparison.Ordinal);
        var executor = Read("SqlWriteExecutor.cs");
        Assert.Contains("SqlPurchasePriceKeyCommand { RequiresOwnedMaterialsJournalProof: true }", executor);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        var terminal = writer.IndexOf("finalRead + terminalGroup!.BindCurrent(cmd)", StringComparison.Ordinal);
        Assert.True(audit >= 0 && journal > audit && terminal > journal);
        Assert.Contains("terminalGroup is not null && changedCount > 0", writer);
        Assert.Contains("verifyTerminalGroup && terminalInput is null", writer);
        Assert.Contains("Actual(reader, verifyGroup: true)", writer);
        Assert.Contains("terminalGroup!.ReadCurrentResult(reader)", writer);
    }
}
