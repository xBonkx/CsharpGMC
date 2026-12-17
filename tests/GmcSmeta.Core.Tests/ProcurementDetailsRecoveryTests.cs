using GmcSmeta.Core.Db;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementDetailsRecoveryTests
{
    private static SqlProcurementFieldOriginal Original(Guid epoch,SqlProcurementField field,object value)
    {
        var native = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object boxed) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(native, boxed);
        Set(nameof(native.Schema32Fixture), true);
        Set(nameof(native.ProtocolEpoch), epoch);
        Set(nameof(native.PositionId), 91L);
        Set(nameof(native.ContractId), 11L);
        Set(nameof(native.ObjectId), 12L);
        Set(nameof(native.SystemId), 13L);
        foreach (var column in new[] { nameof(native.Name), nameof(native.Unit), nameof(native.Form), nameof(native.CatalogId) })
            Set(column, SqlWriteValue.From(null));
        return new(native, 92, field, SqlWriteValue.From(value),null);
    }

    [Fact]
    public void OneNativeDetailIntentAndInverseRetainUntouchedAndOriginalValues()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        DateTime day = new(2026,12,17);
        var replacement = Original(epoch,SqlProcurementField.Replacement,"  prior\r\ntext ");
        var responsible = Original(epoch,SqlProcurementField.Responsible,"  Коллега  ");
        var direct = Original(epoch,SqlProcurementField.DirectToSite,false);
        Assert.False(SqlProcurementFieldPolicy.HasChangedScreenInput(responsible.Field,responsible.Value,"  Коллега  ","  Коллега  ",day));
        var mixed = SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,operation,session,Guid.NewGuid(),
            procurements:[new(replacement,"  новый \r\n текст  "),new(direct,"1")], inputDay:day);
        var prepared = SqlWriteExecutor.Prepare(mixed.Intent,mixed);
        Assert.Equal(operation,prepared.Intent.OperationId);
        Assert.DoesNotContain(prepared.Intent.Changes,c=>c.Target.Field=="responsible");
        Assert.All(prepared.Intent.Changes,c=>Assert.Equal(92L,c.Target.Id));
        var raw = Assert.Single(prepared.Intent.Changes,c=>c.Target.Field=="replacement");
        Assert.Equal(replacement.Value,raw.Expected);
        Assert.Equal("новый \r\n текст",raw.Desired.Value);
        Assert.Equal(true,Assert.Single(prepared.Intent.Changes,c=>c.Target.Field=="direct_to_site").Desired.Value);
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(mixed.Intent,mixed.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.Equal(2,mixed.AdvanceOwnedLogical(session,ack).Procurements.Length);
        var undo = mixed.CreateInverse(session,ack,Guid.NewGuid());
        var undoAck = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(undo.Intent,undo.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var redo = undo.CreateInverse(session,undoAck,Guid.NewGuid());
        foreach (var change in mixed.Intent.Changes)
        {
            var reverse = Assert.Single(undo.Intent.Changes,c=>c.Target==change.Target);
            Assert.Equal(change.Expected,reverse.Desired);
            Assert.Equal(change.Desired,reverse.Expected);
            var repeat = Assert.Single(redo.Intent.Changes,c=>c.Target==change.Target);
            Assert.Equal(change.Expected,repeat.Expected);
            Assert.Equal(change.Desired,repeat.Desired);
        }
    }

    [Theory]
    [InlineData(SqlWriteExecutionState.Unconfirmed,false,false)]
    [InlineData(SqlWriteExecutionState.Unconfirmed,true,false)]
    [InlineData(SqlWriteExecutionState.Rejected,true,false)]
    [InlineData(SqlWriteExecutionState.Rejected,false,true)]
    [InlineData(SqlWriteExecutionState.ConfirmedFenced,true,true)]
    public void DraftCanBeReportedNotSavedOnlyWithNonApplicationEvidence(SqlWriteExecutionState state,bool journalOnly,bool expected)
    {
        var epoch=Guid.NewGuid();
        var session=Guid.NewGuid();
        var scalar=SqlProcurementFieldCommand.CreateOwnedSchema32("abcdef0123456789abcdef0123456789",
            Original(epoch,SqlProcurementField.Responsible,""),Guid.NewGuid(),session,"Я",new DateTime(2026,12,17));
        var result=new SqlWriteExecutionResult(state);
        Assert.Equal(expected,SqlWriteReceipt.IsConfirmedNonApplication(session,scalar.Intent,result,journalOnly));
        Assert.False(SqlWriteReceipt.IsConfirmedNonApplication(Guid.NewGuid(),scalar.Intent,result,journalOnly));
    }

    [Theory]
    [InlineData("  А-007  ", "А-007")]
    [InlineData("  ", "")]
    public void ModalInvoiceKeepsTheScalarPayloadAndRestoresExactPriorNumber(string input, string stored)
    {
        const string nonce = "abcdef0123456789abcdef0123456789", prior = "  СТАРЫЙ  ";
        var session = Guid.NewGuid();
        var original = Original(Guid.NewGuid(),SqlProcurementField.InvoiceRef,prior);
        var command = SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,original,
            Guid.NewGuid(),session,input.Trim(),new DateTime(2026,12,17));
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("invoice_ref",change.Target.Field);
        Assert.Equal(92L,change.Target.Id);
        Assert.Equal(prior,change.Expected.Value);
        Assert.Equal(stored,change.Desired.Value);
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,[new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)]));
        var inverse = Assert.Single(command.CreateInverse(session,ack,Guid.NewGuid()).Intent.Changes);
        Assert.Equal(change.Target,inverse.Target);
        Assert.Equal(change.Expected,inverse.Desired);
    }

    [Fact]
    public void ChangedInvoiceCarriesOriginalModalTextThroughTheSameReceiptWithoutRetry()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string file = "src/GmcSmeta.App/ProcurementPane.ScopedCells.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName,file))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName,file));
        var invoice = source[source.IndexOf("private void EditScopedBuyInvoice()",StringComparison.Ordinal)..
            source.IndexOf("private static bool HasScopedBuyInverse",StringComparison.Ordinal)];
        var accepted = invoice.IndexOf("if (dialog.ShowDialog() != true) return;",StringComparison.Ordinal);
        var unchanged = invoice.IndexOf("if (dialog.Value == exact.InputText.Trim())",StringComparison.Ordinal);
        var copy = invoice.IndexOf("dialog.RawValue",StringComparison.Ordinal);
        var submit = invoice.IndexOf("TryPrepareScopedBuyCell(exact, dialog.Value",StringComparison.Ordinal);
        Assert.True(accepted >= 0 && unchanged > accepted && copy > unchanged && submit > copy);
        Assert.Contains("new ScopedBuyDetailDraft(basis.ContractId, exact.PositionId,",invoice);
        Assert.Contains("detailDraft: draft",invoice);
        Assert.Contains("ShowScopedBuyDetailDraft(owner, draft,",invoice);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))",invoice);
        Assert.Contains("if (_pendingScopedBuy is null)",invoice[submit..]);
        Assert.Contains("inline: inline, reviewedEdit: true, detailDraft: detailDraft",source);
        Assert.Contains("inline: inline, reviewedEdit: reviewedEdit, detailDraft: detailDraft",source);
        Assert.Contains("ShowScopedBuyDetailDraft(pending.Owner, pending.DetailDraft, reason)",source);
        Assert.DoesNotContain("ExecutePrepared",invoice);
    }

    [Fact]
    public void OnlyOneExactVisibleDetailDraftIsFrozenAndOfferedAfterDefiniteFailure()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.ScopedCells.cs"))) root=root.Parent;
        var scoped=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","ProcurementPane.ScopedCells.cs"));
        Assert.Contains("row.SnapshotRow is not { ProcurementId: > 0 } native",scoped);
        Assert.Contains("original.ProcurementId != native.ProcurementId",scoped);
        Assert.Contains("original.ProtocolEpoch != basis.Cursor.ProtocolEpoch",scoped);
        Assert.Contains("DetailDraft: detailDraft",scoped);
        var form = scoped[scoped.IndexOf("private void SaveScopedBuyDetails()",StringComparison.Ordinal)..
            scoped.IndexOf("private bool CanEditScopedBuyInvoice()",StringComparison.Ordinal)];
        Assert.Contains("SqlProcurementFieldPolicy.HasChangedScreenInput",form);
        Assert.Contains("ScopedBuyDetailDraft",form);
        Assert.Contains("edits.Select",form);
        Assert.Contains("edit.Input",form);
        Assert.Contains("detailDraft: draft",form);
        Assert.DoesNotContain("ExecutePrepared",form);
        var complete=scoped[scoped.IndexOf("private async Task CompleteScopedBuyAsync",StringComparison.Ordinal)..];
        var direct = complete.IndexOf("if (!unknown && !ack.Saved && result is null)",StringComparison.Ordinal);
        var shown = complete.IndexOf("ShowRejectedScopedBuyDetails(pending",direct,StringComparison.Ordinal);
        var query = complete.IndexOf("if (queriedJournal)",StringComparison.Ordinal);
        var known = complete.IndexOf("else if (SqlWriteReceipt.IsConfirmedNonApplication",query,StringComparison.Ordinal);
        var recovered = complete.IndexOf("ShowRejectedScopedBuyDetails(pending",known,StringComparison.Ordinal);
        var unknown = complete.IndexOf("else SetStatus(\"Исход записи неизвестен",known,StringComparison.Ordinal);
        Assert.True(direct>=0 && shown>direct && query>shown && known>query && recovered>known && unknown>recovered);
        Assert.Single(scoped.Split("queue.EnqueueScoped(pending.Command, reservation)",StringSplitOptions.None).Skip(1));
    }
}
