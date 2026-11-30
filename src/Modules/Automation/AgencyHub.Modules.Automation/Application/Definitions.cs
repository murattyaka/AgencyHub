using System.Text.Json;
using System.Text.Json.Serialization;
using AgencyHub.Modules.Automation.Domain;

namespace AgencyHub.Modules.Automation.Application;

internal enum ScheduleFrequency
{
    Daily = 1,
    Weekly = 2,
    Monthly = 3,
}

internal enum ConditionMatch
{
    All = 1,
    Any = 2,
}

internal enum ConditionOperator
{
    Equals = 1,
    NotEquals = 2,
    Contains = 3,
    NotContains = 4,
    GreaterThan = 5,
    LessThan = 6,
    IsEmpty = 7,
    IsNotEmpty = 8,
}

/// <summary>
/// The whole no-code workflow: one trigger, optional conditions, ordered actions. Pure data (no code): it is
/// validated against <see cref="AutomationCatalog"/> and stored as JSON.
/// </summary>
internal sealed record WorkflowDefinition(TriggerDefinition Trigger, ConditionGroup? Conditions, IReadOnlyList<ActionDefinition> Actions);

/// <param name="Kind">Event, Schedule, Manual or Webhook.</param>
/// <param name="EventType">Event trigger: one of the catalog event types.</param>
/// <param name="Schedule">Schedule trigger: when to run (Turkey time).</param>
/// <param name="WebhookFields">Webhook trigger: the fields the external system sends (the only keys accepted).</param>
/// <param name="FormId">"Form gönderildi" event: which of the agency's forms starts the workflow.</param>
internal sealed record TriggerDefinition(TriggerKind Kind, string? EventType, ScheduleDefinition? Schedule, IReadOnlyList<WebhookFieldDefinition>? WebhookFields = null, Guid? FormId = null);

/// <param name="Key">JSON property name the external system sends, e.g. "orderNo".</param>
/// <param name="Label">Turkish label shown in the editor.</param>
/// <param name="Type">Text or Number.</param>
internal sealed record WebhookFieldDefinition(string Key, string Label, FieldType Type);

/// <param name="Frequency">Daily, Weekly or Monthly.</param>
/// <param name="Hour">0–23, Turkey time.</param>
/// <param name="Minute">0–59.</param>
/// <param name="DayOfWeek">Weekly only.</param>
/// <param name="DayOfMonth">Monthly only, 1–28 (exists in every month).</param>
internal sealed record ScheduleDefinition(ScheduleFrequency Frequency, int Hour, int Minute, DayOfWeek? DayOfWeek, int? DayOfMonth);

internal sealed record ConditionGroup(ConditionMatch Match, IReadOnlyList<ConditionRule> Rules);

internal sealed record ConditionRule(string Field, ConditionOperator Operator, string? Value);

/// <param name="Type">Catalog action type, e.g. "task.create".</param>
/// <param name="Parameters">Parameter values as text; templates may contain {{field}} placeholders.</param>
/// <param name="Conditions">Branch ("flow.branch") only: the question that picks the path.</param>
/// <param name="Then">Branch only: steps when the conditions match ("Evet").</param>
/// <param name="Else">Branch only: steps otherwise ("Hayır").</param>
/// <param name="OffsetX">Canvas only: how far the node was moved right (px) from its automatic place. Never affects execution.</param>
/// <param name="OffsetY">Canvas only: how far the node was moved down (px) from its automatic place. Never affects execution.</param>
internal sealed record ActionDefinition(
    string Type,
    IReadOnlyDictionary<string, string?> Parameters,
    ConditionGroup? Conditions = null,
    IReadOnlyList<ActionDefinition>? Then = null,
    IReadOnlyList<ActionDefinition>? Else = null,
    int? OffsetX = null,
    int? OffsetY = null);

internal static class AutomationJson
{
    public static readonly JsonSerializerOptions Options = Create();

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Empty JSON document.");

    public static IReadOnlyDictionary<string, string?> ReadData(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string?>>(json, Options) ?? [];

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
