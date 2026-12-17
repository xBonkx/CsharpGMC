using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SupplierWorkbookProjectionTests
{
    private static readonly ProcurementRequestPlanner.SupplierWorkbookOptions Options = new("А", true, true, true, true);

    private static SqlServerProcurement.BuyRow Row(long id, string supplier = "А") => new(id, $"Система {id}",
        "Решётка", "шт.", 2m, 300m, "none", "Ожидает", "#fff", "#000", supplier,
        "", "", "", 12m, null, "", "Примечание", false, 0m, 0m, false, false, [], SystemId: id * 3,
        SystemOrder: id, PositionOrder: id)
    {
        ProcurementId = id + 50,
        RequestValues = new(SqlWriteValue.From(2d), SqlWriteValue.From(0d), SqlWriteValue.From(0d),
            supplier == "А" ? 9 : 10, SqlWriteValue.From(12d)),
    };

    private static ProcurementRequestPlanner.ReportSnapshot Report(params SqlServerProcurement.BuyRow[] rows) =>
        new(new("Объект", "Адрес", "Договор", "Компания"), rows, ProcurementRequestPlanner.ChildPositionIds(rows),
            "28", new Dictionary<long, string>(), "")
        { ExportOwner = new(101, 55, 10, ProcurementRequestPlanner.ReportKind.Supplier, DateTime.Today) };

    [Fact]
    public void IndependentChangeKeepsMergedWorkbookButNativeSourceOrExactMembershipDriftDoesNot()
    {
        var a = Row(1);
        var b = Row(2);
        var other = Row(3, "Б");
        var start = Report(a, b, other);
        var current = Report(a, b, other with { Name = "Другая строка" });
        Assert.Single(ProcurementRequestPlanner.CreateRows(start.Rows, start.Children, "А", onlyNew: true, merge: true));
        Assert.True(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, current, Options, default));
        Assert.True(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, current, Options with { Merge = false }, default));
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(b, a, other), Options, default));
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, Row(20), other), Options, default));
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, b with { ParentPositionId = 1 }, other), Options, default));
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, b with { Status = "ordered" }, other), Options, default));
        Assert.True(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, b with { Status = "ordered" }, other), Options with { OnlyNew = false }, default));
        var rawQuantityChanged = b with { RequestValues = b.RequestValues! with { Qty = SqlWriteValue.From(Math.BitIncrement(2d)) } };
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, rawQuantityChanged, other), Options, default));
        var reassignedSameName = b with { RequestValues = b.RequestValues! with { SupplierId = 109 } };
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, reassignedSameName, other), Options, default));
        var costChanged = b with { CostPrice = 13m, RequestValues = b.RequestValues! with { Cost = SqlWriteValue.From(13d) } };
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, costChanged, other), Options, default));
        Assert.True(ProcurementRequestPlanner.SameSupplierWorkbookInputs(start, Report(a, costChanged, other), Options with { WithPrices = false }, default));
    }

    [Fact]
    public void FinalProofPinsHeaderAndOwnerAndOnlyDependsOnDefaultNumberWhenKept()
    {
        var report = Report(Row(1), Row(2));
        var next = report with { Number = "29" };
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(report, next, Options, default));
        Assert.True(ProcurementRequestPlanner.SameSupplierWorkbookInputs(report, next, Options with { UseSuggestedNumber = false }, default));
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(report,
            report with { Document = report.Document with { Address = "Другой адрес" } }, Options, default));
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(report,
            report with { Document = report.Document with { CompanyHeader = "Другой подписант" } }, Options, default));
        Assert.False(ProcurementRequestPlanner.SameSupplierWorkbookInputs(report,
            report with { ExportOwner = report.ExportOwner! with { ObjectId = 56 } }, Options, default));
        var epoch = Guid.NewGuid();
        var start = new SqlWriteFeedCursor(epoch, 10, 5, 6);
        var final = new SqlWriteFeedCursor(epoch, 11, 5, 6);
        var later = new SqlWriteFeedCursor(epoch, 12, 5, 6);
        var kinds = new HashSet<string> { "fixture32_note" };
        var read = report with { ReadCursor = final, ReadKinds = kinds };
        Assert.True(ProcurementRequestPlanner.SupplierWorkbookOwnerCurrent(read, 55, start));
        Assert.False(ProcurementRequestPlanner.SupplierWorkbookOwnerCurrent(read, 56, start));
        Assert.False(ProcurementRequestPlanner.SupplierWorkbookOwnerCurrent(read, 55, later));
        var peer = new SqlWriteFeedPage(final,
            [new(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 11, [new(SqlWriteEntity.Contract, 99, "name")])]);
        Assert.Same(final, SqlKpExportProjection.Confirm(start, kinds, peer, 9, kinds,
            () => ProcurementRequestPlanner.SameSupplierWorkbookInputs(report, Report(Row(1), Row(2)), Options, default)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(start, kinds, peer, 11, kinds,
            () => throw new InvalidOperationException("Просроченная история не доказывает текущую заявку.")));
    }
}
