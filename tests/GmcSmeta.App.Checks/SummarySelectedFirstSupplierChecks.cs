using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummarySelectedFirstSupplierChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid();
        var a = new SqlMaterialSupplierAbsence(12, 1, epoch, 8, 4, null, "А", "м", false, null, null) { OrdinaryRootForm = "kp" };
        var b = a with { PositionId = 2, SystemId = 9, Name = "Б" };
        var wa = new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, 8, 4, "А", "м", "kp", 7);
        var wb = wa with { SystemId = 9, PositionName = "Б", CatalogId = null };
        var selected = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [1] = wa, [2] = wb };
        var row = new CostSummaryRow(1, 8, "А", "м", 1.5m, "", 3m, 4.5m, 0m, 0m,
            false, false, true, true, 2m, 3m, null, null, false, 2m, false, false) { ProcurementIdentityKnown = true };
        var second = row with { Id = 2, SystemId = 9, Name = "Б" };
        var supplier = new SqlSupplierChoice(55, "Завод", epoch);
        var already = row with { Id = 3, Supplier = supplier.Name, NativeProcurementId = 30 };
        var other = row with { Id = 4, Name = "Не выбран" };
        var doc = new CostSummaryData([(8, "Раздел 1", false), (9, "Раздел 2", false)], [row, second, already, other], [], [], 0m)
            { Origin = new(12, "server", "fixture", "fixture", false) };
        SqlMaterialSupplierCreateCommand Create(SqlSupplierChoice? chosen) => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(
            nonce, [(b, null), (a, 7L)], chosen, supplier.Name, Guid.NewGuid(), session);
        var cmd = Create(supplier);
        var prepared = SqlWriteExecutor.Prepare(cmd.Intent, cmd);
        var image = EstimateView.SummaryFirstSupplierPreview(doc, prepared, selected, groupedSelection: true)!;
        var indexed = doc with { Rows = SqlServerCostSummary.OwnFinancialRows(doc.Rows, default) };
        var sparse = EstimateView.SummaryFirstSupplierPreview(indexed, prepared, selected, groupedSelection: true)!;
        if (image.Count != sparse.Count || image.Any(pair => sparse[pair.Key] != pair.Value))
            throw new Exception("Indexed first assignment changed the group preview.");
        var draft = SqlServerCostSummary.OverlaySummaryMoney(doc, [image], CostMissingPrice.None, out _, default)!;
        EstimateView.SummaryProjection View(CostSummaryData data, string search = "")
        {
            var labels = new Dictionary<long, string> { [8] = "Раздел 1", [9] = "Раздел 2" };
            return EstimateView.BuildSummaryProjection(new(data, new CostSummarySearchIndex(data.Rows, labels), labels,
                null, search, "sup", "kp", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var original = View(doc); var next = View(draft); var matches = View(draft, supplier.Name);
        var order = SummaryRowSequence.PreviewOrder(original.Rows, next.Rows, out var same);
        if (order is null || same || !original.Rows.Where(r => r.IsPositionRow).All(r => order.Any(n => ReferenceEquals(r, n))) ||
            !next.Rows.Single(r => r.SupplierGroupKey == supplier.Name).MemberIds.SequenceEqual(new long[] {1, 2, 3}) ||
            !next.Rows.Single(r => r.SupplierGroupKey == "").MemberIds.SequenceEqual(new long[] {4}) ||
            matches.Shown != 3 || matches.MCost != 9m || matches.MSell != 13.5m || View(doc, supplier.Name).Shown != 1 ||
            image.Count != 2 || image.Values.Any(r => r.Supplier != supplier.Name || r.NativeProcurementId.HasValue || r.ProcurementIdentityKnown) ||
            !ReferenceEquals(draft.Rows[2], already) || !ReferenceEquals(draft.Rows[3], other) || original.Amounts != next.Amounts)
            throw new Exception("Explicit first assignment did not preserve unselected rows, queue owners, filtered amounts or group membership.");

        var mergedData = doc with { Rows = [row, second with { Name = " а " }, other] };
        var mergedB = b with { Name = " а " };
        var mergedW = wb with { PositionName = mergedB.Name };
        var mergedNative = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [1] = wa, [2] = mergedW };
        var folded = SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce, [(a,7L), (mergedB,null)],
            supplier, supplier.Name, Guid.NewGuid(),session,sameGroup:(a.Name,a.Unit));
        var mergedLabels = EstimateView.SummaryFirstSupplierPreview(mergedData, SqlWriteExecutor.Prepare(folded.Intent,folded),
            mergedNative,groupedSelection:true)!;
        var mergedNext = SqlServerCostSummary.OverlaySummaryMoney(mergedData,[mergedLabels],CostMissingPrice.None,out _,default)!;
        var systems = new Dictionary<long,string> { [8]="Р1", [9]="Р2" };
        EstimateView.SummaryProjection Together(CostSummaryData data) => EstimateView.BuildSummaryProjection(
            new(data,new CostSummarySearchIndex(data.Rows,systems),systems,null,"","same","kp",false,
                CostMissingPrice.None,new(),new(),new()),default);
        var before = Together(mergedData); var after = Together(mergedNext);
        var group = before.Rows.Single(r=>r.IsMerged);
        var painted = after.Rows.Single(r=>r.IsMerged);
        if (!EstimateView.SameFirstSupplierMember(group,wa) || !EstimateView.SameFirstSupplierMember(group,mergedW) ||
            EstimateView.SameFirstSupplierMember(group,wb) || EstimateView.SameFirstSupplierMember(group,wa with { Source="shop" }) ||
            EstimateView.SameFirstSupplierMember(group,wa with { NativeInvoiceFact=0.0 }) ||
            EstimateView.SameFirstSupplierMember(group with { HasKids=true },wa) || EstimateView.SameFirstSupplierMember(group with { IsTransport=true },wa) ||
            !group.MemberIds.SequenceEqual(painted.MemberIds) || painted.SupplierRaw != supplier.Name || painted.SupplierMixed ||
            before.Amounts != after.Amounts || group.MCostText != painted.MCostText || group.MSellText != painted.MSellText ||
            !ReferenceEquals(mergedNext.Rows[2],other)) throw new Exception("Wrong merged supplier membership, label or amounts.");

        // A single menu action spanning two complete, differently named groups.
        var c=a with { PositionId=5,Name="Б" }; var d=b with { PositionId=6,Name=" б " };
        var four=mergedData with { Rows=[mergedData.Rows[0],mergedData.Rows[1],row with {Id=5,Name=c.Name},
            second with {Id=6,Name=d.Name},other] };
        var fourNative=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(mergedNative)
            { [5]=wa with {PositionName=c.Name}, [6]=wb with {PositionName=d.Name} };
        var beforeGroups=Together(four);
        var visible=beforeGroups.Rows.Where(r=>r.IsMerged).Reverse().ToArray();
        var captured=EstimateView.CaptureFirstSummaryGroups(visible,fourNative);
        if(visible.Length!=2 || captured is not {Length:4} || captured.Select(t=>t.Id).Distinct().Count()!=4 ||
            EstimateView.CaptureFirstSummaryGroups([visible[0],visible[0]],fourNative) is not null ||
            EstimateView.CaptureFirstSummaryGroups([visible[0],visible[1] with {MemberIds=visible[0].MemberIds}],fourNative) is not null ||
            EstimateView.CaptureFirstSummaryGroups([visible[0],visible[1] with {HasKids=true}],fourNative) is not null ||
            EstimateView.CaptureFirstSummaryGroups(visible,new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(fourNative)
                { [6]=fourNative[6] with {NativeInvoiceFact=0d} }) is not null)
            throw new Exception("Stale, overlapping or non-vacant folded group was not rejected.");
        var assigned = wa with { ProcurementId = 30, SupplierId = supplier.Id, SupplierName = supplier.Name, Source = "buy" };
        var mixedNative = new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(fourNative) { [1] = assigned };
        var mixedRows = visible.Select(r => r.MemberIds.Contains(1L) ? r with { SupplierMixed = true } : r).ToArray();
        if (EstimateView.CaptureFirstSummaryGroups(mixedRows, mixedNative) is not { Length: 4 } ||
            !EstimateView.SummarySupplierLeafMode("sup", true, original.Rows.Single(r => r.PositionId == 3), assigned) ||
            EstimateView.SummarySupplierLeafMode("sup", true, original.Rows.Single(r => r.PositionId == 3), assigned with { NativeInvoiceFact = 0 }))
            throw new Exception("Mixed roots and the existing supplier leaf require a clean native purchase.");
        var factNative = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>(mixedNative)
            { [1] = assigned with { NativeInvoiceFact = 0d } };
        var factRows = mixedRows.Select(r => r.MemberIds.Contains(1L) ? r with { IsFact = true } : r).ToArray();
        var leaf = original.Rows.Single(r => r.PositionId == 3);
        if (EstimateView.CaptureFirstSummaryGroups(factRows, factNative) is not { Length: 4 } ||
            EstimateView.CaptureFirstSummaryGroups(mixedRows, factNative) is not null ||
            EstimateView.CaptureFirstSummaryGroups(factRows, mixedNative) is not null ||
            !EstimateView.SummarySupplierLeafMode("sup", true, leaf with { IsFact = true }, factNative[1], allowExistingFact: true) ||
            EstimateView.SummarySupplierLeafMode("sup", true, leaf, factNative[1], allowExistingFact: true) ||
            EstimateView.SummarySupplierLeafMode("sup", true, leaf with { IsFact = true }, factNative[1]) ||
            EstimateView.SummarySupplierLeafMode("kp", true, original.Rows.Single(r => r.PositionId == 1) with { IsFact = true },
                wa with { NativeInvoiceFact = 0d }, allowExistingFact: true))
            throw new Exception("A mixed supplier creation lost the existing fact or treated a missing purchase as a fact.");
        var fourCmd=SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,[(d,null),(c,7L),(mergedB,null),(a,7L)],
            supplier,supplier.Name,Guid.NewGuid(),session,sameGroups:visible.Select(g=>(g.Name,g.Unit)).ToArray());
        var fourLabels=EstimateView.SummaryFirstSupplierPreview(four,SqlWriteExecutor.Prepare(fourCmd.Intent,fourCmd),
            fourNative,groupedSelection:true)??throw new Exception("Missing four native supplier labels.");
        var fourDraft=SqlServerCostSummary.OverlaySummaryMoney(four,[fourLabels],CostMissingPrice.None,out _,default)!;
        var paintedGroups=Together(fourDraft);
        if(fourLabels.Count!=4 || paintedGroups.Amounts!=beforeGroups.Amounts ||
            !ReferenceEquals(fourDraft.Rows[^1],other) ||
            !paintedGroups.Rows.Where(r=>r.IsMerged).All(g=>g.SupplierRaw==supplier.Name && !g.SupplierMixed &&
                visible.Any(v=>v.MemberIds.SequenceEqual(g.MemberIds) && v.MCostText==g.MCostText && v.MSellText==g.MSellText)))
            throw new Exception("The combined publication lost a group, an amount or an unrelated row.");
        foreach (var witness in new[] {wb with { CatalogId = 7 }, wb with { ObjectId = 5 }, wb with { Source = "shop" },
            wb with { ProcurementId = 10 }, wb with { NativeInvoiceFact = 0d }, wb with { PositionName = "А" }})
            if (EstimateView.SummaryFirstSupplierPreview(doc, prepared,
                new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>(selected) { [2] = witness }, true) is not null)
                throw new Exception("One unrelated member did not refuse the entire selection.");
        var generic = Create(null);
        if (EstimateView.SummaryFirstSupplierPreview(doc, SqlWriteExecutor.Prepare(generic.Intent, generic), selected, true) is not null ||
            EstimateView.SummaryFirstSupplierPreview(doc with { Origin = doc.Origin! with { ContractId = 13 } }, prepared, selected, true) is not null ||
            EstimateView.SummaryFirstSupplierPreview(doc with { Rows = [row, second with { ComponentCost = 2m }] }, prepared, selected, true) is not null ||
            EstimateView.SummaryFirstSupplierPreview(doc, prepared, new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [1] = wa }, true) is not null ||
            !EstimateView.SummarySupplierLeafMode("sup", true, original.Rows.Single(r => r.PositionId == 1), wa) ||
            EstimateView.SummarySupplierLeafMode("sup", true, original.Rows.First(r => r.IsSystemHeader), wa))
            throw new Exception("Guessed supplier ID, mixed selection, incomplete owner or heading became an actionable group.");

        var native = new SqlServerSuppliers.Identity(supplier.Id, supplier.Name);
        var proofs = new SqlMaterialSupplierCreateCommand.CreatedProof[] {
            new(21, new DateTime(123456), "operator", native), new(22, new DateTime(123457), "operator", native) };
        var payload = cmd.EncodeBatchProof(proofs);
        var receipt = new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = payload };
        var undo = cmd.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        if (!undo.DecodeBatchProof(payload, new(cmd.Intent)).SequenceEqual(proofs) ||
            !undo.Intent.Changes.Select(c => c.Target.Id).SequenceEqual(new long[] {1, 2}) ||
            undo.Intent.Changes.Any(c => c.Desired.Value is not null) ||
            EstimateView.SummaryFirstSupplierPreview(doc, SqlWriteExecutor.Prepare(undo.Intent, undo), selected, true) is not null)
            throw new Exception("Own batch inverse lost physical IDs or acquired a forward preview.");
    }
}
