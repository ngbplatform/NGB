using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using NGB.Definitions;
using NGB.Runtime.Output;

namespace NGB.Runtime.Tests.Output;

internal sealed class WorkbookFixture
{
    internal static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    internal static readonly XNamespace Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    internal XElement Workbook { get; } = new(Sheet + "workbook",
        new XElement(Sheet + "sheets",
            new XElement(Sheet + "sheet", new XAttribute("name", "Front Sheet"), new XAttribute(Office + "id", "page"))),
        new XElement(Sheet + "definedNames", Name("Header", "$A$1:$B$1")));

    internal XElement Worksheet { get; } = new(Sheet + "worksheet",
        new XElement(Sheet + "sheetData",
            new XElement(Sheet + "row", new XAttribute("r", 1),
                new XElement(Sheet + "c", new XAttribute("r", "A1"), new XAttribute("t", "inlineStr"),
                    new XElement(Sheet + "is", new XElement(Sheet + "t", "Catalog & orders"))),
                new XElement(Sheet + "c", new XAttribute("r", "B1"), new XElement(Sheet + "v", "45.25")))));

    internal XElement Styles { get; } = new(Sheet + "styleSheet",
        new XElement(Sheet + "fonts", new XElement(Sheet + "font")),
        new XElement(Sheet + "fills", new XElement(Sheet + "fill")),
        new XElement(Sheet + "borders", new XElement(Sheet + "border")),
        new XElement(Sheet + "cellXfs", new XElement(Sheet + "xf")));

    internal XElement Links { get; } = new(Relationships + "Relationships",
        Link("page", "worksheet", "pages/output.xml"), Link("styles", "styles", "/xl/styles.xml"));

    internal Dictionary<string, byte[]> ExtraParts { get; } = [];

    internal XElement ContentTypes { get; } = DefaultContentTypes();

    private static XElement DefaultContentTypes()
    {
        XNamespace ns = "http://schemas.openxmlformats.org/package/2006/content-types";
        return new XElement(ns + "Types",
            new XElement(ns + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ns + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ns + "Override", new XAttribute("PartName", "/xl/workbook.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")));
    }

    internal OutputTemplate Compile(OutputTemplateKind kind = OutputTemplateKind.DocumentPrint)
    {
        using var stream = Open();
        return new OutputTemplate(new OutputTemplatePackage(stream), kind);
    }

    internal MemoryStream Open()
    {
        var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddXml("[Content_Types].xml", ContentTypes);
            AddXml("_rels/.rels", new XElement(Relationships + "Relationships", Link("book", "officeDocument", "xl/workbook.xml")));
            AddXml("xl/workbook.xml", Workbook);
            AddXml("xl/_rels/workbook.xml.rels", Links);
            AddXml("xl/pages/output.xml", Worksheet);
            AddXml("xl/styles.xml", Styles);
            foreach (var (name, value) in ExtraParts)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(value);
            }

            void AddXml(string path, XElement xml)
            {
                using var entry = archive.CreateEntry(path).Open();
                entry.Write(Encoding.UTF8.GetBytes(xml.ToString()));
            }
        }

        output.Position = 0;
        return output;
    }

    internal static XElement Name(string name, string range)
        => new(Sheet + "definedName", new XAttribute("name", name), "'Front Sheet'!" + range);

    internal static XElement Link(string id, string type, string target)
        => new(Relationships + "Relationship", new XAttribute("Id", id),
            new XAttribute("Type", Office.NamespaceName + "/" + type), new XAttribute("Target", target));
}
