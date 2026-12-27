using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class StandaloneKpDiscountTests
{
    private static SqlContractDiscountCommand.Original Basis()
    {
        var totals = new ContractTotals(7, "kp", "", 20m, 900m, 100m, 1000m, 1000m,
            Money.VatIncluded(1000m, 20m), 3);
        return new(Guid.NewGuid(), 7, 13, 0, "", null, 0d, [], "original finance")
        {
            Money = new(100d, 0d, null),
            Standalone = new(new(null, "КП-1", null, ""), totals)
        };
    }

    private static SqlContractDiscountCommand.Original After(SqlContractDiscountCommand.Original basis) =>
        basis with { Rate = 12.5d, Standalone = basis.Standalone! with
        { Totals = basis.Standalone.Totals with { Total = 875m, Vat = Money.VatIncluded(875m, 20m),
            DiscountAmount = 125m, DiscountPercent = 12.5m } } };

    private static SqlContractDiscountCommand Create(SqlContractDiscountCommand.Original basis, decimal value) =>
        SqlContractDiscountCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), basis, value,
            Guid.NewGuid(), Guid.NewGuid());

    [Theory]
    [InlineData("12.345678901")]
    [InlineData("0")]
    public void ExactPreparedStandalonePayableUsesThePersistedRoundingRule(string rateText)
    {
        var rate=decimal.Parse(rateText,System.Globalization.CultureInfo.InvariantCulture);
        var basis=After(Basis());
        const decimal net=1234.57m;
        var oldPayable=DiscountPolicy.Payable(net,12.5m);
        var before=basis.Standalone!.Totals with {Materials=net-100m,Net=net,Total=oldPayable,
            Vat=Money.VatIncluded(oldPayable,20m),DiscountAmount=DiscountPolicy.Amount(net,12.5m)};
        basis=basis with {Standalone=basis.Standalone with {Totals=before}};
        var command=Create(basis,rate);
        var payable=DiscountPolicy.Payable(before.Net,rate);
        var expected=before with {Total=payable,Vat=Money.VatIncluded(payable,before.VatRate),
            DiscountAmount=DiscountPolicy.Amount(before.Net,rate),DiscountPercent=rate};
        Assert.Equal(expected,command.PreviewStandaloneTotals(before));
        var persisted=basis with {Rate=(double)rate,Standalone=basis.Standalone with {Totals=expected}};
        SqlContractDiscountCommand.RequireStandalonePersisted(basis,rate,persisted);
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequireStandalonePersisted(basis,rate,
            persisted with {Standalone=persisted.Standalone! with {Totals=expected with {Total=expected.Total+.01m}}}));
        Assert.Null(command.PreviewStandaloneTotals(before with {Net=before.Net+1m}));
        Assert.True(command.Intent.Changes.Single().Desired.MatchesNative((double)rate));
        var receipt=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var inverse=command.CreateStandaloneInverse(command.Intent.ClientSessionId,receipt,persisted,Guid.NewGuid());
        Assert.Equal(before,inverse.PreviewStandaloneTotals(expected));
    }

    [Fact]
    public void StandaloneUsesTheSameWriterWithOneExactTargetWithoutDummyAgreement()
    {
        var basis = Basis();
        var command = Create(basis, 12.5m);
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Contract, 7, "discount_percent"), change.Target);
        Assert.Equal(SqlWriteValue.From(0d), change.Expected);
        Assert.Equal(SqlWriteValue.From(12.5d), change.Desired);
        var scope = command.PrepareScope(command.Intent).Requests;
        Assert.DoesNotContain(scope, request => request.Key.Resource.Contains("/Agreement/"));
        Assert.Contains(scope, request => request.Key == new SqlWriteScopeKey(SqlWriteEntity.Contract, 7,
            SqlWriteScopeRole.Membership));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { AgreementId = 111 }, 12.5m));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { BaseId = 11 }, 12.5m));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { Acts = [new(10, true, false, -1, 0d)] }, 12.5m));
    }

    [Fact]
    public void LastReadProvesZeroAndDiscountedTotalWithoutChangingNativeMoneyOrOwner()
    {
        var basis = Basis();
        var after = After(basis);
        SqlContractDiscountCommand.RequireStandalonePersisted(basis, 12.5m, after);
        SqlContractDiscountCommand.RequireStandalonePersisted(after, 0m, basis);
        SqlContractDiscountCommand.RequireStandalonePersisted(basis, 0m, basis); // no-op proof
        Assert.Throws<InvalidDataException>(() => SqlContractDiscountCommand.RequireStandalonePersisted(
            basis, 12.5m, after with { Money = after.Money with { Pnr = 0d } }));
        Assert.Throws<InvalidDataException>(() => SqlContractDiscountCommand.RequireStandalonePersisted(
            basis, 12.5m, after with { ObjectId = 17 }));
        Assert.Throws<InvalidDataException>(() => SqlContractDiscountCommand.RequireStandalonePersisted(
            basis, 12.5m, after with { Acts = [new(10, true, false, -1, 0d)] }));
        Assert.Throws<InvalidDataException>(() => SqlContractDiscountCommand.RequireStandalonePersisted(
            basis, 12.5m, after with { Standalone = after.Standalone! with
            { Totals = after.Standalone.Totals with { Total = 875.01m } } }));
    }

    [Fact]
    public void OwnReceiptAcceptsALaterPriceEditButNotAChangedOwnerOrRate()
    {
        var basis = Basis();
        var command = Create(basis, 12.5m);
        var after = After(basis);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(change =>
            new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.True(command.MatchesReadback(after with { Standalone = after.Standalone! with
            { Totals = after.Standalone.Totals with { Materials = 910m } } }, receipt));
        Assert.False(command.MatchesReadback(after with { Rate = 12.4d }, receipt));
        Assert.False(command.MatchesReadback(after with { Standalone = after.Standalone! with
            { Owner = after.Standalone.Owner with { AnnexNumber = "" } } }, receipt));
    }

    [Fact]
    public void UndoAndRedoUseOnlyTheOwnRateAndPreservePeerAmounts()
    {
        var before = Basis();
        var forward = Create(before, 12.5m);
        var receipt = Confirmed(forward);
        var after = After(before);
        var peerTotals = after.Standalone!.Totals with
        { Materials = 1100m, Net = 1200m, Total = 1050m, DiscountAmount = 150m };
        after = after with { Standalone = after.Standalone with { Totals = peerTotals } };
        var session = forward.Intent.ClientSessionId;
        var undo = forward.CreateStandaloneInverse(session, receipt, after, Guid.NewGuid());
        var reverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal(SqlWriteValue.From(12.5d), reverse.Expected);
        Assert.Equal(SqlWriteValue.From(0d), reverse.Desired);
        var undone = after with { Rate = 0d, Standalone = after.Standalone! with
        { Totals = peerTotals with { Total = 1200m, DiscountPercent = 0m, DiscountAmount = 0m } } };
        var redo = undo.CreateStandaloneInverse(session, Confirmed(undo), undone, Guid.NewGuid());
        Assert.Equal(SqlWriteValue.From(12.5d), Assert.Single(redo.Intent.Changes).Desired);
        Assert.Throws<SqlWriteDependencyException>(() => forward.CreateStandaloneInverse(Guid.NewGuid(), receipt, after, Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => forward.CreateStandaloneInverse(session, receipt,
            after with { Rate = 10d }, Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => forward.CreateStandaloneInverse(session, receipt,
            after with { Standalone = null, AgreementId = 7 }, Guid.NewGuid()));
        var noOp = Create(before, 0m);
        Assert.False(noOp.CanReverseStandalone(noOp.Intent.ClientSessionId, Confirmed(noOp), before));

        static SqlWriteExecutionResult Confirmed(SqlContractDiscountCommand command) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new(command.Intent,
                command.Intent.Changes.Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"num_manual":true,"basis":true,"round_rows":true}""")]
    public void Registered_ordinary_company_form_uses_exact_tag_and_same_discount_writer(string rules)
    {
        var before = Basis();
        var owner = before.Standalone!.Owner with { CompanyId = 29, Form = "customer" };
        var policy = SqlContractDiscountCommand.RequireStandaloneForm(owner, 5, "customer", rules, "Тест КП");
        Assert.Equal(new SqlContractDiscountCommand.StandaloneFormPolicy(5, "customer", rules, "Тест КП"), policy);
        before = before with { Standalone = before.Standalone with
        { Owner = owner, Totals = before.Standalone.Totals with { Form = owner.Form }, FormPolicy = policy } };
        var command = Create(before, 12.5m);
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("discount_percent", change.Target.Field);
        var after = After(before);
        SqlContractDiscountCommand.RequireStandalonePersisted(before, 12.5m, after);

        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        Assert.True(command.MatchesReadback(after, receipt));
        var undo = command.CreateStandaloneInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), after, Guid.NewGuid());
        Assert.Equal(0d, Assert.Single(undo.Intent.Changes).Desired.Value);

        foreach (var changed in new[]
        {
            policy! with { TagId = 6 },
            policy! with { Rules = "{\"basis\":false}" },
            policy! with { ObjectName = "Другой объект" }
        })
        {
            var replaced = after with { Standalone = after.Standalone! with { FormPolicy = changed } };
            Assert.False(command.MatchesReadback(replaced, receipt));
            Assert.Throws<InvalidDataException>(() =>
                SqlContractDiscountCommand.RequireStandalonePersisted(before, 12.5m, replaced));
        }
        Assert.Throws<SqlWriteDependencyException>(() => Create(before with
            { Standalone = before.Standalone! with { FormPolicy = null } }, 12.5m));
    }

    [Theory]
    [InlineData("""{"vat_top":true}""")]
    [InlineData("""{"ks_dns":true}""")]
    [InlineData("""{"ds_per_act":true}""")]
    [InlineData("""{"unknown":true}""")]
    [InlineData("""{"basis":true,"basis":false}""")]
    [InlineData("""{"basis":1}""")]
    [InlineData("""{"round_rows":true""")]
    public void Unreviewed_customer_tag_remains_read_only(string rules)
    {
        var owner = new SqlContractDiscountCommand.StandaloneOwner(18, "КП-1", "", "customer");
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlContractDiscountCommand.RequireStandaloneForm(owner, 5, "customer", rules, "Тест КП"));
    }

    [Fact]
    public void Customer_form_rejects_missing_case_only_and_unowned_tags_and_pins_exact_tag_during_commit()
    {
        var owner = new SqlContractDiscountCommand.StandaloneOwner(18, "КП-1", "", "customer");
        foreach (var (company, tagId, key, name) in new (long?, long?, string?, string)[]
        { (null, 5, "customer", "Тест КП"), (18, null, null, "Тест КП"), (18, 5, "Customer", "Тест КП"),
          (18, 5, "customer ", "Тест КП"), (18, 5, "customer", "Днепровский") })
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlContractDiscountCommand.RequireStandaloneForm(owner with { CompanyId = company }, tagId, key, "{}", name));
        var writeSql = SqlContractDiscountCommand.StandaloneKpSql(write: true);
        Assert.Contains("LEFT JOIN dbo.tags t WITH(HOLDLOCK)", writeSql);
        Assert.Contains("JOIN dbo.objects o WITH(HOLDLOCK)", writeSql);
        Assert.DoesNotContain("WITH(HOLDLOCK)", SqlContractDiscountCommand.StandaloneKpSql(write: false));
    }

    [Fact]
    public void OrdinaryKpJoinsTheMenuSnapshotPathButDoesNotAdmitPartialOwners()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string App(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        Assert.Contains("Discount_Click(DiscountOwnerCurrent)", App("EstimateView.DocumentActions.cs"));
        Assert.Contains("totalOnly:scoped", App("EstimateView.Cells.cs"));
        var scoped = App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("metadata.Kind == \"kp\" ? document.Totals : null", scoped);
        Assert.Contains("(original.Standalone is not null) == _isKp", scoped);
        Assert.Contains("standalone.Totals == estimate.Totals", scoped);
        Assert.Contains("discount.CreateStandaloneInverse(_scopedSession, previous.Result, basis", scoped);
        Assert.Contains("prepared.Adapter is SqlContractDiscountCommand { IsStandaloneKp: true }", scoped);
        var sql = SqlContractDiscountCommand.StandaloneKpSql(write: true);
        foreach (var gate in new[] { "c.locked=0", "o.archived=0", "c.stage_rest=0", "c.stage_of IS NULL",
            "c.agreement_id IS NULL", "c.base_contract_id IS NULL", "d.base_contract_id=c.id", "d.stage_of=c.id",
            "a.contract_id=c.id", "agreement_migration_links", "WITH(UPDLOCK,HOLDLOCK)" })
            Assert.Contains(gate, sql);
        Assert.DoesNotContain("meta.rev", sql);
    }
}
