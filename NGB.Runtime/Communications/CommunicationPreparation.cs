using System.Text;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

internal sealed record ScenarioContext(
    CommunicationTemplates.Template Template,
    CommunicationProvider Provider,
    ScenarioData Data,
    long Version,
    string Fingerprint,
    bool Manual);

internal sealed record LockedCommunicationSource(BusinessObjectRef Target, long Version);

internal sealed class CommunicationPreparation(
    CommunicationAccess access,
    CommunicationTemplates templates,
    CommunicationProviders providers,
    IEnumerable<ICommunicationScenario> scenarios)
{
    public async Task<ScenarioContext> ResolveAsync(
        PermissionSnapshot actor,
        PrepareCommunicationDto request,
        LockedCommunicationSource? locked,
        CancellationToken ct)
    {
        var template = templates.Get(request.Definition);
        var definition = template.Definition;
        var target = request.Target;

        if (definition.Kind != target.Kind
            || definition.TypeCode != target.TypeCode
            || request.From > request.To
            || request.From.HasValue != request.To.HasValue)
        {
            throw Invalid();
        }

        CommunicationAccess.Require(actor, CommunicationAccess.Key(target, NgbPermissionActions.SendCommunication));
        var provider = providers.Find(definition.Channel) ?? throw Invalid();

        if (locked is not null && locked.Target != target)
            throw new CommunicationConflictException();

        var version = locked?.Version
            ?? await access.VersionAsync(target, false, ct)
            ?? throw new CommunicationConflictException();

        var scenario = scenarios.Single(x => x.Code == request.Definition);
        var data = await scenario.ResolveAsync(request, locked is not null, ct);

        if (!data.Active
            || data.Recipients.Count > CommunicationRequestLimits.MaxInteractiveRecipients
            || data.Recipients.Select(x => x.Id).Distinct().Count() != data.Recipients.Count)
        {
            throw Invalid();
        }

        var manual = definition.AllowCustomRecipient
            && actor.Has(CommunicationAccess.Key(target, NgbPermissionActions.SendCommunicationToCustomRecipient));

        var binding = CommunicationQueue.Digest(new
        {
            actor.AuthSubject,
            request,
            version,
            template.Version,
            provider,
            data
        });

        return new ScenarioContext(template, provider, data, version, binding, manual);
    }

    public static PreparedCommunicationDto Prepare(PrepareCommunicationDto request, ScenarioContext context)
    {
        var recipients = context.Data.Recipients
            .Select(x => Draft(x.Id, x.Name, x.Address))
            .ToArray();

        return new PreparedCommunicationDto(
            context.Fingerprint,
            recipients,
            context.Manual
                ? Draft(null, null, null)
                : null);

        CommunicationDraftDto Draft(Guid? id, string? name, string? address)
        {
            var template = context.Template;

            return new CommunicationDraftDto(
                id,
                name,
                address,
                template.Render(template.Subject, context.Data, name, request),
                template.Render(template.Message, context.Data, name, request),
                ValidAddress(context.Provider.Channel, address));
        }
    }

    public static IReadOnlyList<PreviewRecipientDto> Recipients(
        PreviewCommunicationDto request,
        ScenarioContext context)
    {
        if (context.Fingerprint != request.Version)
            throw new CommunicationConflictException();

        if (context.Template.Definition.ReportCode is not null && request.GeneratedFileId is null)
            throw new NgbArgumentInvalidException("files", "Generate the report before confirming this communication.");

        if (request.Recipients.Count is < 1 or > CommunicationRequestLimits.MaxInteractiveRecipients)
            throw Invalid();

        var recipients = new Dictionary<string, PreviewRecipientDto>();
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var edit in request.Recipients)
        {
            var (name, address) = Destination(context, edit);
            var key = edit.RecipientId?.ToString("N") ?? address.ToLowerInvariant();

            if (!CommunicationAddress.IsHeader(edit.Subject)
                || string.IsNullOrWhiteSpace(edit.Message)
                || (context.Provider.Channel == NotificationDeliveryChannel.Email && string.IsNullOrWhiteSpace(edit.Subject))
                || Encoding.UTF8.GetByteCount(edit.Subject) > CommunicationMessageLimits.MaxSubjectBytes
                || Encoding.UTF8.GetByteCount(edit.Message) > CommunicationRequestLimits.MaxEditedMessageBytes
                || edit.Message.Contains('\0'))
            {
                throw Invalid();
            }

            var item = new PreviewRecipientDto(
                edit.RecipientId,
                name,
                address,
                edit.Subject,
                edit.Message,
                context.Template.Html(edit.Message));

            if (recipients.TryGetValue(key, out var existing) && existing == item)
                continue;

            if (!addresses.Add(address) || !recipients.TryAdd(key, item))
                throw new NgbArgumentInvalidException("recipients", "Conflicting recipients or shared destination.");
        }

        return recipients.Values.ToArray();
    }

    public static (string? Name, string Address) Destination(ScenarioContext context, RecipientEditDto edit)
    {
        var name = edit.Name?.Trim();
        var address = edit.Address?.Trim();

        if (edit.RecipientId is { } id)
        {
            var candidate = context.Data.Recipients.SingleOrDefault(x => x.Id == id)
                ?? throw new CommunicationConflictException();

            name = candidate.Name;
            address = candidate.Address;
        }
        else if (!context.Manual)
        {
            throw new NgbPermissionDeniedException(CommunicationAccess.Key(
                new BusinessObjectRef(context.Template.Definition.Kind, context.Template.Definition.TypeCode, Guid.Empty),
                NgbPermissionActions.SendCommunicationToCustomRecipient));
        }

        if (!ValidAddress(context.Provider.Channel, address) || !CommunicationAddress.IsDisplayName(name))
            throw Invalid();

        return (name, address!);
    }

    private static bool ValidAddress(NotificationDeliveryChannel channel, string? address)
        => channel == NotificationDeliveryChannel.Email
            ? CommunicationAddress.IsMailbox(address)
            : CommunicationAddress.IsSmsNumber(address);

    private static NgbArgumentInvalidException Invalid()
        => new("communication", "Invalid scenario, contact or content.");
}
