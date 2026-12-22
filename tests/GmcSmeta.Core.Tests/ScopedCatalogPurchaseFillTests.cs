using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedCatalogPurchaseFillTests
{
    private static SqlCatalogPurchaseSource.Row Row(long id,long? sku,double? buy=null,bool included=true,bool plain=true) =>
        new(id,8,sku,buy,included,plain);
    private static SqlCatalogPurchaseSource.Candidate Price(long id,long sku,double? retail,double? buy,long system=19) =>
        new(sku,id,system,retail,buy);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(17.25d)]
    public void NewestRetailPositionOwnsThePurchaseEvenIfBlankOrZero(double? latest)
    {
        var rows=new[]{Row(1,81),Row(2,81,0),Row(3,81,90),Row(4,81,included:false),Row(5,null),Row(6,82)};
        var source=new SqlCatalogPurchaseSource(77,rows,[Price(80,81,30,latest),Price(79,81,40,100),Price(83,81,0,500),
            Price(88,81,-2,900),Price(91,82,null,77)]);
        var plan=source.Choices();
        if (latest is null or 0d) Assert.Empty(plan);
        else { var price=Assert.Single(plan); Assert.Equal(1L,price.Key); Assert.Equal(latest.Value,price.Value); }
    }

    [Fact]
    public void OwnWritesAreNormalizedButEveryRelevantSkuMemberAndRetailBitStaysInTheWitness()
    {
        var own=new HashSet<long>{1}; var r=Row(1,81); var blank=Price(1,81,2,null,8); var donor=Price(80,81,17,20);
        var before=new SqlCatalogPurchaseSource(77,[r],[donor,blank]);
        string Finger(SqlCatalogPurchaseSource.Row row,params SqlCatalogPurchaseSource.Candidate[] candidates)=>
            new SqlCatalogPurchaseSource(77,[row],candidates).Evidence(own);
        var proof=before.Evidence(own);
        Assert.Equal(proof,Finger(r with { Purchase=20 },blank with { Purchase=20 },donor));
        foreach (var changed in new[]{donor with { Id=81 },donor with { Purchase=Math.BitIncrement(20d) },
            donor with { Retail=Math.BitIncrement(17d) },donor with { System=55 },donor with { Sku=82 }})
            Assert.NotEqual(proof,Finger(r,blank,changed));
        Assert.NotEqual(proof,Finger(r,blank,donor,Price(5,81,null,null)));
        Assert.NotEqual(proof,Finger(r with { Sku=99 },blank,donor));
        Assert.NotEqual(proof,Finger(r,blank with { Retail=0 },donor));
    }

    [Fact]
    public void MixedUnsafeSelectionOrTruncatedSkuNeverBecomesAPartialFill()
    {
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogPurchaseSource(77,
            [Row(1,81),Row(2,81,plain:false)],[Price(80,81,12,16)]).Choices());
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogPurchaseSource(77,
            [Row(1,81)],[Price(80,81,12,-2)]).Choices());
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogPurchaseSource(77,[Row(1,81)],
            Enumerable.Range(1,SqlCatalogFillWorkRanges.MaxHistoryPerKey+1).Select(i=>Price(i,81,3,7))));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogPurchaseSource(77,
            Enumerable.Range(1,SqlCatalogFillWorkSource.MaxTargets+1).Select(i=>Row(i,81)),[Price(80,81,12,9)]).Choices());
    }

    [Fact]
    public void FinancialBatchAndConfirmedInverseOwnOnlyBlanksAndTheirFormula()
    {
        var atoms=new Dictionary<SqlWriteTarget,SqlWriteValue>{
            [new(SqlWriteEntity.Object,9,"archived")]=SqlWriteValue.From(false),
            [new(SqlWriteEntity.Contract,77,"stage_rest")]=SqlWriteValue.From(false),
            [new(SqlWriteEntity.System,8,"contract_id")]=SqlWriteValue.From(77L)};
        const string map=""" { "qty":"=2*4", "purchase_price":"=3+4" } """;
        foreach (var id in new[]{1L,2L,3L})
        {
            atoms[P(id,"system_id")]=SqlWriteValue.From(8L); atoms[P(id,"purchase_price")]=SqlWriteValue.From(id==2?0d:(double?)null);
            atoms[P(id,"formulas")]=SqlWriteValue.From(id==1?map:null);
        }
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),
            new(77,9,Guid.NewGuid(),"","kp",91,null,null,"",null,null,null,false,true),new(77,atoms));
        var s=new SqlCatalogPurchaseSource(77,[Row(1,81),Row(2,81,0),Row(3,82)],[Price(70,81,30,17.25),Price(79,82,17,16.75)]);
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateCatalogPurchase(original,s,Guid.NewGuid(),session)!;
        Assert.Equal(4,command.Intent.Changes.Count);
        Assert.Contains(command.Intent.Changes,c=>c.Target==P(3,"formulas") && c.Expected.Equals(c.Desired));
        Assert.Equal(17.25d,command.ExpectedGraph.Cells[P(1,"purchase_price")].Value);
        Assert.Equal(16.75d,command.ExpectedGraph.Cells[P(3,"purchase_price")].Value);
        Assert.Equal(0d,command.ExpectedGraph.Cells[P(2,"purchase_price")].Value);
        Assert.Null(command.ExpectedGraph.Cells[P(3,"formulas")].Value);
        Assert.Equal(SqlFormulaKeyEvidence.Read(atoms[P(1,"formulas")],"qty"),
            SqlFormulaKeyEvidence.Read(command.ExpectedGraph.Cells[P(1,"formulas")],"qty"));
        Assert.Null(SqlFormulaKeyEvidence.Read(command.ExpectedGraph.Cells[P(1,"formulas")],"purchase_price").Value);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="catalog_purchase_source");
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateCatalogPurchase(
            original with { Identity=original.Identity with { Locked=true } },s,Guid.NewGuid(),session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateCatalogPurchase(original,
            new(78,[Row(1,81)],[Price(70,81,30,17.25)]),Guid.NewGuid(),session));
    }

    [Fact]
    public void ToolbarAndMenuOnlyEnterTheGuardedRouteAndHandoffDoesNotRejectItsOwnPendingWrite()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while (root!=null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        string App(string name)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",name));
        var entry=App("EstimateView.Materials.cs").Split("private async void MaterialsCatalog_Click")[1];
        Assert.True(entry.IndexOf("await FillMaterialsCatalogAsync();",StringComparison.Ordinal)<
            entry.IndexOf("SqlServerCostOperations.FillPurchaseFromCatalog",StringComparison.Ordinal));
        var ui=App("EstimateView.Materials.Catalog.cs");
        Assert.Contains("SqlCatalogPurchaseSource.CanSeek(c,tx,ct)",ui);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",ui);
        var handoff=ui.Split("bool BeforeAdmission()=>")[1].Split("_materialsCatalogPreparing=true;")[0];
        Assert.DoesNotContain("ScopedEstimateReady",handoff); Assert.DoesNotContain("CatalogOwnerReady",handoff);
        Assert.Contains("ReferenceEquals(estimateCursor,_scopedCursor)",handoff);
        Assert.Contains("ReferenceEquals(cursor,_catalogIndexCursor)",handoff);
        Assert.Contains("CommandBinding(MaterialsCatalogCommand, MaterialsCatalog_Click",App("EstimateView.MaterialsPanel.cs"));
        Assert.Contains("_ = ProbeMaterialsCatalogAsync(scoped);",App("EstimateView.ScopedMaterialsFeed.cs"));
    }

    [Fact]
    public void NamedLeadingIndexLocksEvenEmptyHistoryAndDoesNotFilterBeforeBudget()
    {
        var proof=SqlCatalogPurchaseSource.IndexSql;
        foreach (var key in new[]{"catalog_item_id","parent_id","stage_src","act_lines","procurement","shipment_lines","movements",
            "N'dbo.contracts',N'id'","N'dbo.objects',N'id'","N'dbo.positions',N'id'","key_ordinal=1","has_filter=0",
            "is_disabled=0","is_hypothetical=0","allow_row_locks=1","is_memory_optimized=0","i.type=1 AND i.is_unique=1"})
            Assert.Contains(key,proof);
        var history=SqlCatalogPurchaseSource.HistorySql("sku]idx",2,true);
        Assert.Contains("HOLDLOCK,ROWLOCK,FORCESEEK ([sku]]idx] (catalog_item_id))",history);
        Assert.Contains("(@id0),(@id1)",history);
        Assert.DoesNotContain("price>0",history); Assert.DoesNotContain("purchase_price IS NOT NULL",history);
        Assert.DoesNotContain("HOLDLOCK",SqlCatalogPurchaseSource.HistorySql("sku",1,false));
    }
    [Fact]
    public void LargeEstimateChecksAllRowsButStillChangesOnlyMissingPrices()
    {
        var rows=Enumerable.Range(1,2500).Select(i=>Row(i,81,i==2500?null:i%2==0?0:12));
        var source=new SqlCatalogPurchaseSource(77,rows,[Price(3000,81,12,16)]);
        Assert.Equal(new KeyValuePair<long,double>(2500,16),Assert.Single(source.Choices()));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogPurchaseSource(77,
            Enumerable.Range(1,SqlCatalogPurchaseSource.MaxMembers+1).Select(i=>Row(i,81,0)),[]));
    }

    [Fact]
    public void EachMissingRangeGetsOneExactIndexAndPhysicalKeysAreNeverRebuilt()
    {
        var all=Enumerable.Range(1,12).ToArray();
        Assert.Empty(SqlCatalogPurchaseIndexes.Missing(all));
        Assert.Equal(Enumerable.Range(1,9),SqlCatalogPurchaseIndexes.Missing([10,11,12]));
        foreach (var slot in all)
        {
            var remaining=all.Where(i=>i!=slot);
            var (table,key)=SqlCatalogPurchaseIndexes.Ranges[slot-1];
            Assert.Contains($"({slot},N'dbo.{table}',N'{key}')",SqlCatalogPurchaseSource.IndexSql);
            if (slot>=10)
            {
                Assert.Throws<InvalidOperationException>(()=>SqlCatalogPurchaseIndexes.Missing(remaining));
                Assert.Throws<ArgumentOutOfRangeException>(()=>SqlCatalogPurchaseIndexes.CreateSql(slot));
                continue;
            }
            Assert.Equal(slot,Assert.Single(SqlCatalogPurchaseIndexes.Missing(remaining)));
            var sql=SqlCatalogPurchaseIndexes.CreateSql(slot);
            Assert.Contains($" ON dbo.{table}({key});",sql);
            Assert.Contains("sys.indexes",sql);
            Assert.Contains("TYPE_ID(N'bigint')",sql);
            foreach (var forbidden in new[]{"DROP ","ALTER ","GRANT ","INSERT ","UPDATE ","DELETE "})
                Assert.DoesNotContain(forbidden,sql,StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("shipment_lines",SqlCatalogFillWorkRanges.IndexProofSql);
    }

    [Fact]
    public void DdlIsConfinedToAdministrativeSetupAndFollowedByTheRuntimeProof()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while (root!=null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        var program=Read("tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs");
        var backup=program.IndexOf("var backupPath = Backup(",StringComparison.Ordinal);
        Assert.True(backup>0 && program.IndexOf("=> SqlRuntimeObjectCreateUpgrade.PrepareCatalogPurchase",StringComparison.Ordinal)>backup);
        Assert.Contains("UNKNOWN_COMMIT_REQUIRES_INSPECTION",program);
        var status=program.Split("if (catalogStatus)")[1].Split("if (args[0]")[0];
        Assert.Contains("IsolationLevel.Snapshot",status);
        Assert.DoesNotContain("Ensure(",status);
        var installer=Read("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs");
        Assert.Contains("SqlCatalogPurchaseIndexes.Ensure(conn, tx)",installer);
        var ddl=Read("src/GmcSmeta.Core/Db/SqlCatalogPurchaseIndexes.cs");
        Assert.True(ddl.IndexOf("SqlCatalogPurchaseSource.CanSeek",StringComparison.Ordinal)>
            ddl.IndexOf("create.ExecuteNonQuery()",StringComparison.Ordinal));
        var ui=Read("src/GmcSmeta.App/EstimateView.Materials.Catalog.cs");
        Assert.DoesNotContain("SqlCatalogPurchaseIndexes.Ensure",ui);
        Assert.DoesNotContain("CREATE INDEX",ui);
    }
}
