using GmcSmeta.Core.Db;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementDueMenuTests
{
    [Fact]
    public void SevenOpeningFieldsShareOneExactSelectionProofButClicksCaptureAgain()
    {
        var navigation = AppResourceSource.ReadSource("ProcurementPane.Navigation.cs");
        var start = navigation.IndexOf("private bool TryGetScopedBulkField(", StringComparison.Ordinal);
        var menuStart = navigation.IndexOf("private bool PopulateScopedBulkStatusMenu(", StringComparison.Ordinal);
        Assert.True(start >= 0 && menuStart > start);
        var gate = navigation[start..menuStart];
        var wrapper = gate[..gate.IndexOf("private sealed record ScopedBulkFieldSelection", StringComparison.Ordinal)];
        Assert.Contains("!CurrentBuyingSelection(selected)) return false;", wrapper);
        Assert.Contains("return TryGetValidatedScopedBulkField(basis, selected, field, out originals, reviewedOrder);", wrapper);
        Assert.DoesNotContain("CaptureScopedBulkFieldSelection(", wrapper);
        Assert.Equal(3, gate.Split("CurrentBuyingSelection(selected)", StringSplitOptions.None).Length);
        Assert.Contains("!CurrentBuyingSelection(selected) || !ScopedBulkFieldSelectionCurrent(proof) ? null : proof", gate);
        Assert.Contains("selected.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions", gate);
        Assert.Contains("CanStartScopedBuyCell && !GridEditInteraction.HasPendingEdit(BuyGrid)", gate);
        Assert.Contains("ReferenceEquals(proof.Basis, _scopedBuySnapshot)", gate);
        Assert.Contains("ReferenceEquals(proof.Observed, _scopedBuyHistoryCursor)", gate);
        Assert.Contains("ReferenceEquals(proof.ItemsSource, BuyGrid.ItemsSource)", gate);
        Assert.Contains("ReferenceEquals(proof.AllRows, _allRows)", gate);
        Assert.Contains("proof.Attachment == _attachmentGeneration && proof.Generation == _reloadGeneration", gate);
        Assert.Contains("proof.SelectionVersion == _scopedBuySelectionVersion", gate);

        var menu = ScopedStatusMenu();
        var orderStart = menu.IndexOf("var hasOrder =", StringComparison.Ordinal);
        Assert.True(orderStart > 0);
        var opening = menu[..orderStart];
        Assert.Equal(2, opening.Split("CaptureScopedBulkFieldSelection(selection)", StringSplitOptions.None).Length);
        Assert.Equal(8, opening.Split("= TryGetOpeningField(", StringSplitOptions.None).Length);
        Assert.Contains("ReferenceEquals(openingProof.Basis, basis)", opening);
        Assert.Contains("ScopedBulkFieldSelectionCurrent(openingProof)", opening);
        Assert.Contains("TryGetValidatedScopedBulkField(openingProof.Basis, openingProof.Rows, field, out originals)", opening);
        Assert.Equal(4, navigation.Split("TryGetValidatedScopedBulkField(", StringSplitOptions.None).Length);
        Assert.DoesNotContain("TryGetScopedBulkField(selection,", opening);
        Assert.DoesNotContain("TryGetOpeningField(", menu[orderStart..]);
        Assert.DoesNotContain("openingProof", menu[orderStart..]);
        Assert.Contains("TryGetScopedBulkField(selection, field, out var current) && originals.SequenceEqual(current)", menu[orderStart..]);
    }

    [Fact]
    public void SetDateDoesNotSubmitAnUntouchedOrBlankDialog()
    {
        var menu = ScopedStatusMenu();
        var start = menu.IndexOf("MenuAction(menu, \"Ожидаем поставку к…\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = menu.IndexOf("}, \"History\", enabled: hasDue);", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var set = menu[start..end];
        Assert.Contains("dates[0].InputText", set);
        Assert.Contains("dates.All(original => original.InputText == common)", set);
        Assert.Contains("!string.IsNullOrWhiteSpace(prompt.Value)", set);
        Assert.Contains("prompt.Value != initial", set);
        Assert.Contains("Submit(SqlProcurementField.DueDate, dates, prompt.Value)", set);
    }

    [Fact]
    public void ClearDateConfirmsAndResubmitsOnlyIfTheExactViewAndSelectionAreStillCurrent()
    {
        var menu = ScopedStatusMenu();
        var start = menu.IndexOf("MenuAction(menu, \"Очистить срок поставки…\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var clear = menu[start..];
        var show = clear.IndexOf("MessageBox.Show(owner!", StringComparison.Ordinal);
        var apply = clear.IndexOf("Submit(SqlProcurementField.DueDate, dates, \"\")", StringComparison.Ordinal);
        Assert.True(show >= 0 && apply > show);
        Assert.Contains("if (!IsCurrent(SqlProcurementField.DueDate, dates))", clear[..show]);
        Assert.Contains("MessageBoxResult.No", clear[show..apply]);
        Assert.Contains("== MessageBoxResult.Yes", clear[show..apply]);
        Assert.Contains("visit == _controlExportVisibilityGeneration", menu);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))", menu);
        Assert.Contains("TryGetScopedBulkField(selection, field, out var current) && originals.SequenceEqual(current)", menu);
        var submit = menu[menu.IndexOf("void Submit(", StringComparison.Ordinal)..start];
        Assert.Contains("if (!IsCurrent(field, originals))", submit);
        Assert.Contains("originals.ToDictionary(o => o.PositionId, _ => input)", submit);
        var app = AppResourceSource.AppDirectory();
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        var loading = File.ReadAllText(Path.Combine(app, "ProcurementPane.Loading.cs"));
        Assert.Contains("else SuspendBuyReads();", pane);
        Assert.Contains("private void SuspendBuyReads()", loading);
        Assert.Contains("InvalidateBuyReportVisit();", loading);
        var exports = File.ReadAllText(Path.Combine(app, "ProcurementPane.Exports.cs"));
        Assert.Contains("InvalidateBuyReportVisit() => ++_controlExportVisibilityGeneration", exports);
    }

    [Fact]
    public void ExplicitClearTargetsOnlySelectedNativeDatesAndUndoRestoresEachOwnValue()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var d1 = new DateTime(2026, 12, 21);
        var d2 = d1.AddDays(4);
        var first = Original(epoch, 1, d1);
        var sibling = Original(epoch, 2, d2);
        var last = Original(epoch, 3, null);
        var other = Original(epoch, 4, d2);
        var selected = new[] { first, sibling, last };
        var command = SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,
            selected, Guid.NewGuid(), session, selected.ToDictionary(o => o.PositionId, _ => ""), d1, Guid.NewGuid());
        var changes = command.Intent.Changes;
        Assert.Equal(selected.Select(x => x.ProcurementId), changes.Select(x => x.Target.Id));
        Assert.DoesNotContain(changes, c => c.Target.Id == other.ProcurementId);
        Assert.All(changes, c =>
        {
            Assert.Equal("due_date", c.Target.Field);
            Assert.Null(c.Desired.Value);
        });
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.All(changes, c => Assert.Equal(c.Expected, Assert.Single(undo.Intent.Changes, u => u.Target == c.Target).Desired));
    }

    [Fact]
    public void DirectTextBulkUsesWholeExactOrdinarySelectionAndRefusesDirtyCard()
    {
        var navigation=AppResourceSource.ReadSource("ProcurementPane.Navigation.cs");
        var gate=navigation[navigation.IndexOf("private bool TryGetScopedBulkField(",StringComparison.Ordinal)..
            navigation.IndexOf("private bool PopulateScopedBulkStatusMenu(",StringComparison.Ordinal)];
        Assert.Contains("var directTextBulk = !reviewedOrder &&",gate);
        Assert.Contains("(field is SqlProcurementField.Responsible or SqlProcurementField.InvoiceRef or SqlProcurementField.OrderRef or",gate);
        Assert.Contains("SqlProcurementField.Note or SqlProcurementField.Replacement)",gate);
        Assert.Contains("selected.Length < 2 || reviewed is not null",gate);
        Assert.Contains("!basis.WriteScope || !basis.ProjectionAdmitted || basis.Cursor.IsPartial",gate);
        Assert.Contains("HasUnsubmittedBuyDetails())) return false",gate);
        Assert.Contains("!CurrentBuyingSelection(selected)",gate);
        Assert.Contains("original.PositionId != selected[i].PositionId || original.ContractId != basis.ContractId",gate);
        Assert.Contains("original.ProtocolEpoch != basis.Cursor.ProtocolEpoch",gate);
        Assert.Contains("selected[i].SnapshotRow?.ProcurementId != original.ProcurementId",gate);
        Assert.Contains("ParentPositionId: null, OutOfKp: false",gate);
        Assert.Contains("original.Identity.SystemId != native.SystemId",gate);
        Assert.Contains("original.Identity.StageSourceId is not null",gate);
        Assert.Contains("original.LegalOwner is not { Kind: \"kp\", Schema32Fixture: true, Locked: false, StageOf: null,",gate);
        Assert.Contains("BaseContractId: null, AgreementId: null, AnnexNumber: \"\", Form: \"\" or \"kp\"",gate);
        Assert.Contains("!original.Value.MatchesNative(field switch",gate);
        Assert.Contains("SqlProcurementField.Responsible => native.Responsible",gate);
        Assert.Contains("SqlProcurementField.InvoiceRef => native.InvoiceRef",gate);
        Assert.Contains("SqlProcurementField.OrderRef => native.OrderRef",gate);
        Assert.Contains("SqlProcurementField.Replacement => native.Replacement",gate);
        Assert.Contains("_ => native.Note",gate);
        Assert.Contains("field == SqlProcurementField.OrderRef && original.Companion?.MatchesNative(native.Stage)!=true",gate);
        Assert.Contains("found.Select(o=>o.ProcurementId).Distinct().Count()!=found.Length",gate);
        var menu=ScopedStatusMenu();
        Assert.Contains("TryGetOpeningField(SqlProcurementField.Responsible, out var responsible)",menu);
        Assert.Contains("TryGetOpeningField(SqlProcurementField.InvoiceRef, out var bulkInvoices)",menu);
        Assert.Contains("TryGetOpeningField(SqlProcurementField.OrderRef, out var bulkOrders)",menu);
        Assert.Contains("TryGetOpeningField(SqlProcurementField.Note, out var bulkNotes)",menu);
        Assert.Contains("TryGetOpeningField(SqlProcurementField.Replacement, out var bulkReplacements)",menu);
        Assert.Contains("AddDirectTextActions(SqlProcurementField.Replacement,bulkReplacements,\"Замена\"",menu);
        Assert.Contains("\"Замена для выделенных…\",\"Очистить замену…\"",menu);
        Assert.Contains("Примечание останется без изменений.",menu);
        Assert.Contains("AddDirectTextActions(SqlProcurementField.Note,bulkNotes,\"Примечание закупки\"",menu);
        Assert.Contains("\"Примечание закупки для выделенных…\",\"Очистить примечание закупки…\"",menu);
        Assert.Contains("Замена останется без изменений.",menu);
        Assert.Contains("AddDirectTextActions(SqlProcurementField.OrderRef,bulkOrders,\"Номер заказа\"",menu);
        Assert.Contains("\"Номер заказа для выделенных…\",\"Очистить номер заказа…\"",menu);
        Assert.Contains("остальные этапы сохранятся.",menu);
        Assert.Contains("Этапы закупок не изменятся.",menu);
        Assert.Contains("if (!hasBulkInvoice) AddScopedBuyInvoiceAction(menu, selection);",menu);
        Assert.Contains("AddDirectTextActions(SqlProcurementField.Responsible,responsible,\"Ответственный\"",menu);
        Assert.Contains("\"Ответственный для выделенных…\",\"Снять ответственного…\"",menu);
        Assert.Contains("AddDirectTextActions(SqlProcurementField.InvoiceRef,bulkInvoices,\"Номер счёта\"",menu);
        Assert.Contains("\"Номер счёта для выделенных…\",\"Очистить номер счёта…\"",menu);
        var set=menu.IndexOf("MenuAction(menu, setAction",StringComparison.Ordinal);
        var clear=menu.IndexOf("MenuAction(menu, clearAction",StringComparison.Ordinal);
        Assert.True(set>=0 && clear>set);
        var setRoute=menu[set..clear];
        Assert.Contains("if (!IsCurrent(field, originals))",setRoute);
        Assert.Contains("affectedRows:originals.Length",setRoute);
        Assert.Contains("var multiline=field is SqlProcurementField.Note or SqlProcurementField.Replacement",setRoute);
        Assert.Contains("multiline:multiline",setRoute);
        Assert.Contains("var published=prompt.RawValue",setRoute);
        Assert.Contains("!string.IsNullOrWhiteSpace(prompt.Value) && prompt.RawValue!=published",setRoute);
        Assert.Contains("textLabel is not null && command.Intent.Changes.All(c=>c.Expected.Equals(c.Desired))",menu);
        Assert.Contains("Submit(field,originals,prompt.RawValue)",setRoute);
        var clearRoute=menu[clear..];
        Assert.Contains("if (!IsCurrent(field, originals))",clearRoute);
        Assert.Contains("MessageBoxResult.No)==MessageBoxResult.Yes",clearRoute);
        Assert.Contains("Submit(field,originals,\"\")",clearRoute);
        Assert.Contains("enabled:assigned>0",clearRoute);
        Assert.Contains("if (!IsCurrent(field, originals))",menu);
        Assert.Contains("TryGetScopedBulkField(selection, field, out var current) && originals.SequenceEqual(current)",menu);
        Assert.Contains("CreateOwnedSchema32Group(_scopedBuyNonce!",menu);
        Assert.Contains("originals.ToDictionary(o => o.PositionId, _ => input)",menu);
        Assert.Contains("SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent,command),basis,reviewedEdit:true,recoveryInput:recovery)",menu);
    }

    [Theory]
    [InlineData(SqlProcurementField.Responsible,"responsible","")]
    [InlineData(SqlProcurementField.Responsible,"responsible","  New responsible  ")]
    [InlineData(SqlProcurementField.InvoiceRef,"invoice_ref","")]
    [InlineData(SqlProcurementField.InvoiceRef,"invoice_ref","  INV-2026  ")]
    [InlineData(SqlProcurementField.Note,"note","")]
    [InlineData(SqlProcurementField.Note,"note","  New note\r\nЗаявка\nLine 3  ")]
    [InlineData(SqlProcurementField.Replacement,"replacement","")]
    [InlineData(SqlProcurementField.Replacement,"replacement","  Replacement\r\nAlternative  ")]
    public void DirectTextBulkGroupReceiptUndoRedoRestoresEachExactExistingValue(SqlProcurementField field,string column,string input)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var day=new DateTime(2026,12,24);
        SqlProcurementFieldOriginal Row(long id,string value)
        {
            var native=Original(epoch,id,null).Identity;
            typeof(SqlNoteWriteBaseline).GetField("<Form>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!
                .SetValue(native,SqlWriteValue.From("kp"));
            var owner=new SqlSectionIdentity(17,18,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
            return new(native,10000+id,field,SqlWriteValue.From(value),null,
                legalOwner:owner,legalOutOfKp:false);
        }
        var selected=field is SqlProcurementField.Note or SqlProcurementField.Replacement
            ? new[]{Row(1," Old note A\nline A\r\n tail A "),Row(3,"Old note B\r\nline B")}
            : new[]{Row(1," Old A "),Row(3,"Old B")};
        var peer=Row(2,"Independent");
        var command=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,selected,Guid.NewGuid(),session,
            selected.ToDictionary(o=>o.PositionId,_=>input),day,Guid.NewGuid());
        var changes=command.Intent.Changes;
        Assert.Equal(selected.Select(o=>o.ProcurementId),changes.Select(c=>c.Target.Id));
        Assert.DoesNotContain(changes,c=>c.Target.Id==peer.ProcurementId);
        Assert.All(changes,c=>{Assert.Equal(column,c.Target.Field);Assert.Equal(input.Trim(),c.Desired.Value);});
        Assert.DoesNotContain(changes,c=>c.Target.Field is "order_ref" or "stage" or "paid_date" or "source");
        if(field!=SqlProcurementField.Replacement)Assert.DoesNotContain(changes,c=>c.Target.Field=="replacement");
        else Assert.DoesNotContain(changes,c=>c.Target.Field=="note");
        SqlWriteExecutionResult Confirm(SqlWriteIntent intent)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))),alreadyRecorded:true);
        var receipt=Confirm(command.Intent);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),receipt,Guid.NewGuid()));
        var undo=command.CreateInverse(session,receipt,Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo.Intent),Guid.NewGuid());
        foreach(var step in new[]{command,undo,redo})Assert.NotNull(SqlWriteExecutor.Prepare(step.Intent,step));
        Assert.All(changes,c=>Assert.Equal(c.Expected,Assert.Single(undo.Intent.Changes,u=>u.Target==c.Target).Desired));
        Assert.Equal(changes,redo.Intent.Changes.ToArray());
        var independent=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,peer,Guid.NewGuid(),session,"Peer value",day);
        Assert.False(SqlWriteExecutor.Prepare(command.Intent,command).DomainScope.ConflictsWith(
            SqlWriteExecutor.Prepare(independent.Intent,independent).DomainScope));
        var tooLong=new string('x',field is SqlProcurementField.Note or SqlProcurementField.Replacement?SqlWriteBinaryCodec.MaxTextLength+1:129);
        Assert.Throws<ArgumentException>(()=>SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,selected,Guid.NewGuid(),session,
            selected.ToDictionary(o=>o.PositionId,_=>tooLong),day,Guid.NewGuid()));
    }

    [Theory]
    [InlineData("  ORD-2026  ","plan","paid","ordered","paid")]
    [InlineData("  ORD-2026  ","skip","shop_work","ordered","shop_work")]
    [InlineData("  ORD-2026  ","","ordered","ordered","ordered")]
    [InlineData("","plan","paid","plan","paid")]
    [InlineData("","skip","shop_work","skip","shop_work")]
    public void DirectOrderRefGroupUsesSameNativeStageRuleAndOwnExactInverse(
        string input,string firstStage,string secondStage,string afterFirst,string afterSecond)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var day=new DateTime(2026,12,24);
        SqlProcurementFieldOriginal Row(long id,string value,string stage)
        {
            var native=Original(epoch,id,null).Identity;
            typeof(SqlNoteWriteBaseline).GetField("<Form>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!
                .SetValue(native,SqlWriteValue.From("kp"));
            var owner=new SqlSectionIdentity(17,18,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
            return new(native,10000+id,SqlProcurementField.OrderRef,SqlWriteValue.From(value),SqlWriteValue.From(stage),
                legalOwner:owner,legalOutOfKp:false);
        }
        var selected=new[]{Row(1," Old ORD A ",firstStage),Row(3,"Old ORD B",secondStage)};
        var peer=Row(2,"Independent order","invoice");
        var command=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,selected,Guid.NewGuid(),session,
            selected.ToDictionary(o=>o.PositionId,_=>input),day,Guid.NewGuid());
        var changes=command.Intent.Changes;
        Assert.Equal(4,changes.Count);Assert.DoesNotContain(changes,c=>c.Target.Id==peer.ProcurementId);
        Assert.Equal(selected.Select(o=>o.ProcurementId),changes.Select(c=>c.Target.Id).Distinct());
        for(var i=0;i<selected.Length;i++)
        {
            var row=selected[i];var set=changes.Single(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,row.ProcurementId,"order_ref"));
            var stage=changes.Single(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,row.ProcurementId,"stage"));
            Assert.Equal(row.Value,set.Expected);Assert.Equal(input.Trim(),set.Desired.Value);
            Assert.Equal(row.Companion,stage.Expected);Assert.Equal(i==0?afterFirst:afterSecond,stage.Desired.Value);
        }
        SqlWriteExecutionResult Confirm(SqlWriteIntent intent)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var receipt=Confirm(command.Intent);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),receipt,Guid.NewGuid()));
        var undo=command.CreateInverse(session,receipt,Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo.Intent),Guid.NewGuid());
        foreach(var step in new[]{command,undo,redo})Assert.NotNull(SqlWriteExecutor.Prepare(step.Intent,step));
        Assert.All(changes,c=>Assert.Equal(c.Expected,Assert.Single(undo.Intent.Changes,u=>u.Target==c.Target).Desired));
        Assert.Equal(changes,redo.Intent.Changes.ToArray());
        var independent=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,peer,Guid.NewGuid(),session,"Peer value",day);
        Assert.False(SqlWriteExecutor.Prepare(command.Intent,command).DomainScope.ConflictsWith(
            SqlWriteExecutor.Prepare(independent.Intent,independent).DomainScope));
        Assert.Throws<ArgumentException>(()=>SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,selected,
            Guid.NewGuid(),session,selected.ToDictionary(o=>o.PositionId,_=>new string('x',129)),day,Guid.NewGuid()));
    }

    private static string ScopedStatusMenu()
    {
        var app = AppResourceSource.AppDirectory();
        var source = File.ReadAllText(Path.Combine(app, "ProcurementPane.Navigation.cs"));
        return source[source.IndexOf("private bool PopulateScopedBulkStatusMenu(", StringComparison.Ordinal)..
            source.IndexOf("private void ProcurementStatusMenu_Click(", StringComparison.Ordinal)];
    }

    private static SqlProcurementFieldOriginal Original(Guid epoch, long id, DateTime? day)
    {
        var identity = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(identity, value);
        Set(nameof(identity.Schema32Fixture), true);
        Set(nameof(identity.ProtocolEpoch), epoch);
        Set(nameof(identity.PositionId), id);
        Set(nameof(identity.ContractId), 17L);
        Set(nameof(identity.ObjectId), 18L);
        Set(nameof(identity.SystemId), 19L);
        foreach (var column in new[] { nameof(identity.Name), nameof(identity.Unit), nameof(identity.Form), nameof(identity.CatalogId) })
            Set(column, SqlWriteValue.From(null));
        return new(identity, 10_000 + id, SqlProcurementField.DueDate, SqlWriteValue.From(day), null);
    }
}
