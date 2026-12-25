using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command = GmcSmeta.Core.Db.SqlRootPositionInsertCommand;

namespace GmcSmeta.Core.Tests;

public sealed class FirstClipboardFormulaSectionTests
{
    private const string Nonce="11111111111111111111111111111111";
    private const string Map="""{ "qty": "=2*3", "price":"=0,1+0,2","purchase_price":"=(4+2)/2" }""";
    private static readonly Guid Session=Guid.NewGuid();
    private static readonly SqlSectionIdentity Source=new(42,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
    private static readonly SqlSectionIdentity Target=Source with {ContractId=88};
    private static readonly SqlWriteValue Zero=SqlWriteValue.From(0d);
    private static readonly Command.Original Empty=new(Target,0,"","КП",Zero,Zero,Zero,RequiresProtectedIdentity:true);
    private static readonly CopiedRow Leaf=new("Насос","шт",6,0.3m,3,"примечание",Map,null){WorkPrice=4};
    private static readonly Command.FirstSectionIds Actual=new(47,[91]);

    private static Dictionary<(long,string),SqlScopedNumericCell> Cells(double sale=0.3d,string map=Map)
    {
        using var native=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),typeof(string),
            typeof(string),typeof(string),typeof(string)];
        foreach (var t in types) native.Columns.Add("c"+native.Columns.Count,t);
        native.Rows.Add(Source.ProtocolEpoch,7L,8L,Leaf.Name,Leaf.Unit,71L,Leaf.Note,"КП","Раздел","");
        using var reader=native.CreateDataReader(); Assert.True(reader.Read());
        var basis=new SqlNoteWriteBaseline(reader,42,18,true);
        var cells=new Dictionary<(long,string),SqlScopedNumericCell>();
        void Add(string name,SqlPositionNumericField field,double value) => cells.Add((18,name),
            new SqlScopedNumericCell(basis,field,SqlWriteValue.From(value),SqlFormulaKeyEvidence.Read(SqlWriteValue.From(map),name)));
        Add("qty",SqlPositionNumericField.Quantity,6d);Add("price",SqlPositionNumericField.SalePrice,sale);
        Add("purchase_price",SqlPositionNumericField.PurchasePrice,3d);Add("work_price",SqlPositionNumericField.WorkPrice,4d);
        return cells;
    }

    private static Command.FirstFormulaOriginal Freeze(CopiedRow? copy=null,Dictionary<(long,string),SqlScopedNumericCell>? cells=null) =>
        Assert.IsType<Command.FirstFormulaOriginal>(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,copy??Leaf,cells??Cells()));
    private static Command Create(CopiedRow copy) => Command.CreateOwnedFirstClipboard(Nonce,Empty,[copy],[71],Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(Command command,long id=91) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
        {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[47,id],independentParent:true)});
    private static EstimateRow Header(int sys) => new EstimateRow(RowKind.System,0,0,sys<0?sys:0,false,"",
        SqlServerDatabase.FirstSectionName,"",0,0,0,null,false,""){SystemId=sys};
    private static EstimateRow Position(int id,int sys,string map) => new EstimateRow(RowKind.Position,1,1,id,false,"",
        Leaf.Name,Leaf.Unit,Leaf.Qty,Leaf.Price,Money.Amount(Leaf.Qty,Leaf.Price),Leaf.PurchasePrice,false,Leaf.Note)
        {SystemId=sys,WorkPrice=Leaf.WorkPrice,Formulas=map};

    private static EstimateDocument Document(bool created,string map=Map)
    {
        EstimateRow[] rows=created?[Header(47),Position(91,47,map)]:[];
        var count=created?1:0;
        var d=new EstimateDocument(88,"КП","","","","",20,true,false,"",count,count,rows,rows.Skip(1).ToArray(),
            new(88,"kp","",20,0,0,0,0,0,count,0,0,0)){RoundRows=true,SmrMode="pos",
            NativeSectionOrders=created?new Dictionary<int,int?>{[47]=0}:new Dictionary<int,int?>(),
            NativeSectionSources=created?new Dictionary<int,long?>{[47]=null}:new Dictionary<int,long?>(),
            NativePositionOrders=rows.Skip(1).ToDictionary(r=>r.Id,_=>(47,(int?)null,(int?)0,(long?)null,(bool?)false))};
        return EstimateDeletePreview.Calculate(d,rows,true);
    }

    [Fact]
    public void InternalLeafCarriesAllNativeNumbersAndRawJsonThroughDraftMoneyOwnUndoAndRedo()
    {
        var proof=Freeze().Verify(Nonce,Target);
        var cmd=Create(proof);
        var cells=cmd.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.CatalogItem)
            .ToDictionary(e=>e.Target.Field,e=>e.Expected.Value);
        Assert.Equal(Map,cells["clipboard_formulas_0"]);
        Assert.Equal(0.3d,cells["clipboard_price_0"]);
        Assert.Equal(3d,cells["clipboard_purchase_0"]);
        Assert.Equal(4d,cells["clipboard_work_price_0"]);
        var before=Document(false); var live=Document(true); var draft=Position(-2,-1,Map);
        var display=Assert.IsType<EstimateDocument>(Command.PreviewFirstCatalogMoney(before,Header(-1),[proof],[draft],true));
        Assert.Equal(live.Totals,display.Totals); Assert.Equal(1.8m,display.Rows[0].Amount);
        Assert.Equal(24m,display.Totals.Smr); Assert.Empty(before.Rows);
        Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),[proof],[draft with {Formulas="{}"}],true));
        var shown=Empty with {SystemId=47,Name=SqlServerDatabase.FirstSectionName,Members=[new(91,null,0,null,false)]};
        var ack=Confirm(cmd);
        var gone=Assert.IsType<EstimateDocument>(cmd.PreviewFirstSectionHistory(live,shown,Session,ack,Actual,false)?.Removed);
        Assert.Equal(before.Totals,gone.Totals);
        Assert.False(Command.BatchMoneyBasis(live)); // No other paste or generic preview admits active maps.
        Assert.Null(cmd.PreviewFirstSectionHistory(Document(true,Map+" "),shown,Session,ack,Actual,false));
        Assert.Null(cmd.PreviewFirstSectionHistory(live,shown,Session,ack,new(47,[18]),false));
        var undo=cmd.CreateUndo(Session,ack,Guid.NewGuid(),Actual);
        var deletion=Confirm(undo);
        var redo=Assert.Single(undo.PreviewFirstSectionHistory(before,Empty,Session,deletion,Actual,true)!.Redo!);
        Assert.Equal(Map,redo.Formulas);
        Assert.Equal(live.Totals,Command.PreviewFirstCatalogMoney(before,Header(-1),[redo],[draft],true)!.Totals);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(()=>undo.CreateRedo(Session,Confirm(undo,18),Guid.NewGuid()));
        Assert.True(undo.CreateRedo(Session,deletion,Guid.NewGuid()).CreatesFirstSection);
    }

    [Fact]
    public void MixedFlatPasteDoesNotBorrowFormulaOrPriceFromAnotherOrdinalWithTheSameKey()
    {
        var proof=Freeze().Verify(Nonce,Target);
        var plain=Leaf with {Qty=2m,Price=7m,Formulas="",PurchasePrice=null,WorkPrice=null};
        var cmd=Command.CreateOwnedFirstClipboard(Nonce,Empty,[plain,proof],[71,71],Guid.NewGuid(),Session);
        var evidence=cmd.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.CatalogItem)
            .ToDictionary(e=>e.Target.Field,e=>e.Expected.Value);
        Assert.Equal("",evidence["clipboard_formulas_0"]);
        Assert.Equal(Map,evidence["clipboard_formulas_1"]);
        Assert.Equal(7d,evidence["clipboard_price_0"]);
        Assert.Equal(0.3d,evidence["clipboard_price_1"]);
        Assert.Null(evidence["clipboard_purchase_0"]);
    }

    [Fact]
    public void FamilyReaderRequiresTheExactSqlFloatNotAdjacentNullOrConvertedDecimal()
    {
        using var native=new DataTable(); native.Columns.Add("sql_float",typeof(double)); native.Columns.Add("sql_decimal",typeof(decimal));
        native.Rows.Add(0.3d,0.3m);native.Rows.Add(Math.BitIncrement(0.3d),0.3m);native.Rows.Add(DBNull.Value,0m);
        using var r=native.CreateDataReader(); Assert.True(r.Read());
        Assert.True(EstimateReader.ExactClipboardFloat(r,0,0.3m));Assert.False(EstimateReader.ExactClipboardFloat(r,1,0.3m));
        Assert.True(r.Read());Assert.False(EstimateReader.ExactClipboardFloat(r,0,0.3m));
        Assert.True(r.Read());Assert.True(EstimateReader.ExactClipboardFloat(r,0,null));Assert.False(EstimateReader.ExactClipboardFloat(r,0,0m));
    }

    private static CopiedRow FormulaParent(CopiedRow row,bool bindPlain=false,string? nativeChildMap=null)
    {
        var root=Position(18,7,row.Formulas) with {Name=row.Name};
        var c=Assert.Single(row.Children!);
        var part=new EstimateRow(RowKind.Position,2,2,19,true,"",c.Name,c.Unit,c.Qty,0,0,c.FormulaPurchasePrice,false,c.Note){SystemId=7,ParentPositionId=18,Formulas=nativeChildMap??c.Formulas};
        var opening=new EstimateReader.OpeningPositions([root,part],true,bindPlain ? null : new(ReferenceEqualityComparer.Instance){{root,(0,1)}},
            bindPlain ? new System.Collections.BitArray(new[]{true,false}) : null);
        var source=Document(false) with {ContractId=42,Positions=2,Rows=[Header(7),root,part],PositionsInOrder=opening,
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[18]=(7,null,0,null,false),[19]=(7,18,1,null,false)}};
        Command.FirstFormulaOriginal? Capture(CopiedRow copy,EstimateDocument snapshot,EstimateRow r) =>
            Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,copy,Cells(),snapshot,r,bindPlainFamily:bindPlain);
        Assert.Null(Capture(row,source,root with {}));
        Assert.Null(Capture(row,source with {Rows=[Header(7),root,part with {}]},root));
        Assert.Null(Capture(row,source with {NativePositionOrders=source.NativePositionOrders!.Append(
            new(20,(7,19,2,null,false))).ToDictionary()},root)); // hidden grandchild, not a complete publication
        Assert.Null(Capture(row,source with {PositionsInOrder=new[]{root,part}},root));
        Assert.Null(Capture(row with {Children=[c with {Qty=4}]},source,root));
        Assert.Null(Capture(row with {Children=[c with {FormulaPurchasePrice=(c.FormulaPurchasePrice??0)+1}]},source,root));
        Assert.Null(Capture(row with {Children=[c,c]},source,root));
        var stamped=Assert.IsType<Command.FirstFormulaOriginal>(Capture(row,source,root)).Verify(Nonce,Target,bindPlainFamily:bindPlain);
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty,[stamped with {Children=[c with {Name="другая"}]}]));
        return stamped;
    }

    [Fact]
    public void InternalCtrlCPreservesOnlyNonemptyComponentMapAndBulkSqlUsesThatExactStagedValue()
    {
        const string map="""{ "qty": "=1+2", "purchase_price": "=0,1+0,2" }""";
        var parent=Position(18,7,"");
        var child=new EstimateRow(RowKind.Position,2,2,19,true,"","Хомут","шт",3,0,0,0.3m,false,"")
            {ParentPositionId=18,SystemId=7,Formulas=map};
        var copied=Assert.Single(EstimateClipboardProjection.Build(new[]{parent,child},r=>r,r=>r==parent));
        var part=Assert.Single(copied.Children!);
        Assert.Equal(map,part.Formulas); Assert.Equal(0.3m,part.FormulaPurchasePrice);
        var ordinary=Assert.Single(EstimateClipboardProjection.Build(new[]{parent,child with {Formulas="{}"}},r=>r,r=>r==parent));
        Assert.Null(Assert.Single(ordinary.Children!).FormulaPurchasePrice);
        var sql=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db","SqlServerPaste.cs"));
        Assert.Contains("child.Note, child.Formulas, DBNull.Value",sql);
        Assert.Contains("p.qty,0,p.purchase_price,p.note,N'',NULL,@at+p.idx,0,p.formulas",sql);
        Assert.Contains("DATALENGTH(expected.formulas),CONVERT(varbinary(max),expected.formulas)",sql);
    }

    private const string ChildQty="""{ "qty" : "=1+2" }""";
    private const string ChildPlan="""{ "purchase_price" : "=0,1+0,2" }""";
    private const string ChildQtyAndPlan="""{ "qty":"=1+2", "purchase_price" : "=0,1+0,2" }""";
    private const string AllLocalKeys="""{ "qty":"=2*3", "price":"=0,1+0,2", "purchase_price":"=(4+2)/2", "work_price":"=3+1" }""";
    [Theory]
    [InlineData(AllLocalKeys,ChildQtyAndPlan,true,"Монтаж насоса")]
    [InlineData("",ChildQty,false,"Работы по наладке")]
    [InlineData("",ChildQty,false,null)]
    [InlineData(Map,ChildQty,false,null)]
    [InlineData("",ChildPlan,true,null)]
    [InlineData(Map,ChildQtyAndPlan,true,null)]
    [InlineData("",ChildQty,true,null)] // The proved sibling literal purchase is preserved, not re-evaluated.
    public void FirstFamilyPreservesChildLocalNumbersThroughCanonicalDraftReceiptAndOwnHistory(string rootMap,string childMap,bool withPlan,string? rootName)
    {
        decimal? plan=withPlan ? 0.3m : null;
        var part=new CopiedChild("Хомут","шт",3,"часть"){Formulas=childMap,FormulaPurchasePrice=plan};
        var raw=Leaf with {Name=rootName??Leaf.Name,Formulas=rootMap,Children=[part]};
        Assert.NotNull(SqlServerDatabase.ValidateCopiedRows([raw]));
        var root=FormulaParent(raw);
        Assert.Null(SqlServerDatabase.ValidateCopiedRows([root]));
        var cmd=Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,[root],[71,72],Guid.NewGuid(),Session);
        var evidence=cmd.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.CatalogItem)
            .ToDictionary(e=>e.Target.Field,e=>e.Expected.Value);
        Assert.Equal(rootMap,evidence["clipboard_formulas_0"]);
        Assert.Equal(childMap,evidence["clipboard_formulas_1"]); Assert.Equal(3d,evidence["clipboard_qty_1"]);
        Assert.Equal((object?)(double?)plan,evidence["clipboard_purchase_1"]); Assert.Equal(0d,evidence["clipboard_price_1"]);
        Assert.Null(evidence["clipboard_work_price_1"]);
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty,[root with {Children=[part with {Formulas="""{"qty":"=3"}"""}]}]));
        var drafts=Command.FlattenClipboardGraph([root]).Select((r,i)=>new EstimateRow(RowKind.Position,i+1,i+1,-2-i,i==1,"",r.Name,r.Unit,
            r.Qty,r.Price,Money.Amount(r.Qty,r.Price),r.PurchasePrice,false,r.Note)
            {SystemId=-1,ParentPositionId=i==1 ? -2 : null,Formulas=r.Formulas,WorkPrice=r.WorkPrice}).ToArray();
        var before=Document(false);
        var pending=Command.PreviewFirstCatalogMoney(before,Header(-1),[root],drafts,true)!;
        Assert.Equal(childMap,pending.PositionsInOrder[1].Formulas); Assert.Equal(3m,pending.PositionsInOrder[1].Qty);
        Assert.Equal(plan,pending.PositionsInOrder[1].PurchasePrice);
        Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),[root],[drafts[0],drafts[1] with {PurchasePrice=9m}],true));
        Assert.Equal(Money.Amount(drafts[0].Qty,drafts[0].Price),pending.Totals.Materials);
        Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),[root],[drafts[0],drafts[1] with {Formulas=""}],true));
        var ids=new Command.FirstSectionIds(47,[91,92]);
        SqlWriteExecutionResult Ack(Command c) => new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,Nonce,[47,91,92],independentParent:true)});
        var liveRows=drafts.Select((r,i)=>r with {Id=91+i,SystemId=47,ParentPositionId=i==1 ? 91 : null}).ToArray();
        var live=EstimateDeletePreview.Calculate(before with {Systems=1,Positions=2,
            NativeSectionOrders=new Dictionary<int,int?>{[47]=0},NativeSectionSources=new Dictionary<int,long?>{[47]=null},
            NativePositionOrders=liveRows.Select((r,i)=>(r,i)).ToDictionary(x=>x.r.Id,x=>(47,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))},
            [Header(47),..liveRows],true);
        if(rootName is not null)
        {
            // A name cannot move a sale from materials into SMR: the opening reader uses the financial columns.
            Assert.NotEqual(EstimateReader.Statistics(live.Totals),live.Statistics);
            live=live with {Statistics=EstimateReader.Statistics(live.Totals)};
            Assert.Equal(live.Statistics,pending.Statistics);
            Assert.True(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[root]));
            var changed=root with {Name=Leaf.Name};
            Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[changed]));
        }
        var shown=Empty with {SystemId=47,Name=SqlServerDatabase.FirstSectionName,
            Members=[new(91,null,0,null,false),new(92,91,1,null,false)]};
        Assert.Equal(before.Totals,cmd.PreviewFirstSectionHistory(live,shown,Session,Ack(cmd),ids,false)!.Removed!.Totals);
        Assert.Null(cmd.PreviewFirstSectionHistory(live with {Statistics=live.Statistics with {WorkRows=9}},
            shown,Session,Ack(cmd),ids,false));
        var edited=EstimateDeletePreview.Calculate(live,[live.Rows[0],liveRows[0],liveRows[1] with {PurchasePrice=9m}],true);
        Assert.Null(cmd.PreviewFirstSectionHistory(edited,shown,Session,Ack(cmd),ids,false));
        Assert.False(Command.SupportsClipboardFamilyTarget(shown,root,91)); // not a non-first family capability
        var undo=cmd.CreateUndo(Session,Ack(cmd),Guid.NewGuid(),ids);
        var redo=Assert.Single(undo.PreviewFirstSectionHistory(before,Empty,Session,Ack(undo),ids,true)!.Redo!);
        Assert.Equal(childMap,Assert.Single(redo.Children!).Formulas);
        Assert.Equal(plan,Assert.Single(redo.Children!).FormulaPurchasePrice);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.Equal(pending.Totals,Command.PreviewFirstCatalogMoney(before,Header(-1),[redo],drafts,true)!.Totals);
    }

    [Fact]
    public void FirstPasteRetainsEverySupportedLocalRootAndComponentKeyCombinationWithKnownOrReviewedCatalog()
    {
        string MapOf(int mask,params (string Key,string Formula)[] fields) =>
            System.Text.Json.JsonSerializer.Serialize(fields.Where((_,i)=>(mask & (1<<i))!=0)
                .ToDictionary(f=>f.Key,f=>f.Formula));
        for(int rootMask=0;rootMask<16;rootMask++)
        {
            var rootMap=MapOf(rootMask,("qty","=2*3"),("price","=0,1+0,2"),("purchase_price","=1+2"),("work_price","=3+1"));
            for(int childMask=0;childMask<4;childMask++)
            {
                if(rootMask==0 && childMask==0) continue; // existing plain family coverage
                var childMap=childMask==0 ? "" : MapOf(childMask,("qty","=1+2"),("purchase_price","=0,1+0,2"));
                var child=new CopiedChild("Хомут","шт",3,""){Formulas=childMap,
                    FormulaPurchasePrice=(childMask&2)==0?null:0.3m};
                var raw=Leaf with {Name="Монтаж насоса",Formulas=rootMap,Children=[child]};
                var root=FormulaParent(raw);
                var inputs=new[]{root};
                var existing=Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,inputs,[71,72],Guid.NewGuid(),Session);
                var missing=Command.CreateOwnedFirstReviewedClipboard(Nonce,Empty,inputs,[0,0],Guid.NewGuid(),Session);
                foreach(var cmd in new[]{existing,missing})
                {
                    Assert.Equal(rootMap,Assert.Single(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_0").Expected.Value);
                    Assert.Equal(childMap,Assert.Single(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_1").Expected.Value);
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndividuallySelectedComponentsHaveExactParentProofButAreIndependentNewRows(bool formula)
    {
        var root=Position(18,7,"");
        var childMap=formula?ChildQtyAndPlan:"";
        var first=new EstimateRow(RowKind.Position,2,2,19,true,"","Монтаж детали","шт",3,0,0,
            formula?0.3m:null,false,"часть"){SystemId=7,ParentPositionId=18,Formulas=childMap};
        var second=first with {Id=20,SortKey=3,Name="Хомут",Qty=2m,PurchasePrice=null,Formulas=""};
        var third=first with {Id=21,SortKey=4,Name="Не выбрана",Qty=5m,PurchasePrice=null,Formulas=""};
        var physical=new[]{root,first,second,third};
        var source=Document(false) with {ContractId=42,Systems=1,Positions=4,Rows=[Header(7),..physical],
            PositionsInOrder=new EstimateReader.OpeningPositions([..physical],true,
                formula?new(ReferenceEqualityComparer.Instance){{root,(0,3)}}:null,
                formula?null:new System.Collections.BitArray(new[]{true,false,false,false})),
            NativeSectionOrders=new Dictionary<int,int?>{[7]=0},NativeSectionSources=new Dictionary<int,long?>{[7]=null},
            NativePositionOrders=physical.Select((r,i)=>(r,i)).ToDictionary(x=>x.r.Id,
                x=>(7,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))};
        var moneySource=EstimateDeletePreview.Calculate(source with {Totals=source.Totals with {Id=42}},source.Rows,true);
        source=source with {Totals=moneySource.Totals,Statistics=moneySource.Statistics};
        CopiedRow Bare(EstimateRow row)=>new(row.Name,row.Unit,row.Qty,0m,null,row.Note,row.Formulas,null);
        var selected=new[]{(first,Bare(first)),(second,Bare(second))};
        var captures=Assert.IsAssignableFrom<IReadOnlyDictionary<CopiedRow,Command.FirstFormulaOriginal>>(
            Command.FirstFormulaOriginal.CapturePartial(Nonce,Source,source,selected));
        var stamped=selected.Select(r=>captures[r.Item2].Verify(Nonce,Target,bindPlainFamily:true)).ToArray();
        Assert.Equal(2,stamped.Length);
        Assert.All(stamped,r=>{Assert.Null(r.Children);Assert.Equal(0m,r.Price);Assert.Null(r.WorkPrice);});
        Assert.Equal(childMap,stamped[0].Formulas);
        Assert.Equal(formula?0.3m:(decimal?)null,stamped[0].PurchasePrice);
        Assert.True(Command.PastedFamilyMoneyBasis(source,stamped));
        var drafts=stamped.Select((r,i)=>new EstimateRow(RowKind.Position,1,i+1,-2-i,false,"",
            r.Name,r.Unit,r.Qty,r.Price,0,r.PurchasePrice,false,r.Note)
            {SystemId=-1,Formulas=r.Formulas}).ToArray();
        var preview=Assert.IsType<EstimateDocument>(Command.PreviewFirstCatalogMoney(Document(false),Header(-1),stamped,drafts,true));
        Assert.All(preview.PositionsInOrder,r=>Assert.Null(r.ParentPositionId));
        Assert.Equal(stamped[0].PurchasePrice,preview.PositionsInOrder[0].PurchasePrice);
        var target=Empty with {SystemId=8,Name="Цель",Members=[new(50,null,0,null,false)]};
        Assert.True(Command.SupportsPastedClipboardFamilies(Nonce,target,stamped,50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,target,selected.Select(x=>x.Item2).ToArray(),50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,target,[stamped[0],stamped[0]],50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,target,[stamped[1],stamped[0]],50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,target,[stamped[0] with {Qty=4},stamped[1]],50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Guid.NewGuid().ToString("N"),target,stamped,50));
        var command=Command.CreateOwnedPastedClipboardFamilies(Nonce,target,stamped,[71,90],50,Guid.NewGuid(),Session);
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_parent_ordinal"));
        Assert.Equal(18L,Convert.ToInt64(Assert.Single(command.Intent.Expectations,e=>e.Target.Field=="clipboard_partial_parent_0").Expected.Value));
        Assert.Equal(20L,Convert.ToInt64(Assert.Single(command.Intent.Expectations,e=>e.Target.Field=="clipboard_partial_child_1").Expected.Value));
        SqlWriteExecutionResult Ack(Command c)=>new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,Nonce,[91,92])});
        var undo=command.CreateUndo(Session,Ack(command),Guid.NewGuid(),91);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.True(undo.CreateRedo(Session,Ack(undo),Guid.NewGuid()).IsClipboardInsert);
        Assert.True(Command.SupportsFirstClipboard(Empty,stamped));
        Assert.True(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,stamped));
        _=Command.CreateOwnedFirstReviewedClipboard(Nonce,Empty,stamped,[0,90],Guid.NewGuid(),Session);
        Assert.Null(Command.FirstFormulaOriginal.CapturePartial(Nonce,Source,source,[(first with {},Bare(first))]));
        var nested=source.NativePositionOrders!.ToDictionary();
        nested[21]=(7,19,3,null,false);
        Assert.Null(Command.FirstFormulaOriginal.CapturePartial(Nonce,Source,source with {NativePositionOrders=nested},selected));
        Assert.Null(Command.FirstFormulaOriginal.CapturePartial(Nonce,Source,source,[(first,Bare(first) with {Qty=4})]));
        var badParent=source.NativePositionOrders!.ToDictionary();
        badParent[18]=(7,null,0,99L,false);
        Assert.Null(Command.FirstFormulaOriginal.CapturePartial(Nonce,Source,source with {NativePositionOrders=badParent},selected));
        var ui=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("FirstFormulaOriginal.CapturePartial(nonce,sourceOwner,partialDocument",ui);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void ReviewedFirstFormulaAndCompleteFamilyRegisterOnlyExactMissingKeys(bool family,bool missingRoot)
    {
        var raw=family ? Leaf with {Children=[new CopiedChild("Хомут","шт",3,"часть")
            {Formulas=ChildQtyAndPlan,FormulaPurchasePrice=0.3m}]} : Leaf;
        var proved=family ? FormulaParent(raw) : Freeze().Verify(Nonce,Target);
        long[] planned=family ? [missingRoot?0:71,0] : [0];
        long[] actual=family ? [missingRoot?72:71,73] : [72];
        Assert.True(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[proved]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[raw]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[proved with {Name="другое"}]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Guid.NewGuid().ToString("N"),Empty,[proved]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty with {Identity=Target with {ProtocolEpoch=Guid.NewGuid()}},[proved]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[proved,proved]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstReviewedClipboard(Nonce,Empty,[raw],planned,Guid.NewGuid(),Session));
        var cmd=Command.CreateOwnedFirstReviewedClipboard(Nonce,Empty,[proved],planned,Guid.NewGuid(),Session);
        long[] positions=family ? [91,92] : [91];
        var ids=new Command.FirstSectionIds(47,positions,actual);
        var missingOrdinal=family?1:0;
        var evidence=cmd.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.Contract &&
            e.Target.Field.StartsWith("clipboard_",StringComparison.Ordinal)).ToDictionary(e=>e.Target.Field,e=>e.Expected.Value);
        Assert.Equal(family ? ChildQtyAndPlan : Map,evidence["clipboard_formulas_"+missingOrdinal]);
        if(family)
        {
            Assert.Equal(0L,Convert.ToInt64(evidence["clipboard_parent_ordinal_1"]));
            Assert.Equal(0.3d,evidence["clipboard_purchase_1"]);
        }
        SqlWriteExecutionResult Ack(Command c,Command.FirstSectionIds identity) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=c.EncodeFirstSectionIdentity(c.Intent,identity)});
        var saved=Ack(cmd,ids);
        Assert.Equal(actual,cmd.DecodeFirstSectionIds(new(cmd.Intent),saved.Receipt!.GeneratedIdentity!).CatalogIds);
        var undo=cmd.CreateUndo(Session,saved,Guid.NewGuid(),ids);
        var removed=Ack(undo,ids);
        Assert.Equal(actual,undo.DecodeFirstSectionIds(new(undo.Intent),removed.Receipt!.GeneratedIdentity!).CatalogIds);
        var redo=undo.CreateRedo(Session,removed,Guid.NewGuid());
        var next=new Command.FirstSectionIds(48,positions.Select(id=>id+10).ToArray(),actual);
        Assert.Equal(actual,redo.DecodeFirstSectionIds(new(redo.Intent),Ack(redo,next).Receipt!.GeneratedIdentity!).CatalogIds);
        Assert.Equal(SqlWriteGeneratedIds.PayloadBytes(positions.Length+1)+actual.Length*sizeof(long),saved.Receipt.GeneratedIdentity!.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("  {}  ")]
    public void ReviewedPlainFirstFamilyRequiresThePublishedNativeCompleteFamilyNotJustTheClipboardTree(string nativeChildMap)
    {
        var raw=Leaf with {Formulas="",Children=[new CopiedChild("Хомут","шт",3,"часть")]};
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[raw]));
        var family=FormulaParent(raw,bindPlain:true,nativeChildMap:nativeChildMap);
        Assert.True(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[family]));
        var cmd=Command.CreateOwnedFirstReviewedClipboard(Nonce,Empty,[family],[71,0],Guid.NewGuid(),Session);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Contract &&
            e.Target.Field=="clipboard_parent_ordinal_1" && Convert.ToInt64(e.Expected.Value)==0L);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Contract &&
            e.Target.Field=="clipboard_formulas_1" && e.Expected.Value is "");
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,[raw],[71,0],Guid.NewGuid(),Session));
    }

    [Fact]
    public void FormulaFreeOpeningCanBindPlainLeafAndWholeFamilyWithoutFormulaDictionaryOrSecondRawMap()
    {
        var root=Position(18,7,"");
        var child=new EstimateRow(RowKind.Position,2,2,19,true,"","Хомут","шт",3,0,0,null,false,"часть")
            {SystemId=7,ParentPositionId=18,Formulas="{}"};
        var leaf=Position(20,7,"") with {SortKey=3}; // shared catalog key, distinct source native position
        EstimateRow[] rows=[Header(7),root,child,leaf];
        var bits=new System.Collections.BitArray(new[]{true,false,true});
        EstimateDocument Snapshot(System.Collections.BitArray witness) => Document(false) with
        {
            ContractId=42,Positions=3,Rows=rows,
            PositionsInOrder=new EstimateReader.OpeningPositions([root,child,leaf],true,plainFamilies:witness),
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>
                {[18]=(7,null,0,null,false),[19]=(7,18,1,null,false),[20]=(7,null,2,null,false)}
        };
        var source=Snapshot(bits);
        var selected=EstimateClipboardProjection.Build(rows,r=>r,r=>r==root || r==leaf);
        CopiedRow Bind(EstimateDocument d,int i)
        {
            var native=i==0?root:leaf;
            return Assert.IsType<Command.FirstFormulaOriginal>(Command.FirstFormulaOriginal.Capture(Nonce,Source,native.Id,
                7,selected[i],Cells(),d,native,bindPlainFamily:true)).Verify(Nonce,Target,bindPlainFamily:true);
        }
        var proof=Bind(source,0); var other=Bind(source,1);
        Assert.True(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[proof,other]));
        Assert.True(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[other]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[other,proof]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,[proof,Bind(Snapshot(bits),1)]));
        Assert.False(Command.SupportsFirstReviewedCatalogKeys(Nonce,Empty,selected));
        Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,20,7,selected[1],Cells(),
            Snapshot(new System.Collections.BitArray(new[]{true,false,false})),leaf,bindPlainFamily:true));
        Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,selected[0] with {Children=null},Cells(),
            source,root,bindPlainFamily:true));
        var cmd=Command.CreateOwnedFirstReviewedClipboard(Nonce,Empty,[proof,other],[0,71,0],Guid.NewGuid(),Session);
        var receipt=new Command.FirstSectionIds(47,[91,92,93],[73,71,73]);
        Assert.Equal(receipt.CatalogIds,cmd.DecodeFirstSectionIds(new(cmd.Intent),
            cmd.EncodeFirstSectionIdentity(cmd.Intent,receipt)).CatalogIds);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.EncodeFirstSectionIdentity(cmd.Intent,receipt with {CatalogIds=[73,71,74]}));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1" && Convert.ToInt64(e.Expected.Value)==0L);
        Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_2");
    }

    [Fact]
    public void RealOpeningRetainsOneBitPerExactPlainRootEvenWithNoFormulaFamily()
    {
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Domain/Estimate.cs");
        Assert.DoesNotContain("clipboardFormulaCandidate",source);
        Assert.Contains("var exactFamily=openingBounds && p.ClipboardExact && !row.IsAreaSummary",source);
        Assert.Contains("exactFamily &= s.ClipboardExact && !child.IsAreaSummary",source);
        Assert.Contains("if(exactFamily) MarkFamily(children.Count,formulaFamily)",source);
        Assert.Contains("if (exactFamily)",source);
        Assert.Contains("MarkFamily(0,!string.IsNullOrWhiteSpace(p.Formulas)",source);
        Assert.Contains("(plainFamilies??=new(positions.Count))[at]=true",source);
        Assert.Contains("positions.Count==inOrder.Count ? plainFamilies : null",source);
        Assert.Contains("positions.Count==inOrder.Count ? exactFamilies : null",source);
        var copy=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("familyShape==EstimateClipboardProjection.FamilyShape.Complete || SqlRootPositionInsertCommand.PlainDisplayRows(picked)",copy);
        Assert.Contains("familyShape!=EstimateClipboardProjection.FamilyShape.Unproven",copy);
    }

    [Theory]
    [InlineData(true,"",false,ChildQtyAndPlan)]
    [InlineData(true,Map,false,ChildQtyAndPlan)]
    [InlineData(false,Map,false,ChildQtyAndPlan)]
    [InlineData(true,"",true,ChildQty)]
    [InlineData(true,Map,true,ChildPlan)]
    [InlineData(true,Map,true,ChildQtyAndPlan)]
    public void ExistingSectionPastesOrDuplicatesOneNativeFamilyAndItsInverseKeepsDonorAndTail(bool sameDocument,
        string rootMap,bool duplicate,string childMap)
    {
        var family=FormulaParent(Leaf with {Formulas=rootMap,Children=[
            new CopiedChild("Хомут","шт",3,"часть"){Formulas=childMap,FormulaPurchasePrice=0.3m}]});
        var owner=sameDocument?Source:Target;
        var section=new Command.Original(owner,8,"Цель","КП",Zero,Zero,Zero,
            Members:[new(33,null,0,null,false),new(34,null,1,null,false)],RequiresProtectedIdentity:true);
        var added=section with {Members=[new(33,null,0,null,false),new(34,null,3,null,false),new(91,null,1,null,false),new(92,91,2,null,false)]};
        var target=duplicate?7:8;
        var anchor=duplicate?18:33;
        if(duplicate)
        {
            section=section with {SystemId=7,Name=SqlServerDatabase.FirstSectionName,
                Members=[new(18,null,0,null,false),new(19,18,1,null,false),new(34,null,2,null,false)]};
            added=section with {Members=[new(18,null,0,null,false),new(19,18,1,null,false),new(34,null,4,null,false),
                new(91,null,2,null,false),new(92,91,3,null,false)]};
            Assert.True(Command.SupportsClipboardFamily(section,family,anchor,[19]));
            Assert.False(Command.SupportsClipboardFamily(section,family,anchor,[]));
            Assert.False(Command.SupportsClipboardFamily(section,family,34,[19]));
            Assert.False(Command.SupportsClipboardFamily(section with {Members=[new(18,null,0,null,false),new(190,18,1,null,false)]},family,anchor));
            Assert.False(Command.SupportsClipboardFamily(section with {SystemId=8},family,anchor));
        }
        long[] ids=[91,92];
        Assert.True(Command.SupportsPastedClipboardFamilies(Nonce,section,[family],anchor));
        Assert.False(Command.SupportsPastedClipboardFamilies(Guid.NewGuid().ToString("N"),section,[family],anchor));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,section with {Identity=owner with {Locked=true}},[family],anchor));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,section with {Identity=owner with {ProtocolEpoch=Guid.NewGuid()}},[family],anchor));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,section,[family with {Children=[new("Подмена","шт",3,"")]}],anchor));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,section,[family,family],anchor));
        var command=duplicate ? Command.CreateOwnedClipboardFamily(Nonce,section,family,[71,72],anchor,Guid.NewGuid(),Session) :
            Command.CreateOwnedPastedClipboardFamilies(Nonce,section,[family],[71,72],anchor,Guid.NewGuid(),Session);
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_origin_",StringComparison.Ordinal));
        if(duplicate)
        {
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Id==18 && e.Target.Field=="clipboard_source_ordinal" && e.Expected.MatchesNative(0));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Id==19 && e.Target.Field=="clipboard_source_parent" && e.Expected.MatchesNative(18L));
            var plan=Assert.Single(command.Intent.Expectations,e=>e.Target.Id==72 && e.Target.Field=="clipboard_purchase_1").Expected;
            Assert.True(plan.MatchesNative(0.3d)); Assert.False(plan.MatchesNative(Math.BitIncrement(0.3d)));
            var rawMap=Assert.Single(command.Intent.Expectations,e=>e.Target.Id==72 && e.Target.Field=="clipboard_formulas_1").Expected;
            Assert.False(rawMap.MatchesNative(childMap+" "));
        }
        else Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field=="clipboard_source_ordinal");
        var flat=Command.FlattenClipboardFamily(family);
        EstimateRow R(CopiedRow x,int id,int sys,int? parent,int sort) => new EstimateRow(RowKind.Position,parent.HasValue?2:1,sort,id,parent.HasValue,
            "",x.Name,x.Unit,x.Qty,x.Price,Money.Amount(x.Qty,x.Price),x.PurchasePrice,false,x.Note)
            {SystemId=sys,ParentPositionId=parent,Formulas=x.Formulas,WorkPrice=x.WorkPrice};
        var plain=Leaf with {Name="Обычная строка",Price=2,WorkPrice=null,Formulas=""};
        EstimateDocument Snapshot(bool inserted,string? donorMap=null,int donorChild=19,bool unrelated=false,bool exact=true,decimal? insertedPlan=null)
        {
            var rows=new List<EstimateRow>();
            if(sameDocument)
            {
                rows.Add(Header(7));rows.Add(R(flat[0],18,7,null,1));
                rows.Add(R(flat[1] with {Formulas=donorMap??flat[1].Formulas},donorChild,7,18,2));
            }
            if(!duplicate) {rows.Add(Header(8) with {Name="Цель",SortKey=rows.Count});rows.Add(R(plain,33,8,null,rows.Count));}
            if(inserted)
            {
                rows.Add(R(flat[0],91,target,null,rows.Count));rows.Add(R(flat[1] with {PurchasePrice=insertedPlan??flat[1].PurchasePrice},92,target,91,rows.Count));
            }
            rows.Add(R(plain with {Formulas=unrelated?Map:""},34,target,null,rows.Count));
            var pos=rows.Where(r=>!r.IsSystem).ToList();
            var headings=rows.Where(r=>r.IsSystem).ToArray();
            var d=Document(false) with {ContractId=(int)owner.ContractId,Positions=pos.Count,Systems=headings.Length,
                Totals=Document(false).Totals with {Id=(int)owner.ContractId},
                NativeSectionOrders=headings.Select((h,i)=>(h,i)).ToDictionary(x=>x.h.SystemId,x=>(int?)x.i),
                NativeSectionSources=headings.ToDictionary(x=>x.SystemId,x=>(long?)null),
                NativePositionOrders=pos.GroupBy(x=>x.SystemId).SelectMany(g=>g.Select((r,i)=>(r,i)))
                    .ToDictionary(x=>x.r.Id,x=>(x.r.SystemId,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))};
            d=EstimateDeletePreview.Calculate(d,rows,true);
            Dictionary<EstimateRow,(int,int)> proofs=new(ReferenceEqualityComparer.Instance);
            if(sameDocument && exact) proofs.Add(pos[0],(0,1));
            return d with {PositionsInOrder=new EstimateReader.OpeningPositions(pos,true,proofs)};
        }
        var before=Snapshot(false);var after=Snapshot(true);
        var drafts=flat.Select((r,i)=>R(r,-2-i,target,i==1?-2:null,0)).ToArray();
        Assert.Equal(after.Totals,Command.PreviewBatchMoney(before,target,[family],drafts)!.Totals);
        Assert.Equal(0.3m,drafts[1].PurchasePrice);
        Assert.Null(Command.PreviewBatchMoney(Snapshot(false,unrelated:true),target,[family],drafts));
        if(sameDocument)
        {
            Assert.Null(Command.PreviewBatchMoney(Snapshot(false,donorMap:childMap+" "),target,[family],drafts));
            Assert.Null(Command.PreviewBatchMoney(Snapshot(false,donorChild:190),target,[family],drafts));
            Assert.Null(Command.PreviewBatchMoney(Snapshot(false,exact:false),target,[family],drafts));
            var unknown=before.NativePositionOrders!.ToDictionary();
            unknown[19]=(7,18,1,null,null); // NULL outside is not the proven ordinary membership.
            Assert.Null(Command.PreviewBatchMoney(before with {NativePositionOrders=unknown},target,[family],drafts));
        }
        SqlWriteExecutionResult Ack(Command c) => new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=c.EncodeClipboardBatchIdentity(c.Intent,ids,null)});
        var saved=Ack(command);
        var undoDisplay=command.DisplayPlainBatchHistory(after,added,Session,saved,91);
        Assert.NotNull(undoDisplay); Assert.True(undoDisplay.FamilyMoneyVerified); Assert.Equal(ids,undoDisplay.Ids);
        var gone=EstimateDeletePreview.TryCreate(after,undoDisplay.Ids)!;
        Assert.Equal(before.Totals,gone.Totals); Assert.Equal(before.PositionsInOrder.Select(r=>r.Id),gone.PositionsInOrder.Select(r=>r.Id));
        Assert.Null(command.DisplayPlainBatchHistory(Snapshot(true,insertedPlan:9),added,Session,saved,91));
        Assert.Null(command.DisplayPlainBatchHistory(after,added,Session,new(SqlWriteExecutionState.Unconfirmed),91));
        var undo=command.CreateUndo(Session,saved,Guid.NewGuid(),91);
        var redoDisplay=undo.DisplayPlainBatchHistory(before,section,Session,Ack(undo),91);
        Assert.NotNull(redoDisplay);
        Assert.Equal(after.Totals,Command.PreviewBatchMoney(before,target,redoDisplay.Rows,drafts)!.Totals);
        var redo=undo.CreateRedo(Session,Ack(undo),Guid.NewGuid());
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1" && e.Expected.MatchesNative(0));
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="clipboard_purchase_1" && e.Expected.MatchesNative(0.3d));
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_1" && e.Expected.MatchesNative(childMap));
    }

    [Theory]
    [InlineData(true,false)]
    [InlineData(false,false)]
    [InlineData(true,true)]
    [InlineData(false,true)]
    public void OnePasteFromTwoCompleteFormulaFamiliesKeepsOriginAndReceiptOrdinalsSeparate(bool sameDocument,bool splitSections) =>
        CheckTwoFormulaFamilies(sameDocument,splitSections,duplicate:false);

    [Fact]
    public void LiveDuplicateOfAdjacentCompleteFormulaFamiliesAfterLastDonorIsOneReceiptAndInverse() =>
        CheckTwoFormulaFamilies(sameDocument:true,splitSections:false,duplicate:true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveDuplicateOfSeparatedFormulaFamiliesLeavesUnselectedRowsAndTheirChildrenInPlace(bool skippedFamily) =>
        CheckTwoFormulaFamilies(sameDocument:true,splitSections:false,duplicate:true,separated:true,skippedFamily:skippedFamily);

    [Fact]
    public void LiveDuplicateOfFormulaFamiliesAcrossTopLevelSectionsPinsEveryDonorAndUndoesOnlyGeneratedIds() =>
        CheckTwoFormulaFamilies(sameDocument:true,splitSections:true,duplicate:true);

    [Fact]
    public void LiveDuplicateBetweenSiblingSubsectionsBindsTheActualParentAndKeepsItsOwnInverse() =>
        CheckTwoFormulaFamilies(sameDocument:true,splitSections:true,duplicate:true,nested:true);

    [Fact]
    public void LiveDuplicateAcrossSeparateParentsUsesTheirNativeOrderNotTheSubsectionOrdinals() =>
        CheckTwoFormulaFamilies(sameDocument:true,splitSections:true,duplicate:true,nested:true,differentParents:true);

    [Theory]
    [InlineData(null,7)] // a root section's own positions precede those of its subsection
    [InlineData(null,9)] // root section, then a later root's subsection
    [InlineData(6,null)] // earlier root's subsection, then a different top-level section
    public void MixedSectionLevelsUseTheSameLiveDuplicateReceiptAndInverse(int? firstParent,int? secondParent) =>
        CheckTwoFormulaFamilies(sameDocument:true,splitSections:true,duplicate:true,firstParent:firstParent,secondParent:secondParent);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnePasteFromTwoSectionsCanCombineRootOnlyAndComponentFormulas(bool sameDocument)
    {
        var copy=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("formulas?.Count==picked.Count",copy);
        Assert.Contains("picked.All(SqlRootPositionInsertCommand.HasMaterialClipboardRootShape)",copy);
        CheckTwoFormulaFamilies(sameDocument,splitSections:true,duplicate:false,rootOnlyFirst:true);
    }

    [Theory]
    [InlineData(false,false,false,false,false)]
    [InlineData(false,true,false,false,false)]
    [InlineData(true,false,false,false,false)]
    [InlineData(true,true,false,false,false)]
    [InlineData(true,false,true,false,false)]
    [InlineData(true,true,true,false,false)]
    [InlineData(true,false,true,true,false)]
    [InlineData(true,true,true,true,false)]
    [InlineData(false,false,false,false,true)]
    [InlineData(false,true,false,false,true)]
    [InlineData(true,false,false,false,true)]
    [InlineData(true,true,false,false,true)]
    [InlineData(true,false,true,false,true)]
    [InlineData(true,true,true,false,true)]
    [InlineData(true,false,true,true,true)]
    [InlineData(true,true,true,true,true)]
    public void PasteOrDuplicateOneCompleteLeafAndOneFormulaRootKeepsTheirNativeOrdinalsAndOwnHistory(bool sameDocument,bool leafFormula,bool duplicate,bool cross,bool flat)
    {
        // A flat root is not an incomplete family. Its count=0 stamp belongs
        // to the same exact native publication as a proved formula family.
        var rawLeaf=Leaf with {Formulas=leafFormula?Map:"",Children=null};
        var rawFamily=flat ? Leaf with {Note="Вторая формула"} : Leaf with {Formulas="",Children=[new CopiedChild("Хомут","шт",3,"часть")
            {Formulas=ChildQtyAndPlan,FormulaPurchasePrice=0.3m}]};
        long[] ids=flat?[97,91]:[97,91,62];
        int target=cross?8:7;
        int anchor=duplicate?22:50;
        EstimateDocument Snapshot(int contract,bool donors,bool inserted,bool lostLeaf=false)
        {
            var rows=new List<EstimateRow>{Header(7)};
            var exact=new Dictionary<EstimateRow,(int,int)>(ReferenceEqualityComparer.Instance);
            var plain=new List<int>();
            void LeafRow(int id,int system)
            {
                var r=Position(id,system,rawLeaf.Formulas) with {SortKey=rows.Count};
                if(!lostLeaf || id!=18)
                {
                    if(leafFormula) exact.Add(r,(rows.Count(r=>!r.IsSystem),0));
                    else plain.Add(rows.Count(r=>!r.IsSystem));
                }
                rows.Add(r);
            }
            void Family(int id,int child)
            {
                var x=rawFamily;
                var r=new EstimateRow(RowKind.Position,1,rows.Count,id,false,"",x.Name,x.Unit,x.Qty,x.Price,
                    Money.Amount(x.Qty,x.Price),x.PurchasePrice,false,x.Note){SystemId=target,WorkPrice=x.WorkPrice,Formulas=x.Formulas};
                exact.Add(r,(rows.Count(r=>!r.IsSystem),flat?0:1));
                rows.Add(r);
                if(flat) return;
                var c=Assert.Single(x.Children!);
                rows.Add(new EstimateRow(RowKind.Position,2,rows.Count,child,true,"",c.Name,c.Unit,c.Qty,0,0,c.FormulaPurchasePrice,false,c.Note)
                    {SystemId=target,ParentPositionId=id,Formulas=c.Formulas});
            }
            if(donors) LeafRow(18,7);
            if(cross) rows.Add(Header(target) with {SortKey=rows.Count});
            if(donors) Family(22,23);
            if(duplicate && inserted){LeafRow((int)ids[0],target);Family((int)ids[1],flat?0:(int)ids[2]);}
            rows.Add(Position(50,target,"") with {SortKey=rows.Count,Name="Якорь"});
            if(!duplicate && inserted){LeafRow((int)ids[0],target);Family((int)ids[1],flat?0:(int)ids[2]);}
            rows.Add(Position(70,target,"") with {SortKey=rows.Count,Name="Хвост"});
            var positions=rows.Where(r=>!r.IsSystem).ToList();
            var d=Document(false) with {ContractId=contract,Positions=positions.Count,Systems=cross?2:1,
                Totals=Document(false).Totals with {Id=contract},
                NativeSectionOrders=rows.Where(r=>r.IsSystem).Select((r,i)=>(r,i)).ToDictionary(x=>x.r.SystemId,x=>(int?)x.i),
                NativeSectionSources=rows.Where(r=>r.IsSystem).ToDictionary(r=>r.SystemId,_=>(long?)null),
                NativePositionOrders=positions.GroupBy(r=>r.SystemId).SelectMany(g=>g.Select((r,i)=>(r,i))).ToDictionary(x=>x.r.Id,
                    x=>(x.r.SystemId,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))};
            d=EstimateDeletePreview.Calculate(d,rows,true);
            var bits=new System.Collections.BitArray(positions.Count);
            foreach(var at in plain) bits[at]=true;
            return d with {PositionsInOrder=new EstimateReader.OpeningPositions(positions,true,exact,bits)};
        }
        var owner=sameDocument?Source:Target;
        Command.Original Basis(EstimateDocument d,int sys)=>new(owner,sys,SqlServerDatabase.FirstSectionName,"КП",Zero,Zero,Zero,
            Members:d.NativePositionOrders!.Where(p=>p.Value.SystemId==sys).OrderBy(p=>p.Key).Select(p=>new SqlSectionOrderOriginal.Entry(p.Key,p.Value.ParentId,
                p.Value.Order!.Value,null,false)).ToArray(),RequiresProtectedIdentity:true);
        var source=Snapshot((int)Source.ContractId,true,false);
        var selected=EstimateClipboardProjection.Build(source.Rows,r=>r,r=>r.Id is 18 or 22);
        Assert.True(Command.NeedsNativeFamilyProof(selected));
        CopiedRow[] Bind(EstimateDocument d) => selected.Select((r,i)=>
        {
            var root=d.PositionsInOrder.Single(x=>x.Id==(i==0?18:22));
            var proof=Command.FirstFormulaOriginal.Capture(Nonce,Source,root.Id,root.SystemId,r,Cells(),d,root,liveSection:cross?Basis(d,root.SystemId):null,bindPlainFamily:true);
            return Assert.IsType<Command.FirstFormulaOriginal>(proof).Verify(Nonce,owner,bindPlainFamily:true);
        }).ToArray();
        var roots=Bind(source);
        var leaf=source.PositionsInOrder.Single(r=>r.Id==18);
        var pub=Assert.IsType<EstimateReader.OpeningPositions>(source.PositionsInOrder);
        Assert.True(pub.ExactFamilyIndex(leaf,0,plain:!leafFormula)>=0);
        Assert.Equal(-1,pub.ExactFamilyIndex(leaf,1,plain:!leafFormula));
        Assert.Equal(-1,pub.ExactFamilyIndex(leaf with {},0,plain:!leafFormula));
        var lost=Snapshot((int)Source.ContractId,true,false,lostLeaf:true);
        Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,selected[0],Cells(),lost,
            lost.PositionsInOrder.Single(r=>r.Id==18),bindPlainFamily:true));

        var before=sameDocument?source:Snapshot((int)owner.ContractId,false,false);
        var after=Snapshot((int)owner.ContractId,sameDocument,true);
        var original=Basis(before,target);var shown=Basis(after,target);
        Assert.True(Command.SupportsPastedClipboardFamilies(Nonce,original,roots,50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Guid.NewGuid().ToString("N"),original,roots,50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,selected,50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[selected[0],roots[1]],50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[roots[1],roots[0]],50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[Bind(Snapshot((int)Source.ContractId,true,false))[0],roots[1]],50));
        Assert.True(Command.PastedFamilyMoneyBasis(before,roots));
        if(sameDocument) Assert.False(Command.PastedFamilyMoneyBasis(lost,roots));
        var displayed=(flat?Array.Empty<(int,int)>():new[]{(22,23)}).ToLookup(p=>p.Item1,p=>p.Item2);
        if(flat)
        {
            Assert.False(Command.SupportsClipboardBatch(original,selected,50));
            Assert.True(Command.PlainDisplayRows(roots));
            Assert.False(Command.PlainDisplayRows(selected));
            Assert.True(Command.SupportsFirstClipboard(Empty,roots));
            Assert.False(Command.SupportsFirstClipboard(Empty,selected));
            _=Command.CreateOwnedFirstClipboard(Nonce,Empty,roots,[71,71],Guid.NewGuid(),Session);
        }
        Command.ClipboardDuplicateRoot[] crossRoots=[new(18,7),new(22,target)];
        var sections=new Dictionary<long,Command.Original>{[7]=Basis(before,7),[target]=original};
        bool LiveSupported(CopiedRow[] rows,ILookup<int,int>? children=null) => cross ?
            Command.SupportsClipboardCrossSectionDuplicate(original,sections,rows,crossRoots,22,children??displayed) :
            Command.SupportsClipboardDuplicateFamilies(original,rows,[18,22],22,children??displayed);
        Assert.Equal(sameDocument,LiveSupported(roots));
        Assert.False(LiveSupported(selected.ToArray()));
        Assert.False(LiveSupported([selected[0],roots[1]]));
        Assert.False(LiveSupported([roots[1],roots[0]]));
        Assert.False(LiveSupported(roots,new[]{(18,23)}.ToLookup(p=>p.Item1,p=>p.Item2)));
        if(duplicate)
        {
            Assert.True(Command.PastedFamilyMoneyBasis(before,roots,liveDuplicate:true));
            Assert.False(Command.PastedFamilyMoneyBasis(Snapshot((int)owner.ContractId,true,false),roots,liveDuplicate:true));
            Assert.False(Command.PastedFamilyMoneyBasis(lost,roots,liveDuplicate:true));
        }
        long[] catalog=flat?[71,71]:[71,71,90];
        var cmd=duplicate ?
            cross ? Command.CreateOwnedClipboardCrossSectionDuplicate(Nonce,original,sections,roots,crossRoots,catalog,anchor,Guid.NewGuid(),Session) :
            Command.CreateOwnedClipboardDuplicateFamilies(Nonce,original,roots,[18,22],catalog,anchor,Guid.NewGuid(),Session) :
            Command.CreateOwnedPastedClipboardFamilies(Nonce,original,roots,catalog,anchor,Guid.NewGuid(),Session);
        if(duplicate && cross)
            Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedClipboardCrossSectionDuplicate(Guid.NewGuid().ToString("N"),
                original,sections,roots,crossRoots,catalog,anchor,Guid.NewGuid(),Session));
        _=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_position_0" && e.Expected.MatchesNative(18));
        Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1");
        if(flat)
        {
            Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_parent_ordinal",StringComparison.Ordinal));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_position_1" && e.Expected.MatchesNative(22));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_1" && e.Expected.MatchesNative(Map));
        }
        else
        {
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_2" && e.Expected.MatchesNative(1));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_2" && e.Expected.MatchesNative(ChildQtyAndPlan));
        }
        if(duplicate)
        {
            Assert.Equal(22L,cmd.RootBeforeInsertion);
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==18 && e.Target.Field=="clipboard_source_ordinal" && e.Expected.MatchesNative(0));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==22 && e.Target.Field=="clipboard_source_ordinal" && e.Expected.MatchesNative(1));
            if(!flat) Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==23 && e.Target.Field=="clipboard_source_parent" && e.Expected.MatchesNative(22L));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==18 && e.Target.Field=="clipboard_source_system" && e.Expected.MatchesNative(7L));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==22 && e.Target.Field=="clipboard_source_system" && e.Expected.MatchesNative((long)target));
            Assert.DoesNotContain(cmd.Intent.Changes,e=>e.Target.Entity==SqlWriteEntity.Position && e.Target.Id is 18 or 22 or 23);
        }
        var drafts=after.Rows.Where(r=>ids.Contains(r.Id)).Select((r,i)=>r with
            {Id=-20-i,ParentPositionId=i==2?-21:null}).ToArray();
        Assert.Equal(after.Totals,Command.PreviewBatchMoney(before,target,roots,drafts)!.Totals);

        SqlWriteExecutionResult Ack(Command c)=>new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,Nonce,ids)});
        var saved=Ack(cmd);
        var display=cmd.DisplayPlainBatchHistory(after,shown,Session,saved,97)!;
        Assert.True(display.FamilyMoneyVerified); Assert.Equal(ids,display.Ids);
        var inverse=cmd.CreateUndo(Session,saved,Guid.NewGuid(),97);
        var cleared=Ack(inverse);
        var redo=Assert.IsType<CopiedRow[]>(inverse.DisplayPlainBatchHistory(before,original,Session,cleared,97)!.Rows);
        Assert.Null(redo[0].Children); Assert.Equal(rawLeaf.Formulas,redo[0].Formulas);
        if(flat) {Assert.Null(redo[1].Children); Assert.Equal(Map,redo[1].Formulas);}
        else Assert.Equal(ChildQtyAndPlan,Assert.Single(redo[1].Children!).Formulas);
        Assert.Equal(after.Totals,Command.PreviewBatchMoney(before,target,redo,drafts)!.Totals);
        Assert.Throws<InvalidOperationException>(()=>inverse.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var repeat=inverse.CreateRedo(Session,cleared,Guid.NewGuid());
        if(flat) Assert.Contains(repeat.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_position_1" && e.Expected.MatchesNative(22));
        else Assert.Contains(repeat.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_2" && e.Expected.MatchesNative(1));
    }

    [Theory]
    [InlineData(true,false)]
    [InlineData(false,false)]
    [InlineData(true,true)]
    [InlineData(false,true)]
    public void FullPlainAndFormulaFamiliesUseOneExactNativePasteAndInverse(bool sameDocument,bool rootMap) =>
        CheckTwoFormulaFamilies(sameDocument,splitSections:true,duplicate:false,plainFirst:true,secondRootOnly:rootMap);

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void LiveDuplicateOfPlainAndFormulaFamiliesBindsBothDonorsBeforeOneInsert(bool splitSections,bool rootMap) =>
        CheckTwoFormulaFamilies(sameDocument:true,splitSections:splitSections,duplicate:true,separated:!splitSections,
            skippedFamily:!splitSections,plainFirst:true,secondRootOnly:rootMap);

    private static void CheckTwoFormulaFamilies(bool sameDocument,bool splitSections,bool duplicate,bool separated=false,bool skippedFamily=false,bool nested=false,bool differentParents=false,int? firstParent=null,int? secondParent=null,bool rootOnlyFirst=false,bool plainFirst=false,bool secondRootOnly=false)
    {
        // Identical catalog names, distinct values, nonmonotone generated IDs. Inserting before
        // the second original changes its index in the new display, never its family identity.
        CopiedRow[] raw=[
            Leaf with {Formulas=plainFirst?"":Map,Children=[new CopiedChild("Хомут","шт",3,"А"){Formulas=rootOnlyFirst||plainFirst?"":ChildQty,FormulaPurchasePrice=rootOnlyFirst||plainFirst?null:2m}]},
            Leaf with {Qty=4,Price=2m,Formulas=secondRootOnly?"""{"qty":"=2+2"}""":"",Children=[new CopiedChild("Хомут","шт",7,"Б"){Formulas=secondRootOnly?"":ChildPlan,FormulaPurchasePrice=secondRootOnly?null:0.3m}]}];
        bool cross=duplicate && splitSections;
        int target=cross?8:7;
        bool mixed=firstParent.HasValue || secondParent.HasValue;
        int targetParent=differentParents?9:6;
        if(nested) {firstParent=6; secondParent=targetParent;}
        long[] ids=[97,54,91,62];
        EstimateDocument Snapshot(bool donors,bool pasted,int contract,bool alteredMap=false,bool swappedParents=false,
            bool swapDonors=false,bool staleImage=false,bool? separate=null,bool lostPlain=false)
        {
            List<EstimateRow> rows=firstParent is int left ? [Header(left),Header(7) with {SortKey=1,Level=1,ParentSystemId=left}] : [Header(7)];
            int headings=rows.Count;
            var families=new Dictionary<EstimateRow,(int,int)>(ReferenceEqualityComparer.Instance);
            var plainStarts=new List<int>();
            void Family(int which,int rootId,int childId,bool own,int sys=7)
            {
                var x=raw[which]; var c=Assert.Single(x.Children!);
                var root=new EstimateRow(RowKind.Position,1,rows.Count,rootId,false,"",x.Name,x.Unit,x.Qty,x.Price,
                    Money.Amount(x.Qty,x.Price),x.PurchasePrice,false,x.Note){SystemId=sys,WorkPrice=x.WorkPrice,Formulas=x.Formulas};
                if(plainFirst && which==0) {if(!lostPlain) plainStarts.Add(rows.Count-headings);}
                else if(!staleImage || which!=1) families.Add(root,(rows.Count-headings,1));
                rows.Add(root);
                rows.Add(new EstimateRow(RowKind.Position,2,rows.Count,childId,true,"",c.Name,c.Unit,c.Qty,0,0,c.FormulaPurchasePrice,false,c.Note)
                    {SystemId=sys,ParentPositionId=own && swappedParents && which==1?(int)ids[0]:rootId,
                     Formulas=alteredMap && !own && which==1 ? c.Formulas+" ":c.Formulas});
            }
            bool gap=separate??separated;
            void Anchor(int sys=7)
            {
                rows.Add(Position(50,sys,"") with {SortKey=rows.Count,Name="Якорь"});
                if(skippedFamily) rows.Add(new EstimateRow(RowKind.Position,2,rows.Count,51,true,"","Деталь","шт",2,0,0,null,false,"")
                    {SystemId=7,ParentPositionId=50});
            }
            void NextDonor(int sys=7) {if(swapDonors) Family(0,18,19,false,sys); else Family(1,22,23,false,sys);}
            if(duplicate && !gap && !cross) Anchor();
            if(donors) { if(swapDonors) Family(1,22,23,false); else Family(0,18,19,false); }
            if(cross)
            {
                if(secondParent is int right && right!=firstParent && right!=7) {rows.Add(Header(right) with {SortKey=rows.Count}); headings++;}
                rows.Add(Header(target) with {SortKey=rows.Count,Level=secondParent.HasValue?1:0,ParentSystemId=secondParent});
                headings++; Anchor(target);
            }
            else if(!duplicate || gap) Anchor();
            if(duplicate) NextDonor(target);
            if(pasted) {Family(0,(int)ids[0],(int)ids[1],true,target);Family(1,(int)ids[2],(int)ids[3],true,target);}
            if(!duplicate && donors && !splitSections) NextDonor();
            rows.Add(Position(70,target,"") with {SortKey=rows.Count,Name="Хвост"});
            if(donors && splitSections && !cross)
            {
                rows.Add(Header(8) with {SortKey=rows.Count}); headings++;
                if(swapDonors) Family(0,18,19,false,8); else Family(1,22,23,false,8);
            }
            var positions=rows.Where(r=>!r.IsSystem).ToList();
            var d=Document(false) with {ContractId=contract,Positions=positions.Count,Systems=headings,Totals=Document(false).Totals with {Id=contract},
                NativeSectionOrders=rows.Where(r=>r.IsSystem).Select((r,i)=>(r,i)).ToDictionary(x=>x.r.SystemId,x=>differentParents ?
                    (int?)(x.r.SystemId switch {6=>0,9=>1,7=>2,8=>0,_=>throw new InvalidOperationException()}) : x.r.ParentSystemId.HasValue?x.i-1:x.i),
                NativeSectionSources=rows.Where(r=>r.IsSystem).ToDictionary(r=>r.SystemId,r=>(long?)null),
                NativePositionOrders=positions.GroupBy(r=>r.SystemId).SelectMany(g=>g.Select((r,i)=>(r,i)))
                    .ToDictionary(x=>x.r.Id,x=>(x.r.SystemId,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))};
            d=EstimateDeletePreview.Calculate(d,rows,true);
            var bits=new System.Collections.BitArray(positions.Count);
            foreach(var at in plainStarts) bits[at]=true;
            return d with {PositionsInOrder=new EstimateReader.OpeningPositions(positions,true,families,bits)};
        }
        var owner=sameDocument?Source:Target;
        var src=Snapshot(true,false,42);
        CopiedRow[] FreezeBoth(EstimateDocument d,bool withSection=true)
        {
            var picked=EstimateClipboardProjection.Build(d.Rows,r=>r,r=>r.Id is 18 or 22);
            return picked.Select((r,i)=>{
                var root=d.PositionsInOrder.Single(x=>x.Id==(i==0?18:22));
                var live=Basis(d,root.SystemId) with {Identity=Source};
                if(nested || mixed) Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,root.Id,root.SystemId,r,Cells(),d,root,
                    live with {ParentSystemId=live.ParentSystemId.HasValue?null:77}));
                return Command.FirstFormulaOriginal.Capture(Nonce,Source,root.Id,root.SystemId,r,Cells(),d,root,cross && withSection?live:null,bindPlainFamily:plainFirst)!.Verify(Nonce,owner,bindPlainFamily:plainFirst);
            }).ToArray();
        }
        Command.Original Basis(EstimateDocument d,int sys) => new(owner,sys,SqlServerDatabase.FirstSectionName,"КП",Zero,Zero,Zero,
            ParentSystemId:d.Rows.First(r=>r.IsSystem && r.SystemId==sys).ParentSystemId,
            Members:d.NativePositionOrders!.Where(p=>p.Value.SystemId==sys).OrderBy(p=>p.Key).Select(p=>new SqlSectionOrderOriginal.Entry(p.Key,p.Value.ParentId,p.Value.Order!.Value,null,false)).ToArray(),RequiresProtectedIdentity:true);
        var roots=FreezeBoth(src);
        var before=duplicate?src:Snapshot(sameDocument,false,(int)owner.ContractId); var after=Snapshot(sameDocument,true,(int)owner.ContractId);
        var original=Basis(before,target);var shown=Basis(after,target);
        Assert.True(Command.SupportsPastedClipboardFamilies(Nonce,original,roots,50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[roots[1],roots[0]],50)); // reversed source order
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[roots[0],roots[0]],50));
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[roots[0],raw[1]],50));
        if(plainFirst)
        {
            Assert.True(Command.NeedsNativeFamilyProof(raw));
            Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,raw,50));
            Assert.False(Command.NeedsNativeFamilyProof([raw[0],raw[0]]));
            Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[raw[0],roots[1]],50));
            var doc=Snapshot(true,false,42,lostPlain:true);
            var r=doc.PositionsInOrder.Single(row=>row.Id==18);
            Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,r.Id,r.SystemId,raw[0],Cells(),doc,r,bindPlainFamily:true));
            Assert.False(Command.PastedFamilyMoneyBasis(doc,roots));
            var publication=Assert.IsType<EstimateReader.OpeningPositions>(src.PositionsInOrder);
            var bound=publication.Single(row=>row.Id==18);
            Assert.True(publication.ExactFamilyIndex(bound,1,plain:true)>=0);
            Assert.Equal(-1,publication.ExactFamilyIndex(bound with {},1,plain:true));
            Assert.Equal(-1,publication.ExactFamilyIndex(bound,2,plain:true));
            Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,raw[0],Cells(),src,bound));
            var captured=Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,raw[0],Cells(),src,bound,bindPlainFamily:true)!;
            Assert.IsType<CopiedRow>(captured.Verify(Nonce,owner)); // first-section route retains its original plain shape
            Assert.Throws<SqlWriteDependencyException>(()=>captured.Verify(Guid.NewGuid().ToString("N"),owner,bindPlainFamily:true));
        }
        if(rootOnlyFirst)
        {
            // A plain/copied, partial or modified root cannot hitch a ride on a proved child formula.
            Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[raw[0],roots[1]],50));
            Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[roots[0] with {Formulas="{}"},roots[1]],50));
            Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[roots[0] with {Children=null},roots[1]],50));
        }
        var other=FreezeBoth(Snapshot(true,false,42)); // same IDs, maps and epoch; independent native image
        Assert.False(Command.SupportsPastedClipboardFamilies(Nonce,original,[roots[0],other[1]],50));
        var displayed=new[]{(18,19),(22,23)}.ToLookup(p=>p.Item1,p=>p.Item2);
        Assert.Equal(sameDocument && !splitSections,Command.SupportsClipboardDuplicateFamilies(original,roots,[18,22],22,displayed));
        Command.ClipboardDuplicateRoot[] crossRoots=[new(18,7),new(22,8)];
        var sections=new Dictionary<long,Command.Original>{[7]=Basis(before,7),[target]=original};
        foreach(var parent in new[]{firstParent,secondParent}.OfType<int>())
            sections[parent]=Basis(before,parent);
        var cmd=cross ? Command.CreateOwnedClipboardCrossSectionDuplicate(Nonce,original,sections,roots,crossRoots,[71,90,71,90],22,Guid.NewGuid(),Session) :
            duplicate ?
            Command.CreateOwnedClipboardDuplicateFamilies(Nonce,original,roots,[18,22],[71,90,71,90],22,Guid.NewGuid(),Session) :
            Command.CreateOwnedPastedClipboardFamilies(Nonce,original,roots,[71,90,71,90],50,Guid.NewGuid(),Session);
        if(plainFirst && duplicate)
        {
            bool CanDuplicate(CopiedRow[] rows) => cross ? Command.SupportsClipboardCrossSectionDuplicate(original,sections,rows,crossRoots,22,displayed) :
                Command.SupportsClipboardDuplicateFamilies(original,rows,[18,22],22,displayed);
            Assert.True(CanDuplicate(roots));
            Assert.False(CanDuplicate(raw)); // root-only formula must not fall through to ordinary Ctrl+D
            Assert.False(CanDuplicate([raw[0],roots[1]]));
            Assert.False(CanDuplicate([other[0],roots[1]])); // same IDs, distinct native publication/bit
            Assert.False(CanDuplicate([roots[0] with {Children=[]},roots[1]]));
            Assert.True(Command.PastedFamilyMoneyBasis(before,roots,liveDuplicate:true));
            Assert.False(Command.PastedFamilyMoneyBasis(Snapshot(true,false,42,lostPlain:true),roots,liveDuplicate:true));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==18 && e.Target.Field=="clipboard_source_ordinal" && e.Expected.MatchesNative(0));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==19 && e.Target.Field=="clipboard_source_parent" && e.Expected.MatchesNative(18L));
            Assert.DoesNotContain(cmd.Intent.Changes,e=>e.Target.Entity==SqlWriteEntity.Position && e.Target.Id is 18 or 19 or 22 or 23);
        }
        if(cross)
        {
            bool Supports(CopiedRow[] rows) => Command.SupportsClipboardCrossSectionDuplicate(original,sections,rows,crossRoots,22,displayed);
            Assert.True(Supports(roots));
            if(mixed)
            {
                var unproved=roots.ToArray();
                int top=firstParent.HasValue?1:0;
                unproved[top]=FreezeBoth(src,withSection:false)[top];
                Assert.False(Supports(unproved)); // absence of parent evidence does not prove a top-level header
                var ranks=src.NativeSectionOrders!;
                int? Rank(int i)=>ranks[crossRoots[i].SystemId];
                int? ParentRank(int i)=>sections[crossRoots[i].SystemId].ParentSystemId is long p ? ranks[(int)p] : null;
                Assert.True(Command.OrderedFormulaSections(original,sections,crossRoots,Rank,ParentRank));
                Assert.False(Command.OrderedFormulaSections(sections[7],sections,[crossRoots[1],crossRoots[0]],i=>Rank(1-i),i=>ParentRank(1-i)));
                Assert.False(Command.OrderedFormulaSections(original,sections,crossRoots,Rank,_=>firstParent.HasValue?100:-1));
                Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==(firstParent.HasValue?7:8) && e.Target.Field=="clipboard_source_parent_order");
                Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Id==(firstParent.HasValue?8:7) && e.Target.Field=="clipboard_source_parent_order");
            }
            if(nested)
            {
                var root=src.PositionsInOrder.Single(r=>r.Id==18);
                var native=src.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
                var entry=native[18]; native[18]=(entry.SystemId,entry.ParentId,100,entry.StageSource,entry.Outside);
                var gap=src with {NativePositionOrders=native};
                Assert.NotNull(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,raw[0],Cells(),gap,root,liveSection:sections[7]));
                var staged=src.NativeSectionSources!.ToDictionary(p=>p.Key,p=>p.Value);
                staged[6]=100;
                Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,raw[0],Cells(),src with {NativeSectionSources=staged},root,liveSection:sections[7]));
                Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.System,6,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
                    cmd.PrepareScope(cmd.Intent).Requests);
                var missing=new Dictionary<long,Command.Original>(sections);
                missing.Remove(6);
                Assert.False(Command.SupportsClipboardCrossSectionDuplicate(original,missing,roots,crossRoots,22));
                missing[6]=sections[6] with {ParentSystemId=9};
                Assert.False(Command.SupportsClipboardCrossSectionDuplicate(original,missing,roots,crossRoots,22));
                missing[6]=sections[6] with {Identity=Target};
                Assert.False(Command.SupportsClipboardCrossSectionDuplicate(original,missing,roots,crossRoots,22));
                missing[6]=sections[6] with {RequiresProtectedIdentity=false};
                Assert.False(Command.SupportsClipboardCrossSectionDuplicate(original,missing,roots,crossRoots,22));
                var moved=new Dictionary<long,Command.Original>{[7]=sections[7] with {ParentSystemId=9},[8]=original with {ParentSystemId=9},[9]=sections[6] with {SystemId=9}};
                Assert.False(Command.SupportsClipboardCrossSectionDuplicate(moved[8],moved,roots,crossRoots,22));
                Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==6 && e.Target.Field=="clipboard_enclosing_contract" && e.Expected.MatchesNative(42L));
                Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==8 && e.Target.Field=="clipboard_source_parent" && e.Expected.MatchesNative((long)targetParent));
                if(differentParents)
                {
                    Assert.True(Command.OrderedFormulaSections(original,sections,crossRoots,i=>i==0?2:0,i=>i));
                    Assert.False(Command.OrderedFormulaSections(original,sections,crossRoots,i=>i,i=>1-i));
                    Assert.False(Command.OrderedFormulaSections(original,sections,crossRoots,i=>i,_=>0));
                    Assert.False(Command.OrderedFormulaSections(original,sections,crossRoots,i=>i,i=>i==0?0:null));
                    Assert.False(Command.OrderedFormulaSections(original,sections,[crossRoots[0],crossRoots[1],crossRoots[0]],i=>i,i=>i));
                    var ranks=src.NativeSectionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
                    ranks[9]=ranks[6];
                    Assert.False(Supports(FreezeBoth(src with {NativeSectionOrders=ranks})));
                    ranks[9]=null;
                    Assert.False(Supports(FreezeBoth(src with {NativeSectionOrders=ranks})));
                    Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==7 && e.Target.Field=="clipboard_source_parent_order" && e.Expected.MatchesNative(0));
                    Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==8 && e.Target.Field=="clipboard_source_parent_order" && e.Expected.MatchesNative(1));
                }
                else Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_source_parent_order");
            }
            Assert.False(Supports([other[0],roots[1]]));
            Assert.False(Supports([raw[0],raw[1]]));
            Assert.False(Supports([roots[1],roots[0]]));
            Assert.False(Command.SupportsClipboardCrossSectionDuplicate(original,sections,roots,crossRoots,22,new[]{(18,19)}.ToLookup(p=>p.Item1,p=>p.Item2)));
            Assert.False(Command.SupportsClipboardCrossSectionDuplicate(original,sections,roots,[new(18,8),new(22,8)],22));
            Assert.False(Command.SupportsClipboardCrossSectionDuplicate(original,new Dictionary<long,Command.Original>{[7]=sections[7] with {ParentSystemId=8},[8]=original},roots,crossRoots,22));
            Assert.False(Command.OrderedFormulaSections(original,sections,crossRoots,_=>1));
            Assert.False(Command.OrderedFormulaSections(original,sections,crossRoots,i=>1-i));
            Assert.True(Command.PastedFamilyMoneyBasis(before,roots,liveDuplicate:true));
            Assert.False(Command.PastedFamilyMoneyBasis(Snapshot(true,false,42),roots,liveDuplicate:true));
            Assert.Equal(22L,cmd.RootBeforeInsertion);
            foreach(var (id,sys,order) in new[]{(18,7,0),(19,7,1),(22,8,1),(23,8,2)})
            {
                Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==id && e.Target.Field=="clipboard_source_system" && e.Expected.MatchesNative((long)sys));
                Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==id && e.Target.Field=="clipboard_source_order" && e.Expected.MatchesNative(order));
                Assert.DoesNotContain(cmd.Intent.Changes,e=>e.Target.Entity==SqlWriteEntity.Position && e.Target.Id==id);
            }
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==7 && e.Target.Field=="clipboard_source_section_order" && e.Expected.MatchesNative(src.NativeSectionOrders![7]!.Value));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==8 && e.Target.Field=="clipboard_source_section_order" && e.Expected.MatchesNative(src.NativeSectionOrders![8]!.Value));
            Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedClipboardCrossSectionDuplicate(Guid.NewGuid().ToString("N"),
                original,sections,roots,crossRoots,[71,90,71,90],22,Guid.NewGuid(),Session));
        }
        else if(duplicate)
        {
            Assert.True(Command.PastedFamilyMoneyBasis(before,roots,liveDuplicate:true));
            Assert.False(Command.PastedFamilyMoneyBasis(Snapshot(true,false,42),roots,liveDuplicate:true)); // stale but equal
            Assert.False(Command.SupportsClipboardDuplicateFamilies(original,[other[0],roots[1]],[18,22],22));
            Assert.False(Command.SupportsClipboardDuplicateFamilies(original,roots,[22,18],18));
            Assert.False(Command.SupportsClipboardDuplicateFamilies(original,roots,[18,22],18));
            Assert.False(Command.SupportsClipboardDuplicateFamilies(original,[roots[0],roots[0]],[18,22],22));
            Assert.False(Command.SupportsClipboardDuplicateFamilies(original,roots,[18,22],22,new[]{(18,19)}.ToLookup(p=>p.Item1,p=>p.Item2)));
            var movedGap=Snapshot(true,false,42,separate:!separated);
            Assert.False(Command.SupportsClipboardDuplicateFamilies(Basis(movedGap,target),roots,[18,22],22));
            Assert.False(Command.SupportsClipboardDuplicateFamilies(original,FreezeBoth(movedGap),[18,22],22));
            int skipped=skippedFamily?2:1;
            var expectedDonors=new[]{(18,separated?0:skipped),(19,separated?1:skipped+1),(22,skipped+2),(23,skipped+3)};
            foreach(var (id,order) in expectedDonors)
                Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==id && e.Target.Field=="clipboard_source_order" && e.Expected.MatchesNative(order));
            Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Position && e.Target.Id is 50 or 51 &&
                e.Target.Field.StartsWith("clipboard_source_",StringComparison.Ordinal));
            Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedClipboardDuplicateFamilies(Guid.NewGuid().ToString("N"),
                original,roots,[18,22],[71,90,71,90],22,Guid.NewGuid(),Session));
            Assert.Equal(22L,cmd.RootBeforeInsertion);
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==22 && e.Target.Field=="clipboard_source_ordinal" && e.Expected.MatchesNative(1));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Id==23 && e.Target.Field=="clipboard_source_parent" && e.Expected.MatchesNative(22L));
            var moved=Assert.Single(cmd.Intent.Changes,ch=>ch.Target.Field=="order");
            Assert.Equal(70L,moved.Target.Id); Assert.True(moved.Expected.MatchesNative(4+skipped)); Assert.True(moved.Desired.MatchesNative(8+skipped));
        }
        if(rootOnlyFirst)
        {
            Assert.DoesNotContain(cmd.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_source_",StringComparison.Ordinal)); // immutable Ctrl+C, not a live donor write
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_0" && e.Expected.MatchesNative(Map));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_1" && e.Expected.MatchesNative(""));
            Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_3" && e.Expected.MatchesNative(ChildPlan));
        }
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_1" && e.Expected.MatchesNative(0));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_parent_ordinal_3" && e.Expected.MatchesNative(2));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_position_1" && e.Expected.MatchesNative(19));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_position_3" && e.Expected.MatchesNative(23));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_system_2" && e.Expected.MatchesNative(splitSections?8:7));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_contract_0" && e.Expected.MatchesNative(42L));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="clipboard_origin_ordinal_2" && e.Expected.MatchesNative(splitSections && !cross || skippedFamily?4:3));
        var drafts=after.Rows.Where(r=>ids.Contains(r.Id)).Select((r,i)=>r with {Id=-20-i,ParentPositionId=i==1?-20:i==3?-22:null}).ToArray();
        Assert.Equal(after.Totals,Command.PreviewBatchMoney(before,target,roots,drafts)!.Totals);
        Assert.Null(Command.PreviewBatchMoney(before,target,roots,[..drafts[..3],drafts[3] with {ParentPositionId=-20}]));
        if(sameDocument)
        {
            Assert.Null(Command.PreviewBatchMoney(Snapshot(true,false,42,alteredMap:true),target,roots,drafts));
            Assert.Null(Command.PreviewBatchMoney(Snapshot(true,false,42,swapDonors:true),target,roots,drafts));
            Assert.Null(Command.PreviewBatchMoney(Snapshot(true,false,42,staleImage:true),target,roots,drafts));
        }
        SqlWriteExecutionResult Ack(Command c,long[] evidence) => new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=c.EncodeClipboardBatchIdentity(c.Intent,evidence,null)});
        var saved=Ack(cmd,ids);
        var display=cmd.DisplayPlainBatchHistory(after,shown,Session,saved,97)!;
        Assert.True(display.FamilyMoneyVerified); Assert.Equal(ids,display.Ids);
        Assert.Null(cmd.DisplayPlainBatchHistory(after,shown,Session,Ack(cmd,[97,62,91,54]),97));
        Assert.Null(cmd.DisplayPlainBatchHistory(Snapshot(sameDocument,true,(int)owner.ContractId,swappedParents:true),shown,Session,saved,97));
        var remaining=EstimateDeletePreview.TryCreate(after,display.Ids)!;
        Assert.Equal(before.Totals,remaining.Totals); Assert.Equal(before.PositionsInOrder.Select(r=>r.Id),remaining.PositionsInOrder.Select(r=>r.Id));
        var undo=cmd.CreateUndo(Session,saved,Guid.NewGuid(),97); var removed=Ack(undo,ids);
        if(cross || plainFirst && duplicate) Assert.DoesNotContain(undo.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_source_",StringComparison.Ordinal) ||
            e.Target.Field=="clipboard_enclosing_contract");
        var redoRows=undo.DisplayPlainBatchHistory(before,original,Session,removed,97)!.Rows;
        Assert.Equal(new[]{rootOnlyFirst||plainFirst?"":ChildQty,secondRootOnly?"":ChildPlan},redoRows.Select(r=>Assert.Single(r.Children!).Formulas));
        Assert.Equal(after.Totals,Command.PreviewBatchMoney(before,target,redoRows,drafts)!.Totals);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.Contains(undo.CreateRedo(Session,removed,Guid.NewGuid()).Intent.Expectations,e=>e.Target.Field=="clipboard_purchase_3" && e.Expected.MatchesNative(secondRootOnly?(double?)null:0.3d));
    }

    [Theory]
    [InlineData("""{"qty":"=Q19"}""")]
    [InlineData("""{"qty":"=1+3"}""")]
    [InlineData("""{"price":"=0"}""")]
    [InlineData("""{"work_price":"=0"}""")]
    [InlineData("""{"purchase_price":"=0,3"}""")] // no native planned value
    [InlineData("""{"unknown":"=1"}""")]
    [InlineData("""{"qty":"=1+2","qty":"=3"}""")]
    public void UnsupportedOrStaleChildFormulaNeverGetsFirstFamilyProof(string map)
    {
        Assert.Throws<SqlWriteDependencyException>(()=>FormulaParent(Leaf with
            {Formulas="",Children=[new CopiedChild("Хомут","шт",3,""){Formulas=map}]}));
    }

    [Theory]
    [InlineData("""{"qty":"=3","purchase_price":"=4"}""")]
    [InlineData("""{"purchase_price":"=Q19"}""")]
    [InlineData("""{"purchase_price":"=0,3","purchase_price":"=0,3"}""")]
    public void StaleReferencedOrAmbiguousPurchaseCannotSupplyAFamilyPlan(string map) =>
        Assert.Throws<SqlWriteDependencyException>(()=>FormulaParent(Leaf with
            {Formulas="",Children=[new CopiedChild("Хомут","шт",3,""){Formulas=map,FormulaPurchasePrice=0.3m}]}));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedSelectionKeepsLocalSmrFormulaAndComponentParentInOneReceipt(bool formulaOnParent)
    {
        const string work="""{"work_price":"=1+3"}""";
        var proved=Freeze(Leaf with {Formulas=work},Cells(map:work)).Verify(Nonce,Target);
        var parent=Leaf with {Formulas="",Children=[new("Хомут","шт",2,"")]};
        CopiedRow[] rows=formulaOnParent ? [FormulaParent(parent with {Formulas=work}),Leaf with {Formulas=""}] : [parent,proved];
        var cmd=Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,rows,[71,90,71],Guid.NewGuid(),Session);
        var evidence=cmd.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.CatalogItem)
            .ToDictionary(e=>e.Target.Field,e=>e.Expected.Value);
        Assert.Equal(0L,Convert.ToInt64(evidence["clipboard_parent_ordinal_1"]));
        Assert.Equal(work,evidence[formulaOnParent ? "clipboard_formulas_0" : "clipboard_formulas_2"]);
        Assert.Equal(4d,evidence["clipboard_work_price_2"]);
        var drafts=Command.FlattenClipboardGraph(rows).Select((r,i)=>new EstimateRow(RowKind.Position,1,i+1,-2-i,i==1,"",
            r.Name,r.Unit,r.Qty,r.Price,Money.Amount(r.Qty,r.Price),r.PurchasePrice,false,r.Note)
            {SystemId=-1,ParentPositionId=i==1?-2:null,Formulas=r.Formulas,WorkPrice=r.WorkPrice}).ToArray();
        var before=Document(false);
        var money=Assert.IsType<EstimateDocument>(Command.PreviewFirstCatalogMoney(before,Header(-1),rows,drafts,true));
        Assert.Equal(48m,money.Totals.Smr);
        Assert.Null(Command.PreviewFirstCatalogMoney(before,Header(-1),rows,[drafts[0],drafts[1] with {ParentPositionId=-4},drafts[2]],true));
        var ids=new Command.FirstSectionIds(47,[91,92,93]);
        SqlWriteExecutionResult Ack(Command c) => new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,Nonce,[47,91,92,93],independentParent:true)});
        var liveRows=drafts.Select((r,i)=>r with {Id=91+i,SystemId=47,ParentPositionId=i==1?91:null}).ToArray();
        var live=EstimateDeletePreview.Calculate(before with {Systems=1,Positions=3,
            NativeSectionOrders=new Dictionary<int,int?>{[47]=0},NativeSectionSources=new Dictionary<int,long?>{[47]=null},
            NativePositionOrders=liveRows.Select((r,i)=>(r,i)).ToDictionary(x=>x.r.Id,x=>(47,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))},
            [Header(47),..liveRows],true);
        var shown=Empty with {SystemId=47,Name=SqlServerDatabase.FirstSectionName,
            Members=[new(91,null,0,null,false),new(92,91,1,null,false),new(93,null,2,null,false)]};
        Assert.Equal(before.Totals,cmd.PreviewFirstSectionHistory(live,shown,Session,Ack(cmd),ids,false)!.Removed!.Totals);
        Assert.Null(cmd.PreviewFirstSectionHistory(live,shown,Guid.NewGuid(),Ack(cmd),ids,false));
        var undo=cmd.CreateUndo(Session,Ack(cmd),Guid.NewGuid(),ids);
        var restored=undo.PreviewFirstSectionHistory(before,Empty,Session,Ack(undo),ids,true)!.Redo!;
        Assert.Equal("Хомут",Assert.Single(restored[0].Children!).Name);
        Assert.Equal(work,restored[formulaOnParent?0:1].Formulas);
        Assert.Equal(money.Totals,Command.PreviewFirstCatalogMoney(before,Header(-1),restored,drafts,true)!.Totals);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.True(undo.CreateRedo(Session,Ack(undo),Guid.NewGuid()).CreatesFirstSection);
    }

    [Fact]
    public void TwoFormulaFamiliesWithTheSameNamedWorkComponentKeepTheirOwnParentsFormulasAndReceipt()
    {
        const string work="""{"work_price":"=2+2"}""";
        var first=Position(18,7,Map);
        var second=Position(20,7,work) with {SortKey=3};
        EstimateRow Part(EstimateRow parent,int id,decimal qty) => new EstimateRow(RowKind.Position,2,parent.SortKey+1,id,true,"",
            "Монтаж крепления","шт",qty,0,0,null,false,"") {ParentPositionId=parent.Id,SystemId=7};
        var a=Part(first,19,2); var b=Part(second,21,5);
        var sourceRows=new[]{first,a,second,b};
        var familySizes=new Dictionary<EstimateRow,(int,int)>(ReferenceEqualityComparer.Instance){{first,(0,1)},{second,(2,1)}};
        var src=Document(false) with {ContractId=42,Positions=4,Rows=[Header(7),..sourceRows],
            PositionsInOrder=new EstimateReader.OpeningPositions([..sourceRows],true,familySizes),
            NativePositionOrders=sourceRows.ToDictionary(r=>r.Id,r=>(7,r.ParentPositionId,(int?)r.SortKey,(long?)null,(bool?)false))};
        CopiedRow FreezeFamily(EstimateRow root,EstimateRow child) =>
            Command.FirstFormulaOriginal.Capture(Nonce,Source,root.Id,7,Leaf with {Formulas=root.Formulas,
                Children=[new(child.Name,child.Unit,child.Qty,child.Note)]},Cells(),src,root)!.Verify(Nonce,Target);
        var roots=new[]{FreezeFamily(first,a),FreezeFamily(second,b)};
        var command=Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,roots,[71,90,71,90],Guid.NewGuid(),Session);
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field.StartsWith("clipboard_origin_",StringComparison.Ordinal));
        var ev=command.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.CatalogItem)
            .ToDictionary(e=>e.Target.Field,e=>e.Expected.Value);
        Assert.Equal(Map,ev["clipboard_formulas_0"]); Assert.Equal(work,ev["clipboard_formulas_2"]);
        Assert.Equal(0L,Convert.ToInt64(ev["clipboard_parent_ordinal_1"])); Assert.Equal(2L,Convert.ToInt64(ev["clipboard_parent_ordinal_3"]));
        var drafts=sourceRows.Select((r,i)=>r with {Id=-2-i,SystemId=-1,ParentPositionId=r.IsSub?-1-i:null}).ToArray();
        var before=Document(false);
        var projected=Assert.IsType<EstimateDocument>(Command.PreviewFirstCatalogMoney(before,Header(-1),roots,drafts,true));
        Assert.Equal(48m,projected.Totals.Smr); Assert.Equal(0m,projected.Statistics.WorkRows);
        var liveRows=sourceRows.Select((r,i)=>r with {Id=91+i,SystemId=47,ParentPositionId=r.IsSub?90+i:null}).ToArray();
        var live=EstimateDeletePreview.Calculate(before with {Systems=1,Positions=4,
            NativeSectionOrders=new Dictionary<int,int?>{[47]=0},NativeSectionSources=new Dictionary<int,long?>{[47]=null},
            NativePositionOrders=liveRows.Select((r,i)=>(r,i)).ToDictionary(x=>x.r.Id,x=>(47,x.r.ParentPositionId,(int?)x.i,(long?)null,(bool?)false))},
            [Header(47),..liveRows],true);
        Assert.Equal(live.Totals,projected.Totals); Assert.Equal(live.Statistics,projected.Statistics);
        var ids=new Command.FirstSectionIds(47,[91,92,93,94]);
        var shown=Empty with {SystemId=47,Name=SqlServerDatabase.FirstSectionName,
            Members=[new(91,null,0,null,false),new(92,91,1,null,false),new(93,null,2,null,false),new(94,93,3,null,false)]};
        SqlWriteExecutionResult Ack(Command c) => new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(c.Intent,
            c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,Nonce,[47,91,92,93,94],independentParent:true)});
        Assert.Equal(before.Totals,command.PreviewFirstSectionHistory(live,shown,Session,Ack(command),ids,false)!.Removed!.Totals);
        Assert.Null(command.PreviewFirstSectionHistory(live,shown with { Members=[..shown.Members!.Take(3),new(94,91,3,null,false)] },
            Session,Ack(command),ids,false));
        var undo=command.CreateUndo(Session,Ack(command),Guid.NewGuid(),ids);
        var redo=undo.PreviewFirstSectionHistory(before,Empty,Session,Ack(undo),ids,true)!.Redo!;
        Assert.Equal(new[]{Map,work},redo.Select(r=>r.Formulas));
        Assert.Equal(new[]{2m,5m},redo.Select(r=>Assert.Single(r.Children!).Qty));
        Assert.Equal(projected.Totals,Command.PreviewFirstCatalogMoney(before,Header(-1),redo,drafts,true)!.Totals);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void SelectedSectionAndSubsectionUseExactEmittedFamiliesAndResolvedLegacyPicks(bool partial,bool newCatalog)
    {
        // Numbered references are editor picks, not persistent source IDs.
        var resolved=EstimateCellFormula.ResolveInput("=[1]*2",new Dictionary<int,decimal>{[1]=3m},stage:false).Input!;
        Assert.Equal("=(3)*2",resolved);
        var pickMap=System.Text.Json.JsonSerializer.Serialize(new {qty=resolved});
        var header=Header(7);
        var root=Position(18,7,Map);
        EstimateRow Child(EstimateRow parent,int id,int sort)=>new EstimateRow(RowKind.Position,2,sort,id,true,"",
            "Хомут","шт",3,0,0,0.3m,false,""){ParentPositionId=parent.Id,SystemId=parent.SystemId,Formulas=ChildQtyAndPlan};
        var child=Child(root,19,2);
        var subsection=Header(8) with {SortKey=3,ParentSystemId=7};
        var subRoot=Position(20,8,pickMap) with {SortKey=4};
        var otherHeader=Header(9) with {SortKey=5};
        var otherRoot=Position(21,9,Map) with {SortKey=6};
        var otherChild=Child(otherRoot,22,7);
        var positions=new[]{root,child,subRoot,otherRoot,otherChild};
        var source=Document(false) with {ContractId=42,Systems=3,Positions=positions.Length,
            Rows=[header,root,child,subsection,subRoot,otherHeader,otherRoot,otherChild],
            PositionsInOrder=new EstimateReader.OpeningPositions([..positions],true,
                new(ReferenceEqualityComparer.Instance){{root,(0,1)},{subRoot,(2,0)},{otherRoot,(3,1)}}),
            NativeSectionOrders=new Dictionary<int,int?>{[7]=0,[8]=1,[9]=2},
            NativeSectionSources=new Dictionary<int,long?>{[7]=null,[8]=null,[9]=null},
            NativePositionOrders=positions.ToDictionary(r=>r.Id,r=>(r.SystemId,r.ParentPositionId,(int?)r.SortKey,(long?)null,(bool?)false))};
        var emitted=new List<EstimateRow>();
        var selected=EstimateClipboardProjection.Build(source.Rows,r=>r,r=>ReferenceEquals(r,header),emitted.Add);
        Assert.Single(selected); Assert.Same(root,Assert.Single(emitted)); // legacy does not recursively copy subsection headers
        Assert.True(EstimateClipboardProjection.MatchesSelectedSections(source,[header],emitted));
        emitted.Clear();
        selected=EstimateClipboardProjection.Build(source.Rows,r=>r,r=>ReferenceEquals(r,header) || ReferenceEquals(r,subsection) ||
            ReferenceEquals(r,child) || partial && ReferenceEquals(r,otherChild),emitted.Add);
        Assert.Equal(partial?new[]{18,20,22}:new[]{18,20},emitted.Select(r=>r.Id));
        Assert.True(EstimateClipboardProjection.MatchesSelectedSections(source,[header,subsection],emitted));
        Assert.False(EstimateClipboardProjection.MatchesSelectedSections(source,[header,subsection],emitted.Skip(1).ToArray()));
        Assert.False(EstimateClipboardProjection.MatchesSelectedSections(source,[header,subsection],emitted.Reverse<EstimateRow>().ToArray()));
        Assert.False(EstimateClipboardProjection.MatchesSelectedSections(source,[header with {},subsection],emitted));
        var linked=source.NativeSectionSources!.ToDictionary(); linked[8]=90;
        Assert.False(EstimateClipboardProjection.MatchesSelectedSections(source with {NativeSectionSources=linked},[header,subsection],emitted));
        var full=emitted.Take(2).Select((r,i)=>Assert.IsType<Command.FirstFormulaOriginal>(Command.FirstFormulaOriginal.Capture(
            Nonce,Source,r.Id,r.SystemId,selected[i],Cells(),source,r,bindPlainFamily:true)).Verify(Nonce,Target,bindPlainFamily:true)).ToList();
        if(partial)
        {
            var proof=Command.FirstFormulaOriginal.CapturePartial(Nonce,Source,source,[(otherChild,selected[2])]);
            full.Add(Assert.IsType<Command.FirstFormulaOriginal>(proof![selected[2]]).Verify(Nonce,Target,bindPlainFamily:true));
        }
        long[] existingCatalog=partial?[71,90,71,90]:[71,90,71];
        long[] actualCatalog=existingCatalog.Select(id=>id==90 && newCatalog?99: id).ToArray();
        var chosenCatalog=existingCatalog.Select(id=>id==90 && newCatalog?0:id).ToArray();
        var command=newCatalog ? Command.CreateOwnedFirstReviewedClipboard(Nonce,Empty,full,chosenCatalog,Guid.NewGuid(),Session) :
            Command.CreateOwnedFirstClipboardFamilies(Nonce,Empty,full,chosenCatalog,Guid.NewGuid(),Session);
        var evidence=command.Intent.Expectations.Where(e=>e.Target.Field.StartsWith("clipboard_",StringComparison.Ordinal)).ToDictionary(e=>e.Target.Field,e=>e.Expected);
        Assert.True(evidence["clipboard_formulas_2"].MatchesNative(pickMap));
        Assert.True(evidence["clipboard_parent_ordinal_1"].MatchesNative(0));
        if(partial)
        {
            Assert.False(evidence.ContainsKey("clipboard_parent_ordinal_3"));
            Assert.True(evidence["clipboard_partial_parent_3"].MatchesNative(21));
        }
        var ids=new Command.FirstSectionIds(47,partial?[91L,92,93,94]:[91L,92,93],newCatalog?actualCatalog:null);
        SqlWriteExecutionResult Ack(Command c,Command.FirstSectionIds wire)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=c.EncodeFirstSectionIdentity(c.Intent,wire)});
        var undo=command.CreateUndo(Session,Ack(command,ids),Guid.NewGuid(),ids);
        Assert.Throws<InvalidOperationException>(()=>undo.CreateRedo(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var redo=undo.CreateRedo(Session,Ack(undo,ids),Guid.NewGuid());
        Assert.True(redo.CreatesFirstSection);
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="clipboard_formulas_2" && e.Expected.MatchesNative(pickMap));
        var dynamicMap="""{"qty":"=[1]*2"}""";
        Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch(dynamicMap,true,6d,0.3d,3d,4d));
        Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch("""{"qty":"=@18*2"}""",true,6d,0.3d,3d,4d));
        var ui=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("BuildClipboardFromSelection(emitted.Add)",ui);
        Assert.Contains("EstimateClipboardProjection.MatchesSelectedSections",ui);
        Assert.Contains("if(headerCopy && formulas?.Count!=picked.Count) familyShape=EstimateClipboardProjection.FamilyShape.Unproven;",ui);
    }

    [Theory]
    [InlineData("""{"qty":"=A1+1"}""")]
    [InlineData("""{"price":"=0.1+0.1"}""")]
    [InlineData("""{"purchase_price":"=3/0"}""")]
    [InlineData("""{"qty":"=2*3","qty":"=2*3"}""")]
    [InlineData("""{"qty":"=2*3","area_manual":"=1+2"}""")]
    [InlineData("""{"work_price":"=2+2"}""")]
    public void RejectsNonLocalAmbiguousOrStaleFormulaMaps(string badMap) =>
        Assert.Throws<SqlWriteDependencyException>(()=>Freeze(Leaf with {Formulas=badMap}).Verify(Nonce,Target));

    [Fact]
    public void RoundedStaleOrReboundEvidenceCannotPromoteTextOrAChildToAFrozenFormula()
    {
        Assert.False(Command.SupportsFirstClipboard(Empty,[Leaf])); // Raw clipboard DTO or foreign TSV is not evidence.
        Assert.Throws<SqlWriteDependencyException>(()=>Freeze(cells:Cells(Math.BitIncrement(0.3d))).Verify(Nonce,Target));
        Assert.Throws<SqlWriteDependencyException>(()=>Freeze(cells:Cells(map:Map.Replace("=2*3","=3+3"))).Verify(Nonce,Target));
        Assert.Throws<SqlWriteDependencyException>(()=>Freeze().Verify(Guid.NewGuid().ToString("N"),Target));
        Assert.Throws<SqlWriteDependencyException>(()=>Freeze().Verify(Nonce,Target with {ProtocolEpoch=Guid.NewGuid()}));
        Assert.Throws<SqlWriteDependencyException>(()=>Freeze().Verify(Nonce,Target with {Locked=true}));
        var missing=Cells();missing.Remove((18,"work_price"));
        Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,Leaf,missing));
        Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source with {Locked=true},18,7,Leaf,Cells()));
        Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,9,Leaf,Cells()));
        var child=Leaf with {Children=[new("Деталь","шт",2,"")]};
        Assert.Null(Command.FirstFormulaOriginal.Capture(Nonce,Source,18,7,child,Cells()));
        var proof=Freeze().Verify(Nonce,Target);
        Assert.False(Command.SupportsFirstClipboard(Empty,[proof with {Price=0.4m}]));
        Assert.False(Command.SupportsFirstClipboard(Empty,[proof with {Formulas=Map+" "}]));
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty,[proof with {Children=child.Children},child]));
        Assert.False(Command.SupportsFirstClipboardFamilies(Empty,[proof,child]));
        Assert.False(Command.SupportsFirstClipboard(Empty,[proof,Leaf with {Name="Монтаж насоса",Formulas=""}]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.CreateOwnedFirstClipboard(Guid.NewGuid().ToString("N"),
            Empty,[proof],[71],Guid.NewGuid(),Session));
    }

    [Fact]
    public void RealClipboardFreezesOnlyCompleteFlatRootsAndValidatesArithmeticOnThePasteWorker()
    {
        var copy=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("familyShape!=EstimateClipboardProjection.FamilyShape.Unproven && _scopedStructureIdentity",copy);
        Assert.Contains("FirstFormulaOriginal.Capture(nonce",copy);
        Assert.True(copy.IndexOf("Clipboard.SetDataObject(data, true)",StringComparison.Ordinal) <
            copy.IndexOf("ClipboardFirstFormulas=formulas",StringComparison.Ordinal));
        var paste=AppResourceSource.ReadSource("EstimateView.ExcelClipboard.cs");
        Assert.Contains("internalCopy ? ClipboardFirstFormulas : null",paste);
        Assert.Contains("ReferenceEquals(formulaOriginals,ClipboardFirstFormulas)",paste);
        Assert.Contains("frozen[i]=original.Verify(nonce,empty.Identity,bindPlainFamily:complete)",paste);
        Assert.Contains("frozen.All(formulaOriginals.ContainsKey)",paste);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission,cellOutcome:result=>outcome=result",paste);
    }
}
