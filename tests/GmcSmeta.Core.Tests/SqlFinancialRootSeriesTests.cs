using System.Data;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFinancialRootSeriesTests
{
    private const string Raw = " { \"qty\":\"=2*4\", \"work_price\":\"=5*2\" } ";
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);

    private static SqlMaterialMarkupOriginal Operand(Guid epoch,long id,double sale=12,double plan=4,
        string? formulas=Raw,long? procurement=null,double? fact=null)
    {
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(long),typeof(double),typeof(long)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(epoch,22L,19L,"root"+id,"m",DBNull.Value,sale,"KP","system","",plan,
            (object?)formulas??DBNull.Value,procurement??(id+500), (object?)fact??DBNull.Value,id);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var identity=new SqlNoteWriteBaseline(reader,10,id,schema32Fixture:true);
        return new SqlMaterialMarkupOriginal(
            new SqlPurchasePriceOriginal(identity,V(sale),V(formulas),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(identity,V(plan),V(formulas),SqlPositionNumericField.PurchasePrice),
            procurement??(id+500),V(fact));
    }

    private static (SqlFinancialGraphOriginal Original,Dictionary<long,SqlMaterialMarkupOriginal> Operands) Basis()
    {
        var epoch=Guid.NewGuid();
        var identity=new SqlSectionIdentity(10,19,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void C(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        C(SqlWriteEntity.Object,19,"archived",false);C(SqlWriteEntity.Contract,10,"name","KP");
        C(SqlWriteEntity.Contract,10,"kind","kp");C(SqlWriteEntity.Contract,10,"stage_of",null);
        C(SqlWriteEntity.System,22,"contract_id",10L);C(SqlWriteEntity.System,22,"stage_sys_src",null);
        C(SqlWriteEntity.System,22,"name","system");
        var operands=new Dictionary<long,SqlMaterialMarkupOriginal>();
        foreach(long id in new[]{3L,4L,5L})
        {
            operands[id]=Operand(epoch,id);
            void Put(string f,object? value)=>C(SqlWriteEntity.Position,id,f,value);
            Put("system_id",22L);Put("parent_id",null);Put("stage_src",null);Put("out_of_kp",false);
            Put("name","root"+id);Put("unit","m");Put("price",12d);Put("purchase_price",4d);
            Put("qty",8d);Put("formulas",Raw);
        }
        return (new(Guid.NewGuid().ToString("N"),identity,new(10,cells)){EstimateCells=true},operands);
    }

    private static SqlWriteReceipt Receipt(SqlFinancialGraphCommand c)=>new(c.Intent,
        c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand c)=>new(SqlWriteExecutionState.ConfirmedApplied,Receipt(c));

    [Fact]
    public void MixedNativeRootsRetainProcurementAndRawFormulaWitnessAndOwnInverse()
    {
        var (basis,operands)=Basis();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands);
        Assert.NotNull(series);
        Assert.True(series.CanReserve(basis,3,"purchase_price"));
        Assert.False(series.CanReserve(basis with {},3,"purchase_price"));
        Assert.False(series.TryLiteral(basis,3,"purchase_price","=1+2",out _));
        Assert.False(series.TryLiteral(basis,3,"purchase_price","4",out _));
        Assert.True(series.TryLiteral(basis,3,"purchase_price","9",out var a));
        var session=Guid.NewGuid();
        var first=series.Prepare(basis,3,"purchase_price","9",Guid.NewGuid(),session);
        Assert.True(first.IsAddressedFinancialRoot);
        Assert.Equal(a,Assert.Single(SqlLinkedFinancialGraph.Changes(basis.Graph,first.ExpectedGraph)));
        Assert.True(series.OwnsCommand(first,basis,3,"purchase_price"));
        Assert.True(series.OwnsReceipt(first,Receipt(first),session));
        Assert.False(series.OwnsReceipt(first,Receipt(first),Guid.NewGuid()));
        Assert.Equal(V(9d),first.OwnFinancialRootValue(Receipt(first),session)!.After);
        Assert.Equal(V(Raw),first.ExpectedGraph.Cells[P(3,"formulas")]);
        Assert.Contains(first.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,503,"cost_price") && e.Expected.Value is null);
        Assert.DoesNotContain(first.Intent.Expectations,e=>e.Target.Field=="financial_graph");
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,4,"price","18",Guid.NewGuid(),session,first));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,3,"price","18",Guid.NewGuid(),session,first,Confirm(first)));
        Assert.Throws<SqlWriteDependencyException>(()=>series.Prepare(basis,4,"price","18",Guid.NewGuid(),Guid.NewGuid(),first,Confirm(first)));
        var second=series.Prepare(basis,4,"price","18",Guid.NewGuid(),session,first,Confirm(first));
        Assert.Same(first.ExpectedGraph,second.Original.Graph);
        Assert.Equal(V(9d),second.ExpectedGraph.Cells[P(3,"purchase_price")]);
        Assert.Equal(V(18d),second.ExpectedGraph.Cells[P(4,"price")]);
        var left=first.PrepareScope(first.Intent);var right=second.PrepareScope(second.Intent);
        Assert.InRange(left.Requests.Count,1,100);Assert.InRange(right.Requests.Count,1,100);
        Assert.False(left.ConflictsWith(right));
        Assert.True(left.ConflictsWith(left));
        Assert.True(SqlLinkedFinancialGraph.Same(second.ExpectedGraph,new SqlLinkedFinancialGraph.Snapshot(10,second.ExpectedGraph.Cells.ToDictionary())));
        var inverse=second.CreateInverse(session,Confirm(second),Guid.NewGuid());
        Assert.True(inverse.IsAddressedFinancialRoot);
        Assert.Equal(V(12d),inverse.OwnFinancialRootValue(Receipt(inverse),session)!.After);
        Assert.True(SqlLinkedFinancialGraph.Same(first.ExpectedGraph,inverse.ExpectedGraph));
        Assert.DoesNotContain(inverse.Intent.Changes,c=>c.Target.Id==3);
        Assert.Equal(V(Raw),inverse.ExpectedGraph.Cells[P(4,"formulas")]);
    }

    [Fact]
    public void ExactOwnFifoAndNativeTerminalOperandsAreBothNecessaryForReadback()
    {
        var (basis,operands)=Basis();
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands)!;
        var session=Guid.NewGuid();var epoch=basis.Identity.ProtocolEpoch;
        var first=series.Prepare(basis,3,"purchase_price","9",Guid.NewGuid(),session);
        var second=series.Prepare(basis,4,"price","18",Guid.NewGuid(),session,first,Confirm(first));
        var writes=new[]{(first,Receipt(first)),(second,Receipt(second))};
        var changed=new Dictionary<long,SqlMaterialMarkupOriginal>
        {
            [3]=Operand(epoch,3,plan:9),[4]=Operand(epoch,4,sale:18)
        };
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,12,1,7);
        SqlWriteNotification Event(SqlWriteReceipt r,long version)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,version);
        var events=new[]{Event(writes[0].Item2,11),Event(writes[1].Item2,12)};
        var page=new SqlWriteFeedPage(end,events);
        SqlFinancialGraphOriginal? Read(SqlWriteFeedPage actual,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? current=null,SqlWriteFeedCursor? cursor=null,
            bool terms=true,bool roots=true)=>
            SqlFinancialGraphCommand.AfterOwnFinancialRootSeries(basis,writes,current??changed,session,floor,actual,cursor??end,
                ()=>terms,r=>roots && r.SequenceEqual(new[]{(3L,503L),(4L,504L)}));
        var terminal=Read(page);Assert.NotNull(terminal);
        Assert.Same(second.ExpectedGraph,terminal.Graph);
        var next=series.AdvanceOwn(terminal,writes,changed,session);Assert.NotNull(next);
        Assert.True(next.CanReserve(terminal,5,"price"));
        Assert.True(next.CanReserve(terminal,3,"purchase_price"));
        Assert.Equal(V(9d),next.Operands[3].Plan.Price);Assert.Equal(V(4d),series.Operands[3].Plan.Price);
        Assert.Null(Read(new(end,events.Reverse())));
        Assert.Null(Read(new(end,events,silentJournalEntries:true)));
        Assert.Null(Read(new(end,[events[0],Event(writes[1].Item2,11)])));
        Assert.Null(Read(page,cursor:new(epoch,13,1,7)));
        Assert.Null(Read(page,terms:false));Assert.Null(Read(page,roots:false));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3],[4]=Operand(epoch,4,sale:18,fact:1)}));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3],[4]=Operand(epoch,4,sale:18,formulas:"{}")}));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3],[4]=Operand(epoch,4,sale:17)}));
        Assert.Null(Read(page,new Dictionary<long,SqlMaterialMarkupOriginal>{[3]=changed[3]}));
    }

    [Fact]
    public void ActualFormulaKeyOrFactOrInboundLinkDoesNotGetLiteralCapability()
    {
        var (basis,operands)=Basis();var epoch=basis.Identity.ProtocolEpoch;
        var cells=basis.Graph.Cells.ToDictionary();
        const string saleFormula="{\"price\":\"=2*6\",\"qty\":\"=2*4\"}";
        cells[P(3,"formulas")]=V(saleFormula);operands[3]=Operand(epoch,3,formulas:saleFormula);
        operands[4]=Operand(epoch,4,fact:2);
        cells[P(9,"parent_id")]=V(5L);
        basis=basis with {Graph=new(10,cells)};
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,operands);
        Assert.NotNull(series);
        Assert.False(series.CanReserve(basis,3,"price"));
        Assert.True(series.CanReserve(basis,3,"purchase_price"));
        Assert.False(series.CanReserve(basis,4,"purchase_price"));
        Assert.False(series.CanReserve(basis,5,"price"));
        Assert.Null(SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis with {Identity=basis.Identity with {Locked=true}},operands));
        Assert.Null(SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis with {Identity=basis.Identity with {CompanyId=null}},operands));
    }
}
