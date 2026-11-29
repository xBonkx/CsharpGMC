namespace GmcSmeta.Core.Domain;

/// <summary>
/// Общая идентификация пользователя для журнала изменений.
/// </summary>
public static partial class ChangeLog
{
    /// <summary>Имя пользователя для истории: учётная запись Windows.</summary>
    public static string CurrentUser
    {
        get
        {
            var name = Environment.UserName;
            return string.IsNullOrWhiteSpace(name) ? "?" : name;
        }
    }
}
