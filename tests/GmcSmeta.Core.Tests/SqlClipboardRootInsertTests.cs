using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlClipboardRootInsertTests
{
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly CopiedRow Source = new("Ряд ", "м2", 2.25m, 41m, null, "прим.\n", "{\"qty\":\"1+1.25\"}", null)
        { WorkPrice = 19m };

    private static SqlRootPositionInsertCommand.Original Section(int childOrder = 1, bool protectedIds = true)
    {
        var owner = new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var zero = SqlWriteValue.From(0d);
        return new(owner,3,"Раздел","КП",zero,zero,zero,Members:
            [new(11,null,0,null,false),new(12,11,childOrder,null,false),new(13,null,childOrder+1,null,false)],
            RequiresProtectedIdentity:protectedIds);
    }

    [Fact]
    public void CopiedRootUsesOriginalOrderAndExactPayloadThroughUndoAndNewRedo()
    {
        var section = Section();
        var operation = Guid.NewGuid();
        var forward = SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(Nonce,section,Source,23,11,operation,Session);
        Assert.True(forward.IsClipboardInsert);
        Assert.DoesNotContain(forward.Intent.Changes,c=>c.Target.Id==12 && c.Target.Field=="order");
        var moved = Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(13L,moved.Target.Id);
        Assert.True(moved.Expected.MatchesNative(2));
        Assert.True(moved.Desired.MatchesNative(3));
        foreach (var (field,value) in new (string,object?)[] { ("clipboard_name",Source.Name),
            ("clipboard_unit",Source.Unit),("clipboard_note",Source.Note),("clipboard_formulas",Source.Formulas),
            ("clipboard_price",41d),("clipboard_purchase",null),("clipboard_qty",2.25d),("clipboard_work_price",19d) })
            Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field==field && e.Expected.MatchesNative(value));
        var zeroPurchase = SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(Nonce,section,Source with {PurchasePrice=0m},23,11,operation,Session);
        Assert.NotEqual(forward.Intent.RequestFingerprint,zeroPurchase.Intent.RequestFingerprint);
        Assert.NotEmpty(SqlWriteExecutor.Prepare(forward.Intent,forward).DomainScope.Requests);
        Assert.Throws<InvalidOperationException>(()=>forward.Apply(null!,null!,forward.Intent));
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand command,byte[]? ids = null) =>
            new(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                { GeneratedIdentity=ids });
        var receipt = Confirm(forward,SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[49]));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(Session,receipt,Guid.NewGuid(),23));
        var undo = forward.CreateUndo(Session,receipt,Guid.NewGuid(),49);
        Assert.True(undo.RemovesRoot && undo.IsClipboardInsert);
        var old = Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(moved.Desired,old.Expected);
        Assert.Equal(moved.Expected,old.Desired);
        Assert.True(forward.CreateUndo(Session,Confirm(forward),Guid.NewGuid(),49).IsClipboardInsert);
        var redo = undo.CreateRedo(Session,Confirm(undo),Guid.NewGuid());
        Assert.True(redo.IsClipboardInsert && !redo.RemovesRoot);
        Assert.NotEqual(forward.Intent.OperationId,redo.Intent.OperationId);
    }

    [Fact]
    public void TheActualClipboardUsesTheCopySqlAndProtectedRootHistory()
    {
        var ui=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("expectedClipboardSequence!=ClipboardMenuMetadata.Sequence",ui);
        Assert.Contains("await PasteScopedClipboardRootAsync(clipboardAnchor,ClipboardRows[0]);",ui);
        var hotkey=AppResourceSource.ReadSource("EstimateView.Undo.cs");
        Assert.Contains("? CanStartScopedClipboardRoot(anchor) : CanPasteScopedNumber(anchor",hotkey);
        var route=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",route);
        var copy=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerPaste.cs");
        var start=copy.IndexOf("internal static long InsertCopiedRootInScopedTransaction",StringComparison.Ordinal);
        var end=copy.IndexOf("// Copy and TSV both explicitly insert these values.",start,StringComparison.Ordinal);
        Assert.Contains("WriteCopiedRowsAt(conn, tx, systemId, insertAt, [row])",copy[start..end]);
        Assert.DoesNotContain("LockRevision",copy[start..end]);
        var root=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.cs");
        var journal=root.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.Contains("? ApplyClipboardRoot(conn,tx,intent,copy)",root[..journal]);
        Assert.Contains("if(ReadCreatedId(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(intent)",root[journal..]);
        var terminal=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.cs");
        foreach (var (column,parameter) in new[] { ("qty","Qty"),("price","Price"),("purchase_price","Purchase"),("work_price","Work") })
        {
            Assert.Contains($"CONVERT(binary(8),p.{column})",terminal);
            Assert.Contains($"CONVERT(binary(8),@copy{parameter})",terminal);
        }
        Assert.Contains("SqlServerDatabase.PlainInsertedPositionDefaultsSql",terminal);
    }

    [Fact]
    public void CopyRefusesComponentsNonDenseLayoutAndUnprotectedIdentityWithoutSql()
    {
        Assert.Throws<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(
            Nonce,Section(),Source with { Children=[new("дочь","шт",1m,"")] },23,11,Guid.NewGuid(),Session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(
            Nonce,Section(2),Source,23,11,Guid.NewGuid(),Session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(
            Nonce,Section(protectedIds:false),Source,23,11,Guid.NewGuid(),Session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(
            Nonce,Section(),Source,23,12,Guid.NewGuid(),Session));
    }
}
