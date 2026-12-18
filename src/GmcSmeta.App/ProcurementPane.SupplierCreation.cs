using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private static void RecoverUnsentSupplierName(System.Windows.Window? owner, string? name)
    {
        if (owner is { IsLoaded: true } && name is not null)
            ShowBuyRecoveryText(owner, "Назначение поставщика не отправлено. Скопируйте введённое имя и сверьте текущий выбор.\n\n" + name);
    }

    private bool SubmitScopedBuySupplierName(SqlProcurementFieldOriginal[] originals, string name,
        SqlServerProcurement.ScopedBuySnapshot basis, bool inline)
    {
        // A display-equivalent duplicate must still be selected by physical ID.
        var clean = name.Trim();
        if (basis.Suppliers is { } directory && directory.Any(s =>
                string.Equals(s.Name.Trim(), clean, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Имя неоднозначно. Выберите поставщика по номеру в справочнике.");
        var command = SqlMaterialSupplierCreateCommand.AssignProcurementByName(_scopedBuyNonce!, originals,
            name, Guid.NewGuid(), _scopedBuySession);
        var input = $"Договор ID {basis.ContractId} · Позиции: {string.Join(", ", originals.Select(o => o.PositionId))}\nПоставщик: {name}";
        var accepted = SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis,
            inline: inline, reviewedEdit: true, recoveryInput: input);
        if (!accepted && System.Windows.Window.GetWindow(this) is { } owner)
            ShowBuyRecoveryText(owner, "Назначение поставщика не отправлено. Скопируйте введённое имя.\n\n" + input);
        return accepted;
    }
}
