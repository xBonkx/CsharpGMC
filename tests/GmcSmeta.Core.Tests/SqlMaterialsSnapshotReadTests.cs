using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// The Materials Snapshot batch decodes the table, the bulk-markup operands and the linked
/// financial graph from one positions read. These checks run the production decoders over a
/// scripted reader with the same native rows; they need no SQL Server.
/// </summary>
public sealed class SqlMaterialsSnapshotReadTests
{
    private static readonly Guid Epoch = Guid.Parse("9d5b1c2a-3f4e-4a6b-8c7d-0e1f2a3b4c5d");
    private const long Owner = 1, StageContract = 2, Object = 100;

    private sealed record Sec(long Id, long Contract, string Name, long? Order, long? Parent = null);

    private sealed record Pos(long Id, long SystemId, long SystemOrder, long? Order, long? ParentId, string Name, string Unit,
        double Qty, double Price, double? PurchasePrice = null, string Formulas = "", bool OutOfKp = false,
        long? ProcurementId = null, double? Fact = null, string? Supplier = null, long? CatalogId = null,
        string CostColor = "", string CostNote = "", string ExtraJson = "", long? StageSrc = null, long Contract = Owner, long? SupplierId = null);

    private static readonly Sec[] Sections =
    [
        new(10, Owner, "Система А", 2),
        new(11, Owner, "Подраздел Б", 1, 10),
        new(20, StageContract, "Этап", 1),
    ];

    // p.id order differs from the table order on purpose: the batch arrives ordered by id.
    private static readonly Pos[] Positions =
    [
        new(101, 10, 2, 2, null, "Уголок 50", "кг", 10, 500, 300, ProcurementId: 7, Fact: 280,
            Supplier: "Металл-снаб", SupplierId: 77, CatalogId: 55, CostColor: "#FFF3B0", CostNote: "срочно"),
        new(102, 10, 2, 1, 101, "Комплектующая", "шт", 2, 100),
        new(103, 11, 1, 1, null, "Вне КП", "шт", 1, 10, OutOfKp: true),
        new(104, 11, 1, 1, null, "Труба", "м", 20, 250, 150, Formulas: "{\"price\":\"=100*2.5\"}"),
        new(105, 10, 2, 1, null, "Болт", "шт", 5, 20),
        new(106, 20, 1, 1, null, "Позиция этапа", "шт", 1, 40, Contract: StageContract, StageSrc: 101),
        new(107, 11, 1, null, null, "Гайка", "шт", 5, 10),
    ];

    // Systems by [order], id; positions by sy.[order], sy.id, p.[order] (NULL first), p.id.
    private static readonly long[] TableOrder = [107, 104, 102, 105, 101];

    private static readonly string[] HeaderExtras =
        ["material_transport_cost","material_transport_note","material_object_id","material_object_archived","material_protocol","material_schema","material_archived","material_rule_key","material_rule_json","material_rule_oversized","material_native_large_rules","material_tag_rank"];
    private static readonly string[] GraphContractColumns =
        ["id", "name", "object_id", "kind", "stage_of", "stage_rest", "stage_sum", "locked", "form",
         "smr_mode", "smr_percent", "smr_amount", "transport_amount", "pnr_amount", "material_tag_id"];
    private static readonly string[] GraphSystemColumns = ["id", "name", "contract_id", "stage_sys_src", "smr_amount"];
    private static readonly string[] GraphPositionColumns =
        ["id", "name", "unit", "system_id", "stage_src", "parent_id", "out_of_kp", "qty", "price", "purchase_price",
         "formulas", "work_price", "work_sell", "work_cost"];
    private static readonly string[] GraphActColumns = ["id", "contract_id", "signed", "smr_amount"];
    private static readonly string[] GraphActLineColumns = ["id", "act_id", "position_id", "price", "qty", "work_price"];
    private static readonly string[] GraphObjectColumns = ["id", "archived"];
    private static readonly string[] GraphTagColumns = ["id", "key", "rules"];
    private static readonly string[] MaterialsPositionColumns =
        ["epoch", "system_id", "object_id", "name", "unit", "catalog_item_id", "price", "name", "name", "form",
         "purchase_price", "formulas", "id", "cost_price", "id", "stage_src", "parent_id", "out_of_kp", "qty",
         "work_price", "work_sell", "work_cost", "name", "cost_color", "cost_note", "extra_json", "order", "contract_id", "supplier_id"];

    private static object?[] GraphContract(long id) =>
        [id, id == Owner ? "КП" : "Этап", Object, "kp", id == Owner ? null : (long?)Owner, false, null, false, "",
            "pos", 0d, 0d, id == Owner ? 12000.5 : 0d, 0d, null];
    private static object?[] GraphPosition(Pos p) =>
        [p.Id, p.Name, p.Unit, p.SystemId, p.StageSrc, p.ParentId, p.OutOfKp, p.Qty, p.Price, p.PurchasePrice, p.Formulas, null, null, null];
    private static object?[] MaterialsPosition(Pos p) =>
        [Epoch, p.SystemId, Object, p.Name, p.Unit, p.CatalogId, p.Price, "КП №1", Sections.Single(s => s.Id == p.SystemId).Name, "",
         p.PurchasePrice, p.Formulas, p.ProcurementId, p.Fact, p.Id,
         p.StageSrc, p.ParentId, p.OutOfKp, p.Qty, null, null, null,
         p.Supplier ?? "", p.CostColor, p.CostNote, p.ExtraJson, p.Order, p.Contract, p.SupplierId];

    // transport, transport cost, transport note, locked; then the markup owner predicates:
    // object not archived, write protocol v2, schema 32, KP not archived.
    private static object?[] Document(bool archived = false, bool protocol = true, bool schema32 = true, bool kpArchived = false) =>
        [12000.5, null, "{\"sup\":[\"Транспорт\"]}", false, !archived, protocol, schema32, kpArchived];

    private static ScriptedReader Graph(Pos[] positions, long[] contracts) => ScriptedReader.Of(
        (GraphContractColumns, contracts.Select(GraphContract).ToArray()),
        (GraphSystemColumns, Sections.Select(s => (object?[])[s.Id, s.Name, s.Contract, null, null]).ToArray()),
        (GraphPositionColumns, positions.Select(GraphPosition).ToArray()), (GraphActColumns, []),
        (GraphActLineColumns, []), (GraphObjectColumns, [[Object, false]]), (GraphTagColumns, []));

    // Transport/lock come from the physical contract in the graph. Use different
    // foreign header cells to prove that even their presence cannot lend ownership.
    private static object?[] MaterialContract(long id, object?[] document)
    {
        var native = GraphContract(id);
        var archive = !(bool)document[4]!;
        if (id!=Owner) return [..native, null, null, Object, archive, false, false, false, null, null, false, null, 1L];
        native[12] = document[0]; native[7] = document[3];
        return [..native, document[1], document[2], Object, archive, ..document[5..], null, null, false, null, 1L];
    }

    // Five result sets. Every contract header carries its native object/tag join.
    private static ScriptedReader Batch(Pos[] positions, object?[] document, long[]? contracts = null, Sec[]? sections = null,
        Func<long,object?[],object?[]>? changeHeader = null) =>
        ScriptedReader.Of(
        ([..GraphContractColumns, ..HeaderExtras], (contracts ?? [Owner, StageContract])
            .Select(id=>changeHeader?.Invoke(id, MaterialContract(id,document)) ?? MaterialContract(id,document)).ToArray()),
        ([.. GraphSystemColumns, "parent_id", "order"], (sections ?? Sections).OrderBy(s => s.Id)
            .Select(s => (object?[])[s.Id, s.Name, s.Contract, null, null, s.Parent, s.Order]).ToArray()),
        (MaterialsPositionColumns, positions.Select(MaterialsPosition).ToArray()),
        (GraphActColumns, []), (GraphActLineColumns, []));

    private static SqlMaterialsSnapshotRead.Result Read(Pos[]? positions = null, object?[]? document = null,
        bool captureProcurementIdentity = true) =>
        SqlMaterialsSnapshotRead.Read(Batch(positions ?? Positions, document ?? Document()), (int)Owner,
            captureProcurementIdentity, CancellationToken.None);

    private static object?[] LegacyPosition(Pos p) =>
        [p.Id, p.SystemId, p.ParentId, p.Name, p.Unit, p.Qty, p.Price, p.PurchasePrice, p.Fact, p.Supplier ?? "",
         p.CostColor, p.CostNote, p.ExtraJson, p.ProcurementId, p.SupplierId];

    private static string Native(string column)
    {
        var dot = column.IndexOf('.');
        return (dot < 0 ? column : column[(dot + 1)..]).Replace("[", "").Replace("]", "");
    }

    private static string[] SelectList(string sql)
    {
        var start = sql.IndexOf("SELECT ", StringComparison.Ordinal) + "SELECT ".Length;
        var end = sql.IndexOf("FROM ", start, StringComparison.Ordinal);
        return sql[start..end].Split(',').Select(c => Native(c.Trim())).ToArray();
    }

    [Fact]
    public void BatchDecodesTheSameGraphAsThePlainRead()
    {
        var plain = SqlLinkedFinancialGraph.Read(Owner, Graph(Positions, [Owner, StageContract]), null);
        var shared = Read();

        Assert.NotNull(plain);
        Assert.True(shared.GraphRequested);
        Assert.NotNull(shared.Graph);
        Assert.True(SqlLinkedFinancialGraph.Same(plain, shared.Graph!));
        Assert.Equal(plain.Cells.Count, shared.Graph.Cells.Count);
        // The same insertion order: id order and plain statement column order.
        Assert.Equal(plain.Cells.Keys.ToArray(), shared.Graph.Cells.Keys.ToArray());
        // Cells of the caller's extra columns never enter the graph.
        Assert.DoesNotContain(shared.Graph.Cells, c => c.Key.Entity == SqlWriteEntity.Position &&
            c.Key.Field is ("cost_color" or "cost_note" or "extra_json" or "order" or "contract_id" or "catalog_item_id" or "cost_price"));
    }

    [Fact]
    public void OnePhysicalOwnerHeaderSuppliesNativeGraphAndMaterialDisplay()
    {
        var statements = SqlMaterialsSnapshotRead.BatchSql.Split(';',StringSplitOptions.RemoveEmptyEntries)
            .Select(s=>s.Trim()).Where(s=>s.StartsWith("SELECT ",StringComparison.Ordinal)).ToArray();
        Assert.Equal(5,statements.Length);
        Assert.DoesNotContain(statements,s=>s.StartsWith("SELECT t.id,t.[key],t.rules",StringComparison.Ordinal));
        var header = Assert.Single(statements.Where(s=>s.Contains(" AS material_transport_cost")));
        Assert.Contains("FROM dbo.contracts c JOIN @owners o ON o.id=c.id",header);
        Assert.Contains("LEFT JOIN dbo.objects mo ON mo.id=c.object_id",header);
        Assert.DoesNotContain(statements,s=>s.StartsWith("SELECT o.id,o.archived",StringComparison.Ordinal));
        Assert.Contains("c.id=@owner AND pm.id=1 AND pm.protocol_version=2",header);
        Assert.Contains("mo.archived AS material_object_archived",header); Assert.Contains("pm.epoch IS NOT NULL",header);
        Assert.Contains("N'schema_version' AND [value]=N'32'",header);
        Assert.Contains("N'gmc_kp_archived:'",header);
        Assert.Contains("t.[key] AS material_rule_key",header);
        Assert.Contains("DATALENGTH(t.rules)<=32000 THEN t.rules END AS material_rule_json",header);
        Assert.Contains("ROW_NUMBER() OVER (PARTITION BY t.id ORDER BY CASE WHEN c.id=@owner THEN 0 ELSE 1 END,c.id)",header);
        Assert.DoesNotContain(statements,s=>s.StartsWith("SELECT c.transport_amount,c.transport_cost",StringComparison.Ordinal));
        var doc=Document();
        doc[0]=-17.235d; doc[1]=0d; doc[2]="owner note"; doc[3]=true;
        var result=Read(document:doc);
        Assert.Equal(-17.235m,result.Data.TransportAmount);
        Assert.Equal(0m,result.Data.TransportCost);
        Assert.Equal("owner note",result.Data.TransportNoteJson); Assert.True(result.Data.Locked);
        Assert.NotNull(result.Graph);
        Assert.True(result.Graph.Cells[new(SqlWriteEntity.Contract,Owner,"locked")].MatchesNative(true));
        Assert.True(result.Graph.Cells[new(SqlWriteEntity.Contract,Owner,"transport_amount")].MatchesNative(-17.235d));
        Assert.DoesNotContain(result.Graph.Cells.Keys,k=>k.Field.StartsWith("material_transport_",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("kp","kp","{}",false,(int)TagRules.RoundRowsRule.Absent,false)]
    [InlineData("kp","kp","""{"round_rows":false}""",false,(int)TagRules.RoundRowsRule.Disabled,false)]
    [InlineData("kp","kp","""{"round_rows":true}""",false,(int)TagRules.RoundRowsRule.Enabled,true)]
    [InlineData("kp","kp","""{"round_rows":true,"round_rows":false}""",false,(int)TagRules.RoundRowsRule.Malformed,true)]
    [InlineData("kp","kp","bad",false,(int)TagRules.RoundRowsRule.Malformed,false)]
    [InlineData("kp",null,null,false,(int)TagRules.RoundRowsRule.Absent,false)]
    [InlineData("kp","KP","""{"round_rows":true}""",false,(int)TagRules.RoundRowsRule.Absent,false)]
    [InlineData("","","""{"round_rows":true}""",false,(int)TagRules.RoundRowsRule.Absent,false)]
    [InlineData("kp","kp",null,true,null,false)]
    public void FirstMaterialsFrameAndFallbackHeaderUseTheSameNativeTagDecision(string form,string? key,string? rules,
        bool oversized,int? kind,bool effective)
    {
        var expected=kind is {} k ? new TagRules.RoundRowsDecision((TagRules.RoundRowsRule)k,effective) : (TagRules.RoundRowsDecision?)null;
        using var r=Batch(Positions,Document(),changeHeader: (id,row)=>
        {
            if(id==Owner) {row[8]=form;row[14]=key is null?null:77L;row[22]=key;row[23]=rules;row[24]=oversized;row[25]=oversized?new string('x',16001):null;}
            else {row[8]="foreign";row[14]=78L;row[22]="foreign";row[23]="""{"round_rows":true}""";row[24]=false;}
            return row;
        });
        CostMaterialsData? early=null;
        var result=SqlMaterialsSnapshotRead.Read(r,(int)Owner,true,default,x=>early=x);
        Assert.Same(result.Data,early);
        Assert.Equal(expected,early!.RowRounding);
        Assert.Equal(form,early.NativeRowRounding!.Form);
        Assert.DoesNotContain(result.Graph!.Cells.Keys,c=>c.Field.StartsWith("material_rule_",StringComparison.Ordinal));

        // The display-only/fallback/export header consumes the same helper,
        // with its own existing owner columns ahead of these four values.
        using var fallback=ScriptedReader.Of((["form","key","rules","oversized"],[[form,key,rules,oversized]]));
        Assert.True(fallback.Read());
        Assert.Equal(result.Data.NativeRowRounding,SqlServerCostSummary.ReadMaterialsRowRounding(fallback,0,1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingObjectAndNullableArchiveHaveDifferentNativeGraphAndNeitherAdmitsMarkup(bool missing)
    {
        using var r=Batch(Positions,Document(),changeHeader: (id,row) =>
        {
            if (id == Owner) { if (missing) row[17]=null; row[18]=null; }
            else { row[2]=row[17]=Object+1; row[18]=true; }
            return row;
        });
        var result=SqlMaterialsSnapshotRead.Read(r,(int)Owner,true,default);
        Assert.Null(result.Markup);
        var graph=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(result.Graph);
        var key=new SqlWriteTarget(SqlWriteEntity.Object,Object,"archived");
        Assert.Equal(!missing,graph.Cells.ContainsKey(key));
        if (!missing) Assert.True(graph.Cells[key].MatchesNative(null));
        Assert.True(graph.Cells[new(SqlWriteEntity.Object,Object+1,"archived")].MatchesNative(true));
        Assert.Equal(TableOrder,result.Data.Positions.Select(p=>p.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ForeignObjectIdOrConflictingArchiveCannotSupplyAGraphOrFirstFrame(bool wrongId)
    {
        using var r=Batch(Positions,Document(),changeHeader: (id,row) =>
        {
            if (id == StageContract) { if (wrongId) row[17]=Object+1; else row[18]=true; }
            return row;
        });
        bool shown=false;
        Assert.Throws<SqlMaterialsSnapshotRead.IncompleteHeader>(()=>
            SqlMaterialsSnapshotRead.Read(r,(int)Owner,true,default,_=>shown=true));
        Assert.False(shown);
    }

    [Theory]
    [InlineData(true,null)]
    [InlineData(true,"")]
    [InlineData(true,"{}")]
    [InlineData(false,null)]
    [InlineData(false,"separate")]
    [InlineData(true,"legal")]
    [InlineData(false,"large")]
    public void MixedSuppliersAndStageTagsMatchTheIndependentGraph(bool sharedTag,string? variant)
    {
        var rules=variant=="large"?new string('x',16001):variant;
        long Tag(long id)=>id==Owner || sharedTag?82L:31L;
        string Key(long id)=>id==Owner || sharedTag?"kp":"stage";
        object?[] Header(long id,object?[] row)
        {
            if(variant=="legal") row[3]=id==Owner?"main":"dop";
            row[8]=Key(id); row[14]=Tag(id); return row;
        }
        // A shared tag can be referenced before its payload; the owner gets the
        // real raw rule for the first display, not SQL NULL from the stage.
        using var r=Batch(Positions,Document(),[StageContract,Owner],changeHeader:(id,row)=>
        {
            Header(id,row);
            bool carrier=!sharedTag || id==Owner, large=rules?.Length>16000;
            row[22]=Key(id); row[23]=!large && carrier?rules:null; row[24]=large;
            row[25]=large && carrier?rules:null; row[26]=carrier?1L:2L;
            return row;
        });
        var tags=new[]{StageContract,Owner}.Select(id=>(Id:Tag(id),Key:Key(id)))
            .Distinct().OrderBy(t=>t.Id).Select(t=>(object?[])[t.Id,t.Key,rules]).ToArray();
        using var canonical=ScriptedReader.Of(
            (GraphContractColumns,new[]{StageContract,Owner}.Select(id=>Header(id,GraphContract(id))).ToArray()),
            (GraphSystemColumns,Sections.Select(s=>(object?[])[s.Id,s.Name,s.Contract,null,null]).ToArray()),
            (GraphPositionColumns,Positions.Select(GraphPosition).ToArray()),(GraphActColumns,[]),(GraphActLineColumns,[]),
            (GraphObjectColumns,[[Object,false]]),(GraphTagColumns,tags));
        var reference=SqlLinkedFinancialGraph.Read(Owner,canonical,null)!;
        var snapshot=SqlMaterialsSnapshotRead.Read(r,(int)Owner,true,default);
        Assert.NotNull(snapshot.Graph);
        Assert.True(SqlLinkedFinancialGraph.Same(reference,snapshot.Graph!));
        Assert.Equal(reference.Cells.Keys.ToArray(),snapshot.Graph!.Cells.Keys.ToArray());
        Assert.Equal(TableOrder,snapshot.Data.Positions.Select(p=>p.Id));
        Assert.Equal(7L,snapshot.Data.Positions.Single(p=>p.Id==101).NativeProcurementId);
        Assert.Equal(280m,snapshot.Data.Positions.Single(p=>p.Id==101).Fact);
    }

    [Theory]
    [InlineData("missing-carrier")]
    [InlineData("two-carriers")]
    [InlineData("foreign-key")]
    [InlineData("missing-join")]
    public void InconsistentTagJoinNeverSuppliesNativeGraph(string fault)
    {
        using var r=Batch(Positions,Document(),[StageContract,Owner],changeHeader:(id,row)=>
        {
            row[14]=fault=="missing-join" && id==Owner?null:22L;
            row[22]=fault=="foreign-key" && id!=Owner?"different":"kp";
            row[26]=(id==Owner && fault!="missing-carrier" || fault=="two-carriers")?1L:2L;
            return row;
        });
        Assert.Throws<SqlMaterialsSnapshotRead.IncompleteHeader>(()=>SqlMaterialsSnapshotRead.Read(r,(int)Owner,true,default));
    }

    [Fact]
    public void OverBudgetTagKeepsTheDisplayButWithholdsTheGraph()
    {
        using var r=Batch(Positions,Document(),changeHeader:(id,row)=>
        {
            if(id==Owner) {row[8]="kp";row[14]=22L;row[22]="kp";row[24]=true;row[25]=new string('x',SqlWriteBinaryCodec.MaxTextLength+1);}
            return row;
        });
        var result=SqlMaterialsSnapshotRead.Read(r,(int)Owner,true,default);
        Assert.Null(result.Graph);Assert.Null(result.Data.RowRounding);
        Assert.Equal(TableOrder,result.Data.Positions.Select(p=>p.Id));
    }

    [Fact]
    public void MissingOwnerOrUnprovedHeaderShapeCannotPublishAnyMaterialFrame()
    {
        using var missing=Batch(Positions,Document(),[StageContract]);
        using var plain=Graph(Positions,[Owner,StageContract]);
        var published=false;
        foreach (var reader in new[] { missing,plain })
            Assert.Throws<SqlMaterialsSnapshotRead.IncompleteHeader>(()=>
                SqlMaterialsSnapshotRead.Read(reader,(int)Owner,true,default,_=>published=true));
        Assert.False(published);
        using var duplicate=Batch(Positions,Document(),[Owner,Owner]);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlMaterialsSnapshotRead.Read(duplicate,(int)Owner,true,default,_=>published=true));
        Assert.False(published);
        using var unbound=Batch(Positions,Document());
        Assert.Throws<SqlMaterialsSnapshotRead.IncompleteHeader>(()=>SqlLinkedFinancialGraph.Read(Owner,unbound,null));
    }

    [Fact]
    public void BatchDecodesTheLegacyTableRowsInTheTableOrder()
    {
        var data = Read().Data;

        Assert.Equal(TableOrder, data.Positions.Select(p => p.Id).ToArray());
        Assert.Equal(new (long, string, bool, long?)[] { (11, "Подраздел Б", true, 10), (10, "Система А", false, null) },
            data.Systems.Select(s => (s.Id, s.Name, s.IsSub, s.ParentId)).ToArray());
        Assert.Equal(12000.5m, data.TransportAmount);
        Assert.Null(data.TransportCost);
        Assert.Equal("{\"sup\":[\"Транспорт\"]}", data.TransportNoteJson);
        Assert.False(data.Locked);

        // The same native values as the legacy batch row: one table decoder serves both shapes.
        var legacy = ScriptedReader.Of(("id,system_id,parent_id,name,unit,qty,price,purchase_price,cost_price,supplier,cost_color,cost_note,extra_json,procurement_id,supplier_id"
            .Split(','), TableOrder.Select(id => LegacyPosition(Positions.Single(p => p.Id == id))).ToArray()));
        var expected = new List<CostMaterialsPosition>();
        var ordinals = new SqlServerCostSummary.MaterialsPositionOrdinals(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14);
        while (legacy.Read()) expected.Add(SqlServerCostSummary.ReadMaterialsPosition(legacy, ordinals, true));
        Assert.Equal(expected, data.Positions);
        for(var i=0;i<expected.Count;i++) Assert.True(expected[i].SameNativeInputs(data.Positions[i]));
        Assert.Equal(7L, data.Positions.Single(p => p.Id == 101).NativeProcurementId);
        Assert.All(data.Positions.Where(p => p.Id != 101), p => Assert.Null(p.NativeProcurementId));
    }

    [Theory]
    [InlineData(false)] // one non-empty, already ordered band: no sort or flattening
    [InlineData(true)]  // interleaved bands: only section 11 needs the stable fallback
    public void OpeningBandsMatchTheFullLegacySortIncludingNullsAndTies(bool mixed)
    {
        var positions = Enumerable.Range(1, 513).Select(i =>
        {
            var system = mixed && i % 2 == 0 ? 11 : 10;
            var ordinal = mixed ? (i + 1) / 2 : i;
            long? order = system == 10 ? (ordinal <= 3 ? null : ordinal / 5 - 8)
                : ordinal % 19 == 0 ? null : 7 - ordinal % 11;
            return new Pos(i, system, system == 10 ? 2 : 1, order,
                i % 13 == 0 ? 1L : null, "П" + i, "шт", i, 17,
                ProcurementId: i % 5 == 0 ? i + 700L : null, Fact: i % 5 == 0 ? i : null);
        }).Concat(new Pos[] { new(600, 11, 1, null, null, "Вне КП", "шт", 1, 10, OutOfKp: true),
            new(601, 20, 1, null, null, "Этап", "шт", 1, 10, Contract: StageContract) }).ToArray();

        var expectedOrder = positions.Where(p => p.Contract == Owner && !p.OutOfKp)
            .OrderBy(p => p.SystemOrder).ThenBy(p => p.SystemId).ThenBy(p => p.Order).ThenBy(p => p.Id);
        using var legacy = ScriptedReader.Of(("id,system_id,parent_id,name,unit,qty,price,purchase_price,cost_price,supplier,cost_color,cost_note,extra_json,procurement_id,supplier_id"
            .Split(','), expectedOrder.Select(LegacyPosition).ToArray()));
        var expected = new List<CostMaterialsPosition>();
        var ordinals = new SqlServerCostSummary.MaterialsPositionOrdinals(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14);
        while (legacy.Read()) expected.Add(SqlServerCostSummary.ReadMaterialsPosition(legacy, ordinals, true));

        using var reader = Batch(positions, Document());
        CostMaterialsData? opening = null;
        var result = SqlMaterialsSnapshotRead.Read(reader, (int)Owner, true, default, display =>
        {
            Assert.Equal("epoch", reader.GetName(0)); // production positions-ready boundary
            Assert.Equal(expected, display.Positions);
            Assert.Equal(new long[] { 11, 10 }, display.Systems.Select(s => s.Id));
            opening = display;
        });
        Assert.Same(opening, result.Data);
        Assert.Throws<NotSupportedException>(() => ((IList<CostMaterialsPosition>)result.Data.Positions).Clear());
        Assert.NotNull(result.Markup);
        var plain = SqlLinkedFinancialGraph.Read(Owner, Graph(positions, [Owner, StageContract]), null);
        Assert.NotNull(plain);
        Assert.NotNull(result.Graph);
        Assert.True(SqlLinkedFinancialGraph.Same(plain, result.Graph));
        Assert.Equal(plain.Cells.Keys.ToArray(), result.Graph.Cells.Keys.ToArray());
    }

    [Fact]
    public void ProcurementIdentityIsCapturedOnlyOnRequest()
    {
        var position = Read(captureProcurementIdentity: false).Data.Positions.Single(p => p.Id == 101);

        Assert.Null(position.NativeProcurementId);
        Assert.Equal(280m, position.Fact);
        Assert.Equal("Металл-снаб", position.Supplier);
    }

    [Theory]
    [InlineData("display", true)]
    [InlineData("reverse", true)]
    [InlineData("missing", false)]
    [InlineData("extra", false)]
    [InlineData("duplicate", false)]
    [InlineData("foreign", false)]
    [InlineData("child-to-root", false)]
    public void DisplayedMembershipPreservesTheExactRootSetInAnyDisplayOrder(string variant, bool matches)
    {
        var result = Read();
        var rows = result.Data.Positions.ToList();
        var root = rows.First(r => r.ParentId is null);
        switch (variant)
        {
            case "reverse": rows.Reverse(); break;
            case "missing": rows.Remove(root); break;
            case "extra": rows.Add(root); break;
            case "duplicate": rows[rows.FindIndex(r => r.Id != root.Id && r.ParentId is null)] = root; break;
            case "foreign": rows[rows.IndexOf(root)] = root with { Id = 900 }; break;
            case "child-to-root":
                var ci = rows.FindIndex(r => r.ParentId is not null);
                rows[ci] = rows[ci] with { ParentId = null };
                break;
        }
        var membership = result.Markup!.ConfirmDisplayedRoots(rows);
        if (!matches) { Assert.Null(membership); return; }
        Assert.Same(result.Markup.FullRootMembership, membership);
        Assert.Equal(rows.Where(r => r.ParentId is null).Select(r => r.Id).Order(), membership);
        Assert.Throws<NotSupportedException>(() => ((IList<long>)membership!)[0] = 900);
    }

    [Fact]
    public void OutOfOrderNativeMembershipWithholdsMarkupButKeepsDisplay()
    {
        var result = Read(Positions.Reverse().ToArray());
        Assert.Null(result.Markup);
        Assert.Equal(TableOrder,result.Data.Positions.Select(row => row.Id));
        Assert.NotNull(result.Graph);
    }

    [Fact]
    public void BatchCapturesTheNativeMarkupOperandsAndSelection()
    {
        var markup = Read().Markup;

        Assert.NotNull(markup);
        Assert.Equal(new long[] { 101, 104, 105, 107 }, markup.FullRootMembership);
        Assert.Equal(markup.FullRootMembership, markup.Originals.Keys.Order().ToArray());

        var pipe = markup.Originals[104];
        Assert.Equal(Epoch, pipe.Sale.ProtocolEpoch);
        Assert.Equal(Owner, pipe.Sale.ContractId);
        Assert.Equal(104L, pipe.PositionId);
        Assert.Equal(11L, pipe.Sale.Identity.SystemId);
        Assert.Equal(Object, pipe.Sale.Identity.ObjectId);
        Assert.Equal("Труба", pipe.Sale.Identity.Name.Value);
        Assert.Equal("м", pipe.Sale.Identity.Unit.Value);
        Assert.Null(pipe.Sale.Identity.CatalogId.Value);
        Assert.Equal(250d, pipe.Sale.Price.Value);
        Assert.Equal(150d, pipe.Plan.Price.Value);
        Assert.Equal("{\"price\":\"=100*2.5\"}", pipe.Sale.Formulas.Value);
        Assert.Null(pipe.ProcurementId);
        Assert.Null(pipe.Fact.Value);

        var corner = markup.Originals[101];
        Assert.Equal(55L, corner.Sale.Identity.CatalogId.Value);
        Assert.Equal(7L, corner.ProcurementId);
        Assert.Equal(280d, corner.Fact.Value);
        Assert.Equal(300d, corner.Plan.Price.Value);
        Assert.Equal(SqlPositionNumericField.SalePrice, corner.Sale.Field);
        Assert.Equal(SqlPositionNumericField.PurchasePrice, corner.Plan.Field);

        // The former membership query's digest: (id, system, null flag + name, null flag + unit) in id order.
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        foreach (var p in Positions.Where(p => p.Contract == Owner && p.ParentId is null && !p.OutOfKp).OrderBy(p => p.Id))
        {
            writer.Write(p.Id); writer.Write(p.SystemId);
            writer.Write(true); writer.Write(p.Name);
            writer.Write(true); writer.Write(p.Unit);
        }
        writer.Flush();
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffer.ToArray())), markup.SelectionDigest);
    }

    [Theory]
    [InlineData(true, true, true, false)]   // archived object
    [InlineData(false, false, true, false)] // no write protocol v2 row
    [InlineData(false, true, false, false)] // not schema 32
    [InlineData(false, true, true, true)]   // KP archived
    public void MarkupOwnerPredicatesWithholdOnlyTheMarkup(bool archived, bool protocol, bool schema32, bool kpArchived)
    {
        var result = Read(document: Document(archived, protocol, schema32, kpArchived));

        Assert.Null(result.Markup);
        Assert.NotNull(result.Graph);
        Assert.Equal(TableOrder, result.Data.Positions.Select(p => p.Id).ToArray());
    }

    [Fact]
    public void GraphLimitWithholdsTheGraphButNotTheTable()
    {
        var oversized = Positions.Select(p => p.Id == 105 ? p with { Formulas = new string('=', SqlWriteBinaryCodec.MaxTextLength + 1) } : p).ToArray();

        // Alone the same row still fails the caller, exactly as before.
        Assert.Throws<SqlWriteDependencyException>(() => SqlLinkedFinancialGraph.Read(Owner, Graph(oversized, [Owner, StageContract]), null));

        var result = Read(oversized);
        Assert.Null(result.Graph);
        Assert.True(result.GraphRequested);
        Assert.Equal(TableOrder, result.Data.Positions.Select(p => p.Id).ToArray());
        Assert.Null(result.Markup);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    public void OpeningMarkupStopsAtItsExactRootBudgetWithoutTruncatingTheDisplayOrGraph(int excess)
    {
        var limit = SqlPurchasePriceKeyCommand.MaxOwnedPositions;
        var count = limit + excess;
        var roots = Enumerable.Range(1, count).Select(i => new Pos(i, 10, 1, i, null, "П" + i, "шт", 1, 10))
            .Concat(new Pos[] { new(count+1, 10, 1, 1, 1, "Комплектующая", "шт", 1, 10),
                new(count+2, 10, 1, 2, null, "Вне КП", "шт", 1, 10, OutOfKp: true),
                new(count+3, 20, 1, 3, null, "Этап", "шт", 1, 10, Contract: StageContract) }).ToArray();
        using var reader = Batch(roots, Document());
        CostMaterialsData? opening = null;
        var result = SqlMaterialsSnapshotRead.Read(reader, (int)Owner, true, default, data => opening = data);

        // Only OperandReader reads the protocol epoch from these wider position rows.
        Assert.Equal(limit, reader.MaterialOperandEpochReads);
        if (excess == 0)
        {
            Assert.NotNull(result.Markup);
            Assert.Equal(Enumerable.Range(1, limit).Select(i => (long)i), result.Markup.FullRootMembership);
            Assert.Equal(limit, result.Markup.Originals.Count);
            // 10,001 roots, reversed display order: no second materialized id array or sort.
            var reverse = result.Data.Positions.Reverse().ToArray();
            _ = result.Markup.ConfirmDisplayedRoots(reverse);
            var baseline = GC.GetAllocatedBytesForCurrentThread();
            var membership = result.Markup.ConfirmDisplayedRoots(reverse);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - baseline;
            Assert.Same(result.Markup.FullRootMembership, membership);
            Assert.InRange(bytes, 0, 4096);
        }
        else Assert.Null(result.Markup);
        Assert.Same(opening, result.Data);
        Assert.Equal(count + 1, result.Data.Positions.Count);
        Assert.NotNull(result.Graph);
        Assert.True(result.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position, count + 3, "qty")));
    }

    [Fact]
    public void DisplayIsCompleteBeforeFirstActProofAndIsNotBuiltAgain()
    {
        using var reader = Batch(Positions, Document());
        var calls = 0;
        CostMaterialsData? early = null;
        var result = SqlMaterialsSnapshotRead.Read(reader, (int)Owner, true, default, display =>
        {
            Assert.Equal("epoch", reader.GetName(0)); // still on positions, before Acts/ActLines
            Assert.Equal(TableOrder, display.Positions.Select(p => p.Id));
            Assert.Equal(Sections.Count(s => s.Contract == Owner), display.Systems.Count);
            calls++; early = display;
        });
        Assert.Equal(1, calls);
        Assert.Same(early, result.Data);
        Assert.NotNull(result.Graph);
        Assert.NotNull(result.Markup);
    }

    [Fact]
    public void SingleSystemReadKeepsEmptyTiedNullableAndStageSectionsSeparate()
    {
        Sec[] sections = [.. Sections, new(7, Owner, "Пустой", null),
            new(8, Owner, "Ранний", -2), new(13, Owner, "Ещё подраздел", 1, 10),
            new(9, StageContract, "Чужой пустой", null)];
        var reader = Batch(Positions, Document(), sections: sections);
        CostMaterialsData? first = null;
        var result = SqlMaterialsSnapshotRead.Read(reader, (int)Owner, true, default, display => first = display);
        Assert.Same(result.Data, first);
        Assert.Equal(new long[] { 7, 8, 11, 13, 10 }, result.Data.Systems.Select(s => s.Id));
        Assert.Equal((13L, "Ещё подраздел", true, (long?)10), result.Data.Systems[3]);
        Assert.Equal(TableOrder, result.Data.Positions.Select(p => p.Id));
        Assert.NotNull(result.Graph);
        Assert.DoesNotContain(result.Graph.Cells.Keys,
            k => k.Entity == SqlWriteEntity.System && k.Field is "parent_id" or "order");
        Assert.Contains(result.Graph.Cells.Keys, k => k.Entity == SqlWriteEntity.System && k.Id == 9);
        var sql = SqlMaterialsSnapshotRead.BatchSql;
        Assert.Single(sql.Split(';').Where(q => q.TrimStart().StartsWith("SELECT s.id,s.name,s.contract_id,", StringComparison.Ordinal)));
        Assert.DoesNotContain("SELECT id, name, parent_id", sql);
        Assert.DoesNotContain("sy.[order]", SqlMaterialsSnapshotRead.PositionsSql);
    }

    [Fact]
    public void MissingOwnedSectionCannotPublishTheFirstFrameOrGraphFromAnIncompleteSet()
    {
        using var reader = Batch(Positions, Document(), sections: Sections.Where(s => s.Id != 10).ToArray());
        var shown = false;
        var error = Assert.ThrowsAny<InvalidOperationException>(() =>
            SqlMaterialsSnapshotRead.Read(reader, (int)Owner, true, default, _ => shown = true));
        Assert.Contains("Неполный состав разделов", error.Message);
        Assert.False(shown);
    }

    [Fact]
    public void PlainSystemsCannotBeDecodedAsWiderRowsWithTruncatedNativeEvidence()
    {
        using var plain = Graph(Positions, [Owner, StageContract]);
        Assert.Throws<SqlLinkedFinancialGraph.IncompleteMaterialSystems>(() =>
            SqlLinkedFinancialGraph.Read(Owner, plain, new(_ => { }, SqlMaterialsSnapshotRead.PositionGraphOrdinals)
                { MaterialSystemRow = _ => { } }));
    }

    [Fact]
    public void MissingOwnerWithholdsTheGraphAndLeavesTheReaderOnTheLastGraphSet()
    {
        var reader = Batch(Positions, Document(), [StageContract]);
        var rows = 0;

        var graph = SqlLinkedFinancialGraph.Read(Owner, reader,
            new(_ => rows++, SqlMaterialsSnapshotRead.PositionGraphOrdinals)
            { MaterialContractRow = (_,_) => { }, MaterialSystemRow = _ => { } });

        Assert.Null(graph);
        Assert.Equal(Positions.Length, rows);
        Assert.Equal("act_id", reader.GetName(1));
        Assert.False(reader.NextResult());
    }

    [Fact]
    public void SharedRowsAreDeliveredWhenTheGraphIsNotRequested()
    {
        var rows = 0;

        var graph = SqlLinkedFinancialGraph.Read(Owner, Graph(Positions, [Owner, StageContract]), new(_ => rows++, null));

        Assert.Null(graph);
        Assert.Equal(Positions.Length, rows);
    }

    [Fact]
    public void PositionColumnsKeepTheNativeOperandAndGraphContracts()
    {
        var columns = SelectList(SqlMaterialsSnapshotRead.PositionsSql);
        var operands = SelectList(SqlMaterialMarkupOriginal.MaterialOperandSql(snapshotRead: false));

        // The first fifteen columns are the native bulk-markup operand statement: one decoder
        // and the same identity constructor read both.
        Assert.Equal(operands, columns.Take(SqlMaterialMarkupOriginal.OperandColumns).ToArray());
        Assert.Equal(SqlMaterialMarkupOriginal.OperandColumns, operands.Length);
        // Native graph cells keep the plain statement's names and order.
        Assert.Equal(GraphPositionColumns, SqlMaterialsSnapshotRead.PositionGraphOrdinals.Select(i => columns[i]).ToArray());

        var o = SqlMaterialsSnapshotRead.PositionOrdinals;
        Assert.Equal("id", columns[o.Id]);
        Assert.Equal("system_id", columns[o.SystemId]);
        Assert.Equal("parent_id", columns[o.ParentId]);
        Assert.Equal("name", columns[o.Name]);
        Assert.Equal("unit", columns[o.Unit]);
        Assert.Equal("qty", columns[o.Qty]);
        Assert.Equal("price", columns[o.Price]);
        Assert.Equal("purchase_price", columns[o.Plan]);
        Assert.Equal("cost_price", columns[o.Fact]);
        Assert.Equal("cost_color", columns[o.CostColor]);
        Assert.Equal("cost_note", columns[o.CostNote]);
        Assert.Equal("extra_json", columns[o.ExtraJson]);
        Assert.Equal("id", columns[o.ProcurementId]);
        Assert.Equal("supplier_id", columns[o.SupplierId]);
        Assert.Equal(MaterialsPositionColumns, columns);
    }

    [Fact]
    public void BatchSqlKeepsThePlainGraphStatementsAroundTheCallersPositions()
    {
        const string positions = "SELECT caller";
        const string appended = "SELECT appended";
        var sql = SqlLinkedFinancialGraph.BatchSql(positions, appended);

        var at = -1;
        foreach (var statement in new[] { "DECLARE @owners", "SELECT c.id,c.name,c.object_id", "SELECT s.id,s.name,s.contract_id",
                     positions, "SELECT a.id,a.contract_id,a.signed", "SELECT l.id,l.act_id,l.position_id",
                     "SELECT o.id,o.archived", "SELECT t.id,t.[key],t.rules", appended })
        {
            var next = sql.IndexOf(statement, at + 1, StringComparison.Ordinal);
            Assert.True(next > at, statement);
            at = next;
        }
        Assert.EndsWith(appended, sql, StringComparison.Ordinal);
        Assert.Contains("stage_of=@owner", sql, StringComparison.Ordinal);
    }
}

/// <summary>Result sets of one batch in order; a column's type follows its first non-null value.</summary>
internal sealed class ScriptedReader((string[] Names, object?[][] Rows)[] sets) : DbDataReader
{
    private int set;
    private int row = -1;
    private object?[] Current => sets[set].Rows[row];

    public static ScriptedReader Of(params (string[] Names, object?[][] Rows)[] sets) => new(sets);

    public override bool Read() => ++row < sets[set].Rows.Length;
    public override bool NextResult()
    {
        if (set + 1 >= sets.Length) return false;
        set++;
        row = -1;
        return true;
    }
    public override int FieldCount => sets[set].Names.Length;
    public override string GetName(int ordinal) => sets[set].Names[ordinal];
    public override int GetOrdinal(string name)
    {
        var index = Array.FindIndex(sets[set].Names, n => n == name);
        return index >= 0 ? index : throw new IndexOutOfRangeException();
    }
    public override Type GetFieldType(int ordinal) =>
        sets[set].Rows.Select(r => r[ordinal]).FirstOrDefault(v => v is not null)?.GetType() ?? typeof(object);
    public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
    public override bool IsDBNull(int ordinal) => Current[ordinal] is null;
    public override object GetValue(int ordinal) => Current[ordinal] ?? DBNull.Value;
    public override int GetValues(object[] values)
    {
        Array.Copy(Current, values, Current.Length);
        return Current.Length;
    }
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
    {
        var text = (string)Current[ordinal]!;
        if (buffer is null) return text.Length;
        var count = Math.Min(length, text.Length - (int)dataOffset);
        text.AsSpan((int)dataOffset, count).CopyTo(buffer.AsSpan(bufferOffset));
        return count;
    }
    public override string GetString(int ordinal) => (string)Current[ordinal]!;
    public override bool GetBoolean(int ordinal) => (bool)Current[ordinal]!;
    public override double GetDouble(int ordinal) => Convert.ToDouble(Current[ordinal], CultureInfo.InvariantCulture);
    public override long GetInt64(int ordinal) => Convert.ToInt64(Current[ordinal], CultureInfo.InvariantCulture);
    public override int GetInt32(int ordinal) => Convert.ToInt32(Current[ordinal], CultureInfo.InvariantCulture);
    public int MaterialOperandEpochReads { get; private set; }
    public override Guid GetGuid(int ordinal)
    {
        if (ordinal == 0 && GetName(0) == "epoch") MaterialOperandEpochReads++;
        return (Guid)Current[ordinal]!;
    }

    public override int Depth => 0;
    public override bool HasRows => sets[set].Rows.Length > 0;
    public override bool IsClosed => false;
    public override int RecordsAffected => -1;
    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));
    public override byte GetByte(int ordinal) => throw new NotSupportedException();
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
    public override char GetChar(int ordinal) => throw new NotSupportedException();
    public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
    public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
    public override IEnumerator GetEnumerator() => throw new NotSupportedException();
    public override float GetFloat(int ordinal) => throw new NotSupportedException();
    public override short GetInt16(int ordinal) => throw new NotSupportedException();
    public override Stream GetStream(int ordinal) => throw new NotSupportedException();
    public override TextReader GetTextReader(int ordinal) => new StringReader(GetString(ordinal));
}
