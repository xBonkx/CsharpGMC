using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogRootInsertTests
{
    private static (SqlRootPositionInsertCommand.Original Section, SqlCatalogRootPick Pick) Sample(
        double? purchase, bool protectedId = true)
    {
        var owner = new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var zero = SqlWriteValue.From(0d);
        return (new(owner,3,"System","Estimate",zero,zero,zero,RequiresProtectedIdentity:protectedId),
            new(owner,91,"sample","Sample","pcs",11,SqlWriteValue.From(Math.BitIncrement(8d)),SqlWriteValue.From(purchase)));
    }

    [Fact]
    public void ExistingPickerChecksTheExactDisplayedOfferBeforePreparingItsOneWrite()
    {
        var navigation = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerWorkspaceNavigation.cs");
        Assert.Contains("latest.price,latest.purchase_price,", navigation);
        Assert.Contains(",latest.id ", navigation);
        var window = AppResourceSource.ReadSource("WorkspaceQueryWindows.cs");
        Assert.Contains("includeEstimateOffer: _pickOneForEstimate", window);
        Assert.Contains("entry.EstimateOffer is null", window);
        var route = AppResourceSource.ReadSource("EstimateView.ScopedCatalogInsert.cs");
        var compare = route.IndexOf("choice.Item.MatchesEstimateOffer(pick)", StringComparison.Ordinal);
        var capture = route.IndexOf("await SqlRootPositionInsertCommand.CaptureCatalogPickAsync(", StringComparison.Ordinal);
        Assert.True(capture >= 0 && compare > capture);
        Assert.True(compare < route.IndexOf("await Task.Run(", StringComparison.Ordinal));
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission", route);
    }

    [Fact]
    public void DisplayedOfferDistinguishesTheExactDonorMissingPurchaseAndNativeRate()
    {
        var (_, pick) = Sample(null);
        var shown = new SqlServerWorkspaceNavigation.CatalogEntry(pick.CatalogId, pick.Name, pick.Unit, 8m, 0m, 1)
        {
            EstimateOffer = (pick.DonorId, pick.Price, pick.PurchasePrice)
        };

        Assert.True(shown.MatchesEstimateOffer(pick));
        Assert.False(shown.MatchesEstimateOffer(pick with { DonorId = 12 }));
        Assert.False(shown.MatchesEstimateOffer(pick with { CatalogId = 92 }));
        Assert.False(shown.MatchesEstimateOffer(pick with { Unit = "PCS" }));
        Assert.False(shown.MatchesEstimateOffer(pick with { Price = SqlWriteValue.From(8d) }));
        Assert.False(shown.MatchesEstimateOffer(pick with { PurchasePrice = SqlWriteValue.From(0d) }));
        Assert.Equal("—", shown.PurchaseText);
        var zero = shown with { EstimateOffer = (pick.DonorId, pick.Price, SqlWriteValue.From(0d)) };
        Assert.False(zero.MatchesEstimateOffer(pick));
        Assert.NotEqual(shown, zero);
        Assert.NotEqual(shown.PurchaseText, zero.PurchaseText);
        var browsing = shown with { EstimateOffer = null };
        Assert.False(browsing.MatchesEstimateOffer(pick));
        Assert.Equal(zero.PurchaseText, browsing.PurchaseText);
    }

    [Fact]
    public void OnlyTheInsertPickerAddsExactDonorAndDoesNotCoalescePurchase()
    {
        var old = SqlServerWorkspaceNavigation.CatalogPageSql([], true);
        Assert.DoesNotContain("latest.id", old);
        Assert.Contains("COALESCE(latest.purchase_price,0)", old);
        var picked = SqlServerWorkspaceNavigation.CatalogPageSql([], true, includeEstimateOffer: true);
        Assert.Contains("latest.id FROM catalog_page", picked);
        Assert.Contains("latest.price,latest.purchase_price,", picked);
        Assert.Contains("SELECT TOP (1) p.id,p.price,p.purchase_price", picked);
        Assert.Contains("p.price>0 ORDER BY p.id DESC", picked);
        Assert.DoesNotContain("COALESCE(latest.purchase_price,0)", picked);
    }

    [Fact]
    public void CompanyKpCatalogInsertionBindsNativeDonorAndPreservesNullVersusZero()
    {
        var (section,pick) = Sample(null);
        var nonce = Guid.NewGuid().ToString("N");
        var op = Guid.NewGuid();
        var session = Guid.NewGuid();
        var command = SqlRootPositionInsertCommand.CreateOwnedCatalogRoot(nonce,section,pick,2.25m,op,session);
        Assert.True(command.IsCatalogInsert);
        Assert.Equal(SqlRootPositionInsertCommand.FixtureKind,command.Intent.Kind);
        Assert.Contains(command.Intent.Expectations,e=>e.Target == new SqlWriteTarget(SqlWriteEntity.CatalogItem,91,"catalog_insert_donor") &&
            e.Expected.MatchesNative(11L));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field == "catalog_insert_quantity" && e.Expected.MatchesNative(2.25d));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field == "catalog_insert_price" && e.Expected.MatchesNative(Math.BitIncrement(8d)));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field == "catalog_insert_purchase_price" && e.Expected.Value is null);
        Assert.NotEmpty(SqlWriteExecutor.Prepare(command.Intent,command).DomainScope.Requests);
        var zero = SqlRootPositionInsertCommand.CreateOwnedCatalogRoot(nonce,section,pick with { PurchasePrice = SqlWriteValue.From(0d) },
            2.25m,op,session);
        Assert.NotEqual(command.Intent.RequestFingerprint,zero.Intent.RequestFingerprint);
        var blank = SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,section,op,session);
        Assert.False(blank.IsCatalogInsert);
        Assert.DoesNotContain(blank.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.CatalogItem);
        Assert.Throws<InvalidOperationException>(()=>command.Apply(null!,null!,command.Intent));
    }

    [Fact]
    public void CatalogInverseRetainsExactCreatedIdentityAndNeverDeletesAFormerDonor()
    {
        var (section,pick) = Sample(0d);
        var nonce=Guid.NewGuid().ToString("N");
        var session=Guid.NewGuid();
        var add=SqlRootPositionInsertCommand.CreateOwnedCatalogRoot(nonce,section,pick,1m,Guid.NewGuid(),session);
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand command,byte[]? generated) =>
            new(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                { GeneratedIdentity=generated });
        var result=Confirm(add,SqlWriteGeneratedIds.Encode(add.Intent,nonce,[42]));
        Assert.Throws<InvalidDataException>(()=>add.CreateUndo(session,result,Guid.NewGuid(),11));
        var undo=add.CreateUndo(session,result,Guid.NewGuid(),42);
        Assert.True(undo.IsCatalogInsert && undo.RemovesRoot);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="root_history_position" && e.Expected.MatchesNative(42L));
        var redo=undo.CreateRedo(session,Confirm(undo,null),Guid.NewGuid());
        Assert.True(redo.IsCatalogInsert && !redo.RemovesRoot);
        Assert.Equal(add.Intent.Expectations.Where(x=>x.Target.Entity==SqlWriteEntity.CatalogItem).ToArray(),
            redo.Intent.Expectations.Where(x=>x.Target.Entity==SqlWriteEntity.CatalogItem).ToArray());
    }

    [Fact]
    public void CatalogRequiresProtectedSlotExactUnsignedDestinationAndLegitimateSource()
    {
        var (section,pick)=Sample(null);
        void Refuse(SqlRootPositionInsertCommand.Original candidate,SqlCatalogRootPick item,decimal qty=1m,long? after=null) =>
            Assert.Throws<SqlWriteDependencyException>(()=>SqlRootPositionInsertCommand.CreateOwnedCatalogRoot(
                Guid.NewGuid().ToString("N"),candidate,item,qty,Guid.NewGuid(),Guid.NewGuid(),after));
        Refuse(section with { RequiresProtectedIdentity=false },pick);
        Refuse(section with { Identity=section.Identity with { Locked=true } },pick);
        Refuse(section with { Identity=section.Identity with { CompanyId=12 } },pick);
        Refuse(section,pick with { DonorId=null });
        Refuse(section,pick with { PurchasePrice=SqlWriteValue.From(-1d) });
        Refuse(section,pick,0m);
        Refuse(section,pick,after:42);
    }

    [Fact]
    public void PostimageProvesCatalogQuantityNativePricesOwnFormulaAndDependentAbsence()
    {
        var sql=SqlRootPositionInsertCommand.CatalogPositionMatchesSql;
        foreach (var witness in new[] {"p.catalog_item_id=@catalog","CONVERT(binary(8),p.qty)",
            "CONVERT(binary(8),p.price)","p.purchase_price IS NULL AND @purchase IS NULL",
            "DATALENGTH(p.formulas)=0","dbo.procurement","dbo.act_lines","dbo.movements","dbo.shipment_lines"})
            Assert.Contains(witness,sql);
        Assert.DoesNotContain("p.catalog_item_id IS NULL",sql);
    }
}
