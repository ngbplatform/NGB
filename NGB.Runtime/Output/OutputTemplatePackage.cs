using System.Buffers.Binary;
using System.Collections.Frozen;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace NGB.Runtime.Output;

internal sealed class OutputTemplatePackage
{
    private const int MaxPackageEntries = 64;
    private const int MaxUncompressedPackageBytes = 8 * 1024 * 1024;
    private const int MaxPartBytes = 2 * 1024 * 1024;
    private const int MaxXmlCharacters = 2_097_152;
    private const int MaxXmlDepth = 32;
    private const int MaxPngBytes = 512 * 1024;
    private const string RelationshipsDirectory = "_rels/";
    private const string RelationshipsExtension = ".rels";

    internal static readonly XNamespace Sheet = XlsxFormat.Spreadsheet;
    internal static readonly XNamespace Office = XlsxFormat.OfficeRelationships;
    private static readonly XNamespace ContentTypes = XlsxFormat.ContentTypes;
    private static readonly XNamespace Package = XlsxFormat.PackageRelationships;

    private static readonly FrozenSet<string> AllowedRelationships = new[]
        {
            "officeDocument", "worksheet", "styles", "sharedStrings", "theme", "extended-properties", "drawing", "image"
        }
        .Select(name => Office.NamespaceName + "/" + name)
        .Append(Package.NamespaceName + "/metadata/core-properties")
        .ToFrozenSet(StringComparer.Ordinal);

    private readonly Dictionary<string, XElement> _parts = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, byte[]> _images = new(StringComparer.OrdinalIgnoreCase);

    public OutputTemplatePackage(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (archive.Entries.Count is 0 or > MaxPackageEntries
            || archive.Entries.Sum(entry => entry.Length) > MaxUncompressedPackageBytes)
            throw Invalid("Workbook exceeds package limits.");

        foreach (var entry in archive.Entries)
        {
            var path = entry.FullName;
            if (path.Split('/').Any(segment => segment.Length == 0
                || segment == "."
                || segment == "..")
                || path.Contains('\\')
                || path.Contains('%'))
            {
                throw Invalid("Unsupported workbook part path.");
            }

            if (entry.Length > MaxPartBytes || Contains(path))
                throw Invalid("Oversized or duplicate workbook part.");

            using var input = entry.Open();
            var bytes = ReadPart(input, checked((int)entry.Length));

            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                ValidateImage(bytes);
                _images.Add(path, bytes);
                continue;
            }

            if (!path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(RelationshipsExtension, StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid("Unsupported workbook part.");
            }

            using var xmlInput = new MemoryStream(bytes);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxXmlCharacters
            };
            using (var reader = XmlReader.Create(xmlInput, settings))
            {
                while (reader.Read())
                {
                    if (reader.Depth > MaxXmlDepth)
                        throw Invalid("Workbook XML exceeds nesting limit.");
                }
            }

            xmlInput.Position = 0;
            using var content = XmlReader.Create(xmlInput, settings);
            _parts.Add(path, XElement.Load(content));
        }

        foreach (var (path, xml) in _parts.Where(part => part.Key.EndsWith(RelationshipsExtension, StringComparison.OrdinalIgnoreCase)))
        {
            if (xml.Name != Package + "Relationships")
                throw Invalid("Invalid workbook relationships.");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in xml.Elements())
            {
                var target = (string?)element.Attribute("Target") ?? "";
                var type = (string?)element.Attribute("Type") ?? "";

                if (element.Name != Package + "Relationship"
                    || !ids.Add(Required(element, "Id"))
                    || (string?)element.Attribute("TargetMode") is not (null or "Internal")
                    || !AllowedRelationships.Contains(type)
                    || !Contains(ResolvePath(path, target)))
                {
                    throw Invalid("Unsupported or unresolved workbook relationship.");
                }
            }
        }

        WorkbookPath = Related("", "officeDocument");
        var types = Part(XlsxFormat.ContentTypesPath);
        var workbookType = types.Elements(ContentTypes + "Override").SingleOrDefault(element =>
                (string?)element.Attribute("PartName") == "/" + WorkbookPath)
            ?? types.Elements(ContentTypes + "Default").SingleOrDefault(element =>
                string.Equals((string?)element.Attribute("Extension"), Path.GetExtension(WorkbookPath)[1..], StringComparison.OrdinalIgnoreCase));

        if (types.Name != ContentTypes + "Types"
            || (string?)workbookType?.Attribute("ContentType") != XlsxFormat.WorkbookContentType)
        {
            throw Invalid("Expected an XLSX workbook.");
        }
    }

    public string WorkbookPath { get; }

    public XElement Part(string path) => _parts.TryGetValue(path, out var part)
        ? part
        : throw Invalid("Missing workbook part.");

    public byte[] Image(string path) => _images.TryGetValue(path, out var bytes)
        ? bytes
        : throw Invalid("Expected a PNG image.");

    private bool Contains(string path) => _parts.ContainsKey(path) || _images.ContainsKey(path);

    internal static byte[] ReadPart(Stream input, int declaredLength)
    {
        var bytes = new byte[declaredLength];
        if (input.ReadAtLeast(bytes, declaredLength, throwOnEndOfStream: false) != declaredLength || input.ReadByte() != -1)
            throw Invalid("Invalid workbook part size.");

        return bytes;
    }

    private static void ValidateImage(byte[] data)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        ReadOnlySpan<byte> headerType = "IHDR"u8;
        const int headerDataBytes = 13;
        var typeOffset = signature.Length + sizeof(uint);
        var dataOffset = typeOffset + headerType.Length;
        var minimumBytes = dataOffset + headerDataBytes + sizeof(uint); // The chunk ends with a CRC.

        if (data.Length < minimumBytes || data.Length > MaxPngBytes
            || !data.AsSpan().StartsWith(signature)
            || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(signature.Length)) != headerDataBytes
            || !data.AsSpan(typeOffset).StartsWith(headerType))
        {
            throw Invalid("Invalid or oversized PNG image.");
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataOffset));
        var height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataOffset + sizeof(uint)));

        if (width is 0 or > OutputTemplateImage.MaxDimensionPixels || height is 0 or > OutputTemplateImage.MaxDimensionPixels)
            throw Invalid("Image exceeds dimension limits.");
    }

    public string Related(string owner, string kind, string? id = null)
    {
        var slash = owner.LastIndexOf('/') + 1;
        var relPath = owner[..slash] + RelationshipsDirectory + owner[slash..] + RelationshipsExtension;
        var relationship = Part(relPath).Elements(Package + "Relationship")
            .Single(x => (string?)x.Attribute("Type") == Office.NamespaceName + "/" + kind
                && (id is null || (string?)x.Attribute("Id") == id));

        return ResolvePath(relPath, Required(relationship, "Target"));
    }

    private static string ResolvePath(string relationships, string target)
    {
        if (target.Length == 0 || target.Contains(':') || target.Contains('\\') || target.Contains('%') || target.StartsWith("//"))
            throw Invalid("Invalid workbook relationship target.");

        var separator = relationships.LastIndexOf(RelationshipsDirectory, StringComparison.Ordinal);
        if (separator < 0)
            throw Invalid("Invalid workbook relationship location.");

        var path = target.StartsWith('/') ? target[1..] : relationships[..separator] + target;
        var segments = new List<string>();

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == ".." && segments.Count == 0)
                throw Invalid("Invalid workbook part path.");

            if (segment == "..")
                segments.RemoveAt(segments.Count - 1);
            else
                segments.Add(segment);
        }

        return string.Join('/', segments);
    }

    internal static string Required(XElement element, string name)
        => (string?)element.Attribute(name) ?? throw Invalid("Missing " + name + ".");

    internal static InvalidDataException Invalid(string reason) => new(reason);
}
