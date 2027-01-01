using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AcceptedWarmArticleTotalsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComposedClientHeaderUsesWarmTotalsWithoutOpeningSummary(bool vatTop)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,"percent",3);
        var p=f.Write(SqlTotalsArticle.PnrAmount,30.12578m);
        var t=f.Write(SqlTotalsArticle.TransportAmount,7.23m);
        var s=f.Write(SqlTotalsArticle.SmrPercent,13.81875m);
        var before=p.Document!;
        var doc=new EstimateDocument(before.Id,"КП","КП","","",before.Form,before.VatRate,vatTop,false,"",1,before.Positions,[],[],before)
            {SmrMode="percent",SmrPercent=4.015m,RoundRows=true,Statistics=EstimateReader.Statistics(before)};
        var inputs=new[]{s,t,p}.Select(e=>e.Command.Intent.Changes.Single()).ToArray();
        var header=p.Before.ProjectPercentHeader(doc,inputs)!;
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,p.Before,inputs,header));
        var read=new SqlServerCostTotals.OwnedTotals(f.Grid,f.Capture(f.Before),p.Published,p.Kinds,false){Document=before};
        var expected=f.Before.ToArray();
        foreach(var c in inputs)
        { Assert.True(SqlTotalsArticlePolicy.TryFind(c.Target.Field,out var a)); expected[(int)a]=c.Desired; }
        var result=Assert.IsType<CostTotalsData>(image.WarmArticleTotals(read,p.Published));
        Assert.True(f.Full(expected).Grid.SameTotals(result)); Assert.Same(f.Grid.Lines[0],result.Lines[0]);
        Assert.Equal(f.Grid.NoCost,result.NoCost);Assert.Null(read.Opening);

        var invisible=f.Before.ToArray();var ix=(int)SqlTotalsArticle.PnrAmount;
        invisible[ix]=SqlWriteValue.From(Math.BitIncrement((double)invisible[ix].Value!));
        Assert.True(f.Full(invisible).Grid.SameTotals(f.Grid));
        Assert.Null(image.WarmArticleTotals(read with {Original=f.Capture(invisible)},p.Published));
        Assert.Null(image.WarmArticleTotals(read with {Original=f.Capture(f.Before,locked:true)},p.Published));
        Assert.Null(image.WarmArticleTotals(read with {HistoryLost=true},p.Published));
        Assert.Null(image.WarmArticleTotals(read with {Cursor=f.End},p.Published));
        var floor=p.Published;
        var equal=new SqlWriteFeedCursor(floor.ProtocolEpoch,floor.Version,floor.TrackingStartVersion,floor.JournalTableObjectId);
        Assert.NotNull(image.WarmArticleTotals(read with {Cursor=equal},floor));
        Assert.Null(image.WarmArticleTotals(read with {Cursor=new(Guid.NewGuid(),floor.Version,floor.TrackingStartVersion,floor.JournalTableObjectId)},floor));
        Assert.Null(image.WarmArticleTotals(read with {Cursor=new(floor.ProtocolEpoch,floor.Version,floor.TrackingStartVersion,floor.JournalTableObjectId+1)},floor));
        Assert.Null(image.WarmArticleTotals(read with {EnabledKinds=new HashSet<string>()},floor));
        Assert.Null(image.WarmArticleTotals(read with {Totals=f.Grid with {Vat=f.Grid.Vat+1m}},p.Published));
    }
    public static IEnumerable<object[]> DirectExpenseCases =>
        SqlTotalsArticlePolicy.Articles.Where(a=>SqlTotalsArticlePolicy.ExpenseLine(a) is not null)
            .SelectMany(a=>new[] {true,false}.SelectMany(vat=>new[]{new object[]{a,vat,false},new object[]{a,vat,true}}));

    [Theory]
    [MemberData(nameof(DirectExpenseCases))]
    public void OwnExpenseKeepsClientTotalAndUpdatesSameWarmCostLine(SqlTotalsArticle kind,bool vatTop,bool clear)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,"sum",1);
        var expense=f.Write(kind,clear ? null : 27.1256m); var key=SqlTotalsArticlePolicy.ExpenseLine(kind)!;
        var before=expense.Document!;
        var doc=new EstimateDocument(before.Id,"КП","КП","","",before.Form,before.VatRate,vatTop,false,"",1,before.Positions,[],[],before)
            {SmrMode="sum",RoundRows=true,Statistics=EstimateReader.Statistics(before)};
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,expense.Before,expense.Command.Intent.Changes));
        var read=new SqlServerCostTotals.OwnedTotals(f.Grid,f.Capture(f.Before),expense.Published,expense.Kinds,false){Document=before};
        var expected=f.Before.ToArray();
        expected[(int)kind]=expense.Command.Intent.Changes.Single().Desired;
        if(clear)
        {
            Assert.Null(expected[(int)kind].Value);
            var inverse=expense.Command.CreateInverse(f.Session,expense.Result,Guid.NewGuid());
            Assert.Null(inverse.Intent.Changes.Single().Expected.Value);
            Assert.Equal(f.Before[(int)kind],inverse.Intent.Changes.Single().Desired);
        }
        var result=Assert.IsType<CostTotalsData>(image.WarmArticleTotals(read,expense.Published));
        Assert.True(f.Full(expected).Grid.SameTotals(result));
        Assert.Equal(before,image.Document.Totals);
        Assert.Equal(f.Grid.Total,result.Total);
        Assert.Equal(f.Grid.NoCost,result.NoCost);
        for (var i=0;i<f.Grid.Lines.Count;i++)
            if (f.Grid.Lines[i].Key!=key && i is not (2 or 3)) Assert.Same(f.Grid.Lines[i],result.Lines[i]);
        Assert.Null(image.WarmArticleTotals(read with {Totals=f.Grid.WithExpense(key,99m)},expense.Published));
        Assert.Null(image.WarmArticleTotals(read with {HistoryLost=true},expense.Published));
    }
    public static IEnumerable<object[]> MixedModeCases =>
        new[]{SqlPositionNumericField.Quantity,SqlPositionNumericField.SalePrice}
            .SelectMany(numericField=>new[]{"sum","percent","pos","systems"}.SelectMany(mode=>
                SqlTotalsArticlePolicy.Articles.Where(kind=>SqlTotalsArticlePolicy.AllowsMixedRootMode(kind,mode) &&
                    (mode!="sum" || kind is SqlTotalsArticle.SmrAmount or SqlTotalsArticle.PnrAmount or SqlTotalsArticle.TransportAmount))
                .Select(kind=>new object[]{numericField,kind,mode})));

    [Theory]
    [MemberData(nameof(MixedModeCases))]
    public void MixedDirectArticleAndLiteralRootShareBothPreviewOrders(SqlPositionNumericField field,SqlTotalsArticle kind,string mode)
    {
        var percent=mode=="percent"; var derived=mode is ("pos" or "systems");
        var f=OwnTotalsBothClientReadbackTests.Publish(true,mode,2);
        var values=f.Before.ToArray(); values[(int)SqlTotalsArticle.SmrAmount]=SqlWriteValue.From(11d);
        var original=f.Capture(values);
        var (before,grid)=f.Full(values);
        var nonce=f.Write(kind,27.12m).Command.FixtureNonce!;
        var header=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),f.Session,
            new Dictionary<SqlTotalsArticle,decimal?>{{kind,27.12m}});
        var preparedHeader=SqlWriteExecutor.Prepare(header.Intent,header);
        Assert.True(header.CanPrecedeArticle(kind,original,f.Session,mixedRoot:true));
        if (derived && kind!=SqlTotalsArticle.PnrAmount) Assert.False(header.CanPrecedeArticle(kind,original,f.Session));
        if (kind==SqlTotalsArticle.SmrAmount) Assert.Contains(header.Intent.Expectations,e=>e.Target.Field=="smr_mode" && e.Expected.MatchesNative("sum"));
        var a=new EstimateRow(RowKind.Position,1,1,42,false,"1","Клапан","шт",3m,25.225m,Money.Amount(3m,25.225m),null,false,"")
            {SystemId=5,WorkPrice=1.53m};
        var b=a with {Id=43,SortKey=2,Qty=2.5m,Price=15.125m,Amount=Money.Amount(2.5m,15.125m),WorkPrice=2.337m};
        var section=new EstimateRow(RowKind.System,0,0,0,false,"","П1","",0,0,a.Amount+b.Amount,null,false,""){SystemId=5};
        var doc=new EstimateDocument(before.Id,"КП","КП","","",before.Form,before.VatRate,true,false,"",1,2,[section,a,b],[a,b],before)
            {SmrMode=mode,SmrPercent=4.015m,RoundRows=true,Statistics=EstimateReader.Statistics(before)};
        Assert.True(AcceptedMoneyImage.MatchesMixedMode(doc,original,kind));
        SqlFinancialArticleSnapshot financial, wrongMembership, wrongOwner, sameValuesDifferentSource;
        {
            // The same exact native client basis as a real warm Totals opening,
            // including sum and percent modes. No database.
            decimal V(SqlTotalsArticle article)=>Money.FromDouble((double)values[(int)article].Value!);
            var terms=new TotalsContract(doc.ContractId,"kp",doc.Form,doc.VatRate,mode,V(SqlTotalsArticle.SmrAmount),doc.SmrPercent,
                V(SqlTotalsArticle.TransportAmount),V(SqlTotalsArticle.PnrAmount),before.DiscountPercent);
            var basis=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,true,true,23.385m,2,
                doc.PositionsInOrder.Select(r=>new Totals.ClientRow(r.Id,r.SystemId,r.Qty,r.Price,r.WorkPrice ?? 0m)
                { Native=Totals.NativeClientValues.Read((double)r.Qty,(double)r.Price,r.WorkPrice is decimal work ? (double)work : null) }),before));
            var source=new CostSummaryData([(5L,"П1",false)],doc.PositionsInOrder.Select(r=>
                new CostSummaryRow(r.Id,r.SystemId,r.Name,r.Unit,r.Qty,"",0m,r.Amount,0m,0m,true,false,false,true,
                    null,r.Price,null,null,false,null,false,false){ProcurementIdentityKnown=true}).ToArray(),[],[],before.Smr)
                {DocumentTotals=before,RoundClientRows=true};
            var view=SqlNoteFeedView.ForFinancialRows(doc.ContractId,source.Rows.Select(r=>r.Id),new Dictionary<long,long>(),true);
            var amountSnapshot=CostSummaryAmounts.PrepareSnapshot(source);
            var cursor=new SqlWriteFeedCursor(original.ProtocolEpoch,10,1,7);
            var constructor=typeof(SqlFinancialArticleSnapshot).GetConstructors(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
            SqlFinancialArticleSnapshot Snapshot(SqlTotalsArticleOriginal owner,SqlNoteFeedView nativeView) =>
                (SqlFinancialArticleSnapshot)constructor.Invoke([owner,nativeView,cursor,amountSnapshot,grid,basis,nonce,null]);
            financial=Snapshot(original,view);
            Assert.True(financial.HasExactClientBasis);
            Assert.True(financial.MatchesMixedRoot(a));
            // Same displayed amounts and raw accumulator, but a view that does
            // not own the edited native row. Never treat it as a cold/no-source path.
            wrongMembership=Snapshot(original,SqlNoteFeedView.ForFinancialRows(doc.ContractId,[(long)b.Id],new Dictionary<long,long>(),true));
            Assert.Same(financial.Totals,wrongMembership.Totals);
            Assert.False(wrongMembership.MatchesMixedRoot(a));
            // Also preserve the exact native header source reference, even if a
            // recaptured header has identical values or only its owner differs.
            var foreignOriginal=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single().Invoke(
                [original.ContractId,original.ObjectId+1,original.ProtocolEpoch,original.Form,values,original.Locked,
                    original.SmrMode,true,null,null,false,false,false,false]);
            Assert.False(original.SameIdentity(foreignOriginal));
            wrongOwner=Snapshot(foreignOriginal,view);
            var equalOriginal=f.Capture(values);
            Assert.NotSame(original,equalOriginal);
            Assert.True(original.SameMixedHeader(equalOriginal));
            sameValuesDifferentSource=Snapshot(equalOriginal,view);
        }
        using var native=new DataTable();
        foreach(var type in new[]{typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
                    typeof(string),typeof(string),typeof(string),typeof(string)})
            native.Columns.Add("c"+native.Columns.Count,type);
        native.Rows.Add(original.ProtocolEpoch,5L,original.ObjectId,a.Name,a.Unit,DBNull.Value,DBNull.Value,"КП","П1",before.Form);
        using var reader=native.CreateDataReader(); Assert.True(reader.Read());
        var leaf=new SqlNoteWriteBaseline(reader,before.Id,a.Id,true);
        var number=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,
            new SqlScopedNumericCell(leaf,field,SqlWriteValue.From((double)(field==SqlPositionNumericField.Quantity ? a.Qty : a.Price)),SqlWriteValue.From(null)),
            Guid.NewGuid(),f.Session,"5.5",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var root=SqlWriteExecutor.Prepare(number.Intent,number);
        Assert.NotNull(number.ProjectLiteralEstimateNumber());
        Assert.False(root.DomainScope.ConflictsWith(preparedHeader.DomainScope));

        var headerOnly=kind==SqlTotalsArticle.SmrPercent ? original.ProjectPercentHeader(doc,header.Intent.Changes) : null;
        var articleImage=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,original,header.Intent.Changes,headerOnly));
        var edit=new EstimateEditPreview.Edit(a.Id,SqlPositionNumericPolicy.Column(field),"5.5");
        var rootOnly=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc,[edit]));
        var both=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(articleImage.Document,[edit]));
        var rootImage=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(doc,rootOnly,[number.Intent.Changes],default));
        Assert.Single(rootImage.Changes);
        var scalarChange=rootImage.Changes[0];
        var wrongExpected=SqlWriteValue.From(Math.BitIncrement((double)scalarChange.Expected.Value!));
        Assert.False(scalarChange.Expected.Equals(wrongExpected));
        Assert.Equal(Money.FromDouble((double)scalarChange.Expected.Value!),Money.FromDouble((double)wrongExpected.Value!));
        // Both actual production arrival orders must reject an exact-bit mismatch,
        // not merely fail a comparison of the displayed totals. Use a typed command
        // whose legacy display-only projection is deliberately indistinguishable.
        var wrongNumber=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,
            new SqlScopedNumericCell(leaf,field,wrongExpected,SqlWriteValue.From(null)),
            Guid.NewGuid(),f.Session,"5.5",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var wrongRoot=SqlWriteExecutor.Prepare(wrongNumber.Intent,wrongNumber);
        Assert.NotNull(wrongNumber.ProjectLiteralEstimateNumber());
        var wrongImage=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(doc,rootOnly,[wrongNumber.Intent.Changes],default));
        Assert.Equal(wrongExpected,Assert.Single(wrongImage.Changes).Expected);
        Assert.Null(wrongImage.WithVerifiedMixedRoot(financial,default));
        Assert.Null(articleImage.WithRootLiteral(both,wrongRoot,default,financial));
        Assert.Null(rootImage.WithVerifiedMixedRoot(wrongMembership,default));
        Assert.Null(articleImage.WithRootLiteral(both,root,default,wrongMembership));
        foreach(var wrongSource in new[]{wrongOwner,sameValuesDifferentSource})
        {
            Assert.Null(rootImage.WithVerifiedMixedRoot(wrongSource,default)?.WithMixedArticle(original,preparedHeader));
            Assert.Null(articleImage.WithRootLiteral(both,root,default,wrongSource));
        }
        var verified=Assert.IsType<AcceptedMoneyImage>(rootImage.WithVerifiedMixedRoot(financial,default));
        Assert.Null(verified.WithMixedArticle(f.Capture(values),preparedHeader));
        var firstSmr=Assert.IsType<AcceptedMoneyImage>(articleImage.WithRootLiteral(both,root,default,financial));
        var firstRoot=Assert.IsType<AcceptedMoneyImage>(verified.WithMixedArticle(original,preparedHeader));
        Assert.Equal(firstRoot.Document.Totals,firstSmr.Document.Totals);
        Assert.Equal(mode switch
        {
            "percent"=>Totals.PercentSmr(rootOnly.Totals.Materials,kind==SqlTotalsArticle.SmrPercent ? 27.12m : doc.SmrPercent),
            "pos" when field==SqlPositionNumericField.Quantity=>Money.Round2(5.5m*1.53m+2.5m*2.337m),
            "pos" or "systems"=>before.Smr,
            _=>kind==SqlTotalsArticle.SmrAmount ? 27.12m : before.Smr
        },firstRoot.Document.Totals.Smr);
        // Independent canonical ordered calculation, not another call to the
        // sparse proof or the same composed image. Covers all final money fields.
        using(var tags=new DataTable())
        {
            tags.Columns.Add("key",typeof(string)); tags.Columns.Add("rules",typeof(string));
            tags.Rows.Add("kp","{\"vat_top\":true,\"round_rows\":true}");
            using var rulesReader=tags.CreateDataReader(); var rules=TagRules.Read(rulesReader);
            decimal V(SqlTotalsArticle x)=>kind==x ? 27.12m : Money.FromDouble((double)values[(int)x].Value!);
            var expected=Totals.CalculateOne(rules,new(doc.ContractId,"kp",doc.Form,doc.VatRate,mode,
                V(SqlTotalsArticle.SmrAmount),V(SqlTotalsArticle.SmrPercent),V(SqlTotalsArticle.TransportAmount),
                V(SqlTotalsArticle.PnrAmount),before.DiscountPercent),[new(5,23.385m)],
                [new(5,field==SqlPositionNumericField.Quantity ? 5.5m : a.Qty,
                    field==SqlPositionNumericField.SalePrice ? 5.5m : a.Price,a.WorkPrice!.Value,false,false),
                 new(5,b.Qty,b.Price,b.WorkPrice!.Value,false,false)],2);
            Assert.Equal(expected,firstRoot.Document.Totals);
            Assert.Equal(expected,firstSmr.Document.Totals);
        }
        // No supplied native owner is the established sum/percent compatibility
        // path, while a non-null rejected owner or bit mismatch above must not
        // silently fall through to it. Derived modes still require native proof.
        if(!derived)
        {
            Assert.Same(rootImage,rootImage.WithVerifiedMixedRoot(null,default));
            var legacyRootFirst=Assert.IsType<AcceptedMoneyImage>(rootImage.WithMixedArticle(original,preparedHeader));
            var legacyHeaderFirst=Assert.IsType<AcceptedMoneyImage>(articleImage.WithRootLiteral(both,root,default));
            Assert.Equal(firstRoot.Document.Totals,legacyRootFirst.Document.Totals);
            Assert.Equal(firstSmr.Document.Totals,legacyHeaderFirst.Document.Totals);
            Assert.Equal(firstRoot.Positions[a.Id],legacyRootFirst.Positions[a.Id]);
            Assert.Equal(firstSmr.Positions[a.Id],legacyHeaderFirst.Positions[a.Id]);
            Assert.Same(doc,legacyRootFirst.Basis); Assert.Same(doc,legacyHeaderFirst.Basis);
            Assert.Same(wrongImage,wrongImage.WithVerifiedMixedRoot(null,default));
            Assert.NotNull(wrongImage.WithMixedArticle(original,preparedHeader));
            Assert.NotNull(articleImage.WithRootLiteral(both,wrongRoot,default));
        }
        if(kind!=SqlTotalsArticle.SmrPercent)
        foreach(var nextField in new[]{SqlPositionNumericField.Quantity,SqlPositionNumericField.SalePrice})
        {
            var nextLeaf=new SqlNoteWriteBaseline(reader,before.Id,b.Id,true);
            var nextNumber=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,
                new SqlScopedNumericCell(nextLeaf,nextField,SqlWriteValue.From((double)(nextField==SqlPositionNumericField.Quantity ? b.Qty : b.Price)),SqlWriteValue.From(null)),
                Guid.NewGuid(),f.Session,"6.25",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            var next=SqlWriteExecutor.Prepare(nextNumber.Intent,nextNumber);
            Assert.False(next.DomainScope.ConflictsWith(root.DomainScope));
            Assert.False(next.DomainScope.ConflictsWith(preparedHeader.DomainScope));
            var editB=new EstimateEditPreview.Edit(b.Id,SqlPositionNumericPolicy.Column(nextField),"6.25");
            var rootsOnly=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc,[edit,editB]));
            var roots=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(doc,rootsOnly,[number.Intent.Changes,nextNumber.Intent.Changes],default));
            var ready=Assert.IsType<AcceptedMoneyImage>(roots.WithVerifiedMixedRoot(financial,default));
            var three=Assert.IsType<AcceptedMoneyImage>(ready.WithMixedArticle(original,preparedHeader));
            var expected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(articleImage.Document,[edit,editB]));
            Assert.Equal(expected.Totals,three.Document.Totals);
            var articleFirst=Assert.IsType<AcceptedMoneyImage>(articleImage.WithRootLiterals(expected,[root,next],default,financial));
            Assert.Equal(three.Document.Totals,articleFirst.Document.Totals);
            Assert.Equal(three.Positions[a.Id],articleFirst.Positions[a.Id]);
            Assert.Equal(three.Positions[b.Id],articleFirst.Positions[b.Id]);
            Assert.Null(articleImage.WithRootLiterals(expected,[root,root],default,financial));
            Assert.Null(articleImage.WithRootLiterals(expected,[root,next,next],default,financial));
            if(derived) Assert.Null(articleImage.WithRootLiterals(expected,[root,next],default));
            Assert.Equal(2,three.Positions.Count);
            Assert.Same(roots.Positions,three.Positions);
            Assert.Same(doc,three.Basis);
            Assert.Null(ready.WithMixedArticles(original,[preparedHeader,preparedHeader]));
            var otherKind=kind==SqlTotalsArticle.PnrAmount ? SqlTotalsArticle.TransportAmount : SqlTotalsArticle.PnrAmount;
            var other=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),f.Session,
                new Dictionary<SqlTotalsArticle,decimal?>{{otherKind,41.25m}});
            var otherPrepared=SqlWriteExecutor.Prepare(other.Intent,other);
            var four=Assert.IsType<AcceptedMoneyImage>(ready.WithMixedArticles(original,[preparedHeader,otherPrepared]));
            var twoHeaders=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,original,
                [..preparedHeader.Intent.Changes,..otherPrepared.Intent.Changes]));
            var fourExpected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(twoHeaders.Document,[edit,editB]));
            var fourReverse=Assert.IsType<AcceptedMoneyImage>(twoHeaders.WithRootLiterals(fourExpected,[root,next],default,financial));
            Assert.Equal(fourExpected.Totals,four.Document.Totals);
            Assert.Equal(four.Document.Totals,fourReverse.Document.Totals);
            var returnedRoots=Assert.IsType<AcceptedMoneyImage>(articleFirst.WithFollowingMixedArticle(original,otherPrepared));
            Assert.Equal(four.Document.Totals,returnedRoots.Document.Totals);
            Assert.Same(articleFirst.Positions,returnedRoots.Positions);
            Assert.True(returnedRoots.OwnsMixedHeaderPrefix([preparedHeader,otherPrepared]));
            Assert.False(returnedRoots.OwnsMixedHeaderPrefix([otherPrepared,preparedHeader]));
            Assert.Same(roots.Positions,four.Positions);
            Assert.Equal(four.Positions[b.Id],fourReverse.Positions[b.Id]);
            Assert.Null(ready.WithMixedArticles(original,[preparedHeader,otherPrepared,preparedHeader]));
            if(kind==SqlTotalsArticle.PnrAmount && field==SqlPositionNumericField.Quantity && nextField==SqlPositionNumericField.SalePrice)
            {
                // Exhaust the real distinct ruble fields, not another arbitrary
                // cap: five expenses and two/three client amounts for this mode.
                var articles=SqlTotalsArticlePolicy.Articles.Where(a=>a!=kind && a!=SqlTotalsArticle.SmrPercent &&
                    SqlTotalsArticlePolicy.AllowsMixedRootMode(a,mode)).Select((article,i)=>
                    {
                        var cmd=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),f.Session,
                            new Dictionary<SqlTotalsArticle,decimal?>{{article,43.25m+i}});
                        return SqlWriteExecutor.Prepare(cmd.Intent,cmd);
                    }).Prepend(preparedHeader).ToArray();
                Assert.Equal(mode=="sum" ? 8 : 7,articles.Length);
                var allInputs=new[]{root,next}.Concat(articles).ToArray();
                for(var i=0;i<allInputs.Length;i++)
                for(var j=i+1;j<allInputs.Length;j++) Assert.False(allInputs[i].DomainScope.ConflictsWith(allInputs[j].DomainScope));
                var longHeader=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,original,
                    articles.SelectMany(c=>c.Intent.Changes)));
                var fullNative=values.ToArray();
                foreach(var change in articles.SelectMany(c=>c.Intent.Changes))
                {
                    Assert.True(SqlTotalsArticlePolicy.TryFind(change.Target.Field,out var changed));
                    fullNative[(int)changed]=change.Desired;
                }
                var headerRead=new SqlServerCostTotals.OwnedTotals(grid,original,new(original.ProtocolEpoch,10,1,7),
                    new HashSet<string>{SqlTotalsArticleCommand.FixtureKind},false){Document=before};
                Assert.True(f.Full(fullNative).Grid.SameTotals(longHeader.WarmArticleTotals(headerRead,headerRead.Cursor)));
                var longExpected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(longHeader.Document,[edit,editB]));
                var longFirst=Assert.IsType<AcceptedMoneyImage>(ready.WithMixedArticles(original,articles));
                var longLast=Assert.IsType<AcceptedMoneyImage>(longHeader.WithRootLiterals(longExpected,[root,next],default,financial));
                var longReturned=Assert.IsType<AcceptedMoneyImage>(articleFirst.WithFollowingMixedArticles(original,articles.Skip(1).ToArray()));
                Assert.Equal(longExpected.Totals,longFirst.Document.Totals);
                Assert.Equal(longFirst.Document.Totals,longLast.Document.Totals);
                Assert.Equal(longFirst.Document.Totals,longReturned.Document.Totals);
                Assert.Equal(articles.Length,longReturned.MixedArticleCount);
                Assert.True(longReturned.OwnsMixedHeaderPrefix(articles));
                Assert.Equal(longFirst.Positions[a.Id],longReturned.Positions[a.Id]);
                Assert.Equal(longFirst.Positions[b.Id],longReturned.Positions[b.Id]);
                Assert.Null(ready.WithMixedArticles(original,[..articles,articles[0]]));
            }
        }
        Assert.Equal(rootOnly.Totals.Materials,firstRoot.Document.Totals.Materials);
        Assert.Equal(kind==SqlTotalsArticle.SmrPercent ? 27.12m : doc.SmrPercent,firstRoot.Document.SmrPercent);
        Assert.Equal(firstRoot.Document.SmrPercent,firstSmr.Document.SmrPercent);
        if(kind!=SqlTotalsArticle.SmrPercent)
        {
            var other=kind==SqlTotalsArticle.PnrAmount ? SqlTotalsArticle.TransportAmount : SqlTotalsArticle.PnrAmount;
            var nextHeader=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),f.Session,
                new Dictionary<SqlTotalsArticle,decimal?>{{other,32m}});
            var second=SqlWriteExecutor.Prepare(nextHeader.Intent,nextHeader);
            var triple=Assert.IsType<AcceptedMoneyImage>(verified.WithMixedArticles(original,[preparedHeader,second]));
            var expected=Totals.WithClientArticles(firstRoot.Document.Totals,doc.VatTop,
                other==SqlTotalsArticle.TransportAmount ? 32m : firstRoot.Document.Totals.Transport,
                other==SqlTotalsArticle.PnrAmount ? 32m : firstRoot.Document.Totals.Pnr);
            Assert.Equal(expected,triple.Document.Totals);
            Assert.Equal(firstRoot.Positions[a.Id],triple.Positions[a.Id]);
            var returning=Assert.IsType<AcceptedMoneyImage>(firstSmr.WithFollowingMixedArticle(original,second));
            var twoHeaders=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,original,
                [..preparedHeader.Intent.Changes,..second.Intent.Changes]));
            var rootLastDoc=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(twoHeaders.Document,[edit]));
            var rootLast=Assert.IsType<AcceptedMoneyImage>(twoHeaders.WithRootLiteral(rootLastDoc,root,default,financial));
            Assert.Equal(expected,returning.Document.Totals);
            Assert.Equal(expected,rootLast.Document.Totals);
            Assert.Equal(triple.Positions[a.Id],returning.Positions[a.Id]);
            Assert.Equal(triple.Positions[a.Id],rootLast.Positions[a.Id]);
            Assert.Same(firstSmr.Positions,returning.Positions);
            Assert.Same(doc,returning.Basis);
            Assert.Same(doc,rootLast.Basis);
            Assert.Null(firstSmr.WithFollowingMixedArticle(original,preparedHeader));
            Assert.Null(returning.WithFollowingMixedArticle(original,second));
            Assert.Null(firstSmr.WithFollowingMixedArticle(f.Capture(values),second));
            Assert.Same(doc,triple.Basis);
            Assert.Null(verified.WithMixedArticles(original,[preparedHeader,preparedHeader])); // no replay/same field
            Assert.Null(verified.WithMixedArticles(original,[preparedHeader,second,second]));
            var thirdKind=SqlTotalsArticlePolicy.Articles.First(a=>a!=kind && a!=other && SqlTotalsArticlePolicy.ExpenseLine(a) is not null);
            var thirdHeader=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),f.Session,
                new Dictionary<SqlTotalsArticle,decimal?>{{thirdKind,41.25m}});
            var third=SqlWriteExecutor.Prepare(thirdHeader.Intent,thirdHeader);
            var four=Assert.IsType<AcceptedMoneyImage>(verified.WithMixedArticles(original,[preparedHeader,second,third]));
            var threeHeaders=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,original,
                [..preparedHeader.Intent.Changes,..second.Intent.Changes,..third.Intent.Changes]));
            var fourDoc=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(threeHeaders.Document,[edit]));
            var fourReverse=Assert.IsType<AcceptedMoneyImage>(threeHeaders.WithRootLiteral(fourDoc,root,default,financial));
            Assert.Equal(fourDoc.Totals,four.Document.Totals);
            Assert.Equal(four.Document.Totals,fourReverse.Document.Totals);
            var afterOne=Assert.IsType<AcceptedMoneyImage>(firstSmr.WithFollowingMixedArticles(original,[second,third]));
            var afterTwo=Assert.IsType<AcceptedMoneyImage>(rootLast.WithFollowingMixedArticle(original,third));
            Assert.Equal(four.Document.Totals,afterOne.Document.Totals);
            Assert.Equal(four.Document.Totals,afterTwo.Document.Totals);
            Assert.Same(firstSmr.Positions,afterOne.Positions);
            Assert.Same(rootLast.Positions,afterTwo.Positions);
            Assert.Equal(3,afterOne.MixedArticleCount);
            Assert.True(afterTwo.OwnsMixedHeaderPrefix([preparedHeader,second,third]));
            Assert.False(afterTwo.OwnsMixedHeaderPrefix([preparedHeader,third,second]));
            Assert.Same(verified.Positions,four.Positions);
            Assert.Equal(four.Positions[a.Id],fourReverse.Positions[a.Id]);
            Assert.Null(verified.WithMixedArticles(original,[preparedHeader,second,third,preparedHeader]));
        }

        Assert.Equal(kind==SqlTotalsArticle.PnrAmount ? 27.12m : rootOnly.Totals.Pnr,firstRoot.Document.Totals.Pnr);
        Assert.Equal(kind==SqlTotalsArticle.TransportAmount ? 27.12m : rootOnly.Totals.Transport,firstRoot.Document.Totals.Transport);
        Assert.Equal(firstRoot.Positions[a.Id],firstSmr.Positions[a.Id]);
        Assert.Same(doc,firstRoot.Basis); Assert.Same(doc,firstSmr.Basis);
        var wrong=both with {Totals=both.Totals with {Smr=both.Totals.Smr+.01m}};
        Assert.Null(articleImage.WithRootLiteral(wrong,root,default,financial));
        if (derived)
        {
            Assert.Null(rootImage.WithMixedArticle(original,preparedHeader)); // unverified projection
            Assert.Null(articleImage.WithRootLiteral(both,root,default)); // lost exact finance owner
            Assert.Null(verified.WithMixedArticle(f.Capture(values),preparedHeader)); // reconstructed native source
            Assert.Null((verified with {Document=rootOnly with {}}).WithMixedArticle(original,preparedHeader));
            Assert.Null((rootImage with {Document=rootOnly with {Totals=rootOnly.Totals with {Smr=rootOnly.Totals.Smr+.01m}}})
                .WithVerifiedMixedRoot(financial,default));
        }
        var read=new SqlServerCostTotals.OwnedTotals(grid,original,new(original.ProtocolEpoch,10,1,7),
            new HashSet<string>{SqlTotalsArticleCommand.FixtureKind},false){Document=before};
        var after=values.ToArray(); after[(int)kind]=SqlWriteValue.From(27.12d);
        Assert.True(f.Full(after).Grid.SameTotals(articleImage.WarmArticleTotals(read,read.Cursor)));
        var c=header.Intent.Changes.Single();
        var receipt=new SqlWriteReceipt(header.Intent,[new(c.Target,c.Expected,c.Desired)]);
        Assert.True(header.MatchesIndependentArticle(receipt,f.Capture(after)));
        var changedMode=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single().Invoke(
            [original.ContractId,original.ObjectId,original.ProtocolEpoch,original.Form,after,original.Locked,
                SqlWriteValue.From(mode=="sum" ? "percent" : "sum"),true,null,null,false,false,false,false]);
        Assert.True(original.SameIdentity(changedMode));
        if (kind==SqlTotalsArticle.SmrAmount) Assert.False(header.MatchesIndependentArticle(receipt,changedMode));
        Assert.False(AcceptedMoneyImage.MatchesMixedMode(doc,changedMode,kind));
        if (percent)
        {
            Assert.True(original.SameMixedHeader(f.Capture(values)));
            var changedPercent=values.ToArray();
            changedPercent[(int)SqlTotalsArticle.SmrPercent]=SqlWriteValue.From(Math.BitIncrement((double)values[(int)SqlTotalsArticle.SmrPercent].Value!));
            Assert.False(original.SameMixedHeader(f.Capture(changedPercent))); // display-equal, different native FLOAT
            Assert.False(AcceptedMoneyImage.MatchesMixedMode(doc with {SmrPercent=doc.SmrPercent+1m},original,kind));
            Assert.Null(articleImage.WithRootLiteral(both with {SmrPercent=doc.SmrPercent+1m},root,default));
            Assert.Null(rootImage.WithMixedArticle(changedMode,preparedHeader));
        }
        Assert.Null(articleImage.WarmArticleTotals(read with {Original=changedMode},read.Cursor));
        var inverse=header.CreateInverse(f.Session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.Equal(c.Desired,inverse.Intent.Changes.Single().Expected);
        Assert.Equal(c.Expected,inverse.Intent.Changes.Single().Desired);
    }

}
