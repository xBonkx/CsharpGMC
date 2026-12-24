using System.Collections.Immutable;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CrossObjectRateTransferTests
{
    private readonly Guid _epoch = Guid.NewGuid(), _session = Guid.NewGuid();
    private const string Nonce = "11111111111111111111111111111111";
    private static readonly SqlServerRateTransfer.ReviewedRateObjects Owners = new(101,202);
    private SqlServerRateTransfer.OwnedOriginal Pair(long sourceObject = 101, long targetObject = 202,
        SqlServerRateTransfer.ReviewedRateObjects? reviewed = null, double sourceRate = 100, double? targetRate = null,
        string? donorFormula = null, string? targetFormula = null, bool purchase = false, bool procurement = false,
        long? donorCompany = 7, bool protect = false, long? sourceParent = null, bool wrongVat = false)
    {
        RateRow Row(int id, string name, double? value, string? formula) => new(id,id,name,"","шт",["Система"],
            "",null,"",null,1,[2m,3m,purchase?(decimal?)value:null,purchase?null:(decimal?)value],formula ?? "");
        SqlServerRateTransfer.NativeRateRow Native(int owner,int id,double? value,string? formula) =>
            new(owner,id,2,3,purchase?value:null,purchase?null:value,formula,purchase && procurement?71:null,null,null,null,
                owner==1?10:20,owner==1?sourceParent:null,null,purchase ? !procurement : null);
        var source = new RateDocument(1,"Источник",1,(wrongVat,0),0,
            [Row(11,"Клапан",sourceRate,donorFormula),Row(12,"Муфта",23,null)]);
        var target = new RateDocument(2,"Получатель",2,(false,0),0,
            [Row(21,"Клапан",targetRate,targetFormula),Row(22,"Муфта",null,null)]);
        return new(Nonce,_epoch,new(source,target,protect ? [21] : []),true,
            [Native(1,11,sourceRate,donorFormula),Native(1,12,23,null),Native(2,21,targetRate,targetFormula),Native(2,22,null,null)],
            sourceObject,targetObject,donorCompany,9,reviewed);
    }

    private SqlServerRateTransfer.OwnedCommand Customer(SqlServerRateTransfer.OwnedOriginal original) =>
        original.PrepareSingleCustomerPrice(11,21,false,Guid.NewGuid(),_session);
    private static SqlWriteExecutionResult Confirm(SqlServerRateTransfer.OwnedCommand cmd) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(cmd.Intent,
            cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Fact]
    public void CrossObjectRequiresBothReviewedOwnersAndRechecksSourceAfterUndo()
    {
        Assert.True(Customer(Pair(sourceObject:202)).Intent.Changes.Count==1); // existing same-object default
        foreach (var bad in new[] { Pair(), Pair(reviewed:new(202,101)),Pair(sourceObject:102,reviewed:Owners),
                     Pair(targetObject:203,reviewed:Owners),Pair(reviewed:Owners,sourceParent:111),
                     Pair(reviewed:Owners,protect:true),Pair(reviewed:Owners,wrongVat:true) })
            Assert.Throws<SqlWriteDependencyException>(()=>Customer(bad));

        var basis=Pair(reviewed:Owners);
        var cmd=Customer(basis); var write=Assert.Single(cmd.Intent.Changes);
        Assert.Equal(21L,write.Target.Id); Assert.Null(write.Expected.Value); Assert.Equal(100d,write.Desired.Value);
        Assert.Equal(cmd.Intent.OperationId,cmd.Intent.AtomicGroupId);
        cmd.RequireCurrent(basis);
        foreach (var changed in new[] { Pair(sourceObject:301,reviewed:new(301,202)),Pair(targetObject:302,reviewed:new(101,302)),
                     Pair(reviewed:Owners,donorCompany:8),Pair(reviewed:Owners,sourceRate:Math.BitIncrement(100d)) })
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(changed));
        var after=Pair(reviewed:Owners,targetRate:100);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(basis,after));
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,after.Rows[21]}}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(basis,Pair(reviewed:Owners,targetRate:100,donorCompany:8)));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(Pair(reviewed:Owners,targetRate:100,sourceRate:101));
        Assert.Null(Assert.Single(undo.Intent.Changes).Desired.Value);
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,Confirm(undo));
        redo.RequireCurrent(basis);
        Assert.Throws<SqlWriteDependencyException>(()=>redo.RequireCurrent(Pair(reviewed:Owners,sourceRate:101)));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.Unconfirmed)));
    }

    [Theory]
    [InlineData(true,"purchase_price")]
    [InlineData(false,"price")]
    public void OnlyVerifiedArithmeticAtSourceCanSupplyTheLiteralNumber(bool purchase,string field)
    {
        string Map(string expression)=>System.Text.Json.JsonSerializer.Serialize(new Dictionary<string,string>{{field,expression}});
        SqlServerRateTransfer.OwnedOriginal Scene(string? source,string? target=null,double rate=100,bool procurement=false) =>
            Pair(reviewed:Owners,donorFormula:source,targetFormula:target,purchase:purchase,sourceRate:rate,procurement:procurement);
        int f=purchase?RateFields.PurchasePrice:RateFields.Price;
        SqlServerRateTransfer.OwnedCommand Plan(SqlServerRateTransfer.OwnedOriginal b)=>purchase ?
            b.PreparePurchaseRates([new(11,21,[(f,100m)])],false,Guid.NewGuid(),_session) : Customer(b);
        var original=Scene(Map("=25*4"));
        var cmd=Plan(original); var change=Assert.Single(cmd.Intent.Changes);
        Assert.Equal(field,change.Target.Field); Assert.Equal(100d,change.Desired.Value);
        cmd.RequireCurrent(original);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Scene(Map("=50*2"))));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(Scene(Map("=10*5"))));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(Scene(Map("=A1"))));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(Scene(Map("=25*4"),Map("=2*4"))));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(Scene("{\""+field+"\":null}")));
        if (purchase) Assert.Throws<SqlWriteDependencyException>(()=>Plan(Scene(Map("=25*4"),procurement:true)));
        var after=Pair(reviewed:Owners,donorFormula:Map("=25*4"),purchase:purchase,targetRate:100);
        Assert.Single(cmd.RequireResult(original,after));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(original,Pair(reviewed:Owners,
            donorFormula:Map("=50*2"),purchase:purchase,targetRate:100)));
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(false,false)]
    public void ReviewedSixPlaceLegacyRateTransfersWithoutLosingExactNativeDonorProtection(bool purchase,bool formula)
    {
        // The native C# input writer converts the shared decimal evaluator to FLOAT.
        // Its last bit need not equal a binary division of two double operands.
        var native=formula ? (double)NumberText.Parse("=1/3")!.Value : 1d/3d;
        const decimal amount=0.333333m;
        int f=purchase?RateFields.PurchasePrice:RateFields.Price;
        string field=purchase?"purchase_price":"price";
        string? map=formula?"{\""+field+"\":\"=1/3\"}":null;
        SqlServerRateTransfer.OwnedOriginal Observe(double donor,double? recipient=null,decimal? shown=null)
        {
            var b=Pair(reviewed:Owners,sourceRate:donor,targetRate:recipient,donorFormula:map,purchase:purchase);
            var first=b.Data.Source.Rows[0];
            var source=b.Data.Source with {
                Rows=[first with { Prices=first.Prices.SetItem(f,shown??Money.FromDouble(donor)) },b.Data.Source.Rows[1]] };
            return new(Nonce,_epoch,new(source,b.Data.Target,[]),true,b.Rows.Values,
                b.SourceObject,b.TargetObject,b.SourceCompany,b.TargetCompany,Owners);
        }
        SqlServerRateTransfer.OwnedCommand Prepare(SqlServerRateTransfer.OwnedOriginal b,decimal reviewed=amount) => purchase
            ? b.PreparePurchaseRates([new(11,21,[(f,reviewed)])],false,Guid.NewGuid(),_session)
            : b.PrepareSingleCustomerPrice(11,21,false,Guid.NewGuid(),_session,reviewed:[(f,reviewed)]);

        var before=Observe(native);
        var legacy=Assert.Single(RateTransfer.MakePreview(before.Data,[f],overwrite:false).Where(r=>r.Source.Id==11));
        Assert.Equal((f,amount),Assert.Single(legacy.Changes));
        var command=Prepare(before);
        command.RequireCurrent(before);
        Assert.Equal((double)amount,Assert.Single(command.Intent.Changes).Desired.Value);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(Observe(native,shown:0.333334m),0.333334m));
        // A peer can change the raw value without changing a single displayed digit.
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Observe(Math.BitIncrement(native))));
        var after=Observe(native,(double)amount);
        var receipt=new SqlWriteReceipt(command.Intent,command.RequireResult(before,after));
        Assert.True(command.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,after.Rows[21]}}));
        Assert.False(command.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,after.Rows[21] with
            { Price=purchase?null:native,PurchasePrice=purchase?native:null }}}));
        var undo=command.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after);
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before));
        undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone)).RequireCurrent(before);
    }

    [Fact]
    public void TinyPositiveNativeCustomerPriceProjectedToZeroIsStillNotTransferable()
    {
        const double tiny=0.0000001d;
        var b=Pair(reviewed:Owners,sourceRate:tiny);
        var first=b.Data.Source.Rows[0];
        var source=b.Data.Source with {
            Rows=[first with { Prices=first.Prices.SetItem(RateFields.Price,Money.FromDouble(tiny)) },b.Data.Source.Rows[1]] };
        var basis=new SqlServerRateTransfer.OwnedOriginal(Nonce,_epoch,new(source,b.Data.Target,[]),true,b.Rows.Values,
            b.SourceObject,b.TargetObject,b.SourceCompany,b.TargetCompany,Owners);
        Assert.Equal(0m,basis.Data.Source.Rows[0].Rate(RateFields.Price));
        Assert.DoesNotContain(RateTransfer.MakePreview(basis.Data,[RateFields.Price],overwrite:true),r=>r.Source.Id==11);
        Assert.Throws<SqlWriteDependencyException>(()=>basis.PrepareSingleCustomerPrice(11,21,true,
            Guid.NewGuid(),_session,replaceConfirmed:true,reviewed:[(RateFields.Price,0m)]));
    }

    [Theory]
    [InlineData(true,"purchase_price")]
    [InlineData(false,"price")]
    public void ConfirmedReplacementClearsOnlyTheEvaluatedTargetFormulaAndOwnUndoRestoresIt(bool purchase,string field)
    {
        var raw="{ \""+field+"\" : \"=2*4\", \"qty\":\"=1+0\" }";
        SqlServerRateTransfer.OwnedOriginal Observe(double rate,string? formula, bool protect=false) =>
            Pair(reviewed:Owners,purchase:purchase,targetRate:rate,targetFormula:formula,protect:protect);
        var original=Observe(8,raw);
        int f=purchase?RateFields.PurchasePrice:RateFields.Price;
        SqlServerRateTransfer.OwnedCommand Plan(SqlServerRateTransfer.OwnedOriginal b,bool replace=true) => purchase ?
            b.PreparePurchaseRates([new(11,21,[(f,100m)])],replace,Guid.NewGuid(),_session) :
            b.PrepareSingleCustomerPrice(11,21,false,Guid.NewGuid(),_session,replaceConfirmed:replace,reviewed:[(f,100m)]);
        Assert.True(original.HasTargetRateFormula(21,f));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(original,false));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(Observe(9,raw)));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(Observe(8,raw,true)));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(Observe(8,"{\""+field+"\":null}")));

        var cmd=Plan(original);
        Assert.Equal(2,cmd.Intent.Changes.Count);
        var formula=Assert.Single(cmd.Intent.Changes,c=>c.Target.Field=="formula_"+field);
        Assert.Equal(SqlWriteValue.From("\"=2*4\""),formula.Expected);
        Assert.Null(formula.Desired.Value);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,21,SqlWriteScopeRole.Field,"formula_"+field),
            SqlWriteLockMode.Exclusive),cmd.PrepareScope(cmd.Intent).Requests);
        cmd.RequireCurrent(original);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Observe(8,raw.Replace("=2*4","=4+4"))));

        var after=Observe(100,"""{"qty":"=1+0"}""");
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(original,after));
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,after.Rows[21]}}));
        Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,Observe(100,raw).Rows[21]}}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(original,Observe(100,"{}")));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after);
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,original));
        undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone)).RequireCurrent(original);

        // A peer may change an independent formula after COMMIT; Undo does not replace that map.
        var peer=Observe(100,"""{"qty":"=6/6"}""");
        undo.RequireCurrent(peer);
        var restored=Observe(8,"{\"qty\":\"=6/6\",\""+field+"\":\"=2*4\"}");
        Assert.Equal(2,undo.RequireResult(peer,restored).Length);
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireResult(peer,original));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(100,raw)));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(101,peer.Rows[21].Formulas)));
    }

    [Theory]
    [InlineData(true,"purchase_price")]
    [InlineData(false,"price")]
    public void FormulaAndLiteralRowsTransferAndUndoAsOneReviewedSet(bool purchase,string field)
    {
        var before=Pair(reviewed:Owners,targetRate:8,targetFormula:"{\""+field+"\":\"=2*4\"}",purchase:purchase);
        var f=purchase?RateFields.PurchasePrice:RateFields.Price;
        SqlServerRateTransfer.OwnedOriginal.RateSelection[] selection=
            [new(11,21,[(f,100m)]),new(12,22,[(f,23m)])];
        var cmd=purchase ? before.PreparePurchaseRates(selection,true,Guid.NewGuid(),_session) :
            before.PrepareBatch(selection,false,new HashSet<int>(),true,Guid.NewGuid(),_session,null);
        Assert.Equal(3,cmd.Intent.Changes.Count);
        Assert.Equal(cmd.Intent.OperationId,cmd.Intent.AtomicGroupId);
        var partial=Pair(reviewed:Owners,targetRate:100,targetFormula:"{}",purchase:purchase);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(before,partial));
        var target=partial.Data.Target with { Rows=[partial.Data.Target.Rows[0],
            partial.Data.Target.Rows[1] with { Prices=partial.Data.Target.Rows[1].Prices.SetItem(f,23m) }] };
        var after=new SqlServerRateTransfer.OwnedOriginal(Nonce,_epoch,new(partial.Data.Source,target,[]),true,
            partial.Rows.Values.Select(r=>r.Id!=22?r:purchase?r with { PurchasePrice=23d }:r with { Price=23d }),
            101,202,partial.SourceCompany,partial.TargetCompany,Owners);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after));
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,after.Rows[21]},{22,after.Rows[22]}}));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after);
        Assert.Equal(3,undo.RequireResult(after,before).Length);
    }

    [Fact]
    public void WholeReviewedMixedOwnerSelectionRemainsOneAtomicTransaction()
    {
        var b=Pair(reviewed:Owners);
        var selection=new SqlServerRateTransfer.OwnedOriginal.RateSelection[]{
            new(11,21,[(RateFields.Price,100m)]),new(12,22,[(RateFields.Price,23m)]) };
        var cmd=b.PrepareBatch(selection,false,new HashSet<int>(),false,Guid.NewGuid(),_session,null);
        Assert.Equal(cmd.Intent.OperationId,cmd.Intent.AtomicGroupId);
        Assert.Equal(new long[]{21,22},cmd.Intent.Changes.Select(c=>c.Target.Id));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Pair(reviewed:Owners,targetRate:7)));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(b,Pair(reviewed:Owners,targetRate:100)));
        var inv=cmd.CreateInverse(Guid.NewGuid(),_session,Confirm(cmd));
        Assert.All(inv.Intent.Changes,c=>Assert.Null(c.Desired.Value));
    }
}
