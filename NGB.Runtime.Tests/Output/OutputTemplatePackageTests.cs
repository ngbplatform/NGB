using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using NGB.Runtime.Output;
using Xunit;
using static NGB.Runtime.Tests.Output.WorkbookFixture;

namespace NGB.Runtime.Tests.Output;

public sealed class OutputTemplatePackageTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    public void Rejects_part_lengths_that_do_not_match_the_stream(int declared)
    {
        using var stream = new MemoryStream("data"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => OutputTemplatePackage.ReadPart(stream, declared));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(65, 0)]
    [InlineData(5, 1_800_000)]
    [InlineData(1, 2_100_000)]
    public void Enforces_workbook_and_part_size_limits(int count, int bytesPerPart)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var bytes = new byte[bytesPerPart];
            for (var index = 0; index < count; index++)
            {
                using var part = archive.CreateEntry($"sheet{index}.xml").Open();
                part.Write(bytes);
            }
        }

        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => new OutputTemplatePackage(stream));
    }

    [Theory]
    [InlineData("xl//page.xml")]
    [InlineData("xl/./page.xml")]
    [InlineData("xl/../page.xml")]
    [InlineData(@"xl\page.xml")]
    [InlineData("xl/a%20b.xml")]
    [InlineData("xl/styles.XML")]
    [InlineData("xl/comments.txt")]
    public void Accepts_only_unique_supported_workbook_parts(string path)
    {
        var book = new WorkbookFixture();
        book.ExtraParts.Add(path, "<sheet/>"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("<notRelationships/>", "misc.rels")]
    [InlineData("<link/>", "xl/_rels/another.xml.rels")]
    [InlineData("unknown element", "xl/_rels/another.xml.rels")]
    [InlineData("wrong location", "xl/another.rels")]
    [InlineData("missing target", "xl/_rels/another.xml.rels")]
    [InlineData("missing type", "xl/_rels/another.xml.rels")]
    [InlineData("external", "xl/_rels/another.xml.rels")]
    [InlineData("duplicate id", "xl/_rels/another.xml.rels")]
    [InlineData("missing id", "xl/_rels/another.xml.rels")]
    public void Validates_relationship_sets_before_resolving_the_workbook(string condition, string path)
    {
        var book = new WorkbookFixture();
        var link = Link("one", "styles", "/xl/styles.xml");
        var root = new XElement(Relationships + "Relationships", link);
        switch (condition)
        {
            case "unknown element":
                link.Name = Relationships + "Part";
                break;
            case "missing target":
                link.Attribute("Target")!.Remove();
                break;
            case "missing type":
                link.Attribute("Type")!.Remove();
                break;
            case "missing id":
                link.Attribute("Id")!.Remove();
                break;
            case "external":
                link.SetAttributeValue("TargetMode", "External");
                break;
            case "duplicate id":
                root.Add(new XElement(link));
                break;
            case "wrong location":
                break;
            default:
                root = XElement.Parse(condition);
                break;
        }

        book.ExtraParts[path] = Encoding.UTF8.GetBytes(root.ToString());
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("bad root")]
    [InlineData("missing type")]
    [InlineData("wrong type")]
    public void Requires_a_recognized_content_type_for_the_workbook(string condition)
    {
        var book = new WorkbookFixture();
        if (condition == "bad root")
            book.ContentTypes.Name = "Types";
        else if (condition == "missing type")
            book.ContentTypes.RemoveNodes();
        else
            book.ContentTypes.Elements().Last().SetAttributeValue("ContentType", "application/xml");

        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData(32, -1, 0)]
    [InlineData(524289, -1, 0)]
    [InlineData(33, 0, 0)]
    [InlineData(33, 8, 14)]
    [InlineData(33, 12, 0)]
    [InlineData(33, 16, 0)]
    [InlineData(33, 16, 2049)]
    [InlineData(33, 20, 0)]
    [InlineData(33, 20, 2049)]
    public void Image_headers_must_specify_a_supported_format_and_dimensions(int length, int offset, int replacement)
    {
        var data = new byte[length];
        byte[] header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        header.CopyTo(data, 0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), 1);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), 1);
        if (offset >= 0)
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), replacement);

        var book = new WorkbookFixture();
        book.ExtraParts["xl/media/brand.png"] = data;
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Fact]
    public void Limits_xml_depth_and_reports_missing_parts_and_images()
    {
        var book = new WorkbookFixture();
        using var stream = book.Open();
        var package = new OutputTemplatePackage(stream);
        Assert.Throws<InvalidDataException>(() => package.Part("xl/missing.xml"));
        Assert.Throws<InvalidDataException>(() => package.Image("xl/styles.xml"));

        var content = new XElement("item");
        for (var depth = 0; depth < 34; depth++)
            content = new XElement("group", content);

        book.ExtraParts["xl/groups.xml"] = Encoding.UTF8.GetBytes(content.ToString());
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }
}
