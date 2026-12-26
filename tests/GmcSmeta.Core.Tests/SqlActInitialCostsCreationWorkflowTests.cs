using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActInitialCostsCreationWorkflowTests
{
    private const string Raw="""{"Year":2026,"StartNet":125.51,"YearNet":50.10}""";
    private const long Agreement=31;

    [Theory]
    [InlineData("exact",true)]
    [InlineData("absent",false)]
    [InlineData("initial NULL",false)]
    [InlineData("same amount different bytes",false)]
    [InlineData("noncanonical key",false)]
    [InlineData("opening NULL",false)]
    [InlineData("deductions empty",false)]
    [InlineData("empty ledger",false)]
    [InlineData("order NULL",false)]
    public void OrdinaryWorkflowRequiresOneNativeKeyAndExactValue(string scenario,bool expected)
    {
        var key=SqlServerKsInitialCosts.Key(Agreement);
        var actual=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase) { [key]=Raw };
        switch(scenario)
        {
            case "absent": actual.Clear(); break;
            case "initial NULL": actual[key]=null; break;
            case "same amount different bytes": actual[key]+=" "; break;
            case "noncanonical key": actual.Clear(); actual[key.ToUpperInvariant()]=Raw; break;
            case "opening NULL": actual[SqlServerKsContractScope.OpeningKey(7,"X")]=null; break;
            case "deductions empty": actual[SqlServerKsExplicitGroups.OptionalDeductionsKey(Agreement)]=""; break;
            case "empty ledger": actual[SqlServerKsExplicitGroups.Key(Agreement)]="""{"Version":1,"Groups":[]}"""; break;
            case "order NULL": actual[SqlServerKsExplicitGroups.OrderKey(Agreement)]=null; break;
        }
        Assert.Equal(expected,SqlActChargeOriginal.MatchesOrdinaryInitialStorage(Agreement,Raw,actual));
    }

    [Theory]
    [InlineData("supplementary and whitespace",true)]
    [InlineData("physical NULL",true)]
    [InlineData("unpaired high surrogate",false)]
    [InlineData("unpaired low surrogate",false)]
    [InlineData("malformed key",false)]
    [InlineData("oversized value",false)]
    [InlineData("odd length",false)]
    [InlineData("reported size differs",false)]
    public void NativeReaderPreservesExactUtf16OrRefuses(string scenario,bool allowed)
    {
        using var table=new System.Data.DataTable();
        table.Columns.Add("key",typeof(byte[]));
        table.Columns.Add("value",typeof(byte[]));
        table.Columns.Add("size",typeof(long));
        var key=SqlServerKsInitialCosts.Key(Agreement);
        var keyBytes=System.Text.Encoding.Unicode.GetBytes(key);
        const string text=" \t🌱\u00A0\r\n ";
        byte[]? value=System.Text.Encoding.Unicode.GetBytes(text);
        long? length=value.Length;
        const int cap=64;
        switch(scenario)
        {
            case "physical NULL": value=null; length=null; break;
            case "unpaired high surrogate": value=[0x00,0xd8]; length=2; break;
            case "unpaired low surrogate": value=[0x00,0xdc]; length=2; break;
            case "malformed key": keyBytes=[0x00,0xd8]; break;
            case "oversized value": value=null; length=cap+2; break;
            case "odd length": value=[0x41]; length=1; break;
            case "reported size differs": length+=2; break;
        }
        table.Rows.Add(keyBytes,value as object ?? DBNull.Value,(object?)length ?? DBNull.Value);
        using var reader=table.CreateDataReader();
        if(!allowed)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>
                SqlActChargeOriginal.ReadOrdinaryInitialNativeValues(reader,default,cap));
            return;
        }
        var actual=SqlActChargeOriginal.ReadOrdinaryInitialNativeValues(reader,default,cap);
        Assert.Equal(scenario=="physical NULL" ? null : text,actual[key]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryQuantityAndItsInverseKeepTheNativeInitialOperandAndTerminalDispatch(bool linked)
    {
        const long act=51,doc=41,pos=61,system=71;
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,doc,Agreement,"0000000000000001",
            linked?"DOP":"X","","1",date,date,date,"sum",linked?"dop":"main",linked?42L:null,
            linked?"1":"",linked?"MAIN":null,false) { LinkedInitialNet=Raw };
        var constructor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        var header=(SqlActChargeOriginal)constructor.Invoke([scope,act,SqlActChargeField.Pnr,SqlWriteValue.From(0d),
            false,Array.Empty<SqlWriteValue>(),null,null]);
        var row=new SqlActQuantityCommand.Row(act,pos,system,SqlWriteValue.From(null),SqlWriteValue.From(5d),
            SqlWriteValue.From(12d),SqlWriteValue.From(0d));
        var owner=Guid.NewGuid();
        var command=SqlActQuantityCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
            new(header,[row],[]),Guid.NewGuid(),owner,new Dictionary<long,decimal> { [pos]=2m });
        Assert.True(command.RequiresTerminalGraph);
        var plan=command.PrepareScope(command.Intent);
        var aggregate=new SqlWriteScopeKey(SqlWriteEntity.Agreement,Agreement,SqlWriteScopeRole.Aggregate);
        // Initial-cost evidence is agreement-wide even for an ordinary act.
        // Exclusive agreement and the actual parent-or-own contract state must be held by both routes.
        Assert.Equal(SqlWriteLockMode.Exclusive, Assert.Single(plan.Requests.Where(r=>r.Key==aggregate)).Mode);
        var main=new SqlWriteScopeKey(SqlWriteEntity.Contract,linked?42L:doc,SqlWriteScopeRole.State);
        var mainWriter=new SqlWriteScopePlan([new(main,SqlWriteLockMode.Shared)]);
        Assert.True(plan.ConflictsWith(mainWriter));
        var otherAgreement=new SqlWriteScopeKey(SqlWriteEntity.Agreement,33,SqlWriteScopeRole.Aggregate);
        Assert.False(plan.ConflictsWith(new SqlWriteScopePlan([new(otherAgreement,SqlWriteLockMode.Shared)])));
        var exact=Assert.Single(command.Intent.Expectations.Where(e=>e.Target.Field=="ks3_initial_net"));
        Assert.Equal(Agreement,exact.Target.Id);
        Assert.Equal(Raw,exact.Expected.Value);
        var changed=Assert.Single(command.Intent.Changes);
        Assert.Equal(2d,changed.Desired.Value);
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,[new(changed.Target,changed.Expected,changed.Desired)]));
        var undo=command.CreateInverse(owner,confirmed,Guid.NewGuid());
        Assert.True(undo.RequiresTerminalGraph);
        Assert.Equal(plan.Requests.ToArray(),undo.PrepareScope(undo.Intent).Requests.ToArray());
        Assert.Contains(exact,undo.Intent.Expectations);
        Assert.Null(Assert.Single(undo.Intent.Changes).Desired.Value);
    }
}
