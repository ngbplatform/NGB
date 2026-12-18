using System.Reflection;

namespace NGB.Definitions;

public enum OutputTemplateKind
{
    DocumentPrint,
    ReportExport
}

public sealed record OutputTemplateDefinition(
    OutputTemplateKind Kind,
    string Target,
    Assembly Assembly,
    string Resource);
