namespace GmcSmeta.Core.Domain;

/// <summary>Presentation only. Search may reveal section ancestors, but
/// never overrides the user's component folds. Area summaries can be
/// individually expanded even after collapse all.</summary>
public static class EstimateNestedVisibility
{
    public static bool ShowComponents(bool isAreaSummary, bool expandedArea,
        bool collapseOrdinary) => isAreaSummary ? expandedArea : !collapseOrdinary;
}
