using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActQuantityPeerEvidenceTests
{
    [Fact]
    public void OneFormulaBudgetGuardsOrdinaryPeerAndExtraRowsBeforeQuantityDml()
    {
        const string relative="src/GmcSmeta.Core/Db/SqlActQuantityCommand.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        var apply=source[source.IndexOf("public SqlWriteReceipt Apply(",StringComparison.Ordinal)..];
        Assert.Contains("PeerEvidenceRowBudget(ids.Length,fullFormulaScope,fixedFormulaTargets:fixedFormulaTargets)",source);
        Assert.Contains("PeerEvidenceRowBudget(rows,fullFormulaScope,fixedFormulaTargets)",source);
        var retained=source.IndexOf("otherLines.Add(ReadOtherLine(reader,contractId,formulaBudget))",StringComparison.Ordinal);
        var countGuard=source.IndexOf("if(otherLines.Count>=peerRowBudget)",StringComparison.Ordinal);
        Assert.True(countGuard>=0 && countGuard<retained);
        Assert.Contains("if(rows.Count==ids.Length",source);
        var read=apply.IndexOf("var current=Read(conn,tx,",StringComparison.Ordinal);
        Assert.True(read>=0 && read<apply.IndexOf("SqlActChargeCommand.ApplySelected(conn,tx,",StringComparison.Ordinal));
        Assert.True(read<apply.IndexOf("SqlServerActs.TryApplyPlainQuantityBatch(conn,tx,",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(63,true)]
    [InlineData(64,true)]
    [InlineData(65,false)]
    public void FullRestRateWitnessRejectsSentinelBeforeReturningAnyRates(int count,bool fits)
    {
        const int cap=SqlActQuantityCommand.MaxFullRestActRates;
        using var contract=new DataTable();
        for(var i=0;i<4;i++) contract.Columns.Add(null,typeof(double));
        contract.Rows.Add(10d,DBNull.Value,1d,2d);
        using var acts=new DataTable();
        foreach(var type in new[] {typeof(long),typeof(bool),typeof(bool),typeof(long),
            typeof(double),typeof(double),typeof(double),typeof(double)})
            acts.Columns.Add(null,type);
        for(var i=1;i<=count;i++)
            acts.Rows.Add((long)i,false,false,-1L,10d,DBNull.Value,1d,Math.BitIncrement(2d));
        using var reader=new DataTableReader([contract,acts]);
        Assert.Contains("SELECT TOP (65)",SqlContractDiscountCommand.RatesSql(maxActRows:cap));
        Assert.DoesNotContain("SELECT TOP",SqlContractDiscountCommand.RatesSql());
        if(!fits)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>
                SqlContractDiscountCommand.ReadRatesResult(reader,default,maxActRows:cap));
            return;
        }
        var result=SqlContractDiscountCommand.ReadRatesResult(reader,default,maxActRows:cap);
        Assert.Equal(Enumerable.Range(1,count).Select(i=>(long)i),result.Acts.Select(act=>act.Id));
        Assert.All(result.Acts,act=>
        {
            Assert.Null(act.Money.Smr);
            Assert.Equal(Math.BitIncrement(2d),act.Money.Pnr);
        });
    }

    [Fact]
    public void NativeFormulaResultSetsUseOnlyTheDefaultBufferedReaderPath()
    {
        const string relative="src/GmcSmeta.Core/Db/SqlActQuantityCommand.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        var cancellation=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlReadCancellation.cs"));
        Assert.Contains("SqlReadCancellation.ExecuteReader(cmd, token)",source);
        Assert.Contains("CommandBehavior behavior=CommandBehavior.Default",cancellation);
        Assert.Contains("command.ExecuteReaderAsync(behavior,token)",cancellation);
        Assert.Contains("command.ExecuteReader(behavior)",cancellation);
        foreach(var ordinal in new[] {9,6,5})
            Assert.Contains($"ReadBoundedFormula(reader,{ordinal},formulaBudget,alreadyBuffered:true)",source);
        Assert.Equal(3,source.Split("CASE WHEN DATALENGTH(al.qty_formula)<=@formulaBytes THEN al.qty_formula END",
            StringSplitOptions.None).Length-1);
        Assert.Contains("Value=MaxFormulaCharacters*sizeof(char)",source);
        var peerGuard=source.IndexOf("if(reader.FieldCount!=9 || reader.GetInt32(8)!=0)",StringComparison.Ordinal);
        Assert.True(peerGuard>=0 && peerGuard<source.IndexOf("otherLines.Add(ReadOtherLine(reader,contractId,formulaBudget))",StringComparison.Ordinal));
        Assert.Contains("formula=ReadBoundedFormula(reader,9,formulaBudget,alreadyBuffered:true) ??",source);
        Assert.Contains("if(formula is null || (!ActQuantityInput.MatchesIndependentFormula",source);
    }

    [Theory]
    [InlineData(1023,true)]
    [InlineData(1024,true)]
    [InlineData(1025,false)]
    public void FormulaLengthIsProbedBeforeMaterialization(int characters,bool fits) =>
        CheckFormula(characters,0,fits);

    [Theory]
    [InlineData(1023,false)]
    [InlineData(1024,true)]
    [InlineData(1025,true)]
    public void FormulaUsesRemainingBytesAcrossResultSets(int remaining,bool fits) =>
        CheckFormula(1024,remaining,fits);

    [Theory]
    [InlineData(1023,0,true)]
    [InlineData(1024,0,true)]
    [InlineData(1025,0,false)]
    [InlineData(1024,1023,false)]
    [InlineData(1024,1024,true)]
    [InlineData(1024,1025,true)]
    public void BufferedFormulaChargesExactUtf16WithoutACharacterArrayProbe(int characters,int remaining,bool fits) =>
        CheckFormula(characters,remaining,fits,alreadyBuffered:true);

    private static void CheckFormula(int characters,int remaining,bool fits,bool alreadyBuffered=false)
    {
        var budget=new SqlFeedProjectionBudget();
        if(remaining>0)
        {
            for(var used=SqlWriteBinaryCodec.MaxPayloadBytes/2-remaining;used>0;)
            {
                var chunk=Math.Min(used,SqlWriteBinaryCodec.MaxTextLength);
                budget.Charge(chunk);
                used-=chunk;
            }
        }
        var reader=DispatchProxy.Create<IDataRecord,FormulaRecord>();
        var fake=(FormulaRecord)reader;
        fake.Value="@🙂" + new string('я',characters-4) + " ";
        var before=budget.Bytes;
        if(!fits)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>SqlActQuantityCommand.ReadBoundedFormula(reader,0,budget,alreadyBuffered));
            Assert.Equal(before,budget.Bytes);
            Assert.Equal(alreadyBuffered ? 1 : 0,fake.StringReads);
        }
        else
        {
            Assert.Equal(fake.Value,SqlActQuantityCommand.ReadBoundedFormula(reader,0,budget,alreadyBuffered));
            Assert.Equal(1,fake.StringReads);
            Assert.Equal(before+2L*characters,budget.Bytes);
        }
        Assert.Equal(alreadyBuffered ? 0 : 1,fake.Probes);
        var after=budget.Bytes;
        var reads=fake.StringReads;
        fake.Value=null;
        Assert.Null(SqlActQuantityCommand.ReadBoundedFormula(reader,0,budget,alreadyBuffered));
        Assert.Equal(alreadyBuffered ? 0 : 1,fake.Probes);
        Assert.Equal(reads,fake.StringReads);
        fake.Value="";
        Assert.Equal("",SqlActQuantityCommand.ReadBoundedFormula(reader,0,budget,alreadyBuffered));
        Assert.Equal(alreadyBuffered ? 0 : 2,fake.Probes);
        Assert.Equal(after,budget.Bytes);
    }

    public class FormulaRecord : DispatchProxy
    {
        public string? Value;
        public int Probes;
        public int StringReads;
        protected override object? Invoke(MethodInfo? method,object?[]? args) => method?.Name switch
        {
            nameof(IDataRecord.IsDBNull) => Value is null,
            nameof(IDataRecord.GetChars) => Probe(args!),
            nameof(IDataRecord.GetString) => ReadString(),
            _ => throw new NotSupportedException()
        };
        private long Probe(object?[] args) { Assert.Null(args[2]); Probes++; return Value!.Length; }
        private string ReadString() { StringReads++; return Value!; }
    }

    [Theory]
    [InlineData(0,false,0,33333)]
    [InlineData(72,false,0,33213)]
    [InlineData(1,false,2,33330)]
    [InlineData(10000,true,0,13332)]
    [InlineData(10000,true,20000,6666)]
    public void PeerRowsReserveMandatoryOrdinaryAndDigestTargets(int rows,bool full,int historical,int expected)
    {
        var budget=SqlActQuantityCommand.PeerEvidenceRowBudget(rows,full,historical);
        Assert.Equal(expected,budget);
        var mandatory=(full?6L:5L)*rows+historical+(full?1:0)+1;
        Assert.True(mandatory+3L*budget<=SqlWriteBinaryCodec.MaxItems);
        Assert.True(mandatory+3L*(budget+1)>SqlWriteBinaryCodec.MaxItems);
    }

    [Theory]
    [InlineData("sum",false)]
    [InlineData("pos",false)]
    [InlineData("sum",true)]
    public void FullFormulaGraphReservesExactFixedTargetsBeforePlanning(string mode,bool signedPeer)
    {
        const long act=10,position=31;
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","MAIN","","1",
            date,date,date,mode,"main",null,"",null,false)
            {LinkedInitialNet=signedPeer ? """{"Year":2026,"StartNet":125.51,"YearNet":50.10}""" : null};
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var header=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(flags).Single().Invoke(
            [scope,act,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
        if(signedPeer)
            typeof(SqlActChargeOriginal).GetProperty("OrdinaryInitialSignedPeer",flags)!.SetValue(header,"exact peer digest");
        SqlActQuantityCommand.Row[] rows=
        [
            new(act,position,3,SqlWriteValue.From(4d),SqlWriteValue.From(10d),
                SqlWriteValue.From(15d),SqlWriteValue.From(12d),"",14d,11d),
            new(act,position+1,3,SqlWriteValue.From(8d),SqlWriteValue.From(20d),
                SqlWriteValue.From(16d),SqlWriteValue.From(13d),"@31*2")
        ];
        var session=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        SqlActQuantityCommand Build(int peerCount)
        {
            var peers=Enumerable.Range(0,peerCount).Select(i=>new SqlActQuantityCommand.OtherLine(
                1000L+i,1000L+i,position,SqlWriteValue.From(0.000002d))).ToArray();
            var graph=new SqlActQuantityCommand.Original(header,rows,peers,true,
                mode=="pos"?SqlWriteValue.From(148d):null);
            return SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,graph,Guid.NewGuid(),session,
                [new(position,5m,"",false)],Guid.NewGuid());
        }
        // Capture the exact existing intent shape, including distinct header
        // targets and historical rates; +1 is the nonempty peer digest.
        var fixedTargets=Build(0).Intent.Expectations.Count+1;
        var atLimit=(SqlWriteBinaryCodec.MaxItems-fixedTargets)/3;
        var overflow=Assert.Throws<SqlWriteDependencyException>(()=>Build(atLimit+1));
        Assert.Contains("exact receipt target budget",overflow.Message);
        var allowed=Build(atLimit);
        Assert.Equal(fixedTargets+3*atLimit,allowed.Intent.Expectations.Count);
        Assert.Contains(allowed.Intent.Changes,c=>c.Target==rows[1].Target && c.Desired.Equals(SqlWriteValue.From(10d)));
        Assert.Contains(allowed.Intent.Changes,c=>c.Target==rows[1].FormulaTarget && c.Desired.Equals(SqlWriteValue.From("@31*2")));
        Assert.Contains(allowed.Intent.Changes,c=>c.Target==rows[0].HistoricalWorkTarget && c.Desired.Equals(SqlWriteValue.From(11d)));
    }

    [Theory]
    [InlineData(9,true)]
    [InlineData(10,false)]
    [InlineData(null,false)]
    public void PeerLineRequiresExactPhysicalContractBeforeRetainingNativeEvidence(int? owner,bool fits)
    {
        using var rows=new DataTable();
        foreach(var type in new[]{typeof(long),typeof(long),typeof(long),typeof(double),
            typeof(double),typeof(double),typeof(string),typeof(long)})
            rows.Columns.Add(null,type);
        var price=Math.BitIncrement(15d);
        rows.Rows.Add(11L,22L,33L,2d,price,DBNull.Value,"=2 ",owner is int id ? (object)(long)id : DBNull.Value);
        using var reader=rows.CreateDataReader();
        Assert.True(reader.Read());
        var budget=new SqlFeedProjectionBudget();
        if(!fits)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>SqlActQuantityCommand.ReadOtherLine(reader,9,budget));
            Assert.Equal(0L,budget.Bytes);
            return;
        }
        var peer=SqlActQuantityCommand.ReadOtherLine(reader,9,budget);
        Assert.Equal(new SqlActQuantityCommand.OtherLine(11,22,33,SqlWriteValue.From(2d),
            SqlWriteValue.From(price),SqlWriteValue.From(null),SqlWriteValue.From("=2 ")),peer);
        Assert.Equal(6L,budget.Bytes);
    }

    [Fact]
    public void PeerQueryCannotFilterOutForeignOrOrphanActsBeforeNativeValidation()
    {
        const string relative="src/GmcSmeta.Core/Db/SqlActQuantityCommand.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("THEN al.qty_formula END,a.contract_id,",source);
        Assert.Contains("CASE WHEN DATALENGTH(al.qty_formula)>@formulaBytes THEN 1 ELSE 0 END",source);
        Assert.Contains("FROM dbo.act_lines al LEFT JOIN dbo.acts a ON a.id=al.act_id",source);
        Assert.Contains("WHERE (al.act_id IS NULL OR al.act_id<>@act)",source);
        Assert.DoesNotContain("WHERE a.contract_id=@cid AND a.id<>@act",source);
        Assert.Contains("otherLines.Add(ReadOtherLine(reader,contractId,formulaBudget))",source);
    }

    [Fact]
    public void SamePeerQuantityDoesNotHideNativeHistoricalCollateralEdits()
    {
        var peer=new SqlActQuantityCommand.OtherLine(11,22,33,SqlWriteValue.From(2d),
            SqlWriteValue.From(15d),SqlWriteValue.From(12d),SqlWriteValue.From(null));
        Assert.Equal(peer,peer with {});
        Assert.NotEqual(peer,peer with {HistoricalPrice=SqlWriteValue.From(Math.BitIncrement(15d))});
        Assert.NotEqual(peer,peer with {HistoricalWorkPrice=SqlWriteValue.From(null)});
        Assert.NotEqual(peer,peer with {Formula=SqlWriteValue.From("")});
        Assert.NotEqual(peer,peer with {Formula=SqlWriteValue.From("2")});
    }

    [Theory]
    [InlineData(4d, 0d, true, true)]
    [InlineData(10d, 0d, false, true)]
    [InlineData(10d, 7d, false, false)]
    public void OrdinaryFullRestUsesExistingTerminalGraphForChangedChargeOnlyAndUnchangedIntents(
        double quantity,double charge,bool writesQuantity,bool writesCharge)
    {
        const long act=10,position=31;
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","MAIN","","1",
            date,date,date,"sum","main",null,"",null,false);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var constructor=typeof(SqlActChargeOriginal).GetConstructors(flags).Single();
        SqlActChargeOriginal Charge(SqlActChargeField field)=>(SqlActChargeOriginal)constructor.Invoke(
            [scope,act,field,SqlWriteValue.From(charge),false,Array.Empty<SqlWriteValue>(),null,null]);
        var header=Charge(SqlActChargeField.Pnr);
        var row=new SqlActQuantityCommand.Row(act,position,3,SqlWriteValue.From(quantity),
            SqlWriteValue.From(10d),SqlWriteValue.From(15d),SqlWriteValue.From(12d),"",15d,12d);
        var graph=new SqlActQuantityCommand.Original(header,[row],[],true,null);
        var balance=new SqlActQuantityCommand.FullRestOriginal(7m,7m,7m,
            [new(11,0m,0m,0m)],Enum.GetValues<SqlActChargeField>().Select(Charge).ToArray());
        var nonce=Guid.NewGuid().ToString("N");
        var session=Guid.NewGuid();
        var command=SqlActQuantityCommand.CreateFullRestOwnedSchema32(nonce,graph,balance,
            Guid.NewGuid(),session,Guid.NewGuid());

        Assert.False(command.IsStructural);
        Assert.True(command.RequiresTerminalGraph);
        var changed=command.Intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
        Assert.Equal(writesQuantity,changed.Any(c=>c.Target==row.Target));
        Assert.Equal(writesCharge,changed.Any(c=>c.Target==SqlActChargeCommand.Target(header)));
        SqlWriteExecutionResult Confirm(SqlActQuantityCommand step)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(step.Intent,step.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        if(changed.Length==0)
            Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,Confirm(command),Guid.NewGuid()));
        else
        {
            var undo=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
            Assert.True(undo.RequiresTerminalGraph);
            Assert.All(undo.Intent.Changes,c=>Assert.Contains(command.Intent.Changes,original=>
                original.Target==c.Target && original.Expected.Equals(c.Desired) && original.Desired.Equals(c.Expected)));
            var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
            Assert.True(redo.RequiresTerminalGraph);
            Assert.Equal(command.Intent.Changes,redo.Intent.Changes);
        }
        var normal=SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,graph,Guid.NewGuid(),session,
            [new(position,5m,"",false)],Guid.NewGuid());
        Assert.False(normal.RequiresTerminalGraph);
    }

    [Fact]
    public void FullRestChecksNativeDependentMoneyAfterQuantityOrChargeOnlyWrites()
    {
        const string relative="src/GmcSmeta.Core/Db/SqlActQuantityCommand.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("SqlContractDiscountCommand.RatesSql(maxActRows:MaxFullRestActRates)",source);
        Assert.Contains("SqlContractDiscountCommand.ReadRatesResult(reader,token,maxActRows:MaxFullRestActRates)",source);
        var apply=source.IndexOf("public SqlWriteReceipt Apply(",StringComparison.Ordinal);
        Assert.True(apply>=0);
        var route=source[apply..];
        var charges=route.IndexOf("SqlActChargeCommand.ApplySelected(conn,tx,fullRest.Charges,intent,",StringComparison.Ordinal);
        var chargeOnly=route.IndexOf("if(!wroteQuantity && !chargeChanges.Any(change=>!change.Before.Equals(change.After)) && !recordReceipt)",StringComparison.Ordinal);
        var audit=route.IndexOf("SqlServerActs.LogQuantityBatch(conn,tx",StringComparison.Ordinal);
        var journal=route.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent",StringComparison.Ordinal);
        var proof=route.IndexOf("RequireFullRestMoney(current.RestMoneyDigest,after.RestMoneyDigest)",StringComparison.Ordinal);
        var receipt=route.IndexOf("return Receipt(intent,current,after",StringComparison.Ordinal);
        Assert.True(charges>=0 && chargeOnly>charges && audit>chargeOnly && journal>audit && proof>journal && receipt>proof);
        Assert.Contains("if(wroteQuantity)\n            SqlServerActs.LogQuantityBatch",route.Replace("\r\n","\n",StringComparison.Ordinal));
    }

    [Fact]
    public void FullRestNativeWitnessGuardsPeersAndContractButAllowsOwnConfirmedAmounts()
    {
        var selected=new SqlContractDiscountCommand.ActRate(1,false,false,-1,0d)
            { Money=new(1d,2d,3d) };
        var peer=new SqlContractDiscountCommand.ActRate(2,true,false,-1,0d)
            { Money=new(10d,null,30d) };
        var contract=new SqlContractDiscountCommand.DependentMoney(100d,200d,300d);
        string Capture(SqlContractDiscountCommand.DependentMoney money,params SqlContractDiscountCommand.ActRate[] acts) =>
            SqlActQuantityCommand.FullRestMoneyDigest(1,(0d,acts,money));

        var basis=Capture(contract,selected,peer);
        SqlActQuantityCommand.RequireFullRestMoney(basis,Capture(contract,
            selected with { Money=new(90d,200d,270d) },peer));
        Assert.Throws<InvalidDataException>(()=>SqlActQuantityCommand.RequireFullRestMoney(
            basis,Capture(contract,selected,peer with { Money=peer.Money with { Smr=Math.BitIncrement(10d) } })));
        Assert.Throws<InvalidDataException>(()=>SqlActQuantityCommand.RequireFullRestMoney(
            basis,Capture(contract,selected,peer with { Money=peer.Money with { Transport=0d } })));
        Assert.Throws<InvalidDataException>(()=>SqlActQuantityCommand.RequireFullRestMoney(
            basis,Capture(contract with { Pnr=301d },selected,peer)));
        Assert.Throws<InvalidDataException>(()=>SqlActQuantityCommand.RequireFullRestMoney(
            basis,Capture(contract,selected)));
    }

    [Fact]
    public void ReceiptRatesUseFrozenNativeSourcesAndRestoreHistoricalRates()
    {
        var row=new SqlActQuantityCommand.Row(7,31,3,
            SqlWriteValue.From(4d),SqlWriteValue.From(8d),
            SqlWriteValue.From(15d),SqlWriteValue.From(12d));
        var desired=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [row.Target]=SqlWriteValue.From(5d)
        };
        Assert.Equal((row.Price,row.WorkPrice),row.ReceiptRates(desired));
        var historical=row with {HistoricalPrice=Math.BitIncrement(15d),HistoricalWorkPrice=BitConverter.Int64BitsToDouble(long.MinValue)};
        var expected=(SqlWriteValue.From(historical.HistoricalPrice),SqlWriteValue.From(historical.HistoricalWorkPrice));
        Assert.Equal(expected,historical.ReceiptRates(desired));
        Assert.False(expected.Item2.MatchesNative(0d));
        desired[row.Target]=SqlWriteValue.From(null);
        Assert.Equal(((SqlWriteValue?)null,(SqlWriteValue?)null),historical.ReceiptRates(desired));
        desired[row.Target]=SqlWriteValue.From(4d);
        desired[row.HistoricalPriceTarget]=expected.Item1;
        desired[row.HistoricalWorkTarget]=expected.Item2;
        Assert.Equal(expected,(row with {Quantity=SqlWriteValue.From(null)}).ReceiptRates(desired));
        desired[row.HistoricalPriceTarget]=SqlWriteValue.From(null);
        desired[row.HistoricalWorkTarget]=SqlWriteValue.From(null);
        Assert.Equal((row.Price,row.WorkPrice),row.ReceiptRates(desired));
    }

    [Fact]
    public void RowHistoricalChangesKeepExactNativeBitsAndClearOnLineDeletion()
    {
        var price = Math.BitIncrement(15d);
        var work = Math.BitIncrement(12d);
        var row = new SqlActQuantityCommand.Row(7, 31, 3,
            SqlWriteValue.From(4.0000001d), SqlWriteValue.From(4.0000001d),
            SqlWriteValue.From(price), SqlWriteValue.From(work),
            "=4.0000001", price, work);
        long Bits(object? value) => BitConverter.DoubleToInt64Bits((double)value!);
        var kept = row.HistoricalChanges(SqlWriteValue.From(5.0000002d)).ToArray();
        Assert.Equal(2, kept.Length);
        Assert.Contains(kept, c => c.Target == row.HistoricalPriceTarget &&
            Bits(c.Expected.Value) == Bits(price) && Bits(c.Desired.Value) == Bits(price));
        Assert.Contains(kept, c => c.Target == row.HistoricalWorkTarget &&
            Bits(c.Expected.Value) == Bits(work) && Bits(c.Desired.Value) == Bits(work));
        var cleared = row.HistoricalChanges(SqlWriteValue.From(null)).ToArray();
        Assert.Equal(2, cleared.Length);
        Assert.All(cleared, c => Assert.Null(c.Desired.Value));
        Assert.Contains(cleared, c => c.Target == row.HistoricalPriceTarget && Bits(c.Expected.Value) == Bits(price));
        Assert.Contains(cleared, c => c.Target == row.HistoricalWorkTarget && Bits(c.Expected.Value) == Bits(work));
        Assert.True(row.SameNative(row with { Quantity = row.Quantity }));
        Assert.False(row.SameNative(row with { HistoricalPrice = Math.BitIncrement(price) }));
        Assert.False(row.SameNative(row with { HistoricalWorkPrice = Math.BitIncrement(work) }));
    }
}
