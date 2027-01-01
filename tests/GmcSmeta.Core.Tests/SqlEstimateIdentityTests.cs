using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class SqlEstimateIdentityTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private static SqlWriteValue V(object? value) => SqlWriteValue.From(value);
    private static Row R(long id, string? name = "Воздуховод 200x100", string? unit = "м",
        long? parent = null, double quantity = 5, double? manual = null, string? extra = null,
        long? catalog = 71, string? formulas = null, long system = 11) =>
        new(id, system, parent, null, false, V(name), V(unit), V(catalog), V(quantity), V(manual), V(extra), V(formulas));
    private static SqlSectionIdentity Owner(string kind = "kp", bool stage = false) =>
        new(12, 14, Guid.NewGuid(), "general", kind, kind == "kp" ? null : 70,
            kind == "kp" ? null : 80, kind == "dop" ? 90 : null, "", null, "1", "0", false, true,
            stage ? 13 : null, stage ? kind : null);
    private static SqlEstimateIdentityOriginal Original(params Row[] rows) => new(Nonce, Owner(), rows);
    private static SqlWriteChange Change(SqlEstimateIdentityCommand command, long id, string field) =>
        command.Intent.Changes.Single(c => c.Target == new SqlWriteTarget(SqlWriteEntity.Position, id, field));
    private static SqlWriteExecutionResult Confirm(SqlEstimateIdentityCommand step) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(step.Intent, step.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));

    [Theory]
    [InlineData("",null)]
    [InlineData("kp",null)]
    [InlineData("",55L)]
    [InlineData("kp",55L)]
    public void SummaryFamilyRenameRequiresExactOrdinaryDisplayedChildren(string form,long? company)
    {
        var owner=Owner() with { Form=form,CompanyId=company };
        var root=R(1,name:"Материал",unit:"шт");
        var child=R(2,parent:1);
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[root,child]);
        var row=new CostSummaryRow(1,11,"Материал","шт",5m,"",10m,1.01m,0m,0m,
            false,false,false,false,1m,0.201m,0m,0m,false,1m,true,false)
            { ProcurementIdentityKnown=true,ComponentCost=5m };
        var data=new CostSummaryData([], [row], [], [], 0m) {
            Origin=new((int)owner.ContractId,"qa","pilot","",true),
            DocumentTotals=new((int)owner.ContractId,"kp",owner.Form,0m,1.01m,0m,1.01m,1.01m,0m,1),
            PlanComponents=[new(2,1,11,null,false)] };
        bool Allows(SqlEstimateIdentityOriginal native, CostSummaryData image, string field="name") =>
            SqlEstimateIdentityCommand.SupportsCostTabFamilyText(native,image,1,field);
        Assert.True(Allows(original,data));
        Assert.True(Allows(original,data,"unit"));
        Assert.False(Allows(original,data,"qty"));
        var nullUnit=new SqlEstimateIdentityOriginal(Nonce,owner,[root with { Unit=V(null) },child]);
        Assert.True(Allows(nullUnit,data with { Rows=[row with { Unit="" }] },"unit"));
        Assert.False(Allows(nullUnit,data,"unit"));
        var unit=new SqlWriteChange(new(SqlWriteEntity.Position,1,"unit"), V("шт"), V("м"));
        var preview=SqlServerCostSummary.PreparedSummaryTextRows(data,[unit]);
        Assert.Equal(row with { Unit="м" },Assert.Single(preview!).Value);
        Assert.False(Allows(original,data with { PlanComponents=[] }));
        // The displayed ID selects a possible retained plan. The native family
        // digest must still prove the canonical plan, supplier and touch values.
        Assert.True(Allows(original,data with { PlanComponents=[new(2,1,11,88,false)] }));
        Assert.False(Allows(original,data with { PlanComponents=[new(2,1,11,0,false)] }));
        Assert.True(Allows(original,data with { PlanComponents=[new(2,1,11,88,true)] })); // exact retained fact, not a price mutation
        Assert.False(Allows(original,data with { PlanComponents=[new(2,1,11,null,true)] }));
        var rootPurchase=data with { Rows=[row with { NativeProcurementId=25,Supplier="Поставщик" }] };
        Assert.True(Allows(original,rootPurchase)); // exact own buy_name retained as an independent purchase label
        Assert.True(Allows(original,rootPurchase,"unit"));
        Assert.False(Allows(original,rootPurchase with { Rows=[row with { NativeProcurementId=25,Fact=true }] },"unit"));
        Assert.False(Allows(original,rootPurchase with { PlanComponents=[new(2,1,11,25,false)] },"unit"));
        var single=new SqlEstimateIdentityOriginal(Nonce,owner,[root]);
        var singlePurchase=rootPurchase with { PlanComponents=[],Rows=[row with { NativeProcurementId=25,Supplier="Поставщик",Kids=false,ComponentCost=0m }] };
        Assert.False(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(single,singlePurchase,1,"unit")); // already admitted material route
        Assert.False(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(single,singlePurchase,1,"name"));
        Assert.False(Allows(single,singlePurchase,"unit"));
        Assert.True(Allows(single,singlePurchase));
        Assert.True(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(single,singlePurchase,1,"name","Монтаж воздуховода"));
        Assert.False(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(single,singlePurchase,1,"name","Другое изделие"));
        Assert.False(Allows(single,data with { PlanComponents=[] },"unit"));
        var actual=singlePurchase.Rows[0] with {Fact=true,FactPrice=0m,UCost=0m};
        var withFact=singlePurchase with {Rows=[actual]};
        Assert.True(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(single,withFact,1,"name","Монтаж воздуховода"));
        Assert.True(Allows(single,withFact));
        Assert.False(Allows(single,withFact with {Rows=[actual with {NativeProcurementId=null}]}));
        Assert.False(Allows(single,withFact with {Rows=[actual with {FactPrice=null}]}));
        Assert.False(Allows(single,withFact with {Rows=[actual with {UCost=1m}]}));
        Assert.False(Allows(single,withFact with {Rows=[actual with {FactPrice=-1m,UCost=-1m}]}));
        Assert.True(Allows(original,rootPurchase with { Rows=[row with { NativeProcurementId=25,Fact=true,FactPrice=2m,UCost=2m }],
            PlanComponents=[new(2,1,11,88,true)] }));
        // A work row with its retained planned purchase uses the same unit
        // route, without synthesizing a name/kind change or recalculation.
        var work=new SqlEstimateIdentityOriginal(Nonce,owner,[root with { Name=V("Монтаж") }]);
        var workPurchase=singlePurchase with { Rows=[singlePurchase.Rows[0] with { Name="Монтаж",Work=true }] };
        Assert.True(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(work,workPurchase,1,"unit"));
        Assert.True(Allows(work,workPurchase,"unit"));
        Assert.True(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(work,workPurchase,1,"name"));
        Assert.True(Allows(work,workPurchase));
        Assert.False(Allows(work,workPurchase with { Rows=[workPurchase.Rows[0] with { FactPrice=0m }] },"name"));
        Assert.False(Allows(original,data with { Rows=[row with { Qty=6m }] }));
        var grandchild=R(3,parent:2);
        var greatGrandchild=R(4,parent:3);
        var deep=new SqlEstimateIdentityOriginal(Nonce,owner,[root,child,grandchild,greatGrandchild]);
        var complete=data with { PlanComponents=[new(4,3,11,null,false),new(2,1,11,null,false),new(3,2,11,null,false)] };
        Assert.True(Allows(deep,complete));
        Assert.True(Allows(deep,complete,"unit"));
        Assert.Equal(row with { Unit="м" },Assert.Single(SqlServerCostSummary.PreparedSummaryTextRows(complete,[unit])!).Value);
        Assert.False(Allows(deep,data)); // a shallow displayed proof cannot authorize a deep edit
        Assert.False(Allows(original,complete)); // unexpected incoming descendant
        Assert.False(Allows(deep,complete with { PlanComponents=[new(2,1,11,null,false),new(3,1,11,null,false),new(4,3,11,null,false)] }));
        var planned=complete with { PlanComponents=[new(2,1,11,88,false),new(3,2,11,null,false),new(4,3,11,99,false)] };
        Assert.True(Allows(deep,planned));
        Assert.True(Allows(deep,planned,"unit"));
        Assert.False(Allows(deep,planned with { PlanComponents=[new(2,1,11,99,false),new(3,2,11,null,false),new(4,3,11,99,false)] }));
        Assert.False(Allows(deep,complete with { PlanComponents=[..complete.PlanComponents,new(4,90,11,null,false)] }));
        Assert.False(Allows(deep,complete with { PlanComponents=[..complete.PlanComponents,new(9,4,11,null,false)] }));
        Assert.False(Allows(new(Nonce,owner,[root,child,grandchild,greatGrandchild with { System=12 }]),complete));
        Assert.False(Allows(new(Nonce,owner,[root,child,grandchild,greatGrandchild with { StageSource=9 }]),complete));
        Assert.False(Allows(new(Nonce,owner,[root,child with { Outside=true }]),data));
        Assert.False(Allows(new(Nonce,owner with { CompanyId=0 },[root,child]),data));
        Assert.False(Allows(new(Nonce,owner with { Form="other" },[root,child]),data));
        Assert.False(Allows(new(Nonce,owner with { AgreementId=55 },[root,child]),data));
        Assert.False(Allows(new(Nonce,owner with { StageOf=55 },[root,child]),data));
        Assert.False(Allows(new(Nonce,owner with { BaseContractId=55 },[root,child]),data));
        Assert.False(Allows(new(Nonce,owner with { Locked=true },[root,child]),data));
        Assert.False(Allows(new(Nonce,owner,[root,child with { StageSource=4 }]),data));
        // The ordinary synchronous and sparse readback path must not silently
        // accept a linked family; only the full protected proof may do so.
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateCostTabRootText(
            original,1,"name","Монтаж",Guid.NewGuid(),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateCostTabRootText(
            original,1,"unit","м",Guid.NewGuid(),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullDisplayNativeIdentityMatchesTheFormerIndependentReader(bool nullable)
    {
        // The normal display contains the same native fields in a different
        // order. In particular neither NULL, empty text nor the raw FLOAT may
        // be reconstructed from their rounded/normalized presentation.
        var names=Enumerable.Range(0,20).Select(i=>i==18?"stage_src":i==19?"identity_catalog_item_id":"d"+i).ToArray();
        object?[] values=[41L,5L,nullable?null:4L,"",nullable?null:"","шт",2.67500049d,2.675d,
            null,nullable?null:false,"",0,null,nullable?null:0d,null,nullable?null:"{}",nullable?"":null,"",null,nullable?null:0L];
        int[] columns=[0,1,2,18,9,4,5,19,6,13,15,16];
        var oldNames=Enumerable.Range(0,13).Select(i=>"o"+i).ToArray();
        var oldValues=columns.Select(i=>values[i]).Append(null).ToArray();
        using var displayReader=ScriptedReader.Of((names,[values]));Assert.True(displayReader.Read());
        using var oldReader=ScriptedReader.Of((oldNames,[oldValues]));Assert.True(oldReader.Read());
        var displayBudget=new SqlFeedProjectionBudget();var oldBudget=new SqlFeedProjectionBudget();
        var captured=Assert.IsType<Row>(SqlEstimateIdentityOriginal.ReadDisplayRow(displayReader,displayBudget));
        Assert.Equal(SqlEstimateIdentityOriginal.ReadRow(oldReader,oldBudget),captured);
        Assert.Equal(oldBudget.Bytes,displayBudget.Bytes);
        Assert.Contains("p.cost_color,p.stage_src,p.catalog_item_id AS identity_catalog_item_id FROM positions",EstimateReader.SparseNativeIdentitySql);
        Assert.True(captured.Quantity.MatchesNative(2.67500049d));
        Assert.Null(captured.SourceOwner);

        // A linked source cannot use the NULL-source shortcut, even when its
        // visible values look like the ordinary row. Fall back to the old SQL.
        var linkedValues=(object?[])values.Clone();
        linkedValues[18]=7L;
        using var linked=ScriptedReader.Of((names,[linkedValues]));Assert.True(linked.Read());
        Assert.Null(SqlEstimateIdentityOriginal.ReadDisplayRow(linked,new()));
    }

    // A1147: actual full displayed position decoder versus the former
    // independent native identity decoder. No SqlConnection is opened and
    // no SqlTransaction or successful Snapshot admission is fabricated.
    private static readonly string[] FullIdentityDisplayNames =
        ["id","system_id","parent_id","num","name","unit","qty","price","purchase_price","out_of_kp",
            "note","order","work_price","area_manual","basis","extra_json","formulas","cost_color","stage_src","identity_catalog_item_id"];
    private static readonly int[] FullIdentityOrdinals = [0,1,2,18,9,4,5,19,6,13,15,16];
    private static readonly string[] IndependentIdentityNames =
        ["id","system_id","parent_id","stage_src","out_of_kp","name","unit","catalog_item_id","qty","area_manual","extra_json","formulas","source_owner"];

    private static object?[] FullIdentityDisplayRow(int id)
    {
        double? qty=(id%6) switch
        {
            0=>null,1=>0d,2=>BitConverter.Int64BitsToDouble(long.MinValue),
            3=>2.67499951d,4=>2.67500049d,_=>Math.BitIncrement(7.125d)
        };
        double? area=(id%5) switch
        {
            0=>null,1=>0d,2=>BitConverter.Int64BitsToDouble(long.MinValue),
            3=>Math.BitIncrement(.125d),_=>1.005d
        };
        return [(long)id,11L+(id-1)/2%3,id%2==0?(long?)id-1:null,id.ToString(),
            (id%4) switch{0=>null,1=>"",2=>"  Труба "+id+"  ",_=>"Фланец "+id},
            (id%3) switch{0=>null,1=>"",_=>" м "},
            qty,123.456d,1.005d,(id%3) switch{0=>(bool?)null,1=>false,_=>true},
            "unchanged note",id%7==0?null:(int?)(id%17),.125d,area,"",
            (id%4) switch{0=>null,1=>"",2=>"{\"m2\":false}",_=>"{\"m2_sys\": 11}"},
            (id%4) switch{0=>null,1=>"",2=>"{}",_=>"{\"qty\":\"=2*3\"} "},
            "",null,(id%3) switch{0=>(long?)null,1=>0L,_=>97L+id}];
    }

    private static object?[] IndependentIdentityRow(object?[] displayed,long? sourceOwner=null) =>
        FullIdentityOrdinals.Select(i=>displayed[i]).Append(sourceOwner).ToArray();

    [Theory]
    [InlineData(2500)]
    [InlineData(10000)]
    public void FullDisplayIdentityLargeBatchMatchesIndependentNativeReaderWithoutAnotherWideResult(int count)
    {
        var native=Owner() with {Form="kp"};
        var cursor=new SqlWriteFeedCursor(native.ProtocolEpoch,7,1,1);
        var document=new EstimateDocument(12,"КП","КП","","","kp",0m,false,false,"",3,count,[],[],
            new ContractTotals(12,"kp","kp",0m,0m,0m,0m,0m,0m,count));
        var metadata=new DocRow(12,14,"kp","КП","КП","","","",false,0m,0m,0m,count);
        Assert.True(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native,cursor));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native with {Schema32Fixture=false},cursor));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native with {ObjectId=15},cursor));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native with {CompanyId=99},cursor));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native with {Form="other"},cursor));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native with {Locked=true},cursor));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document with {MoneyFromStages=true},metadata,native,cursor));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native,new SqlWriteFeedCursor(Guid.NewGuid(),7,1,1)));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,native,
            new SqlWriteFeedCursor(native.ProtocolEpoch,7,1,1,8,8,Guid.NewGuid())));

        var raw=Enumerable.Range(1,count).Select(FullIdentityDisplayRow).ToArray();
        // Full visible order is nullable rank then native ID, unlike old Capture
        // order by ID. Compare by actual native identity, never by ordinal.
        var shown=raw.OrderBy(r=>(int?)r[11]).ThenBy(r=>(long)r[0]!).ToArray();
        using var display=ScriptedReader.Of((FullIdentityDisplayNames,shown));
        using var old=ScriptedReader.Of((IndependentIdentityNames,raw.Select(r=>IndependentIdentityRow(r)).ToArray()));
        var displayBudget=new SqlFeedProjectionBudget();var oldBudget=new SqlFeedProjectionBudget();
        var decoded=new List<Row>(count);
        while(display.Read()) decoded.Add(Assert.IsType<Row>(SqlEstimateIdentityOriginal.ReadDisplayRow(display,displayBudget)));
        Assert.Equal(count,decoded.Count);
        Assert.Equal(shown.Select(r=>(long)r[0]!),decoded.Select(r=>r.Id));
        Assert.False(display.NextResult());
        var ordered=decoded.OrderBy(r=>r.Id).ToArray();
        var actual=new SqlEstimateIdentityOriginal(Nonce,native,ordered){EstimateCells=true};
        Assert.Equal(count,actual.Rows.Count);
        Assert.Equal(native,actual.Owner);Assert.Equal(Nonce,actual.Nonce);Assert.True(actual.EstimateCells);
        long bytes=0;
        for(int i=0;i<count;i++)
        {
            Assert.True(old.Read());
            var previous=SqlEstimateIdentityOriginal.ReadRow(old,oldBudget);
            var row=actual.Rows[i+1];var v=raw[i];
            Assert.Equal(previous,row);Assert.Same(ordered[i],row);
            Assert.Equal((long)v[0]!,row.Id);Assert.Equal((long)v[1]!,row.System);
            Assert.Equal((long?)v[2],row.Parent);Assert.Equal((bool?)v[9],row.Outside);
            Assert.Null(row.StageSource);Assert.Null(row.SourceOwner);
            Assert.Equal(V(v[4]),row.Name);Assert.Equal(V(v[5]),row.Unit);
            Assert.Equal(V(v[19]),row.Catalog);
            Assert.Equal(V(v[6]),row.Quantity);Assert.Equal(V(v[13]),row.Manual);
            Assert.True(row.Quantity.MatchesNative(v[6]));Assert.True(row.Manual.MatchesNative(v[13]));
            Assert.Equal(V(v[15]),row.Extra);Assert.Equal(V(v[16]),row.Formulas);
            Assert.Null(row.Price.Value);Assert.Null(row.Purchase.Value);Assert.Null(row.Order.Value);
            Assert.Equal((i+1)%2==1 && i+1<count,actual.HasChildren(i+1));
            bytes+=2L*new[]{4,5,15,16}.Sum(c=>(v[c] as string)?.Length??0);
        }
        Assert.False(old.Read());Assert.False(old.NextResult());
        Assert.Equal(bytes,displayBudget.Bytes);Assert.Equal(bytes,oldBudget.Bytes);

        // These are actual immutable identity construction limits, not a
        // pretend successful DisplayRead.Complete on a disconnected SQL tx.
        Assert.Throws<ArgumentException>(()=>new SqlEstimateIdentityOriginal("invalid-nonce",native,ordered));
        Assert.Throws<ArgumentException>(()=>new SqlEstimateIdentityOriginal(Nonce,native with {Schema32Fixture=false},ordered));
        Assert.Throws<ArgumentException>(()=>new SqlEstimateIdentityOriginal(Nonce,native,[ordered[0],ordered[0]]));
        if(count==EstimateDragPlan.MaxPositions)
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlEstimateIdentityOriginal(Nonce,native,
                ordered.Append(ordered[0] with {Id=count+1L,Parent=null})));

        // Compare the actual SQL builder, not a hand-written example. Shared
        // identity appends exactly one column to the existing wide result;
        // the pre-existing narrow native key-rank statement is retained.
        var plain=EstimateReader.PositionReadSql(true,false,true,System.Data.IsolationLevel.Snapshot);
        var shared=EstimateReader.PositionReadSql(true,true,true,System.Data.IsolationLevel.Snapshot);
        Assert.Equal(plain,shared.Replace(SqlEstimateIdentityOriginal.DisplayIdentitySuffix,"",StringComparison.Ordinal));
        var statements=shared.Split(';',StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3,statements.Length);
        Assert.Single(statements.Where(q=>q.StartsWith("SELECT p.id,",StringComparison.Ordinal)));
        Assert.Contains("SELECT ROW_NUMBER() OVER",statements[1]);
        Assert.Contains("p.catalog_item_id AS identity_catalog_item_id",statements[2]);
    }

    [Fact]
    public void FullDisplayIdentityRejectsLinkedNonNativeWrongShapeAndTextBudgetWithoutBorrowing()
    {
        var raw=FullIdentityDisplayRow(1);
        Row? Read(string[] names,object?[] row,SqlFeedProjectionBudget budget)
        {
            using var reader=ScriptedReader.Of((names,[row]));Assert.True(reader.Read());
            return SqlEstimateIdentityOriginal.ReadDisplayRow(reader,budget);
        }
        var unchangedBudget=new SqlFeedProjectionBudget();
        foreach(var names in new[] {FullIdentityDisplayNames[..19],
            FullIdentityDisplayNames.Select((n,i)=>i==18?"other_stage":n).ToArray(),
            FullIdentityDisplayNames.Select((n,i)=>i==19?"catalog":n).ToArray()})
            Assert.Null(Read(names,raw,unchangedBudget));
        Assert.Equal(0L,unchangedBudget.Bytes);
        var linked=(object?[])raw.Clone();linked[18]=812L;
        Assert.Null(Read(FullIdentityDisplayNames,linked,unchangedBudget));
        Assert.Equal(0L,unchangedBudget.Bytes);
        using var oldLinked=ScriptedReader.Of((IndependentIdentityNames,[IndependentIdentityRow(linked,900L)]));
        Assert.True(oldLinked.Read());
        var previous=SqlEstimateIdentityOriginal.ReadRow(oldLinked,new());
        Assert.Equal((long?)812L,previous.StageSource);Assert.Equal((long?)900L,previous.SourceOwner);

        var tooLong=(object?[])raw.Clone();tooLong[4]=new string('x',SqlWriteBinaryCodec.MaxTextLength+1);
        Assert.Throws<SqlWriteDependencyException>(()=>Read(FullIdentityDisplayNames,tooLong,new()));
        var totalBudget=new SqlFeedProjectionBudget();
        long remaining=SqlWriteBinaryCodec.MaxPayloadBytes/2L-1;
        while(remaining>0)
        {
            var next=Math.Min(remaining,SqlWriteBinaryCodec.MaxTextLength);
            totalBudget.Charge(next);remaining-=next;
        }
        var overTotal=(object?[])raw.Clone();overTotal[4]="xx";
        Assert.Throws<SqlWriteDependencyException>(()=>Read(FullIdentityDisplayNames,overTotal,totalBudget));
        Assert.Equal(SqlWriteBinaryCodec.MaxPayloadBytes-2L,totalBudget.Bytes);
        Assert.DoesNotContain(SqlEstimateIdentityOriginal.DisplayIdentitySuffix,
            EstimateReader.PositionReadSql(false,false,false,null),StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("owner")]
    [InlineData("before")]
    [InlineData("qty")]
    [InlineData("map")]
    [InlineData("catalog")]
    [InlineData("extra")]
    [InlineData("area")]
    [InlineData("stage")]
    [InlineData("child")]
    [InlineData("system")]
    [InlineData("outside")]
    public void CompanySparseNativeRowAdvancesOnlyItsExactQuantityInTheImmutableIdentityMap(string mode)
    {
        var owner=Owner() with { CompanyId=55L,Form="kp" };
        var root=R(1,quantity:2.67500049d,formulas:"{}");var other=R(2,parent:mode=="child" ? 1L : null);
        var before=new SqlEstimateIdentityOriginal(Nonce,owner,[root,other]) { EstimateCells=true };
        var receipt=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,1,"qty"),
            mode=="before" ? V(Math.BitIncrement(2.67500049d)) : root.Quantity,V(7.12500001d));
        var fresh=root with { Quantity=receipt.After };
        fresh=mode switch
        {
            "qty"=>fresh with {Quantity=V(Math.BitIncrement(7.12500001d))}, "map"=>fresh with { Formulas=V("{} ") },
            "catalog"=>fresh with {Catalog=V(72L)}, "extra"=>fresh with {Extra=V("{}")}, "area"=>fresh with {Manual=V(0d)},
            "stage"=>fresh with {StageSource=2L}, "system"=>fresh with {System=12L}, "outside"=>fresh with {Outside=null}, _=>fresh
        };
        var result=before.AfterOwnCompanyQuantity(Nonce,mode=="owner" ? owner with {CompanyId=56L} : owner,fresh,receipt);
        if(mode!="ok"){Assert.Null(result);return;}
        Assert.NotNull(result);Assert.Equal(fresh,result.Rows[1]);Assert.Same(other,result.Rows[2]);
        Assert.Same(root,before.Rows[1]);Assert.True(result.EstimateCells);Assert.Equal(owner,result.Owner);
    }

    [Fact]
    public void CompanySparseSaleDoesNotRewriteTheIdentityMapAndRejectsConflatedRawPrice()
    {
        var owner=Owner() with {CompanyId=55L,Form="kp"}; var row=R(1,formulas:"{}");
        var identity=new SqlEstimateIdentityOriginal(Nonce,owner,[row,R(2)]){EstimateCells=true};
        var change=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,1,"price"),V(1.005d),V(2.67500049d));
        Assert.Same(identity,identity.AfterOwnCompanySale(Nonce,owner,row,change,V(2.67500049d)));
        Assert.Null(identity.AfterOwnCompanySale(Nonce,owner,row,change,V(2.675d)));
        Assert.Null(identity.AfterOwnCompanySale(Nonce,owner,row,change,V(null)));
        Assert.Null(identity.AfterOwnCompanySale(Nonce,owner,row with {Quantity=V(6d)},change,V(2.67500049d)));
        Assert.Null(identity.AfterOwnCompanySale(Nonce,owner,row with {Formulas=V("{} ")},change,V(2.67500049d)));
        Assert.Null(identity.AfterOwnCompanySale(Nonce,owner with {CompanyId=56L},row,change,V(2.67500049d)));
        Assert.Null(identity.AfterOwnCompanySale(Nonce,owner,row with {Catalog=V(76L)},change,V(2.67500049d)));
    }

    [Theory]
    [InlineData(null,null,true)]
    [InlineData(71L,71L,true)]
    [InlineData(71L,72L,false)]
    [InlineData(71L,null,false)]
    [InlineData(null,71L,false)]
    [InlineData(0L,0L,false)]
    [InlineData(-1L,-1L,false)]
    public void CompleteCompanyDisplayCanReuseExactRowsOnlyForTheNativeCustomer(long? displayedCompany,long? sqlCompany,bool allowed)
    {
        var native=Owner() with { CompanyId=sqlCompany, Form="kp" };
        var cursor=new SqlWriteFeedCursor(native.ProtocolEpoch,7,1,1);
        var document=new EstimateDocument(12,"КП","КП","Объект","Заказчик","kp",0m,false,false,"",1,2500,[],[],
            new ContractTotals(12,"kp","kp",0m,0m,0m,0m,0m,0m,2500));
        var displayed=new DocRow(12,14,"kp","КП","КП","","","",false,0m,0m,0m,2500) {CompanyId=displayedCompany};
        bool Match(SqlSectionIdentity identity,DocRow owner,EstimateDocument image,SqlWriteFeedCursor mark) =>
            SqlEstimateIdentityOriginal.MatchesDisplayOwner(image,owner,identity,mark);
        Assert.Equal(allowed,Match(native,displayed,document,cursor));
        Assert.False(Match(native with {ObjectId=15},displayed,document,cursor));
        Assert.False(Match(native with {Form="other"},displayed,document,cursor));
        Assert.False(Match(native with {Locked=true},displayed,document,cursor));
        Assert.False(Match(native with {AgreementId=4},displayed,document,cursor));
        Assert.False(Match(native with {BaseContractId=4},displayed,document,cursor));
        Assert.False(Match(native with {StageOf=4},displayed,document,cursor));
        Assert.False(Match(native with {AnnexNumber="1"},displayed,document,cursor));
        Assert.False(Match(native,displayed with {CompanyId=999},document,cursor));
        Assert.False(Match(native,displayed with {Id=13},document,cursor));
        Assert.False(Match(native,displayed with {Locked=true},document,cursor));
        Assert.False(Match(native,displayed with {KpArchivedOn="2026-01-01"},document,cursor));
        Assert.False(Match(native,displayed,document with {MoneyFromStages=true},cursor));
        Assert.False(Match(native,displayed,document,new SqlWriteFeedCursor(Guid.NewGuid(),7,1,1)));
        Assert.False(Match(native,displayed,document,new SqlWriteFeedCursor(native.ProtocolEpoch,7,1,1,8,8,Guid.NewGuid())));
    }

    [Fact]
    public void FixedStageParentCanReuseOnlyItsCompleteUnsourcedOpeningRowsNotSparseIdentity()
    {
        var native=Owner() with {Form="kp"};var cursor=new SqlWriteFeedCursor(native.ProtocolEpoch,7,1,1);
        var owner=new DocRow(12,14,"kp","","","","","",false,0m,0m,0m,2);
        Row[] rows=[R(40,quantity:2.67500049d),R(41,parent:40,quantity:0.00000017d)];
        var total=new ContractTotals(12,"kp","kp",0m,0m,0m,0m,0m,0m,2);
        var document=new EstimateDocument(12,"","","","","kp",0m,false,false,"",1,2,[],[],total)
        {
            MoneyFromStages=true,NativeSectionSources=new Dictionary<int,long?>{{11,null}},
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>
                {{40,(11,null,1,null,false)},{41,(11,40,2,null,false)}}
        };
        bool Match(EstimateDocument doc,DocRow meta,SqlSectionIdentity identity,Row[] values) =>
            SqlEstimateIdentityOriginal.MatchesFixedParentOpening(doc,meta,identity,cursor,values,default);
        Assert.True(Match(document,owner,native,rows));
        Assert.False(SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,owner,native,cursor));
        Assert.False(Match(document with {NativePositionOrders=null},owner,native,rows));
        Assert.False(Match(document with {NativeSectionSources=new Dictionary<int,long?>{{11,23L}}},owner,native,rows));
        Assert.False(Match(document,owner,native,[rows[0]]));
        Assert.False(Match(document,owner,native,[rows[0],rows[0]]));
        Assert.False(Match(document,owner,native,[rows[1],rows[0]]));
        Assert.False(Match(document,owner,native,[rows[0],rows[1] with {Parent=null}]));
        Assert.False(Match(document,owner,native,[rows[0],rows[1] with {StageSource=6L}]));
        Assert.False(Match(document,owner,native,[rows[0],rows[1] with {SourceOwner=9L}]));
        Assert.False(Match(document,owner with {StageOf=3},native,rows));
        Assert.False(Match(document,owner with {Locked=true},native,rows));
        Assert.False(Match(document,owner,native with {CompanyId=6L},rows));
        Assert.False(Match(document,owner,native with {ProtocolEpoch=Guid.NewGuid()},rows));
    }

    [Fact]
    public void OpeningConsumesTheNativeIdentityFromTheSameSnapshotWithoutWideningItsAdmission()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        string Source(string project,string path)=>File.ReadAllText(Path.Combine(root.FullName,"src",project,path));
        var display=Source("GmcSmeta.Core","Domain/Estimate.cs");
        Assert.Contains("identityRead?.Begin(conn,transaction,contractId)==true",display);
        Assert.Contains("SqlEstimateIdentityOriginal.DisplayIdentitySuffix",display);
        Assert.Contains("if (collectIdentity) identityRead!.Observe(r);",display);
        Assert.Contains("bool collectIdentity=readIdentity && head.Kind==\"kp\" && !head.Locked;",display);
        Assert.Contains("if (collectIdentity) identityRead!.Seal(document,metadata);",display);
        var capture=Source("GmcSmeta.Core","Db/SqlEstimateIdentityOriginal.cs");
        Assert.Contains("reader.IsDBNull(18) ? ReadRow(reader,budget,DisplayOrdinals) : null",capture);
        Assert.Contains("!ReferenceEquals(tx,transaction) || !ReferenceEquals(tx.Connection,conn)",capture);
        Assert.Contains("tx.IsolationLevel!=IsolationLevel.Snapshot",capture);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,tx)",capture);
        Assert.Contains("catch (SqlWriteDependencyException) { rows=null; }",capture);
        Assert.Contains("rows.Count==EstimateDragPlan.MaxPositions",capture);
        Assert.Contains("rows.Count!=document.Positions",capture);
        Assert.Contains("ReferenceEquals(image,document)",capture);
        Assert.Contains("ReferenceEquals(tx,transaction)",capture);
        Assert.Contains("ReferenceEquals(cursor,current)",capture);
        Assert.Contains("identity.ProtocolEpoch==cursor.ProtocolEpoch",capture);
        Assert.Contains("identity.CompanyId==owner.CompanyId",capture);
        Assert.Contains("!MatchesDisplayOwner(document,owner,identity,cursor)",capture);
        var load=Source("GmcSmeta.App","EstimateView.ScopedDiscount.cs");
        var gate=load.IndexOf("SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct)",StringComparison.Ordinal);
        var read=load.IndexOf("identityRead?.Complete(conn,tx,document,metadata,cellOwner,cursor,ct)",StringComparison.Ordinal);
        var fallback=load.IndexOf("SqlEstimateIdentityOriginal.Capture(conn, tx, nonce, cellOwner, ct, estimateCells: true)",StringComparison.Ordinal);
        Assert.True(gate>=0 && read>gate && fallback>read);
        Assert.Contains("identityCells ??= identityRead?.Complete(conn,tx,document,metadata,cellOwner,cursor,ct) ??",load);
        Assert.Contains("EstimateReader.ReadSqlDocumentAsync(conn, _contractId, ct, tx,",load);
        Assert.Contains("includeDiscount: true, captureNativeSectionOrders: true, withMetadata: true, saleRead:saleRead,",load);
        Assert.Contains("identityRead:identityRead,openingSales:openingSales).GetAwaiter().GetResult()",load);
        Assert.Contains("cmd.Transaction = transaction;",display);
        Assert.Contains("Workspace.AppendDocumentMetadataQuery(cmd, conn, contractId, transaction, token);",display);
    }

    [Theory]
    [InlineData("main", false)]
    [InlineData("dop", false)]
    [InlineData("kp", true)]
    [InlineData("kp", false)]
    public void IndependentComponentTextsProveSharedParentAndBothCatalogs(string kind, bool stage)
    {
        var owner = Owner(kind, stage);
        var parent = R(1); var left = R(2, parent: 1) with { StageSource = stage ? 12 : null, SourceOwner = owner.StageOf };
        var right = R(3, parent: 1);
        SqlEstimateIdentityOriginal Snap(params Row[] rows) => new(Nonce, owner, rows) { EstimateCells = true };
        var before = Snap(parent, left, right);
        Assert.True(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(before, 2, "name"));
        Assert.True(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(before, 3, "unit"));
        Assert.False(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(before, 1, "name"));
        Assert.False(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(Snap(parent with { Extra = V("{\"m2\":true}") }, left), 2, "name"));
        Assert.False(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(Snap(parent, left with { StageSource = 12, SourceOwner = 333 }), 2, "name"));
        var session = Guid.NewGuid();
        var a = SqlEstimateIdentityCommand.Create(before, "name", [2], "Фланец", Guid.NewGuid(), session);
        var b = SqlEstimateIdentityCommand.Create(before, "unit", [3], "пар", Guid.NewGuid(), session);
        Assert.DoesNotContain(a.Intent.Changes, c => b.Intent.Expectations.Any(e => e.Target == c.Target));
        Assert.DoesNotContain(b.Intent.Changes, c => a.Intent.Expectations.Any(e => e.Target == c.Target));
        var afterLeft = left with { Name = V("Фланец"), Catalog = V(80L) };
        var afterRight = right with { Unit = V("пар"), Catalog = V(81L) };
        var observed = Snap(parent, afterLeft, afterRight);
        var ap = a.EncodeProof(new Dictionary<long, SqlEstimateIdentityCommand.CatalogDelta> { [2] = new(71, 80) });
        var bp = b.EncodeProof(new Dictionary<long, SqlEstimateIdentityCommand.CatalogDelta> { [3] = new(71, 81) });
        Assert.True(a.MatchesRootTextReceipt(Confirm(a).Receipt!, observed, ap, false));
        Assert.True(b.MatchesRootTextReceipt(Confirm(b).Receipt!, observed, bp, false));
        Assert.False(a.MatchesRootTextReceipt(Confirm(a).Receipt!, observed, bp, false));
        Assert.False(a.MatchesRootTextReceipt(Confirm(a).Receipt!, Snap(parent with { Name = V("чужая правка") }, afterLeft), ap, false));
        Assert.False(a.MatchesRootTextReceipt(Confirm(a).Receipt!, Snap(parent, afterLeft with { SourceOwner = 123 }), ap, false));
        Assert.False(a.MatchesRootTextReceipt(Confirm(a).Receipt!, Snap(afterLeft), ap, false));
        var undo = b.CreateInverse(session, Confirm(b), Guid.NewGuid());
        Assert.Equal(3, Assert.Single(undo.Intent.Changes).Target.Id);
    }

    [Theory]
    [InlineData("name", "Другое")]
    [InlineData("unit", "шт.")]
    public void IndependentRootTextRequiresOwnCatalogArtifactAndFullNativeOwner(string field, string input)
    {
        var baseline = Original(R(1), R(2));
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.CreateCostTabRootText(baseline, 1, field, input, Guid.NewGuid(), session);
        var other = SqlEstimateIdentityCommand.CreateCostTabRootText(baseline, 2, field, input, Guid.NewGuid(), session);
        var actual = field == "name" ? R(1, name: input, catalog: 83) : R(1, unit: input, catalog: 83);
        SqlEstimateIdentityOriginal Snapshot(Row row) => new(Nonce, baseline.Owner, [row, R(2, name: "Изменение коллеги")]);
        var receipt = Confirm(command).Receipt!;
        var payload = command.EncodeProof(new Dictionary<long, SqlEstimateIdentityCommand.CatalogDelta> { [1] = new(71, 83) });
        Assert.True(command.MatchesRootTextReceipt(receipt, Snapshot(actual), payload, false));
        Assert.False(command.MatchesRootTextReceipt(receipt, Snapshot(actual), payload, true));
        Assert.False(command.MatchesRootTextReceipt(receipt, Snapshot(actual with { Catalog = V(71L) }), payload, false));
        Assert.False(command.MatchesRootTextReceipt(receipt, Snapshot(actual with { System = 140 }), payload, false));
        Assert.False(command.MatchesRootTextReceipt(receipt, Snapshot(actual with { Formulas = V("{}") }), payload, false));
        Assert.False(command.MatchesRootTextReceipt(receipt, new(Nonce, baseline.Owner with { Locked = true }, [actual]), payload, false));
        Assert.False(command.MatchesRootTextReceipt(receipt, Snapshot(actual), [], false));
        Assert.False(command.MatchesRootTextReceipt(Confirm(other).Receipt!, Snapshot(actual), payload, false));
        Assert.False(other.MatchesRootTextReceipt(Confirm(other).Receipt!, Snapshot(actual), payload, false));
        var inverse = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.Contains(inverse.Intent.Expectations, e => e.Target.Field == "identity_history_operation" &&
            e.Expected.Equals(V(command.Intent.OperationId.ToString("N"))));
    }

    [Theory]
    [InlineData("", "Материал", "Монтаж")]
    [InlineData("kp", "Монтаж", "Материал")]
    public void StandaloneKindSwitchRequiresSeparateNativeProcurementAndComponentAbsencesInWriteReceiptAndUndo(
        string form,string beforeName,string afterName)
    {
        var owner=Owner() with {Form=form};
        var row=R(1,name:beforeName);
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[row]);
        var session=Guid.NewGuid();
        var command=SqlEstimateIdentityCommand.CreateCostTabRootText(original,1,"name",afterName,Guid.NewGuid(),session);
        Assert.True(command.RequiresStandaloneCostTabLeaf);
        foreach(var field in new[]{"cost_tab_standalone_independent_leaf","cost_tab_kind_empty_components","cost_tab_kind_empty_procurement"})
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field==field && e.Expected.MatchesNative(true));
        var after=new SqlEstimateIdentityOriginal(Nonce,owner,[row with {Name=V(afterName),Catalog=V(72L)}]);
        var receipt=Confirm(command);
        var generated=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{1,new(71,72)}});
        Assert.False(command.MatchesRootTextReceipt(receipt.Receipt!,after,generated,false));
        Assert.True(command.MatchesRootTextReceipt(receipt.Receipt!,after,generated,false,standaloneKindProof:true));
        Assert.False(command.MatchesRootTextReceipt(receipt.Receipt!,after,generated,true,standaloneKindProof:true));
        var undo=command.CreateInverse(session,receipt,Guid.NewGuid());
        Assert.True(undo.RequiresStandaloneCostTabLeaf);
        Assert.Equal(V(beforeName),Assert.Single(undo.Intent.Changes).Desired);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="cost_tab_kind_empty_procurement");
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="cost_tab_kind_empty_components");
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateCostTabRootText(
            new(Nonce,owner with {Form="r4"},[row]),1,"name",afterName,Guid.NewGuid(),session));
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("RequireIndependentCatalogLeaves(conn,tx,original.Owner,selected,token)",sql);
        Assert.Contains("standalone.Select(w=>w.Command.selected[0]).ToArray()",sql);
        Assert.Contains("RequiresStandaloneCostTabLeaf && !standaloneKindProof",sql);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, 55L)]
    [InlineData(true, 55L)]
    public void OrdinaryIndependentNamesRetainNativeGroupFenceButCanContinueTheirOwnFifo(bool estimate,long? company)
    {
        var owner=Owner() with { CompanyId=company,Form="kp" };
        var baseline=new SqlEstimateIdentityOriginal(Nonce,owner,[R(1),R(2)]) { EstimateCells=true };
        var session=Guid.NewGuid();
        SqlEstimateIdentityCommand Make(SqlEstimateIdentityOriginal source,long id,string text,Guid actor,string field="name") =>
            estimate ? SqlEstimateIdentityCommand.Create(source,field,[id],text,Guid.NewGuid(),actor) :
                SqlEstimateIdentityCommand.CreateCostTabRootText(source,id,field,text,Guid.NewGuid(),actor);
        SqlWritePreparedCommand Prepare(SqlEstimateIdentityCommand step)=>SqlWriteExecutor.Prepare(step.Intent,step);
        var a=Make(baseline,1,"Клапан",session);
        var b=Make(baseline,2,"Решетка",session);
        var ap=Prepare(a); var bp=Prepare(b);
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Membership);
        // Group readers rely on this exact SQL-exclusive fence. The queue
        // does not change it; only the disjoint explicit rows may be admitted
        // next while their own readback has not yet been published.
        Assert.Contains(new SqlWriteScopeRequest(membership,SqlWriteLockMode.Exclusive),ap.DomainScope.Requests);
        Assert.True(ap.DomainScope.ConflictsWith(bp.DomainScope));
        Assert.True(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(ap,bp));
        Assert.True(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(ap,Prepare(Make(baseline,2,"шт.",session,"unit"))));
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(ap,Prepare(Make(baseline,1,"Чужое имя",session))));
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(ap,Prepare(Make(baseline,1,"шт.",session,"unit"))));
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(ap,Prepare(Make(baseline,2,"Решетка",Guid.NewGuid()))));
        var reloaded=new SqlEstimateIdentityOriginal(Nonce,owner,baseline.Rows.Values) { EstimateCells=true };
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(ap,Prepare(Make(reloaded,2,"Решетка",session))));
        var undo=a.CreateInverse(session,Confirm(a),Guid.NewGuid());
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(bp,Prepare(undo)));
        Assert.Equal(1,Assert.Single(undo.Intent.Changes).Target.Id);
        Assert.Equal(a.Intent.Changes[0].Expected,undo.Intent.Changes[0].Desired);

        // Independent clients can both confirm their exact native row and
        // own catalog artifact from the resulting common Snapshot.
        var peer=Make(baseline,2,"Решетка",Guid.NewGuid());
        var rowA=R(1,name:"Клапан",catalog:81,quantity:8);
        var rowB=R(2,name:"Решетка",catalog:82);
        SqlEstimateIdentityOriginal Observed(Row left,Row right)=>
            new(Nonce,owner,[left,right]) { EstimateCells=true };
        var payloadA=a.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[1]=new(71,81)});
        var payloadB=peer.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[2]=new(71,82)});
        Assert.True(a.MatchesRootTextReceipt(Confirm(a).Receipt!,Observed(rowA,rowB),payloadA,false));
        Assert.True(peer.MatchesRootTextReceipt(Confirm(peer).Receipt!,Observed(rowA,rowB),payloadB,false));
        Assert.False(a.MatchesRootTextReceipt(Confirm(a).Receipt!,Observed(rowA with {Name=V("Чужое имя")},rowB),payloadA,false));
        Assert.False(a.MatchesRootTextReceipt(Confirm(a).Receipt!,Observed(rowA with {Unit=V("шт.")},rowB),payloadA,false));
        Assert.Equal(1,Assert.Single(undo.Intent.Changes).Target.Id);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="identity_history_operation" &&
            e.Expected.MatchesNative(a.Intent.OperationId.ToString("N")));
        Assert.DoesNotContain(undo.Intent.Changes,c=>c.Target.Field is "qty" or "unit" || c.Target.Id==2);
    }

    [Theory]
    [InlineData("0,00001", "0.00001")]
    [InlineData("=1/100000", "0.00001")]
    [InlineData("0.0000000000000000000000000001", "0.0000000000000000000000000001")]
    [InlineData("0", "0")]
    [InlineData("", "0")]
    public void ForwardQuantityUsesOriginalEditorGrammarWithoutReparsingNativeFloat(string input, string expected)
    {
        var original = Original(R(1, quantity: 2, formulas: "{\"price\":\"=7*2\"}"));
        var session = Guid.NewGuid();
        var edit = SqlEstimateIdentityCommand.Create(original, "qty", [1], input, Guid.NewGuid(), session);
        var forwarded = Assert.IsType<string>(edit.ForwardQuantityInput);
        Assert.Null(SqlServerDatabase.ValidateCellInput("qty", forwarded, out _, out _, out var value));
        var desired = decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(desired, value!.Value);
        Assert.Equal(input, forwarded);
        Assert.Equal(V((double)desired), Change(edit, 1, "qty").Desired);
        Assert.Equal(SqlFormulaKeyEvidence.FromInput("qty", input), Change(edit, 1, "formula_qty").Desired);
        var undo = edit.CreateInverse(session, Confirm(edit), Guid.NewGuid());
        Assert.Null(undo.ForwardQuantityInput);
        Assert.Equal(V(2d), Change(undo, 1, "qty").Desired);
    }

    [Theory]
    [InlineData("main", "unit", "м²")]
    [InlineData("main", "name", "Новая позиция")]
    [InlineData("dop", "unit", "компл")]
    [InlineData("dop", "qty", "3*1.25")]
    public void ContractIdentityUsesExistingCoreAndKeepsItsOwnInverse(string kind, string field, string input)
    {
        var baseline = Original(R(1, quantity: 2, formulas: "{\"price\":\"=7*2\"}"));
        var original = new SqlEstimateIdentityOriginal(baseline.Nonce,
            baseline.Owner with { Kind = kind, AgreementId = 12L, AnnexNumber = "1" }, baseline.Rows.Values) { EstimateCells = true };
        Assert.True(original.Supports(1, field));
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.Create(original, field, [1], input, Guid.NewGuid(), session);
        var inverse = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.Equal(Change(command, 1, field).Expected, Change(inverse, 1, field).Desired);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "annex_number" && Equals(e.Expected.Value, "1"));
    }

    [Fact]
    public void OrdinaryIdentityCommandRetainsItsEstimateVisitUntilTheExistingFifoAdmission()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.IdentityCells.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var route = source[source.IndexOf("private async Task SubmitIdentityInputAsync", StringComparison.Ordinal)..];
        var capture = route.IndexOf("var visit = _scopedEstimateVisit;", StringComparison.Ordinal);
        var guard = route.IndexOf("visit == _scopedEstimateVisit && EstimateTablePanel.IsVisible", StringComparison.Ordinal);
        var prepare = route.IndexOf("await Task.Run(", StringComparison.Ordinal);
        var recheck = route.IndexOf("if (!Current())", prepare, StringComparison.Ordinal);
        var handoff = route.IndexOf("ordinaryHandoff || contractHandoff ? HandoffCurrent : Current,", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < guard && guard < prepare && prepare < recheck && recheck < handoff);
        var paint=route.IndexOf("""displayAccepted:field!="qty" ? null""",handoff,StringComparison.Ordinal);
        Assert.True(paint>handoff);
        Assert.Contains("""field=="qty" ? outcome=>NotifyPendingCellOutcome(inputPreview,outcome) : inputPreview""",route[handoff..paint]);
        Assert.Contains("BeginAdmittedIdentityQuantityPreview(row,document,source,original,prepared,input,tentative,OwnerCurrent)",route[paint..]);
        Assert.Contains("field is (\"qty\" or \"area_manual\")", route[..prepare]);
        Assert.Contains("rootManualArea ||", route[..prepare]);
        Assert.Contains("cells?.AdditionalText.ContainsKey((row.Id, field)) == true", route[..prepare]);
        Assert.Contains("ReferenceEquals(cells, _scopedCells)", route[..prepare]);
        Assert.Contains("field is \"name\" or \"unit\" ? SqlSchema32NoteCommand.CommandKind : SqlPurchasePriceKeyCommand.FixtureKind", route[..prepare]);
        Assert.Contains("_scopedAreaEdit?.Visit != visit", route[..prepare]);
        Assert.Contains("!(ordinaryHandoff || contractHandoff) ||", route[..prepare]);
        Assert.Contains("OwnerCurrent() && ScopedIdentityHandoffReady()", route[..prepare]);
        Assert.Contains("_scopedWritePending && Volatile.Read(ref _pendingWrites) == 1", source[..source.IndexOf(route, StringComparison.Ordinal)]);
        Assert.Contains("_scopedQueue?.Blocked != true && ScopedQueuePending == 0", source[..source.IndexOf(route, StringComparison.Ordinal)]);
        Assert.Contains("SqlEstimateIdentityOriginal.Summary(summary)", route[..prepare]);
    }

    [Theory]
    [InlineData("name", "Клапан", "  Старое имя ")]
    [InlineData("unit", "шт", null)]
    public void IndependentTextUndoOwnsOnlyTheEditedPositionAndBindsItsCatalogReceipt(
        string field, string input, string? previous)
    {
        var original = Original(R(1, name: "  Старое имя ", unit: null), R(2, name: "Клапан", unit: "шт"));
        var session = Guid.NewGuid();
        var edit = SqlEstimateIdentityCommand.Create(original, field, [1], input, Guid.NewGuid(), session);
        var undo = edit.CreateInverse(session, Confirm(edit), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());

        var forward = Assert.Single(edit.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position, 1, field), forward.Target);
        Assert.Equal(previous, forward.Expected.Value);
        Assert.Equal(input, forward.Desired.Value);
        Assert.Equal(new SqlWriteChange(forward.Target, forward.Desired, forward.Expected), Assert.Single(undo.Intent.Changes));
        Assert.Equal(edit.Intent.Changes, redo.Intent.Changes);
        // The inverse owns the recorded link, not the current spelling in either catalog card.
        var link = new SqlEstimateIdentityCommand.CatalogDelta(71, 72);
        var proof = edit.EncodeProof(new Dictionary<long, SqlEstimateIdentityCommand.CatalogDelta> { [1] = link });
        Assert.Equal(link, Assert.Single(edit.DecodeProof(proof, new(edit.Intent))).Value);
        Assert.Contains(undo.Intent.Expectations, e => e.Target.Field == "identity_history_operation" &&
            e.Expected.MatchesNative(edit.Intent.OperationId.ToString("N")));
        Assert.Throws<InvalidOperationException>(() => edit.CreateInverse(Guid.NewGuid(), Confirm(edit), Guid.NewGuid()));
    }

    [Theory]
    [InlineData("name", "Другое имя", " Старое имя ")]
    [InlineData("unit", "компл.", null)]
    public void CostTabRootTextUsesCompanyOwnershipAndExactCatalogInverse(string field, string input, string? old)
    {
        const string formulas = "{\"qty\":\"=2+3\",\"price\":\"=3*4\"}";
        var owner = Owner() with { CompanyId = 19L };
        var row = R(1, name: " Старое имя ", unit: null, formulas: formulas);
        var original = new SqlEstimateIdentityOriginal(Nonce, owner, [row, R(2, name: input)]);
        Assert.True(SqlEstimateIdentityCommand.SupportsCostTabRootText(original, 1, field));
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.CreateCostTabRootText(original, 1, field, " " + input + " ", Guid.NewGuid(), session);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        var inverse = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.True(command.IsCostTabRootText && inverse.IsCostTabRootText);
        var change = Assert.Single(prepared.Intent.Changes);
        Assert.Equal(V(old), change.Expected);
        Assert.Equal(V(input), change.Desired);
        Assert.Equal(V(old), Assert.Single(inverse.Intent.Changes).Desired);
        Assert.Contains(prepared.Intent.Expectations, x => x.Target.Field == "company_id" && x.Expected.MatchesNative(19L));
        Assert.Contains(prepared.Intent.Expectations, x => x.Target.Field == "formulas" && x.Expected.MatchesNative(formulas));
        Assert.Contains(prepared.Intent.Expectations, x => x.Target.Field == "catalog_item_id" && x.Expected.MatchesNative(71L));
        var delta = new SqlEstimateIdentityCommand.CatalogDelta(71, 72);
        Assert.Equal(delta, command.DecodeProof(command.EncodeProof(new Dictionary<long, SqlEstimateIdentityCommand.CatalogDelta>
            { [1] = delta }), new(command.Intent))[1]);

        var linked = new SqlEstimateIdentityOriginal(Nonce, owner, [row, R(2, parent: 1)]);
        Assert.Throws<SqlWriteDependencyException>(() => SqlEstimateIdentityCommand.CreateCostTabRootText(
            linked, 1, field, input, Guid.NewGuid(), session));
        Assert.False(SqlEstimateIdentityCommand.SupportsCostTabRootText(
            new(Nonce, owner with { Locked = true }, [row]), 1, field));
        Assert.False(SqlEstimateIdentityCommand.SupportsCostTabRootText(
            new(Nonce, owner, [row with { StageSource = 2 }]), 1, field));
        Assert.Throws<ArgumentException>(() => SqlEstimateIdentityCommand.CreateCostTabRootText(
            original, 1, "unit", new string('м', 33), Guid.NewGuid(), session));
    }

    [Theory]
    [InlineData("Монтаж воздуховода","Воздуховод")]
    [InlineData("Воздуховод","Монтаж воздуховода")]
    public void CompanySummaryKindChangeUsesTheIndependentRootProofAndOwnCatalogHistory(string beforeName,string afterName)
    {
        var owner=Owner() with { CompanyId=19L,Form="kp" };
        var row=R(1,name:beforeName,unit:"шт",quantity:5);
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[row]) { EstimateCells=true };
        SqlFinancialGraphOriginal Graph(Row visible)
        {
            var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            void Put(string f,object? v)=>cells[new(SqlWriteEntity.Position,visible.Id,f)]=V(v);
            Put("name",visible.Name.Value); Put("unit",visible.Unit.Value); Put("qty",visible.Quantity.Value);
            Put("system_id",visible.System); Put("parent_id",visible.Parent); Put("stage_src",visible.StageSource);
            Put("out_of_kp",visible.Outside);
            cells[new(SqlWriteEntity.System,visible.System,"contract_id")]=V(owner.ContractId);
            return new(Nonce,owner,new(owner.ContractId,cells)) { IndependentCompanyQuantities=new HashSet<long>{1} };
        }
        var graph=Graph(row);
        Assert.True(SqlServerCostSummary.MatchesSummaryCompanyRenameSource(original,graph,1,11,beforeName,"шт"));
        Assert.False(SqlServerCostSummary.MatchesSummaryCompanyRenameSource(original,graph with { IndependentCompanyQuantities=null },1,11,beforeName,"шт"));
        Assert.False(SqlServerCostSummary.MatchesSummaryCompanyRenameSource(original,Graph(row with { Quantity=V(5.00000001d) }),1,11,beforeName,"шт"));
        Assert.False(SqlServerCostSummary.MatchesSummaryCompanyRenameSource(original,graph with { Identity=owner with { CompanyId=27 } },1,11,beforeName,"шт"));
        var session=Guid.NewGuid();
        var command=SqlEstimateIdentityCommand.CreateCostTabRootText(original,1,"name",afterName,Guid.NewGuid(),session);
        Assert.True(command.RequiresCompanyCostTabLeaf);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="cost_tab_company_independent_leaf" && e.Expected.MatchesNative(true));
        Assert.Single(command.Intent.Changes);
        var wasWork=EstimateStatistics.IsWorkName(beforeName);
        var isWork=EstimateStatistics.IsWorkName(afterName);
        var shown=new CostSummaryRow(1,11,beforeName,"шт",5m,"",10m,wasWork?1.00m:1.01m,0m,0m,
            false,false,false,false,2m,0.201m,0m,0m,false,2m,false,wasWork)
            { ProcurementIdentityKnown=true };
        var data=new CostSummaryData([], [shown], [], [], 0m) {
            Origin=new((int)owner.ContractId,"qa","pilot","",true),
            DocumentTotals=new((int)owner.ContractId,"kp",owner.Form,0m,1.01m,0m,1.01m,1.01m,0m,1),
            RoundClientRows=true };
        var preview=SqlServerCostSummary.PreparedSummaryTextRows(data,command.Intent.Changes,command,company:graph);
        Assert.Equal(shown with { Name=afterName,Work=isWork,MSell=isWork?1.00m:1.01m },Assert.Single(preview!).Value);
        // Where both labels share a rounding rule, keep the already prepared native money.
        var oldNative=shown with { MSell=1.02m };
        var samePolicy=data with { Rows=[oldNative],RoundClientRows=false };
        Assert.Equal(oldNative with { Name=afterName,Work=isWork },Assert.Single(
            SqlServerCostSummary.PreparedSummaryTextRows(samePolicy,command.Intent.Changes,command,company:graph)!).Value);
        Assert.Null(SqlServerCostSummary.PreparedSummaryTextRows(data,command.Intent.Changes,command));
        Assert.Null(SqlServerCostSummary.PreparedSummaryTextRows(data with { Rows=[shown with { NativeProcurementId=25 }] },
            command.Intent.Changes,command,company:graph));
        var after=row with { Name=V(afterName),Catalog=V(72L) };
        var observed=new SqlEstimateIdentityOriginal(Nonce,owner,[after]) { EstimateCells=true };
        var receipt=Confirm(command);
        var proof=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{1,new(71,72)}});
        Assert.True(command.MatchesRootTextReceipt(receipt.Receipt!,observed,proof,false,Graph(after)));
        Assert.False(command.MatchesRootTextReceipt(receipt.Receipt!,observed,proof,false));
        Assert.False(command.MatchesRootTextReceipt(receipt.Receipt!,observed,proof,false,Graph(after) with { IndependentCompanyQuantities=null }));
        Assert.False(command.MatchesRootTextReceipt(receipt.Receipt!,observed,proof,true,Graph(after)));
        var undo=command.CreateInverse(session,receipt,Guid.NewGuid());
        Assert.True(undo.RequiresCompanyCostTabLeaf);
        Assert.Equal(V(beforeName),Assert.Single(undo.Intent.Changes).Desired);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="cost_tab_company_independent_leaf" && e.Expected.MatchesNative(true));
    }

    [Fact]
    public void RootManualAreaAffectsOnlyTheOverrideAndUndoUsesCurrentQuantityForDisplay()
    {
        var original = Original(R(1, quantity: 5, manual: null, formulas: "{\"qty\":\"=2+3\",\"price\":\"=7*2\"}"));
        var session = Guid.NewGuid();
        var edit = SqlEstimateIdentityCommand.Create(original, "area_manual", [1], "=1/4", Guid.NewGuid(), session);
        var undo = edit.CreateInverse(session, Confirm(edit), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        foreach (var step in new[] { edit, undo, redo })
        {
            Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position, 1, "area_manual"), Assert.Single(step.Intent.Changes).Target);
            Assert.DoesNotContain(step.Intent.Expectations, e => e.Target.Field is "qty" or "formula_qty" or "price" or "purchase_price");
        }
        var written = Assert.Single(edit.Intent.Changes);
        var reverted = Assert.Single(undo.Intent.Changes);
        Assert.Null(written.Expected.Value);
        Assert.Equal(0.25d, written.Desired.Value);
        Assert.Equal(written.Desired, reverted.Expected);
        Assert.Null(reverted.Desired.Value);
        Assert.Equal(edit.Intent.Changes, redo.Intent.Changes);
        string Total(decimal quantity, SqlWriteValue manual) => AreaCellPresentation.For("Воздуховод 200x100", "м",
            quantity, manual.Value as double?, false).Total;
        Assert.Equal("1,25", Total(5, written.Desired));
        // A colleague changed quantity to 10. Our inverse returns to automatic area, not to the old quantity.
        Assert.Equal("6", Total(10, reverted.Desired));
        Assert.Equal("2,5", Total(10, Assert.Single(redo.Intent.Changes).Desired));
    }

    [Theory]
    [InlineData("qty", "=2+1", 1.5d)]
    [InlineData("area_manual", "0.5", 3.25d)]
    public void TwoChildAreaChangeAndOwnInversePreserveSiblingInputs(string field, string input, double total)
    {
        var original = Original(R(1, "Сводная", "м²", quantity: 2, extra: "{\"m2\":true}"),
            R(2, parent: 1, quantity: 5, manual: 0.25), R(3, parent: 1, quantity: 2, manual: 0.375));
        var session = Guid.NewGuid();
        var forward = SqlEstimateIdentityCommand.Create(original, field, [2], input, Guid.NewGuid(), session);
        var undo = forward.CreateInverse(session, Confirm(forward), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(total, Change(forward, 1, "qty").Desired.Value);
        Assert.Equal(Change(forward, 1, "qty").Expected, Change(undo, 1, "qty").Desired);
        Assert.Equal(Change(forward, 2, field).Expected, Change(undo, 2, field).Desired);
        Assert.Equal(forward.Intent.Changes, redo.Intent.Changes);
        foreach (var step in new[] { forward, undo, redo })
        {
            Assert.Contains(step.Intent.Expectations, e => e.Target.Id == 3 && e.Target.Field == "qty" && e.Expected.MatchesNative(2d));
            Assert.Contains(step.Intent.Expectations, e => e.Target.Id == 3 && e.Target.Field == "area_manual" && e.Expected.MatchesNative(0.375d));
            Assert.DoesNotContain(step.Intent.Changes, c => c.Target.Id == 3 || c.Target.Field is "price" or "purchase_price" or "note");
        }
    }

    [Theory]
    [MemberData(nameof(PartialGroupContractMoneyTests.Terms),MemberType=typeof(PartialGroupContractMoneyTests))]
    public void MaterialsAreaFamilyUsesNativeQuantityCommandAndCanonicalParentMoney(string mode,bool roundRows,bool vatTop)
    {
        var owner=Owner();
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[
            R(1,"Сводная","м²",quantity:2,extra:"{\"m2\":true}"),
            R(2,parent:1,quantity:5,manual:.25,formulas:"{\"qty\":\"=2+3\",\"price\":\"=7*2\"}"),
            R(3,parent:1,quantity:2,manual:.375),R(4,"Клапан","шт",quantity:4)]){EstimateCells=true};
        using var settings=new System.Data.DataTable();
        settings.Columns.Add("key");settings.Columns.Add("rules");
        settings.Rows.Add(owner.Form,System.Text.Json.JsonSerializer.Serialize(new{round_rows=roundRows,vat_top=vatTop}));
        using var reader=settings.CreateDataReader();var rules=TagRules.Read(reader);
        var terms=new TotalsContract(12,"kp",owner.Form,22m,mode,19.125m,7.5m,2.125m,.335m,3.5m);
        TotalsSystem[] systems=[new(11,7.125m)];
        EstimateRow Build(Row n,decimal price,decimal? plan)=>new(RowKind.Position,n.Parent is null?0:1,(int)n.Id,(int)n.Id,n.Parent.HasValue,
            n.Id.ToString(),(string)n.Name.Value!,(string)n.Unit.Value!,Convert.ToDecimal(n.Quantity.Value),price,
            Money.Amount(Convert.ToDecimal(n.Quantity.Value),price),plan,false,"")
        {SystemId=11,ParentPositionId=(int?)n.Parent,IsAreaSummary=SqlEstimateIdentityOriginal.Summary(n),
            AreaManual=n.Manual.Value as double?,Formulas=n.Formulas.Value as string??"",WorkPrice=.125m};
        var rows=original.Rows.Values.Select(n=>Build(n,n.Id==1?10.005m:n.Id==4?2.675m:0m,n.Id==2?null:1.25m)).ToArray();
        ContractTotals Total(IEnumerable<EstimateRow> candidateRows)=>Totals.CalculateOne(rules,terms,systems,candidateRows.Select(r=>
            new TotalsPosition(11,r.Qty,r.Price,r.WorkPrice!.Value,r.OutOfKp,r.IsSub)).ToArray(),rows.Length);
        var totals=Total(rows);
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","П1","",0,0,0,null,false,""){SystemId=11};
        var basis=new EstimateDocument(12,"","","","",owner.Form,22m,vatTop,false,"",1,rows.Length,
            [header,..rows],rows,totals){RoundRows=roundRows,RowRounding=rules.RowRounding(owner.Form),
            SmrMode=mode,SmrPercent=terms.SmrPercent,Statistics=EstimateReader.Statistics(totals)};
        var physical=rows.Select(r=>new CostMaterialsPosition(r.Id,11,r.ParentPositionId,r.Name,r.Unit,r.Qty,r.Price,
            r.PurchasePrice,r.Id==3?0m:null,r.Id==3?"Поставщик":"","", "пометка",false)
            {IsAreaSummary=r.IsAreaSummary,NativeProcurementId=r.Id==3?88L:null}).ToArray();
        var materials=new CostMaterialsData([],physical,terms.Transport,null,false);
        Assert.True(SqlEstimateIdentityCommand.SupportsMaterialAreaQuantity(original,physical[1],physical[0]));
        var session=Guid.NewGuid();
        var command=SqlEstimateIdentityCommand.Create(original,"qty",[2],"=2+1",Guid.NewGuid(),session);
        Assert.Equal(V(1.5d),Change(command,1,"qty").Desired);
        Assert.Equal(V(3d),Change(command,2,"qty").Desired);
        var projection=Assert.IsType<SqlEstimateIdentityCommand.MaterialAreaPreview>(command.PreviewMaterialAreaQuantity(basis,materials,default));
        var after=projection.Image;
        Assert.Same(command,projection.Command);Assert.Same(basis,projection.Basis);Assert.Same(materials,projection.Materials);
        Assert.Equal(1.5m,after.PositionsInOrder[0].Qty);
        Assert.Equal(3m,after.PositionsInOrder[1].Qty);
        Assert.Equal(15.01m,after.PositionsInOrder[0].Amount);
        Assert.Same(rows[2],after.PositionsInOrder[2]);Assert.Same(rows[3],after.PositionsInOrder[3]);
        Assert.Equal(Total([rows[0] with{Qty=1.5m},rows[1] with{Qty=3m},rows[2],rows[3]]),after.Totals);
        Assert.NotEqual(totals.Total,after.Totals.Total);
        Assert.Null(command.PreviewMaterialAreaQuantity(basis,materials with{Positions=[physical[0],physical[1],physical[3]]},default));
        Assert.Null(command.PreviewMaterialAreaQuantity(basis,materials with{Positions=[physical[0],physical[1],physical[2] with{Qty=3m},physical[3]]},default));
        var altered=rows[2] with{AreaManual=Math.BitIncrement(.375d)};
        Assert.Null(command.PreviewMaterialAreaQuantity(basis with{PositionsInOrder=[rows[0],rows[1],altered,rows[3]],
            Rows=[header,rows[0],rows[1],altered,rows[3]]},materials,default));
        Assert.Null(command.PreviewMaterialAreaQuantity(basis with{Locked=true},materials,default));
        var undo=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.Equal(V(2d),Change(undo,1,"qty").Desired);
        Assert.Equal(V(5d),Change(undo,2,"qty").Desired);
        Assert.Equal(Change(command,2,"formula_qty").Expected,Change(undo,2,"formula_qty").Desired);
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Id==3 || c.Target.Field is "price" or "purchase_price");
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),Confirm(command),Guid.NewGuid()));
    }

    [Theory]
    [InlineData("name", "Воздуховод 400x100", 5d)]
    [InlineData("unit", "шт", 0d)]
    [InlineData("area_manual", "0.25", 1.25d)]
    [InlineData("qty", "=2+1", 1.8d)]
    public void ChildEditUsesExistingAreaCalculationAndOwnHistory(string field, string input, double summary)
    {
        var source = Original(R(1, "Сводная", "м²", quantity: 3, extra: "{\"m2\":true}"), R(2, parent: 1));
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.Create(source, field, [2], input, Guid.NewGuid(), session);
        Assert.Equal(summary, Change(command, 1, "qty").Desired.Value);
        Assert.DoesNotContain(command.Intent.Changes, c => c.Target.Field is "price" or "purchase_price" or "note");
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(3d, Change(undo, 1, "qty").Desired.Value);
        Assert.Equal(command.Intent.Changes, redo.Intent.Changes);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Confirm(command), Guid.NewGuid()));
        foreach (var step in new[] { command, undo, redo })
        {
            var prepared = SqlWriteExecutor.Prepare(step.Intent, step);
            Assert.Equal(Nonce, prepared.FixtureNonce);
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, 1, SqlWriteScopeRole.Field, "qty"), SqlWriteLockMode.Exclusive),
                prepared.DomainScope.Requests);
            Assert.Throws<InvalidOperationException>(() => step.Apply(null!, null!, step.Intent));
        }
        var correctKind = field is "qty" or "area_manual" ? SqlPurchasePriceKeyCommand.FixtureKind : SqlSchema32NoteCommand.CommandKind;
        var wrongKind = correctKind == SqlPurchasePriceKeyCommand.FixtureKind ? SqlSchema32NoteCommand.CommandKind : SqlPurchasePriceKeyCommand.FixtureKind;
        Assert.Equal(correctKind, command.Kind);
        Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.RequireFixtureNonce(wrongKind, command));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("unit")]
    [InlineData("area_manual")]
    public void NoOpRetainsNativeNullAndAddsNoBusinessHistory(string field)
    {
        var original = Original(R(1, null, null, catalog: null));
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.Create(original, field, [1], " ", Guid.NewGuid(), session);
        var change = Assert.Single(command.Intent.Changes);
        Assert.Null(change.Expected.Value); Assert.Null(change.Desired.Value);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(session, Confirm(command), Guid.NewGuid()));
    }

    [Theory]
    [InlineData("kp", false)]
    [InlineData("main", false)]
    [InlineData("dop", false)]
    [InlineData("kp", true)]
    [InlineData("main", true)]
    [InlineData("dop", true)]
    public void SameIdentityCoreUsesExactLegalAndPhysicalStageOwner(string kind, bool stage)
    {
        var owner = Owner(kind, stage);
        var original = new SqlEstimateIdentityOriginal(Nonce, owner, [R(1), R(2, parent: 1)]);
        foreach (var field in new[] { "name", "unit", "qty", "area_manual" })
        {
            var command = SqlEstimateIdentityCommand.Create(original, field, [2], field == "name" ? "Деталь" : "1", Guid.NewGuid(), Guid.NewGuid());
            Assert.Equal(owner.ProtocolEpoch, command.Intent.ProtocolEpoch);
            Assert.Contains(owner.Dependencies().First(), command.Intent.Expectations);
            Assert.DoesNotContain(command.Intent.Expectations, e => e.Target.Field == "meta.rev");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(55L)]
    public void MaterialsAndEstimateGroupRenameOwnTheSamePhysicalRows(long? company)
    {
        var owner=Owner() with {Form="kp",CompanyId=company};
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,
            [R(1,"Клапан","шт"),R(2,"КЛАПАН","шт",system:12),R(3,"Новое","шт"),R(4,"Клапан","м")]){EstimateCells=true};
        var key=EstimateGroups.Key("Клапан","шт");
        Assert.True(original.SupportsGroupLabel(key,[2,1],"name"));
        Assert.False(original.SupportsGroupLabel(key,[1],"name"));
        Assert.False(original.SupportsGroupLabel(key,[1,1],"name"));
        Assert.False(original.SupportsGroupLabel(key,[1,4],"name"));
        Assert.False(original.SupportsGroupLabel(key,[1,2],"qty"));
        Assert.False(new SqlEstimateIdentityOriginal(Nonce,owner with {Locked=true},original.Rows.Values)
            .SupportsGroupLabel(key,[1,2],"name"));
        var session=Guid.NewGuid();
        var command=SqlEstimateIdentityCommand.Create(original,"name",[2,1],"Новое",Guid.NewGuid(),session,key);
        Assert.NotNull(command.Intent.AtomicGroupId);
        Assert.Equal(new long[]{1,2},command.Intent.Changes.Select(c=>c.Target.Id));
        var inverse=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.Equal(new[]{"Клапан","КЛАПАН"},inverse.Intent.Changes.Select(c=>c.Desired.Value as string));
    }

    [Fact]
    public void GroupRateNoEffectRequiresExactNativePriceAndFormulaIncludingPendingEdits()
    {
        bool Same(string input,string? previous=null,string? formula=null) =>
            SqlPositionNumericPolicy.Unchanged(SqlPositionNumericField.SalePrice,V(123d),V(formula),input,previous);
        Assert.True(Same("123,00"));
        Assert.False(Same("=120+3"));
        Assert.False(Same("123",formula:"=120+3"));
        Assert.False(Same("123","213"));
        Assert.True(Same("213,00","213"));
        Assert.False(Same("213","=210+3"));
        Assert.False(Same("bad"));
    }

    [Fact]
    public void IdentityGroupsOwnExactlyFormerMembersAndNeverDestinationPeers()
    {
        var original = Original(R(1), R(2), R(3, "Другой"));
        var key = EstimateGroups.Key("Воздуховод 200x100", "м");
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.Create(original, "name", [2, 1], "Другой", Guid.NewGuid(), session, key);
        Assert.Equal(new long[] { 1, 2 }, command.Intent.Changes.Select(c => c.Target.Id));
        var inverse = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.Equal(new long[] { 1, 2 }, inverse.Intent.Changes.Select(c => c.Target.Id));
        Assert.Throws<SqlWriteDependencyException>(() => SqlEstimateIdentityCommand.Create(original, "name", [1], "x", Guid.NewGuid(), session, key));
        Assert.Throws<SqlWriteDependencyException>(() => SqlEstimateIdentityCommand.Create(original, "name", [1, 3], "x", Guid.NewGuid(), session, key));
        Assert.Throws<SqlWriteDependencyException>(() => SqlEstimateIdentityCommand.Create(original, "name", [1, 1], "x", Guid.NewGuid(), session, key));
    }

    [Theory]
    [InlineData("name", "Короб")]
    [InlineData("unit", "шт")]
    public void SummaryGroupTextUsesActualSummaryKeyAndOnlyItsFrozenPhysicalMembers(string field,string input)
    {
        var owner=Owner() with { Form="kp" };
        var a=R(1,"Елка","м²",catalog:71,formulas:"{\"qty\":\"=2+3\"}");
        var b=R(2," елка "," М² ",catalog:72,system:12);
        var c=R(3,"Ёлка","м2",catalog:73); // KP key same, Summary key different
        var d=R(4,"Короб","м²",catalog:74); // destination group peer
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[a,b,c,d]);
        CostSummaryRow Display(Row row) => new(row.Id,row.System,(string)row.Name.Value!, (string)row.Unit.Value!,5m,"Завод",
            15m,20m,8m,10m,false,false,true,true,3m,4m,2m,2m,false,3m,false,false)
            { ProcurementIdentityKnown=true,NativeProcurementId=100+row.Id };
        var data=new CostSummaryData([], [Display(a),Display(b),Display(c),Display(d)], [],[],0m)
            { Origin=new(checked((int)owner.ContractId),"server","fixture","fixture",false) };
        var session=Guid.NewGuid();
        SqlEstimateIdentityCommand Make(SqlEstimateIdentityOriginal source,CostSummaryData shown,long[] ids,string proposed) =>
            SqlEstimateIdentityCommand.CreateSummaryGroupText(source,shown,ids,"Елка","м²",field,proposed,Guid.NewGuid(),session);
        var estimateKey=EstimateGroups.Key("Елка","м²");
        Assert.Equal(new long[] {1,2,3},original.Group(estimateKey));
        Assert.True(original.MatchesEstimateGroup(estimateKey,[1,2,3]));
        Assert.True(original.MatchesEstimateGroup(estimateKey,[3,1,2]));
        Assert.False(original.MatchesEstimateGroup(estimateKey,[1,1,3]));
        Assert.False(original.MatchesEstimateGroup(estimateKey,[1,2]));
        var command=Make(original,data,[2,1],input);
        Assert.True(command.IsSummaryGroupText);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.NotNull(command.Intent.AtomicGroupId);
        Assert.Equal(new long[] {1,2},command.Intent.Changes.Select(change=>change.Target.Id));
        Assert.All(command.Intent.Changes,change=>Assert.Equal(field,change.Target.Field));
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Membership),
            SqlWriteLockMode.Exclusive),prepared.DomainScope.Requests);
        foreach(var root in new[]{a,b})
        {
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Id==root.Id && e.Target.Field=="catalog_item_id" && e.Expected.Equals(root.Catalog));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Id==root.Id && e.Target.Field=="formulas" && e.Expected.Equals(root.Formulas));
        }
        var projected=SqlServerCostSummary.PreparedSummaryTextRows(data,command.Intent.Changes,command)!;
        Assert.Equal(new long[] {1,2},projected.Keys.Order());
        foreach(var row in data.Rows.Take(2)) Assert.Equal(field=="name" ? row with {Name=input} : row with {Unit=input},projected[row.Id]);
        Assert.Null(SqlServerCostSummary.PreparedSummaryTextRows(data with {Rows=[data.Rows[0],data.Rows[2],data.Rows[3]]},command.Intent.Changes,command));
        var proof=new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[1]=new(71,81),[2]=new(72,82)};
        var payload=command.EncodeProof(proof);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            { GeneratedIdentity=payload };
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        _=SqlWriteExecutor.Prepare(inverse.Intent,inverse);
        Assert.True(inverse.IsSummaryGroupText);
        Assert.Equal(new long[]{1,2},inverse.Intent.Changes.Select(x=>x.Target.Id));
        Assert.Equal(proof.OrderBy(p=>p.Key),inverse.DecodeProof(payload,new(command.Intent)).OrderBy(p=>p.Key));
        Assert.Equal(command.Intent.Changes,inverse.CreateInverse(session,Confirm(inverse),Guid.NewGuid()).Intent.Changes);
        Assert.Throws<SqlWriteDependencyException>(()=>Make(original,data,[1],input));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(original,data,[1,3],input));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(original,data,[1,1],input));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(new(Nonce,owner,[a,b,c,d,R(5,"Елка","м²")]),data,[1,2],input));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(new(Nonce,owner,[a,b,c,d,R(5,parent:1)]),data,[1,2],input));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(new(Nonce,owner,[a,b with {StageSource=20},c,d]),data,[1,2],input));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(original,data with {Rows=[data.Rows[0] with {Fact=true,FactPrice=0m},..data.Rows.Skip(1)]},[1,2],input));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(new(Nonce,owner with {Locked=true},[a,b,c,d]),data,[1,2],input));
        if(field=="name") Assert.Throws<SqlWriteDependencyException>(()=>Make(original,data,[1,2],"Монтаж"));
    }

    [Theory]
    [InlineData("",null)]
    [InlineData("kp",null)]
    [InlineData("kp",55L)]
    public void SummaryGroupRequiresExactFactAndComponentCohorts(string form,long? company)
    {
        var owner=Owner() with {Form=form,CompanyId=company};
        var first=R(1,"Материал","шт");var second=R(2,"Материал","шт",system:12);
        var component=R(3,parent:1);var peer=R(4,"Другое","шт");
        var native=new SqlEstimateIdentityOriginal(Nonce,owner,[first,second,component,peer]);
        var a=new CostSummaryRow(1,11,"Материал","шт",5m,"Завод",35m,20m,8m,10m,false,false,true,true,
            6m,4m,2m,2m,true,3m,true,false,FactPrice:6m)
            {ProcurementIdentityKnown=true,NativeProcurementId=101,ComponentCost=5m};
        var b=a with {Id=2,SystemId=12,FactPrice=0m,UCost=0m,Kids=false,ComponentCost=0m,NativeProcurementId=102,MCost=0m};
        var data=new CostSummaryData([], [a,b], [], [], 0m) {
            Origin=new((int)owner.ContractId,"qa","pilot","",true),
            DocumentTotals=new((int)owner.ContractId,"kp",owner.Form,0m,1.01m,0m,1.01m,1.01m,0m,1),
            PlanComponents=[new(3,1,11,103,true)] };
        bool Allows(SqlEstimateIdentityOriginal original,CostSummaryData shown,string field="name",long[]? ids=null) =>
            SqlEstimateIdentityCommand.SupportsSummaryGroupText(original,shown,ids??[1,2],a.Name,a.Unit,field);
        Assert.True(Allows(native,data));
        Assert.True(Allows(native,data,"unit"));
        Assert.True(SqlEstimateIdentityCommand.RequiresSummaryGroupNativeProof(native,data,[1,2],"name","Другое"));
        Assert.True(SqlEstimateIdentityCommand.RequiresSummaryGroupNativeProof(native,data,[1,2],"unit","м"));
        Assert.True(SqlEstimateIdentityCommand.RequiresSummaryGroupNativeProof(native,data,[1,2],"name","Монтаж"));
        // A visible group cannot manufacture the durable family proof in the UI.
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateSummaryGroupText(native,data,[1,2],a.Name,a.Unit,
            "unit","м",Guid.NewGuid(),Guid.NewGuid()));
        Assert.False(Allows(native,data,ids:[1]));
        Assert.False(Allows(native,data,ids:[1,4]));
        Assert.False(Allows(native,data with {PlanComponents=[]}));
        Assert.False(Allows(native,data with {PlanComponents=[new(3,2,11,103,true)]}));
        Assert.False(Allows(native,data with {Rows=[a,b with {FactPrice=null}]}));
        Assert.False(Allows(native,data with {Rows=[a,b with {Kids=true}]}));
        Assert.False(Allows(native,data with {Rows=[a,b with {ComponentCost=5m}]}));
        Assert.False(Allows(native,data with {Rows=[a,b with {NativeProcurementId=null}]}));
        Assert.False(Allows(new(Nonce,owner,[first,second,component with {StageSource=20},peer]),data));
        Assert.False(Allows(new(Nonce,owner with {Locked=true},[first,second,component,peer]),data));
    }

    [Fact]
    public void SummaryGroupPhysicalStageUsesExactOriginalSourceRowsAndSections()
    {
        var owner=Owner(stage:true) with {Form="kp"};
        var a=R(1) with {StageSource=101,SourceOwner=owner.StageOf};
        var b=R(2) with {StageSource=102,SourceOwner=owner.StageOf};
        var native=new SqlEstimateIdentityOriginal(Nonce,owner,[a,b]);
        var row=new CostSummaryRow(1,11,(string)a.Name.Value!,(string)a.Unit.Value!,5m,"",15m,20m,8m,10m,false,false,true,true,
            3m,4m,2m,2m,false,3m,false,false){ProcurementIdentityKnown=true};
        var data=new CostSummaryData([], [row,row with {Id=2}],[],[],0m) {Origin=new((int)owner.ContractId,"qa","fixture","",true)};
        Assert.True(SqlEstimateIdentityCommand.SupportsSummaryGroupText(native,data,[1,2],row.Name,row.Unit,"unit"));
        Assert.True(SqlEstimateIdentityCommand.RequiresSummaryGroupNativeProof(native,data,[1,2],"unit","шт"));
        Assert.False(SqlEstimateIdentityCommand.SupportsSummaryGroupText(new(Nonce,owner,[a,b with {SourceOwner=999}]),data,[1,2],row.Name,row.Unit,"unit"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateSummaryGroupText(native,data,[1,2],row.Name,row.Unit,"unit","шт",Guid.NewGuid(),Guid.NewGuid()));
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Position,1,"stage_src")]=V(101L),[new(SqlWriteEntity.Position,2,"stage_src")]=V(102L),
            [new(SqlWriteEntity.System,11,"stage_sys_src")]=V(91L)
        };
        var graph=new SqlLinkedFinancialGraph.Snapshot(owner.ContractId,cells);
        var links=new[]{new SqlEstimateIdentityCommand.SummaryGroupStageLine(1,101,true,owner.StageOf!.Value,91,null,91),
            new SqlEstimateIdentityCommand.SummaryGroupStageLine(2,102,true,owner.StageOf!.Value,91,null,91)};
        var ids=new HashSet<long>{1,2};
        Assert.True(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(native,graph,ids,links));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(native,graph,ids,[links[0]]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(native,graph,ids,[links[0],links[1] with {Peer=101}]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(native,graph,ids,[links[0],links[1] with {PeerOwner=999}]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(native,graph,ids,[links[0],links[1] with {OwnSourceSystem=90}]));
    }

    [Fact]
    public void SummaryGroupIncomingStageCopiesMustKeepTheirExactNativeEdges()
    {
        var original=Original(R(1),R(2));var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Position,71,"stage_src")]=V(1L),[new(SqlWriteEntity.Position,71,"system_id")]=V(81L),
            [new(SqlWriteEntity.System,81,"contract_id")]=V(91L),[new(SqlWriteEntity.System,81,"stage_sys_src")]=V(11L),
            [new(SqlWriteEntity.Contract,91,"stage_of")]=V(original.Owner.ContractId)
        };
        var graph=new SqlLinkedFinancialGraph.Snapshot(original.Owner.ContractId,cells);var ids=new HashSet<long>{1,2};
        var link=new SqlEstimateIdentityCommand.SummaryGroupStageLine(1,71,false,91,81,11,null);
        Assert.True(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(original,graph,ids,[link]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(original,graph,ids,[]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(original,graph,ids,[link with {PeerSourceSystem=12}]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupStageGraph(original,graph,ids,[link with {PeerOwner=999}]));
        using var probe=new Microsoft.Data.SqlClient.SqlCommand();
        SqlEstimateIdentityCommand.BindCostTabLeafReferenceProbe(probe,[1,2],true,12,retainStageLinks:true);
        Assert.Contains("l.stage_src AS selected,l.id AS peer",probe.CommandText);
        Assert.Contains("ownSystem.stage_sys_src",probe.CommandText);
        Assert.Contains("p.*",probe.CommandText);
        Assert.Contains("c.stage_of,c.stage_rest,c.locked",probe.CommandText);
        Assert.Contains("a.contract_id=@draftOwner AND a.signed=0",probe.CommandText);
    }

    [Fact]
    public void SummaryGroupDraftActProofKeepsOnlyExactUnsignedOwnNativeEdges()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Put(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        Put(SqlWriteEntity.ActLine,41,"position_id",1L);Put(SqlWriteEntity.ActLine,41,"act_id",51L);
        Put(SqlWriteEntity.ActLine,41,"qty",2d);Put(SqlWriteEntity.ActLine,41,"price",7d);Put(SqlWriteEntity.ActLine,41,"work_price",null);
        Put(SqlWriteEntity.Act,51,"contract_id",12L);Put(SqlWriteEntity.Act,51,"signed",false);
        var line=new SqlEstimateIdentityCommand.SummaryGroupDraftLine(41,1,51,V(2d),V(7d),V(null));
        Assert.True(SqlEstimateIdentityCommand.MatchesSummaryGroupDraftGraph(new(12,cells),new HashSet<long>{1,2},[line]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupDraftGraph(new(12,cells),new HashSet<long>{1,2},[]));
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupDraftGraph(new(12,cells),new HashSet<long>{1,2},[line with {Qty=V(3d)}]));
        Put(SqlWriteEntity.Act,51,"signed",true);
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupDraftGraph(new(12,cells),new HashSet<long>{1,2},[line]));
        Put(SqlWriteEntity.Act,51,"signed",false);Put(SqlWriteEntity.Act,51,"contract_id",91L);
        Assert.False(SqlEstimateIdentityCommand.MatchesSummaryGroupDraftGraph(new(12,cells),new HashSet<long>{1,2},[line]));
        using var probe=new Microsoft.Data.SqlClient.SqlCommand();
        SqlEstimateIdentityCommand.BindCostTabLeafReferenceProbe(probe,[1,2],true,12);
        Assert.Contains("a.contract_id=@draftOwner AND a.signed=0",probe.CommandText);
        Assert.Contains("l.qty_formula",probe.CommandText);
        Assert.Contains("dbo.procurement WITH(HOLDLOCK)",probe.CommandText);
        Assert.Contains("stage_src IN (@id0,@id1)",probe.CommandText);
    }

    [Fact]
    public void SummaryGroupTextUsesSharedTypedWriterAndExactEditorRecoveryBeforeQueueAdmission()
    {
        var ui=AppResourceSource.ReadSource("EstimateView.CostTabIdentity.cs");
        var group=ui[ui.IndexOf("private SqlEstimateIdentityOriginal? SummaryGroupIdentity",StringComparison.Ordinal)..
            ui.IndexOf("// Linked company text",StringComparison.Ordinal)];
        Assert.DoesNotContain("!ScopedSummaryUnfiltered",group);
        Assert.Contains("SupportsSummaryGroupText(native,_costSummaryData,row.MemberIds,row.Name,row.Unit,field,",group);
        Assert.Contains("groupSource?.Display,groupSource is null?null:row.MemberIds",group);
        Assert.Contains("cursor.Version != owner.Version",group);
        Assert.Contains("SqlEstimateIdentityCommand.CreateSummaryGroupText(original",ui);
        Assert.Contains("ownerBeforeAdmission: () => Current() && ScopedIdentityHandoffReady()",ui);
        Assert.Contains("_cellRecovery.Begin(ids, field, input, name)",ui);
        Assert.Contains("if (row is SummaryRow) preview = WithSummaryText(preview, prepared);",ui);
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("groupMembers:edit.MemberIds,groupData:edit.Data",summary);
        Assert.Contains("ReferenceEquals(identity, SummaryGroupIdentity(row,edit.Field))",summary);
        Assert.Contains("var groupIdentity = _summaryMode==\"same\" && costTabIdentity is not null && identityTextField is not null",summary);
        Assert.Contains("var groupRate = IsScopedSummaryGroupRate(column) && (SummaryGroupKey(row,_summaryMode) is not null || _scopedCellBurst?.SummaryGroupLane is not null)",summary);
        Assert.Contains("|| groupIdentity || groupRate || filteredCompanyWork ? _summaryTransportFilterVersion : null",summary);
        Assert.Contains("edit.TransportFilterVersion is null || edit.TransportFilterVersion == _summaryTransportFilterVersion",summary);
        Assert.Contains("edit.MemberIds.AsSpan().SequenceEqual(row.MemberIds)",summary);
        Assert.Contains("edit.Selector == SummaryEditSelector.Capture(row)",summary);
        Assert.Contains("GroupIdentitySort = groupIdentity ? _summarySort : null",summary);
        Assert.Contains("edit.GroupIdentitySort is null || edit.GroupIdentitySort == _summarySort",summary);
        Assert.Contains("edit.GroupIdentitySort is null || ReferenceEquals(edit.CostTabIdentity, SummaryCostTabIdentity(edit.Row, edit.Field))",summary);
        Assert.Contains("if (row.IsMerged) return SummaryGroupIdentity(row,field);",ui);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("RequireGroup(conn, tx, terminal: false)",sql);
        Assert.Contains("RequireGroup(conn, tx, terminal: true)",sql);
        Assert.Contains("RequireSummaryGroupProof(conn,tx,token,writing)",sql);
        Assert.Contains("SqlEstimateIdentityCommand.PrepareSummaryGroupTextAsync(connection,original,groupData,ids",ui);
        var family=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.SummaryGroup.cs");
        Assert.Contains("ReadExcelReplacementFamily(conn,tx,original.Owner,children,ct,pin:false",family);
        Assert.Contains("command.RequireSummaryGroupProof(conn,tx,ct,writing:false,capturedHere:families)",family);
        Assert.Contains("!writing && ReferenceEquals(capturedHere,summaryGroupFamilies)",family);
        Assert.Contains("tx.IsolationLevel==System.Data.IsolationLevel.Snapshot",family);
        var rootGuard=family.IndexOf("SqlFinancialGraphCommand.RequireIndependentCompanyRow(",StringComparison.Ordinal);
        var skip=family.IndexOf("if(alreadyRead)continue;",StringComparison.Ordinal);
        var reread=family.IndexOf("if(ReadExcelReplacementFamily(conn,tx,original.Owner,family.Children,token,pin:writing",StringComparison.Ordinal);
        Assert.True(rootGuard>=0 && skip>rootGuard && reread>skip);
        Assert.DoesNotContain("capturedHere:",sql);
        Assert.Contains("knownChildren:family.Children.Select(c=>c.Id).ToArray()",family);
        Assert.Contains("retainedRootFact:family.RetainedRootFact)!=family.Digest",family);
        Assert.Contains("SqlServerCostSummary.PreviewCell(data,selected,\"name\"",family);
        var identity=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("summaryGroupFamilies:summaryGroupFamilies,summaryGroupDraft:summaryGroupDraft,companyAbsentProcurement:RequiresCompanyAbsentProcurement,linkedRetainedLabel:linkedRetainedLabel,linkedExistingKeyLabel:linkedExistingKeyLabel,linkedNewKeyLabel:NewKeyInverseWitness(result));",identity);
        Assert.Contains("RequireCostTabLeafReferences(conn, tx, writing, token)",sql);
        Assert.Contains("parent_id IN ({ids})",sql);
        Assert.Contains("stage_src IN ({ids})",sql);
        Assert.Contains("position_id IN ({ids})",sql);
    }

    [Theory]
    [InlineData("{\"m2\":1}")]
    [InlineData("{\"m2_sys\":15,\"m2_order\":1}")]
    [InlineData("{\"m2_order\":1}")]
    [InlineData("not-json")]
    public void SummaryGroupCannotTreatCollapsedAreaOrUnprovedMetadataAsAnOrdinaryRoot(string extra)
    {
        var owner=Owner() with {Form="kp"}; var original=new SqlEstimateIdentityOriginal(Nonce,owner,[R(1,extra:extra),R(2)]);
        var a=new CostSummaryRow(1,11,"Воздуховод 200x100","м",5m,"",15m,20m,8m,10m,false,false,true,true,
            3m,4m,2m,2m,false,3m,false,false){ProcurementIdentityKnown=true};
        var data=new CostSummaryData([], [a,a with {Id=2}],[],[],0m)
            {Origin=new((int)owner.ContractId,"server","fixture","fixture",false)};
        Assert.False(SqlEstimateIdentityCommand.SupportsSummaryGroupText(original,data,[1,2],a.Name,a.Unit,"name"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateSummaryGroupText(original,data,[1,2],a.Name,a.Unit,
            "name","Другое изделие",Guid.NewGuid(),Guid.NewGuid()));
        if(Area.IsSummary(extra)) Assert.False(SqlEstimateIdentityCommand.SupportsCostTabRootText(original,1,"name"));
        var ordinary=new SqlEstimateIdentityOriginal(Nonce,owner,[R(1,extra:"{\"other\":1}"),R(2)]);
        Assert.True(SqlEstimateIdentityCommand.SupportsSummaryGroupText(ordinary,data,[1,2],a.Name,a.Unit,"unit"));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("unit")]
    public void MergedWorkWithNativePurchaseCannotBypassTheRetainedSingletonProof(string field)
    {
        var owner=Owner() with {Form="kp"};var a=new CostSummaryRow(1,11,"Монтаж","м",5m,"Завод",15m,20m,8m,10m,
            false,false,true,true,3m,4m,2m,2m,false,3m,false,true){ProcurementIdentityKnown=true,NativeProcurementId=25};
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[R(1,a.Name),R(2,a.Name)]);
        var data=new CostSummaryData([], [a,a with {Id=2,NativeProcurementId=26}],[],[],0m)
            {Origin=new((int)owner.ContractId,"server","fixture","fixture",false)};
        Assert.True(SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(original,data,1,field));
        Assert.False(SqlEstimateIdentityCommand.SupportsSummaryGroupText(original,data,[1,2],a.Name,a.Unit,field));
        Assert.False(SqlEstimateIdentityCommand.SupportsSummaryGroupText(original,data with {Rows=[a with {ProcurementIdentityKnown=false},data.Rows[1]]},
            [1,2],a.Name,a.Unit,field));
        var noPurchase=data with {Rows=data.Rows.Select(row=>row with {NativeProcurementId=null,Supplier=""}).ToArray()};
        Assert.True(SqlEstimateIdentityCommand.SupportsSummaryGroupText(original,noPurchase,[1,2],a.Name,a.Unit,field));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedNativeLeafProofAddressesOnlyEachExactSelectedRootAndAllThreeIncomingRanges(bool writing)
    {
        using var command=new Microsoft.Data.SqlClient.SqlCommand();
        SqlEstimateIdentityCommand.BindCostTabLeafReferenceProbe(command,[4,31],writing);
        Assert.Contains("parent_id IN (@id0,@id1)",command.CommandText);
        Assert.Contains("stage_src IN (@id0,@id1)",command.CommandText);
        Assert.Contains("dbo.act_lines",command.CommandText);
        Assert.Contains("position_id IN (@id0,@id1)",command.CommandText);
        Assert.Equal(writing,command.CommandText.Contains("WITH(HOLDLOCK)",StringComparison.Ordinal));
        Assert.Equal(new long[]{4,31},command.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>().Select(p=>Assert.IsType<long>(p.Value)));
        Assert.All(command.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>(),p=>Assert.Equal(System.Data.SqlDbType.BigInt,p.SqlDbType));
        foreach(var invalid in new long[][] {[],[4,4],[0],Enumerable.Range(1,129).Select(id=>(long)id).ToArray()})
        {
            using var rejected=new Microsoft.Data.SqlClient.SqlCommand();
            Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.BindCostTabLeafReferenceProbe(rejected,invalid,writing));
            Assert.Empty(rejected.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>());
        }
        // Existing ordinary numeric projection uses the same documented native
        // dependency exclusions and keeps unsigned/signed cost admission distinct.
        var plain=SqlPlainPositionRead.SummaryRootProofSql;
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL",plain);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id)",plain);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)",plain);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id)",plain);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)",plain);
        Assert.Contains("dbo.act_lines al WHERE al.position_id=p.id",plain);
        Assert.Contains("(@mask & 93)=0 OR c.locked=0",plain);
    }

    [Theory]
    [InlineData(null, 72L)]
    [InlineData(71L, 72L)]
    [InlineData(71L, null)]
    [InlineData(71L, 71L)]
    public void DurableCatalogProofRejectsForeignOperationAndCorruptIdentities(long? before, long? after)
    {
        var original = Original(R(1, catalog: before));
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.Create(original, "unit", [1], "шт", Guid.NewGuid(), session);
        var map = new Dictionary<long, SqlEstimateIdentityCommand.CatalogDelta> { [1] = new(before, after) };
        var payload = command.EncodeProof(map);
        Assert.Equal(map[1], command.DecodeProof(payload, new(command.Intent))[1]);
        var foreign = SqlEstimateIdentityCommand.Create(original, "unit", [1], "шт", Guid.NewGuid(), session);
        Assert.Throws<InvalidDataException>(() => foreign.DecodeProof(payload, new(foreign.Intent)));
        payload[^1] = 255;
        Assert.Throws<InvalidDataException>(() => command.DecodeProof(payload, new(command.Intent)));
        Assert.Throws<InvalidDataException>(() => command.EncodeProof(new Dictionary<long, SqlEstimateIdentityCommand.CatalogDelta> { [1] = new(-1, after) }));
    }

    [Theory]
    [InlineData("kp",false,false)]
    [InlineData("kp",true,false)]
    [InlineData("kp",false,true)]
    [InlineData("main",false,false)]
    [InlineData("dop",false,false)]
    public void ActualPreparedEstimateQuantityUsesExactSelectedBitsAndLogicalFormula(string kind,bool child,bool company)
    {
        double raw=0.12345678901234567;
        const string oldMap="""{"qty":"=1/8","price":"=7*2"}""";
        long id=child?2:1;
        var native=R(id,parent:child?1:null,quantity:raw,formulas:oldMap);
        var parent=R(1,"Сводная","м²",quantity:99,extra:"""{"m2":true}""");
        var owner=Owner(kind) with {CompanyId=company?55L:null};
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,child?[parent,native]:[native]){EstimateCells=true};
        var section=new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,""){SystemId=11};
        EstimateRow Row(double qty=0.12345678901234567,string formulas=oldMap)
        {
            var row=new EstimateRow(RowKind.Position,child?2:1,child?2:1,(int)id,child,"",native.Name.Value as string??"",native.Unit.Value as string??"",
                Money.FromDouble(qty),child?0m:7m,child?0m:Money.Amount(Money.FromDouble(qty),7m),null,false,"")
                {SystemId=11,ParentPositionId=child?1:null,Formulas=formulas};
            return row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(qty,child?0d:7d,null));
        }
        EstimateDocument Document(EstimateRow row)
        {
            var parentRow=new EstimateRow(RowKind.Position,1,1,1,false,"","Сводная","м²",99m,0m,0m,null,false,""){SystemId=11,IsAreaSummary=true};
            EstimateRow[] rows=child?[parentRow,row]:[row];
            return new(12,"","","","",owner.Form,0m,false,false,"",1,rows.Length,[section,..rows],rows,
                new ContractTotals(12,kind,owner.Form,0m,0m,0m,0m,0m,0m,rows.Length)){RoundRows=true,SmrMode="sum"};
        }
        var mounted=Row();var document=Document(mounted);var session=Guid.NewGuid();
        var input=child?"=3*1.25":"0.123456789012346";
        var command=SqlEstimateIdentityCommand.Create(original,"qty",[id],input,Guid.NewGuid(),session);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        var display=Assert.IsType<SqlWriteChange>(command.PreparedEstimateQuantity(original,document,mounted));
        Assert.Same(Change(command,id,"qty"),display);
        Assert.Equal(V(raw),display.Expected);Assert.Equal(V(child?3.75d:raw),display.Desired);
        Assert.Equal(SqlFormulaKeyEvidence.FromInput("qty",input),Change(command,id,"formula_qty").Desired);
        if(child)Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,1,"qty"));
        var stale=Row(Math.BitIncrement(raw));Assert.Equal(mounted.Qty,stale.Qty);
        Assert.Null(command.PreparedEstimateQuantity(original,Document(stale),stale));
        Assert.Null(command.PreparedEstimateQuantity(original,document,mounted with{}));
        var formulaChanged=Row(formulas:"""{"qty":"=999"}""");
        Assert.Null(command.PreparedEstimateQuantity(original,Document(formulaChanged),formulaChanged));
        Assert.Null(command.PreparedEstimateQuantity(new(Nonce,owner,original.Rows.Values){EstimateCells=true},document,mounted));
        var undo=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.Null(undo.PreparedEstimateQuantity(original,document,mounted));
        Assert.Equal(display.Expected,Change(undo,id,"qty").Desired);
        Assert.Equal(Change(command,id,"formula_qty").Expected,Change(undo,id,"formula_qty").Desired);
        Assert.Same(command.Intent,prepared.Intent);
    }

    [Fact]
    public void QuantityFormulaClearRetainsNativeFloatAndOtherKeysThroughOwnInverse()
    {
        var raw = 0.12345678901234567;
        var original = Original(R(1, quantity: raw, formulas: "{\"qty\":\"=1/8\",\"price\":\"=7*2\"}"));
        var session = Guid.NewGuid();
        var command = SqlEstimateIdentityCommand.Create(original, "qty", [1], "0.123456789012346", Guid.NewGuid(), session);
        Assert.Equal(raw, Change(command, 1, "qty").Desired.Value);
        Assert.Null(Change(command, 1, "formula_qty").Desired.Value);
        Assert.DoesNotContain(command.Intent.Changes, c => c.Target.Field == "formulas");
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.Equal(Change(command, 1, "formula_qty").Expected, Change(undo, 1, "formula_qty").Desired);
        var scope = command.PrepareScope(command.Intent).Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, 1, SqlWriteScopeRole.Field, "formulas"), SqlWriteLockMode.Exclusive), scope);
    }

    [Fact]
    public void LinkedIdentityAndAreaDoNotDependOnUnrelatedPricesNotesOrSiblingCatalogs()
    {
        var original = Original(R(1, "Сводная", "м²", quantity: 3, extra: "{\"m2\":true}"), R(2, parent: 1), R(3, parent: 1));
        var command = SqlEstimateIdentityCommand.Create(original, "area_manual", [2], "0.5", Guid.NewGuid(), Guid.NewGuid());
        Assert.DoesNotContain(command.Intent.Expectations, e => e.Target.Field is "price" or "purchase_price" or "note" or "catalog_item_id");
        Assert.Contains(command.Intent.Expectations, e => e.Target.Id == 3 && e.Target.Field == "qty");
        Assert.DoesNotContain(command.Intent.Changes, e => e.Target.Id == 3);
        var signed = new SqlEstimateIdentityOriginal(Nonce, original.Owner with { Locked = true }, original.Rows.Values);
        Assert.Throws<SqlWriteDependencyException>(() => SqlEstimateIdentityCommand.Create(signed, "unit", [2], "шт", Guid.NewGuid(), Guid.NewGuid()));
        var malformed = Original(R(1, system: 11), R(2, parent: 1, system: 12));
        Assert.Throws<SqlWriteDependencyException>(() => SqlEstimateIdentityCommand.Create(malformed, "name", [2], "x", Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void FullExistingEstimateLimitIsOneAtomicGroupAndOneDurableIdentityMap()
    {
        var rows = Enumerable.Range(1, EstimateDragPlan.MaxPositions).Select(i => R(i)).ToArray();
        var original = Original(rows);
        var key = EstimateGroups.Key("Воздуховод 200x100", "м");
        var command = SqlEstimateIdentityCommand.Create(original, "unit", rows.Select(r => r.Id), "шт", Guid.NewGuid(), Guid.NewGuid(), key);
        Assert.Equal(EstimateDragPlan.MaxPositions, command.Intent.Changes.Count);
        Assert.NotNull(command.Intent.AtomicGroupId);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(2 + prepared.DomainScope.Requests.Count, prepared.ExecutionScope.Requests.Count);
        var map = rows.ToDictionary(r => r.Id, _ => new SqlEstimateIdentityCommand.CatalogDelta(71, 72));
        var payload = command.EncodeProof(map);
        Assert.Equal(rows.Length, command.DecodeProof(payload, new(command.Intent)).Count);
        Assert.Throws<SqlWriteDependencyException>(() => Original(rows.Append(R(10001)).ToArray()));
    }

    [Fact]
    public void InvalidQuantityFormulaDoesNotOpenTheEditorButStillAllowsIdentityAndManualArea()
    {
        var original = Original(R(1, formulas: "{broken"));
        Assert.False(original.Supports(1, "qty"));
        Assert.True(original.Supports(1, "name"));
        Assert.True(original.Supports(1, "area_manual"));
        var foreignSource = new SqlEstimateIdentityOriginal(Nonce, Owner("kp", stage: true),
            [R(1) with { StageSource = 2, SourceOwner = 77 }]);
        Assert.False(foreignSource.Supports(1, "name"));
    }
}
