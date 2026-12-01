namespace GmcSmeta.Core.Domain;

/// <summary>
/// Pure, SQL-independent safety rules for edits to a stage document.
/// The DB caller must load this state under its serializable write transaction.
/// A stage_sum is a signed contractual target, not an editable estimate amount.
/// </summary>
public static class StageMutationPolicy
{
    public enum Operation { Quantity, Rename, Target, Delete }

    public sealed record State(
        long? StageOf, bool IsRest, bool StageLocked,
        decimal? SignedTarget, bool ParentLocked,
        string ParentKind, long? ParentStageOf);

    public static string? Denial(long fullId, State stage, Operation operation)
    {
        if (fullId <= 0 || stage.StageOf != fullId ||
            stage.ParentStageOf is not null ||
            !string.Equals(stage.ParentKind, "kp", StringComparison.OrdinalIgnoreCase))
            return "Этап не принадлежит выбранному полному КП.";
        if (stage.ParentLocked)
            return "Полное КП заблокировано: распределение этапов нельзя изменять.";
        if (stage.IsRest)
            return "Документ «Остаток» рассчитывается автоматически и не редактируется.";
        if (stage.StageLocked)
            return "Подписанный или заблокированный этап нельзя изменять.";
        if (stage.SignedTarget is not null)
            return "Для этапа указана сумма подписанного договора. Изменения возможны только через согласованное переоформление.";
        return null;
    }

    public static string ComposeName(string parentName, string text)
    {
        var parent = parentName.Trim();
        text = text.Trim();
        return parent.Length > 0 && text.Length > 0
            ? $"{parent} — {text}" : text.Length > 0 ? text : "Этап";
    }

    public static string EditableName(string parentName, string stageName)
    {
        var parent = parentName.Trim();
        var prefix = parent + " — ";
        return parent.Length > 0 && stageName.StartsWith(prefix, StringComparison.Ordinal)
            ? stageName[prefix.Length..] : stageName;
    }

    // Presentation only: never guess a prefix by splitting on a dash.
    public static string DisplayName(DocRow document, DocRow? parent)
    {
        if (!document.IsStage) return document.Name;
        if (document.StageRest) return "Остаток";
        if (parent is null || parent.Id != document.StageOf || parent.ObjectId != document.ObjectId)
            return document.Name;
        return EditableName(parent.Name, document.Name);
    }

    public static string DisplayTitle(DocRow document, DocRow? parent) =>
        document.IsStage
            ? Documents.ContractTitleText(document.Kind, document.Number, document.Date, DisplayName(document, parent))
            : document.Title;

    public static bool ChangesQuantity(decimal oldQuantity, decimal newQuantity) =>
        Math.Abs(oldQuantity - newQuantity) > 0.000001m;
}
