using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// WPF rich-text (XAML) -> Unicode PDF / safe HTML, with an HTML fallback for legacy imports.
/// Native WPF font/style semantics are used instead of flattening to a plain text field.
/// </summary>
public static class LettersPdf
{
    public static FlowDocument ReadBody(string body)
    {
        if(!body.StartsWith("xaml:",StringComparison.Ordinal))return ReadPlainBody(body);
        var document=new FlowDocument();
        var bytes=Convert.FromBase64String(body[5..]);
        using var memory=new MemoryStream(bytes);
        new TextRange(document.ContentStart,document.ContentEnd).Load(memory,DataFormats.Xaml);
        return document;
    }

    // Shared plain-text/legacy HTML projection, never invokes a XAML loader.
    internal static FlowDocument ReadPlainBody(string body)
    {
        var document=new FlowDocument();
        foreach(var line in ImportedBodyText(body).Replace("\r","").Split('\n'))
            document.Blocks.Add(new Paragraph(new Run(line)){Margin=new Thickness(0,2,0,5)});
        return document;
    }

    private static string ImportedBodyText(string body)
    {
        // Python writes Qt HTML. Keep text only; do not activate markup or links.
        var value = Regex.Replace(body ?? "", @"(?i)<br\s*/?>|</p\s*>|</li\s*>", "\n", RegexOptions.NonBacktracking);
        return WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]+>", "", RegexOptions.NonBacktracking));
    }

    internal static FlowDocument PlainBody(string text)
    {
        var document = new FlowDocument();
        document.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0, 2, 0, 5) });
        return document;
    }

    // Display saved SQL text without loading external resources or instantiating stored XAML.
    internal static string SnapshotBodyText(string body)
    {
        if (!body.StartsWith("xaml:", StringComparison.Ordinal)) return ImportedBodyText(body);
        const string unreadable="Текст не поддерживается; оригинал сохранён.";
        if(body.Length>1_000_000)return unreadable;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(body[5..]));
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
                { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 1_000_000 });
            var text = new StringBuilder();
            int nodes=0;
            while (reader.Read())
            {
                if(reader.Depth>48 || ++nodes>40_000)return unreadable;
                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace)
                    text.Append(reader.Value);
                else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Run")
                    text.Append(reader.GetAttribute("Text"));
                else if ((reader.NodeType == XmlNodeType.Element && reader.LocalName == "LineBreak") ||
                    (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "Paragraph")) text.AppendLine();
                if(text.Length>1_000_000)return unreadable;
            }
            return text.ToString();
        }
        catch(Exception ex) when(ex is FormatException or XmlException or ArgumentException)
        {
            // The card remains readable and the opaque native Body stays
            // untouched, even if its old Base64/XML cannot be displayed.
            return unreadable;
        }
    }

    public static string SaveBody(FlowDocument body)
    {
        using var stream = new MemoryStream();
        new TextRange(body.ContentStart, body.ContentEnd).Save(stream, DataFormats.Xaml);
        return "xaml:" + Convert.ToBase64String(stream.ToArray());
    }

    public static string BodyText(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        var doc = ReadBody(body);
        return new TextRange(doc.ContentStart, doc.ContentEnd).Text.Trim();
    }

    private static string Esc(string? text) => WebUtility.HtmlEncode(text ?? "").Replace("\n", "<br/>");

    private static string HtmlInline(InlineCollection inlines)
    {
        var sb = new StringBuilder();
        foreach (Inline item in inlines)
        {
            switch (item)
            {
                case Run run:
                    var value = Esc(run.Text);
                    if (run.FontWeight == FontWeights.Bold) value = "<b>" + value + "</b>";
                    if (run.FontStyle == FontStyles.Italic) value = "<i>" + value + "</i>";
                    if (run.TextDecorations?.Count > 0) value = "<u>" + value + "</u>";
                    sb.Append(value);
                    break;
                case LineBreak: sb.Append("<br/>"); break;
                case Bold bold: sb.Append("<b>").Append(HtmlInline(bold.Inlines)).Append("</b>"); break;
                case Italic italic: sb.Append("<i>").Append(HtmlInline(italic.Inlines)).Append("</i>"); break;
                case Underline underline: sb.Append("<u>").Append(HtmlInline(underline.Inlines)).Append("</u>"); break;
                case Span span: sb.Append(HtmlInline(span.Inlines)); break;
            }
        }
        return sb.ToString();
    }

    private static void HtmlBlocks(BlockCollection blocks, StringBuilder sb)
    {
        foreach (Block block in blocks)
        {
            switch (block)
            {
                case Paragraph p:
                    var align = p.TextAlignment switch
                    {
                        TextAlignment.Right => "right", TextAlignment.Center => "center",
                        TextAlignment.Justify => "justify", _ => "left"
                    };
                    sb.Append("<p style=\"text-align:").Append(align).Append("\">")
                        .Append(HtmlInline(p.Inlines)).Append("</p>");
                    break;
                case List l:
                    var ordered = l.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin;
                    sb.Append(ordered ? "<ol>" : "<ul>");
                    foreach (ListItem li in l.ListItems)
                    {
                        sb.Append("<li>");
                        HtmlBlocks(li.Blocks, sb);
                        sb.Append("</li>");
                    }
                    sb.Append(ordered ? "</ol>" : "</ul>");
                    break;
                case Section s: HtmlBlocks(s.Blocks, sb); break;
            }
        }
    }

    public static string Html(LetterDocument d)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><style>")
            .Append("body{font-family:'Times New Roman',serif;font-size:12pt;color:#111;margin:20mm 15mm 18mm 22mm}")
            .Append("p{margin:7pt 0}li{margin:5pt 0}</style></head><body>")
            .Append("<p align=\"center\"><b>").Append(Esc(d.Sender)).Append("</b></p><hr/>")
            .Append("<p align=\"right\">").Append(Esc(d.Recipient)).Append("</p>")
            .Append("<p>").Append(Esc(d.Date)).Append("<br/>Исх. ").Append(Esc(d.Number)).Append("</p>")
            .Append("<p><b>").Append(Esc(d.Subject)).Append("</b></p>")
            .Append("<p align=\"center\">").Append(Esc(d.Greeting)).Append("</p>");
        HtmlBlocks(ReadBody(d.Body).Blocks, sb);
        var included = d.Files.Where(x => x.Kind == "Приложение" && x.Included).ToArray();
        if (included.Length > 0)
        {
            sb.Append("<p><b>Приложения:</b></p><ol>");
            foreach (var file in included)
                sb.Append("<li>").Append(Esc(file.Title)).Append(" — ").Append(file.Pages).Append(" л.</li>");
            sb.Append("</ol>");
        }
        sb.Append("<p>").Append(Esc(d.Signer)).Append("</p></body></html>");
        return sb.ToString();
    }

    public static void ImagePage(string input, string output)
    {
        using var pdf = new PdfDocument();
        var page = pdf.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        using var gfx = XGraphics.FromPdfPage(page);
        using var image = XImage.FromFile(input);
        var width = (double)page.Width - 85;
        var height = (double)page.Height - 102;
        var ratio = Math.Min(width / image.PixelWidth, height / image.PixelHeight);
        gfx.DrawImage(image, ((double)page.Width - image.PixelWidth * ratio) / 2, 51,
            image.PixelWidth * ratio, image.PixelHeight * ratio);
        SavePdf(pdf,output);
    }

    public static void Merge(IEnumerable<string> paths, string output)
    {
        using var result = new PdfDocument();
        foreach (var path in paths)
        {
            using var input = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            if (input.PageCount == 0) throw new InvalidDataException("PDF не содержит страниц: " + path);
            for (var i = 0; i < input.PageCount; i++) result.AddPage(input.Pages[i]);
        }
        SavePdf(result,output);
    }

    private static void SavePdf(PdfDocument book,string output)
    {
        if (GmcSmeta.Core.Isolation.IsolatedProfile.Active)
            GmcSmeta.Core.ExportFilePublication.Write(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(output),stream=>book.Save(stream,false));
        else book.Save(output);
    }

    public static void Render(LetterDocument letter, string output, Func<LetterAttachment, string> locate)
    {
        if (letter.UseScan)
        {
            var scans = letter.Files.Where(f => f.Kind == "Скан письма").ToArray();
            if (scans.Length == 0) throw new InvalidOperationException("Добавьте сканы письма.");
            var files = scans.Select(locate).ToArray();
            if (files.Length == 1 && Path.GetExtension(files[0]).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                if (GmcSmeta.Core.Isolation.IsolatedProfile.Active)
                    GmcSmeta.Core.ExportFilePublication.Write(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(output), stream =>
                    {
                        using var source = File.OpenRead(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(files[0]));
                        source.CopyTo(stream);
                    });
                else File.Copy(files[0], output, true);
                return;
            }
            var conversionDir = Path.Combine(Path.GetTempPath(), "gmc-letter-" + Guid.NewGuid().ToString("N"));
            GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(conversionDir);
            try
            {
                for (var i = 0; i < files.Length; i++)
                {
                    if (Path.GetExtension(files[i]).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
                    var path = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(conversionDir, i + ".pdf"));
                    ImagePage(files[i], path);
                    files[i] = path;
                }
                Merge(files, output);
                return;
            }
            finally { GmcSmeta.Core.Isolation.IsolatedArchivePaths.DeleteProfileTree(conversionDir); }
        }
        RenderText(letter,output,ReadBody(letter.Body));
    }

    // Preview only a textual draft decoded by the existing safe WPF reader.
    // Do not open originals, load arbitrary XAML or create a release/archive entry.
    internal static string CreateScopedTextPreview(LetterDocument letter)
    {
        if(letter.UseScan || letter.Sent is not null || letter.Releases.Count!=0 || letter.Status!="Черновик")
            throw new InvalidOperationException("Предпросмотр доступен только для текстового черновика.");
        FlowDocument body;
        if(!letter.Body.StartsWith("xaml:",StringComparison.Ordinal))body=ReadPlainBody(letter.Body);
        else if(ScopedLetterRichBody.TryDecode(letter.Body,out var safe) && safe is not null)body=safe;
        else throw new InvalidOperationException("Формат текста не поддерживается безопасным предпросмотром.");
        return CreateScopedPreview(path=>RenderText(letter,path,body));
    }

    internal static string CreateScopedScanPreview(LetterDocument letter,string root,
        IReadOnlyDictionary<Guid,LettersArchive.VerifiedAttachment> verified)
    {
        if(!letter.UseScan || letter.Sent is not null || letter.Releases.Count!=0 || letter.Status!="Черновик")
            throw new InvalidOperationException("Предпросмотр скана доступен только для черновика.");
        var scans=letter.Files.Where(f=>f.Kind=="Скан письма").ToArray();
        if(scans.Length==0 || verified.Count!=scans.Length || scans.Any(f=>!verified.ContainsKey(f.Id) || !LettersArchive.IsCanonicalOpenAttachment(f)))
            throw new InvalidDataException("Не подтверждены все оригиналы скана письма.");
        return CreateScopedPreview(output=>
        {
            if(scans.Length==1 && Path.GetExtension(scans[0].Path)==".pdf")
            {
                // Same one-PDF preview as Render: retain every original byte.
                using var destination=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                verified[scans[0].Id].CopyCurrentTo(root,scans[0],destination);
            }
            else
            {
                // Existing converter/merge receives only these private, exact
                // copies from held original handles (physical order preserved).
                var copies=new Dictionary<Guid,string>();
                try
                {
                    foreach(var scan in scans)
                    {
                        var copy=GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(Path.GetDirectoryName(output)!,scan.Id.ToString("N")+Path.GetExtension(scan.Path)));
                        using var destination=new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                        copies.Add(scan.Id,copy);
                        verified[scan.Id].CopyCurrentTo(root,scan,destination);
                    }
                    Render(letter,output,file=>copies[file.Id]);
                }
                finally {foreach(var copy in copies.Values)File.Delete(copy);}
            }
            using var pdf=PdfReader.Open(output,PdfDocumentOpenMode.Import);
            if(pdf.PageCount!=scans.Sum(s=>s.Pages))throw new InvalidDataException("Число страниц скана не совпало с сохранённым оригиналом.");
        });
    }

    private static string CreateScopedPreview(Action<string> render)
    {
        var folder=GmcSmeta.Core.Isolation.IsolatedArchivePaths.CreateTemporaryDirectory("gmc-letter-preview-");
        var path=GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(folder,"preview.pdf"));
        try {render(path);return path;}
        catch {DiscardScopedTextPreview(path);throw;}
    }

    internal static void DiscardScopedTextPreview(string path)
    {
        // Only a private path created by CreateScopedTextPreview; never remove
        // an archive tree or a file held by another operation/viewer.
        try
        {
            var full=GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.GetFullPath(path));
            var folder=Path.GetDirectoryName(full)!;
            var temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if(Path.GetFileName(full)!="preview.pdf" || !Path.GetFileName(folder).StartsWith("gmc-letter-preview-",StringComparison.Ordinal) ||
                !string.Equals(Path.GetDirectoryName(folder),temp,StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(folder) && (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0 ||
                File.Exists(full) && (File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)return;
            if(File.Exists(full))File.Delete(full);
            if(Directory.Exists(folder))Directory.Delete(folder);
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(InvalidOperationException) { }
    }

    private static void RenderText(LetterDocument letter,string output,FlowDocument body)
    {
        using var book = new PdfDocument();
        book.Info.Title = letter.Subject;
        book.Info.Author = "ГМЦ-Смета";
        using (var canvas = new Canvas(book))
        {
            var company = (letter.Sender ?? "").Replace("\r", "").Split('\n');
            if (company.Length > 0)
            {
                canvas.Paragraph(company[0], true, TextAlignment.Center, 14);
                foreach (var part in company.Skip(1)) canvas.Paragraph(part, false, TextAlignment.Center, 9);
                canvas.Line();
            }
            canvas.Paragraph(letter.Recipient, false, TextAlignment.Right);
            canvas.Gap(7);
            canvas.Paragraph(letter.Date + "\nИсх. " + letter.Number);
            canvas.Paragraph(letter.Subject, true);
            if (!string.IsNullOrWhiteSpace(letter.Greeting))
                canvas.Paragraph(letter.Greeting, false, TextAlignment.Center);
            canvas.Gap(4);
            canvas.Blocks(body.Blocks);
            var attached = letter.Files.Where(f => f.Kind == "Приложение" && f.Included).ToArray();
            if (attached.Length > 0)
            {
                canvas.Paragraph("Приложения:", true);
                for (var i = 0; i < attached.Length; i++)
                    canvas.Paragraph($"{i + 1}. {attached[i].Title} — {attached[i].Pages} л.");
            }
            canvas.Gap(12);
            canvas.Paragraph(letter.Signer);
        }
        SavePdf(book,output);
    }

    private sealed class Canvas : IDisposable
    {
        private readonly PdfDocument _pdf;
        private XGraphics? _g;
        private double _y;
        private int _page;
        private const double Left = 62.4, Right = 42.5, Top = 51, Bottom = 51;
        private const double PageWidth = 595.3, PageHeight = 841.9, Leading = 17;
        private static readonly XFont Normal = new("Arial", 11, XFontStyleEx.Regular);
        private static readonly XFont Bold = new("Arial", 11, XFontStyleEx.Bold);
        private static readonly XFont Italic = new("Arial", 11, XFontStyleEx.Italic);
        private static readonly XFont BoldItalic = new("Arial", 11, XFontStyleEx.BoldItalic);
        private static readonly XFont Small = new("Arial", 9, XFontStyleEx.Regular);
        private static readonly XFont Header = new("Arial", 14, XFontStyleEx.Bold);
        private readonly List<(string Token, XFont Font)> _line = new();
        private double _lineWidth;

        public Canvas(PdfDocument pdf) { _pdf = pdf; NewPage(); }
        private void NewPage()
        {
            if (_g is not null) ClosePage();
            var page = _pdf.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            _g = XGraphics.FromPdfPage(page);
            _page++;
            _y = Top;
        }
        private void ClosePage()
        {
            _g!.DrawString(_page.ToString(), Small, XBrushes.Gray,
                new XRect(Left, PageHeight - 33, PageWidth - Left - Right, 15), XStringFormats.TopRight);
            _g.Dispose(); _g = null;
        }
        private void Ensure(double height)
        {
            if (_y + height > PageHeight - Bottom) NewPage();
        }
        public void Gap(double height) { Ensure(height); _y += height; }
        public void Line()
        {
            Ensure(17);
            _g!.DrawLine(XPens.Gray, Left, _y, PageWidth - Right, _y);
            _y += 16;
        }
        private void Flush(TextAlignment alignment, double size)
        {
            if (_line.Count == 0) return;
            Ensure(Leading * size / 11);
            var x = alignment switch
            {
                TextAlignment.Right => PageWidth - Right - _lineWidth,
                TextAlignment.Center => Left + (PageWidth - Right - Left - _lineWidth) / 2,
                _ => Left
            };
            var extra = alignment == TextAlignment.Justify && _line.Count > 1
                ? Math.Max(0, (PageWidth - Right - Left - _lineWidth) / (_line.Count - 1)) : 0;
            foreach (var (word, font) in _line)
            {
                var width = _g!.MeasureString(word, font).Width;
                _g.DrawString(word, font, XBrushes.Black,
                    new XRect(x, _y, width + 3, Leading), XStringFormats.TopLeft);
                x += width + extra;
            }
            _y += Leading * size / 11;
            _line.Clear(); _lineWidth = 0;
        }
        private void Token(string token, XFont font, TextAlignment alignment, double size)
        {
            if (token.Contains('\n'))
            {
                foreach (var (part, i) in token.Replace("\r", "").Split('\n').Select((v, i) => (v, i)))
                {
                    if (i > 0) { Flush(alignment, size); _y += 2; }
                    Token(part, font, alignment, size);
                }
                return;
            }
            var width = _g!.MeasureString(token, font).Width;
            if (_lineWidth + width > PageWidth - Left - Right && _line.Count > 0)
                Flush(alignment, size);
            _line.Add((token, font)); _lineWidth += width;
        }
        private void RunText(string value, XFont font, TextAlignment alignment, double size)
        {
            foreach (Match m in Regex.Matches(value ?? "", @"\S+\s*|\s+"))
                Token(m.Value, font, alignment, size);
        }
        public void Paragraph(string? value, bool bold = false,
            TextAlignment alignment = TextAlignment.Left, double size = 11)
        {
            var font = size >= 14 ? Header : size <= 9 ? Small : bold ? Bold : Normal;
            RunText(value ?? "", font, alignment, size);
            Flush(alignment, size);
            Gap(6);
        }
        private void Paragraph(Paragraph p, string prefix)
        {
            var align = p.TextAlignment;
            if (!string.IsNullOrEmpty(prefix)) RunText(prefix, Normal, align, 11);
            foreach (Inline inline in p.Inlines)
                Inline(inline, align);
            Flush(align, 11);
            Gap(5);
        }
        private void Inline(Inline inline, TextAlignment alignment,
            bool inheritedBold = false, bool inheritedItalic = false)
        {
            switch (inline)
            {
                case Run run:
                    var bold = inheritedBold || run.FontWeight == FontWeights.Bold;
                    var italic = inheritedItalic || run.FontStyle == FontStyles.Italic;
                    var font = bold ? (italic ? BoldItalic : Bold) : (italic ? Italic : Normal);
                    RunText(run.Text, font, alignment, 11);
                    break;
                case LineBreak: Flush(alignment, 11); break;
                case Span span:
                    var spanBold = inheritedBold || span is Bold || span.FontWeight == FontWeights.Bold;
                    var spanItalic = inheritedItalic || span is Italic || span.FontStyle == FontStyles.Italic;
                    foreach (Inline child in span.Inlines)
                        Inline(child, alignment, spanBold, spanItalic);
                    break;
            }
        }
        public void Blocks(BlockCollection blocks)
        {
            foreach (Block block in blocks)
            {
                switch (block)
                {
                    case Paragraph p: Paragraph(p, ""); break;
                    case List list:
                        var counter = 0;
                        foreach (ListItem item in list.ListItems)
                        {
                            counter++;
                            var prefix = list.MarkerStyle == TextMarkerStyle.Decimal ? counter + ".  " : "•  ";
                            var first = true;
                            foreach (Block b in item.Blocks)
                            {
                                if (b is Paragraph para)
                                {
                                    Paragraph(para, first ? prefix : "");
                                    first = false;
                                }
                                else if (b is Section section) Blocks(section.Blocks);
                            }
                        }
                        break;
                    case Section section: Blocks(section.Blocks); break;
                }
            }
        }
        public void Dispose()
        {
            if (_g is not null) ClosePage();
        }
    }
}
