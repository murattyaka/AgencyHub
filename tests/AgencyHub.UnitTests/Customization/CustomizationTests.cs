using System.Text.Json;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Customization.Application;
using AgencyHub.Modules.Customization.Contracts;
using FluentValidation;

namespace AgencyHub.UnitTests.Customization;

/// <summary>Kodsuz özelleştirme (ADR-046): keys, value rules, public form answers and Akış Stüdyosu fields.</summary>
public sealed class CustomizationTests
{
    [Theory]
    [InlineData("Sektör", "sektor")]
    [InlineData("Sözleşme bitiş tarihi", "sozlesmeBitisTarihi")]
    [InlineData("  Çalışan sayısı (kişi) ", "calisanSayisiKisi")]
    [InlineData("İl / İlçe", "ilIlce")]
    [InlineData("2. telefon", "f2Telefon")]
    [InlineData("!!!", "alan")]
    public void Keys_are_generated_from_turkish_labels(string label, string expected)
    {
        Assert.Equal(expected, FieldRules.KeyFromLabel(label));
        Assert.True(FieldRules.IsValidKey(FieldRules.KeyFromLabel(label)));
    }

    [Fact]
    public void Keys_are_made_unique_and_stay_short()
    {
        Assert.Equal("sektor2", FieldRules.Unique("sektor", ["sektor"]));
        Assert.Equal("sektor3", FieldRules.Unique("sektor", ["Sektor", "sektor2"]));
        var longKey = new string('a', 30);
        Assert.Equal(new string('a', 29) + "2", FieldRules.Unique(longKey, [longKey]));
        Assert.Equal(30, FieldRules.KeyFromLabel(new string('x', 80)).Length);
    }

    [Theory]
    [InlineData(CustomFieldTypes.Number, "1.234,5", null, "1234.5")]
    [InlineData(CustomFieldTypes.Number, "12,5", null, "12.5")]
    [InlineData(CustomFieldTypes.Number, "40.000", null, "40000")]
    [InlineData(CustomFieldTypes.Number, "2.5", null, "2.5")]
    [InlineData(CustomFieldTypes.Number, "1250.00", null, "1250")]
    [InlineData(CustomFieldTypes.Number, "on iki", "için bir sayı girin", null)]
    [InlineData(CustomFieldTypes.Date, "2026-12-31", null, "2026-12-31")]
    [InlineData(CustomFieldTypes.Date, "31.12.2026", "geçerli bir tarih", null)]
    [InlineData(CustomFieldTypes.Choice, "e-ticaret", null, "E-ticaret")]
    [InlineData(CustomFieldTypes.Choice, "Gıda", "listeden", null)]
    [InlineData(CustomFieldTypes.Checkbox, "TRUE", null, "true")]
    [InlineData(CustomFieldTypes.Checkbox, "belki", "evet ya da hayır", null)]
    [InlineData(CustomFieldTypes.Email, "ayse@ornek.com.tr", null, "ayse@ornek.com.tr")]
    [InlineData(CustomFieldTypes.Email, "ayse@ornek", "e-posta", null)]
    [InlineData(CustomFieldTypes.Phone, "+90 (532) 000-00-00", null, "+90 (532) 000-00-00")]
    [InlineData(CustomFieldTypes.Phone, "ara beni", "telefon", null)]
    [InlineData(CustomFieldTypes.Text, "  boşluklu  ", null, "boşluklu")]
    public void Values_are_validated_and_normalized_by_type(string type, string input, string? error, string? expected)
    {
        var message = FieldRules.Normalize("Alan", type, required: false, ["E-ticaret", "Turizm"], input, out var value);

        if (error is null)
        {
            Assert.Null(message);
            Assert.Equal(expected, value);
        }
        else
        {
            Assert.Contains(error, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Required_values_and_required_checkboxes_are_enforced()
    {
        Assert.Equal("\"Ad\" zorunlu.", FieldRules.Normalize("Ad", CustomFieldTypes.Text, true, [], "  ", out _));
        Assert.Equal("\"KVKK onayı\" işaretlenmeli.", FieldRules.Normalize("KVKK onayı", CustomFieldTypes.Checkbox, true, [], "false", out _));
        Assert.Null(FieldRules.Normalize("Not", CustomFieldTypes.Text, false, [], null, out var empty));
        Assert.Null(empty);
        Assert.NotNull(FieldRules.Normalize("Not", CustomFieldTypes.Text, false, [], new string('x', 201), out _));
        Assert.Null(FieldRules.Normalize("Açıklama", CustomFieldTypes.LongText, false, [], new string('x', 4000), out _));
    }

    [Fact]
    public void Choice_options_are_cleaned_and_limited()
    {
        Assert.Null(FieldRules.NormalizeOptions(CustomFieldTypes.Choice, [" A ", "a", "", "B"], out var cleaned));
        Assert.Equal(["A", "B"], cleaned);
        Assert.NotNull(FieldRules.NormalizeOptions(CustomFieldTypes.Choice, [], out _));
        Assert.NotNull(FieldRules.NormalizeOptions(CustomFieldTypes.Choice, Enumerable.Range(0, 31).Select(i => $"o{i}").ToList(), out _));
        Assert.Null(FieldRules.NormalizeOptions(CustomFieldTypes.Text, ["yok sayılır"], out var none));
        Assert.Empty(none);
    }

    [Fact]
    public void Values_are_displayed_in_turkish()
    {
        Assert.Equal("Evet", FieldRules.Display(CustomFieldTypes.Checkbox, "true"));
        Assert.Equal("Hayır", FieldRules.Display(CustomFieldTypes.Checkbox, "false"));
        Assert.Equal("31.12.2026", FieldRules.Display(CustomFieldTypes.Date, "2026-12-31"));
        Assert.Equal(string.Empty, FieldRules.Display(CustomFieldTypes.Text, null));
    }

    [Fact]
    public void Public_answers_keep_only_form_fields_and_report_every_error()
    {
        IReadOnlyList<FormFieldDefinition> fields =
        [
            new("adSoyad", "Ad soyad", CustomFieldTypes.Text, true, null, null),
            new("eposta", "E-posta", CustomFieldTypes.Email, true, null, null),
            new("butce", "Bütçe", CustomFieldTypes.Number, false, null, null),
            new("onay", "KVKK onayı", CustomFieldTypes.Checkbox, true, null, null),
        ];
        var ok = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"adSoyad":" Ayşe ","eposta":"ayse@ornek.com","butce":15000,"onay":true,"gizli":"x"}""")!;
        var bad = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"eposta":"yanlis","onay":false,"butce":{"x":1}}""")!;

        var values = PublicFormService.Validate(fields, ok);
        var error = Assert.Throws<ValidationException>(() => PublicFormService.Validate(fields, bad));

        Assert.Equal(new Dictionary<string, string?> { ["adSoyad"] = "Ayşe", ["eposta"] = "ayse@ornek.com", ["butce"] = "15000", ["onay"] = "true" }, values);
        Assert.Equal(["values.adSoyad", "values.eposta", "values.onay"], error.Errors.Select(e => e.PropertyName));
    }

    [Fact]
    public void Ip_addresses_are_stored_only_as_salted_hashes()
    {
        var form = Guid.NewGuid();
        var hash = PublicFormService.HashIp("203.0.113.7", form);

        Assert.Equal(64, hash!.Length);
        Assert.DoesNotContain("203.0.113.7", hash, StringComparison.Ordinal);
        Assert.NotEqual(hash, PublicFormService.HashIp("203.0.113.7", Guid.NewGuid()));
        Assert.Null(PublicFormService.HashIp(null, form));
        Assert.Equal(32, FormService.NewToken().Length);
    }

    [Fact]
    public void Custom_fields_become_workflow_fields_with_placeholder_safe_keys()
    {
        var choice = TenantCatalog.ToTriggerField(TenantCatalog.CustomKey(CustomEntityTypes.Client, "sektor"), "Müşteri › Sektör", CustomFieldTypes.Choice, ["E-ticaret"]);
        var check = TenantCatalog.ToTriggerField("cfTaskAcil", "Görev › Acil", CustomFieldTypes.Checkbox, []);

        Assert.Equal("cfClientSektor", choice.Key);
        Assert.Equal((FieldType.Choice, "E-ticaret"), (choice.Type, choice.Options![0].Value));
        Assert.Equal(["Evet", "Hayır"], check.Options!.Select(o => o.Label));
        Assert.Equal(FieldType.Number, TenantCatalog.ToTriggerField("x", "x", CustomFieldTypes.Number, []).Type);
        Assert.Equal(FieldType.Text, TenantCatalog.ToTriggerField("x", "x", CustomFieldTypes.Date, []).Type);
    }

    [Fact]
    public void Form_triggers_need_an_existing_form_and_offer_its_answers()
    {
        var formId = Guid.NewGuid();
        var tenant = new TenantCatalog(
            new Dictionary<string, IReadOnlyList<TriggerField>> { [AutomationEventTypes.QuoteAccepted] = [new("cfClientSektor", "Müşteri › Sektör", FieldType.Text)] },
            [new FormTriggerInfo(formId, "Talep", [new TriggerField("adSoyad", "Ad soyad", FieldType.Text)])]);
        static WorkflowDefinition Form(Guid? id, string title) => new(
            new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.FormSubmitted, null, null, id),
            null,
            [new ActionDefinition(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = title, ["priority"] = "Medium" })]);

        Assert.Empty(DefinitionValidator.Validate(Form(formId, "Talep: {{adSoyad}} ({{formName}})"), tenant));
        Assert.Contains(DefinitionValidator.Validate(Form(null, "x"), tenant), e => e.Path == "trigger.formId");
        Assert.Contains(DefinitionValidator.Validate(Form(Guid.NewGuid(), "x"), tenant), e => e.Path == "trigger.formId");
        Assert.Contains(DefinitionValidator.Validate(Form(formId, "{{adSoyad}}")), e => e.Path == "actions[0].title"); // without the tenant catalog the answer is unknown

        var quote = new WorkflowDefinition(new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.QuoteAccepted, null), null,
            [new ActionDefinition(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = "{{cfClientSektor}}", ["priority"] = "Medium" })]);
        Assert.Empty(DefinitionValidator.Validate(quote, tenant));
        Assert.Contains(AutomationCatalog.FieldsFor(quote.Trigger, tenant), f => f.Key == "cfClientSektor");
    }
}
