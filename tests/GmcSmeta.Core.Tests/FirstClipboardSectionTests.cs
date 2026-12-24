using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command = GmcSmeta.Core.Db.SqlRootPositionInsertCommand;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class FirstClipboardSectionTests
{
    private const string Nonce="11111111111111111111111111111111";
    private static readonly Guid Session=Guid.NewGuid();
    private static readonly SqlSectionIdentity Owner=new(42,8,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
    private static readonly SqlWriteValue Zero=SqlWriteValue.From(0d);
    private static readonly Command.Original Empty=new(Owner,0,"","КП",Zero,Zero,Zero,RequiresProtectedIdentity:true);
    private static readonly CopiedRow[] Input=[
        new("Кабель","м",2.5m,15m,8m,"без упаковки","",null){WorkPrice=3m},
        new("Кабель","м",3m,7.25m,null,"вариант 2","",null)];
    private static Command Create() => Command.CreateOwnedFirstClipboard(Nonce,Empty,Input,[81,81],Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(Command c, params long[] wire) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
        {GeneratedIdentity=wire.Length==0?null:SqlWriteGeneratedIds.Encode(c.Intent,Nonce,wire,independentParent:true)});
    private static EstimateRow Header(int id) => new EstimateRow(RowKind.System,0,0,id<0?id:0,false,"",
        SqlServerDatabase.FirstSectionName,"",0,0,0,null,false,""){SystemId=id};
    private static EstimateRow Position(CopiedRow c,int id,int system,int ordinal) => new EstimateRow(RowKind.Position,1,ordinal,id,false,
        "",c.Name,c.Unit,c.Qty,c.Price,Money.Amount(c.Qty,c.Price),c.PurchasePrice,false,c.Note)
        { SystemId=system,WorkPrice=c.WorkPrice };
    private static EstimateDocument Document(bool populated)
    {
        int[] ids=populated?[97,18]:[];
        EstimateRow[] rows=populated?[Header(97),..Input.Select((p,i)=>Position(p,ids[i],97,i+1))]:[];
        var doc=new EstimateDocument(42,"КП","","","","",20,true,false,"",populated?1:0,ids.Length,rows,rows.Skip(1).ToArray(),
            new(42,"kp","",20,0,0,0,0,0,ids.Length,0,0,0)){RoundRows=true,SmrMode="pos",
            NativeSectionOrders=populated?new Dictionary<int,int?>{[97]=0}:new Dictionary<int,int?>(),
            NativeSectionSources=populated?new Dictionary<int,long?>{[97]=null}:new Dictionary<int,long?>(),
            NativePositionOrders=ids.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>(97,(int?)null,(int?)x.i,(long?)null,(bool?)false))};
        return EstimateDeletePreview.Calculate(doc,rows,true);
    }

    [Fact]
    public void EmptyPastePinsOrdinalKeyAndValueWithoutBorrowingCatalogDonorPrices()
    {
        var cmd=Create();
        Assert.True(cmd.CreatesFirstSection);
        Assert.True(cmd.IsClipboardInsert);
        Assert.False(cmd.IsCatalogInsert);
        Assert.Null(cmd.DisplayBatchSection);
        Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Field.Contains("donor",StringComparison.Ordinal));
        var field=cmd.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.CatalogItem && e.Target.Id==81)
            .ToDictionary(e=>e.Target.Field,e=>e.Expected.Value);
        Assert.Equal(15d,field["clipboard_price_0"]);
        Assert.Equal(7.25d,field["clipboard_price_1"]);
        Assert.Equal(3d,field["clipboard_work_price_0"]);
        Assert.Equal("вариант 2",field["clipboard_note_1"]);
        Assert.Throws<InvalidOperationException>(()=>cmd.Apply(null!,null!,cmd.Intent));
    }

    [Fact]
    public void RejectsFamiliesIncompleteOrLockedOwnerUnknownKeyAndFormula()
    {
        Assert.False(Command.SupportsFirstClipboard(Empty with {SystemId=12},Input));
        Assert.False(Command.SupportsFirstClipboard(Empty with {RequiresProtectedIdentity=false},Input));
        Assert.False(Command.SupportsFirstClipboard(Empty with {Identity=Owner with {Locked=true}},Input));
        Assert.False(Command.SupportsFirstClipboard(Empty with {Members=[new(7,null,0,null,false)]},Input));
        Assert.False(Command.SupportsFirstClipboard(Empty,[Input[0] with {Children=[new("Деталь","шт",1m,"")]}]));
        Assert.False(Command.SupportsFirstClipboard(Empty,[Input[0] with {Formulas="{\"qty\":\"=2+2\"}"}]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstClipboard(Nonce,Empty,Input,[81,0],Guid.NewGuid(),Session));
    }

    [Fact]
    public void RealIdsInTwoNamespacesOwnUndoRedoAndAChangedNoteRefusesHistoryProjection()
    {
        var cmd=Create();
        var live=Document(true);
        var ids=new Command.FirstSectionIds(97,[97,18]);
        var receipt=Confirm(cmd,97,97,18);
        var shown=Empty with {SystemId=97,Name=SqlServerDatabase.FirstSectionName,
            Members=[new Entry(18,null,1,null,false),new Entry(97,null,0,null,false)]};
        Assert.NotNull(cmd.PreviewFirstSectionHistory(live,shown,Session,receipt,ids,false)?.Removed);
        Assert.Null(cmd.PreviewFirstSectionHistory(live,shown,Session,receipt,new(97,[18,97]),false));
        var changed=live.Rows.Select(r=>r.Id==18 ? r with {Note="чужая правка"} : r).ToArray();
        Assert.Null(cmd.PreviewFirstSectionHistory(live with {Rows=changed,PositionsInOrder=changed.Skip(1).ToArray()},
            shown,Session,receipt,ids,false));
        Assert.Throws<InvalidDataException>(()=>cmd.CreateUndo(Session,receipt,Guid.NewGuid(),new Command.FirstSectionIds(97,[18,97])));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateUndo(Guid.NewGuid(),receipt,Guid.NewGuid(),ids));
        var undo=cmd.CreateUndo(Session,receipt,Guid.NewGuid(),ids);
        var removed=Confirm(undo,97,97,18);
        Assert.Null(undo.PreviewFirstSectionHistory(Document(false),Empty,Session,removed,ids,false));
        var repaste=Assert.IsType<CopiedRow[]>(undo.PreviewFirstSectionHistory(Document(false),Empty,Session,removed,ids,true)?.Redo);
        Assert.Equal(Input,repaste);
        Assert.Throws<InvalidDataException>(()=>undo.CreateRedo(Session,Confirm(undo,97,18,97),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.True(undo.CreateRedo(Session,removed,Guid.NewGuid()).CreatesFirstSection);
    }

    [Fact]
    public void FirstExternalTableOwnsSectionPositionsAndRetainedCatalogIdsInSeparateNamespaces()
    {
        var rows=new[]{Input[0],Input[1] with {Name="Новая труба"}};
        var cmd=Command.CreateOwnedFirstExcelClipboardTable(Nonce,Empty,rows,[81,0],Guid.NewGuid(),Session);
        Assert.True(cmd.CreatesFirstSection);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Contract &&
            e.Target.Id==Owner.ContractId && e.Target.Field=="clipboard_key_1" && e.Expected.MatchesNative(Catalog.Key(rows[1].Name,rows[1].Unit)));
        Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Id==0);
        // IDs may coincide in separate tables. A retained new key must not
        // borrow another existing catalog entry's identity.
        var ids=new Command.FirstSectionIds(97,[97,18],[81,97]);
        SqlWriteExecutionResult ConfirmNew(Command command,Command.FirstSectionIds actual) =>
            new(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                {GeneratedIdentity=command.EncodeFirstSectionIdentity(command.Intent,actual)});
        var receipt=ConfirmNew(cmd,ids);
        var decoded=cmd.DecodeFirstSectionIds(new(cmd.Intent),receipt.Receipt!.GeneratedIdentity!);
        Assert.Equal(ids.SectionId,decoded.SectionId);
        Assert.Equal(ids.PositionIds,decoded.PositionIds);
        Assert.Equal(ids.CatalogIds,decoded.CatalogIds);
        Assert.Equal(SqlWriteGeneratedIds.PayloadBytes(3)+2*sizeof(long),receipt.Receipt.GeneratedIdentity!.Length);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.EncodeFirstSectionIdentity(cmd.Intent,ids with {CatalogIds=[81,81]}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.EncodeFirstSectionIdentity(cmd.Intent,ids with {CatalogIds=[82,97]}));
        Assert.Throws<InvalidDataException>(()=>cmd.DecodeFirstSectionIds(new(cmd.Intent),
            SqlWriteGeneratedIds.Encode(cmd.Intent,Nonce,[97,97,18],independentParent:true)));
        Assert.Throws<InvalidDataException>(()=>cmd.CreateUndo(Session,receipt,Guid.NewGuid(),ids with {CatalogIds=[81,99]}));
        var undo=cmd.CreateUndo(Session,receipt,Guid.NewGuid(),ids);
        var undone=ConfirmNew(undo,ids);
        var restored=undo.DecodeFirstSectionIds(new(undo.Intent),undone.Receipt!.GeneratedIdentity!);
        Assert.Equal(ids.CatalogIds,restored.CatalogIds);
        var redo=undo.CreateRedo(Session,undone,Guid.NewGuid());
        var next=new Command.FirstSectionIds(105,[106,107],ids.CatalogIds);
        var redone=redo.DecodeFirstSectionIds(new(redo.Intent),ConfirmNew(redo,next).Receipt!.GeneratedIdentity!);
        Assert.Equal(next.PositionIds,redone.PositionIds);
        Assert.Equal(ids.CatalogIds,redone.CatalogIds);

        var repeated=Command.CreateOwnedFirstExcelClipboardTable(Nonce,Empty,Input,[0,0],Guid.NewGuid(),Session);
        Assert.Throws<SqlWriteDependencyException>(()=>repeated.EncodeFirstSectionIdentity(repeated.Intent,ids with {CatalogIds=[90,91]}));
        var same=ids with {CatalogIds=[90,90]};
        Assert.Equal(same.CatalogIds,repeated.DecodeFirstSectionIds(new(repeated.Intent),
            repeated.EncodeFirstSectionIdentity(repeated.Intent,same)).CatalogIds);
        var distinct=Command.CreateOwnedFirstExcelClipboardTable(Nonce,Empty,rows,[0,0],Guid.NewGuid(),Session);
        Assert.Throws<SqlWriteDependencyException>(()=>distinct.EncodeFirstSectionIdentity(distinct.Intent,same));
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.CatalogFirstSection.cs");
        int seek=sql.IndexOf("var seek=AddsExcelCatalogKeys ? ExcelCatalogKeySeek",StringComparison.Ordinal);
        int apply=sql.IndexOf("SqlServerDatabase.ApplyAddCatalogFirstSection(",StringComparison.Ordinal);
        int journal=sql.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        int terminal=sql.IndexOf("var verified=ReadCreatedFirstSection(",StringComparison.Ordinal);
        int proof=sql.IndexOf("VerifyNewExcelCatalogRows(conn,tx,catalogIds!)",StringComparison.Ordinal);
        Assert.True(seek>=0 && apply>seek && journal>apply && terminal>journal && proof>terminal);
        Assert.Contains("RequireRetainedExcelCatalog(conn,tx,catalogIds",sql);
        var oldWriter=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerPositions.Insert.CatalogFirstSection.cs");
        Assert.Contains("InsertCopiedRootsInScopedTransaction(conn,tx,contractId,section.Id,0,copies,actualCatalog,witnessNewCatalog,catalogKeySeek)",oldWriter);
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstClipboard(Nonce,Empty,rows,[81,0],Guid.NewGuid(),Session));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstExcelClipboardTable(Nonce,Empty,
            [rows[0] with {Formulas="{\"qty\":\"=1+1\"}"},rows[1]],[81,0],Guid.NewGuid(),Session));
    }

    [Fact]
    public void DraftMoneyNeedsVerifiedOrdinaryValuesAndUsesTheSameCanonicalTotalsAsSqlReadback()
    {
        var before=Document(false);
        var rows=Input.Select((p,i)=>Position(p,-2-i,-1,i+1)).ToArray();
        var projected=Assert.IsType<EstimateDocument>(Command.PreviewFirstCatalogMoney(before,Header(-1),Input,rows,true));
        Assert.Equal(Document(true).Totals,projected.Totals);
        Assert.All(projected.Rows,r=>Assert.True(r.SystemId<0 && r.Id<0));
        Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),Input,rows,false));
        Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),Input,[rows[0] with {Price=0m},rows[1]],true));
        Assert.Null(Command.PreviewFirstCatalogMoney(before with {MoneyFromStages=true},Header(-1),Input,rows,true));
        Assert.Empty(before.Rows);
    }

    [Fact]
    public void EmptyGridShortcutRechecksOsSequenceAndWithdrawsEarlyDraftsOnEveryNonConfirmedExit()
    {
        var key=AppResourceSource.ReadSource("EstimateView.Undo.cs");
        Assert.Contains("FirstClipboardShortcutReady()",key);
        var paste=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("await PasteScopedFirstClipboardAsync(snapshot,expectedClipboardSequence,isInternal,systemText,clipboardToken)",paste);
        var source=AppResourceSource.ReadSource("EstimateView.ExcelClipboard.cs");
        Assert.Contains("sequence==ClipboardSequenceAtCopy && token==ClipboardTokenAtCopy",source);
        Assert.Contains("family is null ? ClipboardFamilyAtCopy is null : family.Token==token && IsCurrentClipboardFamily(family)",source);
        Assert.Contains("ReferenceEquals(empty,_scopedFirstSectionOriginal)",source);
        var branch=source[source.IndexOf("private async Task PasteScopedFirstClipboardAsync",StringComparison.Ordinal)..];
        Assert.Contains("CaptureClipboardBatchCatalogAsync(cs,nonce,catalogRows,cursor,",branch);
        Assert.Contains("allowMissing:table is not null || reviewedSource",branch);
        Assert.Contains("internalCopy && SqlRootPositionInsertCommand.SupportsFirstReviewedCatalogKeys(nonce,empty,rows)",branch);
        Assert.Contains("bool registerInternal=reviewedSource && ids.Contains(0)",branch);
        Assert.Contains("MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return",branch);
        Assert.Contains("CreateOwnedFirstExcelClipboardTable(nonce,empty,rows,ids",branch);
        Assert.Contains("останутся там при отмене вставки",branch);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission,cellOutcome:result=>outcome=result",branch);
        var ask=branch.IndexOf("!ConfirmExcelPaste(",StringComparison.Ordinal);
        var paint=branch.IndexOf("display.Begin();",StringComparison.Ordinal);
        var catalog=branch.IndexOf("CaptureClipboardBatchCatalogAsync(",StringComparison.Ordinal);
        var review=branch.IndexOf("if(registerInternal)",StringComparison.Ordinal);
        var recheck=branch.IndexOf("if(!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;",review,StringComparison.Ordinal);
        var prepare=branch.IndexOf("CreateOwnedFirstReviewedClipboard(nonce,empty,rows,ids",StringComparison.Ordinal);
        Assert.True(ask>=0 && ask<paint && paint<catalog && catalog<review && review<recheck && recheck<prepare);
        Assert.Contains("finally { display.Settle(outcome); }",branch);
    }
}
