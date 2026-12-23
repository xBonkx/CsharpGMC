using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private IReadOnlyList<KsActSheetProjection.SectionDisplay> ProjectActSections(SqlServerActs.ActSheetData sheet) =>
        ProjectActSections(sheet, _details, _isPosSmr, _roundRows);

    private static IReadOnlyList<KsActSheetProjection.SectionDisplay> ProjectActSections(
        SqlServerActs.ActSheetData sheet, SqlServerActs.ActDetails? details, bool positional, bool roundRows) =>
        ProjectActSections(sheet, details, positional, roundRows, out _, default);

    private static IReadOnlyList<KsActSheetProjection.SectionDisplay> ProjectActSections(
        SqlServerActs.ActSheetData sheet, SqlServerActs.ActDetails? details, bool positional, bool roundRows,
        out KsActSheetProjection.SectionRows positionsBySystem, CancellationToken token)
    {
        var manual = KsActSheetProjection.ManualSectionAmounts(sheet, details, positional, roundRows, token);
        return KsActSheetProjection.Sections(sheet, manual, positional, roundRows, out positionsBySystem, token);
    }

    private static string SectionAmountText(KsActSheetProjection.SectionDisplay section) =>
        section.Unallocated || section.Amount != 0m ? Money.Format(section.Amount) : "";
}
