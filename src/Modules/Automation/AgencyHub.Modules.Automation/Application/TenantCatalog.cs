using System.Globalization;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Customization.Contracts;

namespace AgencyHub.Modules.Automation.Application;

/// <param name="Id">Form id.</param>
/// <param name="Name">Form name.</param>
/// <param name="Fields">The form's answers as trigger fields.</param>
internal sealed record FormTriggerInfo(Guid Id, string Name, IReadOnlyList<TriggerField> Fields);

/// <summary>
/// The agency's own building blocks on top of the fixed catalog (ADR-046): custom fields of the records an event
/// carries, and the agency's forms for the "Form gönderildi" trigger.
/// </summary>
/// <param name="EventFields">Extra fields per event type (e.g. client custom fields on "quote.accepted").</param>
/// <param name="Forms">Forms usable as triggers.</param>
internal sealed record TenantCatalog(IReadOnlyDictionary<string, IReadOnlyList<TriggerField>> EventFields, IReadOnlyList<FormTriggerInfo> Forms)
{
    public static readonly TenantCatalog Empty = new(new Dictionary<string, IReadOnlyList<TriggerField>>(), []);

    /// <summary>Events whose data carry a client id (client custom fields are added).</summary>
    public static readonly IReadOnlyList<string> ClientEvents = [AutomationEventTypes.QuoteAccepted, AutomationEventTypes.InvoiceIssued, AutomationEventTypes.InvoiceOverdue];

    /// <summary>Events whose data carry a task id (task custom fields are added).</summary>
    public static readonly IReadOnlyList<string> TaskEvents = [AutomationEventTypes.TaskCompleted];

    private static readonly IReadOnlyList<FieldOption> YesNo = [new("true", "Evet"), new("false", "Hayır")];

    public IReadOnlyList<TriggerField> ExtraFor(TriggerDefinition trigger)
    {
        if (trigger.Kind != Domain.TriggerKind.Event || trigger.EventType is null)
        {
            return [];
        }

        if (trigger.EventType == AutomationEventTypes.FormSubmitted)
        {
            return Forms.FirstOrDefault(f => f.Id == trigger.FormId)?.Fields ?? [];
        }

        return EventFields.TryGetValue(trigger.EventType, out var fields) ? fields : [];
    }

    /// <summary>Akış key of a custom field: "cfClient" + "Sektor" → letters/digits only, usable as {{placeholder}}.</summary>
    public static string CustomKey(string entityType, string key) =>
        "cf" + entityType + char.ToUpper(key[0], CultureInfo.InvariantCulture) + key[1..];

    public static TriggerField ToTriggerField(string key, string label, string type, IReadOnlyList<string> options) => type switch
    {
        CustomFieldTypes.Number => new TriggerField(key, label, FieldType.Number, Sample: "10"),
        CustomFieldTypes.Choice => new TriggerField(key, label, FieldType.Choice, options.Select(o => new FieldOption(o, o)).ToList(), Sample: options.Count > 0 ? options[0] : null),
        CustomFieldTypes.Checkbox => new TriggerField(key, label, FieldType.Choice, YesNo, Sample: "true"),
        CustomFieldTypes.Date => new TriggerField(key, label, FieldType.Text, Sample: "2026-12-31"),
        CustomFieldTypes.Email => new TriggerField(key, label, FieldType.Text, Sample: "ornek@example.com"),
        _ => new TriggerField(key, label, FieldType.Text, Sample: "örnek"),
    };
}

/// <summary>Loads <see cref="TenantCatalog"/> for the current tenant from the Customization contracts (when registered).</summary>
internal sealed class TenantCatalogLoader
{
    private readonly IEnumerable<ICustomFieldReader> _fields;
    private readonly IEnumerable<IFormDirectory> _forms;

    public TenantCatalogLoader(IEnumerable<ICustomFieldReader> fields, IEnumerable<IFormDirectory> forms)
    {
        _fields = fields;
        _forms = forms;
    }

    public async Task<TenantCatalog> LoadAsync(CancellationToken cancellationToken)
    {
        var events = new Dictionary<string, IReadOnlyList<TriggerField>>();
        if (_fields.FirstOrDefault() is { } reader)
        {
            var client = await CustomFieldsAsync(reader, CustomEntityTypes.Client, "Müşteri", cancellationToken);
            var task = await CustomFieldsAsync(reader, CustomEntityTypes.Task, "Görev", cancellationToken);
            foreach (var type in TenantCatalog.ClientEvents)
            {
                events[type] = client;
            }

            foreach (var type in TenantCatalog.TaskEvents)
            {
                events[type] = task;
            }
        }

        var forms = new List<FormTriggerInfo>();
        if (_forms.FirstOrDefault() is { } directory)
        {
            foreach (var form in await directory.ListAsync(cancellationToken))
            {
                forms.Add(new FormTriggerInfo(form.Id, form.Name, form.Fields.Select(f => TenantCatalog.ToTriggerField(f.Key, f.Label, f.Type, f.Options)).ToList()));
            }
        }

        return new TenantCatalog(events, forms);
    }

    private static async Task<IReadOnlyList<TriggerField>> CustomFieldsAsync(ICustomFieldReader reader, string entityType, string prefix, CancellationToken ct) =>
        (await reader.DefinitionsAsync(entityType, ct))
            .Select(f => TenantCatalog.ToTriggerField(TenantCatalog.CustomKey(entityType, f.Key), $"{prefix} › {f.Label}", f.Type, f.Options))
            .ToList();

    /// <summary>Adds the record's custom field values to an event (keys as in <see cref="TenantCatalog.CustomKey"/>).</summary>
    public async Task EnrichAsync(string eventType, Dictionary<string, string?> data, CancellationToken cancellationToken)
    {
        if (_fields.FirstOrDefault() is not { } reader)
        {
            return;
        }

        var (entityType, idKey) = TenantCatalog.ClientEvents.Contains(eventType) ? (CustomEntityTypes.Client, "clientId")
            : TenantCatalog.TaskEvents.Contains(eventType) ? (CustomEntityTypes.Task, "taskId")
            : (null, null);
        if (entityType is null || !data.TryGetValue(idKey!, out var raw) || !Guid.TryParse(raw, out var id))
        {
            return;
        }

        foreach (var (key, value) in await reader.ValuesAsync(entityType, id, cancellationToken))
        {
            data[TenantCatalog.CustomKey(entityType, key)] = value;
        }
    }
}
