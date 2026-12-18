using System.Xml.Linq;
using NGB.Contracts.Output;
using static NGB.Runtime.Output.OutputTemplatePackage;

namespace NGB.Runtime.Output;

internal sealed class OutputTemplateImage
{
    internal const int MaxDimensionPixels = 2_048;
    private const int MaxDescriptionCharacters = 256;
    private const int EmusPerPixel = 9_525;

    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace Art = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private static readonly XName WorksheetDrawing = Drawing + "wsDr";
    private static readonly XName OneCellAnchor = Drawing + "oneCellAnchor";
    private static readonly XName Picture = Drawing + "pic";
    private static readonly XName Origin = Drawing + "from";
    private static readonly XName AnchorExtent = Drawing + "ext";
    private static readonly XName ColumnOffset = Drawing + "colOff";
    private static readonly XName RowOffset = Drawing + "rowOff";
    private static readonly XName PictureFill = Drawing + "blipFill";
    private static readonly XName NonVisualPictureProperties = Drawing + "nvPicPr";
    private static readonly XName DrawingProperties = Drawing + "cNvPr";
    private static readonly XName ClientData = Drawing + "clientData";
    private static readonly XName AnchorRow = Drawing + "row";
    private static readonly XName AnchorColumn = Drawing + "col";
    private static readonly XName Blip = Art + "blip";
    private static readonly XName EmbeddedRelationship = Office + "embed";
    private static readonly XName WidthAttribute = "cx";
    private static readonly XName HeightAttribute = "cy";
    private static readonly XName DescriptionAttribute = "descr";

    private OutputTemplateImage(byte[] data, int row, int column, int width, int height, string description)
    {
        Bytes = data;
        Row = row;
        Column = column;
        Print = new($"data:{XlsxFormat.PngContentType};base64,{Convert.ToBase64String(data)}", width, height, description);
    }

    public byte[] Bytes { get; }
    public PrintImage Print { get; }
    public int Row { get; }
    public int Column { get; }

    public static OutputTemplateImage? Read(OutputTemplatePackage package, XElement worksheet, string sheetPath)
    {
        var drawing = worksheet.Elements(Sheet + XlsxFormat.DrawingRelationship).SingleOrDefault();
        if (drawing is null)
            return null;

        var path = package.Related(sheetPath, XlsxFormat.DrawingRelationship, (string?)drawing.Attribute(Office + "id")
            ?? throw Invalid("Missing drawing ID."));
        var root = package.Part(path);
        var anchor = root.Elements().Single();
        var picture = anchor.Element(Picture);
        var origin = anchor.Element(Origin);
        var extent = anchor.Element(AnchorExtent);

        if (root.Name != WorksheetDrawing
            || anchor.Name != OneCellAnchor
            || origin is null
            || extent is null
            || (int?)origin.Element(ColumnOffset) != 0
            || (int?)origin.Element(RowOffset) != 0
            || picture?.Element(PictureFill)?.Element(Blip)?.Attribute(EmbeddedRelationship) is not { } id
            || anchor.Elements().Any(element => element.Name != Origin && element.Name != AnchorExtent
                && element.Name != Picture && element.Name != ClientData))
        {
            throw Invalid("Use one embedded PNG picture anchored at the start of a Header cell.");
        }

        var bytes = package.Image(package.Related(path, XlsxFormat.ImageRelationship, id.Value));
        var description = (string?)picture.Element(NonVisualPictureProperties)?.Element(DrawingProperties)?.Attribute(DescriptionAttribute) ?? "";

        if (description.Length > MaxDescriptionCharacters)
            throw Invalid($"Image description exceeds {MaxDescriptionCharacters} characters.");

        return new(
            bytes,
            Position(AnchorRow, OutputTemplate.MaxRows),
            Position(AnchorColumn, OutputTemplate.MaxColumns),
            Pixels(WidthAttribute),
            Pixels(HeightAttribute),
            description);

        int Position(XName name, int limit)
        {
            var value = (int?)origin.Element(name);

            return value is >= 0 && value < limit
                ? value.Value + 1
                : throw Invalid("Invalid image origin.");
        }

        int Pixels(XName attribute)
        {
            var emus = (long?)extent.Attribute(attribute) ?? 0;

            return emus is > 0 and <= MaxDimensionPixels * EmusPerPixel
                ? (int)Math.Ceiling(emus / (double)EmusPerPixel)
                : throw Invalid("Invalid image placement dimensions.");
        }
    }

    public XElement BuildDrawing()
    {
        return new XElement(WorksheetDrawing,
            new XAttribute(XNamespace.Xmlns + "a", Art),
            new XAttribute(XNamespace.Xmlns + "r", Office),
            new XElement(OneCellAnchor,
                new XElement(
                    Origin,
                    new XElement(AnchorColumn, Column - 1),
                    new XElement(ColumnOffset, 0),
                    new XElement(AnchorRow, Row - 1),
                    new XElement(RowOffset, 0)),
                Extent(AnchorExtent),
                new XElement(
                    Picture,
                    new XElement(
                        NonVisualPictureProperties,
                        new XElement(
                            DrawingProperties,
                            new XAttribute("id", 1),
                            new XAttribute("name", "Logo"),
                            new XAttribute(DescriptionAttribute, Print.Description)),
                        new XElement(Drawing + "cNvPicPr")),
                    new XElement(
                        PictureFill,
                        new XElement(Blip, new XAttribute(EmbeddedRelationship, XlsxFormat.FirstRelationshipId)),
                        new XElement(Art + "stretch", new XElement(Art + "fillRect"))),
                    new XElement(Drawing + "spPr",
                        new XElement(
                            Art + "xfrm",
                            new XElement(Art + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                            Extent(Art + "ext")),
                        new XElement(Art + "prstGeom", new XAttribute("prst", "rect"), new XElement(Art + "avLst")))),
                new XElement(ClientData)));
    }

    private XElement Extent(XName name)
        => new(name,
            new XAttribute(WidthAttribute, Print.Width * EmusPerPixel),
            new XAttribute(HeightAttribute, Print.Height * EmusPerPixel));
}
