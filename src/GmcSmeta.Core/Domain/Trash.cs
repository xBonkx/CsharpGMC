namespace GmcSmeta.Core.Domain;

/// <summary>Общая политика срока хранения записей корзины.</summary>
public static partial class Trash
{
    public const int Days = 30;

    /// <summary>Дата, когда запись корзины будет удалена (trash.days_left).</summary>
    public static DateTime ExpiresAt(DateTime deletedAt) => deletedAt.AddDays(Days);
}
