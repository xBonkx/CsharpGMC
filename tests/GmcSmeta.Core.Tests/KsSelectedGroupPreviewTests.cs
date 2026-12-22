using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsSelectedGroupPreviewTests
{
    [Fact]
    public void ScopedGroupMutationProvesLegalStateAfterJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var executor = File.ReadAllText(Path.Combine(db, "SqlWriteExecutor.cs"));
        var group = File.ReadAllText(Path.Combine(db, "SqlKsGroupCommand.cs"));
        Assert.Contains("ksGroup.ApplyAndRecord(conn, tx, intent)", executor);
        var mutation = group.IndexOf("SqlServerKsInitialCosts.ApplyCorrection(conn", StringComparison.Ordinal);
        var journal = group.IndexOf("SqlWriteReceiptStore.Record(conn", StringComparison.Ordinal);
        var proof = group.IndexOf("var after=SqlServerKsContractScope.Read", StringComparison.Ordinal);
        Assert.True(mutation >= 0 && mutation < journal && journal < proof);
        Assert.Contains("KsExplicitGroups.RequireSignedHistoryUnchanged(current.Scope,after)", group);
        Assert.Contains("!change.Desired.Equals(actual)", group);
        var order = group.IndexOf("if(group is { Field: \"ks3_act_order\" })", StringComparison.Ordinal);
        var terminalOwner = group.IndexOf("ReadIdentity(conn,tx,document)", order, StringComparison.Ordinal);
        Assert.True(order > journal && terminalOwner > order);
        Assert.Contains("identityAfter!=(current.Epoch,current.AgreementId,current.AgreementVersion)", group[order..]);
    }

    private static SqlServerKsContractScope.Scope Scope()
    {
        var date = new DateTime(2026, 11, 24);
        SqlServerActs.ActInfo Act(long id, string number, long doc, decimal gross, bool signed = false) =>
            new(id, number, date, date.AddDays(-10), date, signed, 5, gross, doc,
                Ks3Net: gross, Vat: 0);
        var docs = new SqlServerKsContractScope.Document[]
        {
            new(1, 7, "main", "Д", "Приложение 1", null, "", 0, ""),
            new(2, 7, "main", "Д", "Приложение 2", null, "", 0, ""),
            new(3, 7, "dop", "3", "ДС №3", 1, "", 0, "")
        };
        return new(1, "Д", docs, new[]
        {
            Act(101, "1", 1, 100m, true),
            Act(109, "9", 3, 5831710.40m),
            Act(110, "10", 1, 2645054.60m),
            Act(111, "11", 2, 24244m)
        }) { Revision = "v1" };
    }

    private static SqlKsGroupCommand.Original Basis(SqlServerKsContractScope.Scope scope,string? order=null) =>
        new(Guid.NewGuid(),7,"v1",scope,null,order,null,"digest");

    private static SqlKsGroupCommand Command(SqlServerKsContractScope.Scope scope,
        SqlServerKsExplicitGroups.GroupOperation op,string number,long[] ids,string? from=null,
        bool rename=false,DateTime? date=null,Ks3Deductions? deductions=null,string? order=null) =>
        SqlKsGroupCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),Basis(scope,order),
            op,number,ids,Guid.NewGuid(),Guid.NewGuid(),from,rename,date,deductions);

    [Theory]
    [InlineData("ks3_explicit")]
    [InlineData("ks3_act_order")]
    [InlineData("ks3_initial_net")]
    public void OnlyExactOwnCompleteWindowMayRetainVerifiedGroupScope(string field)
    {
        var scope=Scope() with {LegalAgreementId=7};
        var original=Basis(scope);
        var epoch=original.Epoch;
        var target=new SqlWriteTarget(SqlWriteEntity.Agreement,7,field);
        var expected=SqlWriteValue.From("before"); var desired=SqlWriteValue.From("after");
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),SqlKsGroupCommand.FixtureKind,
            [new(target,expected,desired)],protocolEpoch:epoch);
        SqlWriteReceipt Actual()=>new(intent,[new(target,expected,desired)]);
        var receipt=Actual();
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var owner=receipt.ClientSessionId;
        Assert.True(SqlKsGroupCommand.IsDirectAck(original,original,owner,intent,result,receipt));
        Assert.False(SqlKsGroupCommand.IsDirectAck(original,original with {},owner,intent,result,receipt));
        Assert.False(SqlKsGroupCommand.IsDirectAck(original,original,Guid.NewGuid(),intent,result,receipt));
        Assert.False(SqlKsGroupCommand.IsDirectAck(original,original,owner,intent,result,Actual()));
        Assert.False(SqlKsGroupCommand.IsDirectAck(original,original,owner,intent,result,null));
        Assert.False(SqlKsGroupCommand.IsDirectAck(original,original,owner,intent,
            new(SqlWriteExecutionState.ConfirmedApplied,receipt,alreadyRecorded:true),receipt));
        Assert.False(SqlKsGroupCommand.IsDirectAck(original,original,owner,intent,
            new(SqlWriteExecutionState.Unconfirmed),receipt));

        var basis=new SqlWriteFeedCursor(epoch,10,1,7); var next=new SqlWriteFeedCursor(epoch,11,1,7);
        SqlWriteNotification Change(Guid? op=null,Guid? client=null,long version=11,Guid? generation=null,
            string? fingerprint=null,SqlWriteTarget[]? targets=null)=>new(op??receipt.OperationId,client??owner,
            generation??epoch,fingerprint??receipt.RequestFingerprint,version,targets??[target]);
        bool Can(params SqlWriteNotification[] n)=>SqlKsGroupCommand.OnlyGroupWrite(basis,new(next,n),receipt);
        Assert.True(Can(Change()));
        Assert.False(Can()); Assert.False(Can(Change(),Change(Guid.NewGuid())));
        Assert.False(Can(Change(client:Guid.NewGuid()))); Assert.False(Can(Change(op:Guid.NewGuid())));
        Assert.False(Can(Change(version:10))); Assert.False(Can(Change(version:12)));
        Assert.False(Can(Change(generation:Guid.NewGuid()))); Assert.False(Can(Change(fingerprint:"other")));
        Assert.False(Can(Change(targets:[new(SqlWriteEntity.Agreement,8,field)])));
        Assert.False(Can(Change(targets:[target,new(SqlWriteEntity.Act,8,"signed")])));
        Assert.False(SqlKsGroupCommand.OnlyGroupWrite(basis,new(next,[Change()],reason:"HistoryLost"),receipt));
        Assert.False(SqlKsGroupCommand.OnlyGroupWrite(basis,new(new(epoch,11,1,8),[Change()]),receipt));
        var stored=new SqlServerKsContractScope.GroupStorage("ledger",null,"0");
        Assert.True(SqlKsGroupCommand.SameStoredFields(stored,stored with {}));
        Assert.False(SqlKsGroupCommand.SameStoredFields(stored,stored with {Ledger="peer"}));
        Assert.False(SqlKsGroupCommand.SameStoredFields(stored,stored with {Order=""}));
        Assert.False(SqlKsGroupCommand.SameStoredFields(stored,stored with {Initial=null}));
    }

    [Fact]
    public void DraftGroupMetadataAndMembersUsePreparedPostimageButDoNotChangeOriginalTree()
    {
        var scope=Scope() with {LegalAgreementId=7};
        long[] ids=[109,110,111];
        var merge=Command(scope,SqlServerKsExplicitGroups.GroupOperation.Merge,"9",ids,order:"{\"9\":[111,110,109]}");
        var combined=Assert.Single(merge.PreparedDraft().Where(r=>r.Date!=null));
        Assert.Equal(new[]{"11","10","9"},combined.ActNumbers);
        Assert.Equal(new[]{"10","11"},merge.PreparedDraft().Where(r=>r.Date==null).Select(r=>r.Key).OrderBy(k=>k));
        var grouped=scope.ExplicitGroups.Merge(scope,ids,"9").Apply(scope);
        var date=scope.Acts[1].Date.AddDays(2);
        var renamed=Command(grouped,SqlServerKsExplicitGroups.GroupOperation.Reassign,"19",ids,"9",true,date).PreparedDraft();
        Assert.Equal(date,Assert.Single(renamed.Where(r=>r.Key=="19")).Date);
        Assert.Null(Assert.Single(renamed.Where(r=>r.Key=="9")).Date);

        var split=Command(grouped,SqlServerKsExplicitGroups.GroupOperation.Reassign,"20",[110],"9",date:date).PreparedDraft();
        Assert.Equal(new[]{"9","11"},Assert.Single(split.Where(r=>r.Key=="9")).ActNumbers);
        Assert.Equal(new[]{"10"},Assert.Single(split.Where(r=>r.Key=="20")).ActNumbers);
        var dissolved=Command(grouped,SqlServerKsExplicitGroups.GroupOperation.Dissolve,"9",ids).PreparedDraft();
        Assert.Equal(new[]{"10","11","9"},dissolved.Select(r=>r.Key).OrderBy(x=>x));
        Assert.All(dissolved,r=>Assert.Single(r.ActNumbers!));
        Assert.All(scope.Acts,a=>Assert.Null(a.ExplicitKs3Group));
        Assert.Equal(3,KsGroupReport.Calculate(grouped,"9").Acts.Count);
        Assert.Throws<InvalidOperationException>(()=>Command(grouped,SqlServerKsExplicitGroups.GroupOperation.Dissolve,"9",[109,110]));
    }

    [Theory]
    [InlineData(0,0)]
    [InlineData(12,65)]
    public void DraftDeductionsUseExactExistingCalculatorButConfirmedPaymentNeverChanges(int advance,int guarantee)
    {
        var s=Scope() with {LegalAgreementId=7};
        var before=KsGroupReport.Calculate(s,"9");
        var deductions=new Ks3Deductions(advance,guarantee);
        var draft=Assert.Single(Command(s,SqlServerKsExplicitGroups.GroupOperation.Deductions,"9",[109],deductions:deductions).PreparedDraft());
        Assert.Equal(deductions,draft.Deductions);
        Assert.Equal(deductions.Payable(before.PeriodGross),draft.Payable);
        Assert.Null(KsGroupReport.Calculate(s,"9").Deductions);
        Assert.Throws<InvalidOperationException>(()=>Command(s,SqlServerKsExplicitGroups.GroupOperation.Deductions,"1",[101],deductions:deductions));
    }

    [Fact]
    public void DraftInitialCostsUseFirstUnsignedReportWithoutMutatingPriorPeriods()
    {
        var seed=Scope();
        var s=seed with {LegalAgreementId=7,Acts=seed.Acts.Where(a=>!a.Signed).ToArray()};
        var first=KsWorkspaceProjection.Build(s.Acts)[0].Key;
        var before=KsGroupReport.Calculate(s,first);
        var cmd=SqlKsGroupCommand.CorrectInitialOwnedSchema32(Guid.NewGuid().ToString("N"),Basis(s),first,
            before.SinceStartNet+23.47m,before.YearNet+12.89m,Guid.NewGuid(),Guid.NewGuid());
        var draft=Assert.Single(cmd.PreparedDraft());
        Assert.Equal(before.SinceStartNet+23.47m,draft.SinceStart);
        Assert.Equal(before.YearNet+12.89m,draft.YearNet);
        Assert.Null(draft.Payable);
        Assert.Null(s.InitialCosts);
    }

    [Fact]
    public void ExactThreeDraftActsAcrossAnnexesProduceOneReportWithoutRenumbering()
    {
        var original = Scope();
        var preview = KsSelectedGroupPreview.Create(original, new long[] { 109, 110, 111 }, "9");
        var report = KsGroupReport.Calculate(preview, "9");
        Assert.Equal(8501009m, report.PeriodGross);
        Assert.Equal(new long[] { 109, 110, 111 }, report.Acts.Select(a => a.Id));
        Assert.Equal(new[] { "9", "10", "11" }, report.Acts.Select(a => a.Number));
        Assert.Equal(2, KsWorkspaceProjection.Build(preview.Acts).Count);
        Assert.Equal(4, KsWorkspaceProjection.Build(original.Acts).Count);
        Assert.Equal(original.Acts.Sum(a => a.Total), preview.Acts.Sum(a => a.Total));
        Assert.Equal(8501109m, report.SinceStartNet);
        Assert.All(original.Acts, a => Assert.Null(a.PreviewKs3Group));
    }

    [Fact]
    public void PersistentMembershipRoundTripsAndCanBeDissolved()
    {
        var original = Scope();
        var ids = new long[] { 109, 110, 111 };
        var ledger = KsExplicitGroups.Empty.Merge(original, ids, "9");
        var json = System.Text.Json.JsonSerializer.Serialize(ledger);
        var reread = System.Text.Json.JsonSerializer.Deserialize<KsExplicitGroups>(json)!;
        var scope = reread.Apply(original);
        var report = KsGroupReport.Calculate(scope, "9");
        Assert.Equal(8501009m, report.PeriodGross);
        Assert.Equal(ids, report.Acts.Select(a => a.Id));
        Assert.Equal(new[] { "9", "10", "11" }, report.Acts.Select(a => a.Number));
        Assert.Equal(2, KsWorkspaceProjection.Build(scope.Acts).Count);
        Assert.Equal("12", KsActNumbering.AvoidExplicitGroup("9.2", original.Acts, reread));
        Assert.Single(KsGroupReport.CalculateSingle(scope, 110).Acts); // VOR/PTO stay individual
        var dissolved = reread.Dissolve(scope, ids, "9");
        Assert.Empty(dissolved.Groups);
        var restored = dissolved.Apply(original);
        Assert.Equal(original.Acts.ToArray(), restored.Acts.ToArray());
        Assert.Equal(4, KsWorkspaceProjection.Build(restored.Acts).Count);
        Assert.Throws<InvalidOperationException>(() => reread.Dissolve(scope, new long[] { 109, 110 }, "9"));
        Assert.Throws<InvalidOperationException>(() => reread.Dissolve(scope with
        { Acts = scope.Acts.Where(a => a.Id != 111).ToArray() }, ids, "9"));
        Assert.Throws<InvalidOperationException>(() => reread.Dissolve(scope with
        { Acts = scope.Acts.Select(a => a.Id == 111 ? a with { ContractId = 1 } : a).ToArray() }, ids, "9"));
        Assert.Throws<InvalidOperationException>(() => reread.Dissolve(scope with
        { Acts = scope.Acts.Select(a => a.Id == 111 ? a with { ExplicitKs3Group = null } : a).ToArray() }, ids, "9"));
        var deducted = reread.WithDeductions(scope, "9", ids, new Ks3Deductions(1m, 0m));
        Assert.Throws<InvalidOperationException>(() => deducted.Dissolve(deducted.Apply(original), ids, "9"));
        Assert.Throws<InvalidOperationException>(() => reread.Apply(original with
        { Acts = original.Acts.Where(a => a.Id != 111).ToArray() }));
        Assert.Throws<InvalidOperationException>(() => reread.Apply(original with
        { Acts = original.Acts.Append(original.Acts[1] with { Id = 999, Number = "9.2" }).ToArray() }));
        var signed = scope with { Acts = scope.Acts.Select(a => a.Id == 109 ? a with { Signed = true } : a).ToArray() };
        Assert.Throws<InvalidOperationException>(() => reread.Dissolve(signed, ids, "9"));
        Assert.Throws<InvalidOperationException>(() => reread.Merge(signed, ids, "12"));
        // A second creation may not replace an existing ledger from a stale
        // partial projection, even if all its visible members are selected.
        var missing = scope with { Acts = scope.Acts.Where(a => a.Id != 111).ToArray() };
        Assert.Throws<InvalidOperationException>(() => reread.Merge(missing, new long[] { 109, 110 }, "12"));
        var movedOwner = scope with { Acts = scope.Acts.Select(a => a.Id == 111 ? a with { ContractId = 1 } : a).ToArray() };
        Assert.Throws<InvalidOperationException>(() => reread.Merge(movedOwner, ids, "12"));
        var rebuilt = reread.Merge(scope, ids, "12");
        Assert.Equal(Assert.Single(reread.Groups).Members, Assert.Single(rebuilt.Groups).Members);
        Assert.Equal(report.PeriodGross, KsGroupReport.Calculate(rebuilt.Apply(original), "12").PeriodGross);
    }

    [Fact]
    public void DeleteDraftKeepsOtherMembersAndRejectsSignedOrDeductedGroups()
    {
        var source = Scope();
        var ids = new long[] { 109, 110, 111 };
        var ledger = KsExplicitGroups.Empty.Merge(source, ids, "9");
        var grouped = ledger.Apply(source);
        var next = ledger.RemoveDraft(grouped, 110, 1);
        Assert.Equal(new long[] { 109, 111 }, Assert.Single(next.Groups).Members.Select(m => m.ActId));
        var after = next.Apply(source with { Acts = source.Acts.Where(a => a.Id != 110).ToArray() });
        Assert.Equal(5855954.40m, KsGroupReport.Calculate(after, "9").PeriodGross);
        var singleton = next.RemoveDraft(after, 109, 3);
        Assert.Equal("9", Assert.Single(singleton.Groups).Number);
        Assert.Equal(111L, Assert.Single(Assert.Single(singleton.Groups).Members).ActId);
        var last = singleton.Apply(source with { Acts = source.Acts.Where(a => a.Id != 110 && a.Id != 109).ToArray() });
        Assert.Empty(singleton.RemoveDraft(last, 111, 2).Groups);
        var signed = grouped with { Acts = grouped.Acts.Select(a => a.Id == 109 ? a with { Signed = true } : a).ToArray() };
        Assert.Throws<InvalidOperationException>(() => ledger.RemoveDraft(signed, 110, 1));
        var deducted = ledger.WithDeductions(grouped, "9", ids, new Ks3Deductions(1m, 0m));
        Assert.Throws<InvalidOperationException>(() => deducted.RemoveDraft(deducted.Apply(source), 110, 1));
    }

    [Fact]
    public void TransferOneActAtATimeAndRenameSingletonWithoutChangingKs2()
    {
        var source = Scope();
        var ledger = source.ExplicitGroups.Reassign(source, "10", "9", new long[] { 110 }, false);
        var first = ledger.Apply(source);
        ledger = ledger.Reassign(first, "11", "9", new long[] { 111 }, false);
        var combined = ledger.Apply(source);
        Assert.Equal(8501009m, KsGroupReport.Calculate(combined, "9").PeriodGross);
        ledger = ledger.Reassign(combined, "9", "15", new long[] { 110 }, false);
        var split = ledger.Apply(source);
        Assert.Equal(new long[] { 109, 111 }, KsGroupReport.Calculate(split, "9").Acts.Select(a => a.Id));
        Assert.Equal("10", Assert.Single(KsGroupReport.Calculate(split, "15").Acts).Number);
        ledger = ledger.Reassign(split, "15", "16", new long[] { 110 }, true);
        Assert.Equal("10", Assert.Single(KsGroupReport.Calculate(ledger.Apply(source), "16").Acts).Number);
        Assert.Equal(source.Acts.Sum(a => a.Total), ledger.Apply(source).Acts.Sum(a => a.Total));

        // The shared SQL planner must reject stale or signed group order before DML.
        var owned = combined with { LegalAgreementId = 7 };
        var orderIds = new long[] { 111, 109, 110 };
        SqlServerKsExplicitGroups.GroupPlan Order(SqlServerKsContractScope.Scope snapshot, long[] requested) =>
            SqlServerKsExplicitGroups.Plan(snapshot, SqlServerKsExplicitGroups.GroupOperation.Order,
                "9", requested, order: new Dictionary<string, long[]>());
        var idsBeforePreview=owned.Acts.Select(a=>a.Id).ToArray();
        var plan = Order(owned, orderIds);
        Assert.Equal(orderIds, plan.Members.Select(a => a.Id));
        var originalBasis=new SqlKsGroupCommand.Original(Guid.NewGuid(),7,"v1",owned,null,null,null,"digest");
        var command=SqlKsGroupCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),originalBasis,
            SqlServerKsExplicitGroups.GroupOperation.Order,"9",orderIds,Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal(plan.Members.ToArray(),command.PreparedOrder!.ToArray());
        Assert.Equal(idsBeforePreview, owned.Acts.Select(a=>a.Id));
        Assert.Equal(orderIds, SqlServerKsExplicitGroups.ParseOrder(plan.Json)["9"]);
        Assert.Throws<InvalidOperationException>(() => Order(owned, new long[] { 109, 110 }));
        Assert.Throws<InvalidOperationException>(() => Order(owned, new long[] { 109, 109, 111 }));
        Assert.Throws<InvalidOperationException>(() => Order(owned with
        { Acts = owned.Acts.Where(a => a.Id != 111).ToArray() }, new long[] { 109, 110 }));
        Assert.Throws<InvalidOperationException>(() => Order(owned with
        { Acts = owned.Acts.Select(a => a.Id == 111 ? a with { ContractId = 1 } : a).ToArray() }, orderIds));
        Assert.Throws<InvalidOperationException>(() => Order(owned with
        { Acts = owned.Acts.Select(a => a.Id == 111 ? a with { Signed = true } : a).ToArray() }, orderIds));
    }

    [Fact]
    public void SplitAutomaticGroupKeepsExactOriginalActNumbersAndRequiresUnsignedNoDeductions()
    {
        var seed = Scope();
        var acts = seed.Acts.Where(a => !a.Signed).Select((a, i) => a with { Number = $"9.{i + 1}" }).ToArray();
        var source = seed with { Acts = acts, LegalAgreementId = 7 };
        var original = Assert.Single(KsWorkspaceProjection.Build(source.Acts));
        Assert.Equal("9", original.Key);
        Assert.All(original.Acts, a => Assert.Null(a.ExplicitKs3Group));
        var target = acts[1];
        var reportDate = target.Date.AddDays(1);
        SqlServerKsExplicitGroups.GroupPlan Split(SqlServerKsContractScope.Scope scope) =>
            SqlServerKsExplicitGroups.Plan(scope, SqlServerKsExplicitGroups.GroupOperation.Reassign,
                "10", [target.Id], "9", date: reportDate);
        var plan = Split(source);
        var ledger = System.Text.Json.JsonSerializer.Deserialize<KsExplicitGroups>(plan.Json)!;
        var rebound = ledger.Apply(source);
        var moved = Assert.Single(KsWorkspaceProjection.Build(rebound.Acts).Single(g => g.Key == "10").Acts);
        Assert.Equal((target.Id, target.ContractId, target.Number, target.Date),
            (moved.Id, moved.ContractId, moved.Number, moved.Date));
        Assert.Equal(reportDate, moved.ExplicitKs3Date);
        Assert.Equal(acts.Where(a => a.Id != target.Id).Select(a => a.Id),
            KsWorkspaceProjection.Build(rebound.Acts).Single(g => g.Key == "9").Acts.Select(a => a.Id));
        Assert.Throws<InvalidOperationException>(() => Split(source with
        { Acts = acts.Select(a => a.Id == target.Id ? a : a with { Signed = true }).ToArray() }));
        var deductions = source.ExplicitGroups.WithDeductions(source, "9", acts.Select(a => a.Id).ToArray(),
            new Ks3Deductions(10m, 0m));
        Assert.Throws<InvalidOperationException>(() => Split(deductions.Apply(source)));
        Assert.Throws<InvalidOperationException>(() => source.ExplicitGroups.Dissolve(source,
            acts.Select(a => a.Id).ToArray(), "9"));
    }

    [Fact]
    public void IndependentKs3DateDoesNotChangeActDatesAndSurvivesTransfer()
    {
        var source = Scope();
        var originalDate = source.Acts[1].Date;
        var reportDate = originalDate.AddDays(5);
        var ledger = source.ExplicitGroups.Reassign(source, "9", "9", new long[] { 109 }, true, reportDate);
        var scope = ledger.Apply(source);
        Assert.Equal(reportDate, KsGroupReport.Calculate(scope, "9").Date);
        ledger = ledger.Reassign(scope, "10", "9", new long[] { 110 }, false);
        var report = KsGroupReport.Calculate(ledger.Apply(source), "9");
        Assert.Equal(reportDate, report.Date);
        Assert.All(report.Acts, a => Assert.Equal(originalDate, a.Date));
        Assert.Throws<InvalidOperationException>(() =>
            ledger.Reassign(ledger.Apply(source), "9", "9", new long[] { 109, 110 }, true, originalDate.AddDays(-1)));
        // Editing KS-3 metadata retains the exact legal members and their
        // native KS-2 periods/amounts, even with an explicit deduction.
        var ids = new long[] { 109, 110 };
        var grouped = ledger.Apply(source);
        var deductions = new Ks3Deductions(15m, 2m);
        ledger = ledger.WithDeductions(grouped, "9", ids, deductions);
        grouped = ledger.Apply(source);
        var before = KsGroupReport.Calculate(grouped, "9");
        var nextDate = reportDate.AddDays(1);
        var renamed = ledger.Reassign(grouped, "9", "12", ids, true, nextDate);
        var renamedScope = renamed.Apply(source);
        var after = KsGroupReport.Calculate(renamedScope, "12");
        Assert.Equal(nextDate, after.Date);
        Assert.Equal((before.PeriodFrom, before.PeriodTo, before.PeriodNet, before.PeriodVat, before.PeriodGross),
            (after.PeriodFrom, after.PeriodTo, after.PeriodNet, after.PeriodVat, after.PeriodGross));
        Assert.Equal(deductions, after.Deductions);
        Assert.Equal(grouped.Acts.Select(a => (a.Id, a.ContractId, a.Number, a.Date, a.PeriodFrom, a.PeriodTo, a.Total)),
            renamedScope.Acts.Select(a => (a.Id, a.ContractId, a.Number, a.Date, a.PeriodFrom, a.PeriodTo, a.Total)));
        Assert.Equal(Assert.Single(ledger.Groups).Members.OrderBy(m => m.ActId),
            Assert.Single(renamed.Groups).Members.OrderBy(m => m.ActId));
        Assert.Throws<InvalidOperationException>(() => ledger.Reassign(grouped, "9", "11", ids, true, nextDate));
        Assert.Throws<InvalidOperationException>(() => ledger.Reassign(grouped, "9", "12", new long[] { 109 }, true, nextDate));
        Assert.Throws<InvalidOperationException>(() => ledger.Reassign(grouped with
        { Acts = grouped.Acts.Select(a => a.Id == 110 ? a with { ContractId = 2 } : a).ToArray() },
            "9", "12", ids, true, nextDate));
        Assert.Throws<InvalidOperationException>(() => ledger.Reassign(grouped with
        { Acts = grouped.Acts.Select(a => a.Id == 110 ? a with { ExplicitKs3Date = reportDate.AddDays(1) } : a).ToArray() },
            "9", "12", ids, true, nextDate));
        Assert.Throws<InvalidOperationException>(() => ledger.Reassign(grouped with
        { Acts = grouped.Acts.Where(a => a.Id != 110).ToArray() }, "9", "12", new long[] { 109 }, true, nextDate));
        Assert.Throws<InvalidOperationException>(() => ledger.Reassign(grouped with
        { Acts = grouped.Acts.Select(a => a.Id == 110 ? a with { Signed = true } : a).ToArray() },
            "9", "12", ids, true, nextDate));

    }

    [Fact]
    public void TransferRejectsSignedOriginAndDestination()
    {
        var source = Scope();
        Assert.Throws<InvalidOperationException>(() =>
            source.ExplicitGroups.Reassign(source, "1", "9", new long[] { 101 }, false));
        Assert.Throws<InvalidOperationException>(() =>
            source.ExplicitGroups.Reassign(source, "9", "1", new long[] { 109 }, false));
    }

    [Fact]
    public void RegroupCannotChangePreviousGroupsOfAlreadySignedReport()
    {
        var original = Scope();
        var laterSigned = original.Acts[0] with { Id = 200, Number = "20", Date = original.Acts[0].Date.AddDays(1) };
        var source = original with { Acts = original.Acts.Append(laterSigned).ToArray() };
        Assert.Throws<InvalidOperationException>(() =>
            KsExplicitGroups.Empty.Merge(source, new long[] { 109, 110, 111 }, "9"));
    }

    [Fact]
    public void RejectsSignedUnknownDuplicateAndOccupiedGroup()
    {
        var source = Scope();
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 101, 109 }, "9"));
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 109, 999 }, "9"));
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 109, 109 }, "9"));
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 109, 110 }, "11"));
    }

    [Fact]
    public void RejectsPartialLegacyGroupAndDifferentActDates()
    {
        var source = Scope();
        var partial = source with { Acts = source.Acts.Append(source.Acts[1] with { Id = 112, Number = "9.2" }).ToArray() };
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(partial, new long[] { 109, 110, 111 }, "9"));
        var differentDate = source with { Acts = source.Acts.Select(a => a.Id == 111 ? a with { Date = a.Date.AddDays(1) } : a).ToArray() };
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(differentDate, new long[] { 109, 110, 111 }, "9"));
    }

    [Fact]
    public void PropertiesCanMoveAndCorrectActDateTogetherWithoutChangingOriginalSnapshot()
    {
        var original = Scope();
        var scope = original with { Acts = original.Acts.Select(a => a.Id == 110
            ? a with { Date = a.Date.AddDays(1), PeriodTo = a.Date.AddDays(1) } : a).ToArray() };
        var act = scope.Acts.Single(a => a.Id == 110);
        var edit = new SqlServerActs.ActDraftEdit("10.2", act.Date.AddDays(-1),
            act.Date.AddDays(-10), act.Date.AddDays(-1), 0, 0, 0, false)
            { GroupTransfer = new("10", "9", false) };
        Assert.Throws<InvalidOperationException>(() => scope.ExplicitGroups.Reassign(scope,
            "10", "9", new long[] { act.Id }, false));
        var ledger = scope.ExplicitGroups.PlanDraftTransfer(scope, act.Id, edit);
        var changed = scope with { Acts = scope.Acts.Select(a => a.Id == act.Id
            ? a with { Number = edit.Number, Date = edit.Date, PeriodFrom = edit.PeriodFrom, PeriodTo = edit.PeriodTo } : a).ToArray() };
        var group = KsGroupReport.Calculate(ledger.Apply(changed), "9");
        Assert.Contains(group.Acts, a => a.Id == act.Id && a.Number == "10.2" && a.Date == edit.Date);
        Assert.Equal("10", KsWorkspaceProjection.GroupKey(act));
    }

    [Fact]
    public void CorrectDateInsideSavedKs3PreservesMembersReportDateAndDeductions()
    {
        var original = Scope();
        var reportDate = original.Acts[1].Date.AddDays(14);
        var ids = new long[] { 109, 110 };
        var ledger = original.ExplicitGroups.Reassign(original, "9", "9", new long[] { 109 }, true, reportDate);
        var scope = ledger.Apply(original);
        ledger = ledger.Reassign(scope, "10", "9", new long[] { 110 }, false);
        scope = ledger.Apply(original);
        var deductions = new Ks3Deductions(100m, 20m);
        ledger = ledger.WithDeductions(scope, "9", ids, deductions);
        scope = ledger.Apply(original);
        var act = scope.Acts.Single(a => a.Id == 110);
        var edit = new SqlServerActs.ActDraftEdit(act.Number, act.Date.AddDays(5),
            act.Date.AddDays(-10), act.Date.AddDays(5), 0, 0, 0, false)
            { GroupTransfer = new("9", "9", false) };
        var proposed = ledger.PlanDraftTransfer(scope, act.Id, edit);
        var changed = original with { Acts = original.Acts.Select(a => a.Id == act.Id
            ? a with { Date = edit.Date, PeriodFrom = edit.PeriodFrom, PeriodTo = edit.PeriodTo } : a).ToArray() };
        var report = KsGroupReport.Calculate(proposed.Apply(changed), "9");
        Assert.Equal(reportDate, report.Date);
        Assert.Equal(ids.OrderBy(id => id), report.Acts.Select(a => a.Id).OrderBy(id => id));
        Assert.Equal(deductions, report.Deductions);
        Assert.Equal(edit.Date, report.Acts.Single(a => a.Id == act.Id).Date);
        Assert.Equal(original.Acts.Single(a => a.Id == 109).Date, report.Acts.Single(a => a.Id == 109).Date);
        Assert.Throws<InvalidOperationException>(() => ledger.PlanDraftTransfer(scope, act.Id,
            edit with { Date = reportDate.AddDays(1) }));
        var signed = scope with { Acts = scope.Acts.Select(a => a.Id == 109 ? a with { Signed = true } : a).ToArray() };
        Assert.Throws<InvalidOperationException>(() => ledger.PlanDraftTransfer(signed, act.Id, edit));
    }

    [Fact]
    public void PlusCreatesNewGroupOnlyInProposedLedgerAndRejectsOccupiedNumber()
    {
        var scope = Scope();
        var act = scope.Acts.Single(a => a.Id == 110);
        var edit = new SqlServerActs.ActDraftEdit(act.Number, act.Date, act.Date.AddDays(-10),
            act.Date, 0, 0, 0, false) { GroupTransfer = new("10", "12", true, act.Date) };
        var ledger = scope.ExplicitGroups.PlanDraftTransfer(scope, act.Id, edit);
        Assert.Empty(scope.ExplicitGroups.Groups);
        Assert.Equal("10", Assert.Single(KsGroupReport.Calculate(ledger.Apply(scope), "12").Acts).Number);
        Assert.Throws<InvalidOperationException>(() => scope.ExplicitGroups.PlanDraftTransfer(scope, act.Id,
            edit with { GroupTransfer = new("10", "9", true, act.Date) }));

        var existing = scope.ExplicitGroups.Merge(scope, new long[] { 109, 110, 111 }, "9");
        var grouped = existing.Apply(scope);
        var splitEdit = edit with { GroupTransfer = new("9", "12", true, act.Date) };
        var proposed = existing.PlanDraftTransfer(grouped, act.Id, splitEdit);
        var after = proposed.Apply(scope);
        Assert.Equal(new long[] { 109, 111 }, KsGroupReport.Calculate(after, "9").Acts.Select(a => a.Id));
        Assert.Equal(act, Assert.Single(KsGroupReport.Calculate(after, "12").Acts) with
        { ExplicitKs3Group = null, ExplicitKs3Date = null });
        Assert.Equal(scope.Acts.Sum(a => a.Total), after.Acts.Sum(a => a.Total));
        Assert.Throws<InvalidOperationException>(() => existing.PlanDraftTransfer(grouped with
        { Acts = grouped.Acts.Where(a => a.Id != 111).ToArray() }, act.Id, splitEdit));
        Assert.Throws<InvalidOperationException>(() => existing.PlanDraftTransfer(grouped with
        { Acts = grouped.Acts.Select(a => a.Id == 111 ? a with { ContractId = 1 } : a).ToArray() }, act.Id, splitEdit));
        Assert.Throws<InvalidOperationException>(() => existing.PlanDraftTransfer(grouped with
        { Acts = grouped.Acts.Select(a => a.Id == 111 ? a with { ExplicitKs3Date = act.Date } : a).ToArray() }, act.Id, splitEdit));
    }

    [Fact]
    public void PropertiesBindingRetainsSignedGroupProtectionAndExplicitDate()
    {
        var scope = Scope();
        var act = scope.Acts.Single(a => a.Id == 110);
        var edit = new SqlServerActs.ActDraftEdit(act.Number, act.Date, act.Date.AddDays(-10),
            act.Date, 0, 0, 0, false) { GroupTransfer = new("10", "1", false) };
        Assert.Throws<InvalidOperationException>(() => scope.ExplicitGroups.PlanDraftTransfer(scope, act.Id, edit));
        Assert.Throws<InvalidOperationException>(() => scope.ExplicitGroups.PlanDraftTransfer(scope, act.Id,
            edit with { Date = act.Date.AddDays(1), GroupTransfer = new("10", "9", false) }));
        var keep = edit with { Number = "20", GroupTransfer = new("10", "10", false) };
        var ledger = scope.ExplicitGroups.PlanDraftTransfer(scope, act.Id, keep);
        var changed = scope with { Acts = scope.Acts.Select(a => a.Id == act.Id ? a with { Number = keep.Number } : a).ToArray() };
        Assert.Equal("20", Assert.Single(KsGroupReport.Calculate(ledger.Apply(changed), "10").Acts).Number);
    }

    [Fact]
    public void DeductionsRoundTripForWholeGroupWithoutChangingActOrCumulativeAmounts()
    {
        var original = Scope();
        var ids = new long[] { 109 };
        var baseline = KsGroupReport.Calculate(original, "9");
        var amounts = new Ks3Deductions(1000.20m, 350.10m);
        var ledger = original.ExplicitGroups.WithDeductions(original, "9", ids, amounts);
        var read = System.Text.Json.JsonSerializer.Deserialize<KsExplicitGroups>(
            System.Text.Json.JsonSerializer.Serialize(ledger))!;
        var scope = read.Apply(original);
        var report = KsGroupReport.Calculate(scope, "9");
        Assert.Equal(amounts, report.Deductions);
        Assert.Equal(baseline.PeriodGross - 1350.30m, report.Deductions!.Payable(report.PeriodGross));
        Assert.Equal(baseline.PeriodGross, report.PeriodGross);
        Assert.Equal(baseline.PeriodVat, report.PeriodVat);
        Assert.Equal(baseline.SinceStartNet, report.SinceStartNet);
        Assert.Null(KsGroupReport.Calculate(scope, "10").Deductions);
        Assert.Throws<InvalidOperationException>(() => read.Reassign(scope, "10", "9", new long[] { 110 }, false));
        Assert.Throws<InvalidOperationException>(() => read.Dissolve(scope, ids, "9"));
        Assert.Throws<InvalidOperationException>(() => read.WithDeductions(scope, "1", new long[] { 101 }, amounts));
        var cleared = read.WithDeductions(scope, "9", ids, new Ks3Deductions(0m, 0m));
        Assert.True(KsGroupReport.Calculate(cleared.Apply(original), "9").Deductions!.IsEmpty);
        Assert.NotEmpty(cleared.Reassign(cleared.Apply(original), "10", "9", new long[] { 110 }, false).Groups);
    }

    [Fact]
    public void DeductionsRejectNegativeOrFractionalKopecks()
    {
        Assert.Throws<InvalidOperationException>(() => new Ks3Deductions(-1m, 0m).Validate());
        Assert.Throws<InvalidOperationException>(() => new Ks3Deductions(0m, 1.001m).Validate());
        Assert.True(new Ks3Deductions(0m, 0m).IsEmpty);
    }

    [Fact]
    public void TransferToEarlierDraftGroupUsesExplicitlyConfirmedDateWithoutChangingActDates()
    {
        var original = Scope();
        var scope = original with { Acts = original.Acts.Select(a => a.Id == 110
            ? a with { Date = a.Date.AddDays(10), PeriodTo = a.Date.AddDays(10) } : a).ToArray() };
        var act = scope.Acts.Single(a => a.Id == 110);
        var target = KsGroupReport.Calculate(scope, "9");
        Assert.True(target.Date < act.Date);
        Assert.Throws<InvalidOperationException>(() =>
            scope.ExplicitGroups.Reassign(scope, "10", "9", new long[] { 110 }, false));
        var ledger = scope.ExplicitGroups.Reassign(scope, "10", "9", new long[] { 110 }, false, act.Date);
        var result = ledger.Apply(scope);
        var report = KsGroupReport.Calculate(result, "9");
        Assert.Equal(act.Date, report.Date);
        Assert.Equal(2, report.Acts.Count);
        Assert.Equal(scope.Acts.Select(a => (a.Id, a.Number, a.Date, a.Total)),
            result.Acts.Select(a => (a.Id, a.Number, a.Date, a.Total)));
        Assert.Throws<InvalidOperationException>(() =>
            scope.ExplicitGroups.Reassign(scope, "10", "1", new long[] { 110 }, false, act.Date));
    }
}
