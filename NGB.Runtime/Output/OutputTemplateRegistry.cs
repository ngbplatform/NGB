using System.Xml;
using NGB.Definitions;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Output;

public sealed class OutputTemplateRegistry
{
    private readonly Dictionary<(OutputTemplateKind, string), OutputTemplate> _templates = [];

    public OutputTemplateRegistry(DefinitionsRegistry definitions)
    {
        foreach (var definition in definitions.OutputTemplates)
        {
            try
            {
                using var stream = definition.Assembly.GetManifestResourceStream(definition.Resource)
                    ?? throw new InvalidDataException("Embedded resource was not found.");
                var template = new OutputTemplate(new OutputTemplatePackage(stream), definition.Kind);
                if (definition.Kind == OutputTemplateKind.DocumentPrint)
                    template.ValidateDocument(definitions.GetDocument(definition.Target).Metadata);

                _templates.Add((definition.Kind, definition.Target.ToUpperInvariant()), template);
            }
            catch (Exception ex) when (ex is InvalidDataException
                or XmlException
                or InvalidOperationException
                or ArgumentException
                or FormatException
                or OverflowException
                or IndexOutOfRangeException
                or KeyNotFoundException)
            {
                throw new NgbConfigurationViolationException(
                    $"Invalid {definition.Kind} template '{definition.Resource}' for '{definition.Target}': {ex.Message}", innerException: ex);
            }
        }
    }

    internal OutputTemplate? Find(OutputTemplateKind kind, string target)
        => _templates.GetValueOrDefault((kind, target.ToUpperInvariant()));
}
