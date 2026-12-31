using System.Xml;
using System.Xml.Linq;

namespace DeckHost.Core.Sharing;

/// <summary>Whether an SVG icon only draws: shapes and colors, nothing that loads a file or an address or runs.</summary>
public static class SharedSvg
{
    public const int LargestIcon = 16 * 1024;

    private static readonly HashSet<string> Shapes = new(
        ["svg", "g", "path", "circle", "ellipse", "rect", "line", "polyline", "polygon", "defs", "lineargradient", "radialgradient", "stop", "clippath", "mask", "use", "title", "desc"],
        StringComparer.OrdinalIgnoreCase);

    public static bool IsPlain(string? svg)
    {
        if (string.IsNullOrWhiteSpace(svg) || svg.Length > LargestIcon)
        {
            return false;
        }

        try
        {
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var document = XDocument.Load(reader);
            return document.Root is { } root
                && root.Name.LocalName == "svg"
                && !document.DescendantNodes().OfType<XProcessingInstruction>().Any()
                && root.DescendantsAndSelf().All(static element => Shapes.Contains(element.Name.LocalName) && element.Attributes().All(IsPlainAttribute));
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool IsPlainAttribute(XAttribute attribute)
    {
        if (attribute.IsNamespaceDeclaration)
        {
            return true;
        }

        var name = attribute.Name.LocalName;
        var value = attribute.Value;
        return !name.StartsWith("on", StringComparison.OrdinalIgnoreCase)
            && (!name.Equals("href", StringComparison.OrdinalIgnoreCase) || value.StartsWith('#'))
            && !value.Replace("url(#", string.Empty, StringComparison.OrdinalIgnoreCase).Contains("url(", StringComparison.OrdinalIgnoreCase);
    }
}
