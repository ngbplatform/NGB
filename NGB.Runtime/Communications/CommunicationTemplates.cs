using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Contracts.Communications;
using NGB.Definitions.Communications;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

internal sealed partial class CommunicationTemplates
{
    private const int MaxCodeLength = 160;
    private const int MaxResourceNameLength = 160;
    private const int MaxResourceBytes = 64 * 1024;
    private const string MessageToken = "Message";
    private const string MessagePlaceholder = "{{" + MessageToken + "}}";
    private const string DefaultRecipientName = "there";

    private readonly Dictionary<string, Template> _templates = new(StringComparer.Ordinal);

    public CommunicationTemplates(IEnumerable<CommunicationDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            if (string.IsNullOrWhiteSpace(definition.Label)
                || !ValidCode(definition.Code)
                || !ValidCode(definition.TypeCode)
                || !Enum.IsDefined(definition.Kind)
                || ExternalChannelAttribute.For(definition.Channel) is not { } channel
                || definition is { PrintDocument: true, ReportCode: not null })
            {
                throw Invalid();
            }

            var json = Read(definition, definition.ResourceName);
            var resource = JsonSerializer.Deserialize<Resource>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            }) ?? throw Invalid();

            if (resource.Code != definition.Code
                || string.IsNullOrWhiteSpace(resource.Message)
                || !CommunicationAddress.IsHeader(resource.Subject)
                || (channel.RequiresSubject && string.IsNullOrWhiteSpace(resource.Subject)))
            {
                throw Invalid();
            }

            var html = resource.HtmlResource is null
                ? null
                : Read(definition, resource.HtmlResource);

            if (channel.RequiresHtml)
            {
                if (html is null || !ShellPattern().IsMatch(html))
                    throw Invalid();
            }
            else if (html is not null)
            {
                throw Invalid();
            }

            foreach (var text in new[] { resource.Subject ?? "", resource.Message })
            {
                var remaining = Placeholder().Replace(text, "");
                if (remaining.Contains("{{") || remaining.Contains("}}"))
                    throw Invalid();
            }

            if (!_templates.TryAdd(
                    definition.Code,
                    new(
                        definition,
                        resource.Subject ?? "",
                        resource.Message,
                        html,
                        CommunicationQueue.Digest(new { json, html }))))
            {
                throw Invalid();
            }
        }
    }

    internal static string EncodeMessage(string text)
        => HtmlEncoder.Default.Encode(text.ReplaceLineEndings("\n")).Replace("&#xA;", "<br>");

    public IEnumerable<CommunicationDefinition> Definitions => _templates.Values.Select(x => x.Definition);

    public Template Get(string code) => _templates.TryGetValue(code, out var value)
        ? value
        : throw new NgbArgumentInvalidException(nameof(code), "Unknown communication scenario.");

    private static string Read(CommunicationDefinition definition, string name)
    {
        if (name.Length > MaxResourceNameLength || !ResourcePattern().IsMatch(name))
            throw Invalid();

        using var source = definition.ResourceOwner.Assembly.GetManifestResourceStream(definition.ResourceOwner, name);
        if (source is null || source.Length > MaxResourceBytes)
            throw Invalid();

        using var reader = new StreamReader(source);
        return reader.ReadToEnd();
    }

    private static NgbConfigurationViolationException Invalid() => new("Invalid or duplicate communication template.");

    private static bool ValidCode(string code)
        => code.Length <= MaxCodeLength && CodePattern().IsMatch(code);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_.-]*$", RegexOptions.NonBacktracking)]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"^[a-zA-Z0-9_.-]+$", RegexOptions.NonBacktracking)]
    private static partial Regex ResourcePattern();

    [GeneratedRegex(@"\{\{(Recipient[.]Name|Object[.]Display|Amount|Currency|AsOf|Period[.]From|Period[.]To)\}\}", RegexOptions.NonBacktracking)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\A\s*<!doctype html>\s*<html>\s*<body>\s*<main>\{\{" + MessageToken + @"\}\}</main>\s*</body>\s*</html>\s*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ShellPattern();

    private sealed record Resource(string Code, string? Subject, string Message, string? HtmlResource);

    internal sealed record Template(
        CommunicationDefinition Definition,
        string Subject,
        string Message,
        string? Shell,
        string Version)
    {
        public ExternalChannelAttribute Channel => ExternalChannelAttribute.For(Definition.Channel)!;

        public string Render(string text, ScenarioData data, string? name, PrepareCommunicationDto request)
            => Placeholder().Replace(text, match => match.Groups[1].Value switch
            {
                "Recipient.Name" => string.IsNullOrWhiteSpace(name) ? DefaultRecipientName : name,
                "Object.Display" => data.Display,
                "Amount" when data.Amount is not null => data.Amount,
                "AsOf" when data.AsOf.HasValue => data.AsOf.Value.ToString("O"),
                "Currency" when data.Currency is not null => data.Currency,
                "Period.From" when request.From.HasValue => request.From.Value.ToString("O"),
                "Period.To" when request.To.HasValue => request.To.Value.ToString("O"),
                _ => throw new NgbArgumentInvalidException(nameof(request), "Required template data is missing.")
            });

        public string? Html(string text) => Shell?.Replace(MessagePlaceholder, EncodeMessage(text));
    }
}
