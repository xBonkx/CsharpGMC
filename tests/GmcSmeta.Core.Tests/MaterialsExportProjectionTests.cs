using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsExportProjectionTests
{
    private static MaterialsExportSnapshot Report()
    {
        var root = new CostMaterialsPosition(1, 7, null, "Решётка", "шт.", 2m, 123m,
            40m, null, "Поставщик A", "#FFF1A8", "Пометка", false) { NativeProcurementId = 51 };
        var component = root with { Id = 2, ParentId = 1, Qty = .5m, Price = 0, Plan = 12m, NativeProcurementId = null };
        var sameNamed = root with { Id = 3, SystemId = 8, Supplier = "Поставщик Б", NativeProcurementId = 52 };
        return new(new([(7, "Система", false, null), (8, "Подсистема", true, 7)],
            [root, component, sameNamed], 12m, null, false),
            new(10, 20, "Объект", "dop", "2", "01.12.2026", "Приложение", null, false, 9, 3, 5, ""));
    }

    [Fact]
    public void CompletePeerWindowRereadsExactWorkbookInputsAndKeepsCursorWithoutTransportOrWriteLocks()
    {
        var epoch = Guid.NewGuid();
        var shown = new SqlWriteFeedCursor(epoch, 15, 5, 6);
        var final = new SqlWriteFeedCursor(epoch, 16, 5, 6);
        var newer = new SqlWriteFeedCursor(epoch, 17, 5, 6);
        var window = new SqlWriteFeedPage(final,
            [new(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 16, [new(SqlWriteEntity.Contract, 99, "name")])]);
        var kinds = new HashSet<string> { "fixture32_note" };
        var expected = Report();
        var other = Report();
        var sameInputs = other with { Data = other.Data with
            { Locked = true, TransportAmount = 99999m, TransportCost = 33m, TransportNoteJson = "другой транспорт" } };
        Assert.Same(final, SqlKpExportProjection.Confirm(shown, kinds, window, 14, kinds,
            () => expected.SameWorkbookInputs(sameInputs, default)));
        Assert.False(final.IsCompletedContinuationOf(newer));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(shown, kinds, window, 16, kinds,
            () => throw new InvalidOperationException("Expired evidence must not authorize a reread.")));
        Assert.Same(shown, SqlKpExportProjection.Confirm(shown, kinds, new(shown, []), 14, kinds,
            () => throw new InvalidOperationException("Unchanged evidence does not require the report batch.")));
    }

    [Fact]
    public void SourceMembershipGroupingOrderAndUnroundedInputsCannotChangeBehindRenderedRows()
    {
        var report = Report();
        var first = report.Data.Positions[0];
        var component = report.Data.Positions[1];
        var sameNamed = report.Data.Positions[2];
        bool Same(params CostMaterialsPosition[] rows) =>
            report.SameWorkbookInputs(report with { Data = report.Data with { Positions = rows } }, default);
        Assert.False(Same(first, component, sameNamed with { Name = "Новая строка" }));
        Assert.False(Same(first, component, sameNamed with { Supplier = "Поставщик В" }));
        Assert.False(Same(first, component, sameNamed with { CostNote = "Другая пометка" }));
        Assert.False(Same(first, component, sameNamed with { CostColor = "#E8F0FE" }));
        Assert.False(Same(first, component, sameNamed with { NativeProcurementId = null }));
        Assert.False(Same(first with { Fact = 0m }, component, sameNamed));
        Assert.False(Same(first with { Price = 123.0000001m }, component, sameNamed));
        Assert.False(Same(first with { IsAreaSummary = true }, component, sameNamed));
        Assert.False(Same(first, component with { ParentId = sameNamed.Id }, sameNamed));
        Assert.False(Same(first, component, sameNamed with { SystemId = 7 }));
        Assert.False(Same(sameNamed, component, first));
        Assert.False(Same(first, sameNamed));
        Assert.False(report.SameWorkbookInputs(report with { Data = report.Data with
            { Systems = [(7, "Система", false, null), (8, "Подсистема", false, null)] } }, default));
    }

    [Fact]
    public void DocumentReparentArchiveOrTitleChangesRejectAnIdenticalMaterialTable()
    {
        var report = Report();
        bool Same(MaterialsExportOwner owner) => report.SameWorkbookInputs(report with { Owner = owner }, default);
        Assert.False(Same(report.Owner with { ObjectId = 21 }));
        Assert.False(Same(report.Owner with { ObjectName = "Другой объект" }));
        Assert.False(Same(report.Owner with { StageOf = 8 }));
        Assert.False(Same(report.Owner with { AgreementId = null }));
        Assert.False(Same(report.Owner with { BaseContractId = 4 }));
        Assert.False(Same(report.Owner with { Number = "3" }));
        Assert.False(Same(report.Owner with { Date = "02.12.2026" }));
        Assert.False(Same(report.Owner with { KpArchivedOn = "помечено" }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => report.SameWorkbookInputs(Report(), cancellation.Token));
    }

    [Fact]
    public void ReportOwnerRidesTheExistingLastResultNotAnotherDatabaseCall()
    {
        var statements = SqlServerCostSummary.MaterialsReadBatchSql.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, statements.Length);
        Assert.DoesNotContain("c.object_id", statements[2]);
        var report = SqlServerCostSummary.MaterialsExportArticlesReadSql;
        Assert.Contains("c.id,c.object_id,o.name,c.kind,c.number,c.[date],c.name", report);
        Assert.Contains("c.stage_of,c.stage_rest,c.base_contract_id,c.company_id,c.agreement_id", report);
        Assert.Contains("JOIN dbo.objects o ON o.id=c.object_id", report);
        Assert.Contains("LEFT JOIN dbo.tags t ON t.[key]=c.form WHERE c.id=@id;",report);
        Assert.DoesNotContain("meta.rev", report);
    }
}
