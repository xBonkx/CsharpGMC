using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLiteralFinancialReadbackTests
{
    private static SqlWriteValue V(object? value) => SqlWriteValue.From(value);

    [Theory]
    [InlineData(true,"ok",false)]
    [InlineData(false,"ok",false)]
    [InlineData(true,"peer",false)]
    [InlineData(true,"missing",false)]
    [InlineData(true,"extra",false)]
    [InlineData(true,"stale",false)]
    [InlineData(true,"foreign",false)]
    [InlineData(true,"silent",false)]
    [InlineData(true,"signed",false)]
    [InlineData(true,"linked",false)]
    [InlineData(true,"structural",false)]
    [InlineData(true,"ok",true)]
    [InlineData(false,"unsupported",true)]
    [InlineData(false,"ok",true)]
    [InlineData(false,"company-source",true)]
    [InlineData(false,"company-membership",true)]
    [InlineData(false,"company-native",true)]
    [InlineData(false,"sum",false)]
    [InlineData(false,"percent",false)]
    [InlineData(false,"pos",false)]
    [InlineData(false,"sum",true)]
    [InlineData(false,"percent",true)]
    [InlineData(false,"pos",true)]
    [InlineData(true,"company-membership",true)]
    [InlineData(true,"company-authority",true)]
    [InlineData(true,"company-act",true)]
    [InlineData(true,"company-stage",true)]
    [InlineData(true,"company-owner",true)]
    [InlineData(true,"company-native",true)]
    [InlineData(true,"peer",true)]
    [InlineData(true,"missing",true)]
    [InlineData(true,"signed",true)]
    [InlineData(true,"linked",true)]
    [InlineData(true,"structural",true)]
    [InlineData(true,"foreign",true)]
    [InlineData(true,"silent",true)]
    [InlineData(true,"peer-null",false)]
    [InlineData(true,"peer-null",true)]
    [InlineData(true,"peer-null-zero",false)]
    [InlineData(true,"peer-null-zero",true)]
    [InlineData(true,"position-source",false)]
    [InlineData(true,"position-source",true)]
    [InlineData(true,"other-owner",false)]
    [InlineData(true,"other-owner",true)]
    [InlineData(true,"archived",false)]
    [InlineData(true,"archived",true)]
    [InlineData(true,"missing-amount-key",false)]
    [InlineData(true,"missing-amount-key",true)]
    [InlineData(false,"peer-null",true)]
    [InlineData(false,"position-source",true)]
    public void OwnSystemAmountOrTransferUsesExactWholeSystemPacketWithoutASecondGraph(bool direct,string drift,bool company)
    {
        const long id=1,objectId=2,section=3,other=7;
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var form=company?"kp":"qa";
        var owner=new SqlSectionIdentity(id,objectId,epoch,form,"kp",company?8L:null,null,null,"",null,null,null,false,true);
        var articleValues=Enum.GetValues<SqlTotalsArticle>().Select(_=>V(null)).ToArray();
        articleValues[(int)SqlTotalsArticle.SmrAmount]=V(20d);articleValues[(int)SqlTotalsArticle.SmrPercent]=V(10d);
        var originalMode=drift is ("sum" or "pos" or "percent")?drift:"systems";
        SqlTotalsArticleOriginal Article(SqlSectionIdentity nativeOwner,bool hasAct=false,bool stageGroup=false,string mode="systems")=>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Single().Invoke(
                [id,objectId,epoch,V(form),articleValues,V(false),V(mode),true,null,nativeOwner,hasAct,stageGroup,false,false]);
        SqlSystemSmrTransferOriginal Native(SqlTotalsArticleOriginal article,double amount,bool changedSource=false)=>
            (SqlSystemSmrTransferOriginal)typeof(SqlSystemSmrTransferOriginal).GetConstructors(
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Single().Invoke(
                [article,new SqlSystemSmrTransfer.Entry[]{new(section,direct?0m:12m,V(amount),direct?V("Раздел"):null)},
                    direct?(long?)section:null,null,direct || drift=="unsupported"?null:changedSource?"changed-source":"exact-source",null]);
        var original=Native(Article(owner,stageGroup:!company,mode:originalMode),10d);
        var write=direct ? SqlSystemSmrTransferCommand.CreateOwnedDirect(nonce,original,Guid.NewGuid(),session,12m) :
            SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,Guid.NewGuid());
        var target=new SqlWriteTarget(SqlWriteEntity.System,section,"smr_amount");
        double? rawPeer=drift is ("peer-null" or "peer-null-zero")?null:Math.BitIncrement(100d);
        var basis=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Contract,id,"object_id")]=V(objectId),
            [new(SqlWriteEntity.Contract,id,"smr_mode")]=V(originalMode),
            [new(SqlWriteEntity.Contract,id,"form")]=V(form),
            [new(SqlWriteEntity.Contract,id,"smr_amount")]=V(20d),
            [new(SqlWriteEntity.Contract,id,"smr_percent")]=V(10d),
            [new(SqlWriteEntity.Contract,id,"transport_amount")]=V(null),
            [new(SqlWriteEntity.Contract,id,"pnr_amount")]=V(null),
            [new(SqlWriteEntity.Contract,id,"material_tag_id")]=V(20L),
            [new(SqlWriteEntity.Tag,20,"key")]=V(form),[new(SqlWriteEntity.Tag,20,"rules")]=V("{}"),
            [new(SqlWriteEntity.Object,objectId,"archived")]=V(false),
            [new(SqlWriteEntity.System,section,"name")]=V("Раздел"),
            [new(SqlWriteEntity.System,section,"contract_id")]=V(id),
            [new(SqlWriteEntity.System,section,"stage_sys_src")]=V(null),
            [target]=V(drift=="stale"?Math.BitIncrement(10d):10d),
            [new(SqlWriteEntity.System,other,"name")]=V("Другой"),
            [new(SqlWriteEntity.System,other,"contract_id")]=V(id),
            [new(SqlWriteEntity.System,other,"stage_sys_src")]=V(drift=="linked"?99L:null),
            [new(SqlWriteEntity.System,other,"smr_amount")]=V(rawPeer),
            [new(SqlWriteEntity.Position,4,"qty")]=V(1d),
            [new(SqlWriteEntity.Position,4,"price")]=V(10d),
            [new(SqlWriteEntity.Position,4,"work_price")]=V(3d),
            [new(SqlWriteEntity.Position,4,"system_id")]=V(section),
            [new(SqlWriteEntity.Position,4,"parent_id")]=V(null),
            [new(SqlWriteEntity.Position,4,"out_of_kp")]=V(false),
            [new(SqlWriteEntity.Position,4,"stage_src")]=V(null)
        };
        if(drift=="signed")basis[new(SqlWriteEntity.Act,8,"signed")]=V(true);
        if(drift=="position-source")basis[new(SqlWriteEntity.Position,4,"stage_src")]=V(999L);
        if(drift=="other-owner")basis[new(SqlWriteEntity.Contract,55,"stage_of")]=V(id);
        if(drift=="archived")basis[new(SqlWriteEntity.Object,objectId,"archived")]=V(true);
        if(drift=="missing-amount-key")basis.Remove(new(SqlWriteEntity.System,other,"smr_amount"));
        var retained=new SqlFinancialGraphOriginal(nonce,owner,new(id,basis)){EstimateCells=true,IndependentCompanyQuantities=company?new HashSet<long>{4L}:null};
        SqlWriteReceipt Receipt(SqlSystemSmrTransferCommand command)=>new(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlFinancialGraphOriginal? Advance(SqlSystemSmrTransferCommand command,SqlFinancialGraphOriginal source,
            long version,double expected,string mismatch)
        {
            var receipt=Receipt(command);
            var floor=new SqlWriteFeedCursor(epoch,version,1,7);var next=new SqlWriteFeedCursor(epoch,version+1,1,7);
            var page=new SqlWriteFeedPage(next,[new(mismatch=="foreign"?Guid.NewGuid():receipt.OperationId,
                session,epoch,receipt.RequestFingerprint,version+1,
                receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray())],silentJournalEntries:mismatch=="silent");
            var terminal=receipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
            if(mismatch=="structural")terminal[target]=V(Math.BitIncrement(expected));
            var terminalMode=command.Intent.Changes.SingleOrDefault(c=>c.Target.Entity==SqlWriteEntity.Contract)?.Desired.Value as string??"systems";
            var totals=Totals.CalculateOne(new TagRules(),new((int)id,"kp",form,0m,terminalMode,20m,10m,0m,0m),
                [new((int)section,(decimal)expected),new((int)other,rawPeer is null?0m:100m)],[new((int)section,1m,10m,3m,false,false)],1);
            var row=new EstimateRow(RowKind.Position,1,1,4,false,"1","Позиция","шт",1m,10m,10m,null,false,"")
                {SystemId=(int)section,WorkPrice=3m};
            row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d,10d,null));
            Totals.NativeClientValues.Bits(mismatch=="inverse-native"?Math.BitIncrement(3d):3d,out var workBits);
            row.CaptureNativeWorkBits(workBits);
            Assert.Null((row with {}).NativeWorkBits);
            var document=new EstimateDocument((int)id,"","","","",form,0m,false,false,"",2,1,[row],[row],totals)
                {SmrMode=terminalMode,RoundRows=false,RowRounding=TagRules.ParseRoundRows("{}"),FormRuleEvidence=new(true,"{}"),
                    NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[4]=((int)section,null,null,null,false)}};
            object?[][] rows=mismatch=="missing" ? [[section,"Раздел",id,null,expected]] :
                [[section,"Раздел",id,null,expected],[other,"Другой",id,null,mismatch=="peer"?100d:mismatch=="peer-null-zero"?0d:rawPeer]];
            if(mismatch=="extra")rows=[..rows,[9L,"Новый",id,null,0d]];
            var current=Native(Article(mismatch=="company-owner"?owner with {CompanyId=9L}:owner,
                mismatch=="company-act",stageGroup:!company || mismatch=="company-stage",mode:terminalMode),
                mismatch=="company-native"?Math.BitIncrement(expected):expected,changedSource:mismatch=="company-source");
            return command.AdvanceOwnSystemReadback(nonce,source,owner,floor,page,receipt,session,terminal,document,projected=>
            {
                using var r=ScriptedReader.Of(
                    (["id","object_id","smr_mode","material_tag_id"],[[id,objectId,terminalMode,20L]]),
                    (["id","key","rules"],[[20L,form,"{}"]]),
                    (["id","name","contract_id","stage_sys_src","smr_amount"],rows));
                return SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(r,projected,default,includeSystems:true,allowOtherModes:terminalMode!="systems");
            },current,()=>mismatch=="company-authority"?null:
                new HashSet<long>{mismatch=="company-membership"?9L:4L});
        }
        var result=Advance(write,retained,10,12d,drift);
        if(drift is not ("ok" or "peer-null") && originalMode=="systems"){Assert.Null(result);return;}
        var after=Assert.IsType<SqlFinancialGraphOriginal>(result);
        Assert.Equal(V(12d),after.Graph.Cells[target]);
        Assert.Equal(V(10d),retained.Graph.Cells[target]);
        if(company)
        {
            Assert.NotSame(retained.IndependentCompanyQuantities,after.IndependentCompanyQuantities);
            Assert.True(after.IndependentCompanyQuantities!.SetEquals([4L]));
        }
        Assert.All(basis.Where(p=>p.Key!=target && p.Key.Field!="smr_mode"),p=>Assert.Equal(p.Value,after.Graph.Cells[p.Key]));
        Assert.Equal(V("systems"),after.Graph.Cells[new(SqlWriteEntity.Contract,id,"smr_mode")]);
        var inverse=write.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(write)),Guid.NewGuid());
        if(originalMode!="systems")Assert.Null(Advance(inverse,after,11,10d,"inverse-native"));
        var restored=Assert.IsType<SqlFinancialGraphOriginal>(Advance(inverse,after,11,10d,"ok"));
        Assert.True(SqlLinkedFinancialGraph.Same(retained.Graph,restored.Graph));
    }

    // Independent full native postimage vs. the single leaf advanced from the displayed graph.
    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice, "ok", 1, 0)]
    [InlineData(SqlPositionNumericField.Quantity, "ok", 1, 0)]
    [InlineData(SqlPositionNumericField.SalePrice, "terms", 1, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "foreign", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "partial", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "epoch", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "company", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "preimage", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "postimage", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "formula", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "linked", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "signed", 0, 1)]
    public void OnlyVerifiedOrdinaryLiteralSkipsFullGraph(SqlPositionNumericField field, string caseName,
        int expectedTermsReads, int expectedFullReads)
    {
        var epoch = Guid.NewGuid();
        var owner = new SqlSectionIdentity(1, 2, epoch, "", "kp", null, null, null, "", null, null, null, false, true);
        var floor = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var next = new SqlWriteFeedCursor(epoch, 11, 1, 7);
        var root = Leaf(epoch);
        string column = SqlPositionNumericPolicy.Column(field);
        var scalar = new SqlWriteTarget(SqlWriteEntity.Position, 4, column);
        var formula = new SqlWriteTarget(SqlWriteEntity.Position, 4, "formula_" + column);
        var native = new SqlPurchasePriceOriginal(root, V(caseName == "postimage" ? 11d : 12d), V("{}"), field);
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), SqlPurchasePriceKeyCommand.FixtureKind,
            [new(scalar, V(8d), V(12d)), new(formula, V(null), V(null))], protocolEpoch: epoch);
        var own = new SqlWriteReceipt(intent, intent.Changes.Select(d => new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var page = new SqlWriteFeedPage(next, [new(caseName == "foreign" ? Guid.NewGuid() : own.OperationId,
            own.ClientSessionId, epoch, own.RequestFingerprint, 11, [scalar])], more: caseName == "partial");
        Dictionary<SqlWriteTarget,SqlWriteValue> Cells(double amount) => new()
        {
            [new(SqlWriteEntity.Contract, 1, "object_id")] = V(2L),
            [new(SqlWriteEntity.Object, 2, "archived")] = V(false), [new(SqlWriteEntity.System, 3, "contract_id")] = V(1L),
            [new(SqlWriteEntity.Position, 4, "system_id")] = V(3L), [new(SqlWriteEntity.Position, 4, "parent_id")] = V(null),
            [new(SqlWriteEntity.Position, 4, "stage_src")] = V(null), [new(SqlWriteEntity.Position, 4, "out_of_kp")] = V(false),
            [new(SqlWriteEntity.Position, 4, "name")] = V("Кран"), [new(SqlWriteEntity.Position, 4, "unit")] = V("шт"),
            [new(SqlWriteEntity.Position, 4, "formulas")] = V("{}"), [scalar] = V(amount)
        };
        var cells = Cells(caseName == "preimage" ? 7d : 8d);
        if (caseName == "linked") cells[new(SqlWriteEntity.Contract, 5, "stage_of")] = V(1L);
        if (caseName == "signed") cells[new(SqlWriteEntity.Act, 6, "signed")] = V(true);
        if (caseName == "formula") cells[new(SqlWriteEntity.Position, 4, "formulas")] = V(null);
        var before = new SqlLinkedFinancialGraph.Snapshot(1, cells);
        int termsReads = 0, fullReads = 0;
        var full = new SqlLinkedFinancialGraph.Snapshot(1, Cells(12d));
        SqlLinkedFinancialGraph.Snapshot ReadFull() { fullReads++; return full; }
        var result = SqlLinkedFinancialGraph.AfterOwnLiteral(before,
            caseName == "epoch" ? owner with { ProtocolEpoch = Guid.NewGuid() } :
                caseName == "company" ? owner with { CompanyId = 12L } : owner,
            floor, page, native, own, () => { termsReads++; return caseName != "terms"; }) ?? ReadFull();
        Assert.Equal(expectedTermsReads, termsReads);
        Assert.Equal(expectedFullReads, fullReads);
        Assert.True(SqlLinkedFinancialGraph.Same(full, result));
        Assert.Equal(cells[scalar], before.Cells[scalar]); // no mutation of Undo or other retained bases
        Assert.DoesNotContain("dbo.positions", SqlLinkedFinancialGraph.LiteralTermsSql);
        Assert.Contains("t.rules", SqlLinkedFinancialGraph.LiteralTermsSql);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice,"exact",true)]
    [InlineData(SqlPositionNumericField.Quantity,"exact",true)]
    [InlineData(SqlPositionNumericField.Quantity,"neighbor",false)]
    [InlineData(SqlPositionNumericField.SalePrice,"null-zero",false)]
    [InlineData(SqlPositionNumericField.SalePrice,"signed-zero",false)]
    [InlineData(SqlPositionNumericField.SalePrice,"name",false)]
    [InlineData(SqlPositionNumericField.SalePrice,"owner",false)]
    [InlineData(SqlPositionNumericField.SalePrice,"stage",false)]
    [InlineData(SqlPositionNumericField.SalePrice,"missing",false)]
    [InlineData(SqlPositionNumericField.SalePrice,"extra",false)]
    [InlineData(SqlPositionNumericField.Quantity,"duplicate",false)]
    [InlineData(SqlPositionNumericField.Quantity,"no-systems",false)]
    [InlineData(SqlPositionNumericField.Quantity,"mode",false)]
    [InlineData(SqlPositionNumericField.Quantity,"tag",false)]
    [InlineData(SqlPositionNumericField.Quantity,"foreign",false)]
    public void SystemModeLiteralReusesFullGraphOnlyAfterExactWholeNativeSystemTerms(
        SqlPositionNumericField field,string drift,bool expected)
    {
        var epoch=Guid.NewGuid();
        var owner=new SqlSectionIdentity(1,2,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var next=new SqlWriteFeedCursor(epoch,11,1,7);
        var column=SqlPositionNumericPolicy.Column(field);
        var scalar=new SqlWriteTarget(SqlWriteEntity.Position,4,column);
        var formula=new SqlWriteTarget(SqlWriteEntity.Position,4,"formula_"+column);
        var native=new SqlPurchasePriceOriginal(Leaf(epoch),V(12d),V("{}"),field);
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),SqlPurchasePriceKeyCommand.FixtureKind,
            [new(scalar,V(8d),V(12d)),new(formula,V(null),V(null))],protocolEpoch:epoch);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var page=new SqlWriteFeedPage(next,[new(drift=="foreign"?Guid.NewGuid():receipt.OperationId,
            receipt.ClientSessionId,epoch,receipt.RequestFingerprint,11,[scalar])]);
        double exact=drift=="signed-zero"?BitConverter.Int64BitsToDouble(long.MinValue):Math.BitIncrement(100d);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Contract,1,"object_id")]=V(2L),
            [new(SqlWriteEntity.Contract,1,"smr_mode")]=V("systems"),
            [new(SqlWriteEntity.Contract,1,"material_tag_id")]=V(20L),
            [new(SqlWriteEntity.Tag,20,"key")]=V(""),
            [new(SqlWriteEntity.Tag,20,"rules")]=V("{}"),
            [new(SqlWriteEntity.Object,2,"archived")]=V(false),
            [new(SqlWriteEntity.System,3,"name")]=V("Раздел"),
            [new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
            [new(SqlWriteEntity.System,3,"stage_sys_src")]=V(null),
            [new(SqlWriteEntity.System,3,"smr_amount")]=V(exact),
            [new(SqlWriteEntity.System,7,"name")]=V("Другой раздел"),
            [new(SqlWriteEntity.System,7,"contract_id")]=V(1L),
            [new(SqlWriteEntity.System,7,"stage_sys_src")]=V(null),
            [new(SqlWriteEntity.System,7,"smr_amount")]=V(null),
            [new(SqlWriteEntity.Position,4,"system_id")]=V(3L),
            [new(SqlWriteEntity.Position,4,"parent_id")]=V(null),
            [new(SqlWriteEntity.Position,4,"stage_src")]=V(null),
            [new(SqlWriteEntity.Position,4,"out_of_kp")]=V(false),
            [new(SqlWriteEntity.Position,4,"name")]=V("Кран"),
            [new(SqlWriteEntity.Position,4,"unit")]=V("шт"),
            [new(SqlWriteEntity.Position,4,"formulas")]=V("{}"),
            [scalar]=V(8d)
        };
        var graph=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        object?[] section=[3L,drift=="name"?"Другой":"Раздел",drift=="owner"?2L:1L,
            drift=="stage"?99L:null,drift=="neighbor"?100d:drift=="signed-zero"?0d:exact];
        object?[] second=[7L,"Другой раздел",1L,null,drift=="null-zero"?0d:null];
        object?[][] rows=drift switch
        {
            "missing"=>[section],
            "extra"=>[section,second,[9L,"Новый",1L,null,0d]],
            "duplicate"=>[section,section],
            _=>[section,second]
        };
        var terms=new List<(string[] Names,object?[][] Rows)>
        {
            (["id","object_id","smr_mode","material_tag_id"],[[1L,2L,drift=="mode"?"sum":"systems",20L]]),
            (["id","key","rules"],[[20L,"",drift=="tag"?"{ }":"{}"]])
        };
        if(drift!="no-systems")terms.Add((["id","name","contract_id","stage_sys_src","smr_amount"],rows));
        int reads=0;
        var result=SqlLinkedFinancialGraph.AfterOwnLiteral(graph,owner,floor,page,native,receipt,()=>
        {
            reads++;
            using var r=ScriptedReader.Of(terms.ToArray());
            return SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(r,graph,default,includeSystems:true);
        });
        Assert.Equal(drift=="foreign"?0:1,reads);
        Assert.Equal(expected,result is not null);
        if(result is not null)
        {
            var full=cells.ToDictionary();full[scalar]=V(12d);
            Assert.True(SqlLinkedFinancialGraph.Same(new(1,full),result));
            Assert.Equal(V(exact),result.Cells[new(SqlWriteEntity.System,3,"smr_amount")]);
            Assert.Equal(V(null),result.Cells[new(SqlWriteEntity.System,7,"smr_amount")]);
        }
        Assert.Equal(V(8d),graph.Cells[scalar]);
        Assert.StartsWith(SqlLinkedFinancialGraph.LiteralTermsSql,SqlLinkedFinancialGraph.SystemLiteralTermsSql);
        Assert.Contains("SELECT s.id,s.name,s.contract_id,s.stage_sys_src,s.smr_amount",SqlLinkedFinancialGraph.SystemLiteralTermsSql);
        Assert.DoesNotContain("dbo.positions",SqlLinkedFinancialGraph.SystemLiteralTermsSql);
        Assert.DoesNotContain("dbo.act_lines",SqlLinkedFinancialGraph.SystemLiteralTermsSql);
    }

    [Theory]
    [InlineData("note", "ok", 1)]
    [InlineData("cost_note", "ok", 1)]
    [InlineData("note", "terms", 1)]
    [InlineData("cost_note", "foreign", 0)]
    [InlineData("note", "partial", 0)]
    [InlineData("note", "epoch", 0)]
    [InlineData("note", "postimage", 0)]
    [InlineData("note", "identity", 0)]
    [InlineData("note", "linked", 0)]
    [InlineData("note", "signed", 0)]
    [InlineData("note", "graph-target", 0)]
    [InlineData("basis", "wrong-field", 0)]
    [InlineData("note", "company", 1)]
    [InlineData("note", "company-changed", 0)]
    [InlineData("note", "company-unproved", 0)]
    [InlineData("note", "company-zero", 0)]
    [InlineData("note", "company-stage", 0)]
    [InlineData("basis", "company-wrong-field", 0)]
    public void OwnSingleNoteRetainsTheUnchangedGraphOnlyAfterExactNativeAndJournalProof(string field, string mode, int termsReads)
    {
        var epoch = Guid.NewGuid(); var owner = new SqlSectionIdentity(1,2,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        bool company = mode.StartsWith("company",StringComparison.Ordinal);
        if (company) owner = owner with { CompanyId = mode == "company-zero" ? 0L : 18L,
            StageOf = mode == "company-stage" ? 19L : null };
        var floor = new SqlWriteFeedCursor(epoch,10,1,7);
        var beforeNote = Leaf(epoch,field:field,note:"старое",noteOwner:company ? owner : null);
        var command = SqlSchema32NoteCommand.Create(Guid.NewGuid().ToString("N"),beforeNote,Guid.NewGuid(),Guid.NewGuid(),"новое");
        var receipt = new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var target = receipt.Changes[0].Target;
        var native = Leaf(epoch,field:field,note:mode == "postimage" ? "чужое" : "новое",
            noteOwner: mode == "company-changed" ? owner with { CompanyId=29L } : company && mode != "company-unproved" ? owner : null);
        bool verified = field == "cost_note" ? command.MatchesSingleMaterialNoteReadback(receipt,
            new Dictionary<(long,string),SqlNoteWriteBaseline> { [(4L,field)] = native }) : command.MatchesEstimateTextReadback(receipt,native);
        Assert.Equal(mode is not ("postimage" or "company-changed" or "company-unproved"),verified);
        Assert.Equal(mode is "company" or "company-changed",native.IsIndependentCompanyRootNote);
        var page = new SqlWriteFeedPage(new(epoch,11,1,7), [new(mode == "foreign" ? Guid.NewGuid() : receipt.OperationId,
            receipt.ClientSessionId,epoch,receipt.RequestFingerprint,11,[target])], more:mode == "partial");
        var cells = new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Contract,1,"object_id")] = V(2L), [new(SqlWriteEntity.Object,2,"archived")] = V(false),
            [new(SqlWriteEntity.System,3,"contract_id")] = V(1L), [new(SqlWriteEntity.Position,4,"system_id")] = V(3L),
            [new(SqlWriteEntity.Position,4,"parent_id")] = V(null), [new(SqlWriteEntity.Position,4,"stage_src")] = V(null),
            [new(SqlWriteEntity.Position,4,"out_of_kp")] = V(false), [new(SqlWriteEntity.Position,4,"name")] = V(mode == "identity" ? "Другой" : "Кран"),
            [new(SqlWriteEntity.Position,4,"unit")] = V("шт"), [new(SqlWriteEntity.Position,4,"qty")] = V(Math.BitIncrement(8d)),
            [new(SqlWriteEntity.Position,4,"formulas")] = V("{}"), [new(SqlWriteEntity.Position,4,"purchase_price")] = V(null)
        };
        if (mode == "linked") cells[new(SqlWriteEntity.Contract,5,"stage_of")] = V(1L);
        if (mode == "signed") cells[new(SqlWriteEntity.Act,6,"signed")] = V(true);
        if (mode == "graph-target") cells[target] = V("старое");
        var before = new SqlLinkedFinancialGraph.Snapshot(1,cells);
        int reads=0;
        var result = SqlLinkedFinancialGraph.AfterOwnNote(before, mode == "epoch" ? owner with { ProtocolEpoch = Guid.NewGuid() } : owner,
            floor,page,native,receipt,()=>{++reads; return mode != "terms";});
        Assert.Equal(termsReads,reads);
        if (mode is "ok" or "company") Assert.Same(before,result);
        else Assert.Null(result); // caller uses canonical full reader on every refusal
        Assert.Equal(cells.Count,before.Cells.Count);
        Assert.DoesNotContain("dbo.positions",SqlLinkedFinancialGraph.LiteralTermsSql);
        Assert.DoesNotContain("dbo.act_lines",SqlLinkedFinancialGraph.LiteralTermsSql);
    }

    [Fact]
    public void NoteGraphReuseIsFedByVerifiedSparseOriginalsNotTheFallbackFullPublication()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.MaterialMarkup.cs"));
        var note = app.Split("private static ScopedFinancialBasis? TryReadOwnCellFinancial(")[1]
            .Split("else if (pending is null && readIdentity is not null && sparse.Writes is [(SqlFinancialGraphCommand")[0];
        Assert.Contains("verifiedCells is not null",note);
        Assert.Contains("readIdentity.Owner == original.Identity",note);
        Assert.Contains("verifiedCells.MatchesEstimateTextReceipt(note,ownNote)",note);
        Assert.Contains("note.MatchesSingleMaterialNoteReadback(ownNote,verifiedCells.AdditionalText)",note);
        Assert.Contains("SqlLinkedFinancialGraph.AfterOwnNote(original.Graph",note);
        var scoped = File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.ScopedCells.cs"));
        var nativeRead = scoped.Split("private ScopedCells? ReadCellOriginals(")[1].Split("private static bool IsScopedBurstField")[0];
        Assert.Contains("beforeNote.IsIndependentCompanyRootNote",nativeRead);
        Assert.Contains("includeEstimateFields: companyNotes is not null, expectedEpoch: epoch, estimateNoteIds: companyNotes",nativeRead);
        Assert.Contains("!basis.Writes.All(w => fresh.MatchesReceipt(w.Adapter, w.Receipt))",nativeRead);
        var parent = File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.ScopedDiscount.cs"));
        Assert.Contains("identityCells?.Owner == structureIdentity && (sparseCells is not null ||",parent);
        Assert.Contains("!retainedLiteralStructure && companyGraphs.Length == 1 && !checkpoint.HistoryLost",parent);
        Assert.Contains("probeKinds is not null && enabled.SetEquals(probeKinds)) ? identityCells : null, pairNative, literalSession, sparseCells",parent);
        Assert.Contains("AdvanceOwnCompanyQuantity(connection,transaction,company,companyReceipt,original,readIdentity,floor,page,session,token)",app);
        Assert.Contains("company.AfterOwnCompanyQuantity(displayed,readIdentity,floor,page,receipt,session,RootCurrent",app);
        Assert.Contains("RequireIndependentCompanyRow(connection,transaction,owner,id,token)",app);
        Assert.Contains("SqlFinancialGraphCommand.AfterOwnIdentityCompanyQuantities(before,prior.Original,advanced",app);
        Assert.Contains("companySparse?.IdentityReceipts ??",parent);
        var publication = app.Split("private static ScopedFinancialBasis? ReadScopedFinancialBasisForMarkupPublication(")[1];
        Assert.True(publication.IndexOf("tryOwnCell() is { } own",StringComparison.Ordinal) <
            publication.IndexOf("var basis = ReadScopedFinancialBasis(",StringComparison.Ordinal));
    }

    [Fact]
    public void FinancialGraphReuseCannotOutliveCurrentOwnerCheckpointRulesOrRejectedReadOnlyProof()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var markup=App("EstimateView.MaterialMarkup.cs");
        Assert.Contains("!EstimateReader.SameFinancialReuseTerms(sparse.Document,document)",markup);
        Assert.Contains("!cursor.IsCompletedContinuationOf(floor)",markup);
        Assert.Contains("original.Identity.ProtocolEpoch!=cursor.ProtocolEpoch",markup);
        Assert.Contains("original.Graph.OwnerId!=contract",markup);
        Assert.Contains("SqlLinkedFinancialGraph.LiteralTermsCurrent(connection, transaction, original.Graph, token)",markup);
        Assert.Contains("SqlLinkedFinancialGraph.LiteralSystemTermsCurrent(connection,transaction,original.Graph,token)",markup);
        Assert.Contains("systems && (original.Identity.CompanyId is not null || original.IndependentCompanyQuantities is not null",markup);
        Assert.Contains("page.HasSilentJournalEntries || sparse.Document.Totals.Smr!=document.Totals.Smr",markup);
        var parent=App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("checkpoint.HistoryLost || probeKinds is null || !enabled.SetEquals(probeKinds) ? null",parent);
        var publication=markup.Split("private static ScopedFinancialBasis? ReadScopedFinancialBasisForMarkupPublication(")[1];
        int proof=publication.IndexOf("tryOwnCell() is { } own",StringComparison.Ordinal);
        int rejected=publication.IndexOf("catch (Exception ex) when (ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)",StringComparison.Ordinal);
        int full=publication.IndexOf("var basis = ReadScopedFinancialBasis(",StringComparison.Ordinal);
        Assert.True(proof>=0 && rejected>proof && full>rejected);
        Assert.Contains("!markup.MatchesMaterialMarkupHistoryReadback",publication);
        Assert.Contains("!summary.MatchesSummaryPlanClearReadback",publication);
    }

    [Fact]
    public void CompanyLiteralQuantityUsesSameSparseRowAndIdentityBeforeAnyPublication()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var app=App("EstimateView.MaterialMarkup.cs");
        var sparse=app.Split("private static CompanyScalarSparse? TryReadOwnCompanyScalarSparse(")[1].Split("// The #956 native/display route")[0];
        Assert.Contains("!page.ProvesCellWrites(floor,sparse.Writes.Select(w=>w.Receipt).ToArray(),exactFifo:sparse.Writes.Length>1)",sparse);
        Assert.Contains("sparse.Cells.Numbers.ContainsKey((value.Target.Id,value.Target.Field))",sparse);
        Assert.Contains("SqlEstimateIdentityOriginal.MatchesDisplayOwner(sparse.Document,metadata,owner,floor)",sparse);
        var read=sparse.IndexOf("EstimateReader.ReadSparseSqlAsync",StringComparison.Ordinal);
        var identity=sparse.IndexOf("before.AfterOwnCompanyQuantities",StringComparison.Ordinal);
        var graph=sparse.IndexOf("AdvanceOwnCompanyQuantity(conn,tx",StringComparison.Ordinal);
        Assert.True(read>=0 && identity>read && graph>identity);
        Assert.Contains("identityReady: (row,sale)=>nativeRows.Add(row.Id,(row,sale))",sparse);
        var refused=sparse.IndexOf("if(financial is null)return null;",StringComparison.Ordinal);
        var retained=sparse.IndexOf("prior.FinancialRoots?.RetainAfterOwnScalar(prior.Original,financial,command,receipt,session,floor,page,cursor)",StringComparison.Ordinal);
        var published=sparse.IndexOf("return new(document,metadata,advanced,new ScopedFinancialBasis(cursor,financial){FinancialRoots=retained});",StringComparison.Ordinal);
        Assert.True(refused>graph && retained>refused && published>retained);
        var parent=App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("ReferenceEquals(_scopedIdentityCursor,requiredDisplayed)",parent);
        Assert.Contains("if(companySparse is { } verified)",parent);
        Assert.Contains("document=verified.Document; metadata=verified.Metadata; sparseCells=sparse!.Cells;",parent);
        Assert.Contains("if (reverseLabelQtyOpening is null && companySparse is null && checkCells",parent);
        Assert.Contains("SqlEstimateIdentityOriginal? identityCells = companySparse?.Identity",parent);
        // The separate mixed-supplier receipt is a guarded later fallback,
        // not a replacement for the verified company scalar's exact basis.
        var supplierStart=parent.IndexOf("ScopedFinancialBasis? retainedMixedSupplierFinancial=null;",StringComparison.Ordinal);
        var basisStart=parent.IndexOf("var financialBasis = passiveRestOpening || historicalSparse is not null?null:companySparse?.Financial ?? retainedHeaderFinancial ?? retainedSystemFinancial ?? retainedMixedSupplierFinancial ?? ReadScopedFinancialBasisForMarkupPublication",StringComparison.Ordinal);
        Assert.True(supplierStart>=0 && basisStart>supplierStart);
        var supplier=parent[supplierStart..basisStart];
        // Passive remainder opening skips only a negative initial capability
        // probe. A displayed owner, publication, receipt or sparse read must
        // still use the existing financial-basis chain below.
        Assert.Contains("var passiveRestOpening = metadata.StageRest && requiredDisplayed is null && string.IsNullOrEmpty(publishedRevision)",supplier);
        Assert.Contains("pending is null && !hasCellReadbacks && stageReadbacks.Length==0 && sparse is null",supplier);
        Assert.Contains("HistoryOwnerCurrent:true,Command.Adapter:SqlMaterialSupplierCreateCommand {IsSummaryMixed:true}",supplier);
        Assert.Contains("ReferenceEquals(supplierBefore.Cursor,supplierFloor)",supplier);
        Assert.Contains("identityCells is {EstimateCells:true} supplierIdentity && supplierIdentity.Owner==structureIdentity",supplier);
        Assert.Contains("!checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=supplierFloor.Version",supplier);
        Assert.Contains("mixedSupplierKinds is not null && enabled.SetEquals(mixedSupplierKinds)",supplier);
        Assert.Contains("stageReadbacks.Length==0 && !hasCellReadbacks",supplier);
        Assert.Contains("beforeSupplier.Totals==document.Totals && beforeSupplier.Positions==document.Positions",supplier);
        Assert.Contains("EstimateReader.SameFinancialReuseTerms(beforeSupplier,document)",supplier);
        Assert.Contains("mixedSupplierPage.Cursor.IsSameCompletedCheckpoint(cursor)",supplier);
        var witnessStart=supplier.IndexOf("mixedSupplier.AdvanceOwnMixedSupplierPublication(",StringComparison.Ordinal);
        var terminalWitness=supplier.IndexOf("SqlLinkedFinancialGraph.LinkedTerminalCurrent(conn,tx,graph,ids,ct)",StringComparison.Ordinal);
        var retain=supplier.IndexOf("retainedMixedSupplierFinancial=new(cursor,retained);",StringComparison.Ordinal);
        Assert.True(witnessStart>=0 && terminalWitness>witnessStart && retain>terminalWitness);
        Assert.Contains("companyGraphs.Length is >=1 and <=SqlWriteQueueMode.MaxPendingCommands",parent);
        Assert.Contains("companySparse?.IdentityReceipts is null && companyGraphs.Length > 0",parent);
        Assert.Contains("SqlFinancialGraphCommand.AfterOwnCompanyGraphQuantities(prior.Original,advanced,floor,page,writes,session,RootsCurrent,TermsCurrent)",sparse);
        Assert.Contains("writes.Select(w=>w.Receipt.OperationId).ToHashSet()",sparse);
        Assert.Contains("IndependentCompanyRowsCurrent(conn,tx,advanced.Owner,ids,token)",sparse);
        Assert.Contains("SupportsDirectCompanyQuantities(prior.Original,values.Select(v=>v.Target.Id))",sparse);
        var reader=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Domain","EstimateReader.Sparse.cs"));
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,schema32Snapshot)",reader);
        Assert.Contains("ids.Count>SqlWriteQueueMode.MaxPendingCommands",reader);
        Assert.Contains("current.NativePositionOrders!.TryGetValue(p.Id,out var old)",reader);
        Assert.Contains("SqlEstimateIdentityOriginal.ReadDisplayRow(r,identityBudget!)",reader);
        Assert.Contains("WithSparseSqlTotals(conn,current,token,schema32Snapshot",reader);
        Assert.Contains("!MatchesSparseHeaderTerms(current,terms,vat,nativeDiscount)",reader);
    }

    [Fact]
    public void CompanyKpIdentitySparseRequiresItsTypedJournalArtifactBeforeTheGraphHandoff()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var collector=App("EstimateView.ScopedCells.cs").Split("private CellReadback? CollectCellReadback()")[1].Split("private ScopedCells? ReadCellOriginals(")[0];
        Assert.Contains("burst.CompanyRows is { Count:>=1 and <=SqlWriteQueueMode.MaxPendingCommands }",collector);
        Assert.Contains("burst.CostTabOwner is null && companyInput.Command.Adapter is SqlEstimateIdentityCommand",collector);
        Assert.Contains("burst.CostTabOwner is not null && companyInput.Command.Adapter is SqlFinancialGraphCommand",collector);
        Assert.Contains("companyGraph.OwnLiteralCompanyQuantity(companyReceipt,_scopedSession)",collector);
        Assert.Contains("OwnCellReceipt(burst,companyInput)",collector);
        Assert.Contains("burst.CompanyRows.SetEquals(burst.Accepted.Select(i=>i.Id))",collector);
        Assert.Contains("burst.Accepted.Select(i=>(i.Command.Adapter,i.ConfirmedReceipt!)).ToArray()",collector);
        Assert.Contains("companyIdentity.OwnLiteralCompanyQuantity(companyReceipt,_scopedSession,heldIdentity)",collector);
        var sparse=App("EstimateView.MaterialMarkup.cs").Split("private static CompanyScalarSparse? TryReadOwnCompanyScalarSparse(")[1].Split("// The #956 native/display route")[0];
        var owner=sparse.IndexOf("var nativeOwner=SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,contract,token)",StringComparison.Ordinal);
        var verify=sparse.IndexOf("SqlEstimateIdentityCommand.ReadCompanyQuantityReceipts(conn,tx,before,advanced,nativeOwner,identityWrites,session,token)",StringComparison.Ordinal);
        var advance=sparse.IndexOf("SqlFinancialGraphCommand.AfterOwnIdentityCompanyQuantities(before,prior.Original,advanced",StringComparison.Ordinal);
        Assert.True(owner>=0 && verify>owner && advance>verify);
        Assert.DoesNotContain("ownIdentity.ReadReceiptValues",sparse);
        var db=Path.Combine(root.FullName,"src","GmcSmeta.Core","Db");
        var reader=File.ReadAllText(Path.Combine(db,"SqlEstimateIdentityCommand.Sql.cs"));
        Assert.Contains("ReadSingleRowProofBatch(conn,tx,writes,writes.Any(w=>w.Command.IsCostTabRootText),token)",reader);
        Assert.Contains("WHERE w.receipt_version=1 AND w.outcome=1 ORDER BY q.n",reader);
        Assert.Contains("reader.GetGuid(1)!=intent.ClientSessionId",reader);
        Assert.Contains("hash.AsSpan().SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))",reader);
        Assert.Contains("DecodePayloadValue(reader,3,writes[ordinal].Command.ProofBytes)",reader);
        var company=File.ReadAllText(Path.Combine(db,"SqlEstimateIdentityCommand.CompanyQuantityReadback.cs"));
        Assert.Contains("ReadSingleRowProofBatch(conn,tx,writes,readIncomingLinks:false,token)",company);
        Assert.Contains("proofs.Any(p=>p is null)",company);
        Assert.Contains("MatchesCompanyQuantityNativeReceipt(receipt,displayed,native,currentOwner,command.DecodeProof(proof.Payload,new(command.Intent)))",company);
    }

    [Fact]
    public void CompanySaleUsesTheSameSparseDisplayAndRawPriceWithTheDirectVerifiedPendingReceipt()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var collector=App("EstimateView.ScopedCells.cs").Split("private CellReadback? CollectCellReadback()")[1];
        Assert.Contains("sale.OwnLiteralCompanySale(single.Receipt,_scopedSession) is not null",collector);
        var parent=App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("ReferenceEquals(acceptedCompany.Receipt,companyReceipt)",parent);
        Assert.Contains("sale.OwnLiteralCompanySale(companyReceipt,literalSession) is not null",parent);
        Assert.Contains("estimate_scoped_company_price_sparse",parent);
        var sparse=App("EstimateView.MaterialMarkup.cs").Split("private static CompanyScalarSparse? TryReadOwnCompanyScalarSparse(")[1].Split("// The #956 native/display route")[0];
        Assert.Contains("company.OwnLiteralCompanyQuantity(receipt,session) ??",sparse);
        Assert.Contains("sparse.Writes.Length==1 ? company.OwnLiteralCompanySale(receipt,session) ?? company.OwnLiteralCompanyPlan(receipt,session) : null",sparse);
        Assert.Contains("identityReady: (row,sale)=>nativeRows.Add(row.Id,(row,sale))",sparse);
        Assert.Contains("before.AfterOwnCompanySale(nonce,owner,nativeRows[saleValue.Target.Id].Row,saleValue,nativeRows[saleValue.Target.Id].Sale)",sparse);
        Assert.Contains("nativeRows[values[0].Target.Id].Sale",sparse);
        var reader=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Domain","EstimateReader.Sparse.cs"));
        Assert.Contains("nativeSale=SqlWriteValue.From(r.IsDBNull(7) ? null : r.GetValue(7))",reader);
        var writer=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlFinancialGraphCommand.cs"));
        Assert.Contains("directCompanySale=field==\"price\" && inputs.Count==1",writer);
    }

    [Fact]
    public void CompanyOwnHistorySparseUsesCurrentIdentityAndDoesNotRereadItsVerifiedStructuralReceipt()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var collector=App("EstimateView.ScopedCells.cs").Split("private CellReadback? CollectCellReadback()")[1];
        Assert.Contains("single.HistoryOwnerCurrent && single.Command.Adapter is SqlFinancialGraphCommand",collector);
        Assert.Contains("single.HistoryOwnerCurrent && single.Command.Adapter is SqlEstimateIdentityCommand identityHistory",collector);
        Assert.Contains("identityHistory.OwnLiteralCompanyQuantity(single.Receipt,_scopedSession,historyIdentity)",collector);
        var parent=App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("pendingReadback is { HistoryOwnerCurrent:true } acceptedCompany",parent);
        Assert.Contains("ReferenceEquals(acceptedCompany.Receipt,companyReceipt)",parent);
        Assert.Contains("companySparse?.StructuralReceipt ?? identity.ReadReceiptValues",parent);
        var command=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlEstimateIdentityCommand.CompanyQuantityReadback.cs"));
        Assert.Contains("displayed.Rows.TryGetValue(id,out var shown) || shown!=before[id]",command);
        var app=App("EstimateView.MaterialMarkup.cs");
        Assert.Contains("ReadCompanyQuantityReceipts(conn,tx,before,advanced,nativeOwner,identityWrites,session,token)",app);
        Assert.Contains("verified.Select(v=>v.Receipt.OperationId).ToHashSet(),verified.Count==1 ? verified[0].Verified : null",app);
    }

    [Theory]
    [InlineData("ok", 1)]
    [InlineData("rules", 1)]
    [InlineData("partial", 0)]
    [InlineData("missing", 0)]
    [InlineData("foreign", 0)]
    [InlineData("other-session", 0)]
    [InlineData("same-position", 0)]
    [InlineData("postimage", 0)]
    [InlineData("preimage", 0)]
    [InlineData("map", 0)]
    public void MixedQtyAndSaleReadEachOwnPostimageBeforeOneTermsReadAndOneProjection(string mode, int termsReads)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        var floor = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var owner = new SqlSectionIdentity(1,2,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var target2 = mode == "same-position" ? 4L : 5L;
        (SqlPurchasePriceOriginal, SqlWriteReceipt) Make(long id, SqlPositionNumericField field, Guid client)
        {
            var root = Leaf(epoch, id);
            var baseline = new SqlScopedNumericCell(root, field, V(8d), V(null));
            var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, baseline, Guid.NewGuid(), client,
                "12", requireInEstimate:true, formulaCreationFromEstimateEditor:true);
            var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(d =>
                new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
            return (new(root, V(mode == "postimage" && field == SqlPositionNumericField.Quantity ? Math.BitIncrement(12d) : 12d),
                V(mode == "map" && field == SqlPositionNumericField.Quantity ? null : "{}"), field), receipt);
        }
        var a = Make(4, SqlPositionNumericField.SalePrice, session);
        var b = Make(target2, SqlPositionNumericField.Quantity, mode == "other-session" ? Guid.NewGuid() : session);
        SqlWriteNotification Notice(SqlWriteReceipt own, int version) => new(
            mode == "foreign" && version == 12 ? Guid.NewGuid() : own.OperationId, own.ClientSessionId,
            epoch, own.RequestFingerprint, version, [own.Changes[1].Target]);
        var notices = new[] { Notice(a.Item2,11), Notice(b.Item2,12) };
        var page = new SqlWriteFeedPage(new(epoch,12,1,7), mode == "missing" ? notices[..1] : notices, more: mode == "partial");
        Dictionary<SqlWriteTarget,SqlWriteValue> Cells(bool after)
        {
            var c = new Dictionary<SqlWriteTarget,SqlWriteValue> { [new(SqlWriteEntity.System,3,"contract_id")]=V(1L),
                [new(SqlWriteEntity.Object,2,"archived")]=V(false) };
            foreach (var id in new[] {4L,5L})
            {
                void Add(string f,object? v) => c[new(SqlWriteEntity.Position,id,f)] = V(v);
                Add("system_id",3L); Add("name","Кран"); Add("unit","шт"); Add("parent_id",null);
                Add("stage_src",null); Add("out_of_kp",false); Add("formulas","{}");
                Add("qty",id == 5 && after ? 12d : id == 5 && mode == "preimage" ? Math.BitIncrement(8d) : 8d);
                Add("price",id == 4 && after ? 12d : 8d);
            }
            return c;
        }
        var before = new SqlLinkedFinancialGraph.Snapshot(1,Cells(false));
        int reads = 0;
        var result = SqlLinkedFinancialGraph.AfterOwnLiterals(before,owner,floor,page,[a,b], () => { reads++; return mode != "rules"; });
        Assert.Equal(termsReads, reads);
        if (mode != "ok") { Assert.Null(result); return; }
        Assert.NotNull(result);
        Assert.True(SqlLinkedFinancialGraph.Same(new(1,Cells(true)), result));
        Assert.True(SqlLinkedFinancialGraph.Same(new(1,Cells(false)), before)); // immutable predecessor
    }

    [Theory]
    [InlineData(3, null, "ok", true, true)]
    [InlineData(SqlWriteQueueMode.MaxPendingCommands, null, "ok", true, true)]
    [InlineData(SqlWriteQueueMode.MaxPendingCommands+1, null, "over-budget", false, false)]
    [InlineData(4, null, "repeat-nonfirst", false, false)]
    [InlineData(2, SqlPositionNumericField.SalePrice, "ok", true, true)]
    [InlineData(3, SqlPositionNumericField.SalePrice, "ok", true, true)]
    [InlineData(SqlWriteQueueMode.MaxPendingCommands, SqlPositionNumericField.SalePrice, "ok", true, true)]
    [InlineData(2, SqlPositionNumericField.Quantity, "ok", true, true)]
    [InlineData(SqlWriteQueueMode.MaxPendingCommands, SqlPositionNumericField.Quantity, "ok", true, true)]
    [InlineData(3, SqlPositionNumericField.Quantity, "repeat-nonfirst", false, false)]
    [InlineData(3, SqlPositionNumericField.SalePrice, "stale-last", true, false)]
    [InlineData(3, SqlPositionNumericField.Quantity, "wrong-receipt", false, false)]
    [InlineData(3, SqlPositionNumericField.SalePrice, "swapped-page", true, false)]
    [InlineData(3, null, "foreign-session", false, false)]
    [InlineData(3, null, "wrong-receipt", false, false)]
    [InlineData(3, null, "swapped-page", true, false)]
    [InlineData(3, null, "missing-page", true, false)]
    [InlineData(3, null, "same-commit", true, false)]
    [InlineData(3, null, "stale-last", true, false)]
    public void LiteralSeriesNeedsTheWholeBoundedOrderedReadback(int count,SqlPositionNumericField? uniform,
        string mode,bool admitted,bool applied)
    {
        Guid epoch=Guid.NewGuid(),session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        var owner = new SqlSectionIdentity(1,2,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var floor = new SqlWriteFeedCursor(epoch,10,1,7);
        var writes = new (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[count];
        var edits = new (SqlPurchasePriceOriginal Native,SqlWriteReceipt Own)[count];
        var notices = new List<SqlWriteNotification>();
        var cells = new Dictionary<SqlWriteTarget,SqlWriteValue> { [new(SqlWriteEntity.Object,2,"archived")]=V(false),
            [new(SqlWriteEntity.System,3,"contract_id")]=V(1L) };
        for (var i=0;i<count;i++)
        {
            var id = 4L+i-(mode=="repeat-nonfirst" && i==count-1 ? 1 : 0);
            var field = uniform ?? (i%2==1 ? SqlPositionNumericField.Quantity : SqlPositionNumericField.SalePrice);
            var client = mode=="foreign-session" && i==count-1 ? Guid.NewGuid() : session;
            var leaf = Leaf(epoch,id);
            var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,new(leaf,field,V(8d),V(null)),Guid.NewGuid(),client,
                "12",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            var receipt = new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
            if (mode=="wrong-receipt" && i==count-1) receipt=writes[0].Receipt;
            writes[i]=(command,receipt);
            edits[i]=(new(leaf,V(mode=="stale-last"&&i==count-1 ? Math.BitIncrement(12d) : 12d),V("{}"),field),receipt);
            var version = 11L+i-(mode=="same-commit" && i==count-1 ? 1 : 0);
            notices.Add(new(receipt.OperationId,receipt.ClientSessionId,epoch,receipt.RequestFingerprint,version,[receipt.Changes[1].Target]));
            void Add(string f,object? v)=>cells[new(SqlWriteEntity.Position,id,f)]=V(v);
            Add("system_id",3L); Add("name","Кран"); Add("unit","шт"); Add("parent_id",null); Add("stage_src",null);
            Add("out_of_kp",false); Add("formulas","{}"); Add("qty",8d); Add("price",8d);
        }
        if (mode=="swapped-page") (notices[1],notices[2])=(notices[2],notices[1]);
        if (mode=="missing-page") notices.RemoveAt(1);
        Assert.Equal(admitted,SqlPurchasePriceKeyCommand.IsIndependentLiteralSeries(writes));
        var page=new SqlWriteFeedPage(new(epoch,10+count,1,7),notices);
        var before=new SqlLinkedFinancialGraph.Snapshot(1,cells); int reads=0;
        var result=SqlLinkedFinancialGraph.AfterOwnLiterals(before,owner,floor,page,edits,()=>{reads++;return true;});
        Assert.Equal(applied ? 1 : 0,reads);
        if (!applied) { Assert.Null(result); return; }
        Assert.Single(SqlFeedSnapshot.Batches(edits.Select(e=>e.Native.PositionId).ToArray(),
            SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice));
        foreach (var e in edits) cells[e.Own.Changes[1].Target]=V(12d);
        Assert.True(SqlLinkedFinancialGraph.Same(new(1,cells),result!));
        Assert.All(edits,e=>Assert.Equal(8d,before.Cells[e.Own.Changes[1].Target].Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SeriesRejectsDependencyBetweenLaterMembersEvenWhenFirstIsIndependent(bool reverse)
    {
        var roots=new HashSet<SqlWriteTarget>(); var reads=new HashSet<SqlWriteTarget>();
        SqlWriteTarget P(long n) => new(SqlWriteEntity.Position,n,"price");
        SqlWriteIntent Step(long n,long? read=null) =>
            new(Guid.NewGuid(),Guid.NewGuid(),"test",[new(P(n),V(1d),V(2d))],
                read.HasValue ? [new(P(read.Value),V(5d))] : []);
        Assert.True(SqlPurchasePriceKeyCommand.IndexIndependentTargets(Step(1),roots,reads));
        Assert.True(SqlPurchasePriceKeyCommand.IndexIndependentTargets(reverse ? Step(2) : Step(3,2),roots,reads));
        Assert.False(SqlPurchasePriceKeyCommand.IndexIndependentTargets(reverse ? Step(3,2) : Step(2),roots,reads));
        Assert.True(SqlPurchasePriceKeyCommand.IndexIndependentTargets(Step(4),roots,reads));
    }

    [Theory]
    [InlineData(true,"12",true)]
    [InlineData(false,"12",true)]
    [InlineData(false,"=2+10",false)]
    public void InputLaneUsesTheExistingRootCommandAndItsFullDomainScopes(bool estimateEditor,string value,bool literal)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        SqlWritePreparedCommand Prepare(long id,string input,bool inEstimate=true)
        {
            var c=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,
                new(Leaf(epoch,id),SqlPositionNumericField.Quantity,V(8d),V(null)),
                Guid.NewGuid(),session,input,requireInEstimate:inEstimate,formulaCreationFromEstimateEditor:estimateEditor);
            return SqlWriteExecutor.Prepare(c.Intent,c);
        }
        var a=Prepare(4,value);var b=Prepare(5,"12");var overlap=Prepare(4,"13");
        Assert.Equal(literal,((SqlPurchasePriceKeyCommand)a.Adapter).IsOrdinaryInputLiteral);
        Assert.True(((SqlPurchasePriceKeyCommand)b.Adapter).IsOrdinaryInputLiteral);
        Assert.False(((SqlPurchasePriceKeyCommand)Prepare(5,"12",false).Adapter).IsOrdinaryInputLiteral);
        Assert.False(a.DomainScope.ConflictsWith(b.DomainScope));
        Assert.True(a.DomainScope.ConflictsWith(overlap.DomainScope));
    }

    [Theory]
    [InlineData(true,"2,675")]
    [InlineData(false,"2,675432")]
    public void OrdinaryQuantityEditorUsesMatchingNativeValueNotItsDisplay(bool summary,string expectedDisplay)
    {
        var epoch=Guid.NewGuid();
        const double raw=2.67543249d;
        Func<decimal,string> display=summary ? NumberText.QtyText : Money.EditorText;
        var shown=display(Money.FromDouble(raw));
        Assert.Equal(expectedDisplay,shown);
        SqlScopedNumericCell Cell(double qty,long id=4,string? formula=null) =>
            new(Leaf(epoch,id),SqlPositionNumericField.Quantity,V(qty),V(formula));
        var original=Cell(raw);
        var literal=Assert.IsType<string>(original.ExactEditorLiteral(Cell(raw),shown,display));
        Assert.True(NumberText.SamePlainLiteral(literal,"2,675432490"));
        Assert.False(NumberText.SamePlainLiteral(literal,shown));
        Assert.Null(original.ExactEditorLiteral(Cell(Math.BitIncrement(raw)),shown,display));
        Assert.Null(original.ExactEditorLiteral(Cell(raw,5),shown,display));
        Assert.Null(original.ExactEditorLiteral(Cell(raw,formula:"\"1+1\""),shown,display));
        Assert.Null(original.ExactEditorLiteral(Cell(raw),"3",display));
        Assert.Null(original.ExactEditorLiteral(null,shown,display));
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public void CompanyCostEditorUsesTheSameExactNativeScalarAsKpWithoutRoundingTheOtherOperand(bool quantity,bool summary)
    {
        const double rawQty=2.67543249d, rawPrice=12.345678912d;
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"kp","kp",17,null,null,"",null,null,null,false,true);
        var nonce=Guid.NewGuid().ToString("N");var map=V("{}");
        var row=new SqlEstimateIdentityOriginal.Row(4,3,null,null,false,V("Кран"),V("шт"),V(71L),V(rawQty),V(null),V("{}"),map);
        SqlEstimateIdentityOriginal Identity(SqlEstimateIdentityOriginal.Row r,SqlSectionIdentity? other=null)=>
            new(nonce,other??owner,[r]){EstimateCells=true};
        SqlWriteTarget P(string field)=>new(SqlWriteEntity.Position,4,field);
        var native=new Dictionary<SqlWriteTarget,SqlWriteValue>{{P("qty"),V(rawQty)},{P("price"),V(rawPrice)},
            {P("name"),row.Name},{P("unit"),row.Unit},{P("system_id"),V(3L)},{P("parent_id"),V(null)},
            {P("stage_src"),V(null)},{P("out_of_kp"),V(false)},{P("formulas"),map},
            {new(SqlWriteEntity.System,3,"contract_id"),V(1L)}};
        var parent=new SqlFinancialGraphOriginal(nonce,owner,new(1,native)) {EstimateCells=true,IndependentCompanyQuantities=new HashSet<long>{4}};
        var cost=parent with {EstimateCells=false,Graph=new(1,native)};
        var raw=quantity ? rawQty : rawPrice; var field=quantity?SqlPositionNumericField.Quantity:SqlPositionNumericField.SalePrice;
        Func<decimal,string> display=quantity && summary ? NumberText.QtyText : Money.EditorText;
        var shown=display(Money.FromDouble(raw));
        string? Read(SqlFinancialGraphOriginal? other=null,SqlEstimateIdentityOriginal? original=null,string? text=null,long system=3) =>
            SqlScopedNumericCell.ExactCompanyEditorLiteral(other??cost,parent,original??Identity(row),4,system,field,text??shown,display);
        var literal=Assert.IsType<string>(Read());
        // Exactly the same native text as the КП graph/identity editor.
        Assert.Equal(SqlScopedNumericCell.DisplayEvidence(V(raw),V(null)),literal);
        Assert.True(NumberText.SamePlainLiteral(literal,raw.ToString("R",System.Globalization.CultureInfo.InvariantCulture)));
        Assert.False(NumberText.SamePlainLiteral(literal,shown));
        SqlFinancialGraphOriginal Change(string column,object? value)
        {
            var cells=cost.Graph.Cells.ToDictionary();cells[P(column)]=V(value);return cost with {Graph=new(1,cells)};
        }
        Assert.Null(Read(Change("qty",Math.BitIncrement(rawQty))));
        Assert.Null(Read(Change("price",Math.BitIncrement(rawPrice)))); // both operands, not only the edited one
        Assert.Null(Read(Change("formulas","{} ")));
        Assert.Null(Read(Change("name","Другой кран")));
        Assert.Null(Read(Change("stage_src",5L)));
        Assert.Null(Read(original:Identity(row with {Quantity=V(Math.BitIncrement(rawQty))})));
        Assert.Null(Read(original:Identity(row with {Formulas=V("{} ")})));
        Assert.Null(Read(original:Identity(row,owner with {CompanyId=18})));
        Assert.Null(Read(cost with {FixtureNonce=Guid.NewGuid().ToString("N")}));
        Assert.Null(Read(cost with {IndependentCompanyQuantities=new HashSet<long>()}));
        Assert.Null(Read(cost with {EstimateCells=true}));
        Assert.Null(Read(text:"3"));
        Assert.Null(Read(system:7));
    }

    [Fact]
    public void BothCostTabCompanyEditorsPinNativeLiteralBeforeTheirExistingNoOpAndOwnWriter()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App",file));
        var preview=App("EstimateView.PricePreview.cs");
        var open=preview.Split("private void OpenCostLiteral(")[1].Split("private static bool CostEditorUnchanged")[0];
        Assert.Contains("floor.Version!=owner.Version || !floor.IsCompletedContinuationOf(owner)",open);
        Assert.Contains("!ReferenceEquals(_scopedIdentityCursor,owner)",open);
        Assert.Contains("companyQuantity && !CompanyQuantityAvailable(id,_visibleEstimateMode)",open);
        Assert.Contains("SqlScopedNumericCell.ExactCompanyEditorLiteral(companyBasis.Original,parent.Original,identity,id,system,field,shown,display)",open);
        Assert.True(open.IndexOf("remember(literal)",StringComparison.Ordinal)<open.IndexOf("box.SetCurrentValue(TextBox.TextProperty,literal)",StringComparison.Ordinal));
        var materials=App("EstimateView.Materials.cs");
        Assert.Contains("edit.Field==\"qty\" ? edit.CompanyQuantityBasis : edit.FinancialSale",materials);
        Assert.Contains("ReferenceEquals(companyBasis,_scopedMaterialsFinancial)",materials);
        Assert.Contains("edit.Input,Money.EditorText,text=>edit.NativeLiteral=text,companyBasis",materials);
        Assert.True(materials.IndexOf("CostEditorUnchanged(editor.NativeLiteral,editor.Input,input)",StringComparison.Ordinal)<
            materials.IndexOf("_ = SubmitScopedMaterialsCompanyQuantityAsync(editor, input)",StringComparison.Ordinal));
        var summary=App("EstimateView.CostSummary.cs");
        Assert.Contains("edit.Field==\"qty\" ? edit.CompanyQuantityBasis : edit.SingleSaleBasis",summary);
        Assert.Contains("ReferenceEquals(companyBasis,_scopedSummaryFinancial)",summary);
        Assert.Contains("edit.OriginalText,edit.Field==\"qty\" ? NumberText.QtyText : Money.EditorText,text=>edit.NativeLiteral=text,companyBasis",summary);
        Assert.Contains("CostEditorUnchanged(originalEdit?.NativeLiteral,SummaryInlineText(row,column),text)",summary);
        var formulas=App("EstimateView.Formulas.cs");
        Assert.Contains("original = new(identity, identityRow.Quantity, formula)",formulas);
        Assert.Contains("internal string InputText => SqlScopedNumericCell.DisplayEvidence(Value, Formula)",formulas);
        Assert.Contains("var nativeText=row.IsGroup?(groupFormulaText??repeatedLiteral)!:originals[0].InputText",formulas);
        var graph=App("EstimateView.FinancialGraph.cs");
        Assert.Contains("SqlFinancialGraphCommand.TryGetEditorEvidence(basis.Original, id, field, out var native, out var formula)",graph);
        Assert.Contains("original = new(basis, native, formula)",graph);
    }

    private static SqlNoteWriteBaseline Leaf(Guid epoch, long id = 4, string field = "note", string? note = "", SqlSectionIdentity? noteOwner = null)
    {
        using var t = new DataTable();
        foreach (var type in new[] { typeof(Guid), typeof(long), typeof(long), typeof(string), typeof(string),
            typeof(long), typeof(string), typeof(string), typeof(string), typeof(string), typeof(long) }) t.Columns.Add("c" + t.Columns.Count, type);
        t.Rows.Add(epoch, 3L, 2L, "Кран", "шт", DBNull.Value, (object?)note ?? DBNull.Value, "КП", "Раздел", "", DBNull.Value);
        using var r = t.CreateDataReader(); r.Read();
        return new(r, 1, id, schema32Fixture: true, field:field, parentOrdinal:noteOwner is null ? null : 10,
            estimateScalarOnly:noteOwner is not null, noteOwner:noteOwner);
    }
}
