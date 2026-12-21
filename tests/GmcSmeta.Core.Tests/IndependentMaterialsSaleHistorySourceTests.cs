using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentMaterialsSaleHistorySourceTests
{
    [Fact]
    public void ParentAckDoesNotAdmitMaterialsHistoryUntilItsOwnExactReadAndFinalOwnerCheck()
    {
        static string Read(string name)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir.FullName,"src","GmcSmeta.App",name))) dir = dir.Parent!;
            return File.ReadAllText(Path.Combine(dir.FullName,"src","GmcSmeta.App",name)).Replace("\r\n","\n");
        }
        var router = Read("EstimateView.ScopedDiscount.cs");
        Assert.Contains("IsVisibleMaterialsSaleHistory(steps[^1].Command) && !MaterialsSaleHistoryPublished(steps[^1])", router);
        Assert.Contains("CaptureMaterialsSaleHistoryOwner(undo, previous)", router);
        Assert.Contains("ownerBeforeAdmission: numericOwner ?? identityOwner", router);
        var feed = Read("EstimateView.ScopedMaterialsFeed.cs");
        var gate = feed[feed.IndexOf("private bool IsVisibleMaterialsSaleHistory(")..feed.IndexOf("private bool CanPollScopedMaterials()")];
        Assert.Contains("IsDirectMaterialsSalePrice: true", gate);
        Assert.Contains("_materialsRevision.Length != 0 && _materialsRevision == _serverRevision", gate);
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)", gate);
        Assert.Contains("number.MatchesOwnedReadback(receipt, cells.Numbers)", gate);
        Assert.Contains("MaterialsSaleGroupPublished(number)", gate);
        Assert.Contains("number.HasDisplayedGroup", gate);
        Assert.Contains("number.MatchesOwnedGroupComposition(row.MemberIds)", gate);
        foreach (var owner in new[] { "visit == _materialsFeedVisit", "load == _materialsLoadVersion",
            "ReferenceEquals(cells, _scopedMaterialsCells)", "ReferenceEquals(data, _materialsData)",
            "ReferenceEquals(previous.Command, steps[^1].Command)", "ReferenceEquals(previous.Result, steps[^1].Result)" })
            Assert.Contains(owner, gate);
        Assert.DoesNotContain("SelectedItem", gate);
        Assert.DoesNotContain("CurrentCell", gate);
        var load = Read("EstimateView.Materials.cs");
        var finish = load[load.IndexOf("request.Dispose(); // release ownership before updating UI state")..];
        Assert.Contains("else if (readNonce is not null) UpdateUndoButtons();", finish[finish.IndexOf("_materialsLoading = false;")..]);
    }

    [Fact]
    public void ReceiptMatchesItsOwnPriceAndFormulaNotAnUnrelatedQuantity()
    {
        var native = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key, object value) => typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true); Set(nameof(native.ProtocolEpoch), Guid.NewGuid());
        Set(nameof(native.ContractId), 12L); Set(nameof(native.ObjectId), 13L);
        Set(nameof(native.SystemId), 14L); Set(nameof(native.PositionId), 15L);
        Set(nameof(native.Field), "note"); Set(nameof(native.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(native.Unit), SqlWriteValue.From("шт")); Set(nameof(native.CatalogId), SqlWriteValue.From(null));
        Set(nameof(native.Form), SqlWriteValue.From(""));
        var before = new SqlScopedNumericCell(native, SqlPositionNumericField.SalePrice, SqlWriteValue.From(null), SqlWriteValue.From("\"=1+2\""));
        var session = Guid.NewGuid();
        var sale = SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Guid.NewGuid().ToString("N"), before,
            Guid.NewGuid(), session, "37");
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent, c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        Assert.True(sale.IsDirectMaterialsSalePrice);
        Assert.False(SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"), before,
            Guid.NewGuid(), session, "37", requireInEstimate: true).IsDirectMaterialsSalePrice);
        var result = Confirm(sale);
        var accepted = sale.AdvanceOwnedLogical(session, result);
        var numbers = new Dictionary<(long,string), SqlScopedNumericCell>
        {
            [(15,"price")] = accepted,
            [(15,"qty")] = new(native, SqlPositionNumericField.Quantity, SqlWriteValue.From(99d), SqlWriteValue.From(null))
        };
        Assert.True(sale.MatchesOwnedReadback(result.Receipt!, numbers));
        var undo = sale.CreateInverse(session, result, Guid.NewGuid());
        Assert.DoesNotContain(undo.Intent.Changes, c => c.Target.Field == "qty");
        var undone = Confirm(undo);
        numbers[(15,"price")] = before;
        Assert.True(undo.MatchesOwnedReadback(undone.Receipt!, numbers));
        Assert.False(sale.MatchesOwnedReadback(result.Receipt!, numbers));
        Assert.True(undo.IsDirectMaterialsSalePrice);
        var redo = undo.CreateInverse(session, undone, Guid.NewGuid());
        Assert.True(redo.IsDirectMaterialsSalePrice);
        Assert.Equal(sale.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        numbers[(15,"price")] = new(native, before.Field, accepted.Value, before.FormulaEvidence);
        Assert.False(sale.MatchesOwnedReadback(result.Receipt!, numbers));
    }

    private static SqlNoteWriteBaseline OrdinaryRoot(Guid epoch, long id)
    {
        var native = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key, object value) => typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true); Set(nameof(native.ProtocolEpoch), epoch);
        Set(nameof(native.ContractId), 12L); Set(nameof(native.ObjectId), 13L);
        Set(nameof(native.SystemId), 14L); Set(nameof(native.PositionId), id);
        Set(nameof(native.Field), "note"); Set(nameof(native.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(native.Unit), SqlWriteValue.From("шт")); Set(nameof(native.CatalogId), SqlWriteValue.From(null));
        Set(nameof(native.Form), SqlWriteValue.From(""));
        return native;
    }

    [Theory]
    [InlineData(33)]
    [InlineData(2500)]
    public void ExplicitMaterialsClearIsOneAtomicPriceAndFormulaReceipt(int count)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var rows = Enumerable.Range(1, count).Select(i => new SqlScopedNumericCell(OrdinaryRoot(epoch, i),
            SqlPositionNumericField.SalePrice, SqlWriteValue.From(i % 3 == 0 ? null : i % 3 == 1 ? 0d : 12.5d),
            SqlWriteValue.From(i % 3 == 2 ? "\"25/2\"" : null))).ToArray();
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(epoch.ToString("N"), rows,
            Guid.NewGuid(), session, rows.ToDictionary(r => r.PositionId, _ => "0"), Guid.NewGuid(),
            requireInEstimate: true, clearMaterialsSalePrice: true);
        Assert.True(command.IsOwnedFinancialSelection && command.RequiresOwnedMaterialsJournalProof);
        Assert.NotNull(command.Intent.AtomicGroupId);
        Assert.Equal(count * 2, command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes, change =>
        {
            Assert.True(change.Target.Field is "formula_price" or "price");
            Assert.Equal(change.Target.Field == "formula_price" || change.Target.Id % 3 == 0
                ? null : (object)0d, change.Desired.Value);
        });
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.True(undo.RequiresOwnedMaterialsJournalProof);
        Assert.Equal(command.Intent.Changes.Select(c => (c.Target, c.Expected)), undo.Intent.Changes.Select(c => (c.Target, c.Desired)));
    }

    [Fact]
    public void PublishedMaterialsGroupMustKeepTheExactCapturedMembers()
    {
        var native = OrdinaryRoot(Guid.NewGuid(), 15);
        var cell = new SqlScopedNumericCell(native, SqlPositionNumericField.SalePrice,
            SqlWriteValue.From(10d), SqlWriteValue.From(null));
        var session = Guid.NewGuid();
        var single = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"), cell,
            Guid.NewGuid(), session, "37", requireInEstimate: true);
        Assert.False(single.HasDisplayedGroup);
        Assert.True(single.MatchesOwnedGroupComposition([15]));
        var group = SqlCostGroupOriginal.FromOwnedSummary([cell], SqlCostGroupMode.Same,
            name: "Фланец", unit: "шт", fullGroupIds: [15, 16]);
        var grouped = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"), [cell],
            Guid.NewGuid(), session, new Dictionary<long, string> { [15] = "37" }, Guid.NewGuid(), group,
            requireInEstimate: true);
        Assert.True(grouped.HasDisplayedGroup);
        Assert.True(grouped.MatchesOwnedGroupComposition([15]));
        Assert.False(grouped.MatchesOwnedGroupComposition([15, 17]));
        Assert.False(grouped.MatchesOwnedGroupComposition([]));
    }
}
