using System.Data;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageDeleteTerminalTests
{
    [Theory]
    [InlineData("SqlStageDeleteCommand.cs", "SqlServerStages.DeleteStageCore", "afterRefresh: record", "ReadDeletionProof(conn, tx, default, expectedTrashId: trash)", "stageDeletion.ApplyAndRecord")]
    [InlineData("SqlStageRestoreCommand.cs", "SqlServerTrash.RestoreCore", "recordStage: record", "restored.Id != ReadRestoredId(conn, tx, emitted: recorded.GeneratedIdentity)", "restoration.ApplyAndRecord")]
    [InlineData("SqlStageCreationCommand.cs", "SqlServerStages.ApplyCreateRest", "afterFinalWrite:", "SqlServerStages.VerifyCreatedStage", "stageRest.ApplyAndRecord")]
    public void LifecycleRecordsAtLastBusinessWriteBeforeNativeReadback(
        string file, string mutation, string hook, string proof, string dispatch)
    {
        var path = Path.GetDirectoryName(Source())!;
        var source = File.ReadAllText(Path.Combine(path, file));
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var record = source.IndexOf("SqlWriteReceiptStore.Record(", apply, StringComparison.Ordinal);
        var write = source.IndexOf(mutation, apply, StringComparison.Ordinal);
        var check = source.IndexOf(proof, write, StringComparison.Ordinal);
        Assert.True(record > apply && write > record && check > write);
        Assert.Contains(hook, source[write..check]);
        Assert.Single(source[apply..check].Split("SqlWriteReceiptStore.Record(").Skip(1));
        var executor = File.ReadAllText(Path.Combine(path, "SqlWriteExecutor.cs"));
        Assert.Contains(dispatch, executor[..executor.IndexOf("receipt = adapter.Apply", StringComparison.Ordinal)]);
    }

    [Fact]
    public void StageRestoreRecordsAfterTrashAndAuditButBeforeRestAndRemappedProof()
    {
        var path = Path.GetDirectoryName(Source())!;
        var restore = File.ReadAllText(Path.Combine(path, "SqlServerTrashRestore.cs")).Replace("\r\n", "\n");
        var refresh = restore.IndexOf("afterRefresh: scoped ? CompleteRestore : null", StringComparison.Ordinal);
        var verify = restore.IndexOf("VerifyRestoredRows(conn, tx, kind, restoredId, decoded, columns, procurementRestore)", refresh, StringComparison.Ordinal);
        var complete = restore.IndexOf("void CompleteRestore()", verify, StringComparison.Ordinal);
        var finalize = restore.IndexOf("auditId=CompleteRemappedSnapshot(",complete,StringComparison.Ordinal);
        var record = restore.IndexOf("recordStage?.Invoke(restoredId, RestoredObjectId(), auditId);",finalize,StringComparison.Ordinal);
        var kernel = restore.IndexOf("private static long CompleteRemappedSnapshot(",record,StringComparison.Ordinal);
        var trash = restore.IndexOf("DELETE dbo.trash WHERE id=@id",kernel,StringComparison.Ordinal);
        var audit = restore.IndexOf("return Log(",trash,StringComparison.Ordinal);
        Assert.True(refresh>=0&&verify>refresh&&complete>verify&&finalize>complete&&record>finalize&&kernel>record&&trash>kernel&&audit>trash);
        Assert.Contains("if (recordStandalone is not null)\n            recordStandalone(", restore[refresh..verify]);
        Assert.Contains("captureId:recordStandalone is not null || recordStage is not null",restore[finalize..record]);
    }

    [Fact]
    public void LinkedStageRestoreBindsGeneratedRootAndAuditToItsOwnReceiptAndCurrentParent()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var op=Guid.NewGuid();
        var snapshot=new SqlStageRestoreCommand.Snapshot(17,31,20,15,1,"Этап","sum",0,0,new string('D',64),null);
        var group=new SqlStageCreationCommand.Original(epoch,20,15,null,"КП","header",[],false,null);
        var stage=new SqlStageRestoreCommand.Original(snapshot,group,
            new(SqlWriteValue.From("sum"),SqlWriteValue.From(0d),SqlWriteValue.From(0d),[],false),[],
            "distribution",0,0,[],[],"Этап");
        var nonce=Guid.NewGuid().ToString("N");
        var command=SqlStageRestoreCommand.CreateOwnedSchema32(nonce,stage,op,session);
        var expected=new SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity(40,15,41);
        var payload=expected.Encode(command.Intent,nonce);
        Assert.Equal(expected,command.RequireRestoredIdentity(payload,payload));
        Assert.Throws<InvalidDataException>(()=>command.RequireRestoredIdentity(
            (expected with{ObjectId=9}).Encode(command.Intent,nonce)));
        Assert.Throws<InvalidDataException>(()=>command.RequireRestoredIdentity(
            (expected with{RootId=31}).Encode(command.Intent,nonce)));
        Assert.Throws<InvalidDataException>(()=>command.RequireRestoredIdentity(payload,
            (expected with{AuditId=42}).Encode(command.Intent,nonce)));
        var foreign=SqlStageRestoreCommand.CreateOwnedSchema32(nonce,stage,Guid.NewGuid(),session);
        Assert.Throws<InvalidDataException>(()=>foreign.RequireRestoredIdentity(payload));
        var company=SqlStageRestoreCommand.CreateOwnedSchema32(nonce,
            stage with { Snapshot=snapshot with { CompanyId=9 } },op,session);
        Assert.Throws<InvalidDataException>(()=>company.RequireRestoredIdentity(payload));
        var companyPayload=expected.Encode(company.Intent,nonce);
        Assert.Equal(expected,company.RequireRestoredIdentity(companyPayload));
        var otherCompany=SqlStageRestoreCommand.CreateOwnedSchema32(nonce,
            stage with { Snapshot=snapshot with { CompanyId=10 } },op,session);
        Assert.Throws<InvalidDataException>(()=>otherCompany.RequireRestoredIdentity(companyPayload));
        var adapter=File.ReadAllText(Path.Combine(Path.GetDirectoryName(Source())!,"SqlStageRestoreCommand.cs"));
        Assert.Contains("SqlWriteGeneratedIds.ReadPayload(conn,tx,Intent,RestoreIdentity.PayloadBytes,token)",adapter);
        Assert.Contains("JOIN dbo.change_log l ON l.id=i.[audit]",adapter);
        Assert.Contains("c.id=l.entity_id AND c.id=i.[root]",adapter);
        // Terminal and late readback use the same exact locator. Even a
        // coordinated change of both companies or reshaping of the parent
        // must not turn the old native receipt into a different owner.
        var locator=adapter[adapter.IndexOf("private long ReadRestoredId(",StringComparison.Ordinal)..
            adapter.IndexOf("internal Task<long> ReadConfirmedRestoredIdAsync(",StringComparison.Ordinal)];
        Assert.Contains("c.stage_of=i.[full] AND c.object_id=i.[owner]",locator);
        Assert.Contains("c.stage_no=i.[number] AND c.kind=N'kp' AND c.stage_rest=i.[rest] AND c.locked=i.[rest]",locator);
        Assert.Contains("c.base_contract_id IS NULL AND c.stage_sum IS NULL",locator);
        Assert.Contains("f.kind=N'kp' AND f.stage_of IS NULL AND f.stage_rest=0",locator);
        Assert.Contains("f.base_contract_id IS NULL AND f.locked=0",locator);
        Assert.Contains("c.company_id=i.[company] OR (c.company_id IS NULL AND i.[company] IS NULL)",locator);
        Assert.Contains("f.company_id=c.company_id OR (f.company_id IS NULL AND c.company_id IS NULL)",locator);
        Assert.Contains("CompanyId = stage.GetProperty(\"company_id\")",adapter);
        Assert.Contains("company=t.Snapshot.CompanyId,rest=t.Snapshot.EmptyRestSource is not null",locator);
        Assert.Contains("ml.document_id IN (f.id,c.id)",locator);
        Assert.Contains("N'gmc_kp_archived:'+CONVERT(nvarchar(32),f.id)",locator);
        Assert.Contains("N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id)",locator);
        Assert.Contains("return ReadRestoredId(conn, tx, ct,receipt.GeneratedIdentity);",adapter);
        Assert.Contains("DATALENGTH(l.details)=DATALENGTH(i.[details])",adapter);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=i.[trash])",adapter);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=i.[old])",adapter);
        Assert.DoesNotContain("RIGHT(l.details",adapter);
    }

    [Fact]
    public void DeleteConfirmsOwnTrashAndGlobalStageAbsenceAfterParentRefreshBeforeReceipt()
    {
        var source = File.ReadAllText(Source());
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var delete = source.IndexOf("SqlServerStages.DeleteStageCore(", apply, StringComparison.Ordinal);
        var parent = source.IndexOf("RequireCanonicalParentMoney(", delete, StringComparison.Ordinal);
        var proof = source.IndexOf("ReadDeletionProof(conn, tx, default, expectedTrashId: trash)", parent, StringComparison.Ordinal);
        var receipt = source.IndexOf("return new(intent,", parent, StringComparison.Ordinal);
        Assert.True(proof > parent && receipt > proof, "The receipt must follow the physical stage and durable trash proof.");
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts removed WHERE removed.id=@stage)", source[..apply]);
        Assert.Contains("ReadDeletionProof(conn, tx, token, source is null ? null : ReadEmptyRestTrashId(conn, tx, token))", source[..apply]);
    }

    [Fact]
    public void DeleteProtectsCapturedTagIdentityAndRechecksRawPostimageBeforeReceipt()
    {
        var source = File.ReadAllText(Source());
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var capture = source.IndexOf("private static Context ReadContext", StringComparison.Ordinal);
        var delete = source.IndexOf("SqlServerStages.DeleteStageCore(", apply, StringComparison.Ordinal);
        var tags = source.IndexOf("after.MaterialTags.SequenceEqual", delete, StringComparison.Ordinal);
        var proof = source.IndexOf("ReadDeletionProof(conn, tx, default, expectedTrashId: trash)", delete, StringComparison.Ordinal);
        Assert.Contains("MaterialTagScopes(original.Context.Financial.Money.MaterialTags)", source[..capture]);
        Assert.Contains("captureLifecycleTags: true", source[capture..apply]);
        Assert.True(tags > delete && proof > tags);
    }

    [Theory]
    [InlineData("SqlStageRestoreCommand.cs", "MaterialTagScopes(original.MaterialTags)",
        "SqlServerTrash.RestoreCore", "after.MaterialTags.Where", "return after;")]
    [InlineData("SqlStageAllocationCommand.cs", "MaterialTagScopes(materialTags)",
        "SqlServerStages.ApplyScopedAllocations", "after.TagsFor(inputs).SequenceEqual", "var receipt = new SqlWriteReceipt")]
    [InlineData("SqlStageCreationCommand.cs", "MaterialTagScopes([tag])",
        "SqlServerStages.ApplyCreateRest", "VerifyRestTag(conn, tx, id);", "return receipt;")]
    public void ScopedLifecycleChecksConsumedFormAfterMutationBeforeReceipt(
        string file, string scope, string mutation, string proof, string receipt)
    {
        var source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Source())!, file));
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var write = source.IndexOf(mutation, apply, StringComparison.Ordinal);
        var tagCheck = source.IndexOf(proof, write, StringComparison.Ordinal);
        Assert.Contains(scope, source[..apply]);
        Assert.True(write > apply && tagCheck > write &&
            source.IndexOf(receipt, write, StringComparison.Ordinal) > tagCheck);
        if(file=="SqlStageRestoreCommand.cs")
        {
            var post=source.IndexOf("var after=original.RestDeletion is null ? VerifyFamilyAfterRestore(",write,StringComparison.Ordinal);
            Assert.True(post>write);
            var callerReceipt=source.IndexOf("return new(intent,",post,StringComparison.Ordinal);
            Assert.True(post>write&&callerReceipt>post&&callerReceipt<tagCheck);
        }
    }

    [Theory]
    [InlineData("SqlStageDeleteCommand.cs", "current.ExpectedParts", "expectedTrashId: trash")]
    [InlineData("SqlStageRestoreCommand.cs", "current.ExpectedParts.Select", "return after;")]
    public void LifecycleApplyRequiresEachProjectedPartButLaterReadbackDoesNot(
        string file, string expected, string terminal)
    {
        var source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Source())!, file));
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var parent = source.IndexOf("RequireCanonicalParentMoney(", apply, StringComparison.Ordinal);
        var proofEnd = source.IndexOf(");", parent, StringComparison.Ordinal);
        var terminalCheck = source.IndexOf(terminal, parent, StringComparison.Ordinal);
        Assert.True(parent > apply && proofEnd > parent && terminalCheck > proofEnd);
        Assert.Contains(expected, source[parent..proofEnd]);
        Assert.DoesNotContain("current.ExpectedParts", source[..apply]);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("opposing-smr")]
    [InlineData("opposing-transport")]
    [InlineData("wrong-id")]
    [InlineData("missing-zero-part")]
    [InlineData("extra-zero-part")]
    public void ParentProofRejectsDifferentTypedPartsWithIdenticalTotals(string fault)
    {
        SqlServerStages.ParentMoneyPart[] projected = [new(10, 100.12m, 17.50m), new(20, 200.01m, 23m), new(30, 0m, 0m)];
        SqlServerStages.ParentMoneyPart[] actual = fault switch
        {
            "opposing-smr" => [projected[0] with { Smr = 100.13m }, projected[1] with { Smr = 200m }, projected[2]],
            "opposing-transport" => [projected[0] with { Transport = 17.49m }, projected[1] with { Transport = 23.01m }, projected[2]],
            "wrong-id" => [projected[0], projected[1] with { Id = 21 }, projected[2]],
            "missing-zero-part" => projected[..2],
            "extra-zero-part" => [.. projected, new(40, 0m, 0m)],
            _ => projected.ToArray()
        };
        Assert.Equal(SqlServerStages.TotalParentMoney(projected), SqlServerStages.TotalParentMoney(actual));
        if (fault == "exact")
            SqlStageTargetCommand.RequireProjectedParentParts(actual, projected);
        else
            Assert.Throws<SqlWriteDependencyException>(() => SqlStageTargetCommand.RequireProjectedParentParts(actual, projected));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("wrong-returned-id")]
    [InlineData("wrong-joined-id")]
    [InlineData("different-payload")]
    [InlineData("duplicate")]
    [InlineData("extra-result")]
    [InlineData("no-stage-proof")]
    public void DeleteProofRejectsChangedOrUnboundDurableEvidence(string fault)
    {
        const string marker = " | S1:abc:trash:";
        const string payload = "{\"positions\":[]}";
        using var source = new StringReader(payload);
        var proof = new SqlServerTrash.StageDeletionProof(SqlServerTrash.DigestPayload(source), 0, 0);
        using var result = new DataTable();
        result.Columns.Add("details", typeof(string));
        result.Columns.Add("id", typeof(long));
        result.Columns.Add("kind", typeof(string));
        result.Columns.Add("rows", typeof(long));
        result.Columns.Add("data", typeof(string));
        var details = "Stage" + marker + "21";
        if (fault != "no-stage-proof")
            result.Rows.Add(details, fault == "wrong-joined-id" ? 22L : 21L, "contract", 0L,
                fault == "different-payload" ? payload + " " : payload);
        if (fault == "duplicate") result.Rows.Add(details, 21L, "contract", 0L, payload);
        using var extra = new DataTable();
        extra.Columns.Add("extra", typeof(int));
        using var reader = fault == "extra-result" ? new DataTableReader([result, extra]) : result.CreateDataReader();
        var expectedId = fault == "wrong-returned-id" ? 22L : 21L;
        if (fault == "exact")
            Assert.Equal(proof.Digest, SqlStageDeleteCommand.ReadDeletionProofRow(reader, marker, expectedId, proof));
        else
            Assert.Throws<SqlWriteDependencyException>(() => SqlStageDeleteCommand.ReadDeletionProofRow(reader, marker, expectedId, proof));
    }

    private static string Source([CallerFilePath] string test = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db/SqlStageDeleteCommand.cs"));
}
