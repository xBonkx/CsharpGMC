using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CompanyMaterialsSupplierAckTests
{
    [Fact]
    public void OneExistingCompanySupplierOwnReceiptAndInversePreserveRawMoneyAndRejectForeignOwner()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var raw=ScopedSummarySupplierSelectionTests.Original(epoch,2,13,"buy");
        SqlProcurementFieldOriginal Existing(long? company,long? parent=null,bool locked=false) =>
            new(raw.Identity,raw.ProcurementId,raw.Field,raw.Value,raw.Companion,raw.SupplierName,
                nativeParentId:parent,materialSupplier:true,documentLocked:locked){MaterialCompanyId=company};
        var owner=new SqlSectionIdentity(raw.ContractId,raw.Identity.ObjectId,epoch,"kp","kp",15,null,null,"",null,null,null,false,true);
        var original=Existing(15);var chosen=new SqlSupplierChoice(55,"Other",epoch);
        Assert.True(original.IsStandaloneCompanySupplier(owner));
        foreach(var denied in new[]{owner with {CompanyId=null},owner with {CompanyId=16},owner with {Locked=true},
            owner with {AgreementId=3},owner with {BaseContractId=2},owner with {StageOf=2},owner with {ProtocolEpoch=Guid.NewGuid()},
            owner with {AnnexNumber="1"},owner with {ObjectId=9+owner.ObjectId}})
            Assert.False(original.IsStandaloneCompanySupplier(denied));
        Assert.False(Existing(null).IsStandaloneCompanySupplier(owner));
        Assert.False(Existing(15,100).IsStandaloneCompanySupplier(owner));
        Assert.False(Existing(15,locked:true).IsStandaloneCompanySupplier(owner));

        var writer=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,[original],Guid.NewGuid(),session,chosen,Guid.NewGuid(),[]);
        var native=original.WithConfirmed(SqlWriteValue.From(chosen.Id),original.Companion,chosen.Name);
        var previous=new CostMaterialsPosition(raw.PositionId,raw.Identity.SystemId,null,(string)raw.Identity.Name.Value!,
            (string)raw.Identity.Unit.Value!,3m,7m,4m,null,raw.SupplierName!,"","",false){NativeProcurementId=raw.ProcurementId};
        previous=previous.CaptureNativeSaleInputs(3d,7d).CaptureNativeCostInputs(4d,null,true,13);
        var current=Assert.IsType<CostMaterialsPosition>(previous.ConfirmProcurementReadback(original,native,
            previous.NativeReadValues!.Value,SqlWriteValue.From(4d)));
        Assert.True(current.SameNativeSaleInputs(previous));Assert.Equal(chosen.Name,current.Supplier);
        Assert.Null(previous.ConfirmProcurementReadback(original,Existing(16),previous.NativeReadValues!.Value,SqlWriteValue.From(4d)));
        Assert.Null(previous.ConfirmProcurementReadback(original,native,previous.NativeReadValues!.Value,SqlWriteValue.From(4.01d)));

        var receipt=Receipt(writer);
        Assert.Throws<InvalidOperationException>(()=>writer.CreateInverse(Guid.NewGuid(),new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid()));
        var undo=writer.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        foreach(var op in new[]{writer,undo})
        {
            var r=Receipt(op);var values=r.Changes.ToDictionary(c=>c.Target,c=>c.After);
            Assert.Equal(2,values.Count);Assert.All(values.Keys,k=>Assert.Equal(raw.ProcurementId,k.Id));
            Assert.Contains(op.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,owner.ContractId,"company_id") &&
                e.Expected.MatchesNative(owner.CompanyId));
            Assert.Same(values,op.MatchOwnedMaterialReceipt(owner.ContractId,nonce,epoch,session,r,()=>values));
            Assert.Null(op.MatchOwnedMaterialReceipt(owner.ContractId,nonce,epoch,Guid.NewGuid(),r,()=>values));
            values.Remove(values.Keys.First());Assert.Null(op.MatchOwnedMaterialReceipt(owner.ContractId,nonce,epoch,session,r,()=>values));
        }
        var restored=Assert.IsType<CostMaterialsPosition>(current.ConfirmProcurementReadback(native,original,
            current.NativeReadValues!.Value,SqlWriteValue.From(4d)));
        Assert.True(previous.SameNativeInputs(restored));Assert.Equal(previous.Supplier,restored.Supplier);
        static SqlWriteReceipt Receipt(SqlProcurementFieldCommand command)=>new(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
    }

    [Fact]
    public void BoundedPhysicalPairsShareOneSelectedSnapshotAndRejectPartialDuplicateSwappedOrForeignKeys()
    {
        var roots=new Dictionary<long,long>{{1,21},{2,22}};
        bool Decodes(params (long Position,long? Plan)[] rows)
        {
            using var dt=new DataTable();dt.Columns.Add("id",typeof(long));dt.Columns.Add("extra",typeof(string));
            dt.Columns.Add("procurement",typeof(long));
            foreach(var (id,plan) in rows)dt.Rows.Add(id,DBNull.Value,(object?)plan??DBNull.Value);
            using var reader=dt.CreateDataReader();
            return SqlFinancialGraphCommand.DecodeExactIndependentCompanyRows(reader,[2,1],confirmedSupplierRoots:roots);
        }
        Assert.True(Decodes((1,21),(2,22)));Assert.True(Decodes((2,22),(1,21)));
        Assert.False(Decodes((1,21)));Assert.False(Decodes((1,21),(2,null)));
        Assert.False(Decodes((1,21),(1,29),(2,22)));Assert.False(Decodes((1,21),(3,22)));
        Assert.False(Decodes((1,22),(2,21)));Assert.False(Decodes((1,21),(2,21)));
        var query=SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:2,confirmedSupplierRoots:true);
        var ordinary=SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:2);
        Assert.Equal(ordinary.Replace("SELECT p.id,p.extra_json","SELECT p.id,p.extra_json,pr.id")
            .Replace("AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)","").Trim(),
            query.Replace("CROSS APPLY (SELECT TOP(2) native.id FROM dbo.procurement native WHERE native.position_id=p.id) pr","").Trim());
        Assert.Contains("p.id IN (@root0,@root1)",query);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:2,confirmedSupplierRoots:true));
        // Selected supplier ACKs now share one bounded packet (not only two roots).
        var three=new Dictionary<long,long>{{1,21},{2,22},{3,23}};
        bool DecodesThree(params (long Position,long? Plan)[] rows)
        {
            using var dt=new DataTable();dt.Columns.Add("id",typeof(long));dt.Columns.Add("extra",typeof(string));
            dt.Columns.Add("procurement",typeof(long));
            foreach(var (id,plan) in rows)dt.Rows.Add(id,DBNull.Value,(object?)plan??DBNull.Value);
            using var reader=dt.CreateDataReader();
            return SqlFinancialGraphCommand.DecodeExactIndependentCompanyRows(reader,[3,2,1],confirmedSupplierRoots:three);
        }
        Assert.True(DecodesThree((2,22),(1,21),(3,23)));
        Assert.False(DecodesThree((2,22),(1,21)));
        Assert.False(DecodesThree((2,23),(1,21),(3,22)));
        Assert.False(DecodesThree((2,22),(1,21),(3,23),(3,24)));
        Assert.Contains("p.id IN (@root0,@root1,@root2)",SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:3,confirmedSupplierRoots:true));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:0,confirmedSupplierRoots:true));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:SqlWriteQueueMode.MaxPendingCommands+1,confirmedSupplierRoots:true));
    }

    [Fact]
    public void AddressedReadUsesExistingExactSnapshotRangeAndNeverAdmitsShipmentsActsOrAnotherProcurement()
    {
        var sql=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:false,exactPosition:true,retainedRootPlan:true);
        foreach(var guard in new[]{"p.id=@position","c.company_id=@company","c.locked=0","pr.id<>@retainedRootPlan",
            "dbo.shipment_lines","dbo.act_lines","dbo.movements","linked.base_contract_id=c.id","linked.stage_of=c.id"})
            Assert.Contains(guard,sql);
        Assert.DoesNotContain("HOLDLOCK",sql);
        var route=AppResourceSource.ReadSource("EstimateView.ScopedMaterialsAckReadback.cs");
        Assert.Contains("ConfirmedCompanySupplierRoots(before.Identity,native,before.IndependentCompanyQuantities)",route);
        Assert.Contains("!tabQuantities.SetEquals(priorQuantities)",route);
        Assert.Contains("!priorQuantities.SetEquals(freshQuantities)",route);
        Assert.Contains("confirmedRoots.Count>1 && transition is null",route);
        Assert.Contains("ids.ToArray(),token,confirmedRoots)",route);
        Assert.Contains("row.ConfirmProcurementReadback(prior,current,sale,plan)",route);
    }
}
