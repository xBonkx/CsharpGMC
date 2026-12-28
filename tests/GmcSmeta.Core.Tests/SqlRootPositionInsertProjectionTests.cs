using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlRootPositionInsertProjectionTests
{
    [Fact]
    public void ProtectedRootIdentityBindsExactOperationAndOwnInverse()
    {
        var identity=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var zero=SqlWriteValue.From(0);
        var basis=new SqlRootPositionInsertCommand.Original(identity,17,"Section","Estimate",zero,zero,zero);
        var nonce=Guid.NewGuid().ToString("N"); var operation=Guid.NewGuid(); var owner=Guid.NewGuid();
        var historical=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,basis,operation,owner);
        var command=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,basis with { RequiresProtectedIdentity=true },operation,owner);
        Assert.NotEqual(historical.Intent.RequestFingerprint,command.Intent.RequestFingerprint);
        Assert.DoesNotContain(historical.Intent.Expectations,x=>x.Target.Field=="root_protected_identity");
        Assert.Contains(command.Intent.Expectations,x=>x.Target.Field=="root_protected_identity" && x.Expected.Equals(SqlWriteValue.From(true)));
        var payload=SqlWriteGeneratedIds.Encode(command.Intent,nonce,[72]);
        var request=new SqlWriteGeneratedIds.RequestIdentity(command.Intent);
        Assert.Equal(72L,command.VerifyProtectedCreatedId(request,payload,null,72));
        Assert.Equal(72L,command.VerifyProtectedCreatedId(request,payload,payload,72));
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(request,null,null,72));
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(request,payload,null,73));
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(new(historical.Intent),payload,null,72));
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(request,payload,
            SqlWriteGeneratedIds.Encode(command.Intent,nonce,[73]),72));
        var oversizedId=(long)int.MaxValue+1;
        Assert.Throws<InvalidDataException>(()=>command.VerifyProtectedCreatedId(request,
            SqlWriteGeneratedIds.Encode(command.Intent,nonce,[oversizedId]),null,oversizedId));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            { GeneratedIdentity=payload };
        Assert.Throws<InvalidDataException>(()=>command.CreateUndo(owner,
            new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid(),73));
        var missingPayload=new SqlWriteReceipt(command.Intent,receipt.Changes);
        // Common journal decoding intentionally omits the separate native-ID
        // payload. ResolveConfirmedNativeIdAsync and the inverse SQL verify it.
        _=command.CreateUndo(owner,new(SqlWriteExecutionState.ConfirmedApplied,missingPayload),Guid.NewGuid(),72);
        var undo=command.CreateUndo(owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid(),72);
        Assert.Contains(undo.Intent.Expectations,x=>x.Target.Field=="root_history_fingerprint" &&
            x.Expected.Equals(SqlWriteValue.From(command.Intent.RequestFingerprint)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepeatedBlankKeepsTheClickedAnchorAndRequiresItsExactProtectedPredecessor(bool afterDraft)
    {
        var owner=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var z=SqlWriteValue.From(0);
        var scope=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var first=new SqlSectionOrderOriginal.Entry(51,null,0,null,false);
        var last=new SqlSectionOrderOriginal.Entry(53,null,1,null,false);
        var original=new SqlRootPositionInsertCommand.Original(scope,17,"Раздел","КП",z,z,z,
            Members:[first,last],RequiresProtectedIdentity:true);
        var add=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),owner,51);
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand c,byte[]? payload) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) {GeneratedIdentity=payload});
        var result=Confirm(add,SqlWriteGeneratedIds.Encode(add.Intent,nonce,[72]));
        var after=original with { Members=[first,last with { Order=2 },new(72,null,1,null,false)] };
        var id=add.ConfirmBlankInsertForContinuation(owner,result,after);
        var next=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,after,Guid.NewGuid(),owner,afterDraft?id:51);
        Assert.Equal(afterDraft?72L:51L,next.RootBeforeInsertion);
        Assert.NotEqual(add.Intent.OperationId,next.Intent.OperationId);
        Assert.Contains(add.CreateUndo(owner,result,Guid.NewGuid(),id).Intent.Expectations,x=>x.Target.Field=="root_history_position" && x.Expected.Value is long n && n==72);
        Assert.Throws<InvalidOperationException>(()=>add.ConfirmBlankInsertForContinuation(Guid.NewGuid(),result,after));
        Assert.Throws<InvalidOperationException>(()=>add.ConfirmBlankInsertForContinuation(owner,new(SqlWriteExecutionState.Unconfirmed),after));
        Assert.Throws<SqlWriteDependencyException>(()=>add.ConfirmBlankInsertForContinuation(owner,Confirm(add,null),after));
        Assert.Throws<SqlWriteDependencyException>(()=>add.ConfirmBlankInsertForContinuation(owner,result,after with { Members=[first,last,new(72,null,1,null,false)] }));
        Assert.Throws<SqlWriteDependencyException>(()=>add.ConfirmBlankInsertForContinuation(owner,result,after with { Name="чужое имя" }));
        Assert.Throws<InvalidDataException>(()=>add.ConfirmBlankInsertForContinuation(owner,Confirm(add,SqlWriteGeneratedIds.Encode(next.Intent,nonce,[73])),after));
    }

    [Fact]
    public void FirstSectionUsesOnlyTheExactNativeEmptyOwnerFromItsDisplayedRead()
    {
        const int contract=41;
        var owner=new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var zero=SqlWriteValue.From(0d);
        var empty=new SqlRootPositionInsertCommand.Original(owner,0,"","Estimate",zero,zero,zero,
            RequiresProtectedIdentity:true);
        var document=new EstimateDocument(contract,"","","","","",22,false,false,"",0,0,[],[],
            new(contract,"kp","",22,0,0,0,0,0,0))
        {
            NativeSectionOrders=new Dictionary<int,int?>(),
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>()
        };
        SqlRootPositionInsertCommand.Original? Match(EstimateDocument shown,SqlRootPositionInsertCommand.Original? candidate) =>
            SqlRootPositionInsertCommand.MatchDisplayedFirstSection(shown,owner,candidate);
        Assert.Same(empty,Match(document,empty));
        Assert.Null(Match(document,null)); // visible emptiness cannot create a native original
        Assert.Null(Match(document,empty with {RequiresProtectedIdentity=false}));
        Assert.Null(Match(document,empty with {Identity=owner with {ProtocolEpoch=Guid.NewGuid()}}));
        Assert.Null(Match(document,empty with {Identity=owner with {ObjectId=9}}));
        Assert.Null(Match(document,empty with {SystemId=17}));
        Assert.Null(Match(document,empty with {ParentSystemId=17}));
        Assert.Null(Match(document,empty with {Members=[new(51,null,0,null,false)]}));
        Assert.Null(Match(document with {ContractId=42},empty));
        Assert.Null(Match(document with {Locked=true},empty));
        Assert.Null(Match(document with {Systems=1},empty));
        Assert.Null(Match(document with {Positions=1},empty));
        Assert.Null(Match(document with {NativePositionOrders=null},empty));
        Assert.Null(Match(document with {NativeSectionOrders=null},empty));
        Assert.Null(Match(document with {NativeSectionOrders=new Dictionary<int,int?>{{17,0}}},empty));
    }

    [Fact]
    public void OnlyTheFirstOwnedReadReusesTheSlotProbeAndEmptyInsertionRange()
    {
        var root=AppResourceSource.AppDirectory();
        string Core(string name)=>File.ReadAllText(Path.Combine(root,"..","GmcSmeta.Core","Db",name));
        var app=File.ReadAllText(Path.Combine(root,"EstimateView.ScopedDiscount.cs"));
        Assert.Contains("requiredDisplayed is null && string.IsNullOrEmpty(publishedRevision)",app);
        Assert.Contains("pending is null && !hasCellReadbacks && stageReadbacks.Length==0 && sparse is null",app);
        Assert.Contains("OpeningSlotProof.Capture(conn,tx,ct)",app);
        Assert.Contains("insertOwner,openingSlot,out firstSectionOriginal",app);
        Assert.Contains("if (!capturedFirstInsertionRead && enabled.Contains",app);
        Assert.Contains("ReadDisplayedFirstSection(conn, tx, document, emptyOwner, ct)",app);
        var membership=Core("SqlRootPositionInsertCommand.Membership.cs");
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,tx);",membership);
        Assert.Contains("new(tx,SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token))",membership);
        Assert.Contains("ReferenceEquals(transaction,tx) && ReferenceEquals(tx.Connection,conn)",membership);
        Assert.Contains("tx.IsolationLevel==System.Data.IsolationLevel.Snapshot ? Installed : null",membership);
        Assert.Contains("ReadSections(conn,tx,document.ContractId,null,false,token,out var empty,openingSlot)",membership);
        Assert.Contains("MatchDisplayedFirstSection(document,expectedEmptyOwner,empty)",membership);
        var insert=Core("SqlRootPositionInsertCommand.cs");
        Assert.Contains("var knownSlot=system is null ? openingSlot?.In(conn,tx) : null;",insert);
        Assert.Contains("knownSlot.HasValue ? \"\" : SqlWriteGeneratedIds.FixtureColumnProbeSql",insert);
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql",insert); // independent stricter owner remains
        Assert.Contains("SELECT name,smr_amount,transport_amount,pnr_amount FROM dbo.contracts",insert);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.contracts child WHERE child.stage_of=@id OR child.base_contract_id=@id)",insert);
        Assert.Contains("ReadSections(conn,tx,contract,system,expectEmpty,token,out _,readMembers:readMembers)",insert); // native write/inverse: no reused opening slot
        Assert.Contains("CancellationToken token=default,bool readMembers=true)",insert);
        Assert.Contains("record && original.RequiresProtectedIdentity && reverse is null &&",insert);
        Assert.Contains("catalog is null && clipboard is null && parentPositionId is null",insert);
        Assert.Contains("readMembers:!lockedMembership",insert);
        Assert.Contains("expectedMembers:lockedMembership?Members(original):null",insert);
        Assert.Contains("ReadSections(conn,tx,contract,null,false,token,out var empty)",insert); // fresh empty writes
        Assert.Contains("SqlWriteGeneratedIds.DecodeFixtureColumnState(reader.GetValue(0))",insert);
    }

    [Theory]
    [InlineData(true, false, null, null)]
    [InlineData(false, false, null, 53L)]
    [InlineData(false, false, 51L, 51L)]
    [InlineData(false, false, 52L, 51L)]
    [InlineData(false, true, 51L, 53L)]
    public void DraftUsesTheActualPlannedOrderNotMerelyTheClickedRow(bool empty, bool interleaved, long? after, long? predecessor)
    {
        var identity=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var zero=SqlWriteValue.From(0);
        var original=new SqlRootPositionInsertCommand.Original(identity,17,"Section","Estimate",zero,zero,zero,
            Members:empty?[]:[new(51,null,0,null,false),new(52,51,interleaved?2:1,null,false),new(53,null,interleaved?1:2,null,false)]);
        var command=SqlRootPositionInsertCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),Guid.NewGuid(),after);
        Assert.Equal(predecessor,command.RootBeforeInsertion);
    }

    [Theory]
    [InlineData(false, "exact", true)]
    [InlineData(true, "exact", true)]
    [InlineData(false, "contract", false)]
    [InlineData(false, "system", false)]
    [InlineData(false, "order", false)]
    [InlineData(false, "null-order", false)]
    [InlineData(false, "stage", false)]
    [InlineData(false, "null-outside", false)]
    [InlineData(false, "existing", false)]
    [InlineData(false, "missing-native", false)]
    [InlineData(false, "missing-display", false)]
    [InlineData(true, "parent", false)]
    [InlineData(true, "display-parent", false)]
    public void FocusRequiresAVisibleNewNativeIdForThePlannedInsertion(bool component, string drift, bool expected)
    {
        const int contract=41, system=17, existing=51, generated=72;
        var identity=new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var zero=SqlWriteValue.From(0);
        var basis=new SqlRootPositionInsertCommand.Original(identity,system,"Section","Estimate",zero,zero,zero,
            Members:[new(existing,null,0,null,false)]);
        int? parent=component?existing:null;
        var command=SqlRootPositionInsertCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,
            Guid.NewGuid(),Guid.NewGuid(),parentPositionId:parent);
        var id=drift=="existing"?existing:generated;
        var row=new EstimateRow(RowKind.Position,1,999,id,component,"","","шт",1,0,0,null,false,"")
        { SystemId=system, ParentPositionId=drift=="display-parent"?null:parent };
        IReadOnlyList<EstimateRow> visible=drift=="missing-display"?[]:[row];
        var document=new EstimateDocument(drift=="contract"?contract+1:contract,"","","","","",22,false,false,"",
            1,visible.Count,visible,visible,new(contract,"kp","",22,0,0,0,0,0,visible.Count))
        {
            NativePositionOrders=drift=="missing-native"?null:new Dictionary<int,(int,int?,int?,long?,bool?)>
            {
                [id]=(drift=="system"?system+1:system,drift=="parent"?null:parent,
                    drift=="null-order"?null:drift=="order"?2:1,drift=="stage"?9L:null,drift=="null-outside"?null:false)
            }
        };
        Assert.Equal(expected,command.MatchesCreatedPositionProjection(document,id));
    }
}
