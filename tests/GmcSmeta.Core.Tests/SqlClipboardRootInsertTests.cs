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
    public void CrossSectionDuplicateBindsSourceFamiliesAndWritesOnlyTheLastChosenSection()
    {
        var owner=Section();
        var target=owner with { Members=[..owner.Members!,new(15,null,3,null,false)] };
        var foreign=target with { SystemId=9, Name="Другой раздел",
            Members=[new(21,null,0,null,false),new(22,21,1,null,false),new(23,null,2,null,false)] };
        var sections=new Dictionary<long,SqlRootPositionInsertCommand.Original> { [3]=target,[9]=foreign };
        SqlRootPositionInsertCommand.ClipboardDuplicateRoot[] roots=[new(21,9),new(23,9),new(13,3)];
        CopiedRow[] unproved=[Source with { Children=[new("Деталь","м",1m,"")] },Source,Source];
        var rows=unproved.Select(r=>r with {Formulas=""}).ToArray();
        var displayed=new[] {(21,22)}.ToLookup(x=>x.Item1,x=>x.Item2);
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(target,sections,unproved,roots,13,displayed));
        Assert.True(SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(target,sections,rows,roots,13,displayed));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(target,sections,rows,roots,23,displayed));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(target,sections,rows,roots,13,
            new[] {(21,12)}.ToLookup(x=>x.Item1,x=>x.Item2)));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(target,sections,[rows[1],rows[1],rows[2]],roots,13));
        sections[9]=foreign with { Members=[..foreign.Members!,new(24,22,3,null,false)] };
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(target,sections,rows,roots,13,displayed));
        sections[9]=foreign;
        var forward=SqlRootPositionInsertCommand.CreateOwnedClipboardCrossSectionDuplicate(Nonce,target,sections,rows,roots,
            [23,29,25,26],13,Guid.NewGuid(),Session);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Id==22 && e.Target.Field=="clipboard_source_parent" && e.Expected.MatchesNative(21L));
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Id==23 && e.Target.Field=="clipboard_source_ordinal" && e.Expected.MatchesNative(1));
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1" && e.Expected.MatchesNative(0));
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.System,9,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            SqlWriteExecutor.Prepare(forward.Intent,forward).DomainScope.Requests);
        var order=Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(15L,order.Target.Id); Assert.True(order.Desired.MatchesNative(7));
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand c,byte[]? ids)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) { GeneratedIdentity=ids });
        var receipt=Confirm(forward,SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[81,75,43,38]));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(Session,receipt,Guid.NewGuid(),75));
        var undo=forward.CreateUndo(Session,receipt,Guid.NewGuid(),81);
        Assert.DoesNotContain(undo.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_source_",StringComparison.Ordinal));
        Assert.Equal(order.Expected,Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order").Desired);
        Assert.False(undo.CreateRedo(Session,Confirm(undo,null),Guid.NewGuid()).RemovesRoot);
    }

    [Fact]
    public void CrossSectionDuplicateStillSupportsOnlyPlainRowsAndDoesNotInventNestedHierarchy()
    {
        var target=Section();
        var foreign=target with { SystemId=9, Members=[new(21,null,0,null,false)] };
        var sections=new Dictionary<long,SqlRootPositionInsertCommand.Original> { [3]=target,[9]=foreign };
        SqlRootPositionInsertCommand.ClipboardDuplicateRoot[] roots=[new(21,9),new(13,3)];
        var literal=Source with {Formulas=""};
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(target,sections,[Source,Source],roots,13));
        var forward=SqlRootPositionInsertCommand.CreateOwnedClipboardCrossSectionDuplicate(Nonce,target,sections,[literal,literal],roots,
            [23,23],13,Guid.NewGuid(),Session);
        Assert.True(forward.IsClipboardInsert);
        Assert.DoesNotContain(forward.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_parent_ordinal",StringComparison.Ordinal));
        var legacy=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerPositions.cs");
        Assert.Contains("if (ordered.Count != positions.Count)",legacy);
        var legacyInsert=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerPositions.Insert.cs");
        Assert.Contains("positions[parentRow].Parent is not null",legacyInsert);
        var forest=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Batch.cs");
        Assert.True(forest.IndexOf("RequireClipboardSourceFamilies(conn,tx)",StringComparison.Ordinal) <
            forest.IndexOf("ids=SqlServerDatabase.InsertCopiedRootsInScopedTransaction",StringComparison.Ordinal));
        var ui=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        Assert.Contains("duplicateCrossRoots:crossRoots",ui);
        Assert.Contains("CreateOwnedClipboardCrossSectionDuplicate(nonce,section,originals,bundle,duplicateCrossRoots",ui);
    }

    [Fact]
    public void PasteForestUnderOrdinaryDestinationBindsDistinctParentsAndWholeAtomicUndo()
    {
        CopiedRow Family(string name)=>Source with {Name=name,Children=[new("Общая деталь","м",1m,"")]};
        CopiedRow[] unproved=[Family("Первая"),Source,Family("Третья")];
        var rows=unproved.Select(r=>r with {Formulas=""}).ToArray();
        var owner=Section();
        var section=owner with {Members=[..owner.Members!,new(15,null,3,null,false)]};
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamiliesTarget(section,unproved,13));
        Assert.True(SqlRootPositionInsertCommand.SupportsClipboardFamiliesTarget(section,rows,13));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamiliesTarget(section,rows,12));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.CreateOwnedPastedClipboardFamilies(
            Nonce,section,rows,[23,29,30,31],13,Guid.NewGuid(),Session));
        var forward=SqlRootPositionInsertCommand.CreateOwnedPastedClipboardFamilies(Nonce,section,rows,
            [23,29,30,31,29],13,Guid.NewGuid(),Session);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1" && e.Expected.MatchesNative(0));
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_4" && e.Expected.MatchesNative(3));
        var move=Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(15L,move.Target.Id); Assert.True(move.Expected.MatchesNative(3)); Assert.True(move.Desired.MatchesNative(8));
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand c,byte[]? ids)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) { GeneratedIdentity=ids });
        var receipt=Confirm(forward,SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[83,61,88,31,18]));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(Session,receipt,Guid.NewGuid(),31));
        var undo=forward.CreateUndo(Session,receipt,Guid.NewGuid(),83);
        Assert.Equal(move.Expected,Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order").Desired);
        Assert.False(undo.CreateRedo(Session,Confirm(undo,null),Guid.NewGuid()).RemovesRoot);
    }

    [Fact]
    public void CompleteDuplicateGraphIncludesPlainRootsAndBindsEachChildToItsOwnParentOrdinal()
    {
        var section=Section() with {Members=[new(11,null,0,null,false),new(12,11,1,null,false),
            new(13,null,2,null,false),new(14,null,3,null,false),new(15,14,4,null,false),new(16,null,5,null,false)]};
        CopiedRow Family(string name)=>Source with {Name=name,Children=[new("Общая деталь","м",1m,"")]};
        CopiedRow[] unproved=[Family("Первая"),Source,Family("Третья")];
        var rows=unproved.Select(r=>r with {Formulas=""}).ToArray();
        int[] roots=[11,13,14];
        var displayed=new[] {(11,12),(14,15)}.ToLookup(x=>x.Item1,x=>x.Item2);
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,unproved,roots,14,displayed));
        Assert.True(SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,rows,roots,14,displayed));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,rows,roots,13,displayed));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,rows,[11,14,13],13,displayed));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,rows,roots,14,
            new[] {(11,15),(14,12)}.ToLookup(x=>x.Item1,x=>x.Item2)));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,[rows[0],rows[1],rows[1]],roots,14,displayed));
        var flattened=SqlRootPositionInsertCommand.FlattenClipboardGraph(rows);
        Assert.Equal(new[]{"Первая","Общая деталь",Source.Name,"Третья","Общая деталь"},flattened.Select(r=>r.Name));
        var forward=SqlRootPositionInsertCommand.CreateOwnedClipboardDuplicateFamilies(Nonce,section,rows,roots,
            [23,29,30,31,29],14,Guid.NewGuid(),Session);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1" && e.Expected.MatchesNative(0));
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_4" && e.Expected.MatchesNative(3));
        Assert.DoesNotContain(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_2");
        var move=Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(16L,move.Target.Id); Assert.True(move.Expected.MatchesNative(5)); Assert.True(move.Desired.MatchesNative(10));
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand c,byte[]? ids)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) { GeneratedIdentity=ids });
        var receipt=Confirm(forward,SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[83,61,88,31,18]));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(Session,receipt,Guid.NewGuid(),31));
        var undo=forward.CreateUndo(Session,receipt,Guid.NewGuid(),83);
        Assert.Equal(move.Expected,Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order").Desired);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_4" && e.Expected.MatchesNative(3));
        Assert.False(undo.CreateRedo(Session,Confirm(undo,null),Guid.NewGuid()).RemovesRoot);
    }

    [Fact]
    public void FamilyTargetUsesActualSectionAndCopyBudgetRatherThanOneSqlParameterChunk()
    {
        var row=Source with {Children=Enumerable.Range(1,150).Select(i=>new CopiedChild("Компонент "+i,"м",1m,"")).ToArray()};
        Assert.True(SqlRootPositionInsertCommand.SupportsClipboardFamilyTarget(Section(),row,13));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamilyTarget(Section(),row,12));
    }

    [Fact]
    public void FamilyPastesAfterDifferentAnchorWithOneExactOrderedReceiptAndInverse()
    {
        var row=Source with { Children=[new("Деталь","м",3m,"заметка")] };
        var section=Section() with { Members=[..Section().Members!,new(15,null,3,null,false)] };
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamily(section,row,13));
        Assert.True(SqlRootPositionInsertCommand.SupportsClipboardFamilyTarget(section,row,13));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamilyTarget(section,row,12));
        var forward=SqlRootPositionInsertCommand.CreateOwnedPastedClipboardFamily(Nonce,section,row,[23,29],13,Guid.NewGuid(),Session);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="root_creation_after" && e.Expected.MatchesNative(13L));
        var move=Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(15L,move.Target.Id); Assert.True(move.Expected.MatchesNative(3)); Assert.True(move.Desired.MatchesNative(5));
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand c,byte[]? ids)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) { GeneratedIdentity=ids });
        var receipt=Confirm(forward,SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[82L,65L]));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(Session,receipt,Guid.NewGuid(),65L));
        var undo=forward.CreateUndo(Session,receipt,Guid.NewGuid(),82L);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1");
        Assert.Equal(move.Expected,Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order").Desired);
        Assert.False(undo.CreateRedo(Session,Confirm(undo,null),Guid.NewGuid()).RemovesRoot);
    }

    [Fact]
    public void CompleteDuplicateFamilyUsesExactChildOrderAndNormalizesOnlyLegacyChildFields()
    {
        var row=Source with { Children=[new("Деталь","м",3m,"изменение")] };
        var section=Section();
        Assert.True(SqlRootPositionInsertCommand.SupportsClipboardFamily(section,row,11,[12]));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamily(section,row,11,[]));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamily(section,row,11,[13]));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamily(section,row,13,[12]));
        Assert.False(SqlRootPositionInsertCommand.SupportsClipboardFamily(section,row with {Children=[row.Children![0],row.Children[0]]},11,[12]));
        var child=SqlRootPositionInsertCommand.FlattenClipboardFamily(row)[1];
        Assert.Equal(0m,child.Price); Assert.Null(child.PurchasePrice); Assert.Null(child.WorkPrice); Assert.Equal("",child.Formulas);
        var forward=SqlRootPositionInsertCommand.CreateOwnedClipboardFamily(Nonce,section,row,[23,29],11,Guid.NewGuid(),Session);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1" && e.Expected.MatchesNative(0));
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="clipboard_note_1" && e.Expected.MatchesNative("изменение"));
        var moved=Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(13L,moved.Target.Id);
        Assert.True(moved.Expected.MatchesNative(2)); Assert.True(moved.Desired.MatchesNative(4));
        var receipt=new SqlWriteReceipt(forward.Intent,forward.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            { GeneratedIdentity=SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[81L,32L]) };
        var undo=forward.CreateUndo(Session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid(),81);
        Assert.True(undo.RemovesRoot);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1");
    }

    [Fact]
    public void FamilyWritesAreReachableFromDuplicateOrStampedPasteAndRejectForeignIncomingReferences()
    {
        var ui=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        Assert.Contains("duplicateSelectionCurrent is not null && bundle is null && row.Children is {Count:>0}",ui);
        Assert.Contains("pastedFamily is null || IsCurrentClipboardFamily(pastedFamily)",ui);
        Assert.Contains("CreateOwnedPastedClipboardFamilies(nonce,section,roots,catalog,anchorId",ui);
        var clipboard=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("EstimateClipboardProjection.ClassifyFamilies(ordered.Select((root,i)=>",clipboard);
        Assert.Contains("family.Token!=clipboardToken || !IsCurrentClipboardFamily(family)",clipboard);
        Assert.Contains("stamp.Sequence==ClipboardMenuMetadata.Sequence",clipboard);
        Assert.Contains("stamp.Rows.SequenceEqual(ClipboardRows,ReferenceEqualityComparer.Instance)",clipboard);
        Assert.Contains("pastedFamily:family",clipboard);
        Assert.Contains("SupportsClipboardFamily(familySection,picked[0],root.Id,displayedChildren)",ui);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Batch.cs");
        Assert.Contains("p.parent_id=e.parent_id",sql);
        Assert.Contains("#gmc_owned_clipboard_undo",sql);
        // A local #table created through a parameterized SqlCommand vanishes
        // at sp_executesql return (the later SqlBulkCopy then fails with 208).
        // Keep this actual family Undo setup command parameterless before the DML.
        const string stage="using(var stage=new SqlCommand(\"CREATE TABLE #gmc_owned_clipboard_undo (id bigint PRIMARY KEY,parent_id bigint NULL);\",conn,tx))";
        var create=sql.IndexOf(stage,StringComparison.Ordinal);
        var scopedDelete=sql.IndexOf("using var cmd=BatchCommand(conn,tx,intent.OperationId,targetSystem);",create,StringComparison.Ordinal);
        var bulk=sql.IndexOf("bulk.DestinationTableName=\"#gmc_owned_clipboard_undo\";",create,StringComparison.Ordinal);
        Assert.True(create>=0&&scopedDelete>create&&bulk>scopedDelete);
        var setup=sql[create..scopedDelete];
        Assert.Contains("stage.ExecuteNonQuery();",setup);
        Assert.DoesNotContain("Parameters",setup);
        Assert.DoesNotContain("cmd.CommandText=\"CREATE TABLE #gmc_owned_clipboard_undo",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM own k WHERE k.id=q.id AND k.parent_id=e.id)",sql);
        Assert.Contains("q.stage_src=e.id",sql);
        Assert.Contains("Incomplete clipboard family removal",sql);
        Assert.Contains("ExpectedClipboardParent(ids,i)",sql);
        Assert.Contains("RequireInsertedTree(conn,tx,ids,ct)",sql);
    }

    [Fact]
    public void BatchBindsOrdinalsAndAllCellsIncludingRepeatedCatalogAndOwnInverse()
    {
        var section=Section(); var operation=Guid.NewGuid();
        var literal=Source with {Formulas=""};
        var rows=new[]{ literal, literal with {Price=0,PurchasePrice=0} };
        SqlRootPositionInsertCommand Make(params CopiedRow[] ordered) =>
            SqlRootPositionInsertCommand.CreateOwnedClipboardBatch(Nonce,section,ordered,[23,23],11,operation,Session);
        var forward=Make(rows);
        Assert.True(forward.IsClipboardInsert);
        Assert.NotEmpty(SqlWriteExecutor.Prepare(forward.Intent,forward).DomainScope.Requests);
        Assert.NotEqual(forward.Intent.RequestFingerprint,Make(rows.Reverse().ToArray()).Intent.RequestFingerprint);
        var moved=Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.True(moved.Expected.MatchesNative(2)); Assert.True(moved.Desired.MatchesNative(4));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(Source,Source));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(literal,literal with { Children=[new("child","m",1,"")] }));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.CreateOwnedClipboardBatch(
            Nonce,section,rows,[23],11,operation,Session));
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand c,byte[]? ids)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) { GeneratedIdentity=ids });
        var receipt=Confirm(forward,SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[91,17]));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(Session,receipt,Guid.NewGuid(),17));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(Session,Confirm(forward,
            SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[91])),Guid.NewGuid(),91));
        var undo=forward.CreateUndo(Session,receipt,Guid.NewGuid(),91);
        var back=Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(moved.Desired,back.Expected); Assert.Equal(moved.Expected,back.Desired);
        Assert.NotEqual(forward.Intent.OperationId,undo.CreateRedo(Session,Confirm(undo,null),Guid.NewGuid()).Intent.OperationId);
    }

    [Fact]
    public void RealPasteEntryUsesOneJournalForTheBatch()
    {
        var ui=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("var bundle=ClipboardRows.ToArray();",ui);
        Assert.Contains("bundle,expectedClipboardSequence)",ui);
        var route=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        Assert.Contains("CreateOwnedClipboardBatch(nonce,section,bundle,catalog,anchorId",route);
        Assert.Contains("sequence==ClipboardMenuMetadata.Sequence",route);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Batch.cs");
        Assert.Contains("ReadBatchCreated(conn,tx,reverse!.ConfirmedIdentity,null,true",sql);
        Assert.Contains("ReadBatchRemoved(conn,tx,redo.ConfirmedIdentity",sql);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",sql);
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
    public void DuplicateAfterLastChosenRootMovesOnlyTailAndUndoRestoresIt()
    {
        var section=Section();
        var later=new SqlSectionOrderOriginal.Entry(14,null,3,null,false);
        section=section with {Members=[..section.Members!,later]};
        var literal=Source with {Formulas=""};
        var forward=SqlRootPositionInsertCommand.CreateOwnedClipboardBatch(Nonce,section,[literal,literal with {Price=3}],
            [23,23],13,Guid.NewGuid(),Session);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="root_creation_after" && e.Expected.MatchesNative(13L));
        var order=Assert.Single(forward.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(14L,order.Target.Id);
        Assert.True(order.Expected.MatchesNative(3)); Assert.True(order.Desired.MatchesNative(5));
        var receipt=new SqlWriteReceipt(forward.Intent,forward.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            { GeneratedIdentity=SqlWriteGeneratedIds.Encode(forward.Intent,Nonce,[82,51]) };
        var undo=forward.CreateUndo(Session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid(),82);
        var reversal=Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order");
        Assert.Equal(order.Desired,reversal.Expected); Assert.Equal(order.Expected,reversal.Desired);
    }

    [Fact]
    public void InternalPasteAndDuplicatePreparePassiveRowsBeforeCatalogRead()
    {
        var route=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs").Split("private async Task InsertScopedClipboardRootAsync")[1];
        var worker=route.IndexOf("await Task.Run",StringComparison.Ordinal);
        var prepared=route.IndexOf("display.Prepare(roots, anchor.Id)",StringComparison.Ordinal);
        var paint=route.IndexOf("display.Begin()",StringComparison.Ordinal);
        var read=route.IndexOf("CaptureClipboardCatalogAsync",StringComparison.Ordinal);
        Assert.True(worker>=0 && prepared>worker && paint>prepared && read>paint);
        var shared=AppResourceSource.ReadSource("EstimateView.BulkInsertPreview.cs");
        Assert.Contains("_nextPendingInsertId != firstId",shared);
        Assert.Contains("BuildValidatedBulkInsertRows(header, roots, ref nextId, nativeAmounts: true)",shared);
        var build = shared.Split("internal static List<EditableEstimateRow> BuildValidatedBulkInsertRows(")[1]
            .Split("ScopedPasteDisplay(")[0];
        Assert.Contains("var drafts = new List<EditableEstimateRow>(rows.Count);", build);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission, cellOutcome: outcome => result = outcome",route);
        Assert.Contains("finally { display.Settle(result); }",route);
        Assert.DoesNotContain("_bulkInsertPreview =",route);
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
    public void FormulaDuplicatePinsLiveNativeDonorOnBothSidesOfTheExistingBulkWrite()
    {
        var route=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        Assert.Contains("CaptureFormulaSource(source,shape)?.Invoke(root,picked[0])",route);
        Assert.Contains("duplicateFormula:formula",route);
        Assert.Contains("var proof=duplicateFormula",route);
        Assert.Contains("NeedsNativeFamilyProof(picked)",route);
        Assert.Contains("!picked.All(SqlRootPositionInsertCommand.HasMaterialClipboardRootShape)",route);
        Assert.Contains("proof.Select(p=>p.Verify(nonce,section.Identity,bindPlainFamily:true))",route);
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.CrossSection.cs");
        Assert.Contains("RequireBatchRowValues(conn,tx,Intent.OperationId,ids,null,true",source);
        Assert.Contains("ExpectedClipboardParent(ids,i,first)",source);
        Assert.Contains("members[^1].Order!=insertionOrder-1",source);
        Assert.Contains("donors:members",source);
        Assert.Contains("capture(ordered[i],picked[i])",route);
        Assert.Contains("return (last,picked,roots,null,proofs)",route);
        Assert.Contains("liveDuplicate:proof is not null",route);
        var bulk=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Batch.cs");
        var gate=bulk.IndexOf("RequireClipboardSourceFamilies(conn,tx);",StringComparison.Ordinal);
        var write=bulk.IndexOf("ids=SqlServerDatabase.InsertCopiedRootsInScopedTransaction",StringComparison.Ordinal);
        var terminal=bulk.IndexOf("RequireClipboardSourceFamilies(conn,tx);",write,StringComparison.Ordinal);
        Assert.True(gate>=0 && write>gate && terminal>write);
        Assert.Contains("pin?\"WITH(UPDLOCK,HOLDLOCK)",bulk);
        Assert.Contains("family?FamilyPositionMatchesSql:BatchPositionMatchesSql",bulk);
        Assert.Contains("donors?[i].Order??(insertionOrder+i)",bulk);
        Assert.Contains("donorSystem:source.Section.SystemId,sectionOrder:source.SectionOrder",source);
        Assert.Contains("BatchCommand(conn,tx,operation,donorSystem)",bulk);
        Assert.Contains("s.contract_id=@contract AND s.stage_sys_src IS NULL AND s.[order]=@sectionOrder",bulk);
        Assert.Contains("s.parent_id=@sectionParent",bulk);
        Assert.Contains("root.[order]=@parentOrder",bulk);
        Assert.Contains("root.contract_id=@contract AND root.parent_id IS NULL AND root.stage_sys_src IS NULL",bulk);
    }

    [Fact]
    public void ActualDuplicateUsesScopedRootRouteWithoutClipboardMutation()
    {
        var ui=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        var start=ui.IndexOf("private async void Duplicate_Click",StringComparison.Ordinal);
        var end=ui.IndexOf("/// <summary>Ctrl+Shift+V",start,StringComparison.Ordinal);
        Assert.True(start>=0 && end>start);
        var duplicate=ui[start..end];
        var scoped=duplicate.IndexOf("if (_scopedReadNonce is not null)",StringComparison.Ordinal);
        var call=duplicate.IndexOf("await DuplicateScopedRootAsync();",StringComparison.Ordinal);
        var legacy=duplicate.IndexOf("MoveWriteBaseline(revision)",StringComparison.Ordinal);
        Assert.True(scoped>=0 && call>scoped && legacy>call);
        Assert.DoesNotContain("SetDataObject",duplicate);
        Assert.DoesNotContain("Clipboard.Set",duplicate);
        Assert.DoesNotContain("ClipboardRows",duplicate);

        var route=AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        var duplicateRoute=route.IndexOf("private async Task DuplicateScopedRootAsync()",StringComparison.Ordinal);
        var paste=route.IndexOf("private Task PasteScopedClipboardRootAsync",duplicateRoute,StringComparison.Ordinal);
        var shared=route.IndexOf("private async Task InsertScopedClipboardRootAsync",paste,StringComparison.Ordinal);
        Assert.True(duplicateRoute>=0 && paste>duplicateRoute && shared>paste);
        var duplicateBody=route[duplicateRoute..paste];

        Assert.Contains("TryPlanScopedDuplicate(selected)",duplicateBody);
        Assert.Contains("await InsertScopedClipboardRootAsync(anchor,picked[0]",duplicateBody);
        Assert.Contains("duplicateSelectionCurrent:SelectionCurrent",duplicateBody);
        Assert.Contains("!SelectionCurrent()",duplicateBody);
        Assert.DoesNotContain("SetDataObject",duplicateBody);
        Assert.DoesNotContain("Clipboard.Set",duplicateBody);
        Assert.DoesNotContain("ClipboardRows",duplicateBody);
        var plan=route[route.IndexOf("private (EditableEstimateRow Anchor",StringComparison.Ordinal)..duplicateRoute];
        Assert.Contains("BuildClipboardFromSelection()",plan);
        Assert.Contains("var ordered=_rows.Where(members.Contains).ToArray();",plan);
        Assert.Contains("var last=ordered.LastOrDefault();",plan);
        Assert.Contains("SupportsClipboardDuplicateFamilies(section,picked,roots,last.Id,displayedChildrenByRoot)",plan);
        Assert.Contains("IsOrdinaryClipboardBundle(selected,picked.Length,source)",plan);
        Assert.Contains("CanStartScopedPositionInsert(last,selection:selected)",plan);
        var pasteBody=route[paste..shared];
        Assert.Contains("InsertScopedClipboardRootAsync(anchor,row,\"Вставка строки из буфера\",sequence:ClipboardSequenceAtCopy)",pasteBody);
        var sharedBody=route[shared..];
        Assert.Contains("SqlRootPositionInsertCommand.CreateOwnedClipboardRoot",sharedBody);
        Assert.Contains("SubmitScopedEstimateAsync(prepared,caption,\"root_position_creation\"",sharedBody);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",sharedBody);
        Assert.Contains("row.Children is not { Count:>0 }",route);

        var menu=AppResourceSource.ReadSource("EstimateView.TemporaryView.cs");
        Assert.Contains("TryPlanScopedDuplicate(selection) is not null",menu);
        Assert.DoesNotContain("Массовое дублирование пока недоступно.",menu);
        Assert.Contains("_scopedReadNonce is null ? canWrite && positionsOnly : scopedDuplicateReady",menu);
        Assert.Contains("writeGuard: _scopedReadNonce is null ? null : ScopedDuplicateReady",menu);
        var hotkey=AppResourceSource.ReadSource("EstimateView.Undo.cs");
        Assert.Contains("if (e.Key == Key.D) { Duplicate_Click(sender, e); e.Handled = true; return; }",hotkey);
    }

    [Fact]
    public void ScopedClipboardPasteRefusalsNameReasonsThroughTheExistingGate()
    {
        var ui = AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.DoesNotContain("Вставка новых строк пока недоступна", ui);
        Assert.Contains("ScopedClipboardRootRefusalMessage(ScopedClipboardRefusal.ClipboardFormat, ClipboardRows.Count)", ui);
        Assert.Contains("ScopedClipboardRootRefusalMessage(refusal, ClipboardRows.Count)", ui);
        Assert.Contains("Скопируйте строки заново (Ctrl+C)", ui);

        var route = AppResourceSource.ReadSource("EstimateView.ScopedClipboardRoot.cs");
        Assert.Contains("private ScopedClipboardRefusal ScopedClipboardRootRefusal(", route);
        Assert.Contains("CanStartScopedClipboardRoot(anchor) ? ScopedClipboardRefusal.None : ScopedClipboardRefusal.Location", route);
        Assert.Contains("ClipboardRows.Count > PastedPositions.MaxRows", route);
        Assert.Contains("ClipboardRows.Any(r=>r.Children is { Count: > 0 })", route);
        Assert.Contains("EstimateGrid.SelectedItems.Count > 1", route);
        foreach (var reason in new[] { "Формат буфера обмена не поддерживается", "Скопировано строк:",
            "скопируйте обычные строки со всеми их комплектующими", "Выделено несколько строк", "Неподходящее место вставки" })
            Assert.Contains(reason, route);
        Assert.Contains("ScopedClipboardRootRefusal(anchor, ClipboardIsOurs)", route);
        Assert.Contains("private string ScopedClipboardPasteRefusal()", route);

        var menu = AppResourceSource.ReadSource("EstimateView.TemporaryView.cs");
        Assert.Contains("AddScopedPasteHint(pasteExternal)", menu);
        Assert.Contains("AddScopedPasteHint(pasteInternal)", menu);
        Assert.Contains("AddScopedPasteHint(pasteUnknown)", menu);
        Assert.Contains("ToolTipService.SetShowOnDisabled(item, true)", menu);
        Assert.Contains("ScopedClipboardPasteHint(clipboardPreview, selected)", menu);

        var hotkey = AppResourceSource.ReadSource("EstimateView.Undo.cs");
        Assert.Contains("? ScopedClipboardPasteRefusal()", hotkey);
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
