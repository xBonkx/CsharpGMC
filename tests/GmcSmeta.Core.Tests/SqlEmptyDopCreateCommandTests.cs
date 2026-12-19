using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlEmptyDopCreateCommandTests
{
    private static readonly Guid Operation=Guid.NewGuid(), Owner=Guid.NewGuid(), Epoch=Guid.NewGuid();
    private static readonly string Nonce=Guid.NewGuid().ToString("N");
    private static readonly SqlServerWorkspace.NewContractData Request=new("dop","ДС-1","19.12.2026","Допработы",7,11);

    private static SqlEmptyDopCreateCommand.Basis Source()
    {
        var doc=new DocRow(11,10,"main","Приложение","Приложение №1","Проект","Д-1","19.12.2026",false,0,0,0,5)
        { CompanyId=7, LegalIdentity=new(12,true,"Д-1","19.12.2026",7,"1") };
        return new(
            new(10,"Объект","",[new(11,1,7),new(14,3,null)],[],new(Epoch,6,1,2)),
            new(doc,"native-main-11"),
            new(new(12,10,"Д-1","19.12.2026",7,false),new(7,"ООО",22m),"native-card-12") {NativeVat=22d},
            [11]);
    }

    private static SqlEmptyDopCreateCommand Build(SqlEmptyDopCreateCommand.Basis source,
        SqlServerWorkspace.NewContractData? request=null) => new(Nonce,source,request??Request,Operation,Owner);

    [Fact]
    public void EmptyDsUsesSameLegalCardAndMustNotBeInterchangeableWithKpOrAnotherIntent()
    {
        var basis=Source();
        var command=Build(basis);
        Assert.Equal("fixture32_empty_dop_create",command.Intent.Kind);
        Assert.Equal(Epoch,command.Intent.ProtocolEpoch);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Contract,11,"empty_dop_create"),command.Intent.Changes.Single().Target);
        var plan=command.PrepareScope(command.Intent);
        foreach(var key in new[]{ new SqlWriteScopeKey(SqlWriteEntity.Contract,11,SqlWriteScopeRole.Membership),
            new(SqlWriteEntity.Agreement,12,SqlWriteScopeRole.Membership),
            new(SqlWriteEntity.Object,10,SqlWriteScopeRole.Membership)})
            Assert.Contains(plan.Requests,r=>r.Key==key && r.Mode==SqlWriteLockMode.Exclusive);
        var other=Build(basis,Request with { Number="ДС-2" });
        Assert.Throws<ArgumentException>(()=>command.PrepareScope(other.Intent));
        Assert.NotEqual(command.Intent.RequestFingerprint,
            Build(basis with { Main=basis.Main with { Native="parent-rewritten" } }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,
            Build(basis with { Card=basis.Card with { Native="card-rewritten" } }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,
            Build(basis with { Card=basis.Card with { NativeVat=Math.BitIncrement(22d) } }).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(()=>Build(basis,Request with { Kind="kp", BaseContractId=null }));
        Assert.Throws<SqlWriteDependencyException>(()=>Build(basis,Request with { AgreementId=12 }));
        Assert.Throws<SqlWriteDependencyException>(()=>Build(basis,Request with { BaseContractId=14 }));
        Assert.Throws<InvalidOperationException>(()=>Build(basis,Request with { CompanyId=8 }));
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("stage")]
    [InlineData("stage-rest")]
    [InlineData("archived-card")]
    [InlineData("unknown-vat")]
    [InlineData("foreign-card")]
    [InlineData("missing-legal-member")]
    [InlineData("special-form")]
    public void RefusesUnsupportedSourceBeforeAnyDatabaseUse(string state)
    {
        var basis=Source();
        basis=state switch
        {
            "locked"=>basis with { Main=basis.Main with { Document=basis.Main.Document with { Locked=true } } },
            "stage"=>basis with { Main=basis.Main with { Document=basis.Main.Document with { StageOf=39 } } },
            "stage-rest"=>basis with { Main=basis.Main with { Document=basis.Main.Document with { StageRest=true } } },
            "archived-card"=>basis with { Card=basis.Card with { Target=basis.Card.Target with { Archived=true } } },
            "unknown-vat"=>basis with { Card=basis.Card with { NativeVat=null } },
            "foreign-card"=>basis with { Card=basis.Card with { Target=basis.Card.Target with { ObjectId=99 } } },
            "missing-legal-member"=>basis with { LegalMembers=[] },
            "special-form"=>basis with { Folder=basis.Folder with { Form="r4" } },
            _=>throw new ArgumentOutOfRangeException(nameof(state))
        };
        Assert.Throws<SqlWriteDependencyException>(()=>Build(basis));
    }

    [Fact]
    public void JournalRecoveryAcceptsOnlyTheExactNewIdNotAnotherParentOrAnEarlierSibling()
    {
        var command=Build(Source());
        byte[] Id(long value)=>SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[value]);
        var receipt=Id(15);
        Assert.Equal(15,command.DecodeConfirmedId(receipt,null));
        Assert.Equal(15,command.DecodeConfirmedId(receipt,receipt));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(receipt,Id(16)));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(null,receipt));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(Id(11),null));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(Id(14),null));
    }
}
