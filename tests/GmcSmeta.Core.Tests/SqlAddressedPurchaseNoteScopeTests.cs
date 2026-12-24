using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAddressedPurchaseNoteScopeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkedCompanyPurchaseAndOtherRootNoteKeepExactIndependentScopesAndReceipts(bool purchaseFirst)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(1,2,epoch,"","kp",8,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var proofs=new Dictionary<long,SqlFinancialGraphCommand.AddressedPurchase>();
        foreach(long id in new long[]{10,20})
        {
            var native=new Dictionary<SqlWriteTarget,SqlWriteValue>{
                [new(SqlWriteEntity.Position,id,"system_id")]=V(3L),
                [new(SqlWriteEntity.Position,id,"parent_id")]=V(null),[new(SqlWriteEntity.Position,id,"stage_src")]=V(null),
                [new(SqlWriteEntity.Position,id,"out_of_kp")]=V(false),[new(SqlWriteEntity.Position,id,"name")]=V("A"),
                [new(SqlWriteEntity.Position,id,"unit")]=V("m"),[new(SqlWriteEntity.Position,id,"catalog_item_id")]=V(null),
                [new(SqlWriteEntity.Position,id,"purchase_price")]=V(7d),[new(SqlWriteEntity.Position,id,"formulas")]=V("{}"),
                [new(SqlWriteEntity.System,3,"name")]=V("S"),[new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
                [new(SqlWriteEntity.Contract,1,"name")]=V("KP")};
            var ctor=typeof(SqlFinancialGraphCommand.AddressedPurchase).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
            proofs.Add(id,(SqlFinancialGraphCommand.AddressedPurchase)ctor.Invoke([owner,nonce,id,native]));
            foreach(var pair in native.Where(p=>p.Key.Field!="catalog_item_id")) cells[pair.Key]=pair.Value;
        }
        cells[new(SqlWriteEntity.Contract,4,"stage_of")]=V(1L);
        var basis=new SqlFinancialGraphOriginal(nonce,owner,new(1,cells)){EstimateCells=true,AddressedPurchases=proofs};
        using var table=new DataTable();
        foreach(var type in new[]{typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string),typeof(long)}) table.Columns.Add("c"+table.Columns.Count,type);
        table.Rows.Add(epoch,3L,2L,"A","m",DBNull.Value,"before","KP","S","",DBNull.Value);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var nativeNote=new SqlNoteWriteBaseline(reader,1,20,schema32Fixture:true,parentOrdinal:10,estimateScalarOnly:true,noteOwner:owner);
        Assert.True(nativeNote.IsIndependentCompanyRootNote);
        var purchase=SqlFinancialGraphCommand.CreateAddressedPurchase(basis,proofs[10],"8",Guid.NewGuid(),session);
        var note=SqlSchema32NoteCommand.Create(nonce,nativeNote,Guid.NewGuid(),session,"after");
        Assert.False(purchase.PrepareScope(purchase.Intent).ConflictsWith(note.PrepareScope(note.Intent)));
        Assert.True(nativeNote.Dependencies(requireInEstimate:true).Append(new SqlWriteExpectation(note.Intent.Changes[0].Target,nativeNote.OriginalNote))
            .ToHashSet().SetEquals(note.Intent.Expectations));

        static SqlWriteReceipt Receipt(SqlWriteIntent intent)=>new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var purchaseReceipt=Receipt(purchase.Intent);var noteReceipt=Receipt(note.Intent);
        Assert.True(SqlWriteReceipt.IsConfirmed(session,note.Intent,new(SqlWriteExecutionState.ConfirmedApplied,noteReceipt)));
        Assert.False(SqlWriteReceipt.IsConfirmed(Guid.NewGuid(),note.Intent,new(SqlWriteExecutionState.ConfirmedApplied,noteReceipt)));
        Assert.True(note.MatchesEstimateTextReadback(noteReceipt,nativeNote.WithConfirmedValue(V("after"))));
        Assert.False(note.MatchesEstimateTextReadback(noteReceipt,nativeNote.WithConfirmedValue(V("peer"))));
        Assert.NotNull(purchase.OwnAddressedPurchase(basis,purchaseReceipt,session));

        var writes=new (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[]{(purchase,purchaseReceipt),(note,noteReceipt)};
        if(!purchaseFirst)Array.Reverse(writes);
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,12,1,7),writes.Select((w,i)=>new SqlWriteNotification(w.Receipt.OperationId,
            session,epoch,w.Receipt.RequestFingerprint,11+i,w.Receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray())).ToArray());
        Assert.True(page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true));
        Assert.Null(SqlFinancialGraphCommand.AfterOwnAddressedPurchases(basis,floor,page,writes,session,_=>throw new InvalidOperationException("Mixed series requires full readback.")));
    }
}
