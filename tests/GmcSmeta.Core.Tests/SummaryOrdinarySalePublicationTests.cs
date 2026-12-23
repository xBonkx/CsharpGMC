using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryOrdinarySalePublicationTests
{
    private const double Q = 3d, P = 2.67500001d;
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static readonly SqlWriteFeedCursor Cursor = new(Guid.NewGuid(), 7, 5, 19);
    private static readonly CostSummaryRow Row = new(7, 3, "Балка", "шт", 3m, "", 0m, 8.02m, 0m, 0m,
        false, false, false, false, null, Money.FromDouble(P), null, null, false, null, false, false)
        { ProcurementIdentityKnown = true };
    private static CostSummaryData Image(CostSummaryRow row) => new([], [row], [], [], 0m)
    {
        Origin = new(12, "server", "db", "tester", false),
        DocumentTotals = new(12, "kp", "kp", 0m, 0m, 0m, 0m, 0m, 0m, 1)
    };

    [Fact]
    public void LateNativePairIsNeverInheritedByEditReceiptOrEqualClone()
    {
        var proof = OrdinarySaleEvidence.Capture(12, 3, 7, false, Q, P)!;
        var data = Image(Row);
        var publication = SqlServerCostSummary.BindOrdinarySalePublication(data, Nonce, Cursor,
            _ => (Q, P, proof))!;
        Assert.Same(proof, publication.For(data, Cursor, Row));
        Assert.Null(publication.For(data, Cursor, Row, pending: true));
        Assert.Null(publication.For(data with { }, Cursor, Row));
        Assert.Null(publication.For(data, Cursor, Row with { }));
        foreach (var version in new long[] {7, 8})
            Assert.Null(publication.For(data, new SqlWriteFeedCursor(Cursor.ProtocolEpoch, version, 5, 19), Row));
        var almost = Math.BitIncrement(P);
        Assert.Equal(Money.FromDouble(P), Money.FromDouble(almost));
        Assert.Null(SqlServerCostSummary.BindOrdinarySalePublication(data, Nonce, Cursor, _ => (Q, almost, proof)));
        Assert.Null(SqlServerCostSummary.BindOrdinarySalePublication(data, Nonce, Cursor,
            _ => (Q, P, OrdinarySaleEvidence.Capture(13, 3, 7, false, Q, P))));
        Assert.Equal(8.02m, Row.MSell); // no new monetary semantics in any view
    }

    [Fact]
    public void MissingOwnerTermsAndNonliteralRowsDoNotAcquireEvidence()
    {
        var data = Image(Row);
        var proof = OrdinarySaleEvidence.Capture(12, 3, 7, false, Q, P)!;
        foreach (var image in new[] { data with { Origin = null }, data with { DocumentTotals = null },
            data with { DocumentTotals = data.DocumentTotals! with { DiscountPercent = 1m } },
            data with { DocumentTotals = data.DocumentTotals! with { VatRate = 20m } }, data with { RoundClientRows = true },
            Image(Row with { NativeProcurementId = 4 }), Image(Row with { ProcurementIdentityKnown = false }),
            Image(Row with { FactPrice = 0m }), Image(Row with { Fact = true }), Image(Row with { Kids = true }),
            Image(Row with { Work = true }), Image(Row with { ComponentCost = 0.01m }), Image(Row with { UPrice = 8m }) })
            Assert.Null(SqlServerCostSummary.BindOrdinarySalePublication(image, Nonce, Cursor, _ => (Q, P, proof)));
        Assert.Null(SqlServerCostSummary.BindOrdinarySalePublication(data, "wrong", Cursor, _ => (Q, P, proof)));
    }

    [Fact]
    public void AreaOrMissingPairIsNeverLiteralAndOwnedBitDoesNotAddAnyQuery()
    {
        var native = new SqlServerCostSummary.NativeRoot(Q, P, null, null, null, true);
        Assert.True(native.TryLiteralSale(out var q, out var p));
        Assert.Equal(Q, q); Assert.Equal(P, p);
        foreach (var bad in new[] {native with { NoArea = false }, native with { Qty = null }, native with { Sale = null }})
            Assert.False(bad.TryLiteralSale(out _, out _));
        var plain = SqlServerCostSummary.OpeningSummaryBatch(false, false);
        Assert.Equal(plain, SqlServerCostSummary.OpeningSummaryBatch(false, false, saleOperands: true));
        foreach (var suppliers in new[] {false, true})
        {
            var original = SqlServerCostSummary.OpeningSummaryBatch(suppliers, true);
            var withFlag = SqlServerCostSummary.OpeningSummaryBatch(suppliers, true, saleOperands: true);
            Assert.DoesNotContain("literal_sale_no_area", original);
            Assert.Contains("p.area_manual IS NULL AND (p.extra_json IS NULL OR", withFlag);
            Assert.Contains("AS literal_sale_no_area", withFlag);
            Assert.Equal(original.Split(';').Length, withFlag.Split(';').Length);
            Assert.Equal(original.Split("SELECT").Length, withFlag.Split("SELECT").Length);
        }
    }
}
