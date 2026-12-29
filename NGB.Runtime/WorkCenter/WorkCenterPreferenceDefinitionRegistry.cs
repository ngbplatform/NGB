using NGB.Communications.Delivery;
using NGB.Definitions.WorkCenter;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.WorkCenter;

public sealed class WorkCenterPreferenceDefinitionRegistry
{
    private readonly IReadOnlyDictionary<string, WorkCenterPreferenceDefinition> _definitions;

    public WorkCenterPreferenceDefinitionRegistry(IEnumerable<IWorkCenterPreferenceDefinitionSource> sources)
    {
        var definitions = new Dictionary<string, WorkCenterPreferenceDefinition>(StringComparer.OrdinalIgnoreCase);

        foreach (var definition in sources.SelectMany(static x => x.GetDefinitions()))
        {
            Validate(definition);

            if (!definitions.TryAdd(definition.Code, definition))
                throw new NgbConfigurationViolationException($"Work Center preference definition '{definition.Code}' is registered more than once.");
        }

        foreach (var task in definitions.Values.Where(x => x.CreationNotificationCode is not null))
        {
            if (task.Kind != Core.WorkCenter.WorkCenterPreferenceKind.Task
                || !definitions.TryGetValue(task.CreationNotificationCode!, out var linked)
                || linked.Kind != Core.WorkCenter.WorkCenterPreferenceKind.Notification
                || linked.Code != task.CreationNotificationCode)
            {
                throw new NgbConfigurationViolationException($"Invalid creation notification for '{task.Code}'.");
            }
        }

        _definitions = definitions;
    }

    public IReadOnlyList<WorkCenterPreferenceDefinition> All
        => _definitions.Values
            .OrderBy(static x => x.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public WorkCenterPreferenceDefinition Get(string code)
        => _definitions.TryGetValue(code, out var definition)
            ? definition
            : throw new NgbConfigurationViolationException($"Work Center preference definition '{code}' is not registered.");

    private static void Validate(WorkCenterPreferenceDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Code) || definition.Code != definition.Code.Trim().ToLowerInvariant())
            throw new NgbConfigurationViolationException("Work Center preference codes must be canonical lowercase values.");

        if (string.IsNullOrWhiteSpace(definition.DisplayName) || string.IsNullOrWhiteSpace(definition.Category))
            throw new NgbConfigurationViolationException($"Work Center preference definition '{definition.Code}' must define display name and category.");

        if (definition.ExternalChannels.Any(x => x.Key == NotificationDeliveryChannel.InApp
                || !Enum.IsDefined(x.Key)
                || !Enum.IsDefined(x.Value))
            || definition.SupportedChannels.Any(x => x != Core.WorkCenter.NotificationChannel.InApp)
            || definition is { Kind: Core.WorkCenter.WorkCenterPreferenceKind.Task, ExternalChannels.Count: > 0 })
        {
            throw new NgbConfigurationViolationException($"Invalid delivery channels for '{definition.Code}'.");
        }

        if (definition.SupportedChannels.Count == 0 && definition.ExternalChannels.Count == 0)
            throw new NgbConfigurationViolationException($"Work Center preference definition '{definition.Code}' must support the in-app channel.");

        if (definition is { IsMandatory: true, UserCanDisable: true })
            throw new NgbConfigurationViolationException($"Mandatory Work Center preference '{definition.Code}' cannot be user-disableable.");
        
        if (definition.ApplicableRoleCodes is { Count: > 0 }
            && definition.ApplicableRoleCodes.Any(static code => string.IsNullOrWhiteSpace(code)
                || !string.Equals(code, code.Trim().ToLowerInvariant(), StringComparison.Ordinal)))
        {
            throw new NgbConfigurationViolationException($"Work Center preference definition '{definition.Code}' contains a non-canonical role code.");
        }
    }
}
