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
        Assert.Contains("CaptureClipboardBatchCatalogAsync(cs,nonce,catalogRows,cursor)",branch);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission,cellOutcome:result=>outcome=result",branch);
        var ask=branch.IndexOf("!ConfirmExcelPaste(",StringComparison.Ordinal);
        var paint=branch.IndexOf("display.Begin();",StringComparison.Ordinal);
        var catalog=branch.IndexOf("CaptureClipboardBatchCatalogAsync(",StringComparison.Ordinal);
        Assert.True(ask>=0 && ask<paint && paint<catalog);
        Assert.Contains("finally { display.Settle(outcome); }",branch);
    }
}
