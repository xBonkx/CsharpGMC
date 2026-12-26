using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsReadCancellationTests
{
    [Fact]
    public void ActRulePrefixConsumesOnlyTagsAndLeavesTheHeaderReaderReady()
    {
        var tags = new System.Data.DataTable();
        tags.Columns.Add("key", typeof(string));
        tags.Columns.Add("rules", typeof(string));
        tags.Rows.Add(DBNull.Value, "ignored");
        tags.Rows.Add("test", "old");
        tags.Rows.Add("test", DBNull.Value);
        tags.Rows.Add("TEST", """{"vat_top":true,"vat_top":false}""");
        var headers = new System.Data.DataTable();
        headers.Columns.Add("id", typeof(long));
        headers.Rows.Add(42L);

        using var r = new System.Data.DataTableReader([tags, headers]);
        var read = SqlServerActs.ReadActRules(r, default, followedByHeaders: true);
        Assert.Equal(2, read.Count);
        Assert.Equal("", read["test"]);
        Assert.Equal("""{"vat_top":true,"vat_top":false}""", read["TEST"]);
        Assert.True(r.Read());
        Assert.Equal(42L, r.GetInt64(0));
        Assert.False(r.NextResult());
        using var missing = tags.CreateDataReader();
        Assert.Throws<InvalidOperationException>(() => SqlServerActs.ReadActRules(missing, default, true));
        using var cancelled = tags.CreateDataReader();
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerActs.ReadActRules(cancelled, new(true), true));
        Assert.True(cancelled.Read()); // cancellation did not consume the first tag
    }

    [Fact]
    public void OwnedOpeningTagsShareOnlySamePhysicalRowsWithoutMergingDomainRules()
    {
        static System.Data.DataTable Tags()
        {
            var t=new System.Data.DataTable();
            t.Columns.Add("key",typeof(string));t.Columns.Add("rules",typeof(string));t.Columns.Add("same_tags",typeof(bool));
            return t;
        }
        var tags=Tags();
        tags.Rows.Add(DBNull.Value,"ignored",true);
        tags.Rows.Add("", """{"round_rows":true}""",true);
        tags.Rows.Add("dup", """{"vat_top":true}""",true);
        tags.Rows.Add("dup", """{"round_rows":true,"round_rows":false,"vat_top":true,"vat_top":false}""",true);
        tags.Rows.Add("missingJson",DBNull.Value,true);
        var headers=new System.Data.DataTable();headers.Columns.Add("id",typeof(long));headers.Rows.Add(42L);
        var capture=new SqlKsReadModel.OpeningTagRows();
        using(var reader=new System.Data.DataTableReader([tags,headers]))
        {
            var act=SqlServerActs.ReadActRules(reader,default,followedByHeaders:true,openingRows:capture);
            var canonical=Assert.IsType<GmcSmeta.Core.Domain.TagRules>(capture.VerifiedRules);
            Assert.True(reader.Read());Assert.Equal(42L,reader.GetInt64(0));
            Assert.True(GmcSmeta.Core.Domain.KsFinancialPolicy.HasRule(act[""],"round_rows"));
            Assert.False(canonical.Has("","round_rows")); // the established distinct empty-key rule
            Assert.False(GmcSmeta.Core.Domain.KsFinancialPolicy.HasRule(act["dup"],"round_rows"));
            Assert.True(canonical.Has("dup","round_rows")); // duplicate JSON properties: any true, not last
            Assert.False(GmcSmeta.Core.Domain.KsFinancialPolicy.HasRule(act["dup"],"vat_top"));
            Assert.True(canonical.Has("dup","vat_top"));
            Assert.Null(canonical.ExactForm("dup")); // duplicate SQL key loses exact tag evidence
            Assert.Equal("",act["missingJson"]);
            Assert.Equal(new GmcSmeta.Core.Domain.TagRules.FormEvidence(true,null),canonical.ExactForm("missingJson")!.Value);
        }
        var foreign=Tags();foreign.Rows.Add("dns","{}",false);
        var refused=new SqlKsReadModel.OpeningTagRows();
        using(var reader=foreign.CreateDataReader())
            Assert.Equal("{}",SqlServerActs.ReadActRules(reader,default,openingRows:refused)["dns"]);
        Assert.Null(refused.VerifiedRules);
        var empty=new SqlKsReadModel.OpeningTagRows();
        using(var reader=Tags().CreateDataReader())
            Assert.Empty(SqlServerActs.ReadActRules(reader,default,openingRows:empty));
        Assert.Null(empty.VerifiedRules);
        var incomplete=new SqlKsReadModel.OpeningTagRows();
        using(var reader=tags.CreateDataReader())
            Assert.Throws<InvalidOperationException>(()=>SqlServerActs.ReadActRules(reader,default,true,incomplete));
        Assert.Null(incomplete.VerifiedRules);
        Assert.Contains("OBJECT_ID(N'tags')=OBJECT_ID(N'dbo.tags')",SqlServerActs.OpeningActRulesQuery);
    }

    [Fact]
    public void CancelledReportsAndExportDoNotOpenSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        using var unopened = new Microsoft.Data.SqlClient.SqlConnection();
        Assert.ThrowsAny<OperationCanceledException>(() => SqlWriteClientAdmission.ReadLegacyRevision(unopened, token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlWriteClientAdmission.ReadLegacyRevisionAsync(unopened, token).GetAwaiter().GetResult());
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerKsContractScope.Read("", 1, token));
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerKsContractScope.ReadOverview("", 1, token));
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerKsRequisites.ReadSnapshot("", 1, token));
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerActs.Ks3Figures("", 1, token));
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerKsPrintData.Read("", 1, "1", token));
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerKsPrintData.ReadSingle("", 1, 1, "1", token));
        Assert.ThrowsAny<OperationCanceledException>(() => SqlServerKsPrintData.ReadAll("", 1, "1", token));
    }

    [Theory]
    [InlineData("ActsEditorView.Loading.cs", "common.Revision, connectionString, contractId, before")]
    [InlineData("ActsEditorView.Loading.cs", "Totals.ReadOneWithRules(conn, contractId, token)")]
    [InlineData("ActsEditorView.Loading.cs", "RememberReadContext(loaded)")]
    [InlineData("ActsEditorView.xaml.cs", "selectedActId ??= 0")]
    [InlineData("ContractActsWorkspace.xaml.cs", "cached.Revision == before")]
    [InlineData("ContractActsWorkspace.xaml.cs", "common?.Acts, rules, totals?.Form")]
    [InlineData("ActsEditorView.Export.cs", "await read(token, proof)")]
    [InlineData("ActsEditorView.Export.cs", "SqlServerKsPrintData.ReadOwnedActAsync")]
    [InlineData("ActsEditorView.Loading.cs", "_actExportCancellation?.Cancel()")]
    [InlineData("AllContractActsWindow.xaml.cs", "ReadOverview(_connectionString, _contractId, token)")]
    [InlineData("KsGroupReportWindow.xaml.cs", "await SqlServerKsPrintData.ReadOwnedActAsync(cs,nonce,floor,contractId,member.Id,")]
    [InlineData("KsGroupReportWindow.xaml.cs", "_connectionString,_contractId,_groupKey, token")]
    [InlineData("KsRequisitesWindow.xaml.cs", "ReadSnapshot(_connectionString, _contractId, token)")]
    public void SharedContextAndCancellationAreConnectedToTheUi(string file, string expected)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        Assert.Contains(expected, File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file)));
    }

    [Theory]
    [InlineData("GmcSmeta.Core/Db/SqlServerKsContractScope.cs", "SqlWriteClientAdmission.ReadLegacyRevision(conn, token)", 2)]
    [InlineData("GmcSmeta.Core/Db/SqlServerKsPrintData.cs", "SqlWriteClientAdmission.ReadLegacyRevision(conn, token)", 10)]
    [InlineData("GmcSmeta.Core/Db/SqlServerActs.cs", "SqlWriteClientAdmission.ReadLegacyRevision(conn, token)", 2)]
    [InlineData("GmcSmeta.App/AllContractActsWindow.xaml.cs", "SqlWriteClientAdmission.ReadLegacyRevisionAsync(conn, token)", 1)]
    [InlineData("GmcSmeta.App/ContractActsWorkspace.xaml.cs", "SqlWriteClientAdmission.ReadLegacyRevisionAsync(conn, token)", 2)]
    public void LegacyKsReadFencesReuseTheGuardedRevisionBatch(string relative, string guarded, int count)
    {
        var path = Path.Combine("src", relative);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, path));
        Assert.Equal(count, source.Split(guarded, StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("SqlReadCancellation.Revision(conn, token)", source);
        Assert.DoesNotContain("SqlServerDatabase.RevisionAsync(conn, token)", source);
    }

    [Fact]
    public void DocumentBatchGuardsRunBeforeSqlAndKeepParameterBudgetBounded()
    {
        using var conn = new Microsoft.Data.SqlClient.SqlConnection();
        Assert.Empty(SqlServerActs.ActsOfDocuments(conn, Array.Empty<long>(), null, default));
        Assert.Throws<ArgumentException>(() => SqlServerActs.ActsOfDocuments(conn, new long[] { 1, 1 }, null, default));
        Assert.Throws<ArgumentException>(() => SqlServerActs.ActsOfDocuments(conn, new long[] { -1 }, null, default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerActs.ActsOfDocuments(conn, new long[] { 1 }, null, cancellation.Token));
        Assert.InRange(SqlServerActs.ActDocumentBatchSize, 1, 500);
    }

    [Fact]
    public void ScopeUsesBoundedDocumentBatchAndPreservesRowContractIdentity()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerActs.ActList.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var list = File.ReadAllText(Path.Combine(db, "SqlServerActs.ActList.cs"));
        var scope = File.ReadAllText(Path.Combine(db, "SqlServerKsContractScope.cs"));
        Assert.Contains("contractIds.Chunk(ActDocumentBatchSize)", list);
        Assert.Contains("a.ContractId, \"\", sum.Ks3Net", list);
        Assert.Contains("SqlInteger.ReadInt64(r, 21)", list);
        Assert.Contains("var ids=scopeDocs.Select(d=>d.Id).ToArray();", scope);
        Assert.Contains("SqlServerActs.ActsOfDocuments(conn,ids,rehearsalSchema,token,transaction)", scope);
        Assert.Contains("SourceName = labels[act.ContractId]", scope);
    }
}
