using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class FinancialSnapshotBasisTests
{
    private static readonly Guid Epoch = Guid.NewGuid();
    private const long Owner = 17;
    private static DataTable Table(string[] names, params object?[][] rows)
    {
        var table = new DataTable();
        for (var i=0;i<names.Length;i++)
            table.Columns.Add(names[i],rows.Select(r=>r[i]).FirstOrDefault(v=>v is not null)?.GetType() ?? typeof(long));
        foreach (var row in rows) table.Rows.Add(row);
        return table;
    }

    private static DataTable Identity(int count)
    {
        object?[] row=[Epoch,9L,"","kp",null,null,null,"",null,"17",null,false,null,null,null];
        return Table(Enumerable.Range(0,row.Length).Select(i=>$"f{i}").ToArray(),Enumerable.Repeat(row,count).ToArray());
    }
    private static DataTable[] Graph(long owner = Owner) =>
    [
        Table(["id","object_id","locked"],[owner,9L,false]),
        Table(["id","contract_id"],[5L,owner]),
        Table(["id","system_id","price","formulas"],[11L,5L,Math.BitIncrement(12.5d),null]),
        Table(["id","signed"],[4L,true]), Table(["id","act_id","price"],[7L,4L,10.5d]),
        Table(["id","archived"],[9L,false]), Table(["id","rules"])
    ];

    [Fact]
    public void OnePacketUsesUnchangedStatementsAndPreservesOrdinalsAndNativeValues()
    {
        var packet=SqlFinancialGraphOriginal.SnapshotBasisSql;
        Assert.StartsWith(SqlFinancialGraphOriginal.IdentitySql+"\nIF @@ROWCOUNT <> 1 RETURN;",packet);
        Assert.EndsWith(SqlLinkedFinancialGraph.Sql,packet);
        Assert.Contains("DECLARE @owner bigint=@id;",packet);
        using var joined=new DataTableReader([Identity(1),..Graph()]);
        var (identity,graph)=SqlFinancialGraphOriginal.DecodeSnapshotBasis(joined,Owner,null,default);
        using var separateIdentity=new DataTableReader(Identity(1));
        using var separateGraph=new DataTableReader(Graph());
        Assert.Equal(SqlSectionIdentity.ReadOwned(separateIdentity,Owner,default),identity);
        Assert.True(SqlLinkedFinancialGraph.Same(SqlLinkedFinancialGraph.Read(Owner,separateGraph,null)!,graph));
        Assert.True(graph.Cells[new(SqlWriteEntity.Position,11,"price")].MatchesNative(Math.BitIncrement(12.5d)));
        Assert.True(graph.Cells[new(SqlWriteEntity.Act,4,"signed")].MatchesNative(true));
        Assert.Null(graph.Cells[new(SqlWriteEntity.Position,11,"formulas")].Value);
    }

    [Theory]
    [InlineData("main",false)]
    [InlineData("dop",false)]
    [InlineData("kp",true)]
    public void EstimateCellPacketRetainsNumberedLegalOrPhysicalStageIdentity(string kind,bool stage)
    {
        var packet=SqlFinancialGraphOriginal.EstimateCellSnapshotBasisSql;
        Assert.StartsWith(SqlSectionOrderOriginal.EstimateCellIdentitySql+"\nIF @@ROWCOUNT <> 1 RETURN;",packet);
        Assert.EndsWith(SqlLinkedFinancialGraph.EstimateCellSql,packet);
        Assert.NotEqual(SqlFinancialGraphOriginal.SnapshotBasisSql,packet);
        object?[] row=[Epoch,9L,"",kind,3L,5L,kind=="dop" ? 7L : null,stage ? "" : "2",
            "0000000000000003","17",kind=="dop" ? "BASE" : null,false,stage ? 23L : null,stage ? "dop" : null,stage ? 7L : null];
        var names=Enumerable.Range(0,row.Length).Select(i=>$"f{i}").ToArray();
        var graphSets=Graph();
        graphSets[0].Columns.Add("stage_of",typeof(long));
        graphSets[0].Rows[0]["stage_of"]=row[12] ?? DBNull.Value;
        using var joined=new DataTableReader([Table(names,row),..graphSets]);
        var (identity,graph)=SqlFinancialGraphOriginal.DecodeSnapshotBasis(joined,Owner,null,default,estimateCells:true);
        using var single=new DataTableReader(Table(names,row));
        Assert.Equal(SqlSectionIdentity.ReadOwned(single,Owner,default),identity);
        Assert.Equal(row[12],identity.StageOf);
        Assert.Equal(row[14],identity.ParentBaseId);
        using var separateGraph=new DataTableReader(graphSets);
        Assert.True(SqlLinkedFinancialGraph.Same(SqlLinkedFinancialGraph.Read(Owner,separateGraph,null)!,graph));
        Assert.True(graph.Cells[new(SqlWriteEntity.Act,4,"signed")].MatchesNative(true));

        row[11]=true;
        using var signed=new DataTableReader(Table(names,row)); // refuses before requesting a graph
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(signed,Owner,null,default,estimateCells:true));
    }

    [Fact]
    public void EstimatePacketBoundsOnlyPhysicalKeyLookupAcrossAllOwnersAndPreservesCanonicalFallback()
    {
        var canonical=SqlLinkedFinancialGraph.Sql;
        var limited=SqlLinkedFinancialGraph.EstimateCellSql;
        var start=canonical.IndexOf("SELECT p.id,p.name,p.unit,p.system_id",StringComparison.Ordinal);
        var end=canonical.IndexOf(';',start)+1;
        var oldSelect=canonical[start..end];
        var split=limited.IndexOf("DECLARE @smallGraphPositions",StringComparison.Ordinal);
        var tail=limited.IndexOf("END;\nSELECT a.id",split,StringComparison.Ordinal);
        Assert.True(start>0 && split==start && end>start && tail>split);
        Assert.Equal(canonical[..start],limited[..split]);
        // Only the two act-membership statements changed; preserve the
        // complete native column lists, order, and all later result sets.
        var canonicalObjects=canonical.IndexOf("SELECT o.id,o.archived",end,StringComparison.Ordinal);
        var limitedObjects=limited.IndexOf("SELECT o.id,o.archived",tail,StringComparison.Ordinal);
        Assert.Equal(canonical[canonicalObjects..],limited[limitedObjects..]);
        var scope=limited[(tail+4)..limitedObjects];
        Assert.Contains("SELECT a.id,a.contract_id,a.signed,a.smr_amount FROM dbo.acts a",scope);
        Assert.Contains("SELECT l.id,l.act_id,l.position_id,l.price,l.qty,l.work_price FROM dbo.act_lines l",scope);
        Assert.Contains("SELECT direct.id FROM dbo.acts direct JOIN @owners o ON o.id=direct.contract_id",scope);
        Assert.Contains("SELECT l.act_id FROM dbo.act_lines l JOIN dbo.positions p ON p.id=l.position_id",scope);
        Assert.Contains("SELECT direct.id FROM dbo.act_lines direct JOIN dbo.acts a ON a.id=direct.act_id",scope);
        Assert.Contains("SELECT linked.id FROM dbo.act_lines linked JOIN dbo.positions p ON p.id=linked.position_id",scope);
        Assert.Equal(2,scope.Split("UNION",StringSplitOptions.None).Length-1);
        Assert.Contains("scope.id=a.id ORDER BY a.id;",scope);
        Assert.Contains("scope.id=l.id ORDER BY l.id;",scope);
        Assert.DoesNotContain("scope.id=a.id",SqlFinancialGraphOriginal.SnapshotBasisSql);
        Assert.DoesNotContain("scope.id=a.id",SqlFinancialGraphOriginal.SummaryPlanSnapshotBasisSql);
        Assert.DoesNotContain("scope.id=a.id",SqlMaterialsSnapshotRead.BatchSql);
        var arms=limited[split..(tail+4)].Replace("\r\n","\n",StringComparison.Ordinal);
        var membership=oldSelect[oldSelect.IndexOf("FROM dbo.positions",StringComparison.Ordinal)..oldSelect.IndexOf(" ORDER BY p.id",StringComparison.Ordinal)]
            .Replace("\r\n","\n",StringComparison.Ordinal);
        Assert.Equal("FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id\nJOIN @owners o ON o.id=s.contract_id",membership);
        Assert.Contains("INSERT INTO @smallGraphPositions (id)\n    SELECT TOP (4097) p.id "+membership+
            " OPTION (LOOP JOIN, MAXDOP 1);\nIF @@ROWCOUNT<4097\nBEGIN",arms);
        Assert.DoesNotContain("WHERE id=@id",arms);
        var columns=oldSelect[..oldSelect.IndexOf("FROM dbo.positions",StringComparison.Ordinal)].Trim();
        Assert.Contains(columns+"\n    FROM @smallGraphPositions k INNER LOOP JOIN dbo.positions p ON p.id=k.id\n    ORDER BY k.id OPTION (FORCE ORDER, MAXDOP 1);",arms);
        Assert.Contains("ELSE\nBEGIN\n    "+oldSelect.Replace("\r\n","\n",StringComparison.Ordinal)+"\nEND;",arms);
        Assert.DoesNotContain("WHERE p.parent_id",arms);
        Assert.DoesNotContain("ISNULL(p.out_of_kp",arms);
        Assert.DoesNotContain("smallGraphPositions",SqlFinancialGraphOriginal.SnapshotBasisSql);
        Assert.DoesNotContain("smallGraphPositions",SqlFinancialGraphOriginal.SummaryPlanSnapshotBasisSql);
        Assert.DoesNotContain("smallGraphPositions",SqlMaterialsSnapshotRead.BatchSql);
    }

    [Theory]
    [InlineData(0,false)]
    [InlineData(3,false)]
    [InlineData(6,true)]
    [InlineData(64,false)]
    [InlineData(65,false)]
    [InlineData(2500,false)]
    [InlineData(4096,true)]
    [InlineData(4097,true)]
    public void EstimateCellDecoderPreservesEveryNativeValueAcrossKeysetBoundary(int count,bool twoOwners)
    {
        // Unlike DataTableReader, this existing fixture implements SQL provider string GetChars.
        static (string[] Names,object?[][] Rows) Script(DataTable table) =>
            (table.Columns.Cast<DataColumn>().Select(c=>c.ColumnName).ToArray(),
                table.Rows.Cast<DataRow>().Select(r=>r.ItemArray.Select(v=>v is DBNull?null:v).ToArray()).ToArray());
        var tables=Graph();
        if (twoOwners)
        {
            tables[0].Columns.Add("stage_of",typeof(long));
            tables[0].Rows.Add(Owner+1,9L,false,Owner);
            tables[1].Rows.Add(6L,Owner+1);
        }
        var grant=tables.Select(Script).ToArray();
        const string names="id,name,unit,system_id,stage_src,parent_id,out_of_kp,qty,price,purchase_price,formulas,work_price,work_sell,work_cost";
        bool StageRow(int i)=>twoOwners && i%2==0;
        static bool? OutOfKp(int i)=>i%3==0 ? null : i%2==0;
        var rows=Enumerable.Range(1,count).Select(i=>new object?[]{(long)i,"P"+i,"u",StageRow(i)?6L:5L,StageRow(i)?(long)i-1:null,
            i%2==0?1L:null,OutOfKp(i),1.25d,Math.BitIncrement((double)i),null,null,0d,1d,null}).ToArray();
        grant[2]=(names.Split(','),rows);
        using var packet=ScriptedReader.Of([Script(Identity(1)),..grant]);
        var (identity,graph)=SqlFinancialGraphOriginal.DecodeSnapshotBasis(packet,Owner,null,default,estimateCells:true);
        using var oldReader=ScriptedReader.Of(grant);
        var canonical=SqlLinkedFinancialGraph.Read(Owner,oldReader,null)!;
        Assert.Equal(Owner,identity.ContractId);
        Assert.True(SqlLinkedFinancialGraph.Same(canonical,graph));
        Assert.Equal(twoOwners,graph.HasOtherContract);
        for(int i=1;i<=count;i++)
        {
            Assert.True(graph.Cells[new(SqlWriteEntity.Position,i,"name")].MatchesNative("P"+i));
            Assert.True(graph.Cells[new(SqlWriteEntity.Position,i,"unit")].MatchesNative("u"));
            Assert.True(graph.Cells[new(SqlWriteEntity.Position,i,"price")].MatchesNative(Math.BitIncrement((double)i)));
            Assert.True(graph.Cells[new(SqlWriteEntity.Position,i,"system_id")].MatchesNative(StageRow(i)?6L:5L));
            Assert.True(graph.Cells[new(SqlWriteEntity.Position,i,"stage_src")].MatchesNative(StageRow(i)?(long)i-1:null));
            Assert.True(graph.Cells[new(SqlWriteEntity.Position,i,"parent_id")].MatchesNative(i%2==0?1L:null));
            Assert.True(graph.Cells[new(SqlWriteEntity.Position,i,"out_of_kp")].MatchesNative(OutOfKp(i)));
            Assert.Null(graph.Cells[new(SqlWriteEntity.Position,i,"formulas")].Value);
        }
        Assert.True(graph.Cells[new(SqlWriteEntity.Act,4,"signed")].MatchesNative(true));
    }

    private static DataTable LinkedOwner(string? parentAnnex, int count=1, bool locked=false)
    {
        object?[] row=[Epoch,9L,"","kp",3L,5L,null,"","0000000000000003","17",null,locked,23L,
            "dop",7L,"ДС-12",parentAnnex,"Прил. 1"];
        return Table(Enumerable.Range(0,row.Length).Select(i=>$"f{i}").ToArray(),Enumerable.Repeat(row,count).ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Прил. 02")]
    public void LinkedSummaryUsesAllThreeExtraFieldsAndReusesWarmGraph(string? annex)
    {
        var packet=SqlFinancialGraphOriginal.SummaryPlanSnapshotBasisSql;
        Assert.StartsWith(SqlSectionOrderOriginal.SummaryPlanIdentitySql.TrimEnd(';')+" AND pm.epoch=@epoch;\nIF @@ROWCOUNT <> 1 RETURN;",packet);
        Assert.EndsWith(SqlLinkedFinancialGraph.Sql,packet);
        var nonce=Guid.NewGuid().ToString("N");
        using var joined=new DataTableReader([LinkedOwner(annex),..Graph()]);
        var cold=SqlFinancialGraphCommand.DecodeSummaryPlanBasis(joined,null,nonce,Owner,Epoch,null,default);
        Assert.Equal(23L,cold.Identity.StageOf);
        Assert.Equal(7L,cold.Identity.ParentBaseId);
        Assert.Equal(new SqlFinancialGraphOriginal.PlanLink("ДС-12",annex,"Прил. 1"),cold.SummaryLink);
        using var separateGraph=new DataTableReader(Graph());
        Assert.True(SqlLinkedFinancialGraph.Same(SqlLinkedFinancialGraph.Read(Owner,separateGraph,null)!,cold.Graph));
        using var identityOnly=new DataTableReader(LinkedOwner(annex));
        var warm=SqlFinancialGraphCommand.DecodeSummaryPlanBasis(identityOnly,null,nonce,Owner,Epoch,cold with { SummaryLink=null },default);
        Assert.Same(cold.Graph,warm.Graph);
        Assert.Equal(cold.SummaryLink,warm.SummaryLink);

        using var alien=new DataTableReader(LinkedOwner(annex));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.DecodeSummaryPlanBasis(alien,null,
            nonce,Owner,Epoch,cold with { FixtureNonce=Guid.NewGuid().ToString("N") },default));
        using var extra=new DataTableReader([LinkedOwner(annex),..Graph()]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.DecodeSummaryPlanBasis(extra,null,nonce,Owner,Epoch,cold,default));
    }

    [Fact]
    public void LinkedSummaryRejectsStaleEpochUnsignedIdentityFailureAndWrongGraphOwner()
    {
        var nonce=Guid.NewGuid().ToString("N");
        void Reject(DataTable[] sets,Guid epoch)
        {
            using var reader=new DataTableReader(sets);
            Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.DecodeSummaryPlanBasis(reader,null,
                nonce,Owner,epoch,null,default));
        }
        Reject([LinkedOwner("",count:0)],Epoch);
        Reject([LinkedOwner("",count:2)],Epoch);
        Reject([LinkedOwner("",locked:true)],Epoch);
        Reject([LinkedOwner("")],Guid.NewGuid());
        Reject([LinkedOwner(""),..Graph(Owner+1)],Epoch);
    }

    private static readonly string[] CompanyTermsNames=["id","name","object_id","kind","stage_of","stage_rest","stage_sum","locked","form",
        "smr_mode","smr_percent","smr_amount","transport_amount","pnr_amount","material_tag_id"];
    private static object?[] CompanyTerms()=>[Owner,"КП",9L,"kp",null,false,null,false,"kp","sum",0d,Math.BitIncrement(12d),0d,0d,23L];
    private static object?[] CompanyIdentity()=>[Epoch,9L,"kp","kp",3L,null,null,"",null,"17",null,false,null,null,null];

    private static SqlFinancialGraphOriginal BorrowedCompanyGraph()
    {
        var identity=new SqlSectionIdentity(Owner,9,Epoch,"kp","kp",3,null,null,"",null,"17",null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var terms=CompanyTerms();
        for(var i=1;i<terms.Length;i++) cells[new(SqlWriteEntity.Contract,Owner,CompanyTermsNames[i])]=SqlWriteValue.From(terms[i]);
        cells[new(SqlWriteEntity.Object,9,"archived")]=SqlWriteValue.From(false);
        cells[new(SqlWriteEntity.Tag,23,"key")]=SqlWriteValue.From("kp");
        cells[new(SqlWriteEntity.Tag,23,"rules")]=SqlWriteValue.From("{}");
        cells[new(SqlWriteEntity.System,5,"contract_id")]=SqlWriteValue.From(Owner);
        cells[new(SqlWriteEntity.System,5,"stage_sys_src")]=SqlWriteValue.From(null);
        cells[new(SqlWriteEntity.Position,11,"system_id")]=SqlWriteValue.From(5L);
        cells[new(SqlWriteEntity.Position,11,"stage_src")]=SqlWriteValue.From(null);
        cells[new(SqlWriteEntity.Position,11,"price")]=SqlWriteValue.From(Math.BitIncrement(12.5d));
        return new(Guid.NewGuid().ToString("N"),identity,new(Owner,cells))
            {EstimateCells=true,IndependentCompanyQuantities=new HashSet<long>{11}};
    }

    [Theory]
    [InlineData("ok",true)]
    [InlineData("cursor",false)]
    [InlineData("history",false)]
    [InlineData("generation",false)]
    [InlineData("kinds",false)]
    [InlineData("nonce",false)]
    [InlineData("owner",false)]
    [InlineData("role",false)]
    [InlineData("company",false)]
    [InlineData("membership",false)]
    [InlineData("act",false)]
    [InlineData("link",false)]
    [InlineData("archive",false)]
    [InlineData("archive-missing",false)]
    public void WarmCompanySummarySelectionRequiresTheSameCompletedAuthoritativeOwner(string mode,bool expected)
    {
        var graph=BorrowedCompanyGraph();
        var original=graph;
        graph=mode switch
        {
            "role"=>graph with {EstimateCells=false},
            "company"=>graph with {Identity=graph.Identity with {CompanyId=null}},
            "membership"=>graph with {IndependentCompanyQuantities=null},
            _=>graph
        };
        if(mode is "archive" or "archive-missing")
        {
            var cells=graph.Graph.Cells.ToDictionary();
            var archive=new SqlWriteTarget(SqlWriteEntity.Object,graph.Identity.ObjectId,"archived");
            if(mode=="archive") cells[archive]=SqlWriteValue.From(true); else cells.Remove(archive);
            graph=graph with {Graph=new(Owner,cells)};
        }
        if(mode is "act" or "link")
        {
            var cells=graph.Graph.Cells.ToDictionary();
            cells[mode=="act"?new SqlWriteTarget(SqlWriteEntity.Act,1,"signed"):new SqlWriteTarget(SqlWriteEntity.Position,11,"stage_src")]=SqlWriteValue.From(mode=="act"? (object)false:2L);
            graph=graph with {Graph=new(Owner,cells)};
        }
        var held=new SqlWriteFeedCursor(Epoch,10,1,7);
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var source=new SqlFinancialGraphOriginal.UnchangedSummarySource(graph,held,kinds);
        var current=new SqlFeedSnapshot.OwnedProjectionCheckpoint(new(mode=="generation"?Guid.NewGuid():Epoch,mode=="cursor"?11:10,1,7),
            mode=="kinds"?new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,"other"}:kinds,false,mode=="history");
        Assert.Equal(expected,source.Matches(mode=="nonce"?Guid.NewGuid().ToString("N"):original.FixtureNonce,
            mode=="owner"?Owner+1:Owner,current));
    }

    [Theory]
    [InlineData("ok",true)]
    [InlineData("company",false)]
    [InlineData("terms-native",false)]
    [InlineData("tag",false)]
    [InlineData("tag-missing",false)]
    [InlineData("extra",false)]
    public void WarmCompanySummaryStillReadsExactNativeIdentityAndTermsWithoutGraph(string mode,bool expected)
    {
        var retained=BorrowedCompanyGraph();
        var identity=CompanyIdentity();
        if(mode=="company") identity[4]=4L;
        var terms=CompanyTerms();
        if(mode=="terms-native") terms[11]=12d;
        object?[][] tags=mode=="tag-missing"?[] : [[23L,"kp",mode=="tag"?"{ }":"{}"]];
        var sets=new List<(string[] Names,object?[][] Rows)>{
            (Enumerable.Range(0,identity.Length).Select(i=>"f"+i).ToArray(),[identity]),
            (CompanyTermsNames,[terms]),
            (["id","key","rules"],tags)};
        if(mode=="extra") sets.Add((["unexpected"],[[1]]));
        using var r=ScriptedReader.Of(sets.ToArray());
        Assert.Equal(expected,SqlFinancialGraphOriginal.MatchesUnchangedCompanySummaryNative(r,retained,default));
        Assert.True(retained.Graph.Cells[new(SqlWriteEntity.Position,11,"price")].MatchesNative(Math.BitIncrement(12.5d)));
        var sql=SqlFinancialGraphOriginal.UnchangedCompanySummaryTermsSql;
        Assert.StartsWith(SqlFinancialGraphOriginal.IdentitySql+"\nIF @@ROWCOUNT <> 1 RETURN;",sql);
        Assert.EndsWith(SqlLinkedFinancialGraph.LiteralTermsSql,sql);
        Assert.DoesNotContain("SELECT p.id,p.name,p.unit",sql);
        Assert.DoesNotContain("SELECT a.id,a.contract_id",sql);
        Assert.DoesNotContain("SELECT l.id,l.act_id",sql);
        Assert.DoesNotContain("SELECT s.id,s.name,s.contract_id",sql);
    }

    // Opt in on the existing reviewed company-KP copy only. A DataTableReader
    // must not acquire the real provider's completed native graph seal.
    private const string WarmCompanyConnection = "GMC_WARM_COMPANY_SNAPSHOT_CONNECTION";
    public sealed class WarmCompanySqlFactAttribute : FactAttribute
    {
        public WarmCompanySqlFactAttribute()
        {
            if (Environment.GetEnvironmentVariable(WarmCompanyConnection) is null)
                Skip = "Requires the pinned disposable company-KP SQL Snapshot.";
        }
    }

    [WarmCompanySqlFact]
    public void CompleteUnlinkedCompanySnapshotMatchesTheConservativeProofAndRechecksRoles()
    {
        const string database="GmcSmetaPilot_Test_Dot_WorkCompanyPeer_20261225", nonce="6c4a433ad90443629092646bb0adf64b";
        const int contract=37;
        var target=new SqlRuntimeInstallTarget(Environment.GetEnvironmentVariable(WarmCompanyConnection)!,Environment.MachineName,
            database,Guid.Parse("c7b49836-cc9c-4d3a-94ca-80869b8bff46"));
        using var conn=new Microsoft.Data.SqlClient.SqlConnection(target.ConnectionString);
        conn.Open();target.RequireIdentity(conn);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var floor=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
        Assert.Equal(Guid.Parse("3149bbdf-72a6-4bc2-b557-b97d0da12660"),floor.Cursor.ProtocolEpoch);
        var original=SqlFinancialGraphOriginal.Capture(conn,tx,contract,nonce,estimateCells:true);
        Assert.True(original.Graph.HasCompleteNativeSnapshot);
        Assert.False(original.Graph.HasLinkedWarmTerms);
        Assert.NotEmpty(original.IndependentCompanyQuantities!);
        var source=new SqlFinancialGraphOriginal.UnchangedSummarySource(original,floor.Cursor,floor.EnabledKinds);
        var current=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,displayed:floor.Cursor);
        Assert.True(source.Matches(nonce,contract,current));
        // Identical cells in a copied map do not carry the native proof.
        var copied=new SqlLinkedFinancialGraph.Snapshot(contract,original.Graph.Cells.ToDictionary());
        Assert.False(copied.HasCompleteNativeSnapshot);
        Assert.True((source with {Original=original with {Graph=copied}}).Matches(nonce,contract,current));
        Assert.False((source with {Original=original with {Identity=original.Identity with {ObjectId=long.MaxValue}}}).Matches(nonce,contract,current));
        Assert.False(source.Matches(nonce,contract,current with {HistoryLost=true}));
        var reread=SqlFinancialGraphOriginal.TryCaptureUnchangedCompanySummary(conn,tx,nonce,contract,current,source,null,default);
        Assert.NotNull(reread);Assert.Same(original.Graph,reread.Graph);
        Assert.True(original.IndependentCompanyQuantities!.SetEquals(reread.IndependentCompanyQuantities!));
        Assert.False(reread.EstimateCells);
        tx.Commit(); // SELECT-only Snapshot
    }

    private static SqlFinancialGraphOriginal BorrowedNumberedMainGraph()
    {
        var kp=BorrowedCompanyGraph();var cells=kp.Graph.Cells.ToDictionary();
        cells[new(SqlWriteEntity.Contract,Owner,"kind")]=SqlWriteValue.From("main");
        return kp with {Graph=new(Owner,cells),IndependentCompanyQuantities=null,Identity=kp.Identity with
            {Kind="main",AgreementId=4,AgreementVersion="0123456789ABCDEF",AnnexNumber="Прил. 1"}};
    }

    [Theory]
    [InlineData("ok",true)]
    [InlineData("old-cursor",false)]
    [InlineData("history",false)]
    [InlineData("unnumbered",false)]
    [InlineData("locked",false)]
    [InlineData("stage",false)]
    [InlineData("act",false)]
    [InlineData("other-contract",false)]
    [InlineData("stage-link",false)]
    [InlineData("role",false)]
    [InlineData("plan-role",false)]
    [InlineData("membership",false)]
    public void WarmNumberedMainPlanRetainsOnlyTheSameCompleteUnstagedAuthoritativeSource(string mode,bool expected)
    {
        var source=BorrowedNumberedMainGraph();
        source=mode switch
        {
            "unnumbered"=>source with {Identity=source.Identity with {AnnexNumber=""}},
            "locked"=>source with {Identity=source.Identity with {Locked=true}},
            "stage"=>source with {Identity=source.Identity with {StageOf=99}},
            "role"=>source with {EstimateCells=false},
            "plan-role"=>source with {SummaryLink=new("17","Прил. 1",null)},
            "membership"=>source with {IndependentCompanyQuantities=new HashSet<long>{11}},
            _=>source
        };
        if(mode is "act" or "other-contract" or "stage-link")
        {
            var cells=source.Graph.Cells.ToDictionary();
            if(mode=="act") cells[new(SqlWriteEntity.Act,1,"signed")]=SqlWriteValue.From(false);
            else if(mode=="other-contract") cells[new(SqlWriteEntity.Contract,Owner+1,"kind")]=SqlWriteValue.From("kp");
            else cells[new(SqlWriteEntity.Position,11,"stage_src")]=SqlWriteValue.From(12L);
            source=source with {Graph=new(Owner,cells)};
        }
        var cursor=new SqlWriteFeedCursor(Epoch,10,1,7);var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var retained=new SqlFinancialGraphOriginal.UnchangedSummarySource(source,cursor,kinds);
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(new(Epoch,mode=="old-cursor"?11:10,1,7),kinds,false,mode=="history");
        Assert.Equal(expected,retained.MatchesNumberedMainPlan(source.FixtureNonce,Owner,checkpoint));
        Assert.False(retained.Matches(source.FixtureNonce,Owner,checkpoint));
        Assert.False(retained.MatchesNumberedMainPlan(Guid.NewGuid().ToString("N"),Owner,checkpoint));
        Assert.False(retained.MatchesNumberedMainPlan(source.FixtureNonce,Owner+1,checkpoint));
    }

    [Theory]
    [InlineData("ok",true)]
    [InlineData("owner",false)]
    [InlineData("agreement",false)]
    [InlineData("annex",false)]
    [InlineData("parent-number",false)]
    [InlineData("parent-annex",false)]
    [InlineData("base",false)]
    [InlineData("terms",false)]
    [InlineData("tag",false)]
    [InlineData("missing-tag",false)]
    [InlineData("extra",false)]
    public void WarmNumberedMainReadsExactPlanOwnerLinkAndTermsWithoutRepublishingGeneralAdmission(string mode,bool expected)
    {
        var retained=BorrowedNumberedMainGraph();
        object?[] identity=[Epoch,9L,"kp","main",3L,4L,null,"Прил. 1","0123456789ABCDEF","17",null,false,null,null,null,"17","Прил. 1",null];
        if(mode=="owner") identity[1]=7L;
        if(mode=="agreement") identity[8]="1123456789ABCDEF";
        if(mode=="annex") identity[7]="Прил. 2";
        if(mode=="parent-number") identity[15]="18";
        if(mode=="parent-annex") identity[16]="Прил. 2";
        if(mode=="base") identity[17]="Прил. 1";
        var terms=CompanyTerms();terms[3]="main";
        if(mode=="terms") terms[11]=12d;
        object?[][] tags=mode=="missing-tag" ? [] : [[23L,"kp",mode=="tag"?"{ }":"{}"]];
        var sets=new List<(string[] Names,object?[][] Rows)>{
            (Enumerable.Range(0,identity.Length).Select(i=>"f"+i).ToArray(),[identity]),(CompanyTermsNames,[terms]),
            (["id","key","rules"],tags)};
        if(mode=="extra") sets.Add((["unexpected"],[[1]]));
        using var r=ScriptedReader.Of(sets.ToArray());
        var actual=SqlFinancialGraphOriginal.DecodeUnchangedNumberedMainSummaryPlan(r,retained,default);
        Assert.Equal(expected,actual is not null);
        if(actual is not null)
        {
            Assert.Same(retained.Graph,actual.Graph);Assert.Equal(retained.Identity,actual.Identity);
            Assert.Equal(new SqlFinancialGraphOriginal.PlanLink("17","Прил. 1",null),actual.SummaryLink);
            Assert.True(actual.EstimateCells);Assert.Null(actual.IndependentCompanyQuantities);
            Assert.True(SqlFinancialGraphCommand.SupportsSummaryNumberedMainPlanClear(actual));
            Assert.False(SqlFinancialGraphCommand.SupportsSummaryLegalMainPriceClear(actual));
            Assert.True(actual.Graph.Cells[new(SqlWriteEntity.Position,11,"price")].MatchesNative(Math.BitIncrement(12.5d)));
        }
        var sql=SqlFinancialGraphOriginal.UnchangedNumberedMainSummaryPlanTermsSql;
        Assert.StartsWith(SqlSectionOrderOriginal.SummaryPlanIdentitySql.TrimEnd(';')+" AND pm.epoch=@epoch;",sql);
        Assert.EndsWith(SqlLinkedFinancialGraph.LiteralTermsSql,sql);
        Assert.DoesNotContain("SELECT p.id,p.name,p.unit",sql);
        Assert.DoesNotContain("SELECT a.id,a.contract_id",sql);
        Assert.DoesNotContain("SELECT l.id,l.act_id",sql);
        Assert.DoesNotContain("SELECT s.id,s.name,s.contract_id",sql);
    }

    private static SqlFinancialGraphOriginal BorrowedOrdinaryAddendumGraph()
    {
        var main=BorrowedNumberedMainGraph();var cells=main.Graph.Cells.ToDictionary();
        cells[new(SqlWriteEntity.Contract,Owner,"kind")]=SqlWriteValue.From("dop");
        return main with {Graph=new(Owner,cells),Identity=main.Identity with
            {Kind="dop",BaseContractId=Owner+1,BaseNumber="MAIN-17",Number="ДС-17",AnnexNumber="ДС-1"}};
    }

    [Theory]
    [InlineData("ok",true)]
    [InlineData("cursor",false)]
    [InlineData("history",false)]
    [InlineData("base",false)]
    [InlineData("locked",false)]
    [InlineData("stage",false)]
    [InlineData("act",false)]
    [InlineData("other-contract",false)]
    [InlineData("stage-link",false)]
    [InlineData("role",false)]
    [InlineData("plan-role",false)]
    [InlineData("main-ok",true)]
    [InlineData("main-cursor",false)]
    [InlineData("main-history",false)]
    [InlineData("main-numbered",false)]
    [InlineData("main-base",false)]
    [InlineData("main-locked",false)]
    [InlineData("main-stage",false)]
    [InlineData("main-act",false)]
    [InlineData("main-other-contract",false)]
    [InlineData("main-stage-link",false)]
    [InlineData("main-role",false)]
    [InlineData("main-plan-role",false)]
    public void WarmOrdinaryLegalPairRequiresExactUnstagedSource(string mode,bool expected)
    {
        bool main=mode.StartsWith("main-",StringComparison.Ordinal);if(main) mode=mode[5..];
        var numbered=BorrowedNumberedMainGraph();
        var source=main ? numbered with {Identity=numbered.Identity with {AnnexNumber=""}} : BorrowedOrdinaryAddendumGraph();
        source=mode switch
        {
            "base"=>source with {Identity=source.Identity with {BaseContractId=main?Owner+1:null}},
            "numbered"=>source with {Identity=source.Identity with {AnnexNumber="Прил. 1"}},
            "locked"=>source with {Identity=source.Identity with {Locked=true}},
            "stage"=>source with {Identity=source.Identity with {StageOf=99}},
            "role"=>source with {EstimateCells=false},
            "plan-role"=>source with {SummaryLink=new("ДС-17","ДС-1","")},
            _=>source
        };
        if(mode is "act" or "other-contract" or "stage-link")
        {
            var cells=source.Graph.Cells.ToDictionary();
            if(mode=="act") cells[new(SqlWriteEntity.Act,1,"signed")]=SqlWriteValue.From(false);
            else if(mode=="other-contract") cells[new(SqlWriteEntity.Contract,Owner+1,"kind")]=SqlWriteValue.From("main");
            else cells[new(SqlWriteEntity.Position,11,"stage_src")]=SqlWriteValue.From(12L);
            source=source with {Graph=new(Owner,cells)};
        }
        var cursor=new SqlWriteFeedCursor(Epoch,10,1,7);var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var retained=new SqlFinancialGraphOriginal.UnchangedSummarySource(source,cursor,kinds);
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(new(Epoch,mode=="cursor"?11:10,1,7),kinds,false,mode=="history");
        Assert.Equal(expected,retained.MatchesLegalPair(source.FixtureNonce,Owner,checkpoint));
        Assert.False(retained.Matches(source.FixtureNonce,Owner,checkpoint));
        Assert.Equal(main && mode=="numbered",retained.MatchesNumberedMainPlan(source.FixtureNonce,Owner,checkpoint));
        Assert.False(retained.MatchesLegalPair(Guid.NewGuid().ToString("N"),Owner,checkpoint));
        Assert.False(retained.MatchesLegalPair(source.FixtureNonce,Owner+1,checkpoint));
    }

    [Theory]
    [InlineData("ok",true)]
    [InlineData("generic-owner",false)]
    [InlineData("generic-base",false)]
    [InlineData("plan-owner",false)]
    [InlineData("plan-base",false)]
    [InlineData("plan-agreement",false)]
    [InlineData("parent-number",false)]
    [InlineData("parent-annex",false)]
    [InlineData("missing-base-annex",false)]
    [InlineData("numbered-base",false)]
    [InlineData("terms",false)]
    [InlineData("tag",false)]
    [InlineData("extra",false)]
    [InlineData("main-ok",true)]
    [InlineData("main-generic-owner",false)]
    [InlineData("main-generic-base",false)]
    [InlineData("main-plan-owner",false)]
    [InlineData("main-plan-base",false)]
    [InlineData("main-plan-agreement",false)]
    [InlineData("main-parent-number",false)]
    [InlineData("main-parent-annex",false)]
    [InlineData("main-unexpected-base-annex",false)]
    [InlineData("main-numbered-base",false)]
    [InlineData("main-numbered",false)]
    [InlineData("main-terms",false)]
    [InlineData("main-tag",false)]
    [InlineData("main-extra",false)]
    public void WarmOrdinaryLegalPairKeepsBothNativeRolesAndSharedGraphOnlyAfterExactBaseProof(string mode,bool expected)
    {
        bool main=mode.StartsWith("main-",StringComparison.Ordinal);if(main) mode=mode[5..];
        var numbered=BorrowedNumberedMainGraph();
        var retained=main ? numbered with {Identity=numbered.Identity with {AnnexNumber=mode=="numbered"?"Прил. 1":""}} : BorrowedOrdinaryAddendumGraph();
        var h=retained.Identity;
        object?[] identity=[Epoch,9L,"kp",h.Kind,3L,4L,h.BaseContractId,h.AnnexNumber,"0123456789ABCDEF",h.Number,h.BaseNumber,false,null,null,null];
        object?[] plan=[..identity,h.Number,h.AnnexNumber,main?null:""];
        if(mode=="generic-owner") identity[1]=7L;
        if(mode=="generic-base") identity[6]=Owner+2;
        if(mode=="plan-owner") plan[1]=7L;
        if(mode=="plan-base") plan[10]="MAIN-18";
        if(mode=="plan-agreement") plan[8]="1123456789ABCDEF";
        if(mode=="parent-number") plan[15]="ДС-18";
        if(mode=="parent-annex") plan[16]="ДС-2";
        if(mode=="missing-base-annex") plan[17]=null;
        if(mode=="unexpected-base-annex") plan[17]="";
        if(mode=="numbered-base") plan[17]="Прил. 1";
        var terms=CompanyTerms();terms[3]=h.Kind;
        if(mode=="terms") terms[11]=12d;
        var sets=new List<(string[] Names,object?[][] Rows)>{
            (Enumerable.Range(0,identity.Length).Select(i=>"f"+i).ToArray(),[identity]),
            (Enumerable.Range(0,plan.Length).Select(i=>"f"+i).ToArray(),[plan]),(CompanyTermsNames,[terms]),
            (["id","key","rules"],[[23L,"kp",mode=="tag"?"{ }":"{}"]])};
        if(mode=="extra") sets.Add((["unexpected"],[[1]]));
        using var r=ScriptedReader.Of(sets.ToArray());
        var actual=SqlFinancialGraphOriginal.DecodeUnchangedLegalSummary(r,retained,default);
        Assert.Equal(expected,actual is not null);
        if(actual is {} admitted)
        {
            Assert.Same(retained.Graph,admitted.Financial.Graph);Assert.Same(admitted.Financial.Graph,admitted.Plan.Graph);
            Assert.Equal(retained.Identity,admitted.Financial.Identity);Assert.Equal(retained.Identity,admitted.Plan.Identity);
            Assert.Null(admitted.Financial.SummaryLink);Assert.False(admitted.Financial.EstimateCells);
            Assert.Equal(new SqlFinancialGraphOriginal.PlanLink(h.Number,h.AnnexNumber,main?null:""),admitted.Plan.SummaryLink);
            Assert.True(admitted.Plan.EstimateCells);
            Assert.Equal(!main,SqlFinancialGraphCommand.SupportsSummaryLegalAddendumPlanClear(admitted.Plan));
            Assert.Equal(main,SqlFinancialGraphCommand.SupportsSummaryLegalMainPriceClear(admitted.Financial));
            Assert.Equal(main,SqlFinancialGraphCommand.SupportsSummaryMainPlanWorkbook(admitted.Plan));
            Assert.False(SqlFinancialGraphCommand.SupportsSummaryNumberedMainPlanClear(admitted.Plan));
            Assert.False(SqlFinancialGraphCommand.SupportsSummaryMainPlanWorkbook(admitted.Financial));
            Assert.False(SqlFinancialGraphCommand.SupportsSummaryLegalAddendumPlanClear(admitted.Financial));
            Assert.Null(admitted.Financial.IndependentCompanyQuantities);Assert.Null(admitted.Plan.IndependentCompanyQuantities);
        }
        var sql=SqlFinancialGraphOriginal.UnchangedLegalSummaryTermsSql;
        Assert.StartsWith(SqlFinancialGraphOriginal.IdentitySql+"\nIF @@ROWCOUNT <> 1 RETURN;\n"+SqlSectionOrderOriginal.SummaryPlanIdentitySql.TrimEnd(';'),sql);
        Assert.EndsWith(SqlLinkedFinancialGraph.LiteralTermsSql,sql);
        Assert.DoesNotContain("SELECT p.id,p.name,p.unit",sql);
        Assert.DoesNotContain("SELECT a.id,a.contract_id",sql);
        Assert.DoesNotContain("SELECT l.id,l.act_id",sql);
        Assert.DoesNotContain("SELECT s.id,s.name,s.contract_id",sql);
    }

    [Fact]
    public void WarmSummaryGraphHandoffIsAfterPassiveFirstPaintAndRetainsFreshWriterProof()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var summary=App("EstimateView.ScopedSummaryFeed.cs");
        int paint=summary.IndexOf("displayReady?.Invoke(summary,borrowedAmounts,raw)",StringComparison.Ordinal);
        int warm=summary.IndexOf("TryCaptureUnchangedCompanySummary(conn,tx,nonce,contract,checkpoint,retainedFinancial,sharedPlans,token)",StringComparison.Ordinal);
        int cold=summary.IndexOf("financial ??= ReadScopedFinancialBasis",StringComparison.Ordinal);
        Assert.True(paint>=0 && warm>paint && cold>warm);
        int plan=summary.IndexOf("TryCaptureUnchangedNumberedMainSummaryPlan(",StringComparison.Ordinal);
        Assert.True(plan>warm && cold>plan);
        int legal=summary.IndexOf("TryCaptureUnchangedLegalSummary(",StringComparison.Ordinal);
        Assert.True(legal>plan && cold>legal);
        Assert.Contains("document.Kind is (\"main\" or \"dop\") && SqlFinancialGraphOriginal.TryCaptureUnchangedLegalSummary(",summary);
        Assert.Contains("financial=new(cursor,reusedLegal.Financial)",summary);
        Assert.Contains("numberedPlan=new(cursor,reusedLegal.Plan)",summary);
        Assert.Contains("if (financial is { } candidate && numberedPlan is { } planBasis)",summary);
        Assert.Contains("LegalAddendumSummaryPlanProven = planBasis.Original.SummaryLink?.BaseAnnex == \"\"",summary);
        Assert.Contains("numberedPlan=new(cursor,reusedPlan)",summary);
        Assert.DoesNotContain("financial=new(cursor,reusedPlan)",summary);
        Assert.Contains("if(numberedPlan is null)",summary);
        Assert.Contains("if (numberedPlan is null && !warmPlanRead && !locked",summary);
        int linked=summary.IndexOf("TryCaptureUnchangedNativeSummary(",StringComparison.Ordinal);
        Assert.True(linked>paint && warm>linked && cold>linked);
        Assert.Contains("warmPlanRead=native.PlanRead",summary);
        Assert.Contains("SupportsWarmNativeSummary(parent.Original)",App("EstimateView.FinancialGraph.cs"));
        Assert.Contains("!force ? CaptureWarmSummarySource(document, displayed) : null",App("EstimateView.CostSummary.cs"));
        Assert.Contains("canPreview ? StartProjection : null, retainedTotals, retainedFinancial",App("EstimateView.CostSummary.cs"));
        var gate=App("EstimateView.FinancialGraph.cs");
        Assert.Contains("ScopedEstimateReady(document)",gate);
        Assert.Contains("!HasUnsettledCacheWrites && !HasActiveCostGridEdit()",gate);
        var core=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlFinancialGraphCommand.cs"));
        var capture=core.Split("internal static SqlFinancialGraphOriginal? TryCaptureUnchangedCompanySummary(")[1]
            .Split("internal static bool MatchesUnchangedCompanySummaryNative(")[0];
        int native=capture.IndexOf("MatchesUnchangedCompanySummaryNative(reader,retained,token)",StringComparison.Ordinal);
        int admission=capture.IndexOf("ReadIndependentCompanyQuantities(conn,tx,retained.Identity,summaryPlans,token)",StringComparison.Ordinal);
        int publish=capture.IndexOf("return new(nonce,retained.Identity,retained.Graph) {IndependentCompanyQuantities=quantities}",StringComparison.Ordinal);
        Assert.True(native>=0 && admission>native && publish>admission);
        Assert.DoesNotContain("EstimateCells=true",capture);
    }

    [Fact]
    public void MissingDuplicateForeignAndIncompleteResultsAreNeverAccepted()
    {
        using var missing=new DataTableReader(Identity(0));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(missing,Owner,null,default));
        using var duplicate=new DataTableReader(Identity(2));
        Assert.Throws<InvalidDataException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(duplicate,Owner,null,default));
        using var foreign=new DataTableReader([Identity(1),..Graph(Owner+1)]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(foreign,Owner,null,default));
        using var shortGraph=new DataTableReader([Identity(1),..Graph().SkipLast(1)]);
        Assert.Throws<InvalidDataException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(shortGraph,Owner,null,default));
        using var extra=new DataTableReader([Identity(1),..Graph(),Table(["unexpected"])]);
        Assert.Throws<InvalidDataException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(extra,Owner,null,default));
        using var canceled=new DataTableReader([Identity(1),..Graph()]);
        Assert.Throws<OperationCanceledException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(canceled,Owner,null,new(true)));
    }
}
