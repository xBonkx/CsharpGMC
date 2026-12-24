using System.Data;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSectionOrderTerminalTests
{
    [Fact]
    public void LiveLabelPermissionIsSeparateFromFinancialAndDestructiveAdmission()
    {
        var labels = SqlSectionOrderOriginal.RenameOrderIdentitySql;
        var structural = SqlSectionOrderOriginal.OwnedIdentitySql;
        Assert.DoesNotContain("a.signed", labels);
        Assert.DoesNotContain("c.stage_sum IS NULL", labels);
        Assert.Contains("a.signed<>0", structural);
        Assert.Contains("c.stage_sum IS NULL", structural);
        Assert.Contains("r.agreement_id IS NULL AND r.base_contract_id IS NULL", labels);
        Assert.DoesNotContain("r.agreement_id IS NULL AND r.base_contract_id IS NULL", structural);
        foreach (var sql in new[] { labels, structural })
        {
            Assert.Contains("c.locked=0", sql);
            Assert.Contains("o.archived=0", sql);
            Assert.Contains("c.stage_rest=0", sql);
            Assert.Contains("pm.protocol_version=2", sql);
            Assert.Contains("ml.agreement_id<>c.agreement_id", sql);
            Assert.Contains("src.system_id<>sy.stage_sys_src", sql);
            Assert.Contains("child.contract_id<>c.id", sql);
            Assert.Contains("gmc_kp_archived:", sql);
        }
        // Only a valid direct parent/physical stage may own a foreign root KS line.
        Assert.Contains("owner.stage_of=d.id", labels);
        Assert.Contains("d.stage_of=owner.id", labels);
        Assert.Contains("p.parent_id IS NULL", labels);
        var reparent = Source("SqlSectionOrderCommand.Reparent.cs");
        Assert.Contains("SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, original.ContractId)", reparent);
        Assert.Contains("RequireNoReparentLinks(conn, tx, moving.Id)", reparent);
    }

    [Fact]
    public void SectionOrderProvesTheCompleteNativeTreeAfterItsSingleJournalWriteIncludingNoOp()
    {
        var source = Source("SqlSectionOrderCommand.cs");
        var core = source[source.IndexOf("private SqlWriteReceipt ApplyCore", StringComparison.Ordinal)..];
        var write = core.IndexOf("SqlScopedOrderWrite.Apply(", StringComparison.Ordinal);
        var journal = core.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", StringComparison.Ordinal);
        var terminal = core.IndexOf("var confirmed=SqlSectionOrderOriginal.Read", StringComparison.Ordinal);
        Assert.True(write >= 0 && journal > write && terminal > journal);
        Assert.Equal(1, core.Split("SqlWriteReceiptStore.Record(", StringSplitOptions.None).Length - 1);
        Assert.Contains("if(recordBeforeTerminalProof || receipt.Changes.Any", core);
        Assert.Contains("!original.Advance(receipt).SameScope(confirmed)", core);
        Assert.Contains("!current.Collateral!.SequenceEqual(confirmed.Collateral!)", core);
        Assert.Contains("Section reparent owner changed after the journal.", core[terminal..]);
        Assert.Contains("RequireNoReparentLinks(conn,tx,parent.Target.Id)",core[terminal..]);
        Assert.Contains("RequireReparentMembership(conn,tx,parent.Target.Id)",core[terminal..]);
        var executor = Source("SqlWriteExecutor.cs");
        var dispatch = executor.IndexOf("sectionOrder.ApplyAndRecordOwned(conn, tx, intent)", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < executor.IndexOf("var receipt = adapter.Apply(", StringComparison.Ordinal));
        // The extra signed-act permission belongs only to label/order readers.
        Assert.Contains("SqlSectionOrderOriginal.RenameOrderIdentitySql", Source("SqlSectionRenameCommand.cs"));
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql", Source("SqlPositionOrderCommand.cs"));
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql", Source("SqlRootPositionInsertCommand.cs"));
    }

    [Fact]
    public void PhysicalStagePositionOrderUsesTheSharedAllocationReadAfterItsOnlyJournal()
    {
        var source=Source("SqlPositionOrderCommand.cs");
        var core=source[source.IndexOf("private SqlWriteReceipt ApplyCore",StringComparison.Ordinal)..];
        var write=core.IndexOf("SqlScopedOrderWrite.Apply(",StringComparison.Ordinal);
        var journal=core.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var terminal=core.IndexOf("var terminal=ReadCurrent()",StringComparison.Ordinal);
        Assert.True(write>=0 && journal>write && terminal>journal);
        Assert.Contains("original.Identity.StageOf.HasValue ? original.Identity : null",core);
        Assert.Contains("before.StageAllocationDigest is null || before.StageAllocationDigest!=terminal.StageAllocationDigest",core);
        Assert.Contains("SqlSystemCopyCommand.AppendAllocationsRead(cmd,stageAllocationOwner,selectedStageOnly:true)",source);
        Assert.Contains("SqlStageCreationCommand.ReadRestDigestResults(reader,token)",source);
        Assert.Contains("IsPlainColorOrder || original.Identity.StageOf.HasValue",source);
        var allocations=Source("SqlSystemCopyCommand.Allocations.cs");
        Assert.Contains("AppendAllocationsRead(cmd, owner, destination)",allocations);
        Assert.Contains("selectedStageOnly ? \" AND id=@stage\" : \"\"",allocations);
        Assert.Contains("p.stage_src,p.qty,p.out_of_kp",allocations);
        Assert.Contains("src.system_id,src.parent_id,src.qty,src.out_of_kp",allocations);
        var executor=Source("SqlWriteExecutor.cs");
        var dispatch=executor.IndexOf("positionOrder.ApplyAndRecordOwned(conn, tx, intent)",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && dispatch<executor.IndexOf("var receipt = adapter.Apply(",StringComparison.Ordinal));
    }

    [Fact]
    public void NativeOrderCollateralDistinguishesNamesNullsTextAndFloatBits()
    {
        static SqlSectionOrderOriginal.CollateralEntry Read(long id, string? name, double? smr,
            string? heading, string? number)
        {
            using var table = new DataTable();
            table.Columns.Add("id", typeof(long));
            for (var i = 1; i < 4; i++) table.Columns.Add($"key{i}", typeof(int));
            table.Columns.Add("smr_amount", typeof(double));
            table.Columns.Add("heading", typeof(string));
            table.Columns.Add("source_num", typeof(string));
            table.Columns.Add("name", typeof(string));
            table.Rows.Add(id, 0, 0, 0, smr, heading, number, name);
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return SqlSectionOrderOriginal.ReadCollateral(reader);
        }
        var before = Read(7, "Вентиляция ", 0d, "", null);
        Assert.Equal(before, Read(7, "Вентиляция ", 0d, "", null));
        Assert.NotEqual(before, Read(8, "Вентиляция ", 0d, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция", 0d, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", null, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", double.Epsilon, "", null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", 0d, null, null));
        Assert.NotEqual(before, Read(7, "Вентиляция ", 0d, "", ""));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ReparentPinsDisplayedSubsectionMembershipAcrossItsOwnInverse(int count)
    {
        const int from=2,to=3,sub=12;
        var owner=new SqlSectionIdentity(1,1,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var rows=new List<GmcSmeta.Core.Domain.EstimateRow>();
        foreach(var id in new[]{from,sub,to})
        {
            rows.Add(new(GmcSmeta.Core.Domain.RowKind.System,id==sub?1:0,rows.Count,id,false,"","Раздел","",0,0,0,null,false,"")
                { SystemId=id, ParentSystemId=id==sub?from:null });
            if(id==sub) for(var j=0;j<count;j++)
                rows.Add(new(GmcSmeta.Core.Domain.RowKind.Position,2,rows.Count,100+j,false,"","Строка","шт",1,1,1,null,false,""){ SystemId=sub });
        }
        var positions=rows.Where(r=>!r.IsSystem).ToArray();
        var doc=new GmcSmeta.Core.Domain.EstimateDocument(1,"","","","","",22,false,false,"",3,count,rows,positions,
            new(1,"kp","",22,0,0,0,0,0,count)) {
            NativeSectionOrders=new Dictionary<int,int?>{[from]=0,[sub]=1,[to]=2},
            NativeSectionSources=new Dictionary<int,long?>{[from]=null,[sub]=null,[to]=null},
            NativePositionOrders=positions.ToDictionary(r=>r.Id,r=>(sub,(int?)null,(int?)r.SortKey,(long?)null,(bool?)false))
        };
        var tree=SqlSectionOrderOriginal.FromDisplayed(owner,doc);
        var members=SqlPositionOrderOriginal.FromDisplayed(owner,doc,sub,minEntries:0).Entries;
        if(count<2) Assert.Throws<SqlWriteDependencyException>(()=>SqlPositionOrderOriginal.FromDisplayed(owner,doc,sub));
        var session=Guid.NewGuid();
        var command=SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(Guid.NewGuid().ToString("N"),tree,
            Guid.NewGuid(),session,Guid.NewGuid(),sub,to,null,members);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=command.CreateInverse(session,result,Guid.NewGuid());
        var proof=command.Intent.Expectations.Single(x=>x.Target.Field=="reparent_members");
        Assert.Equal(proof,undo.Intent.Expectations.Single(x=>x.Target==proof.Target));
        Assert.Equal(SqlWriteValue.From(SqlActSignatureCommand.Digest(members)),proof.Expected);
        var peer=members.Append(new(999,null,99)).ToArray();
        Assert.NotEqual(SqlWriteValue.From(SqlActSignatureCommand.Digest(peer)),proof.Expected);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
    }

    private static string Source(string name, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db", name)));
}
