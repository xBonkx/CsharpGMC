namespace GmcSmeta.Core.Tests;

public sealed class ActClearDeletionScopeTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void ClearingExtrasConfirmsAndRechecksExactSelection()
    {
        var source = Source("GmcSmeta.App/ActsEditorView.xaml.cs");
        var start = source.IndexOf("private async void ClearSelected_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private async void FillIssued_Click", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = source[start..end];
        Assert.Contains("var target = CaptureMoreCommand(sender, selectionRequired: true);", method);
        Assert.Contains("SequenceEqual(selection)", method);
        Assert.Contains("ReferenceEquals(sheet, _sheet)", method);
        Assert.Contains("extras > 0 && !Confirm", method);
        var confirm = method.IndexOf("extras > 0 && !Confirm", StringComparison.Ordinal);
        var check = method.IndexOf("if (!CurrentSelection())", confirm, StringComparison.Ordinal);
        var save = method.IndexOf("await SaveBatchAsync", check, StringComparison.Ordinal);
        Assert.True(confirm >= 0 && check > confirm && save > check);
        Assert.Contains("edits.Count}", method);
        Assert.Contains("target);", method[save..]);
    }

    [Fact]
    public void BatchCannotRetargetConfirmedActOrUseArchivedOrComputedRest()
    {
        var ui = Source("GmcSmeta.App/ActsEditorView.xaml.cs");
        Assert.Contains("var target = confirmedTarget ?? CaptureActCommand();", ui);
        Assert.Contains("target is null || !IsCurrentActCommand(target)", ui);
        Assert.Contains("target.ConnectionString, target.ActId, edits, target.Revision, target.ContractId", ui);
        var sql = Source("GmcSmeta.Core/Db/SqlServerActs.cs");
        var start = sql.IndexOf("private static SqlServerDatabase.SaveResult SaveQuantityBatchCore", StringComparison.Ordinal);
        var end = sql.IndexOf("private static void ApplyWithFormula", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = sql[start..end];
        Assert.Contains("WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", method);
        Assert.Contains("expectedContractId is long expected && contractId != expected", method);
        Assert.Contains("PositionBelongsToContract(conn, tx, positionId, contractId)", method);
        Assert.True(method.IndexOf("LockRevision", StringComparison.Ordinal) <
            method.IndexOf("ApplyWithFormula", StringComparison.Ordinal));
    }

    [Fact]
    public void InlineStageDeleteWarnsOfRedistributionAndDependencyGuard()
    {
        var source = Source("GmcSmeta.App/EstimateView.InlineStages.Commands.cs");
        Assert.Contains("Распределение количеств и денег полного КП будет пересчитано.", source);
        Assert.Contains("При наличии зависимых документов удаление запрещено.", source);
        Assert.Contains("MessageBoxImage.Warning, MessageBoxResult.No", source);
        Assert.Contains("SqlServerStages.DeleteStage(_sqlConnectionString, id, revision, _contractId, snapshot.WriteBaseline)", source);
        var sql = Source("GmcSmeta.Core/Db/SqlServerStages.cs");
        var start = sql.IndexOf("public static void DeleteStage(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var check = sql.IndexOf("CheckStageRevision(conn, tx", start, StringComparison.Ordinal);
        var guard = sql.IndexOf("RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Delete)", start, StringComparison.Ordinal);
        Assert.True(check > start && guard > check);
        Assert.Contains("documentBaseline.ContractId != fullId", sql[start..guard]);
    }
}
