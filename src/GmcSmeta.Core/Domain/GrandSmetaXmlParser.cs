using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Loss-preserving reader for the confirmed GrandSmeta XML export.
/// This reader extracts source data only: it deliberately does not evaluate
/// Grand formulas, apply indices, calculate current rates or mutate a database.
/// </summary>
public static class GrandSmetaXmlParser
{
    private const int MaxInputBytes = 16 * 1024 * 1024;
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly string[] CalculationSectionNames =
    [
        "RegionalK", "TerZoneK", "WinterCatalog", "CommonWinterK", "FRSN_Info",
        "CommonNK", "CommonPK", "MtsnNPZpm", "Numbering", "ReportOptions"
    ];

    static GrandSmetaXmlParser() =>
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static GrandSmetaXmlEstimate ParseFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Не указан XML-файл ГРАНД-Сметы.", nameof(path));

        using var stream = File.OpenRead(path);
        return Parse(stream, Path.GetFileName(path));
    }

    /// <summary>
    /// Reads a bounded copy of the input so the source hash is calculated from
    /// exactly the bytes that are parsed. The caller retains ownership of stream.
    /// </summary>
    public static GrandSmetaXmlEstimate Parse(Stream source, string sourceName = "")
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead)
            throw new ArgumentException("Поток XML недоступен для чтения.", nameof(source));

        var bytes = ReadBounded(source);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        using var input = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxInputBytes,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            CloseInput = false
        });

        var document = XDocument.Load(reader, LoadOptions.None);
        var root = document.Root;
        if (root is null || !NameIs(root, "Document"))
            throw new InvalidDataException("Файл не является XML-документом ГРАНД-Сметы: корневой элемент Document не найден.");

        var chaptersElement = Child(root, "Chapters");
        var chapters = chaptersElement?.Elements()
            .Where(e => NameIs(e, "Chapter"))
            .Select(ReadChapter)
            .ToArray() ?? Array.Empty<GrandSmetaXmlChapter>();

        if (chapters.Length == 0 || chapters.Sum(c => c.Positions.Count) == 0)
            throw new InvalidDataException("В XML ГРАНД-Сметы не найдены главы с позициями.");

        var indexes = Child(Child(root, "Indexes"), "IndexesPos")?
            .Elements()
            .Where(e => NameIs(e, "Index"))
            .Select(ReadIndex)
            .ToArray() ?? Array.Empty<GrandSmetaXmlIndex>();

        var commonIndexElement = Child(Child(root, "Indexes"), "CommonIndexB20");
        var commonIndex = commonIndexElement is null ? null : ReadCommonIndex(commonIndexElement);

        return new GrandSmetaXmlEstimate(
            Generator: Attribute(root, "Generator"),
            ProgramVersion: Attribute(root, "ProgramVersion"),
            DocumentType: Attribute(root, "DocumentType"),
            SourceName: sourceName ?? "",
            SourceSha256: hash,
            DocumentAttributes: ReadAttributes(root),
            Properties: ReadAttributes(Child(root, "Properties")),
            DocumentDates: ReadAttributes(Child(root, "DocDates")),
            RegionInfo: ReadAttributes(Child(root, "RegionInfo")),
            Parameters: ReadAttributes(Child(root, "Parameters")),
            ParameterSections: ReadElements(Child(root, "Parameters")?.Elements()),
            IndexSettings: ReadAttributes(Child(root, "Indexes")),
            CalculationSections: ReadCalculationSections(root),
            Indexes: indexes,
            CommonIndex: commonIndex,
            AdditionalCharges: ReadAdditionalCharges(Child(root, "AddZatrats")),
            Chapters: chapters);
    }

    private static byte[] ReadBounded(Stream source)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaxInputBytes)
                throw new InvalidDataException($"XML ГРАНД-Сметы превышает допустимый размер {MaxInputBytes / 1024 / 1024} МБ.");
            output.Write(buffer, 0, read);
        }

        if (output.Length == 0)
            throw new InvalidDataException("XML-файл пуст.");

        return output.ToArray();
    }

    private static GrandSmetaXmlChapter ReadChapter(XElement element)
    {
        var positions = element.Elements()
            .Where(e => NameIs(e, "Position"))
            .Select(ReadPosition)
            .ToArray();

        return new GrandSmetaXmlChapter(
            Caption: Attribute(element, "Caption"),
            SystemId: Attribute(element, "SysID"),
            Attributes: ReadAttributes(element),
            Positions: positions);
    }

    private static GrandSmetaXmlPosition ReadPosition(XElement element)
    {
        var quantity = Child(element, "Quantity");
        var priceBase = Child(element, "PriceBase");
        var resources = Child(element, "Resources");
        var works = Child(element, "WorksList");

        return new GrandSmetaXmlPosition(
            Number: Attribute(element, "Number"),
            Code: Attribute(element, "Code"),
            Caption: Attribute(element, "Caption"),
            Unit: Attribute(element, "Units"),
            SystemId: Attribute(element, "SysID"),
            PriceLevel: Attribute(element, "PriceLevel"),
            IndexCode: Attribute(element, "IndexCode"),
            SourceQuantityExpression: Attribute(element, "Quantity"),
            QuantityFormula: Attribute(quantity, "Fx"),
            QuantityResult: DecimalAttribute(quantity, "Result"),
            QuantityPrecision: IntegerAttribute(quantity, "Precision"),
            UnitCoefficient: DecimalAttribute(quantity, "KUnit"),
            BasePriceComponents: ReadScalarAttributes(priceBase),
            BasePriceExpressions: ReadElements(priceBase?.Elements().Where(e => NameIs(e, "Fx"))),
            Resources: ReadElements(resources?.Elements()),
            Works: ReadElements(works?.Elements()),
            SourceChildren: ReadElements(element.Elements()),
            Attributes: ReadAttributes(element));
    }

    private static GrandSmetaXmlIndex ReadIndex(XElement element) =>
        new(
            Code: Attribute(element, "Code"),
            Caption: Attribute(element, "Caption"),
            Components: ReadScalarAttributes(element),
            Attributes: ReadAttributes(element));

    private static GrandSmetaXmlCommonIndex ReadCommonIndex(XElement element)
    {
        var raw = Attribute(element, "Formula");
        return new(
            Caption: Attribute(element, "Caption"),
            Formula: Scalar(raw),
            Attributes: ReadAttributes(element));
    }

    private static IReadOnlyList<GrandSmetaXmlElement> ReadCalculationSections(XElement root) =>
        root.Elements()
            .Where(e => CalculationSectionNames.Contains(e.Name.LocalName, StringComparer.Ordinal))
            .Select(ReadElement)
            .ToArray();

    private static IReadOnlyList<GrandSmetaXmlAdditionalCharge> ReadAdditionalCharges(XElement? element)
    {
        if (element is null)
            return Array.Empty<GrandSmetaXmlAdditionalCharge>();

        var result = new List<GrandSmetaXmlAdditionalCharge>();
        foreach (var chapter in element.Elements().Where(e => NameIs(e, "AddZatrGlava")))
        {
            var chapterNumber = Attribute(chapter, "Glava");
            foreach (var charge in chapter.Elements().Where(e => NameIs(e, "AddZatr")))
                result.Add(new GrandSmetaXmlAdditionalCharge(chapterNumber, ReadElement(charge)));
        }

        return result;
    }

    private static IReadOnlyList<GrandSmetaXmlElement> ReadElements(IEnumerable<XElement>? elements) =>
        elements?.Select(ReadElement).ToArray() ?? Array.Empty<GrandSmetaXmlElement>();

    private static GrandSmetaXmlElement ReadElement(XElement element) =>
        new(element.Name.LocalName, ReadAttributes(element), ReadScalarAttributes(element), ReadElements(element.Elements()));

    private static IReadOnlyDictionary<string, GrandSmetaXmlScalar> ReadScalarAttributes(XElement? element)
    {
        if (element is null)
            return new Dictionary<string, GrandSmetaXmlScalar>(StringComparer.Ordinal);

        return element.Attributes().ToDictionary(
            a => a.Name.LocalName,
            a => Scalar(a.Value),
            StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, string> ReadAttributes(XElement? element)
    {
        if (element is null)
            return new Dictionary<string, string>(StringComparer.Ordinal);

        return element.Attributes().ToDictionary(
            a => a.Name.LocalName,
            a => a.Value,
            StringComparer.Ordinal);
    }

    private static decimal? DecimalAttribute(XElement? element, string name) =>
        TryDecimal(Attribute(element, name));

    private static int? IntegerAttribute(XElement? element, string name)
    {
        var raw = Attribute(element, name);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string Attribute(XElement? element, string name) =>
        element?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";

    private static XElement? Child(XElement? element, string name) =>
        element?.Elements().FirstOrDefault(e => NameIs(e, name));

    private static bool NameIs(XElement element, string name) =>
        string.Equals(element.Name.LocalName, name, StringComparison.Ordinal);

    internal static GrandSmetaXmlScalar Scalar(string raw) => new(raw, TryDecimal(raw));

    private static decimal? TryDecimal(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var value = raw.Trim()
            .Replace("\u00A0", "", StringComparison.Ordinal)
            .Replace("\u202F", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal);

        // Formula strings and mixed comma/dot values remain raw-only. Do not
        // guess whether punctuation represents a decimal or grouping separator.
        if (value.Contains(',') && value.Contains('.'))
            return null;

        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (decimal.TryParse(value, styles, Russian, out var commaValue))
            return commaValue;
        if (decimal.TryParse(value, styles, CultureInfo.InvariantCulture, out var dotValue))
            return dotValue;
        return null;
    }
}

public sealed record GrandSmetaXmlEstimate(
    string Generator,
    string ProgramVersion,
    string DocumentType,
    string SourceName,
    string SourceSha256,
    IReadOnlyDictionary<string, string> DocumentAttributes,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyDictionary<string, string> DocumentDates,
    IReadOnlyDictionary<string, string> RegionInfo,
    IReadOnlyDictionary<string, string> Parameters,
    IReadOnlyList<GrandSmetaXmlElement> ParameterSections,
    IReadOnlyDictionary<string, string> IndexSettings,
    IReadOnlyList<GrandSmetaXmlElement> CalculationSections,
    IReadOnlyList<GrandSmetaXmlIndex> Indexes,
    GrandSmetaXmlCommonIndex? CommonIndex,
    IReadOnlyList<GrandSmetaXmlAdditionalCharge> AdditionalCharges,
    IReadOnlyList<GrandSmetaXmlChapter> Chapters)
{
    public int PositionCount => Chapters.Sum(chapter => chapter.Positions.Count);
}

public sealed record GrandSmetaXmlChapter(
    string Caption,
    string SystemId,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<GrandSmetaXmlPosition> Positions);

public sealed record GrandSmetaXmlPosition(
    string Number,
    string Code,
    string Caption,
    string Unit,
    string SystemId,
    string PriceLevel,
    string IndexCode,
    string SourceQuantityExpression,
    string QuantityFormula,
    decimal? QuantityResult,
    int? QuantityPrecision,
    decimal? UnitCoefficient,
    IReadOnlyDictionary<string, GrandSmetaXmlScalar> BasePriceComponents,
    IReadOnlyList<GrandSmetaXmlElement> BasePriceExpressions,
    IReadOnlyList<GrandSmetaXmlElement> Resources,
    IReadOnlyList<GrandSmetaXmlElement> Works,
    IReadOnlyList<GrandSmetaXmlElement> SourceChildren,
    IReadOnlyDictionary<string, string> Attributes);

public sealed record GrandSmetaXmlIndex(
    string Code,
    string Caption,
    IReadOnlyDictionary<string, GrandSmetaXmlScalar> Components,
    IReadOnlyDictionary<string, string> Attributes);

public sealed record GrandSmetaXmlCommonIndex(
    string Caption,
    GrandSmetaXmlScalar Formula,
    IReadOnlyDictionary<string, string> Attributes);

public sealed record GrandSmetaXmlAdditionalCharge(
    string Chapter,
    GrandSmetaXmlElement Charge);

public sealed record GrandSmetaXmlElement(
    string Name,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyDictionary<string, GrandSmetaXmlScalar> ScalarAttributes,
    IReadOnlyList<GrandSmetaXmlElement> Children);

public sealed record GrandSmetaXmlScalar(
    string Raw,
    decimal? DecimalValue);
