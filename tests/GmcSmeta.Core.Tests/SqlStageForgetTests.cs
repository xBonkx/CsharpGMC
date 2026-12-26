using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageForgetTests
{
    private const string Snapshot="""
        {"contracts":[{"id":31,"object_id":15,"kind":"kp","locked":false,"stage_of":20,"stage_no":1,
        "stage_rest":false,"company_id":null,"agreement_id":null,"base_contract_id":null,"stage_sum":null,
        "annex_number":"","form":"kp","smr_mode":"sum","smr_amount":0,"transport_amount":0,"pnr_amount":0,
        "discount_percent":0,"transport_cost":null,"pnr_cost":null,"consumables_cost":null,"other_cost":null,
        "reserve_cost":null,"declared_material":null,"declared_total":null}],"systems":[],"positions":[],"acts":[]}
        """;
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid(),epoch=Guid.NewGuid();
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static string NativeDigest(string payload)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(payload)));

    [Theory]
    [InlineData("", "", true)]
    [InlineData("\"stage_rest\":false","\"stage_rest\":true",false)]
    [InlineData("\"locked\":false","\"locked\":true",false)]
    [InlineData("\"agreement_id\":null","\"agreement_id\":52",false)]
    [InlineData("\"company_id\":null","\"company_id\":9",true)]
    [InlineData("\"company_id\":null","\"company_id\":0",false)]
    [InlineData("\"company_id\":null","\"company_id\":-9",false)]
    [InlineData("\"stage_sum\":null","\"stage_sum\":0",false)]
    [InlineData("\"form\":\"kp\"","\"form\":\"r4\"",false)]
    [InlineData("\"pnr_amount\":0","\"pnr_amount\":0.01",false)]
    [InlineData("\"declared_total\":null","\"declared_total\":0",false)]
    [InlineData("\"acts\":[]","\"acts\":[{\"id\":99}]",false)]
    public void OnlyEmptyOrdinaryUnsignedStageSnapshotCanUseExplicitForget(string from,string to,bool accepted)
    {
        var payload=from.Length==0?Snapshot:Snapshot.Replace(from,to,StringComparison.Ordinal);
        using var root=JsonDocument.Parse(payload);
        if(accepted)
        {
            var shape=SqlServerTrash.RequireStageForgetEnvelope(root.RootElement);
            Assert.Equal((31L,20L,15L),(shape.OldId,shape.Parent,shape.ObjectId));
            Assert.Empty(shape.Systems); Assert.Empty(shape.Positions); Assert.False(shape.HasNonzeroQuantity);
            var expectedCompany=to=="\"company_id\":9"?(long?)9:null;
            Assert.Equal(expectedCompany,shape.CompanyId);
            Assert.Equal(expectedCompany is long id?new[]{id}:Array.Empty<long>(),
                SqlServerTrash.DirectoryReferences(root.RootElement)["companies"]);
            Assert.Throws<InvalidOperationException>(()=>TrashRestoreSafety.ValidateForget(root.RootElement,"contract"));
        }
        else Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.RequireStageForgetEnvelope(root.RootElement));
    }

    private static string WithRows()=>Snapshot.Replace("\"systems\":[]","""
        "systems":[{"id":42,"contract_id":31,"parent_id":null,"stage_sys_src":null,"smr_amount":0},
                   {"id":31,"contract_id":31,"parent_id":null,"stage_sys_src":null,"smr_amount":null}]
        """).Replace("\"positions\":[]","""
        "positions":[{"id":42,"system_id":42,"parent_id":null,"stage_src":null,"qty":0,"area_manual":null,
            "extra_json":"{}","formulas":"","out_of_kp":false,"price":100,"purchase_price":54.375,
            "work_price":2.5,"work_sell":null,"work_cost":2},
            {"id":19,"system_id":31,"parent_id":null,"stage_src":null,"qty":null,"area_manual":null,
            "extra_json":null,"formulas":"{}","out_of_kp":false,"price":null,"purchase_price":null,
            "work_price":null,"work_sell":null,"work_cost":null}]
        """);

    [Theory]
    [InlineData("", "",true)]
    [InlineData("\"qty\":0","\"qty\":0.000000001",true)]
    [InlineData("\"qty\":0","\"qty\":-1",false)]
    [InlineData("\"company_id\":null","\"company_id\":9",true)]
    [InlineData("\"qty\":0","\"qty\":1e309",false)]
    [InlineData("\"stage_src\":null","\"stage_src\":87",false)]
    [InlineData("\"stage_sys_src\":null","\"stage_sys_src\":83",false)]
    [InlineData("\"area_manual\":null","\"area_manual\":0",false)]
    [InlineData("\"out_of_kp\":false","\"out_of_kp\":true",false)]
    [InlineData("\"formulas\":\"\"","\"formulas\":\"{\\\"qty\\\":\\\"0\\\"}\"",false)]
    [InlineData("\"work_price\":2.5","\"work_price\":1e309",false)]
    [InlineData("\"system_id\":42","\"system_id\":83",false)]
    [InlineData("\"id\":19","\"id\":42",false)]
    public void IndependentFlatRowsKeepActualIdsAndDistinguishLiteralNonzeroQuantities(string from,string to,bool accepted)
    {
        var payload=WithRows();
        if(from.Length!=0) { Assert.Contains(from,payload); payload=payload.Replace(from,to,StringComparison.Ordinal); }
        using var root=JsonDocument.Parse(payload);
        if(accepted)
        {
            var shape=SqlServerTrash.RequireStageForgetEnvelope(root.RootElement);
            Assert.Equal(new[]{31L,42L},shape.Systems);
            Assert.Equal(new[]{19L,42L},shape.Positions);
            Assert.Equal((31L,20L,15L),(shape.OldId,shape.Parent,shape.ObjectId));
            Assert.Equal(from=="\"qty\":0",shape.HasNonzeroQuantity);
            Assert.Equal(to=="\"company_id\":9"?(long?)9:null,shape.CompanyId);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))),
                SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,NativeDigest(payload)));
        }
        else if(from=="\"id\":19") Assert.Throws<InvalidDataException>(()=>SqlServerTrash.RequireStageForgetEnvelope(root.RootElement));
        else Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.RequireStageForgetEnvelope(root.RootElement));
    }

    private static string WithDirectFamily()=>WithRows()
        .Replace("\"id\":31,\"contract_id\":31,\"parent_id\":null","\"id\":31,\"contract_id\":31,\"parent_id\":42",StringComparison.Ordinal)
        .Replace("\"id\":42,\"system_id\":42,\"parent_id\":null","\"id\":42,\"system_id\":31,\"parent_id\":null",StringComparison.Ordinal)
        .Replace("\"id\":19,\"system_id\":31,\"parent_id\":null","\"id\":19,\"system_id\":31,\"parent_id\":42",StringComparison.Ordinal);

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void DirectIndependentFamiliesWithSubsectionsAndCompanyKeepAllExactPhysicalIds(bool company,bool nonzero)
    {
        var payload=WithDirectFamily();
        if(company) payload=payload.Replace("\"company_id\":null","\"company_id\":9",StringComparison.Ordinal);
        if(nonzero) payload=payload.Replace("\"qty\":0","\"qty\":2.67543249",StringComparison.Ordinal);
        using var root=JsonDocument.Parse(payload);
        var shape=SqlServerTrash.RequireStageForgetEnvelope(root.RootElement);
        Assert.Equal(company?(long?)9:null,shape.CompanyId);
        Assert.Equal(nonzero,shape.HasNonzeroQuantity);
        Assert.Equal(new[]{31L,42L},shape.Systems);
        Assert.Equal(new[]{19L,42L},shape.Positions); // distinct table namespaces may overlap
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))),
            SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,NativeDigest(payload)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,NativeDigest(payload+" ")));
        void Refuse(string altered)
        {
            using var invalid=JsonDocument.Parse(altered);
            Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.RequireStageForgetEnvelope(invalid.RootElement));
        }
        // Same contract alone is not proof of the component's physical system.
        Refuse(payload.Replace("\"id\":19,\"system_id\":31","\"id\":19,\"system_id\":42",StringComparison.Ordinal));
        Refuse(payload.Replace("\"id\":19,\"system_id\":31,\"parent_id\":42,\"stage_src\":null",
            "\"id\":19,\"system_id\":31,\"parent_id\":42,\"stage_src\":99",StringComparison.Ordinal));
        Refuse(payload.Replace("\"price\":null","\"price\":1",StringComparison.Ordinal)); // noncanonical child sale
        Refuse(payload.Replace("\"id\":42,\"system_id\":31,\"parent_id\":null",
            "\"id\":42,\"system_id\":31,\"parent_id\":19",StringComparison.Ordinal)); // cycle
        // Even acyclic deeper physical descendants are outside the current model.
        var nested=System.Text.Json.Nodes.JsonNode.Parse(payload)!.AsObject();
        var child=nested["positions"]![1]!.DeepClone(); child["id"]=20; child["parent_id"]=19;
        nested["positions"]!.AsArray().Add(child);
        Refuse(nested.ToJsonString());
        var nestedSection=System.Text.Json.Nodes.JsonNode.Parse(payload)!.AsObject();
        var subsection=nestedSection["systems"]![1]!.DeepClone(); subsection["id"]=43; subsection["parent_id"]=31;
        nestedSection["systems"]!.AsArray().Add(subsection);
        Refuse(nestedSection.ToJsonString());
    }

    [Fact]
    public void RemovedRowProofUsesAllEstablishedIncomingEdgesAndPhysicalPksWithoutAnyMutationOrFakeMap()
    {
        var sql=SqlKpCopyUndoSql.RemovedStageRowsSql;
        Assert.Contains("INSERT @systems SELECT id FROM OPENJSON(@systemsJson)",sql);
        Assert.Contains("INSERT @positions SELECT id FROM OPENJSON(@positionsJson)",sql);
        Assert.Contains("JOIN @systems m ON d.[parent_id]=m.id",sql);
        Assert.Contains("JOIN @systems m ON d.[stage_sys_src]=m.id",sql);
        Assert.Contains("JOIN @positions m ON d.[parent_id]=m.id",sql);
        Assert.Contains("JOIN @positions m ON d.[stage_src]=m.id",sql);
        Assert.Contains("dbo.act_lines d WITH (ROWLOCK,HOLDLOCK,FORCESEEK)",sql);
        Assert.Contains("dbo.procurement d WITH (ROWLOCK,HOLDLOCK,FORCESEEK)",sql);
        Assert.Contains("dbo.shipment_lines d WITH (ROWLOCK,HOLDLOCK,FORCESEEK)",sql);
        Assert.Contains("dbo.movements d WITH (ROWLOCK,HOLDLOCK,FORCESEEK)",sql);
        Assert.Contains("JOIN dbo.systems d WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON d.id=m.id",sql);
        Assert.Contains("JOIN dbo.positions d WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON d.id=m.id",sql);
        Assert.Contains("m2_sys",sql);
        Assert.DoesNotContain("@expectedPositions",sql);
        Assert.DoesNotContain("DELETE ",sql);
        Assert.DoesNotContain("UPDATE ",sql);
        var probes=sql[sql.IndexOf("IF EXISTS(",StringComparison.Ordinal)..];
        Assert.EndsWith(probes,SqlKpCopyUndoSql.SystemDependencySql(removed:true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameExactOldStageDeletionReceiptAndEpochAreRequiredWithoutReconstructingTheOldIntent(bool company)
    {
        var payload=company?Snapshot.Replace("\"company_id\":null","\"company_id\":9"):Snapshot;
        using var root=JsonDocument.Parse(payload);
        var native=NativeDigest(payload);
        var digest=SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,native);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))),digest);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,NativeDigest(payload+" ")));
        const string prefix="Объект: КП — Этап";
        var marker=$"{prefix} | S1:{operation:N}:trash:17";
        Assert.Equal(operation,SqlServerTrash.StageForgetOperation(marker,17,prefix));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.StageForgetOperation(marker+" ",17,prefix));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.StageForgetOperation(marker,18,prefix));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.StageForgetOperation(marker,17,"Другой объект: КП — Этап"));
        var old=new SqlWriteIntent(operation,session,SqlStageDeleteCommand.FixtureKind,[
            new(new(SqlWriteEntity.Contract,31,"stage_exists"),V(true),V(false)),
            new(new(SqlWriteEntity.Contract,31,"stage_trash_snapshot"),V(null),V(digest)),
            new(new(SqlWriteEntity.Contract,20,"stage_membership"),V(new string('A',64)),V(new string('B',64)))
        ],[new(new(SqlWriteEntity.Contract,20,"stage_delete_snapshot"),V("unavailable previous full graph"))],protocolEpoch:epoch);
        var ack=new SqlWriteReceipt(old,old.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var receipt=SqlWriteReceiptCodec.Encode(ack); var notification=SqlWriteNotificationCodec.Encode(ack,epoch);
        SqlServerTrash.RequireStageForgetReceipt(receipt,notification,operation,session,epoch,old.RequestFingerprint,31,20,digest);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            operation,session,epoch,old.RequestFingerprint,31,20,new string('C',64)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            operation,session,epoch,old.RequestFingerprint,31,21,digest));
        Assert.Throws<InvalidDataException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            operation,session,Guid.NewGuid(),old.RequestFingerprint,31,20,digest));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            Guid.NewGuid(),session,epoch,old.RequestFingerprint,31,20,digest));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void NonzeroIndependentStageRequiresImmutableLastStageDeletionWithoutAnyParentMoneyWrite(bool company,bool family)
    {
        var payload=(family?WithDirectFamily():WithRows()).Replace("\"qty\":0","\"qty\":2.67543249",StringComparison.Ordinal);
        if(company) payload=payload.Replace("\"company_id\":null","\"company_id\":9",StringComparison.Ordinal);
        using var root=JsonDocument.Parse(payload);
        var shape=SqlServerTrash.RequireStageForgetEnvelope(root.RootElement);
        Assert.True(shape.HasNonzeroQuantity);
        var digest=SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,NativeDigest(payload));
        var old=new SqlWriteIntent(operation,session,SqlStageDeleteCommand.FixtureKind,[
            new(new(SqlWriteEntity.Contract,31,"stage_exists"),V(true),V(false)),
            new(new(SqlWriteEntity.Contract,31,"stage_trash_snapshot"),V(null),V(digest)),
            new(new(SqlWriteEntity.Contract,20,"stage_membership"),V(SqlStageDeleteCommand.MembershipIds([31])),V(SqlStageDeleteCommand.MembershipIds([])))
        ],[new(new(SqlWriteEntity.Contract,20,"stage_delete_snapshot"),V("unavailable previous full graph"))],protocolEpoch:epoch);
        var ack=new SqlWriteReceipt(old,old.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var deletion=SqlServerTrash.RequireStageForgetReceipt(SqlWriteReceiptCodec.Encode(ack),SqlWriteNotificationCodec.Encode(ack,epoch),
            operation,session,epoch,old.RequestFingerprint,31,20,digest);
        var snapshot=new SqlStageRestoreCommand.Snapshot(17,31,20,15,1,"Этап","sum",0m,0m,new string('D',64),null){CompanyId=shape.CompanyId};
        var group=new SqlStageCreationCommand.Original(epoch,20,15,null,"КП","header",[],false,null);
        // Current independent parent amounts need not be zero. Their exact
        // current image is retained; no historical amounts are fabricated.
        var current=new SqlStageRestoreCommand.Original(snapshot,group,new(V("sum"),V(125.25d),V(75.5d),[],false),[],"distribution",0,0,[],[]);
        SqlServerTrash.RequireIndependentStageDeletion(shape,deletion,current);
        var proof=new SqlServerTrash.StageForgetBasis(current,NativeDigest(payload),operation,session,old.RequestFingerprint,root.RootElement,deletion);
        SqlServerTrash.RequireSameStageForget(proof,proof);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireSameStageForget(proof,
            proof with { Stage=current with { Money=current.Money with { Smr=V(125.26d) } } }));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireSameStageForget(proof,
            proof with { Stage=current with { Money=current.Money with { ParentPnr=V(0.01d) } } }));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,
            deletion with { RecomputedParent=true },current));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,
            deletion with { BeforeMembership=SqlStageDeleteCommand.MembershipIds([31,32]) },current));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,
            deletion with { AfterMembership=SqlStageDeleteCommand.MembershipIds([32]) },current));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,deletion,
            current with { Group=group with { Members=[new(32,2,true,false,"Остаток",false)] } }));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,deletion,
            current with { Parts=[new SqlServerStages.ParentMoneyPart(32,0,0)] }));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,deletion,
            current with { Money=current.Money with { HasProtectedDocuments=true } }));
    }

    [Theory]
    [InlineData(null,1)]
    [InlineData(9L,1)]
    [InlineData(null,2)]
    [InlineData(9L,2)]
    public void NonzeroRetiredStageWithExactUnchangedOrdinarySiblingsCanForgetOnlyItsOwnSnapshot(long? company,int siblings)
    {
        var payload=WithDirectFamily().Replace("\"qty\":0","\"qty\":2.67543249",StringComparison.Ordinal);
        if(company is long companyId) payload=payload.Replace("\"company_id\":null",$"\"company_id\":{companyId}",StringComparison.Ordinal);
        using var root=JsonDocument.Parse(payload);
        var shape=SqlServerTrash.RequireStageForgetEnvelope(root.RootElement);
        Assert.True(shape.HasNonzeroQuantity);
        var digest=SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,NativeDigest(payload));
        var ids=Enumerable.Range(32,siblings).Select(i=>(long)i).ToArray();
        var before=SqlStageDeleteCommand.MembershipIds(ids.Append(31));var after=SqlStageDeleteCommand.MembershipIds(ids);
        var old=new SqlWriteIntent(operation,session,SqlStageDeleteCommand.FixtureKind,[
            new(new(SqlWriteEntity.Contract,31,"stage_exists"),V(true),V(false)),
            new(new(SqlWriteEntity.Contract,31,"stage_trash_snapshot"),V(null),V(digest)),
            new(new(SqlWriteEntity.Contract,20,"stage_membership"),V(before),V(after))
        ],[new(new(SqlWriteEntity.Contract,20,"stage_delete_snapshot"),V("unavailable previous full graph"))],protocolEpoch:epoch);
        var ack=new SqlWriteReceipt(old,old.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var deletion=SqlServerTrash.RequireStageForgetReceipt(SqlWriteReceiptCodec.Encode(ack),SqlWriteNotificationCodec.Encode(ack,epoch),
            operation,session,epoch,old.RequestFingerprint,31,20,digest);
        var snapshot=new SqlStageRestoreCommand.Snapshot(17,31,20,15,1,"Этап","sum",0m,0m,new string('D',64),null){CompanyId=company};
        var members=ids.Select((id,i)=>new SqlStageCreationCommand.Member(id,i+2,false,false,"Этап",false)).ToArray();
        var stages=ids.Select((id,i)=>new SqlStageTargetCommand.StageMoney(id,false,false,"kp",V(null),V("sum"),V(null),V(7.25d+i),V(2.5d),V(1d))).ToArray();
        var parts=ids.Select((id,i)=>new SqlServerStages.ParentMoneyPart(id,7.25m+i,2.5m)).ToArray();
        var group=new SqlStageCreationCommand.Original(epoch,20,15,null,"КП","header",members,false,null);
        var money=new SqlStageTargetCommand.NativeMoney(V("sum"),V(125.25d),V(75.5d),stages,false);
        var sums=SqlServerStages.TotalParentMoney(parts);
        var current=new SqlStageRestoreCommand.Original(snapshot,group,money,parts,"distribution",sums.Smr,sums.Transport,parts,[]);
        SqlServerTrash.RequireIndependentStageDeletion(shape,deletion,current);
        var proof=new SqlServerTrash.StageForgetBasis(current,NativeDigest(payload),operation,session,old.RequestFingerprint,root.RootElement,deletion);
        var entry=new SqlServerTrash.TrashEntry(17,"contract","Этап","Объект",2,DateTime.Today,"user"){StageOf=20};
        var forget=SqlTrashForgetCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),new(entry,snapshot.Digest,epoch,Stage:proof),Guid.NewGuid(),session);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Trash,17,"snapshot"),Assert.Single(forget.Intent.Changes).Target);
        foreach(var id in ids)Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,id,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),forget.PrepareScope(forget.Intent).Requests);
        void Refuse(SqlStageRestoreCommand.Original altered)=>Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,deletion,altered));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,deletion with{RecomputedParent=true},current));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(shape,deletion with{AfterMembership=SqlStageDeleteCommand.MembershipIds([])},current));
        Refuse(current with{Group=group with{Members=members.Select(m=>m with{Id=m.Id+100}).ToArray()},
            Money=money with{Stages=stages.Select(m=>m with{Id=m.Id+100}).ToArray()},
            Parts=parts.Select(m=>m with{Id=m.Id+100}).ToArray(),ExpectedParts=parts.Select(m=>m with{Id=m.Id+100}).ToArray()});
        Refuse(current with{Group=group with{Members=members.Skip(1).ToArray()}});
        Refuse(current with{Group=group with{AgreementId=99}});
        Refuse(current with{Snapshot=snapshot with{CompanyId=999}});
        Refuse(current with{Money=money with{HasProtectedDocuments=true}});
        Refuse(current with{Group=group with{Members=[members[0] with{Rest=true},..members.Skip(1)]}});
        Refuse(current with{Group=group with{Members=[members[0] with{Locked=true},..members.Skip(1)]}});
        Refuse(current with{Money=money with{Stages=[stages[0] with{Target=V(1d)},..stages.Skip(1)]}});
        Refuse(current with{Money=money with{Stages=[stages[0] with{Form="dns"},..stages.Skip(1)]}});
        Refuse(current with{Money=money with{Stages=[stages[0] with{Mode=V("percent")},..stages.Skip(1)]}});
        var wrongParts=new[]{parts[0] with{Smr=7.26m}}.Concat(parts.Skip(1)).ToArray();
        Refuse(current with{Parts=wrongParts,ExpectedParts=wrongParts});
        Refuse(current with{ExpectedParts=wrongParts});
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireSameStageForget(proof,
            proof with{Stage=current with{Money=money with{Stages=[stages[0] with{Pnr=V(1.00001d)},..stages.Skip(1)]}}}));
    }

    [Theory]
    [InlineData(null,false)]
    [InlineData(9L,false)]
    [InlineData(null,true)]
    [InlineData(9L,true)]
    public void ForgetWritesOnlyExactTrashRowAndSharesLiveGroupFences(long? company,bool family)
    {
        var payload=family?WithDirectFamily():Snapshot;
        if(company is long id) payload=payload.Replace("\"company_id\":null", $"\"company_id\":{id}");
        using var root=JsonDocument.Parse(payload);
        var snapshot=new SqlStageRestoreCommand.Snapshot(17,31,20,15,1,"Этап","sum",0m,0m,new string('D',64),null);
        var group=new SqlStageCreationCommand.Original(epoch,20,15,null,"КП","header",[],false,null);
        var stage=new SqlStageRestoreCommand.Original(snapshot,group,new(V("sum"),V(0d),V(0d),[],false),[],"distribution",0,0,[],[]);
        var proof=new SqlServerTrash.StageForgetBasis(stage,NativeDigest(payload),operation,session,new string('A',64),root.RootElement,
            new(SqlStageDeleteCommand.MembershipIds([31]),SqlStageDeleteCommand.MembershipIds([]),false));
        var entry=new SqlServerTrash.TrashEntry(17,"contract","Этап","Объект",family?2:0,DateTime.Today,"user") { StageOf=20 };
        var source=new SqlTrashForgetCommand.Original(entry,snapshot.Digest,epoch,Stage:proof);
        var command=SqlTrashForgetCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),source,Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Trash,17,"snapshot"),Assert.Single(command.Intent.Changes).Target);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,20,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            command.PrepareScope(command.Intent).Requests);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Trash,17,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
            command.PrepareScope(command.Intent).Requests);
        var companyScopes=command.PrepareScope(command.Intent).Requests
            .Where(r=>r.Key.Resource.StartsWith("GMC.SqlWrite.v2/Company/",StringComparison.Ordinal)).ToArray();
        if(company is long selected)
            Assert.Equal(new SqlWriteScopeRequest(new(SqlWriteEntity.Company,selected,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                Assert.Single(companyScopes));
        else Assert.Empty(companyScopes);
        Assert.Equal(company,proof.CompanyId);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireSameStageForget(proof,
            proof with { Stage=stage with { Group=group with { HeaderDigest="changed parent owner" } } }));
        Assert.Throws<ArgumentException>(()=>SqlTrashForgetCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),source with { Stage=null },Guid.NewGuid(),Guid.NewGuid()));
    }

    private SqlServerTrash.StageForgetBasis ChainMember(long oldId,int number,long trash,long audit,
        long[] before,long[] after,long live=90)
    {
        // Distinct exact ordinary rooted native snapshots. Use the existing
        // narrow envelope and original receipt codec, not a guessed witness.
        var node=System.Text.Json.Nodes.JsonNode.Parse(WithRows().Replace("\"qty\":0","\"qty\":2.5",StringComparison.Ordinal))!;
        var contract=node["contracts"]![0]!;
        contract["id"]=oldId;contract["stage_no"]=number;
        long offset=oldId*100;
        foreach(var row in node["systems"]!.AsArray())
        {
            var item=row??throw new InvalidDataException("missing test system");
            item["id"]=item["id"]!.GetValue<long>()+offset;
            item["contract_id"]=oldId;
        }
        foreach(var row in node["positions"]!.AsArray())
        {
            var item=row??throw new InvalidDataException("missing test position");
            item["id"]=item["id"]!.GetValue<long>()+offset;
            item["system_id"]=item["system_id"]!.GetValue<long>()+offset;
        }
        var root=JsonSerializer.SerializeToElement(node);
        var native=NativeDigest(root.GetRawText());
        var digest=SqlServerTrash.RequireStageForgetSourceDigest(root,native);
        var op=Guid.NewGuid();
        var intent=new SqlWriteIntent(op,session,SqlStageDeleteCommand.FixtureKind,[
            new(new(SqlWriteEntity.Contract,oldId,"stage_exists"),V(true),V(false)),
            new(new(SqlWriteEntity.Contract,oldId,"stage_trash_snapshot"),V(null),V(digest)),
            new(new(SqlWriteEntity.Contract,20,"stage_membership"),V(SqlStageDeleteCommand.MembershipIds(before)),
                V(SqlStageDeleteCommand.MembershipIds(after)))
        ],protocolEpoch:epoch);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var deletion=SqlServerTrash.RequireStageForgetReceipt(SqlWriteReceiptCodec.Encode(receipt),
            SqlWriteNotificationCodec.Encode(receipt,epoch),op,session,epoch,intent.RequestFingerprint,oldId,20,digest);
        var snapshot=new SqlStageRestoreCommand.Snapshot(trash,oldId,20,15,number,$"Stage {number}","sum",0,0,$"snapshot-{trash}",null);
        var group=new SqlStageCreationCommand.Original(epoch,20,15,null,"KP","header",[new(live,4,false,false,"retained",false)],false,null);
        var money=new SqlStageTargetCommand.NativeMoney(V("sum"),V(125d),V(75d),
            [new(live,false,false,"kp",V(null),V("sum"),V(null),V(7d),V(2d),V(1d))],false);
        SqlServerStages.ParentMoneyPart[] parts=[new(live,7,2)];
        var stage=new SqlStageRestoreCommand.Original(snapshot,group,money,parts,"distribution",7,2,parts,[],$"Stage {number}");
        return new(stage,native,op,session,intent.RequestFingerprint,root,deletion){DeleteAuditId=audit};
    }

    [Fact]
    public void NonzeroRetiredStagesMustHaveOneCompleteMembershipChainFromTheCurrentNativeFamily()
    {
        var a=ChainMember(31,1,17,101,[31,32,33,90],[32,33,90]);
        var b=ChainMember(32,2,18,104,[32,33,90],[33,90]);
        var c=ChainMember(33,3,19,109,[33,90],[90]);
        SqlServerTrash.RequireStageForgetChain([a,b,c]);
        SqlServerTrash.RequireStageForgetChain([c,a,b]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireIndependentStageDeletion(
            SqlServerTrash.RequireStageForgetEnvelope(a.Envelope),a.Deletion,a.Stage));
        void Refuse(params SqlServerTrash.StageForgetBasis[] broken)=>
            Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetChain(broken));
        Refuse(a,c);Refuse(a,b);Refuse(a,a,c);
        Refuse(a,b,c with{DeleteAuditId=102});
        Refuse(a,b with{DeleteAuditId=null},c);
        Refuse(a,b with{DeleteOperation=a.DeleteOperation},c);
        Refuse(a,b,c with{Deletion=c.Deletion with{RecomputedParent=true}});
        Refuse(a,b,c with{Deletion=c.Deletion with{BeforeMembership=SqlStageDeleteCommand.MembershipIds([90,911])}});
        Refuse(a,b,c with{Stage=c.Stage with{Money=c.Stage.Money with{ParentPnr=V(33d)}}});
        Refuse(a,b,c with{Stage=c.Stage with{Group=c.Stage.Group with{Members=[new(90,4,false,true,"locked",false)]}}});
        Refuse(a,b,c with{Stage=c.Stage with{Money=c.Stage.Money with{HasProtectedDocuments=true}}});
    }

    [Fact]
    public void StageChainUsesTheSameExactAtomicIntentAndLiveScopeFenceInEitherSelectionOrder()
    {
        var a=ChainMember(31,1,17,101,[31,32,90],[32,90]);
        var b=ChainMember(32,2,18,107,[32,90],[90]);
        SqlTrashForgetCommand.Original Original(SqlServerTrash.StageForgetBasis basis)=>
            new(new(basis.Stage.Snapshot.TrashId,"contract",basis.Stage.Snapshot.Name,"Object",2,DateTime.Today,"user")
                {StageOf=20,StageForgetCandidate=true},basis.Stage.Snapshot.Digest,epoch,Stage:basis);
        var nonce=Guid.NewGuid().ToString("N");var op=Guid.NewGuid();
        var command=SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,[Original(a),Original(b)],op,session);
        Assert.Equal(op,command.Intent.AtomicGroupId);
        Assert.Equal(new long[]{17,18},command.Intent.Changes.Select(c=>c.Target.Id));
        Assert.All(command.Intent.Changes,c=>{Assert.True(SqlTrashForgetCommand.IsTrashOnlyTarget(c.Target));Assert.Null(c.Desired.Value);});
        // SqlWriteIntent also retains every changed target's exact original,
        // in addition to the immutable deletion receipt/audit-basis witness.
        Assert.Equal(4,command.Intent.Expectations.Count);
        foreach(var basis in new[]{a,b})
        {
            var trash=Original(basis);
            var single=SqlTrashForgetCommand.CreateOwnedSchema32(nonce,trash,op,session);
            var actual=command.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.Trash&&
                e.Target.Id==trash.Entry.Id).ToArray();
            Assert.Equal(single.Intent.Expectations.ToArray(),actual);
            Assert.Equal(new[]{"snapshot","stage_forget_basis"},actual.Select(e=>e.Target.Field));
            Assert.Equal(SqlWriteValue.From(trash.Digest),actual[0].Expected);
            Assert.IsType<string>(actual[1].Expected.Value);
        }
        var anotherAudit=SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,
            [Original(a),Original(b with{DeleteAuditId=108})],op,session);
        Assert.NotEqual(command.Intent.RequestFingerprint,anotherAudit.Intent.RequestFingerprint);
        Assert.Equal(command.Intent.RequestFingerprint,
            SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,[Original(b),Original(a)],op,session).Intent.RequestFingerprint);
        var parent=new SqlWriteScopePlan([new(new(SqlWriteEntity.Contract,20,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)]);
        var peer=new SqlWriteScopePlan([new(new(SqlWriteEntity.Contract,90,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)]);
        Assert.True(command.PrepareScope(command.Intent).ConflictsWith(parent));
        Assert.True(command.PrepareScope(command.Intent).ConflictsWith(peer));
    }

    [Fact]
    public void ChainUsesSharedReadOnlyFamilyAndTheExistingTrashDeleteKernelBeforeOneTerminalReceipt()
    {
        var db=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var proof=File.ReadAllText(Path.Combine(db,"SqlServerTrash.StageForgetChain.cs"));
        Assert.Contains("SqlStageRestoreCommand.ReadFamilyForStageForget(conn,tx,records,forWrite,token)",proof);
        Assert.Contains("RequireStageForgetChain(reviewed)",proof);
        Assert.Contains("DeleteForgetRow(conn,tx,record.Entry.Id,ForgetMarker",proof);
        Assert.Contains("SqlStageDeleteCommand.MembershipIds(live)",proof);
        Assert.DoesNotContain("RefreshStageGroup(",proof);
        Assert.DoesNotContain("DELETE dbo.contracts",proof);
        Assert.DoesNotContain("Commit(",proof);
        var command=File.ReadAllText(Path.Combine(db,"SqlTrashForgetCommand.StageChain.cs"));
        Assert.Contains("ReadStageForgetChain(conn,tx,records,original.Epoch,true,default)",command);
        Assert.Contains("RequireSameStageChain(members,current)",command);
        Assert.Contains("ForgetStageChainCore(conn,tx,records,current,intent.OperationId)",command);
        Assert.Contains("ReadStageForgetChain(conn,tx,records,original.Epoch,true,token)",command);
        Assert.Contains("VerifyStageForgetExternal(conn,tx,proof)",command);
        Assert.DoesNotContain("SqlWriteReceiptStore.Record(",command);
        var executor=File.ReadAllText(Path.Combine(db,"SqlWriteExecutor.cs"));
        var apply=executor.IndexOf("var receipt = adapter.Apply",StringComparison.Ordinal);
        var journal=executor.IndexOf("SqlWriteReceiptStore.Record(",apply,StringComparison.Ordinal);
        var terminal=executor.IndexOf("trashForget.VerifyTerminalForget(conn, tx, default, forWrite: true);",journal,StringComparison.Ordinal);
        Assert.True(apply>=0&&journal>apply&&terminal>journal);
    }

    [Fact]
    public void SharedTerminalProofAndLegacyTrashDeletionRemainSeparate()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var proof=File.ReadAllText(Path.Combine(db,"SqlServerTrash.StageForget.cs"));
        Assert.Contains("SqlWriteNotificationCodec.Decode(notification,operation,session,epoch,requestHash,0)",proof);
        Assert.Contains("SqlServerWorkspace.SqlEmptyKpTrashCommand.ShapeSql(forWrite,present:false)",proof);
        Assert.Contains("SqlStageRestoreCommand.Read(conn,tx,record.Entry.Id,record,token,protectWholeGroup:true)",proof);
        Assert.Contains("SqlKpCopyUndoSql.RequireRemovedStageRows(conn,tx,oldId,shape.Systems,shape.Positions,token)",proof);
        Assert.Contains("if(forWrite) SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,oldId,shape.Positions,shape.Systems",proof);
        Assert.Contains("RequireIndependentStageDeletion(shape,deletion,stage)",proof);
        Assert.Contains("RequireCompleteSnapshotColumns(columns[table],SnapshotRows(root,table,columns[table]))",proof);
        Assert.Contains("(company_id=@company OR (company_id IS NULL AND @company IS NULL))",proof);
        Assert.Contains("owner.Parameters.Add(\"@company\",SqlDbType.BigInt).Value=(object?)shape.CompanyId??DBNull.Value",proof);
        var command=File.ReadAllText(Path.Combine(db,"SqlTrashForgetCommand.cs"));
        Assert.Contains("SqlStageRestoreCommand.LifecycleScopes(stage.Stage, restoring:false)",command);
        Assert.Contains("SqlServerTrash.VerifyStageForgetExternal(conn,tx,stage)",command);
        var core=File.ReadAllText(Path.Combine(db,"SqlServerTrashRestore.cs"));
        var forget=core[core.IndexOf("internal static bool ForgetCore",StringComparison.Ordinal)..core.IndexOf("public static int Purge",StringComparison.Ordinal)];
        Assert.Contains("TrashRestoreSafety.ValidateForget(root, kind)",forget);
        Assert.Contains("DELETE dbo.trash WHERE id=@id",forget);
        Assert.Contains("RequireIndependentStageDeletion(shape,stage.Deletion,stage.Stage)",forget);
        Assert.DoesNotContain("DELETE dbo.contracts",forget);
        var ui=File.ReadAllText(Path.Combine(app,"TrashWindow.xaml.cs"));
        Assert.Contains("row.Entry.StageForgetCandidate",ui);
        Assert.Contains("SqlTrashForgetCommand.CaptureOwnedEntryAsync",ui);
    }
}
