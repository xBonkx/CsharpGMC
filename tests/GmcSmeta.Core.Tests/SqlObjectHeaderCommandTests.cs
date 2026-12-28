using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;
using Header = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlObjectHeaderCommandTests
{
    [Fact]
    public void NormalHeaderArchiveFenceRunsAfterProvisionalJournalEvenForNoOpAndInverse()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerWorkspace.ObjectHeaderCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var start = source.IndexOf("internal SqlWriteReceipt ApplyAndRecordHeader(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("public SqlWriteReceipt Apply(", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var path = source[start..end];
        var apply = path.IndexOf("Apply(conn,tx,intent,out var archivedOn,out var postimage)", StringComparison.Ordinal);
        var record = path.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", StringComparison.Ordinal);
        var read = path.IndexOf("Read(conn,tx,ObjectId,true,out var afterArchivedOn)", StringComparison.Ordinal);
        var proof = path.IndexOf("afterArchivedOn!=archivedOn", StringComparison.Ordinal);
        Assert.True(apply >= 0 && record > apply && read > record && proof > read);
        Assert.Contains("archivedOn=write && !r.IsDBNull(Fields.Length)", source);
        Assert.DoesNotContain("Expected.Equals", path);
    }

    [Fact]
    public void NormalHeaderRechecksExactNativePostimageAfterRecordingTheReceipt()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerWorkspace.ObjectHeaderCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var apply = source.IndexOf("internal SqlWriteReceipt ApplyAndRecordHeader(", StringComparison.Ordinal);
        var record = source.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", apply, StringComparison.Ordinal);
        var read = source.IndexOf("Read(conn,tx,ObjectId,true,out var afterArchivedOn)", record, StringComparison.Ordinal);
        var proof = source.IndexOf("!postimage.SequenceEqual(after,StringComparer.Ordinal)", record, StringComparison.Ordinal);
        var result = source.IndexOf("return receipt;", record, StringComparison.Ordinal);
        Assert.True(apply >= 0 && record > apply && read > record && proof > read && result > proof);
        Assert.Contains("postimage=actual;", source);
    }

    [Fact]
    public void HeaderReceiptPreservesNativeArchiveDateInItsExistingPreAndPostReads()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerWorkspace.ObjectHeaderCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var locked = source.IndexOf("Read(conn,tx,ObjectId,true,out archivedOn)", apply, StringComparison.Ordinal);
        var audit = source.IndexOf("Log(conn,tx,", apply, StringComparison.Ordinal);
        var persisted = source.IndexOf("Read(conn,tx,ObjectId,true,out var actualArchivedOn)", apply, StringComparison.Ordinal);
        var proof = source.IndexOf("archivedOn!=actualArchivedOn", apply, StringComparison.Ordinal);
        var receipt = source.IndexOf("return new(intent,changes.Select", apply, StringComparison.Ordinal);
        Assert.True(apply>=0 && locked>apply && audit>locked && persisted>audit && proof>persisted && receipt>proof);

        Assert.Contains("archivedOn=write && !r.IsDBNull(Fields.Length) ? r.GetDateTime(Fields.Length) : null;", source);
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK)", source);
        Assert.Contains("WHERE id=@id AND archived=0", source);
        Assert.DoesNotContain("SET archived_on", source);
    }

    [Fact]
    public void IntentPreservesNativeNullAndFencesExactObject()
    {
        var tag = new SqlServerWorkspace.SqlObjectHeaderCommand.TagEvidence("",null,null);
        var basis = new SqlServerWorkspace.SqlObjectHeaderCommand.Basis(Guid.NewGuid(),42,
            new string?[] { "old",null,null,null,null,null },tag,tag);
        var cmd = SqlServerWorkspace.SqlObjectHeaderCommand.Create(Guid.NewGuid().ToString("N"),basis,
            new ObjectProperties("new","","","","",""),Guid.NewGuid(),Guid.NewGuid());
        var customer = cmd.Intent.Changes.Single(c=>c.Target.Field=="customer");
        Assert.Null(customer.Expected.Value);
        Assert.Equal("", customer.Desired.Value);
        var scope = cmd.PrepareScope(cmd.Intent);
        Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,42,SqlWriteScopeRole.Identity) &&
            r.Mode==SqlWriteLockMode.Exclusive);
        Assert.DoesNotContain(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,43,SqlWriteScopeRole.Identity));
        var forged = new SqlWriteIntent(Guid.NewGuid(),cmd.Intent.ClientSessionId,cmd.Kind,cmd.Intent.Changes,
            protocolEpoch:basis.Epoch);
        Assert.Throws<ArgumentException>(()=>cmd.PrepareScope(forged));
    }

    [Fact]
    public void RenameIntentAndInverseOwnOnlyNameAndActiveObject()
    {
        var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,10,2,123);
        var owner=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        var basis=new SqlServerWorkspace.SqlObjectHeaderCommand.RenameBasis(cursor,42," old ");
        var command=SqlServerWorkspace.SqlObjectHeaderCommand.CreateRename(nonce,basis," new ",Guid.NewGuid(),owner);
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal("name",change.Target.Field);
        Assert.Equal(" old ",change.Expected.Value);
        Assert.Equal("new",change.Desired.Value);
        Assert.Equal(new[]{"archived","name"},command.Intent.Expectations.Select(c=>c.Target.Field).ToArray());
        var scopes=command.PrepareScope(command.Intent).Requests;
        Assert.Equal(3,scopes.Count);
        Assert.Contains(scopes,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,42,SqlWriteScopeRole.State) &&
            r.Mode==SqlWriteLockMode.Shared);
        Assert.Contains(scopes,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,42,SqlWriteScopeRole.Field,"name"));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]));
        var inverse=command.CreateInverse(owner,result,Guid.NewGuid());
        var reversed=Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.Desired,reversed.Expected);
        Assert.Equal(change.Expected,reversed.Desired);
        Assert.Throws<ArgumentException>(()=>SqlServerWorkspace.SqlObjectHeaderCommand.CreateRename(
            nonce,basis,new string('x',256),Guid.NewGuid(),owner));
    }

    [Fact]
    public void DialogNameEditDoesNotNormalizeUnchangedNativeFields()
    {
        var tag = new SqlServerWorkspace.SqlObjectHeaderCommand.TagEvidence("",null,null);
        var basis = new SqlServerWorkspace.SqlObjectHeaderCommand.Basis(Guid.NewGuid(),42,
            new string?[] { "old"," customer ",null,"",null,null },tag,tag);
        var cmd = SqlServerWorkspace.SqlObjectHeaderCommand.Create(Guid.NewGuid().ToString("N"),basis,
            new ObjectProperties("new","customer","","","",""),Guid.NewGuid(),Guid.NewGuid(),
            preserveUnchangedDisplay:true);
        var change=Assert.Single(cmd.Intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)));
        Assert.Equal("name",change.Target.Field);
        Assert.Equal("new",change.Desired.Value);
        Assert.Null(cmd.Intent.Changes.Single(c=>c.Target.Field=="address").Desired.Value);
        Assert.Equal(" customer ",cmd.Intent.Changes.Single(c=>c.Target.Field=="customer").Desired.Value);
    }

    [Fact]
    public void FullHeaderInverseHistoryRejectsOnlyExactFieldOrNativeTagEvidence()
    {
        var tag=new Header.TagEvidence("custom","Name","Rules",21);
        var epoch=Guid.NewGuid();
        var owner=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        var basis=new Header.Basis(epoch,42,["old",null,null,null,null,"custom"],tag,tag);
        var command=Header.Create(nonce,basis,new ObjectProperties("new","","","","","custom"),
            Guid.NewGuid(),owner,preserveUnchangedDisplay:true);
        var recorded=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var inverse=command.CreateInverse(owner,recorded,Guid.NewGuid());
        var name=inverse.Intent.Changes.Single(c=>c.Target.Field=="name");
        var conflict=new SqlWriteConflict(name.Target,name.Expected,SqlWriteValue.From("peer"),name.Desired,false);
        var tagError=nameof(Header.TagEvidenceChangedException);
        Assert.True(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,conflict:conflict)));
        Assert.True(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:tagError)));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,
            conflict:conflict with { Target=new(SqlWriteEntity.Object,43,"name") })));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:tagError,sqlErrorNumber:1205)));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:nameof(SqlWriteDependencyException))));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.ConfirmedFenced)));
        Assert.False(inverse.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Unconfirmed,errorType:tagError)));

        var cursor=new SqlWriteFeedCursor(epoch,10,2,123);
        var rename=Header.CreateRename(nonce,new(cursor,42,"old"),"new",Guid.NewGuid(),owner);
        Assert.False(rename.IsRejectedHistoryEvidence(new(SqlWriteExecutionState.Rejected,errorType:tagError)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("contracts ")]
    public void EmptyModeUsesExactDisplayedValueAndOwnInverse(string? previous)
    {
        var nonce=Guid.NewGuid().ToString("N");
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),10,2,123);
        var owner=Guid.NewGuid();
        var row=new ObjectRow(42,"object","","",false,"")
            { EmptyModeOriginalKnown=true,EmptyModeOriginal=previous };
        var cmd=Header.CreateEmptyMode(nonce,cursor,row,NavigationMode.Contracts,Guid.NewGuid(),owner);
        Assert.Equal(Header.EmptyModeFixtureKind,cmd.Kind);
        Assert.Throws<InvalidOperationException>(()=>cmd.Apply(null!,null!,cmd.Intent));
        Assert.Equal(nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(cmd.Kind,cmd));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(Header.FixtureKind,cmd));
        var change=Assert.Single(cmd.Intent.Changes);
        Assert.Equal(previous,change.Expected.Value);
        Assert.Equal("contracts",change.Desired.Value);
        Assert.Contains(cmd.PrepareScope(cmd.Intent).Requests,r=>
            r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,42,SqlWriteScopeRole.Membership) &&
            r.Mode==SqlWriteLockMode.Exclusive);
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,[new(change.Target,change.Expected,change.Desired)]));
        var undo=cmd.CreateInverse(owner,result,Guid.NewGuid());
        Assert.Equal(cmd.Kind,undo.Kind);
        Assert.Equal(previous,Assert.Single(undo.Intent.Changes).Desired.Value);
        Assert.Throws<SqlWriteDependencyException>(()=>Header.CreateEmptyMode(nonce,cursor,
            row with {EmptyModeOriginalKnown=false},NavigationMode.Contracts,Guid.NewGuid(),owner));
        Assert.Throws<SqlWriteDependencyException>(()=>Header.CreateEmptyMode(nonce,cursor,
            row with {Archived=true},NavigationMode.Contracts,Guid.NewGuid(),owner));
    }


    [Fact]
    public void EmptyFolderTerminalProofFollowsJournalWithoutSecondDmlOrRecord()
    {
        const string relativePath="src/GmcSmeta.Core/Db/SqlServerWorkspace.EmptyFolder.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relativePath))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relativePath));
        var apply=source.IndexOf("internal SqlWriteReceipt ApplyAndRecordEmptyMode(",StringComparison.Ordinal);
        Assert.True(apply>=0);
        var before=source.IndexOf("var before=ReadEmptyMode",apply,StringComparison.Ordinal);
        var dml=source.IndexOf("SqlDmlCount.Execute(cmd)",apply,StringComparison.Ordinal);
        var audit=source.IndexOf("Log(conn,tx,",apply,StringComparison.Ordinal);
        var record=source.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",apply,StringComparison.Ordinal);
        var proof=source.IndexOf("var after=ReadEmptyMode",apply,StringComparison.Ordinal);
        var exact=source.IndexOf("!change.Desired.Equals(SqlWriteValue.From(after))",apply,StringComparison.Ordinal);
        var result=source.IndexOf("return receipt;",apply,StringComparison.Ordinal);
        Assert.True(before>apply && dml>before && audit>dml && record>audit && proof>record && exact>proof && result>exact);
        var executor=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlWriteExecutor.cs"));
        var route=executor.IndexOf("adapter is SqlServerWorkspace.SqlObjectHeaderCommand { IsEmptyMode: true }",StringComparison.Ordinal);
        var fallback=executor.IndexOf("using (StartupTrace.LiveMeasure(\"s01_sql_adapter_apply\")) receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(route>=0 && fallback>route);
        Assert.Contains("SqlWriteJournalResult.Recorded(emptyMode.ApplyAndRecordEmptyMode(conn, tx, intent))",executor[route..fallback]);
        Assert.DoesNotContain("SqlDmlCount.Execute(",source[record..result]);
        Assert.DoesNotContain("SqlWriteReceiptStore.Record(",source[proof..result]);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("id")]
    [InlineData("user")]
    [InlineData("entity")]
    [InlineData("entity_id")]
    [InlineData("action")]
    [InlineData("details")]
    [InlineData("contract_id")]
    [InlineData("object_id")]
    [InlineData("duplicate")]
    [InlineData("extra")]
    public void EmptyFolderAuditRequiresOneExactNativeRow(string fault)
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("user", typeof(string));
        table.Columns.Add("entity", typeof(string));
        table.Columns.Add("entity_id", typeof(long));
        table.Columns.Add("action", typeof(string));
        table.Columns.Add("details", typeof(string));
        table.Columns.Add("contract_id", typeof(long));
        table.Columns.Add("object_id", typeof(long));
        var row = table.Rows.Add(101L, "agent", "object", 42L, "empty_object_mode",
            "Пустая папка → Договоры", DBNull.Value, 42L);
        switch (fault)
        {
            case "missing": table.Rows.Clear(); break;
            case "id": row[0] = 102L; break;
            case "user": row[1] = "AGENT"; break;
            case "entity": row[2] = "object "; break;
            case "entity_id": row[3] = 43L; break;
            case "action": row[4] = "update"; break;
            case "details": row[5] = "Пустая папка → Договоры "; break;
            case "contract_id": row[6] = 42L; break;
            case "object_id": row[7] = DBNull.Value; break;
            case "duplicate": table.Rows.Add(row.ItemArray); break;
        }
        using var extra = table.Clone();
        using var reader = new DataTableReader(fault == "extra" ? new[] { table, extra } : new[] { table });
        var expected = new SqlServerWorkspace.WorkspaceAuditEvidence(101L, new DateTime(2026,12,15),
            "agent", "object", 42, "empty_object_mode", "Пустая папка → Договоры", null, 42);
        void Verify() => SqlServerWorkspace.RequireExactWorkspaceAudit(reader, expected);
        if (fault == "valid") Verify();
        else Assert.Throws<DBConcurrencyException>(Verify);
    }

    [Fact]
    public void EmptyFolderDeletionChecksMetadataAbsenceAfterAllDml()
    {
        const string relativePath="src/GmcSmeta.Core/Db/SqlServerWorkspace.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relativePath))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relativePath));
        var clear=source.IndexOf("ClearEmptyObjectMode(conn, tx, objectId);",StringComparison.Ordinal);
        Assert.True(clear>=0);
        var delete=source.IndexOf("RequireSingleDeletion(conn, tx, \"objects\", objectId);",clear,StringComparison.Ordinal);
        var revision=source.IndexOf("BumpRevision(conn, tx);",clear,StringComparison.Ordinal);
        var proof=source.IndexOf("RequireEmptyObjectModeCleared(conn, tx, objectId);",clear,StringComparison.Ordinal);
        var commit=source.IndexOf("CommitDeletion(tx);",clear,StringComparison.Ordinal);
        Assert.True(delete>clear && revision>delete && proof>revision && commit>proof);
    }

}
