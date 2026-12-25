using System.Collections.Immutable;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class RateTransferOwnedCommandTests
{
    private static RateRow Row(int id, decimal?[] prices, bool supplier = false) =>
        new(id, id, "Клапан", "", "шт", ["Вентиляция"], "", null, "", null,
            1, prices.ToImmutableArray(), "") { Supplier = supplier ? "Поставщик" : "", SupplierId = supplier ? 9 : null };

    private static SqlServerRateTransfer.OwnedOriginal Example()
    {
        var source = new RateDocument(1, "Источник", 1, (false, 0), 0, [Row(11, [5, 6, 40, 100], true)]);
        var target = new RateDocument(2, "Получатель", 2, (false, 0), 0, [Row(22, [null, 8, 41, null])]);
        return new("11111111111111111111111111111111", Guid.NewGuid(), new(source, target, []), true,
            [new(1, 11, 5, 6, 40, 100, null, 111, 9, null, null),
             new(2, 22, null, 8, 41.00000000000001d, null, "{\"qty\":\"2+2\"}", 122, null, null, null)], 101, 101, 19, 23);
    }

    private static SqlServerRateTransfer.OwnedCommand Plan(SqlServerRateTransfer.OwnedOriginal original, Guid session) =>
        original.PrepareSingleCustomerPrice(11, 22, false, Guid.NewGuid(), session);

    [Fact]
    public void PreviewRefusesNativeOwnerAndRateDriftAndInverseRequiresOwnReceipt()
    {
        var original = Example();
        var session = Guid.NewGuid();
        var command = Plan(original, session);
        command.RequireCurrent(original);
        SqlServerRateTransfer.OwnedOriginal Change(long targetCompany, SqlServerRateTransfer.NativeRateRow source) =>
            new(original.Nonce, original.Epoch, original.Data, true, [source, original.Rows[22]], 101, 101, 19, targetCompany);
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireCurrent(Change(24, original.Rows[11])));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireCurrent(Change(23, original.Rows[11] with { Price = Math.BitIncrement(100d) })));
        var write = Assert.Single(command.Intent.Changes);
        var receipt = new SqlWriteReceipt(command.Intent, [new(write.Target, write.Expected, write.Desired)]);
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Guid.NewGuid(), result));
        Assert.Null(Assert.Single(command.CreateInverse(Guid.NewGuid(), session, result).Intent.Changes).Desired.Value);
    }

    [Fact]
    public void PlannedPurchaseRateIsOneExactFieldWithOwnUndoAndRefusesAnyProcurementHistory()
    {
        var baseline = Example();
        var source = baseline.Data.Source with { Rows = [Row(11, [5, 6, 40, 100])] };
        var target = baseline.Data.Target with { Rows = [Row(22, [null, 8, 41, null])] };
        var donor = baseline.Rows[11] with { ProcurementId = null, Supplier = null, PlannedPurchaseEligible = true };
        var recipient = baseline.Rows[22] with { ProcurementId = null, PlannedPurchaseEligible = true };
        var session = Guid.NewGuid();
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a, SqlServerRateTransfer.NativeRateRow b,
            bool protect = false) => new(baseline.Nonce, baseline.Epoch, new(source, target, protect ? [22] : []), true,
                [a, b], 101, 101, 19, 23);
        SqlServerRateTransfer.OwnedCommand PlanPurchase(SqlServerRateTransfer.OwnedOriginal evidence, bool replace = true) =>
            evidence.PreparePurchaseRates([new(11, 22, [(RateFields.PurchasePrice, 40m)])], replace, Guid.NewGuid(), session);
        var original = Observe(donor, recipient);
        var command = PlanPurchase(original);
        var write = Assert.Single(command.Intent.Changes);
        Assert.Equal("purchase_price", write.Target.Field);
        Assert.Equal(41.00000000000001d, write.Expected.Value);
        Assert.Equal(40d, write.Desired.Value);
        var applied = Assert.Single(command.RequireResult(original, Observe(donor, recipient with { PurchasePrice = 40d })));
        var receipt = new SqlWriteReceipt(command.Intent, [applied]);
        var undo = command.CreateInverse(Guid.NewGuid(), session, new(SqlWriteExecutionState.ConfirmedApplied, receipt));
        Assert.Equal(write.Expected, Assert.Single(undo.Intent.Changes).Desired);
        Assert.Throws<SqlWriteDependencyException>(() => PlanPurchase(original, replace: false));
        Assert.Throws<SqlWriteDependencyException>(() => PlanPurchase(Observe(donor with { PlannedPurchaseEligible = false }, recipient)));
        Assert.Throws<SqlWriteDependencyException>(() => PlanPurchase(Observe(donor, recipient with { ProcurementId = 122 })));
        Assert.Throws<SqlWriteDependencyException>(() => PlanPurchase(Observe(donor, recipient, protect: true)));
        Assert.Throws<SqlWriteDependencyException>(() => PlanPurchase(Observe(donor, recipient with { Formulas = """{"purchase_price":"3+2"}""" })));
        Assert.Throws<SqlWriteDependencyException>(() => undo.RequireCurrent(Observe(donor,
            recipient with { PurchasePrice = 40d, PlannedPurchaseEligible = false })));
    }

    [Fact]
    public void UnsavedPurchasePlanTransfersExactPriceAndFormulaAndKeepsNativeQuantityOutsideUndo()
    {
        var baseline=Example();
        const string formula="{\"purchase_price\":\"40+1\",\"qty\":\"1+0\"}";
        var donor=baseline.Rows[11] with {ProcurementId=null,Supplier=null,PlannedPurchaseEligible=true,
            PurchaseQuantityNative=SqlWriteValue.From(1d)};
        var target=baseline.Rows[22] with {ProcurementId=null,PurchasePrice=41d,Formulas=formula,
            PlannedPurchaseEligible=true,PurchaseQuantityNative=SqlWriteValue.From(1d)};
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a,SqlServerRateTransfer.NativeRateRow b,
            bool mismatchedPreview=false)
        {
            RateRow RowFor(SqlServerRateTransfer.NativeRateRow n,decimal price) =>
                Row((int)n.Id,[null,8,price,null]) with {
                    Formulas=n.Formulas??"",Qty=n.PurchaseQuantityNative?.Value is double q?Money.FromDouble(q):0m
                };
            var source=baseline.Data.Source with{Rows=[RowFor(a,Money.FromDouble(a.PurchasePrice!.Value))]};
            var destination=baseline.Data.Target with{Rows=[RowFor(b,mismatchedPreview?999m:Money.FromDouble(b.PurchasePrice!.Value))]};
            return new(baseline.Nonce,baseline.Epoch,new(source,destination,[]),true,[a,b],101,101);
        }
        var original=Observe(donor,target);
        var session=Guid.NewGuid();
        var command=original.PreparePurchaseRates([new(11,22,[(RateFields.PurchasePrice,40m)])],true,Guid.NewGuid(),session);
        Assert.True(original.HasTargetRateFormula(22,RateFields.PurchasePrice));
        Assert.Equal(new[]{"formula_purchase_price","purchase_price"},command.Intent.Changes.Select(x=>x.Target.Field).Order());
        foreach(long id in new[]{11L,22L})
            Assert.Contains(command.PrepareScope(command.Intent).Requests,
                request=>request.Key == new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Membership));
        Assert.Throws<SqlWriteDependencyException>(()=>Observe(donor,target,true)
            .PreparePurchaseRates([new(11,22,[(RateFields.PurchasePrice,40m)])],true,Guid.NewGuid(),session));
        var bitChanged=target with {PurchaseQuantityNative=SqlWriteValue.From(Math.BitIncrement(1d))};
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Observe(donor,bitChanged)));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Observe(donor,target with{Formulas="{\"purchase_price\":\"41\"}"})));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Observe(donor,target with{UpdatedBy="не сохранено"})));
        var after=target with {PurchasePrice=40d,Formulas="{\"qty\":\"1+0\"}"};
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireResult(original,Observe(donor,after with{PurchaseQuantityNative=bitChanged.PurchaseQuantityNative})));
        var receipt=new SqlWriteReceipt(command.Intent,command.RequireResult(original,Observe(donor,after)));
        Assert.True(command.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{22,after}}));
        Assert.False(command.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{22,after with{Formulas=formula}}}));
        var undo=command.CreateInverse(Guid.NewGuid(),session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        var peer=after with {PurchaseQuantityNative=SqlWriteValue.From(2d),Formulas="{\"qty\":\"2+0\"}"};
        // Undo is a price+logical-formula inverse: an independent peer qty
        // does not become part of it and survives the transaction.
        undo.RequireCurrent(Observe(donor,peer));
        var restored=peer with {PurchasePrice=41d,Formulas="{\"qty\":\"2+0\",\"purchase_price\":\"40+1\"}"};
        var inverse=undo.RequireResult(Observe(donor,peer),Observe(donor,restored));
        Assert.Equal(2,inverse.Length);
    }

    [Fact]
    public void PlannedPurchasesReviewEveryPairAndUseOneAtomicIntent()
    {
        var baseline = Example();
        var source = baseline.Data.Source with { Rows = [Row(11, [5, 6, 40, 100]), Row(12, [null, null, 0, null]) with { Name = "Труба" }] };
        var target = baseline.Data.Target with { Rows = [Row(22, [null, 8, 41, null]), Row(23, [null, null, null, null]) with { Name = "Труба" }] };
        var first = baseline.Rows[11] with { ProcurementId = null, Supplier = null, PlannedPurchaseEligible = true };
        var recipient = baseline.Rows[22] with { ProcurementId = null, PlannedPurchaseEligible = true };
        var second = first with { Id = 12, PurchasePrice = 0d };
        var another = recipient with { Id = 23, PurchasePrice = null };
        var session = Guid.NewGuid();
        var requested = Guid.NewGuid();
        SqlServerRateTransfer.OwnedCommand Prepare(SqlServerRateTransfer.NativeRateRow latest) =>
            new SqlServerRateTransfer.OwnedOriginal(baseline.Nonce, baseline.Epoch, new(source, target, []), true,
                [first, second, recipient, latest], 101, 101).PreparePurchaseRates(
                [new(11, 22, [(RateFields.PurchasePrice, 40m)]), new(12, 23, [(RateFields.PurchasePrice, 0m)])],
                true, requested, session);
        var batch = Prepare(another);
        Assert.Equal(requested, batch.Intent.AtomicGroupId);
        Assert.Equal(new[]{22L, 23L}, batch.Intent.Changes.Select(c=>c.Target.Id));
        Assert.All(batch.Intent.Changes, c=>Assert.Equal("purchase_price", c.Target.Field));
        Assert.Equal(0d, batch.Intent.Changes[1].Desired.Value);
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(another with { PlannedPurchaseEligible = false }));
    }

    [Fact]
    public void MissingOrMismatchedOptInCannotOpenSqlThroughTheGenericOrTypedWriter()
    {
        var command = Plan(Example(), Guid.NewGuid());
        Assert.DoesNotContain(command.Kind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        // Preparing a typed intent is not a connection or grant. Its original
        // runtime nonce remains bound to the exact adapter until SQL admission.
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(command.Kind));
        Assert.Equal(command.FixtureNonce, SqlWriteExecutor.Prepare(command.Intent, command).FixtureNonce);
        Assert.Throws<ArgumentException>(() =>
            SqlWriteProtocolAdmission.RequireFixtureNonce(command.Kind, null!));
        var scope = command.PrepareScope(command.Intent);
        var unregistered = new SqlWritePreparedCommand(command.Intent, command, scope,
            scope.WithExecutorPrefix(command.Intent.OperationId), "22222222222222222222222222222222");
        var refused = Assert.Throws<InvalidOperationException>(() =>
            SqlWriteExecutor.ExecutePrepared("InvalidTestKeyword=NoNetwork", unregistered));
        Assert.Contains("отдельно установленного допуска", refused.Message);
    }

    [Fact]
    public void PreviewAndPrepareRequireTheSameExactPhysicalDonorAndRecipient()
    {
        var original = Example();
        var donor = original.Rows[11];
        var recipient = original.Rows[22];
        Assert.True(original.HasOwnedOrdinaryRatePair(11, 22));
        Assert.False(original.HasOwnedOrdinaryRatePair(22, 11));
        Assert.False(original.HasOwnedOrdinaryRatePair(11, 90));
        // A linked physical stage row retains a foreign lineage in the
        // projection, but the legacy matcher ignores lineage between two KP roots.
        var linked = new TransferData(original.Data.Source,
            original.Data.Target with { Rows = [original.Data.Target.Rows.Single() with { Lineage = 41 }] }, []);
        var automatic = Assert.Single(RateTransfer.MakePreview(linked, [RateFields.Price], overwrite: false));
        Assert.True(automatic.Exact && automatic.HasChanges);
        var linkedRecipient = new SqlServerRateTransfer.OwnedOriginal(original.Nonce, original.Epoch, linked, true,
            [donor, recipient with { StageSource = 41 }], 101, 101);
        Assert.False(linkedRecipient.HasOwnedOrdinaryRatePair(automatic.Source.Id, automatic.Target!.Id));
        Assert.Throws<SqlWriteDependencyException>(() => Plan(linkedRecipient, Guid.NewGuid()));
        foreach (var (source, target, targetObject) in new[]
        {
            (donor with { Parent = 41 }, recipient, 101L),
            (donor, recipient with { Parent = 42 }, 101L),
            (donor with { StageSource = 41 }, recipient, 101L),
            (donor, recipient with { StageSource = 42 }, 101L),
            (donor with { Owner = 2 }, recipient, 101L),
            (donor, recipient with { Owner = 1 }, 101L),
            (donor, recipient, 102L),
        })
        {
            var invalid = new SqlServerRateTransfer.OwnedOriginal(original.Nonce, original.Epoch, original.Data, true,
                [source, target], original.SourceObject, targetObject);
            Assert.False(invalid.HasOwnedOrdinaryRatePair(11, 22));
            Assert.Throws<SqlWriteDependencyException>(() => Plan(invalid, Guid.NewGuid()));
        }
    }

    [Fact]
    public void OrdinaryPairExcludesRestAndArchiveButDoesNotRequireMissingCompany()
    {
        var snapshot = SqlServerRateTransfer.OwnedOrdinaryRateDocumentPredicate(hold: false);
        var locked = SqlServerRateTransfer.OwnedOrdinaryRateDocumentPredicate(hold: true);
        Assert.Contains("c.kind=N'kp'", snapshot);
        Assert.Contains("c.stage_of IS NULL", snapshot);
        Assert.Contains("c.stage_rest=0", snapshot);
        Assert.Contains("o.archived=0", snapshot);
        Assert.Contains("DATALENGTH(c.kind)=DATALENGTH(N'kp')", snapshot);
        Assert.Contains("agreement_migration_links", snapshot);
        Assert.Contains("c.agreement_id IS NULL", snapshot);
        Assert.Contains("gmc_kp_archived:", snapshot);
        Assert.DoesNotContain("company_id", snapshot);
        Assert.DoesNotContain("HOLDLOCK", snapshot);
        Assert.Equal(snapshot.Replace("dbo.meta AS km", "dbo.meta AS km WITH (ROWLOCK,HOLDLOCK,FORCESEEK)")
            .Replace("dbo.agreement_migration_links AS map", "dbo.agreement_migration_links AS map WITH (ROWLOCK,HOLDLOCK,FORCESEEK)"), locked);
    }

    [Fact]
    public void TerminalProofRejectsAnUnrelatedWriteOrTriggerChangingAnyTransferredValue()
    {
        var original = Example();
        var command = Plan(original, Guid.NewGuid());
        var expected = original.Rows[22] with { Price = 100d };
        SqlServerRateTransfer.OwnedOriginal Readback(SqlServerRateTransfer.NativeRateRow source, SqlServerRateTransfer.NativeRateRow target) =>
            new(original.Nonce, original.Epoch, original.Data, true, [source, target], 101, 101, 19, 23);
        var applied = Assert.Single(command.RequireResult(original, Readback(original.Rows[11], expected)));
        Assert.Null(applied.Before.Value);
        Assert.Equal(100d, applied.After.Value);
        var receipt = new SqlWriteReceipt(command.Intent, [applied]);
        Assert.True(command.MatchesTargetReadbackRows(receipt, new Dictionary<long, SqlServerRateTransfer.NativeRateRow> { [22] = expected }));
        Assert.False(command.MatchesTargetReadbackRows(receipt, new Dictionary<long, SqlServerRateTransfer.NativeRateRow> { [22] = expected with { Price = 101d } }));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireResult(original,
            Readback(original.Rows[11], expected with { Formulas = "{}" })));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireResult(original,
            Readback(original.Rows[11] with { WorkCost = 8d }, expected)));
    }

    [Fact]
    public void SingleCustomerPriceCopiesExactlyOneRateIntoExplicitlyConfirmedZero()
    {
        var baseline = Example();
        var target = baseline.Data.Target with { Rows = [Row(22, [null, 8, 41, 0])] };
        var original = new SqlServerRateTransfer.OwnedOriginal(baseline.Nonce, baseline.Epoch,
            new(baseline.Data.Source, target, []), true,
            [baseline.Rows[11], baseline.Rows[22] with { Price = 0d, Formulas = "{ \"qty\": \"2+2\" }" }],
            101, 101);
        var session = Guid.NewGuid();
        Assert.Throws<SqlWriteDependencyException>(() =>
            original.PrepareSingleCustomerPrice(11, 22, false, Guid.NewGuid(), session));
        var command = original.PrepareSingleCustomerPrice(11, 22, true, Guid.NewGuid(), session);
        var write = Assert.Single(command.Intent.Changes);
        Assert.Equal("price", write.Target.Field);
        Assert.Equal(0d, write.Expected.Value);
        Assert.Equal(100d, write.Desired.Value);
        Assert.Equal(22L, write.Target.Id);
        command.RequireCurrent(original);
        var receipt = new SqlWriteReceipt(command.Intent, [new(write.Target, write.Expected, write.Desired)]);
        var inverse = command.CreateInverse(Guid.NewGuid(), session, new(SqlWriteExecutionState.ConfirmedApplied, receipt));
        Assert.Equal(0d, Assert.Single(inverse.Intent.Changes).Desired.Value);

        SqlServerRateTransfer.OwnedOriginal Alter(long donorObject, string formula, double price, bool protectedPrice = false) =>
            new(original.Nonce, original.Epoch,
                new(original.Data.Source, original.Data.Target, protectedPrice ? [22] : []), true,
                [original.Rows[11], original.Rows[22] with { Price = price, Formulas = formula }], donorObject, 101);
        Assert.Throws<SqlWriteDependencyException>(() => Alter(102, "{}", 0d)
            .PrepareSingleCustomerPrice(11, 22, true, Guid.NewGuid(), session));
        Assert.Throws<SqlWriteDependencyException>(() => Alter(101, "{\"price\":null}", 0d)
            .PrepareSingleCustomerPrice(11, 22, true, Guid.NewGuid(), session));
        Assert.Throws<SqlWriteDependencyException>(() => Alter(101, "{}", 0d, protectedPrice: true)
            .PrepareSingleCustomerPrice(11, 22, true, Guid.NewGuid(), session));
        Assert.Throws<SqlWriteDependencyException>(() => Alter(101, "{}", 5d)
            .PrepareSingleCustomerPrice(11, 22, true, Guid.NewGuid(), session));
        Assert.Throws<SqlWriteDependencyException>(() =>
            inverse.RequireCurrent(Alter(101, "{\"price\":\"10*10\"}", 100d)));
    }

    [Fact]
    public void ReplacingOneFilledPriceRequiresConfirmationAndUndoesToExactNativeValue()
    {
        var baseline = Example();
        const double price = 47.25000000000001d;
        var target = baseline.Data.Target with { Rows = [Row(22, [null, 8, 41, 47.25m])] };
        var native = baseline.Rows[22] with { Price = price };
        SqlServerRateTransfer.OwnedOriginal Observed(SqlServerRateTransfer.NativeRateRow source,
            SqlServerRateTransfer.NativeRateRow recipient, bool protectedPrice = false, RateDocument? targetDoc = null) =>
            new(baseline.Nonce, baseline.Epoch, new(baseline.Data.Source, targetDoc ?? target, protectedPrice ? [22] : []),
                true, [source, recipient], baseline.SourceObject, baseline.TargetObject, baseline.SourceCompany, baseline.TargetCompany);
        var original = Observed(baseline.Rows[11], native);
        var session = Guid.NewGuid();
        SqlServerRateTransfer.OwnedCommand Prepare(SqlServerRateTransfer.OwnedOriginal evidence, bool confirmed) =>
            evidence.PrepareSingleCustomerPrice(11, 22, zeroConfirmed: false, Guid.NewGuid(), session, replaceConfirmed: confirmed);
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(original, false));
        // Replacing a filled value never bypasses the separately confirmed zero path.
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Observed(baseline.Rows[11], native with { Price = 0d }), true));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Observed(baseline.Rows[11], native, protectedPrice: true), true));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Observed(baseline.Rows[11],
            native with { Formulas = """{"price":"41+6.25"}""" }), true));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Observed(baseline.Rows[11], native,
            targetDoc: target with { Vat = (true, 20m) }), true));

        var command = Prepare(original, true);
        command.RequireCurrent(original);
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireCurrent(Observed(baseline.Rows[11],
            native with { Price = Math.BitIncrement(price) })));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireCurrent(Observed(
            baseline.Rows[11] with { Price = Math.BitIncrement(100d) }, native)));

        var write = Assert.Single(command.Intent.Changes);
        Assert.Equal("price", write.Target.Field);
        Assert.Equal(22L, write.Target.Id);
        Assert.Equal(price, write.Expected.Value);
        Assert.Equal(100d, write.Desired.Value);
        var after = native with { Price = 100d };
        var applied = command.RequireResult(original, Observed(baseline.Rows[11], after));
        Assert.Throws<SqlWriteDependencyException>(() => command.RequireResult(original,
            Observed(baseline.Rows[11], after with { PurchasePrice = 42d })));
        var receipt = new SqlWriteReceipt(command.Intent, applied);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Guid.NewGuid(),
            new(SqlWriteExecutionState.ConfirmedApplied, receipt)));
        var inverse = command.CreateInverse(Guid.NewGuid(), session, new(SqlWriteExecutionState.ConfirmedApplied, receipt));
        inverse.RequireCurrent(Observed(baseline.Rows[11], after));
        Assert.Equal(price, Assert.Single(inverse.Intent.Changes).Desired.Value);
    }

    [Fact]
    public void WorkRatesAlsoUseTheExistingReviewedSixPlaceProjection()
    {
        var b=Example();
        var donor=b.Rows[11] with { WorkCost=5.123456421d,WorkSell=6.123456789d };
        var source=b.Data.Source with { Rows=[b.Data.Source.Rows.Single() with { Prices=[5.123456m,6.123457m,40m,100m] }] };
        var original=new SqlServerRateTransfer.OwnedOriginal(b.Nonce,b.Epoch,new(source,b.Data.Target,[]),true,
            [donor,b.Rows[22]],b.SourceObject,b.TargetObject,b.SourceCompany,b.TargetCompany);
        var command=original.PrepareSingleWorkRates(11,22,[(RateFields.WorkCost,5.123456m),(RateFields.WorkSell,6.123457m)],
            true,Guid.NewGuid(),Guid.NewGuid());
        command.RequireCurrent(original);
        Assert.Equal(5.123456d,Assert.Single(command.Intent.Changes,c=>c.Target.Field=="work_cost").Desired.Value);
        Assert.Equal(6.123457d,Assert.Single(command.Intent.Changes,c=>c.Target.Field=="work_sell").Desired.Value);
    }

    [Fact]
    public void OneWorkRowCopiesBothReviewedRatesAndRestoresThemAsOneOwnOperation()
    {
        var baseline = Example();
        var original = baseline.Rows[22];
        var donor = baseline.Rows[11];
        var session = Guid.NewGuid();
        var reviewed = new (int, decimal)[] { (RateFields.WorkCost, 5m), (RateFields.WorkSell, 6m) };
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow source, SqlServerRateTransfer.NativeRateRow target) =>
            new(baseline.Nonce, baseline.Epoch, baseline.Data, true, [source, target],
                baseline.SourceObject, baseline.TargetObject, baseline.SourceCompany, baseline.TargetCompany);
        SqlServerRateTransfer.OwnedCommand Plan(SqlServerRateTransfer.OwnedOriginal evidence,
            IReadOnlyList<(int, decimal)> fields, bool replace = true) =>
            evidence.PrepareSingleWorkRates(11, 22, fields, replace, Guid.NewGuid(), session);
        Assert.Throws<SqlWriteDependencyException>(() => Plan(baseline, reviewed.Take(1).ToArray()));
        Assert.Throws<SqlWriteDependencyException>(() => Plan(baseline, reviewed, replace: false));
        Assert.Throws<SqlWriteDependencyException>(() =>
            Plan(Observe(donor with { Parent = 12 }, original), reviewed));

        var command = Plan(baseline, reviewed);
        command.RequireCurrent(baseline);
        Assert.Throws<SqlWriteDependencyException>(() =>
            command.RequireCurrent(Observe(donor with { WorkCost = 9d }, original)));
        Assert.Throws<SqlWriteDependencyException>(() =>
            command.RequireCurrent(Observe(donor, original with { WorkSell = 9d })));
        Assert.Equal(new[] { "work_cost", "work_sell" }, command.Intent.Changes.Select(c => c.Target.Field));
        var after = original with { WorkCost = 5d, WorkSell = 6d };
        var evidence = command.RequireResult(baseline, Observe(donor, after));
        Assert.Throws<SqlWriteDependencyException>(() =>
            command.RequireResult(baseline, Observe(donor, after with { WorkSell = 8d })));
        Assert.Throws<SqlWriteDependencyException>(() =>
            command.RequireResult(baseline, Observe(donor, after with { PurchasePrice = 42d })));
        Assert.Throws<SqlWriteDependencyException>(() =>
            command.RequireResult(baseline, Observe(donor, after with { Formulas = """{"work_price":"2*4"}""" })));
        var receipt = new SqlWriteReceipt(command.Intent, evidence);
        var rows = new Dictionary<long, SqlServerRateTransfer.NativeRateRow> { [22] = after };
        Assert.True(command.MatchesTargetReadbackRows(receipt, rows));
        rows[22] = after with { WorkCost = 9d };
        Assert.False(command.MatchesTargetReadbackRows(receipt, rows));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Guid.NewGuid(), result));
        var undo = command.CreateInverse(Guid.NewGuid(), session, result);
        undo.RequireCurrent(Observe(donor, after));
        Assert.Null(undo.Intent.Changes[0].Desired.Value);
        Assert.Equal(8d, undo.Intent.Changes[1].Desired.Value);
    }

    [Fact]
    public void WorkModeWithoutReplacementFillsOnlyAReviewedBlankAndDoesNotTouchClientPrice()
    {
        var baseline = Example();
        var command = baseline.PrepareSingleWorkRates(11, 22, [(RateFields.WorkCost, 5m)],
            replaceConfirmed: false, Guid.NewGuid(), Guid.NewGuid());
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("work_cost", change.Target.Field);
        Assert.Null(change.Expected.Value);
        Assert.Equal(5d, change.Desired.Value);
    }

    [Fact]
    public void OneExplicitManualPairCopiesOnlyReviewedClientOrWorkFieldsAndRejectsOtherClaims()
    {
        var baseline = Example();
        var original = baseline.Rows[22];
        var donor = baseline.Rows[11];
        var selected = baseline.Data.Target.Rows[0] with { Name = "Клапан переименован" };
        var session = Guid.NewGuid();
        var manual = new KeyValuePair<int, int>(11, 22);
        var client = new (int, decimal)[] { (RateFields.Price, 100m) };
        var work = new (int, decimal)[] { (RateFields.WorkCost, 5m), (RateFields.WorkSell, 6m) };
        SqlServerRateTransfer.OwnedOriginal Observe(RateRow target, bool protectedPrice = false, bool competitor = false)
        {
            var source = competitor ? baseline.Data.Source with { Rows = [baseline.Data.Source.Rows[0], baseline.Data.Source.Rows[0] with
                { Id = 13, Name = target.Name }] } : baseline.Data.Source;
            SqlServerRateTransfer.NativeRateRow[] native = competitor
                ? [donor, original, donor with { Id = 13 }]
                : [donor, original];
            return new(baseline.Nonce, baseline.Epoch, new(source,
                    baseline.Data.Target with { Rows = [target] }, protectedPrice ? [22] : []),
                true, native, baseline.SourceObject, baseline.TargetObject, baseline.SourceCompany, baseline.TargetCompany);
        }
        SqlServerRateTransfer.OwnedCommand Price(SqlServerRateTransfer.OwnedOriginal evidence, KeyValuePair<int, int> choice) =>
            evidence.PrepareSingleCustomerPrice(11, 22, false, Guid.NewGuid(), session, reviewed: client, manualChoice: new Dictionary<int, int> { [choice.Key] = choice.Value });

        var snapshot = Observe(selected);
        Assert.Throws<SqlWriteDependencyException>(() => Plan(snapshot, session));
        Assert.Throws<SqlWriteDependencyException>(() => Price(Observe(selected with { Unit = "м" }), manual));
        Assert.Throws<SqlWriteDependencyException>(() => Price(Observe(selected, protectedPrice: true), manual));
        Assert.Throws<SqlWriteDependencyException>(() => Price(Observe(selected, competitor: true), manual));
        Assert.Throws<SqlWriteDependencyException>(() => Price(snapshot, new(11, 99)));
        var price = Price(snapshot, manual);
        price.RequireCurrent(snapshot);
        Assert.Equal("price", Assert.Single(price.Intent.Changes).Target.Field);
        var smr = snapshot.PrepareSingleWorkRates(11, 22, work, true, Guid.NewGuid(), session, new Dictionary<int, int> { [manual.Key] = manual.Value });
        smr.RequireCurrent(snapshot);
        Assert.Equal(new[] { "work_cost", "work_sell" }, smr.Intent.Changes.Select(c => c.Target.Field));
        Assert.Throws<SqlWriteDependencyException>(() => price.RequireCurrent(Observe(selected with { Unit = "кг" })));
        var write = Assert.Single(price.Intent.Changes);
        var receipt = new SqlWriteReceipt(price.Intent, [new(write.Target, write.Expected, write.Desired)]);
        var undo = price.CreateInverse(Guid.NewGuid(), session, new(SqlWriteExecutionState.ConfirmedApplied, receipt));
        Assert.Null(Assert.Single(undo.Intent.Changes).Desired.Value);
    }

    [Fact]
    public void MultipleManualPairsStayInOneReceiptAndAnUnselectedClaimStillBlocksItsRecipient()
    {
        var b = Example();
        var data = new TransferData(
            b.Data.Source with { Rows = [b.Data.Source.Rows[0], b.Data.Source.Rows[0] with { Id = 12 }] },
            b.Data.Target with { Rows = [b.Data.Target.Rows[0] with { Name = "Новый А" },
                b.Data.Target.Rows[0] with { Id = 23, Name = "Новый Б" }] }, []);
        var original = new SqlServerRateTransfer.OwnedOriginal(b.Nonce, b.Epoch, data, true,
            [b.Rows[11], b.Rows[11] with { Id = 12 }, b.Rows[22], b.Rows[22] with { Id = 23 }], 101, 101);
        var selection = new SqlServerRateTransfer.OwnedOriginal.RateSelection[]
        { new(11, 22, [(RateFields.Price, 100m)]), new(12, 23, [(RateFields.Price, 100m)]) };
        var session = Guid.NewGuid();
        var pairs = new Dictionary<int, int> { [11] = 22, [12] = 23 };
        var command = original.PrepareBatch(selection, false, new HashSet<int>(), false, Guid.NewGuid(), session, pairs);
        Assert.Equal(new long[] { 22, 23 }, command.Intent.Changes.Select(c => c.Target.Id));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)).ToArray());
        var inverse = command.CreateInverse(Guid.NewGuid(), session, new(SqlWriteExecutionState.ConfirmedApplied, receipt));
        Assert.All(inverse.Intent.Changes, change => Assert.Null(change.Desired.Value));

        // Single-row submission must still account for the other manually reviewed donor.
        pairs[12] = 22;
        Assert.Throws<SqlWriteDependencyException>(() => original.PrepareSingleCustomerPrice(11, 22, false,
            Guid.NewGuid(), session, reviewed: selection[0].Reviewed, manualChoice: pairs));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RateBatchRequiresEverySelectedPairAndUndoesEveryFieldFromOneOwnReceipt(bool work)
    {
        var baseline = Example();
        var first = baseline.Rows[22];
        var second = first with { Id = 23, Price = 52d, WorkCost = 30d, WorkSell = null };
        var firstDonor = baseline.Rows[11];
        var secondDonor = firstDonor with { Id = 12, Price = 120d, WorkCost = 15d, WorkSell = 16d };
        var data = new TransferData(
            baseline.Data.Source with { Rows = [baseline.Data.Source.Rows[0], Row(12, [15, 16, 40, 120]) with { Name = "Задвижка" }] },
            baseline.Data.Target with { Rows = [baseline.Data.Target.Rows[0], Row(23, [30, null, 41, 52]) with { Name = "Задвижка" }] },
            []);
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a, SqlServerRateTransfer.NativeRateRow b) =>
            new(baseline.Nonce, baseline.Epoch, data, true, [firstDonor, secondDonor, a, b], 101, 101);
        var original = Observe(first, second);
        var selection = new SqlServerRateTransfer.OwnedOriginal.RateSelection[]
        {
            new(11, 22, work ? [(RateFields.WorkCost, 5m), (RateFields.WorkSell, 6m)] : [(RateFields.Price, 100m)]),
            new(12, 23, work ? [(RateFields.WorkCost, 15m), (RateFields.WorkSell, 16m)] : [(RateFields.Price, 120m)])
        };
        var session = Guid.NewGuid();
        SqlServerRateTransfer.OwnedCommand Prepare(SqlServerRateTransfer.OwnedOriginal.RateSelection[] selected) =>
            original.PrepareBatch(selected, work, new HashSet<int>(), true, Guid.NewGuid(), session, manualChoice: null);
        Assert.Throws<SqlWriteDependencyException>(() => Prepare([selection[0], selection[1] with { RecipientId = 22 }]));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare([selection[0], selection[1] with { Reviewed = [] }]));
        var cmd = Prepare(selection);
        cmd.RequireCurrent(original);
        Assert.Throws<SqlWriteDependencyException>(() => cmd.RequireCurrent(Observe(first, second with { WorkCost = 31d })));
        Assert.Equal(work ? 4 : 2, cmd.Intent.Changes.Count);
        var afterFirst = work ? first with { WorkCost = 5d, WorkSell = 6d } : first with { Price = 100d };
        var afterSecond = work ? second with { WorkCost = 15d, WorkSell = 16d } : second with { Price = 120d };
        Assert.Throws<SqlWriteDependencyException>(() => cmd.RequireResult(original, Observe(afterFirst, second)));
        var confirmation = new SqlWriteReceipt(cmd.Intent, cmd.RequireResult(original, Observe(afterFirst, afterSecond)));
        Assert.False(cmd.MatchesTargetReadbackRows(confirmation, new Dictionary<long, SqlServerRateTransfer.NativeRateRow> { [22] = afterFirst }));
        Assert.True(cmd.MatchesTargetReadbackRows(confirmation, new Dictionary<long, SqlServerRateTransfer.NativeRateRow> { [22] = afterFirst, [23] = afterSecond }));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, confirmation);
        var undo = cmd.CreateInverse(Guid.NewGuid(), session, result);
        undo.RequireCurrent(Observe(afterFirst, afterSecond));
        Assert.Equal(cmd.Intent.Changes.Select(c => c.Expected), undo.Intent.Changes.Select(c => c.Desired));
    }

}
