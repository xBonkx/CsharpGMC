namespace GmcSmeta.Core.Tests;

public sealed class KsMutationRouteInventoryTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", name);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void NormalWriteAccessMatchesSqlPilotPolicyAndDatabaseUpdateability()
    {
        var source = Source("ActsEditorView.Loading.cs");
        Assert.Contains("IsWritablePilot(conn.Database, conn.DataSource)", source);
        Assert.Contains("DATABASEPROPERTYEX(DB_NAME(),'Updateability')", source);
        Assert.Contains("N'READ_WRITE'", source);
        var ui = Source("ActsEditorView.xaml.cs");
        var start = ui.IndexOf("private async Task<T> RunActWriteAsync", StringComparison.Ordinal);
        var guard = ui.IndexOf("if (_scopedReadNonce is not null || _contractLocked || !IsLoaded || _loadFailed || _loadingAct)", start, StringComparison.Ordinal);
        var write = ui.IndexOf("Task.Run(action)", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && guard > start && write > guard);
        Assert.Contains("if (_scopedReadNonce is not null || contractId <= 0 || actId <= 0", ui);
        var bind = ui.IndexOf("private Task BindDocument(", StringComparison.Ordinal);
        var retained = ui.IndexOf("if (_scopedReadNonce is not null && scopedReadNonce is null ||", bind, StringComparison.Ordinal);
        var assign = ui.IndexOf("_scopedReadNonce = scopedReadNonce;", bind, StringComparison.Ordinal);
        Assert.True(bind >= 0 && retained > bind && assign > retained);
        var group = Source("AllContractActsWindow.ScopedWrites.cs");
        var legacy = group.IndexOf("if(_scopedNonce is not { } nonce)", StringComparison.Ordinal);
        var groupGuard = group.IndexOf("if(_closed || !IsLoaded || !CanRead || !_mutating ||", legacy, StringComparison.Ordinal);
        var groupWrite = group.IndexOf("Task.Run(legacy)", legacy, StringComparison.Ordinal);
        Assert.True(legacy >= 0 && groupGuard > legacy && groupWrite > groupGuard);
        Assert.Contains("!ReferenceEquals(scope,_scope) || !HasGroupWriteSnapshot(scope)", group[groupGuard..groupWrite]);
    }

    [Fact]
    public void DeleteRetainsTheMenuTargetAcrossCommit()
    {
        var source = Source("ActsEditorView.xaml.cs");
        var start = source.IndexOf("private async void DeleteAct_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private async void Signed_Changed", start, StringComparison.Ordinal);
        var method = source[start..end];
        Assert.Contains("var target = CaptureMoreCommand(sender);", method);
        Assert.DoesNotContain("CaptureActCommand()", method);
        Assert.Contains("!IsCurrentActCommand(target)", method);
        Assert.Contains("RequireCurrentActCommand(target)", method);
    }

    [Fact]
    public void SignAndCreateDoNotReuseStaleOrUncertainState()
    {
        var source = Source("ActsEditorView.xaml.cs");
        var start = source.IndexOf("bool CurrentSigningTarget()", StringComparison.Ordinal);
        var end = source.IndexOf("_signingAct = true", start, StringComparison.Ordinal);
        Assert.Contains("target.ReadGeneration, target.AttachmentGeneration", source[start..end]);
        var method = Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("Создание КС не подтверждено", method);
        Assert.Contains("_revision = \"\";", method);
        Assert.Contains("await ReloadAsync(null, reuseList: false, requiredReadback: true);", method);
        Assert.Contains("_exactOverviewActId = createdId;", method);
    }

    [Fact]
    public void ContractDiscountUsesCapturedConnectionAndDocumentAcrossDialogAndQueue()
    {
        var source = Source("EstimateView.Cells.cs");
        var start = source.IndexOf("private async void Discount_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private async void ToSections_Click", start, StringComparison.Ordinal);
        var method = source[start..end];
        Assert.Contains("var targetConnection=_sqlConnectionString", method);
        Assert.Contains("var targetContract=_contractId", method);
        var modal=method.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal);
        var target=method.IndexOf("if(!SameTarget())",StringComparison.Ordinal);
        var legacy=method.IndexOf("if(!CanChangeHeader(estimate, baselineRevision, false))",StringComparison.Ordinal);
        var queue=method.IndexOf("await _writeLock.WaitAsync();",StringComparison.Ordinal);
        Assert.True(modal>=0 && modal<target && target<legacy && legacy<queue);
        Assert.Contains("!SameTarget() || _serverConflict", method);
        var liveGuard = method.IndexOf("!ReferenceEquals(estimate, _estimate) || !ActiveEstimateWriter()", queue, StringComparison.Ordinal);
        var dispatch = method.IndexOf("SaveContractDiscount(targetConnection,targetContract", queue, StringComparison.Ordinal);
        Assert.True(liveGuard > queue && dispatch > liveGuard);
        Assert.Contains("SaveContractDiscount(targetConnection,targetContract", method);
        Assert.Contains("if (!SameTarget()) return;", method);
    }

    [Theory]
    [InlineData("Create", 1)]
    [InlineData("Delete", 1)]
    [InlineData("SetQtyWithFormula", 2)]
    [InlineData("SetQuantitiesBatch", 1)]
    [InlineData("SetQuantitiesAndChargesBatch", 1)]
    [InlineData("ToggleSigned", 1)]
    [InlineData("SaveDraft", 2)]
    [InlineData("UpdateExtraLine", 1)]
    [InlineData("AddExtraLine", 1)]
    [InlineData("MoveExtraLine", 1)]
    [InlineData("SaveDiscount", 1)]
    [InlineData("SaveSections", 1)]
    [InlineData("SaveContractDiscount", 1)]
    public void OrdinaryUiMutationCallSitesAreEnumerated(string method, int expected)
    {
        var files = new[] { "ActsEditorView.xaml.cs", "ActsEditorView.Adjustments.cs",
            "ActsEditorView.ExtraMenu.cs", "ActsEditorView.MoreCommands.cs", "EstimateView.Cells.cs",
            "ActsEditorView.Loading.cs", "ActsEditorView.CreateAct.cs",
            "ActsEditorView.QuantityQueue.cs", "ActsEditorView.ChargeQueue.cs",
            "ContractActsWorkspace.xaml.cs", "ContractActsWorkspace.CreateAct.cs" };
        var pattern = @"\bSqlServerActs\." + System.Text.RegularExpressions.Regex.Escape(method) + @"\s*\(";
        var count = files.Sum(file => System.Text.RegularExpressions.Regex.Matches(Source(file), pattern).Count);
        Assert.Equal(expected, count);
    }
}
