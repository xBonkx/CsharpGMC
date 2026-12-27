using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateOpeningWholeRootProjectionTests
{
    private static readonly string[] Columns=["epoch","system_id","object_id","name","unit","catalog_item_id","note",
        "contract_name","system_name","form","id","purchase_price","qty","price","work_price","formulas","mask",
        "work_cost","work_sell","area_manual","extra_json","cost_color","basis","rules","id"];
    private const string RawMap=" { \"qty\":\"=2*4\", \"work_price\":\"=5*2\" } ";
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static object?[] Row(Guid epoch,long id) => [epoch,7L,9L,"root "+id,"u",id%2==0?100L+id:null,
        id%2==0?"":null,"KP","system","kp",id,id%2==0?0d:null,Math.BitIncrement(8d),Math.BitIncrement(2.675d),
        id%2==0?0d:null,RawMap,(int)SqlPositionFeedProjection.EstimateDraftFields,null,null,
        id%2==0?0d:null,id==2?"{\"m2\":1}":"{}",id%2==0?" ":null," basis ","{\"basis\":true}",id];

    [Fact]
    public void WholeOpeningPreservesExactNativeRowsAndUsesOnlyBoundedDecodeBlocks()
    {
        var epoch=Guid.NewGuid();var wanted=Enumerable.Range(1,515).Select(i=>(long)i).ToHashSet();
        // Missing native eligibility is legal; an unrequested eligible ID is not.
        var raw=wanted.Where(id=>id is not (17 or 300)).Order().Select(id=>Row(epoch,id)).ToArray();
        using var reader=ScriptedReader.Of((Columns,raw));
        var budget=new SqlFeedProjectionBudget();var blocks=new List<int>();
        var notes=new Dictionary<long,SqlNoteWriteBaseline>();
        var texts=new Dictionary<(long,string),SqlNoteWriteBaseline>();
        var cells=new Dictionary<(long,SqlPositionNumericField),SqlScopedNumericCell>();
        Assert.True(SqlPositionFeedProjection.DecodeEstimateOpening(reader,42,epoch,wanted,budget,default,block=>
        {
            blocks.Add(block.ProjectedRows);
            foreach(var note in block.Notes)notes.Add(note.PositionId,note);
            foreach(var text in block.AdditionalText)texts.Add((text.PositionId,text.Field),text);
            foreach(var number in block.Numbers.Where(n=>n.Field!=SqlPositionNumericField.ManualArea))
                Assert.Equal(V(RawMap),number.Formulas);
            foreach(var cell in SqlScopedNumericCell.FromProjection(block.Numbers,default))cells.Add((cell.PositionId,cell.Field),cell);
        }));
        Assert.Equal(new[]{256,256,1},blocks);
        Assert.Equal(raw.Select(r=>(long)r[10]!),notes.Keys);
        Assert.Equal(513*4+512,cells.Count); // exempt the real m2 row from manual-area authority
        Assert.Equal(513*4,texts.Count);
        foreach(var row in raw)
        {
            var id=(long)row[10]!;var original=notes[id];
            Assert.Equal(42L,original.ContractId);Assert.Equal(epoch,original.ProtocolEpoch);
            Assert.Equal(7L,original.SystemId);Assert.Equal(9L,original.ObjectId);
            Assert.Equal(V(row[3]),original.Name);Assert.Equal(V(row[4]),original.Unit);Assert.Equal(V(row[5]),original.CatalogId);
            Assert.Equal(V(row[6]),original.OriginalNote);
            Assert.Equal(V(row[3]),texts[(id,"name")].OriginalNote);Assert.Equal(V(row[4]),texts[(id,"unit")].OriginalNote);
            Assert.Equal(V(row[21]),texts[(id,"cost_color")].OriginalNote);Assert.Equal(V(row[22]),texts[(id,"basis")].OriginalNote);
            foreach(var (field,ordinal,formula) in new (SqlPositionNumericField Field,int Ordinal,object? Formula)[]
                { (SqlPositionNumericField.PurchasePrice,11,null),(SqlPositionNumericField.Quantity,12,"\"=2*4\""),
                  (SqlPositionNumericField.SalePrice,13,null),(SqlPositionNumericField.WorkPrice,14,"\"=5*2\"") })
            {
                var cell=cells[(id,field)];Assert.Equal(V(row[ordinal]),cell.Value);Assert.Equal(V(formula),cell.FormulaEvidence);
                Assert.True(SqlPlainPositionRead.SameIdentity(original,cell.Identity));
            }
            if(id==2)Assert.False(cells.ContainsKey((id,SqlPositionNumericField.ManualArea)));
            else Assert.Equal(V(row[19]),cells[(id,SqlPositionNumericField.ManualArea)].Value);
        }
        // Same budget as every old keyed native row: identity, note, map,
        // area classification, color, exact rule and allowed basis.
        var chargedColumns=new[]{3,4,7,8,9,6,15,20,21,23,22};
        Assert.Equal(raw.Sum(row=>chargedColumns.Sum(i=>(long)((row[i] as string)?.Length??0)*2)),budget.Bytes);
    }

    [Theory]
    [InlineData("foreign-id")]
    [InlineData("duplicate")]
    [InlineData("reordered")]
    [InlineData("epoch")]
    [InlineData("mask")]
    [InlineData("appended-id")]
    [InlineData("extra-result")]
    [InlineData("wrong-shape")]
    public void UnprovedWholeOpeningDiscardsAllScratchBlocksAndBudget(string fault)
    {
        var epoch=Guid.NewGuid();var wanted=Enumerable.Range(1,300).Select(i=>(long)i).ToHashSet();
        var raw=wanted.Order().Select(id=>Row(epoch,id)).ToArray();
        switch(fault)
        {
            case "foreign-id": raw[256][10]=raw[256][24]=900L;break;
            case "duplicate": raw[256][10]=raw[256][24]=256L;break;
            case "reordered": (raw[256],raw[257])=(raw[257],raw[256]);break;
            case "epoch": raw[256][0]=Guid.NewGuid();break;
            case "mask": raw[256][16]=(int)SqlPositionFeedFields.Quantity;break;
            case "appended-id": raw[256][24]=258L;break;
        }
        using var reader=fault=="extra-result"?ScriptedReader.Of((Columns,raw),(["surplus"],[[1L]])):
            fault=="wrong-shape"?ScriptedReader.Of((Columns[..^1],raw.Select(row=>row[..^1]).ToArray())):ScriptedReader.Of((Columns,raw));
        var budget=new SqlFeedProjectionBudget();budget.Charge(7);var trial=budget.Fork();
        var scratch=new List<SqlNoteWriteBaseline>();bool complete=false;
        try { complete=SqlPositionFeedProjection.DecodeEstimateOpening(reader,42,epoch,wanted,trial,default,block=>scratch.AddRange(block.Notes)); }
        catch(InvalidDataException) { }
        Assert.False(complete);
        if(fault!="wrong-shape")Assert.Equal(256,scratch.Count); // rejected AFTER one real block
        scratch.Clear(); // exactly the production fallback's unpublished scratch reset
        Assert.Empty(scratch);Assert.Equal(14,budget.Bytes);
    }

    [Fact]
    public void WholeOpeningKeepsTagAndCancellationGuards()
    {
        var epoch=Guid.NewGuid();var raw=Row(epoch,1);raw[23]="{}";
        using(var reader=ScriptedReader.Of((Columns,[raw])))
            Assert.True(SqlPositionFeedProjection.DecodeEstimateOpening(reader,42,epoch,new HashSet<long>{1},new(),default,block=>
                Assert.DoesNotContain(block.AdditionalText,n=>n.Field=="basis")));
        var candidates=Enumerable.Range(1,300).Select(i=>(long)i).ToHashSet();
        using var large=ScriptedReader.Of((Columns,candidates.Order().Select(id=>Row(epoch,id)).ToArray()));
        using var cancel=new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(()=>SqlPositionFeedProjection.DecodeEstimateOpening(large,42,epoch,candidates,new(),cancel.Token,_=>cancel.Cancel()));
    }

    [Fact]
    public void WholeOwnerNativeProjectionKeepsTheSameSqlGuardsAndOneProviderRead()
    {
        var sql=SqlPlainPositionRead.EstimateOpeningProjectionSql;
        Assert.Contains("SELECT TOP (@rootLimit) pm.epoch,",sql);
        Assert.Contains("JOIN dbo.positions p ON p.system_id=sy.id",sql);Assert.Contains("WHERE c.id=@contract AND pm.id=1 AND pm.protocol_version=2",sql);
        Assert.Contains(SqlWriteProtocolAdmission.Fixture32SchemaPredicate,sql);
        Assert.Contains("c.kind=N'kp' AND c.stage_of IS NULL AND c.base_contract_id IS NULL",sql);
        Assert.Contains("c.company_id IS NULL AND c.form IN (N'',N'kp')",sql);
        Assert.Contains("c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0",sql);
        Assert.Contains("c.locked=0",sql);Assert.Contains("ISNULL(p.out_of_kp,0)=0",sql);Assert.Contains("o.archived=0",sql);
        Assert.Contains("gmc_kp_archived:",sql);Assert.Contains("agreement_migration_links",sql);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL",sql);
        AssertExactSplit(sql);
        var parts=sql.Split("DECLARE @openingRootKeys",StringSplitOptions.None);
        Assert.Equal(2,parts.Length);
        string owner=parts[0],rootBatch=parts[1];
        var emptyBranch=rootBatch.Split("END ELSE IF @openingRootCount<@rootLimit BEGIN",StringSplitOptions.None);
        Assert.Equal(2,emptyBranch.Length);
        var empty=emptyBranch[0].Split("IF @openingRootCount=0 BEGIN",StringSplitOptions.None);
        Assert.Equal(2,empty.Length);
        Assert.Contains("DECLARE @openingRootCount int=0;",empty[0]);
        Assert.Contains("IF EXISTS(SELECT 1 FROM @openingOwner) BEGIN",empty[0]);
        var ownerBranch=empty[0].Split("IF EXISTS(SELECT 1 FROM @openingOwner) BEGIN",StringSplitOptions.None);
        Assert.Equal(2,ownerBranch.Length);
        Assert.DoesNotContain("INSERT INTO @openingRootKeys",ownerBranch[0]);
        Assert.Contains("INSERT INTO @openingRootKeys",ownerBranch[1]);
        Assert.Contains("SET @openingRootCount=@@ROWCOUNT;",ownerBranch[1]);
        Assert.EndsWith("END;",ownerBranch[1].Trim());
        Assert.Contains("SELECT TOP (@rootLimit) pm.epoch",empty[1]);
        Assert.Contains("WHERE 1=0 ORDER BY p.id;",empty[1]);
        Assert.DoesNotContain("HASH JOIN",empty[1]);
        Assert.DoesNotContain("INSERT INTO @openingIncoming",empty[1]);
        var bounded=emptyBranch[1];
        var capBoundary=bounded.LastIndexOf("END ELSE BEGIN",StringComparison.Ordinal);
        Assert.True(capBoundary>=0);
        string fallback=bounded[capBoundary..];
        var eligible=bounded[..capBoundary].Split("INSERT INTO @openingEligibleKeys (id,system_id)",StringSplitOptions.None);
        Assert.Equal(2,eligible.Length);
        var retained=eligible[1].Split("IF @openingEligibleCount>0 BEGIN",StringSplitOptions.None);
        Assert.Equal(2,retained.Length);
        var display=retained[1].Split("IF @@ROWCOUNT=@openingEligibleCount BEGIN",StringSplitOptions.None);
        Assert.Equal(2,display.Length);
        var fetch=display[1].Split("SELECT TOP (@rootLimit) @openingEpoch AS epoch",StringSplitOptions.None);
        Assert.Equal(2,fetch.Length);
        var rowBoundary=fetch[1].IndexOf("END ELSE BEGIN",StringComparison.Ordinal);
        Assert.True(rowBoundary>=0);
        string keysAndEdges=empty[0]+eligible[0],guardedKeys=retained[0],ownerFields=fetch[0],
            rows=fetch[1][..rowBoundary],metadataFallback=fetch[1][rowBoundary..];
        Assert.Contains("INSERT INTO @openingOwner (id,epoch)",owner);
        Assert.Contains("SELECT c.id,pm.epoch FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id",owner);
        Assert.Contains("FROM @openingOwner pm JOIN dbo.contracts c ON c.id=pm.id",fallback);
        Assert.Contains("JOIN dbo.systems sy ON sy.contract_id=c.id JOIN dbo.positions p ON p.system_id=sy.id",fallback);
        Assert.Contains("SELECT TOP (@rootLimit) p.id FROM @openingOwner pm JOIN dbo.systems sy ON sy.contract_id=pm.id",keysAndEdges);
        Assert.Contains("JOIN dbo.positions p ON p.system_id=sy.id WHERE ISNULL(p.out_of_kp,0)=0 AND",keysAndEdges);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL",keysAndEdges);
        Assert.Contains("IF @openingRootCount<@rootLimit BEGIN",rootBatch);
        Assert.Contains("INSERT INTO @openingIncoming (id)",keysAndEdges);
        Assert.Contains("SELECT k.id FROM @openingRootKeys k INNER HASH JOIN dbo.positions ch ON ch.parent_id=k.id",keysAndEdges);
        Assert.Contains("SELECT k.id FROM @openingRootKeys k INNER HASH JOIN dbo.positions ch ON ch.stage_src=k.id",keysAndEdges);
        Assert.Contains("UNION",keysAndEdges);Assert.DoesNotContain("UNION ALL",keysAndEdges);
        Assert.Contains("DECLARE @openingEligibleKeys TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED,system_id bigint NOT NULL)",keysAndEdges);
        Assert.Contains("DECLARE @openingDisplayKeys TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED,system_name nvarchar(255) NULL)",keysAndEdges);
        foreach(var type in new[]{
            "(OBJECT_ID(N'dbo.contracts'),N'object_id',127,NULL)", "(OBJECT_ID(N'dbo.contracts'),N'name',231,NULL)",
            "(OBJECT_ID(N'dbo.contracts'),N'form',231,NULL)", "(OBJECT_ID(N'dbo.systems'),N'id',127,NULL)",
            "(OBJECT_ID(N'dbo.systems'),N'name',231,510)", "(OBJECT_ID(N'dbo.tags'),N'rules',231,NULL)"})
            Assert.Contains(type,keysAndEdges);
        Assert.Contains("native.system_type_id=required.type_id AND native.user_type_id=required.type_id",keysAndEdges);
        Assert.Contains("native.max_length BETWEEN 2 AND required.max_bytes",keysAndEdges);
        Assert.Contains("SELECT p.id,sy.id FROM @openingRootKeys k JOIN dbo.positions p ON p.id=k.id",guardedKeys);
        Assert.Contains("SET @openingEligibleCount=@@ROWCOUNT;",guardedKeys);
        Assert.DoesNotContain("sy.name",guardedKeys);Assert.DoesNotContain("system_name",guardedKeys);
        Assert.Contains("INSERT INTO @openingDisplayKeys (id,system_name)",display[0]);
        Assert.Contains("SELECT k.id,sy.name FROM @openingEligibleKeys k INNER HASH JOIN dbo.systems sy ON sy.id=k.system_id",display[0]);
        Assert.Contains("WHERE sy.contract_id=@contract;",display[0]);
        Assert.DoesNotContain("dbo.positions",display[0]);Assert.DoesNotContain("NOT EXISTS",display[0]);
        Assert.Contains("JOIN @openingOwner pm ON pm.id=c.id",guardedKeys);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM @openingIncoming child WHERE child.id=p.id)",guardedKeys);
        Assert.DoesNotContain("p.formulas",guardedKeys);Assert.DoesNotContain("p.extra_json",guardedKeys);
        Assert.Contains("DECLARE @openingEpoch uniqueidentifier,@openingObject bigint",ownerFields);
        Assert.Contains("@openingName nvarchar(max),@openingForm nvarchar(max),@openingTagRules nvarchar(max)",ownerFields);
        Assert.Contains("@openingEpoch=pm.epoch,@openingObject=c.object_id,@openingName=c.name,@openingForm=c.form",ownerFields);
        Assert.Contains("@openingTagRules=(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form)",ownerFields);
        Assert.Contains("FROM @openingOwner pm JOIN dbo.contracts c ON c.id=pm.id;",ownerFields);
        Assert.Contains("p.system_id,@openingObject AS object_id,p.name",rows);
        Assert.Contains("@openingName AS name,k.system_name AS name,@openingForm AS form,p.id",rows);
        Assert.Contains("p.basis,CAST(@openingTagRules AS nvarchar(max)),p.id",rows);
        Assert.Contains("FROM @openingDisplayKeys k INNER LOOP JOIN dbo.positions p ON p.id=k.id ORDER BY k.id;",rows);
        Assert.DoesNotContain("dbo.systems",rows);Assert.DoesNotContain("dbo.contracts",rows);
        Assert.DoesNotContain("dbo.tags",rows);Assert.DoesNotContain("NOT EXISTS",rows);
        Assert.Contains("WHERE 1=0 ORDER BY p.id;",metadataFallback);
        Assert.Contains("FROM @openingRootKeys k JOIN dbo.positions p ON p.id=k.id",metadataFallback);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM @openingIncoming child WHERE child.id=p.id)",metadataFallback);
        foreach(var invariant in new[]{SqlWriteProtocolAdmission.Fixture32SchemaPredicate,"agreement_migration_links","c.kind=N'kp'",
            "c.company_id IS NULL","c.form IN (N'',N'kp')","c.locked=0","gmc_kp_archived:","o.archived=0",SplitContractEdges})
        {
            Assert.Contains(invariant,owner);
            Assert.DoesNotContain(invariant,rootBatch);
        }
        foreach(var dependency in new[]{"dbo.act_lines al","dbo.shipment_lines sl","dbo.movements m","dbo.procurement pr"})
        {
            Assert.Contains(dependency,guardedKeys);
            Assert.Contains(dependency,metadataFallback);
            Assert.DoesNotContain(dependency,rows);
            Assert.Contains(dependency,fallback);
            Assert.DoesNotContain(dependency,owner);
        }
        Assert.Contains(SplitPositionEdges,fallback);
        Assert.DoesNotContain(SplitPositionEdges,rows);
        Assert.DoesNotContain("OPTION (",sql);
        AssertExactSplit(SqlPlainPositionRead.SummaryRootProofSql);
        AssertExactSplit(SqlPlainPositionRead.MaterialsRootProofSql);
        foreach(var table in new[]{"dbo.procurement pr","dbo.act_lines al","dbo.shipment_lines sl","dbo.movements m"})
            Assert.Contains("NOT EXISTS(SELECT 1 FROM "+table,sql);
        Assert.Contains("p.area_manual,p.extra_json,p.cost_color,p.basis,(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form),p.id",sql);
        Assert.Contains("ORDER BY p.id;",sql);Assert.DoesNotContain("requested.",sql);Assert.DoesNotContain("{{",sql);

        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        var projection=File.ReadAllText(Path.Combine(root!.FullName,"src/GmcSmeta.Core/Db/SqlPositionFeedProjection.cs"));
        var read=projection.Split("internal static bool TryReadEstimateOpening(")[1].Split("internal static bool DecodeEstimateOpening(")[0];
        Assert.Equal(1,read.Split("SqlReadCancellation.ExecuteReader(command,token)").Length-1);
        Assert.Contains("candidates.Length+1",read);Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,tx)",read);
        Assert.Contains("ProjectNativeRow(reader,contract,id,budget,notes,numbers,text,",projection);
        Assert.Contains("ProjectNativeRow(reader,contract,position,textBudget,notes,numbers,additionalText,",projection);
        var app=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.App/EstimateView.ScopedCells.cs"));
        Assert.Contains("eligible.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)",app);
        Assert.Contains("eligible.Length>SqlNoteWriteBaseline.MaxRefreshPositions && eligible.SequenceEqual(ids)",app);
        Assert.Contains("var wholeBudget=budget.Fork()",app);
        Assert.Contains("notes.Clear();numbers.Clear();additionalText.Clear();",app);
        Assert.Contains("if(!wholeEstimateOpening)",app);
        Assert.Contains("CopyRootProjection(projection,projection.ProjectedRows)",app);
        var plain=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs"));
        Assert.Contains("WholeOwnerRootProof(string template) => SplitIndependentIncomingEdges(WithSchema32Eligibility(template))",plain);
        Assert.Contains("if(splitIncoming) predicate=SplitIndependentIncomingEdges(predicate)",plain);
        Assert.Contains("template=SplitIndependentIncomingEdges(template)",plain);
    }

    private const string CombinedContractEdges="NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)";
    private const string SplitContractEdges="NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id) AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)";
    private const string CombinedPositionEdges="NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)";
    private const string SplitPositionEdges="NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)";

    private static void AssertExactSplit(string sql)
    {
        Assert.Contains(SplitContractEdges,sql);Assert.Contains(SplitPositionEdges,sql);
        Assert.DoesNotContain(CombinedContractEdges,sql);Assert.DoesNotContain(CombinedPositionEdges,sql);
    }

    [Fact]
    public void WholeOwnerIncomingEdgesReuseExistingReadOnlySplitWithoutChangingWriterProof()
    {
        string existing=SqlPlainPositionRead.IndependentRootWithoutProcurement(lockAbsence:false);
        string split=SqlPlainPositionRead.IndependentRootWithoutProcurement(lockAbsence:false,splitIncoming:true);
        AssertExactSplit(split);
        Assert.Equal(existing,split.Replace(SplitContractEdges,CombinedContractEdges,StringComparison.Ordinal)
            .Replace(SplitPositionEdges,CombinedPositionEdges,StringComparison.Ordinal));
        // The default write route still has its exact original HOLDLOCK predicates.
        string writer=SqlPlainPositionRead.IndependentRootWithoutProcurement(lockAbsence:true);
        Assert.Contains(CombinedContractEdges.Replace("dbo.contracts d WHERE","dbo.contracts d WITH(HOLDLOCK) WHERE",StringComparison.Ordinal),writer);
        Assert.Contains(CombinedPositionEdges.Replace("dbo.positions ch WHERE","dbo.positions ch WITH(HOLDLOCK) WHERE",StringComparison.Ordinal),writer);
        Assert.Contains(CombinedContractEdges,SqlPlainPositionRead.PlainOwnedRootReceiptEligibility);
        Assert.Contains(CombinedPositionEdges,SqlPlainPositionRead.PlainOwnedRootReceiptEligibility);
        // Component-specific cost text still has the exact legitimate child exception.
        Assert.Contains("ch.stage_src=p.id OR",SqlPlainPositionRead.PlainComponentFamilyReceiptEligibility);
    }
}
