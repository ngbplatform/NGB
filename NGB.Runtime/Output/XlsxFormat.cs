using System.Xml.Linq;

namespace NGB.Runtime.Output;

internal static class XlsxFormat
{
    internal const int MaxWorksheetRows = 1_048_576;
    internal const int MaxWorksheetColumns = 16_384;
    internal const int MaxWorksheetNameLength = 31;
    internal const int ColumnAlphabetLength = 'Z' - 'A' + 1;
    internal const string LetterPaperCode = "1";
    internal const string A4PaperCode = "9";
    internal const string PrintTitles = "_xlnm.Print_Titles";
    internal const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    internal const string ContentTypesPath = "[Content_Types].xml";
    internal const string DrawingRelationship = "drawing";
    internal const string ImageRelationship = "image";
    internal const string PngContentType = "image/png";

    internal const string RelationshipsDirectory = "_rels/";
    internal const string RelationshipsExtension = ".rels";

    internal static readonly string FirstRelationshipId = RelationshipId(1);

    internal static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal static readonly XNamespace OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    internal static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    internal static string RelationshipId(int number) => $"rId{number}";

    internal static string RelationshipsPath(string owner)
    {
        var slash = owner.LastIndexOf('/') + 1;
        return owner[..slash] + RelationshipsDirectory + owner[slash..] + RelationshipsExtension;
    }
}
