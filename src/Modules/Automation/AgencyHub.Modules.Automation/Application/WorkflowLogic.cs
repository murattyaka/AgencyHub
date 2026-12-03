using System.Globalization;
using System.Text.RegularExpressions;
using AgencyHub.Infrastructure.Outbound;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Automation.Domain;

namespace AgencyHub.Modules.Automation.Application;

internal sealed record DefinitionError(string Path, string Message);

/// <summary>Checks a definition against the catalog. Messages are Turkish: the editor shows them to non-developers.</summary>
internal static partial class DefinitionValidator
{
    /// <summary>Largest distance (px) a canvas node may be moved from its automatic place.</summary>
    public const int MaxCanvasOffset = 2000;

    /// <param name="definition">The workflow.</param>
    /// <param name="tenant">The agency's custom fields and forms; null = fixed catalog only (form triggers then need just a form id).</param>
    public static IReadOnlyList<DefinitionError> Validate(WorkflowDefinition? definition, TenantCatalog? tenant = null)
    {
        var errors = new List<DefinitionError>();
        if (definition?.Trigger is null)
        {
            errors.Add(new("trigger", "Bir tetikleyici seçin."));
            return errors;
        }

        ValidateTrigger(definition.Trigger, errors);
        if (definition.Trigger is { Kind: TriggerKind.Event, EventType: Contracts.AutomationEventTypes.FormSubmitted } formTrigger
            && (formTrigger.FormId is null || (tenant is not null && tenant.Forms.All(f => f.Id != formTrigger.FormId))))
        {
            errors.Add(new("trigger.formId", "Akışı başlatacak formu seçin."));
        }

        var fields = AutomationCatalog.FieldsFor(definition.Trigger, tenant);
        ValidateConditions(definition.Conditions, fields, errors, "conditions");
        if (definition.Actions is null || definition.Actions.Count == 0)
        {
            errors.Add(new("actions", "En az bir eylem ekleyin."));
            return errors;
        }

        if (AutomationCatalog.Flatten(definition.Actions).Count() > AutomationCatalog.MaxTotalActions)
        {
            errors.Add(new("actions", $"Bir akışta dallar dahil en fazla {AutomationCatalog.MaxTotalActions} adım olabilir."));
            return errors;
        }

        ValidateActions(definition.Actions, fields, errors, "actions", insideBranch: false);
        if (errors.Count == 0)
        {
            ValidateOutputOrder(definition.Actions, new HashSet<string>(StringComparer.Ordinal), errors, "actions");
        }

        return errors;
    }

    /// <summary>Which step type produces each result field (see <see cref="OutputKeys"/>).</summary>
    private static readonly Dictionary<string, string> OutputProducers = new(StringComparer.Ordinal)
    {
        [OutputKeys.CreatedTaskTitle] = AutomationCatalog.TaskAction,
        [OutputKeys.CreatedTaskDue] = AutomationCatalog.TaskAction,
        [OutputKeys.EmailRecipientCount] = AutomationCatalog.EmailAction,
        [OutputKeys.CrmFollowUpCreated] = AutomationCatalog.CrmAction,
    };

    /// <summary>
    /// A result field only exists once a step of the producing type has run, so using it before any such step (in
    /// run order: the main list, each branch's Yes path, then its No path) always renders empty. That is a mistake, not
    /// a choice: the editor says which step has to come first.
    /// </summary>
    private static void ValidateOutputOrder(IReadOnlyList<ActionDefinition>? actions, HashSet<string> produced, List<DefinitionError> errors, string prefix)
    {
        for (var i = 0; i < (actions?.Count ?? 0); i++)
        {
            var action = actions![i];
            var path = $"{prefix}[{i}]";
            foreach (var (key, value) in action.Parameters ?? new Dictionary<string, string?>())
            {
                foreach (Match match in PlaceholderUse().Matches(value ?? string.Empty))
                {
                    ReportIfNotYet(match.Groups[1].Value, $"{path}.{key}");
                }
            }

            foreach (var rule in action.Conditions?.Rules ?? [])
            {
                ReportIfNotYet(rule?.Field, $"{path}.conditions");
            }

            foreach (var (outputKey, producer) in OutputProducers)
            {
                if (producer == action.Type)
                {
                    produced.Add(outputKey);
                }
            }

            ValidateOutputOrder(action.Then, produced, errors, $"{path}.then");
            ValidateOutputOrder(action.Else, produced, errors, $"{path}.else");
        }

        void ReportIfNotYet(string? key, string errorPath)
        {
            if (key is not null && OutputProducers.TryGetValue(key, out var producer) && !produced.Contains(key))
            {
                var label = AutomationCatalog.FindAction(producer)?.Label ?? producer;
                errors.Add(new(errorPath, $"\"{key}\" alanı, \"{label}\" adımı çalıştıktan sonra dolar; bu adımdan önce bir \"{label}\" adımı ekleyin."));
            }
        }
    }

    [GeneratedRegex(@"\{\{\s*([A-Za-z][A-Za-z0-9]*)\s*\}\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex PlaceholderUse();

    private static void ValidateWebhookFields(IReadOnlyList<WebhookFieldDefinition>? webhookFields, List<DefinitionError> errors)
    {
        var list = webhookFields ?? [];
        if (list.Count > AutomationCatalog.MaxWebhookFields)
        {
            errors.Add(new("trigger.webhookFields", $"En fazla {AutomationCatalog.MaxWebhookFields} alan tanımlanabilir."));
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < list.Count; i++)
        {
            var path = $"trigger.webhookFields[{i}]";
            var field = list[i];
            if (field is null || string.IsNullOrWhiteSpace(field.Key) || !WebhookKeyPattern().IsMatch(field.Key))
            {
                errors.Add(new($"{path}.key", "Alan adı harfle başlamalı; yalnızca İngilizce harf ve rakam içermeli (en fazla 40 karakter)."));
                continue;
            }

            if (AutomationCatalog.CommonFields.Any(c => string.Equals(c.Key, field.Key, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add(new($"{path}.key", $"\"{field.Key}\" ayrılmış bir alan adı; başka bir ad seçin."));
            }
            else if (!seen.Add(field.Key))
            {
                errors.Add(new($"{path}.key", $"\"{field.Key}\" alanı birden fazla kez tanımlanmış."));
            }

            if (string.IsNullOrWhiteSpace(field.Label) || field.Label.Trim().Length > AutomationCatalog.WebhookFieldLabelMaxLength)
            {
                errors.Add(new($"{path}.label", $"Alan etiketi 1–{AutomationCatalog.WebhookFieldLabelMaxLength} karakter olmalı."));
            }

            if (field.Type is not (FieldType.Text or FieldType.Number))
            {
                errors.Add(new($"{path}.type", "Alan türü metin ya da sayı olmalı."));
            }
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{0,39}$", RegexOptions.CultureInvariant)]
    private static partial Regex WebhookKeyPattern();

    private static void ValidateTrigger(TriggerDefinition trigger, List<DefinitionError> errors)
    {
        switch (trigger.Kind)
        {
            case TriggerKind.Event:
                if (AutomationCatalog.FindEvent(trigger.EventType) is null)
                {
                    errors.Add(new("trigger.eventType", "Geçerli bir olay seçin."));
                }

                break;
            case TriggerKind.Schedule:
                ValidateSchedule(trigger.Schedule, errors);
                break;
            case TriggerKind.Manual:
                break;
            case TriggerKind.Webhook:
                ValidateWebhookFields(trigger.WebhookFields, errors);
                break;
            default:
                errors.Add(new("trigger.kind", "Geçerli bir tetikleyici türü seçin."));
                break;
        }
    }

    private static void ValidateSchedule(ScheduleDefinition? schedule, List<DefinitionError> errors)
    {
        if (schedule is null)
        {
            errors.Add(new("trigger.schedule", "Zamanlamayı doldurun."));
            return;
        }

        if (!Enum.IsDefined(schedule.Frequency))
        {
            errors.Add(new("trigger.schedule.frequency", "Sıklığı seçin."));
        }

        if (schedule.Hour is < 0 or > 23 || schedule.Minute is < 0 or > 59)
        {
            errors.Add(new("trigger.schedule.hour", "Saat 00:00 ile 23:59 arasında olmalı."));
        }

        if (schedule.Frequency == ScheduleFrequency.Weekly && (schedule.DayOfWeek is not { } day || !Enum.IsDefined(day)))
        {
            errors.Add(new("trigger.schedule.dayOfWeek", "Haftanın gününü seçin."));
        }

        if (schedule.Frequency == ScheduleFrequency.Monthly && schedule.DayOfMonth is not (>= 1 and <= 28))
        {
            errors.Add(new("trigger.schedule.dayOfMonth", "Ayın günü 1 ile 28 arasında olmalı."));
        }
    }

    private static void ValidateConditions(ConditionGroup? group, IReadOnlyList<TriggerField> fields, List<DefinitionError> errors, string prefix)
    {
        if (group is null)
        {
            return;
        }

        if (!Enum.IsDefined(group.Match))
        {
            errors.Add(new($"{prefix}.match", "\"Tümü\" veya \"herhangi biri\" seçin."));
        }

        var rules = group.Rules ?? [];
        if (rules.Count > AutomationCatalog.MaxConditions)
        {
            errors.Add(new($"{prefix}.rules", $"En fazla {AutomationCatalog.MaxConditions} koşul eklenebilir."));
            return;
        }

        for (var i = 0; i < rules.Count; i++)
        {
            var path = $"{prefix}.rules[{i}]";
            var rule = rules[i];
            var field = fields.FirstOrDefault(f => f.Key == rule?.Field && !f.Hidden);
            if (rule is null || field is null)
            {
                errors.Add(new($"{path}.field", "Koşul için geçerli bir alan seçin."));
                continue;
            }

            var op = AutomationCatalog.Operators.FirstOrDefault(o => o.Operator == rule.Operator);
            if (op is null || !op.FieldTypes.Contains(field.Type))
            {
                errors.Add(new($"{path}.operator", $"\"{field.Label}\" alanı için bu karşılaştırma kullanılamaz."));
                continue;
            }

            if (!op.NeedsValue)
            {
                continue;
            }

            var value = rule.Value?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                errors.Add(new($"{path}.value", $"\"{field.Label}\" için bir değer girin."));
            }
            else if (value.Length > AutomationCatalog.ConditionValueMaxLength)
            {
                errors.Add(new($"{path}.value", $"Değer en fazla {AutomationCatalog.ConditionValueMaxLength} karakter olabilir."));
            }
            else if (field.Type == FieldType.Number && !ValueParsing.TryNumber(value, out _))
            {
                errors.Add(new($"{path}.value", $"\"{field.Label}\" için bir sayı girin."));
            }
            else if (field.Type == FieldType.Choice && field.Options?.Any(o => o.Value == value) != true)
            {
                errors.Add(new($"{path}.value", $"\"{field.Label}\" için listeden bir değer seçin."));
            }
        }
    }

    private static void ValidateActions(IReadOnlyList<ActionDefinition>? actions, IReadOnlyList<TriggerField> fields, List<DefinitionError> errors, string prefix, bool insideBranch)
    {
        actions ??= [];
        if (actions.Count > AutomationCatalog.MaxActions)
        {
            errors.Add(new(prefix, $"En fazla {AutomationCatalog.MaxActions} adım eklenebilir."));
            return;
        }

        for (var i = 0; i < actions.Count; i++)
        {
            var path = $"{prefix}[{i}]";
            var action = actions[i];
            var info = AutomationCatalog.FindAction(action?.Type);
            if (action is null || info is null)
            {
                errors.Add(new($"{path}.type", "Geçerli bir eylem seçin."));
                continue;
            }

            if (info.RequiresField is { } required && fields.All(f => f.Key != required))
            {
                errors.Add(new($"{path}.type", $"\"{info.Label}\" bu tetikleyiciyle kullanılamaz: olayda müşteri bilgisi yok."));
                continue;
            }

            var values = action.Parameters ?? new Dictionary<string, string?>();
            foreach (var unknown in values.Keys.Where(k => info.Parameters.All(p => p.Key != k)))
            {
                errors.Add(new($"{path}.{unknown}", "Bilinmeyen ayar."));
            }

            foreach (var parameter in info.Parameters)
            {
                var value = values.TryGetValue(parameter.Key, out var raw) ? raw?.Trim() : null;
                ValidateParameter($"{path}.{parameter.Key}", parameter, value, values, fields, errors);
            }

            ValidateSpecial(action, path, fields, errors, insideBranch);
        }
    }

    private static void ValidateSpecial(ActionDefinition action, string path, IReadOnlyList<TriggerField> fields, List<DefinitionError> errors, bool insideBranch)
    {
        if (action.OffsetX is > MaxCanvasOffset or < -MaxCanvasOffset)
        {
            errors.Add(new($"{path}.offsetX", $"Düğüm konumu {MaxCanvasOffset} pikselden fazla kaydırılamaz."));
        }

        if (action.OffsetY is > MaxCanvasOffset or < -MaxCanvasOffset)
        {
            errors.Add(new($"{path}.offsetY", $"Düğüm konumu {MaxCanvasOffset} pikselden fazla kaydırılamaz."));
        }

        var isBranch = action.Type == AutomationCatalog.BranchAction;
        if (!isBranch && (action.Conditions is not null || action.Then is { Count: > 0 } || action.Else is { Count: > 0 }))
        {
            errors.Add(new($"{path}.type", "Yalnızca koşullu dal adımı alt adım içerebilir."));
        }

        switch (action.Type)
        {
            case AutomationCatalog.BranchAction when insideBranch:
                errors.Add(new($"{path}.type", "Bir dalın içine yeni bir koşullu dal eklenemez."));
                break;
            case AutomationCatalog.BranchAction:
                if (action.Conditions?.Rules is not { Count: > 0 })
                {
                    errors.Add(new($"{path}.conditions", "Dal için en az bir koşul ekleyin."));
                }
                else
                {
                    ValidateConditions(action.Conditions, fields, errors, $"{path}.conditions");
                }

                if ((action.Then?.Count ?? 0) + (action.Else?.Count ?? 0) == 0)
                {
                    errors.Add(new($"{path}.then", "\"Evet\" ya da \"Hayır\" yoluna en az bir adım ekleyin."));
                }

                ValidateActions(action.Then, fields, errors, $"{path}.then", insideBranch: true);
                ValidateActions(action.Else, fields, errors, $"{path}.else", insideBranch: true);
                break;
            case AutomationCatalog.WaitAction:
                if (AutomationCatalog.WaitDuration(action.Parameters) is { } wait && wait > TimeSpan.FromDays(AutomationCatalog.MaxWaitDays))
                {
                    errors.Add(new($"{path}.amount", $"Bekleme en fazla {AutomationCatalog.MaxWaitDays} gün olabilir."));
                }

                break;
            case AutomationCatalog.WebhookAction:
                var url = action.Parameters?.GetValueOrDefault("url")?.Trim();
                if (!string.IsNullOrEmpty(url) && !WebhookAddress.IsValid(url))
                {
                    errors.Add(new($"{path}.url", "Adres https:// ile başlayan, 443 portunu kullanan geçerli bir internet adresi olmalı (yerel ağ adresleri kullanılamaz)."));
                }

                break;
        }
    }

    private static void ValidateParameter(
        string path,
        ActionParameter parameter,
        string? value,
        IReadOnlyDictionary<string, string?> values,
        IReadOnlyList<TriggerField> fields,
        List<DefinitionError> errors)
    {
        if (string.IsNullOrEmpty(value))
        {
            if (parameter.Required || IsRequiredByOther(parameter, values))
            {
                errors.Add(new(path, $"\"{parameter.Label}\" zorunlu."));
            }

            return;
        }

        if (value.Length > parameter.MaxLength)
        {
            errors.Add(new(path, $"\"{parameter.Label}\" en fazla {parameter.MaxLength} karakter olabilir."));
            return;
        }

        switch (parameter.Type)
        {
            case ParameterType.Choice when parameter.Options?.Any(o => o.Value == value) != true:
                errors.Add(new(path, $"\"{parameter.Label}\" için listeden bir değer seçin."));
                break;
            case ParameterType.Member when !Guid.TryParse(value, out _):
                errors.Add(new(path, $"\"{parameter.Label}\" için bir üye seçin."));
                break;
            case ParameterType.Number when !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                                           || number < (parameter.Min ?? int.MinValue) || number > (parameter.Max ?? int.MaxValue):
                errors.Add(new(path, $"\"{parameter.Label}\" {parameter.Min} ile {parameter.Max} arasında bir tam sayı olmalı."));
                break;
        }

        if (parameter.Template)
        {
            foreach (var key in TemplateRenderer.Placeholders(value))
            {
                if (fields.All(f => f.Key != key || f.Hidden))
                {
                    errors.Add(new(path, $"\"{parameter.Label}\" içinde bilinmeyen alan: {{{{{key}}}}}"));
                }
            }
        }
    }

    private static bool IsRequiredByOther(ActionParameter parameter, IReadOnlyDictionary<string, string?> values)
    {
        if (parameter.RequiredWhen?.Split('=', 2) is not [var key, var expected])
        {
            return false;
        }

        return values.TryGetValue(key, out var actual) && string.Equals(actual?.Trim(), expected, StringComparison.Ordinal);
    }
}

/// <summary>
/// Static check of a user-entered outgoing webhook address (SSRF layer 1). The connection itself still goes through
/// OutboundConnector, which resolves the host and refuses non-public addresses (layer 2, no DNS rebinding).
/// </summary>
internal static class WebhookAddress
{
    private static readonly string[] LocalSuffixes = [".local", ".localhost", ".internal", ".lan", ".home", ".corp", ".intranet"];
    private static readonly PublicInternetAddressPolicy AddressPolicy = new();

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 500 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var host = uri.IdnHost.TrimEnd('.');
        if (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            return AddressPolicy.IsAllowed(ip);
        }

        return host.Contains('.', StringComparison.Ordinal)
            && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && !LocalSuffixes.Any(s => host.EndsWith(s, StringComparison.OrdinalIgnoreCase));
    }
}

internal static class ValueParsing
{
    public static bool TryNumber(string? value, out decimal number) =>
        decimal.TryParse(value?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out number);
}

internal sealed record ConditionResult(string Field, string FieldLabel, ConditionOperator Operator, string? Expected, string? Actual, bool Passed);

internal sealed record ConditionOutcome(bool Matched, IReadOnlyList<ConditionResult> Results);

internal static class ConditionEvaluator
{
    private static readonly CompareInfo Turkish = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
    private const CompareOptions IgnoreCase = CompareOptions.IgnoreCase;

    public static ConditionOutcome Evaluate(ConditionGroup? group, IReadOnlyDictionary<string, string?> data, IReadOnlyList<TriggerField> fields)
    {
        var rules = group?.Rules ?? [];
        if (rules.Count == 0)
        {
            return new ConditionOutcome(true, []);
        }

        var results = rules.Select(rule =>
        {
            var field = fields.FirstOrDefault(f => f.Key == rule.Field);
            var actual = data.TryGetValue(rule.Field, out var v) ? v : null;
            var passed = field is not null && Test(rule.Operator, field.Type, actual, rule.Value);
            return new ConditionResult(rule.Field, field?.Label ?? rule.Field, rule.Operator, rule.Value, actual, passed);
        }).ToList();

        var matched = group!.Match == ConditionMatch.Any ? results.Any(r => r.Passed) : results.All(r => r.Passed);
        return new ConditionOutcome(matched, results);
    }

    internal static bool Test(ConditionOperator op, FieldType type, string? actual, string? expected)
    {
        var value = actual?.Trim() ?? string.Empty;
        var target = expected?.Trim() ?? string.Empty;
        switch (op)
        {
            case ConditionOperator.IsEmpty:
                return value.Length == 0;
            case ConditionOperator.IsNotEmpty:
                return value.Length > 0;
        }

        if (type == FieldType.Number)
        {
            var hasActual = ValueParsing.TryNumber(value, out var a);
            var hasTarget = ValueParsing.TryNumber(target, out var t);
            if (!hasActual || !hasTarget)
            {
                return op == ConditionOperator.NotEquals && hasTarget && !hasActual;
            }

            return op switch
            {
                ConditionOperator.Equals => a == t,
                ConditionOperator.NotEquals => a != t,
                ConditionOperator.GreaterThan => a > t,
                ConditionOperator.LessThan => a < t,
                _ => false,
            };
        }

        return op switch
        {
            ConditionOperator.Equals => Turkish.Compare(value, target, IgnoreCase) == 0,
            ConditionOperator.NotEquals => Turkish.Compare(value, target, IgnoreCase) != 0,
            ConditionOperator.Contains => Turkish.IndexOf(value, target, IgnoreCase) >= 0,
            ConditionOperator.NotContains => Turkish.IndexOf(value, target, IgnoreCase) < 0,
            _ => false,
        };
    }
}

/// <summary>Replaces {{field}} placeholders with plain text. No expressions, no code: unknown keys become empty.</summary>
internal static partial class TemplateRenderer
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public static IEnumerable<string> Placeholders(string? template) =>
        string.IsNullOrEmpty(template) ? [] : PlaceholderPattern().Matches(template).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal);

    public static string Render(string? template, IReadOnlyDictionary<string, string?> data, IReadOnlyList<TriggerField> fields, int maxLength)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        var text = PlaceholderPattern().Replace(template, m => Display(m.Groups[1].Value, data, fields));
        text = text.Trim();
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    public static string Display(string key, IReadOnlyDictionary<string, string?> data, IReadOnlyList<TriggerField> fields)
    {
        var field = fields.FirstOrDefault(f => f.Key == key);
        if (field is null || field.Hidden || !data.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return field.Type switch
        {
            FieldType.Choice => field.Options?.FirstOrDefault(o => o.Value == raw)?.Label ?? raw,
            FieldType.Number when ValueParsing.TryNumber(raw, out var number) => number.ToString("#,0.##", Turkish),
            _ => raw,
        };
    }

    [GeneratedRegex(@"\{\{\s*([A-Za-z][A-Za-z0-9]*)\s*\}\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex PlaceholderPattern();
}

/// <summary>Next run of a schedule in the agency's time zone (default Türkiye; daylight saving handled by the zone).</summary>
internal static class ScheduleCalculator
{
    public static DateTimeOffset Next(ScheduleDefinition schedule, DateTimeOffset afterUtc, TimeZoneInfo? zone = null)
    {
        zone ??= AgencyTimeZone.Resolve(null);
        var day = AgencyTimeZone.Today(afterUtc, zone);
        for (var i = 0; i < 400; i++, day = day.AddDays(1))
        {
            if (!Matches(schedule, day))
            {
                continue;
            }

            var candidate = AgencyTimeZone.LocalToUtc(day, new TimeOnly(schedule.Hour, schedule.Minute), zone);
            if (candidate > afterUtc)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("The schedule never matches.");
    }

    /// <summary>The agency's local date of an instant.</summary>
    public static DateOnly LocalDate(DateTimeOffset utc, TimeZoneInfo? zone = null) => AgencyTimeZone.Today(utc, zone ?? AgencyTimeZone.Resolve(null));
    private static bool Matches(ScheduleDefinition schedule, DateOnly day) => schedule.Frequency switch
    {
        ScheduleFrequency.Daily => true,
        ScheduleFrequency.Weekly => day.DayOfWeek == schedule.DayOfWeek,
        ScheduleFrequency.Monthly => day.Day == schedule.DayOfMonth,
        _ => false,
    };
}
