using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;

namespace AgencyHub.UnitTests.Automation;

public sealed class DefinitionValidatorTests
{
    [Fact]
    public void Every_built_in_template_is_valid()
    {
        Assert.All(AutomationCatalog.Templates, t => Assert.Empty(DefinitionValidator.Validate(t.Definition)));
    }

    [Fact]
    public void Templates_have_unique_keys_and_a_gallery_category()
    {
        string[] categories = [TemplateCategories.Sites, TemplateCategories.Sales, TemplateCategories.Finance, TemplateCategories.Team];

        Assert.Equal(AutomationCatalog.Templates.Count, AutomationCatalog.Templates.Select(t => t.Key).Distinct().Count());
        Assert.All(AutomationCatalog.Templates, t => Assert.Contains(t.Category, categories));
        Assert.All(categories, c => Assert.Contains(AutomationCatalog.Templates, t => t.Category == c));
    }

    [Fact]
    public void Unknown_and_hidden_placeholders_are_rejected()
    {
        var definition = Lead(Task("{{leadName}} {{leadId}} {{yok}}"));

        var errors = DefinitionValidator.Validate(definition);

        Assert.Equal(["actions[0].title", "actions[0].title"], errors.Select(e => e.Path));
        Assert.Contains(errors, e => e.Message.EndsWith("{{leadId}}", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.EndsWith("{{yok}}", StringComparison.Ordinal));
    }

    [Fact]
    public void Conditions_must_fit_the_field_type()
    {
        var conditions = new ConditionGroup(ConditionMatch.All,
        [
            new ConditionRule("estimatedValue", ConditionOperator.Contains, "5"), // text operator on a number
            new ConditionRule("estimatedValue", ConditionOperator.GreaterThan, "beş"), // not a number
            new ConditionRule("source", ConditionOperator.Equals, "Gazete"), // not an option
            new ConditionRule("leadId", ConditionOperator.IsEmpty, null), // hidden id
            new ConditionRule("company", ConditionOperator.IsEmpty, null), // fine
        ]);

        var errors = DefinitionValidator.Validate(Lead(Task("Ara")) with { Conditions = conditions });

        Assert.Equal(["conditions.rules[0].operator", "conditions.rules[1].value", "conditions.rules[2].value", "conditions.rules[3].field"], errors.Select(e => e.Path));
    }

    [Fact]
    public void Crm_follow_up_needs_a_trigger_with_a_client()
    {
        var crm = new ActionDefinition(AutomationCatalog.CrmAction, new Dictionary<string, string?> { ["subject"] = "Ara" });

        Assert.Single(DefinitionValidator.Validate(Lead(crm)));
        Assert.Empty(DefinitionValidator.Validate(new WorkflowDefinition(new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.QuoteAccepted, null), null, [crm])));
    }

    [Fact]
    public void A_selected_member_is_required_only_for_single_member_e_mails()
    {
        static ActionDefinition Mail(string recipients) => new(AutomationCatalog.EmailAction, new Dictionary<string, string?>
        {
            ["recipients"] = recipients,
            ["subject"] = "Konu",
            ["body"] = "İleti",
        });

        Assert.Empty(DefinitionValidator.Validate(Lead(Mail("Admins"))));
        Assert.Equal("actions[0].userId", Assert.Single(DefinitionValidator.Validate(Lead(Mail("Member")))).Path);
        Assert.Equal("actions[0].recipients", Assert.Single(DefinitionValidator.Validate(Lead(Mail("Herkes@disari.com")))).Path);
    }

    [Theory]
    [InlineData("Weekly", null, null, "trigger.schedule.dayOfWeek")]
    [InlineData("Monthly", null, 31, "trigger.schedule.dayOfMonth")]
    [InlineData("Daily", 24, null, "trigger.schedule.hour")]
    public void Schedules_are_checked(string frequency, int? hour, int? dayOfMonth, string path)
    {
        var schedule = new ScheduleDefinition(Enum.Parse<ScheduleFrequency>(frequency), hour ?? 9, 0, null, dayOfMonth);
        var definition = new WorkflowDefinition(new TriggerDefinition(TriggerKind.Schedule, null, schedule), null, [Task("Rapor")]);

        Assert.Equal(path, Assert.Single(DefinitionValidator.Validate(definition)).Path);
    }

    [Fact]
    public void Action_limits_and_unknown_settings_are_enforced()
    {
        var tooMany = Lead([.. Enumerable.Range(0, AutomationCatalog.MaxActions + 1).Select(_ => Task("x"))]);
        var unknownSetting = Lead(new ActionDefinition(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = "x", ["priority"] = "High", ["script"] = "rm -rf" }));
        var unknownAction = Lead(new ActionDefinition("http.request", new Dictionary<string, string?>()));
        var noActions = Lead();

        Assert.Equal("actions", Assert.Single(DefinitionValidator.Validate(tooMany)).Path);
        Assert.Equal("actions[0].script", Assert.Single(DefinitionValidator.Validate(unknownSetting)).Path);
        Assert.Equal("actions[0].type", Assert.Single(DefinitionValidator.Validate(unknownAction)).Path);
        Assert.Equal("actions", Assert.Single(DefinitionValidator.Validate(noActions)).Path);
    }

    internal static WorkflowDefinition Lead(params ActionDefinition[] actions) =>
        new(new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.LeadCreated, null), null, actions);

    internal static ActionDefinition Task(string title) =>
        new(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = title, ["priority"] = "Medium" });
}

public sealed class ConditionAndTemplateTests
{
    private static readonly IReadOnlyList<TriggerField> LeadFields =
        AutomationCatalog.FieldsFor(new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.LeadCreated, null));

    private static readonly Dictionary<string, string?> Data = new()
    {
        ["leadId"] = "5f0c2d2a-0000-0000-0000-000000000001",
        ["leadName"] = "IŞIK İNŞAAT",
        ["company"] = null,
        ["source"] = "SocialMedia",
        ["estimatedValue"] = "1234567.5",
    };

    [Theory]
    [InlineData("leadName", "Contains", "ışık", true)] // Turkish dotted/dotless i, case-insensitive
    [InlineData("leadName", "Equals", "ışık inşaat", true)]
    [InlineData("leadName", "NotContains", "yapı", true)]
    [InlineData("estimatedValue", "GreaterThan", "1000000", true)]
    [InlineData("estimatedValue", "LessThan", "1000000", false)]
    [InlineData("estimatedValue", "Equals", "1234567.50", true)]
    [InlineData("company", "IsEmpty", null, true)]
    [InlineData("source", "Equals", "SocialMedia", true)]
    [InlineData("source", "NotEquals", "Website", true)]
    public void Rules_compare_by_field_type(string field, string op, string? value, bool expected)
    {
        var outcome = ConditionEvaluator.Evaluate(new ConditionGroup(ConditionMatch.All, [new ConditionRule(field, Enum.Parse<ConditionOperator>(op), value)]), Data, LeadFields);

        Assert.Equal(expected, outcome.Matched);
    }

    [Fact]
    public void All_and_any_combine_rules()
    {
        ConditionRule[] rules = [new("source", ConditionOperator.Equals, "Website"), new("leadName", ConditionOperator.Contains, "inşaat")];

        Assert.False(ConditionEvaluator.Evaluate(new ConditionGroup(ConditionMatch.All, rules), Data, LeadFields).Matched);
        Assert.True(ConditionEvaluator.Evaluate(new ConditionGroup(ConditionMatch.Any, rules), Data, LeadFields).Matched);
        Assert.True(ConditionEvaluator.Evaluate(null, Data, LeadFields).Matched);
    }

    [Fact]
    public void Templates_print_labels_and_formatted_numbers_and_never_expand_twice()
    {
        var data = new Dictionary<string, string?>(Data) { ["company"] = "{{leadId}}" };

        var text = TemplateRenderer.Render("{{ leadName }} · {{source}} · {{estimatedValue}} · {{company}} · {{leadId}} · {{yok}}", data, LeadFields, 500);

        Assert.Equal("IŞIK İNŞAAT · Sosyal medya · 1.234.567,5 · {{leadId}} ·  ·", text);
    }

    [Fact]
    public void Rendered_text_is_cut_to_the_limit()
    {
        Assert.Equal(10, TemplateRenderer.Render(new string('a', 50), Data, LeadFields, 10).Length);
    }

    [Fact]
    public void Stored_event_data_stays_within_the_column_limit()
    {
        var data = Enumerable.Range(0, 20).ToDictionary(i => $"field{i}", _ => (string?)new string('x', 2000));

        var json = AutomationEventPublisher.SerializeData(data);

        Assert.True(json.Length <= InboxEvent.DataMaxLength);
        Assert.Equal(20, AutomationJson.ReadData(json).Count);
    }
}

public sealed class ScheduleCalculatorTests
{
    // 2026-11-23 is a Monday. Turkey = UTC+3.
    private static readonly DateTimeOffset MondayMorningUtc = new(2026, 11, 23, 5, 0, 0, TimeSpan.Zero); // 08:00 Turkey

    [Fact]
    public void Daily_runs_later_today_or_tomorrow()
    {
        var at0930 = new ScheduleDefinition(ScheduleFrequency.Daily, 9, 30, null, null);
        var at0700 = new ScheduleDefinition(ScheduleFrequency.Daily, 7, 0, null, null);

        Assert.Equal(new DateTimeOffset(2026, 11, 23, 6, 30, 0, TimeSpan.Zero), ScheduleCalculator.Next(at0930, MondayMorningUtc));
        Assert.Equal(new DateTimeOffset(2026, 11, 24, 4, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(at0700, MondayMorningUtc));
    }

    [Fact]
    public void Weekly_and_monthly_pick_the_right_day()
    {
        var friday = new ScheduleDefinition(ScheduleFrequency.Weekly, 18, 0, DayOfWeek.Friday, null);
        var mondayAtEight = new ScheduleDefinition(ScheduleFrequency.Weekly, 8, 0, DayOfWeek.Monday, null);
        var fifth = new ScheduleDefinition(ScheduleFrequency.Monthly, 10, 0, null, 5);

        Assert.Equal(new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(friday, MondayMorningUtc));
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(mondayAtEight, MondayMorningUtc)); // exactly now → next week
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 7, 0, 0, TimeSpan.Zero), ScheduleCalculator.Next(fifth, MondayMorningUtc));
    }

    [Fact]
    public void Trigger_summaries_are_readable()
    {
        Assert.Equal("Her pazartesi 09:05", AutomationService.DescribeTrigger(new TriggerDefinition(TriggerKind.Schedule, null, new ScheduleDefinition(ScheduleFrequency.Weekly, 9, 5, DayOfWeek.Monday, null))));
        Assert.Equal("Her ayın 1. günü 00:00", AutomationService.DescribeTrigger(new TriggerDefinition(TriggerKind.Schedule, null, new ScheduleDefinition(ScheduleFrequency.Monthly, 0, 0, null, 1))));
        Assert.Equal("Olay: Teklif kabul edildi", AutomationService.DescribeTrigger(new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.QuoteAccepted, null)));
        Assert.Equal("Elle çalıştırma", AutomationService.DescribeTrigger(new TriggerDefinition(TriggerKind.Manual, null, null)));
    }
}
