namespace GmcSmeta.Core.Tests;

public sealed class KsMutationAccessSourceTests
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
    public void ContractAccessIsReadEvenForAnEmptyActListAndRevisionFenced()
    {
        var source = Source("ActsEditorView.Loading.cs");
        var before = source.IndexOf("var before = Revision()", StringComparison.Ordinal);
        var access = source.IndexOf("ReadContractWriteAccess(conn, contractId, token)", StringComparison.Ordinal);
        var resolve = source.IndexOf("KsWorkspaceProjection.ResolveActId", StringComparison.Ordinal);
        var after = source.IndexOf("var after = Revision()", StringComparison.Ordinal);
        Assert.True(before >= 0 && access > before && resolve > access && after > resolve);
        Assert.Contains("IsStable(before, after)", source);
        Assert.Contains("ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", source);
        Assert.Contains("sharedExtras, contractCanWrite", source);
        Assert.Contains("var writeBaseline = contractCanWrite", source);
    }

    [Fact]
    public void LockedContractAndPreviewCannotCreateActsEvenWithoutExistingActs()
    {
        var source = Source("ActsEditorView.xaml.cs");
        var start = source.IndexOf("private void ApplyActSnapshot", StringComparison.Ordinal);
        var access = source.IndexOf("_contractLocked = !loaded.ContractCanWrite", start, StringComparison.Ordinal);
        var empty = source.IndexOf("if (current is null)", start, StringComparison.Ordinal);
        Assert.True(access > start && empty > access);
        Assert.Contains("IsPreviewDatabase", source[access..empty]);
        Assert.Contains("private bool _contractLocked = true", source);
        Assert.Contains("!ActWritePending && !_contractLocked && _contractId > 0", source);
        var create = Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("if (!CanCreateAct || !IsVisible || !stillCurrent() || _revision != expectedRevision)", create);
        Assert.Contains("documentId == _contractId ? CanCreateAct : CanNavigateWorkspace", create);
        Assert.Contains("EmbeddedEditor.CanOfferCreateActFor(source.Id)", Source("ContractActsWorkspace.xaml.cs"));
        Assert.Contains("x:Name=\"NewActButton\" IsEnabled=\"False\"", Source("ContractActsWorkspace.xaml"));
    }

    [Theory]
    [InlineData("private async void SmrBySystem_Changed(")]
    public void HeaderWritesUseFrozenActAndContract(string marker)
    {
        var source = Source("ActsEditorView.xaml.cs");
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        var capture = source.IndexOf("var target = CaptureActCommand();", start, StringComparison.Ordinal);
        var guard = source.IndexOf("if (!IsCurrentActCommand(target) || _signed || _contractLocked)", capture, StringComparison.Ordinal);
        var write = source.IndexOf("target.ConnectionString, target.ActId, edit, target.Revision, target.ContractId", guard, StringComparison.Ordinal);
        Assert.True(start >= 0 && capture > start && guard > capture && write > guard);
    }

    [Fact]
    public void ChargeWritesShareTheQuantityQueueAndUseFreshRevisionCheckedHeader()
    {
        var source = Source("ActsEditorView.ChargeQueue.cs");
        Assert.Contains("existing?.Target ?? CaptureActCommand()", source);
        Assert.Contains("session.Edits.Add(new(0, value", source);
        Assert.Contains("SqlServerActs.ReadDetails(target.ConnectionString, target.ActId)", source);
        Assert.Contains("details.ContractId != target.ContractId", source);
        Assert.Contains("SqlServerActs.SaveDraft(target.ConnectionString, target.ActId, edit, revision, target.ContractId,", source);
        var queue = Source("ActsEditorView.QuantityQueue.cs");
        Assert.Contains("TakeWhile(next => next.Charge is null)", queue);
        Assert.Contains("SaveQueuedCharge(session.Target, revision, charge, edit.Qty, chargeBaseline)", queue);
        Assert.Contains("changedCharge: kind.ToString()", source);
        Assert.Contains("RememberActWriteReceipt(chargeSaved)", queue);
        Assert.Contains("ChargeEditorActive()", queue);
    }

    [Fact]
    public void CreateAndBatchWritesUseFrozenTarget()
    {
        var source = Source("ActsEditorView.xaml.cs");
        var create = Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("SqlServerActs.Create(connectionString, contractId, revision, period,", create);
        Assert.Contains("baseline, originalScope", create);
        Assert.Contains("MatchesGroupWrite(originalScope, current)", create);
        Assert.Contains("StillCurrent, target.Scope", Source("ContractActsWorkspace.CreateAct.cs"));
        Assert.DoesNotContain("SqlServerActs.Create(", source);
        Assert.DoesNotContain("SqlServerActs.Create(\n                _connectionString, _contractId, ServerRevision())", create);
        Assert.Contains("string doneMessage, ActCommandTarget target)", source);
        Assert.Contains("var revision = target.Revision;", source);
        Assert.Contains("var contractId = target.ContractId;", source);
        Assert.Contains("вписано строк: {edits.Count}\", target);", source);
    }
}
