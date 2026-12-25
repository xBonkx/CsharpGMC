using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinarySumModeHeaderProjectionTests
{
    private static readonly Guid Epoch=Guid.Parse("50690560-cc33-4270-abab-a2f4d0ca24f6");
    private static SqlSectionIdentity Owner()=>new(10,20,Epoch,"","kp",null,null,null,"",null,"12",null,false,true);
    private static SqlServerSmrMode.ModeEvidence Evidence()=>new(20,SqlWriteValue.From(new string("sum".ToCharArray())),
        SqlWriteValue.From(138.2d),new("sum","",false,false,false,false,false,138.2m,20m,0,0),20m,"actual-root-proof");
    private static SqlTotalsArticleOriginal Native(SqlSectionIdentity? owner, bool schema=true, bool locked=false,
        string form="", string mode="sum", bool acts=false, bool group=false, bool allocated=false,
        bool target=false, SqlWriteValue? note=null, long contract=10,long objectId=20,Guid? epoch=null)
    {
        var values=SqlTotalsArticlePolicy.Articles.Select(a=>SqlWriteValue.From(a==SqlTotalsArticle.SmrAmount?138.2d:
            a==SqlTotalsArticle.SmrPercent?0d:a==SqlTotalsArticle.TransportAmount?23.5d:(double?)null)).ToArray();
        return (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
            .Single().Invoke([contract,objectId,epoch??Epoch,SqlWriteValue.From(form),values,SqlWriteValue.From(locked),
                SqlWriteValue.From(new string(mode.ToCharArray())),schema,note,owner,acts,group,allocated,target]);
    }

    [Fact]
    public void ExactModeSupersetKeepsAllNativeValuesAndDoesNotReplaceTheLegalModeIdentity()
    {
        var owner=Owner();var source=Native(owner);var ordinary=Assert.IsType<SqlTotalsArticleOriginal>(source.DirectOrdinarySumFromMode(Evidence()));
        Assert.Same(owner,source.LegalOwner);Assert.Null(ordinary.LegalOwner);Assert.True(ordinary.Schema32Fixture);
        Assert.Equal(source.ContractId,ordinary.ContractId);Assert.Equal(source.ObjectId,ordinary.ObjectId);Assert.Equal(source.ProtocolEpoch,ordinary.ProtocolEpoch);
        Assert.Same(source.Form,ordinary.Form);Assert.Same(source.SmrMode,ordinary.SmrMode);Assert.Same(source.Locked,ordinary.Locked);
        foreach(var article in SqlTotalsArticlePolicy.Articles) Assert.Same(source.Value(article),ordinary.Value(article));
        Assert.False(ordinary.StageGroup);Assert.False(ordinary.LegalHasActs);Assert.Null(ordinary.TransportNote);
    }

    [Theory]
    [InlineData("company")][InlineData("agreement")][InlineData("base")][InlineData("stage")]
    [InlineData("annex")][InlineData("agreement-version")][InlineData("base-number")][InlineData("parent-kind")][InlineData("parent-base")]
    [InlineData("owner-locked")][InlineData("owner-schema")][InlineData("form")][InlineData("owner-form")][InlineData("owner-kind")]
    [InlineData("owner-contract")][InlineData("owner-object")][InlineData("owner-epoch")][InlineData("missing-owner")]
    [InlineData("locked")][InlineData("schema")][InlineData("mode")][InlineData("acts")][InlineData("group")]
    [InlineData("allocated")][InlineData("target")][InlineData("note")][InlineData("contract")][InlineData("object")][InlineData("epoch")]
    [InlineData("proof-object")][InlineData("proof-mode")][InlineData("proof-stored")][InlineData("proof-current-mode")]
    [InlineData("proof-locked")][InlineData("proof-stage")][InlineData("proof-stage-money")][InlineData("proof-acts")]
    [InlineData("proof-linked")][InlineData("proof-root")]
    public void AnyMissingOrForeignNativeOwnerOrModeProofRefusesOrdinaryProjection(string reason)
    {
        var owner=Owner();var evidence=Evidence();
        var source=reason switch
        {
            "company"=>Native(owner with {CompanyId=1}), "agreement"=>Native(owner with {AgreementId=2}),
            "base"=>Native(owner with {BaseContractId=3}), "stage"=>Native(owner with {StageOf=4}),
            "annex"=>Native(owner with {AnnexNumber="1"}), "agreement-version"=>Native(owner with {AgreementVersion="1"}),
            "base-number"=>Native(owner with {BaseNumber="1"}), "parent-kind"=>Native(owner with {ParentKind="kp"}),
            "parent-base"=>Native(owner with {ParentBaseId=3}), "owner-locked"=>Native(owner with {Locked=true}),
            "owner-schema"=>Native(owner with {Schema32Fixture=false}), "form"=>Native(owner with {Form="dns"},form:"dns"),
            "owner-form"=>Native(owner with {Form="kp"}), "owner-kind"=>Native(owner with {Kind="main"}),
            "owner-contract"=>Native(owner with {ContractId=11}), "owner-object"=>Native(owner with {ObjectId=21}),
            "owner-epoch"=>Native(owner with {ProtocolEpoch=Guid.NewGuid()}), "missing-owner"=>Native(null),
            "locked"=>Native(owner,locked:true), "schema"=>Native(owner,schema:false), "mode"=>Native(owner,mode:"pos"),
            "acts"=>Native(owner,acts:true), "group"=>Native(owner,group:true), "allocated"=>Native(owner,allocated:true),
            "target"=>Native(owner,target:true), "note"=>Native(owner,note:SqlWriteValue.From(null)),
            "contract"=>Native(owner,contract:0), "object"=>Native(owner,objectId:0), "epoch"=>Native(owner,epoch:Guid.Empty),
            _=>Native(owner)
        };
        evidence=reason switch
        {
            "proof-object"=>evidence with {ObjectId=21}, "proof-mode"=>evidence with {RawMode=SqlWriteValue.From("pos")},
            "proof-stored"=>evidence with {RawStored=SqlWriteValue.From(139d)},
            "proof-current-mode"=>evidence with {Snapshot=evidence.Snapshot with {CurrentMode="pos"}},
            "proof-locked"=>evidence with {Snapshot=evidence.Snapshot with {Locked=true}},
            "proof-stage"=>evidence with {Snapshot=evidence.Snapshot with {IsStageChild=true}},
            "proof-stage-money"=>evidence with {Snapshot=evidence.Snapshot with {StageMoney=true}},
            "proof-acts"=>evidence with {Snapshot=evidence.Snapshot with {HasActsOrPostedQuantities=true}},
            "proof-linked"=>evidence with {Snapshot=evidence.Snapshot with {HasLinkedSupplementaryAgreements=true}},
            "proof-root"=>evidence with {NativeRootProof=null}, _=>evidence
        };
        Assert.Null(source.DirectOrdinarySumFromMode(evidence));
    }
}
