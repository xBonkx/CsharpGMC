using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ContractDeleteTerminalProofTests
{
    [Fact]
    public void ContractDeletionProvesSavedTargetAndTerminalScopeAfterLastWrite()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerWorkspace.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var route = File.ReadAllText(Path.Combine(root!.FullName, relative))
            .Split("public static void DeleteContract(", StringSplitOptions.None)[1]
            .Split("private static void Execute(", StringSplitOptions.None)[0];
        var owner = route.IndexOf("expectedOwner != info.ObjectId", StringComparison.Ordinal);
        var capture = route.IndexOf("CaptureContractDeletionKeys(conn, tx, contractId)", StringComparison.Ordinal);
        var trash = route.IndexOf("var (trashId, trashPayload, sourceLinks) = SqlServerTrash.KeepContractWithPayload", StringComparison.Ordinal);
        var deleted = route.IndexOf("RequireSingleDeletion(conn, tx, \"contracts\", contractId)", StringComparison.Ordinal);
        var bump = route.IndexOf("BumpRevision(conn, tx);", StringComparison.Ordinal);
        var proof = route.IndexOf("VerifyContractDeletion(conn, tx, contractId, trashId, trashPayload, info)", StringComparison.Ordinal);
        var commit = route.IndexOf("CommitDeletion(tx);", StringComparison.Ordinal);
        Assert.True(owner >= 0 && owner < capture && capture < trash && trash < deleted && deleted < bump && bump < proof && proof < commit);
        Assert.Contains("SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved", route);
        var readback = File.ReadAllText(Path.Combine(root.FullName,
            "src/GmcSmeta.Core/Db/SqlServerWorkspace.DeletePreview.cs"));
        Assert.Contains("WHERE t.id=@trash", readback);
        Assert.Contains("DATALENGTH(t.data)=DATALENGTH(@payload)", readback);
        Assert.Contains("CONVERT(varbinary(max),t.data)=CONVERT(varbinary(max),@payload)", readback);
        Assert.Contains(".Value = trashPayload", readback);
        var store = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerTrash.cs"));
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.deleted_at INTO @created", store);
        Assert.Contains("SELECT c.id AS id FROM dbo.trash t JOIN @created c ON c.id=t.id", store);
        Assert.Contains("DATALENGTH(t.data)=DATALENGTH(@data)", store);
        Assert.Contains("CONVERT(varbinary(max),t.data)=CONVERT(varbinary(max),@data)", store);
        var generated = store.IndexOf("SELECT c.id AS id FROM dbo.trash t JOIN @created c ON c.id=t.id", StringComparison.Ordinal);
        var identityType = store.IndexOf("r.FieldCount != 1 || r.GetName(0) != \"id\" || r.GetFieldType(0) != typeof(long)", generated, StringComparison.Ordinal);
        var identity = store.IndexOf("var id = r.GetInt64(0);", identityType, StringComparison.Ordinal);
        var unique = store.IndexOf("if (id <= 0 || r.Read() || r.NextResult())", identity, StringComparison.Ordinal);
        var returned = store.IndexOf("return (id, payload);", unique, StringComparison.Ordinal);
        Assert.True(generated >= 0 && identityType > generated && identity > identityType &&
            unique > identity && returned > unique);
        Assert.Contains("o.id=@object AND o.archived=0", readback);
        Assert.Contains("WHERE c.id=@id", readback);
        Assert.Contains("WHERE c.stage_of=@id", readback);
        Assert.Contains("WHERE c.base_contract_id=@id", readback);
        foreach (var table in new[] {"systems","acts","smr_costs","attachments","spec_revisions","price_history"})
            Assert.Contains($"FROM dbo.{table} WHERE contract_id=@id",readback);
        Assert.Contains("PRIMARY KEY (kind,id)", readback);
        var terminal = readback.Split("private static void VerifyContractDeletion(", StringSplitOptions.None)[1];
        Assert.Contains("INSERT #contract_delete_price_history", readback);
        Assert.Contains("FROM dbo.price_history WHERE contract_id=@id", readback);
        Assert.Contains("FROM #contract_delete_price_history", terminal);
        Assert.Contains("EXCEPT", terminal);
        Assert.Contains("JOIN dbo.price_history h ON h.id=k.id", terminal);
        Assert.Contains("h.contract_id IS NULL", terminal);
        Assert.Contains("CONVERT(binary(8),h.price),CONVERT(binary(8),h.purchase_price)", terminal);
        Assert.Contains("DATALENGTH(h.[date]),CONVERT(varbinary(max),h.[date]),h.created_at", terminal);
        Assert.Contains("p.system_id=k.id", readback);
        Assert.Contains("al.act_id=k.id", readback);
        foreach (var table in new[] {"systems","positions","acts","act_lines","shipment_lines",
                     "procurement","movements","smr_costs","attachments","spec_revisions"})
            Assert.Contains($"JOIN dbo.{table} r ON r.id=k.id", readback);
    }

    [Fact]
    public void ContractDeletionDetachesOnlySnapshotLinksAndProvesExactSurvivorsBeforeCommit()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file + ".cs"));
        var route = Source("SqlServerWorkspace").Split("public static void DeleteContract(", StringSplitOptions.None)[1];
        Assert.Contains("trashPayload, sourceLinks", route);
        var trash = Source("SqlServerTrash");
        Assert.Contains("CaptureContractDeleteSourceLinks(dump)", trash);
        var detach = Source("SqlServerTrash.KpSourceLinks");
        Assert.Contains("JOIN #contract_delete_keys snapshot", detach);
        Assert.Contains("snapshot.kind=11", detach);
        Assert.Contains("IF @@ROWCOUNT<>@link_count", detach);
        Assert.Contains("SqlDmlCount.Execute(cmd) != links.Count", detach);
        var terminal = Source("SqlServerWorkspace.DeletePreview");
        Assert.Contains("d.base_contract_id=c.id AND d.id<>c.id", terminal);
        Assert.Contains("link.id=k.id AND link.object_id=k.link_object_id", terminal);
        Assert.Contains("link.base_contract_id IS NULL", terminal);
        Assert.Contains("CONVERT(varbinary(32),link.kind)=CONVERT(varbinary(32),k.link_kind)", terminal);
        Assert.Contains("a.contract_id=link.id", terminal);
    }

    [Fact]
    public void TrashLinksEncodeTheExactSortedNativeIdsAndWhitelistedKinds()
    {
        var links = new[] { new SqlServerTrash.ContractDeleteSourceLink(20, 10, 14, "kp"), new(9876543210, 10, 14, "main") };
        var xml = System.Xml.Linq.XElement.Parse(SqlServerTrash.EncodeContractDeleteSourceLinks(10, 14, links));
        Assert.Equal(links.Select(link => link.Id), xml.Elements("link").Select(item => (long)item.Attribute("id")!));
        Assert.Equal(links.Select(link => link.ObjectId), xml.Elements("link").Select(item => (long)item.Attribute("object")!));
        Assert.Equal(links.Select(link => link.Kind), xml.Elements("link").Select(item => (string)item.Attribute("kind")!));
        Assert.Empty(System.Xml.Linq.XElement.Parse(SqlServerTrash.EncodeContractDeleteSourceLinks(10, 14, [])).Elements());
        foreach (var foreign in new[] { links[0] with { ContractId = 11 }, links[0] with { ObjectId = 15 },
                     links[0] with { Id = 10 }, links[0] with { Kind = "main " }, links[0] with { Kind = "dop" } })
            Assert.Throws<InvalidDataException>(() => SqlServerTrash.EncodeContractDeleteSourceLinks(10, 14, [foreign]));
        Assert.Throws<InvalidDataException>(() => SqlServerTrash.EncodeContractDeleteSourceLinks(10, 14, [links[0], links[0]]));
        Assert.Throws<InvalidDataException>(() => SqlServerTrash.EncodeContractDeleteSourceLinks(10, 14, [links[1], links[0]]));
    }

    [Fact]
    public void ExactTrashAndNoLinkedRootRowsPass()
    {
        using var row = Row();
        SqlServerWorkspace.RequireContractDeletionProof(row, 19, "Contract", "Object");
    }

    [Theory]
    [InlineData(0, 20L)]
    [InlineData(1, "object")]
    [InlineData(2, "contract")]
    [InlineData(3, "Object ")]
    [InlineData(4, null)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    public void DifferentTrashOrSurvivingCoveredScopeCannotConfirm(int column, object? mutation)
    {
        using var row = Row(column,mutation);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireContractDeletionProof(row, 19, "Contract", "Object"));
    }

    private static DataTableReader Row(int column=-1, object? mutation=null)
    {
        object?[] values=[19L,"contract","Contract","Object",true,true];
        if(column>=0) values[column]=mutation;
        var table=new DataTable();
        for(var i=0;i<values.Length;i++) table.Columns.Add(new DataColumn("c"+i,typeof(object)));
        table.Rows.Add(values);
        return table.CreateDataReader();
    }
}
