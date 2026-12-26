using System.Data;
using System.Reflection;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

// This is the actual staged outer command and both native adapters. SQL is
// deliberately absent in this unit test: the prepared identity and the
// acknowledged native payload are supplied as fixtures, as the real Snapshot
// and writer would produce them. The scoped SQL acceptance is separate.
public sealed class SummaryWorkbookRetainedIdentityCompositionTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private const long Root=11,OldCatalog=4,NewCatalog=37;
    private static readonly SqlServerSuppliers.Identity OldSupplier=new(33,"Прежний"),NewSupplier=new(55,"Новый");
    private readonly Guid epoch=Guid.NewGuid(),session=Guid.NewGuid(),group=Guid.NewGuid();

    private sealed record Draft(SqlSummaryWorkbookPart Identity,SqlSummaryWorkbookPart? Supplier,
        SqlSummaryWorkbookRetainedProcurement Native,SqlEstimateIdentityOriginal.Row Original);

    private Draft Make(Guid operation,bool supplier=true,bool clearPurchase=true,string? supplierDigest=null,bool workEdits=false)
    {
        var row=ScopedSummarySupplierSelectionTests.Original(epoch,Root,OldSupplier.Id,"buy",form:"");
        var identity=row.Identity;
        var native=new SqlSummaryWorkbookRetainedProcurement(Root,row.ProcurementId,OldSupplier,
            new DateTime(125000),"initial writer",new string('A',64));
        var original=new SqlEstimateIdentityOriginal.Row(Root,identity.SystemId,null,null,false,
            identity.Name,identity.Unit,identity.CatalogId,V(2d),V(null),V("{}"),
            V("""{"qty":"1+1","purchase_price":"3*2","price":"5*3","work_cost":"preserved"}"""))
            {Price=V(15d),Purchase=V(6d),Order=V(2),WorkScalarsCaptured=workEdits,
                WorkCost=V(workEdits?3d:null),WorkSell=V(workEdits?2.5d:null)};
        var next=SqlEstimateIdentityCommand.PlanExcelReplacement(original,
            new(Root,"Новая труба","шт",null,null,null),clearPurchase,
            workEdits?V(8d):null,workEdits?V(null):null) with {Catalog=V(0L)};
        var owner=new SqlSectionIdentity(row.ContractId,identity.ObjectId,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var source=new SqlEstimateIdentityOriginal(Nonce,owner,[original]);
        var command=PrepareIdentity(source,original,next,operation);
        var descriptor=new SqlMaterialSupplierAbsence(row.ContractId,Root,epoch,identity.SystemId,identity.ObjectId,
            null,(string)identity.Name.Value!,(string)identity.Unit.Value!,false,null,null){OrdinaryRootForm=""};
        var part=command.AsRetainedWorkbookPart(descriptor,OldCatalog,native);
        var assignment=supplier?SqlMaterialSupplierCreateCommand.ReassignSummaryForWorkbook(Nonce,row,
            supplierDigest is null?native:native with {NativeDigest=supplierDigest},new(NewSupplier.Id,NewSupplier.Name,epoch),
            NewSupplier.Name,operation,session).AsWorkbookPart():null;
        return new(part,assignment,native,original);
    }

    // Only the private Snapshot constructor boundary is bypassed; shape,
    // command intents, scopes, generated payload and inverses are real code.
    private SqlEstimateIdentityCommand PrepareIdentity(SqlEstimateIdentityOriginal original,
        SqlEstimateIdentityOriginal.Row before,SqlEstimateIdentityOriginal.Row after,Guid operation)
    {
        var constructor=Assert.Single(typeof(SqlEstimateIdentityCommand)
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
            .Where(c=>c.GetParameters().Any(p=>p.Name=="excelReplacementTerms")));
        object?[] parameters=constructor.GetParameters().Select(p=>p.Name switch
        {
            "original" => (object)original,
            "field" => "excel_replace",
            "selected" => new[] {Root},
            "before" => new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{Root,before}},
            "after" => new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{Root,after}},
            "groupKey" => null,
            "operation" => operation,
            "session" => session,
            _ when p.HasDefaultValue => p.DefaultValue,
            _ => throw new InvalidOperationException("Unexpected prepared identity constructor: "+p.Name)
        }).ToArray();
        return Assert.IsType<SqlEstimateIdentityCommand>(constructor.Invoke(parameters));
    }

    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);

    private SqlMixedCellWriteCommand Outer(Draft draft,Guid operation) =>
        SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(Nonce,operation,session,group,
            draft.Supplier is null?new[]{draft.Identity}:new[]{draft.Identity,draft.Supplier!});

    private static SqlSummaryWorkbookPart[] Parts(SqlMixedCellWriteCommand outer) =>
        Assert.IsType<SqlSummaryWorkbookPart[]>(typeof(SqlMixedCellWriteCommand)
            .GetField("stagedWorkbook",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(outer));

    private static SqlWriteReceipt Receipt(SqlWriteIntent intent,byte[]? artifact=null) =>
        new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
        {GeneratedIdentity=artifact};

    private static SqlWriteReceipt ChildIdentity(SqlSummaryWorkbookPart part,bool undo)
    {
        var identity=Assert.IsType<SqlEstimateIdentityCommand>(part.NativeAdapter);
        var delta=undo?new SqlEstimateIdentityCommand.CatalogDelta(NewCatalog,OldCatalog):
            new SqlEstimateIdentityCommand.CatalogDelta(OldCatalog,NewCatalog);
        return Receipt(part.Intent,identity.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{Root,delta}}));
    }

    private static SqlWriteReceipt ChildSupplier(SqlSummaryWorkbookPart part,long procurementId,DateTime touch,string by)
    {
        var supplier=Assert.IsType<SqlMaterialSupplierCreateCommand>(part.NativeAdapter);
        return Receipt(part.Intent,supplier.EncodeProof(part.Intent,new(procurementId,touch,by,NewSupplier)));
    }

    private static SqlWriteReceipt OuterReceipt(SqlMixedCellWriteCommand outer,params SqlWriteReceipt[] children)
    {
        var method=typeof(SqlMixedCellWriteCommand).GetMethod("EncodeStagedEnvelope",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var artifact=Assert.IsType<byte[]>(method.Invoke(outer,new object[]{children}));
        return Receipt(outer.Intent,artifact);
    }

    private static SqlWriteExecutionResult Confirm(SqlWriteReceipt receipt)=>new(SqlWriteExecutionState.ConfirmedApplied,receipt);

    [Fact]
    public void MixedExistingProcurementRenameClearAndSupplierShareOneConfirmedHistoryWithoutChangingPhysicalProcurement()
    {
        var operation=Guid.NewGuid();
        var draft=Make(operation);
        var forward=Outer(draft,operation);
        Assert.True(forward.UsesStagedSummaryWorkbook);
        Assert.Equal(group,forward.Intent.AtomicGroupId);
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="summary_workbook_retained_procurement");
        var fields=forward.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==Root).ToArray();
        var clear=Assert.Single(fields.Where(c=>c.Target.Field=="purchase_price"));
        Assert.True(clear.Expected.MatchesNative(6d));
        Assert.Null(clear.Desired.Value);
        var formulas=Assert.Single(fields.Where(c=>c.Target.Field=="formulas"));
        var formulaMap=JsonNode.Parse((string)formulas.Desired.Value!)!.AsObject();
        Assert.False(formulaMap.ContainsKey("purchase_price"));
        Assert.Equal("1+1",(string?)formulaMap["qty"]);
        Assert.Equal("5*3",(string?)formulaMap["price"]);
        var identity=ChildIdentity(draft.Identity,false);
        var supplier=ChildSupplier(draft.Supplier!,draft.Native.ProcurementId,new DateTime(125001),"forward");
        var link=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedIdentityPart>(draft.Identity).RetainedLink;
        var forwardNative=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(draft.Supplier)
            .ResolveRetainedProcurement(link,supplier).Current;
        Assert.Equal(draft.Native.ProcurementId,forwardNative.ProcurementId);
        Assert.Equal(draft.Native.NativeDigest,forwardNative.NativeDigest);
        Assert.Equal(NewSupplier,forwardNative.Supplier);
        var confirmed=OuterReceipt(forward,identity,supplier);

        var inverse=forward.CreateInverse(session,Confirm(confirmed),Guid.NewGuid());
        Assert.Equal(forward.Intent.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)),inverse.Intent.Changes);
        var undoParts=Parts(inverse);
        var undoIdentity=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedIdentityPart>(undoParts[0]);
        Assert.True(undoIdentity.IsReversing);
        Assert.Equal(NewCatalog,undoIdentity.ResolvePriorRetainedCatalog(link,true,identity.GeneratedIdentity!));
        var undoSupplier=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(undoParts[1]);
        Assert.True(undoSupplier.MatchesRetainedLink(link,true,NewCatalog,forwardNative));
        Assert.False(undoSupplier.MatchesRetainedLink(link,true,NewCatalog,forwardNative with {UpdatedAt=forwardNative.UpdatedAt!.Value.AddTicks(1)}));
        Assert.False(undoSupplier.MatchesRetainedLink(link,true,NewCatalog,forwardNative with {NativeDigest=new string('B',64)}));

        var identityUndo=ChildIdentity(undoParts[0],true);
        var supplierUndo=ChildSupplier(undoParts[1],draft.Native.ProcurementId,new DateTime(125002),"undo");
        var afterUndo=undoSupplier.ResolveRetainedProcurement(link,supplierUndo).Current;
        Assert.Equal(draft.Native.ProcurementId,afterUndo.ProcurementId);
        Assert.Equal(draft.Native.NativeDigest,afterUndo.NativeDigest);
        Assert.Equal(OldSupplier,afterUndo.Supplier);
        Assert.Equal(new DateTime(125002),afterUndo.UpdatedAt); // not a fabricated old timestamp
        var restored=Assert.Single(inverse.Intent.Changes.Where(c=>c.Target==clear.Target));
        Assert.Null(restored.Expected.Value);
        Assert.True(restored.Desired.MatchesNative(6d));

        var redo=inverse.CreateInverse(session,Confirm(OuterReceipt(inverse,identityUndo,supplierUndo)),Guid.NewGuid());
        Assert.Equal(forward.Intent.Changes,redo.Intent.Changes);
        var redoParts=Parts(redo);
        Assert.False(Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedIdentityPart>(redoParts[0]).IsReversing);
        var redoSupplier=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(redoParts[1]);
        Assert.True(redoSupplier.MatchesRetainedLink(link,false,OldCatalog,afterUndo));
        Assert.False(redoSupplier.MatchesRetainedLink(link,false,OldCatalog,draft.Native));
    }

    [Fact]
    public void ForeignOrChangedNativeProcurementAndUnknownOuterReceiptCannotAuthorizeHistory()
    {
        var operation=Guid.NewGuid();
        var differentDigest=Make(operation,supplierDigest:new string('B',64));
        Assert.Throws<SqlWriteDependencyException>(()=>Outer(differentDigest,operation));
        var draft=Make(operation);
        var command=Outer(draft,operation);
        var identity=ChildIdentity(draft.Identity,false);
        var supplier=ChildSupplier(draft.Supplier!,draft.Native.ProcurementId,new DateTime(125003),"writer");
        var own=OuterReceipt(command,identity,supplier);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),Confirm(own),Guid.NewGuid()));
        var tampered=own.GeneratedIdentity!.ToArray();
        tampered[0]^=0x40; // corrupt the outer version, not physical business data
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,Confirm(Receipt(command.Intent,tampered)),Guid.NewGuid()));
        var foreign=ChildSupplier(draft.Supplier!,draft.Native.ProcurementId+1,new DateTime(125003),"writer");
        Assert.Throws<InvalidDataException>(()=>command.CreateInverse(session,
            Confirm(OuterReceipt(command,identity,foreign)),Guid.NewGuid()));
    }

    [Fact]
    public void ProtectedExistingProcurementDoesNotBecomeAnAbsentOrRetainedWorkbookRoot()
    {
        var row=ScopedSummarySupplierSelectionTests.Original(epoch,Root,OldSupplier.Id,"shop",form:"");
        var protectedWitness=new SqlSummaryWorkbookRetainedProcurement(Root,row.ProcurementId,OldSupplier,
            new DateTime(125000),"writer",new string('A',64));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.ReassignSummaryForWorkbook(
            Nonce,row,protectedWitness,new(NewSupplier.Id,NewSupplier.Name,epoch),NewSupplier.Name,Guid.NewGuid(),session));
        // A zero actual invoice price is protected, not NULL and not absence.
        // Match the exact production native projection, with its SQL marker.
        using var native=new DataTable();
        Type[] types=[typeof(string),typeof(string),typeof(string),typeof(string),typeof(DateTime),typeof(DateTime),
            typeof(double),typeof(string),typeof(string),typeof(bool),typeof(string),typeof(string),typeof(long),
            typeof(long),typeof(long),typeof(string),typeof(DateTime),typeof(string),typeof(long),typeof(bool)];
        for(int i=0;i<types.Length;i++)native.Columns.Add("c"+i,types[i]);
        native.Rows.Add("buy","plan","","",DBNull.Value,DBNull.Value,0d,"","",false,"kept note","original buy name",
            Root,row.ProcurementId,OldSupplier.Id,OldSupplier.Name,new DateTime(125000),"writer",100L,true);
        using var reader=native.CreateDataReader();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.DecodeWorkbookRetainedProcurement(reader,Root));
    }

    [Fact]
    public void SameRootWorkScalarsReuseReplacementScopeAndExactOwnInverseWithoutEditingTheFormulaMap()
    {
        var operation=Guid.NewGuid();
        var draft=Make(operation,supplier:false,clearPurchase:false,workEdits:true);
        var command=Outer(draft,operation);
        var costTarget=new SqlWriteTarget(SqlWriteEntity.Position,Root,"work_cost");
        var sellTarget=new SqlWriteTarget(SqlWriteEntity.Position,Root,"work_sell");
        var cost=Assert.Single(command.Intent.Changes.Where(c=>c.Target==costTarget));
        var sell=Assert.Single(command.Intent.Changes.Where(c=>c.Target==sellTarget));
        Assert.True(cost.Expected.MatchesNative(3d) && cost.Desired.MatchesNative(8d));
        Assert.True(sell.Expected.MatchesNative(2.5d) && sell.Desired.Value is null);
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Field=="formulas");
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="formulas" && e.Expected.Equals(draft.Original.Formulas));
        var scope=command.PrepareScope(command.Intent);
        Assert.True(scope.TryGetMode(SqlWriteScopeKey.ForField(costTarget),out var costMode));
        Assert.Equal(SqlWriteLockMode.Exclusive,costMode);
        Assert.True(scope.TryGetMode(SqlWriteScopeKey.ForField(sellTarget),out var sellMode));
        Assert.Equal(SqlWriteLockMode.Exclusive,sellMode);
        var receipt=OuterReceipt(command,ChildIdentity(draft.Identity,false));
        var inverse=command.CreateInverse(session,Confirm(receipt),Guid.NewGuid());
        Assert.Contains(inverse.Intent.Changes,c=>c.Target==costTarget && c.Expected.MatchesNative(8d) && c.Desired.MatchesNative(3d));
        Assert.Contains(inverse.Intent.Changes,c=>c.Target==sellTarget && c.Expected.Value is null && c.Desired.MatchesNative(2.5d));

        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.PlanExcelReplacement(
            draft.Original with {WorkScalarsCaptured=false},new(Root,null,null,null,null,null),workCost:V(9d)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.PlanExcelReplacement(
            draft.Original,new(Root,null,null,null,null,null),workCost:V("3+4")));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.PlanExcelReplacement(
            draft.Original,new(Root,null,null,null,null,null),workSell:V(-1d)));
    }

    [Fact]
    public void PureRetainedIdentityOnlyKeepsNativeProcurementAndExplicitClearIsNeverTheOmittedValue()
    {
        var operation=Guid.NewGuid();
        var draft=Make(operation,supplier:false,clearPurchase:false);
        var command=Outer(draft,operation);
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.Procurement ||
            c.Target.Field=="purchase_price" || c.Target.Field=="formulas");
        var link=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedIdentityPart>(draft.Identity).RetainedLink;
        Assert.Equal(draft.Native,link.Before);
        var receipt=OuterReceipt(command,ChildIdentity(draft.Identity,false));
        var undo=command.CreateInverse(session,Confirm(receipt),Guid.NewGuid());
        var inverse=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedIdentityPart>(Assert.Single(Parts(undo)));
        Assert.True(inverse.IsReversing);
        Assert.Equal(draft.Native,inverse.RetainedLink.Before);
        var old=draft.Original;
        Assert.Equal(old,SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(Root,null,null,null,null,null)));
        var cleared=SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(Root,null,null,null,null,null),clearPurchase:true);
        Assert.Null(cleared.Purchase.Value);
        Assert.Equal(cleared,SqlEstimateIdentityCommand.PlanExcelReplacement(cleared,new(Root,null,null,null,null,null),clearPurchase:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.PlanExcelReplacement(old,
            new(Root,null,null,null,null,0),clearPurchase:true));
    }
}
