using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Quaestura.Service.Validation;

/// <summary>Closed, self-contained line drawings. Never serve the original XML or CSS.</summary>
internal static class SvgDiagram
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly int[] Widths = [40, 50, 60, 80, 100];
    private const int MaxBytes = 512 * 1024;
    private const string Error = "Image is not a supported SVG diagram";

    public static byte[] Normalize(byte[] bytes)
    {
        Require(bytes.Length <= MaxBytes);
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxBytes, IgnoreComments = true
            });
            var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            var root = doc.Root!;
            Require(root.Name == Svg + "svg" && !doc.DescendantNodes().Any(n => n is XProcessingInstruction or XCData));
            Require(!root.Descendants().Skip(4096).Any());
            foreach (var node in root.DescendantsAndSelf())
            {
                Require(!node.Ancestors().Skip(16).Any() && node.Name.Namespace == Svg);
                Require(node == root || node.Attribute("data-heights-mm") == null);
                Require(node.Name.LocalName is "svg" or "title" or "desc" or "g" or "path" or "circle" or
                    "rect" or "line" or "ellipse" or "polyline" or "polygon" or "text" or "tspan" or "style");
                foreach (var attribute in node.Attributes())
                    Require(Valid(attribute));
            }
            var box = Box(root);
            var layers = root.Descendants(Svg + "svg").ToArray();
            if (root.Attribute("data-heights-mm") is { } heights)
                Responsive(root, box, layers, Numbers(heights.Value));
            else
                Require(layers.Length == 0 && !root.Descendants(Svg + "style").Any());

            var output = Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
            Require(output.Length <= MaxBytes);
            return output;
        }
        catch (XmlException)
        {
            throw new InvalidOperationException(Error);
        }
    }

    private static void Responsive(XElement root, double[] box, XElement[] layers, double[] heights)
    {
        Require(layers.Length == Widths.Length && heights.Length == Widths.Length);
        Require(root.Elements().All(e => e.Name.LocalName is "svg" or "style" or "title" or "desc"));
        // Printing extracts a single layer. Do not inherit appearance from a discarded ancestor.
        Require(root.Attributes().All(a => a.Name.LocalName is "xmlns" or "viewBox" or "preserveAspectRatio"
            or "data-heights-mm" or "role" or "id" or "aria-labelledby"));
        Require(root.Descendants().All(e =>
            e.Attribute("class") == null || e.Name == Svg + "svg"));
        var css = new StringBuilder(".size{display:none}.w40{display:inline}");
        for (var i = 0; i < Widths.Length; i++)
        {
            var layer = layers[i];
            var size = Box(layer);
            Require(layer.Parent == root && (string?)layer.Attribute("class") == $"size w{Widths[i]}");
            Require(size[2] == Widths[i] && size[3] == heights[i] && heights[i] <= 230);
            Require((string?)layer.Attribute("width") == "100%" && (string?)layer.Attribute("height") == "100%");
            Require(layer.Elements().Any() && layer.Attribute("x") == null && layer.Attribute("y") == null);
            if (i == 0) continue;
            var midpoint = (Widths[i - 1] + Widths[i]) / 2;
            css.Append($"@media(min-width:{midpoint}mm){{.w{Widths[i - 1]}{{display:none}}.w{Widths[i]}{{display:inline}}}}");
        }

        var styles = root.Descendants(Svg + "style").ToArray();
        Require(styles.Length <= 1);
        if (styles.Length == 1)
        {
            var style = styles[0];
            Require(style.Parent == root && !style.HasElements);
            // Only the generated media switches and optional standalone viewer rule are supported.
            var compact = Regex.Replace(style.Value, @"\s+", "");
            var rules = css.ToString();
            Require(compact == rules || compact.StartsWith(rules, StringComparison.Ordinal) &&
                Regex.IsMatch(compact[rules.Length..], @"\A@media\(min-width:115mm\)\{:root\{width:100mm;height:\d{1,3}(\.\d{1,3})?mm\}\}\z"));
            style.Remove();
        }
        root.SetAttributeValue("preserveAspectRatio", "xMidYMin slice");
        var maxRatio = heights.Select((height, i) => height / Widths[i]).Max();
        Require(box[3] / box[2] + .0001 >= maxRatio);
        root.AddFirst(new XElement(Svg + "style", css.ToString()));
    }

    private static double[] Box(XElement element)
    {
        var box = Numbers((string?)element.Attribute("viewBox") ?? "");
        Require(box.Length == 4 && box[0] == 0 && box[1] == 0 && box[2] > 0 && box[3] > 0);
        return box;
    }

    private static double[] Numbers(string value) =>
        value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(s =>
        {
            Require(s.Length <= 16);
            Require(double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                && n <= 10000);
            return n;
        }).ToArray();

    private static bool Valid(XAttribute a)
    {
        if (a.IsNamespaceDeclaration) return a.Name == "xmlns" && a.Value == Svg.NamespaceName;
        if (a.Name.Namespace != XNamespace.None) return false;
        var value = a.Value;
        return a.Name.LocalName switch
        {
            "fill" or "stroke" => Regex.IsMatch(value, @"\A(none|black|white|#[a-fA-F0-9]{3}([a-fA-F0-9]{3})?)\z"),
            "d" => value.Length <= 32768 && Regex.IsMatch(value, @"\A[0-9., +\-MmZzLlHhVvCcSsQqTtAa\s]+\z"),
            "points" or "viewBox" or "data-heights-mm" => value.Length <= 8192 && Regex.IsMatch(value, @"\A[0-9., \-\s]+\z"),
            "x" or "y" or "cx" or "cy" or "r" or "rx" or "ry" or "x1" or "x2" or "y1" or "y2" or
                "dx" or "dy" or "width" or "height" or "stroke-width" or "font-size" or "data-panel" =>
                Regex.IsMatch(value, @"\A-?[0-9]{0,5}(\.[0-9]{1,6})?(mm|px|%)?\z") && value.Any(char.IsAsciiDigit),
            "font-family" or "font-style" or "text-anchor" or "stroke-linejoin" or "stroke-linecap" or
                "preserveAspectRatio" or "class" or "role" or "id" or "aria-labelledby" =>
                Regex.IsMatch(value, @"\A[a-zA-Z0-9 _,\-]{1,128}\z"),
            _ => false
        };
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidOperationException(Error);
    }
}
