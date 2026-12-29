using System.Globalization;
using System.Xml.Linq;
using NGB.Runtime.Output;
using NGB.Tools.Extensions;

namespace NGB.Runtime.Reporting;

public sealed partial class ReportXlsxExportService
{
    private const string WorkbookDirectory = "xl/";
    private const string WorkbookPath = WorkbookDirectory + "workbook.xml";
    private const string StylesTarget = "styles.xml";
    private const string StylesPath = WorkbookDirectory + StylesTarget;
    private const string LogoTarget = "media/logo.png";
    private const string LogoPath = WorkbookDirectory + LogoTarget;
    private const string AppPropertiesPath = "docProps/app.xml";
    private const string CorePropertiesPath = "docProps/core.xml";
    private const string ParentDirectory = "../";
    private const string Creator = "OpenAI";

    private static readonly XName RelationshipsElement = XlsxFormat.PackageRelationships + "Relationships";
    private static readonly XName ContentTypeAttribute = "ContentType";
    private static readonly XNamespace Extended = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
    private static readonly XNamespace PropertyTypes = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
    private static readonly XNamespace Core = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";
    private static readonly XNamespace DcmiType = "http://purl.org/dc/dcmitype/";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private IEnumerable<(string Path, string Content)> BuildWorkbookParts(
        IReadOnlyList<string> titles,
        string coreTitle,
        ReportTemplateFormat? format = null,
        int headerCount = 0,
        OutputTemplate? document = null)
    {
        var workbookRelationships = new XElement(RelationshipsElement);
        var rootRelationships = new XElement(RelationshipsElement,
            OfficeRelationship(1, "officeDocument", WorkbookPath),
            Relationship(2, XlsxFormat.PackageRelationships.NamespaceName + "/metadata/core-properties", CorePropertiesPath),
            OfficeRelationship(3, "extended-properties", AppPropertiesPath));
        var contentTypes = new XElement(XlsxFormat.ContentTypes + "Types",
            DefaultContentType("rels", "application/vnd.openxmlformats-package.relationships+xml"),
            DefaultContentType("xml", "application/xml"),
            OverrideContentType(WorkbookPath, XlsxFormat.WorkbookContentType),
            OverrideContentType(StylesPath, "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),
            OverrideContentType(CorePropertiesPath, "application/vnd.openxmlformats-package.core-properties+xml"),
            OverrideContentType(AppPropertiesPath, "application/vnd.openxmlformats-officedocument.extended-properties+xml"));

        var sheets = new XElement(NsSpreadsheet + "sheets");
        var workbook = new XElement(NsSpreadsheet + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", XlsxFormat.OfficeRelationships), sheets);
        var printTitles = format is null ? null : new XElement(NsSpreadsheet + "definedNames");
        workbook.Add(printTitles);

        for (var number = 1; number <= titles.Count; number++)
        {
            var title = titles[number - 1];
            sheets.Add(new XElement(NsSpreadsheet + "sheet",
                new XAttribute("name", title),
                new XAttribute("sheetId", number),
                new XAttribute(XlsxFormat.OfficeRelationships + "id", XlsxFormat.RelationshipId(number))));
            workbookRelationships.Add(OfficeRelationship(number, "worksheet", WorksheetTarget(number)));
            contentTypes.Add(OverrideContentType(WorksheetPath(number),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"));
            printTitles?.Add(new XElement(NsSpreadsheet + "definedName",
                new XAttribute("name", XlsxFormat.PrintTitles),
                new XAttribute("localSheetId", number - 1),
                $"'{title.Replace("'", "''")}'!$1:${headerCount}"));
        }

        workbookRelationships.Add(OfficeRelationship(titles.Count + 1, "styles", StylesTarget));

        if ((format?.Template.Image ?? document?.Image) is { } logo)
        {
            contentTypes.Add(DefaultContentType("png", XlsxFormat.PngContentType));
            var drawing = logo.BuildDrawing().ToString(SaveOptions.DisableFormatting);
            for (var number = 1; number <= titles.Count; number++)
            {
                var drawingTarget = $"drawings/drawing{number}.xml";
                var drawingPath = WorkbookDirectory + drawingTarget;
                contentTypes.Add(OverrideContentType(drawingPath, "application/vnd.openxmlformats-officedocument.drawing+xml"));
                yield return (XlsxFormat.RelationshipsPath(WorksheetPath(number)),
                    SingleRelationship(XlsxFormat.DrawingRelationship, ParentDirectory + drawingTarget));
                yield return (drawingPath, drawing);
                yield return (XlsxFormat.RelationshipsPath(drawingPath), SingleRelationship(XlsxFormat.ImageRelationship, ParentDirectory + LogoTarget));
            }
        }

        yield return (XlsxFormat.ContentTypesPath, ToXmlString(contentTypes));
        yield return (XlsxFormat.RelationshipsPath(string.Empty), ToXmlString(rootRelationships));
        yield return (CorePropertiesPath, ToXmlString(BuildCoreProperties(coreTitle)));
        yield return (AppPropertiesPath, ToXmlString(BuildAppProperties(titles)));
        yield return (WorkbookPath, ToXmlString(workbook));
        yield return (XlsxFormat.RelationshipsPath(WorkbookPath), ToXmlString(workbookRelationships));
        yield return (StylesPath, (format?.StyleSheet ?? document?.StyleSheet)?.ToString(SaveOptions.DisableFormatting) ?? BuildStylesXml());
    }

    private static string WorksheetTarget(int number) => $"worksheets/sheet{number}.xml";

    private static string WorksheetPath(int number) => WorkbookDirectory + WorksheetTarget(number);

    private static XElement DefaultContentType(string extension, string contentType)
        => new(XlsxFormat.ContentTypes + "Default", new XAttribute("Extension", extension), new XAttribute(ContentTypeAttribute, contentType));

    private static XElement OverrideContentType(string path, string contentType)
        => new(XlsxFormat.ContentTypes + "Override", new XAttribute("PartName", "/" + path), new XAttribute(ContentTypeAttribute, contentType));

    private static string SingleRelationship(string kind, string target)
        => new XElement(RelationshipsElement, OfficeRelationship(1, kind, target))
            .ToString(SaveOptions.DisableFormatting);

    private static XElement OfficeRelationship(int number, string kind, string target)
        => Relationship(number, XlsxFormat.OfficeRelationships.NamespaceName + "/" + kind, target);

    private static XElement Relationship(int number, string type, string target)
        => new(XlsxFormat.PackageRelationships + "Relationship",
            new XAttribute("Id", XlsxFormat.RelationshipId(number)),
            new XAttribute("Type", type),
            new XAttribute("Target", target));

    private static XElement BuildAppProperties(IReadOnlyList<string> titles)
    {
        const string variant = "variant";
        const string text = "lpstr";

        return new XElement(Extended + "Properties",
            new XElement(Extended + "Application", "Microsoft Excel"),
            new XElement(Extended + "DocSecurity", 0),
            new XElement(Extended + "ScaleCrop", false),
            new XElement(Extended + "HeadingPairs", Vector(variant, 2,
                new XElement(PropertyTypes + variant, new XElement(PropertyTypes + text, "Worksheets")),
                new XElement(PropertyTypes + variant, new XElement(PropertyTypes + "i4", titles.Count)))),
            new XElement(Extended + "TitlesOfParts", Vector(text, titles.Count,
                titles.Select(title => new XElement(PropertyTypes + text, title)))),
            new XElement(Extended + "Company", Creator),
            new XElement(Extended + "LinksUpToDate", false),
            new XElement(Extended + "SharedDoc", false),
            new XElement(Extended + "HyperlinksChanged", false),
            new XElement(Extended + "AppVersion", "1.0"));

        static XElement Vector(string baseType, int size, params object[] items)
            => new(PropertyTypes + "vector", new XAttribute("size", size), new XAttribute("baseType", baseType), items);
    }

    private XElement BuildCoreProperties(string title)
    {
        var now = _timeProvider.GetUtcNowDateTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        return new XElement(Core + "coreProperties",
            new XAttribute(XNamespace.Xmlns + "dc", Dc),
            new XAttribute(XNamespace.Xmlns + "dcterms", DcTerms),
            new XAttribute(XNamespace.Xmlns + "dcmitype", DcmiType),
            new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
            new XElement(Dc + "title", title),
            new XElement(Dc + "creator", Creator),
            Timestamp("created"),
            Timestamp("modified"));

        XElement Timestamp(string name)
            => new(DcTerms + name, new XAttribute(Xsi + "type", "dcterms:W3CDTF"), now);
    }
}
