namespace GmcSmeta.Core.Tests;

public sealed class SqlActQuantityUndoRedoSourceTests
{
    private static string Read(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", path));
    }

    [Fact]
    public void QuantityFormulaUndoRedoRebuildsExactInverseAndOwnHistory()
    {
        var quantity = Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("if(IsStructural) throw new InvalidOperationException(", quantity);
        Assert.Contains("Quantity=applied[row.Target].After,", quantity);
        Assert.Contains("Formula=original.FullFormulaScope", quantity);
        Assert.Contains("(string)applied[row.FormulaTarget].After.Value!", quantity);
        Assert.Contains("HistoricalPrice=applied.TryGetValue(row.HistoricalPriceTarget,out var price)", quantity);
        Assert.Contains("HistoricalWorkPrice=applied.TryGetValue(row.HistoricalWorkTarget,out var work)", quantity);
        Assert.Contains("PositionalSmr=original.PositionalSmr is null ? null :", quantity);
        Assert.Contains("applied[original.SmrTarget].After,", quantity);
        Assert.Contains("ExtraLines=original.FullFormulaScope ? ExpectedExtras(original,extraPlan) : null,", quantity);
        Assert.Contains("LinkedExtraEvidence=ExpectedExtraEvidence(original,extraPlan)", quantity);
        Assert.Contains("Charges=fullRest.Charges.Select(c=>c.Advance(", quantity);
        Assert.Contains("applied[SqlActChargeCommand.Target(c)].After)).ToArray()", quantity);
        Assert.Contains("var inverse=SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind);", quantity);
        Assert.Contains("var advanced=Dependencies(next).Where(e=>e.Target.Field is \"quantity_fixed_extras\" or \"quantity_linked_extra_evidence\");", quantity);
        Assert.Contains("inverse.Expectations.Where(e=>e.Target.Field is not (\"quantity_fixed_extras\" or \"quantity_linked_extra_evidence\"))", quantity);
        Assert.Contains("yield return new(row.Target,prior.Quantity,row.Quantity);", quantity);
        Assert.Contains("yield return new(row.FormulaTarget,SqlWriteValue.From(prior.Formula),SqlWriteValue.From(row.Formula));", quantity);
        Assert.Contains("yield return new(row.HistoricalPriceTarget,SqlWriteValue.From(prior.HistoricalPrice),SqlWriteValue.From(row.HistoricalPrice));", quantity);
        Assert.Contains("yield return new(row.HistoricalWorkTarget,SqlWriteValue.From(prior.HistoricalWorkPrice),SqlWriteValue.From(row.HistoricalWorkPrice));", quantity);
        Assert.Contains("changes=changes.Append(new(before.SmrTarget,before.PositionalSmr,", quantity);
        Assert.Contains("after.PositionalSmr ?? throw new InvalidDataException(", quantity);
        Assert.Contains("!current.OtherLines.SequenceEqual(original.OtherLines)", quantity);
        Assert.Contains("!current.FixedExtras.SequenceEqual(original.FixedExtras)", quantity);
        Assert.Contains("SqlActSignatureCommand.Digest(current.LinkedExtraEvidence)!=SqlActSignatureCommand.Digest(original.LinkedExtraEvidence)", quantity);
        Assert.Contains("!Equals(current.PositionalSmr,original.PositionalSmr)", quantity);
        Assert.Contains("!after.FixedExtras.SequenceEqual(ExpectedExtras(current,extraPlan)) ||", quantity);
        Assert.Contains("after.Rows.Any(row=>!row.SameNative(expectedRows[row.PositionId]))", quantity);
        Assert.Contains("extraPlan.RequireAfter(after.LinkedExtraEvidence??throw new InvalidDataException(", quantity);
        // A native FLOAT volume keeps its exact bits; only the legacy next
        // input uses the six-decimal conversion.
        Assert.Contains("internal static decimal NativeAmount(SqlWriteValue value)", quantity);
        Assert.Contains("BitConverter.DoubleToInt64Bits", quantity);

        var undo = Read("GmcSmeta.Core/Db/SqlWriteUndoStep.cs");
        Assert.Contains("receipt.Changes.Select(c => new SqlWriteChange(c.Target, c.After, c.Before)),", undo);
        Assert.Contains("The confirmed receipt already holds exact before/after values and", undo);
        Assert.Contains("Retain only the non-written originals from the intent.", undo);

        var scoped = Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("SqlActQuantityCommand quantity => PrepareInverse(quantity.CreateInverse(_scopedSession,step.Result,operation)),", scoped);
        Assert.Contains("redo ? \"Повтор своей правки\" : \"Отмена своей правки\",redo ? 1 : -1,step);", scoped);
        Assert.Contains("if(step.Command.Intent.ProtocolEpoch!=cursor.ProtocolEpoch ||", scoped);
        Assert.Contains("!SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result))", scoped);
        Assert.Contains("-1 => source is not null && _scopedUndo.Count!=0 && ReferenceEquals(_scopedUndo[^1],source),", scoped);
        Assert.Contains("1 => source is not null && _scopedRedo.Count!=0 && ReferenceEquals(_scopedRedo[^1],source),", scoped);
        Assert.Contains("if(pending.Direction<0) _scopedUndo.RemoveAt(_scopedUndo.Count-1);", scoped);
        Assert.Contains("else if(pending.Direction>0) _scopedRedo.RemoveAt(_scopedRedo.Count-1);", scoped);
        Assert.Contains("_scopedRedo.Clear();", scoped);
        Assert.Contains("var history=pending.Direction<0 ? _scopedRedo : _scopedUndo;", scoped);
        Assert.Contains("history.Add(new(pending.Command,result));", scoped);
    }
}
