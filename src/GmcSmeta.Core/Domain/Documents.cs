namespace GmcSmeta.Core.Domain;

public sealed record ObjectProperties(string Name, string Customer = "", string Address = "",
    string Folder = "", string Note = "", string Form = "")
{
    public ObjectProperties Normalize()
    {
        var result = this with { Name = Name.Trim(), Customer = Customer.Trim(), Address = Address.Trim(), Folder = Folder.Trim() };
        if (result.Name.Length == 0) throw new ArgumentException("Укажите название.");
        return result;
    }
}
public sealed record ObjectTag(string Key, string Caption);

public sealed record CompanyInfo(long Id, string Name, decimal VatRate);

public sealed record ContractInfo(long Id, long ObjectId, string Kind, string Number, string Date,
    string Name, long? CompanyId, long? BaseContractId, double VatRate, string Note, string Form,
    bool Locked, long? StageOf, string SmrMode, double SmrPercent, double SmrAmount,
    double TransportAmount, string M2Mode, double PnrAmount, double? TransportCost,
    string TransportNote, string KsSitePart)
{
    public string Title => Documents.ContractTitleText(Kind, Number, Date, Name);
}

/// <summary>Поля диалога «Свойства документа» — как ContractDialog в Python.</summary>
public sealed record ContractProperties(string Kind = "kp", string Number = "", string Date = "",
    string Name = "", long? CompanyId = null, long? BaseContractId = null, decimal? VatRate = null,
    string Note = "", string Form = "")
{
    public long? AgreementId { get; init; }
    public string? AnnexNumber { get; init; }
    public ContractProperties Normalize()
    {
        var kind = Kind is "main" or "dop" ? Kind : "kp";
        return this with
        {
            Kind = kind,
            Number = Number.Trim(),
            Date = Date.Trim(),
            Name = Name.Trim(),
            Note = Note ?? "",
            BaseContractId = kind == "dop" ? BaseContractId : null,
        };
    }
}
