using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using WpfList=System.Windows.Documents.List;

namespace GmcSmeta.App;

/// <summary>Decode only the actual rich-text vocabulary emitted by the letter
/// editor. XML is data: no generic XAML loader, resource lookup, type
/// converter, URI, binding, event, or object factory is ever invoked.</summary>
internal static class ScopedLetterRichBody
{
    private const string Prefix="xaml:";
    private static readonly XNamespace Presentation="http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlNamespace="http://schemas.microsoft.com/winfx/2006/xaml";
    private const int MaxBodyLength=1_000_000,MaxDepth=48,MaxNodes=20_000;

    internal static bool TryDecode(string body,[NotNullWhen(true)] out FlowDocument? document)
    {
        document=null;
        if(!body.StartsWith(Prefix,StringComparison.Ordinal) || body.Length>MaxBodyLength)return false;
        try
        {
            using var stream=new MemoryStream(Convert.FromBase64String(body[Prefix.Length..]));
            var settings=new XmlReaderSettings
                {XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=MaxBodyLength};
            // Bound depth/node count before allocating the XML tree or WPF
            // objects. The second pass is over the very same in-memory bytes.
            using(var preflight=XmlReader.Create(stream,settings))
            {
                var nodes=0;
                while(preflight.Read())
                    if(preflight.Depth>MaxDepth || ++nodes>MaxNodes)return false;
            }
            stream.Position=0;
            using var reader=XmlReader.Create(stream,settings);
            var xml=XDocument.Load(reader,LoadOptions.PreserveWhitespace);
            if(xml.Root is not {} root || root.Name!=Presentation+"Section" ||
                root.Attribute(XNamespace.Xml+"space")?.Value!="preserve" ||
                xml.Nodes().Any(n=>n!=root && !Whitespace(n)))return false;

            // TextRange.Save writes a synthetic Section envelope. Apply its
            // inherited scalar formatting to the document, rather than nest
            // another Section on each open/edit/save cycle.
            var result=new FlowDocument();
            ApplyAttributes(result,root,root:true);
            var count=0;
            ReadBlocks(root,result.Blocks,0,ref count);
            document=result;
            return true;
        }
        catch(Exception ex) when(ex is XmlException or FormatException or ArgumentException or
            InvalidOperationException or NotSupportedException or OverflowException)
        {
            return false; // unknown/invalid markup is an opaque read-only body
        }
    }

    private static bool Whitespace(XNode node)=>node is XText t && string.IsNullOrWhiteSpace(t.Value);
    private static void Budget(int depth,ref int count)
    {
        if(depth>MaxDepth || ++count>MaxNodes)throw new FormatException("Rich letter body too complex.");
    }

    private static void ReadBlocks(XElement parent,BlockCollection target,int depth,ref int count)
    {
        foreach(var node in parent.Nodes())
        {
            Budget(depth,ref count);
            if(Whitespace(node))continue;
            if(node is not XElement e || e.Name.Namespace!=Presentation)throw new FormatException();
            switch(e.Name.LocalName)
            {
                case "Section":
                    var section=new Section();ApplyAttributes(section,e);
                    ReadBlocks(e,section.Blocks,depth+1,ref count);target.Add(section);break;
                case "Paragraph":
                    var paragraph=new Paragraph();ApplyAttributes(paragraph,e);
                    ReadInlines(e,paragraph.Inlines,depth+1,ref count);target.Add(paragraph);break;
                case "List":
                    var list=new WpfList();ApplyAttributes(list,e);
                    foreach(var child in e.Nodes())
                    {
                        Budget(depth+1,ref count);
                        if(Whitespace(child))continue;
                        if(child is not XElement itemNode || itemNode.Name!=Presentation+"ListItem")throw new FormatException();
                        var item=new ListItem();ApplyAttributes(item,itemNode);
                        ReadBlocks(itemNode,item.Blocks,depth+2,ref count);list.ListItems.Add(item);
                    }
                    target.Add(list);break;
                default:throw new FormatException();
            }
        }
    }

    private static void ReadInlines(XElement parent,InlineCollection target,int depth,ref int count)
    {
        foreach(var node in parent.Nodes())
        {
            Budget(depth,ref count);
            if(node is XText text){target.Add(new Run(text.Value));continue;}
            if(node is not XElement e || e.Name.Namespace!=Presentation)throw new FormatException();
            Inline inline=e.Name.LocalName switch
            {
                "Run" => new Run(),
                "Span" => new Span(),
                "Bold" => new Bold(),
                "Italic" => new Italic(),
                "Underline" => new Underline(),
                "LineBreak" => new LineBreak(),
                _=>throw new FormatException()
            };
            ApplyAttributes(inline,e);
            if(inline is Run run)
            {
                var value=e.Attribute("Text")?.Value;
                var content=new System.Text.StringBuilder();
                foreach(var child in e.Nodes())
                {
                    Budget(depth+1,ref count);
                    if(child is not XText t)throw new FormatException();
                    content.Append(t.Value);
                }
                if(value is not null && content.Length!=0)throw new FormatException();
                // XAML TextRange may escape a leading literal brace in its
                // Text attribute. It never gives that text an executable role.
                if(value is not null && value.TrimStart().StartsWith('{'))
                {
                    if(!value.StartsWith("{}",StringComparison.Ordinal))throw new FormatException();
                    value=value[2..];
                }
                run.Text=value??content.ToString();
            }
            else if(inline is Span span)ReadInlines(e,span.Inlines,depth+1,ref count);
            else if(e.Nodes().Any())throw new FormatException();
            target.Add(inline);
        }
    }

    private static readonly Dictionary<string,DependencyProperty> TypographyFields=new[]
    {
        Typography.StandardLigaturesProperty,Typography.ContextualLigaturesProperty,Typography.DiscretionaryLigaturesProperty,
        Typography.HistoricalLigaturesProperty,Typography.AnnotationAlternatesProperty,Typography.ContextualAlternatesProperty,
        Typography.HistoricalFormsProperty,Typography.KerningProperty,Typography.CapitalSpacingProperty,Typography.CaseSensitiveFormsProperty,
        Typography.StylisticSet1Property,Typography.StylisticSet2Property,Typography.StylisticSet3Property,Typography.StylisticSet4Property,
        Typography.StylisticSet5Property,Typography.StylisticSet6Property,Typography.StylisticSet7Property,Typography.StylisticSet8Property,
        Typography.StylisticSet9Property,Typography.StylisticSet10Property,Typography.StylisticSet11Property,Typography.StylisticSet12Property,
        Typography.StylisticSet13Property,Typography.StylisticSet14Property,Typography.StylisticSet15Property,Typography.StylisticSet16Property,
        Typography.StylisticSet17Property,Typography.StylisticSet18Property,Typography.StylisticSet19Property,Typography.StylisticSet20Property,
        Typography.FractionProperty,Typography.SlashedZeroProperty,Typography.MathematicalGreekProperty,Typography.EastAsianExpertFormsProperty,
        Typography.VariantsProperty,Typography.CapitalsProperty,Typography.NumeralStyleProperty,Typography.NumeralAlignmentProperty,
        Typography.EastAsianWidthsProperty,Typography.EastAsianLanguageProperty,Typography.StandardSwashesProperty,
        Typography.ContextualSwashesProperty,Typography.StylisticAlternatesProperty
    }.ToDictionary(p=>"Typography."+p.Name,StringComparer.Ordinal);

    private static void ApplyAttributes(FrameworkContentElement target,XElement element,bool root=false)
    {
        foreach(var a in element.Attributes())
        {
            var v=a.Value;
            if(a.IsNamespaceDeclaration)
            {
                if(v!=Presentation.NamespaceName && v!=XamlNamespace && v!=XNamespace.Xml.NamespaceName)throw new FormatException();
                continue;
            }
            if(a.Name==XNamespace.Xml+"space")
            {
                if(v!="preserve")throw new FormatException();
                continue;
            }
            if(a.Name==XNamespace.Xml+"lang")
            {
                if(!CultureName(v))throw new FormatException();
                target.Language=XmlLanguage.GetLanguage(v);continue;
            }
            if(a.Name.Namespace!=XNamespace.None)throw new FormatException();
            string name=a.Name.LocalName;
            if(name=="Text" && target is Run)continue; // literal only, validated above
            if(v.StartsWith('{'))throw new FormatException();
            if(root && name=="HasTrailingParagraphBreakOnPaste")
            {
                // A whole-document range may carry this paste-only flag.
                _=Bool(v);continue;
            }
            if(TypographyFields.TryGetValue(name,out var typography))
            {
                SetPrimitive(target,typography,v);continue;
            }
            switch(name)
            {
                case "FontFamily":target.SetValue(TextElement.FontFamilyProperty,Family(v));break;
                case "FontSize":target.SetValue(TextElement.FontSizeProperty,Number(v,1,512));break;
                case "FontStyle":target.SetValue(TextElement.FontStyleProperty,v switch
                    {"Normal"=>FontStyles.Normal,"Italic"=>FontStyles.Italic,"Oblique"=>FontStyles.Oblique,_=>throw new FormatException()});break;
                case "FontWeight":target.SetValue(TextElement.FontWeightProperty,Weight(v));break;
                case "FontStretch":target.SetValue(TextElement.FontStretchProperty,Stretch(v));break;
                case "Foreground":target.SetValue(TextElement.ForegroundProperty,Brush(v));break;
                case "Background":target.SetValue(TextElement.BackgroundProperty,Brush(v));break;
                case "FlowDirection":SetPrimitive(target,target is Inline?Inline.FlowDirectionProperty:
                    target is ListItem?ListItem.FlowDirectionProperty:Block.FlowDirectionProperty,v);break;
                case "TextAlignment" when target is FlowDocument or Block or ListItem:
                    SetPrimitive(target,target is ListItem?ListItem.TextAlignmentProperty:Block.TextAlignmentProperty,v);break;
                case "LineHeight" when target is FlowDocument or Block or ListItem:
                    target.SetValue(target is ListItem?ListItem.LineHeightProperty:Block.LineHeightProperty,
                        v=="Auto"?double.NaN:Number(v,1,5000));break;
                case "LineStackingStrategy" when target is FlowDocument or Block or ListItem:
                    SetPrimitive(target,target is ListItem?ListItem.LineStackingStrategyProperty:Block.LineStackingStrategyProperty,v);break;
                case "IsHyphenationEnabled" when target is FlowDocument or Block:
                    SetPrimitive(target,Block.IsHyphenationEnabledProperty,v);break;
                case "Margin" when target is Block or ListItem:
                    target.SetValue(target is ListItem?ListItem.MarginProperty:Block.MarginProperty,ThicknessValue(v));break;
                case "Padding" when target is Block or ListItem:
                    target.SetValue(target is ListItem?ListItem.PaddingProperty:Block.PaddingProperty,ThicknessValue(v));break;
                case "BorderThickness" when target is Block or ListItem:
                    target.SetValue(target is ListItem?ListItem.BorderThicknessProperty:Block.BorderThicknessProperty,ThicknessValue(v));break;
                case "BorderBrush" when target is Block or ListItem:
                    target.SetValue(target is ListItem?ListItem.BorderBrushProperty:Block.BorderBrushProperty,Brush(v));break;
                case "BreakPageBefore" when target is Block:SetPrimitive(target,Block.BreakPageBeforeProperty,v);break;
                case "BreakColumnBefore" when target is Block:SetPrimitive(target,Block.BreakColumnBeforeProperty,v);break;
                case "ClearFloaters" when target is Block:SetPrimitive(target,Block.ClearFloatersProperty,v);break;
                case "TextIndent" when target is Paragraph:target.SetValue(Paragraph.TextIndentProperty,Number(v,-5000,5000));break;
                case "KeepWithNext" when target is Paragraph:SetPrimitive(target,Paragraph.KeepWithNextProperty,v);break;
                case "KeepTogether" when target is Paragraph:SetPrimitive(target,Paragraph.KeepTogetherProperty,v);break;
                case "MinOrphanLines" when target is Paragraph:SetPrimitive(target,Paragraph.MinOrphanLinesProperty,v);break;
                case "MinWidowLines" when target is Paragraph:SetPrimitive(target,Paragraph.MinWidowLinesProperty,v);break;
                case "TextDecorations" when target is Inline or Paragraph:
                    target.SetValue(target is Inline?Inline.TextDecorationsProperty:Paragraph.TextDecorationsProperty,Decorations(v));break;
                case "BaselineAlignment" when target is Inline:SetPrimitive(target,Inline.BaselineAlignmentProperty,v);break;
                case "MarkerStyle" when target is WpfList:SetPrimitive(target,WpfList.MarkerStyleProperty,v);break;
                case "MarkerOffset" when target is WpfList:
                    target.SetValue(WpfList.MarkerOffsetProperty,v=="Auto"?double.NaN:Number(v,-5000,5000));break;
                case "StartIndex" when target is WpfList:target.SetValue(WpfList.StartIndexProperty,Integer(v,1,1_000_000));break;
                case "NumberSubstitution.CultureSource":SetPrimitive(target,NumberSubstitution.CultureSourceProperty,v);break;
                case "NumberSubstitution.Substitution":SetPrimitive(target,NumberSubstitution.SubstitutionProperty,v);break;
                case "NumberSubstitution.CultureOverride":
                    if(!CultureName(v))throw new FormatException();
                    target.SetValue(NumberSubstitution.CultureOverrideProperty,CultureInfo.GetCultureInfo(v));break;
                default:throw new FormatException();
            }
        }
    }

    // Only the explicit attached-property whitelist above can reach this.
    // The known DP type is primitive/enum, never supplied by the XML.
    private static void SetPrimitive(DependencyObject target,DependencyProperty property,string value)
    {
        object parsed;
        if(property.PropertyType==typeof(bool))parsed=Bool(value);
        else if(property.PropertyType==typeof(int))parsed=Integer(value,0,10_000);
        else if(property.PropertyType.IsEnum && Enum.TryParse(property.PropertyType,value,false,out var item) &&
            item is not null && Enum.GetName(property.PropertyType,item)==value)parsed=item;
        else throw new FormatException();
        target.SetValue(property,parsed);
    }

    private static bool Bool(string value)=>value switch{"True"=>true,"False"=>false,"true"=>true,"false"=>false,_=>throw new FormatException()};
    private static int Integer(string value,int min,int max)=>
        int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int i) && i>=min && i<=max?i:throw new FormatException();
    private static double Number(string value,double min,double max)=>
        double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double d) && double.IsFinite(d) && d>=min && d<=max?d:throw new FormatException();
    private static bool CultureName(string value)=>value.Length is >0 and <=40 &&
        value.All(c=>char.IsAsciiLetterOrDigit(c) || c=='-');
    private static FontFamily Family(string value)
    {
        // Local system font family names only; no relative or absolute font
        // URI, no pack address or fragment, no markup extension.
        if(value.Length is <1 or >128 || value.Split(',').Any(s=>string.IsNullOrWhiteSpace(s)) ||
            value.Any(c=>!char.IsLetterOrDigit(c) && c is not (' ' or '-' or '_' or ',' or '(' or ')')))throw new FormatException();
        return new FontFamily(value);
    }
    private static FontWeight Weight(string value)=>FontWeight.FromOpenTypeWeight(value switch
    {
        "Thin"=>100,"ExtraLight" or "UltraLight"=>200,"Light"=>300,"Normal" or "Regular"=>400,
        "Medium"=>500,"DemiBold" or "SemiBold"=>600,"Bold"=>700,"ExtraBold" or "UltraBold"=>800,
        "Black" or "Heavy"=>900,"ExtraBlack" or "UltraBlack"=>950,_=>Integer(value,1,999)
    });
    private static FontStretch Stretch(string value)=>FontStretch.FromOpenTypeStretch(value switch
    {
        "UltraCondensed"=>1,"ExtraCondensed"=>2,"Condensed"=>3,"SemiCondensed"=>4,
        "Normal" or "Medium"=>5,"SemiExpanded"=>6,"Expanded"=>7,"ExtraExpanded"=>8,"UltraExpanded"=>9,
        _=>Integer(value,1,9)
    });
    private static Brush Brush(string value)
    {
        if(value.Length is 7 or 9 && value[0]=='#' &&
            uint.TryParse(value.AsSpan(1),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var color))
        {
            if(value.Length==7)color|=0xFF000000;
            return new SolidColorBrush(Color.FromArgb((byte)(color>>24),(byte)(color>>16),(byte)(color>>8),(byte)color));
        }
        return new SolidColorBrush(value switch
        {
            "Black"=>Colors.Black,"White"=>Colors.White,"Transparent"=>Colors.Transparent,"Red"=>Colors.Red,
            "Blue"=>Colors.Blue,"Green"=>Colors.Green,"Gray"=>Colors.Gray,"Yellow"=>Colors.Yellow,
            _=>throw new FormatException()
        });
    }
    private static Thickness ThicknessValue(string value)
    {
        double V(string s)=>s=="Auto"?double.NaN:Number(s,-5000,5000);
        var parts=value.Split(',');
        return parts.Length switch
        {
            1=>new Thickness(V(parts[0])),
            2=>new Thickness(V(parts[0]),V(parts[1]),V(parts[0]),V(parts[1])),
            4=>new Thickness(V(parts[0]),V(parts[1]),V(parts[2]),V(parts[3])),
            _=>throw new FormatException()
        };
    }
    private static TextDecorationCollection Decorations(string value)
    {
        var result=new TextDecorationCollection();
        if(value.Length==0)return result;
        foreach(var part in value.Split(',',StringSplitOptions.TrimEntries))
        {
            var decorations=part switch
            {
                "Underline"=>TextDecorations.Underline,"Strikethrough"=>TextDecorations.Strikethrough,
                "OverLine"=>TextDecorations.OverLine,"Baseline"=>TextDecorations.Baseline,_=>throw new FormatException()
            };
            foreach(var decoration in decorations)result.Add(decoration);
        }
        return result;
    }
}
